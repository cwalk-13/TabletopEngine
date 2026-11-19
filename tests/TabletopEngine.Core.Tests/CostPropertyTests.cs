using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using TabletopEngine.Definitions;

namespace TabletopEngine.Core.Tests;

/// <summary>docs/engine-design/07-build-order.md slice 6: "A property test over random costs and
/// modifier sets: whenever canPay is true every path through the plan commits, and whenever it is
/// false pay fails and changes nothing." The raw <c>buy</c> action is <c>seq[ pay, gain marker ]</c>,
/// so the marker is gained exactly when the payment commits; <c>check</c> is a free action gated on
/// <c>canPay</c>, so its legality is canPay. Each scenario is driven along several random pick-paths.</summary>
public class CostPropertyTests
{
    private static readonly ImmutableSortedDictionary<string, string> Empty =
        ImmutableSortedDictionary.Create<string, string>(StringComparer.Ordinal);

    private static readonly string[] Resources = ["berry", "twig", "resin"];

    [Fact]
    public void CanPayMatchesWhetherEveryPlanPathCommits()
    {
        var rng = new Random(20_261_117);
        var scenarios = 0;
        var canPayTrue = 0;
        var asked = 0;

        for (var i = 0; i < 300; i++)
        {
            var json = RandomScenario(rng);
            var engine = Load(json);
            var start = engine.NewGame(new GameSetup((ulong)i, Empty));
            var canPay = engine.LegalActions(start).Any(a => a.Type == "check");
            scenarios++;
            if (canPay)
            {
                canPayTrue++;
            }

            for (var path = 0; path < 5; path++)
            {
                var (committed, final, everAsked) = Drive(engine, start, new Random(rng.Next()));
                asked += everAsked ? 1 : 0;

                // The invariant: the payment commits (marker gained) exactly when canPay is true, on
                // every pick-path. No reachable state is a dead end, and no path commits what canPay denied.
                Assert.Equal(canPay, committed);

                if (!committed)
                {
                    AssertNothingChanged(start, final);         // a failed pay leaves counters and zones untouched
                }
                else
                {
                    AssertOnlySpent(start, final);              // resources only decrease; nothing went negative
                }
            }
        }

        // The random corpus must actually exercise both outcomes and real (asked) decisions, or the
        // property proves nothing.
        Assert.InRange(canPayTrue, 1, scenarios - 1);
        Assert.True(asked > 0, "no scenario ever reached a real payment decision");
    }

    /// <summary>Applies <c>buy</c> and resolves every pending choice with a uniformly random legal
    /// pick until the action is over. Returns whether the payment committed (the marker counter), the
    /// final state, and whether any real decision was asked.</summary>
    private static (bool Committed, GameState Final, bool Asked) Drive(GameEngine engine, GameState state, Random rng)
    {
        var buy = new GameAction(new PlayerId("a"), "buy", Empty);
        var result = engine.Apply(state, buy);
        Assert.Equal(ApplyStatus.Applied, result.Status);
        state = result.State;

        var asked = false;
        var guard = 0;
        while (state.Decision is { Kind: DecisionKind.Choice } decision)
        {
            asked = true;
            var options = engine.LegalActions(state).Where(a => a.Type == "choose").Select(a => a.Args["pick"]).ToImmutableArray();
            Assert.False(options.IsEmpty, "a pending choice offered no options (a dead end)");
            var pick = options[rng.Next(options.Length)];
            var choose = new GameAction(decision.Player, "choose", Empty.SetItem("pick", pick));
            var step = engine.Apply(state, choose);
            Assert.Equal(ApplyStatus.Applied, step.Status);
            state = step.State;
            Assert.True(++guard < 100, "payment did not terminate");
        }

        return (state.Players[new PlayerId("a")].Counters.GetValueOrDefault("marker") == 1, state, asked);
    }

    private static void AssertNothingChanged(GameState before, GameState after)
    {
        foreach (var counter in Resources)
        {
            Assert.Equal(Read(before, counter), Read(after, counter));
        }

        Assert.Equal(0, Read(after, "marker"));
        Assert.Equal(Count(before, "discard"), Count(after, "discard"));
        Assert.Equal(Count(before, "attached"), Count(after, "attached"));
        Assert.Equal(Count(before, "hand:a"), Count(after, "hand:a"));
    }

    private static void AssertOnlySpent(GameState before, GameState after)
    {
        foreach (var counter in Resources)
        {
            var spent = Read(before, counter) - Read(after, counter);
            Assert.InRange(spent, 0, Read(before, counter));    // resources only go down, never below zero
        }
    }

    private static int Read(GameState state, string counter) =>
        state.Players[new PlayerId("a")].Counters.GetValueOrDefault(counter);

    private static int Count(GameState state, string zone) =>
        state.Zones.TryGetValue(new ZoneId(zone), out var list) ? list.Count(x => x is not null) : 0;

    // ---- Random scenario generation ------------------------------------------------------

    private static string RandomScenario(Random rng)
    {
        var berry = rng.Next(0, 5);
        var twig = rng.Next(0, 5);
        var resin = rng.Next(0, 5);
        var handCount = rng.Next(0, 4);

        var modifiers = rng.Next(0, 3);
        var buildingDefs = new StringBuilder();
        var cityComponents = new StringBuilder();
        for (var m = 0; m < modifiers; m++)
        {
            buildingDefs.Append(CultureInfo.InvariantCulture, $$"""
                "m{{m}}": { "kind": "building", "abilities": [
                  { "type": "costModifier", "id": "m{{m}}", "appliesTo": { "kind": "card" }{{Group(rng)}},
                    "change": {{RandomChange(rng)}} } ] },
                """);
            cityComponents.Append(CultureInfo.InvariantCulture, $$"""{ "zone": "city", "def": "m{{m}}", "perSeat": true },""");
        }

        var cost = RandomCost(rng, handCount);
        var handComponent = handCount > 0
            ? $$"""{ "zone": "hand", "def": "trinket", "count": {{handCount}}, "perSeat": true },"""
            : "";

        return $$"""
        {
          "game": { "id": "costprop", "name": "Cost Prop", "version": "1.0.0", "schema": 1,
                    "seats": ["a", "b"], "kinds": ["card", "building", "token"] },
          "counters": [
            { "id": "berry", "scope": "player", "start": {{berry}} },
            { "id": "twig", "scope": "player", "start": {{twig}} },
            { "id": "resin", "scope": "player", "start": {{resin}} },
            { "id": "marker", "scope": "player", "start": 0 } ],
          "counterGroups": { "resource": ["berry", "twig", "resin"] },
          "zones": [
            { "id": "city", "per": "player", "layout": "list", "active": true },
            { "id": "hand", "per": "player", "layout": "list" },
            { "id": "target", "layout": "list" },
            { "id": "attached", "layout": "list" },
            { "id": "discard", "layout": "list" }
          ],
          "entities": {
            {{buildingDefs}}
            "trinket": { "kind": "token" },
            "widget": { "kind": "card", "cost": {{cost}} }
          },
          "actions": [
            { "id": "buy", "slot": "main", "effect": { "op": "seq", "steps": [
                { "op": "pay", "for": { "the": { "zone": "target", "kind": "card" } } },
                { "op": "gain", "counter": "marker", "amount": 1 } ] } },
            { "id": "check", "slot": "free", "require": { "canPay": { "the": { "zone": "target", "kind": "card" } } },
              "effect": { "op": "gain", "counter": "marker", "amount": 1 } }
          ],
          "setup": { "components": [
            {{cityComponents}}
            {{handComponent}}
            { "zone": "target", "def": "widget" }
          ] },
          "flow": { "start": "play", "phases": [ { "id": "play", "turns": { "first": "a" } } ] },
          "scoring": { "lines": [ { "id": "m", "value": { "counter": "marker", "of": "$you" } } ] }
        }
        """;
    }

    private static string Group(Random rng) => rng.Next(0, 3) == 0 ? ", \"group\": \"g1\"" : "";

    private static string RandomChange(Random rng) => rng.Next(0, 3) switch
    {
        0 => $$"""{ "type": "reduce", "counters": {{RandomCounters(rng, 0, 2)}}, "any": {{rng.Next(0, 3)}} }""",
        1 => $$"""{ "type": "substitute", "group": "resource", "count": {{rng.Next(1, 3)}} }""",
        _ => $$"""{ "type": "replace", "with": { "counters": {{RandomCounters(rng, 1, 2)}} } }""",
    };

    private static string RandomCost(Random rng, int handCount)
    {
        var counters = RandomCounters(rng, 0, 3);
        var giveUp = handCount > 0 && rng.Next(0, 3) == 0
            ? $$""", "giveUp": [ { "from": { "zone": "hand:$you" }, "to": "discard", "count": {{rng.Next(1, handCount + 1)}} } ]"""
            : "";
        return $$"""{ "counters": {{counters}}{{giveUp}} }""";
    }

    /// <summary>A random counter map over the three resources with each value in [minEach, maxEach];
    /// a zero value drops the key, so the map may be empty.</summary>
    private static string RandomCounters(Random rng, int minEach, int maxEach)
    {
        var parts = new List<string>();
        foreach (var counter in Resources)
        {
            var value = rng.Next(minEach, maxEach + 1);
            if (value > 0)
            {
                parts.Add($"\"{counter}\": {value.ToString(CultureInfo.InvariantCulture)}");
            }
        }

        return "{ " + string.Join(", ", parts) + " }";
    }

    private static GameEngine Load(string json)
    {
        var def = DefinitionJson.ReadDefinition(new Dictionary<string, string> { ["game.json"] = json }, out var report);
        Assert.Empty(report.Diagnostics);
        var load = GameEngine.Load(def);
        Assert.True(load.Report.IsValid, string.Join("; ", load.Report.Diagnostics.Select(d => d.Code + " " + d.Message)));
        Assert.NotNull(load.Engine);
        return load.Engine!;
    }
}
