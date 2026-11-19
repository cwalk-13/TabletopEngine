using System.Collections.Immutable;
using TabletopEngine.Core;
using TabletopEngine.Definitions;

namespace TabletopEngine.Testing.Tests;

/// <summary>Slice 14 (docs/engine-design/08-simulation-and-balance.md): the collectors and the
/// BalanceLab run loop. For a deterministic fixture the collected metrics match a hand computation;
/// a run at MaxDegreeOfParallelism=1 equals the parallel run; and the built-in outcome fields match
/// the final result.</summary>
public class BalanceLabTests
{
    // ---- loading helpers (as in SimulatorProofTests) ----------------------------------------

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
        var dir = Directory.CreateTempSubdirectory("tte-slice14-");
        File.WriteAllText(Path.Combine(dir.FullName, "game.json"), gameJson);
        return LoadFolder(dir.FullName);
    }

    // ---- a deterministic fixture: one legal action per turn, so the whole game is forced -----

    // "go" adds 1 to the active seat's score and emits "scored"; the game ends when a seat hits 3.
    // Forced play is a, b, a, b, a (5 actions): a scores on turns 1/3/5, b on turns 2/4, a wins 3-2.
    private const string ScoreRace = """
        {
          "game": { "id": "scorerace", "name": "Score Race", "version": "1.0.0", "schema": 1, "seats": ["a", "b"], "kinds": [] },
          "counters": [ { "id": "score", "scope": "player", "start": 0 } ],
          "events": { "scored": { "fields": { "player": "player" } } },
          "actions": [
            { "id": "go", "slot": "main", "effect": { "op": "seq", "steps": [
              { "op": "gain", "to": "$you", "counter": "score", "amount": 1 },
              { "op": "emit", "event": "scored", "with": { "player": "$you" } }
            ] } }
          ],
          "flow": { "start": "play",
            "endWhen": [ { "any": [ { "gte": [{ "counter": "score", "of": "a" }, 3] }, { "gte": [{ "counter": "score", "of": "b" }, 3] } ] } ],
            "phases": [ { "id": "play", "turns": { "first": "a" } } ] },
          "scoring": { "lines": [ { "id": "score", "value": { "counter": "score", "of": "$you" } } ] },
          "checks": { "metrics": [
            { "id": "scores",       "kind": "event", "on": "scored" },
            { "id": "scoresBySeat", "kind": "event", "on": "scored", "where": { "player": "$you" }, "per": "seat" },
            { "id": "finalScore",   "kind": "gauge", "per": "seat", "value": { "counter": "score", "of": "$you" } },
            { "id": "totalScore",   "kind": "gauge", "value": { "add": [ { "counter": "score", "of": "a" }, { "counter": "score", "of": "b" } ] } },
            { "id": "cumulative",   "kind": "tally", "reduce": "sum", "value": { "add": [ { "counter": "score", "of": "a" }, { "counter": "score", "of": "b" } ] } },
            { "id": "peakScore",    "kind": "tally", "per": "seat", "reduce": "max", "value": { "counter": "score", "of": "$you" } }
          ] }
        }
        """;

    [Fact]
    public void CollectedMetricsMatchAHandComputationForADeterministicFixture()
    {
        var run = BalanceLab.Run(LoadJson(ScoreRace), new BalanceOptions(Games: 1, Seed: 1));

        Assert.Single(run.Outcomes);
        var o = run.Outcomes[0];

        // Built-in fields: the forced game is a 5-action a-wins-3-2.
        Assert.Equal(OutcomeStatus.Ok, o.Status);
        Assert.Equal(5, o.Actions);
        Assert.Equal(new PlayerId("a"), Assert.Single(o.Winners));
        Assert.Equal(new PlayerId("a"), o.WinnerSeat);
        Assert.Equal(3, o.Totals[new PlayerId("a")]);
        Assert.Equal(2, o.Totals[new PlayerId("b")]);
        Assert.Equal("play", o.EndPhase);

        // Declared metrics, each hand-computed:
        Assert.Equal(5, o.Metrics["scores"]);            // 5 "scored" emissions
        Assert.Equal(3, o.Metrics["scoresBySeat:a"]);    // a scored on actions 1, 3, 5
        Assert.Equal(2, o.Metrics["scoresBySeat:b"]);    // b scored on actions 2, 4
        Assert.Equal(3, o.Metrics["finalScore:a"]);      // gauge at end
        Assert.Equal(2, o.Metrics["finalScore:b"]);
        Assert.Equal(5, o.Metrics["totalScore"]);        // 3 + 2 at end
        Assert.Equal(15, o.Metrics["cumulative"]);       // running a+b after each action: 1+2+3+4+5
        Assert.Equal(3, o.Metrics["peakScore:a"]);       // max of a's score across steps
        Assert.Equal(2, o.Metrics["peakScore:b"]);       // max of b's score across steps
    }

    [Fact]
    public void OnlyMetricsRestrictsWhichDeclaredMetricsAreComputed()
    {
        var run = BalanceLab.Run(LoadJson(ScoreRace), new BalanceOptions(Games: 1, Seed: 1, OnlyMetrics: ["scores", "totalScore"]));
        var metrics = run.Outcomes[0].Metrics;

        Assert.Equal(["scores", "totalScore"], metrics.Keys.ToArray());
        Assert.Equal(5, metrics["scores"]);
        Assert.Equal(5, metrics["totalScore"]);
    }

    // ---- parallel == serial, on a randomized game that also carries metrics ------------------

    // Pig with a gauge, a per-seat tally, a per-game gauge and a step-counting tally injected, so the
    // determinism of the fan-out is tested on varied games whose metric values differ game to game.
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
                  { "id": "totalScore", "kind": "gauge", "value": { "add": [ { "counter": "score", "of": "a" }, { "counter": "score", "of": "b" } ] } },
                  { "id": "steps",      "kind": "tally", "value": 1 }
                ],
            """);
        Assert.NotEqual(pigJson, withMetrics);
        return LoadJson(withMetrics);
    }

    private static string Flatten(GameOutcome o)
    {
        var totals = string.Join(",", o.Totals.Select(kv => $"{kv.Key.Value}={kv.Value}"));
        var lines = string.Join(";", o.ScoreLines.Select(kv => $"{kv.Key.Value}:[{string.Join(",", kv.Value.Select(l => $"{l.Key}={l.Value}"))}]"));
        var metrics = string.Join(",", o.Metrics.Select(kv => $"{kv.Key}={kv.Value}"));
        var winners = string.Join("+", o.Winners.Select(w => w.Value));
        return $"{o.Index}|{o.Seed}|w={winners}|ws={o.WinnerSeat?.Value}|t={totals}|L={lines}|turns={o.Turns}|acts={o.Actions}|{o.EndPhase}|{o.Status}|{o.FailureCode}|m={metrics}";
    }

    [Fact]
    public void SerialRunEqualsParallelRunExceptTiming()
    {
        var engine = PigWithMetrics();
        var serial = BalanceLab.Run(engine, new BalanceOptions(Games: 400, Seed: 7, MaxDegreeOfParallelism: 1));
        var parallel = BalanceLab.Run(engine, new BalanceOptions(Games: 400, Seed: 7, MaxDegreeOfParallelism: 8));

        // Every row, including its varying metric values, is identical and in the same (index) order.
        Assert.True(serial.Outcomes.Select(Flatten).SequenceEqual(parallel.Outcomes.Select(Flatten)));
        // Coverage and worst-case instrumentation are order-independent aggregates.
        Assert.True(serial.Coverage.Hits.SequenceEqual(parallel.Coverage.Hits));
        Assert.Equal(serial.MaxStepsInOneAction, parallel.MaxStepsInOneAction);
        Assert.Equal(serial.MaxTriggersInOneAction, parallel.MaxTriggersInOneAction);
        Assert.Equal(serial.Flagged.Length, parallel.Flagged.Length);

        // The run actually varied and actually collected: not every game has the same winner, and
        // metric values differ across games.
        Assert.Equal(400, serial.Outcomes.Length);
        Assert.True(serial.Outcomes.Select(o => o.Metrics["totalScore"]).Distinct().Count() > 1);
    }

    [Fact]
    public void RerunningTheSameOptionsIsByteStableAndRecordsEveryGame()
    {
        var engine = PigWithMetrics();
        var a = BalanceLab.Run(engine, new BalanceOptions(Games: 200, Seed: 3));
        var b = BalanceLab.Run(engine, new BalanceOptions(Games: 200, Seed: 3));

        Assert.True(a.Outcomes.Select(Flatten).SequenceEqual(b.Outcomes.Select(Flatten)));
        Assert.Equal(200, a.Outcomes.Length);
        Assert.All(a.Outcomes, o => Assert.Equal(OutcomeStatus.Ok, o.Status));   // pig is clean
        Assert.Empty(a.Flagged);
    }
}
