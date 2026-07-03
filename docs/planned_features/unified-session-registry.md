# Unified session registry

> Status: **planned.** High-level design. Generalizes the session tracking that
> [agents mode](../agents.md) does today (SQLite, headless only) into a single
> registry that also covers ordinary interactive launches, with best-effort
> resume across harnesses.

## Why

Today only *agent* runs are tracked, and only because they run headless and emit
a parseable session id. An ordinary `llm-contexter claude` gives you no handle:
you can't list it, resume it, or hand it anywhere — the wrapper just copies the
transcript on exit and forgets it.

The goal: **every session llm-contexter starts is a first-class, tracked record**
— interactive launches and agents alike — that you can list, inspect, and resume,
and in principle hand to a different harness.

## The model

One generic **session** record per launch, identified by llm-contexter's *own*
id (the native tool session id is just an attribute). Stored as one JSON file
per session under `~/.llm-contexter/sessions/<id>.json` — the same
file-per-item pattern used for memories and skills. File-per-session means no
write contention even with parallel sub-agents, and — crucially — **no database
on the launch path**, so Invariant #4 (SQLite stays off launch/sync) holds by
construction.

A record carries: our id, tool, native session id (if captured), kind
(`launch` / `agent-base` / `agent-sub`), parent, model, cwd, project, status,
timestamps, and the path to the durable transcript copy.

## Capture (post-hoc only)

Capture happens after the session exits, extending the transcript copy the
wrapper already performs:

- The native session id is **read from the captured transcript** — for claude
  the transcript filename *is* the session id; other tools embed it similarly,
  via a small per-adapter extractor. No id is pre-assigned and nothing is
  intercepted mid-session.
- The transcript itself is copied into the store as the **durable chat**, so the
  record survives even if the tool later prunes its own session file.

Capture stays best-effort and strictly after exec (Invariant #6): it only reads
and copies, never changes the launch exit code or blocks.

## Resume — two tiers, honestly labeled

`llm-contexter sessions resume <id>` degrades gracefully:

1. **Native resume (true persistence).** Same tool, native id still valid → the
   tool's own resume (`claude --resume <id>`, `codex resume <id>`). Full
   internal/tool/file state. Reported as **resumed**.
2. **Transcript replay (context transplant).** When native resume can't apply
   (cross-tool, or the id is gone) → render the durable transcript into a single
   primer ("here is the prior conversation, continue from here: …") and launch
   the target harness with it. Lossy — the model *reads about* the conversation
   rather than *being in* it. Reported as **replayed**.

**No distillation.** If the transcript exceeds a size cap, replay **aborts** with
a clear message rather than summarizing. Summarization is deliberately out of
scope here; it belongs with the context-retention work and can be added later as
an upgrade to the replay path.

## Commands

- `llm-contexter sessions list` — all sessions (launches and agents), newest
  first, showing tool, model, status, cwd/project, and whether each is
  resumable (native) or replay-only.
- `llm-contexter sessions show <id>` — full record + transcript location.
- `llm-contexter sessions resume <id>` — native, else replay, else abort.

Agent sessions surface here too, so `sessions` is the one place to see
everything; agents mode keeps its own tree view. Handing a stored session into a
delegated run (`agents … --from-session <id>`) becomes a natural follow-on: the
same native-or-replay primitive seeds the agent.

## Boundaries (not now)

- **No distillation** — over-cap transcripts abort, not summarize.
- **No pre-assigned ids / mid-session interception** — capture is post-hoc only.
- **No true cross-tool persistence** — cross-tool is always the lossy replay
  path; high-fidelity multi-turn replay would need the raw-API/daemon route.
- **No daemon, no owned keys.**

## Constraints to honor

- **Launch path stays lean and dependency-free.** The registry is plain JSON
  files; nothing SQLite touches launch or sync (Invariant #4). Whether agents
  mode also migrates onto this registry (and retires its SQLite dependency
  entirely) or merely writes a mirror record into it is an implementation
  choice — the launch path must not gain a database either way.
- **Headless never prompts** (Invariant #5); **capture is best-effort after
  exec** (Invariant #6); only files we wrote are ever deleted.

## Open questions

- The transcript **size cap** for replay (token/byte threshold) and how it's
  measured.
- How much of the agent SQLite record (denials, depth tree) is folded into the
  unified record vs. left in the agent store.
- Per-adapter detection of **whether native resume is still available** (id
  present and not pruned) before falling back to replay.
