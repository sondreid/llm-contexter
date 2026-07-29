using System.Text;
using LlmContexter.Harnesses;
using LlmContexter.Store;

namespace LlmContexter.Sessions;

/// <summary>
/// `llm-contexter sessions ...` — the unified session registry. Lists every
/// tracked session (interactive launches and agent runs), and resumes them:
/// natively when the same harness recorded a session id, otherwise by replaying
/// the stored transcript as an opening prompt. Over-cap transcripts abort —
/// no summarization.
/// </summary>
public static class SessionCommand
{
    private const string ReplayCapEnv = "LLM_CONTEXTER_REPLAY_MAX_BYTES";
    private const int DefaultReplayCapBytes = 200_000;

    private const int DefaultListLimit = 20;

    private const string UsageText =
        "usage: llm-contexter sessions list [--all] | show <id> | readout <id> [--tail <n>]\n" +
        "       llm-contexter sessions resume <id> [--harness <name>]\n" +
        "       llm-contexter sessions handoff <harness> [--desc <text>] [--from <id>] [--file <path>]\n" +
        "       llm-contexter sessions handoff list | rm <id> | prune [--days <n>]";

    public static int Run(string[] rest) => rest.ElementAtOrDefault(0) switch
    {
        "list" or null => List(all: rest.Contains("--all")),
        "show" => Show(RequireId(rest.ElementAtOrDefault(1))),
        "readout" => Readout(rest[1..]),
        "resume" => Resume(rest[1..]),
        "handoff" => HandoffCommand.Run(rest[1..]),
        _ => throw new ContexterError(UsageText),
    };

    private static int List(bool all)
    {
        var sessions = new SessionStore().List();
        if (sessions.Count == 0)
        {
            Console.WriteLine($"no sessions yet — launch a harness through llm-contexter to record one ({Paths.SessionsDir})");
            return 0;
        }
        var shown = all ? sessions : sessions.Take(DefaultListLimit).ToList();
        Console.WriteLine($"  {"id",-20} {"harness",-8} {"kind",-11} {"status",-8} {"model",-24} {"resume",-7} where");
        foreach (var s in shown)
        {
            var where = s.Project is not null ? $"project:{s.Project}" : s.Cwd;
            Console.WriteLine($"  {s.Id,-20} {s.Harness,-8} {s.Kind,-11} {EffectiveStatus(s),-8} {s.Model ?? "-",-24} {ResumeTier(s),-7} {where}");
        }
        var hidden = sessions.Count - shown.Count;
        if (hidden > 0)
        {
            Console.WriteLine($"  ({hidden} older session(s) — use --all)");
        }
        return 0;
    }

    private static int Readout(string[] rest)
    {
        string? id = null;
        int? tail = null;
        for (var i = 0; i < rest.Length; i++)
        {
            if (rest[i] == "--tail")
            {
                if (i + 1 >= rest.Length || !int.TryParse(rest[++i], out var n) || n <= 0)
                {
                    throw new ContexterError("--tail needs a positive number of turns");
                }
                tail = n;
            }
            else
            {
                id ??= rest[i];
            }
        }

        var s = Find(RequireId(id));
        if (s.TranscriptPath is null || !File.Exists(s.TranscriptPath))
        {
            throw new ContexterError($"session {s.Id} has no captured transcript to read");
        }
        var turns = TranscriptRenderer.Turns(s.TranscriptPath);
        var selected = tail is int n2 ? turns.TakeLast(n2).ToList() : turns;
        if (selected.Count < turns.Count)
        {
            Console.Error.WriteLine($"[sessions] last {selected.Count} of {turns.Count} turns from {s.Id} ({s.Harness})");
        }
        Console.WriteLine(TranscriptRenderer.Format(selected));
        return 0;
    }

    private static int Show(string id)
    {
        var s = Find(id);
        var tier = ResumeTier(s);
        Console.WriteLine($"session:    {s.Id} ({s.Kind}{(s.Parent is null ? "" : $", parent {s.Parent}")})");
        Console.WriteLine($"harness:    {s.Harness}{(s.Model is null ? "" : $":{s.Model}")}");
        Console.WriteLine($"status:     {EffectiveStatus(s)}");
        Console.WriteLine($"cwd:        {s.Cwd}");
        if (s.Project is not null)
        {
            Console.WriteLine($"project:    {s.Project}");
        }
        Console.WriteLine($"created:    {s.CreatedUtc:yyyy-MM-dd HH:mm:ss} utc{(s.EndedUtc is null ? "" : $"   ended: {s.EndedUtc:yyyy-MM-dd HH:mm:ss} utc")}");
        Console.WriteLine($"native sid: {s.NativeSessionId ?? "(none — replay only)"}");
        Console.WriteLine($"transcript: {s.TranscriptPath ?? "(none captured)"}");
        Console.WriteLine($"resume:     {(tier == "-" ? "unavailable" : $"llm-contexter sessions resume {s.Id} ({tier})")}");
        return 0;
    }

    private static int Resume(string[] rest)
    {
        var (id, harnessOverride) = ParseResumeArgs(rest);
        var s = Find(id);
        var targetName = harnessOverride ?? s.Harness;
        var harness = Harness.Resolve(targetName);

        if (targetName == s.Harness && s.NativeSessionId is not null
            && harness.ResumeCommand(s.NativeSessionId) is { } argv)
        {
            Console.WriteLine($"[sessions] resumed {s.Id} natively: {string.Join(' ', argv)}");
            return ChildProcess.Run(argv, s.Cwd);
        }

        if (s.TranscriptPath is null || !File.Exists(s.TranscriptPath))
        {
            throw new ContexterError($"session {s.Id} cannot be resumed natively and has no stored transcript to replay");
        }
        var rendered = TranscriptRenderer.Render(s.TranscriptPath);
        var bytes = Encoding.UTF8.GetByteCount(rendered);
        var cap = ReplayCapBytes();
        if (bytes > cap)
        {
            throw new ContexterError(
                $"transcript renders to {bytes} bytes, over the replay cap of {cap} — "
                + $"replay aborts rather than summarize; raise {ReplayCapEnv} to override");
        }
        var primer = $"Here is the prior conversation, continue from here:\n\n{rendered}";
        var replayArgv = new[] { harness.Executable }.Concat(harness.ReplayArgs(primer)).ToArray();
        Console.WriteLine($"[sessions] replayed {s.Id} into {targetName} ({bytes} bytes of transcript as opening prompt — lossy)");
        return ChildProcess.Run(replayArgv, s.Cwd);
    }

    private static (string Id, string? Harness) ParseResumeArgs(string[] rest)
    {
        string? id = null, harness = null;
        for (var i = 0; i < rest.Length; i++)
        {
            if (rest[i] == "--harness" && i + 1 < rest.Length)
            {
                harness = rest[++i];
            }
            else
            {
                id ??= rest[i];
            }
        }
        return (RequireId(id), harness);
    }

    private static string RequireId(string? id) =>
        id ?? throw new ContexterError("expected a session id — see: llm-contexter sessions list");

    private static Session Find(string id) =>
        new SessionStore().Get(id)
            ?? throw new ContexterError($"no session '{id}' — see: llm-contexter sessions list");

    /// <summary>
    /// The named harness, or null if it is not one we know. Listing must stay
    /// printable when a record names a harness that no longer exists, so this
    /// is used for display; <see cref="Resume"/> uses the throwing resolver.
    /// </summary>
    private static Harness? Known(string name) =>
        Harness.All.FirstOrDefault(h => h.Name == name);

    /// <summary>
    /// A record still marked `running` whose wrapper process is gone reads as
    /// `stale` — the wrapper is resident for the whole session, so its death
    /// ends the session. Display-only: read commands never rewrite the store.
    /// </summary>
    private static string EffectiveStatus(Session s) =>
        s.Status == "running" && s.Pid is int pid && !ChildProcess.IsAlive(pid) ? "stale" : s.Status;

    private static string ResumeTier(Session s)
    {
        if (s.NativeSessionId is not null && Known(s.Harness)?.ResumeCommand(s.NativeSessionId) is not null)
        {
            return "native";
        }
        return s.TranscriptPath is not null && File.Exists(s.TranscriptPath) ? "replay" : "-";
    }

    private static int ReplayCapBytes()
    {
        var raw = Environment.GetEnvironmentVariable(ReplayCapEnv);
        if (raw is null)
        {
            return DefaultReplayCapBytes;
        }
        return int.TryParse(raw, out var cap) && cap > 0
            ? cap
            : throw new ContexterError($"{ReplayCapEnv} must be a positive integer (got '{raw}')");
    }
}
