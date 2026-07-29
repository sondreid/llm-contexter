using System.Text.Json;
using LlmContexter.Harnesses;

namespace LlmContexter.Memories;

/// <summary>
/// After a wrapped CLI exits, copies the native transcripts it produced during
/// the session into memories/sessions/&lt;harness&gt;/&lt;session-id&gt;/. Strictly
/// best-effort: runs only after the child has exited, uses nothing but file
/// copies, and never alters the launch exit code.
/// </summary>
public static class SessionCapture
{
    public sealed record CapturedTranscript(string NativePath, string StoredPath);

    public static IReadOnlyList<CapturedTranscript> Capture(Harness harness, string cwd, DateTime sinceUtc, int exitCode)
    {
        var captured = new List<CapturedTranscript>();
        try
        {
            foreach (var native in harness.FindSessionTranscripts(cwd, sinceUtc))
            {
                var id = Path.GetFileNameWithoutExtension(native);
                var dir = Path.Combine(Paths.MemorySessionsDir, harness.Name, id);
                Directory.CreateDirectory(dir);
                var stored = Path.Combine(dir, "transcript" + Path.GetExtension(native));
                File.Copy(native, stored, overwrite: true);
                File.WriteAllText(Path.Combine(dir, "meta.json"), JsonSerializer.Serialize(new SessionMeta
                {
                    Harness = harness.Name,
                    NativePath = native,
                    Cwd = cwd,
                    ExitCode = exitCode,
                    CapturedUtc = DateTime.UtcNow,
                }, MetaOptions));
                captured.Add(new CapturedTranscript(native, stored));
                Console.Error.WriteLine($"[memory] captured session {harness.Name}/{id}");
            }
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"warning: session capture failed ({e.Message}) — the CLI itself was unaffected");
        }
        return captured;
    }

    public sealed class SessionMeta
    {
        public string Harness { get; set; } = "";
        public string NativePath { get; set; } = "";
        public string Cwd { get; set; } = "";
        public int ExitCode { get; set; }
        public DateTime CapturedUtc { get; set; }
    }

    private static readonly JsonSerializerOptions MetaOptions = new() { WriteIndented = true };

    public sealed record CapturedSession(string Harness, string Id, string Dir, SessionMeta? Meta);

    public static IReadOnlyList<CapturedSession> ListCaptured()
    {
        if (!Directory.Exists(Paths.MemorySessionsDir))
        {
            return Array.Empty<CapturedSession>();
        }
        var sessions = new List<CapturedSession>();
        foreach (var harnessDir in Directory.GetDirectories(Paths.MemorySessionsDir))
        foreach (var sessionDir in Directory.GetDirectories(harnessDir))
        {
            SessionMeta? meta = null;
            var metaFile = Path.Combine(sessionDir, "meta.json");
            if (File.Exists(metaFile))
            {
                try { meta = JsonSerializer.Deserialize<SessionMeta>(File.ReadAllText(metaFile)); }
                catch (JsonException) { /* corrupt meta — still list the capture */ }
            }
            sessions.Add(new CapturedSession(Path.GetFileName(harnessDir), Path.GetFileName(sessionDir), sessionDir, meta));
        }
        return sessions.OrderByDescending(s => s.Meta?.CapturedUtc ?? DateTime.MinValue).ToList();
    }

    /// <summary>Deletes captures older than the cutoff. Returns how many were removed.</summary>
    public static int Prune(DateTime cutoffUtc)
    {
        var pruned = 0;
        foreach (var session in ListCaptured())
        {
            var captured = session.Meta?.CapturedUtc ?? Directory.GetLastWriteTimeUtc(session.Dir);
            if (captured >= cutoffUtc)
            {
                continue;
            }
            Directory.Delete(session.Dir, recursive: true);
            pruned++;
        }
        return pruned;
    }
}
