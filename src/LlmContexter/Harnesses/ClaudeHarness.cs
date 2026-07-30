using System.Text.Json;
using LlmContexter.Agents;
using LlmContexter.Store;

namespace LlmContexter.Harnesses;

/// <summary>
/// Claude Code. Rules: ~/.claude/CLAUDE.md (loaded globally by the CLI).
/// Skills: ~/.claude/skills/&lt;name&gt;/SKILL.md — same layout as the canonical
/// store, so skills are copied through verbatim. Headless:
/// `claude -p ... --output-format stream-json` emits NDJSON — a system/init
/// event carrying session_id, assistant events with message content, and a
/// final result event. Interactive resume is `claude --resume &lt;session_id&gt;`.
/// </summary>
public sealed class ClaudeHarness : Harness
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
        {
            written.AddRange(CopyTree(skill.Dir, Path.Combine(SkillsRoot, skill.Name)));
        }
        return written;
    }

    /// <summary>Transcripts land in a per-cwd directory: the path with every non-alphanumeric character flattened to '-'.</summary>
    private static string CwdDir(string cwd) =>
        Path.Combine(Paths.Home, ".claude", "projects",
            new string(cwd.Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()));

    public override IEnumerable<string> FindSessionTranscripts(string cwd, DateTime sinceUtc)
    {
        var root = Path.Combine(Paths.Home, ".claude", "projects");
        if (!Directory.Exists(root))
        {
            return Enumerable.Empty<string>();
        }
        // Search only this cwd's directory when it exists so concurrent sessions
        // elsewhere aren't swept up; fall back to the whole tree if the slug guess
        // misses. Safe here because the caller bounds results by the launch window.
        var cwdDir = CwdDir(cwd);
        var searchRoot = Directory.Exists(cwdDir) ? cwdDir : root;
        return Directory.GetFiles(searchRoot, "*.jsonl", SearchOption.AllDirectories)
            .Where(f => File.GetLastWriteTimeUtc(f) >= sinceUtc);
    }

    /// <summary>
    /// Strict live lookup: this cwd's directory only, never the whole tree, so a
    /// hit provably belongs to a session started here. Among several, the one
    /// whose file was created closest to the session's start.
    /// </summary>
    public override string? FindLiveTranscript(string cwd, DateTime startedUtc)
    {
        var dir = CwdDir(cwd);
        if (!Directory.Exists(dir))
        {
            return null;
        }
        return Directory.GetFiles(dir, "*.jsonl")
            .OrderBy(f => Math.Abs((File.GetCreationTimeUtc(f) - startedUtc).Ticks))
            .FirstOrDefault();
    }

    // The transcript filename is the session id (<session-id>.jsonl).
    public override string? TryExtractSessionId(string transcriptPath) =>
        Path.GetFileNameWithoutExtension(transcriptPath);

    public override int ImportSkills()
    {
        if (!Directory.Exists(SkillsRoot))
        {
            return 0;
        }
        var count = 0;
        foreach (var dir in Directory.GetDirectories(SkillsRoot))
        {
            if (!File.Exists(Path.Combine(dir, "SKILL.md")))
            {
                continue;
            }
            CopyTree(dir, Path.Combine(Paths.SkillsDir, Path.GetFileName(dir)));
            count++;
        }
        return count;
    }

    public override string[]? ResumeCommand(string sessionId) =>
        new[] { "claude", "--resume", sessionId };

    /// <summary>Delegation is advertised in the prompt, so it must also be permitted —
    /// headless runs cannot ask. Narrow rules: only our own spawn command, by
    /// bare name and by the exact path of the running binary.</summary>
    private static string SpawnPermissions =>
        $"Bash(llm-contexter agents spawn:*),Bash({SelfExe.Path} agents spawn:*)";

    public override RunResult RunHeadless(RunKind kind, string model, string prompt, string? systemPrompt,
        string[]? extraArgs, IReadOnlyDictionary<string, string> env, Action<int> onStarted, bool quiet)
    {
        var args = new List<string> { "-p", prompt, "--model", model, "--output-format", "stream-json", "--verbose" };
        if (kind == RunKind.Router)
        {
            // the router only classifies — never let it wander off doing work
            args.AddRange(new[] { "--max-turns", "1" });
        }
        else
        {
            args.AddRange(new[] { "--allowedTools", SpawnPermissions });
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

        using var process = StartProcess("claude", args, env, onStarted, redirectStdout: true);

        string? sessionId = null, result = null;
        var denials = new List<string>();
        while (process.StandardOutput.ReadLine() is { } line)
        {
            if (line.Length == 0 || line[0] != '{')
            {
                continue;
            }
            JsonDocument doc;
            try { doc = JsonDocument.Parse(line); }
            catch (JsonException) { continue; }
            using (doc)
            {
                var root = doc.RootElement;
                var type = root.TryGetProperty("type", out var t) ? t.GetString() : null;
                switch (type)
                {
                    case "system" when root.TryGetProperty("session_id", out var sid):
                        sessionId = sid.GetString();
                        break;
                    case "assistant" when !quiet:
                        if (root.TryGetProperty("message", out var msg) &&
                            msg.TryGetProperty("content", out var content) &&
                            content.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var part in content.EnumerateArray())
                            {
                                if (part.TryGetProperty("type", out var pt) && pt.GetString() == "text")
                                {
                                    Console.WriteLine(part.GetProperty("text").GetString());
                                }
                            }
                        }
                        break;
                    case "result":
                        if (root.TryGetProperty("result", out var r) && r.ValueKind == JsonValueKind.String)
                        {
                            result = r.GetString();
                        }
                        if (root.TryGetProperty("permission_denials", out var pd) && pd.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var denial in pd.EnumerateArray())
                            {
                                var tool = denial.TryGetProperty("tool_name", out var tn) ? tn.GetString() : "?";
                                var detail = denial.TryGetProperty("tool_input", out var ti) &&
                                             ti.TryGetProperty("command", out var cmd)
                                    ? cmd.GetString()
                                    : denial.TryGetProperty("tool_input", out var raw) ? raw.GetRawText() : "";
                                denials.Add($"{tool}: {detail}");
                            }
                        }
                        break;
                }
            }
        }
        process.WaitForExit();
        return new RunResult(process.ExitCode, sessionId, result, denials.Count > 0 ? denials : null);
    }
}
