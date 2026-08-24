using System.Security.Cryptography;
using System.Text.Json;

namespace LlmContexter.Store;

public sealed record Session(
    string Id,
    string Harness,
    string? NativeSessionId,
    string Kind,            // launch | continuation | agent-base | agent-sub
    string? Parent,
    string? Model,
    string Cwd,
    string? Project,
    string Status,          // running | done | failed | killed
    int? Pid,               // the llm-contexter wrapper's pid; it is resident for the session's life
    DateTime CreatedUtc,
    DateTime? EndedUtc,
    string? TranscriptPath);

/// <summary>
/// Unified session registry under ~/.llm-contexter/sessions: one &lt;id&gt;.json
/// per session, covering interactive launches and agent runs alike. Plain JSON
/// files — no database — so it is safe to write from the launch path
/// (Invariant #4) and free of write contention across parallel sub-agents.
/// </summary>
public sealed class SessionStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    /// <summary>Sortable id: UTC timestamp plus a short random suffix against same-instant collisions.</summary>
    public static string NewId() =>
        $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Convert.ToHexString(RandomNumberGenerator.GetBytes(2)).ToLowerInvariant()}";

    public void Save(Session session)
    {
        Directory.CreateDirectory(Paths.SessionsDir);
        File.WriteAllText(FileFor(session.Id), JsonSerializer.Serialize(session, Options));
    }

    /// <summary>Exact id, or a unique id prefix.</summary>
    public Session? Get(string id)
    {
        var file = FileFor(id);
        if (File.Exists(file))
        {
            return Load(file);
        }
        var matches = List().Where(s => s.Id.StartsWith(id, StringComparison.Ordinal)).ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    public IReadOnlyList<Session> List()
    {
        if (!Directory.Exists(Paths.SessionsDir))
        {
            return Array.Empty<Session>();
        }
        return Directory.GetFiles(Paths.SessionsDir, "*.json")
            .Select(Load)
            .OfType<Session>()
            .OrderByDescending(s => s.CreatedUtc)
            .ThenByDescending(s => s.Id, StringComparer.Ordinal)
            .ToList();
    }

    private static string FileFor(string id) => Path.Combine(Paths.SessionsDir, $"{id}.json");

    private static Session? Load(string file)
    {
        try
        {
            return JsonSerializer.Deserialize<Session>(File.ReadAllText(file), Options);
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            return null;
        }
    }
}
