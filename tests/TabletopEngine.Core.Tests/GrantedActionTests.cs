using System.Collections.Immutable;
using TabletopEngine.Definitions;

namespace TabletopEngine.Core.Tests;

/// <summary>docs/engine-design/06-core-loop.md, "CheckLegal and LegalActions": per-param candidate
/// binding and entity-granted actions — a slice-4 deferral delivered post-freeze (see
/// docs/vocabulary-changes.md). The 'grant' fixture exercises both: parameterized actions whose
/// candidates come from a selector, the interchangeable collapse, a later param that names an earlier
/// one, <c>require</c> over a bound param, and a card (bridge) whose ability grants an action.</summary>
public class GrantedActionTests
{
    private static readonly ImmutableSortedDictionary<string, string> NoArgs =
        ImmutableSortedDictionary.Create<string, string>(StringComparer.Ordinal);

    private static readonly PlayerId SeatA = new("a");

    private static GameEngine Engine()
    {
        var def = DefinitionJson.ReadDefinitionFolder(FixtureFolder("grant"), out var report);
        Assert.Empty(report.Diagnostics);
        var load = GameEngine.Load(def);
        Assert.True(load.Report.IsValid, "grant did not validate.");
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

    private static GameState Opening(GameEngine engine) => engine.NewGame(new GameSetup(1, NoArgs));

    private static EntityId OnlyOf(GameState state, string def) => state.Entities.Values.Single(e => e.Def == def).Id;

    private static string Id(EntityId id) => EntityIdFormat.Format(id);

    private static GameAction OneArg(string type, string key, string value) => new(SeatA, type, NoArgs.SetItem(key, value));

    [Fact]
    public void PlaceEnumeratesOneLegalActionPerBoardSpace()
    {
        var engine = Engine();
        var state = Opening(engine);

        var spaces = engine.LegalActions(state)
            .Where(a => a.Type == "place")
            .Select(a => a.Args["space"])
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToList();

        var expected = new List<string> { Id(OnlyOf(state, "spotA")), Id(OnlyOf(state, "spotB")) };
        expected.Sort(StringComparer.Ordinal);

        Assert.Equal(expected, spaces);
    }

    [Fact]
    public void InterchangeableCardsCollapseToOneOptionAtTheLowerId()
    {
        var engine = Engine();
        var state = Opening(engine);

        var plays = engine.LegalActions(state).Where(a => a.Type == "play").ToList();
        var lowerLeaf = state.Entities.Values.Where(e => e.Def == "leaf").Min(e => e.Id);

        Assert.Single(plays);                                   // two identical leaves -> one choice
        Assert.Equal(Id(lowerLeaf), plays[0].Args["card"]);     // represented by the lower entity id
    }

    [Fact]
    public void RequireFiltersBindingsByTheBoundParam()
    {
        var engine = Engine();
        var state = Opening(engine);

        var highs = engine.LegalActions(state).Where(a => a.Type == "placeHigh").ToList();

        Assert.Single(highs);                                   // require value>=2 leaves only the value-2 space
        Assert.Equal(Id(OnlyOf(state, "spotB")), highs[0].Args["space"]);
    }

    [Fact]
    public void LaterParamSeesTheEarlierParam()
    {
        var engine = Engine();
        var state = Opening(engine);

        var pairs = engine.LegalActions(state).Where(a => a.Type == "pair").ToList();

        Assert.Equal(2, pairs.Count);                           // (A,B) and (B,A); equal-value pairs are excluded
        Assert.All(pairs, p => Assert.NotEqual(p.Args["first"], p.Args["second"]));
    }

    [Fact]
    public void BridgeGrantsAnActionToEverySeatOfAnActiveZone()
    {
        var engine = Engine();
        var state = Opening(engine);

        var cross = engine.LegalActions(state).Single(a => a.Type == "cross");
        Assert.Empty(cross.Args);                               // a parameterless, entity-granted action

        state = engine.Apply(state, cross).State;               // a takes it; the turn ends, b is to move
        Assert.Equal(new PlayerId("b"), state.Decision!.Player);
        Assert.Contains(engine.LegalActions(state), a => a.Type == "cross");   // offered to b as well
    }

    [Fact]
    public void CheckRejectsANonCandidateArgument()
    {
        var engine = Engine();
        var state = Opening(engine);

        var leaf = state.Entities.Values.First(e => e.Def == "leaf").Id;   // a real entity, but not on the board
        var check = engine.CheckLegal(state, OneArg("place", "space", Id(leaf)));

        Assert.False(check.IsLegal);
        Assert.Equal(RejectionCode.BadArgument, check.Rejection!.Code);
    }

    [Fact]
    public void CheckRejectsAnActionWhoseRequireFailsForItsBinding()
    {
        var engine = Engine();
        var state = Opening(engine);

        var check = engine.CheckLegal(state, OneArg("placeHigh", "space", Id(OnlyOf(state, "spotA"))));   // value 1

        Assert.False(check.IsLegal);
        Assert.Equal(RejectionCode.RequirementNotMet, check.Rejection!.Code);
    }

    [Fact]
    public void AParamNamingANonPublicEntityIsLoggedAsHidden()
    {
        var engine = Engine();
        var state = Opening(engine);

        var play = engine.LegalActions(state).First(a => a.Type == "play");   // card comes from the hidden stock
        state = engine.Apply(state, play).State;

        var logged = state.Log[^1];
        Assert.Equal("play", logged.Action.Type);
        Assert.Contains("card", logged.HiddenArgs);             // redacted for a non-audience seat
    }

    [Fact]
    public void RunsRandomGamesConservingComponentsWithNoDeadEnd()
    {
        var engine = Engine();

        for (var g = 0; g < 1_000; g++)
        {
            var state = engine.NewGame(new GameSetup((ulong)g, NoArgs));
            AssertConserved(engine, state);
            var agent = Pcg32.Seed((ulong)g, 23);

            var guard = 0;
            while (state.Result is null)
            {
                Assert.True(++guard < 200, "A grant game did not terminate.");
                var legal = engine.LegalActions(state);
                Assert.NotEmpty(legal);                         // no dead end
                (var chosen, agent) = Pick(agent, legal);
                state = engine.Apply(state, chosen).State;
                AssertConserved(engine, state);
            }

            Assert.NotEmpty(state.Result!.Winners);
            Assert.Equal(FlowStage.Ended, state.Flow.Stage);
        }
    }

    [Fact]
    public void RecordsReplayToIdenticalBytes()
    {
        var engine = Engine();

        for (var g = 0; g < 200; g++)
        {
            var setup = new GameSetup((ulong)(g + 700), NoArgs);
            var state = engine.NewGame(setup);
            var agent = Pcg32.Seed((ulong)g, 23);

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

    private static void AssertConserved(GameEngine engine, GameState state)
    {
        var evaluator = new Evaluator(engine.Compiled, state);
        foreach (var invariant in engine.Definition.Checks.Invariants)
        {
            Assert.True(evaluator.Holds(EvalEnv.ForPlayer(null), invariant.Holds), $"Invariant '{invariant.Id}' violated.");
        }
    }

    private static (GameAction Action, RngState Next) Pick(RngState rng, ImmutableArray<GameAction> options)
    {
        var (next, value) = Pcg32.Next(rng);
        return (options[(int)(value % (uint)options.Length)], next);
    }
}
