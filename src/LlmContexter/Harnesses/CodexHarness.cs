using System.Text.Json;
using System.Text.RegularExpressions;
using LlmContexter.Store;

namespace LlmContexter.Harnesses;

/// <summary>
/// OpenAI Codex CLI. Rules: ~/.codex/AGENTS.md (global instructions).
/// Skills: ~/.agents/skills/&lt;name&gt;/, copied verbatim from the canonical store.
/// Import also reads user skills from ~/.codex/skills. Headless:
/// `codex exec ... --json` emits JSONL — thread.started carries the thread id,
/// item.completed events carry agent messages; the final message is also
/// written via --output-last-message. Interactive resume is
/// `codex resume &lt;thread_id&gt;`. Codex has no system-prompt flag in exec mode,
/// so a system prompt is prepended to the task prompt.
/// </summary>
public sealed class CodexHarness : Harness
{
    public override string Name => "codex";
    public override string RulesFile => Path.Combine(Paths.Home, ".codex", "AGENTS.md");
    public override string ProjectRulesRelativePath => "AGENTS.md";

    private static string SkillsRoot => Path.Combine(Paths.Home, ".agents", "skills");
    private static string LegacySkillsRoot => Path.Combine(Paths.Home, ".codex", "skills");
    public override string? PrunableSkillsRoot => SkillsRoot;

    public override List<string> SyncSkills(IReadOnlyList<Skill> skills)
    {
        var written = new List<string>();
        foreach (var skill in skills)
        {
            var legacyFile = Path.Combine(LegacySkillsRoot, skill.Name, "SKILL.md");
            if (File.Exists(legacyFile))
            {
                Console.Error.WriteLine(
                    $"[codex] warning: duplicate skill '{skill.Name}' at {legacyFile} — " +
                    $"left unchanged; Codex can discover it alongside {Path.Combine(SkillsRoot, skill.Name)}");
            }
            written.AddRange(CopyTree(skill.Dir, Path.Combine(SkillsRoot, skill.Name)));
        }
        return written;
    }

    public override IEnumerable<string> FindSessionTranscripts(string cwd, DateTime sinceUtc)
    {
        // Rollout files land under date directories (~/.codex/sessions/yyyy/mm/dd/
        // rollout-<ts>-<uuid>.jsonl) with no cwd in the path, so filter by mtime only.
        var root = Path.Combine(Paths.Home, ".codex", "sessions");
        if (!Directory.Exists(root))
        {
            return Enumerable.Empty<string>();
        }
        return Directory.GetFiles(root, "*.jsonl", SearchOption.AllDirectories)
            .Where(f => File.GetLastWriteTimeUtc(f) >= sinceUtc);
    }

    /// <summary>
    /// Strict live lookup: a rollout's first line is a session_meta event whose
    /// payload records the cwd codex was started in, so only rollouts written
    /// for exactly this cwd qualify. Among several (a subagent thread shares its
    /// parent's cwd), the one created closest to the session's start.
    /// </summary>
    public override string? FindLiveTranscript(string cwd, DateTime startedUtc) =>
        FindSessionTranscripts(cwd, startedUtc)
            .Where(f => RolloutCwd(f) == cwd)
            .OrderBy(f => Math.Abs((File.GetCreationTimeUtc(f) - startedUtc).Ticks))
            .FirstOrDefault();

    private static string? RolloutCwd(string rollout)
    {
        try
        {
            using var reader = new StreamReader(rollout);
            if (reader.ReadLine() is not { } first)
            {
                return null;
            }
            using var doc = JsonDocument.Parse(first);
            return doc.RootElement.TryGetProperty("payload", out var payload)
                   && payload.TryGetProperty("cwd", out var cwd)
                ? cwd.GetString()
                : null;
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            return null;
        }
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
        var imported = new HashSet<string>(StringComparer.Ordinal);
        foreach (var root in new[] { SkillsRoot, LegacySkillsRoot })
        {
            if (!Directory.Exists(root))
            {
                continue;
            }
            foreach (var dir in Directory.GetDirectories(root))
            {
                var name = Path.GetFileName(dir);
                if (name == ".system" || !File.Exists(Path.Combine(dir, "SKILL.md")))
                {
                    continue;
                }
                if (!imported.Add(name))
                {
                    Console.Error.WriteLine(
                        $"[codex] warning: skipped duplicate skill '{name}' at {dir} — " +
                        $"imported {Path.Combine(SkillsRoot, name)}");
                    continue;
                }
                CopyTree(dir, Path.Combine(Paths.SkillsDir, name));
            }
        }
        return imported.Count;
    }

    public override string[]? ResumeCommand(string sessionId) =>
        new[] { "codex", "resume", sessionId };

    public override RunResult RunHeadless(RunKind kind, string model, string prompt, string? systemPrompt,
        string[]? extraArgs, IReadOnlyDictionary<string, string> env, Action<int> onStarted, bool quiet)
    {
        // codex has no per-command allow rule; whether spawn can run depends on
        // the sandbox the user configures via args (e.g. --full-auto)
        if (systemPrompt is not null)
        {
            prompt = $"{systemPrompt}\n\n---\n\n{prompt}";
        }

        var lastMessageFile = Path.GetTempFileName();
        try
        {
            var args = new List<string> { "exec", prompt, "--model", model, "--json", "--output-last-message", lastMessageFile };
            if (extraArgs is not null)
            {
                args.AddRange(extraArgs);
            }

            using var process = StartProcess("codex", args, env, onStarted, redirectStdout: true);

            string? threadId = null;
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
                    if (type == "thread.started" && root.TryGetProperty("thread_id", out var tid))
                    {
                        threadId = tid.GetString();
                    }
                    else if (!quiet && type == "item.completed" &&
                             root.TryGetProperty("item", out var item) &&
                             ItemType(item) == "agent_message" &&
                             item.TryGetProperty("text", out var text))
                    {
                        Console.WriteLine(text.GetString());
                    }
                }
            }
            process.WaitForExit();

            var result = File.Exists(lastMessageFile) ? File.ReadAllText(lastMessageFile).Trim() : null;
            return new RunResult(process.ExitCode, threadId, string.IsNullOrEmpty(result) ? null : result);
        }
        finally
        {
            File.Delete(lastMessageFile);
        }
    }

    // codex versions differ on the key name inside item events
    private static string? ItemType(JsonElement item) =>
        item.TryGetProperty("item_type", out var a) ? a.GetString()
        : item.TryGetProperty("type", out var b) ? b.GetString()
        : null;
}
