# TabletopEngine — design docs

This folder is the authoritative design + build spec for TabletopEngine, a
generic, data-driven board-game engine in C#/.NET. It is the source of truth for
implementation: where a sketch on an upstream doc differs from a later, more
detailed doc, **the more detailed doc wins** (the ordering is called out in each
file).

These docs were authored in the "Table top / deck game builder" Project and
committed here so the whole spec travels with the code — every agent, tool and
contributor reads the same source.

## Reading order

| File | What it is |
| --- | --- |
| `engine-domain-model.md` | The reference model: primitives, the core loop, and the **four locked decisions** (pure-data cards, immutable state, event-bus triggers, C#/.NET). Treat "Decisions made" as fixed constraints. |
| `engine-build-brief.md` | The mission, acceptance test (Everdell Duo end-to-end), locked decisions, scope, and the anti-drift criterion (a second game authorable as data only). |
| `engine-design/01-design.md` | The system design: public surface, state shape, effect vocabulary, events/triggers, core loop, project layout, authoring model, validation, testability, the Everdell Duo mapping. |
| `engine-design/02-types.md` | Every core type as a C# record — all fields, types, nullability. **Authoritative over 01 where they differ.** |
| `engine-design/03-op-reference.md` | One entry per op: args, precondition, state change, events emitted, failure behaviour. The cost pipeline in full. |
| `engine-design/04-definition-schema.md` | The exact JSON shape of each definition-file kind; file merging; the Nim fixture. |
| `engine-design/05-everdell-duo-definition.md` | Everdell Duo written in the engine's own vocabulary — the content of `games/everdell-duo/`. No engine code. |
| `engine-design/06-core-loop.md` | `Apply`, `Run`, `Unwind`, trigger matching, `Advance`, `NewGame`, `CheckLegal`/`LegalActions`, views — in implementable pseudocode. |
| `engine-design/07-build-order.md` | The thirteen vertical slices and the test that proves each one. The build follows this. |
| `engine-design/08-simulation-and-balance.md` | Additive feature spec for mass automated playtesting (slices 13–16). Does **not** change the engine; appended after slice 11. |

## Project layout the docs define

```
TabletopEngine.sln
src/
  TabletopEngine.Definitions/   definition records, effect vocabulary, op catalogue, JSON, static validation
  TabletopEngine.Core/          state, machine, op handlers, event bus, cost pipeline, flow, legality, views, RNG
  TabletopEngine.Testing/       simulator, random agent, invariant checker, replayer, scenario runner
  TabletopEngine.Cli/           validate | simulate | replay | play (text)
games/
  nim/  pig/  high-card/         fixture games; JSON only
  everdell-duo/                  JSON definition files and card scenarios; no code
tests/
  TabletopEngine.Definitions.Tests/
  TabletopEngine.Core.Tests/
  EverdellDuo.Tests/
docs/
  (this folder)
```

Target framework: **.NET 10** (LTS). Tests: **xUnit**. Root name `TabletopEngine`;
every namespace sits under it. Nullable on, warnings as errors, and a banned-API
build check on the engine projects (no `Random`, `Guid.NewGuid`, `DateTime.Now`,
`Dictionary`, `HashSet`).

## Build progress

See `build-log.md` for the running, per-agent log of what has been implemented.
