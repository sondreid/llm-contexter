namespace LlmContexter.Sessions;

/// <summary>
/// The built-in `sessions` skill. Seeded and synced exactly like the memory
/// skill (see <see cref="Store.BuiltInSkill"/>). The description is deliberately
/// narrow: a loose one has models reading transcripts out of curiosity, which is
/// expensive and mostly noise.
/// </summary>
internal static class SessionsSkill
{
    public const string Name = "sessions";

    public const string SkillMd = """
        ---
        name: sessions
        description: Read what another coding session did, or hand this session's context to a different harness (claude, codex, cursor, grok, pi). Use when the user refers to work done in another session or another CLI, asks to continue or pick up earlier work, or asks to move this task to a different harness. Not for browsing — only reach for a session you have a reason to read.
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
        - `llm-contexter sessions active` — sessions whose wrapper is alive right now: where
          they run, when their transcript was last written, and their native session id.
          This is a check against live processes and transcripts, not a stored status.
        - `llm-contexter sessions readout <id> --tail 40` — the last 40 turns as text
        - `llm-contexter sessions readout <id>` — the whole conversation

        **Start with `--tail`.** A full transcript can be very long; read all of it only
        when the tail was not enough. Ids accept a unique prefix, so `readout 20260728`
        works if it is unambiguous.

        This works on a session that is **still running** — useful for seeing what
        another agent is doing right now, in another terminal. The output is labelled
        as live, and it may have grown by the time you act on it. Claude and codex
        sessions can be read live; when no transcript can be attributed to the
        session's working directory the command refuses rather than guess. Cursor
        keeps its chats in a database llm-contexter does not read, so cursor
        sessions appear in `list` and `active` but have nothing to read out.

        ## Hand a session to another harness

        `llm-contexter sessions resume <id>` uses native resume when the original
        harness supports it. Add `--fresh` to bypass the original harness context and
        start a new tracked session with the rendered conversation as its opening
        prompt. `--harness codex` selects another harness and inherently uses replay.

        **You cannot run this yourself usefully** — it starts an interactive CLI, and
        anything you launch from a tool call has no terminal for the user to type into.
        Give the user the command to run instead.

        Use `--fresh --tail <n>` when the session is long. Native resume rejects
        `--tail` instead of ignoring it. Without `--tail`, replay refuses rather than
        truncate once the rendered transcript exceeds the size cap.

        ## Rules

        - Prefer `--tail` first, for both readout and resume. Whole transcripts are
          large and mostly irrelevant to the question at hand.
        - Durable knowledge belongs in a memory (`llm-contexter memory save`), not in a
          transcript someone has to re-read.
        - If the user wants a distilled briefing rather than a replay, write one and
          save it as a memory — that is what memories are for.
        """;

    public static void EnsureSeeded() => Store.BuiltInSkill.EnsureSeeded(Name, SkillMd);
}
