# Memories

Memories make knowledge from one session reusable in the next, regardless of
which CLI produced or consumes it. This is the shipped form of the "context
retention" design in [context-and-delegation.md](context-and-delegation.md).

Two layers, on purpose:

1. **Memories** — small, curated markdown briefings (`memories/<name>.md`).
   This is what models read back. A memory is a *briefing, not a transcript*:
   a few paragraphs of distilled findings.
2. **Captured sessions** — raw transcripts of sessions started through
   llm-contexter (`memories/sessions/`). The archive that distillation can
   draw on, and a record that survives the tools rotating their own session
   files.

## Store layout

```
~/.llm-contexter/memories/
├── MEMORY.md                    # generated index — one line per memory
├── <name>.md                    # frontmatter: description, scope, created, updated
└── sessions/<tool>/<session-id>/
    ├── transcript.jsonl         # copied from the tool's native session file
    └── meta.json                # tool, cwd, exit code, native path, captured time
```

A memory's `scope` is `global` or `project:<repo>` (the git root's directory
name). `memory list` hides other projects' memories unless `--all` is given.

## Commands

| Command | What it does |
| --- | --- |
| `memory list [--all]` | Names + descriptions, project-scoped entries filtered to the cwd's repo |
| `memory search "<q>"` | Case-insensitive match on name, description, and body |
| `memory show <name>` | Print one memory's body (stdout is just the body, pipeable) |
| `memory save <name> [--desc <d>] [--project <repo>] [--file <path>]` | Upsert a memory; body on stdin unless `--file`. Re-syncs all tools |
| `memory rm <name>` | Delete a memory; re-syncs all tools |
| `memory path` | Print the memories directory |
| `memory sessions list` | Captured sessions overview |
| `memory sessions prune [--days <n>]` | Delete captures older than n days (default 30) |

## How memories reach a session

Two delivery paths, both riding existing machinery:

- **The `memory` skill.** A built-in skill is seeded into the canonical store
  (`skills/memory/SKILL.md`) on first sync and distributed like any other
  skill — a Claude skill, a Codex `/memory` prompt. It teaches the model to
  shell out to `llm-contexter memory ...`. Seeding is write-if-missing, so you
  can edit the skill text and your version wins.
- **Index injection.** Once at least one memory exists, a short section listing
  every memory (name + one-line description) is appended to the userrules in
  each tool's managed rules block. Models see *what exists* in every session
  for a few hundred tokens and fetch bodies on demand. This is also the entire
  integration for tools without a skill concept (grok).

Saving or removing a memory re-syncs all tools immediately, so a memory
created from inside a Claude session is visible to Codex without any further
step. The sync is best-effort per tool: a sandboxed session (Codex makes
`~/.codex` read-only from inside its own sandbox) can't update that tool's
files, but every launch re-syncs, so it catches up the next time the tool
starts.

## Session capture

`llm-contexter <tool>` is resident for the whole session, so capture needs no
hooks: the wrapper records the start time, and after the child exits it copies
any native transcript written during that window into `memories/sessions/`
(claude: `~/.claude/projects/<cwd-slug>/*.jsonl`, codex:
`~/.codex/sessions/**/*.jsonl`). Capture is strictly best-effort — it runs
after the child has exited, does nothing but copy files, warns on stderr at
most, and never changes the launch exit code.

## Not yet built

- `memory distill <session-id>` — summarize a captured transcript into a
  `*.pending.md` via the agents-mode small tier, with a review step before it
  enters the index (the context-poisoning guard). The capture archive exists
  precisely so this can be added without new plumbing.
- Automatic capture-time scoping or embedding-based search; `search` is plain
  substring matching for now.
