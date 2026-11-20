using System.Collections.Immutable;
using TabletopEngine.Definitions;

namespace TabletopEngine.Core.Tests;

/// <summary>docs/engine-design/07-build-order.md slice 6: "Table tests for reduce, substitute,
/// replace, groups and give-ups." Each test loads a small cost-lab definition, pays for one card and
/// asserts the planning options and the committed spend. Payment (<c>pay</c>, <c>canPay</c>, cost
/// modifiers and the solver) is docs/engine-design/03-op-reference.md, "pay".</summary>
public class CostScenarioTests
{
    private static readonly ImmutableSortedDictionary<string, string> NoOptions =
        ImmutableSortedDictionary.Create<string, string>(StringComparer.Ordinal);

    private static readonly ImmutableSortedDictionary<string, string> NoArgs =
        ImmutableSortedDictionary.Create<string, string>(StringComparer.Ordinal);

    private static GameEngine Load(string json)
    {
        var def = DefinitionJson.ReadDefinition(new Dictionary<string, string> { ["game.json"] = json }, out var report);
        Assert.Empty(report.Diagnostics);
        var load = GameEngine.Load(def);
        Assert.True(load.Report.IsValid, string.Join("; ", load.Report.Diagnostics.Select(d => d.Code + " " + d.Message)));
        Assert.NotNull(load.Engine);
        return load.Engine!;
    }

    private static GameState New(GameEngine engine, ulong seed = 1) => engine.NewGame(new GameSetup(seed, NoOptions));

    private static ImmutableArray<string> Keys(GameEngine engine, GameState state) =>
        engine.LegalActions(state).Where(a => a.Type == "choose").Select(a => a.Args["pick"]).ToImmutableArray();

    private static ApplyResult Act(GameEngine engine, GameState state, string actionId, string actor = "a")
    {
        var action = new GameAction(new PlayerId(actor), actionId, NoArgs);
        Assert.True(engine.CheckLegal(state, action).IsLegal, $"'{actionId}' was not legal.");
        var result = engine.Apply(state, action);
        Assert.Equal(ApplyStatus.Applied, result.Status);
        return result;
    }

    private static ApplyResult Choose(GameEngine engine, GameState state, string pick, string actor = "a")
    {
        var action = new GameAction(new PlayerId(actor), "choose", NoArgs.SetItem("pick", pick));
        Assert.True(engine.CheckLegal(state, action).IsLegal, $"choose '{pick}' was not legal (options: {string.Join(",", Keys(engine, state))}).");
        var result = engine.Apply(state, action);
        Assert.Equal(ApplyStatus.Applied, result.Status);
        return result;
    }

    private static string Match(ImmutableArray<string> keys, string substring) =>
        keys.Single(k => k.Contains(substring, StringComparison.Ordinal));

    private static int Counter(GameState state, string counter, string seat = "a") =>
        state.Players[new PlayerId(seat)].Counters.TryGetValue(counter, out var v) ? v : 0;

    private static ImmutableArray<EntityId> Zone(GameState state, string zone) =>
        state.Zones[new ZoneId(zone)].Where(x => x is not null).Select(x => x!.Value).ToImmutableArray();

    private static bool CanPay(GameEngine engine, GameState state, string actor = "a") =>
        engine.LegalActions(state).Any(a => a.Type == "check" && a.Actor.Equals(new PlayerId(actor)));

    // ---- A cost-lab template -------------------------------------------------------------
    // Resources berry/twig/resin, a marker to witness commit, an active per-seat "city" holding
    // modifier buildings, a shared "target" holding the card being paid for, a per-seat "hand" and
    // a shared "discard"/"attached" for give-ups. Each test fills in counters, entities and setup.

    private static string Lab(
        string counters,
        string entities,
        string setup,
        string? actions = null)
    {
        var acts = actions ?? """
            { "id": "buy", "slot": "main", "effect": { "op": "seq", "steps": [
                { "op": "pay", "for": { "the": { "zone": "target", "kind": "card" } } },
                { "op": "gain", "counter": "marker", "amount": 1 } ] } },
            { "id": "check", "slot": "free", "require": { "canPay": { "the": { "zone": "target", "kind": "card" } } },
              "effect": { "op": "gain", "counter": "marker", "amount": 1 } }
            """;
        return $$"""
        {
          "game": { "id": "costlab", "name": "Cost Lab", "version": "1.0.0", "schema": 1,
                    "seats": ["a", "b"], "kinds": ["card", "building"] },
          "counters": [ {{counters}},
            { "id": "marker", "scope": "player", "start": 0 } ],
          "counterGroups": { "resource": ["berry", "twig", "resin"] },
          "zones": [
            { "id": "city", "per": "player", "layout": "list", "active": true },
            { "id": "hand", "per": "player", "layout": "list" },
            { "id": "target", "layout": "list" },
            { "id": "attached", "layout": "list" },
            { "id": "discard", "layout": "list" }
          ],
          "entities": { {{entities}} },
          "actions": [ {{acts}} ],
          "setup": { "components": [ {{setup}} ] },
          "flow": { "start": "play", "phases": [ { "id": "play", "turns": { "first": "a" } } ] },
          "scoring": { "lines": [ { "id": "m", "value": { "counter": "marker", "of": "$you" } } ] }
        }
        """;
    }

    private const string Resources = """
        { "id": "berry", "scope": "player", "start": 0 },
        { "id": "twig", "scope": "player", "start": 0 },
        { "id": "resin", "scope": "player", "start": 0 }
        """;

    // ---- reduce --------------------------------------------------------------------------

    [Fact]
    public void ReduceLowersTheCounterCost()
    {
        var json = Lab(
            """
            { "id": "berry", "scope": "player", "start": 3 },
            { "id": "twig", "scope": "player", "start": 1 },
            { "id": "resin", "scope": "player", "start": 0 }
            """,
            """
            "reducer": { "kind": "building", "abilities": [
              { "type": "costModifier", "id": "disc", "appliesTo": { "kind": "card" },
                "change": { "type": "reduce", "counters": { "berry": 1 } } } ] },
            "widget": { "kind": "card", "cost": { "counters": { "berry": 2, "twig": 1 } } }
            """,
            """
            { "zone": "city", "def": "reducer", "perSeat": true },
            { "zone": "target", "def": "widget" }
            """);
        var engine = Load(json);

        // Declining the reducer pays the full cost: berry 3->1, twig 1->0.
        var noMod = New(engine);
        var afterBuy = Act(engine, noMod, "buy");
        var done = Choose(engine, afterBuy.State, "done");       // stage 0: decline the modifier
        Assert.Equal(1, Counter(done.State, "berry"));
        Assert.Equal(0, Counter(done.State, "twig"));
        Assert.Equal(1, Counter(done.State, "marker"));

        // Using the reducer takes one berry off: berry 3->2, twig 1->0.
        var withMod = New(engine);
        var stage0 = Act(engine, withMod, "buy");
        var used = Choose(engine, stage0.State, Match(Keys(engine, stage0.State), "m:disc"));
        Assert.Equal(2, Counter(used.State, "berry"));
        Assert.Equal(0, Counter(used.State, "twig"));
        Assert.Equal(1, Counter(used.State, "marker"));
    }

    [Fact]
    public void ReduceAnyRemovesUpToNUnits()
    {
        var json = Lab(
            """
            { "id": "berry", "scope": "player", "start": 5 },
            { "id": "twig", "scope": "player", "start": 0 },
            { "id": "resin", "scope": "player", "start": 0 }
            """,
            """
            "reducer": { "kind": "building", "abilities": [
              { "type": "costModifier", "id": "crane", "appliesTo": { "kind": "card" },
                "change": { "type": "reduce", "any": 2 } } ] },
            "widget": { "kind": "card", "cost": { "counters": { "berry": 3 } } }
            """,
            """
            { "zone": "city", "def": "reducer", "perSeat": true },
            { "zone": "target", "def": "widget" }
            """);
        var engine = Load(json);
        var state = New(engine);

        // reduce any:2 off a 3-berry cost. The only minimal reachable vector is berry=1.
        var stage0 = Act(engine, state, "buy");
        var stage1 = Choose(engine, stage0.State, Match(Keys(engine, stage0.State), "m:crane"));
        Assert.Equal(4, Counter(stage1.State, "berry"));        // pays 1 berry: the 3-cost reduced by the full any:2
        Assert.Equal(1, Counter(stage1.State, "marker"));
    }

    // ---- substitute ----------------------------------------------------------------------

    [Fact]
    public void SubstituteOffersAGroupSwapPerUnit()
    {
        var json = Lab(
            """
            { "id": "berry", "scope": "player", "start": 2 },
            { "id": "twig", "scope": "player", "start": 3 },
            { "id": "resin", "scope": "player", "start": 3 }
            """,
            """
            "jack": { "kind": "building", "abilities": [
              { "type": "costModifier", "id": "swap", "appliesTo": { "kind": "card" },
                "change": { "type": "substitute", "group": "resource", "count": 1 } } ] },
            "widget": { "kind": "card", "cost": { "counters": { "berry": 2 } } }
            """,
            """
            { "zone": "city", "def": "jack", "perSeat": true },
            { "zone": "target", "def": "widget" }
            """);
        var engine = Load(json);
        var state = New(engine);

        var stage0 = Act(engine, state, "buy");
        var stage1 = Choose(engine, stage0.State, Match(Keys(engine, stage0.State), "m:swap"));

        // One swap off a {berry:2} cost: pay two berries, or one berry plus one of the group.
        var options = Keys(engine, stage1.State).ToHashSet();
        Assert.Equal(new HashSet<string> { "v:berry=2", "v:berry=1,twig=1", "v:berry=1,resin=1" }, options);

        var committed = Choose(engine, stage1.State, "v:berry=1,twig=1");
        Assert.Equal(1, Counter(committed.State, "berry"));
        Assert.Equal(2, Counter(committed.State, "twig"));
        Assert.Equal(3, Counter(committed.State, "resin"));
    }

    [Fact]
    public void SubstituteCanMakeAnUnaffordableCostPayable()
    {
        var json = Lab(
            """
            { "id": "berry", "scope": "player", "start": 1 },
            { "id": "twig", "scope": "player", "start": 3 },
            { "id": "resin", "scope": "player", "start": 0 }
            """,
            """
            "jack": { "kind": "building", "abilities": [
              { "type": "costModifier", "id": "swap", "appliesTo": { "kind": "card" },
                "change": { "type": "substitute", "group": "resource", "count": 1 } } ] },
            "widget": { "kind": "card", "cost": { "counters": { "berry": 2 } } }
            """,
            """
            { "zone": "city", "def": "jack", "perSeat": true },
            { "zone": "target", "def": "widget" }
            """);
        var engine = Load(json);
        var state = New(engine);

        Assert.True(CanPay(engine, state));                     // only reachable via the substitute

        // Everything is forced (the substitute is the only way, and one swapped vector the only afford):
        // the whole payment commits in the one Apply, with no decision asked.
        var result = Act(engine, state, "buy");
        Assert.Equal(DecisionKind.Turn, result.State.Decision!.Kind);
        Assert.Equal(0, Counter(result.State, "berry"));        // 1 berry + 1 twig instead of 2 berries
        Assert.Equal(2, Counter(result.State, "twig"));
        Assert.Equal(1, Counter(result.State, "marker"));
    }

    // ---- replace -------------------------------------------------------------------------

    [Fact]
    public void ReplaceSwapsTheWholeCost()
    {
        var json = Lab(
            """
            { "id": "berry", "scope": "player", "start": 0 },
            { "id": "twig", "scope": "player", "start": 1 },
            { "id": "resin", "scope": "player", "start": 0 }
            """,
            """
            "inn": { "kind": "building", "abilities": [
              { "type": "costModifier", "id": "alt", "appliesTo": { "kind": "card" },
                "change": { "type": "replace", "with": { "counters": { "twig": 1 } } } } ] },
            "widget": { "kind": "card", "cost": { "counters": { "berry": 3 } } }
            """,
            """
            { "zone": "city", "def": "inn", "perSeat": true },
            { "zone": "target", "def": "widget" }
            """);
        var engine = Load(json);
        var state = New(engine);

        Assert.True(CanPay(engine, state));                     // unaffordable in berries, affordable via replace
        var result = Act(engine, state, "buy");                 // forced: replace then pay the one twig
        Assert.Equal(0, Counter(result.State, "berry"));
        Assert.Equal(0, Counter(result.State, "twig"));
        Assert.Equal(1, Counter(result.State, "marker"));
    }

    [Fact]
    public void ReplaceExcludesOtherModifiers()
    {
        var json = Lab(
            """
            { "id": "berry", "scope": "player", "start": 5 },
            { "id": "twig", "scope": "player", "start": 5 },
            { "id": "resin", "scope": "player", "start": 0 }
            """,
            """
            "inn": { "kind": "building", "abilities": [
              { "type": "costModifier", "id": "alt", "appliesTo": { "kind": "card" },
                "change": { "type": "replace", "with": { "counters": { "twig": 1 } } } } ] },
            "reducer": { "kind": "building", "abilities": [
              { "type": "costModifier", "id": "disc", "appliesTo": { "kind": "card" },
                "change": { "type": "reduce", "counters": { "berry": 1 } } } ] },
            "widget": { "kind": "card", "cost": { "counters": { "berry": 3 } } }
            """,
            """
            { "zone": "city", "def": "inn", "perSeat": true },
            { "zone": "city", "def": "reducer", "perSeat": true },
            { "zone": "target", "def": "widget" }
            """);
        var engine = Load(json);
        var state = New(engine);

        var stage0 = Act(engine, state, "buy");
        Assert.Contains(Keys(engine, stage0.State), k => k.Contains("m:alt", StringComparison.Ordinal));
        Assert.Contains(Keys(engine, stage0.State), k => k.Contains("m:disc", StringComparison.Ordinal));

        // After choosing replace, no other modifier (the reducer) may be added.
        var afterReplace = Choose(engine, stage0.State, Match(Keys(engine, stage0.State), "m:alt"));
        Assert.DoesNotContain(Keys(engine, afterReplace.State), k => k.Contains("m:disc", StringComparison.Ordinal));
    }

    // ---- groups --------------------------------------------------------------------------

    [Fact]
    public void AtMostOneModifierPerGroup()
    {
        var json = Lab(
            """
            { "id": "berry", "scope": "player", "start": 5 },
            { "id": "twig", "scope": "player", "start": 5 },
            { "id": "resin", "scope": "player", "start": 0 }
            """,
            """
            "ra": { "kind": "building", "abilities": [
              { "type": "costModifier", "id": "ra", "group": "disc", "appliesTo": { "kind": "card" },
                "change": { "type": "reduce", "counters": { "berry": 1 } } } ] },
            "rb": { "kind": "building", "abilities": [
              { "type": "costModifier", "id": "rb", "group": "disc", "appliesTo": { "kind": "card" },
                "change": { "type": "reduce", "counters": { "berry": 1 } } } ] },
            "oc": { "kind": "building", "abilities": [
              { "type": "costModifier", "id": "oc", "group": "other", "appliesTo": { "kind": "card" },
                "change": { "type": "reduce", "counters": { "twig": 1 } } } ] },
            "widget": { "kind": "card", "cost": { "counters": { "berry": 3, "twig": 1 } } }
            """,
            """
            { "zone": "city", "def": "ra", "perSeat": true },
            { "zone": "city", "def": "rb", "perSeat": true },
            { "zone": "city", "def": "oc", "perSeat": true },
            { "zone": "target", "def": "widget" }
            """);
        var engine = Load(json);
        var state = New(engine);

        var stage0 = Act(engine, state, "buy");
        Assert.Equal(3, Keys(engine, stage0.State).Count(k => k.StartsWith("m:", StringComparison.Ordinal)));

        // Choosing one "disc" modifier removes the other "disc" one but keeps the "other"-group one.
        var afterRa = Choose(engine, stage0.State, Match(Keys(engine, stage0.State), "m:ra@"));
        var keys = Keys(engine, afterRa.State);
        Assert.DoesNotContain(keys, k => k.Contains("m:rb@", StringComparison.Ordinal));
        Assert.Contains(keys, k => k.Contains("m:oc@", StringComparison.Ordinal));
        Assert.Contains(Choices.Done, keys);
    }

    [Fact]
    public void DiscountGroupExcludesThatGroup()
    {
        var json = Lab(
            """
            { "id": "berry", "scope": "player", "start": 5 },
            { "id": "twig", "scope": "player", "start": 5 },
            { "id": "resin", "scope": "player", "start": 0 }
            """,
            """
            "ra": { "kind": "building", "abilities": [
              { "type": "costModifier", "id": "ra", "group": "disc", "appliesTo": { "kind": "card" },
                "change": { "type": "reduce", "counters": { "berry": 1 } } } ] },
            "oc": { "kind": "building", "abilities": [
              { "type": "costModifier", "id": "oc", "group": "other", "appliesTo": { "kind": "card" },
                "change": { "type": "reduce", "counters": { "twig": 1 } } } ] },
            "widget": { "kind": "card", "cost": { "counters": { "berry": 3, "twig": 1 } } }
            """,
            """
            { "zone": "city", "def": "ra", "perSeat": true },
            { "zone": "city", "def": "oc", "perSeat": true },
            { "zone": "target", "def": "widget" }
            """,
            """
            { "id": "buy", "slot": "main", "effect": { "op": "seq", "steps": [
                { "op": "pay", "for": { "the": { "zone": "target", "kind": "card" } },
                  "discount": { "group": "disc" } },
                { "op": "gain", "counter": "marker", "amount": 1 } ] } }
            """);
        var engine = Load(json);
        var state = New(engine);

        var stage0 = Act(engine, state, "buy");
        var keys = Keys(engine, stage0.State);
        Assert.DoesNotContain(keys, k => k.Contains("m:ra@", StringComparison.Ordinal));   // the discounted group is barred
        Assert.Contains(keys, k => k.Contains("m:oc@", StringComparison.Ordinal));
    }

    // ---- give-ups ------------------------------------------------------------------------

    [Fact]
    public void GiveUpSurrendersAChosenEntity()
    {
        var json = Lab(
            Resources,
            """
            "widget": { "kind": "card",
              "cost": { "giveUp": [ { "from": { "zone": "hand:$you" }, "to": "discard" } ] } },
            "trinket": { "kind": "card" }
            """,
            """
            { "zone": "target", "def": "widget" },
            { "zone": "hand", "def": "trinket", "count": 3, "perSeat": true }
            """);
        var engine = Load(json);
        var state = New(engine);

        var stage2 = Act(engine, state, "buy");                 // stages 0 and 1 are forced; a give-up is asked
        var options = Keys(engine, stage2.State);
        Assert.Equal(3, options.Length);
        Assert.All(options, k => Assert.StartsWith("g:", k));

        var before = Zone(stage2.State, "hand:a");
        var committed = Choose(engine, stage2.State, options[0]);
        var surrendered = EntityIdFormat.Parse(options[0]["g:".Length..]);
        Assert.Contains(surrendered, Zone(committed.State, "discard"));
        Assert.DoesNotContain(surrendered, Zone(committed.State, "hand:a"));
        Assert.Equal(before.Length - 1, Zone(committed.State, "hand:a").Length);
        Assert.Equal(1, Counter(committed.State, "marker"));
    }

    [Fact]
    public void GiveUpCountSurrendersSeveralDistinctEntities()
    {
        var json = Lab(
            Resources,
            """
            "widget": { "kind": "card",
              "cost": { "giveUp": [ { "from": { "zone": "hand:$you" }, "to": "discard", "count": 2 } ] } },
            "trinket": { "kind": "card" }
            """,
            """
            { "zone": "target", "def": "widget" },
            { "zone": "hand", "def": "trinket", "count": 3, "perSeat": true }
            """);
        var engine = Load(json);
        var state = New(engine);

        var slot0 = Act(engine, state, "buy");
        var first = Keys(engine, slot0.State)[0];
        var slot1 = Choose(engine, slot0.State, first);
        Assert.Equal(DecisionKind.Choice, slot1.State.Decision!.Kind);   // a second give-up is asked
        var second = Keys(engine, slot1.State);
        Assert.Equal(2, second.Length);                          // two of the three remain
        Assert.DoesNotContain(first, second);

        var committed = Choose(engine, slot1.State, second[0]);
        Assert.Equal(2, Zone(committed.State, "discard").Length);
        Assert.Single(Zone(committed.State, "hand:a"));
    }

    [Fact]
    public void GiveUpUnderAttachesBeneathTheCard()
    {
        var json = Lab(
            Resources,
            """
            "widget": { "kind": "card",
              "cost": { "giveUp": [ { "from": { "zone": "hand:$you" }, "to": "attached", "under": "$card" } ] } },
            "trinket": { "kind": "card" }
            """,
            """
            { "zone": "target", "def": "widget" },
            { "zone": "hand", "def": "trinket", "count": 2, "perSeat": true }
            """);
        var engine = Load(json);
        var state = New(engine);

        var card = Zone(state, "target").Single();
        var stage2 = Act(engine, state, "buy");
        var pick = Keys(engine, stage2.State)[0];
        var committed = Choose(engine, stage2.State, pick);
        var tucked = EntityIdFormat.Parse(pick["g:".Length..]);

        var entity = committed.State.Entities[tucked];
        Assert.Equal(card, entity.Host);                         // attached beneath the card being paid for
        Assert.Equal(new ZoneId("attached"), entity.Zone);
    }

    [Fact]
    public void TheCardBeingPaidForIsNeverEligibleAsAGiveUp()
    {
        // The give-up draws from the same shared zone the card sits in; the card must be excluded,
        // and with no other candidate the cost cannot be paid.
        var json = Lab(
            Resources,
            """
            "widget": { "kind": "card",
              "cost": { "giveUp": [ { "from": { "zone": "target" }, "to": "discard" } ] } }
            """,
            """
            { "zone": "target", "def": "widget" }
            """);
        var engine = Load(json);
        var state = New(engine);

        Assert.False(CanPay(engine, state));                     // only the card itself is in 'target', and it is barred
    }

    [Fact]
    public void AModifierPricedByGivingUpItselfIsOfferedAndConsumesTheCarrier()
    {
        // Everdell's Crane and Innkeeper (games/everdell-duo/cards/blue.json): a cost modifier whose
        // PRICE is `giveUp { from: "$this" }` — the carrier surrenders itself to grant the discount.
        // GiveUp.From is a Target, and $this now resolves to the carrier, so the give-up has a
        // candidate (the card itself), the price is payable, and the modifier is offered. Before the
        // $this fix the give-up resolved to the empty set, the price was unpayable, and the discount
        // could never be selected (docs/vocabulary-changes.md).
        var json = Lab(
            """
            { "id": "berry", "scope": "player", "start": 3 },
            { "id": "twig", "scope": "player", "start": 0 },
            { "id": "resin", "scope": "player", "start": 0 }
            """,
            """
            "crane": { "kind": "building", "abilities": [
              { "type": "costModifier", "id": "crane", "group": "star", "appliesTo": { "kind": "card" },
                "change": { "type": "reduce", "any": 3 },
                "price": { "giveUp": [ { "from": "$this", "to": "discard" } ] } } ] },
            "widget": { "kind": "card", "cost": { "counters": { "berry": 3 } } }
            """,
            """
            { "zone": "city", "def": "crane", "perSeat": true },
            { "zone": "target", "def": "widget" }
            """);
        var engine = Load(json);
        var state = New(engine);
        var crane = Zone(state, "city:a").Single();              // seat a's crane is the carrier

        // Stage 0 OFFERS the crane discount: its price (give up $this = the crane) is now payable.
        var stage0 = Act(engine, state, "buy");
        var craneKey = Keys(engine, stage0.State).SingleOrDefault(k => k.Contains("crane", StringComparison.Ordinal));
        Assert.False(string.IsNullOrEmpty(craneKey),
            $"crane discount was not offered (options: {string.Join(",", Keys(engine, stage0.State))})");

        // Take it, draining any forced vector/give-up stage, and commit.
        var s = Choose(engine, stage0.State, craneKey!).State;
        while (s.Decision is { Kind: DecisionKind.Choice })
        {
            var keys = Keys(engine, s);
            s = Choose(engine, s, keys.FirstOrDefault(k => k != Choices.Done) ?? Choices.Done).State;
        }

        // reduce any:3 covered the whole 3-berry cost (0 paid), and the crane went to discard as the price.
        Assert.Equal(3, Counter(s, "berry"));
        Assert.Contains(crane, Zone(s, "discard"));
        Assert.DoesNotContain(crane, Zone(s, "city:a"));
        Assert.Equal(1, Counter(s, "marker"));
    }

    // ---- price, onUse, canPay ------------------------------------------------------------

    [Fact]
    public void PriceChargesAnotherHolderAndOnUseRunsAfterCommit()
    {
        var json = Lab(
            """
            { "id": "berry", "scope": "player", "start": 3 },
            { "id": "twig", "scope": "player", "start": 0 },
            { "id": "resin", "scope": "player", "start": 0 }
            """,
            """
            "engine": { "kind": "building", "abilities": [
              { "type": "costModifier", "id": "crane", "appliesTo": { "kind": "card" },
                "change": { "type": "reduce", "any": 1 },
                "price": { "counters": [ { "from": "$you", "counter": "resin", "amount": 1 } ] },
                "onUse": { "op": "gain", "counter": "twig", "amount": 5, "to": "$you" } } ] },
            "widget": { "kind": "card", "cost": { "counters": { "berry": 2 } } }
            """,
            """
            { "zone": "city", "def": "engine", "perSeat": true },
            { "zone": "target", "def": "widget" }
            """);
        var engine = Load(json);

        // No resin: the modifier's price cannot be met, so it is not offered; the plain cost still pays.
        var poor = New(engine);
        var stage0 = Act(engine, poor, "buy");
        Assert.DoesNotContain(Keys(engine, stage0.State), k => k.Contains("m:crane", StringComparison.Ordinal));

        // With resin, use the modifier: berry cost drops by one, the resin is charged, and onUse fires.
        var rich = SetResin(engine, 2);
        var s0 = Act(engine, rich, "buy");
        var used = Choose(engine, s0.State, Match(Keys(engine, s0.State), "m:crane"));
        Assert.Equal(2, Counter(used.State, "berry"));           // 3 - 1 (reduced cost of one berry)
        Assert.Equal(1, Counter(used.State, "resin"));           // 2 - 1 (price)
        Assert.Equal(5, Counter(used.State, "twig"));            // onUse ran after the commit
        Assert.Equal(1, Counter(used.State, "marker"));
    }

    // Gives seat a some resin by re-seeding with a resin start, reusing the same price/onUse lab.
    private static GameState SetResin(GameEngine engine, int resin)
    {
        // Rebuild with a resin start by loading a twin definition; keeps the test self-contained.
        var json = Lab(
            $$"""
            { "id": "berry", "scope": "player", "start": 3 },
            { "id": "twig", "scope": "player", "start": 0 },
            { "id": "resin", "scope": "player", "start": {{resin}} }
            """,
            """
            "engine": { "kind": "building", "abilities": [
              { "type": "costModifier", "id": "crane", "appliesTo": { "kind": "card" },
                "change": { "type": "reduce", "any": 1 },
                "price": { "counters": [ { "from": "$you", "counter": "resin", "amount": 1 } ] },
                "onUse": { "op": "gain", "counter": "twig", "amount": 5, "to": "$you" } } ] },
            "widget": { "kind": "card", "cost": { "counters": { "berry": 2 } } }
            """,
            """
            { "zone": "city", "def": "engine", "perSeat": true },
            { "zone": "target", "def": "widget" }
            """);
        return New(Load(json));
    }

    [Fact]
    public void OnUseScopeDoesNotLeakIntoTheEnclosingSequence()
    {
        var json = Lab(
            """
            { "id": "berry", "scope": "player", "start": 1 },
            { "id": "twig", "scope": "player", "start": 0 },
            { "id": "resin", "scope": "player", "start": 0 },
            { "id": "gold", "scope": "player", "start": 0 }
            """,
            """
            "reducer": { "kind": "building", "abilities": [
              { "type": "costModifier", "id": "disc", "appliesTo": { "kind": "card" },
                "change": { "type": "reduce", "counters": { "berry": 1 } },
                "onUse": { "op": "let", "bind": "leak", "number": 99 } } ] },
            "widget": { "kind": "card", "cost": { "counters": { "berry": 1 } } }
            """,
            """
            { "zone": "city", "def": "reducer", "perSeat": true },
            { "zone": "target", "def": "widget" }
            """,
            """
            { "id": "buy", "slot": "main", "effect": { "op": "seq", "steps": [
                { "op": "pay", "for": { "the": { "zone": "target", "kind": "card" } } },
                { "op": "gain", "counter": "gold", "amount": { "var": "leak" }, "to": "$you" } ] } }
            """);
        var engine = Load(json);
        var state = New(engine);

        var stage0 = Act(engine, state, "buy");                  // use the reducer so its onUse (let leak = 99) runs
        var done = Choose(engine, stage0.State, Match(Keys(engine, stage0.State), "m:disc"));
        Assert.Equal(DecisionKind.Turn, done.State.Decision!.Kind);
        Assert.Equal(0, Counter(done.State, "gold"));            // the onUse binding never reached the seq's next step
        Assert.Equal(1, Counter(done.State, "berry"));           // reduced to free; nothing spent
    }

    [Fact]
    public void APausedPaymentRoundTripsAndResumesIdentically()
    {
        var json = Lab(
            """
            { "id": "berry", "scope": "player", "start": 2 },
            { "id": "twig", "scope": "player", "start": 3 },
            { "id": "resin", "scope": "player", "start": 3 }
            """,
            """
            "jack": { "kind": "building", "abilities": [
              { "type": "costModifier", "id": "swap", "appliesTo": { "kind": "card" },
                "change": { "type": "substitute", "group": "resource", "count": 1 } } ] },
            "widget": { "kind": "card", "cost": { "counters": { "berry": 2 } } }
            """,
            """
            { "zone": "city", "def": "jack", "perSeat": true },
            { "zone": "target", "def": "widget" }
            """);
        var engine = Load(json);

        var stage0 = Act(engine, New(engine), "buy");
        var paused = Choose(engine, stage0.State, Match(Keys(engine, stage0.State), "m:swap")).State;
        Assert.Equal(DecisionKind.Choice, paused.Decision!.Kind);   // paused mid-payment, at the vector choice

        var reloaded = GameJson.ReadState(GameJson.WriteState(paused));
        Assert.Equal(GameJson.Hash(paused), GameJson.Hash(reloaded));
        Assert.Equal(Keys(engine, paused).ToArray(), Keys(engine, reloaded).ToArray());  // same options recompute from the reloaded frame

        // Resuming from the reloaded state reaches a byte-identical committed state.
        var fromLive = Choose(engine, paused, "v:berry=1,twig=1");
        var fromReload = Choose(engine, reloaded, "v:berry=1,twig=1");
        Assert.Equal(GameJson.Hash(fromLive.State), GameJson.Hash(fromReload.State));
    }

    [Fact]
    public void PayWithNoFeasiblePlanFailsAndChangesNothing()
    {
        var json = Lab(
            """
            { "id": "berry", "scope": "player", "start": 1 },
            { "id": "twig", "scope": "player", "start": 0 },
            { "id": "resin", "scope": "player", "start": 0 }
            """,
            """
            "widget": { "kind": "card", "cost": { "counters": { "berry": 5 } } }
            """,
            """
            { "zone": "target", "def": "widget" }
            """);
        var engine = Load(json);
        var state = New(engine);

        Assert.False(CanPay(engine, state));
        var result = Act(engine, state, "buy");                  // pay fails, so the seq's gain never runs
        Assert.Equal(1, Counter(result.State, "berry"));         // untouched
        Assert.Equal(0, Counter(result.State, "marker"));        // the marker was not gained
    }
}
