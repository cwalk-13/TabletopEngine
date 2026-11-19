using System.Collections.Immutable;
using TabletopEngine.Definitions;

namespace TabletopEngine.Core.Tests;

/// <summary>docs/engine-design/07-build-order.md slice 3: "1,000 random games of Nim finish. Every
/// enumerated action applies; sampled illegal actions are rejected and return the same state
/// object. Every record replays to identical bytes." Nim exercises seq, chooseNumber, lose, if and
/// gain, plus flow, scoring, legality and the log.</summary>
public class NimEngineTests
{
    private const int GameCount = 1_000;

    private static readonly ImmutableSortedDictionary<string, string> NoOptions =
        ImmutableSortedDictionary.Create<string, string>(StringComparer.Ordinal);

    private static GameEngine LoadNim()
    {
        var def = DefinitionJson.ReadDefinitionFolder(NimFolder(), out var parseReport);
        Assert.Empty(parseReport.Diagnostics);

        var load = GameEngine.Load(def);
        Assert.True(load.Report.IsValid);
        Assert.NotNull(load.Engine);
        return load.Engine!;
    }

    private static string NimFolder()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "games", "nim");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new DirectoryNotFoundException("Could not find games/nim above " + AppContext.BaseDirectory);
    }

    private static (GameAction Action, RngState Next) Pick(RngState rng, ImmutableArray<GameAction> options)
    {
        var (next, value) = Pcg32.Next(rng);
        return (options[(int)(value % (uint)options.Length)], next);
    }

    [Fact]
    public void ThousandRandomGamesFinishAndEveryEnumeratedActionApplies()
    {
        var engine = LoadNim();
        var finished = 0;

        for (var g = 0; g < GameCount; g++)
        {
            var setup = new GameSetup((ulong)g, NoOptions);
            var state = engine.NewGame(setup);
            var agent = Pcg32.Seed((ulong)g, 7);

            var guard = 0;
            while (state.Result is null)
            {
                Assert.True(++guard < 500, "A Nim game did not terminate.");

                var legal = engine.LegalActions(state);
                Assert.NotEmpty(legal);                               // no dead end: a live state always offers a move

                foreach (var action in legal)
                {
                    Assert.True(engine.CheckLegal(state, action).IsLegal, "A LegalActions entry failed CheckLegal.");
                    Assert.Equal(ApplyStatus.Applied, engine.Apply(state, action).Status);
                }

                (var chosen, agent) = Pick(agent, legal);
                var applied = engine.Apply(state, chosen);
                Assert.Equal(ApplyStatus.Applied, applied.Status);
                state = applied.State;
            }

            Assert.NotNull(state.Result);
            Assert.NotEmpty(state.Result!.Winners);
            Assert.Equal(FlowStage.Ended, state.Flow.Stage);
            finished++;
        }

        Assert.Equal(GameCount, finished);
    }

    [Fact]
    public void EveryRecordReplaysToIdenticalBytes()
    {
        var engine = LoadNim();

        for (var g = 0; g < GameCount; g++)
        {
            var setup = new GameSetup((ulong)(10_000 + g), NoOptions);
            var state = engine.NewGame(setup);
            var agent = Pcg32.Seed((ulong)g, 11);

            var actions = ImmutableArray.CreateBuilder<GameAction>();
            var checkpoints = ImmutableSortedDictionary.CreateBuilder<int, string>();

            while (state.Result is null)
            {
                var legal = engine.LegalActions(state);
                (var chosen, agent) = Pick(agent, legal);
                actions.Add(chosen);
                state = engine.Apply(state, chosen).State;
                checkpoints[state.Seq] = GameJson.Hash(state);           // a checkpoint after every action
            }

            var record = new GameRecord(engine.DefinitionHash, setup, actions.ToImmutable(), checkpoints.ToImmutable());

            // Round-trip the record through JSON as well, so the record serialization is proven too.
            var reloaded = GameJson.ReadRecord(GameJson.WriteRecord(record));
            var replay = engine.Replay(reloaded);

            Assert.Null(replay.DivergedAt);                              // every checkpoint matched, every action applied
            Assert.Equal(GameJson.CanonicalBytes(state), GameJson.CanonicalBytes(replay.State));
        }
    }

    [Fact]
    public void IllegalActionsAtATurnDecisionAreRejectedAndReturnTheSameStateObject()
    {
        var engine = LoadNim();
        var state = engine.NewGame(new GameSetup(1, NoOptions));

        Assert.Equal(DecisionKind.Turn, state.Decision!.Kind);
        Assert.Equal("a", state.Decision!.Player.Value);

        AssertRejected(engine, state, Action("b", "take"), RejectionCode.NotYourDecision);
        AssertRejected(engine, state, Action("a", "fly"), RejectionCode.UnknownAction);
        AssertRejected(engine, state, Action("a", "choose", ("pick", "1")), RejectionCode.WrongDecisionKind);
        AssertRejected(engine, state, Action("a", "take", ("stray", "e1")), RejectionCode.BadArgument);
    }

    [Fact]
    public void IllegalActionsAtAChoiceDecisionAreRejectedAndReturnTheSameStateObject()
    {
        var engine = LoadNim();
        var turn = engine.NewGame(new GameSetup(2, NoOptions));
        var state = engine.Apply(turn, Action("a", "take")).State;        // pile 15: take pauses at chooseNumber

        Assert.Equal(DecisionKind.Choice, state.Decision!.Kind);
        var options = engine.LegalActions(state);
        Assert.Equal(new[] { "1", "2", "3" }, options.Select(o => o.Args["pick"]).ToArray());

        AssertRejected(engine, state, Action("a", "choose", ("pick", "99")), RejectionCode.NotAnOption);
        AssertRejected(engine, state, Action("a", "take"), RejectionCode.WrongDecisionKind);
        AssertRejected(engine, state, Action("b", "choose", ("pick", "1")), RejectionCode.NotYourDecision);
    }

    [Fact]
    public void GameOverRejectsFurtherActions()
    {
        var engine = LoadNim();
        var state = engine.NewGame(new GameSetup(3, NoOptions));
        var agent = Pcg32.Seed(3, 5);

        while (state.Result is null)
        {
            var legal = engine.LegalActions(state);
            (var chosen, agent) = Pick(agent, legal);
            state = engine.Apply(state, chosen).State;
        }

        Assert.Empty(engine.LegalActions(state));
        AssertRejected(engine, state, Action("a", "take"), RejectionCode.GameOver);
    }

    [Fact]
    public void NodeNumberingFollowsThePreorderWalk()
    {
        var engine = LoadNim();
        var nodes = engine.Compiled.Nodes;

        Assert.Equal(5, nodes.Length);
        Assert.IsType<Seq>(nodes[0].Effect);
        Assert.IsType<ChooseNumber>(nodes[1].Effect);
        Assert.IsType<Lose>(nodes[2].Effect);
        Assert.IsType<If>(nodes[3].Effect);
        Assert.IsType<Gain>(nodes[4].Effect);

        Assert.Equal("actions/0/effect", nodes[0].Path);
        Assert.Equal("actions/0/effect/steps/0", nodes[1].Path);
        Assert.Equal("actions/0/effect/steps/1", nodes[2].Path);
        Assert.Equal("actions/0/effect/steps/2", nodes[3].Path);
        Assert.Equal("actions/0/effect/steps/2/then", nodes[4].Path);

        // The seq's children are its three steps, in order; the if's one child is its then-branch.
        Assert.Equal(new[] { 1, 2, 3 }, nodes[0].Children.ToArray());
        Assert.Equal(new[] { 4 }, nodes[3].Children.ToArray());
    }

    [Fact]
    public void ForcedFinalMoveIsNotLoggedButReplaysExactly()
    {
        // From pile 15, take 2/2/2/2/2/2/2 leaves pile 1; the last take forces chooseNumber (min == max == 1),
        // which auto-picks without a separate choose action. The record must still replay to the same bytes.
        var engine = LoadNim();
        var state = engine.NewGame(new GameSetup(0, NoOptions));
        var actions = ImmutableArray.CreateBuilder<GameAction>();

        while (state.Result is null)
        {
            var decision = state.Decision!;
            GameAction move;
            if (decision.Kind == DecisionKind.Turn)
            {
                move = Action(decision.Player.Value, "take");
            }
            else
            {
                // Prefer taking 2; the forced final move offers only "1", so fall back to what is legal.
                var prefer = Action(decision.Player.Value, "choose", ("pick", "2"));
                move = engine.CheckLegal(state, prefer).IsLegal ? prefer : engine.LegalActions(state)[0];
            }

            actions.Add(move);
            state = engine.Apply(state, move).State;
        }

        // Both sides take 2 each turn from 15; "b" empties the last 1 (a forced pick) and so wins.
        Assert.Equal("b", state.Result!.Winners.Single().Value);
        Assert.Equal(1, state.Result!.Scores[new PlayerId("b")].Total);
        Assert.Equal(0, state.Result!.Scores[new PlayerId("a")].Total);

        var record = new GameRecord(engine.DefinitionHash, new GameSetup(0, NoOptions), actions.ToImmutable(),
            ImmutableSortedDictionary<int, string>.Empty);
        var replay = engine.Replay(record);

        Assert.Null(replay.DivergedAt);
        Assert.Equal(GameJson.CanonicalBytes(state), GameJson.CanonicalBytes(replay.State));
    }

    private static void AssertRejected(GameEngine engine, GameState state, GameAction action, RejectionCode expected)
    {
        var legality = engine.CheckLegal(state, action);
        Assert.False(legality.IsLegal);
        Assert.Equal(expected, legality.Rejection!.Code);

        var result = engine.Apply(state, action);
        Assert.Equal(ApplyStatus.Rejected, result.Status);
        Assert.Equal(expected, result.Rejection!.Code);
        Assert.Same(state, result.State);                               // the input state object itself, by reference
        Assert.Empty(result.Events);
    }

    private static GameAction Action(string actor, string type, params (string Key, string Value)[] args)
    {
        var builder = ImmutableSortedDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in args)
        {
            builder[key] = value;
        }

        return new GameAction(new PlayerId(actor), type, builder.ToImmutable());
    }
}
