using System.Text.Json;

namespace LlmContexter.Agents.Runners;

/// <summary>
/// Headless Codex: `codex exec ... --json` emits JSONL — thread.started
/// carries the thread id, item.completed events carry agent messages; the
/// final message is also written via --output-last-message. Interactive
/// resume is `codex resume &lt;thread_id&gt;`. Codex has no system-prompt flag
/// in exec mode, so a system prompt is prepended to the task prompt.
/// </summary>
public sealed class CodexRunner : AgentRunner
{
    public override string Tool => "codex";

    public override RunResult Run(RunKind kind, string model, string prompt, string? systemPrompt,
        string[]? extraArgs, IReadOnlyDictionary<string, string> env, Action<int> onStarted, bool quiet)
    {
        // codex has no per-command allow rule; whether spawn can run depends on
        // the sandbox the user configures via args (e.g. --full-auto)
        if (systemPrompt is not null)
            prompt = $"{systemPrompt}\n\n---\n\n{prompt}";

        var lastMessageFile = Path.GetTempFileName();
        try
        {
            var args = new List<string> { "exec", prompt, "--model", model, "--json", "--output-last-message", lastMessageFile };
            if (extraArgs is not null)
                args.AddRange(extraArgs);

            using var process = StartProcess("codex", args, env, onStarted, redirectStdout: true);

            string? threadId = null;
            while (process.StandardOutput.ReadLine() is { } line)
            {
                if (line.Length == 0 || line[0] != '{') continue;
                JsonDocument doc;
                try { doc = JsonDocument.Parse(line); }
                catch (JsonException) { continue; }
                using (doc)
                {
                    var root = doc.RootElement;
                    var type = root.TryGetProperty("type", out var t) ? t.GetString() : null;
                    if (type == "thread.started" && root.TryGetProperty("thread_id", out var tid))
                        threadId = tid.GetString();
                    else if (!quiet && type == "item.completed" &&
                             root.TryGetProperty("item", out var item) &&
                             ItemType(item) == "agent_message" &&
                             item.TryGetProperty("text", out var text))
                        Console.WriteLine(text.GetString());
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
    private static string? ItemType(System.Text.Json.JsonElement item) =>
        item.TryGetProperty("item_type", out var a) ? a.GetString()
        : item.TryGetProperty("type", out var b) ? b.GetString()
        : null;

    public override string[] ResumeCommand(string toolSessionId) =>
        new[] { "codex", "resume", toolSessionId };
}
