namespace LlmContexter.Store;

/// <summary>
/// Skills llm-contexter ships itself. They are written into the canonical store
/// on sync and then distributed to every harness by the ordinary skill sync — a
/// Claude skill, a Codex /&lt;name&gt; prompt, and so on. Seeding is
/// write-if-missing so user edits survive; the flip side is that an
/// already-seeded copy is NOT updated when the shipped text changes, so a
/// reworded skill needs the store copy deleted.
/// </summary>
public static class BuiltInSkill
{
    public static void EnsureSeeded(string name, string skillMd)
    {
        var file = Path.Combine(Paths.SkillsDir, name, "SKILL.md");
        if (File.Exists(file))
        {
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, skillMd.TrimEnd() + "\n");
    }
}
