using System.Collections.Immutable;
using TabletopEngine.Definitions;

namespace TabletopEngine.Core.Tests;

/// <summary>docs/engine-design/07-build-order.md slice 5: "a scenario test for every row of the
/// unwind table" (docs/engine-design/03-op-reference.md, "How a fail unwinds"). Each action forces a
/// fail and asserts where it stops and what survived. A deterministic fail is a <c>lose</c> of more
/// than the holder has, or a <c>chooseEntity</c> from an empty zone with min 1.</summary>
public class UnwindScenarioTests
{
    private const string UnwindLab = """
    {
      "game": { "id": "unwindlab", "name": "Unwind Lab", "version": "1.0.0", "schema": 1, "seats": ["a", "b"], "kinds": ["thing"] },
      "counters": [
        { "id": "life", "scope": "player", "start": 5 },
        { "id": "marker", "scope": "player", "start": 0 },
        { "id": "probe", "scope": "player", "start": 0 }
      ],
      "zones": [ { "id": "none", "layout": "list" }, { "id": "board", "layout": "list" } ],
      "entities": {
        "widget": { "kind": "thing", "abilities": [ { "type": "named", "name": "selfDestruct", "effect": { "op": "seq", "steps": [ { "op": "gain", "counter": "probe", "to": "$you" }, { "op": "lose", "counter": "life", "amount": 100, "from": "$you" } ] } } ] }
      },
      "procedures": { "failProc": { "params": [], "effect": { "op": "lose", "counter": "life", "amount": 100, "from": "$you" } } },
      "actions": [
        { "id": "mayBoundary", "slot": "main", "effect": { "op": "seq", "steps": [ { "op": "may", "effect": { "op": "chooseEntity", "from": { "zone": "none" }, "min": 1, "bind": "x" } }, { "op": "gain", "counter": "marker", "to": "$you" } ] } },
        { "id": "repeatBoundary", "slot": "main", "effect": { "op": "seq", "steps": [ { "op": "repeat", "max": 3, "effect": { "op": "chooseEntity", "from": { "zone": "none" }, "min": 1, "bind": "x" } }, { "op": "gain", "counter": "marker", "to": "$you" } ] } },
        { "id": "forEachBoundary", "slot": "main", "effect": { "op": "seq", "steps": [ { "op": "forEach", "over": "players", "bind": "p", "effect": { "op": "if", "cond": { "samePlayer": ["$p", "a"] }, "then": { "op": "lose", "counter": "life", "amount": 100, "from": "$p" }, "else": { "op": "gain", "counter": "marker", "to": "$p" } } }, { "op": "gain", "counter": "probe", "to": "$you" } ] } },
        { "id": "invokeBoundary", "slot": "main", "effect": { "op": "seq", "steps": [ { "op": "invoke", "target": { "the": { "kind": "thing" } }, "ability": "selfDestruct" }, { "op": "gain", "counter": "marker", "to": "$you" } ] } },
        { "id": "rootBoundary", "slot": "main", "effect": { "op": "seq", "steps": [ { "op": "gain", "counter": "probe", "to": "$you" }, { "op": "lose", "counter": "life", "amount": 100, "from": "$you" } ] } },
        { "id": "callPassThrough", "slot": "main", "effect": { "op": "seq", "steps": [ { "op": "call", "procedure": "failProc" }, { "op": "gain", "counter": "marker", "to": "$you" } ] } }
      ],
      "setup": { "components": [ { "zone": "board", "def": "widget", "count": 1 } ] },
      "flow": { "start": "play", "phases": [ { "id": "play", "turns": { "first": "a" } } ] },
      "scoring": { "lines": [ { "id": "s", "value": { "counter": "marker", "of": "$you" } } ] }
    }
    """;

    private static readonly PlayerId A = new("a");
    private static readonly PlayerId B = new("b");

    private static readonly ImmutableSortedDictionary<string, string> NoOptions =
        ImmutableSortedDictionary.Create<string, string>(StringComparer.Ordinal);

    private static readonly ImmutableSortedDictionary<string, string> NoArgs =
        ImmutableSortedDictionary.Create<string, string>(StringComparer.Ordinal);

    private static GameState Run(string actionId)
    {
        var def = DefinitionJson.ReadDefinition(new Dictionary<string, string> { ["game.json"] = UnwindLab }, out var report);
        Assert.Empty(report.Diagnostics);
        var engine = GameEngine.Load(def).Engine!;
        var state = engine.NewGame(new GameSetup(1, NoOptions));
        var result = engine.Apply(state, new GameAction(A, actionId, NoArgs));
        Assert.Equal(ApplyStatus.Applied, result.Status);
        return result.State;
    }

    private static int Counter(GameState state, PlayerId seat, string id) => state.Players[seat].Counters[id];

    [Fact]
    public void MayBoundary_FailEndsTheMayAndTheSequenceContinues()
    {
        var state = Run("mayBoundary");                       // the may's chooseEntity fails (no candidates)
        Assert.Equal(1, Counter(state, A, "marker"));         // the step after the may still ran
    }

    [Fact]
    public void RepeatBoundary_FailEndsTheLoopAndTheSequenceContinues()
    {
        var state = Run("repeatBoundary");
        Assert.Equal(1, Counter(state, A, "marker"));         // the loop ended; the next step ran
    }

    [Fact]
    public void ForEachBoundary_FailAbandonsOneElementAndTheLoopContinues()
    {
        var state = Run("forEachBoundary");                   // a's body fails, b's body runs
        Assert.Equal(5, Counter(state, A, "life"));           // a's lose failed, changing nothing
        Assert.Equal(1, Counter(state, B, "marker"));         // b was processed after a's failure
        Assert.Equal(1, Counter(state, A, "probe"));          // the loop finished and the sequence continued
    }

    [Fact]
    public void InvokeBoundary_FailEndsTheAbilityAndTheCallerContinues()
    {
        var state = Run("invokeBoundary");
        Assert.Equal(1, Counter(state, A, "probe"));          // the ability's change before the fail stayed
        Assert.Equal(5, Counter(state, A, "life"));           // its lose failed
        Assert.Equal(1, Counter(state, A, "marker"));         // the caller continued past the invoke
    }

    [Fact]
    public void RootBoundary_FailEndsTheActionAndChangesBeforeItStay()
    {
        var state = Run("rootBoundary");
        Assert.Equal(1, Counter(state, A, "probe"));          // the change before the fail stayed
        Assert.Equal(5, Counter(state, A, "life"));           // the lose failed
        Assert.Null(state.Result);                            // the action ended; the game moved on
        Assert.Equal("b", state.Decision!.Player.Value);      // the turn advanced to b
    }

    [Fact]
    public void Call_IsNotABoundary_SoFailPassesThroughToTheRoot()
    {
        var state = Run("callPassThrough");                   // the procedure fails; call does not catch it
        Assert.Equal(0, Counter(state, A, "marker"));         // the step after the call never ran
    }
}
