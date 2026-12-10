using System.ComponentModel;
using System.Diagnostics;
using LlmContexter.Store;

namespace LlmContexter.Harnesses;

/// <summary>
/// One subclass per wrapped coding CLI. A harness knows where its CLI reads
/// global and project rules from, how canonical skills map onto its native
/// layout, where it writes session transcripts, and — where supported — how to
/// run it headless and resume it.
/// </summary>
internal abstract class Harness
{
    /// <summary>
    /// Every harness llm-contexter knows about. The one registry: dispatch,
    /// sync, status and agents mode all read it.
    /// </summary>
    public static readonly Harness[] All =
        { new ClaudeHarness(), new CodexHarness(), new CursorHarness(), new GrokHarness(), new PiHarness() };

    public static Harness Resolve(string? name) =>
        All.FirstOrDefault(h => h.Name == name)
        ?? throw new ContexterError(name is null
            ? $"missing harness name (expected one of: {Names})"
            : $"unknown harness '{name}' (expected one of: {Names})");

    public static string Names => string.Join(", ", All.Select(h => h.Name));

    public abstract string Name { get; }
    public virtual string Executable => Name;

    /// <summary>
    /// The harness's native global rules file (e.g. ~/.claude/CLAUDE.md), or
    /// **null** when the harness has no file-based global rules at all — cursor
    /// keeps user rules in its app settings, so there is nothing on disk to
    /// write. Kept abstract rather than defaulting to null so a new harness has
    /// to state which it is instead of silently getting no rules sync.
    /// </summary>
    public abstract string? RulesFile { get; }

    /// <summary>
    /// Repo-relative file where this harness reads project-level rules. Project
    /// sync writes its managed block here (distinct from the global <see cref="RulesFile"/>).
    /// </summary>
    public abstract string ProjectRulesRelativePath { get; }

    /// <summary>
    /// Repo-relative entrypoints this harness used to read from. Their managed
    /// block is stripped on sync so a moved entrypoint is not loaded twice.
    /// </summary>
    public virtual IReadOnlyList<string> ProjectRulesLegacyPaths => Array.Empty<string>();

    /// <summary>True if this harness can materialize skills.</summary>
    public virtual bool SupportsSkills => true;

    /// <summary>
    /// Writes the canonical skills into the harness's layout and returns the
    /// absolute paths of every file written (used for stale-file cleanup).
    /// </summary>
    public abstract List<string> SyncSkills(IReadOnlyList<Skill> skills);

    /// <summary>
    /// Name of the skill manifest under state/. Harnesses that sync into the same
    /// skills directory must share one manifest: with two, a skill deleted by one
    /// harness's sync stays listed in the other's, and a user's own skill later
    /// created at that path would be deleted by the second sync.
    /// </summary>
    public virtual string ManifestName => Name;

    /// <summary>Directory whose empty subdirectories may be pruned after stale-file cleanup.</summary>
    public virtual string? PrunableSkillsRoot => null;

    /// <summary>Copies the harness's existing skills into the canonical store. Returns count.</summary>
    public virtual int ImportSkills() => 0;

    /// <summary>
    /// Native transcript files written for sessions started in
    /// <paramref name="cwd"/> at or after <paramref name="sinceUtc"/> — used
    /// to record the session's transcript after launch. Default: none (unsupported).
    /// </summary>
    public virtual IEnumerable<string> FindSessionTranscripts(string cwd, DateTime sinceUtc) =>
        Enumerable.Empty<string>();

    /// <summary>
    /// The harness's native session id, read from a transcript path this
    /// harness produced — used for native resume. Default: unknown (replay only).
    /// </summary>
    public virtual string? TryExtractSessionId(string transcriptPath) => null;

    /// <summary>
    /// The transcript this harness is writing *right now* for a session started
    /// in <paramref name="cwd"/> at <paramref name="startedUtc"/> — used to read a
    /// session that has not exited yet, before its record names a transcript.
    ///
    /// Must be **strict**: return null rather than a guess. Unlike
    /// <see cref="FindSessionTranscripts"/>, which the post-exec lookup bounds by the
    /// launch window, a live read has no such bound, so a loose match could hand
    /// back a different project's conversation. Default: unsupported.
    /// </summary>
    public virtual string? FindLiveTranscript(string cwd, DateTime startedUtc) => null;

    /// <summary>
    /// Argv (after <see cref="Executable"/>) that opens the harness interactively
    /// with an initial prompt — used for transcript replay.
    /// </summary>
    public virtual string[] ReplayArgs(string primer) => new[] { primer };

    /// <summary>
    /// Argv for an interactive resume of a recorded session, or null when this
    /// harness has no native resume.
    /// </summary>
    public virtual string[]? ResumeCommand(string sessionId) => null;

    /// <summary>
    /// Runs a model to completion, headless. When quiet, nothing is streamed —
    /// only the RunResult is returned (router and sub-sessions). onStarted fires
    /// with the child pid as soon as the process is up. Default: unsupported.
    /// </summary>
    public virtual RunResult RunHeadless(RunKind kind, string model, string prompt, string? systemPrompt,
        string[]? extraArgs, IReadOnlyDictionary<string, string> env, Action<int> onStarted, bool quiet) =>
        throw new ContexterError($"no headless runner for harness '{Name}' (supported: claude, codex, pi)");

    /// <summary>Copies every canonical skill into &lt;root&gt;/&lt;name&gt;/ verbatim; returns the files written.</summary>
    protected static List<string> CopySkillsTo(string root, IReadOnlyList<Skill> skills)
    {
        var written = new List<string>();
        foreach (var skill in skills)
        {
            written.AddRange(CopyTree(skill.Dir, Path.Combine(root, skill.Name)));
        }
        return written;
    }

    /// <summary>Copies every skill directory under <paramref name="root"/> into the canonical store; returns how many.</summary>
    protected static int ImportSkillsFrom(string root)
    {
        var count = 0;
        foreach (var dir in SkillDirs(root))
        {
            CopyTree(dir, Path.Combine(Paths.SkillsDir, Path.GetFileName(dir)));
            count++;
        }
        return count;
    }

    /// <summary>Subdirectories of <paramref name="root"/> that hold a SKILL.md.</summary>
    protected static IEnumerable<string> SkillDirs(string root) =>
        Directory.Exists(root)
            ? Directory.GetDirectories(root).Where(d => File.Exists(Path.Combine(d, Skill.FileName)))
            : Enumerable.Empty<string>();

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

    protected static Process StartProcess(string executable, IEnumerable<string> args,
        IReadOnlyDictionary<string, string> env, Action<int> onStarted, bool redirectStdout,
        bool closeStdin = false)
    {
        var psi = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            RedirectStandardOutput = redirectStdout,
            RedirectStandardInput = closeStdin,
        };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }
        foreach (var (key, value) in env)
        {
            psi.Environment[key] = value;
        }
        try
        {
            var process = Process.Start(psi)
                ?? throw new ContexterError($"failed to start '{executable}'");
            if (closeStdin)
            {
                process.StandardInput.Close();
            }
            onStarted(process.Id);
            return process;
        }
        catch (Win32Exception)
        {
            throw new ContexterError($"'{executable}' not found on PATH");
        }
    }
}
