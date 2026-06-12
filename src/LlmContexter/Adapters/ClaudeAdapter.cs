using LlmContexter.Store;

namespace LlmContexter.Adapters;

/// <summary>
/// Claude Code. Rules: ~/.claude/CLAUDE.md (loaded globally by the CLI).
/// Skills: ~/.claude/skills/&lt;name&gt;/SKILL.md — same layout as the canonical
/// store, so skills are copied through verbatim.
/// </summary>
public sealed class ClaudeAdapter : ToolAdapter
{
    public override string Name => "claude";
    public override string RulesFile => Path.Combine(Paths.Home, ".claude", "CLAUDE.md");

    private static string SkillsRoot => Path.Combine(Paths.Home, ".claude", "skills");
    public override string? PrunableSkillsRoot => SkillsRoot;

    public override List<string> SyncSkills(IReadOnlyList<Skill> skills)
    {
        var written = new List<string>();
        foreach (var skill in skills)
            written.AddRange(CopyTree(skill.Dir, Path.Combine(SkillsRoot, skill.Name)));
        return written;
    }

    public override int ImportSkills()
    {
        if (!Directory.Exists(SkillsRoot)) return 0;
        var count = 0;
        foreach (var dir in Directory.GetDirectories(SkillsRoot))
        {
            if (!File.Exists(Path.Combine(dir, "SKILL.md"))) continue;
            CopyTree(dir, Path.Combine(Paths.SkillsDir, Path.GetFileName(dir)));
            count++;
        }
        return count;
    }
}
