using System.Collections.Immutable;
using TabletopEngine.Definitions;

namespace TabletopEngine.Core.Tests;

/// <summary>docs/engine-design/07-build-order.md slice 4: "Two more fixture games, Pig (dice) and
/// High Card (a deck and two hidden hands), each run 1,000 random games with the conservation
/// invariants on." The fixtures' own <c>checks.invariants</c> are evaluated after every action,
/// alongside structural checks (counter non-negativity; a constant card count).</summary>
public class FixtureFuzzTests
{
    private const int GameCount = 1_000;

    private static readonly ImmutableSortedDictionary<string, string> NoOptions =
        ImmutableSortedDictionary.Create<string, string>(StringComparer.Ordinal);

    private static GameEngine LoadFixture(string name)
    {
        var def = DefinitionJson.ReadDefinitionFolder(FixtureFolder(name), out var report);
        Assert.Empty(report.Diagnostics);
        var load = GameEngine.Load(def);
        Assert.True(load.Report.IsValid, "Fixture did not validate: " + name);
        Assert.NotNull(load.Engine);
        return load.Engine!;
    }

    private static string FixtureFolder(string name)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "games", name);
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new DirectoryNotFoundException($"Could not find games/{name} above {AppContext.BaseDirectory}");
    }

    private static (GameAction Action, RngState Next) Pick(RngState rng, ImmutableArray<GameAction> options)
    {
        var (next, value) = Pcg32.Next(rng);
        return (options[(int)(value % (uint)options.Length)], next);
    }

    private static void AssertInvariants(GameEngine engine, GameState state)
    {
        var evaluator = new Evaluator(engine.Compiled, state);
        foreach (var invariant in engine.Definition.Checks.Invariants)
        {
            Assert.True(evaluator.Holds(EvalEnv.ForPlayer(null), invariant.Holds), $"Invariant '{invariant.Id}' was violated.");
        }
    }

    private static void AssertCountersNonNegative(GameState state)
    {
        foreach (var (_, player) in state.Players)
        {
            foreach (var (_, value) in player.Counters)
            {
                Assert.True(value >= 0);
            }
        }

        foreach (var (_, value) in state.Globals)
        {
            Assert.True(value >= 0);
        }
    }

    [Fact]
    public void PigRunsAThousandRandomGamesWithInvariantsHolding()
    {
        var engine = LoadFixture("pig");

        for (var g = 0; g < GameCount; g++)
        {
            var state = engine.NewGame(new GameSetup((ulong)g, NoOptions));
            AssertInvariants(engine, state);
            var agent = Pcg32.Seed((ulong)g, 13);

            var guard = 0;
            while (state.Result is null)
            {
                Assert.True(++guard < 3_000, "A Pig game did not terminate.");
                var legal = engine.LegalActions(state);
                Assert.NotEmpty(legal);
                (var chosen, agent) = Pick(agent, legal);
                state = engine.Apply(state, chosen).State;
                AssertInvariants(engine, state);
                AssertCountersNonNegative(state);
            }

            Assert.NotEmpty(state.Result!.Winners);
            Assert.Equal(FlowStage.Ended, state.Flow.Stage);
        }
    }

    [Fact]
    public void HighCardRunsAThousandRandomGamesConservingCards()
    {
        var engine = LoadFixture("high-card");

        for (var g = 0; g < GameCount; g++)
        {
            var state = engine.NewGame(new GameSetup((ulong)g, NoOptions));
            Assert.Equal(12, state.Entities.Count);
            AssertInvariants(engine, state);
            var agent = Pcg32.Seed((ulong)g, 17);

            var guard = 0;
            while (state.Result is null)
            {
                Assert.True(++guard < 500, "A High Card game did not terminate.");
                var legal = engine.LegalActions(state);
                Assert.NotEmpty(legal);
                (var chosen, agent) = Pick(agent, legal);
                state = engine.Apply(state, chosen).State;
                Assert.Equal(12, state.Entities.Count);               // cards are never created or destroyed
                AssertInvariants(engine, state);
            }

            Assert.NotEmpty(state.Result!.Winners);
            Assert.Equal(FlowStage.Ended, state.Flow.Stage);
        }
    }

    [Theory]
    [InlineData("pig", 29)]          // exercises roll (dice RNG) through replay
    [InlineData("high-card", 31)]    // exercises shuffle, components and move through replay
    public void FixtureRecordsReplayToIdenticalBytes(string name, ulong stream)
    {
        var engine = LoadFixture(name);

        for (var g = 0; g < 100; g++)
        {
            var setup = new GameSetup((ulong)(g + 500), NoOptions);
            var state = engine.NewGame(setup);
            var agent = Pcg32.Seed((ulong)g, stream);

            var actions = ImmutableArray.CreateBuilder<GameAction>();
            while (state.Result is null)
            {
                (var chosen, agent) = Pick(agent, engine.LegalActions(state));
                actions.Add(chosen);
                state = engine.Apply(state, chosen).State;
            }

            var record = new GameRecord(engine.DefinitionHash, setup, actions.ToImmutable(), ImmutableSortedDictionary<int, string>.Empty);
            var replay = engine.Replay(record);

            Assert.Null(replay.DivergedAt);
            Assert.Equal(GameJson.CanonicalBytes(state), GameJson.CanonicalBytes(replay.State));
        }
    }

    [Fact]
    public void BothFixturesLoadAndValidateCleanly()
    {
        Assert.NotNull(LoadFixture("pig"));
        Assert.NotNull(LoadFixture("high-card"));
    }
}
