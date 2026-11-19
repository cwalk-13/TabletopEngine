using System.Collections.Immutable;
using System.Diagnostics;
using TabletopEngine.Core;

namespace TabletopEngine.Testing;

/// <summary>Knobs for a balance run. <see cref="Sim"/> carries the fuzz round-trip cadence into each
/// game (the invariant checks and action cap are always on — integrity is non-negotiable).
/// <see cref="OnlyMetrics"/> restricts which declared metrics are computed; the built-in fields are
/// always collected. docs/engine-design/08-simulation-and-balance.md, "Architecture".</summary>
public sealed record BalanceOptions(
    int Games,
    ulong Seed,
    SimOptions? Sim = null,
    ImmutableArray<string>? OnlyMetrics = null,
    bool KeepAllRecords = false,
    int MaxFlaggedRecords = 50,
    int? MaxDegreeOfParallelism = null,
    int? FlagScoreSpreadAbove = null,            // flag (and retain) an OK game whose winner-loser spread exceeds this
    int? FlagActionsAbove = null,                // flag an OK game longer than this
    int? FlagActionsBelow = null);               // flag an OK game shorter than this

/// <summary>How a game ended, for the integrity layer. A faulted or invariant-broken game is a logic
/// flaw and is retained with its record. docs/engine-design/08-simulation-and-balance.md.</summary>
public enum OutcomeStatus { Ok, Faulted, InvariantBroken }

/// <summary>One game's row: small, flat and serializable. The built-in fields (winners, seat, length,
/// score totals and per-line breakdown) are engine-general and need no configuration;
/// <see cref="Metrics"/> holds the declared metrics keyed by id (or <c>id:&lt;seat&gt;</c>).
/// docs/engine-design/08-simulation-and-balance.md, "The run loop".</summary>
public sealed record GameOutcome(
    int Index,
    ulong Seed,
    ImmutableArray<PlayerId> Winners,
    PlayerId? WinnerSeat,
    ImmutableSortedDictionary<PlayerId, int> Totals,
    ImmutableSortedDictionary<PlayerId, ImmutableSortedDictionary<string, int>> ScoreLines,
    int Turns,
    int Actions,
    string EndPhase,
    OutcomeStatus Status,
    string? FailureCode,
    ImmutableSortedDictionary<string, long> Metrics);

/// <summary>A retained reproduction: a non-OK game's record, with a one-line reason and its
/// seed/index so an author can jump straight to <c>replay</c>.</summary>
public sealed record FlaggedGame(string Reason, GameRecord Record, int Index, ulong Seed);

/// <summary>The raw node-coverage aggregate: total executions per compiled node, summed across every
/// game, parallel to the node paths. Nodes with zero hits are dead content under this agent; the
/// summary/per-card rollup is slice 15. docs/engine-design/08, "Collectors" (node coverage).</summary>
public sealed record BalanceCoverage(ImmutableArray<string> NodePaths, ImmutableArray<int> Hits);

/// <summary>The product of a balance run: one <see cref="GameOutcome"/> row per game (sorted by index,
/// so identical regardless of fan-out), the retained flagged reproductions, the node-coverage
/// aggregate, and the run-wide instrumentation. Slice 15 aggregates this into the interpretable
/// <c>BalanceReport</c> (intervals, percentiles, score composition, coverage rollup, flagging) and
/// renders it. docs/engine-design/08-simulation-and-balance.md.</summary>
public sealed record BalanceRun(
    string DefinitionHash,
    string AgentDescription,
    int Games,
    ulong Seed,
    ImmutableArray<GameOutcome> Outcomes,
    ImmutableArray<FlaggedGame> Flagged,
    BalanceCoverage Coverage,
    int MaxStepsInOneAction,
    int MaxTriggersInOneAction,
    double MeanGameMs);

/// <summary>Mass automated playtesting: plays <see cref="BalanceOptions.Games"/> seeded games with the
/// pluggable agents, records structured per-game metrics through the collectors, and returns the rows.
/// It is <see cref="Simulator.Fuzz"/> with an observer attached — the same per-game seeds and agents,
/// the same correctness invariants, the same parallel fan-out — carrying a richer payload. Pure and
/// stateless; games are independent and fan out across cores. No change to the engine, which stays
/// frozen. docs/engine-design/08-simulation-and-balance.md.</summary>
public static class BalanceLab
{
    private static readonly ImmutableSortedDictionary<string, string> NoOptions =
        ImmutableSortedDictionary.Create<string, string>(StringComparer.Ordinal);

    private static readonly ImmutableSortedDictionary<int, string> NoCheckpoints =
        ImmutableSortedDictionary.Create<int, string>();

    private static readonly ImmutableSortedDictionary<string, long> EmptyMetrics =
        ImmutableSortedDictionary.Create<string, long>(StringComparer.Ordinal);

    private static readonly ImmutableSortedDictionary<PlayerId, int> EmptyTotals =
        ImmutableSortedDictionary.Create<PlayerId, int>();

    private static readonly ImmutableSortedDictionary<PlayerId, ImmutableSortedDictionary<string, int>> EmptyScoreLines =
        ImmutableSortedDictionary.Create<PlayerId, ImmutableSortedDictionary<string, int>>();

    /// <summary>Runs <paramref name="options"/>.Games seeded playthroughs, collects metrics, and returns
    /// the rows plus coverage and retained reproductions. <paramref name="agents"/> defaults to one
    /// uniform-random agent per seat, re-seeded per game exactly as <see cref="Simulator.Fuzz"/> does;
    /// a supplied factory is used as given (non-random agent selection is slice 16).</summary>
    public static BalanceRun Run(GameEngine engine, BalanceOptions options, Func<PlayerId, IAgent>? agents = null)
    {
        var compiled = engine.Compiled;
        var nodeCount = compiled.Nodes.Length;
        var parallelism = options.MaxDegreeOfParallelism is { } p && p > 0 ? p : Environment.ProcessorCount;
        var sim = options.Sim ?? new SimOptions();

        var totalHits = new int[nodeCount];
        var rows = new List<GameOutcome>(options.Games);
        var flagged = new List<FlaggedGame>();
        var gate = new object();
        var maxSteps = 0;
        var maxTriggers = 0;
        var totalTicks = 0L;

        Parallel.For(
            0,
            options.Games,
            new ParallelOptions { MaxDegreeOfParallelism = parallelism },
            () => new Worker(nodeCount),
            (index, _, worker) =>
            {
                PlayOne(engine, compiled, options, sim, agents, index, worker);
                return worker;
            },
            worker =>
            {
                lock (gate)
                {
                    var hits = worker.Trace.NodeHits!;
                    for (var n = 0; n < nodeCount; n++)
                    {
                        totalHits[n] += hits[n];
                    }

                    rows.AddRange(worker.Rows);
                    flagged.AddRange(worker.Flagged);
                    maxSteps = Math.Max(maxSteps, worker.Trace.MaxSteps);
                    maxTriggers = Math.Max(maxTriggers, worker.Trace.MaxTriggers);
                    totalTicks += worker.Ticks;
                }
            });

        rows.Sort((a, b) => a.Index.CompareTo(b.Index));          // deterministic regardless of fan-out
        flagged.Sort((a, b) => a.Index.CompareTo(b.Index));

        var retained = options.KeepAllRecords
            ? flagged
            : flagged.Take(Math.Max(0, options.MaxFlaggedRecords)).ToList();

        var nodePaths = ImmutableArray.CreateBuilder<string>(nodeCount);
        for (var n = 0; n < nodeCount; n++)
        {
            nodePaths.Add(compiled.Nodes[n].Path);
        }

        var meanMs = options.Games == 0 ? 0 : (double)totalTicks / options.Games / Stopwatch.Frequency * 1000.0;

        return new BalanceRun(
            engine.DefinitionHash,
            "uniform-random v1",
            options.Games,
            options.Seed,
            rows.ToImmutableArray(),
            retained.ToImmutableArray(),
            new BalanceCoverage(nodePaths.ToImmutable(), [.. totalHits]),
            maxSteps,
            maxTriggers,
            meanMs);
    }

    private static void PlayOne(GameEngine engine, CompiledGame compiled, BalanceOptions options, SimOptions sim, Func<PlayerId, IAgent>? suppliedAgents, int index, Worker worker)
    {
        var setup = new GameSetup(Simulator.DeriveGameSeed(options.Seed, index), NoOptions);
        var agents = suppliedAgents ?? Simulator.BuildAgents(engine, setup.Seed);
        var collectors = MetricCollectors.Build(compiled, options.OnlyMetrics);
        var stopwatch = Stopwatch.StartNew();

        GameState state;
        try
        {
            state = Machine.NewGame(compiled, setup, worker.Trace);
        }
        catch (EngineFaultException ex)
        {
            worker.Ticks += stopwatch.ElapsedTicks;
            var reason = $"setup faulted: {ex.Fault.Code}";
            worker.Rows.Add(new GameOutcome(
                index, setup.Seed, ImmutableArray<PlayerId>.Empty, null, EmptyTotals, EmptyScoreLines,
                0, 0, "", OutcomeStatus.Faulted, ex.Fault.Code.ToString(), MetricsOf(collectors)));
            worker.Flagged.Add(new FlaggedGame(reason, Record(engine, setup, ImmutableArray<GameAction>.Empty), index, setup.Seed));
            return;
        }

        var actions = ImmutableArray.CreateBuilder<GameAction>();
        var cap = engine.Limits.MaxActionsPerGame;
        var turns = 0;
        var status = OutcomeStatus.Ok;
        string? failureCode = null;

        while (state.Result is null)
        {
            if (actions.Count > cap)
            {
                (status, failureCode) = (OutcomeStatus.InvariantBroken, $"did not terminate within {cap} actions");
                break;
            }

            var decision = state.Decision ?? throw new InvalidOperationException("A live state has no decision.");
            var legal = engine.LegalActions(state);
            if (legal.IsEmpty)
            {
                (status, failureCode) = (OutcomeStatus.InvariantBroken, "dead end: a non-final state offered no legal action");
                break;
            }

            var before = state;
            var action = agents(decision.Player).Choose(engine.View(before, decision.Player), legal);
            actions.Add(action);

            var result = Machine.Apply(compiled, before, action, worker.Trace);
            var problems = InvariantChecker.Check(engine, before, action, result);
            if (!problems.IsEmpty || result.Status != ApplyStatus.Applied)
            {
                status = result.Status == ApplyStatus.Faulted ? OutcomeStatus.Faulted : OutcomeStatus.InvariantBroken;
                failureCode = result.Status switch
                {
                    ApplyStatus.Faulted => result.Fault!.Code.ToString(),
                    ApplyStatus.Rejected => result.Rejection!.Code.ToString(),
                    _ => problems.IsEmpty ? "invariant" : problems[0],
                };
                break;                                          // flagged; the bad step is not observed
            }

            foreach (var e in result.Events)
            {
                if (e.Name == "turnBegan")
                {
                    turns++;
                }
            }

            foreach (var collector in collectors)
            {
                collector.OnStep(result.State, result.Events);
            }

            state = result.State;

            if (sim.RoundTripEvery > 0 && actions.Count % sim.RoundTripEvery == 0)
            {
                var reloaded = GameJson.ReadState(GameJson.WriteState(state));
                if (!GameJson.CanonicalBytes(state).AsSpan().SequenceEqual(GameJson.CanonicalBytes(reloaded)))
                {
                    (status, failureCode) = (OutcomeStatus.InvariantBroken, "state did not survive a JSON round-trip");
                    break;
                }

                state = reloaded;
            }
        }

        worker.Ticks += stopwatch.ElapsedTicks;

        if (status == OutcomeStatus.Ok && state.Result is { } result2)
        {
            foreach (var collector in collectors)
            {
                collector.OnEnd(state, result2);
            }

            var winnerSeat = result2.Winners.Length == 1 ? result2.Winners[0] : (PlayerId?)null;
            var totals = ImmutableSortedDictionary.CreateBuilder<PlayerId, int>();
            var lines = ImmutableSortedDictionary.CreateBuilder<PlayerId, ImmutableSortedDictionary<string, int>>();
            foreach (var (seat, sheet) in result2.Scores)
            {
                totals[seat] = sheet.Total;
                lines[seat] = sheet.Lines;
            }

            worker.Rows.Add(new GameOutcome(
                index, setup.Seed, result2.Winners, winnerSeat, totals.ToImmutable(), lines.ToImmutable(),
                turns, actions.Count, state.Flow.Phase, OutcomeStatus.Ok, null, MetricsOf(collectors)));

            if (OutlierReason(options, result2, actions.Count) is { } outlier)
            {
                worker.Flagged.Add(new FlaggedGame(outlier, Record(engine, setup, actions.ToImmutable()), index, setup.Seed));
            }

            return;
        }

        worker.Rows.Add(new GameOutcome(
            index, setup.Seed, ImmutableArray<PlayerId>.Empty, null, EmptyTotals, EmptyScoreLines,
            turns, actions.Count, state.Flow.Phase, status, failureCode, MetricsOf(collectors)));
        worker.Flagged.Add(new FlaggedGame(failureCode ?? "failure", Record(engine, setup, actions.ToImmutable()), index, setup.Seed));
    }

    private static ImmutableSortedDictionary<string, long> MetricsOf(ImmutableArray<ICollector> collectors)
    {
        if (collectors.IsEmpty)
        {
            return EmptyMetrics;
        }

        var builder = ImmutableSortedDictionary.CreateBuilder<string, long>(StringComparer.Ordinal);
        foreach (var collector in collectors)
        {
            builder[collector.Id] = collector.Value;
        }

        return builder.ToImmutable();
    }

    private static GameRecord Record(GameEngine engine, GameSetup setup, ImmutableArray<GameAction> actions) =>
        new(engine.DefinitionHash, setup, actions, NoCheckpoints);

    /// <summary>The opt-in outlier flags (docs/engine-design/08, "Flagging"): an OK game is retained
    /// as a reproduction when it crosses a bound set in <see cref="BalanceOptions"/>. All default off,
    /// so a plain run keeps only integrity failures. Faults/invariant breaks are always retained
    /// separately.</summary>
    private static string? OutlierReason(BalanceOptions options, GameResult result, int actions)
    {
        if (options.FlagScoreSpreadAbove is { } spreadMax && result.Scores.Count > 0)
        {
            var spread = result.Scores.Values.Max(s => s.Total) - result.Scores.Values.Min(s => s.Total);
            if (spread > spreadMax)
            {
                return $"score spread {spread} > {spreadMax}";
            }
        }

        if (options.FlagActionsAbove is { } hi && actions > hi)
        {
            return $"length {actions} actions > {hi}";
        }

        if (options.FlagActionsBelow is { } lo && actions < lo)
        {
            return $"length {actions} actions < {lo}";
        }

        return null;
    }

    /// <summary>Per-thread accumulator: its own node-hit trace (so games never contend), its outcome
    /// rows and its flagged records. Merged under a lock in <see cref="Run"/>.</summary>
    private sealed class Worker
    {
        public readonly RunTrace Trace;
        public long Ticks;
        public readonly List<GameOutcome> Rows = [];
        public readonly List<FlaggedGame> Flagged = [];

        public Worker(int nodeCount) => Trace = new RunTrace { NodeHits = new int[nodeCount] };
    }
}
