using System.Text.Json;
using System.Text.RegularExpressions;
using LlmContexter.Store;

namespace LlmContexter.Harnesses;

/// <summary>
/// OpenAI Codex CLI. Rules: ~/.codex/AGENTS.md (global instructions).
/// Codex has no skill directories; the closest native concept is custom
/// prompts (~/.codex/prompts/&lt;name&gt;.md), so each skill's SKILL.md body is
/// flattened into one prompt file, invokable as /&lt;name&gt;. Headless:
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

    private static string PromptsDir => Path.Combine(Paths.Home, ".codex", "prompts");

    public override List<string> SyncSkills(IReadOnlyList<Skill> skills)
    {
        var written = new List<string>();
        foreach (var skill in skills)
        {
            var target = Path.Combine(PromptsDir, $"{skill.Name}.md");
            Directory.CreateDirectory(PromptsDir);
            File.WriteAllText(target, Markdown.StripFrontmatter(File.ReadAllText(skill.SkillFile)));
            written.Add(target);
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

    // Rollout filenames embed the thread id: rollout-<timestamp>-<uuid>.jsonl.
    public override string? TryExtractSessionId(string transcriptPath)
    {
        var match = Regex.Match(Path.GetFileNameWithoutExtension(transcriptPath),
            "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");
        return match.Success ? match.Value : null;
    }

    public override int ImportSkills()
    {
        if (!Directory.Exists(PromptsDir))
        {
            return 0;
        }
        var count = 0;
        foreach (var prompt in Directory.GetFiles(PromptsDir, "*.md"))
        {
            var name = Path.GetFileNameWithoutExtension(prompt);
            var dir = Path.Combine(Paths.SkillsDir, name);
            Directory.CreateDirectory(dir);
            var body = File.ReadAllText(prompt).TrimEnd();
            if (!body.StartsWith("---"))
            {
                body = $"---\nname: {name}\ndescription: imported from codex prompt\n---\n\n{body}";
            }
            File.WriteAllText(Path.Combine(dir, "SKILL.md"), body + "\n");
            count++;
        }
        return count;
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
