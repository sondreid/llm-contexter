using System.ComponentModel;
using System.Diagnostics;

namespace LlmContexter;

/// <summary>
/// Runs a child CLI with stdio inherited and waits for it. Ctrl+C is suppressed
/// in this process so the signal reaches the child's TUI without killing the
/// wrapper mid-wait (.NET cannot execvp-replace itself).
/// </summary>
public static class ChildProcess
{
    /// <summary>
    /// Starts <paramref name="argv"/> and waits, returning its exit code.
    /// <paramref name="env"/> is added to the child's environment — the child's
    /// argv is never touched (Invariant #3). <paramref name="onStarted"/> fires
    /// once the process exists and before the wait, so callers can record a pid
    /// or claim a resource at session *start* rather than at session end.
    /// </summary>
    public static int Run(string[] argv, string? workingDirectory = null, string? notFoundHint = null,
        IReadOnlyDictionary<string, string>? env = null, Action<Process>? onStarted = null)
    {
        var psi = new ProcessStartInfo(argv[0]) { UseShellExecute = false };
        if (workingDirectory is not null && Directory.Exists(workingDirectory))
        {
            psi.WorkingDirectory = workingDirectory;
        }
        foreach (var arg in argv[1..])
        {
            psi.ArgumentList.Add(arg);
        }
        if (env is not null)
        {
            foreach (var (key, value) in env)
            {
                psi.Environment[key] = value;
            }
        }

        Console.CancelKeyPress += (_, e) => e.Cancel = true;
        try
        {
            using var process = Process.Start(psi)
                ?? throw new ContexterError($"failed to start '{argv[0]}'");
            if (onStarted is not null)
            {
                // The child is already running; a throwing callback must not take it down.
                try
                {
                    onStarted(process);
                }
                catch (Exception e)
                {
                    Console.Error.WriteLine($"warning: post-start bookkeeping failed ({e.Message}) — the CLI itself was unaffected");
                }
            }
            process.WaitForExit();
            return process.ExitCode;
        }
        catch (Win32Exception)
        {
            throw new ContexterError($"'{argv[0]}' not found on PATH{notFoundHint}");
        }
    }

    /// <summary>
    /// True if a process with this id is still running. Lives here rather than in
    /// Agents/ so the sessions path can check liveness without pulling in the
    /// SQLite namespace (Invariant #4).
    /// </summary>
    public static bool IsAlive(int pid)
    {
        try
        {
            return !Process.GetProcessById(pid).HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
