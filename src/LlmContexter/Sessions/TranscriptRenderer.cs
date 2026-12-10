using System.Text;
using System.Text.Json;

namespace LlmContexter.Sessions;

/// <summary>
/// Reads a harness's native session transcript (JSONL) into conversation turns and
/// formats them as plain "User:/Assistant:" text. Best-effort across harness
/// formats: claude project transcripts (type user/assistant with
/// message.content), codex rollouts (response_item payload messages), pi
/// sessions (type message with message.role), and a
/// generic top-level role/content fallback. Only user and assistant turns are
/// kept — codex developer prompts and injected context are dropped. Lines it
/// cannot interpret are skipped.
/// </summary>
internal static class TranscriptRenderer
{
    public sealed record Turn(string Role, string Text);

    public static string Render(string transcriptPath) => Format(Turns(transcriptPath));

    public static IReadOnlyList<Turn> Turns(string transcriptPath)
    {
        var turns = new List<Turn>();
        foreach (var root in Jsonl.Read(transcriptPath))
        {
            var (role, text) = ExtractTurn(root);
            if (role is not ("user" or "assistant") || string.IsNullOrWhiteSpace(text) || IsInjectedContext(text))
            {
                continue;
            }
            turns.Add(new Turn(role, text.Trim()));
        }
        if (turns.Count == 0)
        {
            throw new ContexterError($"could not render any conversation turns from {transcriptPath}");
        }
        return turns;
    }

    public static string Format(IEnumerable<Turn> turns)
    {
        var sb = new StringBuilder();
        foreach (var turn in turns)
        {
            sb.Append(turn.Role == "user" ? "User:" : "Assistant:").Append('\n');
            sb.Append(turn.Text).Append("\n\n");
        }
        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// Context codex injects as user messages: the AGENTS.md contents and the
    /// environment block. Neither is something the user typed.
    /// </summary>
    private static readonly string[] InjectedContextPrefixes = { "# AGENTS.md instructions", "<environment_context>" };

    private static bool IsInjectedContext(string text) =>
        InjectedContextPrefixes.Any(p => text.TrimStart().StartsWith(p, StringComparison.Ordinal));

    private static (string? Role, string? Text) ExtractTurn(JsonElement root)
    {
        if (root.TryGetProperty("isMeta", out var meta) && meta.ValueKind == JsonValueKind.True)
        {
            return (null, null);
        }

        var type = root.TryGetProperty("type", out var t) ? t.GetString() : null;

        if (type is "user" or "assistant" && root.TryGetProperty("message", out var message))
        {
            return (type, ExtractContent(message));
        }

        if (type == "message"
            && root.TryGetProperty("message", out var piMessage)
            && piMessage.TryGetProperty("role", out var piRole))
        {
            return (piRole.GetString(), ExtractContent(piMessage));
        }

        if (type == "response_item"
            && root.TryGetProperty("payload", out var payload)
            && payload.TryGetProperty("type", out var pt) && pt.GetString() == "message"
            && payload.TryGetProperty("role", out var role))
        {
            return (role.GetString(), ExtractContent(payload));
        }

        if (root.TryGetProperty("role", out var topRole))
        {
            return (topRole.GetString(), ExtractContent(root));
        }

        return (null, null);
    }

    private static string? ExtractContent(JsonElement holder)
    {
        if (!holder.TryGetProperty("content", out var content))
        {
            return null;
        }
        if (content.ValueKind == JsonValueKind.String)
        {
            return content.GetString();
        }
        if (content.ValueKind != JsonValueKind.Array)
        {
            return null;
        }
        var parts = content.EnumerateArray()
            .Where(p => p.ValueKind == JsonValueKind.Object
                && p.TryGetProperty("type", out var pt)
                && pt.GetString() is "text" or "input_text" or "output_text"
                && p.TryGetProperty("text", out _))
            .Select(p => p.GetProperty("text").GetString())
            .Where(s => !string.IsNullOrWhiteSpace(s));
        return string.Join("\n", parts);
    }
}
