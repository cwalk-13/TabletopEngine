# Build log

A running, per-agent log of what has been implemented in TabletopEngine. Each
agent that completes a unit of work appends a section here — newest at the
bottom. Do not rewrite or delete earlier sections.

Keep entries terse and scannable: a map for the next agent, not prose. A good
section states the slice(s) covered and branch, whether build + tests are green,
the public surface added (namespaces/types/methods later agents build on, one
line each with signatures), key decisions or deviations from the docs (with the
doc section each touches), known gaps left for later, and the exact command(s)
to build and run the tests.

The authoritative spec is in `docs/` — see `docs/README.md` for the reading
order and `docs/engine-design/07-build-order.md` for the slice list.

---

<!-- Append new sections below this line. -->

## Slices 0–2 (Agent A) — 2026-11-16, branch `engine/slices-0-2`

**Status:** build + tests green (yes). Solution + Release config both verified; 118 tests
pass (Core.Tests 9, Definitions.Tests 108, EverdellDuo.Tests 1 placeholder).

### Build / test commands

```
dotnet build
dotnet test
```

Run from repo root. `TabletopEngine.slnx` (new .NET 10 solution format, not classic `.sln`).

### Public surface added

`TabletopEngine.Core`:
- `PlayerId(string Value)`, `EntityId(int Value)`, `ZoneId(string Value)` — ordinal/numeric `IComparable`.
- `Pcg32.Seed(ulong initState, ulong initSeq) -> RngState`; `Pcg32.Next(RngState) -> (RngState, uint)`.
- `RngState(ulong State, ulong Stream)`.
- `Value(ValueKind, int, string?, ImmutableArray<EntityId>, ImmutableSortedDictionary<string,int>?)`.
- Full state graph: `GameSetup`, `GameState`, `PlayerState`, `Entity`, `FlowState`/`FlowStage`, `Frame`/`RootKind`, `PendingTrigger`, `GameEvent`, `Decision`/`DecisionKind`.
- `GameAction`, `LoggedAction`, `ApplyStatus`, `ApplyResult`, `Rejection`/`RejectionCode`, `Fault`/`FaultCode`, `Legality`, `GameResult`/`ScoreSheet`, `GameRecord`/`ReplayResult`, `PlayerView`/`ZoneView`, `StateInspection`/`LiveTrigger`/`LiveModifier`/`FrameInfo`.
- `GameJson.WriteState(GameState) -> string`; `ReadState(string) -> GameState`; `CanonicalBytes(GameState) -> byte[]`; `Hash(GameState) -> string`. (State half only — see gaps.)

`TabletopEngine.Definitions`:
- `GameDefinition` and every definition-section record (`GameInfo`, `LimitsDef`, `CounterDef`, `ZoneDef`, `EntityDef`, `EventDef`, `ProcedureDef`/`ParamDef`, `ActionDef`, `FlowDef`/`PhaseDef`/`TurnsDef`, `SetupDef`/`ComponentDef`, `ScoringDef`/`ScoreLine`, `ChecksDef`/`Expectation`/`NamedCondition`, `PropValue`).
- `Effect` + all 25 op records (`Seq`, `If`, `May`, `ForEach`, `Repeat`, `Call`, `Invoke`, `Let`, `Settle`, `ChooseEntity`, `ChooseCounter`, `ChooseNumber`, `ChooseBranch`/`Branch`, `Gain`, `Lose`, `Set`, `Transfer`, `Move`, `Attach`, `Shuffle`, `Refill`, `Reveal`, `Roll`, `Pay`, `Emit`) + `Iterable`, `CounterSet`, `Discount`, `Arg`.
- `Ability` (`NamedAbility`/`TriggerAbility`/`CostModifierAbility`/`ActionAbility`), `Cost`/`GiveUp`/`Price`/`Charge`, `CostChange` (`ReduceCost`/`SubstituteCost`/`ReplaceCost`).
- `EventFilter`/`FieldMatch`/`IntMatch`, `EntityRef`/`Target`/`PlayerRef`/`HolderRef`/`ZoneRef`/`CounterRef`, `Selector`/`PropMatch`/`SlotSet`, `Expr` (11 variants), `Condition` (8 variants).
- `OpCatalog.All`, `OpCatalog.Get(string)`, `OpCatalog.TryGet(string)` — `OpInfo`/`OpField`/`OpGroup`/`RefKind`.
- `Severity`, `Diagnostic`, `ValidationReport` (placed here, not Core — see decisions).
- `DefinitionJson` (public facade): `ReadDefinitionFolder(path, out ValidationReport)`, `ReadDefinition(IReadOnlyDictionary<string,string>, out ValidationReport)`, `WriteDefinition(GameDefinition) -> string`, `WriteDefinitionFiles(GameDefinition) -> IReadOnlyDictionary<string,string>`, `HashDefinition(GameDefinition) -> string`, `ExportSchema() -> JsonNode`, `Validate(GameDefinition) -> ValidationReport`, `ValidateFiles(...) -> ValidationReport`.
- `[InternalsVisibleTo("TabletopEngine.Definitions.Tests")]` on the Definitions assembly — the JSON converters (`*Json` classes under `TabletopEngine.Definitions.Json`) are `internal`; tests reach them directly.

### Key decisions / deviations

- **Ids live in Core, not Definitions.** `PlayerId`/`EntityId`/`ZoneId` are only ever used by runtime types in 02-types.md (`GameDefinition` uses plain strings for seat/zone/entity ids); placed in `TabletopEngine.Core`.
- **`Diagnostic`/`Severity`/`ValidationReport` live in `TabletopEngine.Definitions`, not Core**, despite sitting under 02-types.md's "Runtime types" heading. 01-design.md, Static validation: "the check lives in TabletopEngine.Definitions... an editor can therefore validate without loading the runtime," and Definitions has zero project references (01-design.md, Project layout table). Keeping these in Core would make that claim false.
- **No `GameEngine` class yet, anywhere.** Its only slice-0–2-relevant member is `Validate`, which is exposed directly as `DefinitionJson.Validate`/`DefinitionValidator.Validate` instead. `GameEngine` (Core) arrives in slice 3 with `Load`/`NewGame`/etc., once `CompiledGame` exists; it should forward `Validate` to this same `DefinitionValidator`.
- **Hand-written recursive-descent JSON parser for Definitions (`System.Text.Json.Nodes.JsonNode`-based), not `System.Text.Json` reflection binding + the type-info-modifier/`AllowOutOfOrderMetadataProperties` polymorphism 01-design.md sketches for `Effect`.** Three concrete blockers: (1) "a missing JSON array or map reads as empty" (02-types.md, Conventions) can't be expressed as a record positional-parameter default — `ImmutableArray<T>.Empty` isn't a compile-time constant, and `default(ImmutableArray<T>)` is a distinct, unsafe-to-use state, not an empty array; (2) Validate's own check table lists "Structure" (unknown op, mistyped/missing field, unknown property) as one of its accumulating checks, which needs a parser that reports a diagnostic and substitutes a placeholder rather than throwing; (3) precise per-element diagnostic paths (`entities/spelunker/abilities/0/effect/steps/1`) are easiest to produce while walking the tree directly. `OpCatalog` is still the single source of truth for op names/shapes — both the parser's dispatch and the schema exporter read from it, so adding an op means one record, one `OpCatalog` entry, one case in `EffectJson.ReadEffect`/`WriteEffect`, matching the spirit of 01-design.md's "one record, one catalogue line, one handler" even though the wiring mechanism differs.
- **Generic `ImmutableSortedDictionary<TKey,TValue>` JSON converter family in Core** (`Json/SortedDictionaryConverters.cs`), one concrete factory per key type in use (`string`, `int`, `PlayerId`, `EntityId`, `ZoneId`). Needed because System.Text.Json's built-in immutable-dictionary support has no hook for a custom key comparer, and `Comparer<string>.Default` is culture-sensitive, not ordinal (01-design.md, Determinism rules #1 and #4) — every string-keyed sorted dictionary in this codebase must be built with `StringComparer.Ordinal` explicitly, including during deserialization.
- **`Arg` and `FieldMatch`'s bare-string case is resolved into `Text`, not into the semantically "correct" field (`Player`/`Zone`/`Counter`/`Entities`).** Per 02-types.md, which field is meant is fixed by the *target* parameter's/event field's declared `FieldType` — context this parser doesn't have at the point it reads the value. Round-trip fidelity is unaffected (read and write are exact inverses of each other); only semantic resolution against a declared `FieldType` is deferred. Neither the Nim fixture nor any doc example exercises this path. Flagged as a gap below.
- **`Expectation.Equals` → `Expectation.Expected`.** A positional record parameter literally named `Equals` collides with `object.Equals` (CS8866). JSON key is still `"equals"`.
- **Banned-API analyzer:** `Microsoft.CodeAnalysis.BannedApiAnalyzers` + `BannedSymbols.txt` (repo root), applied to `Definitions`/`Core`/`Testing` only, not `Cli`. Exactly the 5 APIs 07-build-order.md slice 0 names (`Random`, `Guid.NewGuid`, `DateTime.Now`, `Dictionary<,>`, `HashSet<>`) — `ImmutableDictionary`/`ImmutableHashSet` are *not* banned by the analyzer even though 01-design.md's determinism rule 1 narrative also disfavors them; avoided by convention in all slice 0–2 code (verified by grep), not enforced by the build.

### Known gaps / for later slices

- `GameEngine` (Core) does not exist at all. Slice 3 creates it with `Load`/`NewGame`/`LegalActions`/`CheckLegal`/`Apply`/etc.; wire `Validate` to `TabletopEngine.Definitions.DefinitionValidator.Validate`.
- `GameJson` (Core) has only the state methods (`WriteState`/`ReadState`/`CanonicalBytes`/`Hash`). `WriteRecord`/`ReadRecord` (`GameRecord`) are not implemented — nothing in slices 0–2 produces a `GameRecord` to serialize yet.
- `DefinitionValidator` covers Identity (duplicate ids in `counters`/`zones`/`actions`), References (undeclared procedure/event/trigger-event/archetype, `counterGroups` → counter), Numbers (`min`/`max`/`start` bounds), Flow (missing start phase, dangling `next`), and Procedures (recursion). **Not implemented:** Scope ("a counter used on a holder its scope does not allow", slot-index/table-row bounds), Deck math (`checks.expect` assertions against component counts — the `ChecksDef`/`Expectation` *type* exists and parses/round-trips, but nothing evaluates it yet), Likely-typos (Warning-severity checks). `invoke`'s `ability` name is not reference-checked (the target entity generally isn't statically known).
- The anti-drift source scan ("no file under `src/` may contain an identifier from any game's definition") from 07-build-order.md's Anti-drift criterion table is **not** implemented — it's listed under that table, not under slice 0's `Proved by` cell, and there's no game-specific content yet for it to catch. Worth adding once `games/everdell-duo/` exists (slice 10) or sooner if cheap.
- `ExportSchema()` produces a real, valid JSON Schema (section types/descriptions, and the full op-name enum from `OpCatalog` on a generic effect `$defs` entry) but does not model each op's exact field shape or the selector/expr/condition unions. Nothing in slice 2's proof requires more than this.
- `games/nim/` (5 files) is the only fixture game; `games/pig/` and `games/high-card/` arrive in slices 4–5 per 07-build-order.md.

### Do not start slice 3

Per instructions, slice 3 (`CompiledGame`, node numbering, the machine, `Advance`/`EndGame`/`NewGame`/`CheckLegal`/`LegalActions`, the log, `Replay`) was not started.

## Slice 3 (Agent B) — 2026-11-16, branch `engine/slices-3-5`

**Status:** build + tests green (Debug and Release). 125 tests pass (Core 16, Definitions 108,
EverdellDuo 1 placeholder) — the 7 new Core tests are the slice-3 proof. Branched off
`engine/slices-0-2`.

### Build / test commands

```
dotnet build        # warnings-as-errors; a clean build == no warnings
dotnet test
```

Run from repo root (`TabletopEngine.slnx`).

### Public surface added

`TabletopEngine.Core` (the engine now runs):
- `GameEngine` (sealed class): `static Validate(GameDefinition) -> ValidationReport`;
  `static Load(GameDefinition, EngineOptions?) -> LoadResult`; `Definition`, `DefinitionHash`,
  `Limits` props; `NewGame(GameSetup) -> GameState` (throws `EngineFaultException` on a setup
  fault); `LegalActions(GameState) -> ImmutableArray<GameAction>`;
  `CheckLegal(GameState, GameAction) -> Legality`; `Apply(GameState, GameAction) -> ApplyResult`;
  `Replay(GameRecord) -> ReplayResult`. `View`/`ViewEvents`/`Inspect`/`Describe` are **not** added
  yet (slice 8).
- `EngineOptions(LimitsDef? Limits = null)`, `LoadResult(GameEngine? Engine, ValidationReport Report)`,
  `EngineFaultException : Exception` (carries a `Fault`).
- `GameJson.WriteRecord(GameRecord) -> string`, `GameJson.ReadRecord(string) -> GameRecord` (the two
  record methods the slices-0–2 log listed as missing).
- Internal (behind `[InternalsVisibleTo("TabletopEngine.Core.Tests")]`): `CompiledGame`, `Node`,
  `GameLoader.Compile`; `Machine` + the four `Step` records `Done`/`Push`/`Ask`/`Fail`; `Evaluator`,
  `EvalEnv`, `Holder`/`GameHolder`/`PlayerHolder`/`EntityHolder`; `Legal` (static — named `Legal`
  because `Legality` is the public result record). `EntityIdFormat.TryParse` added.
- Engine code lives under `src/TabletopEngine.Core/Engine/`.

### Under-specified in the pseudocode, and how it was resolved

- **`Done` carries the self-frame** (06-core-loop.md, "The machine"). The four Step types are exactly
  `Done`/`Push`/`Ask`/`Fail`, but the written `Done` has no payload and relies on the top frame
  already being final. `Push`/`Ask` already carry `Self`; I gave `Done(Frame Self)` too, so a handler
  that binds a name returns its final frame and `Run` sets it as top before `PopAndHandBack`. Same
  semantics, no in-place frame mutation.
- **The choice pick loop runs inside one `StepTop`** (03-op-reference.md, "Choice ops"). A run of
  forced auto-picks ("append; emit choiceForced; run the loop again") resolves within a single step
  and costs one `Steps` tick; only an actual `Ask` yields.
- **Unwind past a root that is itself a `may`/`repeat`/`invoke`** (06-core-loop.md, "Unwind"). The
  pseudocode tests the new top's op without re-checking `Root`, which would drop a root-that-is-a-`may`
  without recording `MainActionDone`. When Unwind pops such a boundary I still set `MainActionDone` if
  it was a `MainAction` root, honoring "MainActionDone is set when a main action's root pops, whether
  it finished or failed." (No slice-3 fixture fails, so this is exercised in slice 5.)
- **RNG stream = 54** (06-core-loop.md, "RNG"). `NewGame` calls `Pcg32.Seed(setup.Seed, 54)`; the
  slice-1 `Seed(initState, initSequence)` already takes the sequence second, matching
  `Stream = (54 << 1) | 1`.
- **`Replay` contents** (02-types.md `ReplayResult`; 07-build-order.md slice 3). `Hashes[i]` is the
  state hash after applying action `i`; `DivergedAt` is the first action index that failed to apply or
  whose checkpoint (keyed by the resulting `Seq`) mismatched, else null.
- **Absent counter reads** (06-core-loop.md `NewGame`). `NewGame` initializes every game- and
  player-scope counter to `start`, so they are always present; a read of an absent counter returns the
  counter's `min`.

### Known gaps / for later slices

- **Trigger matching in `Emit` is a no-op (slice 7)** and **`SeenBy` returns every seat (slice 8)**.
  Both are correct for slice-3 fixtures (no entities, no triggers), and events are not part of
  canonical state, so neither affects replay bytes.
- **`Node.FoldsIntoChoice` is `false` for every node**; folding and `may` / `repeat`-with-`max` land
  in slice 5. The other choice ops' `Options` and the full pick loop are slice 5 too.
- **Entity/selector-shaped expressions and conditions throw `NotSupportedException` naming their
  slice**: `count` over a selector, `sum`, `groups`, `prop`, `value`, `exists` over a selector,
  `holds`, `canPay`, and `hostOf`/selector/`zoneOwnerOf` references. Counter, arithmetic, boolean,
  compare and `samePlayer` are implemented. No Nim path reaches the deferred forms.
- **Entity-granted actions, per-param candidate binding, and the interchangeable-binding collapse are
  not implemented (slice 4)**; slice-3 actions are parameterless (`Bindings` throws on a parameterized
  action, `AvailableActions` returns only `def.Actions`). **Component instantiation in `NewGame`** is
  likewise slice 4 — only counters, zones (empty) and flow are initialized.
- Ops implemented: `seq`, `if`, `let`, `chooseNumber`, `gain`, `lose`, `set`, `transfer`. Every other
  op throws `NotSupportedException` with its target slice. `let` binds number/player/counter/text;
  entity-list and zone bindings are slice 4.
- `MaxActionsPerGame` is not enforced in `Apply`/`Run` (the pseudocode counts only steps, stack depth
  and triggers per action); it belongs to the simulator (slice 9) if anywhere.

## Slice 4 (Agent B) — 2026-11-17, branch `engine/slices-3-5`

**Status:** build + tests green (Debug and Release). 144 tests pass (Core 35, Definitions 108,
EverdellDuo 1) — the 19 new Core tests are the slice-4 proof. No public engine surface changed; the
work is new op handlers, evaluator and two fixtures.

### Build / test commands

```
dotnet build
dotnet test
```

Run from repo root.

### Public surface added

- `Pcg32.NextBelow(RngState, uint) -> (RngState, uint)` (Core): the unbiased bounded draw behind
  `roll` and the Fisher-Yates `shuffle`. No other public type changed — `GameEngine`/`GameJson` are as
  in slice 3. `GameEngine.NewGame` now instantiates setup components, and `Apply` runs the new ops.
- Two fixture games: `games/pig/` (dice) and `games/high-card/` (a hidden deck and two hidden hands).
- Internal: `CompiledGame` gained `Entities` (the loader-merged entities), `AbilityNode`,
  `ProcedureNode`, `SubtreeSize` and `ZonesById`. `Evaluator` gained selector/target/zone resolution
  and the entity expressions. `Machine` gained handlers for `move`, `attach`, `shuffle`, `refill`,
  `reveal`, `roll`, `emit`, `forEach` (fixed), `repeat` (times), `call`, `invoke`, plus component
  instantiation, zone mechanics and the event builders.

### Under-specified in the pseudocode, and how it was resolved

- **Archetypes are merged by the definition loader, not the engine.** `ArchetypeMerge.Apply`
  (DefinitionReader) already merges archetypes into `GameDefinition.Entities` at parse time, keeping
  `Extends` only as provenance. `GameLoader` uses `def.Entities` as-is; re-merging would duplicate
  inherited abilities. (02-types.md, "Archetype merge".)
- **forEach-fixed / repeat-times frame encoding.** At `Pc` 0 the iterable (or count) is evaluated into
  `Picks` and element 0 / iteration 1 is pushed with `Pc` set to 1; at `Pc` k, element/iteration k runs,
  or the op is `Done` once k reaches the count. forEach fixes its element keys in `Picks` at the first
  step and does not re-evaluate `over`. (06-core-loop.md, "Frame protocol".)
- **call / invoke fresh scope.** Both push a plain (non-root) frame whose node id comes from
  `ProcedureNode` / `AbilityNode` (not `node.Children`); its Vars are only the evaluated args (call) or
  empty (invoke), with `$this` inherited and `$you` from `as`. `PopAndHandBack` already hands nothing
  back across a Call/Invoke parent (slice 3), so the callee's scope does not leak. (03-op-reference.md.)
- **invoke re-entrancy / selector `has`.** "not already on the stack for that entity" is
  `IsAbilityResolving`: the ability's root node and its `SubtreeSize` give a node-id range, and the
  entity is resolving if any stack frame has `This == entity` and a node in that range. The invoke
  frame still stores the resolved target in `Picks[0]` per the protocol. The full A→B→A block is
  slice 7's proof. (02-types.md Selectors; 03-op-reference.md invoke.)
- **A bare `$var` holder** (e.g. `gain ... to "$p"` for a forEach seat) is routed by the bound value's
  kind — a Player value to a seat holder, an Entities value to an entity holder — not always read as an
  entity. (02-types.md, HolderRef.)
- **Component ids / owners.** `NewGame` creates components in order (ids 1..N); a component in a
  per-player zone (PerSeat, or an explicit `base:seat` zone) is owned by that seat, one in a shared zone
  has no owner; a Slots zone takes the lowest empty slot. (06-core-loop.md, NewGame.)
- **Fizzle vs skip (slice-4 ops).** move/attach into a Slots-full zone, or onto an entity already in the
  destination, skip that entity silently; an empty `what` or unknown zone fizzles (a `fizzled` event);
  `shuffle` of fewer than two entities leaves the zone alone and does not advance the RNG; `roll` with
  `sides < 1` and `invoke` of a missing/absent/already-resolving ability fizzle. (03-op-reference.md,
  "Fizzle versus fail".)

### Fixtures

- **Pig** (`games/pig/`): a commit-to-N-rolls press-your-luck variant. `take` picks `rolls` (1–6) with
  `chooseNumber`, then `repeat times` rolls a d6 each iteration; a 1 busts the turn's `pot` (a `busted`
  flag stops further adds), otherwise the roll is added; the pot banks into `score`. Flow ends when a
  seat reaches 30. Exercises `roll`, `repeat`-times, `chooseNumber`, `if`, `set`/`gain`. Invariants:
  `pot`/`score` non-negative.
- **High Card** (`games/high-card/`): 12 ranked cards (`card1..card6`, two copies) are created in a
  hidden `deck`, shuffled, and dealt six to each hidden `hand` with `repeat`+`forEach`+`move`. Each
  turn `reveal` plays 1–2 of the player's top cards to a public `played` pile and reveals them; the
  phase ends when both hands empty. Score is the summed rank of a seat's played pile. Exercises
  components, `shuffle`, `move`, `reveal`, `forEach`-fixed, selectors (`zone`/`top`/`anyOf`) and the
  entity expressions (`count`, `sum`, `prop`, `exists`). Invariant: the 12 cards are conserved across
  all zones.

### Known gaps / for later slices

- **`SeenBy` is still "every seat"** and trigger matching in `Emit` is still a no-op. High Card has
  hidden zones, but slice 4 does not test visibility; per-entity `SeenBy` (`SeatsThatSee`) and
  `ViewEvents` are slice 8, trigger matching slice 7. Events are not canonical state, so neither
  affects replay bytes (both fixtures' records replay to identical bytes).
- **`Node.FoldsIntoChoice` is still false for every node.** may-folding, `repeat`-with-`max`,
  `forEach`-chooser, `chooseEntity`/`chooseCounter`/`chooseBranch`, the pick loop and the unwind table
  are slice 5. `forEach` chooser order and `repeat` with `max` throw `NotSupportedException`.
- **Entity-granted actions (`ActionAbility`) and per-param candidate binding** are still not
  implemented: `AvailableActions` returns only `def.Actions`, and `Bindings` throws on a parameterized
  action. Slice-4 actions are parameterless and reach entities through selectors. (The interchangeable-
  binding collapse comes with per-param binding.)
- **`pay` / `canPay`** remain slice 6; the `$card` entity variable stays unresolved until then.
- **`gain`/`lose` from a counter `bag`** throw until `chooseCounter` (slice 5) can produce a bag.

## Slice 5 (Agent B) — 2026-11-17, branch `engine/slices-3-5`

**Status:** build + tests green (Debug and Release). 163 tests pass (Core 55, Definitions 108,
EverdellDuo 1) — the 20 new Core tests are the slice-5 proof. **Slices 3, 4 and 5 are complete on
`engine/slices-3-5`** (branched off `engine/slices-0-2`); the engine now runs the full choice
vocabulary.

### Build / test commands

```
dotnet build
dotnet test
```

Run from repo root.

### Public surface added

No new public types — the choice ops were already in the vocabulary, and `GameEngine`/`GameJson` are
unchanged. The work is internal:
- `Choices` (static, internal): the pure half of the pick loop (`ChoicePlan`, `Plan`, `Offered`,
  `ForEachOffer`, `IterableKeys`, the reserved keys `done`/`skip`/`yes`/`no`), shared by the handlers
  and `Legal.Options`.
- `Machine` gained the shared pick-loop handler (chooseEntity / chooseCounter / chooseNumber),
  `chooseBranch`, both forms of `may`, `repeat` with `max`, chooser-order `forEach`, and `gain`/`lose`
  from a counter bag. `CompiledGame.Node.FoldsIntoChoice` is now computed.
- A choices-heavy fixture, `games/collect/` (chooseEntity + a folded `may` + `chooseBranch`).

### Under-specified in the pseudocode, and how it was resolved

- **The pick loop runs inside one `StepTop`.** chooseEntity/chooseCounter/chooseNumber and the picking
  phase of `chooseBranch` share it: `Choices.Plan` recomputes picked/options/bounds from the frame each
  step; the handler auto-resolves forced picks in a loop, binds when the count is met or options run
  out, fails when the count is unreachable or a folded `may` is skipped, and asks otherwise. `done`,
  `skip`, `yes`, `no` are reserved answer keys. (03-op-reference.md, "Choice ops".)
- **`may` frame encoding.** `Pc` 0 = start, 1 = effect running, 2 = awaiting yes/no. A folded `may`
  (FoldsIntoChoice) pushes its effect skippable and never asks; a `skip` at the first choice Fails and
  unwinds to the may boundary. Nested folded mays each catch their own skip, but the outcome — nothing
  happens — is identical. (06-core-loop.md, "Pause and resume".)
- **`repeat` with `max`.** Folded: each iteration pushes a skippable child, and a skip ends the loop via
  the repeat boundary. Non-folded: a yes/no per iteration, with the cap in `Picks[0]` and the pending
  answer in `Picks[1]` (cleared when consumed), `Pc` counting iterations started. (03-op-reference.md,
  `repeat`; "Each iteration is optional, exactly as if wrapped in `may`".)
- **chooser-order `forEach`.** `Pc` = 2*completed + phase (phase 1 = a body just returned); `Picks`
  holds the processed element keys; `over` is re-evaluated each pick. The default `min`/`max` is "all of
  them", so no `done` is offered and the loop runs until no element remains; an explicit `min` enables
  `done` and an explicit `max` caps it. (03-op-reference.md, forEach; 06-core-loop.md, "Frame protocol".)
- **`chooseBranch`.** The pick loop selects branch ids (`Pc` 0); then the chosen branches' effects run
  in pick order (`Pc` = 1 + index), each mapped from its id to its child node. (03-op-reference.md.)
- **`FoldsIntoChoice`** is computed at load for `may` and `repeat`-with-`max` by walking the first op
  through a `seq`'s step 0, a `call` into its procedure, and a nested `may`/`repeat`-with-`max`, folding
  when it reaches a choice op or `pay`. (06-core-loop.md, "Folding".)
- **Free-action interrupt.** Already structured in slice 3 (push a FreeAction root above the paused
  frame; when it pops, the paused choice is re-stepped and asks again). Verified end to end: a free
  action is offered at a choice during the active player's turn, runs, and the choice re-asks with fresh
  options. `InterruptAllowed` already excludes a planning `pay` frame (none exist until slice 6).
- **bag `gain`/`lose`.** A bag (what `chooseCounter` binds) applies each counter in turn; `lose` without
  `upTo` fails the whole op if any counter would fall below its min, changing nothing.

### Known gaps / for later slices

- **`pay` / `canPay`** are slice 6; the `$card` variable stays unresolved, and `InterruptAllowed`'s
  pay-frame guard is dormant (no pay frames exist yet).
- **Trigger matching in `Emit` (slice 7)** and **per-entity `SeenBy` / Views (slice 8)** remain
  stubbed, as before; neither affects canonical bytes, and the save-at-every-decision test confirms
  paused states round-trip exactly.
- **Entity-granted actions and per-param action binding** are still deferred (`AvailableActions`
  returns only `def.Actions`; `Bindings` throws on a parameterized action).
- `chooseCounter`'s `distinct` and `heldBy` multiplicity are implemented but only the unlimited path is
  fuzzed; the scenario and reload tests cover the common cases.

## Slice 6 (Agent C) — 2026-11-17, branch `engine/slices-6-9`

**Status:** build + tests green (Debug and Release). 181 tests pass (Core 72, Definitions 108,
EverdellDuo 1) — the 17 new Core tests are the slice-6 proof. Branched off `engine/slices-3-5`.
Nothing in the public surface changed: `pay`/`canPay` and the cost model were already in the
vocabulary (slice 2), so the work is a new internal solver, the `pay` handler and the `canPay`
evaluation.

### Build / test commands

```
dotnet build        # warnings-as-errors
dotnet test
```

Run from repo root (`TabletopEngine.slnx`).

### Public surface added

None. `GameEngine`/`GameJson` are unchanged. Internal only:
- `CostSolver` (new, `Engine/Costs.cs`): the pure, read-only payment solver, shared by the handler,
  `Legal.Options` and `canPay`. Gathers modifiers in consideration order, tests the five feasibility
  rules, enumerates reachable → minimal counter vectors, assigns give-ups, and yields each planning
  stage's option list. Plus the records `PayContext`, `ModifierInstance`, `GiveUpSlot`.
- `Machine.HandlePay` + helpers: the three planning stages, the atomic commit (`CommitPay`,
  `SpendCounter`, `CommitGiveUp`, `AttachOneEntity`) and the onUse stage (`RunPayOnUse`).
- `Evaluator`: `canPay` now evaluates (runs the solver in yes/no mode); the `$card` stub is gone —
  it resolves as the ordinary variable `card`.
- `CompiledGame.ModifierOnUseNode` (`"<defId>/<modifierId>" -> onUse node id`), populated by the
  loader.
- `Legal.Options` gained a `Pay` case (`PayOptions`): the offered keys for the current `pay` stage.

### Under-specified in the pseudocode, and how it was resolved

- **`$card` travels in `Frame.Vars` as `card`, not a new `EvalEnv`/`Frame` field.** Adding a field to
  `Frame` would change canonical bytes and break slice-1 round-trip; instead the modifier/onUse scope
  carries `card` in its Vars and `ResolveEntity` falls through `$card` to the generic `$var` path.
  (02-types.md, `$card`; serialization is unchanged — a paused payment round-trips byte for byte, with
  a test.)
- **A modifier's `onUse` is a fresh scope that hands nothing back.** `Pay` was added to the
  `Call`/`Invoke` set in `PopAndHandBack`, so an onUse frame's bindings do not leak into the pay frame
  or the enclosing sequence (`$this` = carrier, `$you` = payer, `$card` = paid-for). A locked test
  proves no leak. (03-op-reference.md, "Commit"; 06-core-loop.md, fresh-scope ops. Unwind already
  treats `Pay` as pass-through, matching the unwind table.)
- **`Pc` 0/1/2 are the authoritative planning stages; picks carry stage prefixes.** Picks are stored
  flat with `m:`/`v:`/`g:` prefixes (a stage-0 `done` marker ends the modifier stage); the stage is
  `Pc`, so `InterruptAllowed`'s `Pc < 3` test stays exact — free actions are not offered while
  planning, and triggers cannot run (stack non-empty). (06-core-loop.md, frame protocol; 03, "Planning".)
- **Forced picks fall through within one step.** The handler auto-takes a forced modifier / the lone
  affordable vector / a forced give-up and advances stages in one `StepTop`, so a fully-forced payment
  commits with no `Ask` (mirroring the choice pick loop). A forced pick emits `choiceForced`. (03,
  "Choice ops" / "Planning".)
- **Substitute swap semantics (literal reading).** A swap removes one unit of any counter present and
  adds one unit of *another* counter in that substitute's `group`; `A` removals then `S` swaps, keeping
  Pareto-minimal vectors. (03, "Reachable vectors".)
- **`giveUp.count` n expands to n one-entity slots**, so `AssignGiveUps`/the give-up stage are one
  distinct entity per slot and "the entity being paid for is never eligible." (03, "What a plan is",
  rule 5.)
- **"An active zone the payer controls"** = shared active zones + the payer's own per-player active
  zones, walked in zone-definition order, then zone (contents) order, then ability order; category-2
  modifiers (on the paid-for card's own def, carrier = the card) follow, deduped by `<id>@<entity>`.
  (03, "Which modifiers are considered"; mirrors 06 `Candidates`/`AvailableActions`.)
- **`Available` filters by `appliesTo`/`require`/price (counter charges individually meetable);**
  give-up feasibility is left to `Feasible`. Affordability uses *spendable* = value − counter `min`
  (not a hard 0 floor), for the payer's vector plus payer-named price charges, and separately for every
  non-payer charge by holder. (03, "Solver"; "What a plan is", rules 3–4.)
- **`for` that resolves to no entity, or no cost source → Fail** (no feasible plan); a resolved entity
  with a null `Cost` is treated as an empty (free) cost. At `Pc` ≥ 3 modifiers are re-resolved by key
  (structural fallback) so onUse still runs even if a modifier's `require`/price no longer holds after
  the commit. (03, pay; fizzle-vs-fail table.)

### Known gaps / for later slices

- **Trigger matching in `Emit` is still a no-op (slice 7).** `pay`'s commit emits `counterChanged` /
  `entityMoved` / `entityAttached` / `choiceForced`; these will queue triggers once slice 7 lands
  (they wait, since the stack is non-empty during a payment). `settle`, the queue, candidate order,
  re-entrancy and the fault limits are slice 7.
- **Per-entity `SeenBy` / Views remain stubbed (slice 8).** A give-up or pay decision that names a
  hidden entity is not redacted yet.
- **Entity-granted actions and per-param action binding** are still deferred (unchanged from slice 5):
  `AvailableActions` returns only `def.Actions`; `Bindings` throws on a parameterized action. (Cost
  modifiers' granted-action siblings, `ActionAbility`, are untouched here.)
- **`CostSolver` is brute force, as specified**, with no per-call memo yet (03 "Solver" permits one).
  Fast for the small sets in the fixtures/property test; revisit if Everdell fuzz (slice 11) is slow.

## Slice 7 (Agent C) — 2026-11-17, branch `engine/slices-6-9`

**Status:** build + tests green (Debug and Release). 186 tests pass (Core 77, Definitions 108,
EverdellDuo 1) — the 5 new Core tests (`TriggerScenarioTests`) are the slice-7 proof. Continues on
`engine/slices-6-9`.

### Build / test commands

```
dotnet build        # warnings-as-errors
dotnet test
```

Run from repo root (`TabletopEngine.slnx`).

### Public surface added

None. Internal only:
- `CompiledGame.RuleTriggers` (`event -> game rules`, definition order) and `CompiledGame.EntityTriggers`
  (`event -> defId -> triggers`, ability order), plus the `TriggerRef(DefId, AbilityIndex, Node)`
  record; both maps are built in the load walk.
- `Machine`: `Emit` now calls `MatchTriggers`; `CandidateEntities`/`SeatsFromActive` give the candidate
  order; `HandleSettle` drives `settle`; a `_fault` field lets a handler (settle) fault the action.
- `Evaluator.MatchesEventFilter` (+ `MatchesField`): a trigger `where` filter against an event.

The queue/limit loop and the Step/Depth/Trigger faults were already in `Run` (slice 3), and invoke
re-entrancy (`IsAbilityResolving`) in slice 4; slice 7 wires the matching that feeds them and proves
them.

### Under-specified in the pseudocode, and how it was resolved

- **The trigger index is two maps, not the spec's single `TriggersByEvent`.** `RuleTriggers` (event →
  rules, definition order) and `EntityTriggers` (event → defId → refs, ability order) give O(1) lookup
  per candidate entity during the scan, matching "TriggersByEvent says which definitions are worth
  looking at, so most entities are skipped." (06-core-loop.md, "Candidates".)
- **Matching dispatches on the `FieldMatch`'s set slot** (Player / Entity / Zone / Number / Text),
  which is equivalent to "by the field's declared type" since `FieldMatch` is already typed. An entity
  field matches when the event's entity is among `ResolveTarget` of the match's selector/reference; a
  bare reference (`$this`, `$event.x` — a `Target.Var` that is not a bound list variable) resolves via
  `ResolveEntity`. (06, "Matches"; 02-types.md, `FieldMatch`.)
- **`settle` counts its triggers toward `MaxTriggersPerAction`** via a handler-set `_fault` that `Run`
  returns at the top of its next iteration; the working state is dropped on a fault, so the extra
  `Done`-pop is harmless. `settle` pushes each queued trigger as its own root above itself and is Done
  when the queue empties. (03-op-reference.md, settle; 06, "Frame protocol".)
- **Candidate order and controller.** Rules first (Source/Controller null), then entities in shared
  active zones (Controller null), then each seat's active per-player zones with the seat scan starting
  at `Flow.Active` (first seat when none) and wrapping; Controller is the zone's owning seat. Within a
  zone, entities are in zone order; an entity's trigger abilities in ability order. (06, "Candidates".)
- **The looping fault is `TriggerLimit`** (the queue overflows before the step limit), and `Apply`
  returns the input `GameState` reference-equal (the working state is discarded on a fault). (06,
  "Apply, Run and Unwind".)

### Known gaps / for later slices

- **`SeenBy` is still "every seat"; Views / log redaction are slice 8.** Trigger matching reads an
  event's `Fields`, not `SeenBy`, so it is unaffected.
- **Entity-granted actions and per-param action binding** remain deferred (unchanged from slice 5).
- **`CandidateEntities` scans every entity in active zones** and filters by def (fast path: events no
  rule/def listens on are skipped entirely). A reverse "active zones a trigger-bearing def occupies"
  index could speed the Everdell fuzz (slice 11) if the linear scan shows up; not needed for the
  fixtures.

## Spatial extension — Layer 1 (`spread`), landed out-of-band (2026-11-18)

Not a numbered slice — a design-doc-driven addition (`docs/engine-design/09-spatial-extension.md`),
landed on `engine/slices-6-9` as commit `02cf4e8` after three isolated spikes proved the extension
*additive* (existing semantics untouched; every pre-existing test stayed green).

### Public surface

A new selector source `spread`: `{ "spread": { "seed": <target>, "via": "<table>", "enter": <cond>?,
"land": <cond>?, "maxSteps": <expr>? } }`. Walks a `tables`-defined adjacency (row `s` = the neighbour
slots of the cell at slot `s` — the same shape `slotIn` reads) from `seed`, including a node in the
result when `land` holds and expanding through it when `enter` holds, bounded by `maxSteps` (absent =
closure to a fixpoint; `1` = immediate neighbours). Predicates see the candidate as `$it`. It resolves
through `Evaluator.ResolveSelector`, so it composes with every other selector key and feeds
`chooseEntity` / Options / `LegalActions` / scoring unchanged.

### Decisions

- `spread` is a selector **source** (not a filter), reusing the existing `tables` mechanism rather than
  a new relation structure — so **zero change** to `Legal.cs` / `Choices.cs` / the pick-loop.
- Returns a **set** (the selector result); `count` / `countDistinct` / size→points reductions live in
  the surrounding expression. Membership uses `List` + `Contains` and `ImmutableSortedDictionary`
  (`HashSet`/`Dictionary` are banned for determinism).

### Known gaps / for later

- **Distance/path `spread`** (returns reached-depth, for Harmonies *Side A* river length) — deferred;
  *Side B* islands work now via component-count.
- **Topology→relation compiler** (coords + `square4`/`hex6`/custom → edges) — deferred; adjacency is
  hand-authored `tables` rows today.
- **`wouldHold` (Layer 2 look-ahead / check)** — proven on branch `spike/wouldhold` but NOT landed;
  reserved (09 §8). It breaches the "legality never builds a trial state" invariant, so it is a
  deliberate build gated on chess/Go.
- Tests: `SpreadSelectorTests` (adjacency closure + `enter`/`land` region) and a `SpreadSpec` JSON
  round-trip in `VocabularyRoundTripTests`. 188 green.

## Slice 8 (Agent C) — 2026-11-18, branch `engine/slices-6-9`

**Status:** build + tests green (Debug and Release), 0 warnings. 193 tests pass (Core 84, Definitions
108, EverdellDuo 1) — the 5 new Core tests (`ViewLeakTests`) are the slice-8 proof. Continues on
`engine/slices-6-9`.

### Build / test commands

```
dotnet build        # warnings-as-errors
dotnet test
dotnet test -c Release
```

Run from repo root (`TabletopEngine.slnx`).

### Public surface added

Four methods on `GameEngine` (all pure functions of the state handed in):
- `PlayerView View(GameState, PlayerId viewer)` — the state projected to one seat: a zone's `Items`
  only when that seat may see it (else just a `Count`); only the entities in zones it may see; only the
  counters it may see; the log with other actors' hidden args masked to `"hidden"`. Stack, triggers and
  RNG are structurally absent from `PlayerView`.
- `ImmutableArray<GameEvent> ViewEvents(ImmutableArray<GameEvent> events, PlayerId viewer)` — an event
  the seat is in the audience of is kept verbatim; otherwise every entity field is blanked to an empty
  list.
- `StateInspection Inspect(GameState)` — omniscient: the full state, the live triggers and cost
  modifiers (rules + entities in active zones), and the stack as readable `FrameInfo` (node, path, op,
  pc). For designers/CLI, never an agent.
- `string Describe(GameState, GameAction)` — a short label (`"a: reveal"`, `"a chooses 2"`).

Internal: `ViewBuilder` (the shared view/visibility logic, incl. `SeatsThatSee` and `SeenBy`).
`Machine.SeenBy` (stubbed "every seat" in slices 3–7) now delegates to `ViewBuilder.SeenBy`, so emitted
events finally carry a real audience. The `PlayerView` / `ZoneView` / `StateInspection` / `LiveTrigger`
/ `LiveModifier` / `FrameInfo` records already existed in `Views.cs`; this slice fills in their builder.

### Under-specified in the pseudocode, and how it was resolved

- **The owner of an `Owner`-visibility zone is the zone-id suffix.** A per-player zone is `"<base>:<seat>"`
  (e.g. `hand:a`); `SeatsThatSee` splits on `:` and reveals to that seat. A shared zone has no suffix and
  thus no owner, so `Owner` visibility there reveals to **nobody** (the safe, non-leaking reading).
  (06-core-loop.md, "SeatsThatSee"; zone ids per `Ids.cs`.)
- **`SeenBy`'s generic case is an intersection over every entity the event names.** "The seats that see
  every entity field in the zone it is in now" is implemented as: a seat is in the audience iff it sees
  the current zone of *every* entity across *all* entity-valued fields. An event with no entity field →
  every seat; `entityMoved`/`entityAttached` → union of `from`/`to`; `revealed` → its `player` field, or
  every seat when absent. (06, "SeenBy".)
- **`ZoneView.Count` is the entity count, not the slot count.** For a `Slots` zone the stored list is
  fixed-size with nulls for empty slots; `Count` is the non-null entries, and a visible zone's `Items`
  is the raw list (nulls kept, so slot positions survive). (02-types.md, `ZoneView`; 06, "The view".)
- **Counter visibility uses the `CounterDef`.** A player counter shows to a viewer when it is `Public`,
  or `Owner` and the viewer owns it; a game (global) counter shows only when `Public`; `Hidden` never
  shows. (06, "The view": "counters with Visibility Public, plus those with Owner when p == viewer".)
- **`Inspect`'s "live" = active-zone membership**, the same notion trigger candidacy uses, listed in a
  stable order (rules in definition order; then shared active zones, then each seat's active zones in
  seat order — no `Flow.Active` rotation, since membership, not resolution order, is what a debug
  snapshot wants). Paths are the loader's node/ability paths. (01-design.md, "Inspect state".)

### Proof

`ViewLeakTests.HighCardViewsAndEventsNeverLeakAHiddenEntityId`: 500 random High Card games; after every
action, for each seat, the set of entities that seat cannot see (deck is hidden; the opponent's hand is
owner-only) must appear in **neither** its `View` (entities, visible zones' items, hosts, redacted log
args) **nor** its redacted `ViewEvents`. A `sawHidden` guard fails the test if the fuzz never reached a
hidden-entity state (so the proof can't pass vacuously), plus `OpeningView…` asserts the opening
position really hides the opponent's hand while showing one's own, and `RevealedCardsBecomeVisible…`
asserts a card played to the public zone becomes visible to both seats with un-redacted move events.

### Known gaps / for later slices

- **Counter visibility is spec-faithful but not fixture-exercised.** No fixture declares a non-`Public`
  counter (High Card has none; the leak proof is about entities), so the `Owner`/`Hidden` counter paths
  in `View` are covered by reading, not by a fixture. A game with hidden scores would exercise them.
- **`Describe` has no format contract yet.** The labels are readable and deterministic but arbitrary;
  the CLI (slice 9) is the first real consumer and may want to pin a format.
- **Entity-granted actions / per-param binding** remain deferred (unchanged since slice 5); they do not
  affect the view layer.

## Slice 9 (Agent C) — 2026-11-18, branch `engine/slices-6-9`

**Status:** build + tests green (Debug and Release), 0 warnings. 200 tests pass (Core 84,
Definitions 108, EverdellDuo 1, **Testing 7 — new**). The CLI proof ran by hand:
`simulate games/pig --games 10000` is clean (0 failures, exit 0, ~1.6 ms/game, 0 nodes unreached).
Continues on `engine/slices-6-9`.

**THE ENGINE IS NOW FROZEN.** Slice 9 is the last slice that may touch `src/TabletopEngine.Core` or
`src/TabletopEngine.Definitions`. From here, work changes only `games/`, `src/TabletopEngine.Testing`,
`src/TabletopEngine.Cli` and the test projects. Slices 10–12 (Everdell data, fuzz/golden master, the
anti-drift gate) and the balance feature (`08-simulation-and-balance.md`, slices 13–16) are all
out-of-core by construction and add to this surface without rewriting it.

### Build / test commands

```
dotnet build                 # warnings-as-errors
dotnet test                  # Debug
dotnet test -c Release
dotnet run --project src/TabletopEngine.Cli -- simulate games/pig --games 10000   # the proof
```

Run from repo root (`TabletopEngine.slnx`). dotnet 10 is at `/usr/local/share/dotnet` (see the
`dotnet-build-test-env` note); put it on PATH first.

### Public surface added — what Everdell and the balance feature build on

New project `TabletopEngine.Testing`:
- `interface IAgent { GameAction Choose(PlayerView view, ImmutableArray<GameAction> legal); }` — the
  pluggable decision maker. `RandomAgent` is the uniform baseline; its RNG is the engine's own PCG-32
  on a stream separate from every game RNG.
- `Simulator.Play(engine, setup, agents, SimOptions?) → GameRecord` — one recorded game (with optional
  per-action save/reload and checkpoints). `Simulator.Fuzz(engine, games, seed, FuzzOptions?) →
  FuzzReport` — thousands of seeded random games, every correctness invariant checked, parallel across
  cores, deterministic report. `Simulator.RandomAgents(engine, seed)` — one random agent per seat.
- `InvariantChecker.Check(engine, before, action, result) → ImmutableArray<string>` — the fuzz
  invariant table (faults, rejections, counter bounds, entity conservation, no dead ends, view leaks,
  author `checks.invariants`); empty = clean.
- `Replayer.Replay(engine, record) → ReplayResult` — a record replays to the same bytes; a fuzz
  failure's record reproduces the exact failure.
- `ScenarioRunner.Run(engine, Scenario) → ScenarioResult` — plays a `Scenario(Id, Start, Actions,
  Expect)` (expectations are `NamedCondition`s in the card language) and reports pass/fail. Per-card
  tests for slice 10.
- Records: `SimOptions`, `FuzzOptions`, `FuzzReport` (incl. `NodesNeverReached`, the dead-content list),
  `Scenario`, `ScenarioResult`.

New project `TabletopEngine.Cli` — `validate | simulate | replay | play <gamePath> [options]`. Exit 0
on success, 1 on a CI-gating failure, 2 on a usage error. `simulate` prints the fuzz report and gates
on failures; `play` prints a seeded random transcript (via `Describe`) and writes a `GameRecord` with
`--out` (the golden-master recording path for slice 11); `replay <gamePath> <recordPath>` reports any
divergence.

Engine (`src/Core`) — the last, minimal Core change before the freeze: an **opt-in** `RunTrace`
(internal) threaded through `Machine.NewGame`/`Machine.Apply`. When present the machine counts each
node execution (for coverage) and keeps the worst step/trigger counts; a plain `Apply` passes `null`
and pays nothing. Serialized state, determinism and the public `GameEngine` surface are unchanged. Plus
`[InternalsVisibleTo("TabletopEngine.Testing")]` so the harness can read the compiled node table, the
`Evaluator` (author invariants / scenario expectations) and the view projection (leak check).

### Under-specified in the pseudocode, and how it was resolved

- **Node coverage needed an engine hook; the design says "the machine counts executions per effect
  node".** Implemented as the opt-in `RunTrace` incremented once per `StepTop` (the single node-dispatch
  point), threaded through `NewGame` (so setup/flow nodes are counted and never falsely reported as
  dead) and `Apply`. `FuzzReport.NodesNeverReached` lists the definition paths of nodes with zero hits
  across the whole run. (01-design.md, "Fuzz playthroughs"; 02-types.md, `FuzzReport`.)
- **Per-game seed derivation.** Each game's `GameSetup.Seed` is a 64-bit value folded from the master
  seed and the game index via PCG, so games are independent and any one game re-runs in isolation from
  its index. Agents are seeded per seat on their own streams. (01-design.md: "agent randomness is
  separate from the game RNG".)
- **Parallel == serial.** `Fuzz` is a `Parallel.For` with per-thread accumulators merged under a lock;
  the report is made order-independent (failures sorted by index, coverage summed, step/trigger counts
  max-folded), so parallelism changes only timing. A test asserts `Parallelism:1` equals `Parallelism:8`.
  (01-design.md: "fuzzing spreads across cores".)
- **`SimOptions` round-trip/checkpoint cadence.** `RoundTripEvery` serializes-and-reloads the live
  state every N actions (the mid-effect save proof); `CheckpointEvery` stamps a hash the replay checks.
  Both default off. (01-design.md, "Replay tests".)
- **Scenario "starting-state patch" → an authored `GameState Start`.** Rather than a patch language, a
  `Scenario` carries a full starting state (built from `NewGame` or authored JSON) plus the script and
  the expectations. Flexible enough for Everdell's set-up-a-position card tests, no new schema. (Noted
  as a scoping choice; 01-design.md, "Card scenarios".)

### The proof

`SimulatorProofTests`: (1) `Simulator.Fuzz(pig, 10000, 1)` returns no failures, no unreached nodes, and
non-zero instrumentation — the `simulate games/pig --games 10000` proof as a test. (2) A pig definition
with a planted invariant ("both scores below 30", which every finished game breaks at its last action)
fuzzed → `report.Failures` non-empty, each reason names `planted`; the first failing record replays
through `Replayer` with no divergence **and**, re-run action-by-action through `InvariantChecker`,
reproduces the same `planted` violation at the record's final action. Plus parallel==serial, node
coverage naming an unreachable branch, replay-through-checkpoints across save/reload, agent
determinism, and the scenario runner (pass, failed expectation, rejected action).

### Known gaps / for later (out-of-core, additive)

- **`Fuzz` retains every failing record** (no `MaxFlaggedRecords` cap). Fine here (clean runs retain
  nothing); the retention cap is a balance-feature concern (`08`, slice 15).
- **`play` is seeded random auto-play**, not an interactive stdin loop — enough for transcripts and the
  golden-master recording workflow; an interactive mode is a later CLI addition.
- **`checks.metrics` / `BalanceLab` / the `balance` command** are the balance feature (`08`, slices
  13–16), deliberately not in slice 9.
- **`Describe` labels** remain un-pinned (noted in slice 8); the CLI is now their consumer.

## Slice 10 (Agent D) — 2026-11-18, branch `engine/everdell`

**Status: BLOCKED on a frozen-engine gap. The full Everdell Duo definition is authored and
`validate` is green, but the game CANNOT run end-to-end, so the slice-10 proof (scenarios pass,
coverage) cannot be met without an engine change. No `src/` was touched.** Branched off
`engine/slices-6-9`.

### What was built (data only, under `games/everdell-duo/`)

The complete competitive definition, from `docs/engine-design/05`, with the previously-missing
data filled in from card/tile photos (see `games/everdell-duo/card-data-from-photos.md`):
- Shared files: `game`, `counters`, `zones`+`tables`+`selectors`, `events`, `archetypes`,
  `procedures`, `actions`+`rules`, `flow`, `setup`, `scoring`+`checks`.
- `board.json` (worker, 4 Farms, 2 River spaces, 6 Event spaces).
- `tiles/river.json` — all 20 River tiles (8 special + 12 plain-gain, one copy each).
- `tiles/events.json` — all 32 Event tiles (6 per set A–E + Faire + Journey; sets A/B/C absolute,
  D/E comparative via the Tourism `values` mine/theirs pattern).
- `cards/{green,tan,red,blue,purple}.json` — all 80 cards with cost, printed `points`, and the
  `star` cost-modifier group (Crane, Innkeeper, Dungeon, Trail Guide only; ruling #3 left as the
  doc's default).

### Validation status

`dotnet run --project src/TabletopEngine.Cli -- validate games/everdell-duo` → **OK, no errors**
(145 entity defs). One authoring deviation from doc 05 was needed to parse: a `rules[]` entry is a
bare trigger with **no `type` field** (doc 05 wrote `"type": "trigger"`, which the parser rejects
as an unknown property).

**`checks.expect` is NOT enforced by `validate`.** Confirmed the slice 0–2 gap is still open: the
`Expectation` type parses and round-trips, but nothing in `src/` evaluates `checks.expect`
(no evaluation in `DefinitionValidator` or `GameEngine.Load`; engine frozen at slice 9). The five
expect rows are authored and correct, but to actually enforce them the test project must evaluate
them itself (planned: count entity defs by kind/props against the fresh components).

### BLOCKER — the engine cannot run parameterized or entity-granted actions (deferred "slice 4", never built)

`play games/everdell-duo` faults on the first turn:
`Action 'placeWorker' has parameters; per-param candidate binding arrives with entities (slice 4).`

Two documented action-layer vocabulary features (04-definition-schema.md "actions" and "Ability
by type: action") are unimplemented in the frozen engine:

1. **Per-param candidate action binding.** `src/TabletopEngine.Core/Engine/Legal.cs:90` `Bindings`
   throws `NotSupportedException` for any action whose `params` is non-empty. Everdell's three main
   actions — `placeWorker` (`space`), `playCard` (`card`), `takeCard` (`card`) — all use `params`,
   so `LegalActions` throws before the first move. Every build-log entry from slice 4 onward lists
   this as deferred ("`Bindings` throws on a parameterized action"); it was never implemented.
2. **Entity-granted actions (`ability.type: "action"`).** `Legal.cs:80` `AvailableActions` returns
   only `game.Def.Actions` and never scans entity `ActionAbility`s in active zones. **Bridge** is
   the one Everdell card whose ability is a granted action (`placeWorkerByBridge`); its ability is
   silently inert. **Bridge therefore cannot be expressed as designed** in the implemented
   vocabulary — the clean "a card cannot be expressed" trigger.

Both are frozen-engine gaps, not data bugs. Per the task's "do not change `src/`; STOP and report",
no workaround was applied and no engine change was made.

### The card the vocabulary could NOT express

- **Bridge** (`cards/blue.json`) — needs entity-granted actions (`type: "action"`), unimplemented.
  Its `onPlay` (place 3 points on the card) works; its granted alt-placement action does nothing.

### Card data still missing from both PDFs

None. The two PDFs plus the user's card/tile photos closed the entire missing-data list in doc 05
(costs, points, star icons, all 32 Event tiles, all 20 River tiles). The only open **ruling** is #3
(the printed ★ is on more cards than the `star` group); costs/points do not depend on it.

### A note on a pure-data workaround (NOT applied — awaiting direction)

The `params` main actions (1) could be re-authored as parameterless actions that pick their target
with an internal `chooseEntity` (engine-supported), avoiding the throw for `placeWorker`/`playCard`/
`takeCard`. That abandons the documented `params` legality model and still leaves Bridge (2)
inexpressible. Whether to (a) implement the deferred slice-4 action binding in the engine as a
general vocabulary change with an op-level test (the process 07-build-order.md §Slices permits, to
be logged in `docs/vocabulary-changes.md`), or (b) accept the data workaround and rework Bridge, is
a design/engine decision left to the owner.

### How to run (once unblocked)

```
export PATH="/usr/local/share/dotnet:$PATH"
dotnet run --project src/TabletopEngine.Cli -- validate games/everdell-duo   # green today
dotnet run --project src/TabletopEngine.Cli -- play     games/everdell-duo   # throws today (blocker)
```

Scenarios (one per card / Farm / River tile / Event tile) and the coverage proof are **not written**:
they require the engine to run the actions, which it cannot today. They are the remaining slice-10
work, gated on the blocker above.

---

## Post-freeze vocabulary change (Agent B) — 2026-11-18, branch `engine/everdell`

Resolves the slice-10 blocker above by the **engine route** (option (a)): the deferred slice-4 action
layer is now built, as a general change to the vocabulary logged in `docs/vocabulary-changes.md`.
This is a post-freeze change to `src/TabletopEngine.Core` (not `src/TabletopEngine.Definitions`),
the escape hatch 07-build-order.md §Slices permits.

**Build / tests:** `dotnet build TabletopEngine.slnx` clean (0 warnings, warnings-as-errors; banned-API
analyzer green). Full suite green — **211 tests** (Core 95, Definitions 108, Testing 7, EverdellDuo
1), Debug. Anti-drift scan clean (no `grant`/`spotA`/`spotB`/`bridge`/`leaf`/`placeHigh` in `src/`).

**What was under-built, and how resolved.** Per-param candidate binding and entity-granted actions
(`type: "action"`) — documented in doc 04 ("actions") and doc 06 ("CheckLegal and LegalActions",
425–468) — were never a named deliverable of any slice, and no slice 3–5 proof fixture (all
parameterless) forced them, so they were stubbed ("slice 4" in the code; "deferred" in every
build-log entry) and never came due; the slice-9 feature-complete claim overlooked the standing
deferral. The definition model and the apply/run/log paths were already complete (`ArgsToVars`,
`HiddenArgs`, `PushRoot` carrier); only `Legal` was stubbed (`Bindings` threw; `AvailableActions`
skipped entities). Detail in `docs/vocabulary-changes.md`.

**Public surface added:** none (`GameEngine` unchanged). Internal only: `CompiledGame.GrantedActionNode`;
`Legal.AvailableActions` gains a `GameState` parameter.

**Engine changes:** `Legal.cs` (offer entity-granted actions; enumerate per-param bindings with the
interchangeable collapse; thread the binding into the `require` env; validate candidates in `Check`),
`CompiledGame.cs` (record the granted-action effect node + a top-level/granted id-collision guard),
`Machine.cs` (resolve a granted action's node from `GrantedActionNode`).

**Proof added:** `games/grant/` + `tests/TabletopEngine.Core.Tests/GrantedActionTests.cs` (scenarios
for enumeration, collapse-to-lower-id, later-param-sees-earlier, `require` filtering, granted action
to every seat, `Check` `BadArgument`/`RequirementNotMet`, hidden-arg redaction; 1,000-game fuzz with
conservation + no-dead-end; 200 replay-identical). `grant` added to the save-at-every-decision suite.

**Everdell Duo unblocked.** `simulate games/everdell-duo --games 5` runs clean (was: threw before
turn 1); `play` / `simulate` now work. The remaining slice-10 work (per-card / Farm / River / Event
scenarios and the coverage proof) is now runnable — 5 random games leave many card nodes unreached,
as expected without the scenarios. Mean game time is ~900 ms, well over the 10 ms slice-11 goal
(reported, not enforced) — worth a look during slice 11.

**Commands:**

```
export PATH="/usr/local/share/dotnet:$PATH"
dotnet build TabletopEngine.slnx
dotnet test  TabletopEngine.slnx
dotnet run --project src/TabletopEngine.Cli -- simulate games/everdell-duo --games 5
```

## Slice 11 (Agent D) — 2026-11-18, branch `engine/everdell`

**Status: green. Everdell Duo plays end to end and all three slice-11 proofs pass.** No `src/`
change (the action-binding unfreeze was a separate, already-landed change — see
`docs/vocabulary-changes.md` and commit `b569544`; slice 11 is data + test only). Continues on
`engine/everdell` after slice 10.

### Build / test commands

```
export PATH="/usr/local/share/dotnet:$PATH"
dotnet test                                                                      # 214 pass
dotnet run -c Release --project src/TabletopEngine.Cli -- simulate games/everdell-duo --games 10000
```

### Proof 1 — 10,000 random games pass every invariant

`simulate games/everdell-duo --games 10000 --seed 1` → **failures: none — clean.** Every
`InvariantChecker` rule held across all 10,000 games: no engine faults, no unexpected rejections,
counter bounds, entity conservation, no dead ends, no view leaks, and the author
`checks.invariants` (80 cards and 6 workers conserved). Worst action: 85 steps, 1 trigger.
Committed regression check: `tests/EverdellDuo.Tests/FuzzTests.cs` fuzzes 1,000 games as part of
`dotnet test` (the full 10,000 is the CLI run above).

### Proof 2 — MEAN GAME TIME (the balance feature depends on this number)

**Mean game time: 330.60 ms/game** at 10,000 games (goal 10.00 ms — reported, not enforced, per
07-build-order.md design-call #6). This is ~33× the goal. The hot path is the payment solver:
`canPay` runs for every `playCard` candidate during `LegalActions`, and `CostSolver` is brute force
(flagged in the slice-6 log as "revisit if Everdell fuzz slow"). An Everdell game is ~170–190
actions. **The balance feature (08, slices 13–16) should budget against ~330 ms/game, or profile the
cost solver first** — e.g. 10,000 balance games ≈ 55 min single-core, ~5.5 min across 10 cores.

### Proof 3 — golden master (one recorded competitive game)

`tests/EverdellDuo.Tests/golden.record.json` — a full competitive game (seed 20261118, 170 actions,
final score **tortoise 17 – hare 10**) recorded with a checkpoint after every action (170
checkpoints). `GoldenMasterTests`:
- `TheCommittedGoldenGameReplaysToItsCheckpointsAndFinalHash` — replays the committed record with
  **no divergence** (every per-action checkpoint and the full byte stream match) and the final-state
  hash equals the pinned `5496c3af38d646e2bd1f367e38fc418065c8b2fdb7f2feed1ee793ea83715947`.
- `TheGoldenRecordReproducesFromItsSeed` — a fresh `Simulator.Play` of the same seed (with
  `RoundTripEvery: 1`, serialize-and-reload every action) is byte-identical to the committed record.

The golden record lives in the **test** project, not `games/everdell-duo/` — the loader reads every
`*.json` under a game folder recursively, so a record file there would be parsed as a (broken)
definition and fail `validate`. (Learned the hard way; `validate` is clean with it moved out.)

### Everdell Duo status on `engine/everdell`

**Content-complete and fully playable.** The definition validates, a full game plays to a scored
result, 10,000 fuzzed games are invariant-clean, and the golden master is pinned. Everdell Duo is
done for the purposes of slices 10–11.

**One honest caveat (slice-10 carryover, not a slice-11 item):** the per-card / Farm / River / Event
*scenario* suite and the "each card's nodes reached" coverage proof from slice 10 were never
authored (slice 10 was blocked on the engine gap, then handed off). The 10,000-game fuzz leaves **12
nodes unreached** — all trigger effects that random play rarely fires (clocktower's farm-retrigger,
diplomat / gazette / masterBuilder / shopkeeper / skyBridge / stargazer `cardPlayed` triggers). These
would be covered by the slice-10 scenarios. Flagging so it is not mistaken for full node coverage.

## Slice 12 gate (Agent E) — 2026-11-18, branch `engine/gate`

**Status: THE GATE PASSES CLEAN. A full second game — Crazy Eights for three seats — was authored
as definition files only, with ZERO engine changes. No `src/` file was touched.** Branched off
`engine/everdell` (the frozen engine, after Everdell Duo + the slice-11 proofs). This closes the
anti-drift criterion (07-build-order.md, "Anti-drift criterion"): the vocabulary Everdell shaped is
general, not Everdell-shaped.

### Build / test commands

```
export PATH="/usr/local/share/dotnet:$PATH"
dotnet run    --project src/TabletopEngine.Cli -- validate games/crazy-eights
dotnet run -c Release --project src/TabletopEngine.Cli -- simulate games/crazy-eights --games 10000 --seed 1
dotnet build TabletopEngine.slnx -c Release          # 0 warnings (warnings-as-errors)
dotnet test  TabletopEngine.slnx -c Release          # 216 pass
```

### The game (data only, under `games/crazy-eights/`)

Base Crazy Eights, three seats `a`/`b`/`c`. Four files: `game.json` (game, the `calledSuit` counter,
three zones, the `myPlayable` selector, flow, scoring, checks), `entities.json` (the 52-card deck,
generated — suit 1–4 = clubs/diamonds/hearts/spades, rank 1–13 with 8 wild; props `suit`/`rank`/
`label`), `actions.json` (`play`, `draw`), `setup.json`. It stresses exactly what Everdell does not:
three players, a hand as the whole game, legality from matching the discard top, a wild card that
names a suit, reshuffling the discard into the stock, and ending the instant a hand empties.

### The two pressure points the doc predicted — both handled in data

- **`$opponent` is meaningless at three seats.** Nothing in the definition uses `$opponent` /
  `opponentOf`; seats are named, and base Crazy Eights needs no targeted-opponent effect at all
  (three-player interaction is turn rotation around one shared discard). `grep` confirms no
  `$opponent` in `games/crazy-eights/`.
- **"The suit currently called" cannot be a prop** (props are fixed). It is the game counter
  `calledSuit` (0 = none, 1–4 = the suit). Every `play` sets it — to the played card's own `suit`, or,
  when the card is an 8, to the suit the player names with `chooseNumber 1..4`. Rank-matching still
  reads the literal discard top via `{ "the": { "zone": "discard", "top": 1 } }` (the single-entity
  `EntityRef.The` form), so only the called suit needed modelling as state.

### Vocabulary that this game exercises (all already in the frozen engine)

- **Legality from matching a pile top.** A named selector `myPlayable` = cards in `hand:$you` that are
  an 8, OR match `calledSuit`, OR match the discard top's rank. It binds the `play` param (so two
  different playable cards are two legal `play` actions — per-param candidate binding, the post-freeze
  action-layer change) and, negated, forces `draw` (`require: not exists myPlayable`). So every turn
  offers exactly one action kind and never an empty set.
- **Wild + named suit:** `chooseNumber 1..4` inside the `play` effect, then `set game calledSuit`.
- **Reshuffle:** when `stock` is empty, `draw` moves `discard` minus its top
  (`"not": { "the": { "zone": "discard", "top": 1 } }`) into `stock` and `shuffle`s, then draws one.
- **End the instant a hand empties:** `flow.endWhen` on `count(hand:a|b|c) == 0`, not a turn count.
- **Winner by fewest cards:** `scoring.winner: "lowest"` over `count(hand:$you)` — the seat that went
  out holds zero.
- Visibility mirrors High Card (hidden `stock`, `owner` hands, public `discard`): leak-free by
  construction, and the fuzz view-leak invariant confirms it.

### Design decisions (definition-only; none forced an engine change)

- **Draw-one-then-pass variant.** You draw only when you cannot play, draw a single card, and the turn
  ends. This keeps a legal action available every turn (no dead end) and guarantees termination: a
  permanent all-players-stalled state is unreachable, because the four wild 8s always leave some holder
  able to play (if the stock and all-but-one discard are exhausted, ≥3 eights are necessarily in hands).
- **Fewest-cards scoring** rather than pip-count (8 = 50). One line, `winner: lowest`. Pip-count is a
  richer variant but needs a rank→points table; not needed to prove the gate.

### Proof

- **Validate:** `validate games/crazy-eights` → *OK — 2 action(s), 52 entity def(s)*.
- **Fuzz:** `simulate --games 10000` at seeds 1, 2 and 42 (**30,000 random games**) — every one
  **clean**: no engine faults, no unexpected rejections, counter bounds held, 52 cards conserved, no
  dead ends, no view leaks, and the author `checks.invariants` held. **nodes unreached: 0** — random
  play reaches every effect node (fuller coverage than Everdell's 12-unreached fuzz). Mean game time
  **~12.8 ms/game** (worst action 14 steps, 0 triggers).
- **Source scan (anti-drift):** no game identifier (`crazy-eights`, `calledSuit`, `myPlayable`,
  `c<suit>r<rank>`) appears anywhere under `src/`; `git diff` vs `engine/everdell` touches **no `src/`
  file**. The change set is `games/crazy-eights/` + the new `tests/CrazyEights.Tests/` project (and the
  one line adding it to `TabletopEngine.slnx`).
- **Build + test:** `dotnet build -c Release` 0 warnings; `dotnet test -c Release` **216 pass**
  (Definitions 108, Core 95, Testing 7, EverdellDuo 4, **CrazyEights 2 — new**).

### Public surface added

None in `src/` — the engine is untouched. New: `games/crazy-eights/` (4 files) and
`tests/CrazyEights.Tests/` (`CrazyEights.Tests.csproj`, `CrazyEightsGame.cs` loader, `GateTests.cs` —
`DefinitionValidates` and `RandomGamesPassEveryInvariant`, the latter fuzzing 2,000 games and
asserting full node coverage), added to `TabletopEngine.slnx` under `/tests/`. The committed fuzz is
the CI-enforced form of the 30,000-game CLI run above (mirrors `tests/EverdellDuo.Tests/FuzzTests.cs`).

### Notes / non-gaps

- `checks.expect` (`deckSize == 52`) is authored but still not evaluated by `validate` (the open
  slice-0–2 / slice-10 gap). The 52-card conservation is instead enforced dynamically by
  `checks.invariants` and the built-in fuzz conservation check, which did hold across all 30,000 games.
- No engine gap was exposed, so **nothing is added to `docs/vocabulary-changes.md`** — the gate
  criterion is met with one game, going through clean.


## Slice 13 (Agent F) — 2026-11-18, branch `engine/balance`

**Status: green.** First slice of the balance feature (`08-simulation-and-balance.md`). Build + tests
green in Debug **and** Release, 0 warnings (warnings-as-errors). Full suite **225 pass** (Definitions
**119 — +11 new**, Core 95, Testing 7, EverdellDuo 4). `engine/balance` branched off
`engine/everdell` at slice 11; the slice-12 Crazy Eights gate is a parallel branch (`engine/gate`) and
is not in this branch's lineage. **Out of core:** changes are confined to `src/TabletopEngine.Definitions` (metric
declaration + static validation) and its test project — no `src/Core`, `src/Testing` or `src/Cli`
touched; the engine stays frozen. The Everdell golden-master definition hash is unchanged (an empty
`metrics` list is omitted from canonical output), so all prior tests still pass untouched.

This slice is **declaration + static validation only — no runtime.** The collectors that evaluate
metrics (`ICollector`, `BalanceLab.Run`) are slice 14 (`TabletopEngine.Testing`).

### Build / test commands

```
export PATH="/usr/local/share/dotnet:$PATH"
dotnet build TabletopEngine.slnx            # warnings-as-errors; also -c Release
dotnet test  tests/TabletopEngine.Definitions.Tests/TabletopEngine.Definitions.Tests.csproj
dotnet test  TabletopEngine.slnx            # full suite, no regressions
```

### Public surface added (all in `TabletopEngine.Definitions`)

- **Model** (`GameDefinition.cs`): `enum MetricKind { Tally, Gauge, Event }`, `enum MetricPer { Game,
  Seat }`, `enum MetricReduce { Sum, Max, Min, Last }`, and `record Metric(string Id, MetricKind Kind,
  MetricPer Per, MetricReduce Reduce, Expr? Value, string? On, EventFilter? Where)`. `ChecksDef` gains
  a third list: `ImmutableArray<Metric> Metrics` (beside `Expect` and `Invariants`). A tally/gauge
  carries `Value`/`Reduce`; an event carries `On`/`Where`; the unused half is null by construction.
- **Parsing** (`Json/DefinitionSectionsJson.cs`): `checks.metrics` reads as an array of `Metric`
  (`"metrics"` added to the `checks` known-key set). Per-metric keys are **kind-specific**: a
  tally/gauge admits `id,kind,per,value,reduce`; an event admits `id,kind,per,on,where` — so a
  cross-kind field (e.g. `on` on a gauge) is a `structure.unknownProperty`. `value` reuses
  `ExprJson` and `where` reuses `EventFilterJson.ReadEventFilter`, so metrics speak the exact
  expression / payload-match language cards already use. New shared helper
  `JsonReading.ReadRequiredEnum` (reports `structure.missingField` when a required enum key is absent;
  used for `kind`).
- **Canonical output / round-trip** (`WriteMetric`): writes only the fields that apply to the kind
  (tally/gauge → `value` + resolved `reduce`; event → `on` + any `where`), and `per` only when not
  the default `game`. `reduce` defaults are resolved at parse (`sum` for tally, `last` for gauge) so
  read-back reconstructs the same `Metric`. Proven by a hash round-trip of the Everdell examples.
- **Validation** (`DefinitionValidator.cs`, new `CheckMetrics` + a new `ExprWalk` helper mirroring
  `EffectWalk`): for an **event** metric, `on` must be an engine event or a declared game event
  (`references.undeclaredMetricEvent`) and every `where` field must exist on a declared event's
  payload (`references.unknownEventField`); for a **tally/gauge** metric, the `value` expression may
  reference only declared counters (`references.unknownCounter`, reused) and counter groups
  (`references.unknownCounterGroup`, new). `ExprWalk` follows the `ExprJson` path scheme so a
  diagnostic lands where the sub-expression was read (e.g. `checks/metrics/0/value/add/0/counter`).

### Open-call decision applied

Per the owner's direction on 08's open calls: **score spread / totals is an engine-general built-in
collector (slice 15), not an `@totals` expression.** So no aggregate-over-seats sugar was added to the
expression language, and the doc's `pointSpread` example metric is **excluded** from the declared-metric
set (it would be a built-in). The other five Everdell example metrics are the declared corpus.

### The proof (row 13 of 08's build-order table)

`tests/TabletopEngine.Definitions.Tests/MetricTests.cs`:
- **Parse + round-trip:** the five declared Everdell example metrics (events `cardsPlayed`,
  `cardsPlayedBySeat` with `where`/`per:seat`, `workersPlaced`; gauges `finalCitySize`,
  `leftoverResources`) parse with no diagnostics, validate clean, and survive a write → re-read →
  identical-hash round trip. A `tally` with `reduce: max` is covered too (all three kinds exercised),
  plus the `reduce` defaults (tally→sum, gauge→last).
- **Broken corpus, each yielding its diagnostic at the right path:** unknown kind →
  `structure.invalidEnumValue` at `checks/metrics/0/kind`; undeclared `on` →
  `references.undeclaredMetricEvent` at `.../on`; absent `where` field →
  `references.unknownEventField` at `.../where/notAField`; dangling counter in `value` →
  `references.unknownCounter` at `.../value/add/0/counter`. Extras: dangling counter **group**, missing
  required `kind`, and a cross-kind property.

### Known gaps / deferred (documented, not blocking)

- **Deeper scope validation is deferred.** The spec's `value`/`where` scope rules — *no `$this`*
  (metrics aren't entity-attached) and *`$you` only with `per: seat`* — are **not** statically
  enforced here. Variables ride inside many ref shapes (and embedded in strings like `"city:$you"`),
  so a sound check belongs where the evaluation scope is actually constructed — the collectors in
  slice 14. Logged here consistent with the validator's existing honest "Scope … not yet implemented"
  stance. Reference checks that the proof names (event, where-field, counter) **are** enforced.
- **`value` reference checks cover counters and counter groups only.** Zone / selector / prop / entity
  references inside a metric's `value` are not reference-checked yet (e.g. a bad zone in
  `finalCitySize`'s `count` is not flagged). The engine-general expression validator doesn't walk
  these for scoring/expect either; widening it is a general improvement, out of this slice's scope.
- **`where`-field checks apply to declared game events only.** Engine events (`cardPlayed` is a *game*
  event here; `turnBegan` etc. are engine events) have no payload schema in `Definitions`, so a
  `where` on an engine-event metric is parsed but its fields are not checked.
- **No `checks.flags` block.** Per open-call #2, outlier-flagging thresholds stay `BalanceOptions`
  fields (slice 15), not definition data.

## Slice 14 (Agent F) — 2026-11-19, branch `engine/balance`

**Status: green.** Second slice of the balance feature (`08-simulation-and-balance.md`): the collectors
and the `BalanceLab` run loop. Build + tests green in Debug **and** Release, 0 warnings. Full suite
**230 pass** (Testing **11 — +4 new**, EverdellDuo **5 — +1 new**, Definitions 119, Core 95). **Out of
core:** the work is in `src/TabletopEngine.Testing` and the test projects; the only touch to another
`src/` file is making two existing `Simulator` helpers `internal` (no public-surface or behaviour
change). No `src/Core`, no `src/Definitions`; the engine stays frozen. Earlier tests all still pass.

This slice is **collection + the run loop — not yet the report.** `BalanceLab.Run` returns the raw rows;
the `BalanceReport` aggregation (intervals, percentiles, score composition, coverage rollup, flagging),
its JSON/text rendering and the `balance` CLI command are slice 15.

### Build / test commands

```
export PATH="/usr/local/share/dotnet:$PATH"
dotnet build TabletopEngine.slnx            # warnings-as-errors; also -c Release
dotnet test  tests/TabletopEngine.Testing.Tests/TabletopEngine.Testing.Tests.csproj
dotnet test  TabletopEngine.slnx            # full suite, no regressions
```

### Public surface added (all in `TabletopEngine.Testing`)

- `BalanceLab.Run(GameEngine, BalanceOptions, Func<PlayerId, IAgent>? = null) → BalanceRun` — plays
  `Games` seeded games and returns one row per game plus coverage and retained reproductions. It is
  `Simulator.Fuzz` with observers attached: it reuses `Simulator.DeriveGameSeed`/`BuildAgents` (now
  `internal`) so it plays the **identical** games, runs the same `InvariantChecker` every step, and
  fans out with the same `Parallel.For` + per-worker-accumulator shape.
- Records: `BalanceOptions(Games, Seed, Sim?, OnlyMetrics?, KeepAllRecords, MaxFlaggedRecords,
  MaxDegreeOfParallelism?)`; `GameOutcome` (the flat per-game row — index/seed, winners, winner seat,
  per-seat totals and score-line breakdown, turns, actions, end phase, status, failure code, and the
  declared-metric values); `enum OutcomeStatus { Ok, Faulted, InvariantBroken }`; `FlaggedGame`
  (a retained record + reason/index/seed); `BalanceCoverage` (node paths + summed hits);
  `BalanceRun` (rows sorted by index, flagged records, coverage, worst step/trigger counts, mean ms).
- Internal: `ICollector` (OnStep/OnEnd/Value + an Id key) and the collectors — `TallyCollector`,
  `GaugeCollector`, `EventCollector`, built by `MetricCollectors` (per-game metric → one collector
  keyed `id`; per-seat → one per seat keyed `id:<seat>`; `OnlyMetrics` restricts the set).

### How it works, and the calls that needed resolving

- **Built-in fields are computed directly** from the final `GameResult` and state (winners, winner
  seat, per-seat totals, the `ScoreSheet` line breakdown, end phase), plus an action counter and a
  `turnBegan`-event counter for length. These are the engine-general "collectors" — no declaration.
- **Node coverage is a run-level aggregate**, exactly as `Fuzz` does it: each worker counts node hits
  across its games into its own `RunTrace`, merged under a lock. It is not a per-game `ICollector`
  (the rows stay small); `BalanceRun.Coverage` carries the summed hits parallel to the node paths, and
  slice 15 rolls it up to never-reached/per-card.
- **Declared metrics evaluate through the engine's own `Evaluator`** (`Eval` for a tally/gauge value,
  `MatchesEventFilter` for an event) under `EvalEnv.ForPlayer(seat)`, so `$you` binds to a per-seat
  metric's seat and the card language needs no re-implementation. A tally folds per step with its
  `reduce`; a gauge evaluates once at `OnEnd`; an event counts matching emissions per step.
- **Event `where` is retyped against the event's declared field types before matching.** The definition
  parser leaves a bare string in `FieldMatch.Text` (ambiguous), and the frozen engine's matcher
  compares it literally — so `where: { player: "$you" }` would compare the event's seat id to the
  literal "$you" and never match. (This is the same deferred "resolve against the declared type" gap
  that keeps Everdell's own `player: $you` triggers in the slice-11 "rarely fired" list.) The collector
  resolves each `where` field against the event's `FieldType` (player→PlayerRef, zone→ZoneRef,
  entity→Target), so the engine's matcher then resolves `$you` to the seat — making the doc's
  `cardsPlayedBySeat` per-seat example work as intended. Out-of-core; **no engine change**.
- **Agents.** `agents` defaults to one uniform-random agent per seat, re-seeded per game exactly as
  `Fuzz`. A supplied factory is used as given; proper per-game seeding of custom agents is slice 16
  (the proof uses only the default).
- **Integrity/retention.** Every game yields a row with a `Status`. A faulted or invariant-broken game
  is retained as a `FlaggedGame` (reason + record) up to `MaxFlaggedRecords`, off above the cap unless
  `KeepAllRecords` — so a clean 10k run keeps nothing. Outlier-threshold flagging is slice 15.
- **Return type `BalanceRun`, not `BalanceReport`.** Slice 14 produces the rows + coverage + retained
  records; slice 15 aggregates that into the interpretable `BalanceReport` and renders/CLI-wires it.

### The proofs (row 14 of 08's build-order table)

- **Hand-computed metrics match** (`tests/TabletopEngine.Testing.Tests/BalanceLabTests.cs`): a
  deterministic fixture (`scorerace` — one legal action per turn, so play is forced a,b,a,b,a and a
  wins 3–2 in 5 actions) exercises all three kinds and each `reduce`, and every value matches the hand
  computation: `scores`=5, `scoresBySeat` a=3/b=2, `finalScore` a=3/b=2, `totalScore`=5,
  `cumulative`(sum)=15, `peakScore`(max) a=3/b=2. Plus `OnlyMetrics` restricts the set.
- **Parallel == serial**: pig with four metrics injected, 400 varied games — the whole run at
  `MaxDegreeOfParallelism=1` equals the run at 8: every flattened row (including its varying metric
  values), the summed coverage, and the worst step/trigger counts are identical. A rerun is byte-stable.
- **10,000 Everdell games, no added faults over slice 11**: committed `tests/EverdellDuo.Tests/
  BalanceTests.cs` runs 1,000 games (the same seeds FuzzTests proves invariant-clean) — every row OK,
  nothing flagged, both seats win some games, and the built-in fields populate every row. The headline
  10,000-game run (`--games 10000 --seed 1`) is clean — **0 faults, 0 invariant breaks, 0 flagged** —
  at ~535 ms/game (CPU) and ~173 actions/game, and already shows the seat-advantage signal the report
  is for: hare 5,117 / tortoise 4,882 / 1 draw (a mild first-seat edge under random play). The run took
  ~9 min; the committed test keeps 1,000, matching the FuzzTests cadence.

### Known gaps / deferred (out-of-core, additive)

- **`BalanceReport`, aggregation, JSON/text rendering and the `balance` CLI command** are slice 15
  (with the CI exit code on a non-empty integrity section).
- **Non-random agents** (`--agent greedy/weighted`) and proper per-game seeding of a supplied agent
  factory are slice 16.
- **Flagged-record retention is capped only after the global merge**; a per-worker soft cap is a
  slice-15 memory refinement (moot while runs are clean).
- **`where` retyping covers player/zone/entity fields**; a counter/text field stays a literal match
  (as declared). Engine events still have no payload schema here, so their `where` is matched as
  written.

## Slices 13–15 balance (Agent F) — 2026-11-19, branch `engine/balance`

The simulation-and-balance feature (`08-simulation-and-balance.md`) is **complete**: declare
game-specific metrics, play thousands of seeded games recording per-game metrics, and aggregate them
into an interpretable report that surfaces seat advantage, length, score composition, declared metrics,
dead content and logic flaws. Everything is **out-of-core** — `TabletopEngine.Definitions` (metric
validation only), `TabletopEngine.Testing`, `TabletopEngine.Cli` and `games/` data — and the engine
stayed frozen throughout. Three gated slices, each committed separately: slice 13 `c996b6f`, slice 14
`3f32c72`, slice 15 (this commit). Full suite **235 pass**, Debug and Release, 0 warnings (Definitions
119, Core 95, Testing 16, EverdellDuo 5).

**Slice 13 — metric declaration + static validation** (`Definitions`). `checks.metrics` as a third
checks list: `Metric` with kinds `tally`/`gauge`/`event`, `per` game/seat, `reduce`; parsed with
kind-specific keys and round-tripping; reference/scope validation (event `on` declared, `where` fields
present, `value` counters exist). Detail in that slice's section above.

**Slice 14 — collectors + the run loop** (`Testing`). `ICollector` + tally/gauge/event collectors
(evaluating through the engine's own `Evaluator`; event `where` retyped against the declared field type
so a per-seat `{player:$you}` resolves to the seat); built-in winners/seat/length/score fields; node
coverage aggregated like `Fuzz`. `BalanceLab.Run` is `Simulator.Fuzz` with observers attached — the
identical games, the same invariants, the same fan-out — returning a `BalanceRun` of per-game rows.

**Slice 15 — report, rendering, CLI** (`Testing` + `Cli`), this slice:
- **`BalanceReport.Summarize(run, def)`** aggregates the rows: `Integrity` (faults + invariant breaks
  with reproductions), `OutcomeSummary` (per-seat win rate with a **Wilson 95% interval** + draw rate),
  `LengthSummary`/`ScoreSummary` as distributions (mean/p50/p95/min/max) plus **score composition**
  (each line's share of total points), one `MetricSummary` per declared-metric key, and a
  `CoverageSummary` that rolls node hits up to **nodes- and cards-never-reached**. Deterministic and
  timing-free, so two same-seed runs are byte-identical.
- **Rendering**: `ToJson()` (the canonical product) and `ToText(gameId)` (the CLI summary).
- **The `balance` CLI command**: `balance <game> [--games N] [--seed S] [--jobs J] [--only ids]
  [--out report.json] [--keep-all]`, printing the text report and gating CI with **exit 1 when the
  integrity section is non-empty** (exit 0 clean), as `simulate` does.
- **Opt-in outlier flagging** in `BalanceOptions` (`FlagScoreSpreadAbove`/`FlagActionsAbove`/
  `FlagActionsBelow`, all default off, so a plain run keeps only integrity failures).
- **`checks.metrics` added to `games/everdell-duo/`** (the five 08 examples). This changed the
  definition hash, so the **golden master was re-recorded**: identical 170 actions (metrics don't
  affect play), new pinned final hash `04d58a3e…`; `GoldenMasterTests` green.
- **Proofs** (`tests/TabletopEngine.Testing.Tests/BalanceReportTests.cs`): a first-mover-wins fixture
  reports seat a at **100% [lo > 0.95]**; a planted dead card (`ghost`, never invoked) shows in
  `CoverageSummary.CardsNeverReached`; an always-false author invariant surfaces in `Integrity`
  (10/10 games) and a retained record replays byte-exact and reproduces the same violation; the
  aggregate JSON is identical across two same-seed runs; opt-in spread-flagging retains blowouts.

### Headline numbers — `balance games/everdell-duo --games 10000 --seed 1`

Runs **clean** (integrity empty, exit 0), ~336 ms/game — the balance observers add negligible overhead
over slice 11's ~330 ms correctness fuzz.

- **Seat win rate (the headline balance number):** hare (first seat) **51.2% [50.2, 52.1]**, tortoise
  **48.8% [47.8, 49.8]**, 1 draw — a small but real, quantified first-seat edge under random play.
- **Length:** mean **173 actions** (p50 174, p95 207, range 97–262); turns constant at 48.
- **Score composition (where points come from):** cards **46.8%**, events **32.4%**, tokens **16.2%**,
  prosperity **4.6%** — prosperity is near-dead weight under random play, a concrete balance flag.
- **Dead content:** 554/566 nodes reached; **2 fully-dead cards** (`gazette`, `skyBridge`) and **12
  unreached nodes** — exactly the clocktower / diplomat / gazette / masterBuilder / shopkeeper /
  skyBridge / stargazer trigger branches the slice-11 log flagged by hand, now rolled up automatically.
- **Metric cross-check:** `cardsPlayedBySeat` and `finalCitySize` agree per seat (hare 37,852 /
  tortoise 38,347), confirming the event and gauge collectors measure the same reality.

This closes the balance feature (08 slices 13–15). Slice 16 (non-random greedy/heuristic agents, to
sharpen the cost-tuning signal random play is weak at) remains the optional follow-up.

## Slice 12 Continued. gate (Agent E) Spatial Game testing (Harmonies) — 2026-11-19, branch `engine/spatial-game`

**Result: the gate did NOT pass clean. Harmonies' scoring is not authorable on the landed engine,
and the gate pins exactly why — a precise, previously-unreported gap in the landed Layer-1 `spread`
(docs/engine-design/09-spatial-extension.md), plus the three spatial gaps §09 already anticipated.**
The *spatial scaffolding* — a 19-cell hex board as a `tables` adjacency, token placement, and the
rulebook end-game — IS authorable and fuzzes clean, and a selector-seeded `spread` runs correctly in
committed data (cross-checked). But every one of Harmonies' five scorings is a per-cell / per-region
spatial fold, and none can be expressed. **Zero `src/` changes** (source scan clean); the gaps below
are reported as proposed general ops with op-level tests, per the brief — not implemented.

This is the first game to drive `spread` from committed game data (the §7.2 spike proved it at the
`ResolveSelector` level only). Harmonies is the §09 probe game (`09`, §0 table), so exercising it was
always the real test of whether Layer 1 landed in a *usable* form. It did not, quite.

**What was authored (committed, all green).** `games/harmonies/` — `game.json` (2 seats, a `terrain`
entity-counter: 0 empty, 1 blue…6 red; flow; `waterReach` score; checks), `zones.json` (pouch,
discard, per-player `board` of 19 slots; `tables.hexAdj`; the `emptyCell` selector), `entities.json`
(the 120 rulebook tokens — 23 blue / 23 gray / 21 brown / 19 green / 19 yellow / 15 red — plus the
cell def), `setup.json`, `actions.json` (one `place`). Cross-referenced against the official rulebook
(the EN press kit): token counts, the 5×3 central draft, placement/stacking, and the end-game (pouch
empty, or a board down to ≤2 empty cells) are the rulebook's. **Model:** cells are entities occupying
the board's slots 0–18 (a radius-2 axial hexagon: 6 corners deg-3, 6 edges deg-4, 7 interior deg-6);
`spread` walks them via `hexAdj`. A cell's contents are the mutable `terrain` counter (props are
fixed), the same pattern the Crazy Eights gate used for the called suit. **Abstraction (documented in
`actions.json`):** the gate places ONE flat token per turn rather than drafting 3-and-stacking — it
isolates the spatial scoring and keeps the fuzz dead-end-free; neither dropped piece is a
spatial-engine question (host-stacking already exists; the central draft is ordinary choice).

**The foundational gap — `spread` cannot be seeded from the fold element `$it`.**
`SpreadSpec.Seed` is a `Target`. `Evaluator.ResolveTarget` resolves a `Target` only two ways: a
`Vars`-bound `$var` (`env.Vars[...]`, set by `forEach`/`let`/`roll` — all **effects**), or a nested
`Select`or. It never resolves `$it`, because the fold element lives in `env.It` (a separate field),
reachable only through `ResolveEntity` for an `EntityRef`, never through `ResolveTarget`. But
`sum`'s `each` and a selector's `if` bind the current element **only** as `env.It`
(`Evaluator.cs:57`, `:596`). So a `spread` seeded `{"seed": "$it"}` resolves to the empty set, and
every per-cell scorer silently scores 0. Harmonies' Buildings rule (5 per red cell adjacent to ≥3
distinct colours) is exactly this shape; authored faithfully, it returned 0 where the hand-computed
answer was 15 (reds at slots 6/10/14, each with ≥3 distinct neighbours) — caught by the cross-check
test, not guessed. The §7.2 spike worked only because it seeded from a `Vars`-bound action variable;
scoring has no such binding.
- **Proposed fix (general, minimal):** make `$it` a first-class `Target` — in `ResolveTarget`, when
  the var is the `it` sigil, return `[env.It]` (symmetry with `ResolveEntity`’s existing `$it`
  handling). One branch, no new vocabulary; `$it` becomes usable wherever a `Target` is, not just in
  `spread`. (Alternative: a `sum`/`groups` variant that also binds the element into `Vars` under a
  name the seed can reference — larger, and still leaves bare `$it` targets broken.)
- **Proposed op-level test:** a `sum` over a hand-built 3-cell line that seeds `spread(seed:$it,
  maxSteps 1)` per element and sums a neighbour-derived value — asserts the known total (e.g.
  Buildings == 5 on the fixture), **red before** the change (0), **green after**. The committed
  `SpreadWaterReachMatchesIndependentReference` test is the same cross-check for the *working*
  (selector-seeded) form, and would extend to this fixture once the seed is fixed.

**The three spatial scorings §09 already flagged (still blocked, now concretely forced by a game).**
- **Distance-labeled `spread` — the River (Side A).** Score = length of the best blue string by
  *shortest path*, ends included (0/2/5/8/11/15 for 1–6, +4 per token beyond 6). Landed `spread`
  returns a membership set, not per-node BFS depth, so path length is inexpressible (§09 §7.1 names
  this a deferred, additive follow-up). *Op-level test:* a 1×7 blue line → river length 6 → 15, with
  a branch excluded from the shortest path.
- **Connected-component / partition reduction — Fields and Islands.** Fields = 5 per contiguous
  yellow group (≥2); Islands (Side B) = 5 per non-blue component. `spread` yields one region per
  seed, but there is no fold over *disjoint* components, so summing per-cell overcounts, and
  `groups`-by-prop can't group by connectivity. *Proposed:* a `regions` reduction —
  `{"regions": <seeds>, "via": "hexAdj", "same": <cond>, "each": <expr in $size>}` — partition into
  components, reduce each once. *Op-level test:* two blue blobs of sizes 3 and 5 → components {3,5};
  the rulebook's 4-island board → 20.
- **Rotation-invariant local pattern-match — Animal cards.** A Habitat is a fixed arrangement of
  specific colours (and exact Tree/Mountain heights) matched in any of the 6 hex rotations (§09 §9
  open question). `spread` expresses connectivity, not "these relative offsets hold these contents."
  *Proposed:* a `pattern`/`matches` selector over a declared template of relative axial offsets +
  required contents, quantified over the board and the hex symmetry group. *Op-level test:* an
  L-shaped (blue,blue,gray) template → correct match count incl. rotations, non-matches rejected.

(Stacking height-tables for Trees/Mountains/Buildings are **not** an engine gap — authorable via the
existing host-stacking plus `min`/`max` step-tables; omitted only to keep the gate's flat placement
dead-end-free.)

**What the landed `spread` DOES express, and the game's actual score.** A traversal seeded from a
**selector** works end-to-end. The committed `waterReach` score is that form: `count( spread(seed =
all blue cells, via hexAdj, maxSteps 1) )` — the water footprint plus its one-cell border. It is a
connectivity proxy, not one of the five official rules; it is there so the gate proves `spread` runs
*correctly* in committed data, cross-checked against an independent BFS-1 reference over 48 seats
(24 seeds × 2 seats), every one matching, with positive reaches occurring.

**Proofs.** `validate` OK (hash `4ff3b0bc7210…`). **15,000 random games** (5,000 each at seeds
1/2/42) invariant-clean — no faults, no dead ends, no view leaks, author invariants hold (120 tokens
and 38 cells conserved; filled cells always equal discarded tokens), every effect node reached,
~24 ms/game. Source scan clean (no `harmonies` under `src/`). `dotnet build -c Release` 0 warnings;
**full suite 98 pass** incl. new `tests/Harmonies.Tests` (validate + 1,000-game fuzz + the spread
cross-check, CI-enforced); no existing test perturbed.

**How to run it.**
```
dotnet run --project src/TabletopEngine.Cli -- validate games/harmonies
dotnet run -c Release --project src/TabletopEngine.Cli -- simulate games/harmonies --games 5000 --seed 1
dotnet test tests/Harmonies.Tests/Harmonies.Tests.csproj -c Release
grep -rin harmonies src/    # source scan — expect no matches
```

**Bottom line.** Layer 1's `spread` is real and correct, but it landed reachable only from a
`Vars`-bound seed (param-ranging / legality), not from the `$it` of a scoring or selector fold —
which is the one place board-scoring games need it. Harmonies cannot be scored until that one seed
gap closes; the other three spatial scorings then need the distance, partition and pattern primitives
above. Each is a general, additive change with the op-level test named here, and `src/` is untouched.

## Spatial follow-up (Agent E) — the `$it`-seed fix landed — 2026-11-20, branch `engine/spatial-game`

The foundational gap above is **closed**, as a general vocabulary change with an op-level test
(`docs/vocabulary-changes.md`, 2026-11-20). `Evaluator.ResolveTarget` now resolves `$it` → `env.It`
before the `Vars` lookup, mirroring `ResolveEntity`, which already did so for an `EntityRef`. One file
(`src/TabletopEngine.Core/Engine/Evaluator.cs`), no new vocabulary, public surface unchanged; it only
adds resolution where a `Target` was previously empty, so nothing else moves.

Scoped to `$it`, **not** `$this`: the same asymmetry exists for `$this`, but extending it is not inert
— Everdell's `giveUp { from: "$this" }` prices (`cards/blue.json:44,82`, `GiveUp.From` is a `Target`)
currently resolve empty (a silently free discount), and resolving `$this` would change those costs and
break the pinned golden master. That is a real latent Everdell bug, left for a separate change and
flagged in `vocabulary-changes.md`. The `$it` fix is inert on every existing game (full suite
unchanged); `$it` is only ever bound mid-fold.

**With that, Harmonies' Buildings score (rulebook p.9) is authored in pure data** — `sum` over red
cells, each scoring `spread(seed:$it, via hexAdj, maxSteps 1)` minus itself, 5 points when ≥3 distinct
neighbour colours. `games/harmonies/game.json` now scores Buildings (replacing the `waterReach`
connectivity proxy the gate shipped before the fix). Op-level proof:
`SpreadSelectorTests.SpreadSeedsFromTheFoldElementIt` (spread seeded from `$it` on the 5-cell path
board); end-to-end proof: the Harmonies cross-check matches an independent Buildings reference across
48 seats (it was 0 everywhere before). **Full suite green, 0 warnings; no existing test perturbed.**
Validate hash `76bc4025a55b…`; fuzz still clean; source scan still clean (the fix is engine-general,
names no game).

**Still open (unbuilt):** the other three spatial scorings — distance-labeled `spread` (River),
a components/partition reduction (Fields, Islands), and rotation-invariant pattern-match (Animal
cards) — plus stacking height-tables (authorable, not a gap). The `$it`-seed fix is the prerequisite
all of them now build on: each needs to seed or fold from the element being scored, which a `Target`
can finally name.

## Spatial follow-up (Agent E) — `components` + `diameter`: Fields, Islands, River — 2026-11-20, branch `engine/spatial-game`

Two more of the three spatial gaps are **closed**, as one general vocabulary change with op-level
tests (`docs/vocabulary-changes.md`, 2026-11-20): `components` (connected-component count, the graph
analogue of `groups`) and `diameter` (the longest shortest path within a component, in cells). Both
are pure read-only reductions over a `tables` adjacency, reusing `spread`'s slot model and its
determinism discipline (List + `ImmutableSortedDictionary`), degrading to 0 on an unknown table.
`Definitions` records + JSON and one `Evaluator` method each; public surface unchanged.

**Harmonies now scores three more rulebook rules in pure data** (`games/harmonies/game.json`):
- **Fields** (p.9) — 5 per contiguous yellow group ≥2: `components` with `min` 2.
- **Islands** (p.9, water Side B) — 5 per non-blue region: `components` of the non-blue cells.
- **River** (p.9, water Side A) — the best blue string by shortest-path length: `diameter` of the
  blue cells through the 0/2/5/8/11/15(+4) points table (a sum of step functions on the diameter).

With Buildings (from the `$it` fix) that is four of the five landscape scorings authored and verified.
Op-level proofs: `SpreadSelectorTests.ComponentsCountsConnectedMemberRegions` /
`DiameterIsTheLongestShortestPathInCells` (a two-disjoint-path board). End-to-end: the Harmonies
cross-check now recomputes all four scorings independently and matches the engine across 48 seats,
every rule firing (`GateTests.SpatialScoresMatchIndependentReferences`). Validate hash `0554c3f31c3e…`;
fuzz still clean; **full suite green, 0 warnings**; no existing test perturbed.

**Still open (one gap left):** the Animal-card habitats — a fixed arrangement of coloured tokens
matched in any of the 6 hex rotations — need a rotation-invariant pattern-match, which `spread`/
`components`/`diameter` (all adjacency-only) cannot express. That is the next and last primitive.
(Trees/Mountains height scoring is authorable via token stacking, not an engine gap.)

## Spatial follow-up (Agent E) — `pattern`: Animal habitats — all spatial gaps closed — 2026-11-20, branch `engine/spatial-game`

The **last** spatial gap is closed. `pattern` is a rotation-invariant hex pattern-match
(`docs/vocabulary-changes.md`, 2026-11-20): cells carry axial `q`/`r`, and the reduction counts the
distinct placements of a template shape on the board, matched in any of the 6 hex rotations (12 with
`reflect`), each template cell carrying a condition on the cell there. The engine knows only the hex
rotation group (geometry, which 09 §2 explicitly permits); the shape and colours are authored data.
`Definitions` records + JSON and one `Evaluator` method (`CountPatterns` + `Orient`); public surface
unchanged. The Harmonies cells gained `q`/`r` props — each hex is now its own def placed in slot
order, so coords and the slot-based `hexAdj` stay in lock-step.

**Harmonies now scores a sample Animal habitat** (`games/harmonies/game.json`): a green cell with a
blue and a gray in two adjacent directions — a bent trio — matched in any rotation, 7 per occurrence
(`pattern`). Height-specific habitats still wait on token stacking, which is authorable via existing
host-stacking (not an engine gap) and omitted only to keep the gate's flat placement dead-end-free.

**The spatial extension is complete through Harmonies.** Four engine additions, each a general
vocabulary change with its own op-level test, took Harmonies from "not authorable" to five of its six
landscape/animal scorings in pure data, every one cross-checked against an independent reference:
- `$it` as a `Target` (the seed fix) → **Buildings**;
- `components` (connected-component count) → **Fields**, **Islands**;
- `diameter` (longest shortest path) → **River**;
- `pattern` (rotation-invariant shape match) → **Animal habitats**.
Only token-stacking height scoring (Trees/Mountains tiers) remains, and that needs no engine change.

Op-level proof: `SpreadSelectorTests.PatternMatchesAHexShapeUpToRotation` (lone-cell dedup, rotation,
oversize non-match). End-to-end: `GateTests.SpatialScoresMatchIndependentReferences` now cross-checks
all five scorings across 48 seats, every rule firing. Validate hash `6338f6669734…`; fuzz clean;
**full suite green, 0 warnings**; no existing test perturbed.

## Engine reference — doc 00 overview/index (Agent G, docs only) — 2026-11-20, branch `docs/engine-reference`

**Docs only — no `src/` touched, nothing built or run.** Wrote `docs/engine-reference/00-overview.md`,
the orientation + index for the 5-part engine reference. It defines the set's contract that docs 01–04
follow: the `NN-name.md` naming (`00-overview`, `01-types`, `02-play`, `03-authoring`, `04-testing`),
the heading style, the `## Known gaps / caveats` + `## Source files` footer convention, and the
surface-at-a-glance table routing every public entry point to its doc. Content: what the engine is;
the six reliable properties (four locked decisions + views + action-log); the real project/assembly
layout; the surface map; a glossary of the load-bearing terms; a status section; and a reading guide.

### Verified against source (built reality, not the design archive)

- `GameEngine` (`src/TabletopEngine.Core/Engine/GameEngine.cs`, ns `TabletopEngine.Core`): `Validate`/
  `Load` static; `NewGame`/`LegalActions`/`CheckLegal`/`Apply`/`View`/`ViewEvents`/`Inspect`/`Describe`/
  `Replay`; props `Definition`/`DefinitionHash`/`Limits`.
- `GameJson` (Core) = state + record I/O **only** (`WriteState`/`ReadState`/`CanonicalBytes`/`Hash`/
  `WriteRecord`/`ReadRecord`).
- `DefinitionJson` (`src/TabletopEngine.Definitions/DefinitionJson.cs`) = the definition facade
  (`ReadDefinitionFolder`/`ReadDefinition`/`WriteDefinition`/`WriteDefinitionFiles`/`HashDefinition`/
  `ExportSchema`/`Validate`/`ValidateFiles`).
- Testing surface (`src/TabletopEngine.Testing/*.cs`): `IAgent`/`RandomAgent`, `Simulator.Play`/`Fuzz`/
  `RandomAgents`, `Replayer.Replay`, `InvariantChecker.Check`, `ScenarioRunner.Run`, `BalanceLab.Run`,
  `BalanceReport.Summarize`/`ToJson`/`ToText`.
- CLI (`src/TabletopEngine.Cli/Program.cs`): `validate | simulate | balance | replay | play`; exit 0/1/2.
- Project/namespace layout from `TabletopEngine.slnx` + the `src/` tree; games list from `games/`.

### Deviations the doc flags (source wins)

- Definition JSON + `ExportSchema` live on **`DefinitionJson`** (Definitions), **not** `GameJson` —
  design 01/02 put them on `GameJson`.
- CLI has a 5th command, `balance` (slice 15), beyond the design's four.
- "Frozen at slice 9" holds as discipline but coexists with the 5 gated post-freeze Core vocabulary
  changes in `docs/vocabulary-changes.md` (action layer; `$it`/`$this` as `Target`; `components`/
  `diameter`/`pattern`) — none changed the public surface. STATUS reflects this.
- Deferred items captured with doc pointers: `checks.expect` parses but is never evaluated; validator
  Scope/Deck-math/Likely-typo checks unimplemented; semantic `FieldType` resolution of a bare `$var`;
  slice-16 non-random agents; spatial height-stacking + Layer-2 `wouldHold`.

### Read first (per brief)

`docs/build-log.md` (full), `engine-design/01-design.md`, `02-types.md`, `engine-build-brief.md`,
`engine-domain-model.md`, `TabletopEngine.slnx` + the `src/` tree. Docs 01–04 remain to be written
against this structure.

## Engine reference — doc 03 authoring (Agent H, docs only) — 2026-11-20, branch `docs/engine-reference`

**Docs only — no `src/` touched, nothing built or run.** Wrote `docs/engine-reference/03-authoring.md`
(the largest doc in the set, ~1,120 lines): the complete reference for the **game-definition format**
— the file set, core concepts as data, the 25-op vocabulary, the argument grammar
(references/selectors/expressions/conditions), abilities, the cost pipeline, events, flow/setup/scoring,
checks, validation, and schema export — ending with Nim annotated in full and a pointer to
`everdell-duo` / `harmonies`. Built against doc 00's contract (opening + Prerequisites + TOC, the
`## Known gaps / caveats` + `## Source files` footers, relative cross-refs, tables for enumerations,
fenced JSON from real fixtures).

### Verified against source (built reality, not the design archive)

- **Op reference built from `OpCatalog.cs`** — 25 ops (9 control / 4 choice / 12 change), their record
  shapes (`Effects.cs`), catalogued reference/bind fields, and per-op `Emits`.
- **JSON actually accepted** from the hand-written parser (`Json/{EffectJson,VocabularyJson,AbilityJson,
  DefinitionSectionsJson,DefinitionReader,JsonReading}`): every op/selector/expr/condition/ref head key,
  the one-file/array/map merge classes, JSONC (comments + trailing commas), the `$error` placeholders,
  and `CheckUnknownKeys` coverage.
- **What `Validate` checks** from `DefinitionValidator.cs` (Identity/Numbers/CounterGroups/Flow/
  Procedures/Archetypes/EffectReferences/Metrics) vs the design checks NOT implemented (Scope, deck-math
  `expect` eval, likely-typo warnings, `invoke` ability names, most in-effect refs). Diagnostic path
  format shown.
- **Engine-event payloads** grepped from `Machine.cs` (the 16-event table with fields).
- Facade/schema from `DefinitionJson.cs` + `SchemaExporter.cs`; archetype merge from `ArchetypeMerge`.
- Worked examples copied verbatim from `games/{nim,collect,grant,everdell-duo,harmonies}`.

### As-built gaps the doc flags (source wins over design archive)

- **`checks.expect` parses and round-trips but is never evaluated** (not in `Validate`/`Load`/engine) —
  use an `invariant` + fuzz conservation instead.
- **`rules[]` is a bare trigger with NO `type` field** (doc 05 wrote `"type":"trigger"`, which the
  parser rejects as `structure.unknownProperty`).
- **A stray `.json` in the game folder breaks `validate`** (loader parses every file recursively).
- **`$it` resolves as a `Target` (post-freeze fix); `$this` does NOT** — a `giveUp{from:"$this"}` price
  resolves empty (silently free), a known latent Everdell bug left unfixed to preserve the golden master.
- **A bare `$var` in a payload `where` / `call`/`emit` arg is kept as Text and matched literally** — some
  `player:$you` triggers rarely fire; balance collectors retype out-of-core.
- **`turnSkipped` is emitted but not in the validator's recognized-event list** — a trigger on it fails
  validation (`references.undeclaredTriggerEvent`).
- **`ZoneReset.Host` is inert** — only `Counters` is honored, and a `move` clears the host link anyway.
- **`ExportSchema()` is section/op-name-level only** — does not model op field shapes or the
  selector/expr/condition unions; tool-builders should rely on `OpCatalog`.

### Notes

- Markdown verified: 35 balanced code-fence pairs, all 31 internal anchors resolve to real headings.
- Out of scope (pointer only): running the loop (doc 02), testing/balance (doc 04), type catalogue
  (doc 01). Docs 01, 02, 04 remain to be written.

## Engine reference — doc 02 playing a game (docs only) — 2026-11-21, branch `docs/engine-reference`

**Docs only — no `src/` touched, nothing built or run.** Wrote `docs/engine-reference/02-play.md` (611
lines): the runtime-interaction manual — the complete loop a client (play UI, or an MCP
agent-as-player) follows to drive a game, `NewGame` → read `Decision` → `LegalActions` → `Apply` →
repeat until `Result`. Built to doc 00's contract (opening + Prerequisites + TOC, the
`## Known gaps / caveats` + `## Source files` footers, relative cross-refs, enumeration tables, fenced
transcripts from real fixtures/tests). Ten sections: the loop (pseudocode + a Nim transcript);
starting a game; Turn/Choice decisions; the `GameAction` shape; the one-pick model; choices in detail;
views; Inspect/Describe; replay/save; events.

### Verified against source (built reality, not the design archive)

- **The public play surface** from `GameEngine.cs` — `NewGame`/`LegalActions`/`CheckLegal`/`Apply`/
  `View`/`ViewEvents`/`Inspect`/`Describe`/`Replay`, plus `GameJson` state+record I/O.
- **The apply/run loop** from `Machine.cs` — `Apply` (a rejected or faulted action returns the input
  state reference-equal with empty events; `choose` vs turn-action dispatch; `HiddenArgs`), `Run`,
  `NewGame` (setup → first decision; `EngineFaultException` on a setup fault vs `Apply` returning
  `Faulted`).
- **Legality** from `Legal.cs` — per-param candidate binding (two targets = two legal actions), the
  reserved pick keys, `InterruptAllowed`, `Options`.
- **The choice pick-loop** from `Choices.cs` — multi-pick + `done`, folded `may` + `skip`, yes/no,
  forced auto-picks.
- **Views** from `ViewBuilder.cs` — zone/entity/counter visibility, `SeenBy` / `ViewEvents` redaction,
  `Inspect`, `Describe`.
- **A Choice decision carries the choice op's node id** (`Machine.cs` `Ask` sites; a Turn decision's
  node is null).
- **17 engine events** — grep of every `Emit("…")` literal in `Machine.cs`, including `abilityInvoked`.
  (Doc 03's own content references all 17; only that entry's prose said "16".)
- Real action sequences lifted from `tests/…/NimEngineTests.cs` / `ChoiceScenarioTests.cs` and the
  Everdell `golden.record.json` (the `g:e82` give-up pick; ~170 actions, 95 of them `choose`).

### As-built facts the doc flags (source wins over design archive)

- **A turn is several `Apply` calls, not one** (the one-pick model) — a client must drive off
  `state.Decision` / `state.Result`, never off the definition's structure.
- **Forced picks are auto-taken inside the same `Apply`, emit `choiceForced`, and are not logged** — a
  client does not get a decision for every choice op the definition contains.
- **`Decision.Player` ≠ `Flow.Active`** when an effect asks another seat; always drive off
  `Decision.Player`.
- **Hard MCP rule:** serve `PlayerView`, never `GameState`; `LegalActions` only for `Decision.Player`.
  A hidden entity carries no id in the view; Stack / Triggers / Rng are structurally absent from it.
- **`NewGame` throws `EngineFaultException`** (the one runtime throw on game grounds), versus `Apply`'s
  returned `Faulted` status.

### Notes

- Markdown verified: 16 balanced code-fence pairs; all 12 TOC anchors resolve to real headings.
- Cross-refs: doc 02's `01-types.md` links were repointed to `01-api.md` by the doc-01 landing pass
  (doc 01 shipped as `01-api.md`, not the name doc 00 first planned); no stray `01-types` remains.
- The full 5-doc engine reference now exists on disk (`00`/`01-api`/`02`/`03`/`04`); this append
  completes the doc-02 handoff. The doc-03 entry above still reads "doc 02 remains to be written" —
  stale now, left intact per the append-only rule.
