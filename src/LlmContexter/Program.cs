using LlmContexter.Harnesses;
using LlmContexter.Store;
using LlmContexter.Sync;

namespace LlmContexter;

public sealed class ContexterError(string message) : Exception(message);

public static class Program
{
    private static readonly CanonicalStore Store = new();

    public static int Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            return Usage();
        }

        try
        {
            var rest = args[1..];
            return args[0] switch
            {
                "sync" => CmdSync(rest),
                "import" => CmdImport(rest),
                "rules" => CmdRules(rest),
                "skills" => CmdSkills(rest),
                "project" => CmdProject(rest),
                "memory" or "memories" => Memories.MemoryCommand.Run(rest),
                "sessions" => Sessions.SessionCommand.Run(rest),
                "agents" => Agents.AgentsCommand.Run(rest),
                "status" => CmdStatus(),
                _ => CmdLaunch(args[0], rest),
            };
        }
        catch (ContexterError e)
        {
            Console.Error.WriteLine($"error: {e.Message}");
            return 1;
        }
    }

    private static int Usage()
    {
        Console.WriteLine($"""
            llm-contexter — one set of userrules and skills, synced to every harness

            A harness is a coding CLI you run: claude, codex, grok.

            usage:
              llm-contexter <harness> [args...]   sync rules+skills for <harness>, then launch it
              llm-contexter <harness> project=<name> [args...]   also load <name>'s docs into this repo, then launch
              llm-contexter <harness> handoff=last|<id>   open <harness> on a briefing handed over from another session
              llm-contexter sync [harness]     sync one harness, or all of them
              llm-contexter import <harness>   pull <harness>'s existing rules/skills into the store
              llm-contexter rules show|edit|path
              llm-contexter skills list|new <name>
              llm-contexter project <name>     create project doc set if new; print its store path
              llm-contexter project <name> sync [--force]   write project docs into the repo you're in
              llm-contexter project <name> import [--force]   pull the repo's project docs into the store (repo -> store)
              llm-contexter project list
              llm-contexter memory list|search <q>|show <name>   recall cross-harness memories
              llm-contexter memory save <name> [--desc <d>] [--project <repo>]   body on stdin; syncs every harness
              llm-contexter memory rm <name>|path|sessions list|sessions prune
              llm-contexter sessions list [--all]   tracked sessions (launches and agents), newest first
              llm-contexter sessions show <id>|resume <id> [--harness <name>]   native resume, else transcript replay
              llm-contexter sessions readout <id> [--tail <n>]   print a session's conversation as text
              llm-contexter sessions handoff <harness> [--desc <d>]   register a briefing (body on stdin); prints the launch line
              llm-contexter sessions handoff list|rm <id>|prune [--days <n>]
              llm-contexter agents "<prompt>"  route task to a small/medium/large model, tracked in sqlite
              llm-contexter agents list|show <id>|resume <id>|kill <id>
              llm-contexter status             store + per-harness overview

            harnesses: {Harness.Names}
            store: {Paths.CanonicalRoot}
            """);
        return 0;
    }

    private static int CmdLaunch(string name, string[] harnessArgs)
    {
        var harness = Harness.Resolve(name);
        SyncEngine.Sync(harness, SyncPlan.Build(Store));

        // `project=<name>` is a wrapper arg (consumed, never forwarded to the harness):
        // materialize that project into the current repo before launch. Interactive
        // only, so its override prompt can't block a headless session (Invariant #5).
        var (projectName, handoffRef, forwardArgs) = ExtractWrapperArgs(harnessArgs);
        if (projectName is not null)
        {
            var project = new ProjectStore().Get(projectName)
                ?? throw new ContexterError($"unknown project '{projectName}' — create it first with 'llm-contexter project {projectName}'");
            ProjectSync.Sync(project, FindRepoRoot(Directory.GetCurrentDirectory()), new[] { harness }, force: false);
        }

        var handoff = handoffRef is null ? null : ResolveHandoff(harness, handoffRef);

        // Small skew so filesystem timestamp granularity can't miss a transcript.
        var startUtc = DateTime.UtcNow.AddSeconds(-2);
        var cwd = Directory.GetCurrentDirectory();
        var sessionId = BeginLaunchSession(harness, cwd, projectName, startUtc);

        // The briefing is pointed at, not inlined: keeps argv small and leaves it on disk for audit.
        var argv = new[] { harness.Executable }.Concat(forwardArgs);
        if (handoff is not null)
        {
            // Source is a session id; the model wants to know which harness it came from.
            var origin = handoff.Source is null ? null : new SessionStore().Get(handoff.Source)?.Harness;
            argv = argv.Concat(harness.ReplayArgs(
                $"You are continuing work handed off from {(origin is null ? "an earlier" : "a " + origin)} session.\n"
                + $"Read the briefing at {handoff.File}, then continue from there."));
        }
        var env = sessionId is null
            ? null
            : new Dictionary<string, string> { [RegistrySessionEnv] = sessionId };
        var exitCode = ChildProcess.Run(argv.ToArray(), notFoundHint: $" — is {harness.Name} installed?", env: env,
            // Claim the handoff once the child exists, not when it exits: a long
            // session would otherwise leave it claimable by a second terminal.
            onStarted: handoff is null ? null : _ => new HandoffStore().MarkConsumed(handoff));

        var captured = Memories.SessionCapture.Capture(harness, cwd, startUtc, exitCode);
        CompleteLaunchSession(sessionId, harness, cwd, projectName, startUtc, exitCode, captured);
        return exitCode;
    }

    /// <summary>Env var carrying our own session id into the child, so a model can identify its session.</summary>
    private const string RegistrySessionEnv = "LLM_CONTEXTER_REGISTRY_SESSION";

    /// <summary>
    /// Resolves `handoff=last` to the newest unconsumed handoff for this harness,
    /// or `handoff=<id>` to that one. A handoff aimed elsewhere is an error, never
    /// a silent retarget.
    /// </summary>
    private static Handoff ResolveHandoff(Harness harness, string reference)
    {
        var store = new HandoffStore();
        if (reference is "last")
        {
            return store.Latest(harness.Name)
                ?? throw new ContexterError($"no pending handoff for {harness.Name} — see 'llm-contexter sessions handoff list'");
        }
        var handoff = store.Get(reference)
            ?? throw new ContexterError($"no handoff '{reference}' — see 'llm-contexter sessions handoff list'");
        if (handoff.Target != harness.Name)
        {
            throw new ContexterError($"handoff {handoff.Id} targets {handoff.Target}, not {harness.Name}");
        }
        return handoff;
    }

    /// <summary>
    /// Registers the launch as `running` before exec so a live session has an id
    /// (Invariant #6: registration is before exec, capture stays after). Plain
    /// JSON only (Invariant #4). Never throws — returns null if the write failed,
    /// and the launch proceeds without a live handle.
    /// </summary>
    private static string? BeginLaunchSession(Harness harness, string cwd, string? project, DateTime startUtc)
    {
        try
        {
            var id = SessionStore.NewId();
            new SessionStore().Save(new Session(
                Id: id,
                Harness: harness.Name,
                NativeSessionId: null,
                Kind: "launch",
                Parent: null,
                Model: null,
                Cwd: cwd,
                Project: project,
                Status: "running",
                Pid: Environment.ProcessId,
                CreatedUtc: startUtc,
                EndedUtc: null,
                TranscriptPath: null));
            return id;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"warning: session registration failed ({e.Message}) — the CLI itself was unaffected");
            return null;
        }
    }

    /// <summary>
    /// Finalizes the record written by <see cref="BeginLaunchSession"/>. Falls
    /// back to a fresh completed record when registration failed, so a failed
    /// pre-write costs the live handle, not the history.
    /// </summary>
    private static void CompleteLaunchSession(string? sessionId, Harness harness, string cwd, string? project,
        DateTime startUtc, int exitCode, IReadOnlyList<Memories.SessionCapture.CapturedTranscript> captured)
    {
        try
        {
            var primary = captured
                .OrderByDescending(c => File.GetLastWriteTimeUtc(c.StoredPath))
                .FirstOrDefault();
            new SessionStore().Save(new Session(
                Id: sessionId ?? SessionStore.NewId(),
                Harness: harness.Name,
                NativeSessionId: primary is null ? null : harness.TryExtractSessionId(primary.NativePath),
                Kind: "launch",
                Parent: null,
                Model: null,
                Cwd: cwd,
                Project: project,
                Status: exitCode == 0 ? "done" : "failed",
                Pid: null,
                CreatedUtc: startUtc,
                EndedUtc: DateTime.UtcNow,
                TranscriptPath: primary?.StoredPath));
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"warning: session registry write failed ({e.Message}) — the CLI itself was unaffected");
        }
    }

    private static int CmdSync(string[] rest)
    {
        var targets = rest.Length > 0 ? new[] { Harness.Resolve(rest[0]) } : Harness.All;
        var plan = SyncPlan.Build(Store);
        foreach (var harness in targets)
        {
            SyncEngine.Sync(harness, plan);
        }
        return 0;
    }

    private static int CmdImport(string[] rest)
    {
        var harness = Harness.Resolve(rest.ElementAtOrDefault(0));

        if (File.Exists(harness.RulesFile))
        {
            var content = ManagedBlock.Strip(File.ReadAllText(harness.RulesFile)).Trim();
            if (content.Length > 0)
            {
                Store.SaveUserRules(content);
                // Adopt the file: move the imported content into the managed block so
                // the next sync doesn't leave it duplicated outside the markers.
                File.WriteAllText(harness.RulesFile, ManagedBlock.Upsert(null, content));
                Console.WriteLine($"userrules <- {harness.RulesFile} (previous saved as userrules.md.bak)");
            }
            else
            {
                Console.WriteLine($"[{harness.Name}] rules file contains only llm-contexter-managed content — nothing to import");
            }
        }
        else
        {
            Console.WriteLine($"[{harness.Name}] no rules file at {harness.RulesFile}");
        }

        var count = harness.ImportSkills();
        Console.WriteLine($"{count} skill(s) imported into {Paths.SkillsDir}");
        Console.WriteLine($"run 'llm-contexter sync' to push to the other harnesses");
        return 0;
    }

    private static int CmdRules(string[] rest)
    {
        switch (rest.ElementAtOrDefault(0))
        {
            case "show":
                Console.WriteLine(Store.LoadUserRules() ?? $"(no userrules yet — {Paths.UserRules})");
                return 0;

            case "path":
                Console.WriteLine(Paths.UserRules);
                return 0;

            case "edit":
                Directory.CreateDirectory(Paths.CanonicalRoot);
                if (!File.Exists(Paths.UserRules))
                {
                    File.WriteAllText(Paths.UserRules, "# My user rules\n\n");
                }
                var editor = Environment.GetEnvironmentVariable("EDITOR") ?? "vi";
                ChildProcess.Run(new[] { editor, Paths.UserRules },
                    notFoundHint: " — set $EDITOR to an editor on your PATH");
                Console.WriteLine("run 'llm-contexter sync' to push the change to every harness");
                return 0;

            default:
                throw new ContexterError("usage: llm-contexter rules show|edit|path");
        }
    }

    private static int CmdSkills(string[] rest)
    {
        switch (rest.ElementAtOrDefault(0))
        {
            case "list" or null:
                var skills = Store.ListSkills();
                if (skills.Count == 0)
                {
                    Console.WriteLine($"no skills yet — create one with 'llm-contexter skills new <name>' ({Paths.SkillsDir})");
                    return 0;
                }
                foreach (var skill in skills)
                {
                    Console.WriteLine($"  {skill.Name,-24} {skill.Description ?? ""}");
                }
                return 0;

            case "new":
                var name = rest.ElementAtOrDefault(1)
                    ?? throw new ContexterError("usage: llm-contexter skills new <name>");
                var created = Store.CreateSkill(name);
                Console.WriteLine($"created {created.SkillFile} — edit it, then run 'llm-contexter sync'");
                return 0;

            default:
                throw new ContexterError("usage: llm-contexter skills list|new <name>");
        }
    }

    /// <summary>
    /// Pulls the wrapper-only tokens (`project=<name>`, `handoff=<id|last>`) out
    /// of the launch args, leaving the rest to forward. Consumed here, never
    /// passed to the harness (Invariant #3).
    /// </summary>
    private static (string? Project, string? Handoff, string[] Args) ExtractWrapperArgs(string[] args)
    {
        string? project = null, handoff = null;
        var rest = new List<string>();
        foreach (var a in args)
        {
            if (a.StartsWith("project=", StringComparison.Ordinal))
            {
                project = a["project=".Length..];
            }
            else if (a.StartsWith("handoff=", StringComparison.Ordinal))
            {
                handoff = a["handoff=".Length..];
            }
            else
            {
                rest.Add(a);
            }
        }
        return (project, handoff, rest.ToArray());
    }

    private static int CmdProject(string[] rest)
    {
        var store = new ProjectStore();
        switch (rest.ElementAtOrDefault(0))
        {
            case null:
                throw new ContexterError("usage: llm-contexter project <name> [sync [--force]] | project list");

            case "list":
                var projects = store.List();
                if (projects.Count == 0)
                {
                    Console.WriteLine($"no projects yet — create one with 'llm-contexter project <name>' ({Paths.ProjectsDir})");
                }
                foreach (var p in projects)
                {
                    Console.WriteLine($"  {p.Name,-24} {p.Dir}");
                }
                return 0;

            case var name when rest.ElementAtOrDefault(1) == "sync":
                var project = store.Get(name)
                    ?? throw new ContexterError($"unknown project '{name}' — create it first with 'llm-contexter project {name}'");
                var force = rest.Skip(2).Any(a => a is "--force" or "--yes");
                ProjectSync.Sync(project, FindRepoRoot(Directory.GetCurrentDirectory()), Harness.All, force);
                return 0;

            case var name when rest.ElementAtOrDefault(1) == "import":
                var importForce = rest.Skip(2).Any(a => a is "--force" or "--yes");
                ProjectImport.Import(name, FindRepoRoot(Directory.GetCurrentDirectory(), requireGit: true), Harness.All, importForce);
                return 0;

            case var name when rest.Length == 1:
                var existing = store.Get(name);
                if (existing is null)
                {
                    existing = store.Create(name);
                    // Path on stdout so `$EDITOR (llm-contexter project x)` works; chatter on stderr.
                    Console.Error.WriteLine($"created project '{name}' — edit PROJECT.md and docs/, then run 'llm-contexter project {name} sync' inside the repo");
                }
                Console.WriteLine(existing.Dir);
                return 0;

            default:
                throw new ContexterError("usage: llm-contexter project <name> [sync] | project list");
        }
    }

    /// <summary>Walk up from cwd to the enclosing git root, matching how the harnesses discover project docs.</summary>
    private static string FindRepoRoot(string cwd, bool requireGit = false)
    {
        for (var dir = new DirectoryInfo(cwd); dir is not null; dir = dir.Parent)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, ".git")) || File.Exists(Path.Combine(dir.FullName, ".git")))
            {
                return dir.FullName;
            }
        }
        if (requireGit)
        {
            throw new ContexterError($"not inside a git repository (no .git found above {cwd}) — 'project import' must run inside the repo");
        }
        Console.Error.WriteLine($"warning: no .git found above {cwd} — syncing into the current directory");
        return cwd;
    }

    private static int CmdStatus()
    {
        var rules = Store.LoadUserRules();
        var skills = Store.ListSkills();
        Console.WriteLine($"store:     {Paths.CanonicalRoot}");
        Console.WriteLine($"userrules: {(rules is null ? "missing" : $"{rules.Length} chars")}");
        Console.WriteLine($"skills:    {skills.Count} ({string.Join(", ", skills.Select(s => s.Name))})");
        var projects = new ProjectStore().List();
        Console.WriteLine($"projects:  {projects.Count} ({string.Join(", ", projects.Select(p => p.Name))})");
        var memories = new MemoryStore().List();
        var captured = Memories.SessionCapture.ListCaptured();
        Console.WriteLine($"memories:  {memories.Count} ({string.Join(", ", memories.Select(m => m.Name))}), {captured.Count} captured session(s)");
        Console.WriteLine();

        var expectedBlock = SyncEngine.ComposeRulesBlock(Store);
        foreach (var harness in Harness.All)
        {
            var installed = FindOnPath(harness.Executable) ? "installed" : "not on PATH";
            var rulesState = "rules: not synced";
            if (expectedBlock is not null && File.Exists(harness.RulesFile))
            {
                var current = ManagedBlock.Extract(File.ReadAllText(harness.RulesFile));
                rulesState = current == expectedBlock.Trim() ? "rules: in sync" : "rules: stale (run sync)";
            }
            var skillState = harness.SupportsSkills
                ? $"skills: {SyncState.Load(harness.Name).Files.Count} file(s) synced"
                : "skills: unsupported";
            Console.WriteLine($"  {harness.Name,-8} {installed,-12} {rulesState,-24} {skillState}");
        }
        return 0;
    }

    private static bool FindOnPath(string executable)
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        var extensions = OperatingSystem.IsWindows()
            ? new[] { ".exe", ".cmd", ".bat" }
            : new[] { "" };
        return path.Split(Path.PathSeparator)
            .Where(dir => dir.Length > 0)
            .SelectMany(dir => extensions.Select(ext => Path.Combine(dir, executable + ext)))
            .Any(File.Exists);
    }
}
