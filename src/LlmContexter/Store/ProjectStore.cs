namespace LlmContexter.Store;

public sealed record Project(string Name, string Dir)
{
    public string ProjectFile => Path.Combine(Dir, "PROJECT.md");
    public string DocsDir => Path.Combine(Dir, "docs");
}

/// <summary>
/// Project doc sets under ~/.llm-contexter/projects/&lt;name&gt;/:
/// PROJECT.md (shared instructions, injected as a managed block into the
/// repo's per-harness files) plus docs/ (extra files copied into the repo).
/// </summary>
public sealed class ProjectStore
{
    public Project? Get(string name)
    {
        var dir = Path.Combine(Paths.ProjectsDir, name);
        return File.Exists(Path.Combine(dir, "PROJECT.md")) ? new Project(name, dir) : null;
    }

    public Project Create(string name)
    {
        if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name is "." or "..")
        {
            throw new ContexterError($"invalid project name '{name}'");
        }

        var project = new Project(name, Path.Combine(Paths.ProjectsDir, name));
        Directory.CreateDirectory(project.DocsDir);
        File.WriteAllText(project.ProjectFile, $"""
            # {name}

            Project instructions shared by all harnesses. On sync this lands as a
            managed block in the repo's CLAUDE.md, AGENTS.md and .grok/GROK.md.

            Files in docs/ next to this file are copied to the repo's
            .claude/docs/ and listed in the managed block.
            """ + "\n");
        return project;
    }

    public IReadOnlyList<Project> List()
    {
        if (!Directory.Exists(Paths.ProjectsDir))
        {
            return Array.Empty<Project>();
        }
        return Directory.GetDirectories(Paths.ProjectsDir)
            .OrderBy(d => d)
            .Select(d => new Project(Path.GetFileName(d), d))
            .Where(p => File.Exists(p.ProjectFile))
            .ToList();
    }
}
