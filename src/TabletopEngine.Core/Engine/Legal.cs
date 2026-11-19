using System.Collections.Immutable;
using TabletopEngine.Definitions;

namespace TabletopEngine.Core;

/// <summary>Pure legality: <see cref="Actions"/> enumerates every legal action and
/// <see cref="Check"/> tests one, neither running an effect nor building a trial state.
/// docs/engine-design/06-core-loop.md, "CheckLegal and LegalActions".</summary>
/// <remarks>Actions may be top-level or granted by an entity ability (<c>type: "action"</c>) on an
/// entity in an active zone the seat controls; each is offered once per legal binding of its
/// <c>params</c> (one entity per param, name order, interchangeable candidates collapsed to one).
/// docs/engine-design/06-core-loop.md, "CheckLegal and LegalActions". The per-param binding and
/// entity-granted actions were a slice-4 deferral delivered post-freeze; see
/// docs/vocabulary-changes.md.</remarks>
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
        foreach (var (def, carrier) in AvailableActions(game, state, seat))
        {
            foreach (var binding in Bindings(game, state, evaluator, def, seat, carrier))
            {
                var env = new EvalEnv(seat, carrier, null, VarsFromArgs(binding));
                if (def.Require is null || evaluator.Holds(env, def.Require))
                {
                    yield return (def, new GameAction(seat, def.Id, binding));
                }
            }
        }
    }

    private static IEnumerable<(ActionDef Def, EntityId? Carrier)> AvailableActions(CompiledGame game, GameState state, PlayerId seat)
    {
        foreach (var def in game.Def.Actions)
        {
            yield return (def, null);
        }

        // Then every ActionAbility on an entity in an active zone the seat controls, in candidate order
        // (shared zones then the seat's own), each entity's abilities in ability order; carrier = that entity.
        foreach (var (entityId, _) in ActiveZoneEntities(game, state, seat))
        {
            if (!state.Entities.TryGetValue(entityId, out var instance))
            {
                continue;
            }

            foreach (var ability in game.Entities[instance.Def].Abilities)
            {
                if (ability is ActionAbility granted)
                {
                    yield return (granted.Action, entityId);
                }
            }
        }
    }

    /// <summary>Entities in active zones the seat controls, in candidate order: each shared active zone
    /// in definition order (controller null), then the seat's own active per-player zones in definition
    /// order (controller the seat); entities within a zone in zone order. The single-seat counterpart to
    /// the all-seats trigger walk in <see cref="Machine"/>. docs/engine-design/06-core-loop.md,
    /// "AvailableActions".</summary>
    private static IEnumerable<(EntityId Entity, PlayerId? Controller)> ActiveZoneEntities(CompiledGame game, GameState state, PlayerId seat)
    {
        foreach (var zoneDef in game.Def.Zones)
        {
            if (zoneDef is { Active: true, Per: ZoneOwnership.Shared })
            {
                foreach (var id in ZoneContents(state, new ZoneId(zoneDef.Id)))
                {
                    yield return (id, null);
                }
            }
        }

        foreach (var zoneDef in game.Def.Zones)
        {
            if (zoneDef is { Active: true, Per: ZoneOwnership.Player })
            {
                foreach (var id in ZoneContents(state, new ZoneId($"{zoneDef.Id}:{seat.Value}")))
                {
                    yield return (id, seat);
                }
            }
        }
    }

    private static IEnumerable<EntityId> ZoneContents(GameState state, ZoneId zone)
    {
        if (!state.Zones.TryGetValue(zone, out var list))
        {
            yield break;
        }

        foreach (var slot in list)
        {
            if (slot is { } id)
            {
                yield return id;
            }
        }
    }

    /// <summary>Every legal binding of <paramref name="def"/>'s params: one entity per param in name
    /// (ordinal) order, candidates recomputed with the earlier params in scope so a later selector may
    /// name an earlier one, the combinations in candidate order. Interchangeable candidates collapse to
    /// one. An action with no params has a single empty binding. docs/engine-design/06-core-loop.md,
    /// "Bindings".</summary>
    private static IEnumerable<ImmutableSortedDictionary<string, string>> Bindings(
        CompiledGame game, GameState state, Evaluator evaluator, ActionDef def, PlayerId seat, EntityId? carrier)
    {
        if (def.Params.IsEmpty)
        {
            yield return EmptyArgs;
            yield break;
        }

        var names = def.Params.Keys.ToImmutableArray();
        foreach (var binding in Bind(0, EmptyArgs, EvalEnv.EmptyVars))
        {
            yield return binding;
        }

        IEnumerable<ImmutableSortedDictionary<string, string>> Bind(
            int index, ImmutableSortedDictionary<string, string> args, ImmutableSortedDictionary<string, Value> vars)
        {
            if (index == names.Length)
            {
                yield return args;
                yield break;
            }

            var name = names[index];
            var env = new EvalEnv(seat, carrier, null, vars);
            var candidates = evaluator.ResolveTarget(env, def.Params[name]);
            foreach (var id in CollapseInterchangeable(state, candidates))
            {
                var nextArgs = args.SetItem(name, EntityIdFormat.Format(id));
                var nextVars = vars.SetItem(name, EntityValue(id));
                foreach (var binding in Bind(index + 1, nextArgs, nextVars))
                {
                    yield return binding;
                }
            }
        }
    }

    private static ImmutableSortedDictionary<string, Value> VarsFromArgs(ImmutableSortedDictionary<string, string> args)
    {
        var vars = EvalEnv.EmptyVars;
        foreach (var (name, text) in args)
        {
            vars = vars.SetItem(name, EntityValue(EntityIdFormat.Parse(text)));
        }

        return vars;
    }

    private static Value EntityValue(EntityId id) => new(ValueKind.Entities, 0, null, [id], null);

    /// <summary>Collapses interchangeable candidates — same def, zone, owner, host and counters, with
    /// nothing attached to either — to one representative, the lower entity id, in first-seen order.
    /// docs/engine-design/07-build-order.md, "Calls this spec introduced" #3.</summary>
    private static IReadOnlyList<EntityId> CollapseInterchangeable(GameState state, ImmutableArray<EntityId> candidates)
    {
        var reps = new List<EntityId>();
        foreach (var id in candidates)
        {
            var merged = false;
            for (var k = 0; k < reps.Count; k++)
            {
                if (Interchangeable(state, reps[k], id))
                {
                    if (id.Value < reps[k].Value)
                    {
                        reps[k] = id;
                    }

                    merged = true;
                    break;
                }
            }

            if (!merged)
            {
                reps.Add(id);
            }
        }

        return reps;
    }

    private static bool Interchangeable(GameState state, EntityId a, EntityId b)
    {
        if (a.Equals(b))
        {
            return true;
        }

        if (!state.Entities.TryGetValue(a, out var ea) || !state.Entities.TryGetValue(b, out var eb))
        {
            return false;
        }

        return string.Equals(ea.Def, eb.Def, StringComparison.Ordinal)
            && Equals(ea.Owner, eb.Owner)
            && ea.Zone.Equals(eb.Zone)
            && Equals(ea.Host, eb.Host)
            && CountersEqual(ea.Counters, eb.Counters)
            && !HasAttachment(state, a)
            && !HasAttachment(state, b);
    }

    private static bool HasAttachment(GameState state, EntityId host)
    {
        foreach (var entity in state.Entities.Values)
        {
            if (entity.Host is { } h && h.Equals(host))
            {
                return true;
            }
        }

        return false;
    }

    private static bool CountersEqual(
        ImmutableSortedDictionary<string, int> x, ImmutableSortedDictionary<string, int> y)
    {
        if (x.Count != y.Count)
        {
            return false;
        }

        foreach (var (key, value) in x)
        {
            if (!y.TryGetValue(key, out var other) || other != value)
            {
                return false;
            }
        }

        return true;
    }

    public static (ActionDef Def, EntityId? Carrier)? FindAction(CompiledGame game, GameState state, string type, PlayerId actor)
    {
        foreach (var (def, carrier) in AvailableActions(game, state, actor))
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

        // Bind each param in name order: its value must parse as an entity id and be a candidate of that
        // param's selector, recomputed with the earlier params in scope. Then test require with the full
        // binding. docs/engine-design/06-core-loop.md, "CheckLegal".
        var evaluator = new Evaluator(game, state);
        var vars = EvalEnv.EmptyVars;
        foreach (var name in def.Params.Keys)
        {
            var env = new EvalEnv(action.Actor, carrier, null, vars);
            if (!EntityIdFormat.TryParse(action.Args[name], out var id))
            {
                return Reject(RejectionCode.BadArgument, $"'{name}' is not an entity id.");
            }

            if (!evaluator.ResolveTarget(env, def.Params[name]).Contains(id))
            {
                return Reject(RejectionCode.BadArgument, $"'{EntityIdFormat.Format(id)}' is not a candidate for '{name}'.");
            }

            vars = vars.SetItem(name, EntityValue(id));
        }

        var fullEnv = new EvalEnv(action.Actor, carrier, null, vars);
        if (def.Require is not null && !evaluator.Holds(fullEnv, def.Require))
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
