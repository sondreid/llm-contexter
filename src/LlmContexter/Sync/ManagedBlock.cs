namespace LlmContexter.Sync;

/// <summary>
/// Synced content is written into each target file (CLAUDE.md, AGENTS.md, ...)
/// between marker comments, so anything the user wrote by hand in the same
/// file is left untouched on every sync.
/// </summary>
public static class ManagedBlock
{
    // Matching is tolerant: any begin marker line is recognized regardless of
    // the trailing hint text, so the hint can evolve without orphaning blocks.
    public const string BeginPrefix = "<!-- llm-contexter:begin";
    public const string Begin = "<!-- llm-contexter:begin (managed by llm-contexter — edit the canonical copy, not this block) -->";
    public const string End = "<!-- llm-contexter:end -->";

    public static string Upsert(string? existing, string content)
    {
        var block = $"{Begin}\n{content.Trim()}\n{End}";
        if (string.IsNullOrWhiteSpace(existing))
        {
            return block + "\n";
        }

        var (before, after, found) = Split(existing);
        return found
            ? $"{before}{block}{after}"
            : existing.TrimEnd() + "\n\n" + block + "\n";
    }

    /// <summary>Returns the file content with the managed block removed (for import).</summary>
    public static string Strip(string existing)
    {
        var (before, after, found) = Split(existing);
        return found ? before + after.TrimStart('\n') : existing;
    }

    /// <summary>Returns the content inside the managed block, or null if absent.</summary>
    public static string? Extract(string existing)
    {
        var (begin, end) = Find(existing);
        if (begin < 0)
        {
            return null;
        }
        var bodyStart = existing.IndexOf("-->", begin, StringComparison.Ordinal) + 3;
        return existing[bodyStart..end].Trim();
    }

    private static (string Before, string After, bool Found) Split(string existing)
    {
        var (begin, end) = Find(existing);
        if (begin < 0)
        {
            return (existing, "", false);
        }
        return (existing[..begin], existing[(end + End.Length)..], true);
    }

    private static (int Begin, int End) Find(string existing)
    {
        var begin = existing.IndexOf(BeginPrefix, StringComparison.Ordinal);
        var end = existing.IndexOf(End, StringComparison.Ordinal);
        return begin >= 0 && end > begin ? (begin, end) : (-1, -1);
    }
}
