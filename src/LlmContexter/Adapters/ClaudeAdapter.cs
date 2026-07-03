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

    // Claude reads both ./CLAUDE.md and ./.claude/CLAUDE.md; we target the latter
    // and strip our block from the former so project rules aren't loaded twice.
    public override string ProjectRulesRelativePath => Path.Combine(".claude", "CLAUDE.md");
    public override IReadOnlyList<string> ProjectRulesLegacyPaths => new[] { "CLAUDE.md" };

    private static string SkillsRoot => Path.Combine(Paths.Home, ".claude", "skills");
    public override string? PrunableSkillsRoot => SkillsRoot;

    public override List<string> SyncSkills(IReadOnlyList<Skill> skills)
    {
        var written = new List<string>();
        foreach (var skill in skills)
            written.AddRange(CopyTree(skill.Dir, Path.Combine(SkillsRoot, skill.Name)));
        return written;
    }

    public override IEnumerable<string> FindSessionTranscripts(string cwd, DateTime sinceUtc)
    {
        var root = Path.Combine(Paths.Home, ".claude", "projects");
        if (!Directory.Exists(root)) return Enumerable.Empty<string>();
        // Transcripts land in a per-cwd directory whose name is the path with
        // every non-alphanumeric character flattened to '-'. Search only that
        // directory when it exists so concurrent sessions elsewhere aren't
        // swept up; fall back to the whole tree if the slug guess misses.
        var slug = new string(cwd.Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray());
        var cwdDir = Path.Combine(root, slug);
        var searchRoot = Directory.Exists(cwdDir) ? cwdDir : root;
        return Directory.GetFiles(searchRoot, "*.jsonl", SearchOption.AllDirectories)
            .Where(f => File.GetLastWriteTimeUtc(f) >= sinceUtc);
    }

    // The transcript filename is the session id (<session-id>.jsonl).
    public override string? TryExtractSessionId(string transcriptPath) =>
        Path.GetFileNameWithoutExtension(transcriptPath);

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
