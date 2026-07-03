using LlmContexter.Store;

namespace LlmContexter.Adapters;

/// <summary>
/// One adapter per wrapped CLI. An adapter knows where the tool reads its
/// global user rules from and how skills map onto the tool's own layout.
/// </summary>
public abstract class ToolAdapter
{
    public abstract string Name { get; }
    public virtual string Executable => Name;

    /// <summary>The tool's native global rules file (e.g. ~/.claude/CLAUDE.md).</summary>
    public abstract string RulesFile { get; }

    /// <summary>
    /// Repo-relative file where this tool reads project-level rules. Project sync
    /// writes its managed block here (distinct from the global <see cref="RulesFile"/>).
    /// </summary>
    public abstract string ProjectRulesRelativePath { get; }

    /// <summary>
    /// Repo-relative entrypoints this tool used to read from. Their managed block
    /// is stripped on sync so a moved entrypoint is not loaded twice.
    /// </summary>
    public virtual IReadOnlyList<string> ProjectRulesLegacyPaths => Array.Empty<string>();

    /// <summary>True if this adapter can materialize skills for the tool.</summary>
    public virtual bool SupportsSkills => true;

    /// <summary>
    /// Writes the canonical skills into the tool's layout and returns the
    /// absolute paths of every file written (used for stale-file cleanup).
    /// </summary>
    public abstract List<string> SyncSkills(IReadOnlyList<Skill> skills);

    /// <summary>Directory whose empty subdirectories may be pruned after stale-file cleanup.</summary>
    public virtual string? PrunableSkillsRoot => null;

    /// <summary>Copies the tool's existing skills into the canonical store. Returns count.</summary>
    public virtual int ImportSkills() => 0;

    /// <summary>
    /// Native transcript files the tool wrote for sessions started in
    /// <paramref name="cwd"/> at or after <paramref name="sinceUtc"/> — used
    /// for session capture after launch. Default: none (capture unsupported).
    /// </summary>
    public virtual IEnumerable<string> FindSessionTranscripts(string cwd, DateTime sinceUtc) =>
        Enumerable.Empty<string>();

    /// <summary>
    /// The tool's native session id, read from a transcript path this adapter
    /// produced — used for native resume. Default: unknown (replay only).
    /// </summary>
    public virtual string? TryExtractSessionId(string transcriptPath) => null;

    /// <summary>
    /// Argv (after <see cref="Executable"/>) that opens the tool interactively
    /// with an initial prompt — used for transcript replay.
    /// </summary>
    public virtual string[] ReplayArgs(string primer) => new[] { primer };

    protected static List<string> CopyTree(string sourceDir, string targetDir)
    {
        var written = new List<string>();
        foreach (var source in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(targetDir, Path.GetRelativePath(sourceDir, source));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(source, target, overwrite: true);
            written.Add(target);
        }
        return written;
    }
}
