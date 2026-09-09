namespace LlmContexter.Sync;

/// <summary>
/// One doc file moving between a store project's docs/ and a repo's
/// .claude/docs/, in either direction. <see cref="Rel"/> is the path below the
/// source root with '/' separators.
/// </summary>
internal sealed record DocCopy(string Source, string Target, string Rel)
{
    public static List<DocCopy> Plan(string sourceDir, string targetDir)
    {
        if (!Directory.Exists(sourceDir))
        {
            return new List<DocCopy>();
        }
        return Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories)
            .Select(source => Path.GetRelativePath(sourceDir, source))
            .Select(rel => new DocCopy(
                Path.Combine(sourceDir, rel),
                Path.Combine(targetDir, rel),
                rel.Replace(Path.DirectorySeparatorChar, '/')))
            .ToList();
    }

    public void Copy()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Target)!);
        File.Copy(Source, Target, overwrite: true);
    }
}
