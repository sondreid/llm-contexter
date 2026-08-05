using LlmContexter.Harnesses;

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
public static class ProjectImport
{
    public static void Import(string name, string repoRoot, IReadOnlyList<Harness> harnesses, bool force)
    {
        var projectDir = Path.Combine(Paths.ProjectsDir, name);
        var projectFile = Path.Combine(projectDir, "PROJECT.md");
        var storeDocsDir = Path.Combine(projectDir, "docs");

        var entrypoints = ReadEntrypoints(repoRoot, harnesses, StoreHasDocs(storeDocsDir));
        var main = ChooseMain(entrypoints);
        var docs = PlanDocs(Path.Combine(repoRoot, ".claude", "docs"), storeDocsDir);

        if (main is null && docs.Count == 0)
        {
            throw new ContexterError(
                $"nothing to import from {repoRoot} — no harness project rules file and no .claude/docs");
        }
        if (IsUpToDate(projectFile, main, docs))
        {
            Console.WriteLine($"[{name}] up to date — the store already matches this repo");
            return;
        }

        var conflicts = FindConflicts(projectFile, main?.Content, docs);
        if (!OverridePrompt.Confirm(
                $"[{name}] {conflicts.Count} store file(s) differ and would be overwritten:", conflicts, force))
        {
            Console.Error.WriteLine($"[{name}] skipped — store left unchanged");
            return;
        }

        // Seed the sync manifest with what the repo now holds, so the first sync
        // back into this repo sees the adopted block / imported docs as ours (not
        // an edit behind our back) and applies cleanly instead of prompting.
        var state = SyncState.Load($"project-{name}");

        Directory.CreateDirectory(storeDocsDir);
        if (main is not null)
        {
            File.WriteAllText(projectFile, main.Content.TrimEnd() + "\n");
            Console.WriteLine($"[{name}] {main.Rel} -> PROJECT.md");
            // Adopt: move the content into a managed block so sync manages it in place.
            File.WriteAllText(main.Path, ManagedBlock.Upsert(null, main.Content));
            Console.WriteLine($"[{name}] adopted {main.Rel} into a managed block");
            RecordEntrypoints(state, entrypoints, main);
        }
        else if (!File.Exists(projectFile))
        {
            File.WriteAllText(projectFile, $"# {name}\n");
            Console.WriteLine($"[{name}] created minimal PROJECT.md (imported docs only)");
        }
        foreach (var doc in docs)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(doc.Target)!);
            File.Copy(doc.Source, doc.Target, overwrite: true);
            state.Hashes[doc.Source] = SyncState.Hash(File.ReadAllText(doc.Source));
        }
        if (docs.Count > 0)
        {
            Console.WriteLine($"[{name}] {docs.Count} doc file(s) -> {storeDocsDir}");
        }

        state.Save($"project-{name}");

        var stray = Path.Combine(projectDir, "CLAUDE.md");
        if (File.Exists(stray))
        {
            Console.Error.WriteLine($"[{name}] note: {stray} is ignored — project rules live in PROJECT.md; delete it if it's a stale copy");
        }

        Console.WriteLine($"run 'llm-contexter project {name} sync' to push it to the other harnesses/repos");
    }

    private sealed record DocCopy(string Source, string Target, string Rel);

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
            Console.Error.WriteLine(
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

    private static List<DocCopy> PlanDocs(string repoDocsDir, string storeDocsDir)
    {
        var copies = new List<DocCopy>();
        if (!Directory.Exists(repoDocsDir))
        {
            return copies;
        }

        foreach (var source in Directory.GetFiles(repoDocsDir, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(repoDocsDir, source);
            copies.Add(new DocCopy(source, Path.Combine(storeDocsDir, rel),
                rel.Replace(Path.DirectorySeparatorChar, '/')));
        }
        return copies;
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
