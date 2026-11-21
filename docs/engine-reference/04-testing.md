# 04 · Simulation, testing and balance

What this doc is: how to **test and analyse** a game definition — the simulation, replay, scenario and
balance tooling in `TabletopEngine.Testing`, plus the `TabletopEngine.Cli` that drives it. This is the
layer that tells a designer (or the authoring UI, or the MCP "design collaborator") whether a game is
**correct**, **terminating** and **well-balanced**. Who it is for: agents and engineers wrapping these
calls behind the MCP server or the UI, and anyone who wants to fuzz, replay, scenario-test or balance a
game from code or the shell.

**Prerequisites:** [00-overview.md](00-overview.md) for the engine's properties and glossary. This doc
drives the runtime but does not re-explain it: the play loop, the action/decision model and `Apply` are
[02-play.md](02-play.md); the definition file set, the op vocabulary and `checks.metrics` **declaration**
are [03-authoring.md](03-authoring.md); exact record shapes are [01-api.md](01-api.md).

## Contents

- [1. The agent interface](#1-the-agent-interface) — `IAgent`, `RandomAgent`, agent RNG vs game RNG
- [2. Single-game simulation](#2-single-game-simulation) — `Simulator.Play`, `SimOptions`, the record
- [3. Fuzzing](#3-fuzzing) — `Simulator.Fuzz`, the invariant table, determinism, the Pig example
- [4. Replay](#4-replay) — `Replayer.Replay`, byte-identical repro, the golden-master pattern
- [5. Scenarios](#5-scenarios) — `ScenarioRunner.Run`, the per-card test pattern
- [6. The balance feature](#6-the-balance-feature) — `BalanceLab` → `BalanceRun` → `BalanceReport`
- [7. The CLI](#7-the-cli) — the five commands, flags, exit codes, and the MCP mapping
- [Known gaps / caveats](#known-gaps--caveats)
- [Source files](#source-files)

The whole surface is static classes over the public `GameEngine` ([02-play.md](02-play.md)), plus a few
option/report records. Nothing here holds game state; every call is a pure function of its inputs, which
is what lets a fuzz run fan out across cores and reproduce exactly from a seed.

---

## 1. The agent interface

Every simulated decision is made by an **agent**. One interface, one baseline implementation.

```csharp
namespace TabletopEngine.Testing;

public interface IAgent
{
    GameAction Choose(PlayerView view, ImmutableArray<GameAction> legal);
}
```

An agent is handed the **seat's `PlayerView`** (hidden zones collapsed to a count, hidden entities absent
— see [02-play.md](02-play.md)) and the list of **legal actions** for the pending decision, and returns
one of them. It never sees the full `GameState`, so **it cannot cheat** — an agent that only has a view
physically cannot read a face-down deck. The `legal` array is already the complete, deduplicated move set
from `GameEngine.LegalActions`, so an agent only ranks; it never constructs an action from scratch or
validates one.

This is a **single mechanism with two uses**, and a client should think of it as one hook:

- **A sim agent** — the decision-maker inside a fuzz or balance run (every seat is an agent).
- **A bot opponent** — the same object, seated opposite a human in the UI, or behind an MCP "play a move"
  tool. The engine does not distinguish them: both are "something that answers `Choose`".

### RandomAgent — the baseline

```csharp
public sealed class RandomAgent : IAgent
{
    public RandomAgent(ulong seed, ulong stream);
    public RandomAgent(RngState rng);
    public GameAction Choose(PlayerView view, ImmutableArray<GameAction> legal);
}
```

`RandomAgent` picks **uniformly** from `legal`. It is the default fuzz/balance agent and the baseline all
balance numbers are reported against. Two properties matter:

- **Agent randomness is separate from game randomness.** `RandomAgent` draws from the engine's own PCG-32
  (`Pcg32.NextBelow`) on **its own stream**, wholly disjoint from `GameState.Rng` (the single seeded RNG
  that only `shuffle` / `roll` / setup read — see [00-overview.md](00-overview.md)). A game's shuffles are
  unchanged by which agent plays it, and an agent's choices are unchanged by the game's draws. This
  disjointness is the precondition for the determinism the fuzz loop relies on: *same definition + same
  seed + same agent ⇒ byte-identical game*.
- **One instance per seat per game.** `Simulator.RandomAgents(engine, seed)` builds the standard mapping —
  one `RandomAgent` per seat, each on its own stream (`1000 + seatIndex`), all derived from the game's
  per-game seed:

  ```csharp
  Func<PlayerId, IAgent> agents = Simulator.RandomAgents(engine, seed);
  ```

> **Non-random agents (greedy / heuristic) are deferred** — the "slice 16" item. Only `RandomAgent`
> exists today. `Simulator.Play`, `Simulator.Fuzz` and `BalanceLab.Run` all accept an arbitrary
> `Func<PlayerId, IAgent>`, so a custom `IAgent` plugs in now; what is unbuilt is a *supplied* agent
> library and the per-game re-seeding of a custom factory (the default random agents are re-seeded per
> game; a supplied factory is used as given). The balance caveat in [§6](#6-the-balance-feature) is the
> direct consequence: uniform-random play measures *structural* balance, not *skilled* balance.

## 2. Single-game simulation

One recorded playthrough, start to finish.

```csharp
public static GameRecord Simulator.Play(
    GameEngine engine,
    GameSetup setup,
    Func<PlayerId, IAgent> agents,
    SimOptions? options = null);
```

`Play` calls `NewGame(setup)`, then loops — ask the pending seat's agent to `Choose` from
`LegalActions`, `Apply` it, repeat — until the game ends, a dead end is hit (no legal action), or an
`Apply` does not return `Applied`. It returns a **`GameRecord`** `(DefinitionHash, Setup, Actions,
Checkpoints)` — the setup plus the exact action list, which replays byte-for-byte ([§4](#4-replay)). The
loop is capped at `engine.Limits.MaxActionsPerGame`; a non-terminating game stops at the cap with the
actions it took.

```csharp
public sealed record SimOptions(
    int RoundTripEvery = 0,     // serialize+reload the live state every N actions (0 = never)
    int CheckpointEvery = 0);   // stamp a state hash every N actions into the record (0 = never)
```

- **`RoundTripEvery`** proves the **paused stack survives a save**: every N actions the live state is run
  through `GameJson.WriteState` → `ReadState` and play continues from the reloaded value. Because the
  interpreter stack is part of state ([00-overview.md](00-overview.md)), a *mid-effect* pause — a game
  stopped on a choice with a half-finished payment on the stack — must reload to the identical value. Set
  it to `1` to round-trip at every single decision.
- **`CheckpointEvery`** stamps `GameJson.Hash(state)` into `GameRecord.Checkpoints` (keyed by the state's
  `Seq`) every N actions. A later `Replay` recomputes those hashes and flags the first mismatch.

**What it is for:** producing a single, inspectable, replayable game — the unit a scenario, a golden
master, or a hand-run demo is built from. `Simulator.Play` is also exactly what the CLI's `play` command
runs (with the standard random agents) and what records a golden master ([§4](#4-replay)).

```csharp
// A pig game at seed 42, round-tripping the live state at every action and checkpointing every third.
var record = Simulator.Play(engine, new GameSetup(42, NoOptions),
    Simulator.RandomAgents(engine, 42), new SimOptions(RoundTripEvery: 1, CheckpointEvery: 3));
// record.Actions is the move list; record.Checkpoints has a hash every third action.
// (tests/TabletopEngine.Testing.Tests/SimulatorProofTests.cs)
```

## 3. Fuzzing

Thousands of seeded random games, every correctness invariant checked after every action.

```csharp
public static FuzzReport Simulator.Fuzz(
    GameEngine engine,
    int games,
    ulong seed,
    FuzzOptions? options = null);
```

Each game `i` gets an independent per-game seed derived from the master `seed` and `i` (so any one game
re-runs in isolation from its index), its own per-seat random agents, and is played to completion with
`InvariantChecker` run on every applied action. Games fan out with `Parallel.For`, one per-thread
accumulator merged under a lock at the end.

```csharp
public sealed record FuzzOptions(
    SimOptions Sim,
    bool CheckInvariants = true,       // run the invariant table (off = speed-only timing run)
    int Parallelism = 0,               // 0 = one worker per core
    double GoalMeanGameMs = 10,        // reported against; never fails a run on its own
    double? FailAboveMeanGameMs = null); // set to make mean game time a hard gate

public sealed record FuzzReport(
    int Games,
    ImmutableArray<GameRecord> Failures,        // one record per failing game (empty = clean)
    ImmutableArray<string> FailureReasons,      // parallel: "game <i> (seed <s>): <reason>"
    double MeanGameMs,                          // wall-clock mean; the only non-deterministic field
    int MaxStepsInOneAction,                    // worst interpreter step count in any one action
    int MaxTriggersInOneAction,                 // worst trigger count in any one action
    ImmutableArray<string> NodesNeverReached);  // definition paths of effect nodes no game executed
```

### The invariant table

`InvariantChecker.Check(engine, before, action, result) → ImmutableArray<string>` is the correctness
oracle (empty = clean). It is passive — it only reads the `ApplyResult`; it never calls back into the
engine with new actions. The fuzz loop runs it after every `Apply`; the first non-empty result stops that
game and retains its record. Every invariant it enforces, and two more the fuzz loop itself enforces:

| # | Invariant | What it catches | Enforced in |
| --- | --- | --- | --- |
| 1 | **No fault** | `Apply` returned `Faulted` — a misbehaving definition hit a runtime limit or an impossible state. **This is also how "the settle loop halts" is checked**: a runaway trigger cascade overflows `MaxTriggersPerAction` and faults, caught here. | `InvariantChecker` |
| 2 | **Enumeration == legality** | `Apply` *rejected* an action that `LegalActions` had offered. Enumerating a move and then applying it must never disagree. | `InvariantChecker` |
| 3 | **Counter bounds** | Any game / player / entity counter left outside its `[min, max]`. | `InvariantChecker` |
| 4 | **Entity conservation** | An entity names a zone it is not in, two zones list the same entity, a slot holds more than one, or a host entity is missing. (No entities are created or destroyed at runtime, so the full set is conserved.) | `InvariantChecker` |
| 5 | **No dead end** | A non-final state has no `Decision`, or `LegalActions` is empty — the game is stuck with no legal move and no result. | `InvariantChecker` |
| 6 | **Views do not leak** | For some seat, its `View` exposes an entity, or a zone's items, that seat may not see. Hidden information escaping the projection is a correctness bug, not a cosmetic one. | `InvariantChecker` |
| 7 | **Author `checks.invariants`** | A definition-declared dynamic invariant (a `NamedCondition` in the card language — e.g. "80 cards and 6 workers are conserved") does not hold. Authored per game; see [03-authoring.md](03-authoring.md). | `InvariantChecker` |
| 8 | **Termination** | The game ran past `engine.Limits.MaxActionsPerGame` without reaching a result. | `Simulator.Fuzz` loop |
| 9 | **State round-trip** | With `SimOptions.RoundTripEvery > 0`: the live state's canonical bytes changed across a `WriteState`→`ReadState` cycle — the serializer is lossy for this state. | `Simulator.Fuzz` loop |

A setup fault (an `EngineFaultException` from `NewGame`) is also caught and reported as a failure with an
empty record.

### Determinism

- **Same seed + same agent ⇒ identical report**, field for field, **except `MeanGameMs`** (wall-clock, so
  it varies). `Failures` are sorted by game index, `NodesNeverReached` is derived from a summed hit table,
  and `MaxSteps` / `MaxTriggers` are max-folds — all order-independent.
- **Parallel == serial.** The report at `Parallelism: 1` equals the report at `Parallelism: 8` (same
  modulo the timing field). Fan-out changes only speed, never the result. Guarded by a test:
  `ParallelFuzzMatchesSerialExceptTiming` ([SimulatorProofTests.cs](../../tests/TabletopEngine.Testing.Tests/SimulatorProofTests.cs)).

### The canonical example — Pig, 10,000 clean games

```text
$ tabletop simulate games/pig --games 10000 --seed 1
simulated 10000 game(s) of 'pig' at seed 1
  mean game time : 1.6 ms (goal 10.00)
  worst action   : <n> step(s), <n> trigger(s)
  nodes unreached: 0
  failures       : none — clean
```

Every invariant held across all 10,000 games, random play reached every effect node (`nodes unreached:
0`), and the instrumentation ran (`MaxStepsInOneAction > 0`). The committed form is
`SimulatorProofTests.SimulatePigTenThousandGamesRunsClean` — `Simulator.Fuzz(pig, 10_000, 1)` with
`Failures`, `FailureReasons` and `NodesNeverReached` all empty.

### How a planted failure surfaces (and reproduces)

`APlantedInvariantYieldsAFailingRecordThatReplaysToTheSameFailure` injects an author invariant that
*cannot* hold at game end — `score(a) < 30 AND score(b) < 30`, false once a seat reaches pig's winning
30 — then fuzzes 20 games:

1. `report.Failures` is **non-empty**, and every `FailureReason` names `"planted"`.
2. `report.Failures[0]` (a `GameRecord`) **replays with no divergence** — `Replayer.Replay(engine,
   record).DivergedAt` is `null`. The failing game is a *faithful save*.
3. Re-running that record action-by-action through `InvariantChecker` **reproduces the same `planted`
   violation, at the record's final action**. A fuzz failure is a deterministic, self-contained repro,
   not a statistical hint.

This is the whole point of the design: a definition bug is caught dynamically and handed back as an
exact, replayable reproduction.

## 4. Replay

```csharp
public static ReplayResult Replayer.Replay(GameEngine engine, GameRecord record);
// ReplayResult { GameState State; ImmutableArray<string> Hashes; int? DivergedAt; }
```

`Replayer.Replay` is a thin wrapper over `GameEngine.Replay` ([02-play.md](02-play.md)): it starts a fresh
`NewGame(record.Setup)`, applies the recorded actions in order, hashes after each, and checks any
checkpoints the record carries. Because `Apply` is deterministic and all randomness lives in the seeded
`GameState.Rng`, **a record replays to byte-identical state** — the save format, the bug-report format and
the replay mechanism are one thing.

- **`DivergedAt`** is `null` on a clean replay, or the **first** action index whose application failed or
  whose checkpoint hash did not match. A divergence is therefore localised to one action, not "somewhere
  in a 170-move game".
- A **fuzz failure's record is a deterministic repro** ([§3](#3-fuzzing)): it replays to the same failing
  state, every time.

### The golden-master pattern

A **golden master** pins a whole competitive game so any future change that alters play is caught
immediately:

1. Record one representative game with per-action checkpoints (`Simulator.Play` with `CheckpointEvery: 1`)
   and commit the `GameRecord` JSON.
2. Pin the **final-state hash** (`GameJson.Hash`) as a constant in the test.
3. The test replays the committed record (asserting `DivergedAt == null` and the pinned hash) **and**
   re-derives the game fresh from its seed, asserting the fresh record is byte-identical to the committed
   one.

**The Everdell Duo golden master** ([GoldenMasterTests.cs](../../tests/EverdellDuo.Tests/GoldenMasterTests.cs))
is the real instance: a full competitive game at **seed 20261118, 169 actions**, recorded with a
checkpoint after every action (169 checkpoints), final-state hash pinned to `5df0fdd9…`.

- `TheCommittedGoldenGameReplaysToItsCheckpointsAndFinalHash` — the committed record replays with **no
  divergence** (every per-action checkpoint and the full byte stream match) and the final hash equals the
  pin; the replayed state is a finished two-seat game.
- `TheGoldenRecordReproducesFromItsSeed` — a fresh `Simulator.Play` of the same seed (round-tripping and
  checkpointing every action) serializes **identically** to the committed record.

The hash is intentionally fragile: it was deliberately **re-recorded** when `$this` became resolvable as a
`Target` (a gated post-freeze vocabulary change — see [vocabulary-changes.md](../vocabulary-changes.md)),
because Crane and Innkeeper's `giveUp { from: "$this" }` discounts then became payable, changing the
cost-solver's options mid-game and so re-deriving a different — still valid — game. That the test *had* to
be updated is the golden master doing its job. (The golden record lives in the **test** project, not under
`games/everdell-duo/`: the loader parses every `*.json` under a game folder, so a record there would be
read as a broken definition.)

## 5. Scenarios

A scenario is an **authored, data-driven test for one card** (or Farm, River tile, Event tile — any one
piece): a starting state, a script of actions, and expectations to assert on the final state, written in
the same condition language as the cards themselves.

```csharp
public sealed record Scenario(
    string Id,
    GameState Start,                            // a full authored starting position (from NewGame or JSON)
    ImmutableArray<GameAction> Actions,          // the script to apply in order
    ImmutableArray<NamedCondition> Expect);      // conditions to check on the final state

public sealed record ScenarioResult(string Id, bool Passed, ImmutableArray<string> Failures);

public static ScenarioResult ScenarioRunner.Run(GameEngine engine, Scenario scenario);
```

`Run` applies the script from `scenario.Start`; **a rejected or faulted action stops the run and is itself
a failure** (with its index and code). If the script completes, each `NamedCondition` in `Expect` is
evaluated against the final state; any that does not hold is a failure. `Passed` is true only when the
script ran clean *and* every expectation held.

The intent is the **per-card test pattern**: a card and its scenario are authored together, so adding a
card means adding its behaviour *and* the position that proves it. (`NamedCondition` is the card-language
condition type from [03-authoring.md](03-authoring.md); `Scenario.Start` is a whole `GameState`, so a
scenario can set up any position without a patch language.)

### A worked scenario

From `SimulatorProofTests.TheScenarioRunnerRunsAScriptAndChecksExpectations`, over pig:

```csharp
var a = new PlayerId("a");
var start = engine.NewGame(new GameSetup(1, NoOptions));

// Script: 'a' takes a turn, then answers the chooseNumber that 'take' pauses on.
var afterTake = engine.Apply(start, new GameAction(a, "take", NoOptions));
var choose = engine.LegalActions(afterTake.State).First(x => x.Type == "choose");
var script = ImmutableArray.Create(new GameAction(a, "take", NoOptions), choose);

// Passing: the author invariants still hold after the script.
var passing = new Scenario("pig-opening", start, script, engine.Definition.Checks.Invariants);
Assert.True(ScenarioRunner.Run(engine, passing).Passed);

// A failing expectation (0 > 1 never holds) is reported by id.
var impossible = new NamedCondition("impossible", new CompareCond(CompareOp.Gt, new ConstExpr(0), new ConstExpr(1)));
var failed = ScenarioRunner.Run(engine, new Scenario("expect-fail", start, [], [impossible]));
Assert.False(failed.Passed);                       // Failures contains "impossible"

// A rejected action (wrong seat) stops the run and is itself a failure.
var wrongSeat = new Scenario("wrong-seat", start, [new GameAction(new PlayerId("b"), "take", NoOptions)], []);
Assert.False(ScenarioRunner.Run(engine, wrongSeat).Passed);
```

The three cases are the whole contract: a script that leaves expectations holding (**pass**), an
expectation that cannot hold (**fail, reported by id**), and an illegal scripted action (**fail, run
stopped**).

## 6. The balance feature

Balance analysis is **fuzzing that keeps the numbers**. It is the same loop as [§3](#3-fuzzing) — the same
per-game seeds, the same agents, the same invariant checks, the same parallel fan-out — with an observer
attached that records *how* each game went, aggregated into an interpretable report. The pipeline is two
steps: **collect** (`BalanceLab.Run → BalanceRun`), then **summarise** (`BalanceReport.Summarize →
BalanceReport`).

```csharp
// Step 1: play the games, collect one row each. Returns raw rows + coverage + retained repros.
public static BalanceRun BalanceLab.Run(
    GameEngine engine, BalanceOptions options, Func<PlayerId, IAgent>? agents = null);

// Step 2: aggregate the rows into the interpretable report.
public static BalanceReport BalanceReport.Summarize(BalanceRun run, GameDefinition def);
```

```csharp
public sealed record BalanceOptions(
    int Games,
    ulong Seed,
    SimOptions? Sim = null,                    // round-trip cadence; invariants + action cap are always on
    ImmutableArray<string>? OnlyMetrics = null, // restrict which declared metrics are computed
    bool KeepAllRecords = false,                // keep every game's record (default: only flagged)
    int MaxFlaggedRecords = 50,                 // retention cap on flagged reproductions
    int? MaxDegreeOfParallelism = null,         // null = one worker per core
    int? FlagScoreSpreadAbove = null,           // opt-in outlier flags (all default off)
    int? FlagActionsAbove = null,
    int? FlagActionsBelow = null);
```

> **This is the built shape, which differs from the design archive.** [08-simulation-and-balance.md](../engine-design/08-simulation-and-balance.md)
> sketched `BalanceLab.Run` returning a `BalanceReport` directly. As built, `Run` returns a **`BalanceRun`**
> (the raw per-game rows) and a separate **`BalanceReport.Summarize`** aggregates it — collection and
> aggregation are distinct steps (so the rows are reusable and the summary is a pure function of them). The
> design's `@totals` aggregate-expression sugar and `--agent` flag were **not** built (score spread is a
> built-in measure, not a declared metric; non-random agents are deferred). The outlier-threshold fields on
> `BalanceOptions` replace the design's deferred `checks.flags` block.

### What declared metrics are, and how they are measured

A game asks balance questions in its own nouns — "berries spent per game", "times a card was played",
"final city size". Those are **declared in the definition** under `checks.metrics`, in the same
expression/condition language the cards use. The declaration (`Metric` with `kind` tally/gauge/event, `per`
game/seat, `reduce`, and a `value` / `on` / `where`) and its static validation are
[03-authoring.md](03-authoring.md). This doc covers how a declared metric is **measured** at run time.

Each metric becomes a passive **collector** (internal) that reads the per-step state, the event stream and
the final result through the **engine's own `Evaluator`** — the card language is never re-implemented:

| Kind | How it is measured | Example |
| --- | --- | --- |
| **tally** | Evaluate `value` on the state after **each action**, fold the per-step values with `reduce` (`sum` / `max` / `min` / `last`). | "total berries spent" (sum); "peak hand size" (max). |
| **gauge** | Evaluate `value` **once, at game end**. The cheapest kind. | "final city size"; "leftover resources". |
| **event** | **Count** emissions of `on` whose payload matches `where`, reusing the engine's event-filter matcher. | "cards played" counts `cardPlayed`; a per-seat variant with `where: { player: $you }` counts only that seat's. |

A `per: seat` metric produces one value per seat, keyed `id:<seat>` (so asymmetries between seats show);
`per: game` produces one value keyed `id`. `OnlyMetrics`, when set, restricts the computed set.

**The where-retyping detail.** The definition parser leaves a bare string in an event filter's `Text`
field — `where: { player: "$you" }` stores the literal `"$you"` — because which reference kind is meant
depends on the event field's declared type, which the parser does not resolve (the same deferred
`FieldType`-resolution gap flagged in [00-overview.md](00-overview.md)). The frozen engine's matcher would
then compare the event's seat id to the literal string `"$you"` and never match. So the **event collector
retypes `where` against the event's declared field types first** — a `player` field's `"$you"` becomes a
`PlayerRef`, a `zone` field's a `ZoneRef`, an `entity` field's a `Target` — and the engine's own matcher
then resolves `$you` to the seat. This makes a per-seat `{ player: $you }` metric work as intended, and it
is **out-of-core** (no engine change; engine events, which have no declared payload schema, are matched as
written).

### Built-in measures (no declaration)

Engine-general numbers are computed by the harness directly, with no per-game configuration:

- **Win rate per seat**, each with a **Wilson 95% confidence interval** (well-behaved near 0 and 1), plus
  the **draw rate**. Seat advantage is the headline balance number.
- **Length** — turns and actions as **distributions** (mean / p50 / p95 / min / max), not just means; a
  bimodal or long-tailed shape is itself a flag.
- **Score** — the totals distribution, plus **score composition**: each scoring line's mean per seat and
  its **share of all points**. A category near 0% is dead weight; one near 100% dominates the design.
- **Coverage** — node hits summed across all games, rolled up to **nodes never reached** and **cards never
  reached** (a card is dead when *every* one of its effect nodes went unreached). This is the "dead
  content" signal.

### Reading the report

```csharp
public sealed record BalanceReport(
    string DefinitionHash, string AgentDescription, int Games, ulong Seed,
    Integrity Integrity,              // faults + invariant breaks, with reproductions
    OutcomeSummary Outcomes,          // per-seat win rate + Wilson interval, draw rate
    LengthSummary Length,             // turns & actions distributions
    ScoreSummary Score,               // totals distribution + per-line composition
    ImmutableArray<MetricSummary> Metrics,   // one per declared-metric key
    CoverageSummary Coverage,         // nodes/cards never reached under this agent
    ImmutableArray<FlaggedGame> Flagged);    // retained outlier reproductions
```

| Section | What it tells a designer |
| --- | --- |
| **Integrity** | The non-negotiable layer: counts of faulted and invariant-broken games, each with a retained `GameRecord` repro. **A non-empty Integrity section is a CI-gating failure** (`Integrity.IsClean == false` → CLI exit 1). A game that *crashes* is the most severe balance flaw there is. |
| **Outcomes** | Win rate per seat with its interval, and draw rate. *"Seat a wins 62% [61, 63]"* is first-seat advantage (or a broken mirror), real and quantified. |
| **Length** | How long games run, as a distribution. Instant games or games that never progress show here. |
| **Score** | Where points come from (composition). A subsystem contributing ~0% across thousands of games is dead weight under this agent. |
| **Metrics** | Each declared metric summarised (mean / p50 / p95 / min / max / total); per-seat metrics split by seat. |
| **Coverage** | The cards and effect branches random play never exercised — dead content, or content needing skilled setup (read with the caveat below). |
| **Flagged** | Retained outlier reproductions (opt-in; see below), each with a one-line reason and its seed/index for a jump straight to `replay`. |

`BalanceReport` carries **no wall-clock timing**, so two same-seed runs produce a **byte-identical**
`ToJson()` — the canonical machine product. `ToText(gameId)` renders the CLI summary. (The CLI prints mean
game time as a *separate* line, outside the report.)

**Opt-in outlier flagging.** Beyond integrity failures (always retained), a *clean* game can be retained
as a reproduction when it crosses a threshold set in `BalanceOptions` — `FlagScoreSpreadAbove` (a blowout),
`FlagActionsAbove` / `FlagActionsBelow` (too long / too short). All default off, so a plain run keeps only
integrity failures. `OutlierFlaggingRetainsGamesThatCrossAnOptInThreshold` ([BalanceReportTests.cs](../../tests/TabletopEngine.Testing.Tests/BalanceReportTests.cs))
flags pig blowouts with `FlagScoreSpreadAbove: 20` while Integrity stays clean.

### The honest caveat — structural balance, not skilled balance

**Uniform-random play measures reachability and structural balance, not skilled-play balance.** It is
strong at finding *logic flaws* — runaway leaders, seat advantage, dead content, degenerate loops, games
that end too fast or never progress — and weak at *fine cost-tuning*: a card broken in expert hands can
look fine to a coin-flipping agent, and a weak-but-fair card can look dead because random play never sets
it up. Therefore **every metric is reported "under `<agent>`"** (the report carries `AgentDescription`,
e.g. `"uniform-random v1"`), never "this card is weak" full stop. Sharpening the cost-tuning signal is
what non-random agents ([§1](#1-the-agent-interface), deferred) are for.

**The performance reality — budget for it.** Balance runs are correctness fuzzing plus negligible observer
overhead, so cost tracks the game's `Apply` cost, which varies hugely by game:

| Game | ~ms / game | ~actions / game |
| --- | --- | --- |
| pig | ~1.6 | tens |
| crazy-eights | ~12.8 | tens |
| harmonies | ~24 | tens |
| **everdell-duo** | **~330–535** | **~173** |

Everdell is the expensive case: ~330 ms/game for the correctness fuzz, ~336 ms/game wall (≈535 ms CPU) for
the 10,000-game balance run, at ~173 actions/game. The hot path is the **brute-force cost solver** —
`canPay` runs for every `playCard` candidate during `LegalActions`. **Budget a full Everdell balance pass
at roughly ⅓–½ second per game** (≈10,000 games ≈ 55 min single-core, ~5–9 min across 8–10 cores), or
profile the cost solver first. A quick draft and a pre-commit gate want different game counts.

### Worked example — reading the Everdell headline numbers

`balance games/everdell-duo --games 10000 --seed 1` runs **clean** (Integrity empty, exit 0):

- **Seat win rate (the headline):** hare (first seat) **51.2% [50.2, 52.1]**, tortoise **48.8% [47.8,
  49.8]**, 1 draw — a **small but real, quantified first-seat edge** under random play. The interval
  excludes 50%, so it is a signal, not noise.
- **Length:** mean **173 actions** (p50 174, p95 207, range 97–262); turns constant at 48.
- **Score composition (where points come from):** cards **46.8%**, events **32.4%**, tokens **16.2%**,
  prosperity **4.6%** — **prosperity is near-dead weight** under random play, a concrete balance flag to
  investigate (is the subsystem too hard to reach, or just unreachable by a random agent?).
- **Dead content:** 554 / 566 nodes reached; **2 fully-dead cards** (`gazette`, `skyBridge`) and 12
  unreached nodes — the rarely-fired trigger branches, rolled up automatically. (Read with the caveat: a
  dead card under random play may just need setup.)
- **Metric cross-check:** the `cardsPlayedBySeat` event metric and the `finalCitySize` gauge agree per
  seat (hare 37,852 / tortoise 38,347), confirming the two collectors measure the same reality.

The committed regression form keeps a 1,000-game sample: `BalanceTests.BalanceRunsRecordEveryGameWithNoAddedFaults`
([BalanceTests.cs](../../tests/EverdellDuo.Tests/BalanceTests.cs)) asserts every row is `Ok`, nothing is
flagged, both seats win some games, and every row carries its declared metrics (`cardsPlayed`,
`workersPlaced`, `finalCitySize:hare`, `leftoverResources:tortoise`).

### The run row and the raw run

For code that wants the rows rather than the summary, `BalanceRun.Outcomes` is one `GameOutcome` per game
(sorted by index, so identical regardless of fan-out):

```csharp
public enum OutcomeStatus { Ok, Faulted, InvariantBroken }

public sealed record GameOutcome(
    int Index, ulong Seed,
    ImmutableArray<PlayerId> Winners, PlayerId? WinnerSeat,       // empty / null on a draw
    ImmutableSortedDictionary<PlayerId, int> Totals,
    ImmutableSortedDictionary<PlayerId, ImmutableSortedDictionary<string, int>> ScoreLines,
    int Turns, int Actions, string EndPhase,
    OutcomeStatus Status, string? FailureCode,
    ImmutableSortedDictionary<string, long> Metrics);            // declared-metric id (or id:<seat>) -> value
```

The determinism guarantees match the fuzzer's: `SerialRunEqualsParallelRunExceptTiming` and
`CollectedMetricsMatchAHandComputationForADeterministicFixture` ([BalanceLabTests.cs](../../tests/TabletopEngine.Testing.Tests/BalanceLabTests.cs))
prove parallel == serial over 400 varied games and that the collectors match a hand computation on a
forced fixture (a 5-action game where `scores` = 5, `scoresBySeat:a` = 3, `peakScore:b` = 2, and so on).

## 7. The CLI

`TabletopEngine.Cli` is the simplest driver of everything above — a thin text front end, and the worked
example of how to call the libraries (its `Program.cs` is ~340 lines). Usage:

```text
tabletop <command> <gamePath> [options]
```

| Command | Flags | What it does / prints | Wraps |
| --- | --- | --- | --- |
| **validate** | — | Reads the folder, prints any diagnostics, loads it. On success: `OK: '<id>' validates — N action(s), M entity def(s), hash <12>…`. | `DefinitionJson.ReadDefinitionFolder` + `GameEngine.Load` ([03](03-authoring.md)) |
| **simulate** | `--games N` (1000), `--seed S` (1), `--jobs J` (0=all cores), `--roundtrip N` (0) | Fuzzes `N` games; prints mean game time vs goal, worst action step/trigger counts, nodes-unreached count (+ up to 20 paths), then `failures: none — clean` or the list. | `Simulator.Fuzz` ([§3](#3-fuzzing)) |
| **balance** | `--games N` (1000), `--seed S` (1), `--jobs J` (0), `--only ids` (comma-separated metric ids), `--out report.json`, `--keep-all` | Runs the balance pipeline; prints the text report (Integrity → Outcomes → Length → Score → Metrics → Coverage → Flagged) and the mean game time; writes `ToJson()` with `--out`. | `BalanceLab.Run` + `BalanceReport.Summarize` ([§6](#6-the-balance-feature)) |
| **replay** | *(positional)* `<recordPath>` | Replays a saved record; warns on a definition-hash mismatch; prints `diverged at action <at> of <n>` or `replayed <n> action(s); final state hash <12>…`. | `GameJson.ReadRecord` + `Replayer.Replay` ([§4](#4-replay)) |
| **play** | `--seed S` (1), `--out recordPath` | Seeded random auto-play; prints each action via `Describe`, then the result; writes the `GameRecord` with `--out`. (Not an interactive loop — enough for transcripts and golden-master recording.) | `NewGame` / `LegalActions` / `Apply` / `Describe` loop ([02](02-play.md)) |

### Exit codes

The three codes are the whole CI contract:

| Code | Meaning |
| --- | --- |
| **0** | Success — validated, clean fuzz, clean balance (`Integrity.IsClean`), or a clean replay. |
| **1** | A **CI-gating failure**: invalid definition, a fuzz failure, a non-clean balance Integrity section, a replay divergence — or any uncaught exception (`error: <message>`). |
| **2** | A **usage error**: no command, an unknown command, or a missing required argument (prints the usage block). |

So both `simulate` and `balance` **gate in CI exactly the same way**: non-zero exit on the kind of failure
that must block a merge.

### The mapping for the MCP designer

The CLI is the **model for the MCP tool surface** — each command is one library call sequence an MCP tool
would expose, and `Program.cs` is the reference wiring. A `TabletopEngine.Mcp` server attaches the same
way the CLI does: reference `Testing` (and `Core`), wrap the same calls, and hand back the same results.
The one-to-one mapping:

| MCP tool (suggested) | Library call(s) | Machine-readable product |
| --- | --- | --- |
| `validate_game` | `DefinitionJson.ReadDefinitionFolder` → `GameEngine.Load` | `ValidationReport` (diagnostics with codes + paths) |
| `fuzz_game` | `Simulator.Fuzz` | `FuzzReport` (failures as replayable `GameRecord`s) |
| `balance_game` | `BalanceLab.Run` → `BalanceReport.Summarize` → `ToJson()` | `BalanceReport` JSON (timing-free, deterministic) |
| `replay_record` | `GameJson.ReadRecord` → `Replayer.Replay` | `ReplayResult` (`DivergedAt`, final hash) |
| `scenario_test` | `ScenarioRunner.Run` | `ScenarioResult` (pass + failures by id) |
| `play_move` / `list_moves` / `view_state` | `GameEngine.LegalActions` / `Apply` / `View` ([02](02-play.md)) | `GameAction` list, `ApplyResult`, `PlayerView` |

The design-collaborator ("Job B") loop is: **validate** a draft (structural errors), **fuzz** it
(correctness + dead content), **scenario-test** the cards the author is editing, and **balance** it for the
structural signal — each call already returns a structured, deterministic, replayable result, so the agent
narrates findings rather than parsing prose. `BalanceReport.ToJson()` and `GameJson.WriteRecord` /
`ReadRecord` are the stable machine surfaces to build on; the text renderings are for humans.

## Known gaps / caveats

- **`checks.expect` is still not evaluated anywhere.** The static deck-math assertions parse and
  round-trip, but **nothing in `src/` evaluates them** — not `Validate`, not `Load`, not the engine (see
  [03-authoring.md](03-authoring.md)). Deck math is instead enforced **dynamically**: the fuzz
  **entity-conservation** invariant (table row 4) and author **`checks.invariants`** (row 7) catch a
  broken component count across thousands of games. So "52 cards are conserved" *is* checked at run time;
  it is simply not asserted statically.
- **Non-random agents (greedy / heuristic) are unbuilt** — the "slice 16" item. Only `RandomAgent` exists;
  `Simulator.*` and `BalanceLab.Run` accept a custom `IAgent` factory, but a supplied factory is not
  re-seeded per game the way the default agents are, and there is no agent library. This is the direct
  cause of the [§6](#6-the-balance-feature) caveat: today's balance numbers are **structural**, not
  skilled-play.
- **Random-play balance cannot judge skilled play.** Restated because it bounds every balance metric: read
  "dead card" and "near-dead subsystem" as "under uniform-random play", not as verdicts.
- **A board-scoring game cannot yet express some scorings** (the spatial-extension gaps). Four spatial
  reductions have landed as gated vocabulary changes — `spread` (with `$it` as a seed), `components`,
  `diameter`, `pattern` — and carry Harmonies' Buildings, Fields, Islands, River and a sample Animal
  habitat, each cross-checked against an independent reference across 48 seats
  ([Harmonies.Tests/GateTests.cs](../../tests/Harmonies.Tests/GateTests.cs),
  `SpatialScoresMatchIndependentReferences`). **Still unexpressible:** **token-stacking height scoring**
  (Trees/Mountains tiers — authorable via existing host-stacking, *not* an engine gap, omitted only to
  keep the gate's flat placement dead-end-free) and the reserved **Layer-2 `wouldHold` look-ahead**
  (deliberately gated on chess/Go — it would breach the "legality never builds a trial state" invariant).
  Detail in [09-spatial-extension.md](../engine-design/09-spatial-extension.md) and the Harmonies entries
  of [build-log.md](../build-log.md).
- **The collectors (`ICollector`, `TallyCollector`, …) are internal**, not public surface. The public
  metric surface is the `checks.metrics` **declaration** ([03-authoring.md](03-authoring.md)) and the
  `MetricSummary` **output** here; a client never implements a collector.
- **Out of scope for this doc** (covered elsewhere): the definition file format, the op vocabulary and the
  `checks.metrics` declaration/validation are [03-authoring.md](03-authoring.md); the play loop and the
  action/decision/apply model are [02-play.md](02-play.md); the exact field-by-field shapes of every
  record named here (`GameRecord`, `ReplayResult`, `ApplyResult`, `GameResult`/`ScoreSheet`,
  `NamedCondition`, …) are [01-api.md](01-api.md).

## Source files

Verified against:

- `src/TabletopEngine.Testing/Agents.cs` (`IAgent`, `RandomAgent`)
- `src/TabletopEngine.Testing/Simulator.cs` (`Simulator.Play` / `Fuzz` / `RandomAgents`, `SimOptions`, `FuzzOptions`, `FuzzReport`, the per-game seed derivation and agent build)
- `src/TabletopEngine.Testing/InvariantChecker.cs` (the invariant table, rows 1–7)
- `src/TabletopEngine.Testing/Replayer.cs` (`Replayer.Replay`)
- `src/TabletopEngine.Testing/ScenarioRunner.cs` (`Scenario`, `ScenarioResult`, `ScenarioRunner.Run`)
- `src/TabletopEngine.Testing/BalanceLab.cs` (`BalanceOptions`, `GameOutcome`, `OutcomeStatus`, `FlaggedGame`, `BalanceCoverage`, `BalanceRun`, `BalanceLab.Run`, outlier flagging)
- `src/TabletopEngine.Testing/BalanceReport.cs` (`BalanceReport.Summarize` / `ToJson` / `ToText`, `Integrity`, the summaries, `Stats.Wilson` / `Dist`)
- `src/TabletopEngine.Testing/Collectors.cs` (`ICollector`, the tally/gauge/event collectors, `MetricCollectors.Build` and the `where`-retyping)
- `src/TabletopEngine.Cli/Program.cs` (the five commands, flags, stdout and exit codes 0/1/2)
- `tests/TabletopEngine.Testing.Tests/{SimulatorProofTests,BalanceLabTests,BalanceReportTests}.cs` (the fuzz/replay/scenario and balance proofs quoted here)
- `tests/EverdellDuo.Tests/{FuzzTests,GoldenMasterTests,BalanceTests}.cs` (the real-game fuzz, golden master and balance regressions)
- `tests/CrazyEights.Tests/GateTests.cs`, `tests/Harmonies.Tests/GateTests.cs` (second-game fuzz; the spatial cross-check)
- `docs/build-log.md` (slices 9–15 and the Harmonies/gate entries — the headline numbers and performance reality)
- `docs/engine-design/08-simulation-and-balance.md` (design archive — superseded where the built pipeline differs, flagged inline)
