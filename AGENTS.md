<!-- llm-contexter:begin (managed by llm-contexter — edit the canonical copy, not this block) -->
# llm-contexter

.NET 10 console app that keeps one canonical set of LLM **userrules**,
**skills**, **memories** and **sessions** in `~/.llm-contexter/` and syncs them to each
harness's native config (claude, codex, grok) — a *harness* being a coding CLI
you run. `llm-contexter <harness> [args]`
syncs, then launches the real harness with stdio inherited, and captures the
session transcript on exit. **Agents mode** (`llm-contexter agents "<prompt>"`)
routes a task via a cheap starter model to a small/medium/large model and
tracks all sessions in SQLite. **Memories** (`llm-contexter memory ...`) are
cross-harness briefings accessed by every harness through a built-in skill.
**Sessions** (`llm-contexter sessions ...`) track every launch, expose another
session's conversation with `readout`, and hand work between harnesses with
`sessions handoff <harness>` + `llm-contexter <harness> handoff=last`.

## Commands

```sh
dotnet build src/LlmContexter                  # build
dotnet run --project src/LlmContexter -- ...   # run a command
HOME=$(mktemp -d) dotnet run --project src/LlmContexter -- status   # sandboxed run
bash scripts/verify-e2e.sh .                   # sandboxed end-to-end checks
bash scripts/verify-agents.sh .                # agents mode, fake stream-json claude
```

There are no unit tests yet; verify changes by running both scripts above. They
implement the assertion tables in
[.claude/docs/testing.md](.claude/docs/testing.md).

## Layout

- `src/LlmContexter/Program.cs` — command dispatch (`sync`, `import`, `rules`, `skills`, `project`, `memory`, `status`, fallback = launch harness)
- `src/LlmContexter/Store/` — canonical store CRUD (`userrules.md`, `skills/<name>/SKILL.md`, `projects/<name>/`, `memories/<name>.md`)
- `src/LlmContexter/Sync/` — managed-block upsert, sync engine, project→repo sync + repo→store import, override safeguard, per-harness manifests
- `src/LlmContexter/Harnesses/` — one `Harness` subclass per wrapped CLI (rules, skills, transcripts, headless run, resume) plus the `Harness.All` registry
- `src/LlmContexter/Agents/` — agents mode: config, SQLite session tracking, routing
- `src/LlmContexter/ChildProcess.cs` — the one way to start an interactive child
- `src/LlmContexter/Memories/` — memory CLI, built-in memory skill, post-launch session capture
- `src/LlmContexter/Sessions/` — session registry CLI (`list`/`show`/`readout`/`resume`), handoffs, transcript rendering, built-in sessions skill
- `docs/` — user-facing architecture + future design (context retention, delegation)
- `.claude/docs/` — contributor detail: invariants, harness how-to, testing

## Invariants — do not break

1. **Never touch content outside the managed block.** Rules go into each harness's
   file strictly between `<!-- llm-contexter:begin/end -->` markers
   (`Sync/ManagedBlock.cs`); the user's own content in those files is sacred.
2. **Only delete files we wrote.** Skill cleanup may remove only paths recorded
   in `state/<harness>.manifest.json` (`Sync/SyncState.cs`).
3. **No flag injection on launch.** The wrapper relies on each harness loading its
   native rules file itself; launch is plain sync + exec passthrough. Wrapper-only
   tokens (`project=<name>`, `handoff=<id>`) are consumed, never forwarded.
   **Environment variables are not flags** — the child's argv stays untouched, so
   setting `LLM_CONTEXTER_REGISTRY_SESSION` on it is in bounds, exactly as agents
   mode already does with `LLM_CONTEXTER_SESSION`.
4. **No dependencies on the launch path.** `llm-contexter <harness>` runs before
   every harness launch, so it must stay lean: only agents mode may load
   `Microsoft.Data.Sqlite` (the sole NuGet dep), and the `agents` dispatch must
   never leak into the launch/sync code paths.
5. **Headless agents never get interactive prompts.** Agent sessions run
   `claude -p` / `codex exec`; anything that could block on a TTY question is a
   bug. Permission flags belong in the user's `agents/config.json` `args`.
6. **Capture is after exec; registration is before it.** Session *capture* runs
   only once the wrapped CLI has exited, does nothing but copy files, and must
   never change the launch exit code or block on anything. Session
   *registration* happens **before** exec — that is what gives a live session an
   id — and is wrapped so it can never throw: a failed write costs the live
   handle, not the launch. Same spirit for the re-sync
   after `memory save`/`rm`: a harness whose files can't be written right now
   (e.g. from inside codex's sandbox) gets a warning, not a failure — the
   next launch re-syncs it.

All paths derive from `HOME` (store root also honors `LLM_CONTEXTER_HOME`), so
everything is testable in a throwaway `HOME`.

More detail: [.claude/docs/design.md](.claude/docs/design.md),
[.claude/docs/adding-a-harness.md](.claude/docs/adding-a-harness.md).

## Project docs
- .claude/docs/testing.md
- .claude/docs/design.md
- .claude/docs/adding-a-harness.md
- .claude/docs/CLAUDE.md
<!-- llm-contexter:end -->
