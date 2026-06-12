using LlmContexter.Adapters;
using LlmContexter.Store;

namespace LlmContexter.Sync;

public static class SyncEngine
{
    public static void Sync(ToolAdapter adapter, CanonicalStore store)
    {
        SyncRules(adapter, store);
        SyncSkills(adapter, store);
    }

    private static void SyncRules(ToolAdapter adapter, CanonicalStore store)
    {
        var rules = store.LoadUserRules();
        if (rules is null)
        {
            Console.WriteLine(
                $"[{adapter.Name}] no userrules at {Paths.UserRules} — skipping. " +
                $"Seed them with 'llm-contexter rules edit' or 'llm-contexter import <tool>'.");
            return;
        }

        var path = adapter.RulesFile;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var existing = File.Exists(path) ? File.ReadAllText(path) : null;
        var updated = ManagedBlock.Upsert(existing, rules);
        if (updated == existing)
        {
            Console.WriteLine($"[{adapter.Name}] userrules up to date");
            return;
        }
        File.WriteAllText(path, updated);
        Console.WriteLine($"[{adapter.Name}] userrules -> {path}");
    }

    private static void SyncSkills(ToolAdapter adapter, CanonicalStore store)
    {
        if (!adapter.SupportsSkills)
        {
            Console.WriteLine($"[{adapter.Name}] skill sync not supported yet — skipping");
            return;
        }

        var skills = store.ListSkills();
        var state = SyncState.Load(adapter.Name);
        var written = adapter.SyncSkills(skills);

        var stale = state.Files.Except(written).Where(File.Exists).ToList();
        foreach (var file in stale)
            File.Delete(file);
        if (adapter.PrunableSkillsRoot is { } root && Directory.Exists(root))
            PruneEmptyDirs(root);

        state.Files = written;
        state.Save(adapter.Name);

        var staleNote = stale.Count > 0 ? $", removed {stale.Count} stale file(s)" : "";
        Console.WriteLine($"[{adapter.Name}] {skills.Count} skill(s) synced{staleNote}");
    }

    internal static void PruneEmptyDirs(string root)
    {
        foreach (var dir in Directory.GetDirectories(root, "*", SearchOption.AllDirectories)
                     .OrderByDescending(d => d.Length))
        {
            if (!Directory.EnumerateFileSystemEntries(dir).Any())
                Directory.Delete(dir);
        }
    }
}
