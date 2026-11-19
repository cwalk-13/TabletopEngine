using System.Collections.Immutable;
using System.Diagnostics;
using TabletopEngine.Core;

namespace TabletopEngine.Testing;

/// <summary>How a single recorded playthrough behaves: optionally serialize-and-reload mid-game
/// (proving a paused stack survives a save) and optionally stamp a state hash every N actions.</summary>
public sealed record SimOptions(
    int RoundTripEvery = 0,
    int CheckpointEvery = 0);

/// <summary>Fuzz knobs. <see cref="Sim"/> carries the round-trip cadence into each game; the rest
/// govern checking, fan-out and the (reported, not enforced) speed goal. docs/engine-design/02-types.md,
/// "Views, inspection, diagnostics".</summary>
public sealed record FuzzOptions(
    SimOptions Sim,
    bool CheckInvariants = true,
    int Parallelism = 0,                             // 0 = one worker per core
    double GoalMeanGameMs = 10,                      // reported against; never fails a run on its own
    double? FailAboveMeanGameMs = null);             // set to make speed a hard gate

/// <summary>The outcome of a fuzz run: a record per failing game with a parallel reason, the mean
/// per-game time against the goal, the worst step/trigger counts seen in any one action, and the
/// definition paths of nodes no game reached (dead content under this agent).
/// docs/engine-design/01-design.md, "Fuzz playthroughs".</summary>
public sealed record FuzzReport(
    int Games,
    ImmutableArray<GameRecord> Failures,
    ImmutableArray<string> FailureReasons,
    double MeanGameMs,
    int MaxStepsInOneAction,
    int MaxTriggersInOneAction,
    ImmutableArray<string> NodesNeverReached);

/// <summary>Plays games with pluggable agents: one recorded game (<see cref="Play"/>) or thousands of
/// seeded random games with every correctness invariant checked (<see cref="Fuzz"/>). Pure and
/// stateless, so games are independent and fan out across cores. docs/engine-design/01-design.md,
/// Testability.</summary>
public static class Simulator
{
    private static readonly ImmutableSortedDictionary<string, string> NoOptions =
        ImmutableSortedDictionary.Create<string, string>(StringComparer.Ordinal);

    private static readonly ImmutableSortedDictionary<int, string> NoCheckpoints =
        ImmutableSortedDictionary.Create<int, string>();

    /// <summary>Plays one game to completion (or to the first fault/dead end) and returns its record:
    /// the setup and the action list, plus a state hash every <see cref="SimOptions.CheckpointEvery"/>
    /// actions. With <see cref="SimOptions.RoundTripEvery"/> it serializes and reloads the live state
    /// as it goes. The record replays byte-for-byte.</summary>
    public static GameRecord Play(GameEngine engine, GameSetup setup, Func<PlayerId, IAgent> agents, SimOptions? options = null)
    {
        var opts = options ?? new SimOptions();
        var state = engine.NewGame(setup);
        var actions = ImmutableArray.CreateBuilder<GameAction>();
        var checkpoints = ImmutableSortedDictionary.CreateBuilder<int, string>();
        var cap = engine.Limits.MaxActionsPerGame;

        while (state.Result is null && actions.Count <= cap)
        {
            var decision = state.Decision ?? throw new InvalidOperationException("A live state has no decision.");
            var legal = engine.LegalActions(state);
            if (legal.IsEmpty)
            {
                break;                                      // a dead end; the record stops here and reproduces it
            }

            var action = agents(decision.Player).Choose(engine.View(state, decision.Player), legal);
            actions.Add(action);

            var result = engine.Apply(state, action);
            if (result.Status != ApplyStatus.Applied)
            {
                break;                                      // faulted or rejected: keep the failing action in the record
            }

            state = result.State;

            if (opts.RoundTripEvery > 0 && actions.Count % opts.RoundTripEvery == 0)
            {
                state = GameJson.ReadState(GameJson.WriteState(state));   // prove a paused stack survives a save
            }

            if (opts.CheckpointEvery > 0 && actions.Count % opts.CheckpointEvery == 0)
            {
                checkpoints[state.Seq] = GameJson.Hash(state);
            }
        }

        return new GameRecord(engine.DefinitionHash, setup, actions.ToImmutable(), checkpoints.ToImmutable());
    }

    public static FuzzReport Fuzz(GameEngine engine, int games, ulong seed, FuzzOptions? options = null)
    {
        var opts = options ?? new FuzzOptions(new SimOptions());
        var nodeCount = engine.Compiled.Nodes.Length;
        var parallelism = opts.Parallelism > 0 ? opts.Parallelism : Environment.ProcessorCount;

        var totalHits = new int[nodeCount];
        var failures = new List<(int Index, GameRecord Record, string Reason)>();
        var gate = new object();
        var maxSteps = 0;
        var maxTriggers = 0;
        var totalTicks = 0L;

        Parallel.For(
            0,
            games,
            new ParallelOptions { MaxDegreeOfParallelism = parallelism },
            () => new Worker(nodeCount),
            (index, _, worker) =>
            {
                PlayOne(engine, seed, index, opts, worker);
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

                    failures.AddRange(worker.Failures);
                    maxSteps = Math.Max(maxSteps, worker.Trace.MaxSteps);
                    maxTriggers = Math.Max(maxTriggers, worker.Trace.MaxTriggers);
                    totalTicks += worker.Ticks;
                }
            });

        failures.Sort((x, y) => x.Index.CompareTo(y.Index));          // deterministic regardless of fan-out
        var records = failures.Select(f => f.Record).ToImmutableArray();
        var reasons = failures.Select(f => $"game {f.Index} (seed {f.Record.Setup.Seed}): {f.Reason}").ToImmutableArray();

        var neverReached = ImmutableArray.CreateBuilder<string>();
        for (var n = 0; n < nodeCount; n++)
        {
            if (totalHits[n] == 0)
            {
                neverReached.Add(engine.Compiled.Nodes[n].Path);
            }
        }

        var meanMs = games == 0 ? 0 : (double)totalTicks / games / Stopwatch.Frequency * 1000.0;
        if (opts.FailAboveMeanGameMs is { } limit && meanMs > limit)
        {
            reasons = reasons.Add($"mean game time {meanMs:0.00} ms exceeded the {limit:0.00} ms gate");
        }

        return new FuzzReport(games, records, reasons, meanMs, maxSteps, maxTriggers, neverReached.ToImmutable());
    }

    /// <summary>One uniform-random agent per seat for <paramref name="seed"/>, each on its own PCG
    /// stream (separate from any game RNG). Used by the CLI's text play and by tests.</summary>
    public static Func<PlayerId, IAgent> RandomAgents(GameEngine engine, ulong seed) => BuildAgents(engine, seed);

    private static void PlayOne(GameEngine engine, ulong masterSeed, int index, FuzzOptions opts, Worker worker)
    {
        var setup = new GameSetup(DeriveGameSeed(masterSeed, index), NoOptions);
        var agents = BuildAgents(engine, setup.Seed);
        var stopwatch = Stopwatch.StartNew();

        GameState state;
        try
        {
            state = Machine.NewGame(engine.Compiled, setup, worker.Trace);
        }
        catch (EngineFaultException ex)
        {
            worker.Ticks += stopwatch.ElapsedTicks;
            worker.Failures.Add((index, EmptyRecord(engine, setup), $"setup faulted: {ex.Fault.Code} — {ex.Fault.Message}"));
            return;
        }

        var actions = ImmutableArray.CreateBuilder<GameAction>();
        var cap = engine.Limits.MaxActionsPerGame;

        while (state.Result is null)
        {
            if (actions.Count > cap)
            {
                worker.Failures.Add((index, RecordOf(engine, setup, actions), $"did not terminate within {cap} actions"));
                break;
            }

            var decision = state.Decision ?? throw new InvalidOperationException("A live state has no decision.");
            var legal = engine.LegalActions(state);
            if (legal.IsEmpty)
            {
                worker.Failures.Add((index, RecordOf(engine, setup, actions), "dead end: a non-final state offered no legal action"));
                break;
            }

            var before = state;
            var action = agents(decision.Player).Choose(engine.View(before, decision.Player), legal);
            actions.Add(action);

            var result = Machine.Apply(engine.Compiled, before, action, worker.Trace);

            if (opts.CheckInvariants)
            {
                var problems = InvariantChecker.Check(engine, before, action, result);
                if (!problems.IsEmpty)
                {
                    worker.Failures.Add((index, RecordOf(engine, setup, actions), string.Join("; ", problems)));
                    break;
                }
            }

            if (result.Status != ApplyStatus.Applied)
            {
                if (!opts.CheckInvariants)
                {
                    worker.Failures.Add((index, RecordOf(engine, setup, actions),
                        result.Status == ApplyStatus.Faulted ? $"faulted: {result.Fault!.Code}" : $"rejected a legal action: {result.Rejection!.Code}"));
                }

                break;
            }

            state = result.State;

            if (opts.Sim.RoundTripEvery > 0 && actions.Count % opts.Sim.RoundTripEvery == 0)
            {
                var reloaded = GameJson.ReadState(GameJson.WriteState(state));
                if (!GameJson.CanonicalBytes(state).AsSpan().SequenceEqual(GameJson.CanonicalBytes(reloaded)))
                {
                    worker.Failures.Add((index, RecordOf(engine, setup, actions), "state did not survive a JSON round-trip"));
                    break;
                }

                state = reloaded;
            }
        }

        worker.Ticks += stopwatch.ElapsedTicks;
    }

    /// <summary>A 64-bit per-game seed from the master seed and the game index, so each game is
    /// independent and reproducible in isolation from its index alone. Internal so BalanceLab derives
    /// the identical per-game seeds and therefore plays the identical games (docs/engine-design/08,
    /// "the same loop carrying a richer payload").</summary>
    internal static ulong DeriveGameSeed(ulong masterSeed, int index)
    {
        var rng = Pcg32.Seed(masterSeed, (ulong)index);
        (rng, var hi) = Pcg32.Next(rng);
        var (_, lo) = Pcg32.Next(rng);
        return ((ulong)hi << 32) | lo;
    }

    /// <summary>One uniform-random agent per seat, each on its own PCG stream, all separate from the
    /// game RNG's stream. Internal so BalanceLab builds the identical per-game agents as Fuzz.</summary>
    internal static Func<PlayerId, IAgent> BuildAgents(GameEngine engine, ulong gameSeed)
    {
        var seats = engine.Definition.Game.Seats;
        var map = ImmutableSortedDictionary.CreateBuilder<PlayerId, IAgent>();
        for (var i = 0; i < seats.Length; i++)
        {
            map[new PlayerId(seats[i])] = new RandomAgent(gameSeed, (ulong)(1_000 + i));
        }

        var agents = map.ToImmutable();
        return seat => agents[seat];
    }

    private static GameRecord RecordOf(GameEngine engine, GameSetup setup, ImmutableArray<GameAction>.Builder actions) =>
        new(engine.DefinitionHash, setup, actions.ToImmutable(), NoCheckpoints);

    private static GameRecord EmptyRecord(GameEngine engine, GameSetup setup) =>
        new(engine.DefinitionHash, setup, ImmutableArray<GameAction>.Empty, NoCheckpoints);

    /// <summary>Per-thread accumulator: its own node-hit array (so games never contend) plus its
    /// failing-game records. Merged under a lock in <see cref="Fuzz"/>.</summary>
    private sealed class Worker
    {
        public readonly RunTrace Trace;
        public long Ticks;
        public readonly List<(int Index, GameRecord Record, string Reason)> Failures = [];

        public Worker(int nodeCount) => Trace = new RunTrace { NodeHits = new int[nodeCount] };
    }
}
