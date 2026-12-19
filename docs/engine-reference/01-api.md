# 01 · API reference — the engine's public surface

What this doc is: the exhaustive, javadoc-grade catalogue of everything a client (the MCP server, a UI,
a test harness) **calls or passes around** — every public method, record and enum in the three engine
assemblies, with exact signatures, field meanings, nullability, JSON shape, and the throw-vs-return
contracts. Who it is for: an engineer wiring the engine into something, who needs *what a field can be*
and *what a call guarantees*, not a tutorial. Precision over prose.

**Prerequisites:** [00-overview.md](00-overview.md) for the orientation, glossary and assembly layout.
This doc catalogues **shapes and contracts**; it does not teach usage. For the play loop walkthrough see
[02-play.md](02-play.md); for the definition file format and op semantics see [03-authoring.md](03-authoring.md);
for how to run fuzz / scenarios / balance see [04-testing.md](04-testing.md).

## Contents

- [Conventions used in this catalogue](#conventions-used-in-this-catalogue)
- [1. `GameEngine` — the runtime facade](#1-gameengine--the-runtime-facade)
- [2. `GameJson` — state & record serialization](#2-gamejson--state--record-serialization)
- [3. The state graph](#3-the-state-graph)
- [4. Result, decision, action & record types](#4-result-decision-action--record-types)
- [5. View types](#5-view-types)
- [6. Validation & definition-facade types](#6-validation--definition-facade-types)
- [7. Testing types](#7-testing-types)
- [Known gaps / caveats](#known-gaps--caveats)
- [Source files](#source-files)

---

## Conventions used in this catalogue

These hold for every type below unless a type's own row says otherwise.

- **Everything is immutable.** State, result, view and record types are `sealed record`s; the four id
  types and `RngState` / `PropValue` are `readonly record struct`s. No setter mutates; a "change" is a
  new value (`with` / a new record). No method on any type here mutates its argument.
- **Collections are the immutable ones**, and their type encodes ordering:
  - `ImmutableArray<T>` / `ImmutableList<T>` — an ordered sequence (slot order, log order, turn order).
  - `ImmutableSortedDictionary<K,V>` — a map whose keys are **always kept sorted** by an explicit
    comparer: **ordinal** for `string`, `PlayerId`, `ZoneId`; **numeric** for `int`, `EntityId`. This
    ordering is what makes serialization canonical (§2).
  - A missing JSON array or map reads back as **empty**, never null.
- **`?` means optional / absent.** A nullable reference or value field is genuinely absent (not a
  sentinel); for a value, `0` / `""` are ordinary values, not "unset".
- **JSON is camelCase and strict.** `GameJson` and `DefinitionJson` serialize record properties as
  `camelCase` and enum members as `camelCase` strings; reading is strict (`UnmappedMemberHandling =
  Disallow`) — an unknown property throws. `EntityId` keys/values serialize as the string `"eN"`
  (e.g. `e17`); `PlayerId` / `ZoneId` as their raw string (`"hare"`, `"hand:hare"`).
- **A "node index"** (`int`) that appears on `Frame`, `Decision`, `Fault`, `PendingTrigger` and
  `FrameInfo` is an index into the engine's internal compiled-node table. It is **opaque to a client**;
  resolve it to a readable definition path only through [`Inspect`](#5-view-types)'s `FrameInfo.Path`.
- **Namespaces:** everything in §1–§5 is `TabletopEngine.Core`; §6 is `TabletopEngine.Definitions`;
  §7 is `TabletopEngine.Testing`. Namespaces equal assembly names.

---

## 1. `GameEngine` — the runtime facade

`sealed class TabletopEngine.Core.GameEngine`. The engine for **one compiled definition**: new games,
legality, applying actions, views and replay. Its constructor is `internal` — you obtain an instance
**only** from [`Load`](#load), via `LoadResult.Engine`. Every instance method is a **pure function of the
state it is handed**; the engine holds no per-game mutable state, so one `GameEngine` serves any number of
concurrent games of its definition.

| Member | Signature | Kind |
| --- | --- | --- |
| [`Validate`](#validate) | `static ValidationReport Validate(GameDefinition def)` | static |
| [`Load`](#load) | `static LoadResult Load(GameDefinition def, EngineOptions? options = null)` | static |
| `Definition` | `GameDefinition Definition { get; }` | property |
| `DefinitionHash` | `string DefinitionHash { get; }` | property |
| `Limits` | `LimitsDef Limits { get; }` | property |
| [`NewGame`](#newgame) | `GameState NewGame(GameSetup setup)` | instance |
| [`LegalActions`](#legalactions--checklegal) | `ImmutableArray<GameAction> LegalActions(GameState state)` | instance |
| [`CheckLegal`](#legalactions--checklegal) | `Legality CheckLegal(GameState state, GameAction action)` | instance |
| [`Apply`](#apply) | `ApplyResult Apply(GameState state, GameAction action)` | instance |
| [`View`](#5-view-types) | `PlayerView View(GameState state, PlayerId viewer)` | instance |
| [`ViewEvents`](#5-view-types) | `ImmutableArray<GameEvent> ViewEvents(ImmutableArray<GameEvent> events, PlayerId viewer)` | instance |
| [`Inspect`](#5-view-types) | `StateInspection Inspect(GameState state)` | instance |
| [`Describe`](#5-view-types) | `string Describe(GameState state, GameAction action)` | instance |
| [`Replay`](#replay) | `ReplayResult Replay(GameRecord record)` | instance |

**Properties.** `Definition` is the loaded `GameDefinition` (see [03-authoring.md](03-authoring.md) for its
field graph). `DefinitionHash` is its canonical hash (`DefinitionJson.HashDefinition`), the same value a
`GameState` / `GameRecord` carries to pin which definition it belongs to. `Limits` is the effective
[`LimitsDef`](#limitsdef) (the definition's, or the override from `EngineOptions`).

### `Validate`

`static ValidationReport Validate(GameDefinition def)`. The semantic validation an editor can run
**without the runtime** — it simply forwards to `DefinitionValidator.Validate`, so `GameEngine.Validate`,
`DefinitionJson.Validate` and `DefinitionValidator.Validate` are the one check table (§6). Pure, static,
never throws for a bad definition (it *reports*). Returns a
[`ValidationReport`](#validationreport--diagnostic--severity).

### `Load`

`static LoadResult Load(GameDefinition def, EngineOptions? options = null)`. Validates, then compiles.
Contract: the returned [`LoadResult`](#engineoptions--loadresult)`.Engine` is **non-null if and only if**
`Report.IsValid` (no `Error` diagnostics); on any error it is `null` and `Report` carries the diagnostics.
`options.Limits`, when non-null, **replaces** the definition's limits for this engine. Does not throw for an
invalid definition.

### `NewGame`

`GameState NewGame(GameSetup setup)`. Builds the opening state: seeds the RNG (`Pcg32.Seed(setup.Seed,
54)`), initializes every game- and player-scope counter to its `start`, instantiates setup components,
and runs setup/flow entry to the first decision. Returns the opening [`GameState`](#gamestate).

> **Throws** `EngineFaultException` if **setup itself faults** (hits a [limit](#limitsdef) during setup) —
> the one place a `Fault` has no caller to be handed back to. This is the only engine call that throws on
> game grounds; everywhere else a fault is *returned* (see `Apply`). Treat an authored-definition problem
> that reaches here as a bug to fix in the definition, surfaced via `Fault`.

### `LegalActions` / `CheckLegal`

`ImmutableArray<GameAction> LegalActions(GameState state)` enumerates **every** legal action for the one
pending [`Decision`](#decision--decisionkind). `Legality CheckLegal(GameState state, GameAction action)`
tests one action. Both evaluate **conditions only** — they never run effects and never build a trial
state, so "what can I do?" and "can I do this?" are cheap and side-effect-free. Neither mutates `state`.

- `LegalActions` returns the actions in a stable order; the list is **short** ("every action is one pick").
- It is **empty only** on a final state (`state.Result` set) or a dead end. A correct definition never
  dead-ends on a non-final state — `InvariantChecker` / `Fuzz` prove this (§7).
- `CheckLegal` returns [`Legality`](#legality)`{IsLegal, Rejection?}`; `Rejection` is non-null exactly when
  `IsLegal` is false and explains why with a [`RejectionCode`](#rejection--rejectioncode).

### `Apply`

`ApplyResult Apply(GameState state, GameAction action)`. The one transition function. **Total — it never
throws for a bad move or a misbehaving definition.** The returned [`ApplyResult`](#applyresult--applystatus)`.Status`
is one of:

| `Status` | `State` returned | `Events` | `Rejection` / `Fault` | When |
| --- | --- | --- | --- | --- |
| `Applied` | the **new** state (advanced to the next decision or a final result) | the emitted stream (omniscient — redact with [`ViewEvents`](#5-view-types) before showing a seat) | both null | the action was legal and ran |
| `Rejected` | the **input `state`, reference-equal** (unchanged) | empty | `Rejection` set, `Fault` null | the action was illegal (same reasons `CheckLegal` gives) |
| `Faulted` | the **input `state`, reference-equal** (unchanged) | empty | `Fault` set, `Rejection` null | a limit was hit while running the effect — a definition bug; the half-run working state is discarded |

Because a `Rejected` / `Faulted` result hands back the **same** state object, a caller can keep applying
agent picks without defensively snapshotting. Exceptions from `Apply` are reserved for **caller bugs**
(e.g. a structurally malformed `GameState`), never for game events.

### `Replay`

`ReplayResult Replay(GameRecord record)`. Replays a record from a fresh `NewGame(record.Setup)`, applying
each action in turn and hashing the state after each. Returns [`ReplayResult`](#gamerecord--replayresult)
`{State, Hashes, DivergedAt}`: `State` is the final state reached, `Hashes[i]` the canonical hash after
action `i`, and `DivergedAt` the index of the **first** action that either failed to apply (not `Applied`)
or whose checkpoint (`record.Checkpoints[Seq]`) mismatched — else `null` for a clean replay. (The
`Replayer` wrapper in §7 is a thin forward to this.)

### `EngineOptions` & `LoadResult`

`sealed record EngineOptions(LimitsDef? Limits = null)` — per-load overrides passed to `Load`. A non-null
`Limits` **replaces** the definition's limits for the resulting engine; `null` keeps the definition's.

`sealed record LoadResult(GameEngine? Engine, ValidationReport Report)` — the result of `Load`: `Engine` is
non-null **iff** `Report.IsValid`, and `Report` carries the diagnostics either way.

`sealed class EngineFaultException : Exception` — thrown when a game faults at a point with no caller to be
handed a `Fault` (notably `NewGame`). It carries `Fault Fault { get; }`; its message is
`"The engine faulted ({Code}): {Message}"`.

### `LimitsDef`

`sealed record LimitsDef(int MaxStepsPerAction = 10_000, int MaxTriggersPerAction = 256, int MaxStackDepth =
64, int MaxActionsPerGame = 5_000)` — the fault ceilings and the per-game action cap. (Lives in
`TabletopEngine.Definitions`, since it is part of `GameDefinition`; surfaced here as `GameEngine.Limits` and
overridable via `EngineOptions.Limits`.)

| Field | Default | Enforced as |
| --- | --- | --- |
| `MaxStepsPerAction` | 10 000 | [`Fault`](#fault--faultcode) `StepLimit` |
| `MaxTriggersPerAction` | 256 | [`Fault`](#fault--faultcode) `TriggerLimit` |
| `MaxStackDepth` | 64 | [`Fault`](#fault--faultcode) `DepthLimit` |
| `MaxActionsPerGame` | 5 000 | **not** a fault — the simulator / CLI per-game termination cap (§7) |

---

## 2. `GameJson` — state & record serialization

`static class TabletopEngine.Core.GameJson`. JSON for runtime values only — **state and records**.
(Definition JSON and schema export live on `DefinitionJson` in §6, not here.)

| Method | Signature | Notes |
| --- | --- | --- |
| `WriteState` | `string WriteState(GameState state)` | pretty-printed (indented) |
| `ReadState` | `GameState ReadState(string json)` | strict; throws `JsonException` on `"null"` / unknown members |
| `CanonicalBytes` | `byte[] CanonicalBytes(GameState state)` | the canonical form: same converters, **no indentation**, UTF-8 |
| `Hash` | `string Hash(GameState state)` | lowercase hex SHA-256 of `CanonicalBytes` |
| `WriteRecord` | `string WriteRecord(GameRecord record)` | pretty-printed |
| `ReadRecord` | `GameRecord ReadRecord(string json)` | strict |

**Canonical bytes are the one basis for determinism and equality.** `CanonicalBytes` / `Hash` are what
"byte-identical" always means in this engine: same definition + same `GameSetup.Seed` + same action list
⇒ identical canonical bytes at every step. Two independently-built states are "equal" **iff** their
canonical bytes match.

> **Do not compare states with record `==`.** A C# record's generated equality compares members with
> `EqualityComparer<T>.Default`, which for the `ImmutableArray` / `ImmutableList` / `ImmutableSortedDictionary`
> collections throughout `GameState` is **reference** equality, not structural. Two structurally-identical
> states built by different paths are **not** record-equal. Compare via `Hash` (or
> `CanonicalBytes(a).SequenceEqual(CanonicalBytes(b))`).

**Ordinal key ordering.** Every `ImmutableSortedDictionary` is serialized in its key order, and that order
is fixed by an explicit comparer — **ordinal** for `string` / `PlayerId` / `ZoneId` keys, **numeric** for
`int` / `EntityId` keys (System.Text.Json's built-in immutable-dictionary support has no comparer hook, and
the default string comparer is culture-sensitive, so the engine installs its own converters). This is why
map key order in the JSON is stable across runs and machines, and therefore why the hash is.

---

## 3. The state graph

Everything true about a game in progress hangs off one [`GameState`](#gamestate). It holds **primary facts
only** — anything derivable (legal actions, live triggers, scores) is computed on demand, never stored.
All records here are `TabletopEngine.Core`, immutable, and serialize via [`GameJson`](#2-gamejson--state--record-serialization).

### `GameState`

`sealed record GameState(...)`. The complete, serializable facts of a game.

| Field | Type | Client reads? | Meaning |
| --- | --- | --- | --- |
| `DefinitionHash` | `string` | yes | Which definition this state belongs to (matches `GameEngine.DefinitionHash`). |
| `Setup` | [`GameSetup`](#gamesetup) | yes | The seed + options the game was created with. |
| `Seq` | `int` | yes | Monotonic state counter; `0` at `NewGame`, +1 per applied action. Checkpoint key. |
| `Rng` | [`RngState`](#id--rng-primitive-types) | **engine-internal** | The live PCG-32 state. Present in state (so replay is exact) but **absent from `PlayerView`**. |
| `Flow` | [`FlowState`](#flowstate--flowstage) | yes | Phase / stage / round / turn / active seat. |
| `Players` | `ImmutableSortedDictionary<PlayerId, PlayerState>` | yes | Per-seat counters. |
| `Globals` | `ImmutableSortedDictionary<string, int>` | yes | Game-scope counters, by counter id. |
| `Entities` | `ImmutableSortedDictionary<EntityId, Entity>` | yes | Every entity instance, by id. |
| `Zones` | `ImmutableSortedDictionary<ZoneId, ImmutableList<EntityId?>>` | yes | Zone contents; a `Slots` zone has `null`s in empty slots (positions preserved). |
| `Stack` | `ImmutableList<Frame>` | **engine-internal** | The paused interpreter. Part of state (a mid-effect pause saves/replays) but **absent from `PlayerView`**. |
| `Triggers` | `ImmutableList<PendingTrigger>` | **engine-internal** | Queued triggers awaiting resolution. **Absent from `PlayerView`**. |
| `Decision` | [`Decision`](#decision--decisionkind)`?` | yes | The single pending decision; `null` only on a final state. |
| `Result` | [`GameResult`](#gameresult--scoresheet)`?` | yes | Non-null exactly when the game is over. |
| `Log` | `ImmutableList<LoggedAction>` | yes (redacted in a view) | Every applied action in order; the save/replay trail. |

The three **engine-internal-but-serialized** fields — `Rng`, `Stack`, `Triggers` — are what make a paused
game a plain value that saves, reloads and forks; they are present in a full `GameState` and in canonical
bytes, but **structurally absent** from [`PlayerView`](#playerview) (an agent never sees them).

### `GameSetup`

`sealed record GameSetup(ulong Seed, ImmutableSortedDictionary<string, string> Options)`. `Seed` seeds the
one game RNG; `Options` are definition-specific string knobs (variant flags), empty if none.

### `PlayerState`

`sealed record PlayerState(ImmutableSortedDictionary<string, int> Counters)`. One seat's counters, by
counter id. (The seat id is the dictionary key in `GameState.Players`; the agent driving the seat is not
part of state.)

### `Entity`

`sealed record Entity(...)`. One flat runtime record for every individuated object — card, tile, worker,
board space. No entities are created or destroyed at runtime (v1).

| Field | Type | Meaning |
| --- | --- | --- |
| `Id` | `EntityId` | Unique numeric id, assigned `1..N` in component order. |
| `Def` | `string` | The entity-definition id it is an instance of. |
| `Owner` | `PlayerId?` | Owning seat, or `null` for a shared/unowned entity. |
| `Zone` | `ZoneId` | The zone it is in now. |
| `Slot` | `int?` | Its slot index in a `Slots` zone, else `null`. |
| `Host` | `EntityId?` | The entity it is attached to (e.g. a worker on a space), else `null`. |
| `Counters` | `ImmutableSortedDictionary<string, int>` | Its entity-scope counters. |

### `FlowState` / `FlowStage`

`sealed record FlowState(string Phase, FlowStage Stage, int Round, int Turn, PlayerId? Active, bool
TurnOpen, bool MainActionDone, int Skips)`.

| Field | Meaning |
| --- | --- |
| `Phase` | The current phase id (from the definition's flow). |
| `Stage` | [`FlowStage`](#flowstate--flowstage) — where within the phase lifecycle. |
| `Round` | Rounds elapsed in this phase. |
| `Turn` | Turns elapsed in this phase. |
| `Active` | The seat whose turn it is, or `null` outside a turn. |
| `TurnOpen` | A turn is in progress. |
| `MainActionDone` | The active seat has spent its main action this turn. |
| `Skips` | Consecutive no-action skips (drives a "nobody can act" phase end). |

`enum FlowStage { Entering, Turns, Exiting, Ended }` — `Entering`: running the phase's `onEnter`; `Turns`:
taking turns; `Exiting`: running `onExit`; `Ended`: the game is over.

### `Frame` / `RootKind`

`sealed record Frame(int Node, int Pc, RootKind? Root, PlayerId? You, EntityId? This,
ImmutableSortedDictionary<string, Value> Vars, ImmutableList<string> Picks, bool Skippable)`. One paused
effect on the `Stack`. Plain data, so a paused game is just state.

| Field | Meaning |
| --- | --- |
| `Node` | Compiled-node index of the effect this frame is executing (opaque; resolve via `Inspect`). |
| `Pc` | Program counter / phase within that node. |
| `Root` | [`RootKind`](#frame--rootkind)`?` — set when this frame is a root (an action / trigger boundary), else `null`. |
| `You` | The acting seat in scope (`$you`). |
| `This` | The carrier entity in scope (`$this`). |
| `Vars` | Bound variables in scope, by name → [`Value`](#value--valuekind). |
| `Picks` | The answers / bindings gathered so far at this node (stage-prefixed strings). |
| `Skippable` | This frame may be skipped (a folded `may` branch). |

`enum RootKind { MainAction, FreeAction, Trigger, System }` — the kind of boundary a root frame marks:
the active seat's main action; a free action (may interrupt a pending choice); a trigger resolution; or an
engine/system effect (setup, flow entry/exit).

### `PendingTrigger`

`sealed record PendingTrigger(EntityId? Source, PlayerId? Controller, int Node, GameEvent Event)`. A
matched trigger waiting in `GameState.Triggers`. `Source` is the entity whose ability it is (`null` for a
game rule); `Controller` the seat that controls it (`null` for a rule / shared-zone entity); `Node` the
trigger's effect node; `Event` the [`GameEvent`](#gameevent) that matched it.

### `GameEvent`

`sealed record GameEvent(string Name, ImmutableSortedDictionary<string, Value> Fields, ImmutableArray<PlayerId> SeenBy)`.
A fact emitted while an action runs. The `Apply` result's `Events` are these; `SeenBy` is the audience
computed at emission (used by [`ViewEvents`](#5-view-types) to redact). `Fields` are the event's payload by
name → [`Value`](#value--valuekind).

`Name` is one of the fixed **engine events** below, or a **game event** declared by the definition
(`EventDef`) and raised with `emit`. The engine-event set (what the validator accepts for a trigger `on`):

| Engine event | Typically carries / emitted when |
| --- | --- |
| `counterChanged` | a counter moved (`gain` / `lose` / `set` / `transfer` / `pay`) |
| `entityMoved` | an entity changed zone (`move` / `refill` / `pay`) |
| `entityAttached` | an entity was attached to a host (`attach`) |
| `abilityInvoked` | a named ability ran (`invoke`) |
| `zoneShuffled` | a zone was shuffled (`shuffle`) |
| `revealed` | entities were revealed (`reveal`) |
| `rolled` | a die was rolled (`roll`) |
| `fizzled` | an op did nothing (stale target / empty source) |
| `choiceForced` | a forced pick was auto-resolved |
| `actionTaken` | an action was applied |
| `turnBegan` / `turnEnded` | turn boundaries |
| `phaseBegan` / `phaseEnded` | phase boundaries |
| `gameStarted` / `gameEnded` | game boundaries |

(When each fires and what fields it carries is op/loop detail — see [02-play.md](02-play.md) and
[03-authoring.md](03-authoring.md). The op→event mapping is also in [`OpCatalog`](#opcatalog)'s `Emits`.)

### `Value` / `ValueKind`

`sealed record Value(ValueKind Kind, int Number, string? Text, ImmutableArray<EntityId> Entities,
ImmutableSortedDictionary<string, int>? Bag)`. A small closed union. **Exactly the field(s) for `Kind` are
meaningful**, and the JSON writes only those, behind a short `"kind"` tag.

| `ValueKind` | Meaningful field | JSON shape | Holds |
| --- | --- | --- | --- |
| `Number` | `Number` | `{"kind":"number","number":3}` | an integer |
| `Player` | `Text` | `{"kind":"player","text":"hare"}` | a seat id |
| `Entities` | `Entities` | `{"kind":"entities","entities":["e3","e7"]}` | an entity list |
| `Counter` | `Text` | `{"kind":"counter","text":"wood"}` | a counter id |
| `Zone` | `Text` | `{"kind":"zone","text":"hand:hare"}` | a zone id |
| `Text` | `Text` | `{"kind":"text","text":"spring"}` | an arbitrary string / prop value |
| `Bag` | `Bag` | `{"kind":"bag","bag":{"wood":2}}` | a counter bag (what `chooseCounter` binds) |

### Id & RNG primitive types

| Type | Definition | JSON | Ordering |
| --- | --- | --- | --- |
| `PlayerId` | `readonly record struct PlayerId(string Value)` | `"hare"` | ordinal on `Value` |
| `EntityId` | `readonly record struct EntityId(int Value)` | `"e17"` | numeric on `Value` |
| `ZoneId` | `readonly record struct ZoneId(string Value)` | `"hand:hare"` or `"deck"` | ordinal on `Value` |
| `RngState` | `readonly record struct RngState(ulong State, ulong Stream)` | `{"state":…,"stream":…}` | n/a — the PCG-32 LCG state + odd stream increment (16 bytes) |

`Pcg32` (`static class`) is the engine's one RNG (PCG XSH-RR 64/32), exposed for agents and tools that need
the *same* generator: `RngState Seed(ulong initState, ulong initSequence)`, `(RngState, uint) Next(RngState)`,
`(RngState, uint) NextBelow(RngState, uint bound)` (unbiased `[0,bound)`; throws `ArgumentOutOfRangeException`
if `bound == 0`). Pure: each call takes a state and returns the next. A `RandomAgent` (§7) uses it on its
own stream, separate from any game RNG.

---

## 4. Result, decision, action & record types

All `TabletopEngine.Core`. These are the values that flow in and out of `Apply`, `CheckLegal` and `Replay`.

### `Decision` / `DecisionKind`

`sealed record Decision(PlayerId Player, DecisionKind Kind, int? Node, string? Prompt)`. The **single**
pending decision of a non-final state. `Player` is who must answer; `Node` is the compiled node of the
paused choice op (for a `Choice`; `null` for a `Turn`); `Prompt` is an optional label.

`enum DecisionKind { Turn, Choice }`:

| Member | Meaning | The action that answers it |
| --- | --- | --- |
| `Turn` | the active seat picks a **top-level action** | a turn action — `Type` names a definition/granted action; `Args` bind its params |
| `Choice` | a paused effect **asks** the named player | a choice answer — `Type` is `"choose"`, the pick is in `Args` |

### `GameAction` / `LoggedAction`

`sealed record GameAction(PlayerId Actor, string Type, ImmutableSortedDictionary<string, string> Args)`.
The one unit of input. `Actor` is who is acting; `Type` is an action id or the literal `"choose"`; `Args`
are string→string params (binding an action's params, or carrying the choice pick, e.g. `{"pick":"e7"}`).
"Every action is one pick," so each sub-decision is its own `GameAction`.

`sealed record LoggedAction(GameAction Action, ImmutableArray<string> HiddenArgs)`. What `GameState.Log`
stores: the action plus **which of its arg keys named a non-public entity when it was applied**, so a later
`View` can redact them consistently even if visibility has since changed. (A `PlayerView`'s `Log` is the
redacted `GameAction`s — the `HiddenArgs` are applied, not exposed.)

### `ApplyResult` / `ApplyStatus`

`sealed record ApplyResult(ApplyStatus Status, GameState State, ImmutableArray<GameEvent> Events,
Rejection? Rejection, Fault? Fault)`. The return of `Apply` — see the [contract table](#apply) for the
per-status guarantees. `enum ApplyStatus { Applied, Rejected, Faulted }`.

### `Rejection` / `RejectionCode`

`sealed record Rejection(RejectionCode Code, string Message)`. Why an action was refused as **illegal**
(`Apply` → `Rejected`, or `CheckLegal` → `IsLegal == false`). `Message` is a human string; `Code` is the
stable discriminator:

| `RejectionCode` | Meaning |
| --- | --- |
| `GameOver` | the game is already over (`Result` set) — no action is accepted |
| `NotYourDecision` | the actor is not the seat whose decision is pending |
| `UnknownAction` | `Type` names no available action for this state |
| `WrongDecisionKind` | the action kind does not match the pending decision — a `"choose"` with no choice pending, or a non-free turn action attempted while a choice is pending (only a **free** action may interrupt a choice) |
| `BadArgument` | the args are wrong: missing/extra keys for the action's params, an arg that should be an entity id is malformed, or a named entity is not a candidate for that param |
| `RequirementNotMet` | the action's `require` condition does not hold in this state |
| `NotAnOption` | a choice answer that is not among the currently-offered options |

### `Fault` / `FaultCode`

`sealed record Fault(FaultCode Code, string Message, int? Node)`. A **definition bug** caught at runtime
(`Apply` → `Faulted`, or thrown as `EngineFaultException` from `NewGame`). `Node` is the compiled node
where it tripped (opaque). Each code maps to a [`LimitsDef`](#limitsdef) ceiling:

| `FaultCode` | Tripped when one action exceeds… | Limit field |
| --- | --- | --- |
| `StepLimit` | the step budget (a runaway effect loop) | `MaxStepsPerAction` (default 10 000) |
| `TriggerLimit` | the trigger budget (a trigger storm / cascade) | `MaxTriggersPerAction` (default 256) |
| `DepthLimit` | the stack-depth budget (effect nesting too deep) | `MaxStackDepth` (default 64) |

(`LimitsDef.MaxActionsPerGame`, default 5 000, is **not** a `Fault` — no `Apply` enforces it. It is the
per-game termination cap used by the simulator / CLI, §7.)

### `Legality`

`sealed record Legality(bool IsLegal, Rejection? Rejection)`. The return of `CheckLegal`: `Rejection` is
non-null **iff** `IsLegal` is false.

### `GameResult` / `ScoreSheet`

`sealed record GameResult(ImmutableArray<PlayerId> Winners, ImmutableSortedDictionary<PlayerId, ScoreSheet> Scores)`.
Set on `GameState.Result` when the game ends. `Winners` is the winning seat(s) — **empty** for no winner,
one for a sole winner, more than one for a tie that tiebreakers did not break. `Scores` is every seat's sheet.

`sealed record ScoreSheet(ImmutableSortedDictionary<string, int> Lines, int Total, ImmutableArray<int> Tiebreakers)`:
`Lines` is the per-score-line breakdown (by line id), `Total` their sum (the headline score), `Tiebreakers`
the ordered tiebreak values.

### `GameRecord` / `ReplayResult`

`sealed record GameRecord(string DefinitionHash, GameSetup Setup, ImmutableArray<GameAction> Actions,
ImmutableSortedDictionary<int, string> Checkpoints)`. The **save format and the bug-report format** in one:
the definition hash, the setup, and the action list — enough to reproduce a game byte-for-byte via
[`Replay`](#replay). `Checkpoints` maps a `Seq` to the expected state hash at that point (may be empty);
`Replay` / fuzz check them.

`sealed record ReplayResult(GameState State, ImmutableArray<string> Hashes, int? DivergedAt)`. See
[`Replay`](#replay) for the field contract.

---

## 5. View types

The redaction layer. The **MCP server must hand an agent a [`PlayerView`](#playerview), never a
`GameState`** — hidden information is hidden by construction here, not by convention. All `TabletopEngine.Core`.
`View`, `ViewEvents`, `Inspect` and `Describe` (§1) build these; each is a pure function of the state.

### `PlayerView`

`sealed record PlayerView(PlayerId Viewer, FlowState Flow, ImmutableSortedDictionary<string, int> Globals,
Decision? Decision, ImmutableSortedDictionary<PlayerId, PlayerState> Players,
ImmutableSortedDictionary<ZoneId, ZoneView> Zones, ImmutableSortedDictionary<EntityId, Entity> Entities,
GameResult? Result, ImmutableList<GameAction> Log)`. `GameState` projected to what one seat (`Viewer`) may
see.

| Field | Included as | Redaction rule |
| --- | --- | --- |
| `Viewer` | the seat this view is for | — |
| `Flow` | the full `FlowState` | verbatim (flow is public) |
| `Globals` | game counters | **only** counters with `Visibility.Public`; hidden/owner globals are **absent** |
| `Decision` | the pending decision | verbatim |
| `Players` | every seat's `PlayerState` | each seat present, but its `Counters` are filtered to those the viewer may see — `Public` always; `Owner` only when the viewer owns that seat; `Hidden` never |
| `Zones` | a [`ZoneView`](#zoneview) per zone | `Count` always; `Items` only when the viewer may see the zone's contents, else `null` (count-only) |
| `Entities` | entity instances | **only** entities whose current zone the viewer may see; the rest are absent (no id leaks) |
| `Result` | the final result | verbatim once set |
| `Log` | `ImmutableList<GameAction>` | each logged action with the actor's hidden args masked to `"hidden"` (the viewer's own actions are verbatim) |

**Structurally absent** from `PlayerView` (never projected, for anyone): `DefinitionHash`, `Setup`, `Seq`,
`Rng`, `Stack`, `Triggers`.

**Which seats may see a zone** (also the rule behind `Entities` / `Globals` filtering): from the zone
**definition's** `Visibility` — `Public` → every seat; `Owner` → the single seat in a per-player zone's
`"<base>:<seat>"` id suffix (a **shared** `Owner` zone reveals to **nobody**); `Hidden` → nobody; an
unknown zone → nobody.

### `ZoneView`

`sealed record ZoneView(int Count, ImmutableList<EntityId?>? Items)`. `Count` is the number of **entities**
(non-null slots), always present. `Items` is the raw slot list (with `null`s for empty `Slots` positions)
when the viewer may see the contents, else `null` — the viewer then knows **how many** but not **which**.

### `StateInspection` / `LiveTrigger` / `LiveModifier` / `FrameInfo`

`sealed record StateInspection(GameState State, ImmutableArray<LiveTrigger> Triggers, ImmutableArray<LiveModifier>
Modifiers, ImmutableArray<FrameInfo> Stack)`. The **omniscient** view from `Inspect`, for designers / the
CLI — **never an agent**. It is the full state plus the facts state does not store directly: the triggers
and cost modifiers **live right now** (rules, plus entities in active zones), and the stack rendered
readable.

| Type | Fields | Meaning |
| --- | --- | --- |
| `LiveTrigger` | `(EntityId? Source, PlayerId? Controller, string On, string Path)` | a trigger currently listening: its carrier entity (`null` = game rule), controlling seat (`null` = rule / shared), the event `On`, and the definition `Path` (e.g. `rules/0`, `entities/clocktower/abilities/1`) |
| `LiveModifier` | `(EntityId Source, PlayerId? Controller, string Id, string Path)` | a cost modifier currently in play: carrier, controller, modifier `Id`, definition `Path` |
| `FrameInfo` | `(int Node, string Path, string Op, int Pc)` | one stack frame made readable: node index, its definition `Path`, the op name (`seq`, `pay`, …), and `Pc` |

### Event redaction & labels

`ViewEvents(events, viewer)` redacts an `Apply` event stream for one seat: an event whose `SeenBy` contains
the viewer is kept **verbatim**; otherwise every `Entities`-kind field is blanked to an **empty list** — the
event's name and shape survive, the hidden ids do not.

`Describe(state, action)` returns a short human label, e.g. `"hare: playCard(card=e7)"`, `"hare chooses e3"`,
`"hare: draw"`. The exact format is **not a pinned contract** (readable and deterministic, for logs/UI).

---

## 6. Validation & definition-facade types

`TabletopEngine.Definitions` — the data + validation tier, with **zero project references** (an editor can
validate with this assembly alone, no runtime). This section catalogues the **shapes** of the validation
report, the diagnostic codes, and the facade/catalogue types. The `GameDefinition` record graph itself (its
section records, the op/selector/expr/condition vocabulary) and op **semantics** are [03-authoring.md](03-authoring.md)'s
subject; here they appear only as the thing you pass to `Validate` / `Load`.

### `ValidationReport` / `Diagnostic` / `Severity`

`sealed record ValidationReport(ImmutableArray<Diagnostic> Diagnostics)` with `bool IsValid =>
Diagnostics all have Severity != Error` — i.e. **warnings do not make a report invalid**; only an `Error`
does, and only an `Error`-free report lets `Load` produce an engine.

`sealed record Diagnostic(Severity Severity, string Code, string Message, string Path, string? File = null,
int? Line = null, int? Column = null)`:

| Field | Meaning |
| --- | --- |
| `Severity` | `enum Severity { Error, Warning }` — `Error` blocks load; `Warning` is advisory (none are emitted today, see below) |
| `Code` | the stable dotted code (tables below) |
| `Message` | a human explanation |
| `Path` | the element's stable id path, e.g. `entities/spelunker/abilities/0/effect/steps/1` — where in the definition the problem is |
| `File` / `Line` / `Column` | set **only** for raw JSON parse errors from `ValidateFiles` / folder reads; `null` for semantic diagnostics |

**Diagnostic codes — semantic** (emitted by `DefinitionValidator.Validate`, i.e. `GameEngine.Validate` /
`DefinitionJson.Validate`). All are `Error` severity:

| Code | Raised when |
| --- | --- |
| `identity.duplicateId` | a `counters` / `zones` / `actions` id is defined more than once |
| `numbers.minAboveMax` | a counter's `min` exceeds its `max` |
| `numbers.startOutOfBounds` | a counter's `start` is outside `[min, max]` |
| `references.unknownCounter` | a counter group — or a metric `value` — names a counter that is not declared |
| `references.unknownCounterGroup` | a metric `value` names a counter group that is not declared |
| `references.unknownProcedure` | a `call` names a procedure that is not declared |
| `references.unknownEvent` | an `emit` names a game event that is not declared |
| `references.undeclaredTriggerEvent` | a trigger / rule `on` is neither an engine event nor a declared game event |
| `references.undeclaredMetricEvent` | an `event` metric's `on` is neither an engine event nor a declared game event |
| `references.unknownEventField` | an `event` metric's `where` names a field the event's payload does not declare |
| `flow.missingStartPhase` | `flow.start` is not a declared phase |
| `flow.nextGoesNowhere` | a phase's `next` is not a declared phase |
| `procedures.recursion` | a procedure calls itself, directly or transitively |

**Diagnostic codes — structural** (emitted by the **parser**, `DefinitionReader` / `ReadDefinition` /
`ReadDefinitionFolder`; surfaced in the parse report, and included ahead of the semantic ones by
`ValidateFiles`). These report a malformed file; all are `Error`:

| Code family / code | Raised when |
| --- | --- |
| `structure.parseError` | raw JSON failed to parse (carries `File` / `Line` / `Column`) |
| `structure.unknownSection`, `structure.duplicateSection` | an unknown or repeated top-level definition section |
| `structure.unknownProperty` | an unexpected property on a known object (e.g. a cross-kind metric field) |
| `structure.missingField` | a required field is absent |
| `structure.unknownOp` | an effect names an op not in `OpCatalog` |
| `structure.unknownAbilityType`, `structure.unknownCostChangeType`, `structure.unknownConditionHead`, `structure.unknownExprHead` | an ability / cost-change / condition / expression with an unknown discriminator |
| `structure.invalidEnumValue` | a string is not a member of the target enum |
| `structure.expected…` | a value of the wrong JSON type for the target shape — `expectedObject`, `expectedArray`, `expectedString`, `expectedInteger`, `expectedBoolean`, `expectedPair`, `expectedArg`, `expectedCondition`, `expectedCounterSet`, `expectedExpr`, `expectedFieldMatch`, `expectedIntMatch`, `expectedEntityRef`, `expectedHolderRef`, `expectedPlayerRef`, `expectedZoneRef`, `expectedTarget`, `expectedPropValue` |
| `structure.invalid…` | a malformed value of a known shape — `invalidEntityRef`, `invalidHolderRef`, `invalidPlayerRef`, `invalidZoneRef`, `invalidPropMatch`, `invalidLet` |
| `identity.duplicateId` | also emitted at parse time for a duplicate section-level id |
| `references.unknownArchetype`, `flow.archetypeCycle` | an entity `extends` an undeclared archetype, or an archetype-extension cycle (emitted during the archetype merge at read time) |

**Design-doc checks NOT yet implemented** (a definition can pass `Validate` and still have these latent):

- **Scope** — a counter used on a holder its scope disallows; slot-index / table-row bounds.
- **Deck math** — `checks.expect` is **parsed and round-trips but never evaluated** (not by `Validate`,
  `Load`, or the engine); conservation is instead caught dynamically by fuzz invariants (§7).
- **Likely-typos** — the `Warning`-severity advisory checks. **No `Warning` diagnostic is produced today**;
  every emitted diagnostic is an `Error`.
- `invoke`'s `ability` name is not reference-checked (the target entity is generally not statically known).
- A metric `value`'s zone/selector/prop/entity references are not checked (only its counters / counter
  groups are).

### `DefinitionJson` — the definition facade

`static class DefinitionJson`. Read, write, hash, validate and schema-export a definition — the
definition-side counterpart of `GameJson`.

| Method | Signature | Does |
| --- | --- | --- |
| `ReadDefinitionFolder` | `GameDefinition ReadDefinitionFolder(string path, out ValidationReport parseReport)` | read + merge a folder of `*.json` into a `GameDefinition`; structural problems go to `parseReport` |
| `ReadDefinition` | `GameDefinition ReadDefinition(IReadOnlyDictionary<string,string> jsonByPath, out ValidationReport parseReport)` | same, from an in-memory path→text map |
| `WriteDefinition` | `string WriteDefinition(GameDefinition def)` | the canonical single-document text |
| `WriteDefinitionFiles` | `IReadOnlyDictionary<string,string> WriteDefinitionFiles(GameDefinition def)` | the per-file split |
| `HashDefinition` | `string HashDefinition(GameDefinition def)` | lowercase-hex SHA-256 of the canonical bytes (the `DefinitionHash` a state/record carries) |
| `ExportSchema` | `JsonNode ExportSchema()` | a JSON Schema for the definition format, driven from `OpCatalog` |
| `Validate` | `ValidationReport Validate(GameDefinition def)` | the semantic checks (same as `GameEngine.Validate`) |
| `ValidateFiles` | `ValidationReport ValidateFiles(IReadOnlyDictionary<string,string> jsonByPath)` | parse **then** validate — parse diagnostics first, then semantic, in that order |

`static class DefinitionValidator` exposes the one semantic entry point, `ValidationReport
Validate(GameDefinition def)`, that `GameEngine.Validate` and `DefinitionJson.Validate` both forward to.

> **Note (diverges from the design archive):** definition JSON, hashing and `ExportSchema` live on
> `DefinitionJson` here, **not** on `GameJson`. See [00-overview.md](00-overview.md).

### `OpCatalog`

`static class OpCatalog` — the single list of ops that drives JSON reading, validation and schema export.
The op **semantics** are [03-authoring.md](03-authoring.md); the **types** are:

| Member | Signature / shape |
| --- | --- |
| `OpCatalog.All` | `ImmutableArray<OpInfo> All { get; }` — all 25 ops |
| `OpCatalog.Get` | `OpInfo Get(string name)` — throws `KeyNotFoundException` if unknown |
| `OpCatalog.TryGet` | `OpInfo? TryGet(string name)` — `null` if unknown |
| `OpInfo` | `sealed record OpInfo(string Name, Type RecordType, OpGroup Group, ImmutableArray<string> Emits, ImmutableArray<OpField> Fields)` |
| `OpField` | `sealed record OpField(string Name, RefKind Refers, bool Binds)` — a field that references another element (`Refers`) or introduces a new bound name (`Binds`) |
| `OpGroup` | `enum OpGroup { Control, Choice, Change }` — the three op families |
| `RefKind` | `enum RefKind { None, Counter, CounterGroup, Zone, Procedure, Event, Ability, Table, Selector, Variable }` — what kind of element a field names |

`OpInfo.Emits` is the engine events an op can emit (e.g. `gain` → `counterChanged`; `pay` →
`counterChanged`, `entityMoved`), the mapping behind the engine-event table in §3.

---

## 7. Testing types

`TabletopEngine.Testing` — simulation as a library. This section catalogues the **shapes** (records,
options, reports) and the method signatures; **how to run** a fuzz / scenario / balance pass, and what the
numbers mean, is [04-testing.md](04-testing.md).

### Agents

`interface IAgent { GameAction Choose(PlayerView view, ImmutableArray<GameAction> legal); }` — the
pluggable decision maker. It is handed **only** the seat's `PlayerView` (never the full state, so it cannot
cheat) and the legal set, and returns one of them.

`sealed class RandomAgent : IAgent` — the uniform-random baseline. Constructors `RandomAgent(ulong seed,
ulong stream)` and `RandomAgent(RngState rng)`; its randomness is the engine's own `Pcg32` on its **own**
stream, separate from any game RNG. `Choose` picks uniformly; it throws `InvalidOperationException` if asked
to choose from an empty set (a dead end — a bug the fuzzer flags). (Non-random greedy/heuristic agents are
not yet built — see Known gaps.)

### `Simulator`, options & the fuzz report

`static class Simulator`:

| Method | Signature |
| --- | --- |
| `Play` | `GameRecord Play(GameEngine engine, GameSetup setup, Func<PlayerId, IAgent> agents, SimOptions? options = null)` |
| `Fuzz` | `FuzzReport Fuzz(GameEngine engine, int games, ulong seed, FuzzOptions? options = null)` |
| `RandomAgents` | `Func<PlayerId, IAgent> RandomAgents(GameEngine engine, ulong seed)` |

`sealed record SimOptions(int RoundTripEvery = 0, int CheckpointEvery = 0)` — per-playthrough knobs:
serialize-and-reload the live state every `RoundTripEvery` actions (proving a paused stack survives a save;
`0` = off), and stamp a state hash every `CheckpointEvery` actions into the record (`0` = off).

`sealed record FuzzOptions(SimOptions Sim, bool CheckInvariants = true, int Parallelism = 0, double
GoalMeanGameMs = 10, double? FailAboveMeanGameMs = null)` — fuzz knobs: the round-trip cadence to carry into
each game; whether to run `InvariantChecker` after every action; the worker count (`0` = one per core); the
reported speed goal (never fails a run on its own); and an optional hard speed gate.

`sealed record FuzzReport(int Games, ImmutableArray<GameRecord> Failures, ImmutableArray<string>
FailureReasons, double MeanGameMs, int MaxStepsInOneAction, int MaxTriggersInOneAction,
ImmutableArray<string> NodesNeverReached)` — the outcome: a reproducing `GameRecord` per failing game with a
parallel human reason, the mean per-game time, the worst step / trigger counts seen in any one action, and
the definition **paths of nodes no game reached** (dead content under this agent). A clean run has empty
`Failures` / `FailureReasons`.

### `Replayer` & `InvariantChecker`

`static class Replayer` — `ReplayResult Replay(GameEngine engine, GameRecord record)`, a thin forward to
`GameEngine.Replay`.

`static class InvariantChecker` — `ImmutableArray<string> Check(GameEngine engine, GameState before,
GameAction action, ApplyResult result)`. Runs the fuzz invariant table against one applied action and
returns a message per violation (**empty = clean**). It only reads the result; it never calls the engine
with new actions. The invariants: no `Faulted`; no `Rejected` of an enumerated-legal action; counters in
bounds; entities conserved (each in exactly one zone, zone lists and locations agree, one entity per slot,
hosts exist); no dead end; no view leak; and every author `checks.invariants` condition holds.

### Scenarios

`sealed record Scenario(string Id, GameState Start, ImmutableArray<GameAction> Actions,
ImmutableArray<NamedCondition> Expect)` — a data-authored per-card test: a full starting state, a script of
actions, and conditions to assert on the final state (written in the card condition language).

`sealed record ScenarioResult(string Id, bool Passed, ImmutableArray<string> Failures)`.

`static class ScenarioRunner` — `ScenarioResult Run(GameEngine engine, Scenario scenario)`. Plays the script
from `Start`, then evaluates `Expect`; a rejected or faulted action stops the run and is itself a failure.

### Balance: options, rows & coverage (`BalanceLab`)

`static class BalanceLab` — `BalanceRun Run(GameEngine engine, BalanceOptions options, Func<PlayerId,
IAgent>? agents = null)`. Plays `options.Games` seeded games (the **identical** games `Fuzz` would, with the
same invariants always on), recording a structured row per game.

`sealed record BalanceOptions(int Games, ulong Seed, SimOptions? Sim = null, ImmutableArray<string>?
OnlyMetrics = null, bool KeepAllRecords = false, int MaxFlaggedRecords = 50, int? MaxDegreeOfParallelism =
null, int? FlagScoreSpreadAbove = null, int? FlagActionsAbove = null, int? FlagActionsBelow = null)`:

| Field | Meaning |
| --- | --- |
| `Games`, `Seed` | how many games, and the master seed (per-game seeds are derived from it) |
| `Sim` | round-trip cadence carried into each game (invariant checks + action cap are always on) |
| `OnlyMetrics` | restrict which declared metrics are computed (`null` = all); built-in fields are always collected |
| `KeepAllRecords` | retain a reproduction for **every** flagged game, ignoring the cap |
| `MaxFlaggedRecords` | cap on retained reproductions (default 50) |
| `MaxDegreeOfParallelism` | worker count (`null`/≤0 = one per core) |
| `FlagScoreSpreadAbove` / `FlagActionsAbove` / `FlagActionsBelow` | opt-in outlier flags (all default off): retain an OK game whose winner-loser spread, or length, crosses the bound |

`enum OutcomeStatus { Ok, Faulted, InvariantBroken }` — how a game ended, for the integrity layer: finished
cleanly; faulted (a limit); or broke an invariant (a conservation / dead-end / round-trip / author-invariant
failure, or non-termination).

`sealed record GameOutcome(int Index, ulong Seed, ImmutableArray<PlayerId> Winners, PlayerId? WinnerSeat,
ImmutableSortedDictionary<PlayerId,int> Totals, ImmutableSortedDictionary<PlayerId,
ImmutableSortedDictionary<string,int>> ScoreLines, int Turns, int Actions, string EndPhase, OutcomeStatus
Status, string? FailureCode, ImmutableSortedDictionary<string,long> Metrics)` — one flat, serializable
row. `WinnerSeat` is the sole winner (`null` on a draw/tie); `Totals` and `ScoreLines` the per-seat score
breakdown; `EndPhase` the phase the game ended in; `FailureCode` a short code when `Status != Ok`;
`Metrics` the declared-metric values keyed by id (or `id:<seat>` for a per-seat metric).

`sealed record FlaggedGame(string Reason, GameRecord Record, int Index, ulong Seed)` — a retained
reproduction: a one-line reason plus the record (and index/seed) to jump straight to `replay`.

`sealed record BalanceCoverage(ImmutableArray<string> NodePaths, ImmutableArray<int> Hits)` — the raw
node-coverage aggregate: each compiled node's path and its total executions summed over every game (a
zero-hit node is dead content under this agent).

`sealed record BalanceRun(string DefinitionHash, string AgentDescription, int Games, ulong Seed,
ImmutableArray<GameOutcome> Outcomes, ImmutableArray<FlaggedGame> Flagged, BalanceCoverage Coverage, int
MaxStepsInOneAction, int MaxTriggersInOneAction, double MeanGameMs)` — the raw product of a run (rows sorted
by index, so identical regardless of fan-out). [`BalanceReport.Summarize`](#balance-the-report) turns it into
the interpretable report.

### Balance: the report

`sealed record BalanceReport(string DefinitionHash, string AgentDescription, int Games, ulong Seed,
Integrity Integrity, OutcomeSummary Outcomes, LengthSummary Length, ScoreSummary Score,
ImmutableArray<MetricSummary> Metrics, CoverageSummary Coverage, ImmutableArray<FlaggedGame> Flagged)`. The
interpretable aggregate, with:

- `static BalanceReport Summarize(BalanceRun run, GameDefinition def)` — aggregate the rows (the definition
  supplies the score-line order, metric kinds, and seats). Deterministic and timing-free, so two same-seed
  runs compare equal.
- `string ToJson()` — the canonical JSON product (indented).
- `string ToText(string gameId)` — the CLI's readable summary.

Sub-records:

| Type | Shape | Meaning |
| --- | --- | --- |
| `Integrity` | `(int Faults, int InvariantBreaks, ImmutableArray<FlaggedGame> Reproductions)` + `bool IsClean => Faults == 0 && InvariantBreaks == 0` | the non-negotiable layer the CLI gates on |
| `SeatRate` | `(PlayerId Seat, int Wins, double Rate, double Lo, double Hi)` | a seat's win rate with a Wilson 95% interval (`Lo`/`Hi`) |
| `OutcomeSummary` | `(int Games, ImmutableArray<SeatRate> Seats, int Draws, double DrawRate)` | the headline seat-advantage figures |
| `Distribution` | `(double Mean, long P50, long P95, long Min, long Max)` | a distribution, not just a mean |
| `LengthSummary` | `(Distribution Turns, Distribution Actions)` | game length |
| `ScoreLineShare` | `(string Line, double MeanPerSeat, double SharePercent)` | where points come from |
| `ScoreSummary` | `(Distribution Totals, ImmutableArray<ScoreLineShare> Composition)` | score totals + composition |
| `MetricSummary` | `(string Id, string Kind, string Per, double Mean, long P50, long P95, long Min, long Max, long Total)` | one declared metric rolled up (`Kind`/`Per` are the lowercased strings `"tally"`/`"gauge"`/`"event"` and `"game"`/`"seat"`) |
| `CoverageSummary` | `(int TotalNodes, int ReachedNodes, ImmutableArray<string> NodesNeverReached, ImmutableArray<string> CardsNeverReached)` | dead content: unreached nodes and whole dead cards |

### The declared-metric shapes (`checks.metrics`)

`BalanceLab` evaluates metrics the definition declares; the declaration types live in
`TabletopEngine.Definitions` and are authored in `checks.metrics` ([03-authoring.md](03-authoring.md)).
Catalogued here because they are what a balance run consumes:

`sealed record Metric(string Id, MetricKind Kind, MetricPer Per, MetricReduce Reduce, Expr? Value, string?
On, EventFilter? Where)` — exactly one half is populated by `Kind`: a `tally`/`gauge` carries `Value` (and
`Reduce`), with `On`/`Where` null; an `event` carries `On` (and optional `Where`), with `Value` null.

| Enum | Members | Meaning |
| --- | --- | --- |
| `MetricKind` | `Tally`, `Gauge`, `Event` | `Tally` folds a per-step `Value` with `Reduce`; `Gauge` evaluates `Value` once at game end; `Event` counts emissions of `On` matching `Where` |
| `MetricPer` | `Game`, `Seat` | one value per game, or one per seat (`id:<seat>`, `$you` bound to the seat) |
| `MetricReduce` | `Sum`, `Max`, `Min`, `Last` | how a tally/gauge's per-step values fold; default `Sum` for a tally, `Last` for a gauge; unused by `Event` |

---

## Known gaps / caveats

- **File naming.** This document is `01-api.md`, and the rest of the set — 00's index and reading guide,
  and the cross-references in [02-play.md](02-play.md) / [03-authoring.md](03-authoring.md) /
  [04-testing.md](04-testing.md) — points here under that name. (The set was first drafted expecting a
  `01-types.md`; those references were repointed to `01-api.md` when this doc landed.)
- **Scope boundary.** This doc catalogues **types, signatures and contracts**. It deliberately does **not**
  cover: the play-loop walkthrough and the action/decision model in motion ([02-play.md](02-play.md)); the
  `GameDefinition` record graph, the op/selector/expr/condition vocabulary, and op **semantics**
  ([03-authoring.md](03-authoring.md)); and how to drive fuzz / scenarios / balance and read their numbers
  ([04-testing.md](04-testing.md)). Where those types appear here (e.g. `Metric`, `OpInfo`) it is their
  **shape** only.
- **Internal types are out of scope by design.** `CompiledGame`, `Machine`, `Evaluator`, `Legal`,
  `Choices`, `CostSolver`, `RunTrace`, `ViewBuilder`, `ICollector` and the collectors are `internal`
  (exposed to the test projects via `InternalsVisibleTo`), not client surface; node indices on public types
  are opaque handles into that internal table.
- **The CLI is not a library type.** `TabletopEngine.Cli` (`validate | simulate | balance | replay | play`)
  is an executable; it is documented in [04-testing.md](04-testing.md), not catalogued here.
- **Unimplemented validator checks** (Scope, Deck-math / `checks.expect` evaluation, Likely-typo `Warning`s,
  `invoke` ability-name resolution) are listed under [§6](#6-validation--definition-facade-types); a report
  passing `Validate` does not prove those properties, and **no `Warning`-severity diagnostic is emitted
  today**.
- **Verified against this checkout** (branch `docs/engine-reference`), which includes the Everdell, Crazy
  Eights, spatial and balance work plus the gated post-freeze Core vocabulary changes
  ([vocabulary-changes.md](../vocabulary-changes.md)) — none of which changed the public surface documented
  here.

## Source files

Verified against (every signature, field, enum member and diagnostic-code string was read from these):

- `src/TabletopEngine.Core/Engine/GameEngine.cs`, `Engine/EngineTypes.cs`, `Engine/ViewBuilder.cs` (methods,
  contracts, view redaction)
- `src/TabletopEngine.Core/GameState.cs`, `Actions.cs`, `Frame.cs`, `GameResult.cs`, `GameRecord.cs`,
  `Views.cs`, `Value.cs`, `Ids.cs`, `Rng.cs` (the state / result / view / id / value graph)
- `src/TabletopEngine.Core/GameJson.cs`, `Json/SortedDictionaryConverters.cs`, `Json/ValueConverter.cs`
  (serialization, ordinal ordering, canonical bytes)
- `src/TabletopEngine.Definitions/Diagnostics.cs`, `DefinitionJson.cs`, `DefinitionValidator.cs`,
  `OpCatalog.cs`, `GameDefinition.cs` (validation types, the facade, the catalogue types, `LimitsDef`, the
  `Metric` declaration + enums)
- `src/TabletopEngine.Definitions/Json/` (the `structure.*` and archetype diagnostic codes, by grep)
- `src/TabletopEngine.Testing/Agents.cs`, `Simulator.cs`, `Replayer.cs`, `InvariantChecker.cs`,
  `ScenarioRunner.cs`, `BalanceLab.cs`, `BalanceReport.cs`, `Collectors.cs` (the testing surface;
  `ICollector` confirmed internal)
- `docs/build-log.md` (the per-slice public-surface index and deviations), `docs/engine-reference/00-overview.md`
  (house conventions and the surface map)
