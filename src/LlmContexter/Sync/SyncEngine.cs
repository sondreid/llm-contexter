using LlmContexter.Harnesses;
using LlmContexter.Store;

namespace LlmContexter.Sync;

/// <summary>
/// Everything the store contributes to a sync, read once and reused for every
/// harness. Building it walks the memories and skills directories, so it must not
/// happen per harness — that is the launch path.
/// </summary>
public sealed record SyncPlan(string? RulesBlock, IReadOnlyList<Skill> Skills)
{
    public static SyncPlan Build(CanonicalStore store)
    {
        Memories.MemorySkill.EnsureSeeded();
        Sessions.SessionsSkill.EnsureSeeded();
        return new SyncPlan(SyncEngine.ComposeRulesBlock(store), store.ListSkills());
    }
}

public static class SyncEngine
{
    public static void Sync(Harness harness, SyncPlan plan)
    {
        SyncRules(harness, plan.RulesBlock);
        SyncSkills(harness, plan.Skills);
    }

    /// <summary>
    /// What the managed rules block should contain: the userrules, the memory
    /// index section (so every harness knows which memories exist) and a pointer
    /// to the session registry. Null when there is nothing to sync at all.
    /// </summary>
    public static string? ComposeRulesBlock(CanonicalStore store)
    {
        var parts = new[] { store.LoadUserRules(), new MemoryStore().RulesSection(), SessionsSection() }
            .Where(p => p is not null)
            .ToArray();
        return parts.Length == 0 ? null : string.Join("\n\n", parts);
    }

    /// <summary>
    /// One static line telling the model the session registry is worth a look.
    /// Null while the registry is empty — both because the claim would be false
    /// and because an unconditional section would make ComposeRulesBlock never
    /// return null, killing the "store is empty, strip the block" path below.
    /// </summary>
    private static string? SessionsSection()
    {
        if (!Directory.Exists(Paths.SessionsDir) ||
            !Directory.EnumerateFiles(Paths.SessionsDir, "*.json").Any())
        {
            return null;
        }
        return "## Sessions (cross-harness, via llm-contexter)\n\n"
            + "Earlier sessions on this machine — yours and other harnesses' — are listed\n"
            + "by `llm-contexter sessions list` and readable with\n"
            + "`llm-contexter sessions readout <id> --tail 40`. Use them when the user\n"
            + "refers to work done elsewhere; see the `sessions` skill for handing this\n"
            + "session to another harness.";
    }

    private static void SyncRules(Harness harness, string? rules)
    {
        var path = harness.RulesFile;
        if (path is null)
        {
            Console.WriteLine($"[{harness.Name}] no global rules file — its rules are project-level only, see 'project <name> sync'");
            return;
        }

        if (rules is null)
        {
            // Nothing to sync — but an earlier sync may have left a block
            // (e.g. the last memory was just removed), which would go stale.
            if (File.Exists(path) &&
                File.ReadAllText(path) is var text &&
                ManagedBlock.Extract(text) is not null)
            {
                File.WriteAllText(path, ManagedBlock.Strip(text));
                Console.WriteLine($"[{harness.Name}] removed managed block (store is empty)");
                return;
            }
            Console.WriteLine(
                $"[{harness.Name}] no userrules at {Paths.UserRules} — skipping. " +
                $"Seed them with 'llm-contexter rules edit' or 'llm-contexter import <harness>'.");
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var existing = File.Exists(path) ? File.ReadAllText(path) : null;
        var updated = ManagedBlock.Upsert(existing, rules);
        if (updated == existing)
        {
            Console.WriteLine($"[{harness.Name}] rules up to date");
            return;
        }
        File.WriteAllText(path, updated);
        Console.WriteLine($"[{harness.Name}] rules -> {path}");
    }

    private static void SyncSkills(Harness harness, IReadOnlyList<Skill> skills)
    {
        if (!harness.SupportsSkills)
        {
            Console.WriteLine($"[{harness.Name}] skill sync not supported yet — skipping");
            return;
        }

        var state = SyncState.Load(harness.Name);
        var written = harness.SyncSkills(skills);

        var stale = state.Files.Except(written).Where(File.Exists).ToList();
        foreach (var file in stale)
        {
            File.Delete(file);
        }
        if (harness.PrunableSkillsRoot is { } root && Directory.Exists(root))
        {
            PruneEmptyDirs(root);
        }

        state.Files = written;
        state.Save(harness.Name);

        var staleNote = stale.Count > 0 ? $", removed {stale.Count} stale file(s)" : "";
        Console.WriteLine($"[{harness.Name}] {skills.Count} skill(s) synced{staleNote}");
    }

    internal static void PruneEmptyDirs(string root)
    {
        foreach (var dir in Directory.GetDirectories(root, "*", SearchOption.AllDirectories)
                     .OrderByDescending(d => d.Length))
        {
            if (!Directory.EnumerateFileSystemEntries(dir).Any())
            {
                Directory.Delete(dir);
            }
        }
    }
}
