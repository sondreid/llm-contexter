namespace LlmContexter.Store;

internal static class Markdown
{
    /// <summary>Returns the document body with a leading YAML frontmatter block removed.</summary>
    public static string StripFrontmatter(string text)
    {
        if (!text.StartsWith("---"))
        {
            return text;
        }
        var lines = text.Replace("\r\n", "\n").Split('\n');
        for (var i = 1; i < lines.Length; i++)
        {
            if (lines[i].TrimEnd() == "---")
            {
                return string.Join('\n', lines[(i + 1)..]).TrimStart('\n');
            }
        }
        return text;
    }

    /// <summary>
    /// Frontmatter key/value pairs, read in a single pass. Cheap line scanning,
    /// not a YAML parser: flat `key: value` lines only, first colon splits.
    /// </summary>
    public static Dictionary<string, string> ReadFrontmatter(string file)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!File.Exists(file))
        {
            return values;
        }
        var inBlock = false;
        foreach (var line in File.ReadLines(file))
        {
            if (line.TrimEnd() == "---")
            {
                if (inBlock)
                {
                    break;
                }
                inBlock = true;
                continue;
            }
            if (!inBlock)
            {
                continue;
            }
            var colon = line.IndexOf(':');
            if (colon > 0)
            {
                values[line[..colon].Trim()] = line[(colon + 1)..].Trim();
            }
        }
        return values;
    }
}
