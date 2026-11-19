using System.Collections.Immutable;
using TabletopEngine.Definitions;

namespace TabletopEngine.Core.Tests;

/// <summary>docs/engine-design/07-build-order.md slice 4: "One scenario test per op." A single
/// in-memory "ops lab" definition carries one action per op; each test applies that action and
/// asserts the state change, event or fizzle it produces.</summary>
public class OpScenarioTests
{
    // Components: four tokens in "bag" (e1..e4, stack so e1 is the top), one in "shelf" (e5).
    private const string OpsLab = """
    {
      "game": { "id": "opslab", "name": "Ops Lab", "version": "1.0.0", "schema": 1, "seats": ["a", "b"], "kinds": ["token"] },
      "counters": [
        { "id": "gold", "scope": "player", "start": 0 }
      ],
      "zones": [
        { "id": "bag", "layout": "stack" },
        { "id": "shelf", "layout": "list" },
        { "id": "slots", "layout": "slots", "slots": 3 },
        { "id": "store", "layout": "list" },
        { "id": "void", "layout": "list" }
      ],
      "entities": {
        "tok": {
          "kind": "token",
          "props": { "color": "red" },
          "abilities": [ { "type": "named", "name": "boost", "effect": { "op": "gain", "counter": "gold", "amount": 2, "to": "$you" } } ]
        }
      },
      "events": { "ping": { "fields": { "n": "number" } } },
      "procedures": {
        "addGold": {
          "params": [ { "name": "amt", "kind": "number" } ],
          "effect": { "op": "gain", "counter": "gold", "amount": { "var": "amt" }, "to": "$you" }
        }
      },
      "actions": [
        { "id": "moveOne", "slot": "main", "effect": { "op": "move", "what": { "zone": "bag", "top": 1 }, "to": "shelf", "bind": "m" } },
        { "id": "attachOne", "slot": "main", "effect": { "op": "attach", "what": { "zone": "bag", "top": 1 }, "to": { "the": { "zone": "shelf", "top": 1 } }, "zone": "store" } },
        { "id": "shuffleBag", "slot": "main", "effect": { "op": "shuffle", "zone": "bag" } },
        { "id": "refillSlots", "slot": "main", "effect": { "op": "refill", "zone": "slots", "from": "bag" } },
        { "id": "revealTop", "slot": "main", "effect": { "op": "reveal", "what": { "zone": "bag", "top": 1 } } },
        { "id": "rollDie", "slot": "main", "effect": { "op": "seq", "steps": [ { "op": "roll", "sides": 6, "bind": "r" }, { "op": "gain", "counter": "gold", "amount": { "var": "r" }, "to": "$you" } ] } },
        { "id": "rollZero", "slot": "main", "effect": { "op": "roll", "sides": 0, "bind": "r" } },
        { "id": "emitPing", "slot": "main", "effect": { "op": "emit", "event": "ping", "with": { "n": 5 } } },
        { "id": "forEachGain", "slot": "main", "effect": { "op": "forEach", "over": "players", "bind": "p", "effect": { "op": "gain", "counter": "gold", "amount": 1, "to": "$p" } } },
        { "id": "repeatGain", "slot": "main", "effect": { "op": "repeat", "times": 3, "effect": { "op": "gain", "counter": "gold", "amount": 1, "to": "$you" } } },
        { "id": "callAddGold", "slot": "main", "effect": { "op": "call", "procedure": "addGold", "args": { "amt": 4 } } },
        { "id": "invokeBoost", "slot": "main", "effect": { "op": "invoke", "target": { "the": { "zone": "bag", "kind": "token" } }, "ability": "boost" } },
        { "id": "letMove", "slot": "main", "effect": { "op": "seq", "steps": [ { "op": "let", "bind": "grabbed", "entities": { "zone": "bag", "top": 2 } }, { "op": "move", "what": "$grabbed", "to": "shelf" } ] } },
        { "id": "moveNothing", "slot": "main", "effect": { "op": "move", "what": { "zone": "void", "top": 1 }, "to": "shelf" } }
      ],
      "setup": {
        "components": [
          { "zone": "bag", "def": "tok", "count": 4 },
          { "zone": "shelf", "def": "tok", "count": 1 }
        ]
      },
      "flow": { "start": "play", "phases": [ { "id": "play", "turns": { "first": "a" } } ] },
      "scoring": { "lines": [ { "id": "gold", "value": { "counter": "gold", "of": "$you" } } ] }
    }
    """;

    private static readonly ImmutableSortedDictionary<string, string> NoOptions =
        ImmutableSortedDictionary.Create<string, string>(StringComparer.Ordinal);

    private static readonly ImmutableSortedDictionary<string, string> NoArgs =
        ImmutableSortedDictionary.Create<string, string>(StringComparer.Ordinal);

    private static GameEngine Load()
    {
        var def = DefinitionJson.ReadDefinition(new Dictionary<string, string> { ["game.json"] = OpsLab }, out var report);
        Assert.Empty(report.Diagnostics);
        var load = GameEngine.Load(def);
        Assert.True(load.Report.IsValid);
        Assert.NotNull(load.Engine);
        return load.Engine!;
    }

    private static (GameEngine Engine, GameState State) Fresh(ulong seed = 1)
    {
        var engine = Load();
        return (engine, engine.NewGame(new GameSetup(seed, NoOptions)));
    }

    private static ApplyResult Do(GameEngine engine, GameState state, string actionId)
    {
        var action = new GameAction(new PlayerId("a"), actionId, NoArgs);
        Assert.True(engine.CheckLegal(state, action).IsLegal, $"'{actionId}' was not legal.");
        var result = engine.Apply(state, action);
        Assert.Equal(ApplyStatus.Applied, result.Status);
        return result;
    }

    private static ImmutableArray<EntityId> Contents(GameState state, string zone) =>
        state.Zones[new ZoneId(zone)].Where(x => x is not null).Select(x => x!.Value).ToImmutableArray();

    [Fact]
    public void Move()
    {
        var (engine, state) = Fresh();
        var result = Do(engine, state, "moveOne");

        Assert.Contains(new EntityId(1), Contents(result.State, "shelf"));     // the bag's top card is now on the shelf
        Assert.DoesNotContain(new EntityId(1), Contents(result.State, "bag"));
        Assert.Equal(3, Contents(result.State, "bag").Length);
        Assert.Contains(result.Events, e => e.Name == "entityMoved");
    }

    [Fact]
    public void Attach()
    {
        var (engine, state) = Fresh();
        var result = Do(engine, state, "attachOne");

        var attached = result.State.Entities[new EntityId(1)];
        Assert.Equal(new EntityId(5), attached.Host);                          // attached beneath the shelf token
        Assert.Equal(new ZoneId("store"), attached.Zone);
        Assert.Contains(result.Events, e => e.Name == "entityAttached");
    }

    private static int[] Order(GameState state, string zone) =>
        Contents(state, zone).Select(e => e.Value).ToArray();

    [Fact]
    public void Shuffle()
    {
        var (engine, state) = Fresh(seed: 7);
        var result = Do(engine, state, "shuffleBag");
        var order = Order(result.State, "bag");

        Assert.Equal(new[] { 1, 2, 3, 4 }, order.OrderBy(v => v).ToArray());    // the same four tokens, permuted
        Assert.NotEqual(state.Rng, result.State.Rng);                          // the RNG advanced
        Assert.Contains(result.Events, e => e.Name == "zoneShuffled");

        // Determinism: the same seed shuffles to the same order.
        var (engine2, state2) = Fresh(seed: 7);
        Assert.Equal(order, Order(Do(engine2, state2, "shuffleBag").State, "bag"));

        // A different seed gives a different order, so the shuffle really reorders.
        var (engine3, state3) = Fresh(seed: 99);
        Assert.NotEqual(order, Order(Do(engine3, state3, "shuffleBag").State, "bag"));
    }

    [Fact]
    public void Refill()
    {
        var (engine, state) = Fresh();
        var result = Do(engine, state, "refillSlots");

        Assert.Equal(3, Contents(result.State, "slots").Length);               // three slots filled from the bag's top
        Assert.Single(Contents(result.State, "bag"));                          // one token left in the bag
        Assert.Contains(result.Events, e => e.Name == "entityMoved");
    }

    [Fact]
    public void Reveal()
    {
        var (engine, state) = Fresh();
        var result = Do(engine, state, "revealTop");

        var revealed = Assert.Single(result.Events, e => e.Name == "revealed");
        Assert.Equal(new[] { new EntityId(1) }, revealed.Fields["entities"].Entities.ToArray());
    }

    [Fact]
    public void Roll()
    {
        var (engine, state) = Fresh(seed: 3);
        var result = Do(engine, state, "rollDie");

        var gold = result.State.Players[new PlayerId("a")].Counters["gold"];
        Assert.InRange(gold, 1, 6);                                            // a d6 result, banked as gold
        Assert.NotEqual(state.Rng, result.State.Rng);
        Assert.Contains(result.Events, e => e.Name == "rolled");

        var (engine2, state2) = Fresh(seed: 3);
        Assert.Equal(gold, Do(engine2, state2, "rollDie").State.Players[new PlayerId("a")].Counters["gold"]);
    }

    [Fact]
    public void Emit()
    {
        var (engine, state) = Fresh();
        var result = Do(engine, state, "emitPing");

        var ping = Assert.Single(result.Events, e => e.Name == "ping");
        Assert.Equal(5, ping.Fields["n"].Number);
    }

    [Fact]
    public void ForEachFixed()
    {
        var (engine, state) = Fresh();
        var result = Do(engine, state, "forEachGain");

        Assert.Equal(1, result.State.Players[new PlayerId("a")].Counters["gold"]);
        Assert.Equal(1, result.State.Players[new PlayerId("b")].Counters["gold"]);   // every seat gained
    }

    [Fact]
    public void RepeatTimes()
    {
        var (engine, state) = Fresh();
        var result = Do(engine, state, "repeatGain");

        Assert.Equal(3, result.State.Players[new PlayerId("a")].Counters["gold"]);   // ran three times
    }

    [Fact]
    public void Call()
    {
        var (engine, state) = Fresh();
        var result = Do(engine, state, "callAddGold");

        Assert.Equal(4, result.State.Players[new PlayerId("a")].Counters["gold"]);   // the procedure saw its argument
    }

    [Fact]
    public void Invoke()
    {
        var (engine, state) = Fresh();
        var result = Do(engine, state, "invokeBoost");

        Assert.Equal(2, result.State.Players[new PlayerId("a")].Counters["gold"]);   // the token's named ability ran
        Assert.Contains(result.Events, e => e.Name == "abilityInvoked");
    }

    [Fact]
    public void LetBindsAnEntitySnapshot()
    {
        var (engine, state) = Fresh();
        var result = Do(engine, state, "letMove");

        Assert.Contains(new EntityId(1), Contents(result.State, "shelf"));      // both snapshotted cards moved
        Assert.Contains(new EntityId(2), Contents(result.State, "shelf"));
        Assert.Equal(2, Contents(result.State, "bag").Length);                  // two left in the bag
    }

    [Fact]
    public void MoveFromEmptyFizzles()
    {
        var (engine, state) = Fresh();
        var result = Do(engine, state, "moveNothing");

        var fizzle = Assert.Single(result.Events, e => e.Name == "fizzled");
        Assert.Equal("move", fizzle.Fields["op"].Text);
        Assert.Single(Contents(result.State, "shelf"));                        // nothing arrived on the shelf
    }

    [Fact]
    public void RollZeroSidesFizzles()
    {
        var (engine, state) = Fresh();
        var result = Do(engine, state, "rollZero");

        var fizzle = Assert.Single(result.Events, e => e.Name == "fizzled");
        Assert.Equal("roll", fizzle.Fields["op"].Text);
    }
}
