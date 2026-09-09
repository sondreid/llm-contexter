using System.Text.Json;

namespace LlmContexter;

/// <summary>
/// Newline-delimited JSON as the harnesses emit it: the root element of every
/// line that parses as an object. Blank lines, non-JSON lines and malformed
/// lines are skipped, so a partial write never aborts the read.
/// </summary>
internal static class Jsonl
{
    public static IEnumerable<JsonElement> Read(string path) => Elements(File.ReadLines(path));

    public static IEnumerable<JsonElement> Read(TextReader reader) => Elements(Lines(reader));

    private static IEnumerable<string> Lines(TextReader reader)
    {
        while (reader.ReadLine() is { } line)
        {
            yield return line;
        }
    }

    private static IEnumerable<JsonElement> Elements(IEnumerable<string> lines)
    {
        foreach (var line in lines)
        {
            if (line.Length == 0 || line[0] != '{')
            {
                continue;
            }
            JsonElement root;
            try
            {
                using var doc = JsonDocument.Parse(line);
                root = doc.RootElement.Clone();
            }
            catch (JsonException)
            {
                continue;
            }
            yield return root;
        }
    }
}
