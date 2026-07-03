using System.Text.RegularExpressions;
using LlmContexter.Store;

namespace LlmContexter.Adapters;

/// <summary>
/// OpenAI Codex CLI. Rules: ~/.codex/AGENTS.md (global instructions).
/// Codex has no skill directories; the closest native concept is custom
/// prompts (~/.codex/prompts/&lt;name&gt;.md), so each skill's SKILL.md body is
/// flattened into one prompt file, invokable as /&lt;name&gt;.
/// </summary>
public sealed class CodexAdapter : ToolAdapter
{
    public override string Name => "codex";
    public override string RulesFile => Path.Combine(Paths.Home, ".codex", "AGENTS.md");
    public override string ProjectRulesRelativePath => "AGENTS.md";

    private static string PromptsDir => Path.Combine(Paths.Home, ".codex", "prompts");

    public override List<string> SyncSkills(IReadOnlyList<Skill> skills)
    {
        var written = new List<string>();
        foreach (var skill in skills)
        {
            var target = Path.Combine(PromptsDir, $"{skill.Name}.md");
            Directory.CreateDirectory(PromptsDir);
            File.WriteAllText(target, Markdown.StripFrontmatter(File.ReadAllText(skill.SkillFile)));
            written.Add(target);
        }
        return written;
    }

    public override IEnumerable<string> FindSessionTranscripts(string cwd, DateTime sinceUtc)
    {
        // Rollout files land under date directories (~/.codex/sessions/yyyy/mm/dd/
        // rollout-<ts>-<uuid>.jsonl) with no cwd in the path, so filter by mtime only.
        var root = Path.Combine(Paths.Home, ".codex", "sessions");
        if (!Directory.Exists(root)) return Enumerable.Empty<string>();
        return Directory.GetFiles(root, "*.jsonl", SearchOption.AllDirectories)
            .Where(f => File.GetLastWriteTimeUtc(f) >= sinceUtc);
    }

    // Rollout filenames embed the thread id: rollout-<timestamp>-<uuid>.jsonl.
    public override string? TryExtractSessionId(string transcriptPath)
    {
        var match = Regex.Match(Path.GetFileNameWithoutExtension(transcriptPath),
            "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");
        return match.Success ? match.Value : null;
    }

    public override int ImportSkills()
    {
        if (!Directory.Exists(PromptsDir)) return 0;
        var count = 0;
        foreach (var prompt in Directory.GetFiles(PromptsDir, "*.md"))
        {
            var name = Path.GetFileNameWithoutExtension(prompt);
            var dir = Path.Combine(Paths.SkillsDir, name);
            Directory.CreateDirectory(dir);
            var body = File.ReadAllText(prompt).TrimEnd();
            if (!body.StartsWith("---"))
                body = $"---\nname: {name}\ndescription: imported from codex prompt\n---\n\n{body}";
            File.WriteAllText(Path.Combine(dir, "SKILL.md"), body + "\n");
            count++;
        }
        return count;
    }
}
