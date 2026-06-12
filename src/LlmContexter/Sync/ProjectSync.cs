using LlmContexter.Store;

namespace LlmContexter.Sync;

/// <summary>
/// Materializes a project doc set into a repo (store -> repo, one direction).
/// PROJECT.md becomes a managed block in each tool's project-level file;
/// docs/ is copied to .claude/docs/ and indexed from the block.
///
/// Per-tool project conventions (verified against each tool's docs):
///   claude  reads CLAUDE.md at the repo root
///   codex   reads AGENTS.md at the repo root
///   grok    reads .grok/GROK.md in the repo root
/// </summary>
public static class ProjectSync
{
    public static void Sync(Project project, string repoRoot)
    {
        var content = File.ReadAllText(project.ProjectFile).Trim();
        if (content.Length == 0)
            throw new ContexterError($"{project.ProjectFile} is empty — nothing to sync");

        var written = CopyDocs(project, repoRoot, out var docIndex);
        if (docIndex.Count > 0)
            content += "\n\n## Project docs\n" +
                string.Join('\n', docIndex.Select(p => $"- {p}"));

        foreach (var relative in new[] { "CLAUDE.md", "AGENTS.md", Path.Combine(".grok", "GROK.md") })
        {
            var target = Path.Combine(repoRoot, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var existing = File.Exists(target) ? File.ReadAllText(target) : null;
            var updated = ManagedBlock.Upsert(existing, content);
            if (updated == existing)
            {
                Console.WriteLine($"[{project.Name}] {relative} up to date");
                continue;
            }
            File.WriteAllText(target, updated);
            Console.WriteLine($"[{project.Name}] docs -> {relative}");
        }

        CleanupStale(project, written, Path.Combine(repoRoot, ".claude", "docs"));
    }

    private static List<string> CopyDocs(Project project, string repoRoot, out List<string> docIndex)
    {
        var written = new List<string>();
        docIndex = new List<string>();
        if (!Directory.Exists(project.DocsDir)) return written;

        foreach (var source in Directory.GetFiles(project.DocsDir, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(project.DocsDir, source);
            var target = Path.Combine(repoRoot, ".claude", "docs", relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(source, target, overwrite: true);
            written.Add(target);
            docIndex.Add(".claude/docs/" + relative.Replace(Path.DirectorySeparatorChar, '/'));
        }
        if (written.Count > 0)
            Console.WriteLine($"[{project.Name}] {written.Count} doc file(s) -> .claude/docs/");
        return written;
    }

    private static void CleanupStale(Project project, List<string> written, string docsRoot)
    {
        // Manifest is per project; doc copies are the only files we own in the
        // repo (the per-tool files are only ever touched inside the managed block).
        var state = SyncState.Load($"project-{project.Name}");
        var stale = state.Files.Except(written).Where(File.Exists).ToList();
        foreach (var file in stale)
            File.Delete(file);
        if (stale.Count > 0)
        {
            Console.WriteLine($"[{project.Name}] removed {stale.Count} stale doc file(s)");
            if (Directory.Exists(docsRoot))
                SyncEngine.PruneEmptyDirs(docsRoot);
        }
        state.Files = written;
        state.Save($"project-{project.Name}");
    }
}
