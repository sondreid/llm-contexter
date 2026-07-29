using LlmContexter.Harnesses;
using LlmContexter.Store;

namespace LlmContexter.Sessions;

/// <summary>
/// `llm-contexter sessions handoff ...` — registers a briefing for another
/// harness and prints the launch line. It never starts a process: an agent
/// spawning an interactive TUI from inside a tool call gets one with no
/// terminal, so the human runs the launch.
///
/// The first argument is either a reserved subcommand or a harness name. That
/// is unambiguous because harnesses are a closed set — unlike `project &lt;name&gt;`,
/// where any string is a valid name.
/// </summary>
public static class HandoffCommand
{
    private const string UsageText =
        "usage: llm-contexter sessions handoff <harness> [--desc <text>] [--from <id>] [--file <path>]  (briefing on stdin)\n" +
        "       llm-contexter sessions handoff list | rm <id> | prune [--days <n>]";

    public static int Run(string[] rest) => rest.ElementAtOrDefault(0) switch
    {
        null => throw new ContexterError(UsageText),
        "list" => List(),
        "rm" => Remove(rest.ElementAtOrDefault(1)
            ?? throw new ContexterError("usage: llm-contexter sessions handoff rm <id>")),
        "prune" => Prune(rest[1..]),
        _ => Create(rest),
    };

    private static int Create(string[] rest)
    {
        var harness = Harness.Resolve(rest[0]);
        string? desc = null, from = null, file = null;
        for (var i = 1; i < rest.Length; i++)
        {
            switch (rest[i])
            {
                case "--desc": desc = ArgValue(rest, ref i); break;
                case "--from": from = ArgValue(rest, ref i); break;
                case "--file": file = ArgValue(rest, ref i); break;
                default:
                    throw new ContexterError($"unexpected argument '{rest[i]}'\n{UsageText}");
            }
        }

        from ??= Environment.GetEnvironmentVariable("LLM_CONTEXTER_REGISTRY_SESSION");
        var source = from is null ? null : new SessionStore().Get(from)?.Id;

        var (body, author) = ReadBody(file, from);
        var handoff = new HandoffStore().Save(harness.Name, source, author, desc, body);

        Console.Error.WriteLine($"registered handoff {handoff.Id} ({author} briefing -> {harness.Name})");
        Console.Error.WriteLine($"launch it with:  llm-contexter {harness.Name} handoff=last");
        Console.WriteLine(handoff.File);
        return 0;
    }

    /// <summary>
    /// Briefing from --file, else stdin, else the transcript of --from. An
    /// agent-written briefing beats a transcript dump, so the render is a
    /// fallback, not the default.
    /// </summary>
    private static (string Body, string Author) ReadBody(string? file, string? from)
    {
        if (file is not null)
        {
            if (!File.Exists(file))
            {
                throw new ContexterError($"no such file: {file}");
            }
            return (File.ReadAllText(file), "agent");
        }
        if (Console.IsInputRedirected)
        {
            var stdin = Console.In.ReadToEnd();
            if (!string.IsNullOrWhiteSpace(stdin))
            {
                return (stdin, "agent");
            }
        }
        if (from is not null)
        {
            var session = new SessionStore().Get(from)
                ?? throw new ContexterError($"no session '{from}' — see: llm-contexter sessions list");
            if (session.TranscriptPath is not null && File.Exists(session.TranscriptPath))
            {
                return (TranscriptRenderer.Render(session.TranscriptPath), "transcript");
            }
        }
        throw new ContexterError(
            "no briefing to register — write one on stdin (or --file), or pass --from <id> "
            + "for a session whose transcript can be rendered instead");
    }

    private static int List()
    {
        var handoffs = new HandoffStore().List();
        if (handoffs.Count == 0)
        {
            Console.WriteLine($"no handoffs — register one with 'llm-contexter sessions handoff <harness>' ({Paths.HandoffsDir})");
            return 0;
        }
        Console.WriteLine($"  {"id",-20} {"target",-8} {"author",-11} {"state",-9} description");
        foreach (var h in handoffs)
        {
            var state = h.Consumed is null ? "pending" : "consumed";
            Console.WriteLine($"  {h.Id,-20} {h.Target,-8} {h.Author,-11} {state,-9} {h.Description ?? ""}");
        }
        return 0;
    }

    private static int Remove(string id)
    {
        new HandoffStore().Delete(id);
        Console.Error.WriteLine($"removed handoff '{id}'");
        return 0;
    }

    private static int Prune(string[] rest)
    {
        var days = 30;
        var idx = Array.IndexOf(rest, "--days");
        if (idx >= 0 && (idx + 1 >= rest.Length || !int.TryParse(rest[idx + 1], out days) || days < 0))
        {
            throw new ContexterError("usage: llm-contexter sessions handoff prune [--days <n>]");
        }
        var pruned = new HandoffStore().Prune(DateTime.UtcNow.AddDays(-days));
        Console.WriteLine($"pruned {pruned} consumed handoff(s) older than {days} day(s)");
        return 0;
    }

    private static string ArgValue(string[] rest, ref int i)
    {
        if (i + 1 >= rest.Length)
        {
            throw new ContexterError($"flag '{rest[i]}' needs a value\n{UsageText}");
        }
        return rest[++i];
    }
}
