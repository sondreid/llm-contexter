using System.Text.Json;

namespace LlmContexter.Agents.Runners;

/// <summary>
/// Headless Claude Code: `claude -p ... --output-format stream-json` emits
/// NDJSON — a system/init event carrying session_id, assistant events with
/// message content, and a final result event. Interactive resume is
/// `claude --resume &lt;session_id&gt;`.
/// </summary>
public sealed class ClaudeRunner : AgentRunner
{
    public override string Tool => "claude";

    /// <summary>Delegation is advertised in the prompt, so it must also be permitted —
    /// headless runs cannot ask. Narrow rules: only our own spawn command, by
    /// bare name and by the exact path of the running binary.</summary>
    private static string SpawnPermissions =>
        $"Bash(llm-contexter agents spawn:*),Bash({SelfExe.Path} agents spawn:*)";

    public override RunResult Run(RunKind kind, string model, string prompt, string? systemPrompt,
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
            args.AddRange(extraArgs);

        using var process = StartProcess("claude", args, env, onStarted, redirectStdout: true);

        string? sessionId = null, result = null;
        var denials = new List<string>();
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
                                    Console.WriteLine(part.GetProperty("text").GetString());
                            }
                        }
                        break;
                    case "result":
                        if (root.TryGetProperty("result", out var r) && r.ValueKind == JsonValueKind.String)
                            result = r.GetString();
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

    public override string[] ResumeCommand(string toolSessionId) =>
        new[] { "claude", "--resume", toolSessionId };
}
