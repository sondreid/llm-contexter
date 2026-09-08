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
    /// What the managed global rules block should contain: only userrules.
    /// Null when there are no userrules to sync.
    /// </summary>
    public static string? ComposeRulesBlock(CanonicalStore store) => store.LoadUserRules();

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
            // after userrules were removed, which would go stale.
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
        if (existing is not null && !string.IsNullOrWhiteSpace(ManagedBlock.Strip(existing)))
        {
            Console.Error.WriteLine(
                $"[{harness.Name}] warning: {path} contains unmanaged rules outside the llm-contexter block — " +
                $"{harness.Name} loads them in addition to synced userrules");
        }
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
