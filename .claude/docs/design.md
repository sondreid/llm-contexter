# Design detail

Read [docs/architecture.md](../../docs/architecture.md) first — that's the
user-facing design. This file covers the reasoning that matters when changing
the code.

## Data flow

```
~/.llm-contexter/userrules.md ──┐
~/.llm-contexter/skills/<n>/ ───┤  SyncEngine.Sync(adapter)
                                ├──► managed block in adapter.RulesFile
state/<tool>.manifest.json ◄────┤──► adapter.SyncSkills() file writes
                                └──► stale-file deletion (manifest diff)
```

`import <tool>` is the reverse: unmanaged rules content + native skills are
copied *into* the store, and the tool's rules file is rewritten as a pure
managed block ("adoption") so the next sync doesn't duplicate content.

Project docs (`Sync/ProjectSync.cs`) reuse the same primitives but target a
*repo* instead of `~`: `projects/<name>/PROJECT.md` → managed block in the
repo's `CLAUDE.md` / `AGENTS.md` / `.grok/GROK.md` (root-level files verified
against each tool's docs — codex does NOT use a `.codex/` dir for docs),
`projects/<name>/docs/` → repo `.claude/docs/` with an index in the block.
Strictly store → repo; `project <name>` prints the store path on **stdout**
(creation chatter goes to stderr) so it composes with `$EDITOR (...)`.

## Decisions and their reasons

- **Canonical skill format = Claude's layout** (`skills/<name>/SKILL.md` with
  YAML frontmatter). It's the richest format in use; codex prompts and
  similar are subsets, so down-conversion (frontmatter strip in
  `Store/Markdown.cs`) is acceptable, up-conversion would be lossy.
- **Copy-based sync, not symlinks.** Symlinks would propagate edits for free,
  but break on Windows and make "which files are ours" ambiguous. Copies +
  manifest are explicit and portable.
- **Sync runs on every launch.** It's idempotent and cheap (string compare
  before write), so the wrapper guarantees freshness instead of asking the
  user to remember `sync`.
- **`userrules.md.bak`** — `CanonicalStore.SaveUserRules` backs up the previous
  canonical rules before overwriting, because `import` clobbers it.
- **Errors** are thrown as `ContexterError` and rendered as one `error:` line,
  exit code 1. Anything else crashing with a stack trace is a bug.
- **Console output convention:** every sync line is prefixed `[<tool>]`;
  commands end with a hint for the natural next command where applicable.

## Agents mode (`Agents/`)

- **Runner = the per-CLI headless knowledge.** `Runners/ClaudeRunner` parses
  `--output-format stream-json` NDJSON (`system` event → `session_id`,
  `assistant` → streamed text, `result` → final message). `Runners/CodexRunner`
  parses `codex exec --json` JSONL (`thread.started` → id, `item.completed`
  agent messages → streamed text) and reads the final message from
  `--output-last-message`. These flag/event shapes were verified against the
  official docs (June 2026); they are the most churn-prone code in the repo —
  re-verify against the CLIs when something breaks.
- **No daemon.** Each llm-contexter process runs its session in the foreground
  and updates its own row; SQLite WAL handles concurrent base+sub writers.
  Orphan detection (running row, dead pid) happens in `list`/`show`.
- **Recursion plumbing**: `LLM_CONTEXTER_SESSION` (parent row id) and
  `LLM_CONTEXTER_DEPTH` env vars travel through the wrapped CLI into any
  `agents spawn` it runs. `spawn` prints only the final result on stdout
  because stdout *is* the calling model's command output; progress goes to
  stderr.
- **Kill ordering**: the row is marked `killed` before the process is killed,
  and `Execute` re-checks the row status before completing, so the dying
  wrapper can't overwrite `killed` with `failed`.
- **Router tolerance**: answers are trimmed, lowercased, and stripped of
  trailing punctuation; one retry with a stricter nudge; then a hard error —
  never a silent default tier.
- **Delegation must be advertised, permitted, and verbatim — all three.**
  Field-tested failure: run from inside a repo whose CLAUDE.md teaches
  `dotnet run --project ...`, and the model reconstructs the spawn command
  that way → denied → it falls back to its built-in Agent tool, doing the
  work invisibly outside our tracking. Hence `SelfExe.Path`: the prompt note
  quotes the exact path of the running binary, the `--allowedTools` rule
  allows both that path and the bare name, and the note explicitly forbids
  reconstruction. Denied calls are recorded per-command (`denial_details`)
  and shown by `agents show` — diagnose from there, not from transcripts.

## Known limitations (accepted for the POC)

- The wrapper stays resident during the child's lifetime (.NET cannot
  `execvp`); Ctrl+C is suppressed in the parent so the child TUI gets it.
- `Markdown.ReadFrontmatterValue` is a line scanner, not a YAML parser. Fine
  for `description:`; do not extend it for nested values — at that point take
  a real parser into consideration (and weigh invariant #4).
- Grok's `~/.grok/GROK.md` rules path is an assumption; grok CLI conventions
  are unsettled. It's isolated in `GrokAdapter` — fix it there if wrong.
- `import` overwrites canonical skills with the tool's versions without
  merging. Last import wins.
