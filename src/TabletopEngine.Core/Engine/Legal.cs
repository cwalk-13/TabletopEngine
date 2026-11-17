using System.Collections.Immutable;
using TabletopEngine.Definitions;

namespace TabletopEngine.Core;

/// <summary>Pure legality: <see cref="Actions"/> enumerates every legal action and
/// <see cref="Check"/> tests one, neither running an effect nor building a trial state.
/// docs/engine-design/06-core-loop.md, "CheckLegal and LegalActions".</summary>
/// <remarks>Slice 3 covers parameterless actions (every slice-3 fixture action has no params) and
/// the <c>chooseNumber</c> options. Entity-granted actions, per-param candidate binding and the
/// interchangeable-binding collapse arrive with entities (slice 4); the other choice ops' options
/// arrive with slice 5.</remarks>
internal static class Legal
{
    private static readonly Legality Ok = new(true, null);

    private static Legality Reject(RejectionCode code, string message) => new(false, new Rejection(code, message));

    private static ImmutableSortedDictionary<string, string> EmptyArgs =>
        ImmutableSortedDictionary.Create<string, string>(StringComparer.Ordinal);

    public static ImmutableArray<GameAction> Actions(CompiledGame game, GameState state)
    {
        if (state.Result is not null)
        {
            return ImmutableArray<GameAction>.Empty;
        }

        var decision = state.Decision ?? throw new InvalidOperationException("A live state has no decision.");
        if (decision.Kind == DecisionKind.Turn)
        {
            return TurnActions(game, state, decision.Player);
        }

        var result = ImmutableArray.CreateBuilder<GameAction>();
        foreach (var key in Options(game, state))
        {
            result.Add(new GameAction(decision.Player, "choose", EmptyArgs.SetItem("pick", key)));
        }

        if (InterruptAllowed(game, state))
        {
            foreach (var (def, action) in EnumerateTurnActions(game, state, decision.Player))
            {
                if (def.Slot == ActionSlot.Free)
                {
                    result.Add(action);
                }
            }
        }

        return result.ToImmutable();
    }

    public static ImmutableArray<GameAction> TurnActions(CompiledGame game, GameState state, PlayerId seat) =>
        EnumerateTurnActions(game, state, seat).Select(pair => pair.Action).ToImmutableArray();

    public static ImmutableArray<GameAction> MainActions(CompiledGame game, GameState state, PlayerId seat) =>
        EnumerateTurnActions(game, state, seat)
            .Where(pair => pair.Def.Slot == ActionSlot.Main)
            .Select(pair => pair.Action)
            .ToImmutableArray();

    private static IEnumerable<(ActionDef Def, GameAction Action)> EnumerateTurnActions(CompiledGame game, GameState state, PlayerId seat)
    {
        var evaluator = new Evaluator(game, state);
        foreach (var (def, carrier) in AvailableActions(game, seat))
        {
            foreach (var binding in Bindings(def))
            {
                var env = new EvalEnv(seat, carrier, null, EvalEnv.EmptyVars);
                if (def.Require is null || evaluator.Holds(env, def.Require))
                {
                    yield return (def, new GameAction(seat, def.Id, binding));
                }
            }
        }
    }

    private static IEnumerable<(ActionDef Def, EntityId? Carrier)> AvailableActions(CompiledGame game, PlayerId seat)
    {
        foreach (var def in game.Def.Actions)
        {
            yield return (def, null);
        }

        // Entity-granted ActionAbilities in active zones the seat controls: slice 4 (no slice-3 fixture grants actions).
    }

    private static IEnumerable<ImmutableSortedDictionary<string, string>> Bindings(ActionDef def)
    {
        if (def.Params.IsEmpty)
        {
            yield return EmptyArgs;
            yield break;
        }

        throw new NotSupportedException(
            $"Action '{def.Id}' has parameters; per-param candidate binding arrives with entities (slice 4).");
    }

    public static (ActionDef Def, EntityId? Carrier)? FindAction(CompiledGame game, GameState state, string type, PlayerId actor)
    {
        foreach (var (def, carrier) in AvailableActions(game, actor))
        {
            if (def.Id == type)
            {
                return (def, carrier);
            }
        }

        return null;
    }

    public static Legality Check(CompiledGame game, GameState state, GameAction action)
    {
        if (state.Result is not null)
        {
            return Reject(RejectionCode.GameOver, "The game is over.");
        }

        var decision = state.Decision ?? throw new InvalidOperationException("A live state has no decision.");
        if (!action.Actor.Equals(decision.Player))
        {
            return Reject(RejectionCode.NotYourDecision, $"It is {decision.Player.Value}'s decision, not {action.Actor.Value}'s.");
        }

        if (action.Type == "choose")
        {
            if (decision.Kind != DecisionKind.Choice)
            {
                return Reject(RejectionCode.WrongDecisionKind, "There is no choice pending.");
            }

            if (action.Args.Count == 1 && action.Args.TryGetValue("pick", out var pick) && Options(game, state).Contains(pick))
            {
                return Ok;
            }

            return Reject(RejectionCode.NotAnOption, "That is not an available option.");
        }

        if (FindAction(game, state, action.Type, action.Actor) is not { } found)
        {
            return Reject(RejectionCode.UnknownAction, $"'{action.Type}' is not an available action.");
        }

        var (def, carrier) = found;
        if (decision.Kind == DecisionKind.Choice && !(def.Slot == ActionSlot.Free && InterruptAllowed(game, state)))
        {
            return Reject(RejectionCode.WrongDecisionKind, "Only a free action may interrupt a pending choice.");
        }

        if (!SameKeys(action.Args, def.Params))
        {
            return Reject(RejectionCode.BadArgument, $"'{action.Type}' expects arguments {FormatKeys(def.Params.Keys)}.");
        }

        // Per-param candidate binding: slice 4. Slice-3 actions are parameterless, so there is nothing to bind.
        var env = new EvalEnv(action.Actor, carrier, null, EvalEnv.EmptyVars);
        if (def.Require is not null && !new Evaluator(game, state).Holds(env, def.Require))
        {
            return Reject(RejectionCode.RequirementNotMet, $"'{action.Type}' is not currently allowed.");
        }

        return Ok;
    }

    /// <summary>The option keys the paused top frame's choice op would offer, recomputed from the
    /// current state. docs/engine-design/06-core-loop.md, "Options".</summary>
    public static ImmutableArray<string> Options(CompiledGame game, GameState state)
    {
        var frame = state.Stack[^1];
        switch (game.Nodes[frame.Node].Effect)
        {
            case ChooseEntity:
            case ChooseCounter:
            case ChooseNumber:
            case ChooseBranch:
                return Choices.Offered(Choices.Plan(game, state, frame));
            case May:
            case Repeat { Max: not null }:                         // a non-folding may or repeat-with-max asks yes/no
                return [Choices.Yes, Choices.No];
            case ForEach { Order: IterOrder.Chooser }:
                var (remaining, canStop) = Choices.ForEachOffer(game, state, frame);
                return canStop ? remaining.Add(Choices.Done) : remaining;
            case Pay pay:
                return PayOptions(game, state, pay, frame);
            default:
                throw new NotSupportedException($"No options for '{game.Nodes[frame.Node].Effect.GetType().Name}'.");
        }
    }

    /// <summary>The keys offered at the current <c>pay</c> planning stage (frame.Pc 0/1/2), recomputed
    /// from state. The handler in <see cref="Machine"/> composes the same lists.
    /// docs/engine-design/03-op-reference.md, "Planning".</summary>
    private static ImmutableArray<string> PayOptions(CompiledGame game, GameState state, Pay pay, Frame frame)
    {
        var solver = new CostSolver(game, state);
        if (solver.BuildFromPay(pay, frame) is not { } ctx)
        {
            return ImmutableArray<string>.Empty;
        }

        var m = solver.ModifiersFrom(ctx, frame.Picks);
        switch (frame.Pc)
        {
            case 0:
                var offered = solver.ModifierOptions(ctx, m).ToBuilder();
                if (solver.Feasible(ctx, m))
                {
                    offered.Add(Choices.Done);
                }

                if (frame.Skippable && m.IsEmpty)
                {
                    offered.Add(Choices.Skip);
                }

                return offered.ToImmutable();
            case 1:
                return solver.VectorOptions(ctx, m);
            case 2:
                return solver.GiveUpOptions(ctx, m, solver.GiveUpsFrom(frame.Picks));
            default:
                return ImmutableArray<string>.Empty;   // Pc >= 3 (running onUse) never asks
        }
    }

    public static bool InterruptAllowed(CompiledGame game, GameState state)
    {
        if (state.Decision is not { Kind: DecisionKind.Choice } decision)
        {
            return false;
        }

        if (state.Flow.Stage != FlowStage.Turns || state.Flow.Active is not { } active || !decision.Player.Equals(active))
        {
            return false;
        }

        // No payment is being planned (a pay frame before its commit stage).
        foreach (var frame in state.Stack)
        {
            if (game.Nodes[frame.Node].Effect is Pay && frame.Pc < 3)
            {
                return false;
            }
        }

        return true;
    }

    private static bool SameKeys(
        ImmutableSortedDictionary<string, string> args,
        ImmutableSortedDictionary<string, Target> parameters)
    {
        if (args.Count != parameters.Count)
        {
            return false;
        }

        foreach (var key in parameters.Keys)
        {
            if (!args.ContainsKey(key))
            {
                return false;
            }
        }

        return true;
    }

    private static string FormatKeys(IEnumerable<string> keys) => "[" + string.Join(", ", keys) + "]";
}
