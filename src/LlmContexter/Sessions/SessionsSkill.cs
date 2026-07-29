namespace LlmContexter.Sessions;

/// <summary>
/// The built-in `sessions` skill. Seeded and synced exactly like the memory
/// skill (see <see cref="Store.BuiltInSkill"/>). The description is deliberately
/// narrow: a loose one has models reading transcripts out of curiosity, which is
/// expensive and mostly noise.
/// </summary>
public static class SessionsSkill
{
    public const string Name = "sessions";

    public const string SkillMd = """
        ---
        name: sessions
        description: Read what another coding session did, or hand this session's context to a different harness (claude, codex, grok). Use when the user refers to work done in another session or another CLI, asks to continue or pick up earlier work, or asks to move this task to a different harness. Not for browsing — only reach for a session you have a reason to read.
        ---

        # Sessions across harnesses (llm-contexter)

        Every session started through `llm-contexter <harness>` is recorded, and its
        transcript is kept. That means work done in another harness — or in an earlier
        session of your own — is readable from here with your shell tool.

        ## Which session am I in

        `$LLM_CONTEXTER_REGISTRY_SESSION` is this session's id. It is unset if this
        session was not started through llm-contexter.

        ## Read another session

        - `llm-contexter sessions list` — recent sessions: id, harness, status, where they ran
        - `llm-contexter sessions readout <id> --tail 40` — the last 40 turns as text
        - `llm-contexter sessions readout <id>` — the whole conversation

        **Start with `--tail`.** A full transcript can be very long; read all of it only
        when the tail was not enough. Ids accept a unique prefix, so `readout 20260728`
        works if it is unambiguous.

        ## Hand this session to another harness

        When the user wants to continue this work in a different harness, write a
        *briefing* — not a transcript dump. What the task is, what has been
        established, what is still open, what to avoid:

        ```sh
        llm-contexter sessions handoff codex --desc "one line for the list" <<'EOF'
        ...markdown briefing...
        EOF
        ```

        **This does not launch anything, and cannot.** It registers the briefing and
        prints a launch line. Report that line to the user verbatim — they run it in
        their own terminal:

        ```
        llm-contexter codex handoff=last
        ```

        ## Rules

        - A briefing you wrote beats a raw transcript. Only fall back to
          `--from <id>` (which renders that session's transcript instead) when you have
          no context of your own to summarize.
        - One handoff, one target harness. Register two if the work splits.
        - `llm-contexter sessions handoff list` shows what is pending;
          `handoff rm <id>` drops one.
        - Durable knowledge belongs in a memory (`llm-contexter memory save`), not a
          handoff. Handoffs are one-shot and consumed on the next launch.
        """;

    public static void EnsureSeeded() => Store.BuiltInSkill.EnsureSeeded(Name, SkillMd);
}
