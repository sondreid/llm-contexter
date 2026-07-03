using System.ComponentModel;
using System.Diagnostics;
using LlmContexter.Adapters;
using LlmContexter.Store;
using LlmContexter.Sync;

namespace LlmContexter;

public sealed class ContexterError(string message) : Exception(message);

public static class Program
{
    private static readonly ToolAdapter[] Adapters =
    {
        new ClaudeAdapter(),
        new CodexAdapter(),
        new GrokAdapter(),
    };

    private static readonly CanonicalStore Store = new();

    public static int Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
            return Usage();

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
                "memory" or "memories" => Memories.MemoryCommand.Run(rest, Adapters),
                "sessions" => Sessions.SessionCommand.Run(rest, Adapters),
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
            llm-contexter — one set of userrules and skills, synced to every coding CLI

            usage:
              llm-contexter <tool> [args...]   sync rules+skills for <tool>, then launch it
              llm-contexter <tool> project=<name> [args...]   also load <name>'s docs into this repo, then launch
              llm-contexter sync [tool]        sync one tool, or all tools
              llm-contexter import <tool>      pull <tool>'s existing rules/skills into the store
              llm-contexter rules show|edit|path
              llm-contexter skills list|new <name>
              llm-contexter project <name>     create project doc set if new; print its store path
              llm-contexter project <name> sync [--force]   write project docs into the repo you're in
              llm-contexter project <name> import [--force]   pull the repo's project docs into the store (repo -> store)
              llm-contexter project list
              llm-contexter memory list|search <q>|show <name>   recall cross-CLI memories
              llm-contexter memory save <name> [--desc <d>] [--project <repo>]   body on stdin; syncs all tools
              llm-contexter memory rm <name>|path|sessions list|sessions prune
              llm-contexter sessions list      every tracked session (launches and agents), newest first
              llm-contexter sessions show <id>|resume <id> [--tool <tool>]   native resume, else transcript replay
              llm-contexter agents "<prompt>"  route task to a small/medium/large model, tracked in sqlite
              llm-contexter agents list|show <id>|resume <id>|kill <id>
              llm-contexter status             store + per-tool overview

            tools: {string.Join(", ", Adapters.Select(a => a.Name))}
            store: {Paths.CanonicalRoot}
            """);
        return 0;
    }

    private static ToolAdapter ResolveTool(string? name)
    {
        if (name is null)
            throw new ContexterError($"missing tool name (expected one of: {string.Join(", ", Adapters.Select(a => a.Name))})");
        return Adapters.FirstOrDefault(a => a.Name == name)
            ?? throw new ContexterError($"unknown tool '{name}' (expected one of: {string.Join(", ", Adapters.Select(a => a.Name))})");
    }

    private static int CmdLaunch(string tool, string[] toolArgs)
    {
        var adapter = ResolveTool(tool);
        SyncEngine.Sync(adapter, Store);

        // `project=<name>` is a wrapper arg (consumed, never forwarded to the tool):
        // materialize that project into the current repo before launch. Interactive
        // only, so its override prompt can't block a headless session (Invariant #5).
        var (projectName, forwardArgs) = ExtractProjectArg(toolArgs);
        if (projectName is not null)
        {
            var project = new ProjectStore().Get(projectName)
                ?? throw new ContexterError($"unknown project '{projectName}' — create it first with 'llm-contexter project {projectName}'");
            ProjectSync.Sync(project, FindRepoRoot(Directory.GetCurrentDirectory()), new[] { adapter }, force: false);
        }

        var psi = new ProcessStartInfo(adapter.Executable) { UseShellExecute = false };
        foreach (var a in forwardArgs)
            psi.ArgumentList.Add(a);

        // Let Ctrl+C reach the child without killing the wrapper mid-wait.
        Console.CancelKeyPress += (_, e) => e.Cancel = true;

        try
        {
            // Small skew so filesystem timestamp granularity can't miss a transcript.
            var startUtc = DateTime.UtcNow.AddSeconds(-2);
            using var process = Process.Start(psi)
                ?? throw new ContexterError($"failed to start '{adapter.Executable}'");
            process.WaitForExit();
            var cwd = Directory.GetCurrentDirectory();
            var captured = Memories.SessionCapture.Capture(adapter, cwd, startUtc, process.ExitCode);
            RecordLaunchSession(adapter, cwd, projectName, startUtc, process.ExitCode, captured);
            return process.ExitCode;
        }
        catch (Win32Exception)
        {
            throw new ContexterError($"'{adapter.Executable}' not found on PATH — is {adapter.Name} installed?");
        }
    }

    /// <summary>
    /// Registers the finished launch in the unified session registry. Plain JSON
    /// only (Invariant #4) and strictly best-effort after exec (Invariant #6):
    /// never throws, never changes the launch exit code.
    /// </summary>
    private static void RecordLaunchSession(ToolAdapter adapter, string cwd, string? project,
        DateTime startUtc, int exitCode, IReadOnlyList<Memories.SessionCapture.CapturedTranscript> captured)
    {
        try
        {
            var primary = captured
                .OrderByDescending(c => File.GetLastWriteTimeUtc(c.StoredPath))
                .FirstOrDefault();
            new SessionStore().Save(new Session(
                Id: SessionStore.NewId(),
                Tool: adapter.Name,
                NativeSessionId: primary is null ? null : adapter.TryExtractSessionId(primary.NativePath),
                Kind: "launch",
                Parent: null,
                Model: null,
                Cwd: cwd,
                Project: project,
                Status: exitCode == 0 ? "done" : "failed",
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
        var targets = rest.Length > 0 ? new[] { ResolveTool(rest[0]) } : Adapters;
        foreach (var adapter in targets)
            SyncEngine.Sync(adapter, Store);
        return 0;
    }

    private static int CmdImport(string[] rest)
    {
        var adapter = ResolveTool(rest.ElementAtOrDefault(0));

        if (File.Exists(adapter.RulesFile))
        {
            var content = ManagedBlock.Strip(File.ReadAllText(adapter.RulesFile)).Trim();
            if (content.Length > 0)
            {
                Store.SaveUserRules(content);
                // Adopt the file: move the imported content into the managed block so
                // the next sync doesn't leave it duplicated outside the markers.
                File.WriteAllText(adapter.RulesFile, ManagedBlock.Upsert(null, content));
                Console.WriteLine($"userrules <- {adapter.RulesFile} (previous saved as userrules.md.bak)");
            }
            else
            {
                Console.WriteLine($"[{adapter.Name}] rules file contains only llm-contexter-managed content — nothing to import");
            }
        }
        else
        {
            Console.WriteLine($"[{adapter.Name}] no rules file at {adapter.RulesFile}");
        }

        var count = adapter.ImportSkills();
        Console.WriteLine($"{count} skill(s) imported into {Paths.SkillsDir}");
        Console.WriteLine($"run 'llm-contexter sync' to push to the other tools");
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
                    File.WriteAllText(Paths.UserRules, "# My user rules\n\n");
                var editor = Environment.GetEnvironmentVariable("EDITOR") ?? "vi";
                var psi = new ProcessStartInfo(editor) { UseShellExecute = false };
                psi.ArgumentList.Add(Paths.UserRules);
                Process.Start(psi)?.WaitForExit();
                Console.WriteLine("run 'llm-contexter sync' to push the change to all tools");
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
                    Console.WriteLine($"  {skill.Name,-24} {skill.Description ?? ""}");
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

    /// <summary>Pulls the wrapper-only `project=<name>` arg out of the launch args, leaving the rest to forward.</summary>
    private static (string? Project, string[] Args) ExtractProjectArg(string[] args)
    {
        string? project = null;
        var rest = new List<string>();
        foreach (var a in args)
        {
            if (a.StartsWith("project=", StringComparison.Ordinal))
                project = a["project=".Length..];
            else
                rest.Add(a);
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
                    Console.WriteLine($"no projects yet — create one with 'llm-contexter project <name>' ({Paths.ProjectsDir})");
                foreach (var p in projects)
                    Console.WriteLine($"  {p.Name,-24} {p.Dir}");
                return 0;

            case var name when rest.ElementAtOrDefault(1) == "sync":
                var project = store.Get(name)
                    ?? throw new ContexterError($"unknown project '{name}' — create it first with 'llm-contexter project {name}'");
                var force = rest.Skip(2).Any(a => a is "--force" or "--yes");
                ProjectSync.Sync(project, FindRepoRoot(Directory.GetCurrentDirectory()), Adapters, force);
                return 0;

            case var name when rest.ElementAtOrDefault(1) == "import":
                var importForce = rest.Skip(2).Any(a => a is "--force" or "--yes");
                ProjectImport.Import(name, FindRepoRoot(Directory.GetCurrentDirectory(), requireGit: true), Adapters, importForce);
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

    /// <summary>Walk up from cwd to the enclosing git root, matching how the wrapped tools discover project docs.</summary>
    private static string FindRepoRoot(string cwd, bool requireGit = false)
    {
        for (var dir = new DirectoryInfo(cwd); dir is not null; dir = dir.Parent)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, ".git")) || File.Exists(Path.Combine(dir.FullName, ".git")))
                return dir.FullName;
        }
        if (requireGit)
            throw new ContexterError($"not inside a git repository (no .git found above {cwd}) — 'project import' must run inside the repo");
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
        foreach (var adapter in Adapters)
        {
            var installed = FindOnPath(adapter.Executable) ? "installed" : "not on PATH";
            var rulesState = "rules: not synced";
            if (expectedBlock is not null && File.Exists(adapter.RulesFile))
            {
                var current = ManagedBlock.Extract(File.ReadAllText(adapter.RulesFile));
                rulesState = current == expectedBlock.Trim() ? "rules: in sync" : "rules: stale (run sync)";
            }
            var skillState = adapter.SupportsSkills
                ? $"skills: {SyncState.Load(adapter.Name).Files.Count} file(s) synced"
                : "skills: unsupported";
            Console.WriteLine($"  {adapter.Name,-8} {installed,-12} {rulesState,-24} {skillState}");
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
