using LlmContexter.Harnesses;
using LlmContexter.Store;

namespace LlmContexter.Sync;

/// <summary>
/// Everything the store contributes to a sync, read once and reused for every
/// harness. Building it walks the skills directory, so it must not
/// happen per harness — that is the launch path.
/// </summary>
internal sealed record SyncPlan(string? RulesBlock, IReadOnlyList<Skill> Skills)
{
    /// <summary>
    /// Reads everything the store contributes to a sync, seeding the built-in
    /// sessions skill into the store first so it is part of it, and retiring the
    /// memory skill earlier versions seeded.
    /// </summary>
    public static SyncPlan BuildAndSeedBuiltInSkills()
    {
        BuiltInSkill.Retire("memory", "# Cross-harness memory (llm-contexter)");
        Sessions.SessionsSkill.EnsureSeeded();
        return new SyncPlan(SyncEngine.ComposeRulesBlock(), CanonicalStore.ListSkills());
    }
}

internal static class SyncEngine
{
    public static void Sync(Harness harness, SyncPlan plan)
    {
        SyncRules(harness, plan.RulesBlock);
        SyncSkills(harness, plan.Skills);
    }

    /// <summary>
    /// What the managed global rules block should contain: only userrules.
    /// Null when there are no userrules to sync.
    /// </summary>
    public static string? ComposeRulesBlock() => CanonicalStore.LoadUserRules();

    /// <summary>
    /// Writes the userrules block into the harness's global rules file. With no
    /// userrules in the store, a block left by an earlier sync is removed instead
    /// so it cannot go stale.
    /// </summary>
    private static void SyncRules(Harness harness, string? rules)
    {
        var path = harness.RulesFile;
        if (path is null)
        {
            Report.Note($"[{harness.Name}] no global rules file — its rules are project-level only, see 'project <name> sync'");
            return;
        }

        if (rules is null)
        {
            if (File.Exists(path) &&
                File.ReadAllText(path) is var text &&
                ManagedBlock.Extract(text) is not null)
            {
                File.WriteAllText(path, ManagedBlock.Strip(text));
                Report.Note($"[{harness.Name}] removed managed block (store is empty)");
                return;
            }
            Report.Note(
                $"[{harness.Name}] no userrules at {Paths.UserRules} — skipping. " +
                $"Seed them with 'llm-contexter rules edit' or 'llm-contexter import <harness>'.");
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var existing = File.Exists(path) ? File.ReadAllText(path) : null;
        if (existing is not null && !string.IsNullOrWhiteSpace(ManagedBlock.Strip(existing)))
        {
            Report.Note(
                $"[{harness.Name}] warning: {path} contains unmanaged rules outside the llm-contexter block — " +
                $"{harness.Name} loads them in addition to synced userrules");
        }
        var updated = ManagedBlock.Upsert(existing, rules);
        if (updated == existing)
        {
            Report.Note($"[{harness.Name}] rules up to date");
            return;
        }
        File.WriteAllText(path, updated);
        Report.Note($"[{harness.Name}] rules -> {path}");
    }

    private static void SyncSkills(Harness harness, IReadOnlyList<Skill> skills)
    {
        if (!harness.SupportsSkills)
        {
            Report.Note($"[{harness.Name}] skill sync not supported yet — skipping");
            return;
        }

        var state = SyncState.Load(harness.ManifestName);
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
        state.Save(harness.ManifestName);

        var staleNote = stale.Count > 0 ? $", removed {stale.Count} stale file(s)" : "";
        Report.Note($"[{harness.Name}] {skills.Count} skill(s) synced{staleNote}");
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
