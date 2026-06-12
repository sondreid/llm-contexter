namespace LlmContexter.Store;

public static class Markdown
{
    /// <summary>Returns the document body with a leading YAML frontmatter block removed.</summary>
    public static string StripFrontmatter(string text)
    {
        if (!text.StartsWith("---")) return text;
        var lines = text.Replace("\r\n", "\n").Split('\n');
        for (var i = 1; i < lines.Length; i++)
        {
            if (lines[i].TrimEnd() == "---")
                return string.Join('\n', lines[(i + 1)..]).TrimStart('\n');
        }
        return text;
    }

    /// <summary>Cheap single-line frontmatter lookup (good enough for description: lines).</summary>
    public static string? ReadFrontmatterValue(string file, string key)
    {
        if (!File.Exists(file)) return null;
        var inBlock = false;
        foreach (var line in File.ReadLines(file))
        {
            if (line.TrimEnd() == "---")
            {
                if (inBlock) return null;
                inBlock = true;
                continue;
            }
            if (inBlock && line.StartsWith(key + ":"))
                return line[(key.Length + 1)..].Trim();
        }
        return null;
    }
}
