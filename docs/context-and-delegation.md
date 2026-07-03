# Future design: context retention & task delegation

> Status: **both slices now exist.** The delegation slice shipped as
> [agents mode](agents.md): tiered routing (starter model → small/medium/large),
> CLI-backed execution, SQLite session tracking, recursion with depth limits,
> kill/resume. The context-retention slice shipped as
> [memories](memories.md): a `memories/` store root, raw session capture on
> launch exit, and access via a built-in skill + an index in the managed
> rules block. The design below predates both; where they differ, agents.md
> and memories.md describe what was actually built (notably: "contexts"
> became memories, capture tier 1 is automatic transcript copying rather than
> manual save, and assisted distillation is still pending).

## The two features

1. **Context retention** — knowledge gathered in one session (or one tool)
   should be reusable in the next, regardless of which CLI produced it.
2. **Task delegation** — from inside a session, hand a sub-task to a *different*
   model: a cheap fast model (e.g. Haiku) for small mechanical work, a top-tier
   model (e.g. Opus) for large/hard work — potentially from a different API
   provider than the one the host CLI is using.

These are one feature pair: delegation without shared context produces workers
that know nothing, and retained context is most valuable when something can be
spawned to consume it.

## Context retention

### Model

Extend the canonical store with named contexts, the same way it holds rules and
skills today:

```
~/.llm-contexter/
├── userrules.md
├── skills/
└── contexts/
    ├── <name>/
    │   ├── CONTEXT.md        # curated, human-readable knowledge (source of truth)
    │   ├── meta.yaml         # scope (global | repo:<path>), created/updated, tags
    │   └── artifacts/        # supporting files (schemas, API dumps, snippets)
```

Key decisions, and why:

- **Markdown, curated, small.** A context is a *briefing*, not a transcript.
  Raw session logs grow unboundedly and are mostly noise; the valuable output
  of a session is a few paragraphs of distilled findings. Summarization into
  CONTEXT.md is something the LLM itself is good at — the tool just needs a
  place to put it.
- **Scoped.** `global` contexts (e.g. "our databricks conventions") vs
  `repo:`-scoped contexts (e.g. "auth refactor state"). On launch, the wrapper
  injects matching contexts for the cwd's repo.
- **Tool-agnostic delivery.** Same trick as userrules: contexts are delivered
  through each tool's native mechanism (managed block in the rules file, or a
  generated skill/prompt per context), so no per-tool runtime integration is
  required for v1.

### Capture

Three tiers, in order of increasing machinery:

1. **Manual (v1):** `llm-contexter context save <name>` opens an editor; or the
   user asks the session itself to "write up what you learned to <file>" and
   saves that. Zero integration, works with every tool today.
2. **Assisted:** `llm-contexter context distill <name>` shells out to a cheap
   model (see delegation below) with the tool's session transcript
   (claude/codex both keep local session files) and writes the summary into the
   store for review.
3. **Automatic:** hooks (Claude Code supports stop-hooks; others vary) trigger
   distillation at session end. Opt-in, because it costs tokens and writes to
   shared state unattended.

## Task delegation

### Settings

Delegation is configured by *tier*, and tiers map to provider+model, so "small"
can be Haiku on Anthropic while the host session is Codex on OpenAI:

```yaml
# ~/.llm-contexter/config.yaml (future)
providers:
  anthropic:
    api_key_env: ANTHROPIC_API_KEY        # never store keys in the file itself
  openai:
    api_key_env: OPENAI_API_KEY
  azure-openai:
    api_key_env: AZURE_OPENAI_KEY
    endpoint: https://scaleaq.openai.azure.com

tiers:
  small:                      # mechanical sub-tasks: rename, summarize, classify
    provider: anthropic
    model: claude-haiku-4-5
    max_cost_usd: 0.50        # hard per-task budget
  large:                      # heavy lifting: design, big refactors
    provider: anthropic
    model: claude-opus-4-8
    max_cost_usd: 10.00
    confirm: true             # require interactive confirmation before spawning
```

Decisions:

- **Tiers, not models, are the user-facing concept.** Sessions and skills say
  "delegate this to `small`"; which model that is can change in one place as
  pricing/models evolve.
- **Keys via env-var indirection** so config.yaml is safe to commit/share.
- **Budgets and confirmation are first-class**, because delegation is the first
  feature where llm-contexter spends money on its own.

### Execution model

```
llm-contexter delegate --tier small "summarize the diff in HEAD~3.." [--context auth-refactor]
```

- Runs the task against the tier's provider API with: the relevant contexts,
  the task prompt, and (optionally) read access to the cwd.
- Writes the result to stdout *and* optionally back into a context
  (`--save-to <context>`), which is how delegation and retention compose.
- For `large` tier and agentic tasks, delegate to a CLI in non-interactive mode
  (`claude -p`, `codex exec`) instead of a raw API call — those already have
  tool use, sandboxing, and repo awareness. The tier config grows a
  `backend: api | cli` switch.

### How a session triggers delegation

Phased:

1. **Phase 1 — human in the loop:** the user runs `llm-contexter delegate ...`
   in another terminal. Dumb but proves the plumbing.
2. **Phase 2 — skill-mediated:** ship a built-in `delegate` skill (synced like
   any other) that teaches the host LLM to call `llm-contexter delegate` via
   its shell tool. Works in any CLI that can run commands; no protocol work.
3. **Phase 3 — MCP server:** `llm-contexter serve` exposes `delegate_task`,
   `get_context`, `save_context` as MCP tools. Claude Code, Codex, and Cursor
   all speak MCP, so this replaces shell-out with a typed interface, enables
   async jobs ("spawn opus, check back later"), and centralizes budget
   enforcement. This is the point where a long-running process is justified —
   and where ASP.NET Core (or at least `Microsoft.Extensions.Hosting`) enters:
   a local daemon owning API keys, a job queue, and an HTTP/SSE surface, with
   the CLI and MCP endpoint as thin clients.

### Risks to design around

- **Fan-out cost:** a delegated agent that itself delegates can recurse.
  Delegated tasks get `LLM_CONTEXTER_DELEGATED=1` in their environment and the
  CLI refuses (or requires a flag) to delegate further.
- **Context poisoning:** auto-distilled context written by one session silently
  steers all future sessions. Mitigation: distilled contexts land as
  `*.pending.md` until reviewed, or at minimum sync runs show a diff.
- **Provider drift:** model names and CLI flags churn constantly. Keep all of
  it in user-editable config and adapters — never hardcoded in prompts/skills.

## Suggested implementation order

1. `contexts/` in the store + manual save/inject (pure file plumbing, reuses
   the sync engine).
2. `config.yaml` with providers/tiers + `delegate` against raw APIs, sync
   client, small tier only.
3. The `delegate` skill (phase 2) — instantly usable from every wrapped CLI.
4. CLI-backend delegation for the large tier (`claude -p` / `codex exec`).
5. MCP server / daemon — only once 2–4 prove the workflow is actually used.
