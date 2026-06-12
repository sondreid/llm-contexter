# llm-contexter

One set of **userrules** and **skills**, maintained in one place and synced to every
coding CLI you use (Claude Code, Codex, Grok). The CLI is a thin wrapper: run
`llm-contexter claude` and it makes sure claude has your latest rules and skills
before launching it.

## Status

POC. Userrules + skills sync is implemented; context retention and model
delegation are design docs only — see [docs/](docs/).

## Build & install

Requires the .NET 8 SDK.

```sh
dotnet build src/LlmContexter
# or produce a single self-contained binary:
dotnet publish src/LlmContexter -c Release -o ~/.local/bin --self-contained -p:PublishSingleFile=true
```

## Quick start

```sh
# Pull your existing Claude rules + skills into the canonical store
llm-contexter import claude

# Push them to every tool (codex gets them in ~/.codex/AGENTS.md, etc.)
llm-contexter sync

# From now on, launch tools through the wrapper — it syncs, then execs:
llm-contexter claude
llm-contexter codex --model gpt-5
```

## Commands

| Command | What it does |
| --- | --- |
| `llm-contexter <tool> [args...]` | Sync rules + skills for `<tool>`, then launch it with the remaining args |
| `llm-contexter sync [tool]` | Sync one tool, or all of them |
| `llm-contexter import <tool>` | Adopt a tool's existing rules/skills into the canonical store |
| `llm-contexter rules show\|edit\|path` | Manage the canonical userrules |
| `llm-contexter skills list\|new <name>` | Manage canonical skills |
| `llm-contexter project <name>` | Create a project doc set (first time) and print its store path — open it in your editor |
| `llm-contexter project <name> sync` | Run inside a repo: write the project docs into that repo's tool files |
| `llm-contexter project list` | List project doc sets |
| `llm-contexter status` | Store overview + per-tool sync state |

## How it works

The canonical store lives in `~/.llm-contexter/`:

```
~/.llm-contexter/
├── userrules.md          # single source of truth for your rules
├── skills/
│   └── <name>/SKILL.md   # one directory per skill (Claude-style layout)
└── state/                # per-tool sync manifests (managed, don't edit)
```

On sync, rules are written into each tool's native global file **between marker
comments**, so anything you wrote by hand in those files is preserved:

| Tool | Rules file | Skills target |
| --- | --- | --- |
| claude | `~/.claude/CLAUDE.md` | `~/.claude/skills/<name>/` (verbatim copy) |
| codex | `~/.codex/AGENTS.md` | `~/.codex/prompts/<name>.md` (flattened, invoke as `/<name>`) |
| grok | `~/.grok/GROK.md` | not supported yet |

Skills removed from the store are removed from the tools on the next sync —
but only files llm-contexter itself wrote (tracked in `state/`), never yours.

## Project docs

Per-repo instructions work the same way, kept under `projects/<name>/` in the
store:

```sh
code (llm-contexter project myapp)   # first call creates it, every call prints the path
cd ~/src/myapp
llm-contexter project myapp sync     # store -> repo
```

`PROJECT.md` is injected as a managed block into the repo's `CLAUDE.md`,
`AGENTS.md` (codex) and `.grok/GROK.md` — the project-level files each tool
natively reads. Files in `projects/<name>/docs/` are copied to the repo's
`.claude/docs/` and indexed from the block. Sync finds the git root from
wherever you run it inside the repo, and existing content in those files
outside the markers is never touched.

## Docs

- [docs/architecture.md](docs/architecture.md) — current design and how to add a tool adapter
- [docs/context-and-delegation.md](docs/context-and-delegation.md) — future design: context retention and delegating tasks to different models/providers
