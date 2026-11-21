# 00 · Engine reference — overview and index

What this doc is: the orientation, glossary, and index for the TabletopEngine **engine reference** — a
five-part, reference-grade description of what the built engine does and how to drive it. Who it is for:
agents and engineers building the MCP server and the UI on top of the engine, who have not read the
design docs and should not have to.

**Prerequisites:** none — this is the entry point. The design archive under
[`docs/engine-design/01–09`](../engine-design/) is historical rationale that predates the
implementation; this reference supersedes it wherever they differ, and documents the engine **as built**
(verified against source). Start here, then follow the [reading guide](#7-reading-guide) to the part you
need.

## Contents

- [How to read this reference set](#how-to-read-this-reference-set) — conventions docs 00–04 follow
- [1. What the engine is](#1-what-the-engine-is)
- [2. Properties you can rely on](#2-properties-you-can-rely-on) — the four locked decisions, plus two
- [3. Project / assembly layout](#3-project--assembly-layout)
- [4. The surface at a glance](#4-the-surface-at-a-glance) — every public entry point → its doc
- [5. Glossary](#5-glossary)
- [6. Status](#6-status) — frozen engine, games that run, deferred items
- [7. Reading guide](#7-reading-guide)
- [Known gaps / caveats](#known-gaps--caveats)
- [Source files](#source-files)

---

## How to read this reference set

This set is the single source of truth the MCP/UI work builds against. It has five documents, all under
`docs/engine-reference/`:

| File | Title | Covers |
| --- | --- | --- |
| `00-overview.md` | Overview and index (this doc) | Orientation, properties, layout, glossary, status, the surface map |
| `01-api.md` | API reference | The whole public surface — every public method, record and enum, with exact signatures, field meanings, nullability, JSON shape, diagnostic codes and the throw-vs-return contracts |
| `02-play.md` | Playing a game | Driving the runtime: `NewGame` / `LegalActions` / `CheckLegal` / `Apply` / `View` / `ViewEvents` / `Inspect` / `Describe` / `Replay`, the action/decision/apply model, the core loop as it runs |
| `03-authoring.md` | Authoring a game | The JSON definition file set, the op/effect vocabulary, selectors / expressions / conditions, `Validate` / `Load` / `DefinitionJson` / `ExportSchema`, and the static-validation checks (and their gaps) |
| `04-testing.md` | Simulation, testing and balance | `Simulator` (Play/Fuzz), `Replayer`, `InvariantChecker`, `ScenarioRunner`, `BalanceLab` / `BalanceReport`, `IAgent` / `RandomAgent`, and the CLI |

Conventions every doc in the set follows:

- **Ground truth is the source.** Each doc documents what the code does, verified against the `.cs`
  and `.json` files it lists in its own **Source files** footer. Where the source and the design archive
  disagree, the source wins and the doc flags the difference inline.
- **Shape.** A doc opens with a one-line statement of what it covers and who it is for, a
  **Prerequisites** line (normally pointing back here, to doc 00), and a short table of contents.
- **Headings.** `#` for the doc title (`NN · Title`), `##` for sections (sentence case, numbered where
  the doc is a walkthrough), `###` for sub-sections. Method, op, type and field names are in `code`.
- **Enumerations are tables; code and JSON are fenced with a language tag** (`csharp`, `json`, `text`).
  Examples are pulled from real fixtures and tests, never invented.
- **Cross-references use relative paths** — e.g. "see [03-authoring.md](03-authoring.md)".
- **Footers.** Every doc ends with two sections, in this order: **`## Known gaps / caveats`** (what the
  doc does not cover, and where the built behaviour diverges from the design archive or is incomplete)
  and **`## Source files`** (the exact paths the doc was verified against).

---

## 1. What the engine is

TabletopEngine is a generic, data-driven engine for tabletop and card games. A game is a **pure JSON
definition** — counters, zones, entities (cards/tiles/workers/spaces), a turn structure, setup, scoring
and reusable effects — interpreted by a single frozen engine. There is **no per-game code**: an entity's
behaviour is a tree of effect-objects drawn from a fixed vocabulary of 25 ops, so loading a game is
interpreting a known vocabulary, never running authored code. Everything individuated is one flat
`Entity` with a `kind` label; everything fungible (resources, tokens, tracks) is a `counter`. The whole
system is a state machine: there is **state** (everything true right now) and **one transition
function**, `Apply(state, action)`, that runs the game forward until someone must decide.

State is immutable and fully serializable. The interpreter is a stack machine whose **stack is part of
the state**, so an effect that needs a sub-decision simply stops: the half-finished effect is plain data
that saves, reloads, replays and forks like any other state. Every stable non-final state names exactly
one pending `Decision` — a **Turn** (the active seat picks a top-level action) or a **Choice** (a paused
effect asks a named player) — and **every action is one pick**, so legal-action lists stay short and an
agent's turn is a sequence of small, logged picks. `Apply` is total: an illegal action is `Rejected`
(same state back), a misbehaving definition is `Faulted` (same state back), and exceptions are reserved
for caller bugs.

The engine is the foundation of a game **builder**, not an Everdell player: the real product is a system
for authoring, validating and simulating games, whose runtime happens to run what you author. The MCP
server and the UI are **not yet built** — this reference exists so they attach as wiring, not a redesign.
The operations they need (read a player's view, list legal actions, emit an action, inspect state,
validate a definition) are already first-class methods. This doc set is the contract they build against.

## 2. Properties you can rely on

These hold by construction and are checked by tests. A client may depend on every one.

| Property | What it means | What it buys a client |
| --- | --- | --- |
| **Games are data, not code** | Behaviour is a JSON effect tree from a fixed op vocabulary (`OpCatalog`); no authored code ever runs. | Author, validate, diff and hash a whole game as data; load untrusted definitions safely; every game exposes the identical surface. |
| **Immutable state contract** | `Apply(state, action)` returns a *new* `GameState` and never mutates its input; state is records + sorted immutable collections all the way down. | Keep before/after for free undo, redo and move-search; no aliasing bugs; a snapshot is just the value you already hold. |
| **One seeded RNG, in state** | All randomness flows through a PCG-32 in `GameState.Rng`; only `shuffle`, `roll` and setup read it. | Same definition + seed + action list ⇒ **byte-identical** game; a bug reproduces exactly from its record. |
| **Legality and effects are separate** | `CheckLegal` / `LegalActions` evaluate conditions only — they never run effects or build trial states; `Apply` runs effects. | Enumerate every legal move cheaply for an agent or UI; "can I?" is fast and side-effect-free. |
| **Per-player views hide hidden info** | `View(state, viewer)` projects state to one seat: hidden zones show only a count, hidden entities carry no id, the log and events are redacted by the same rule. | Hand an agent its `PlayerView`, never a raw `GameState`; hidden information stays hidden by construction, not by politeness. |
| **The action log reconstructs state** | A `GameRecord` is `(definitionHash, setup, actions)`; replaying it yields identical canonical bytes. Optional checkpoints hash every N actions. | The save format, the bug-report format and the replay mechanism are one thing; a divergent replay is localized to the first mismatching action. |

The first four are the project's four locked decisions (see
[`engine-domain-model.md`](../engine-domain-model.md), "Decisions made"); the last two are the view and
log invariants. "Byte-identical" always means the canonical serialization (no indentation, UTF-8, SHA-256
via `GameJson.Hash`); record `==` is **not** usable for state comparison.

## 3. Project / assembly layout

Four projects, one direction of dependency. Namespaces match assembly names; the root is `TabletopEngine`.

| Project | Namespace | References | Public surface (what a client uses it for) |
| --- | --- | --- | --- |
| **TabletopEngine.Definitions** | `TabletopEngine.Definitions` | *nothing* | The data + validation tier. `GameDefinition` and all definition / vocabulary / argument records, `OpCatalog`, `Diagnostic` / `ValidationReport`, and the facade **`DefinitionJson`** (read/write/hash a definition, `ExportSchema`, `Validate` / `ValidateFiles`). Reference it to author, validate and serialize definitions **without the runtime**. |
| **TabletopEngine.Core** | `TabletopEngine.Core` | Definitions | The runtime. One class **`GameEngine`** (Validate/Load/NewGame/LegalActions/CheckLegal/Apply/View/ViewEvents/Inspect/Describe/Replay), the state facade **`GameJson`** (state + record JSON only), and every runtime state record (`GameState`, `GameAction`, `ApplyResult`, `PlayerView`, …). Reference it to run and play a loaded game. |
| **TabletopEngine.Testing** | `TabletopEngine.Testing` | Core | Simulation as a library. `IAgent` / `RandomAgent`, `Simulator` (Play/Fuzz), `Replayer`, `InvariantChecker`, `ScenarioRunner`, `BalanceLab` / `BalanceReport`. Reference it to fuzz, replay, scenario-test and balance a game. |
| **TabletopEngine.Cli** | `TabletopEngine.Cli` | Testing | An executable, not a library: `validate | simulate | balance | replay | play`. Shell out to it, or copy its ~400-line `Program.cs` as the worked example of calling the libraries. |

Dependency direction is strictly `Definitions ← Core ← Testing ← Cli`, no cycles. The **zero-reference
Definitions assembly is what enforces "games are data, not code"**: it cannot see `GameState`, so an
`Apply(state)` method on an effect record would not compile there, and an editor can validate with this
assembly alone. The future `TabletopEngine.Mcp` and `TabletopEngine.Ui` attach the same way the CLI does
— by referencing Core (and Testing) — without touching these four.

> **Deviation from the design archive.** Design docs
> [01-design.md](../engine-design/01-design.md) and [02-types.md](../engine-design/02-types.md) place the
> definition read/write and `ExportSchema` methods on `GameJson`. As built they live on **`DefinitionJson`**
> in `TabletopEngine.Definitions` (so authoring tools need no runtime); `GameJson` in Core holds **only**
> state and record I/O. The CLI also gained a `balance` command (beyond the design's four) with the
> balance feature.

## 4. The surface at a glance

Every public entry point, and the doc that details **using** it. Signatures below are the real ones; the
exact signature, contract and shape of every entry point and type is in [01-api.md](01-api.md).

| Area | Entry point | Detailed in |
| --- | --- | --- |
| **Play** | `GameEngine.NewGame(GameSetup) → GameState` | [02-play.md](02-play.md) |
| | `GameEngine.LegalActions(GameState) → ImmutableArray<GameAction>` | [02-play.md](02-play.md) |
| | `GameEngine.CheckLegal(GameState, GameAction) → Legality` | [02-play.md](02-play.md) |
| | `GameEngine.Apply(GameState, GameAction) → ApplyResult` | [02-play.md](02-play.md) |
| | `GameEngine.View(GameState, PlayerId) → PlayerView` | [02-play.md](02-play.md) |
| | `GameEngine.ViewEvents(ImmutableArray<GameEvent>, PlayerId) → ImmutableArray<GameEvent>` | [02-play.md](02-play.md) |
| | `GameEngine.Inspect(GameState) → StateInspection` | [02-play.md](02-play.md) |
| | `GameEngine.Describe(GameState, GameAction) → string` | [02-play.md](02-play.md) |
| | `GameEngine.Replay(GameRecord) → ReplayResult` | [02-play.md](02-play.md) |
| | `GameJson.{WriteState, ReadState, CanonicalBytes, Hash, WriteRecord, ReadRecord}` *(Core)* | [02-play.md](02-play.md) |
| **Authoring** | `GameEngine.Validate(GameDefinition) → ValidationReport` *(static)* | [03-authoring.md](03-authoring.md) |
| | `GameEngine.Load(GameDefinition, EngineOptions?) → LoadResult` *(static)* | [03-authoring.md](03-authoring.md) |
| | `GameEngine.{Definition, DefinitionHash, Limits}` *(props)* | [03-authoring.md](03-authoring.md) |
| | `DefinitionJson.{ReadDefinitionFolder, ReadDefinition, WriteDefinition, WriteDefinitionFiles, HashDefinition}` *(Definitions)* | [03-authoring.md](03-authoring.md) |
| | `DefinitionJson.ExportSchema() → JsonNode` *(Definitions)* | [03-authoring.md](03-authoring.md) |
| | `DefinitionJson.{Validate, ValidateFiles}` *(Definitions)* | [03-authoring.md](03-authoring.md) |
| **Testing** | `Simulator.Play(engine, setup, agents, SimOptions?) → GameRecord` | [04-testing.md](04-testing.md) |
| | `Simulator.Fuzz(engine, games, seed, FuzzOptions?) → FuzzReport` | [04-testing.md](04-testing.md) |
| | `Simulator.RandomAgents(engine, seed) → Func<PlayerId, IAgent>` | [04-testing.md](04-testing.md) |
| | `Replayer.Replay(engine, record) → ReplayResult` | [04-testing.md](04-testing.md) |
| | `InvariantChecker.Check(engine, before, action, result) → ImmutableArray<string>` | [04-testing.md](04-testing.md) |
| | `ScenarioRunner.Run(engine, Scenario) → ScenarioResult` | [04-testing.md](04-testing.md) |
| | `BalanceLab.Run(engine, BalanceOptions, agents?) → BalanceRun` | [04-testing.md](04-testing.md) |
| | `BalanceReport.Summarize(run, def) → BalanceReport` (+ `ToJson` / `ToText`) | [04-testing.md](04-testing.md) |
| | `IAgent`, `RandomAgent` | [04-testing.md](04-testing.md) |
| | CLI: `validate | simulate | balance | replay | play` (exit 0 ok, 1 gating failure, 2 usage) | [04-testing.md](04-testing.md) |
| **Types & contracts** | Every public method, record and enum — exact signatures, fields, enums, diagnostic codes, throw-vs-return contracts | [01-api.md](01-api.md) |

## 5. Glossary

The load-bearing terms, defined once so the other docs use them without redefining. Fuller treatment is
in the doc named in each area above.

| Term | Meaning |
| --- | --- |
| **Definition** | `GameDefinition` — a whole authored game as immutable records (game info, counters, zones, entities + archetypes, events, procedures, actions, rules, flow, setup, scoring, checks). Loaded from a folder of JSON; identified by its `DefinitionHash`. |
| **State** | `GameState` — the complete, serializable facts of a game in progress (seq, rng, flow, players, globals, entities, zones, stack, triggers, decision, result, log). Anything derivable (legal actions, scores, live triggers) is computed, not stored. |
| **Entity** | One flat runtime record for every individuated object — card, tile, worker, board space: `id, def, owner?, zone+slot, host?, counters`. `kind` is a data label, not a C# type. No entities are created or destroyed at runtime (v1). |
| **Counter** | A named integer quantity (`min` / `max` / `start` / visibility) living in `Player`, `Entity` or `Game` scope. Resources, tokens and tracks are counters, never entities. |
| **Zone** | A named container of entities, with a layout (`Stack` / `List` / `Slots`) and ownership (`Shared` or per-`Player`, id `"<base>:<seat>"`). **Active**: triggers, cost modifiers and granted actions on entities here are live. **Visibility** (`public` / `owner` / `hidden`): what a `View` shows of its contents. |
| **Seat / player** | A seat is a fixed decision locus declared in `GameInfo.Seats` (turn order); `PlayerId` is its id; `PlayerState` holds its counters. The **agent** driving a seat (`IAgent`) is separate from the seat. |
| **Decision (Turn vs Choice)** | `Decision(Player, Kind, Node?, Prompt?)`. **Turn**: the active seat picks a top-level action. **Choice**: a paused effect asks the named player to answer (a pick / number / branch, plus `skip` or `done`). Exactly one pending decision per non-final state. |
| **Action (turn action vs choose)** | `GameAction(Actor, Type, Args)`. A **turn action** names a definition or granted action (`"playCard"`, args bind its params). A **choice answer** has `Type` `"choose"` and the pick in `Args`. "Every action is one pick", so each sub-decision is its own logged action. |
| **Effect / op** | An effect is a JSON tree of op objects — 25 ops in three groups (Control, Choice, Change). `OpCatalog` is the single source of op truth; Core handlers run them. Ops are **total**: a stale target or empty source fizzles, it never throws on game grounds. |
| **Ability** | Behaviour attached to an entity definition, in four shapes: **named** (run on demand via `invoke`), **trigger** (listens on an event), **costModifier** (alters a payment), **action** (grants a player action). All four are built from the same effect vocabulary. |
| **Procedure** | A named, reusable effect with typed params, run by the `call` op. Procedures may not recurse (a static validation check). |
| **Event (engine vs game)** | **Engine events** are a fixed set emitted by primitive ops and the loop (`counterChanged`, `entityMoved`, `turnBegan`, `revealed`, …). **Game events** are declared by the definition (`EventDef`) and raised with the `emit` op (e.g. `cardPlayed`). |
| **Trigger** | A `TriggerAbility {on, where?, if?, effect}` that listens for an event. Live only while its entity sits in an `active` zone. Matches queue as `PendingTrigger`s and resolve first-in-first-out when the stack empties, or at an explicit `settle`. |
| **Frame / stack** | The paused interpreter. `GameState.Stack` is an `ImmutableList<Frame>`; each `Frame` points at a compiled effect node (by index), with a `pc` and the picks gathered so far. Because the stack is in state, a mid-effect pause serializes and replays. |
| **Fizzle vs fail** | **Fizzle**: an op with a stale target / empty source does nothing, emits `fizzled`, and the sequence continues. **Fail**: a choice with too few options, a `skip`, or an unpayable `lose` stops its sequence and unwinds to the nearest `may` / `repeat` / `forEach` / `invoke` / root. |
| **View** | `PlayerView` — state projected to one seat: hidden zones show only a count, hidden entities carry no id, log and events redacted. Agents receive a view, never a `GameState`. |
| **Node** | A compiled effect node. `Frame.Node` indexes it; the machine counts node executions, so coverage reports **nodes never reached** (dead cards / branches random play did not exercise). |
| **Fuzz** | `Simulator.Fuzz` plays thousands of seeded random games, running `InvariantChecker` after every `Apply`. Reports failures (each a reproducible `GameRecord`), the worst step / trigger counts, and nodes never reached. Parallel across cores; deterministic. |
| **Metric** | A `checks.metrics` declaration (`tally` / `gauge` / `event`, `per` game or seat, with a `reduce`) in the card language. `BalanceLab` evaluates one per game; `BalanceReport` aggregates them for the balance report. |

## 6. Status

The engine (`TabletopEngine.Core` + `TabletopEngine.Definitions`) was declared **frozen at slice 9** — the
discipline that no new game may force an engine change. That the vocabulary is game-general, not
Everdell-shaped, was proved by authoring a second full game (Crazy Eights) with **zero `src/` changes**.
Since then a small number of **gated, logged post-freeze vocabulary changes** have extended Core, each a
*general* change with its own op-level test, recorded in
[`docs/vocabulary-changes.md`](../vocabulary-changes.md): the action layer (per-param candidate binding +
entity-granted actions), `$it` and `$this` as targets, and the spatial reductions `spread` / `components`
/ `diameter` / `pattern`. None changed the public surface — `GameEngine`, `GameJson` and `DefinitionJson`
are as documented here.

**Games that run on it** (all validate and fuzz clean):

| Game | Role | Detail in |
| --- | --- | --- |
| `everdell-duo` | The acceptance test: a full competitive 2-player game; plays end to end, 10,000-game fuzz clean, pinned golden master. | [04-testing.md](04-testing.md) |
| `crazy-eights` | Second full game (3 seats); the anti-drift gate, authored data-only with no engine change. | [03-authoring.md](03-authoring.md) |
| `harmonies` | Spatial probe (hex board); five of its six landscape/animal scorings authored in pure data via `spread` / `components` / `diameter` / `pattern`. | [03-authoring.md](03-authoring.md) |
| `nim`, `pig`, `high-card`, `collect`, `grant` | Fixtures proving, respectively, the base loop; dice (`roll` / `repeat` / `chooseNumber`); hidden zones + components + visibility; the choice vocabulary (`chooseEntity` / folded `may` / `chooseBranch`); and per-param + granted actions. | [03-authoring.md](03-authoring.md) |

**Not yet built / deferred** (each points to the doc that covers it):

| Item | Status | Covered in |
| --- | --- | --- |
| `checks.expect` (deck-math assertions) | Parses and round-trips, but **nothing evaluates it** (not in `Validate`, `Load` or the engine). Conservation is enforced dynamically by fuzz instead. | [03-authoring.md](03-authoring.md) |
| Validator: Scope, Deck-math and Likely-typo (Warning) checks; `invoke` ability-name resolution | Declared in the design check table but **not implemented**; References / Identity / Numbers / Flow / Procedures checks are. | [03-authoring.md](03-authoring.md) |
| Semantic `FieldType` resolution of a bare `$var` in a `where` / `Arg` | Parser leaves it as `Text`; the frozen matcher compares literally, so some `player:$you` triggers rarely fire. The balance collectors retype it out-of-core. | [03-authoring.md](03-authoring.md) |
| Non-random agents (greedy / heuristic) — "slice 16" | Only `RandomAgent` exists; `BalanceLab` accepts a custom `IAgent` factory but the sharper cost-tuning signal is unbuilt. | [04-testing.md](04-testing.md) |
| Spatial: token-stacking height scoring; Layer-2 `wouldHold` look-ahead | Height tiers are authorable via existing host-stacking (not an engine gap); `wouldHold` is reserved, deliberately gated on chess/Go. | [03-authoring.md](03-authoring.md) |
| MCP server, UI, networking, persistence beyond save/load | Out of scope for this phase — the whole reason this reference exists. | — |

## 7. Reading guide

- **Building the play UI** (seat a human or agent, show state, list and emit moves): read **00**, then
  **02** (play ops, the action/decision model), then **01** (the API reference) as the field reference.
- **Building the authoring UI** (create and edit a game, validate on every change): read **00**, then
  **03** (definition files, vocabulary, `Validate` / `DefinitionJson` / `ExportSchema`), then **04**
  (fuzz and scenario a draft), then **01**.
- **Building the MCP server** (expose the engine to agents): read **all five** — **02** for the tools to
  wrap, **03** for validation/loading, **04** for simulation, **01** for exact signatures and shapes, and this doc for
  the properties and glossary that underpin them.

## Known gaps / caveats

- This is the **index**, not the contract for any one call. Exact per-method semantics, edge cases, and
  JSON examples live in docs 01–04; where a signature appears here it is a pointer, not the full
  specification. Docs 01–04 are being written against this structure.
- Everything is stated as the engine **currently** behaves in this checkout (branch `docs/engine-reference`,
  which includes the Everdell, Crazy Eights, spatial and balance work). The per-area docs carry the
  precise, verified detail; this doc's own signatures were confirmed against the files below but are
  abbreviated for scanning.
- The deviations most likely to trip a reader coming from the design archive: definition JSON + schema
  live on **`DefinitionJson`** (Definitions), not `GameJson`; the CLI has a fifth command, `balance`; and
  "frozen at slice 9" coexists with the gated post-freeze changes in
  [`vocabulary-changes.md`](../vocabulary-changes.md).

## Source files

Verified against:

- `TabletopEngine.slnx` (project + folder layout)
- `src/TabletopEngine.Core/Engine/GameEngine.cs` (namespace, public methods and properties)
- `src/TabletopEngine.Core/GameJson.cs` (state + record JSON surface)
- `src/TabletopEngine.Definitions/DefinitionJson.cs` (definition JSON + schema + validate facade)
- `src/TabletopEngine.Testing/{Agents,Simulator,Replayer,InvariantChecker,ScenarioRunner,BalanceLab,BalanceReport,Collectors}.cs` (testing surface)
- `src/TabletopEngine.Cli/Program.cs` (commands and exit codes)
- `docs/build-log.md` (full — the per-slice build history and deviations)
- `docs/vocabulary-changes.md` (the five gated post-freeze engine changes)
- `docs/engine-domain-model.md`, `docs/engine-build-brief.md`, `docs/engine-design/01-design.md`,
  `docs/engine-design/02-types.md` (design archive — background, superseded where it differs)
- `games/` (the eight definitions listed under Status)
