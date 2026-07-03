# Live sessions & native delegation

> Status: **planned.** High-level design. Supersedes the shell-out delegation
> path in [agents mode](../agents.md) for the interactive case; the headless
> `agents "<prompt>"` flow and the SQLite session tree stay.

## Why

Two rough edges in agents mode today:

1. **The entry point isn't a seat.** `agents "<prompt>"` runs a model *headless*
   (`claude -p` / `codex exec`), captures the result, and exits. You can
   `resume` afterward, but you never start in a live, interactive session you
   own.
2. **Delegation is a persuaded shell-out.** A synced instruction teaches the
   model to run `llm-contexter agents spawn …` as a pre-approved shell command.
   Correctness leans on the model running it verbatim, the bash permission layer
   not denying it (denials are tracked because they happen), and environment
   variables threading the session tree. It works, but it is fragile.

The goal is to make an agent session a **live, orchestrated seat** that can hand
sub-tasks to other tiers through a **native tool** and get the answer back in
the same conversation — without teaching the model to shell out.

## The capability

One story with two halves.

### A live, tracked seat

Starting an agent lands you in an **interactive** session, not a headless run.
Routing still classifies the task and picks the tier; you then sit in a live
conversation with that tier's model, with stdio inherited exactly like a normal
wrapped launch. The session is recorded in the existing tree, so it is
listable, killable, and resumable — the difference is that the thing you start
is a seat you occupy, not a batch job you read the output of.

### Native delegation

llm-contexter runs a small MCP server exposing a typed surface — a `delegate`
tool (choose a tier, describe the sub-task) alongside read access to memories.
Every wrapped CLI gets it because **sync registers the server in each tool's MCP
configuration**, the same way sync already provisions rules and skills: the
wrapper wires up the capability, the user configures nothing per tool.

From the live seat, the model calls `delegate` as a first-class tool. The
sub-task runs at the chosen tier and its result returns **as the tool result,
inline in the conversation**. Sub-sessions are recorded in the same tree and
bounded by the existing depth limit, enforced centrally in the server rather
than through an environment variable and a note.

### Why a tool instead of a synced instruction

The current mechanism is, in effect, a skill: prose that persuades the model to
build and run a shell command. A tool is a validated capability the model
simply has:

- **Typed, validated calls** (a tier enum and a task string) instead of a
  hand-built command string the model is begged to reproduce exactly.
- **Its own permission surface** instead of riding the bash permission layer,
  which is why delegation is denied often enough to be tracked today.
- **Structured results** (sub-session id, status, cost, denials) instead of
  stdout scraped out of interleaved log chatter.
- **First-class discovery** in the tool list instead of an instruction that
  competes with everything else in context and can be ignored.
- **One surface across CLIs** — claude, codex, and others speak MCP — instead
  of re-expressing the instruction per tool.

## Boundaries (what this is *not*, yet)

- **Synchronous and local.** `delegate` blocks until the sub-task finishes and
  returns its result. Fire-and-forget jobs and "check back later" are a later
  step.
- **No resident daemon, no owned keys.** The MCP server is launched by the CLI
  for the session's lifetime (client-spawned stdio), not a long-running service
  that holds API keys or a job queue. That resident-broker form — with budgets,
  async jobs, and routing between live sessions — remains future work.
- **No cross-tool context translation.** Handing a live conversation from one
  CLI to a different CLI needs a distilled briefing, which belongs with the
  memories/retention work. Within a tool, native resume already covers
  continuation.

## Constraints to honor

- **Headless never prompts.** The interactive seat may ask the user things; any
  headless sub-task (including delegated ones) must not block on a TTY.
- **Lean launch/sync path.** MCP registration is a managed, reversible edit to
  each tool's MCP config, tracked so it can be removed cleanly — the same
  managed-block / manifest discipline used elsewhere. It must not slow or
  complicate the common launch that isn't using agents.
- **Recursion stays bounded.** Depth and (eventually) budget limits live in the
  server, so a delegated agent that delegates again can't fan out unchecked.

## Open questions

- **Transport:** client-spawned stdio server (simplest, no lifecycle to manage)
  vs. a local HTTP/SSE endpoint (needed once async or a shared broker appears).
- **Return shape:** a blocking result first; a job handle plus a `check` tool
  when async lands.
- **Registration format:** how the server is declared in each tool's MCP config,
  reusing the existing managed/manifest safety so nothing the user wrote is
  disturbed.
- **Delegation targets:** delegated sub-tasks stay headless workers for now;
  whether a delegate can itself open an interactive seat is deferred.
