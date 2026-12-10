namespace LlmContexter.Store;

/// <summary>
/// Skills llm-contexter ships itself. They are written into the canonical store
/// on sync and then distributed to every harness by the ordinary skill sync — a
/// native skill directory for Claude, Codex, Cursor, and pi. Seeding is
/// write-if-missing so user edits survive; the flip side is that an
/// already-seeded copy is NOT updated when the shipped text changes, so a
/// reworded skill needs the store copy deleted.
/// </summary>
internal static class BuiltInSkill
{
    public static void EnsureSeeded(string name, string skillMd)
    {
        var file = Path.Combine(Paths.SkillsDir, name, Skill.FileName);
        if (File.Exists(file))
        {
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, skillMd.TrimEnd() + "\n");
    }
}
