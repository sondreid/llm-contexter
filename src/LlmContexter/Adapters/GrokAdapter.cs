using LlmContexter.Store;

namespace LlmContexter.Adapters;

/// <summary>
/// Grok CLI. Rules: ~/.grok/GROK.md. Grok has no skill/prompt concept we can
/// target yet, so skill sync is a no-op for now.
/// </summary>
public sealed class GrokAdapter : ToolAdapter
{
    public override string Name => "grok";
    public override string RulesFile => Path.Combine(Paths.Home, ".grok", "GROK.md");
    public override string ProjectRulesRelativePath => Path.Combine(".grok", "GROK.md");

    public override bool SupportsSkills => false;

    public override List<string> SyncSkills(IReadOnlyList<Skill> skills) => new();
}
