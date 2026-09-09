using System.Text.Json;

namespace LlmContexter.Store;

/// <summary>
/// Serializer settings for the store's own JSON files (sessions, capture meta,
/// sync manifests): indented, PascalCase. The agents config keeps its own
/// camelCase options because existing config.json files are written that way.
/// </summary>
internal static class JsonOptions
{
    public static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
}
