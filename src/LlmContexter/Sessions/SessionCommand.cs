using System.Text;
using LlmContexter.Harnesses;
using LlmContexter.Store;

namespace LlmContexter.Sessions;

/// <summary>
/// `llm-contexter sessions ...` — the unified session registry. Lists every
/// tracked session (interactive launches and agent runs), and resumes them:
/// natively when the same harness recorded a session id, otherwise by replaying
/// the stored transcript as an opening prompt. `--fresh` forces the replay path
/// into a new tracked continuation. Over-cap transcripts abort — no summarization.
/// </summary>
internal static class SessionCommand
{
    /// <summary>The one place `sessions` syntax is written: thrown on a usage error, and composed into the top-level help.</summary>
    internal const string Syntax =
        """
          sessions list [--all]                   tracked sessions, newest first
          sessions active                         live sessions: where they run, activity, native id
          sessions show <id>                      one session's metadata
          sessions readout <id> [--tail <n>]      print its conversation, running or finished
          sessions resume <id> [--harness <name>] [--fresh] [--tail <n>]
                                                  native resume, else transcript replay
        """;

    private const string UsageText = "usage:\n" + Syntax;

    private const string ReplayCapEnv = "LLM_CONTEXTER_REPLAY_MAX_BYTES";
    private const int DefaultReplayCapBytes = 200_000;

    private const int DefaultListLimit = 20;

    public static int Run(string[] rest) => rest.ElementAtOrDefault(0) switch
    {
        "list" or null => List(all: rest.Contains("--all")),
        "active" => Active(),
        "show" => Show(Args.Parse(rest[1..], UsageText, Array.Empty<string>(), Array.Empty<string>()).One(UsageText)),
        "readout" => Readout(Args.Parse(rest[1..], UsageText, new[] { "--tail" }, Array.Empty<string>())),
        "resume" => Resume(Args.Parse(rest[1..], UsageText, new[] { "--harness", "--tail" }, new[] { "--fresh" })),
        _ => throw new ContexterError(UsageText),
    };

    private static int List(bool all)
    {
        var sessions = SessionStore.List();
        if (sessions.Count == 0)
        {
            Console.WriteLine($"no sessions yet — launch a harness through llm-contexter to record one ({Paths.SessionsDir})");
            return 0;
        }
        var shown = all ? sessions : sessions.Take(DefaultListLimit).ToList();
        Console.WriteLine($"  {"id",-20} {"harness",-8} {"kind",-11} {"status",-8} {"model",-24} {"resume",-7} where");
        foreach (var s in shown)
        {
            Console.WriteLine($"  {s.Id,-20} {s.Harness,-8} {s.Kind,-11} {EffectiveStatus(s),-8} {s.Model ?? "-",-24} {ResumeTier(s),-7} {ProjectOrCwd(s)}");
        }
        var hidden = sessions.Count - shown.Count;
        if (hidden > 0)
        {
            Console.WriteLine($"  ({hidden} older session(s) — use --all)");
        }
        return 0;
    }

    /// <summary>
    /// Sessions whose wrapper process is alive right now, cross-referenced with
    /// the transcript the harness is writing for them: when it was last written
    /// and which native session id it carries. Records marked running whose
    /// wrapper is gone are counted, not listed.
    /// </summary>
    private static int Active()
    {
        var running = SessionStore.List().Where(s => s.Status == SessionStatus.Running).ToList();
        var live = running.Where(IsLive).ToList();
        if (live.Count == 0)
        {
            Console.WriteLine("no active sessions");
        }
        else
        {
            Console.WriteLine($"  {"id",-20} {"harness",-8} {"kind",-11} {"pid",-6} {"started",-7} {"activity",-8} {"native sid",-36} where");
        }
        foreach (var s in live)
        {
            var harness = KnownHarness(s.Harness);
            var transcript = harness?.FindLiveTranscript(s.Cwd, s.CreatedUtc);
            var activity = transcript is null ? "-" : Age(File.GetLastWriteTimeUtc(transcript));
            var sid = transcript is null ? null : harness?.TryExtractSessionId(transcript);
            Console.WriteLine($"  {s.Id,-20} {s.Harness,-8} {s.Kind,-11} {s.Pid,-6} {Age(s.CreatedUtc),-7} {activity,-8} {sid ?? "-",-36} {ProjectOrCwd(s)}");
        }
        var stale = running.Count - live.Count;
        if (stale > 0)
        {
            Console.WriteLine($"  ({stale} stale record(s) still marked running whose wrapper is gone — sessions list shows them as stale)");
        }
        return 0;
    }

    private static int Readout(Args args)
    {
        var tail = args.Int("--tail", min: 1);
        var s = RequireSession(args.One(UsageText));
        var (path, isLive) = ResolveTranscript(s);
        var turns = TranscriptRenderer.Turns(path);
        var selected = tail is int n2 ? turns.TakeLast(n2).ToList() : turns;

        var note = isLive ? ", still running — it may grow while you read" : "";
        if (selected.Count < turns.Count)
        {
            Console.Error.WriteLine($"[sessions] last {selected.Count} of {turns.Count} turns from {s.Id} ({s.Harness}{note})");
        }
        else if (isLive)
        {
            Console.Error.WriteLine($"[sessions] reading the live transcript of {s.Id} ({s.Harness}{note})");
        }
        Console.WriteLine(TranscriptRenderer.Format(selected));
        return 0;
    }

    private static int Show(string id)
    {
        var s = RequireSession(id);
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
        Console.WriteLine($"transcript: {s.TranscriptPath ?? "(none recorded)"}");
        Console.WriteLine($"resume:     {(tier == "-" ? "unavailable" : $"llm-contexter sessions resume {s.Id} ({tier})")}");
        return 0;
    }

    /// <summary>
    /// Continues a session, natively where that is possible and otherwise by
    /// replaying its transcript into a fresh tracked session. Replay resolves the
    /// transcript exactly as readout does, so a session that is still running can
    /// be handed to another harness without quitting it first.
    /// </summary>
    private static int Resume(Args args)
    {
        var s = RequireSession(args.One(UsageText));
        var harnessOverride = args.Value("--harness");
        var tail = args.Int("--tail", min: 1);
        var fresh = args.Has("--fresh");
        var targetName = harnessOverride ?? s.Harness;
        var harness = Harness.Resolve(targetName);

        if (!fresh && targetName == s.Harness && s.NativeSessionId is not null
            && harness.ResumeCommand(s.NativeSessionId) is { } argv)
        {
            if (tail is not null)
            {
                throw new ContexterError("--tail requires --fresh when the session can be resumed natively");
            }
            Console.WriteLine($"[sessions] resumed {s.Id} natively: {string.Join(' ', argv)}");
            return ChildProcess.Run(argv, s.Cwd);
        }

        var (path, isLive) = ResolveTranscript(s);
        var turns = TranscriptRenderer.Turns(path);
        var selected = tail is int n ? turns.TakeLast(n).ToList() : turns;
        var rendered = TranscriptRenderer.Format(selected);

        var bytes = Encoding.UTF8.GetByteCount(rendered);
        var cap = ReplayCapBytes();
        if (bytes > cap)
        {
            throw new ContexterError(
                $"transcript renders to {bytes} bytes, over the replay cap of {cap} — replay never "
                + $"summarizes. Narrow it with --tail <n> ({turns.Count} turns available), or raise {ReplayCapEnv}.");
        }

        var scope = selected.Count < turns.Count ? $"last {selected.Count} of {turns.Count} turns" : $"{bytes} bytes";
        var live = isLive ? ", still running" : "";
        var primer = $"Here is the prior conversation, continue from here:\n\n{rendered}";
        Console.WriteLine($"[sessions] replaying {s.Id}{live} into a fresh {targetName} session ({scope} as opening prompt — lossy)");
        return Program.LaunchHarness(harness, harness.ReplayArgs(primer), s.Cwd, s.Project,
            parent: s.Id, kind: SessionKind.Continuation);
    }

    private static string ProjectOrCwd(Session s) => s.Project is not null ? $"project:{s.Project}" : s.Cwd;

    private static string Age(DateTime utc)
    {
        var span = DateTime.UtcNow - utc;
        if (span < TimeSpan.FromMinutes(1))
        {
            return $"{Math.Max(0, (int)span.TotalSeconds)}s";
        }
        if (span < TimeSpan.FromHours(1))
        {
            return $"{(int)span.TotalMinutes}m";
        }
        return span < TimeSpan.FromDays(1) ? $"{(int)span.TotalHours}h" : $"{(int)span.TotalDays}d";
    }

    private static Session RequireSession(string id) =>
        SessionStore.Get(id)
            ?? throw new ContexterError($"no session '{id}' — see: llm-contexter sessions list");

    /// <summary>
    /// The named harness, or null if it is not one we know. Listing must stay
    /// printable when a record names a harness that no longer exists, so this
    /// is used for display; <see cref="Resume"/> uses the throwing resolver.
    /// </summary>
    private static Harness? KnownHarness(string name) =>
        Harness.All.FirstOrDefault(h => h.Name == name);

    /// <summary>
    /// The transcript to read: the harness's own file recorded at exit, else —
    /// for a session that has not exited yet — the one it is writing live. The
    /// record is completed only after exec, so without this a running session
    /// could never be read, which is most of the point of reading one at all.
    /// The recorded file is the harness's, not a copy, so the harness's own
    /// cleanup can delete it.
    /// </summary>
    private static (string Path, bool IsLive) ResolveTranscript(Session s)
    {
        if (s.TranscriptPath is not null && File.Exists(s.TranscriptPath))
        {
            return (s.TranscriptPath, false);
        }
        if (s.Status != SessionStatus.Running)
        {
            throw new ContexterError(s.TranscriptPath is null
                ? $"session {s.Id} has no recorded transcript to read"
                : $"session {s.Id}'s transcript {s.TranscriptPath} no longer exists");
        }

        var harness = KnownHarness(s.Harness)
            ?? throw new ContexterError($"session {s.Id} names unknown harness '{s.Harness}'");
        if (harness.FindLiveTranscript(s.Cwd, s.CreatedUtc) is { } live)
        {
            return (live, true);
        }
        throw new ContexterError(
            $"session {s.Id} is still running and cannot be read live — no {s.Harness} transcript "
            + $"is attributable to {s.Cwd}, and guessing could return a different project's "
            + "conversation. Read it after the session exits.");
    }

    /// <summary>
    /// A running record whose wrapper is alive. The wrapper is resident for the
    /// whole session, so its death ends the session; a pid that now belongs to a
    /// process started after the session was registered has been reused and does
    /// not count. Display-only: read commands never rewrite the store.
    /// </summary>
    private static bool IsLive(Session s) =>
        s.Status == SessionStatus.Running && s.Pid is int pid && ChildProcess.IsAlive(pid, s.CreatedUtc);

    private static string EffectiveStatus(Session s) =>
        s.Status == SessionStatus.Running && !IsLive(s) ? SessionStatus.Stale : s.Status;

    private static string ResumeTier(Session s)
    {
        if (s.NativeSessionId is not null && KnownHarness(s.Harness)?.ResumeCommand(s.NativeSessionId) is not null)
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
