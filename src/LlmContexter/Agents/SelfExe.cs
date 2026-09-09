namespace LlmContexter.Agents;

internal static class SelfExe
{
    /// <summary>
    /// The exact way to invoke this llm-contexter again. Models are given this
    /// verbatim (and it is permission-allowed verbatim) — otherwise they
    /// reconstruct the call from repo context (e.g. `dotnet run --project ...`)
    /// and get denied.
    /// </summary>
    public static string Path => Environment.ProcessPath ?? "llm-contexter";
}
