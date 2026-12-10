# llm-contexter

One canonical set of LLM rules, skills and project docs, synced to every coding CLI you use.

A **harness** is a coding CLI you run: Claude Code, Codex, Cursor, Grok, pi.

One set of **userrules**, **skills**, and **project docs**, maintained in one
place and synced to every harness you use. The CLI is a thin wrapper: run
`llm-contexter claude` and it makes sure claude has your latest rules and skills
before launching it, then records where the harness wrote the session
transcript when it exits.

## Install

Requires the .NET 10 SDK. `make build` publishes a release build to `publish/`;
`make install` also copies it to `~/.local/bin`, which must be on your `PATH`.

```sh
make install
```

Re-run `make install` after pulling or changing the code; it overwrites the
installed binary in place.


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

## License

MIT, see [LICENSE](LICENSE).
