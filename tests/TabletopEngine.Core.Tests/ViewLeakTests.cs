using System.Collections.Immutable;
using TabletopEngine.Definitions;

namespace TabletopEngine.Core.Tests;

/// <summary>docs/engine-design/07-build-order.md slice 8: "A leak test over fuzz runs of High Card:
/// no view and no redacted event contains the id of a hidden entity." High Card has a hidden deck,
/// two owner-only hands and two public play areas, so at every point each seat has entities it must
/// not see. The fuzz drives random games and, after every action, checks each seat's
/// <see cref="GameEngine.View"/> and redacted <see cref="GameEngine.ViewEvents"/> against the set of
/// entities that seat cannot see in that state. A structural check on the opening position keeps the
/// proof from passing vacuously (the view really does hide the opponent's hand, not everything).</summary>
public class ViewLeakTests
{
    private const int GameCount = 500;

    private static readonly ImmutableSortedDictionary<string, string> NoOptions =
        ImmutableSortedDictionary.Create<string, string>(StringComparer.Ordinal);

    private static GameEngine LoadFixture(string name)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "games", name);
            if (Directory.Exists(candidate))
            {
                var def = DefinitionJson.ReadDefinitionFolder(candidate, out var report);
                Assert.Empty(report.Diagnostics);
                var load = GameEngine.Load(def);
                Assert.NotNull(load.Engine);
                return load.Engine!;
            }
        }

        throw new DirectoryNotFoundException($"Could not find games/{name} above {AppContext.BaseDirectory}");
    }

    private static (GameAction Action, RngState Next) Pick(RngState rng, ImmutableArray<GameAction> options)
    {
        var (next, value) = Pcg32.Next(rng);
        return (options[(int)(value % (uint)options.Length)], next);
    }

    /// <summary>The entities the seat cannot see in this state: those whose zone's visibility excludes
    /// it. The leak check asserts none of these ids surface in the seat's view or redacted events.</summary>
    private static ImmutableHashSet<EntityId> HiddenFrom(GameEngine engine, GameState state, PlayerId viewer)
    {
        var hidden = ImmutableHashSet.CreateBuilder<EntityId>();
        foreach (var (id, entity) in state.Entities)
        {
            if (!ViewBuilder.SeatsThatSee(engine.Compiled, state, entity.Zone).Contains(viewer))
            {
                hidden.Add(id);
            }
        }

        return hidden.ToImmutable();
    }

    private static void AssertNoLeak(GameEngine engine, GameState state, ImmutableArray<GameEvent> events, ref bool sawHidden)
    {
        foreach (var viewer in engine.Compiled.Seats)
        {
            var hidden = HiddenFrom(engine, state, viewer);
            if (hidden.IsEmpty)
            {
                continue;
            }

            sawHidden = true;
            var view = engine.View(state, viewer);

            foreach (var id in hidden)
            {
                Assert.False(view.Entities.ContainsKey(id), $"View for {viewer.Value} leaked hidden entity e{id.Value} in Entities.");
            }

            foreach (var (zoneId, zoneView) in view.Zones)
            {
                if (zoneView.Items is not { } items)
                {
                    continue;                                   // hidden zone: only a count is shown
                }

                foreach (var slot in items)
                {
                    if (slot is { } entity)
                    {
                        Assert.False(hidden.Contains(entity), $"View for {viewer.Value} leaked hidden entity e{entity.Value} via zone {zoneId.Value}.");
                    }
                }
            }

            // A visible entity must not point at a hidden one through its host link.
            foreach (var (_, entity) in view.Entities)
            {
                if (entity.Host is { } host)
                {
                    Assert.False(hidden.Contains(host), $"View for {viewer.Value} leaked hidden host e{host.Value}.");
                }
            }

            // Redacted log args never name a hidden entity.
            foreach (var action in view.Log)
            {
                foreach (var (_, arg) in action.Args)
                {
                    if (EntityIdFormat.TryParse(arg, out var argId))
                    {
                        Assert.False(hidden.Contains(argId), $"View log for {viewer.Value} leaked hidden entity e{argId.Value}.");
                    }
                }
            }

            // Redacted events never name a hidden entity in any field.
            foreach (var redacted in engine.ViewEvents(events, viewer))
            {
                foreach (var (_, value) in redacted.Fields)
                {
                    if (value.Kind != ValueKind.Entities)
                    {
                        continue;
                    }

                    foreach (var entity in value.Entities)
                    {
                        Assert.False(hidden.Contains(entity), $"Event '{redacted.Name}' leaked hidden entity e{entity.Value} to {viewer.Value}.");
                    }
                }
            }
        }
    }

    [Fact]
    public void HighCardViewsAndEventsNeverLeakAHiddenEntityId()
    {
        var engine = LoadFixture("high-card");
        var sawHidden = false;

        for (var g = 0; g < GameCount; g++)
        {
            var state = engine.NewGame(new GameSetup((ulong)g, NoOptions));
            AssertNoLeak(engine, state, ImmutableArray<GameEvent>.Empty, ref sawHidden);
            var agent = Pcg32.Seed((ulong)g, 23);

            var guard = 0;
            while (state.Result is null)
            {
                Assert.True(++guard < 500, "A High Card game did not terminate.");
                var legal = engine.LegalActions(state);
                Assert.NotEmpty(legal);
                (var chosen, agent) = Pick(agent, legal);
                var applied = engine.Apply(state, chosen);
                Assert.Equal(ApplyStatus.Applied, applied.Status);
                state = applied.State;
                AssertNoLeak(engine, state, applied.Events, ref sawHidden);
            }
        }

        Assert.True(sawHidden, "The fuzz never reached a state with a hidden entity, so the leak check was vacuous.");
    }

    [Fact]
    public void OpeningViewHidesTheOpponentsHandButKeepsTheMechanismHonest()
    {
        var engine = LoadFixture("high-card");
        var state = engine.NewGame(new GameSetup(7, NoOptions));

        var a = new PlayerId("a");
        var b = new PlayerId("b");
        var view = engine.View(state, a);

        // a sees its own hand's contents.
        var ownHand = view.Zones[new ZoneId("hand:a")];
        Assert.Equal(6, ownHand.Count);
        Assert.NotNull(ownHand.Items);
        Assert.Equal(6, ownHand.Items!.Count);

        // a sees that b holds six cards, but not which.
        var otherHand = view.Zones[new ZoneId("hand:b")];
        Assert.Equal(6, otherHand.Count);
        Assert.Null(otherHand.Items);

        // The hidden deck shows only its (zero, after dealing) count.
        Assert.Null(view.Zones[new ZoneId("deck")].Items);

        // Entities carried are exactly a's own six cards; b's six are absent.
        Assert.Equal(6, view.Entities.Count);
        var bHandCards = state.Entities.Where(kv => kv.Value.Zone.Equals(new ZoneId("hand:b"))).Select(kv => kv.Key).ToImmutableArray();
        Assert.Equal(6, bHandCards.Length);
        foreach (var id in bHandCards)
        {
            Assert.False(view.Entities.ContainsKey(id));
        }

        // b's own view is the mirror image.
        var bView = engine.View(state, b);
        Assert.NotNull(bView.Zones[new ZoneId("hand:b")].Items);
        Assert.Null(bView.Zones[new ZoneId("hand:a")].Items);
    }

    [Fact]
    public void RevealedCardsBecomeVisibleToBothSeats()
    {
        var engine = LoadFixture("high-card");
        var a = new PlayerId("a");
        var b = new PlayerId("b");

        var state = engine.NewGame(new GameSetup(3, NoOptions));

        // a reveals: choose to play one card, which moves it to the public "played" zone.
        state = engine.Apply(state, new GameAction(a, "reveal", NoOptions)).State;
        var choose = engine.LegalActions(state).First(x => x.Type == "choose");
        var applied = engine.Apply(state, choose);
        state = applied.State;

        var playedByA = state.Entities.Where(kv => kv.Value.Zone.Equals(new ZoneId("played:a"))).Select(kv => kv.Key).ToImmutableArray();
        Assert.NotEmpty(playedByA);

        // Both seats now see every revealed card and the move/reveal events naming it.
        foreach (var viewer in new[] { a, b })
        {
            var view = engine.View(state, viewer);
            foreach (var id in playedByA)
            {
                Assert.True(view.Entities.ContainsKey(id));
                Assert.Contains(id, view.Zones[new ZoneId("played:a")].Items!);
            }

            var moved = engine.ViewEvents(applied.Events, viewer).Where(e => e.Name == "entityMoved").ToImmutableArray();
            Assert.NotEmpty(moved);
            foreach (var e in moved)
            {
                Assert.NotEmpty(e.Fields["entity"].Entities);     // not redacted: both seats are in the audience
            }
        }
    }

    [Fact]
    public void InspectReportsLiveTriggersModifiersAndAReadableStack()
    {
        var engine = LoadFixture("high-card");
        var state = engine.NewGame(new GameSetup(1, NoOptions));

        // Mid-action: a reveal pauses on its chooseNumber, so the stack is non-empty.
        state = engine.Apply(state, new GameAction(new PlayerId("a"), "reveal", NoOptions)).State;

        var inspection = engine.Inspect(state);
        Assert.Same(state, inspection.State);                      // the full state is handed back verbatim
        Assert.NotEmpty(inspection.Stack);
        Assert.Contains(inspection.Stack, f => f.Op == "chooseNumber");
        // High Card declares no rules, entity triggers or cost modifiers.
        Assert.Empty(inspection.Triggers);
        Assert.Empty(inspection.Modifiers);
    }

    [Fact]
    public void DescribeLabelsActionsReadably()
    {
        var engine = LoadFixture("high-card");
        var state = engine.NewGame(new GameSetup(1, NoOptions));
        var a = new PlayerId("a");

        Assert.Equal("a: reveal", engine.Describe(state, new GameAction(a, "reveal", NoOptions)));

        var choose = new GameAction(a, "choose", NoOptions.SetItem("pick", "2"));
        Assert.Equal("a chooses 2", engine.Describe(state, choose));
    }
}
