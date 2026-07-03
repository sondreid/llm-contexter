# Testing

No unit tests yet. Changes are verified with a sandboxed end-to-end run: all
paths derive from `HOME` (and the store root honors `LLM_CONTEXTER_HOME`), so
pointing `HOME` at a temp dir isolates everything, and a fake tool binary on
`PATH` makes launch testable.

## Recipe

```sh
set -e
T=$(mktemp -d)
mkdir -p "$T/bin" "$T/home/.claude/skills/demo" "$T/home/.codex"

# fake claude binary so launch is observable
printf '#!/bin/sh\necho "fake-claude: $@"\n' > "$T/bin/claude"
chmod +x "$T/bin/claude"

# pre-existing state: claude rules + one skill, hand-written codex content
printf '# My rules\nrule one\n' > "$T/home/.claude/CLAUDE.md"
printf -- '---\nname: demo\ndescription: demo skill\n---\n\nbody\n' \
  > "$T/home/.claude/skills/demo/SKILL.md"
printf '# Hand-written\nkeep me\n' > "$T/home/.codex/AGENTS.md"

export HOME="$T/home" PATH="$T/bin:$PATH"
BIN="dotnet run --project src/LlmContexter -v q --"

$BIN import claude
$BIN sync
$BIN claude --some-arg          # syncs, then runs the fake binary
$BIN status
```

## What to assert after a change

| Check | How |
| --- | --- |
| Hand-written content survives sync | `$T/home/.codex/AGENTS.md` still starts with `# Hand-written` and has exactly one managed block |
| Import adopts, doesn't duplicate | after `import claude` + `sync claude`, `CLAUDE.md` contains the rules once, inside markers |
| Skill flattening | `$T/home/.codex/prompts/demo.md` exists, frontmatter stripped |
| Stale cleanup deletes only our files | delete `$T/home/.llm-contexter/skills/demo`, `sync codex` → `prompts/demo.md` gone, `AGENTS.md` untouched |
| Sync is idempotent | second `sync` prints "up to date" and changes no mtimes |
| Launch passthrough | `$BIN claude --foo` prints `fake-claude: --foo` and exits with the child's code |
| Project create/print | `$BIN project myapp` creates on first call, prints only the store path on stdout both times |
| Project sync targets git root | `mkdir -p $T/repo/.git $T/repo/sub; cd $T/repo/sub; $BIN project myapp sync` writes `CLAUDE.md`, `AGENTS.md`, `.grok/GROK.md` at `$T/repo`, not in `sub/` |
| Project docs copy + index | files in `projects/myapp/docs/` land in `$T/repo/.claude/docs/` and are listed under `## Project docs` inside each managed block |
| Project stale cleanup | delete a store doc, resync → the repo copy is gone, repo files outside markers untouched |

## Memories

Same sandboxed recipe. The high-value assertions:

| Check | How |
| --- | --- |
| Save seeds + syncs everywhere | `echo body \| $BIN memory save x --desc d` → memory file + `MEMORY.md` exist, `skills/memory/SKILL.md` seeded, index line inside every tool's managed block, `prompts/memory.md` written |
| Scope filtering | save with `--project other`, run `memory list` inside a repo not named `other` → hidden with a stderr hint; `--all` shows it |
| Sync-on-save is best-effort | `chmod 444` one tool's rules file, save → warning for that tool, the *next* tool still syncs, exit 0 |
| Capture window | transcript planted with old mtime is NOT captured by a launch; mtime inside the session window is, into `memories/sessions/<tool>/<id>/` with meta.json |
| Capture never breaks launch | launch exit code always equals the child's, even when capture throws |
| rm re-syncs | `memory rm x` removes the index line from every managed block |

## Agents mode

Fully testable without real API calls: put a fake `claude` shell script on
`PATH` that emits canned stream-json. Branch on the args/prompt:

- `--append-system-prompt` present → it's the router: emit a `result` event
  with `"Small."` (tests punctuation tolerance)
- prompt contains `DELEGATE` → run `llm-contexter agents spawn --tier small
  "subtask work"` from inside the fake (tests recursion + env propagation),
  then emit assistant/result events
- prompt contains `SLEEP` → emit init, then `sleep 300` (tests kill)
- `--resume <id>` present → append to a log file (tests resume argv)

Assertions: `agents list` shows router/base/sub as a tree; `spawn` without
`LLM_CONTEXTER_SESSION` errors; `LLM_CONTEXTER_DEPTH=99 ... spawn` hits the
maxDepth error; `kill <id>` leaves no `sleep` process and the row reads
`killed` (beware pgrep matching your own test script); resume invokes
`claude --resume <recorded sid>`; and a plain `llm-contexter claude` launch
must NOT create `~/.llm-contexter/agents/` (invariant 4).

Publish once to a temp dir and put it on PATH instead of `dotnet run` — the
fake's recursive `llm-contexter` call needs the binary, and it's much faster.

## Gotchas

- Use `-v q` on `dotnet run` or MSBuild output pollutes the assertions.
- First `dotnet run` in a fresh `HOME` prints the .NET welcome banner — ignore
  it (or set `DOTNET_NOLOGO=1`).
- Don't run the recipe with your real `HOME`; sync writes to `~/.claude`,
  `~/.codex`, `~/.grok`.
- If unit tests get added, the seams are already pure: `ManagedBlock` (string →
  string) and `Markdown` need no filesystem; store/engine tests can set
  `LLM_CONTEXTER_HOME` + `HOME` per test.
