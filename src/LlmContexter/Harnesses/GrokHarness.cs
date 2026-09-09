using LlmContexter.Store;

namespace LlmContexter.Harnesses;

/// <summary>
/// Grok CLI. Rules: ~/.grok/GROK.md. Grok has no skill/prompt concept we can
/// target yet, so skill sync is a no-op for now, and no headless or resume
/// support (the base class defaults cover both).
/// </summary>
internal sealed class GrokHarness : Harness
{
    public override string Name => "grok";
    public override string RulesFile => Path.Combine(Paths.Home, ".grok", "GROK.md");
    public override string ProjectRulesRelativePath => Path.Combine(".grok", "GROK.md");

    public override bool SupportsSkills => false;

    public override List<string> SyncSkills(IReadOnlyList<Skill> skills) => new();
}
