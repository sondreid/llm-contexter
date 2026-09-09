namespace LlmContexter.Store;

internal sealed record Skill(string Name, string Dir, string? Description)
{
    /// <summary>The skill's entrypoint file name, in every layout we read or write.</summary>
    public const string FileName = "SKILL.md";

    public string SkillFile => Path.Combine(Dir, FileName);
}

/// <summary>
/// Reads and writes the canonical store under ~/.llm-contexter:
/// userrules.md plus one directory per skill (skills/&lt;name&gt;/SKILL.md).
/// </summary>
internal static class CanonicalStore
{
    public static string? LoadUserRules()
    {
        if (!File.Exists(Paths.UserRules))
        {
            return null;
        }
        var text = File.ReadAllText(Paths.UserRules).Trim();
        return text.Length == 0 ? null : text;
    }

    public static void SaveUserRules(string content)
    {
        Directory.CreateDirectory(Paths.CanonicalRoot);
        if (File.Exists(Paths.UserRules))
        {
            File.Copy(Paths.UserRules, Paths.UserRules + ".bak", overwrite: true);
        }
        File.WriteAllText(Paths.UserRules, content.TrimEnd() + "\n");
    }

    public static IReadOnlyList<Skill> ListSkills()
    {
        if (!Directory.Exists(Paths.SkillsDir))
        {
            return Array.Empty<Skill>();
        }
        return Directory.GetDirectories(Paths.SkillsDir)
            .Where(d => File.Exists(Path.Combine(d, Skill.FileName)))
            .OrderBy(d => d)
            .Select(d => new Skill(
                Path.GetFileName(d),
                d,
                Markdown.ReadFrontmatter(Path.Combine(d, Skill.FileName)).GetValueOrDefault("description")))
            .ToList();
    }

    public static Skill CreateSkill(string name)
    {
        Names.RequireKebab(name, "skill");
        var dir = Path.Combine(Paths.SkillsDir, name);
        var file = Path.Combine(dir, Skill.FileName);
        if (File.Exists(file))
        {
            throw new ContexterError($"skill '{name}' already exists at {file}");
        }
        Directory.CreateDirectory(dir);
        File.WriteAllText(file, $"""
            ---
            name: {name}
            description: TODO — one line on when to use this skill
            ---

            Instructions for the {name} skill go here.
            """ + "\n");
        return new Skill(name, dir, null);
    }
}
