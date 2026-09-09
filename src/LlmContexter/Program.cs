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
            llm-contexter — one canonical set of userrules, skills, memories and
            sessions, synced to every harness. A harness is a coding CLI you run.

            usage: llm-contexter <command> [args...]

            launch
              <harness> [args...]                     sync, then launch it
              <harness> project=<name> [args...]      load <name>'s docs into this repo first

            store
              sync [harness]                          sync one harness, or all of them
              import <harness>                        adopt its rules/skills into the store
              status                                  store + per-harness overview
              rules show|edit|path                    the canonical userrules
              skills list|new <name>                  the canonical skills

            projects
              project <name>                          create if new; print its store path
              project <name> sync [--force]           store -> the repo you're in
              project <name> import [--force]         the repo you're in -> store
              project list

            memories
              memory list|search <q>|show <name>      recall cross-harness memories
              memory save <name> [--desc <d>]         body on stdin; syncs every harness
              memory rm <name>|path
              memory sessions list|prune [--days <n>] captured transcripts

            sessions
              sessions list [--all]                   tracked sessions, newest first
              sessions active                         sessions whose wrapper is alive: where, activity, native id
              sessions show <id>                      one session's metadata
              sessions readout <id> [--tail <n>]      print its conversation, running or finished
              sessions resume <id> [--harness <name>] native resume, else transcript replay
                                     [--fresh] [--tail <n>]

            agents
              agents "<prompt>"                       route to a small/medium/large model
              agents list|show <id>|resume <id>|kill <id>

            harnesses: {Harness.Names}
            store: {Paths.CanonicalRoot}
            """);
        return 0;
    }

    private static int CmdLaunch(string name, string[] harnessArgs)
    {
        var harness = Harness.Resolve(name);
        var (projectName, forwardArgs) = ExtractProjectArg(harnessArgs);
        return LaunchHarness(harness, forwardArgs, Directory.GetCurrentDirectory(), projectName);
    }

    /// <summary>
    /// The tracked interactive launch lifecycle shared by direct launches and
    /// fresh session continuations.
    /// </summary>
    internal static int LaunchHarness(Harness harness, string[] harnessArgs, string cwd,
        string? projectName, string? parent = null, string kind = "launch")
    {
        if (!Directory.Exists(cwd))
        {
            throw new ContexterError($"session working directory no longer exists: {cwd}");
        }

        SyncEngine.Sync(harness, SyncPlan.Build(Store));

        if (projectName is not null)
        {
            var project = new ProjectStore().Get(projectName)
                ?? throw new ContexterError($"unknown project '{projectName}' — create it first with 'llm-contexter project {projectName}'");
            ProjectSync.Sync(project, FindRepoRoot(cwd), new[] { harness }, force: false);
        }

        // Small skew so filesystem timestamp granularity can't miss a transcript.
        var startUtc = DateTime.UtcNow.AddSeconds(-2);
        var sessionId = BeginLaunchSession(harness, cwd, projectName, parent, kind, startUtc);

        var argv = new[] { harness.Executable }.Concat(harnessArgs).ToArray();
        var env = sessionId is null
            ? null
            : new Dictionary<string, string> { [RegistrySessionEnv] = sessionId };
        var exitCode = ChildProcess.Run(argv, cwd, $" — is {harness.Name} installed?", env);

        var captured = Memories.SessionCapture.Capture(harness, cwd, startUtc, exitCode);
        CompleteLaunchSession(sessionId, harness, cwd, projectName, parent, kind, startUtc, exitCode, captured);
        return exitCode;
    }

    /// <summary>Env var carrying our own session id into the child, so a model can identify its session.</summary>
    private const string RegistrySessionEnv = "LLM_CONTEXTER_REGISTRY_SESSION";


    /// <summary>
    /// Registers the launch as `running` before exec so a live session has an id
    /// (Invariant #6: registration is before exec, capture stays after). Plain
    /// JSON only (Invariant #4). Never throws — returns null if the write failed,
    /// and the launch proceeds without a live handle.
    /// </summary>
    private static string? BeginLaunchSession(Harness harness, string cwd, string? project,
        string? parent, string kind, DateTime startUtc)
    {
        try
        {
            var id = SessionStore.NewId();
            new SessionStore().Save(new Session(
                Id: id,
                Harness: harness.Name,
                NativeSessionId: null,
                Kind: kind,
                Parent: parent,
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
        string? parent, string kind, DateTime startUtc, int exitCode,
        IReadOnlyList<Memories.SessionCapture.CapturedTranscript> captured)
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
                Kind: kind,
                Parent: parent,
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

        if (harness.RulesFile is null)
        {
            Console.WriteLine($"[{harness.Name}] has no global rules file — nothing to import beyond skills");
        }
        else if (File.Exists(harness.RulesFile))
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
    /// Pulls the wrapper-only `project=<name>` token out of the launch args,
    /// leaving the rest to forward. Consumed here, never passed to the harness
    /// (Invariant #3).
    /// </summary>
    private static (string? Project, string[] Args) ExtractProjectArg(string[] args)
    {
        string? project = null;
        var rest = new List<string>();
        foreach (var a in args)
        {
            if (a.StartsWith("project=", StringComparison.Ordinal))
            {
                project = a["project=".Length..];
            }
            else
            {
                rest.Add(a);
            }
        }
        return (project, rest.ToArray());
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
                var force = ParseForce(rest.Skip(2), $"project {name} sync");
                ProjectSync.Sync(project, FindRepoRoot(Directory.GetCurrentDirectory()), Harness.All, force);
                return 0;

            case var name when rest.ElementAtOrDefault(1) == "import":
                var importForce = ParseForce(rest.Skip(2), $"project {name} import");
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

    /// <summary>
    /// The override flag, rejecting anything else. A swallowed argument reads as a
    /// harness or scope the command silently ignored, so it is an error rather than
    /// a no-op.
    /// </summary>
    private static bool ParseForce(IEnumerable<string> args, string command)
    {
        var force = false;
        foreach (var arg in args)
        {
            if (arg is "--force" or "--yes")
            {
                force = true;
                continue;
            }
            throw new ContexterError(
                $"unknown argument '{arg}' for '{command}' — only --force/--yes are accepted");
        }
        return force;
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
            var rulesState = harness.RulesFile is null ? "rules: project-level only" : "rules: not synced";
            if (expectedBlock is not null && harness.RulesFile is { } rulesFile && File.Exists(rulesFile))
            {
                var rulesText = File.ReadAllText(rulesFile);
                var current = ManagedBlock.Extract(rulesText);
                var unmanagedSuffix = string.IsNullOrWhiteSpace(ManagedBlock.Strip(rulesText))
                    ? ""
                    : ", unmanaged";
                rulesState = current == expectedBlock.Trim()
                    ? $"rules: in sync{unmanagedSuffix}"
                    : $"rules: stale (run sync){unmanagedSuffix}";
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
