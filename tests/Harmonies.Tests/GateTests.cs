using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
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
        foreach (var line in new[] { "buildings", "fields", "islands", "river" })
        {
            Assert.Contains(engine.Definition.Scoring.Lines, l => l.Id == line);
        }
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

    // ---- Independent references for each scoring, computed by hand over HexAdj ----

    // Buildings (p.9): 5 per red (6) cell adjacent to >= 3 differently-coloured non-empty neighbours.
    private static int ReferenceBuildings(IReadOnlyDictionary<int, int> terrain)
    {
        var total = 0;
        foreach (var (slot, color) in terrain)
        {
            if (color != 6)
            {
                continue;
            }

            var colours = new HashSet<int>();
            foreach (var nbr in HexAdj[slot])
            {
                var c = terrain.GetValueOrDefault(nbr, 0);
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

    // The slots whose terrain satisfies the predicate — a member set for the component references.
    private static HashSet<int> Members(IReadOnlyDictionary<int, int> terrain, Func<int, bool> isMember) =>
        terrain.Where(kv => isMember(kv.Value)).Select(kv => kv.Key).ToHashSet();

    // Connected components of the member slots over HexAdj.
    private static List<List<int>> RefComponents(HashSet<int> members)
    {
        var visited = new HashSet<int>();
        var components = new List<List<int>>();
        foreach (var start in members.OrderBy(s => s))
        {
            if (!visited.Add(start))
            {
                continue;
            }

            var component = new List<int>();
            var queue = new Queue<int>();
            queue.Enqueue(start);
            while (queue.Count > 0)
            {
                var slot = queue.Dequeue();
                component.Add(slot);
                foreach (var nbr in HexAdj[slot])
                {
                    if (members.Contains(nbr) && visited.Add(nbr))
                    {
                        queue.Enqueue(nbr);
                    }
                }
            }

            components.Add(component);
        }

        return components;
    }

    // Fields (p.9): 5 per contiguous yellow group of size >= 2. Islands (p.9): 5 per non-blue component.
    private static int RefComponentScore(HashSet<int> members, int minSize) =>
        RefComponents(members).Count(c => c.Count >= minSize) * 5;

    // The max component diameter (cells on the longest shortest path, ends included) — the river length.
    private static int RefDiameter(HashSet<int> members)
    {
        var best = 0;
        foreach (var component in RefComponents(members))
        {
            var comp = component.ToHashSet();
            var diameterEdges = 0;
            foreach (var start in component)
            {
                var dist = new Dictionary<int, int> { [start] = 0 };
                var queue = new Queue<int>();
                queue.Enqueue(start);
                while (queue.Count > 0)
                {
                    var slot = queue.Dequeue();
                    diameterEdges = Math.Max(diameterEdges, dist[slot]);
                    foreach (var nbr in HexAdj[slot])
                    {
                        if (comp.Contains(nbr) && !dist.ContainsKey(nbr))
                        {
                            dist[nbr] = dist[slot] + 1;
                            queue.Enqueue(nbr);
                        }
                    }
                }
            }

            best = Math.Max(best, component.Count == 0 ? 0 : diameterEdges + 1);
        }

        return best;
    }

    // River points (p.9): 0,2,5,8,11,15 for lengths 1..6, then +4 per cell beyond 6.
    private static int RiverPoints(int d)
    {
        int Step(int k) => d >= k ? 1 : 0;
        return (2 * Step(2)) + (3 * Step(3)) + (3 * Step(4)) + (3 * Step(5)) + (4 * Step(6)) + (4 * Math.Max(0, d - 6));
    }

    /// <summary>The heart of the gate: all four board scorings are authored entirely in data over the
    /// hex board — Buildings as a per-cell <c>spread</c> (seed <c>$it</c>), Fields and Islands as
    /// <c>components</c> (connected-component counts), the River as <c>diameter</c> (longest shortest
    /// path). Playing many random games to completion and recomputing each rule independently, the
    /// engine's data-authored scores match the references EVERY time, and across the sample every rule
    /// actually fires — so the landed spatial reductions are proven correct in committed data, not
    /// merely crash-free.</summary>
    [Fact]
    public void SpatialScoresMatchIndependentReferences()
    {
        var engine = HarmoniesGame.Load();
        var checkedSeats = 0;
        var fired = new Dictionary<string, int> { ["buildings"] = 0, ["fields"] = 0, ["islands"] = 0, ["river"] = 0 };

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

                var expected = new Dictionary<string, int>
                {
                    ["buildings"] = ReferenceBuildings(terrain),
                    ["fields"] = RefComponentScore(Members(terrain, t => t == 5), 2),
                    ["islands"] = RefComponentScore(Members(terrain, t => t != 1), 1),
                    ["river"] = RiverPoints(RefDiameter(Members(terrain, t => t == 1))),
                };

                var lines = state.Result!.Scores[new PlayerId(seat)].Lines;
                foreach (var (id, value) in expected)
                {
                    Assert.Equal(value, lines.GetValueOrDefault(id, 0));
                    if (value > 0)
                    {
                        fired[id]++;
                    }
                }

                checkedSeats++;
            }
        }

        Assert.Equal(48, checkedSeats); // 24 seeds x 2 seats, all cross-checked
        foreach (var (id, count) in fired)
        {
            Assert.True(count > 0, $"the '{id}' scoring never produced a positive value — rule not exercised");
        }
    }
}
