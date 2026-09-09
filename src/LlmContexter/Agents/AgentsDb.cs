using System.Text.Json;
using LlmContexter.Store;
using Microsoft.Data.Sqlite;

namespace LlmContexter.Agents;

/// <summary>
/// One agent session row. <c>Role</c> is an <see cref="AgentRole"/> value,
/// <c>Status</c> a <see cref="SessionStatus"/> value, and <c>Denials</c> counts
/// the tool calls the wrapped CLI refused during the run.
/// </summary>
internal sealed record AgentSession(
    long Id,
    long? ParentId,
    int Depth,
    string Role,
    string? Tier,
    string Harness,
    string Model,
    string Prompt,
    string Cwd,
    int? Pid,
    string? HarnessSessionId,
    string Status,
    int? ExitCode,
    string? Result,
    string CreatedAt,
    string? EndedAt,
    int Denials,
    string[] DenialDetails);

/// <summary>What an agent session is, as persisted in the row's role column.</summary>
internal static class AgentRole
{
    public const string Router = "router";
    public const string Base = "base";
    public const string Sub = "sub";
}

/// <summary>
/// Session tracking in ~/.llm-contexter/agents/agents.db. Every llm-contexter
/// process updates its own session row; there is no daemon. SQLite (WAL) gives
/// safe concurrent access from base and sub processes.
/// </summary>
internal sealed class AgentsDb : IDisposable
{
    private const string Columns =
        "id, parent_id, depth, role, tier, harness, model, prompt, cwd, pid, " +
        "harness_session_id, status, exit_code, result, created_at, ended_at, denials, denial_details";

    private readonly SqliteConnection _conn;

    public AgentsDb()
    {
        Directory.CreateDirectory(Paths.AgentsDir);
        _conn = new SqliteConnection($"Data Source={Paths.AgentsDbFile}");
        _conn.Open();
        Exec("PRAGMA journal_mode=WAL");
        Exec("""
            CREATE TABLE IF NOT EXISTS sessions (
              id                 INTEGER PRIMARY KEY AUTOINCREMENT,
              parent_id          INTEGER NULL REFERENCES sessions(id),
              depth              INTEGER NOT NULL DEFAULT 0,
              role               TEXT NOT NULL,
              tier               TEXT NULL,
              harness            TEXT NOT NULL,
              model              TEXT NOT NULL,
              prompt             TEXT NOT NULL,
              cwd                TEXT NOT NULL,
              pid                INTEGER NULL,
              harness_session_id TEXT NULL,
              status             TEXT NOT NULL,
              exit_code          INTEGER NULL,
              result             TEXT NULL,
              created_at         TEXT NOT NULL,
              ended_at           TEXT NULL,
              denials            INTEGER NOT NULL DEFAULT 0,
              denial_details     TEXT NULL
            )
            """);
    }

    public long Insert(long? parentId, int depth, string role, string? tier,
        string harness, string model, string prompt)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO sessions (parent_id, depth, role, tier, harness, model, prompt, cwd, status, created_at)
            VALUES ($parent, $depth, $role, $tier, $harness, $model, $prompt, $cwd, $status, $now);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$parent", (object?)parentId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$depth", depth);
        cmd.Parameters.AddWithValue("$role", role);
        cmd.Parameters.AddWithValue("$tier", (object?)tier ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$harness", harness);
        cmd.Parameters.AddWithValue("$model", model);
        cmd.Parameters.AddWithValue("$prompt", prompt);
        cmd.Parameters.AddWithValue("$cwd", Directory.GetCurrentDirectory());
        cmd.Parameters.AddWithValue("$status", SessionStatus.Running);
        cmd.Parameters.AddWithValue("$now", Now());
        return (long)cmd.ExecuteScalar()!;
    }

    public void SetPid(long id, int pid) =>
        Exec("UPDATE sessions SET pid = $p WHERE id = $id", ("$p", pid), ("$id", id));

    public void SetHarnessSessionId(long id, string harnessSessionId) =>
        Exec("UPDATE sessions SET harness_session_id = $h WHERE id = $id", ("$h", harnessSessionId), ("$id", id));

    public void Complete(long id, string status, int? exitCode, string? result,
        IReadOnlyList<string>? denialDetails = null) =>
        Exec("UPDATE sessions SET status = $s, exit_code = $e, result = $r, denials = $d, denial_details = $dd, pid = NULL, ended_at = $now WHERE id = $id",
            ("$s", status), ("$e", (object?)exitCode ?? DBNull.Value),
            ("$r", (object?)result ?? DBNull.Value),
            ("$d", denialDetails?.Count ?? 0),
            ("$dd", denialDetails is { Count: > 0 }
                ? JsonSerializer.Serialize(denialDetails)
                : DBNull.Value),
            ("$now", Now()), ("$id", id));

    public AgentSession? Get(long id) =>
        Query($"SELECT {Columns} FROM sessions WHERE id = $id", ("$id", id)).FirstOrDefault();

    public List<AgentSession> All() =>
        Query($"SELECT {Columns} FROM sessions ORDER BY id");

    public List<AgentSession> Descendants(long id)
    {
        var all = All();
        var result = new List<AgentSession>();
        var queue = new Queue<long>();
        queue.Enqueue(id);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            foreach (var child in all.Where(s => s.ParentId == current))
            {
                result.Add(child);
                queue.Enqueue(child.Id);
            }
        }
        return result;
    }

    /// <summary>Sessions marked running whose process is gone (crash, reboot) become failed.</summary>
    public void FailOrphans()
    {
        foreach (var s in All().Where(s => s.Status == SessionStatus.Running))
        {
            if (s.Pid is int pid && ChildProcess.IsAlive(pid))
            {
                continue;
            }
            Complete(s.Id, SessionStatus.Failed, null, s.Result);
        }
    }

    private static string[] ReadDenialDetails(SqliteDataReader reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal))
        {
            return Array.Empty<string>();
        }
        try
        {
            return JsonSerializer.Deserialize<string[]>(reader.GetString(ordinal))
                ?? Array.Empty<string>();
        }
        catch (JsonException)
        {
            return Array.Empty<string>();
        }
    }

    private static string Now() => DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss");

    private void Exec(string sql, params (string Name, object Value)[] args)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in args)
        {
            cmd.Parameters.AddWithValue(name, value);
        }
        cmd.ExecuteNonQuery();
    }

    private List<AgentSession> Query(string sql, params (string Name, object Value)[] args)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in args)
        {
            cmd.Parameters.AddWithValue(name, value);
        }
        using var reader = cmd.ExecuteReader();
        var rows = new List<AgentSession>();
        while (reader.Read())
        {
            rows.Add(new AgentSession(
                Id: reader.GetInt64(0),
                ParentId: reader.IsDBNull(1) ? null : reader.GetInt64(1),
                Depth: reader.GetInt32(2),
                Role: reader.GetString(3),
                Tier: reader.IsDBNull(4) ? null : reader.GetString(4),
                Harness: reader.GetString(5),
                Model: reader.GetString(6),
                Prompt: reader.GetString(7),
                Cwd: reader.GetString(8),
                Pid: reader.IsDBNull(9) ? null : reader.GetInt32(9),
                HarnessSessionId: reader.IsDBNull(10) ? null : reader.GetString(10),
                Status: reader.GetString(11),
                ExitCode: reader.IsDBNull(12) ? null : reader.GetInt32(12),
                Result: reader.IsDBNull(13) ? null : reader.GetString(13),
                CreatedAt: reader.GetString(14),
                EndedAt: reader.IsDBNull(15) ? null : reader.GetString(15),
                Denials: reader.GetInt32(16),
                DenialDetails: ReadDenialDetails(reader, 17)));
        }
        return rows;
    }

    public void Dispose() => _conn.Dispose();
}
