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
