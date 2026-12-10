using System.Text.Json;
using System.Text.RegularExpressions;
using LlmContexter.Store;

namespace LlmContexter.Harnesses;

/// <summary>
/// pi coding agent (`pi`). Verified against pi 1.8.0 and its bundled docs.
///
/// **Rules.** Global: ~/.pi/agent/AGENTS.md. Project: the repo-root AGENTS.md
/// shared with codex and cursor. Per directory pi loads only the first of
/// AGENTS.override.md, AGENTS.md, CLAUDE.md — so once project sync creates a
/// root AGENTS.md, pi stops reading a root CLAUDE.md in that repo.
///
/// **Skills** go to ~/.agents/skills, the root codex already writes and pi
/// discovers by default. Writing ~/.pi/agent/skills as well would make pi warn
/// about every skill name colliding on each start. The shared root means a
/// shared manifest with codex. A non-default PI_CODING_AGENT_DIR is not honored.
///
/// **Sessions** live under ~/.pi/agent/sessions/--&lt;cwd slug&gt;--/&lt;ts&gt;_&lt;id&gt;.jsonl;
/// the first line is a session header recording the cwd. Subagent extensions
/// write child sessions into subdirectories — those are never recorded.
///
/// **Headless** is `pi --mode json`: a session header, then events, where
/// message_end carries each final message. pi never asks for tool approval and
/// skips its project-trust prompt outside interactive mode, but it does read
/// piped stdin, so stdin is closed. Resume is `pi --session &lt;id&gt;`.
/// </summary>
internal sealed class PiHarness : Harness
{
    public override string Name => "pi";

    private static string AgentDir => Path.Combine(Paths.Home, ".pi", "agent");
    public override string RulesFile => Path.Combine(AgentDir, "AGENTS.md");
    public override string ProjectRulesRelativePath => "AGENTS.md";

    private static string SkillsRoot => Path.Combine(Paths.Home, ".agents", "skills");
    public override string? PrunableSkillsRoot => SkillsRoot;
    public override string ManifestName => "codex";

    public override List<string> SyncSkills(IReadOnlyList<Skill> skills) => CopySkillsTo(SkillsRoot, skills);

    public override int ImportSkills() => ImportSkillsFrom(Path.Combine(AgentDir, "skills"));

    private static readonly Regex SessionFileName = new(@"^\d{4}-\d{2}-\d{2}T[\d-]+Z_(?<id>.+)\.jsonl$");

    private static string CwdDir(string cwd) =>
        Path.Combine(AgentDir, "sessions",
            $"--{cwd.TrimStart('/').Replace('/', '-').Replace('\\', '-').Replace(':', '-')}--");

    /// <summary>
    /// Top-level session files of this cwd's directory. The slug is lossy
    /// (/a-b and /a/b collide), so the header's cwd must match as well.
    /// </summary>
    public override IEnumerable<string> FindSessionTranscripts(string cwd, DateTime sinceUtc)
    {
        var dir = CwdDir(cwd);
        if (!Directory.Exists(dir))
        {
            return Enumerable.Empty<string>();
        }
        return Directory.GetFiles(dir, "*.jsonl")
            .Where(f => SessionFileName.IsMatch(Path.GetFileName(f))
                        && File.GetLastWriteTimeUtc(f) >= sinceUtc
                        && SessionCwd(f) == cwd);
    }

    /// <summary>
    /// Strict live lookup: the one file of this cwd written since the session
    /// started, or null when there are several. Creation time cannot tell them
    /// apart — pi creates the file only at the first message, and a resumed
    /// session appends to a file created long before.
    /// </summary>
    public override string? FindLiveTranscript(string cwd, DateTime startedUtc)
    {
        var candidates = FindSessionTranscripts(cwd, startedUtc).Take(2).ToList();
        return candidates.Count == 1 ? candidates[0] : null;
    }

    private static string? SessionCwd(string path)
    {
        try
        {
            using var reader = new StreamReader(path);
            if (reader.ReadLine() is not { } first)
            {
                return null;
            }
            using var doc = JsonDocument.Parse(first);
            return doc.RootElement.TryGetProperty("cwd", out var cwd) ? cwd.GetString() : null;
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            return null;
        }
    }

    public override string? TryExtractSessionId(string transcriptPath)
    {
        var match = SessionFileName.Match(Path.GetFileName(transcriptPath));
        return match.Success ? match.Groups["id"].Value : null;
    }

    public override string[]? ResumeCommand(string sessionId) =>
        new[] { "pi", "--session", sessionId };

    /// <summary>
    /// The router gets no tools so it can only classify. pi reads arguments
    /// starting with '@' as files even after `--`, so such a prompt gets a
    /// leading space.
    /// </summary>
    public override RunResult RunHeadless(RunKind kind, string model, string prompt, string? systemPrompt,
        string[]? extraArgs, IReadOnlyDictionary<string, string> env, Action<int> onStarted, bool quiet)
    {
        var args = new List<string> { "--mode", "json", "--model", model };
        if (kind == RunKind.Router)
        {
            args.Add("--no-tools");
        }
        if (systemPrompt is not null)
        {
            args.Add("--append-system-prompt");
            args.Add(systemPrompt);
        }
        if (extraArgs is not null)
        {
            args.AddRange(extraArgs);
        }
        args.Add("--");
        args.Add(prompt.StartsWith('@') ? " " + prompt : prompt);

        using var process = StartProcess("pi", args, env, onStarted, redirectStdout: true, closeStdin: true);

        string? sessionId = null, result = null;
        foreach (var root in Jsonl.Read(process.StandardOutput))
        {
            var type = root.TryGetProperty("type", out var t) ? t.GetString() : null;
            if (type == "session" && root.TryGetProperty("id", out var id))
            {
                sessionId = id.GetString();
            }
            else if (type == "message_end" && AssistantText(root) is { Length: > 0 } text)
            {
                result = text;
                if (!quiet)
                {
                    Console.WriteLine(text);
                }
            }
        }
        process.WaitForExit();
        return new RunResult(process.ExitCode, sessionId, result);
    }

    private static string? AssistantText(JsonElement root)
    {
        if (!root.TryGetProperty("message", out var message)
            || !message.TryGetProperty("role", out var role) || role.GetString() != "assistant"
            || !message.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
        {
            return null;
        }
        var parts = content.EnumerateArray()
            .Where(p => p.TryGetProperty("type", out var pt) && pt.GetString() == "text"
                        && p.TryGetProperty("text", out _))
            .Select(p => p.GetProperty("text").GetString());
        return string.Join("\n", parts).Trim();
    }
}
