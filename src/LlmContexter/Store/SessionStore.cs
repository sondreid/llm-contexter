using System.Security.Cryptography;
using System.Text.Json;

namespace LlmContexter.Store;

/// <summary>
/// One tracked session. <c>Kind</c> is a <see cref="SessionKind"/> value,
/// <c>Status</c> a <see cref="SessionStatus"/> value, and <c>Pid</c> the
/// llm-contexter wrapper's pid, which is resident for the session's life.
/// </summary>
internal sealed record Session(
    string Id,
    string Harness,
    string? NativeSessionId,
    string Kind,
    string? Parent,
    string? Model,
    string Cwd,
    string? Project,
    string Status,
    int? Pid,
    DateTime CreatedUtc,
    DateTime? EndedUtc,
    string? TranscriptPath);

/// <summary>Session status as persisted, lowercase. <c>Stale</c> is derived for display, never written.</summary>
internal static class SessionStatus
{
    public const string Running = "running";
    public const string Done = "done";
    public const string Failed = "failed";
    public const string Killed = "killed";
    public const string Stale = "stale";
}

/// <summary>Session kind as persisted, lowercase.</summary>
internal static class SessionKind
{
    public const string Launch = "launch";
    public const string Continuation = "continuation";
    public const string AgentBase = "agent-base";
    public const string AgentSub = "agent-sub";
}

/// <summary>
/// Unified session registry under ~/.llm-contexter/sessions: one &lt;id&gt;.json
/// per session, covering interactive launches and agent runs alike. Plain JSON
/// files — no database — so it is safe to write from the launch path
/// (Invariant #4) and free of write contention across parallel sub-agents.
/// </summary>
internal static class SessionStore
{
    /// <summary>Env var carrying a session's registry id into the child, so a model can identify its session.</summary>
    public const string RegistrySessionEnv = "LLM_CONTEXTER_REGISTRY_SESSION";

    /// <summary>Sortable id: UTC timestamp plus a short random suffix against same-instant collisions.</summary>
    public static string NewId() =>
        $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Convert.ToHexString(RandomNumberGenerator.GetBytes(2)).ToLowerInvariant()}";

    public static void Save(Session session)
    {
        Directory.CreateDirectory(Paths.SessionsDir);
        File.WriteAllText(FileFor(session.Id), JsonSerializer.Serialize(session, JsonOptions.Indented));
    }

    /// <summary>Exact id, or a unique id prefix.</summary>
    public static Session? Get(string id)
    {
        var file = FileFor(id);
        if (File.Exists(file))
        {
            return Load(file);
        }
        var matches = List().Where(s => s.Id.StartsWith(id, StringComparison.Ordinal)).ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    public static IReadOnlyList<Session> List()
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
            return JsonSerializer.Deserialize<Session>(File.ReadAllText(file), JsonOptions.Indented);
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            return null;
        }
    }
}
