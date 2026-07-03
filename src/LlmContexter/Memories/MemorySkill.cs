namespace LlmContexter.Memories;

/// <summary>
/// The built-in `memory` skill. It is seeded into the canonical store
/// (skills/memory/SKILL.md) on sync and then distributed to every tool by the
/// normal skill sync — a Claude skill, a Codex /memory prompt, and so on.
/// Seeding is write-if-missing so user edits to the skill text survive.
/// </summary>
public static class MemorySkill
{
    public const string Name = "memory";

    private const string SkillMd = """
        ---
        name: memory
        description: Store and recall knowledge shared across coding CLIs (claude, codex, grok) and across sessions. Use when the user says "remember this", "save for later", or asks "what do we know about ...", and when durable findings from this session would help future ones.
        ---

        # Cross-CLI memory (llm-contexter)

        Memories are short, curated markdown briefings shared by every coding CLI on
        this machine. They live in `~/.llm-contexter/memories/` and are accessed by
        running the `llm-contexter` CLI with your shell tool.

        ## Recall

        - `llm-contexter memory list` — names + one-line descriptions (project-scoped entries are filtered to the current repo; add `--all` to see everything)
        - `llm-contexter memory search "<query>"` — case-insensitive match on name, description, and body
        - `llm-contexter memory show <name>` — print one memory's body

        ## Save

        Write a distilled briefing — a few paragraphs of durable findings, never a raw
        transcript. Body on stdin:

        ```sh
        llm-contexter memory save <kebab-name> --desc "one line for the index" <<'EOF'
        ...markdown body...
        EOF
        ```

        Add `--project <repo-dirname>` when the memory only applies to one repo
        (repo-dirname = the git root's directory name). Saving automatically re-syncs
        the memory index and this skill to all CLIs.

        ## Rules

        - Keep memories small and curated; update an existing name rather than saving a near-duplicate.
        - Use kebab-case names (lowercase letters, digits, dashes).
        - `llm-contexter memory rm <name>` deletes a memory that turned out wrong or stale.
        """;

    /// <summary>Writes the skill into the canonical store if it isn't there yet.</summary>
    public static void EnsureSeeded()
    {
        var file = Path.Combine(Paths.SkillsDir, Name, "SKILL.md");
        if (File.Exists(file)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, SkillMd.TrimEnd() + "\n");
    }
}
