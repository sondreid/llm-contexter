using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using LlmContexter.Adapters;
using LlmContexter.Agents.Runners;
using LlmContexter.Store;

namespace LlmContexter.Sessions;

/// <summary>
/// `llm-contexter sessions ...` — the unified session registry. Lists every
/// tracked session (interactive launches and agent runs), and resumes them:
/// natively when the same tool recorded a session id, otherwise by replaying
/// the stored transcript as an opening prompt. Over-cap transcripts abort —
/// no summarization.
/// </summary>
public static class SessionCommand
{
    private const string ReplayCapEnv = "LLM_CONTEXTER_REPLAY_MAX_BYTES";
    private const int DefaultReplayCapBytes = 200_000;

    public static int Run(string[] rest, ToolAdapter[] adapters) => rest.ElementAtOrDefault(0) switch
    {
        "list" or null => List(),
        "show" => Show(RequireId(rest.ElementAtOrDefault(1))),
        "resume" => Resume(rest[1..], adapters),
        _ => throw new ContexterError("usage: llm-contexter sessions list|show <id>|resume <id> [--tool <tool>]"),
    };

    private static int List()
    {
        var sessions = new SessionStore().List();
        if (sessions.Count == 0)
        {
            Console.WriteLine($"no sessions yet — launch a tool through llm-contexter to record one ({Paths.SessionsDir})");
            return 0;
        }
        Console.WriteLine($"  {"id",-20} {"tool",-7} {"kind",-11} {"status",-8} {"model",-24} {"resume",-7} where");
        foreach (var s in sessions)
        {
            var where = s.Project is not null ? $"project:{s.Project}" : s.Cwd;
            Console.WriteLine($"  {s.Id,-20} {s.Tool,-7} {s.Kind,-11} {s.Status,-8} {s.Model ?? "-",-24} {ResumeTier(s),-7} {where}");
        }
        return 0;
    }

    private static int Show(string id)
    {
        var s = Find(id);
        Console.WriteLine($"session:    {s.Id} ({s.Kind}{(s.Parent is null ? "" : $", parent {s.Parent}")})");
        Console.WriteLine($"tool:       {s.Tool}{(s.Model is null ? "" : $":{s.Model}")}");
        Console.WriteLine($"status:     {s.Status}");
        Console.WriteLine($"cwd:        {s.Cwd}");
        if (s.Project is not null)
        {
            Console.WriteLine($"project:    {s.Project}");
        }
        Console.WriteLine($"created:    {s.CreatedUtc:yyyy-MM-dd HH:mm:ss} utc{(s.EndedUtc is null ? "" : $"   ended: {s.EndedUtc:yyyy-MM-dd HH:mm:ss} utc")}");
        Console.WriteLine($"native sid: {s.NativeSessionId ?? "(none — replay only)"}");
        Console.WriteLine($"transcript: {s.TranscriptPath ?? "(none captured)"}");
        Console.WriteLine($"resume:     {(ResumeTier(s) == "-" ? "unavailable" : $"llm-contexter sessions resume {s.Id} ({ResumeTier(s)})")}");
        return 0;
    }

    private static int Resume(string[] rest, ToolAdapter[] adapters)
    {
        var (id, toolOverride) = ParseResumeArgs(rest);
        var s = Find(id);
        var targetTool = toolOverride ?? s.Tool;
        var adapter = adapters.FirstOrDefault(a => a.Name == targetTool)
            ?? throw new ContexterError($"unknown tool '{targetTool}' (expected one of: {string.Join(", ", adapters.Select(a => a.Name))})");

        if (targetTool == s.Tool && s.NativeSessionId is not null && TryNativeResumeCommand(s.Tool, s.NativeSessionId) is { } argv)
        {
            Console.WriteLine($"[sessions] resumed {s.Id} natively: {string.Join(' ', argv)}");
            return RunInteractive(argv, s.Cwd);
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
        var replayArgv = new[] { adapter.Executable }.Concat(adapter.ReplayArgs(primer)).ToArray();
        Console.WriteLine($"[sessions] replayed {s.Id} into {targetTool} ({bytes} bytes of transcript as opening prompt — lossy)");
        return RunInteractive(replayArgv, s.Cwd);
    }

    private static (string Id, string? Tool) ParseResumeArgs(string[] rest)
    {
        string? id = null, tool = null;
        for (var i = 0; i < rest.Length; i++)
        {
            if (rest[i] == "--tool" && i + 1 < rest.Length)
            {
                tool = rest[++i];
            }
            else
            {
                id ??= rest[i];
            }
        }
        return (RequireId(id), tool);
    }

    private static string RequireId(string? id) =>
        id ?? throw new ContexterError("expected a session id — see: llm-contexter sessions list");

    private static Session Find(string id) =>
        new SessionStore().Get(id)
            ?? throw new ContexterError($"no session '{id}' — see: llm-contexter sessions list");

    private static string ResumeTier(Session s)
    {
        if (s.NativeSessionId is not null && TryNativeResumeCommand(s.Tool, s.NativeSessionId) is not null)
        {
            return "native";
        }
        return s.TranscriptPath is not null && File.Exists(s.TranscriptPath) ? "replay" : "-";
    }

    private static string[]? TryNativeResumeCommand(string tool, string nativeSessionId)
    {
        try
        {
            return AgentRunner.For(tool).ResumeCommand(nativeSessionId);
        }
        catch (ContexterError)
        {
            return null;
        }
    }

    private static int RunInteractive(string[] argv, string cwd)
    {
        var psi = new ProcessStartInfo(argv[0]) { UseShellExecute = false };
        if (Directory.Exists(cwd))
        {
            psi.WorkingDirectory = cwd;
        }
        foreach (var a in argv[1..])
        {
            psi.ArgumentList.Add(a);
        }
        Console.CancelKeyPress += (_, e) => e.Cancel = true;
        try
        {
            using var process = Process.Start(psi)
                ?? throw new ContexterError($"failed to start '{argv[0]}'");
            process.WaitForExit();
            return process.ExitCode;
        }
        catch (Win32Exception)
        {
            throw new ContexterError($"'{argv[0]}' not found on PATH");
        }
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
