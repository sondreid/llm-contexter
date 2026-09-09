using LlmContexter.Harnesses;
using LlmContexter.Store;

namespace LlmContexter.Sync;

/// <summary>
/// Pulls a project doc set from the current repo into the store (repo -> store),
/// the reverse of <see cref="ProjectSync"/>. The main file comes from the repo's
/// project entrypoint (the first of each harness's ProjectRulesRelativePath that
/// exists), reconstructed as the inverse of a sync: content before the managed
/// block, the block body with its generated docs listing removed, then content
/// after the block. That keeps a previously-synced file importable — an edit made
/// inside the block is promoted to the store instead of discarded — and leaves a
/// hand-authored file untouched in document order. docs/ is copied from the repo's
/// .claude/docs/ into the store project's docs/.
///
/// Store files that already differ are protected by the shared override
/// safeguard. On success the repo entrypoint is adopted — rewritten so its
/// content sits inside a managed block — so the store becomes the source of
/// truth and a later sync edits it in place instead of duplicating it. A repo
/// that already matches the store is reported as up to date and left alone.
/// </summary>
internal static class ProjectImport
{
    /// <summary>
    /// Copies the repo's project docs into the store and then adopts the repo
    /// entrypoint — rewrites it so its content sits inside a managed block. The
    /// sync manifest is seeded with what the repo now holds, so the first sync
    /// back into this repo sees the adopted block and the imported docs as ours
    /// rather than as an edit behind our back, and applies without prompting.
    /// </summary>
    public static void ImportAndAdopt(string name, string repoRoot, IReadOnlyList<Harness> harnesses, bool force)
    {
        var project = new Project(name, Path.Combine(Paths.ProjectsDir, name));

        var entrypoints = ReadEntrypoints(repoRoot, harnesses, StoreHasDocs(project.DocsDir));
        var main = ChooseMain(entrypoints);
        var docs = DocCopy.Plan(RepoDocs.DirIn(repoRoot), project.DocsDir);

        if (main is null && docs.Count == 0)
        {
            throw new ContexterError(
                $"nothing to import from {repoRoot} — no harness project rules file and no .claude/docs");
        }
        if (IsUpToDate(project.ProjectFile, main, docs))
        {
            Report.Note($"[{name}] up to date — the store already matches this repo");
            return;
        }

        var conflicts = FindConflicts(project.ProjectFile, main?.Content, docs);
        if (!OverridePrompt.Confirm(
                $"[{name}] {conflicts.Count} store file(s) differ and would be overwritten:", conflicts, force))
        {
            Report.Note($"[{name}] skipped — store left unchanged");
            return;
        }

        var state = SyncState.Load(SyncState.ProjectManifest(name));

        Directory.CreateDirectory(project.DocsDir);
        if (main is not null)
        {
            File.WriteAllText(project.ProjectFile, main.Content.TrimEnd() + "\n");
            Report.Note($"[{name}] {main.Rel} -> PROJECT.md");
            File.WriteAllText(main.Path, ManagedBlock.Upsert(null, main.Content));
            Report.Note($"[{name}] adopted {main.Rel} into a managed block");
            RecordEntrypoints(state, entrypoints, main);
        }
        else if (!File.Exists(project.ProjectFile))
        {
            File.WriteAllText(project.ProjectFile, $"# {name}\n");
            Report.Note($"[{name}] created minimal PROJECT.md (imported docs only)");
        }
        foreach (var doc in docs)
        {
            doc.Copy();
            state.Hashes[doc.Source] = SyncState.Hash(File.ReadAllText(doc.Source));
        }
        if (docs.Count > 0)
        {
            Report.Note($"[{name}] {docs.Count} doc file(s) -> {project.DocsDir}");
        }

        state.Save(SyncState.ProjectManifest(name));

        var stray = Path.Combine(project.Dir, "CLAUDE.md");
        if (File.Exists(stray))
        {
            Report.Note($"[{name}] note: {stray} is ignored — project rules live in PROJECT.md; delete it if it's a stale copy");
        }

        Report.Note($"run 'llm-contexter project {name} sync' to push it to the other harnesses/repos");
    }

    private sealed record Entrypoint(string Rel, string Path, string Content);

    /// <summary>Every repo entrypoint that exists and reconstructs to something.</summary>
    private static List<Entrypoint> ReadEntrypoints(
        string repoRoot, IReadOnlyList<Harness> harnesses, bool storeHasDocs)
    {
        var found = new List<Entrypoint>();
        foreach (var harness in ProjectSync.DistinctByEntrypoint(harnesses))
        {
            var path = Path.Combine(repoRoot, harness.ProjectRulesRelativePath);
            if (!File.Exists(path))
            {
                continue;
            }
            var content = Reconstruct(File.ReadAllText(path), storeHasDocs);
            if (content.Length == 0)
            {
                continue;
            }
            found.Add(new Entrypoint(harness.ProjectRulesRelativePath, path, content));
        }
        return found;
    }

    /// <summary>
    /// The store holds one canonical doc per project, so the first entrypoint wins
    /// and any other that disagrees is reported. Its unique content is not imported;
    /// <see cref="RecordEntrypoints"/> leaves it unhashed so the next sync asks
    /// before replacing it.
    /// </summary>
    private static Entrypoint? ChooseMain(List<Entrypoint> entrypoints)
    {
        var chosen = entrypoints.FirstOrDefault();
        if (chosen is null)
        {
            return null;
        }
        foreach (var other in entrypoints.Skip(1).Where(e => e.Content != chosen.Content))
        {
            Report.Note(
                $"note: {other.Rel} differs from {chosen.Rel}; importing {chosen.Rel} — " +
                $"the next sync will ask before overwriting {other.Rel}");
        }
        return chosen;
    }

    /// <summary>
    /// Inverse of a sync write: content outside the managed block in document order,
    /// with the block body between it and the generated docs listing dropped.
    /// A file we never wrote to has no block and is taken whole.
    ///
    /// De-indexing runs twice on purpose. The body pass is where an unmarked legacy
    /// listing can be recognized, because "trailing" only holds inside the block.
    /// The document pass then catches a listing sitting in duplicated content
    /// outside the block, which is reachable once stray markers are gone.
    /// </summary>
    private static string Reconstruct(string text, bool storeHasDocs)
    {
        var (before, after, found) = ManagedBlock.Split(text);
        if (!found)
        {
            return text.Trim();
        }

        var body = DocsIndex.RemoveAll(ManagedBlock.Extract(text) ?? "", storeHasDocs);
        var joined = string.Join("\n\n",
            new[] { before, body, after }.Select(s => s.Trim()).Where(s => s.Length > 0));
        return DocsIndex.RemoveAll(ManagedBlock.RemoveMarkerLines(joined), storeHasDocs);
    }

    private static bool StoreHasDocs(string storeDocsDir) =>
        Directory.Exists(storeDocsDir) &&
        Directory.EnumerateFiles(storeDocsDir, "*", SearchOption.AllDirectories).Any();

    /// <summary>
    /// True when this import would change nothing: the store already holds the
    /// reconstructed content, the repo entrypoint is already fully adopted, and
    /// every doc is already copied. Distinguishes a fully-synced repo from one with
    /// nothing to import at all.
    /// </summary>
    private static bool IsUpToDate(string projectFile, Entrypoint? main, List<DocCopy> docs)
    {
        if (docs.Any(d => !File.Exists(d.Target) ||
                          File.ReadAllText(d.Target) != File.ReadAllText(d.Source)))
        {
            return false;
        }
        if (main is null)
        {
            return docs.Count > 0 && File.Exists(projectFile);
        }
        return File.Exists(projectFile) &&
               File.ReadAllText(projectFile).Trim() == main.Content.Trim() &&
               IsFullyAdopted(main.Path);
    }

    /// <summary>
    /// Whether the entrypoint is nothing but a managed block. Compared structurally
    /// rather than against a rebuilt block, because a synced file also carries the
    /// generated docs listing, which is derived content and not part of the store's
    /// copy. Adoption only exists to pull outside content in, so a file with nothing
    /// outside is already adopted.
    /// </summary>
    private static bool IsFullyAdopted(string path)
    {
        var (before, after, found) = ManagedBlock.Split(File.ReadAllText(path));
        return found && before.Trim().Length == 0 && after.Trim().Length == 0;
    }

    /// <summary>
    /// Record what each entrypoint now holds so the next sync treats it as ours.
    /// The adopted file is hashed on its new block; an entrypoint that agreed with
    /// it is hashed on its current block, since sync may replace that silently. One
    /// that disagreed is deliberately left unhashed, which makes the next sync
    /// prompt instead of dropping content we chose not to import.
    /// </summary>
    private static void RecordEntrypoints(SyncState state, List<Entrypoint> entrypoints, Entrypoint main)
    {
        state.Hashes[main.Path] = SyncState.Hash(main.Content.Trim());
        foreach (var other in entrypoints.Where(e => e.Path != main.Path))
        {
            var block = ManagedBlock.Extract(File.ReadAllText(other.Path));
            if (other.Content == main.Content && block is not null)
            {
                state.Hashes[other.Path] = SyncState.Hash(block);
            }
            else
            {
                state.Hashes.Remove(other.Path);
            }
        }
    }

    private static List<string> FindConflicts(string projectFile, string? mainContent, List<DocCopy> docs)
    {
        var conflicts = new List<string>();
        if (mainContent is not null && File.Exists(projectFile) &&
            File.ReadAllText(projectFile).Trim() != mainContent.Trim())
        {
            conflicts.Add(Describe("PROJECT.md", File.ReadAllText(projectFile), mainContent));
        }
        foreach (var doc in docs)
        {
            if (File.Exists(doc.Target) && File.ReadAllText(doc.Target) != File.ReadAllText(doc.Source))
            {
                conflicts.Add(Describe("docs/" + doc.Rel,
                    File.ReadAllText(doc.Target), File.ReadAllText(doc.Source)));
            }
        }
        return conflicts;
    }

    /// <summary>
    /// Size delta in the prompt, so a wholesale replacement of a large store file by
    /// a small fragment reads as one rather than as a routine update.
    /// </summary>
    private static string Describe(string label, string current, string replacement) =>
        $"{label} ({current.Trim().Length} -> {replacement.Trim().Length} bytes)";
}
