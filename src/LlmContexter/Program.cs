using LlmContexter.Harnesses;
using LlmContexter.Store;
using LlmContexter.Sync;

namespace LlmContexter;

internal sealed class ContexterError(string message) : Exception(message);

internal static class Program
{
    /// <summary>The wrapper-only launch token, consumed before exec and never forwarded (Invariant #3).</summary>
    private const string ProjectArgPrefix = "project=";

    private const string LaunchSyntax =
        """
          <harness> [args...]                     sync, then launch it
          <harness> project=<name> [args...]      load <name>'s docs into this repo first
        """;

    private const string StoreSyntax =
        """
          sync [harness]                          sync one harness, or all of them
          import <harness>                        adopt its rules/skills into the store
          status                                  store + per-harness overview
        """;

    private const string RulesSyntax =
        """
          rules show|edit|path                    the canonical userrules
        """;

    private const string SkillsSyntax =
        """
          skills list|new <name>                  the canonical skills
        """;

    private const string ProjectSyntax =
        """
          project list                            every project doc set in the store
          project <name>                          create if new; print its store path
          project <name> sync [--force|--yes]     store -> the repo you are in
          project <name> import [--force|--yes]   the repo you are in -> store
        """;

    private const string RulesUsage = "usage:\n" + RulesSyntax;
    private const string SkillsUsage = "usage:\n" + SkillsSyntax;
    private const string ProjectUsage = "usage:\n" + ProjectSyntax;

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

    /// <summary>Composed from the per-command syntax constants, so no command's syntax is spelled out twice.</summary>
    private static int Usage()
    {
        Console.WriteLine($"""
            llm-contexter — one canonical set of userrules, skills, memories and
            sessions, synced to every harness. A harness is a coding CLI you run.

            usage: llm-contexter <command> [args...]

            launch
            {LaunchSyntax}

            store
            {StoreSyntax}
            {RulesSyntax}
            {SkillsSyntax}

            projects
            {ProjectSyntax}

            memories
            {Memories.MemoryCommand.Syntax}

            sessions
            {Sessions.SessionCommand.Syntax}

            agents
            {Agents.AgentsCommand.Syntax}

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
    /// Pulls the wrapper-only `project=&lt;name&gt;` token out of the launch args,
    /// leaving the rest to forward. Consumed here, never passed to the harness
    /// (Invariant #3).
    /// </summary>
    private static (string? Project, string[] Args) ExtractProjectArg(string[] args)
    {
        string? project = null;
        var rest = new List<string>();
        foreach (var a in args)
        {
            if (a.StartsWith(ProjectArgPrefix, StringComparison.Ordinal))
            {
                project = a[ProjectArgPrefix.Length..];
            }
            else
            {
                rest.Add(a);
            }
        }
        return (project, rest.ToArray());
    }

    /// <summary>
    /// The tracked interactive launch lifecycle shared by direct launches and
    /// fresh session continuations. The recorded start time is skewed a little
    /// into the past so filesystem timestamp granularity cannot make capture miss
    /// the transcript.
    /// </summary>
    internal static int LaunchHarness(Harness harness, string[] harnessArgs, string cwd,
        string? projectName, string? parent = null, string kind = SessionKind.Launch)
    {
        if (!Directory.Exists(cwd))
        {
            throw new ContexterError($"session working directory no longer exists: {cwd}");
        }

        SyncEngine.Sync(harness, SyncPlan.BuildAndSeedBuiltInSkills());

        if (projectName is not null)
        {
            var project = ProjectStore.Get(projectName)
                ?? throw new ContexterError($"unknown project '{projectName}' — create it first with 'llm-contexter project {projectName}'");
            ProjectSync.Sync(project, FindRepoRootOrCwd(cwd), new[] { harness }, force: false);
        }

        var startUtc = DateTime.UtcNow.AddSeconds(-2);
        var sessionId = BeginLaunchSession(harness, cwd, projectName, parent, kind, startUtc);

        var argv = new[] { harness.Executable }.Concat(harnessArgs).ToArray();
        var env = sessionId is null
            ? null
            : new Dictionary<string, string> { [SessionStore.RegistrySessionEnv] = sessionId };
        var exitCode = ChildProcess.Run(argv, cwd, $" — is {harness.Name} installed?", env);

        var captured = Memories.SessionCapture.Capture(harness, cwd, startUtc, exitCode);
        CompleteLaunchSession(sessionId, harness, cwd, projectName, parent, kind, startUtc, exitCode, captured);
        return exitCode;
    }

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
            SessionStore.Save(new Session(
                Id: id,
                Harness: harness.Name,
                NativeSessionId: null,
                Kind: kind,
                Parent: parent,
                Model: null,
                Cwd: cwd,
                Project: project,
                Status: SessionStatus.Running,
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
            SessionStore.Save(new Session(
                Id: sessionId ?? SessionStore.NewId(),
                Harness: harness.Name,
                NativeSessionId: primary is null ? null : harness.TryExtractSessionId(primary.NativePath),
                Kind: kind,
                Parent: parent,
                Model: null,
                Cwd: cwd,
                Project: project,
                Status: exitCode == 0 ? SessionStatus.Done : SessionStatus.Failed,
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
        var plan = SyncPlan.BuildAndSeedBuiltInSkills();
        foreach (var harness in targets)
        {
            SyncEngine.Sync(harness, plan);
        }
        return 0;
    }

    /// <summary>
    /// Adopts a harness's own rules and skills into the store: its unmanaged
    /// rules become the canonical userrules, and its rules file is rewritten as a
    /// pure managed block so the next sync edits that block instead of leaving
    /// the imported content duplicated outside the markers.
    /// </summary>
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
                CanonicalStore.SaveUserRules(content);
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
                Console.WriteLine(CanonicalStore.LoadUserRules() ?? $"(no userrules yet — {Paths.UserRules})");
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
                throw new ContexterError(RulesUsage);
        }
    }

    private static int CmdSkills(string[] rest)
    {
        switch (rest.ElementAtOrDefault(0))
        {
            case "list" or null:
                var skills = CanonicalStore.ListSkills();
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
                var name = rest.ElementAtOrDefault(1) ?? throw new ContexterError(SkillsUsage);
                var created = CanonicalStore.CreateSkill(name);
                Console.WriteLine($"created {created.SkillFile} — edit it, then run 'llm-contexter sync'");
                return 0;

            default:
                throw new ContexterError(SkillsUsage);
        }
    }

    /// <summary>
    /// Creates a project doc set, lists them, or moves one between the store and
    /// the repo. A store path goes to stdout and creation chatter to stderr, so
    /// `$EDITOR (llm-contexter project x)` composes.
    /// </summary>
    private static int CmdProject(string[] rest)
    {
        switch (rest.ElementAtOrDefault(0))
        {
            case null:
                throw new ContexterError(ProjectUsage);

            case "list":
                var projects = ProjectStore.List();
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
                var project = ProjectStore.Get(name)
                    ?? throw new ContexterError($"unknown project '{name}' — create it first with 'llm-contexter project {name}'");
                var force = ParseForce(rest.Skip(2), $"project {name} sync");
                ProjectSync.Sync(project, FindRepoRootOrCwd(Directory.GetCurrentDirectory()), Harness.All, force);
                return 0;

            case var name when rest.ElementAtOrDefault(1) == "import":
                var importForce = ParseForce(rest.Skip(2), $"project {name} import");
                ProjectImport.ImportAndAdopt(name,
                    FindRepoRootOrCwd(Directory.GetCurrentDirectory(), requireGit: true), Harness.All, importForce);
                return 0;

            case var name when rest.Length == 1:
                var existing = ProjectStore.Get(name);
                if (existing is null)
                {
                    existing = ProjectStore.Create(name);
                    Console.Error.WriteLine($"created project '{name}' — edit PROJECT.md and docs/, then run 'llm-contexter project {name} sync' inside the repo");
                }
                Console.WriteLine(existing.Dir);
                return 0;

            default:
                throw new ContexterError(ProjectUsage);
        }
    }

    /// <summary>
    /// The override flag, rejecting anything else. A swallowed argument reads as a
    /// harness or scope the command silently ignored, so it is an error rather than
    /// a no-op.
    /// </summary>
    private static bool ParseForce(IEnumerable<string> rest, string command)
    {
        var args = Args.Parse(rest.ToArray(), ProjectUsage, Array.Empty<string>(), new[] { "--force", "--yes" });
        if (args.Positionals.Count > 0)
        {
            throw new ContexterError(
                $"unknown argument '{args.Positionals[0]}' for '{command}' — only --force/--yes are accepted");
        }
        return args.Has("--force") || args.Has("--yes");
    }

    /// <summary>
    /// Walk up from cwd to the enclosing git root, matching how the harnesses
    /// discover project docs. Outside a repository this warns and falls back to
    /// cwd, unless <paramref name="requireGit"/> makes it an error.
    /// </summary>
    private static string FindRepoRootOrCwd(string cwd, bool requireGit = false)
    {
        if (Paths.GitRoot(cwd) is { } root)
        {
            return root;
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
        var rules = CanonicalStore.LoadUserRules();
        var skills = CanonicalStore.ListSkills();
        Console.WriteLine($"store:     {Paths.CanonicalRoot}");
        Console.WriteLine($"userrules: {(rules is null ? "missing" : $"{rules.Length} chars")}");
        Console.WriteLine($"skills:    {skills.Count} ({string.Join(", ", skills.Select(s => s.Name))})");
        var projects = ProjectStore.List();
        Console.WriteLine($"projects:  {projects.Count} ({string.Join(", ", projects.Select(p => p.Name))})");
        var memories = MemoryStore.List();
        var captured = Memories.SessionCapture.ListCaptured();
        Console.WriteLine($"memories:  {memories.Count} ({string.Join(", ", memories.Select(m => m.Name))}), {captured.Count} captured session(s)");
        Console.WriteLine();

        var expectedBlock = SyncEngine.ComposeRulesBlock();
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
                ? $"skills: {SyncState.Load(harness.ManifestName).Files.Count} file(s) synced"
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
