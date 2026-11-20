using System.Collections.Immutable;
using TabletopEngine.Core;
using TabletopEngine.Testing;

namespace Harmonies.Tests;

/// <summary>The spatial gate: Harmonies, authored as definition files only, and the first game to
/// drive the landed Layer-1 <c>spread</c> from committed data (docs/engine-design/09-spatial-extension.md).
/// Authoring it exposed the one gap that blocked every board scorer — <c>spread</c> could not be
/// seeded from the fold element <c>$it</c> — which is now fixed as a general vocabulary change
/// (docs/vocabulary-changes.md, 2026-11-20). With that, the rulebook's Buildings score is authorable
/// in pure data; these tests validate it, fuzz it, and independently cross-check the
/// <c>spread</c>-computed score — correct, not merely fault-free. (Trees/Mountains, Fields/Islands,
/// River and Animal cards still need the distance / partition / pattern primitives the build-log
/// proposes.)</summary>
public class GateTests
{
    /// <summary>The definition loads and validates: 2 seats, 1 action (place), 121 entity defs
    /// (120 tokens + the cell), and the spread-based Buildings score line.</summary>
    [Fact]
    public void DefinitionValidates()
    {
        var engine = HarmoniesGame.Load();

        Assert.Equal("harmonies", engine.Definition.Game.Id);
        Assert.Equal(2, engine.Definition.Game.Seats.Length);
        Assert.Single(engine.Definition.Actions);
        Assert.Equal(121, engine.Definition.Entities.Count);
        Assert.Contains(engine.Definition.Scoring.Lines, l => l.Id == "buildings");
    }

    /// <summary>Random games pass every correctness invariant — engine faults, unexpected rejections,
    /// counter bounds, entity conservation (120 tokens, 38 cells), no dead ends, view leaks, and the
    /// author's <c>checks.invariants</c> (tokens/cells conserved, filled cells == discarded tokens).
    /// Every game terminates (pouch empties or a board reaches its last two cells) well within the
    /// action cap, and random play reaches every effect node. The headline multi-seed run is the
    /// <c>simulate</c> CLI proof in the build log; this committed sample re-checks it so the
    /// invariants cannot silently regress.</summary>
    [Fact]
    public void RandomGamesPassEveryInvariant()
    {
        var engine = HarmoniesGame.Load();
        var report = Simulator.Fuzz(engine, 1000, 1);

        Assert.True(report.FailureReasons.IsEmpty,
            $"{report.FailureReasons.Length} invariant failure(s): " +
            string.Join(" | ", report.FailureReasons.Take(5)));
        Assert.Equal(1000, report.Games);
        Assert.True(report.NodesNeverReached.IsEmpty,
            "random play left effect nodes unreached: " + string.Join(", ", report.NodesNeverReached));
        Assert.True(report.MeanGameMs > 0, "instrumentation ran");
    }

    // The radius-2 hex adjacency, re-authored here as the INDEPENDENT reference the engine's
    // `spread` is checked against (never read from the definition — that would check it against
    // itself). Must match games/harmonies/zones.json : tables.hexAdj.
    private static readonly int[][] HexAdj =
    [
        [1, 3, 4], [0, 2, 4, 5], [1, 5, 6], [0, 4, 7, 8], [0, 1, 3, 5, 8, 9],
        [1, 2, 4, 6, 9, 10], [2, 5, 10, 11], [3, 8, 12], [3, 4, 7, 9, 12, 13],
        [4, 5, 8, 10, 13, 14], [5, 6, 9, 11, 14, 15], [6, 10, 15], [7, 8, 13, 16],
        [8, 9, 12, 14, 16, 17], [9, 10, 13, 15, 17, 18], [10, 11, 14, 18],
        [12, 13, 17], [13, 14, 16, 18], [14, 15, 17],
    ];

    // The Buildings rule (rulebook p.9) computed by hand: 5 points per red (colour 6) cell adjacent
    // to >= 3 differently-coloured non-empty neighbours. This is the reference the data-authored
    // `spread` score (seeded per red cell from $it) must equal.
    private static int ReferenceBuildings(IReadOnlyDictionary<int, int> terrainBySlot)
    {
        var total = 0;
        foreach (var (slot, color) in terrainBySlot)
        {
            if (color != 6)
            {
                continue;
            }

            var colours = new HashSet<int>();
            foreach (var nbr in HexAdj[slot])
            {
                var c = terrainBySlot.TryGetValue(nbr, out var cc) ? cc : 0;
                if (c is >= 1 and <= 6)
                {
                    colours.Add(c);
                }
            }

            if (colours.Count >= 3)
            {
                total += 5;
            }
        }

        return total;
    }

    /// <summary>The heart of the gate: the Buildings score is authored entirely in data as a
    /// per-red-cell <c>spread</c> (seed = <c>$it</c>, maxSteps 1) over the hex board. Playing many
    /// random games to completion and recomputing the rule independently, the engine's data-authored
    /// score matches the reference EVERY time — and across the sample the rule actually fires
    /// (positive scores occur), so the <c>$it</c>-seeded spatial scoring is proven correct in
    /// committed data. Before the vocabulary fix this returned 0 for every board (the seed resolved
    /// empty); the cross-check is what caught it.</summary>
    [Fact]
    public void SpreadBuildingScoreMatchesIndependentReference()
    {
        var engine = HarmoniesGame.Load();
        var checkedSeats = 0;
        var positiveScores = 0;

        for (var seed = 1UL; seed <= 24; seed++)
        {
            var state = engine.NewGame(new GameSetup(seed, ImmutableSortedDictionary<string, string>.Empty));
            var rng = new Random((int)seed);

            var guard = 0;
            while (state.Result is null && guard++ < 200)
            {
                var legal = engine.LegalActions(state);
                Assert.NotEmpty(legal); // never a dead end
                var result = engine.Apply(state, legal[rng.Next(legal.Length)]);
                Assert.Equal(ApplyStatus.Applied, result.Status);
                state = result.State;
            }

            Assert.NotNull(state.Result);

            foreach (var seat in engine.Definition.Game.Seats)
            {
                var terrain = state.Entities.Values
                    .Where(e => e.Def == "cell" && e.Owner is { } o && o.Value == seat && e.Slot is not null)
                    .ToDictionary(e => e.Slot!.Value, e => e.Counters.GetValueOrDefault("terrain", 0));

                var expected = ReferenceBuildings(terrain);
                var actual = state.Result!.Scores[new PlayerId(seat)].Lines.GetValueOrDefault("buildings", 0);

                Assert.Equal(expected, actual);
                checkedSeats++;
                if (expected > 0)
                {
                    positiveScores++;
                }
            }
        }

        Assert.Equal(48, checkedSeats); // 24 seeds x 2 seats, all cross-checked
        Assert.True(positiveScores > 0,
            "no game in the sample produced a positive Buildings score — the $it-seeded spread was never exercised");
    }
}
