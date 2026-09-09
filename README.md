# llm-contexter

A **harness** is a coding CLI you run: Claude Code, Codex, Cursor, Grok.

One set of **userrules**, **skills**, and **memories**, maintained in one place.
Rules and skills are synced to every harness you use; memories stay in the shared
store and are recalled on demand. The CLI is a thin wrapper: run
`llm-contexter claude` and it makes sure claude has your latest rules and skills
before launching it, then captures the session transcript when it exits.

## Status

POC. Implemented: userrules + skills sync, per-repo project doc sets, agents
mode ([docs/agents.md](docs/agents.md)), memories — cross-harness knowledge
retention ([docs/memories.md](docs/memories.md)) — and the session registry
([docs/session-registry.md](docs/session-registry.md)). Transcript distillation
is still design-only — see [docs/](docs/).

## Install

Building requires the .NET 10 SDK. Publish a release build into a directory on
your `PATH`:

```sh
dotnet publish src/LlmContexter -c Release -o ~/.local/bin
llm-contexter status   # verify
```

### Making it durable

- **PATH** — make sure `~/.local/bin` is on your `PATH` permanently:
  - fish: `fish_add_path ~/.local/bin` (persists by itself)
  - bash/zsh: add `export PATH="$HOME/.local/bin:$PATH"` to `~/.bashrc` / `~/.zshrc`
- **Updating** — after pulling or changing the code, re-run the same publish
  command; it overwrites the installed binary in place:

  ```sh
  dotnet publish src/LlmContexter -c Release -o ~/.local/bin
  ```
- **Upgrading Codex skill sync** — after publishing, run `llm-contexter sync codex`.
  Skills now live in `~/.agents/skills/<name>/`, with their metadata and supporting
  files preserved. Generated prompts recorded in the previous Codex manifest are
  removed after copying succeeds; untracked prompts remain. If the manifest is
  missing, no old prompts are removed. Refresh or restart Codex if the skills do
  not appear, then verify them with `/skills` or `$<name>`.

  `import codex` reads native skills from `~/.agents/skills` first, then
  `~/.codex/skills`, and reports duplicate directory names. It excludes `.system`
  and no longer converts custom prompts. Sync warns about same-name legacy skill
  installations and leaves those copies untouched. Import also adopts global
  rules, so use `sync codex`, not `import codex`, for this migration.
- **Upgrading past the harness rename** — one stored key changed name, so
  records written before the rename stop binding: a session shows a blank
  harness and silently loses native resume. Rewrite the key rather than
  deleting the records — the transcripts and native session ids are still
  good:

  ```sh
  cp -R ~/.llm-contexter ~/.llm-contexter.bak         # rollback
  sed -i '' 's/"Tool":/"Harness":/' \
    ~/.llm-contexter/sessions/*.json \
    ~/.llm-contexter/memories/sessions/*/*/meta.json
  rm ~/.llm-contexter/skills/memory/SKILL.md          # reseeds, reworded
  rm ~/.llm-contexter/skills/sessions/SKILL.md        # same, both built-ins
  llm-contexter sync
  ```

  Idempotent — already-migrated records don't match. On Linux use `sed -i`
  without the `''`. Only if you already used agents mode: delete
  `~/.llm-contexter/agents/agents.db` (POC session history) and rename the
  `"tool"` key to `"harness"` in `agents/config.json`.

  Check it worked with `llm-contexter sessions list` — every row should name a
  harness, and any session with a native id should read `native`, not `replay`.
- **No .NET runtime on the target machine?** Publish self-contained instead —
  a single file with the runtime bundled (bigger, but no dependencies):

  ```sh
  dotnet publish src/LlmContexter -c Release --self-contained -r linux-x64 \
    -p:PublishSingleFile=true -o ~/.local/bin
  ```
- **Prefer `llm_contexter` (underscore)?** Add an alias:
  - fish: `alias --save llm_contexter=llm-contexter`
  - bash/zsh: `alias llm_contexter=llm-contexter` in your rc file

The binary has no state of its own — everything lives in `~/.llm-contexter/`,
so reinstalling or updating never loses rules, skills, or projects.

## Quick start

```sh
# Pull your existing Claude rules + skills into the canonical store
llm-contexter import claude

# Push them to every harness (codex gets them in ~/.codex/AGENTS.md, etc.)
llm-contexter sync

# From now on, launch harnesses through the wrapper — it syncs, then execs:
llm-contexter claude
llm-contexter codex --model gpt-5
```

## Commands

| Command | What it does |
| --- | --- |
| `llm-contexter <harness> [args...]` | Sync rules + skills for `<harness>`, then launch it with the remaining args |
| `llm-contexter sync [harness]` | Sync one harness, or all of them |
| `llm-contexter import <harness>` | Adopt a harness's existing rules/skills into the canonical store |
| `llm-contexter rules show\|edit\|path` | Manage the canonical userrules |
| `llm-contexter skills list\|new <name>` | Manage canonical skills |
| `llm-contexter project <name>` | Create a project doc set (first time) and print its store path — open it in your editor |
| `llm-contexter project <name> sync [--force\|--yes]` | Run inside a repo: write the project docs into that repo's harness files |
| `llm-contexter project <name> import [--force\|--yes]` | Run inside a repo: pull that repo's project docs back into the store (repo → store) |
| `llm-contexter project list` | List project doc sets |
| `llm-contexter memory list [--all]\|search <q>\|show <name>` | Recall cross-harness memories; `--all` includes memories scoped to other repos ([docs](docs/memories.md)) |
| `llm-contexter memory save <name> [--desc <d>] [--project <repo>] [--file <path>]` | Save a memory — body on stdin unless `--file`; `--project <repo>` scopes it to one repo, `--global` (the default) keeps it everywhere |
| `llm-contexter memory path` | Print the memories directory |
| `llm-contexter memory sessions list\|prune` | Inspect or clean captured session transcripts |
| `llm-contexter sessions list [--all]` | Tracked sessions, newest first (20 by default) |
| `llm-contexter sessions active` | Sessions whose wrapper process is alive: where, last transcript write, native id |
| `llm-contexter sessions show <id>` | One session's record: harness, status, native id, transcript path, resume tier |
| `llm-contexter sessions readout <id> [--tail <n>]` | Print another session's conversation as text |
| `llm-contexter sessions resume <id> [--harness <name>] [--fresh] [--tail <n>]` | Native resume by default; `--fresh` starts a new tracked session from the transcript |
| `llm-contexter agents "<prompt>"` | Route a task to a small/medium/large model and run it, tracked in SQLite ([docs](docs/agents.md)) |
| `llm-contexter agents list\|show\|resume\|kill <id>` | Inspect, reopen, or stop agent sessions |
| `llm-contexter status` | Store overview + per-harness sync state |

## How it works

The canonical store lives in `~/.llm-contexter/`:

```
~/.llm-contexter/
├── userrules.md          # single source of truth for your rules
├── skills/
│   └── <name>/SKILL.md   # one directory per skill (Claude-style layout)
├── projects/
│   └── <name>/           # PROJECT.md + docs/ for one repo
├── memories/
│   ├── MEMORY.md         # generated index, one line per memory
│   ├── <name>.md         # cross-harness briefings, recalled on demand
│   └── sessions/         # transcripts captured when a wrapped CLI exits
├── sessions/<id>.json    # session registry: every launch and agent run
├── agents/               # agents mode: config.json, starter-prompt.md, agents.db
└── state/                # per-harness sync manifests (managed, don't edit)
```

On sync, rules are written into each harness's native global file **between marker
comments**, so anything you wrote by hand in those files is preserved:

| Harness | Rules file | Skills target |
| --- | --- | --- |
| claude | `~/.claude/CLAUDE.md` | `~/.claude/skills/<name>/` (verbatim copy) |
| codex | `~/.codex/AGENTS.md` | `~/.agents/skills/<name>/` (verbatim copy, invoke as `$<name>`) |
| cursor | none — Cursor keeps user rules in app settings, so its rules are project-level only (`AGENTS.md`) | `~/.cursor/skills/<name>/` (verbatim copy) |
| grok | `~/.grok/GROK.md` | not supported yet |

Skills removed from the store are removed from the harnesses on the next sync —
but only files llm-contexter itself wrote (tracked in `state/`), never yours.

## Agents mode

```sh
llm-contexter agents "refactor the auth module to use the new token format"
# [agents] routing via claude:claude-haiku-4-5 ...
# [agents] tier: large -> claude:claude-opus-4-8
# ... streamed output ...
# [agents] session 7 done — resume with: llm-contexter agents resume 7
```

A cheap starter model classifies the task as `small`/`medium`/`large`; the
matching model from `~/.llm-contexter/agents/config.json` runs it headless via
the CLI you're already logged into. Sessions (including sub-agents the base
model delegates to) are tracked in SQLite — `agents list` to see the tree,
`agents kill <id>` to stop one, `agents resume <id>` to pick it up
interactively. Full reference: [docs/agents.md](docs/agents.md).

## Project docs

Per-repo instructions work the same way, kept under `projects/<name>/` in the
store:

```sh
code (llm-contexter project myapp)      # first call creates it, every call prints the path
cd ~/src/myapp
llm-contexter project myapp sync        # store -> repo
llm-contexter claude project=myapp      # load it into the repo, then launch claude
llm-contexter project myapp import      # repo -> store (adopt a repo's docs into the store)
```

`PROJECT.md` is injected as a managed block into the repo's `.claude/CLAUDE.md`,
`AGENTS.md` (codex) and `.grok/GROK.md` — the project-level files each harness
natively reads. Files in `projects/<name>/docs/` are copied to the repo's
`.claude/docs/` and indexed from the block. Passing `project=<name>` on launch
runs the same sync (for the launched harness) before starting it. If the sync would
overwrite content that already diverges from the store, it asks first —
non-interactive sessions skip it with a warning; add `--force` to
`project <name> sync` to override without prompting. Sync finds the git root from
wherever you run it inside the repo, and existing content in those files
outside the markers is never touched.

`project <name> import` is the reverse — run inside a repo, it pulls that repo's
project rules (the entrypoint file, managed block stripped) and `.claude/docs/`
back into the store, then *adopts* the repo's entrypoint by wrapping it in a
managed block so future syncs manage it in place. It requires a `.git` (so it
knows it's a repo) and asks before overwriting store files that already differ
(`--force` to skip the prompt). Use it to capture docs you authored directly in
a repo into the canonical project.

## Memories

Knowledge from one session, available in the next — no matter which CLI is on
either end:

```sh
# inside any wrapped CLI session, the model (or you) can run:
llm-contexter memory save staging-db --desc "staging Postgres is on port 5433" <<'EOF'
The staging Postgres database listens on 5433, not the default 5432.
EOF
# → saved to the shared store
```

A built-in `memory` skill (synced like any other skill, `$memory` in codex)
teaches models to list and load memories when needed. Memory names, descriptions,
and bodies are not added to global or project rules. Sessions launched through
the wrapper also get their raw transcript captured to `memories/sessions/` on
exit, for future distillation. Full reference: [docs/memories.md](docs/memories.md).

## Sessions

Every launch through the wrapper is a tracked session — registered *before* the
harness starts, so a session you are currently in has an id (the child gets it
as `$LLM_CONTEXTER_REGISTRY_SESSION`) and its transcript is captured on exit.
Agent runs land in the same registry. Full reference:
[docs/session-registry.md](docs/session-registry.md).

**Reading another session:**

```sh
llm-contexter sessions list
llm-contexter sessions readout 20260728-1015 --tail 40
```

This works on a session that is **still running**, not just finished ones — so you
can watch what an agent in another terminal is doing right now. A live transcript is
matched strictly by working directory (claude's per-cwd directory, the `cwd` in a
codex rollout's first line); when none can be attributed the read refuses rather
than return a different project's conversation. `llm-contexter sessions active`
lists the sessions whose wrapper process is alive right now, with the age of their
last transcript write and their native session id — checked against live processes
and files, not stored status.

A built-in `sessions` skill teaches every harness those commands, so a model can
pull up what another agent concluded without you copying anything.

**Continuing a session.** `sessions resume <id>` uses the harness's native resume
when possible. Add `--fresh` to bypass native state and start a new tracked
session from the rendered user/assistant turns; `--harness <name>` sends those
turns to a different harness, which always uses replay. The new session runs in
the source working directory, records the source as its parent, and can limit
replay with `--tail <n>`. A native resume rejects `--tail` instead of ignoring it.

Replay never summarizes: if the rendered transcript exceeds 200,000 bytes it
refuses and names the way out (`--tail <n>`). Raise or lower that ceiling with
`LLM_CONTEXTER_REPLAY_MAX_BYTES` (a positive byte count).

Durable knowledge belongs in a memory; a resume continues one task.

## Docs

- [docs/architecture.md](docs/architecture.md) — current design and how to add a harness
- [docs/memories.md](docs/memories.md) — memories: cross-harness knowledge retention and session capture
- [docs/session-registry.md](docs/session-registry.md) — the session registry: tracking, readout, and the two resume tiers
- [docs/context-and-delegation.md](docs/context-and-delegation.md) — original design doc for context retention and delegation (both since shipped, see status notes)
