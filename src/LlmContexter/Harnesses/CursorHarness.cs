using LlmContexter.Store;

namespace LlmContexter.Harnesses;

/// <summary>
/// Cursor's terminal agent (`cursor-agent`). Verified against cursor-agent
/// 2026.07.01 and the Cursor CLI docs, July 2026.
///
/// **No global rules file.** The CLI reads rules from the *project* only:
/// `.cursor/rules/*.mdc` plus `AGENTS.md` and `CLAUDE.md` at the repo root.
/// User-level rules live in Cursor's app settings, not on disk, and the CLI
/// does not read `~/.cursorrules`. So <see cref="RulesFile"/> is null and
/// userrules reach cursor only through project sync — which is free, because
/// its project entrypoint is the same `AGENTS.md` codex already uses.
///
/// **Skills map one-to-one.** `~/.cursor/skills/&lt;name&gt;/SKILL.md` is the same
/// layout as the canonical store, so skills are copied through verbatim.
/// Cursor's own bundled skills live separately in `~/.cursor/skills-cursor/`
/// with their own manifest — never touched here.
///
/// **No transcript capture.** Cursor stores chats as SQLite under
/// `~/.cursor/chats/&lt;hash&gt;/&lt;uuid&gt;/store.db`, not JSONL, so
/// <see cref="TranscriptRenderer"/> cannot read them and reading them would put
/// SQLite on the launch path (Invariant #4). Capture, `sessions readout` and
/// native resume are therefore unavailable for cursor sessions.
///
/// Headless (`-p --output-format stream-json`) and `--resume &lt;chatId&gt;` exist,
/// so agents-mode support is possible; it is deliberately not implemented until
/// the stream event shape has been verified against a real run.
/// </summary>
public sealed class CursorHarness : Harness
{
    public override string Name => "cursor";

    // The binary is `cursor-agent`; plain `cursor` is the IDE launcher.
    public override string Executable => "cursor-agent";

    public override string? RulesFile => null;

    // Shared with codex on purpose — cursor reads the repo-root AGENTS.md.
    public override string ProjectRulesRelativePath => "AGENTS.md";

    private static string SkillsRoot => Path.Combine(Paths.Home, ".cursor", "skills");
    public override string? PrunableSkillsRoot => SkillsRoot;

    public override List<string> SyncSkills(IReadOnlyList<Skill> skills)
    {
        var written = new List<string>();
        foreach (var skill in skills)
        {
            written.AddRange(CopyTree(skill.Dir, Path.Combine(SkillsRoot, skill.Name)));
        }
        return written;
    }

    public override int ImportSkills()
    {
        if (!Directory.Exists(SkillsRoot))
        {
            return 0;
        }
        var count = 0;
        foreach (var dir in Directory.GetDirectories(SkillsRoot))
        {
            if (!File.Exists(Path.Combine(dir, "SKILL.md")))
            {
                continue;
            }
            CopyTree(dir, Path.Combine(Paths.SkillsDir, Path.GetFileName(dir)));
            count++;
        }
        return count;
    }
}
