using System.Collections.Immutable;
using System.Text.Json.Nodes;
using TabletopEngine.Definitions.Json;

namespace TabletopEngine.Definitions.Tests;

/// <summary>One scenario per op: docs/engine-design/07-build-order.md slice 2 requires that
/// "every JSON example in this spec" parses and round-trips, and every op is such an example.
/// Compares by JsonNode.DeepEquals rather than record equality, because ImmutableArray/
/// ImmutableSortedDictionary compare by reference, not value (docs/engine-design/01-design.md,
/// Serialization: "Record == is not usable here").</summary>
public class EffectRoundTripTests
{
    private static void AssertRoundTrips(Effect effect)
    {
        var ctx = new ParseContext();
        var written1 = EffectJson.WriteEffect(effect);
        var reread = EffectJson.ReadEffect(written1, "test", ctx);
        var written2 = EffectJson.WriteEffect(reread);

        Assert.Empty(ctx.Diagnostics);
        Assert.True(JsonNode.DeepEquals(written1, written2), $"Round-trip mismatch.\nFirst:  {written1.ToJsonString()}\nSecond: {written2.ToJsonString()}");
    }

    private static Selector EmptySelector() => new(
        Ref: null, AnyOf: [], Zone: [], Kind: [],
        Where: ImmutableSortedDictionary.Create<string, PropMatch>(StringComparer.Ordinal),
        Owner: null, Has: null, HostedBy: null, Hosting: null, SlotIn: null,
        Counter: ImmutableSortedDictionary.Create<string, IntMatch>(StringComparer.Ordinal),
        Not: [], If: null, Top: null);

    private static ImmutableSortedDictionary<string, T> OrdinalMap<T>(params (string Key, T Value)[] pairs) =>
        ImmutableSortedDictionary.CreateRange(StringComparer.Ordinal, pairs.Select(p => KeyValuePair.Create(p.Key, p.Value)));

    [Fact]
    public void Seq() => AssertRoundTrips(new Seq([new Settle(), new Settle()]));

    [Fact]
    public void IfWithElse() => AssertRoundTrips(new If(new AllCond([]), new Settle(), new Settle()));

    [Fact]
    public void IfWithoutElse() => AssertRoundTrips(new If(new AllCond([]), new Settle(), null));

    [Fact]
    public void May() => AssertRoundTrips(new May(new Settle(), new PlayerRef("hare", null, null, null), "Optional?"));

    [Fact]
    public void ForEach() => AssertRoundTrips(new ForEach(
        new Iterable(new Target("$drawn", null), null, false), "c", new Settle(),
        IterOrder.Chooser, new PlayerRef("hare", null, null, null), new ConstExpr(1), new ConstExpr(3), "Pick"));

    [Fact]
    public void ForEachOverPlayers() => AssertRoundTrips(new ForEach(new Iterable(null, null, true), "p", new Settle()));

    [Fact]
    public void ForEachOverCounterGroup() => AssertRoundTrips(new ForEach(new Iterable(null, "resource", false), "r", new Settle()));

    [Fact]
    public void Repeat() => AssertRoundTrips(new Repeat(new Settle(), new ConstExpr(2), null, null));

    [Fact]
    public void Call() => AssertRoundTrips(new Call(
        "playCard",
        OrdinalMap(("card", new Arg(new ConstExpr(3), null, null, null, null, null))),
        new PlayerRef("$you", null, null, null)));

    [Fact]
    public void Invoke() => AssertRoundTrips(new Invoke(new EntityRef("$this", null, null), "onPlay", new PlayerRef("hare", null, null, null)));

    [Fact]
    public void LetNumber() => AssertRoundTrips(new Let("n", new ConstExpr(5), null, null, null, null, null));

    [Fact]
    public void LetPlayer() => AssertRoundTrips(new Let("p", null, new PlayerRef("$you", null, null, null), null, null, null, null));

    [Fact]
    public void LetEntities() => AssertRoundTrips(new Let("e", null, null, new Target("$drawn", null), null, null, null));

    [Fact]
    public void LetZone() => AssertRoundTrips(new Let("z", null, null, null, new ZoneRef("hand", null, null), null, null));

    [Fact]
    public void LetCounter() => AssertRoundTrips(new Let("c", null, null, null, null, new CounterRef("berry", null), null));

    [Fact]
    public void LetText() => AssertRoundTrips(new Let("t", null, null, null, null, null, "hello"));

    [Fact]
    public void Settle() => AssertRoundTrips(new Settle());

    [Fact]
    public void ChooseEntity() => AssertRoundTrips(new ChooseEntity(
        new Target(null, EmptySelector() with { Kind = ["card"] }), "pick", new ConstExpr(1), new ConstExpr(1), null, "Pick a card"));

    [Fact]
    public void ChooseCounterByGroup() => AssertRoundTrips(new ChooseCounter(
        new CounterSet("resource", []), "r", new ConstExpr(0), new ConstExpr(3), true, new HolderRef("$you", null, null), null, null));

    [Fact]
    public void ChooseCounterByList() => AssertRoundTrips(new ChooseCounter(
        new CounterSet(null, ["twig", "resin"]), "r", null, null, false, null, null, null));

    [Fact]
    public void ChooseNumber() => AssertRoundTrips(new ChooseNumber(new ConstExpr(0), new ConstExpr(5), "n", null, null));

    [Fact]
    public void ChooseBranch() => AssertRoundTrips(new ChooseBranch(
        [new Branch("a", null, new Settle()), new Branch("b", new AllCond([]), new Settle())], null, null, null, null));

    [Fact]
    public void Gain() => AssertRoundTrips(new Gain(new CounterRef("berry", null), new ConstExpr(1), null, new HolderRef("$you", null, null)));

    [Fact]
    public void Lose() => AssertRoundTrips(new Lose(new CounterRef("berry", null), new ConstExpr(1), null, new HolderRef("$you", null, null), true));

    [Fact]
    public void Set() => AssertRoundTrips(new Set(new HolderRef("$you", null, null), new CounterRef("berry", null), new ConstExpr(3)));

    [Fact]
    public void Transfer() => AssertRoundTrips(new Transfer(
        new HolderRef("$you", null, null), new HolderRef("$opponent", null, null), new CounterRef("berry", null), new ConstExpr(1)));

    [Fact]
    public void Move() => AssertRoundTrips(new Move(new Target("$drawn", null), new ZoneRef("hand", null, null), Position.Top, "moved"));

    [Fact]
    public void Attach() => AssertRoundTrips(new Attach(new Target("$worker", null), new EntityRef("$this", null, null), new ZoneRef("workers", null, null), null));

    [Fact]
    public void Shuffle() => AssertRoundTrips(new Shuffle(new ZoneRef("deck", null, null)));

    [Fact]
    public void Refill() => AssertRoundTrips(new Refill(new ZoneRef("meadow", null, null), new ZoneRef("deck", null, null)));

    [Fact]
    public void Reveal() => AssertRoundTrips(new Reveal(new Target("$drawn", null), new PlayerRef("$opponent", null, null, null)));

    [Fact]
    public void Roll() => AssertRoundTrips(new Roll(new ConstExpr(6), "d"));

    [Fact]
    public void Pay() => AssertRoundTrips(new Pay(
        new EntityRef("$card", null, null),
        new Cost(OrdinalMap(("twig", 1)), []),
        new PlayerRef("$you", null, null, null),
        new Discount(new ConstExpr(2), ImmutableSortedDictionary.Create<string, Expr>(StringComparer.Ordinal), null)));

    [Fact]
    public void PayWithGiveUp() => AssertRoundTrips(new Pay(
        null,
        new Cost(ImmutableSortedDictionary.Create<string, int>(StringComparer.Ordinal), [new GiveUp(new Target("$hand", null), new ZoneRef("discard", null, null), 1, null)]),
        null,
        null));

    [Fact]
    public void Emit() => AssertRoundTrips(new Emit(
        "cardPlayed",
        OrdinalMap(("player", new Arg(null, new PlayerRef("$you", null, null, null), null, null, null, null)))));
}
