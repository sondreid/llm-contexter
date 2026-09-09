namespace LlmContexter.Store;

internal sealed record Memory(string Name, string File, string? Description, string Scope, string? Created);

/// <summary>
/// Memories under ~/.llm-contexter/memories: one &lt;name&gt;.md per memory
/// (frontmatter: description, scope, created) plus a generated MEMORY.md
/// index. A memory is a distilled briefing, not a transcript — raw session
/// transcripts live separately under memories/sessions/.
/// </summary>
internal static class MemoryStore
{
    public const string GlobalScope = "global";

    /// <summary>The scope value that limits a memory to one repo, by git-root directory name.</summary>
    public static string ProjectScope(string? repoName) => $"project:{repoName}";

    public static IReadOnlyList<Memory> List()
    {
        if (!Directory.Exists(Paths.MemoriesDir))
        {
            return Array.Empty<Memory>();
        }
        return Directory.GetFiles(Paths.MemoriesDir, "*.md")
            .Where(f => !Path.GetFileName(f)
                .Equals(Path.GetFileName(Paths.MemoryIndexFile), StringComparison.Ordinal))
            .OrderBy(f => f, StringComparer.Ordinal)
            .Select(Load)
            .ToList();
    }

    public static Memory? Get(string name)
    {
        var file = FileFor(name);
        return File.Exists(file) ? Load(file) : null;
    }

    public static string LoadBody(Memory memory) =>
        Markdown.StripFrontmatter(File.ReadAllText(memory.File)).TrimEnd();

    public static Memory Save(string name, string body, string? description, string? scope)
    {
        ValidateName(name);
        if (string.IsNullOrWhiteSpace(body))
        {
            throw new ContexterError("memory body is empty — pass it on stdin or with --file");
        }

        var existing = Get(name);
        description ??= existing?.Description;
        scope ??= existing?.Scope ?? GlobalScope;
        var created = existing?.Created ?? DateTime.UtcNow.ToString("yyyy-MM-dd");

        Directory.CreateDirectory(Paths.MemoriesDir);
        File.WriteAllText(FileFor(name),
            $"---\nname: {name}\ndescription: {description}\nscope: {scope}\ncreated: {created}\nupdated: {DateTime.UtcNow:yyyy-MM-dd}\n---\n\n{body.Trim()}\n");
        RewriteIndex();
        return Get(name)!;
    }

    public static void Delete(string name)
    {
        var file = FileFor(name);
        if (!File.Exists(file))
        {
            throw new ContexterError($"no memory named '{name}'");
        }
        File.Delete(file);
        RewriteIndex();
    }

    public static IReadOnlyList<Memory> Search(string query) =>
        List().Where(m =>
                m.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                || (m.Description?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
                || File.ReadAllText(m.File).Contains(query, StringComparison.OrdinalIgnoreCase))
            .ToList();

    /// <summary>True if the memory is global or scoped to the given repo (git root dir name).</summary>
    public static bool InScope(Memory memory, string? repoName) =>
        memory.Scope == GlobalScope || memory.Scope == ProjectScope(repoName);

    /// <summary>Regenerates the human-readable MEMORY.md index.</summary>
    public static void RewriteIndex()
    {
        Directory.CreateDirectory(Paths.MemoriesDir);
        var memories = List();
        var lines = memories.Count == 0
            ? "(no memories yet)"
            : string.Join("\n", memories.Select(m => $"- {m.Name} — {m.Description ?? "(no description)"} ({m.Scope})"));
        File.WriteAllText(Paths.MemoryIndexFile,
            $"# Memory index (generated — edit the per-memory .md files, not this)\n\n{lines}\n");
    }

    /// <summary>Git root directory name for cwd, used to match project:&lt;repo&gt; scopes. Null outside a repo.</summary>
    public static string? CurrentRepoName() =>
        Paths.GitRoot(Directory.GetCurrentDirectory()) is { } root ? Path.GetFileName(root) : null;

    private static string FileFor(string name) => Path.Combine(Paths.MemoriesDir, $"{name}.md");

    private static Memory Load(string file)
    {
        var front = Markdown.ReadFrontmatter(file);
        return new Memory(
            Path.GetFileNameWithoutExtension(file),
            file,
            front.GetValueOrDefault("description"),
            front.GetValueOrDefault("scope") ?? GlobalScope,
            front.GetValueOrDefault("created"));
    }

    private static void ValidateName(string name)
    {
        Names.RequireKebab(name, "memory");
        if (name is Memories.MemorySkill.Name or Sessions.SessionsSkill.Name)
        {
            throw new ContexterError($"'{name}' is reserved for the built-in skill of that name");
        }
    }
}
