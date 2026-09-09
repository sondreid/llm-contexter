namespace LlmContexter;

/// <summary>
/// Well-known locations. The canonical store is the single source of truth that
/// gets synced out to each harness's native config location.
/// </summary>
internal static class Paths
{
    public static string Home =>
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>Root of the canonical store. Overridable for tests via LLM_CONTEXTER_HOME.</summary>
    public static string CanonicalRoot =>
        Environment.GetEnvironmentVariable("LLM_CONTEXTER_HOME")
        ?? Path.Combine(Home, ".llm-contexter");

    public static string UserRules => Path.Combine(CanonicalRoot, "userrules.md");
    public static string SkillsDir => Path.Combine(CanonicalRoot, "skills");
    public static string ProjectsDir => Path.Combine(CanonicalRoot, "projects");
    public static string MemoriesDir => Path.Combine(CanonicalRoot, "memories");
    public static string MemoryIndexFile => Path.Combine(MemoriesDir, "MEMORY.md");
    public static string MemorySessionsDir => Path.Combine(MemoriesDir, "sessions");
    public static string SessionsDir => Path.Combine(CanonicalRoot, "sessions");
    public static string StateDir => Path.Combine(CanonicalRoot, "state");
    public static string AgentsDir => Path.Combine(CanonicalRoot, "agents");
    public static string AgentsConfigFile => Path.Combine(AgentsDir, "config.json");
    public static string StarterPromptFile => Path.Combine(AgentsDir, "starter-prompt.md");
    public static string AgentsDbFile => Path.Combine(AgentsDir, "agents.db");

    /// <summary>The enclosing git root of <paramref name="cwd"/> (a .git directory, or file for a worktree), or null outside a repository.</summary>
    public static string? GitRoot(string cwd)
    {
        for (var dir = new DirectoryInfo(cwd); dir is not null; dir = dir.Parent)
        {
            var marker = Path.Combine(dir.FullName, ".git");
            if (Directory.Exists(marker) || File.Exists(marker))
            {
                return dir.FullName;
            }
        }
        return null;
    }
}
