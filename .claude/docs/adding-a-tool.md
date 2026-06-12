# Adding a tool adapter

Two steps: subclass `ToolAdapter`, register it in the `Adapters` array in
`Program.cs`. Nothing else needs to change — dispatch, sync, import, status,
and launch all iterate that array.

## What to implement

```csharp
public sealed class FooAdapter : ToolAdapter
{
    public override string Name => "foo";              // what the user types
    // public override string Executable => "foo-cli"; // only if it differs from Name

    public override string RulesFile =>
        Path.Combine(Paths.Home, ".foo", "FOO.md");    // the tool's global rules file

    public override List<string> SyncSkills(IReadOnlyList<Skill> skills) { ... }
    public override int ImportSkills() { ... }          // optional, default 0
}
```

Rules sync needs no adapter code — `SyncEngine` upserts the managed block into
`RulesFile` for every adapter.

## SyncSkills contract

- Materialize each canonical skill into the tool's native concept. Patterns in
  the tree: verbatim directory copy (`ClaudeAdapter`, uses the `CopyTree`
  helper) and single-file flattening (`CodexAdapter`, strips frontmatter).
- **Return every absolute file path you write.** The manifest diff in
  `SyncEngine` uses this list to delete skills that were removed from the
  store — if you write a file and don't return it, it becomes an orphan that
  sync can never clean up.
- Overwrite unconditionally; the engine handles change detection only for
  rules, skill writes are cheap.
- If the tool nests skill files in per-skill directories, also override
  `PrunableSkillsRoot` so emptied directories get removed after cleanup.
- If the tool has no skill concept yet, override `SupportsSkills => false`
  and return an empty list (see `GrokAdapter`); the engine prints a
  "not supported" note instead of a fake success.

## Before declaring it done

1. Verify the rules path and skills layout against the tool's actual docs —
   don't guess from analogy with claude.
2. Run the sandboxed end-to-end recipe in [testing.md](testing.md) with the
   new tool included (fake binary on PATH).
3. Add the tool's row to the mapping tables in `README.md` and
   `docs/architecture.md`.
