using System.Text;
using System.Text.Json;

namespace LlmContexter.Sessions;

/// <summary>
/// Renders a captured session transcript (JSONL) into plain "User:/Assistant:"
/// text for replay. Best-effort across tool formats: claude project transcripts
/// (type user/assistant with message.content), codex rollouts (response_item
/// payload messages), and a generic top-level role/content fallback. Lines it
/// cannot interpret are skipped.
/// </summary>
public static class TranscriptRenderer
{
    public static string Render(string transcriptPath)
    {
        var sb = new StringBuilder();
        foreach (var line in File.ReadLines(transcriptPath))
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
                var (role, text) = ExtractTurn(doc.RootElement);
                if (role is null || string.IsNullOrWhiteSpace(text))
                {
                    continue;
                }
                sb.Append(role == "user" ? "User:" : "Assistant:").Append('\n');
                sb.Append(text.Trim()).Append("\n\n");
            }
        }
        var rendered = sb.ToString().TrimEnd();
        if (rendered.Length == 0)
        {
            throw new ContexterError($"could not render any conversation turns from {transcriptPath}");
        }
        return rendered;
    }

    private static (string? Role, string? Text) ExtractTurn(JsonElement root)
    {
        if (root.TryGetProperty("isMeta", out var meta) && meta.ValueKind == JsonValueKind.True)
        {
            return (null, null);
        }

        var type = root.TryGetProperty("type", out var t) ? t.GetString() : null;

        // claude: {"type":"user"|"assistant","message":{"role":...,"content":...}}
        if (type is "user" or "assistant" && root.TryGetProperty("message", out var message))
        {
            return (type, ExtractContent(message));
        }

        // codex rollout: {"type":"response_item","payload":{"type":"message","role":...,"content":[...]}}
        if (type == "response_item"
            && root.TryGetProperty("payload", out var payload)
            && payload.TryGetProperty("type", out var pt) && pt.GetString() == "message"
            && payload.TryGetProperty("role", out var role))
        {
            return (role.GetString(), ExtractContent(payload));
        }

        // generic: {"role":...,"content":...}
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
