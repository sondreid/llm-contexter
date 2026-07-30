using LlmContexter.Harnesses;
using LlmContexter.Store;

namespace LlmContexter.Sync;

/// <summary>
/// Materializes a project doc set into a repo (store -> repo, one direction).
/// PROJECT.md becomes a managed block in each harness's project-level file;
/// docs/ is copied to .claude/docs/ and indexed from the block.
///
/// The override safeguard fires only when the repo has been changed behind our
/// back: the on-disk content differs from what we last wrote (recorded per path
/// in the project manifest), or a block/doc is present that we never wrote. A
/// routine store update is not a divergence — the on-disk copy still matches our
/// last write until we overwrite it, so those apply silently. On divergence the
/// user is asked to confirm; a non-interactive session skips the write with a
/// warning (Invariant #5), and <paramref name="force"/> overrides.
///
/// Per-harness project entrypoints come from each adapter's
/// <see cref="Harness.ProjectRulesRelativePath"/>.
/// </summary>
public static class ProjectSync
{
    public static void Sync(Project project, string repoRoot, IReadOnlyList<Harness> allHarnesses, bool force)
    {
        // Several harnesses can share one project entrypoint — cursor and codex
        // both read the repo-root AGENTS.md — so write each file once.
        var harnesses = DistinctByEntrypoint(allHarnesses);

        var content = File.ReadAllText(project.ProjectFile).Trim();
        if (content.Length == 0)
        {
            throw new ContexterError($"{project.ProjectFile} is empty — nothing to sync");
        }

        var docs = PlanDocs(project, repoRoot);
        if (docs.Count > 0)
        {
            content += "\n\n## Project docs\n" +
                string.Join('\n', docs.Select(d => $"- {d.IndexEntry}"));
        }

        var state = SyncState.Load($"project-{project.Name}");

        var divergences = FindDivergences(repoRoot, harnesses, content, docs, state);
        if (!ConfirmOverride(project, divergences, force))
        {
            Console.Error.WriteLine($"[{project.Name}] skipped — repo left unchanged");
            return;
        }

        var blockHash = SyncState.Hash(content.Trim());
        var written = CopyDocs(project, docs);
        foreach (var doc in docs)
        {
            state.Hashes[doc.Target] = SyncState.Hash(File.ReadAllText(doc.Source));
        }
        foreach (var harness in harnesses)
        {
            WriteRulesBlock(project, repoRoot, harness, content);
            state.Hashes[Path.Combine(repoRoot, harness.ProjectRulesRelativePath)] = blockHash;
        }

        CleanupStale(project, written, state, Path.Combine(repoRoot, ".claude", "docs"));
    }

    /// <summary>
    /// One harness per distinct project entrypoint, so a shared file is written,
    /// hashed and reported once instead of once per harness that reads it.
    /// </summary>
    internal static List<Harness> DistinctByEntrypoint(IReadOnlyList<Harness> harnesses) =>
        harnesses.GroupBy(h => h.ProjectRulesRelativePath).Select(g => g.First()).ToList();

    private sealed record DocCopy(string Source, string Target, string IndexEntry);

    private static List<DocCopy> PlanDocs(Project project, string repoRoot)
    {
        var copies = new List<DocCopy>();
        if (!Directory.Exists(project.DocsDir))
        {
            return copies;
        }

        foreach (var source in Directory.GetFiles(project.DocsDir, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(project.DocsDir, source);
            var target = Path.Combine(repoRoot, ".claude", "docs", relative);
            var index = ".claude/docs/" + relative.Replace(Path.DirectorySeparatorChar, '/');
            copies.Add(new DocCopy(source, target, index));
        }
        return copies;
    }

    /// <summary>
    /// Targets we would overwrite whose on-disk content differs from what we last
    /// wrote there (or was never written by us). A missing target is a fresh
    /// write, not an override, and never counts. A store-only change does not
    /// count either: the on-disk copy still matches our recorded hash.
    /// </summary>
    private static List<string> FindDivergences(
        string repoRoot, IReadOnlyList<Harness> harnesses, string block, List<DocCopy> docs, SyncState state)
    {
        var divergences = new List<string>();

        foreach (var doc in docs)
        {
            if (!File.Exists(doc.Target))
            {
                continue;
            }
            if (SyncState.Hash(File.ReadAllText(doc.Target)) != state.Hashes.GetValueOrDefault(doc.Target))
            {
                divergences.Add(doc.IndexEntry);
            }
        }

        foreach (var harness in harnesses)
        {
            var target = Path.Combine(repoRoot, harness.ProjectRulesRelativePath);
            if (!File.Exists(target))
            {
                continue;
            }
            var existing = ManagedBlock.Extract(File.ReadAllText(target));
            if (existing is null)
            {
                continue;
            }
            if (SyncState.Hash(existing) != state.Hashes.GetValueOrDefault(target))
            {
                divergences.Add(harness.ProjectRulesRelativePath);
            }
        }
        return divergences;
    }

    private static bool ConfirmOverride(Project project, List<string> divergences, bool force) =>
        OverridePrompt.Confirm(
            $"[{project.Name}] {divergences.Count} item(s) in this repo were changed since the last sync and would be overwritten:",
            divergences, force);

    private static void WriteRulesBlock(Project project, string repoRoot, Harness harness, string content)
    {
        StripLegacyBlocks(project, repoRoot, harness);

        var target = Path.Combine(repoRoot, harness.ProjectRulesRelativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var existing = File.Exists(target) ? File.ReadAllText(target) : null;
        var updated = ManagedBlock.Upsert(existing, content);
        if (updated == existing)
        {
            Console.WriteLine($"[{project.Name}] {harness.ProjectRulesRelativePath} up to date");
            return;
        }
        File.WriteAllText(target, updated);
        Console.WriteLine($"[{project.Name}] docs -> {harness.ProjectRulesRelativePath}");
    }

    /// <summary>
    /// Remove our managed block from any entrypoint the harness has moved away from,
    /// so the harness doesn't load the block twice. Files that consist solely of our
    /// block (i.e. we wrote them entirely) are deleted; anything the user added
    /// outside the markers is preserved.
    /// </summary>
    private static void StripLegacyBlocks(Project project, string repoRoot, Harness harness)
    {
        foreach (var legacy in harness.ProjectRulesLegacyPaths)
        {
            var target = Path.Combine(repoRoot, legacy);
            if (!File.Exists(target))
            {
                continue;
            }
            var text = File.ReadAllText(target);
            if (ManagedBlock.Extract(text) is null)
            {
                continue;
            }

            var remainder = ManagedBlock.Strip(text).Trim();
            if (remainder.Length == 0)
            {
                File.Delete(target);
            }
            else
            {
                File.WriteAllText(target, remainder + "\n");
            }
            Console.WriteLine($"[{project.Name}] removed legacy block from {legacy}");
        }
    }

    private static List<string> CopyDocs(Project project, List<DocCopy> docs)
    {
        var written = new List<string>();
        foreach (var doc in docs)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(doc.Target)!);
            File.Copy(doc.Source, doc.Target, overwrite: true);
            written.Add(doc.Target);
        }
        if (written.Count > 0)
        {
            Console.WriteLine($"[{project.Name}] {written.Count} doc file(s) -> .claude/docs/");
        }
        return written;
    }

    private static void CleanupStale(Project project, List<string> written, SyncState state, string docsRoot)
    {
        // Manifest is per project; doc copies are the only files we own in the
        // repo (the per-harness files are only ever touched inside the managed block).
        var stale = state.Files.Except(written).Where(File.Exists).ToList();
        foreach (var file in stale)
        {
            File.Delete(file);
            state.Hashes.Remove(file);
        }
        if (stale.Count > 0)
        {
            Console.WriteLine($"[{project.Name}] removed {stale.Count} stale doc file(s)");
            if (Directory.Exists(docsRoot))
            {
                SyncEngine.PruneEmptyDirs(docsRoot);
            }
        }
        state.Files = written;
        state.Save($"project-{project.Name}");
    }
}
