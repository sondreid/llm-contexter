namespace LlmContexter.Memories;

/// <summary>
/// The built-in `memory` skill. It is seeded into the canonical store
/// (skills/memory/SKILL.md) on sync and then distributed to every harness by
/// the normal skill sync — a Claude skill, a Codex /memory prompt, and so on.
/// Seeding is write-if-missing so user edits to the skill text survive; an
/// already-seeded copy is therefore NOT updated when this text changes.
/// </summary>
internal static class MemorySkill
{
    public const string Name = "memory";

    private const string SkillMd = """
        ---
        name: memory
        description: Store and recall knowledge shared across harnesses (claude, codex, cursor, grok, pi) and across sessions. Use when the user says "remember this", "save for later", or asks "what do we know about ...", and when durable findings from this session would help future ones.
        ---

        # Cross-harness memory (llm-contexter)

        Memories are short, curated markdown briefings shared by every harness (a
        coding CLI — claude, codex, cursor, grok, pi) on this machine. They live in
        `~/.llm-contexter/memories/` and are accessed by running the `llm-contexter`
        CLI with your shell tool.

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

        Use `--file <path>` instead of stdin when the body is already a file. Add
        `--project <repo-dirname>` when the memory only applies to one repo
        (repo-dirname = the git root's directory name); `--global` is the default.
        Saving automatically re-syncs the available skills to every harness.
        Memory content is never added to rules.

        ## Rules

        - Keep memories small and curated; update an existing name rather than saving a near-duplicate.
        - Use kebab-case names (lowercase letters, digits, dashes).
        - `llm-contexter memory rm <name>` deletes a memory that turned out wrong or stale.
        """;

    public static void EnsureSeeded() => Store.BuiltInSkill.EnsureSeeded(Name, SkillMd);
}
