using TabletopEngine.Testing;

namespace CrazyEights.Tests;

/// <summary>Slice 12, the anti-drift gate: a full second game — Crazy Eights for three seats —
/// authored as definition files only, after Everdell Duo was complete and the engine frozen. It
/// proves the vocabulary Everdell shaped is general, not Everdell-shaped. These committed tests are
/// the CI-enforced form of the <c>validate</c> and <c>simulate</c> CLI proofs reported in the build
/// log. docs/engine-design/07-build-order.md, "Anti-drift criterion".</summary>
public class GateTests
{
    /// <summary>The definition loads and validates with no errors: 2 actions (play, draw) over the
    /// full 52-card deck.</summary>
    [Fact]
    public void DefinitionValidates()
    {
        var engine = CrazyEightsGame.Load();

        Assert.Equal("crazy-eights", engine.Definition.Game.Id);
        Assert.Equal(3, engine.Definition.Game.Seats.Length);
        Assert.Equal(2, engine.Definition.Actions.Length);
        Assert.Equal(52, engine.Definition.Entities.Count);
    }

    /// <summary>Random games pass every correctness invariant — engine faults, unexpected rejections,
    /// counter bounds, entity (52-card) conservation, no dead ends, view leaks, and the author's
    /// <c>checks.invariants</c>. Every game terminates (a hand empties) well within the action cap,
    /// and random play reaches every effect node (no dead content). The headline 3×10,000-game run
    /// is the <c>simulate</c> CLI proof in the build log; this committed sample re-checks it so the
    /// invariants cannot silently regress.</summary>
    [Fact]
    public void RandomGamesPassEveryInvariant()
    {
        var engine = CrazyEightsGame.Load();
        var report = Simulator.Fuzz(engine, 2000, 1);

        Assert.True(report.FailureReasons.IsEmpty,
            $"{report.FailureReasons.Length} invariant failure(s): " +
            string.Join(" | ", report.FailureReasons.Take(5)));
        Assert.Equal(2000, report.Games);
        Assert.True(report.NodesNeverReached.IsEmpty,
            "random play left effect nodes unreached: " + string.Join(", ", report.NodesNeverReached));
        Assert.True(report.MeanGameMs > 0, "instrumentation ran");
    }
}
