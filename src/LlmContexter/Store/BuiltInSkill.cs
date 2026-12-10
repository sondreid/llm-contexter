namespace LlmContexter.Store;

/// <summary>
/// Skills llm-contexter ships itself. They are written into the canonical store
/// on sync and then distributed to every harness by the ordinary skill sync — a
/// native skill directory for Claude, Codex, Cursor, and pi. Seeding is
/// write-if-missing so user edits survive; the flip side is that an
/// already-seeded copy is NOT updated when the shipped text changes, unless it
/// still contains a line the shipped text dropped on purpose.
/// </summary>
internal static class BuiltInSkill
{
    /// <summary>
    /// Writes the skill when it is missing, or when the existing copy contains
    /// <paramref name="obsoleteText"/> — text an earlier shipped version had that
    /// now misleads models (e.g. a command that no longer exists). A failed write
    /// (e.g. a read-only store inside a sandbox) is a warning, never a failed
    /// launch; the next sync retries.
    /// </summary>
    public static void EnsureSeeded(string name, string skillMd, string? obsoleteText = null)
    {
        var file = Path.Combine(Paths.SkillsDir, name, Skill.FileName);
        if (File.Exists(file) &&
            (obsoleteText is null || !File.ReadAllText(file).Contains(obsoleteText, StringComparison.Ordinal)))
        {
            return;
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, skillMd.TrimEnd() + "\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Report.Note($"warning: could not write built-in skill '{name}' ({e.Message}) — retrying on next sync");
        }
    }

    /// <summary>
    /// Deletes a skill this tool no longer ships from the store, so the next
    /// sync removes it from every harness. Only when its SKILL.md still carries
    /// <paramref name="marker"/>, the heading we seeded — a user's own skill of
    /// the same name is left alone. A failed delete (e.g. a read-only store
    /// inside a sandbox) is a warning, never a failed launch; the next sync retries.
    /// </summary>
    public static void Retire(string name, string marker)
    {
        var dir = Path.Combine(Paths.SkillsDir, name);
        var file = Path.Combine(dir, Skill.FileName);
        if (!File.Exists(file) || !File.ReadAllText(file).Contains(marker, StringComparison.Ordinal))
        {
            return;
        }
        try
        {
            Directory.Delete(dir, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Report.Note($"warning: could not remove retired skill '{name}' ({e.Message}) — retrying on next sync");
        }
    }
}
