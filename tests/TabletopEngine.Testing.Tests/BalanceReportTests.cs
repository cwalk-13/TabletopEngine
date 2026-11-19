using TabletopEngine.Core;
using TabletopEngine.Definitions;

namespace TabletopEngine.Testing.Tests;

/// <summary>Slice 15 (docs/engine-design/08-simulation-and-balance.md): BalanceReport aggregates the
/// rows into interpretable summaries. A seat-biased fixture reports ~100% for that seat; a planted
/// dead card shows in Coverage; a faulting fixture surfaces in Integrity and its record replays to the
/// same failure; and the aggregate is deterministic for a given seed.</summary>
public class BalanceReportTests
{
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
        return load.Engine!;
    }

    private static GameEngine LoadJson(string gameJson)
    {
        var dir = Directory.CreateTempSubdirectory("tte-slice15-");
        File.WriteAllText(Path.Combine(dir.FullName, "game.json"), gameJson);
        return LoadFolder(dir.FullName);
    }

    private static BalanceReport Report(GameEngine engine, BalanceOptions options) =>
        BalanceReport.Summarize(BalanceLab.Run(engine, options), engine.Definition);

    // ---- a seat-biased fixture: seat a (first) always reaches 3 first and wins 3-2 ----

    private const string FirstMoverWins = """
        {
          "game": { "id": "firstmover", "name": "First Mover", "version": "1.0.0", "schema": 1, "seats": ["a", "b"], "kinds": [] },
          "counters": [ { "id": "score", "scope": "player", "start": 0 } ],
          "actions": [ { "id": "go", "slot": "main", "effect": { "op": "gain", "to": "$you", "counter": "score", "amount": 1 } } ],
          "flow": { "start": "play",
            "endWhen": [ { "any": [ { "gte": [{ "counter": "score", "of": "a" }, 3] }, { "gte": [{ "counter": "score", "of": "b" }, 3] } ] } ],
            "phases": [ { "id": "play", "turns": { "first": "a" } } ] },
          "scoring": { "lines": [ { "id": "score", "value": { "counter": "score", "of": "$you" } } ] }
        }
        """;

    [Fact]
    public void ASeatBiasedFixtureReportsNearlyOneHundredPercentForThatSeat()
    {
        var report = Report(LoadJson(FirstMoverWins), new BalanceOptions(Games: 200, Seed: 1));

        var a = report.Outcomes.Seats.Single(s => s.Seat.Value == "a");
        var b = report.Outcomes.Seats.Single(s => s.Seat.Value == "b");

        Assert.Equal(1.0, a.Rate);                 // a wins every game
        Assert.Equal(200, a.Wins);
        Assert.True(a.Lo > 0.95, $"interval should be tight: [{a.Lo}, {a.Hi}]");
        Assert.Equal(0.0, b.Rate);
        Assert.Equal(0, report.Outcomes.Draws);
        Assert.True(report.Integrity.IsClean);
        // Score composition: all points come from the single "score" line.
        Assert.Equal(100.0, report.Score.Composition.Single(c => c.Line == "score").SharePercent);
    }

    // ---- a planted dead card: "ghost"'s onPlay is never invoked, so its node is never reached ----

    private const string DeadCard = """
        {
          "game": { "id": "deadcard", "name": "Dead Card", "version": "1.0.0", "schema": 1, "seats": ["a", "b"], "kinds": ["card"] },
          "counters": [ { "id": "score", "scope": ["player", "entity"], "start": 0 } ],
          "zones": [ { "id": "pile" } ],
          "actions": [ { "id": "go", "slot": "main", "effect": { "op": "gain", "to": "$you", "counter": "score", "amount": 1 } } ],
          "entities": { "ghost": { "kind": "card",
            "abilities": [ { "type": "named", "name": "onPlay", "effect": { "op": "gain", "to": "a", "counter": "score", "amount": 0 } } ] } },
          "setup": { "components": [ { "zone": "pile", "def": "ghost" } ] },
          "flow": { "start": "play",
            "endWhen": [ { "any": [ { "gte": [{ "counter": "score", "of": "a" }, 3] }, { "gte": [{ "counter": "score", "of": "b" }, 3] } ] } ],
            "phases": [ { "id": "play", "turns": { "first": "a" } } ] },
          "scoring": { "lines": [ { "id": "score", "value": { "counter": "score", "of": "$you" } } ] }
        }
        """;

    [Fact]
    public void APlantedDeadCardShowsInCoverage()
    {
        var report = Report(LoadJson(DeadCard), new BalanceOptions(Games: 20, Seed: 1));

        Assert.Contains("ghost", report.Coverage.CardsNeverReached);
        Assert.Contains(report.Coverage.NodesNeverReached, p => p.StartsWith("entities/ghost", StringComparison.Ordinal));
        Assert.True(report.Coverage.ReachedNodes < report.Coverage.TotalNodes);   // something was reached, not all
        Assert.True(report.Integrity.IsClean);
    }

    // ---- a faulting fixture: an author invariant that can never hold ----

    private const string AlwaysBreaks = """
        {
          "game": { "id": "breaks", "name": "Breaks", "version": "1.0.0", "schema": 1, "seats": ["a", "b"], "kinds": [] },
          "counters": [ { "id": "score", "scope": "player", "start": 0 } ],
          "actions": [ { "id": "go", "slot": "main", "effect": { "op": "gain", "to": "$you", "counter": "score", "amount": 1 } } ],
          "flow": { "start": "play",
            "endWhen": [ { "any": [ { "gte": [{ "counter": "score", "of": "a" }, 3] }, { "gte": [{ "counter": "score", "of": "b" }, 3] } ] } ],
            "phases": [ { "id": "play", "turns": { "first": "a" } } ] },
          "scoring": { "lines": [ { "id": "score", "value": { "counter": "score", "of": "$you" } } ] },
          "checks": { "invariants": [ { "id": "alwaysFails", "holds": { "lt": [1, 0] } } ] }
        }
        """;

    [Fact]
    public void AFaultingFixtureSurfacesInIntegrityAndItsRecordReplaysToTheSameFault()
    {
        var engine = LoadJson(AlwaysBreaks);
        var report = Report(engine, new BalanceOptions(Games: 10, Seed: 1));

        Assert.False(report.Integrity.IsClean);                       // the CI gate would fail
        Assert.Equal(10, report.Integrity.InvariantBreaks);           // every game breaks it
        Assert.NotEmpty(report.Integrity.Reproductions);

        // The retained record replays byte-for-byte, and re-running it through the invariant checker
        // reproduces the same violation at the record's final action.
        var repro = report.Integrity.Reproductions[0];
        Assert.Null(Replayer.Replay(engine, repro.Record).DivergedAt);

        var state = engine.NewGame(repro.Record.Setup);
        string? reproduced = null;
        for (var i = 0; i < repro.Record.Actions.Length; i++)
        {
            var before = state;
            var result = engine.Apply(before, repro.Record.Actions[i]);
            var problems = InvariantChecker.Check(engine, before, repro.Record.Actions[i], result);
            if (!problems.IsEmpty)
            {
                reproduced = string.Join("; ", problems);
                break;
            }

            state = result.State;
        }

        Assert.NotNull(reproduced);
        Assert.Contains("alwaysFails", reproduced!);
    }

    // ---- determinism of the aggregate, on a randomized game ----

    private static GameEngine PigWithMetrics()
    {
        var pigJson = File.ReadAllText(Path.Combine(GamesFolder("pig"), "game.json"));
        var withMetrics = pigJson.Replace(
            "\"checks\": {",
            """
            "checks": {
                "metrics": [
                  { "id": "finalScore", "kind": "gauge", "per": "seat", "value": { "counter": "score", "of": "$you" } },
                  { "id": "peakScore",  "kind": "tally", "per": "seat", "reduce": "max", "value": { "counter": "score", "of": "$you" } },
                  { "id": "steps",      "kind": "tally", "value": 1 }
                ],
            """);
        return LoadJson(withMetrics);
    }

    [Fact]
    public void TheAggregateIsDeterministicForAGivenSeed()
    {
        var engine = PigWithMetrics();
        var a = Report(engine, new BalanceOptions(Games: 300, Seed: 5));
        var b = Report(engine, new BalanceOptions(Games: 300, Seed: 5));

        // The JSON is the canonical, timing-free product: two same-seed runs are byte-identical.
        Assert.Equal(a.ToJson(), b.ToJson());

        // And it is a real distribution, not a constant: scores and win rates vary.
        Assert.True(a.Length.Actions.Max > a.Length.Actions.Min);
        Assert.Contains(a.Metrics, m => m.Id == "finalScore:a");
        Assert.True(a.Outcomes.Seats.Sum(s => s.Wins) + a.Outcomes.Draws == 300);
    }

    [Fact]
    public void OutlierFlaggingRetainsGamesThatCrossAnOptInThreshold()
    {
        var engine = PigWithMetrics();
        // Pig ends at 30; flag any game whose winner-loser spread exceeds 20 (a blowout).
        var report = Report(engine, new BalanceOptions(Games: 300, Seed: 5, FlagScoreSpreadAbove: 20));

        Assert.True(report.Integrity.IsClean);           // outliers are not integrity failures
        Assert.NotEmpty(report.Flagged);                 // but some blowouts were retained
        Assert.All(report.Flagged, f => Assert.Contains("spread", f.Reason));
    }
}
