using LlmContexter.Harnesses;
using LlmContexter.Store;
using LlmContexter.Sync;

namespace LlmContexter.Memories;

/// <summary>
/// `llm-contexter memory ...` — the CLI surface the memory skill teaches every
/// wrapped model to call. Mutating commands (save/rm) re-sync all harnesses so a
/// memory created from one harness is immediately visible in the others.
/// </summary>
public static class MemoryCommand
{
    private const string UsageText =
        "usage: llm-contexter memory list [--all] | search <query> | show <name>\n" +
        "       llm-contexter memory save <name> [--desc <text>] [--project <repo>] [--file <path>]  (body on stdin unless --file)\n" +
        "       llm-contexter memory rm <name> | path\n" +
        "       llm-contexter memory sessions list | sessions prune [--days <n>]";

    public static int Run(string[] rest)
    {
        var store = new MemoryStore();
        return rest.ElementAtOrDefault(0) switch
        {
            "list" or null => CmdList(store, all: rest.Contains("--all")),
            "search" => CmdSearch(store, rest.ElementAtOrDefault(1)
                ?? throw new ContexterError("usage: llm-contexter memory search <query>")),
            "show" => CmdShow(store, rest.ElementAtOrDefault(1)
                ?? throw new ContexterError("usage: llm-contexter memory show <name>")),
            "save" => CmdSave(store, rest[1..]),
            "rm" => CmdRm(store, rest.ElementAtOrDefault(1)
                ?? throw new ContexterError("usage: llm-contexter memory rm <name>")),
            "path" => CmdPath(),
            "sessions" => CmdSessions(rest[1..]),
            _ => throw new ContexterError(UsageText),
        };
    }

    private static int CmdList(MemoryStore store, bool all)
    {
        var repo = MemoryStore.CurrentRepoName();
        var memories = store.List();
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

    private static int CmdSearch(MemoryStore store, string query)
    {
        var matches = store.Search(query);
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

    private static int CmdShow(MemoryStore store, string name)
    {
        var memory = store.Get(name)
            ?? throw new ContexterError($"no memory named '{name}' — see 'llm-contexter memory list'");
        Console.WriteLine(store.LoadBody(memory));
        return 0;
    }

    private static int CmdSave(MemoryStore store, string[] rest)
    {
        string? name = null, desc = null, project = null, file = null;
        for (var i = 0; i < rest.Length; i++)
        {
            switch (rest[i])
            {
                case "--desc": desc = ArgValue(rest, ref i); break;
                case "--project": project = ArgValue(rest, ref i); break;
                case "--file": file = ArgValue(rest, ref i); break;
                case "--global": break; // the default; accepted for symmetry
                case var flag when flag.StartsWith('-'):
                    throw new ContexterError($"unknown flag '{flag}'\n{UsageText}");
                default:
                    if (name is not null)
                    {
                        throw new ContexterError(UsageText);
                    }
                    name = rest[i];
                    break;
            }
        }
        if (name is null)
        {
            throw new ContexterError(UsageText);
        }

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

        var scope = project is null ? null : $"project:{project}";
        var saved = store.Save(name, body, desc, scope);
        Console.Error.WriteLine($"saved memory '{saved.Name}' ({saved.Scope}) — syncing every harness");
        SyncAll();
        Console.WriteLine(saved.File);
        return 0;
    }

    private static int CmdRm(MemoryStore store, string name)
    {
        store.Delete(name);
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
                var days = 30;
                var idx = Array.IndexOf(rest, "--days");
                if (idx >= 0)
                {
                    if (idx + 1 >= rest.Length || !int.TryParse(rest[idx + 1], out days) || days < 0)
                    {
                        throw new ContexterError("usage: llm-contexter memory sessions prune [--days <n>]");
                    }
                }
                var pruned = SessionCapture.Prune(DateTime.UtcNow.AddDays(-days));
                Console.WriteLine($"pruned {pruned} captured session(s) older than {days} day(s)");
                return 0;

            default:
                throw new ContexterError("usage: llm-contexter memory sessions list | sessions prune [--days <n>]");
        }
    }

    private static string Shorten(string id) => id.Length <= 44 ? id : id[..20] + "…" + id[^20..];

    private static string ArgValue(string[] rest, ref int i)
    {
        if (i + 1 >= rest.Length)
        {
            throw new ContexterError($"flag '{rest[i]}' needs a value\n{UsageText}");
        }
        return rest[++i];
    }

    /// <summary>
    /// A memory changed — push the new index (and the skill, on first run) to
    /// every harness. Best-effort per harness: when save runs from inside a
    /// sandboxed session (e.g. codex makes ~/.codex read-only), that harness's
    /// files are unwritable here, but the next launch re-syncs them anyway.
    /// </summary>
    private static void SyncAll()
    {
        var plan = SyncPlan.Build(new CanonicalStore());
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
