using System.Collections.Immutable;
using TabletopEngine.Core;
using TabletopEngine.Definitions;

namespace TabletopEngine.Testing.Tests;

/// <summary>docs/engine-design/07-build-order.md slice 9: "simulate games/pig --games 10000 runs
/// clean. A planted invariant violation yields a failing record, and that record replays to the same
/// failure." Plus the supporting surface Everdell and the balance feature depend on: the random
/// agent's determinism, parallel-equals-serial fuzzing, node coverage, replay fidelity and the
/// scenario runner.</summary>
public class SimulatorProofTests
{
    private static readonly ImmutableSortedDictionary<string, string> NoOptions =
        ImmutableSortedDictionary.Create<string, string>(StringComparer.Ordinal);

    // ---- loading helpers --------------------------------------------------------------------

    private static string GamesFolder(string name)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "games", name);
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new DirectoryNotFoundException($"Could not find games/{name} above {AppContext.BaseDirectory}");
    }

    private static GameEngine LoadFolder(string folder)
    {
        var def = DefinitionJson.ReadDefinitionFolder(folder, out var report);
        Assert.True(report.IsValid, string.Join("; ", report.Diagnostics.Select(d => $"{d.Code}@{d.Path}")));
        var load = GameEngine.Load(def);
        Assert.True(load.Report.IsValid, string.Join("; ", load.Report.Diagnostics.Select(d => $"{d.Code}@{d.Path}")));
        Assert.NotNull(load.Engine);
        return load.Engine!;
    }

    private static GameEngine LoadJson(string gameJson)
    {
        var dir = Directory.CreateTempSubdirectory("tte-slice9-");
        File.WriteAllText(Path.Combine(dir.FullName, "game.json"), gameJson);
        return LoadFolder(dir.FullName);
    }

    private static GameEngine Pig() => LoadFolder(GamesFolder("pig"));

    // ---- the two slice-9 proofs -------------------------------------------------------------

    [Fact]
    public void SimulatePigTenThousandGamesRunsClean()
    {
        var report = Simulator.Fuzz(Pig(), 10_000, 1);

        Assert.Empty(report.Failures);
        Assert.Empty(report.FailureReasons);
        Assert.Equal(10_000, report.Games);
        Assert.Empty(report.NodesNeverReached);                 // every pig node is exercised by random play
        Assert.True(report.MaxStepsInOneAction > 0);            // the instrumentation actually ran
    }

    [Fact]
    public void APlantedInvariantYieldsAFailingRecordThatReplaysToTheSameFailure()
    {
        // Every finished pig game has a seat at 30+, so "both scores below 30" is false at the end.
        var pigJson = File.ReadAllText(Path.Combine(GamesFolder("pig"), "game.json"));
        var planted = pigJson.Replace(
            "\"invariants\": [",
            "\"invariants\": [\n      { \"id\": \"planted\", \"holds\": { \"all\": [ " +
            "{ \"lt\": [{ \"counter\": \"score\", \"of\": \"a\" }, 30] }, " +
            "{ \"lt\": [{ \"counter\": \"score\", \"of\": \"b\" }, 30] } ] } },");
        Assert.NotEqual(pigJson, planted);                      // the injection took

        var engine = LoadJson(planted);
        var report = Simulator.Fuzz(engine, 20, 1);

        Assert.NotEmpty(report.Failures);                       // the planted invariant is caught
        Assert.All(report.FailureReasons, reason => Assert.Contains("planted", reason));

        var record = report.Failures[0];

        // 1. The record is a faithful save: it replays through the engine with no divergence.
        Assert.Null(Replayer.Replay(engine, record).DivergedAt);

        // 2. Replaying it reproduces the SAME invariant failure, at the record's final action.
        var state = engine.NewGame(record.Setup);
        string? reproduced = null;
        var reproducedAt = -1;
        for (var i = 0; i < record.Actions.Length; i++)
        {
            var before = state;
            var result = engine.Apply(before, record.Actions[i]);
            var problems = InvariantChecker.Check(engine, before, record.Actions[i], result);
            if (!problems.IsEmpty)
            {
                reproduced = string.Join("; ", problems);
                reproducedAt = i;
                break;
            }

            state = result.State;
        }

        Assert.NotNull(reproduced);
        Assert.Contains("planted", reproduced!);
        Assert.Equal(record.Actions.Length - 1, reproducedAt);  // the failing action is the last one recorded
    }

    // ---- supporting surface -----------------------------------------------------------------

    [Fact]
    public void ParallelFuzzMatchesSerialExceptTiming()
    {
        var engine = Pig();
        var serial = Simulator.Fuzz(engine, 400, 7, new FuzzOptions(new SimOptions(), Parallelism: 1));
        var parallel = Simulator.Fuzz(engine, 400, 7, new FuzzOptions(new SimOptions(), Parallelism: 8));

        Assert.Equal(serial.Failures.Length, parallel.Failures.Length);
        Assert.True(serial.FailureReasons.SequenceEqual(parallel.FailureReasons));
        Assert.True(serial.NodesNeverReached.SequenceEqual(parallel.NodesNeverReached));
        Assert.Equal(serial.MaxStepsInOneAction, parallel.MaxStepsInOneAction);
        Assert.Equal(serial.MaxTriggersInOneAction, parallel.MaxTriggersInOneAction);
    }

    [Fact]
    public void NodeCoverageNamesTheBranchesRandomPlayNeverReaches()
    {
        // "go" is always legal; "never" requires 0 == 1, so its effect node is never executed.
        const string deadBranch = """
        {
          "game": { "id": "deadbranch", "name": "Dead Branch", "version": "1.0.0", "schema": 1, "seats": ["a", "b"], "kinds": [] },
          "counters": [ { "id": "score", "scope": "player", "start": 0 } ],
          "actions": [
            { "id": "go",    "slot": "main", "effect": { "op": "gain", "counter": "score", "amount": 1,   "to": "$you" } },
            { "id": "never", "slot": "main", "require": { "eq": [0, 1] },
              "effect": { "op": "gain", "counter": "score", "amount": 100, "to": "$you" } }
          ],
          "flow": { "start": "play",
            "endWhen": [ { "any": [ { "gte": [{ "counter": "score", "of": "a" }, 3] }, { "gte": [{ "counter": "score", "of": "b" }, 3] } ] } ],
            "phases": [ { "id": "play", "turns": { "first": "a" } } ] },
          "scoring": { "lines": [ { "id": "score", "value": { "counter": "score", "of": "$you" } } ] }
        }
        """;

        var report = Simulator.Fuzz(LoadJson(deadBranch), 50, 1);

        Assert.Empty(report.Failures);                                      // the game itself is clean
        Assert.Contains(report.NodesNeverReached, p => p.StartsWith("actions/1", StringComparison.Ordinal));   // "never"
        Assert.DoesNotContain(report.NodesNeverReached, p => p.StartsWith("actions/0", StringComparison.Ordinal)); // "go"
    }

    [Fact]
    public void APlayedRecordReplaysByteForByteThroughEveryCheckpointAcrossSaveReload()
    {
        var engine = Pig();
        var setup = new GameSetup(42, NoOptions);
        var agents = Simulator.RandomAgents(engine, 42);

        // Serialize-and-reload the live state every action, and stamp a hash every third.
        var record = Simulator.Play(engine, setup, agents, new SimOptions(RoundTripEvery: 1, CheckpointEvery: 3));

        Assert.NotEmpty(record.Actions);
        Assert.NotEmpty(record.Checkpoints);
        Assert.Null(Replayer.Replay(engine, record).DivergedAt);            // every checkpoint matched on a clean replay
    }

    [Fact]
    public void TheRandomAgentIsDeterministicForASeed()
    {
        var engine = Pig();
        var a = Simulator.Play(engine, new GameSetup(5, NoOptions), Simulator.RandomAgents(engine, 5));
        var b = Simulator.Play(engine, new GameSetup(5, NoOptions), Simulator.RandomAgents(engine, 5));

        // Compare the serialized records: GameAction.Args is an ImmutableSortedDictionary, whose
        // default equality is by reference, so the records' JSON is the structural comparison.
        Assert.Equal(GameJson.WriteRecord(a), GameJson.WriteRecord(b));
        Assert.NotEmpty(a.Actions);
    }

    [Fact]
    public void TheScenarioRunnerRunsAScriptAndChecksExpectations()
    {
        var engine = Pig();
        var a = new PlayerId("a");
        var start = engine.NewGame(new GameSetup(1, NoOptions));

        // Script: a takes, then answers the chooseNumber the take pauses on.
        var afterTake = engine.Apply(start, new GameAction(a, "take", NoOptions));
        var choose = engine.LegalActions(afterTake.State).First(x => x.Type == "choose");
        var script = ImmutableArray.Create(new GameAction(a, "take", NoOptions), choose);

        // A passing scenario: the author invariants hold after the script.
        var passing = new Scenario("pig-opening", start, script, engine.Definition.Checks.Invariants);
        var passed = ScenarioRunner.Run(engine, passing);
        Assert.True(passed.Passed, string.Join("; ", passed.Failures));

        // A failing expectation (0 > 1 never holds) is reported.
        var impossible = new NamedCondition("impossible", new CompareCond(CompareOp.Gt, new ConstExpr(0), new ConstExpr(1)));
        var expectFail = new Scenario("expect-fail", start, ImmutableArray<GameAction>.Empty, [impossible]);
        var failed = ScenarioRunner.Run(engine, expectFail);
        Assert.False(failed.Passed);
        Assert.Contains(failed.Failures, f => f.Contains("impossible"));

        // A rejected action stops the run and is itself a failure.
        var wrongSeat = new Scenario("wrong-seat", start, [new GameAction(new PlayerId("b"), "take", NoOptions)], ImmutableArray<NamedCondition>.Empty);
        var rejected = ScenarioRunner.Run(engine, wrongSeat);
        Assert.False(rejected.Passed);
        Assert.NotEmpty(rejected.Failures);
    }
}
