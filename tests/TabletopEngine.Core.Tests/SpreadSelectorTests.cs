using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using TabletopEngine.Definitions;
using Xunit;

namespace TabletopEngine.Core.Tests;

/// <summary>The <c>spread</c> selector source: a bounded graph closure over a <c>tables</c>-defined
/// adjacency (docs/engine-design/09-spatial-extension.md). It resolves through the same
/// <see cref="Evaluator.ResolveSelector"/> that <c>chooseEntity</c> / Options / <c>LegalActions</c>
/// use, so a candidate set or a scoring input can come from a graph walk.</summary>
public class SpreadSelectorTests
{
    // A 5-cell board laid out as a path 0-1-2-3-4. `adj[s]` lists the neighbouring slots of slot s;
    // `seedRow` selects the cell at slot 2. Cells carry an int `team` prop for the region test.
    private const string BoardGame = """
    {
      "game": { "id": "spreadboard", "name": "Spread Board", "version": "1.0.0", "schema": 1, "seats": ["a"], "kinds": ["cell"] },
      "zones": [
        { "id": "deck", "layout": "list" },
        { "id": "board", "layout": "slots", "slots": 5 }
      ],
      "tables": { "adj": [[1], [0, 2], [1, 3], [2, 4], [3]], "seedRow": [[2]] },
      "entities": {
        "c0": { "kind": "cell", "props": { "team": 1 } },
        "c1": { "kind": "cell", "props": { "team": 1 } },
        "c2": { "kind": "cell", "props": { "team": 1 } },
        "c3": { "kind": "cell", "props": { "team": 2 } },
        "c4": { "kind": "cell", "props": { "team": 1 } }
      },
      "setup": {
        "components": [ { "zone": "deck", "kind": "cell", "count": 5 } ],
        "steps": [ { "op": "refill", "zone": "board", "from": "deck" } ]
      },
      "flow": { "start": "play", "phases": [ { "id": "play", "turns": { "first": "a" } } ] },
      "scoring": { "lines": [] }
    }
    """;

    private static readonly int[][] Adjacency = [[1], [0, 2], [1, 3], [2, 4], [3]];

    private static readonly ImmutableSortedDictionary<string, string> NoOptions =
        ImmutableSortedDictionary<string, string>.Empty;

    // An all-empty selector to build on with `with { ... }` (14 positional fields; Spread defaults null).
    private static Selector Empty => new(
        null, [], [], [], ImmutableSortedDictionary<string, PropMatch>.Empty, null, null, null, null, null,
        ImmutableSortedDictionary<string, IntMatch>.Empty, [], null, null);

    private static Target SeedAtSlotTwo() => new(null, Empty with
    {
        Zone = [new ZoneRef("board", null, null)],
        SlotIn = new SlotSet("seedRow", new ConstExpr(0)),
    });

    private static (GameEngine Engine, GameState State) Load()
    {
        var def = DefinitionJson.ReadDefinition(
            new Dictionary<string, string> { ["game.json"] = BoardGame }, out var report);
        Assert.True(report.IsValid, string.Join("; ", report.Diagnostics.Select(d => d.Code + " " + d.Message)));
        var load = GameEngine.Load(def);
        Assert.True(load.Report.IsValid, string.Join("; ", load.Report.Diagnostics.Select(d => d.Code + " " + d.Message)));
        return (load.Engine!, load.Engine!.NewGame(new GameSetup(1, NoOptions)));
    }

    [Fact]
    public void SpreadResolvesAdjacencyClosureBoundedByMaxSteps()
    {
        var (engine, state) = Load();

        var cellAtSlot = state.Entities.Values
            .Where(e => e.Zone.Value == "board" && e.Slot is not null)
            .ToImmutableSortedDictionary(e => e.Slot!.Value, e => e.Id);
        Assert.Equal(5, cellAtSlot.Count);

        var ev = new Evaluator(engine.Compiled, state);
        var env = EvalEnv.ForPlayer(null);

        Selector Spread(int maxSteps) =>
            Empty with { Spread = new SpreadSpec(SeedAtSlotTwo(), "adj", null, null, new ConstExpr(maxSteps)) };

        // maxSteps 1: the seed (slot 2) plus its immediate neighbours (slots 1 and 3).
        var near = ev.ResolveSelector(env, Spread(1));
        Assert.Equal(3, near.Length);
        Assert.Contains(cellAtSlot[1], near);
        Assert.Contains(cellAtSlot[2], near);
        Assert.Contains(cellAtSlot[3], near);

        // maxSteps 2 reaches the whole path; a bound past the board stays bounded (terminates).
        Assert.Equal(5, ev.ResolveSelector(env, Spread(2)).Length);
        Assert.Equal(5, ev.ResolveSelector(env, Spread(99)).Length);
    }

    [Fact]
    public void SpreadEnterAndLandResolveAConnectedSameTeamRegion()
    {
        var (engine, state) = Load();

        var cellBySlot = state.Entities.Values
            .Where(e => e.Zone.Value == "board" && e.Slot is not null)
            .ToImmutableSortedDictionary(e => e.Slot!.Value, e => e);
        int TeamAt(int slot) => engine.Compiled.Entities[cellBySlot[slot].Def].Props["team"].Number!.Value;

        // Independently compute the same-team component reachable from slot 2 (the region spread should match).
        var seedTeam = TeamAt(2);
        var expectedSlots = new List<int>();
        var queue = new List<int> { 2 };
        while (queue.Count > 0)
        {
            var slot = queue[0];
            queue.RemoveAt(0);
            if (TeamAt(slot) != seedTeam || expectedSlots.Contains(slot))
            {
                continue;
            }

            expectedSlots.Add(slot);
            queue.AddRange(Adjacency[slot]);
        }

        // spread with enter == land == "team == seedTeam": a connected same-team region.
        var sameTeam = new CompareCond(CompareOp.Eq, new PropExpr("team", new EntityRef("$it", null, null)), new ConstExpr(seedTeam));
        var region = Empty with { Spread = new SpreadSpec(SeedAtSlotTwo(), "adj", sameTeam, sameTeam, null) };

        var got = new Evaluator(engine.Compiled, state).ResolveSelector(EvalEnv.ForPlayer(null), region);

        Assert.Equal(expectedSlots.Count, got.Length);
        foreach (var slot in expectedSlots)
        {
            Assert.Contains(cellBySlot[slot].Id, got);
        }
        // Sanity: the region is a proper, connected subset (the team-2 cell blocks the rest of the path).
        Assert.True(expectedSlots.Count is >= 1 and <= 5);
    }

    /// <summary>A <c>spread</c> can be SEEDED from the fold element <c>$it</c> — the case a scoring
    /// <c>sum</c>/<c>groups</c> or a selector <c>if</c> needs, where the current entity is bound only
    /// as <c>env.It</c>. The seed is a <see cref="Target"/>, and <see cref="Evaluator.ResolveTarget"/>
    /// now resolves <c>$it</c> to that element (mirroring <c>ResolveEntity</c>), so the walk starts at
    /// the scored cell. Before this fix the seed resolved to the empty set and every per-cell board
    /// score was silently 0 (Harmonies forced it; docs/vocabulary-changes.md).</summary>
    [Fact]
    public void SpreadSeedsFromTheFoldElementIt()
    {
        var (engine, state) = Load();

        var cellAtSlot = state.Entities.Values
            .Where(e => e.Zone.Value == "board" && e.Slot is not null)
            .ToImmutableSortedDictionary(e => e.Slot!.Value, e => e.Id);

        var ev = new Evaluator(engine.Compiled, state);
        var seedIt = Empty with { Spread = new SpreadSpec(new Target("$it", null), "adj", null, null, new ConstExpr(1)) };

        // $it bound to the cell at slot 2, as a sum/selector fold binds its element. The walk starts
        // at slot 2 and reaches its immediate neighbours (slots 1 and 3).
        var near = ev.ResolveSelector(EvalEnv.ForPlayer(null) with { It = cellAtSlot[2] }, seedIt);
        Assert.Equal(3, near.Length);
        Assert.Contains(cellAtSlot[1], near);
        Assert.Contains(cellAtSlot[2], near);
        Assert.Contains(cellAtSlot[3], near);

        // Seeding from a different element starts the walk elsewhere (slot 0 reaches only 0 and 1).
        var fromEnd = ev.ResolveSelector(EvalEnv.ForPlayer(null) with { It = cellAtSlot[0] }, seedIt);
        Assert.Equal(2, fromEnd.Length);
        Assert.Contains(cellAtSlot[0], fromEnd);
        Assert.Contains(cellAtSlot[1], fromEnd);

        // With no $it in scope the seed simply has nothing — empty, not a fault.
        Assert.Empty(ev.ResolveSelector(EvalEnv.ForPlayer(null), seedIt));
    }

    /// <summary>A <see cref="Target"/> can also name the CARRYING entity <c>$this</c> (env.This),
    /// mirroring how <see cref="Evaluator.ResolveEntity"/> resolves <c>$this</c> for an EntityRef. The
    /// forcing case is Everdell's <c>giveUp { from: "$this" }</c> discount price (Crane, Innkeeper):
    /// <c>GiveUp.From</c> is a <see cref="Target"/> naming the card being surrendered, and before this
    /// it resolved to the empty set — an unpayable give-up, so the discount could never be taken.
    /// See docs/vocabulary-changes.md.</summary>
    [Fact]
    public void ResolveTargetResolvesThisToTheCarrier()
    {
        var (engine, state) = Load();

        var cellAtSlot = state.Entities.Values
            .Where(e => e.Zone.Value == "board" && e.Slot is not null)
            .ToImmutableSortedDictionary(e => e.Slot!.Value, e => e.Id);

        var ev = new Evaluator(engine.Compiled, state);
        var thisTarget = new Target("$this", null);

        // $this bound as the carrier resolves to exactly that entity (as $it resolves to env.It).
        var resolved = ev.ResolveTarget(EvalEnv.ForPlayer(null) with { This = cellAtSlot[2] }, thisTarget);
        Assert.Equal(cellAtSlot[2], Assert.Single(resolved));

        // With no $this in scope it is empty — not a fault.
        Assert.Empty(ev.ResolveTarget(EvalEnv.ForPlayer(null), thisTarget));
    }
}
