using System.Collections.Immutable;
using System.Security.Cryptography;

namespace TabletopEngine.Core.Tests;

public class GameStateSerializationTests
{
    private static readonly PlayerId Hare = new("hare");
    private static readonly PlayerId Tortoise = new("tortoise");

    private static ImmutableSortedDictionary<string, int> StringDict(params (string Key, int Value)[] pairs) =>
        ImmutableSortedDictionary.CreateRange(StringComparer.Ordinal, pairs.Select(p => KeyValuePair.Create(p.Key, p.Value)));

    private static ImmutableSortedDictionary<string, string> StringStringDict(params (string Key, string Value)[] pairs) =>
        ImmutableSortedDictionary.CreateRange(StringComparer.Ordinal, pairs.Select(p => KeyValuePair.Create(p.Key, p.Value)));

    // Exercises every field of GameState, including a non-empty Stack frame (with every Value
    // kind bound in Vars), a queued trigger, a slotted zone with an empty slot, a finished
    // result and a log entry with a redacted arg — the full shape the round-trip has to survive.
    private static GameState BuildSampleState()
    {
        var farm = new EntityId(1);
        var worker = new EntityId(2);

        var players = ImmutableSortedDictionary.CreateRange(Comparer<PlayerId>.Default,
        [
            KeyValuePair.Create(Hare, new PlayerState(StringDict(("berry", 3), ("twig", 1)))),
            KeyValuePair.Create(Tortoise, new PlayerState(StringDict(("berry", 0)))),
        ]);

        var entities = ImmutableSortedDictionary.CreateRange(Comparer<EntityId>.Default,
        [
            KeyValuePair.Create(farm, new Entity(farm, "farm", Hare, new ZoneId("board"), 0, null, StringDict(("workers", 1)))),
            KeyValuePair.Create(worker, new Entity(worker, "worker", Hare, new ZoneId("board"), 0, farm, StringDict())),
        ]);

        var zones = ImmutableSortedDictionary.CreateRange(Comparer<ZoneId>.Default,
        [
            KeyValuePair.Create(new ZoneId("board"), ImmutableList.Create<EntityId?>(farm, null, worker)),
            KeyValuePair.Create(new ZoneId("deck"), ImmutableList<EntityId?>.Empty),
        ]);

        var frame = new Frame(
            Node: 7,
            Pc: 2,
            Root: RootKind.MainAction,
            You: Hare,
            This: farm,
            Vars: ImmutableSortedDictionary.CreateRange(StringComparer.Ordinal,
            [
                KeyValuePair.Create("n", new Value(ValueKind.Number, 3, null, ImmutableArray<EntityId>.Empty, null)),
                KeyValuePair.Create("who", new Value(ValueKind.Player, 0, Hare.Value, ImmutableArray<EntityId>.Empty, null)),
                KeyValuePair.Create("picked", new Value(ValueKind.Entities, 0, null, ImmutableArray.Create(farm, worker), null)),
                KeyValuePair.Create("spend", new Value(ValueKind.Counter, 0, "berry", ImmutableArray<EntityId>.Empty, null)),
                KeyValuePair.Create("dest", new Value(ValueKind.Zone, 0, "board", ImmutableArray<EntityId>.Empty, null)),
                KeyValuePair.Create("note", new Value(ValueKind.Text, 0, "e23", ImmutableArray<EntityId>.Empty, null)),
                KeyValuePair.Create("bag", new Value(ValueKind.Bag, 0, null, ImmutableArray<EntityId>.Empty, StringDict(("berry", 2), ("twig", 1)))),
            ]),
            Picks: ImmutableList.Create("e1", "skip"),
            Skippable: true);

        var trigger = new PendingTrigger(
            Source: worker,
            Controller: Hare,
            Node: 12,
            Event: new GameEvent(
                "cardPlayed",
                ImmutableSortedDictionary.CreateRange(StringComparer.Ordinal,
                [
                    KeyValuePair.Create("player", new Value(ValueKind.Player, 0, Hare.Value, ImmutableArray<EntityId>.Empty, null)),
                ]),
                ImmutableArray.Create(Hare, Tortoise)));

        var result = new GameResult(
            ImmutableArray.Create(Hare),
            ImmutableSortedDictionary.CreateRange(Comparer<PlayerId>.Default,
            [
                KeyValuePair.Create(Hare, new ScoreSheet(StringDict(("points", 12)), 12, ImmutableArray.Create(1))),
                KeyValuePair.Create(Tortoise, new ScoreSheet(StringDict(("points", 9)), 9, ImmutableArray.Create(0))),
            ]));

        var log = ImmutableList.Create(
            new LoggedAction(new GameAction(Hare, "playCard", StringStringDict(("card", "e1"))), ImmutableArray<string>.Empty),
            new LoggedAction(new GameAction(Tortoise, "choose", StringStringDict(("pick", "hidden"))), ImmutableArray.Create("pick")));

        return new GameState(
            DefinitionHash: "abc123",
            Setup: new GameSetup(42UL, StringStringDict(("variant", "duo"))),
            Seq: 5,
            Rng: new RngState(999UL, 777UL),
            Flow: new FlowState("spring", FlowStage.Turns, 2, 3, Hare, true, false, 0),
            Players: players,
            Globals: StringDict(("sun", 4)),
            Entities: entities,
            Zones: zones,
            Stack: ImmutableList.Create(frame),
            Triggers: ImmutableList.Create(trigger),
            Decision: new Decision(Hare, DecisionKind.Choice, 7, "Pick a card"),
            Result: result,
            Log: log);
    }

    [Fact]
    public void RoundTripsByteForByte()
    {
        var state = BuildSampleState();

        var reloaded = GameJson.ReadState(GameJson.WriteState(state));

        Assert.Equal(GameJson.CanonicalBytes(state), GameJson.CanonicalBytes(reloaded));
    }

    [Fact]
    public void CanonicalBytesAreStableAcrossCalls()
    {
        var state = BuildSampleState();

        Assert.Equal(GameJson.CanonicalBytes(state), GameJson.CanonicalBytes(state));
    }

    [Fact]
    public void HashIsLowercaseHexSha256OfCanonicalBytes()
    {
        var state = BuildSampleState();

        var expected = Convert.ToHexStringLower(SHA256.HashData(GameJson.CanonicalBytes(state)));

        Assert.Equal(expected, GameJson.Hash(state));
    }

    [Fact]
    public void StringKeyedDictionariesSerializeInOrdinalNotCultureOrder()
    {
        // Ordinal: 'Z' (0x5A) sorts before 'a' (0x61). A culture-aware comparison sorts "apple"
        // first. docs/engine-design/01-design.md, Determinism rule 1 ("... with ordinal comparers").
        var state = BuildSampleState() with { Globals = StringDict(("apple", 1), ("Zebra", 2)) };

        var json = GameJson.WriteState(state);

        Assert.True(json.IndexOf("\"Zebra\"", StringComparison.Ordinal) < json.IndexOf("\"apple\"", StringComparison.Ordinal));
    }
}
