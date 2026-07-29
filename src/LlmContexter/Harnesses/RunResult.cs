namespace LlmContexter.Harnesses;

public sealed record RunResult(int ExitCode, string? HarnessSessionId, string? FinalResult,
    IReadOnlyList<string>? DenialDetails = null)
{
    /// <summary>Tool calls the CLI denied during the run — model tools, not harnesses.</summary>
    public int Denials => DenialDetails?.Count ?? 0;
}

/// <summary>Router runs get clamped (no tools needed); task runs get delegation pre-approved.</summary>
public enum RunKind { Router, Task }
