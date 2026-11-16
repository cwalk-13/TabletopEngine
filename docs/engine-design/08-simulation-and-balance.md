# Simulation and balance analysis

Nov 16, 2026 · @Cha

A feature spec for **mass automated playtesting**: run thousands of games in
seconds, record structured per-game metrics, and aggregate them into a report
that surfaces balance problems and logic flaws. This is the concrete form of
the "semantic / dynamic analysis" that the domain model and build brief
deferred out of the static check.

This doc is **additive**. It does not change the engine design in
`01-design.md` through `06-core-loop.md`, and it changes `07-build-order.md`
only by appending slices after the engine is frozen. Where this doc and those
tabs ever disagree about the engine, those tabs win. The last section says
exactly where this work inserts.

## Why the design already supports it

Nothing here needs a new engine capability. Three properties already specified
carry the whole feature:

1. **`Apply` is pure and `GameEngine` holds no game state** (`01-design.md`,
   Public surface and Invariants). Pure + stateless ⇒ games are independent ⇒
   fuzzing "spreads across cores with no extra design" — the design already
   says this (`01-design.md`, Fuzz playthroughs). Thousands of games in a few
   seconds is a throughput claim, not an architecture change: the design
   targets 10–20 ms for a full single-threaded random game, so a few thousand
   games across 8 cores is well under a second of wall time.

2. **`Simulator.Fuzz` already plays thousands of seeded random games** and
   returns a `FuzzReport` (`01-design.md`, Testability). Today its payload is
   *correctness* invariants (counters in bounds, conservation, no dead ends,
   termination, no faults). Balance analysis is the **same loop** carrying a
   richer payload: alongside "did anything break?", record "who won, by how
   much, how long, what got used." We are adding a recording-and-aggregation
   layer to an existing simulator, not writing a new one.

3. **Every game already yields a `GameRecord` and a full `GameResult`.**
   `EndGame` computes a `ScoreSheet` per seat that already breaks the total
   into its line items (`06-core-loop.md`, `EndGame`; `04-definition-schema.md`,
   `scoring`). The richest balance signal — *how* a player scored, not just the
   final number — is already produced. We only need to capture it across runs
   instead of discarding it, and the seed + action log make any flagged game a
   deterministic, replayable reproduction.

So the feature is plausible and the design is set up for it. What is missing is
purely a `TabletopEngine.Testing` concern plus CLI surface. **No change to
`TabletopEngine.Core` or `TabletopEngine.Definitions`.** That is what keeps the
anti-drift boundary intact: balance analysis is engine-general, and measuring
Everdell's balance must not put anything Everdell-shaped into `src/`.

## What random-play balance can and cannot tell you

State this up front, because it bounds every metric below.

A uniform-random agent measures **reachability and structural** balance, not
**skilled-play** balance. It is strong at exactly the thing asked for — finding
*logic flaws* — and weak at fine cost-tuning.

**It finds reliably:** runaway-leader dynamics and score blowouts; first-player
(first-seat) advantage; dead content (cards, actions, spaces, branches that
random play never reaches — the node-coverage data already in the fuzz report);
degenerate loops and fault hotspots; games that end too fast or never progress;
resource starvation or flooding; a win condition that is trivially forced or
practically unreachable.

**It cannot judge:** whether a card's cost is correctly tuned for an expert; a
combo that only matters when deliberately assembled; the real skill ceiling.
A card broken in expert hands can look fine to a coin-flipping agent, and a
card that is weak-but-fair can look dead because random play never sets it up.

Two consequences shape the spec:

- The agent is **pluggable** (`IAgent` already exists, `01-design.md`
  Testability). Random play is the default and the baseline. A greedy agent and
  a heuristic/weighted agent come later and sharpen the cost-tuning signal. The
  balance harness must not assume the agent is random.
- The report **labels every metric with the agent that produced it**, and the
  prose framing is "under random play" — never "this card is weak" full stop.

## Design principles

- **Additive and out-of-core.** Everything lives in `TabletopEngine.Testing`
  and `TabletopEngine.Cli`. The engine is untouched and stays frozen from the
  end of its slice 9.
- **Metrics are mostly data, like everything else game-specific.** Balance
  questions are game-specific ("berries spent per game", "times Judge was
  played"), so the game-specific ones are *declared in the definition*, in the
  same expression/condition language as cards — extending the existing
  `checks` section. The engine-general metrics (win rates, seat advantage, game
  length, score spread, node coverage) are computed by the harness with no
  per-game configuration. **No metric is hardcoded in `src/`.**
- **Determinism is preserved.** A balance run is seeded. The agent's RNG is
  separate from the game RNG (already true for the fuzz agent). Re-running with
  the same master seed and agent reproduces the same aggregate, and any flagged
  game replays byte-for-byte via its `GameRecord`.
- **Observation is passive.** Metric collection reads `GameState`,
  `GameResult`, and the `GameEvent` stream that `Apply` already returns. It
  never influences play and never calls back into the engine with new actions.
- **Interpretable output is the deliverable.** A pile of 10,000 records is not
  an answer. The report is the product: a few headline health checks, then
  per-dimension breakdowns, with the flagged reproductions attached.

## Architecture

One new public entry point in `TabletopEngine.Testing`, beside `Simulator` and
`Replayer`:

```csharp
namespace TabletopEngine.Testing;

public static class BalanceLab
{
    // Run `games` seeded playthroughs, collect metrics, aggregate, and return a report.
    public static BalanceReport Run(
        GameEngine engine,
        BalanceOptions options,
        Func<PlayerId, IAgent>? agents = null);   // default: the uniform random agent, one per seat
}

public sealed record BalanceOptions(
    int Games,
    ulong Seed,                                    // master seed; per-game seeds derive from it
    SimOptions? Sim = null,                        // reuses the existing fuzz invariant checks + action cap
    ImmutableArray<string>? OnlyMetrics = null,    // metric ids to compute; null = all declared + all built-in
    bool KeepAllRecords = false,                   // false: keep only flagged games' records (memory)
    int MaxFlaggedRecords = 50,                    // cap on retained reproductions
    int? MaxDegreeOfParallelism = null);           // null = Environment.ProcessorCount
```

### The run loop

`BalanceLab.Run` is `Simulator.Fuzz` with an observer attached. Per game:

1. Derive a per-game seed from the master seed and game index (so games are
   independent and the whole run is reproducible, and a single game can be
   re-run in isolation from its index).
2. Play to completion with the supplied agents, exactly as `Fuzz` does —
   including every existing correctness invariant from `SimOptions`. A
   correctness failure is still a first-class failure: it is recorded with its
   `GameRecord` and also surfaced in the balance report's "integrity" section,
   because a game that *crashes* is the most severe balance/logic flaw of all.
3. While playing, feed each `ApplyResult` (its `GameState` and `Events`) to the
   active **collectors**. At game end, feed the `GameResult`.
4. Emit one `GameOutcome` row (small, flat, serializable): seats' totals and
   score-line breakdowns, winner(s), seat of winner, number of turns/actions,
   ending phase, fault/invariant status, and the values of all declared metrics
   for this game.
5. Retain the `GameRecord` only if the game was flagged (faulted, broke an
   invariant, or hit an outlier threshold), up to `MaxFlaggedRecords` — unless
   `KeepAllRecords` is set. This keeps a 10,000-game run's memory flat.

Rows accumulate into a thread-safe sink; parallelism is `Parallel.For` over
game indices with a partitioner, since games share nothing. Aggregation runs
once at the end over the collected rows.

```csharp
public sealed record GameOutcome(
    int Index,
    ulong Seed,
    ImmutableArray<PlayerId> Winners,              // empty = draw
    PlayerId? WinnerSeat,                           // null on draw
    ImmutableSortedDictionary<PlayerId, int> Totals,
    ImmutableSortedDictionary<PlayerId, ImmutableSortedDictionary<string,int>> ScoreLines,
    int Turns,
    int Actions,
    string EndPhase,
    OutcomeStatus Status,                          // Ok | Faulted | InvariantBroken
    string? FailureCode,                           // fault code or invariant id, when not Ok
    ImmutableSortedDictionary<string, long> Metrics); // declared-metric id -> value, this game

public enum OutcomeStatus { Ok, Faulted, InvariantBroken }
```

### Collectors

A collector is the observer that turns a game into numbers. Two kinds:

- **Built-in collectors** (engine-general, no configuration): outcome/winner,
  seat, length, score totals and per-line breakdown, and **node coverage**
  (the machine already counts executions per effect node for the fuzz report —
  the balance harness aggregates those counts across all games, which is what
  turns "nodes never reached" into "dead content" per card).

- **Declared-metric collectors** (game-specific, from the definition). See
  below. Each evaluates a definition-supplied expression/condition against the
  per-game state or event stream and contributes one integer per game.

```csharp
internal interface ICollector
{
    void OnStep(GameState state, ImmutableArray<GameEvent> events);
    void OnEnd(GameState state, GameResult result);
    long Value { get; }         // the game's contribution to this metric
}
```

Collectors are cheap and allocation-light; one set is created per game (per
thread) and discarded after producing its row.

## Declaring game-specific metrics (`checks.metrics`)

Balance questions that mention the game's own nouns are authored in the
definition, in the language cards already use. This extends the existing
`checks` section (`04-definition-schema.md`), which already holds static
`expect` assertions and dynamic `invariants`. Metrics are a third list:

| Field | Type | Notes |
| --- | --- | --- |
| `metrics` | array of Metric | Optional. Game-specific balance measurements. |

### Metric

| Field | Type | Required | Notes |
| --- | --- | --- | --- |
| `id` | string | Yes | Stable id; the report and `GameOutcome.Metrics` key on it. |
| `kind` | `tally`, `gauge`, `event` | Yes | How it accumulates over a game (below). |
| `value` | Expression | With `tally`/`gauge` | Evaluated in the per-metric scope below. |
| `on` | event name | With `event` | An engine or declared event to count. |
| `where` | payload match | No (`event` only) | Same shape as a trigger's `where`; filters which emissions count. |
| `per` | `game`, `seat` | No | Default `game`. `seat` produces one value per seat (id suffixed `:<seat>`). |
| `reduce` | `sum`, `max`, `min`, `last` | With `tally`/`gauge` | How per-step values fold into the game's value. Default `sum` for `tally`, `last` for `gauge`. |

The three kinds cover the cases without inventing new evaluation machinery:

- **`tally`** — evaluate `value` after each action and fold with `reduce`.
  "Total berries spent" is a tally that sums a per-step delta; "peak hand size"
  is a tally with `reduce: max`.
- **`gauge`** — evaluate `value` at game end only (`reduce: last`). "Final city
  size", "leftover resources". Cheapest; one evaluation per game.
- **`event`** — count emissions of `on` whose payload matches `where`. "Times a
  card was played" counts `cardPlayed`; "worker placements on the opponent's
  city" counts `workerPlaced` with a `where` on the space. This reuses the
  event bus the engine already emits through, so it needs no new hook.

**Scope available to `value`/`where`.** `game` (global counters), and for
`per: seat` metrics, `$you` bound to the seat. For `event` metrics, the payload
is bound as `$event.*`, exactly as in triggers. No `$this` — metrics are not
attached to an entity. Validation (static) checks every metric: known `kind`,
`on` is a declared/engine event, `where` fields exist on that event's payload,
and `value`/`where` reference only counters, props and selectors that exist —
the same reference checks cards already get, so a typo in a metric is a
definition error, not a silent zero.

### Example (Everdell Duo)

```json
{ "checks": {
    "metrics": [
      { "id": "cardsPlayed",      "kind": "event", "on": "cardPlayed" },
      { "id": "cardsPlayedBySeat","kind": "event", "on": "cardPlayed",
        "where": { "player": "$you" }, "per": "seat" },
      { "id": "workersPlaced",    "kind": "event", "on": "workerPlaced" },
      { "id": "finalCitySize",    "kind": "gauge", "per": "seat",
        "value": { "count": { "zone": "city:$you" } } },
      { "id": "leftoverResources","kind": "gauge", "per": "seat",
        "value": { "add": [ { "counter": "twig",  "of": "$you" },
                            { "counter": "resin", "of": "$you" },
                            { "counter": "pebble","of": "$you" },
                            { "counter": "berry", "of": "$you" } ] } },
      { "id": "pointSpread",      "kind": "gauge",
        "value": { "sub": [ { "max": ["@totals"] }, { "min": ["@totals"] } ] } }
    ] } }
```

(`@totals` denotes the final score totals; if we prefer not to add that sugar,
`pointSpread` is computed by a built-in collector instead — score spread is
engine-general anyway. Noted as an open call below.)

Everything else a balance report shows for Everdell — win rate by seat, game
length, score-line composition, which cards never got played — is **built-in**
and needs no entries here.

## The report

`BalanceReport` is the product. It serializes to JSON (for tooling and the
future UI) and renders to a readable text/markdown summary (for the CLI now).

```csharp
public sealed record BalanceReport(
    string DefinitionHash,
    string AgentDescription,                       // e.g. "uniform-random v1"
    int Games,
    ulong Seed,
    Integrity Integrity,                           // faults + invariant breaks, with reproductions
    OutcomeSummary Outcomes,                        // win/draw/seat rates with intervals
    LengthSummary Length,                           // turns & actions: mean, p50, p95, min, max
    ScoreSummary Score,                             // totals distribution + per-line composition
    ImmutableArray<MetricSummary> Metrics,          // one per declared metric (per-seat split out)
    CoverageSummary Coverage,                        // nodes/cards never reached under this agent
    ImmutableArray<FlaggedGame> Flagged);           // retained records + why each was flagged

public sealed record MetricSummary(
    string Id, string Kind, string Per,
    double Mean, long P50, long P95, long Min, long Max, long Total);

public sealed record FlaggedGame(string Reason, GameRecord Record, int Index, ulong Seed);
```

What each section is for:

- **Integrity** — the non-negotiable layer. Any `Faulted` or `InvariantBroken`
  game is a logic flaw; this section leads the report and fails the run (CLI
  exit code) if non-empty. Each carries its `GameRecord`, so `replay` reproduces
  the exact failure. This is the "finding game logic flaws" ask in its strongest
  form.
- **Outcomes** — win rate per seat with a confidence interval, and draw rate.
  **Seat advantage is the headline balance number**: if seat A wins 62% of
  10,000 random games, first-seat advantage (or a broken mirror) is real and
  quantified. Intervals come from the sample size, so the report says how sure
  it is.
- **Length** — turns and actions as a distribution, not just a mean. A bimodal
  or long-tailed length distribution is itself a flag (some games resolve
  instantly, some never progress).
- **Score** — totals distribution and, from the `ScoreLine` breakdown, **where
  points come from**. If 80% of every score is one category, that category
  dominates the design; if an Event/bonus category contributes ~0 across 10,000
  games, that subsystem is dead weight under random play.
- **Metrics** — each declared metric summarized (mean, median, p95, range,
  total), per-seat metrics split by seat so asymmetries show.
- **Coverage** — the cards, actions, spaces and effect branches that random
  play never exercised. Directly actionable: dead content, or content that
  needs skilled setup (cross-referenced with the agent caveat).
- **Flagged** — the retained reproductions, each with a one-line reason and its
  seed/index so the author can jump straight to `replay`.

### Flagging (outliers, not just failures)

Beyond faults/invariants, a game is flagged when it crosses a threshold that
signals a likely flaw: score spread above a bound, length below/above bounds, a
seat win-rate streak, a metric far outside its run-wide distribution. Thresholds
have sane engine-general defaults and are overridable in `BalanceOptions`
(kept simple in v1; a per-definition threshold block is a later option). The cap
`MaxFlaggedRecords` bounds retention; the counts are still exact in the summary
even when records past the cap are not kept.

## CLI surface

One new command in `TabletopEngine.Cli`, beside `validate | simulate | replay |
play`:

```
tabletop balance games/everdell-duo --games 10000 --seed 1 \
    [--agent random] [--only cardsPlayed,pointSpread] \
    [--out report.json] [--keep-all] [--jobs 8]
```

- Prints the readable report to stdout; writes the JSON report with `--out`.
- Exit code is non-zero if Integrity is non-empty (a faulted/invariant-broken
  game), so balance runs gate in CI the same way `simulate` does.
- `simulate` stays as-is (correctness fuzzing). `balance` is the superset that
  also records and aggregates; internally they share the run loop.

## Testing the balance feature itself

The harness is code, so it gets the same treatment as the engine:

- **Determinism of the aggregate.** The same engine, master seed, agent and
  game count produce an identical `BalanceReport` (modulo wall-clock timing
  fields, which are excluded from equality). Run it twice in a test and compare.
- **Parallel == serial.** The report with `MaxDegreeOfParallelism = 1` equals
  the report with it unset. This proves the parallel fan-out introduces no
  order dependence — the determinism rules make this hold, and the test guards
  it.
- **Known-outcome fixtures.** A deliberately seat-biased fixture game (e.g. a
  first-mover-wins toy) must report that seat's win rate near 100% with a tight
  interval. A fixture with a planted dead card must report it in Coverage. A
  fixture that faults on a specific seed must surface in Integrity with a record
  that replays to the same fault.
- **Metric correctness.** For a tiny fixture, hand-compute "cards played" over a
  scripted game and assert the `event` metric matches; same for a `gauge` and a
  `tally` with each `reduce`.
- **Reproduction fidelity.** Every `FlaggedGame.Record` replays (via
  `Replayer`) to the state that triggered its flag. This is already guaranteed
  by the engine's replay invariant; the test asserts the harness wired it
  correctly.

These live in `TabletopEngine.Testing.Tests` (new) and, for the declared-metric
validation, in `TabletopEngine.Definitions.Tests` (metrics are part of the
definition and get static checks there).

## Where this inserts into the build order

The engine is feature-complete and frozen at the end of **slice 9**
(`07-build-order.md`). This feature is **new slices appended after the engine
work**, and they touch only `TabletopEngine.Testing`, `TabletopEngine.Cli`,
`TabletopEngine.Definitions` (metric validation only), the `checks.metrics`
data in `games/`, and test projects — never `src/Core`.

Build it **after slice 11** (Everdell fuzz + golden master), so there is a real,
validated game with real card data to measure, and the correctness fuzzer is
already proven. It sits logically beside slice 12 (anti-drift gate) and must
not disturb it: because the whole feature is out-of-core, it cannot, and the
existing source-scan check (no game identifier in `src/`) continues to guard
that the metric machinery stays game-general.

Proposed appended slices:

| # | Slice | What it adds | Proved by |
| --- | --- | --- | --- |
| 13 | Metric declaration + static validation | `checks.metrics` parsing in `TabletopEngine.Definitions`; the three metric kinds in the model; reference/scope validation. No runtime yet. | The Everdell metric examples parse and round-trip. A corpus of broken metrics (unknown kind, undeclared `on` event, `where` field absent, dangling counter in `value`) each yields its diagnostic at the right path. |
| 14 | Collectors + run loop | `ICollector`, the built-in collectors (outcome/seat/length/score/coverage), the declared-metric collectors, `GameOutcome`, and `BalanceLab.Run` over the existing fuzz loop with parallel fan-out. | For a fixture game, hand-computed metrics match. `MaxDegreeOfParallelism=1` equals the parallel report. 10,000 Everdell games produce rows with no added faults over slice 11. |
| 15 | Aggregation + report + CLI | `BalanceReport` and all summaries (intervals, percentiles, score composition, coverage rollup, flagging); JSON + text rendering; the `balance` CLI command and its CI exit code. | A seat-biased fixture reports ~100% for that seat; a planted dead card shows in Coverage; a faulting fixture surfaces in Integrity and its record replays to the same fault. Determinism-of-aggregate test green. `balance games/everdell-duo --games 10000` runs clean and reports seat win rates, length, score composition, and dead cards. |
| 16 | (optional) Non-random agents | A greedy agent and a weighted/heuristic agent behind `IAgent`; `--agent` selects. Sharpens the cost-tuning signal the random agent is weak at. | The same report under `--agent greedy` differs from random in the expected direction on a fixture where greedy play is known to change the outcome; all determinism/parallel tests still hold per agent. |

Slices 13–15 deliver the feature you described: thousands of runs in seconds,
recorded and aggregated into an interpretable report that surfaces logic flaws
and balance problems. Slice 16 is the honest follow-up that addresses the
random-agent limitation, and can be scheduled later without blocking the rest.

## Open calls for you

1. **`@totals` sugar vs. built-in score spread.** Score spread, max/min totals
   and seat deltas are engine-general, so I lean to computing them in a built-in
   collector and *not* adding `@totals`/aggregate-over-seats sugar to the
   expression language (keeps the card language unchanged). The example's
   `pointSpread` metric would then be built-in, not declared. Flip if you want
   score aggregates expressible in data too.
2. **Flagging thresholds in data.** v1 keeps outlier thresholds as
   `BalanceOptions` fields with engine-general defaults. A per-definition
   `checks.flags` block (author says "flag any game where spread > 25") is a
   natural later step. Build it in v1, or defer?
3. **Record retention default.** Default keeps only flagged records (flat memory
   on 10k+ runs) up to `MaxFlaggedRecords=50`. If you expect to always want the
   full set for offline analysis, I can default `KeepAllRecords` on for small
   runs (say < 1,000 games) and off above that. Current spec: always off unless
   asked.
4. **Agent roadmap priority.** Slice 16 (greedy/heuristic agents) is marked
   optional and after the core feature. If skilled-play balance matters to you
   sooner than I assumed, it moves up — but it does not change slices 13–15.
