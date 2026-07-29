using System.Text.RegularExpressions;

namespace LlmContexter.Store;

public sealed record Memory(string Name, string File, string? Description, string Scope, string? Created);

/// <summary>
/// Memories under ~/.llm-contexter/memories: one &lt;name&gt;.md per memory
/// (frontmatter: description, scope, created) plus a generated MEMORY.md
/// index. A memory is a distilled briefing, not a transcript — raw session
/// transcripts live separately under memories/sessions/.
/// </summary>
public sealed class MemoryStore
{
    public const string GlobalScope = "global";

    public IReadOnlyList<Memory> List()
    {
        if (!Directory.Exists(Paths.MemoriesDir))
        {
            return Array.Empty<Memory>();
        }
        return Directory.GetFiles(Paths.MemoriesDir, "*.md")
            .Where(f => !Path.GetFileName(f).Equals("MEMORY.md", StringComparison.Ordinal))
            .OrderBy(f => f, StringComparer.Ordinal)
            .Select(Load)
            .ToList();
    }

    public Memory? Get(string name)
    {
        var file = FileFor(name);
        return File.Exists(file) ? Load(file) : null;
    }

    public string LoadBody(Memory memory) =>
        Markdown.StripFrontmatter(File.ReadAllText(memory.File)).TrimEnd();

    public Memory Save(string name, string body, string? description, string? scope)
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

    public void Delete(string name)
    {
        var file = FileFor(name);
        if (!File.Exists(file))
        {
            throw new ContexterError($"no memory named '{name}'");
        }
        File.Delete(file);
        RewriteIndex();
    }

    public IReadOnlyList<Memory> Search(string query) =>
        List().Where(m =>
                m.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                || (m.Description?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
                || File.ReadAllText(m.File).Contains(query, StringComparison.OrdinalIgnoreCase))
            .ToList();

    /// <summary>True if the memory is global or scoped to the given repo (git root dir name).</summary>
    public static bool InScope(Memory memory, string? repoName) =>
        memory.Scope == GlobalScope || memory.Scope == $"project:{repoName}";

    /// <summary>
    /// The memories section injected into every harness's managed rules block, or
    /// null when there are no memories yet. The rules file is global, so all
    /// scopes are listed; the scope tag tells the model what applies where.
    /// </summary>
    public string? RulesSection()
    {
        var memories = List();
        if (memories.Count == 0)
        {
            return null;
        }
        var lines = memories.Select(m =>
            $"- {m.Name} — {m.Description ?? "(no description)"}{(m.Scope == GlobalScope ? "" : $" [{m.Scope}]")}");
        return "## Memories (cross-harness, via llm-contexter)\n\n"
            + "Distilled knowledge from earlier sessions, shared by every harness (coding\n"
            + "CLI) on this machine. Read one with `llm-contexter memory show <name>`; discover more with\n"
            + "`llm-contexter memory list` or `memory search \"<query>\"`. Save durable new\n"
            + "findings with `llm-contexter memory save <name> --desc \"<one line>\"` (body on\n"
            + "stdin). Entries tagged [project:<repo>] only apply inside that repo.\n\n"
            + string.Join("\n", lines);
    }

    /// <summary>Regenerates the human-readable MEMORY.md index.</summary>
    public void RewriteIndex()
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
    public static string? CurrentRepoName()
    {
        for (var dir = new DirectoryInfo(Directory.GetCurrentDirectory()); dir is not null; dir = dir.Parent)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, ".git")) || File.Exists(Path.Combine(dir.FullName, ".git")))
            {
                return dir.Name;
            }
        }
        return null;
    }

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
        if (!Regex.IsMatch(name, "^[a-z0-9][a-z0-9-]{0,63}$") || name is "memory" or "sessions")
        {
            throw new ContexterError($"invalid memory name '{name}' — use kebab-case (lowercase letters, digits, dashes)");
        }
    }
}
