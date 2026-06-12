using System.Text.Json;

namespace LlmContexter.Sync;

/// <summary>
/// Per-tool manifest of files we wrote on the last sync, so skills removed
/// from the canonical store also get removed from the tool's directory
/// without ever touching files the user created themselves.
/// </summary>
public sealed class SyncState
{
    public List<string> Files { get; set; } = new();

    private static string FileFor(string tool) =>
        Path.Combine(Paths.StateDir, $"{tool}.manifest.json");

    public static SyncState Load(string tool)
    {
        var file = FileFor(tool);
        if (!File.Exists(file)) return new SyncState();
        try
        {
            return JsonSerializer.Deserialize<SyncState>(File.ReadAllText(file)) ?? new SyncState();
        }
        catch (JsonException)
        {
            return new SyncState();
        }
    }

    public void Save(string tool)
    {
        Directory.CreateDirectory(Paths.StateDir);
        File.WriteAllText(FileFor(tool),
            JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}
