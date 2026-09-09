using LlmContexter.Harnesses;
using LlmContexter.Store;
using LlmContexter.Sync;

namespace LlmContexter.Memories;

/// <summary>
/// `llm-contexter memory ...` — the CLI surface the memory skill teaches every
/// wrapped model to call. Mutating commands (save/rm) re-sync all harnesses so a
/// memory created from one harness is immediately visible in the others.
/// </summary>
internal static class MemoryCommand
{
    /// <summary>The one place `memory` syntax is written: thrown on a usage error, and composed into the top-level help.</summary>
    internal const string Syntax =
        """
          memory list [--all]                     recall memories in scope; --all: every scope
          memory search <query>                   match name, description and body
          memory show <name>                      print one memory's body
          memory save <name> [--desc <text>] [--project <repo>] [--file <path>]
                                                  body on stdin unless --file; syncs every harness
          memory rm <name>                        delete one memory
          memory path                             print the memories directory
          memory sessions list                    captured transcripts
          memory sessions prune [--days <n>]      delete captures older than n days (default 30)
        """;

    private const string UsageText = "usage:\n" + Syntax;

    public static int Run(string[] rest)
    {
        return rest.ElementAtOrDefault(0) switch
        {
            "list" or null => CmdList(all: rest.Contains("--all")),
            "search" => CmdSearch(rest.ElementAtOrDefault(1)
                ?? throw new ContexterError(UsageText)),
            "show" => CmdShow(rest.ElementAtOrDefault(1)
                ?? throw new ContexterError(UsageText)),
            "save" => CmdSave(Args.Parse(rest[1..], UsageText,
                new[] { "--desc", "--project", "--file" }, new[] { "--global" })),
            "rm" => CmdRm(rest.ElementAtOrDefault(1)
                ?? throw new ContexterError(UsageText)),
            "path" => CmdPath(),
            "sessions" => CmdSessions(rest[1..]),
            _ => throw new ContexterError(UsageText),
        };
    }

    private static int CmdList(bool all)
    {
        var repo = MemoryStore.CurrentRepoName();
        var memories = MemoryStore.List();
        var visible = all ? memories : memories.Where(m => MemoryStore.InScope(m, repo)).ToList();
        if (memories.Count == 0)
        {
            Console.WriteLine($"no memories yet — save one with 'llm-contexter memory save <name>' ({Paths.MemoriesDir})");
            return 0;
        }
        foreach (var m in visible)
        {
            Console.WriteLine($"  {m.Name,-28} {m.Scope,-20} {m.Description ?? ""}");
        }
        var hidden = memories.Count - visible.Count;
        if (hidden > 0)
        {
            Console.Error.WriteLine($"({hidden} memory(ies) scoped to other projects hidden — use --all)");
        }
        return 0;
    }

    private static int CmdSearch(string query)
    {
        var matches = MemoryStore.Search(query);
        if (matches.Count == 0)
        {
            Console.WriteLine($"no memories matching '{query}'");
            return 0;
        }
        foreach (var m in matches)
        {
            Console.WriteLine($"  {m.Name,-28} {m.Scope,-20} {m.Description ?? ""}");
        }
        return 0;
    }

    private static int CmdShow(string name)
    {
        var memory = MemoryStore.Get(name)
            ?? throw new ContexterError($"no memory named '{name}' — see 'llm-contexter memory list'");
        Console.WriteLine(MemoryStore.LoadBody(memory));
        return 0;
    }

    private static int CmdSave(Args args)
    {
        var name = args.One(UsageText);
        var desc = args.Value("--desc");
        var project = args.Value("--project");
        var file = args.Value("--file");

        string body;
        if (file is not null)
        {
            if (!File.Exists(file))
            {
                throw new ContexterError($"no such file: {file}");
            }
            body = File.ReadAllText(file);
        }
        else
        {
            if (!Console.IsInputRedirected)
            {
                throw new ContexterError("pass the memory body on stdin (e.g. a heredoc) or with --file <path>");
            }
            body = Console.In.ReadToEnd();
        }

        var scope = project is null ? null : MemoryStore.ProjectScope(project);
        var saved = MemoryStore.Save(name, body, desc, scope);
        Console.Error.WriteLine($"saved memory '{saved.Name}' ({saved.Scope}) — syncing every harness");
        SyncAll();
        Console.WriteLine(saved.File);
        return 0;
    }

    private static int CmdRm(string name)
    {
        MemoryStore.Delete(name);
        Console.Error.WriteLine($"removed memory '{name}' — syncing every harness");
        SyncAll();
        return 0;
    }

    private static int CmdPath()
    {
        Console.WriteLine(Paths.MemoriesDir);
        return 0;
    }

    private static int CmdSessions(string[] rest)
    {
        switch (rest.ElementAtOrDefault(0))
        {
            case "list" or null:
                var sessions = SessionCapture.ListCaptured();
                if (sessions.Count == 0)
                {
                    Console.WriteLine($"no captured sessions yet — they are collected when a CLI launched via llm-contexter exits ({Paths.MemorySessionsDir})");
                    return 0;
                }
                foreach (var s in sessions)
                {
                    var captured = s.Meta?.CapturedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "?";
                    Console.WriteLine($"  {s.Harness,-8} {captured,-17} {Shorten(s.Id),-44} {s.Meta?.Cwd ?? ""}");
                }
                return 0;

            case "prune":
                var days = Args.Parse(rest[1..], UsageText, new[] { "--days" }, Array.Empty<string>())
                    .Int("--days", min: 0) ?? 30;
                var pruned = SessionCapture.Prune(DateTime.UtcNow.AddDays(-days));
                Console.WriteLine($"pruned {pruned} captured session(s) older than {days} day(s)");
                return 0;

            default:
                throw new ContexterError(UsageText);
        }
    }

    private static string Shorten(string id) => id.Length <= 44 ? id : id[..20] + "…" + id[^20..];

    /// <summary>
    /// A memory changed — ensure the built-in skills are available to every
    /// harness. Best-effort per harness: when save runs from inside a
    /// sandboxed session (e.g. codex makes ~/.codex read-only), that harness's
    /// files are unwritable here, but the next launch re-syncs them anyway.
    /// </summary>
    private static void SyncAll()
    {
        var plan = SyncPlan.BuildAndSeedBuiltInSkills();
        foreach (var harness in Harness.All)
        {
            try
            {
                SyncEngine.Sync(harness, plan);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(
                    $"warning: [{harness.Name}] sync failed ({e.Message}) — it will catch up on its next launch or 'llm-contexter sync'");
            }
        }
    }
}
