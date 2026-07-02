using System.ComponentModel;
using System.Diagnostics;

namespace LlmContexter.Agents.Runners;

public sealed record RunResult(int ExitCode, string? ToolSessionId, string? FinalResult,
    IReadOnlyList<string>? DenialDetails = null)
{
    public int Denials => DenialDetails?.Count ?? 0;
}

public static class SelfExe
{
    /// <summary>
    /// The exact way to invoke this llm-contexter again. Models are given this
    /// verbatim (and it is permission-allowed verbatim) — otherwise they
    /// reconstruct the call from repo context (e.g. `dotnet run --project ...`)
    /// and get denied.
    /// </summary>
    public static string Path => Environment.ProcessPath ?? "llm-contexter";
}

/// <summary>Router runs get clamped (no tools needed); task runs get delegation pre-approved.</summary>
public enum RunKind { Router, Task }

/// <summary>
/// Per-CLI knowledge for running a model headless: how to pass the prompt,
/// model and system prompt; how to capture the tool's own session id (for
/// native resume) and the final message; how to stream progress.
/// </summary>
public abstract class AgentRunner
{
    public abstract string Tool { get; }

    /// <summary>
    /// Runs the model to completion. When quiet, nothing is streamed — only
    /// the RunResult is returned (router and sub-sessions). onStarted fires
    /// with the child pid as soon as the process is up.
    /// </summary>
    public abstract RunResult Run(RunKind kind, string model, string prompt, string? systemPrompt,
        string[]? extraArgs, IReadOnlyDictionary<string, string> env, Action<int> onStarted, bool quiet);

    /// <summary>Argv for an interactive resume of a finished/running session.</summary>
    public abstract string[] ResumeCommand(string toolSessionId);

    public static AgentRunner For(string tool) => tool switch
    {
        "claude" => new ClaudeRunner(),
        "codex" => new CodexRunner(),
        _ => throw new ContexterError($"no agent runner for tool '{tool}' (supported: claude, codex)"),
    };

    protected static Process StartProcess(string executable, IEnumerable<string> args,
        IReadOnlyDictionary<string, string> env, Action<int> onStarted, bool redirectStdout)
    {
        var psi = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            RedirectStandardOutput = redirectStdout,
        };
        foreach (var a in args)
            psi.ArgumentList.Add(a);
        foreach (var (key, value) in env)
            psi.Environment[key] = value;
        try
        {
            var process = Process.Start(psi)
                ?? throw new ContexterError($"failed to start '{executable}'");
            onStarted(process.Id);
            return process;
        }
        catch (Win32Exception)
        {
            throw new ContexterError($"'{executable}' not found on PATH");
        }
    }
}
