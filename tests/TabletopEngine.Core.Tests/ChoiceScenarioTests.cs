using System.Collections.Immutable;
using TabletopEngine.Definitions;

namespace TabletopEngine.Core.Tests;

/// <summary>docs/engine-design/07-build-order.md slice 5: scenario coverage for the choice ops, both
/// forms of <c>may</c>, <c>repeat</c> with <c>max</c>, chooser-order <c>forEach</c>, forced picks and
/// a free-action interrupt. One in-memory "choices lab" definition carries one action per feature.</summary>
public class ChoiceScenarioTests
{
    // pool holds gem1,gem2,gem3 as e1,e2,e3 (a list, so e1 is the top).
    private const string ChoicesLab = """
    {
      "game": { "id": "choiceslab", "name": "Choices Lab", "version": "1.0.0", "schema": 1, "seats": ["a", "b"], "kinds": ["gem"] },
      "counters": [
        { "id": "gold", "scope": "player", "start": 0 },
        { "id": "red", "scope": "player", "start": 0 },
        { "id": "blue", "scope": "player", "start": 0 }
      ],
      "counterGroups": { "coins": ["red", "blue"] },
      "zones": [
        { "id": "pool", "layout": "list" },
        { "id": "stash", "per": "player", "layout": "list" }
      ],
      "entities": {
        "gem1": { "kind": "gem", "props": { "value": 1 } },
        "gem2": { "kind": "gem", "props": { "value": 2 } },
        "gem3": { "kind": "gem", "props": { "value": 3 } }
      },
      "actions": [
        { "id": "pickOne", "slot": "main", "effect": { "op": "seq", "steps": [ { "op": "chooseEntity", "from": { "zone": "pool" }, "min": 1, "max": 1, "bind": "g" }, { "op": "move", "what": "$g", "to": { "zone": "stash", "of": "$you" } } ] } },
        { "id": "pickUpToTwo", "slot": "main", "effect": { "op": "seq", "steps": [ { "op": "chooseEntity", "from": { "zone": "pool" }, "min": 1, "max": 2, "bind": "g" }, { "op": "move", "what": "$g", "to": { "zone": "stash", "of": "$you" } } ] } },
        { "id": "pickCoins", "slot": "main", "effect": { "op": "seq", "steps": [ { "op": "chooseCounter", "from": "coins", "min": 2, "max": 2, "bind": "b" }, { "op": "gain", "bag": "b" } ] } },
        { "id": "pickBranch", "slot": "main", "effect": { "op": "chooseBranch", "options": [ { "id": "small", "effect": { "op": "gain", "counter": "gold", "amount": 1 } }, { "id": "big", "effect": { "op": "gain", "counter": "gold", "amount": 5 } } ] } },
        { "id": "mayGain", "slot": "main", "effect": { "op": "may", "effect": { "op": "gain", "counter": "gold", "amount": 3 } } },
        { "id": "mayPick", "slot": "main", "effect": { "op": "may", "effect": { "op": "seq", "steps": [ { "op": "chooseEntity", "from": { "zone": "pool" }, "min": 1, "max": 1, "bind": "g" }, { "op": "move", "what": "$g", "to": { "zone": "stash", "of": "$you" } } ] } } },
        { "id": "repeatUp", "slot": "main", "effect": { "op": "repeat", "max": 3, "effect": { "op": "gain", "counter": "gold", "amount": 2 } } },
        { "id": "chooseOrder", "slot": "main", "effect": { "op": "forEach", "over": { "zone": "pool" }, "order": "chooser", "bind": "g", "effect": { "op": "move", "what": "$g", "to": { "zone": "stash", "of": "$you" } } } },
        { "id": "forcedPick", "slot": "main", "effect": { "op": "seq", "steps": [ { "op": "chooseEntity", "from": { "zone": "pool", "top": 1 }, "min": 1, "max": 1, "bind": "g" }, { "op": "move", "what": "$g", "to": { "zone": "stash", "of": "$you" } } ] } },
        { "id": "freebie", "slot": "free", "effect": { "op": "gain", "counter": "gold", "amount": 1 } }
      ],
      "setup": { "components": [ { "zone": "pool", "kind": "gem", "count": 1 } ] },
      "flow": { "start": "play", "phases": [ { "id": "play", "turns": { "first": "a" } } ] },
      "scoring": { "lines": [ { "id": "gold", "value": { "counter": "gold", "of": "$you" } } ] }
    }
    """;

    private static readonly PlayerId A = new("a");

    private static readonly ImmutableSortedDictionary<string, string> NoOptions =
        ImmutableSortedDictionary.Create<string, string>(StringComparer.Ordinal);

    private static readonly ImmutableSortedDictionary<string, string> NoArgs =
        ImmutableSortedDictionary.Create<string, string>(StringComparer.Ordinal);

    private static (GameEngine Engine, GameState State) Fresh(ulong seed = 1)
    {
        var def = DefinitionJson.ReadDefinition(new Dictionary<string, string> { ["game.json"] = ChoicesLab }, out var report);
        Assert.Empty(report.Diagnostics);
        var load = GameEngine.Load(def);
        Assert.NotNull(load.Engine);
        return (load.Engine!, load.Engine!.NewGame(new GameSetup(seed, NoOptions)));
    }

    private static GameAction Act(string id) => new(A, id, NoArgs);

    private static GameAction Pick(string key) => new(A, "choose", NoArgs.SetItem("pick", key));

    private static ApplyResult Apply(GameEngine engine, GameState state, GameAction action)
    {
        Assert.True(engine.CheckLegal(state, action).IsLegal, $"'{action.Type}' {string.Join(",", action.Args.Values)} was not legal.");
        var result = engine.Apply(state, action);
        Assert.Equal(ApplyStatus.Applied, result.Status);
        return result;
    }

    private static int Gold(GameState state) => state.Players[A].Counters["gold"];

    // The choice keys offered now (a free action may also be legal as an interrupt; drop it here).
    private static string[] Picks(GameEngine engine, GameState state) =>
        engine.LegalActions(state).Where(a => a.Type == "choose").Select(a => a.Args["pick"]).ToArray();

    private static ImmutableArray<int> Stash(GameState state) =>
        state.Zones[new ZoneId("stash:a")].Where(x => x is not null).Select(x => x!.Value.Value).ToImmutableArray();

    [Fact]
    public void ChooseEntity_PicksOne()
    {
        var (engine, state) = Fresh();
        state = Apply(engine, state, Act("pickOne")).State;
        Assert.Equal(DecisionKind.Choice, state.Decision!.Kind);
        Assert.Equal(new[] { "e1", "e2", "e3" }, Picks(engine, state));

        state = Apply(engine, state, Pick("e2")).State;
        Assert.Equal(new[] { 2 }, Stash(state).ToArray());
    }

    [Fact]
    public void ChooseEntity_StopsOnDone()
    {
        var (engine, state) = Fresh();
        state = Apply(engine, state, Act("pickUpToTwo")).State;
        state = Apply(engine, state, Pick("e1")).State;                    // one picked; min reached, so "done" appears
        Assert.Contains("done", Picks(engine, state));
        state = Apply(engine, state, Pick("done")).State;
        Assert.Equal(new[] { 1 }, Stash(state).ToArray());
    }

    [Fact]
    public void ChooseCounter_BindsABag()
    {
        var (engine, state) = Fresh();
        state = Apply(engine, state, Act("pickCoins")).State;
        state = Apply(engine, state, Pick("red")).State;
        state = Apply(engine, state, Pick("red")).State;                   // two of the same (repeats allowed)
        Assert.Equal(2, state.Players[A].Counters["red"]);
        Assert.Equal(0, state.Players[A].Counters["blue"]);
    }

    [Fact]
    public void ChooseBranch_RunsTheChosenBranch()
    {
        var (engine, state) = Fresh();
        state = Apply(engine, state, Act("pickBranch")).State;
        Assert.Equal(new[] { "small", "big" }, Picks(engine, state));
        state = Apply(engine, state, Pick("big")).State;
        Assert.Equal(5, Gold(state));
    }

    [Fact]
    public void May_YesNo_RunsOnlyOnYes()
    {
        var (engine, state) = Fresh();
        state = Apply(engine, state, Act("mayGain")).State;
        Assert.Equal(new[] { "yes", "no" }, Picks(engine, state));
        Assert.Equal(3, Gold(Apply(engine, state, Pick("yes")).State));
        Assert.Equal(0, Gold(Apply(engine, state, Pick("no")).State));
    }

    [Fact]
    public void May_Folded_OffersSkip()
    {
        var (engine, state) = Fresh();
        state = Apply(engine, state, Act("mayPick")).State;               // folds into the chooseEntity
        Assert.Contains("skip", Picks(engine, state));
        Assert.Empty(Stash(Apply(engine, state, Pick("skip")).State));     // skip declines the whole may
        Assert.Equal(new[] { 1 }, Stash(Apply(engine, state, Pick("e1")).State).ToArray());
    }

    [Fact]
    public void RepeatMax_IsOptionalPerIteration()
    {
        var (engine, state) = Fresh();
        state = Apply(engine, state, Act("repeatUp")).State;
        Assert.Equal(new[] { "yes", "no" }, Picks(engine, state));
        state = Apply(engine, state, Pick("yes")).State;                   // iteration 1
        state = Apply(engine, state, Pick("yes")).State;                   // iteration 2
        state = Apply(engine, state, Pick("no")).State;                    // decline the third
        Assert.Equal(4, Gold(state));
    }

    [Fact]
    public void ForEachChooser_ProcessesEveryElementInChosenOrder()
    {
        var (engine, state) = Fresh();
        state = Apply(engine, state, Act("chooseOrder")).State;
        state = Apply(engine, state, Pick("e2")).State;                    // pick the order
        state = Apply(engine, state, Pick("e1")).State;                    // e3 is then forced
        Assert.Equal(new[] { 2, 1, 3 }, Stash(state).ToArray());           // processed in pick order
    }

    [Fact]
    public void ForcedPick_IsNotAskedAndEmitsChoiceForced()
    {
        var (engine, state) = Fresh();
        var result = Apply(engine, state, Act("forcedPick"));             // only one candidate: no decision
        Assert.Equal(DecisionKind.Turn, result.State.Decision!.Kind);      // already back to a turn decision
        Assert.Contains(result.Events, e => e.Name == "choiceForced");
        Assert.Equal(new[] { 1 }, Stash(result.State).ToArray());
    }

    [Fact]
    public void FreeAction_InterruptsAPendingChoice()
    {
        var (engine, state) = Fresh();
        state = Apply(engine, state, Act("pickOne")).State;               // pauses at a chooseEntity
        Assert.Contains(engine.LegalActions(state), a => a.Type == "freebie");   // the free action is offered

        state = Apply(engine, state, Act("freebie")).State;               // interrupt
        Assert.Equal(1, Gold(state));
        Assert.Equal(DecisionKind.Choice, state.Decision!.Kind);           // the choice is asked again

        state = Apply(engine, state, Pick("e1")).State;
        Assert.Equal(new[] { 1 }, Stash(state).ToArray());
        Assert.Equal(1, Gold(state));
    }

    [Fact]
    public void PausedRepeatMaxAndChooseCounterSurviveReload()
    {
        // Serialize and reload mid-decision: the repeat-max frame (cap in Picks) and the
        // chooseCounter frame (its picks) must resume identically.
        var (engine, state) = Fresh();
        state = Reload(Apply(engine, state, Act("repeatUp")).State);
        state = Reload(Apply(engine, state, Pick("yes")).State);
        state = Apply(engine, state, Pick("no")).State;
        Assert.Equal(2, Gold(state));

        var (engine2, counters) = Fresh();
        counters = Reload(Apply(engine2, counters, Act("pickCoins")).State);
        counters = Reload(Apply(engine2, counters, Pick("blue")).State);
        counters = Apply(engine2, counters, Pick("blue")).State;
        Assert.Equal(2, counters.Players[A].Counters["blue"]);
    }

    private static GameState Reload(GameState state) => GameJson.ReadState(GameJson.WriteState(state));
}
