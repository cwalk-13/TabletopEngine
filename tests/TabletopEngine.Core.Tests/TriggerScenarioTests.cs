using System.Collections.Immutable;
using TabletopEngine.Definitions;

namespace TabletopEngine.Core.Tests;

/// <summary>docs/engine-design/07-build-order.md slice 7: the trigger proofs — an order test (rule
/// first, then the active player's, then the other's, oldest first), a looping fixture that returns
/// Faulted with the input state reference-equal, and A invoking B invoking A being blocked. Plus
/// <c>settle</c>. Trigger matching, the queue and candidate order are docs/engine-design/06-core-loop.md,
/// "Emit and trigger matching".</summary>
public class TriggerScenarioTests
{
    private static readonly ImmutableSortedDictionary<string, string> NoOptions =
        ImmutableSortedDictionary.Create<string, string>(StringComparer.Ordinal);

    private static readonly ImmutableSortedDictionary<string, string> NoArgs =
        ImmutableSortedDictionary.Create<string, string>(StringComparer.Ordinal);

    private static GameEngine Load(string json, EngineOptions? options = null)
    {
        var def = DefinitionJson.ReadDefinition(new Dictionary<string, string> { ["game.json"] = json }, out var report);
        Assert.True(report.Diagnostics.IsEmpty, string.Join("; ", report.Diagnostics.Select(d => $"{d.Severity} {d.Code}@{d.Path}: {d.Message}")));
        var load = GameEngine.Load(def, options);
        Assert.True(load.Report.IsValid, string.Join("; ", load.Report.Diagnostics.Select(d => d.Code + " " + d.Message)));
        Assert.NotNull(load.Engine);
        return load.Engine!;
    }

    private static GameState New(GameEngine engine, ulong seed = 1) => engine.NewGame(new GameSetup(seed, NoOptions));

    private static ApplyResult Act(GameEngine engine, GameState state, string actionId, string actor)
    {
        var action = new GameAction(new PlayerId(actor), actionId, NoArgs);
        Assert.True(engine.CheckLegal(state, action).IsLegal, $"'{actionId}' was not legal.");
        return engine.Apply(state, action);
    }

    // ---- Order: rule first, then the active player's, then the other's, oldest first -----

    [Fact]
    public void TriggersResolveRuleThenActiveThenOtherOldestFirst()
    {
        // Seat order is a,b but the active seat is b (turns start at b), so "active first" is distinct
        // from seat order. Candidates in all three tiers listen: a game rule, a herald in a shared
        // active zone, and one watcher per seat in an active per-seat zone. Each re-emits, tagging the
        // event with its controller and the originating ping's number.
        const string json = """
        {
          "game": { "id": "trig", "name": "Trig", "version": "1.0.0", "schema": 1,
                    "seats": ["a", "b"], "kinds": ["watcher", "herald"] },
          "counters": [],
          "zones": [
            { "id": "stage", "layout": "list", "active": true },
            { "id": "board", "per": "player", "layout": "list", "active": true }
          ],
          "entities": {
            "herald": { "kind": "herald", "abilities": [
              { "type": "trigger", "on": "ping",
                "effect": { "op": "emit", "event": "heraldFired", "with": { "n": { "var": "event.n" } } } } ] },
            "watcher": { "kind": "watcher", "abilities": [
              { "type": "trigger", "on": "ping",
                "effect": { "op": "emit", "event": "watcherFired", "with": { "who": "$you", "n": { "var": "event.n" } } } } ] }
          },
          "events": {
            "ping": { "fields": { "n": "number" } },
            "ruleFired": { "fields": { "n": "number" } },
            "heraldFired": { "fields": { "n": "number" } },
            "watcherFired": { "fields": { "who": "player", "n": "number" } }
          },
          "rules": [
            { "on": "ping",
              "effect": { "op": "emit", "event": "ruleFired", "with": { "n": { "var": "event.n" } } } }
          ],
          "actions": [
            { "id": "poke", "slot": "main", "effect": { "op": "seq", "steps": [
                { "op": "emit", "event": "ping", "with": { "n": 1 } },
                { "op": "emit", "event": "ping", "with": { "n": 2 } } ] } }
          ],
          "setup": { "components": [
            { "zone": "stage", "def": "herald" },
            { "zone": "board", "def": "watcher", "perSeat": true } ] },
          "flow": { "start": "play", "phases": [ { "id": "play", "turns": { "first": "b" } } ] },
          "scoring": { "lines": [ { "id": "s", "value": 0 } ] }
        }
        """;
        var engine = Load(json);
        var state = New(engine);
        var result = Act(engine, state, "poke", "b");
        Assert.Equal(ApplyStatus.Applied, result.Status);

        var fired = result.Events
            .Where(e => e.Name is "ruleFired" or "heraldFired" or "watcherFired")
            .Select(e => (e.Name, Who: e.Fields.TryGetValue("who", out var w) ? w.Text : null, N: e.Fields["n"].Number))
            .ToArray();

        // Oldest first (all of ping n=1 before n=2); within each: rule, then the shared herald, then
        // the active seat (b), then the other (a).
        Assert.Equal(
            new (string, string?, int)[]
            {
                ("ruleFired", null, 1), ("heraldFired", null, 1), ("watcherFired", "b", 1), ("watcherFired", "a", 1),
                ("ruleFired", null, 2), ("heraldFired", null, 2), ("watcherFired", "b", 2), ("watcherFired", "a", 2),
            },
            fired);
    }

    // ---- A looping fixture faults, returning the input state reference-equal ----

    [Fact]
    public void ALoopingTriggerFaultsAndReturnsTheInputStateUntouched()
    {
        const string json = """
        {
          "game": { "id": "loop", "name": "Loop", "version": "1.0.0", "schema": 1, "seats": ["a", "b"], "kinds": [] },
          "counters": [],
          "zones": [],
          "entities": {},
          "events": { "loop": { "fields": {} } },
          "rules": [ { "on": "loop", "effect": { "op": "emit", "event": "loop", "with": {} } } ],
          "actions": [ { "id": "boom", "slot": "main", "effect": { "op": "emit", "event": "loop", "with": {} } } ],
          "setup": { "components": [] },
          "flow": { "start": "play", "phases": [ { "id": "play", "turns": { "first": "a" } } ] },
          "scoring": { "lines": [ { "id": "s", "value": 0 } ] }
        }
        """;
        var engine = Load(json, new EngineOptions(new LimitsDef(MaxTriggersPerAction: 8)));
        var state = New(engine);

        var result = engine.Apply(state, new GameAction(new PlayerId("a"), "boom", NoArgs));

        Assert.Equal(ApplyStatus.Faulted, result.Status);
        Assert.NotNull(result.Fault);
        Assert.Equal(FaultCode.TriggerLimit, result.Fault!.Code);
        Assert.Same(state, result.State);               // the working state is dropped; the input is returned by reference
        Assert.Empty(result.Events);
    }

    // ---- Re-entrancy: A invoking B invoking A is blocked ----

    [Fact]
    public void AInvokingBInvokingAIsBlocked()
    {
        // alpha.ping invokes beta.pong, which invokes alpha.ping again — but alpha.ping is already on
        // the stack for alpha, so the re-invoke fizzles. Each ability runs exactly once.
        const string json = """
        {
          "game": { "id": "reentry", "name": "Reentry", "version": "1.0.0", "schema": 1,
                    "seats": ["a", "b"], "kinds": ["alpha", "beta"] },
          "counters": [
            { "id": "aCount", "scope": "game", "start": 0 },
            { "id": "bCount", "scope": "game", "start": 0 } ],
          "zones": [ { "id": "table", "layout": "list" } ],
          "entities": {
            "alpha": { "kind": "alpha", "abilities": [
              { "type": "named", "name": "ping", "effect": { "op": "seq", "steps": [
                { "op": "gain", "counter": "aCount", "amount": 1, "to": "game" },
                { "op": "invoke", "target": { "the": { "kind": "beta" } }, "ability": "pong" } ] } } ] },
            "beta": { "kind": "beta", "abilities": [
              { "type": "named", "name": "pong", "effect": { "op": "seq", "steps": [
                { "op": "gain", "counter": "bCount", "amount": 1, "to": "game" },
                { "op": "invoke", "target": { "the": { "kind": "alpha" } }, "ability": "ping" } ] } } ] }
          },
          "actions": [
            { "id": "start", "slot": "main", "effect": { "op": "invoke", "target": { "the": { "kind": "alpha" } }, "ability": "ping" } }
          ],
          "setup": { "components": [ { "zone": "table", "def": "alpha" }, { "zone": "table", "def": "beta" } ] },
          "flow": { "start": "play", "phases": [ { "id": "play", "turns": { "first": "a" } } ] },
          "scoring": { "lines": [ { "id": "s", "value": 0 } ] }
        }
        """;
        var engine = Load(json);
        var state = New(engine);

        var result = Act(engine, state, "start", "a");
        Assert.Equal(ApplyStatus.Applied, result.Status);       // it terminates — no infinite recursion
        Assert.Equal(1, result.State.Globals["aCount"]);        // alpha.ping ran exactly once
        Assert.Equal(1, result.State.Globals["bCount"]);        // beta.pong ran exactly once
        var fizzle = Assert.Single(result.Events, e => e.Name == "fizzled" && e.Fields["op"].Text == "invoke");
        Assert.Equal("cannotInvoke", fizzle.Fields["reason"].Text);
    }

    // ---- a paused trigger (with another queued) round-trips and resumes ----

    [Fact]
    public void APausedTriggerWithAnotherQueuedRoundTripsAndResumes()
    {
        // Each seat has a chooser in an active per-seat zone, so two pings queue four triggers;
        // resolving the first pauses on a chooseNumber while the rest wait in the queue. That paused
        // state must serialize (its stack and its pending triggers' event payloads) and resume
        // byte-identically.
        const string json = """
        {
          "game": { "id": "tsave", "name": "Trigger Save", "version": "1.0.0", "schema": 1,
                    "seats": ["a", "b"], "kinds": ["chooser"] },
          "counters": [ { "id": "g", "scope": "game", "start": 0 } ],
          "zones": [ { "id": "board", "per": "player", "layout": "list", "active": true } ],
          "entities": {
            "chooser": { "kind": "chooser", "abilities": [
              { "type": "trigger", "on": "ping", "effect": { "op": "seq", "steps": [
                { "op": "chooseNumber", "min": 1, "max": 2, "bind": "x" },
                { "op": "gain", "counter": "g", "amount": { "var": "x" }, "to": "game" } ] } } ] }
          },
          "events": { "ping": { "fields": {} } },
          "actions": [
            { "id": "poke", "slot": "main", "effect": { "op": "seq", "steps": [
                { "op": "emit", "event": "ping", "with": {} },
                { "op": "emit", "event": "ping", "with": {} } ] } }
          ],
          "setup": { "components": [ { "zone": "board", "def": "chooser", "perSeat": true } ] },
          "flow": { "start": "play", "phases": [ { "id": "play", "turns": { "first": "a" } } ] },
          "scoring": { "lines": [ { "id": "s", "value": 0 } ] }
        }
        """;
        var engine = Load(json);

        var paused = Act(engine, New(engine), "poke", "a").State;
        Assert.Equal(DecisionKind.Choice, paused.Decision!.Kind);   // paused on the first trigger's chooseNumber
        Assert.False(paused.Triggers.IsEmpty);                      // the second trigger waits in the queue

        var reloaded = GameJson.ReadState(GameJson.WriteState(paused));
        Assert.Equal(GameJson.Hash(paused), GameJson.Hash(reloaded));

        // Resolve both triggers (pick 2 each) from the live and the reloaded state; the finals match.
        static GameState Finish(GameEngine engine, GameState state)
        {
            while (state.Decision is { Kind: DecisionKind.Choice } d)
            {
                state = engine.Apply(state, new GameAction(d.Player, "choose", NoArgs.SetItem("pick", "2"))).State;
            }

            return state;
        }

        var fromLive = Finish(engine, paused);
        var fromReload = Finish(engine, reloaded);
        Assert.Equal(GameJson.Hash(fromLive), GameJson.Hash(fromReload));
        Assert.Equal(8, fromLive.Globals["g"]);                     // four triggers, each picked 2
    }

    // ---- settle resolves queued triggers inline ----

    [Fact]
    public void SettleResolvesQueuedTriggersBeforeTheSequenceContinues()
    {
        // A rule on "ping" adds 1 to the game counter g. The action reads g into the player counter
        // "seen" after the emit. With settle between, the trigger has already run (seen == 1); without,
        // it has not (seen == 0, since triggers wait for the stack to empty).
        const string json = """
        {
          "game": { "id": "settle", "name": "Settle", "version": "1.0.0", "schema": 1, "seats": ["a", "b"], "kinds": [] },
          "counters": [
            { "id": "g", "scope": "game", "start": 0 },
            { "id": "seen", "scope": "player", "start": 0 } ],
          "zones": [],
          "entities": {},
          "events": { "ping": { "fields": {} } },
          "rules": [ { "on": "ping", "effect": { "op": "gain", "counter": "g", "amount": 1, "to": "game" } } ],
          "actions": [
            { "id": "withSettle", "slot": "main", "effect": { "op": "seq", "steps": [
                { "op": "emit", "event": "ping", "with": {} },
                { "op": "settle" },
                { "op": "set", "of": "$you", "counter": "seen", "value": { "counter": "g", "of": "game" } } ] } },
            { "id": "noSettle", "slot": "main", "effect": { "op": "seq", "steps": [
                { "op": "emit", "event": "ping", "with": {} },
                { "op": "set", "of": "$you", "counter": "seen", "value": { "counter": "g", "of": "game" } } ] } }
          ],
          "setup": { "components": [] },
          "flow": { "start": "play", "phases": [ { "id": "play", "turns": { "first": "a" } } ] },
          "scoring": { "lines": [ { "id": "s", "value": 0 } ] }
        }
        """;
        var engine = Load(json);

        var withSettle = Act(engine, New(engine), "withSettle", "a");
        Assert.Equal(ApplyStatus.Applied, withSettle.Status);
        Assert.Equal(1, withSettle.State.Players[new PlayerId("a")].Counters["seen"]);   // trigger ran at the settle

        var noSettle = Act(engine, New(engine), "noSettle", "a");
        Assert.Equal(ApplyStatus.Applied, noSettle.Status);
        Assert.Equal(0, noSettle.State.Players[new PlayerId("a")].Counters["seen"]);      // trigger still queued when read
        Assert.Equal(1, noSettle.State.Globals["g"]);                                     // but it did run, afterwards
    }
}
