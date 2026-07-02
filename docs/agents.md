# Agents mode

`llm-contexter agents "<prompt>"` routes a task to the right-sized model and
tracks every resulting session in SQLite so it can be listed, resumed, and
killed.

```
agents "<prompt>"
   │
   ▼
starter model (cheap, e.g. haiku)  ──answers──►  small | medium | large
   │                                                    │
   └─ recorded as a 'router' session                    ▼
                                          base model for that tier
                                          runs the task headless, streamed
                                                        │
                                          may delegate: agents spawn --tier ...
                                                        │
                                                  sub-sessions (tracked,
                                                  depth-limited, killable)
```

Models run through the CLIs you are already logged into (`claude -p`,
`codex exec`) — no API keys are handled by llm-contexter.

## Commands

| Command | What it does |
| --- | --- |
| `agents "<prompt>"` | Route via the starter model, then run the task on the chosen tier's model, streaming output |
| `agents list` | Overview of all sessions as a tree (base sessions with their subs), with ids and status |
| `agents show <id>` | Full detail for one session, including its final result |
| `agents resume <id>` | Reopen a session interactively via the tool's native resume (`claude --resume`, `codex resume`) |
| `agents kill <id>` | Kill the session's process tree and all sub-sessions; rows are marked `killed` |
| `agents spawn --tier <t> "<task>"` | Used by running models to delegate; blocks and prints the sub-agent's result |

## Configuration — `~/.llm-contexter/agents/`

Created with defaults on first use:

| File | Purpose |
| --- | --- |
| `config.json` | Which tool+model is the starter, and which serve the small/medium/large tiers |
| `starter-prompt.md` | The router's system prompt — edit to tune how tasks are classified |
| `agents.db` | SQLite session state (managed, don't edit) |

Default `config.json`:

```json
{
  "starter": { "tool": "claude", "model": "claude-haiku-4-5" },
  "tiers": {
    "small":  { "tool": "claude", "model": "claude-haiku-4-5" },
    "medium": { "tool": "claude", "model": "claude-sonnet-4-6" },
    "large":  { "tool": "claude", "model": "claude-opus-4-8" }
  },
  "maxDepth": 2
}
```

Each entry can mix tools freely (e.g. `"large": { "tool": "codex", "model": "gpt-5" }`)
and may add extra CLI flags via `"args": ["--permission-mode", "acceptEdits"]` —
useful when a headless agent should be allowed to edit files without prompting.

The starter must answer with exactly one word (`small`, `medium`, `large`).
llm-contexter tolerates case/punctuation, retries once with a stricter nudge,
and aborts with a clear error rather than guessing.

## Permissions — what headless agents may do

Headless runs cannot ask "allow this?" — anything not pre-approved is silently
denied. llm-contexter handles its own plumbing, the rest is your policy:

- **Pre-approved automatically**: the delegation command
  (`llm-contexter agents spawn ...`) is always allowed for claude task
  sessions, and the router is clamped to a single turn with no tool use.
- **Everything else via `args`** in `config.json`, per tier:

  ```json
  "medium": { "tool": "claude", "model": "claude-sonnet-4-6",
              "args": ["--permission-mode", "acceptEdits"] }
  ```

  Common claude choices: `--permission-mode acceptEdits` (read + edit files,
  still no arbitrary commands), additional `--allowedTools "Bash(dotnet build:*)"`
  rules for specific commands, or `--dangerously-skip-permissions` for full
  autonomy — understand that the last one means an unattended model can run
  arbitrary commands. For codex, sandboxing is coarser: add
  `"args": ["--full-auto"]` to let it run commands/edits in the workspace.
- **Denials are surfaced, not hidden**: if the CLI denied tool calls during a
  run, the summary prints a warning, `agents show` says how many, and
  `agents list` marks the status with `!` (e.g. `done!`) — a session that
  "succeeded" without being able to act probably didn't do the work.

## Recursion and safety

- Base models are told (in the prompt) they may run
  `llm-contexter agents spawn --tier <t> "<task>"`. The spawned session is
  registered under the caller via the `LLM_CONTEXTER_SESSION` env var.
- `maxDepth` (default 2) caps the delegation chain; beyond it `spawn` refuses
  with "solve this subtask yourself".
- `spawn` outside a running session is rejected — humans use `agents "<prompt>"`.
- `agents kill <id>` kills the OS process tree *and* every descendant session.
- There is no daemon: each llm-contexter process updates its own session row.
  If one dies uncleanly, `agents list` detects the dead pid and marks the row
  `failed`.

## Resuming

Each session records the wrapped tool's own session id (claude `session_id`
from the stream-json init event; codex thread id). `agents resume <id>` starts
the tool's native interactive resume in the session's original working
directory, so a headless run can be picked up by hand exactly where it ended.
