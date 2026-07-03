# llm-contexter

.NET 10 console app that keeps one canonical set of LLM **userrules**,
**skills**, and **memories** in `~/.llm-contexter/` and syncs them to each
coding CLI's native config (claude, codex, grok). `llm-contexter <tool> [args]`
syncs, then launches the real tool with stdio inherited, and captures the
session transcript on exit. **Agents mode** (`llm-contexter agents "<prompt>"`)
routes a task via a cheap starter model to a small/medium/large model and
tracks all sessions in SQLite. **Memories** (`llm-contexter memory ...`) are
cross-CLI briefings accessed by every harness through a built-in skill.

## Commands

```sh
dotnet build src/LlmContexter                  # build
dotnet run --project src/LlmContexter -- ...   # run a command
HOME=$(mktemp -d) dotnet run --project src/LlmContexter -- status   # sandboxed run
```

There are no unit tests yet; verify changes with the sandboxed end-to-end recipe
in [.claude/docs/testing.md](.claude/docs/testing.md).

## Layout

- `src/LlmContexter/Program.cs` — command dispatch (`sync`, `import`, `rules`, `skills`, `project`, `memory`, `status`, fallback = launch tool)
- `src/LlmContexter/Store/` — canonical store CRUD (`userrules.md`, `skills/<name>/SKILL.md`, `projects/<name>/`, `memories/<name>.md`)
- `src/LlmContexter/Sync/` — managed-block upsert, sync engine, project→repo sync + repo→store import, override safeguard, per-tool manifests
- `src/LlmContexter/Adapters/` — one `ToolAdapter` subclass per wrapped CLI
- `src/LlmContexter/Agents/` — agents mode: config, SQLite session tracking, per-CLI headless runners
- `src/LlmContexter/Memories/` — memory CLI, built-in memory skill, post-launch session capture
- `docs/` — user-facing architecture + future design (context retention, delegation)
- `.claude/docs/` — contributor detail: invariants, adapter how-to, testing

## Invariants — do not break

1. **Never touch content outside the managed block.** Rules go into each tool's
   file strictly between `<!-- llm-contexter:begin/end -->` markers
   (`Sync/ManagedBlock.cs`); the user's own content in those files is sacred.
2. **Only delete files we wrote.** Skill cleanup may remove only paths recorded
   in `state/<tool>.manifest.json` (`Sync/SyncState.cs`).
3. **No flag injection on launch.** The wrapper relies on each tool loading its
   native rules file itself; launch is plain sync + exec passthrough.
4. **No dependencies on the launch path.** `llm-contexter <tool>` runs before
   every CLI launch, so it must stay lean: only agents mode may load
   `Microsoft.Data.Sqlite` (the sole NuGet dep), and the `agents` dispatch must
   never leak into the launch/sync code paths.
5. **Headless agents never get interactive prompts.** Agent sessions run
   `claude -p` / `codex exec`; anything that could block on a TTY question is a
   bug. Permission flags belong in the user's `agents/config.json` `args`.
6. **Session capture is best-effort, after exec.** It runs only once the
   wrapped CLI has exited, does nothing but copy files, and must never change
   the launch exit code or block on anything. Same spirit for the re-sync
   after `memory save`/`rm`: a tool whose files can't be written right now
   (e.g. from inside codex's sandbox) gets a warning, not a failure — the
   next launch re-syncs it.

All paths derive from `HOME` (store root also honors `LLM_CONTEXTER_HOME`), so
everything is testable in a throwaway `HOME`.

More detail: [.claude/docs/design.md](.claude/docs/design.md),
[.claude/docs/adding-a-tool.md](.claude/docs/adding-a-tool.md).
