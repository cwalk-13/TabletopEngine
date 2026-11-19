using System.Collections.Immutable;
using TabletopEngine.Definitions;

namespace TabletopEngine.Core.Tests;

/// <summary>docs/engine-design/07-build-order.md slice 5: "a save-at-every-decision test: in 200
/// random games, serialize and reload at each decision, and the final bytes still match. The
/// no-dead-end invariant holds." Each game is played twice with the same agent — once straight, once
/// round-tripping the state through JSON at every decision — and the final canonical bytes must agree,
/// which only holds if a paused choice (its frames, picks and vars) survives serialization exactly.</summary>
public class SaveLoadFuzzTests
{
    private static readonly ImmutableSortedDictionary<string, string> NoOptions =
        ImmutableSortedDictionary.Create<string, string>(StringComparer.Ordinal);

    private static GameEngine LoadFixture(string name)
    {
        var def = DefinitionJson.ReadDefinitionFolder(FixtureFolder(name), out var report);
        Assert.Empty(report.Diagnostics);
        var load = GameEngine.Load(def);
        Assert.True(load.Report.IsValid, "Fixture did not validate: " + name);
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

    private static GameState Reload(GameState state) => GameJson.ReadState(GameJson.WriteState(state));

    private static (GameAction Action, RngState Next) Pick(RngState rng, ImmutableArray<GameAction> options)
    {
        var (next, value) = Pcg32.Next(rng);
        return (options[(int)(value % (uint)options.Length)], next);
    }

    private static GameState Play(GameEngine engine, GameSetup setup, ulong agentSeed, bool reload)
    {
        var state = engine.NewGame(setup);
        if (reload)
        {
            state = Reload(state);
        }

        var agent = Pcg32.Seed(agentSeed, 41);
        var guard = 0;
        while (state.Result is null)
        {
            Assert.True(++guard < 1_000, "A game did not terminate.");
            var legal = engine.LegalActions(state);
            Assert.NotEmpty(legal);                            // no dead end: a live state always offers a move
            (var chosen, agent) = Pick(agent, legal);
            state = engine.Apply(state, chosen).State;
            if (reload)
            {
                state = Reload(state);
            }
        }

        return state;
    }

    [Theory]
    [InlineData("collect", 120)]       // chooseEntity + a folded may + chooseBranch each turn
    [InlineData("pig", 40)]            // chooseNumber
    [InlineData("high-card", 40)]      // chooseNumber over a hidden hand
    [InlineData("grant", 60)]          // parameterized and entity-granted actions
    public void SaveAndReloadAtEveryDecisionMatchesTheStraightRun(string game, int count)
    {
        var engine = LoadFixture(game);

        for (var g = 0; g < count; g++)
        {
            var setup = new GameSetup((ulong)g, NoOptions);
            var straight = Play(engine, setup, (ulong)g, reload: false);
            var reloaded = Play(engine, setup, (ulong)g, reload: true);

            Assert.Equal(GameJson.CanonicalBytes(straight), GameJson.CanonicalBytes(reloaded));
            Assert.NotEmpty(straight.Result!.Winners);
        }
    }
}
