using System.ComponentModel;
using System.Diagnostics;

namespace LlmContexter;

/// <summary>
/// Runs a child CLI with stdio inherited and waits for it. Ctrl+C is suppressed
/// in this process so the signal reaches the child's TUI without killing the
/// wrapper mid-wait (.NET cannot execvp-replace itself).
/// </summary>
internal static class ChildProcess
{
    /// <summary>
    /// Starts <paramref name="argv"/> and waits, returning its exit code.
    /// <paramref name="env"/> is added to the child's environment — the child's
    /// argv is never touched (Invariant #3).
    /// </summary>
    public static int Run(string[] argv, string? workingDirectory = null, string? notFoundHint = null,
        IReadOnlyDictionary<string, string>? env = null)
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
            process.WaitForExit();
            return process.ExitCode;
        }
        catch (Win32Exception)
        {
            throw new ContexterError($"'{argv[0]}' not found on PATH{notFoundHint}");
        }
    }

    /// <summary>
    /// True if a process with this id is still running. With
    /// <paramref name="startedBeforeUtc"/>, a process that started after that
    /// instant is a reused pid, not ours, and reads as dead — as does one whose
    /// start time cannot be read (another user's process; we never started it).
    /// Lives here rather than in Agents/ so the sessions path can check liveness
    /// without pulling in the SQLite namespace (Invariant #4).
    /// </summary>
    public static bool IsAlive(int pid, DateTime? startedBeforeUtc = null)
    {
        try
        {
            var process = Process.GetProcessById(pid);
            if (process.HasExited)
            {
                return false;
            }
            return startedBeforeUtc is null || StartedBefore(process, startedBeforeUtc.Value);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static bool StartedBefore(Process process, DateTime limitUtc)
    {
        try
        {
            return process.StartTime.ToUniversalTime() <= limitUtc.AddMinutes(1);
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception)
        {
            return false;
        }
    }
}
