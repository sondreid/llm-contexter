using System.Diagnostics;
using Microsoft.Data.Sqlite;

namespace LlmContexter.Agents;

public sealed record AgentSession(
    long Id,
    long? ParentId,
    int Depth,
    string Role,            // router | base | sub
    string? Tier,
    string Tool,
    string Model,
    string Prompt,
    string Cwd,
    int? Pid,
    string? ToolSessionId,
    string Status,          // running | done | failed | killed
    int? ExitCode,
    string? Result,
    string CreatedAt,
    string? EndedAt,
    int Denials,            // tool calls the CLI denied during the run
    string[] DenialDetails);

/// <summary>
/// Session tracking in ~/.llm-contexter/agents/agents.db. Every llm-contexter
/// process updates its own session row; there is no daemon. SQLite (WAL) gives
/// safe concurrent access from base and sub processes.
/// </summary>
public sealed class AgentsDb : IDisposable
{
    private readonly SqliteConnection _conn;

    public AgentsDb()
    {
        Directory.CreateDirectory(Paths.AgentsDir);
        _conn = new SqliteConnection($"Data Source={Paths.AgentsDbFile}");
        _conn.Open();
        Exec("PRAGMA journal_mode=WAL");
        Exec("""
            CREATE TABLE IF NOT EXISTS sessions (
              id              INTEGER PRIMARY KEY AUTOINCREMENT,
              parent_id       INTEGER NULL REFERENCES sessions(id),
              depth           INTEGER NOT NULL DEFAULT 0,
              role            TEXT NOT NULL,
              tier            TEXT NULL,
              tool            TEXT NOT NULL,
              model           TEXT NOT NULL,
              prompt          TEXT NOT NULL,
              cwd             TEXT NOT NULL,
              pid             INTEGER NULL,
              tool_session_id TEXT NULL,
              status          TEXT NOT NULL,
              exit_code       INTEGER NULL,
              result          TEXT NULL,
              created_at      TEXT NOT NULL,
              ended_at        TEXT NULL,
              denials         INTEGER NOT NULL DEFAULT 0,
              denial_details  TEXT NULL
            )
            """);
        AddColumnIfMissing("denials INTEGER NOT NULL DEFAULT 0");
        AddColumnIfMissing("denial_details TEXT NULL");
    }

    private void AddColumnIfMissing(string columnDef)
    {
        try
        {
            Exec($"ALTER TABLE sessions ADD COLUMN {columnDef}");
        }
        catch (SqliteException)
        {
            // column already exists
        }
    }

    public long Insert(long? parentId, int depth, string role, string? tier,
        string tool, string model, string prompt)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO sessions (parent_id, depth, role, tier, tool, model, prompt, cwd, status, created_at)
            VALUES ($parent, $depth, $role, $tier, $tool, $model, $prompt, $cwd, 'running', $now);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$parent", (object?)parentId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$depth", depth);
        cmd.Parameters.AddWithValue("$role", role);
        cmd.Parameters.AddWithValue("$tier", (object?)tier ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$tool", tool);
        cmd.Parameters.AddWithValue("$model", model);
        cmd.Parameters.AddWithValue("$prompt", prompt);
        cmd.Parameters.AddWithValue("$cwd", Directory.GetCurrentDirectory());
        cmd.Parameters.AddWithValue("$now", Now());
        return (long)cmd.ExecuteScalar()!;
    }

    public void SetPid(long id, int pid) =>
        Exec("UPDATE sessions SET pid = $p WHERE id = $id", ("$p", pid), ("$id", id));

    public void SetToolSessionId(long id, string toolSessionId) =>
        Exec("UPDATE sessions SET tool_session_id = $t WHERE id = $id", ("$t", toolSessionId), ("$id", id));

    public void Complete(long id, string status, int? exitCode, string? result,
        IReadOnlyList<string>? denialDetails = null) =>
        Exec("UPDATE sessions SET status = $s, exit_code = $e, result = $r, denials = $d, denial_details = $dd, pid = NULL, ended_at = $now WHERE id = $id",
            ("$s", status), ("$e", (object?)exitCode ?? DBNull.Value),
            ("$r", (object?)result ?? DBNull.Value),
            ("$d", denialDetails?.Count ?? 0),
            ("$dd", denialDetails is { Count: > 0 }
                ? System.Text.Json.JsonSerializer.Serialize(denialDetails)
                : DBNull.Value),
            ("$now", Now()), ("$id", id));

    public AgentSession? Get(long id) =>
        Query("SELECT * FROM sessions WHERE id = $id", ("$id", id)).FirstOrDefault();

    public List<AgentSession> All() =>
        Query("SELECT * FROM sessions ORDER BY id");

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
    public void MarkOrphans()
    {
        foreach (var s in All().Where(s => s.Status == "running"))
        {
            if (s.Pid is int pid && ProcessAlive(pid)) continue;
            Complete(s.Id, "failed", null, s.Result);
        }
    }

    public static bool ProcessAlive(int pid)
    {
        try
        {
            return !Process.GetProcessById(pid).HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static string[] ReadDenialDetails(SqliteDataReader reader)
    {
        var ordinal = reader.GetOrdinal("denial_details");
        if (reader.IsDBNull(ordinal)) return Array.Empty<string>();
        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<string[]>(reader.GetString(ordinal))
                ?? Array.Empty<string>();
        }
        catch (System.Text.Json.JsonException)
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
            cmd.Parameters.AddWithValue(name, value);
        cmd.ExecuteNonQuery();
    }

    private List<AgentSession> Query(string sql, params (string Name, object Value)[] args)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in args)
            cmd.Parameters.AddWithValue(name, value);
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
                Tool: reader.GetString(5),
                Model: reader.GetString(6),
                Prompt: reader.GetString(7),
                Cwd: reader.GetString(8),
                Pid: reader.IsDBNull(9) ? null : reader.GetInt32(9),
                ToolSessionId: reader.IsDBNull(10) ? null : reader.GetString(10),
                Status: reader.GetString(11),
                ExitCode: reader.IsDBNull(12) ? null : reader.GetInt32(12),
                Result: reader.IsDBNull(13) ? null : reader.GetString(13),
                CreatedAt: reader.GetString(14),
                EndedAt: reader.IsDBNull(15) ? null : reader.GetString(15),
                Denials: reader.GetInt32(reader.GetOrdinal("denials")),
                DenialDetails: ReadDenialDetails(reader)));
        }
        return rows;
    }

    public void Dispose() => _conn.Dispose();
}
