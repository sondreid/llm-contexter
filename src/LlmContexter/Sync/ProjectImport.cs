using LlmContexter.Harnesses;

namespace LlmContexter.Sync;

/// <summary>
/// Pulls a project doc set from the current repo into the store (repo -> store),
/// the reverse of <see cref="ProjectSync"/>. The main file comes from the repo's
/// project entrypoint (the first of each harness's ProjectRulesRelativePath that
/// exists), with any managed block stripped so a hand-authored file is adopted
/// whole and a previously-synced file drops our generated block. docs/ is copied
/// from the repo's .claude/docs/ into the store project's docs/.
///
/// Store files that already differ are protected by the shared override
/// safeguard. On success the repo entrypoint is adopted — rewritten so its
/// content sits inside a managed block — so the store becomes the source of
/// truth and a later sync edits it in place instead of duplicating it.
/// </summary>
public static class ProjectImport
{
    public static void Import(string name, string repoRoot, IReadOnlyList<Harness> harnesses, bool force)
    {
        var projectDir = Path.Combine(Paths.ProjectsDir, name);
        var projectFile = Path.Combine(projectDir, "PROJECT.md");
        var storeDocsDir = Path.Combine(projectDir, "docs");

        var (sourceRel, mainContent) = ReadMainFile(repoRoot, harnesses);
        var docs = PlanDocs(Path.Combine(repoRoot, ".claude", "docs"), storeDocsDir);

        if (mainContent is null && docs.Count == 0)
        {
            throw new ContexterError(
                $"nothing to import from {repoRoot} — no project rules file and no .claude/docs");
        }

        var conflicts = FindConflicts(projectFile, mainContent, docs);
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
        if (mainContent is not null && sourceRel is not null)
        {
            File.WriteAllText(projectFile, mainContent.TrimEnd() + "\n");
            Console.WriteLine($"[{name}] {sourceRel} -> PROJECT.md");
            // Adopt: move the content into a managed block so sync manages it in place.
            File.WriteAllText(Path.Combine(repoRoot, sourceRel), ManagedBlock.Upsert(null, mainContent));
            state.Hashes[Path.Combine(repoRoot, sourceRel)] = SyncState.Hash(mainContent.Trim());
            Console.WriteLine($"[{name}] adopted {sourceRel} into a managed block");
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

    /// <summary>First repo entrypoint that exists and has content outside our block, stripped of the block.</summary>
    private static (string? SourceRel, string? Content) ReadMainFile(string repoRoot, IReadOnlyList<Harness> harnesses)
    {
        (string Rel, string Content)? chosen = null;
        foreach (var harness in ProjectSync.DistinctByEntrypoint(harnesses))
        {
            var path = Path.Combine(repoRoot, harness.ProjectRulesRelativePath);
            if (!File.Exists(path))
            {
                continue;
            }
            var content = ManagedBlock.Strip(File.ReadAllText(path)).Trim();
            if (content.Length == 0)
            {
                continue;
            }
            if (chosen is null)
            {
                chosen = (harness.ProjectRulesRelativePath, content);
            }
            else if (content != chosen.Value.Content)
            {
                Console.Error.WriteLine(
                    $"note: {harness.ProjectRulesRelativePath} differs from {chosen.Value.Rel}; importing {chosen.Value.Rel}");
            }
        }
        return (chosen?.Rel, chosen?.Content);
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
            conflicts.Add("PROJECT.md");
        foreach (var doc in docs)
        {
            if (File.Exists(doc.Target) && File.ReadAllText(doc.Target) != File.ReadAllText(doc.Source))
            {
                conflicts.Add("docs/" + doc.Rel);
            }
        }
        return conflicts;
    }
}
