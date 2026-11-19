using TabletopEngine.Testing;

namespace EverdellDuo.Tests;

/// <summary>Slice 14 (docs/engine-design/08-simulation-and-balance.md): BalanceLab plays real Everdell
/// Duo games through the same fuzz loop, now recording a GameOutcome row per game, with no added
/// faults over the slice-11 correctness fuzz. The committed run is the same substantial 1,000-game
/// sample FuzzTests proves clean; the headline 10,000-game run is reported in the build log.</summary>
public class BalanceTests
{
    [Fact]
    public void BalanceRunsRecordEveryGameWithNoAddedFaults()
    {
        var engine = EverdellGame.Load();
        var run = BalanceLab.Run(engine, new BalanceOptions(Games: 1000, Seed: 1));

        Assert.Equal(1000, run.Outcomes.Length);

        // No added faults over slice 11: these are the same per-game seeds FuzzTests runs invariant-clean,
        // so every row is OK and nothing is flagged for the integrity layer.
        var nonOk = run.Outcomes.Where(o => o.Status != OutcomeStatus.Ok).ToList();
        Assert.True(
            nonOk.Count == 0,
            $"{nonOk.Count} non-OK outcome(s): " + string.Join(" | ", nonOk.Take(5).Select(o => $"#{o.Index} {o.Status} {o.FailureCode}")));
        Assert.Empty(run.Flagged);

        // The built-in collectors populated every row: a finished game scored both seats and took turns.
        Assert.All(run.Outcomes, o =>
        {
            Assert.Equal(2, o.Totals.Count);
            Assert.Equal(2, o.ScoreLines.Count);
            Assert.True(o.Actions > 0);
            Assert.NotEqual("", o.EndPhase);
        });

        // Both seats win some games — the seat-advantage signal the report is built on exists.
        var winners = run.Outcomes.Where(o => o.WinnerSeat is { }).Select(o => o.WinnerSeat!.Value).Distinct().ToList();
        Assert.True(winners.Count >= 2, "expected both seats to win at least one of 1,000 games");

        // Everdell declares checks.metrics (added in slice 15), so every row carries the declared
        // payload: per-game event counts and per-seat gauges keyed id:<seat>.
        Assert.All(run.Outcomes, o =>
        {
            Assert.Contains("cardsPlayed", o.Metrics.Keys);
            Assert.Contains("workersPlaced", o.Metrics.Keys);
            Assert.Contains("finalCitySize:hare", o.Metrics.Keys);
            Assert.Contains("leftoverResources:tortoise", o.Metrics.Keys);
        });

        // Node coverage was aggregated across all games (hits parallel to the node paths).
        Assert.Equal(run.Coverage.NodePaths.Length, run.Coverage.Hits.Length);
        Assert.True(run.Coverage.Hits.Length > 0);
        Assert.Contains(run.Coverage.Hits, h => h > 0);
    }
}
