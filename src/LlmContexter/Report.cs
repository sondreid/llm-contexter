namespace LlmContexter;

/// <summary>
/// The one place library code (Sync/, Store/, Harnesses/, Memories/) writes
/// progress and warnings. Everything goes to stderr so stdout stays the
/// command's data — a path, a transcript, a model's result — for callers and
/// models that parse it.
/// </summary>
internal static class Report
{
    public static void Note(string message) => Console.Error.WriteLine(message);
}
