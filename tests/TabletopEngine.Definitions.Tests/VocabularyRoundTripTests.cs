using System.Collections.Immutable;
using System.Text.Json.Nodes;
using TabletopEngine.Definitions.Json;

namespace TabletopEngine.Definitions.Tests;

public class VocabularyRoundTripTests
{
    private static ImmutableSortedDictionary<string, T> OrdinalMap<T>(params (string Key, T Value)[] pairs) =>
        ImmutableSortedDictionary.CreateRange(StringComparer.Ordinal, pairs.Select(p => KeyValuePair.Create(p.Key, p.Value)));

    private static Selector EmptySelector() => new(
        Ref: null, AnyOf: [], Zone: [], Kind: [],
        Where: ImmutableSortedDictionary.Create<string, PropMatch>(StringComparer.Ordinal),
        Owner: null, Has: null, HostedBy: null, Hosting: null, SlotIn: null,
        Counter: ImmutableSortedDictionary.Create<string, IntMatch>(StringComparer.Ordinal),
        Not: [], If: null, Top: null);

    private static void AssertRoundTrips(Expr expr)
    {
        var ctx = new ParseContext();
        var json1 = ExprJson.WriteExpr(expr);
        var reread = ExprJson.ReadExpr(json1, "test", ctx);
        var json2 = ExprJson.WriteExpr(reread);
        Assert.Empty(ctx.Diagnostics);
        Assert.True(JsonNode.DeepEquals(json1, json2), $"{json1.ToJsonString()} vs {json2.ToJsonString()}");
    }

    private static void AssertRoundTrips(Condition cond)
    {
        var ctx = new ParseContext();
        var json1 = ConditionJson.WriteCondition(cond);
        var reread = ConditionJson.ReadCondition(json1, "test", ctx);
        var json2 = ConditionJson.WriteCondition(reread);
        Assert.Empty(ctx.Diagnostics);
        Assert.True(JsonNode.DeepEquals(json1, json2), $"{json1.ToJsonString()} vs {json2.ToJsonString()}");
    }

    private static void AssertRoundTrips(Selector selector)
    {
        var ctx = new ParseContext();
        var json1 = SelectorJson.WriteSelector(selector);
        var reread = SelectorJson.ReadSelector(json1, "test", ctx);
        var json2 = SelectorJson.WriteSelector(reread);
        Assert.Empty(ctx.Diagnostics);
        Assert.True(JsonNode.DeepEquals(json1, json2), $"{json1.ToJsonString()} vs {json2.ToJsonString()}");
    }

    private static void AssertRoundTrips(Ability ability)
    {
        var ctx = new ParseContext();
        var json1 = AbilityJson.WriteAbility(ability);
        var reread = AbilityJson.ReadAbility(json1, "test", ctx);
        var json2 = AbilityJson.WriteAbility(reread);
        Assert.Empty(ctx.Diagnostics);
        Assert.True(JsonNode.DeepEquals(json1, json2), $"{json1.ToJsonString()} vs {json2.ToJsonString()}");
    }

    private static void AssertRoundTrips(CostChange change)
    {
        var ctx = new ParseContext();
        var json1 = AbilityJson.WriteCostChange(change);
        var reread = AbilityJson.ReadCostChange(json1, "test", ctx);
        var json2 = AbilityJson.WriteCostChange(reread);
        Assert.Empty(ctx.Diagnostics);
        Assert.True(JsonNode.DeepEquals(json1, json2), $"{json1.ToJsonString()} vs {json2.ToJsonString()}");
    }

    [Fact] public void ConstExpr() => AssertRoundTrips(new ConstExpr(42));
    [Fact] public void VarExpr() => AssertRoundTrips(new VarExpr("n"));
    [Fact] public void CountExpr() => AssertRoundTrips(new CountExpr(new Target("$drawn", null)));
    [Fact] public void CounterExpr() => AssertRoundTrips(new CounterExpr("berry", new HolderRef("$you", null, null)));
    [Fact] public void CounterSumExpr() => AssertRoundTrips(new CounterSumExpr("resource", new HolderRef("$you", null, null)));
    [Fact] public void CounterTypesExpr() => AssertRoundTrips(new CounterTypesExpr("resource", new HolderRef("$you", null, null), 2));
    [Fact] public void SumExpr() => AssertRoundTrips(new SumExpr(new Target(null, EmptySelector() with { Kind = ["card"] }), new PropExpr("points", new EntityRef("$it", null, null))));
    [Fact] public void GroupsExpr() => AssertRoundTrips(new GroupsExpr(new Target(null, EmptySelector() with { Kind = ["card"] }), "color", 3));
    [Fact] public void ComponentsExpr() => AssertRoundTrips(new ComponentsExpr(new Target(null, EmptySelector() with { Kind = ["cell"] }), "hexAdj", 2));
    [Fact] public void DiameterExpr() => AssertRoundTrips(new DiameterExpr(new Target(null, EmptySelector() with { Kind = ["cell"] }), "hexAdj"));
    [Fact] public void PatternExpr() => AssertRoundTrips(new PatternExpr(
        new Target(null, EmptySelector() with { Kind = ["cell"] }),
        [new PatternCell(0, 0, new CompareCond(CompareOp.Eq, new PropExpr("c", new EntityRef("$it", null, null)), new ConstExpr(1))),
         new PatternCell(1, 0, new CompareCond(CompareOp.Eq, new PropExpr("c", new EntityRef("$it", null, null)), new ConstExpr(2)))],
        true));
    [Fact] public void PropExpr() => AssertRoundTrips(new PropExpr("points", new EntityRef("$it", null, null)));
    [Fact] public void ValueExpr() => AssertRoundTrips(new ValueExpr("bonus", new EntityRef("$this", null, null)));

    [Fact]
    public void ArithExprEachOp()
    {
        foreach (var op in Enum.GetValues<ArithOp>())
        {
            AssertRoundTrips(new ArithExpr(op, [new ConstExpr(1), new ConstExpr(2)]));
        }
    }

    [Fact] public void AllCond() => AssertRoundTrips(new AllCond([new ExistsCond(new Target("$drawn", null))]));
    [Fact] public void AnyCond() => AssertRoundTrips(new AnyCond([new ExistsCond(new Target("$drawn", null))]));
    [Fact] public void NotCond() => AssertRoundTrips(new NotCond(new ExistsCond(new Target("$drawn", null))));

    [Fact]
    public void CompareCondEachOp()
    {
        foreach (var op in Enum.GetValues<CompareOp>())
        {
            AssertRoundTrips(new CompareCond(op, new ConstExpr(1), new ConstExpr(2)));
        }
    }

    [Fact] public void ExistsCond() => AssertRoundTrips(new ExistsCond(new Target(null, EmptySelector() with { Kind = ["card"] })));
    [Fact] public void HoldsCondWithoutFor() => AssertRoundTrips(new HoldsCond("requirement", new EntityRef("$this", null, null), null));
    [Fact] public void HoldsCondWithFor() => AssertRoundTrips(new HoldsCond("requirement", new EntityRef("$this", null, null), new PlayerRef("$you", null, null, null)));
    [Fact] public void CanPayCondMinimal() => AssertRoundTrips(new CanPayCond(new EntityRef("$card", null, null), null, null));

    [Fact]
    public void CanPayCondFull() => AssertRoundTrips(new CanPayCond(
        new EntityRef("$card", null, null),
        new PlayerRef("$you", null, null, null),
        new Discount(new ConstExpr(1), OrdinalMap(("twig", (Expr)new ConstExpr(1))), "star")));

    [Fact] public void SamePlayerCond() => AssertRoundTrips(new SamePlayerCond(new PlayerRef("$you", null, null, null), new PlayerRef("$opponent", null, null, null)));

    [Fact]
    public void EntityRefForms()
    {
        AssertRoundTripsEntityRef(new EntityRef("$this", null, null));
        AssertRoundTripsEntityRef(new EntityRef(null, new EntityRef("$worker", null, null), null));
        AssertRoundTripsEntityRef(new EntityRef(null, null, EmptySelector() with { Kind = ["card"] }));
    }

    private static void AssertRoundTripsEntityRef(EntityRef r)
    {
        var ctx = new ParseContext();
        var json1 = ReferenceJson.WriteEntityRef(r);
        var reread = ReferenceJson.ReadEntityRef(json1, "test", ctx);
        var json2 = ReferenceJson.WriteEntityRef(reread);
        Assert.Empty(ctx.Diagnostics);
        Assert.True(JsonNode.DeepEquals(json1, json2));
    }

    [Fact]
    public void PlayerRefForms()
    {
        AssertRoundTripsPlayerRef(new PlayerRef("$you", null, null, null));
        AssertRoundTripsPlayerRef(new PlayerRef(null, new EntityRef("$card", null, null), null, null));
        AssertRoundTripsPlayerRef(new PlayerRef(null, null, new EntityRef("$card", null, null), null));
        AssertRoundTripsPlayerRef(new PlayerRef(null, null, null, new PlayerRef("$you", null, null, null)));
    }

    private static void AssertRoundTripsPlayerRef(PlayerRef r)
    {
        var ctx = new ParseContext();
        var json1 = ReferenceJson.WritePlayerRef(r);
        var reread = ReferenceJson.ReadPlayerRef(json1, "test", ctx);
        var json2 = ReferenceJson.WritePlayerRef(reread);
        Assert.Empty(ctx.Diagnostics);
        Assert.True(JsonNode.DeepEquals(json1, json2));
    }

    [Fact]
    public void ZoneRefForms()
    {
        AssertRoundTripsZoneRef(new ZoneRef("hand:hare", null, null));
        AssertRoundTripsZoneRef(new ZoneRef("workers", new PlayerRef("$you", null, null, null), null));
        AssertRoundTripsZoneRef(new ZoneRef(null, null, new EntityRef("$card", null, null)));
    }

    private static void AssertRoundTripsZoneRef(ZoneRef r)
    {
        var ctx = new ParseContext();
        var json1 = ReferenceJson.WriteZoneRef(r);
        var reread = ReferenceJson.ReadZoneRef(json1, "test", ctx);
        var json2 = ReferenceJson.WriteZoneRef(reread);
        Assert.Empty(ctx.Diagnostics);
        Assert.True(JsonNode.DeepEquals(json1, json2));
    }

    [Fact]
    public void HolderRefForms()
    {
        AssertRoundTripsHolderRef(new HolderRef("game", null, null));
        AssertRoundTripsHolderRef(new HolderRef(null, new PlayerRef("$you", null, null, null), null));
        AssertRoundTripsHolderRef(new HolderRef(null, null, new EntityRef("$this", null, null)));
    }

    private static void AssertRoundTripsHolderRef(HolderRef r)
    {
        var ctx = new ParseContext();
        var json1 = ReferenceJson.WriteHolderRef(r);
        var reread = ReferenceJson.ReadHolderRef(json1, "test", ctx);
        var json2 = ReferenceJson.WriteHolderRef(reread);
        Assert.Empty(ctx.Diagnostics);
        Assert.True(JsonNode.DeepEquals(json1, json2));
    }

    [Fact]
    public void CounterRefForms()
    {
        Assert.Equal(new CounterRef("berry", null), ReferenceJson.ReadCounterRef(JsonValue.Create("berry"), "test", new ParseContext()));
        Assert.Equal(new CounterRef(null, "$r"), ReferenceJson.ReadCounterRef(JsonValue.Create("$r"), "test", new ParseContext()));
    }

    [Fact]
    public void PropValueForms()
    {
        AssertRoundTripsPropValue(new PropValue("green", null));
        AssertRoundTripsPropValue(new PropValue(null, 3));
    }

    private static void AssertRoundTripsPropValue(PropValue v)
    {
        var ctx = new ParseContext();
        var json1 = ReferenceJson.WritePropValue(v);
        var reread = ReferenceJson.ReadPropValue(json1, "test", ctx);
        var json2 = ReferenceJson.WritePropValue(reread);
        Assert.Empty(ctx.Diagnostics);
        Assert.True(JsonNode.DeepEquals(json1, json2));
    }

    [Fact]
    public void PropMatchForms()
    {
        AssertRoundTripsPropMatch(new PropMatch(new PropValue("green", null), [], null, null));
        AssertRoundTripsPropMatch(new PropMatch(null, [new PropValue("green", null), new PropValue("blue", null)], null, null));
        AssertRoundTripsPropMatch(new PropMatch(null, [], new EntityRef("$card", null, null), null));
        AssertRoundTripsPropMatch(new PropMatch(null, [], null, new PropValue("event", null)));
    }

    private static void AssertRoundTripsPropMatch(PropMatch m)
    {
        var ctx = new ParseContext();
        var json1 = SelectorJson.WritePropMatch(m);
        var reread = SelectorJson.ReadPropMatch(json1, "test", ctx);
        var json2 = SelectorJson.WritePropMatch(reread);
        Assert.Empty(ctx.Diagnostics);
        Assert.True(JsonNode.DeepEquals(json1, json2));
    }

    [Fact]
    public void SelectorFullShape() => AssertRoundTrips(new Selector(
        Ref: null,
        AnyOf: [new Target("$drawn", null)],
        Zone: [new ZoneRef("city:$you", null, null)],
        Kind: ["card"],
        Where: OrdinalMap(("color", (PropMatch)new PropMatch(new PropValue("green", null), [], null, null))),
        Owner: new PlayerRef("$you", null, null, null),
        Has: "onPlay",
        HostedBy: new EntityRef("$this", null, null),
        Hosting: EmptySelector() with { Kind = ["worker"] },
        SlotIn: new SlotSet("row", new ConstExpr(0)),
        Counter: OrdinalMap(("occupied", (IntMatch)new IntMatch(CompareOp.Gte, new ConstExpr(1)))),
        Not: [new EntityRef("$this", null, null)],
        If: new AllCond([]),
        Top: new ConstExpr(3),
        Spread: new SpreadSpec(new Target("$this", null), "adj", new AllCond([]), null, new ConstExpr(2))));

    [Fact] public void NamedAbility() => AssertRoundTrips(new NamedAbility("onPlay", new Settle()));

    [Fact]
    public void TriggerAbilityFull() => AssertRoundTrips(new TriggerAbility(
        "cardPlayed",
        new EventFilter(OrdinalMap(("player", (FieldMatch)new FieldMatch(new PlayerRef("$opponent", null, null, null), null, null, null, null)))),
        new AllCond([]),
        new Settle()));

    [Fact]
    public void CostModifierAbilityFull() => AssertRoundTrips(new CostModifierAbility(
        "crane",
        new ReduceCost(ImmutableSortedDictionary.Create<string, int>(StringComparer.Ordinal), 3),
        "star",
        new Target(null, EmptySelector() with { Kind = ["construction"] }),
        new AllCond([]),
        new Price([], [new GiveUp(new Target("$this", null), new ZoneRef("discard", null, null), 1, null)]),
        new Settle()));

    [Fact]
    public void ActionAbility() => AssertRoundTrips(new ActionAbility(new ActionDef(
        "special", ActionSlot.Free, OrdinalMap(("target", (Target)new Target("$this", null))), new AllCond([]), new Settle())));

    [Fact] public void ReduceCost() => AssertRoundTrips(new ReduceCost(OrdinalMap(("twig", 1)), 2));
    [Fact] public void SubstituteCost() => AssertRoundTrips(new SubstituteCost("resource", 2));
    [Fact] public void ReplaceCost() => AssertRoundTrips(new ReplaceCost(new Cost(OrdinalMap(("berry", 2)), [])));
}
