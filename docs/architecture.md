# Architecture

## Goal

You use several coding CLIs (Claude Code, Codex, Grok, ...). Each one has its own
place for global user rules and its own concept of reusable skills/prompts. Keeping
them aligned by hand doesn't scale. llm-contexter makes one canonical copy the
source of truth and treats each tool's config as a build artifact.

## Core ideas

### 1. Canonical store (`~/.llm-contexter/`)

```
userrules.md            # your rules, the only copy you edit
skills/<name>/SKILL.md  # Claude's skill layout, used as the canonical format
memories/<name>.md      # cross-session briefings + captured transcripts (memories.md)
state/<tool>.manifest.json
```

The Claude skill layout (directory + `SKILL.md` with YAML frontmatter) was chosen
as the canonical format because it is the richest one — other tools' formats are
strict subsets, so converting *down* is lossless enough, while the reverse is not.

### 2. Tool adapters

`Adapters/ToolAdapter.cs` is the extension point. An adapter declares:

- `Name` / `Executable` — what the user types and what gets exec'd
- `RulesFile` — the tool's native global rules file
- `SyncSkills(skills)` — materialize canonical skills into the tool's layout,
  returning every file path written
- `ImportSkills()` — the reverse mapping, for adopting an existing setup

Current mappings:

| Adapter | Rules | Skills |
| --- | --- | --- |
| `ClaudeAdapter` | `~/.claude/CLAUDE.md` | `~/.claude/skills/<name>/` — verbatim tree copy |
| `CodexAdapter` | `~/.codex/AGENTS.md` | `~/.codex/prompts/<name>.md` — SKILL.md body with frontmatter stripped |
| `GrokAdapter` | `~/.grok/GROK.md` | none (no native concept yet) |

Adding a tool = one new adapter class + one entry in the `Adapters` array in
`Program.cs`.

### 3. Managed blocks

Rules are upserted into the tool's file between markers:

```markdown
<!-- llm-contexter:begin (managed — edit with 'llm-contexter rules edit') -->
...your userrules...
<!-- llm-contexter:end -->
```

Everything outside the markers is never touched. This lets users keep
tool-specific content in the same file (e.g. Claude-only instructions in
`CLAUDE.md`) alongside the shared rules. `import` *adopts* a file: its unmanaged
content moves into the canonical store and the file is rewritten as a managed
block, so nothing ends up duplicated.

### 4. Sync manifests

Skill sync must be able to *delete* (a skill removed from the store should
disappear from every tool), but must never delete user files. So each sync
records the exact file paths it wrote in `state/<tool>.manifest.json`; the next
sync removes only previously-written paths that are no longer produced.

### 5. Project doc sets

Per-repo instructions follow the same store-is-truth model (`Sync/ProjectSync.cs`):

```
~/.llm-contexter/projects/<name>/
├── PROJECT.md   # shared instructions for the repo
└── docs/        # extra files
```

`llm-contexter project <name>` creates the entry on first use and prints its
path (path on stdout, chatter on stderr, so `$EDITOR (llm-contexter project x)`
works). `llm-contexter project <name> sync`, run anywhere inside a repo, walks
up to the git root and writes:

- `PROJECT.md` as a managed block into the project-level file each tool reads,
  from each adapter's `ProjectRulesRelativePath`: `.claude/CLAUDE.md` (claude),
  `AGENTS.md` (codex), `.grok/GROK.md` (grok). For claude, a stale block in the
  legacy repo-root `CLAUDE.md` is stripped so the block isn't loaded twice.
- `docs/*` into the repo's `.claude/docs/`, with an index appended to the
  managed block so codex/grok (which have no project docs dir) can find them

The same materialization runs at launch when you pass `project=<name>`:
`llm-contexter claude project=<name>` loads that project into the repo (for the
launched tool only), then execs the tool. The `project=` token is consumed by
the wrapper, never forwarded (Invariant #3).

**Override safeguard.** Before overwriting content that already *diverges* from
the store (an existing managed block, or a doc copy with different content), the
user is asked to confirm. In a non-interactive session the divergent write is
skipped with a warning (Invariant #5); `project <name> sync --force` (or
`--yes`) overrides without asking. Identical or new content is written silently.
Divergence is judged against **what we last wrote** (a SHA-256 per path in the
manifest), not against the new content, so a routine store update is not a
divergence — only a repo edited behind our back is (`Sync/OverridePrompt.cs`).

**Reverse: `project <name> import`** (`Sync/ProjectImport.cs`) pulls a repo's
docs back into the store. It reads the repo's entrypoint (managed block
stripped, so a hand-authored file is adopted whole) into `PROJECT.md`, copies
`.claude/docs/*` into the store, and then *adopts* the repo entrypoint by
wrapping it in a managed block so a later sync manages it in place instead of
duplicating it — mirroring how `import <tool>` adopts a rules file. It requires
a `.git` and protects differing store files with the same override safeguard.

Doc copies are tracked in `state/project-<name>.manifest.json` for stale-file
cleanup, same mechanism as skills. Note: unlike skills sync, this writes into a
repo — the managed-block and manifest rules are what make that safe to run
repeatedly on files that are under the user's version control.

### 6. Memories

Cross-session, cross-tool knowledge follows the same store-is-truth model
([memories.md](memories.md)): curated briefings under
`~/.llm-contexter/memories/<name>.md`, accessed by every tool through the
built-in `memory` skill (shell-out to `llm-contexter memory ...`) plus a
compact index appended to the managed rules block. Launching a tool also
captures its raw session transcript into `memories/sessions/` on exit —
possible because the wrapper stays resident for the whole session.

### 7. Launch = sync + exec

`llm-contexter claude --foo` syncs claude's rules and skills, then starts the
real `claude` binary with stdio inherited and `--foo` passed through, and exits
with its exit code. .NET cannot `execvp`-replace the process, so the wrapper
stays resident but ignores Ctrl+C (the child handles it) and adds no other
behavior. The wrapped CLI loads the rules itself from its native file — no flag
injection, no prompt stuffing.

## Why a plain console app (and where ASP.NET Core might fit)

The POC is a dependency-free .NET 10 console app: everything it does is local
file manipulation plus one child process, and startup latency matters because it
sits in front of every CLI launch.

ASP.NET Core becomes relevant only with the delegation/daemon work described in
[context-and-delegation.md](context-and-delegation.md): a long-running local
service that owns API keys, runs delegated jobs, and exposes a small HTTP/MCP
surface. The CLI would then be a client of that service. Decision deferred until
that feature is real.

## Repo layout

```
src/LlmContexter/
├── Program.cs              # command dispatch, launch, import, status
├── Paths.cs                # well-known locations, LLM_CONTEXTER_HOME override
├── Store/
│   ├── CanonicalStore.cs   # userrules + skills CRUD
│   ├── ProjectStore.cs     # project doc sets CRUD
│   ├── MemoryStore.cs      # memories CRUD + index + rules-block section
│   └── Markdown.cs         # frontmatter helpers
├── Memories/
│   ├── MemoryCommand.cs    # `memory ...` CLI; mutations re-sync all tools
│   ├── MemorySkill.cs      # built-in skill, seeded into the store on sync
│   └── SessionCapture.cs   # copy native transcripts after launch exits
├── Sync/
│   ├── ManagedBlock.cs     # marker upsert/strip/extract
│   ├── SyncEngine.cs       # rules + skills sync orchestration
│   ├── ProjectSync.cs      # project docs -> repo sync
│   ├── ProjectImport.cs    # repo -> store import (reverse of ProjectSync)
│   ├── OverridePrompt.cs   # shared override safeguard (sync + import)
│   └── SyncState.cs        # per-tool manifest + last-written hashes
└── Adapters/
    ├── ToolAdapter.cs      # extension point
    ├── ClaudeAdapter.cs
    ├── CodexAdapter.cs
    └── GrokAdapter.cs
```

## Testing locally

The store root honors `LLM_CONTEXTER_HOME`, and all tool paths derive from
`HOME`, so a full end-to-end run can be sandboxed:

```sh
HOME=$(mktemp -d) dotnet run --project src/LlmContexter -- status
```
