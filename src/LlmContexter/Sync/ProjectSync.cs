using LlmContexter.Harnesses;
using LlmContexter.Store;

namespace LlmContexter.Sync;

/// <summary>
/// Where a repo keeps the docs a project sync copies into it.
/// <see cref="IndexPrefix"/> is the same location as it appears in the generated
/// listing inside the managed block: repo-relative and '/' separated.
/// </summary>
internal static class RepoDocs
{
    private const string Dir = ".claude";
    private const string Subdir = "docs";

    public const string IndexPrefix = Dir + "/" + Subdir + "/";

    public static string DirIn(string repoRoot) => Path.Combine(repoRoot, Dir, Subdir);
}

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
internal static class ProjectSync
{
    public static void Sync(Project project, string repoRoot, IReadOnlyList<Harness> allHarnesses, bool force)
    {
        var harnesses = DistinctByEntrypoint(allHarnesses);

        var content = File.ReadAllText(project.ProjectFile).Trim();
        if (content.Length == 0)
        {
            throw new ContexterError($"{project.ProjectFile} is empty — nothing to sync");
        }

        var docs = DocCopy.Plan(project.DocsDir, RepoDocs.DirIn(repoRoot));
        if (docs.Count > 0)
        {
            content += "\n\n" + DocsIndex.Build(docs.Select(IndexEntry));
        }

        var state = SyncState.Load(SyncState.ProjectManifest(project.Name));

        var divergences = FindDivergences(repoRoot, harnesses, content, docs, state);
        if (!ConfirmOverride(project, divergences, force))
        {
            Report.Note($"[{project.Name}] skipped — repo left unchanged");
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

        CleanupStaleAndSaveManifest(project, written, state, RepoDocs.DirIn(repoRoot), force);
    }

    /// <summary>
    /// One harness per distinct project entrypoint, so a shared file is written,
    /// hashed and reported once instead of once per harness that reads it.
    /// </summary>
    internal static List<Harness> DistinctByEntrypoint(IReadOnlyList<Harness> harnesses) =>
        harnesses.GroupBy(h => h.ProjectRulesRelativePath).Select(g => g.First()).ToList();

    /// <summary>How a copied doc is listed in the managed block: repo-relative, '/' separated.</summary>
    private static string IndexEntry(DocCopy doc) => RepoDocs.IndexPrefix + doc.Rel;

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
                divergences.Add(IndexEntry(doc));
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
            Report.Note($"[{project.Name}] {harness.ProjectRulesRelativePath} up to date");
            return;
        }
        File.WriteAllText(target, updated);
        Report.Note($"[{project.Name}] docs -> {harness.ProjectRulesRelativePath}");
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
            Report.Note($"[{project.Name}] removed legacy block from {legacy}");
        }
    }

    private static List<string> CopyDocs(Project project, List<DocCopy> docs)
    {
        var written = new List<string>();
        foreach (var doc in docs)
        {
            doc.Copy();
            written.Add(doc.Target);
        }
        if (written.Count > 0)
        {
            Report.Note($"[{project.Name}] {written.Count} doc file(s) -> {RepoDocs.IndexPrefix}");
        }
        return written;
    }

    /// <summary>
    /// Deletes doc copies the store no longer has, then records what we wrote.
    /// The manifest is per project and spans every repo the project was synced
    /// into, so only entries under this repo's docs dir are cleaned up or replaced.
    /// Doc copies are the only files we own in the repo (the per-harness files are
    /// only ever touched inside the managed block). A stale copy edited since our
    /// last write goes through the override safeguard; if declined it stays on disk
    /// and in the manifest, so the next sync asks again.
    /// </summary>
    private static void CleanupStaleAndSaveManifest(
        Project project, List<string> written, SyncState state, string docsRoot, bool force)
    {
        var prefix = docsRoot + Path.DirectorySeparatorChar;
        var mine = state.Files.Where(f => f.StartsWith(prefix, StringComparison.Ordinal)).ToList();
        var stale = mine.Except(written).Where(File.Exists).ToList();
        var edited = stale
            .Where(f => SyncState.Hash(File.ReadAllText(f)) != state.Hashes.GetValueOrDefault(f))
            .ToList();
        var kept = ConfirmStaleDelete(project, edited, docsRoot, force) ? new List<string>() : edited;
        var deleted = stale.Except(kept).ToList();
        foreach (var file in deleted)
        {
            File.Delete(file);
            state.Hashes.Remove(file);
        }
        if (deleted.Count > 0)
        {
            Report.Note($"[{project.Name}] removed {deleted.Count} stale doc file(s)");
            if (Directory.Exists(docsRoot))
            {
                SyncEngine.PruneEmptyDirs(docsRoot);
            }
        }
        state.Files = state.Files.Except(mine).Concat(written).Concat(kept).ToList();
        state.Save(SyncState.ProjectManifest(project.Name));
    }

    private static bool ConfirmStaleDelete(Project project, List<string> edited, string docsRoot, bool force) =>
        OverridePrompt.Confirm(
            $"[{project.Name}] {edited.Count} doc file(s) removed from the store were edited in this repo and would be deleted:",
            edited.Select(f => RepoDocs.IndexPrefix + Path.GetRelativePath(docsRoot, f).Replace('\\', '/')).ToList(),
            force);
}
