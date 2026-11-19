using TabletopEngine.Testing;

namespace EverdellDuo.Tests;

/// <summary>Slice 11: random Everdell Duo games pass every correctness invariant — engine faults,
/// unexpected rejections, counter bounds, entity conservation, no dead ends, view leaks, and the
/// author's <c>checks.invariants</c> (80 cards and 6 workers conserved). The headline 10,000-game run
/// is the <c>simulate</c> CLI proof reported in the build log; this committed test re-checks a smaller
/// but still substantial sample so the invariants cannot silently regress.
/// docs/engine-design/07-build-order.md slice 11.</summary>
public class FuzzTests
{
    [Fact]
    public void RandomGamesPassEveryInvariant()
    {
        var engine = EverdellGame.Load();
        var report = Simulator.Fuzz(engine, 1000, 1);

        Assert.True(report.FailureReasons.IsEmpty,
            $"{report.FailureReasons.Length} invariant failure(s): " +
            string.Join(" | ", report.FailureReasons.Take(5)));
        Assert.Equal(1000, report.Games);
        Assert.True(report.MeanGameMs > 0, "instrumentation ran");
    }
}
