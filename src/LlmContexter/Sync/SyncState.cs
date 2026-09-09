using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LlmContexter.Store;

namespace LlmContexter.Sync;

/// <summary>
/// Per-harness manifest of files we wrote on the last sync, so skills removed
/// from the canonical store also get removed from the harness's directory
/// without ever touching files the user created themselves.
/// </summary>
internal sealed class SyncState
{
    public List<string> Files { get; set; } = new();

    /// <summary>
    /// Absolute path -> SHA-256 of the content we last wrote there. Lets project
    /// sync tell a routine store update (on-disk content still matches what we
    /// wrote) from an independent edit (someone changed it behind our back),
    /// so the override safeguard only fires on the latter. Unused by skill sync.
    /// </summary>
    public Dictionary<string, string> Hashes { get; set; } = new();

    /// <summary>
    /// Manifest name for a project's repo sync — the doc files and entrypoint
    /// hashes we wrote for one project, kept apart from the per-harness manifests.
    /// </summary>
    public static string ProjectManifest(string projectName) => $"project-{projectName}";

    private static string FileFor(string harness) =>
        Path.Combine(Paths.StateDir, $"{harness}.manifest.json");

    public static SyncState Load(string harness)
    {
        var file = FileFor(harness);
        if (!File.Exists(file))
        {
            return new SyncState();
        }
        try
        {
            return JsonSerializer.Deserialize<SyncState>(File.ReadAllText(file)) ?? new SyncState();
        }
        catch (JsonException)
        {
            return new SyncState();
        }
    }

    public void Save(string harness)
    {
        Directory.CreateDirectory(Paths.StateDir);
        File.WriteAllText(FileFor(harness),
            JsonSerializer.Serialize(this, JsonOptions.Indented));
    }

    /// <summary>SHA-256 hex of a string, used to record what we last wrote to a path.</summary>
    public static string Hash(string content) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
}
