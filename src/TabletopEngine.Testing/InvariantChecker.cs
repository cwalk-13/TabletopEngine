using System.Collections.Immutable;
using TabletopEngine.Core;
using TabletopEngine.Definitions;

namespace TabletopEngine.Testing;

/// <summary>Runs the fuzz invariant table against one applied action and returns a message per
/// violation (empty = clean). It never calls back into the engine with new actions; it only reads
/// the result. docs/engine-design/01-design.md, "Fuzz playthroughs".</summary>
public static class InvariantChecker
{
    public static ImmutableArray<string> Check(GameEngine engine, GameState before, GameAction action, ApplyResult result)
    {
        var problems = ImmutableArray.CreateBuilder<string>();

        switch (result.Status)
        {
            case ApplyStatus.Faulted:
                // "The settle loop halts: no Apply returns Faulted."
                problems.Add($"faulted on '{action.Type}': {result.Fault!.Code} — {result.Fault.Message}");
                return problems.ToImmutable();              // no settled state to check further
            case ApplyStatus.Rejected:
                // "Enumeration and legality agree: every enumerated action applies without rejection."
                problems.Add($"rejected a legal action '{action.Type}': {result.Rejection!.Code}");
                return problems.ToImmutable();
        }

        var game = engine.Compiled;
        var state = result.State;

        CheckCountersInBounds(game, state, problems);
        CheckEntitiesConserved(state, problems);
        CheckNoDeadEnd(engine, state, problems);
        CheckViewsDoNotLeak(engine, state, problems);
        CheckAuthorInvariants(engine, state, problems);

        return problems.ToImmutable();
    }

    private static void CheckCountersInBounds(CompiledGame game, GameState state, ImmutableArray<string>.Builder problems)
    {
        foreach (var (id, value) in state.Globals)
        {
            Bound(game, id, value, "game", problems);
        }

        foreach (var (seat, player) in state.Players)
        {
            foreach (var (id, value) in player.Counters)
            {
                Bound(game, id, value, seat.Value, problems);
            }
        }

        foreach (var (_, entity) in state.Entities)
        {
            foreach (var (id, value) in entity.Counters)
            {
                Bound(game, id, value, $"e{entity.Id.Value}", problems);
            }
        }
    }

    private static void Bound(CompiledGame game, string counterId, int value, string holder, ImmutableArray<string>.Builder problems)
    {
        if (!game.Counters.TryGetValue(counterId, out var def))
        {
            return;
        }

        if (value < def.Min || (def.Max is { } max && value > max))
        {
            var ceiling = def.Max is { } m ? m.ToString() : "∞";
            problems.Add($"counter '{counterId}' of {holder} is {value}, outside [{def.Min}, {ceiling}]");
        }
    }

    /// <summary>Each entity sits in exactly one zone, zone lists and entity locations agree, a slot
    /// holds at most one entity, and every host exists.</summary>
    private static void CheckEntitiesConserved(GameState state, ImmutableArray<string>.Builder problems)
    {
        foreach (var (id, entity) in state.Entities)
        {
            if (!state.Zones.TryGetValue(entity.Zone, out var list))
            {
                problems.Add($"entity e{id.Value} names zone '{entity.Zone.Value}', which does not exist");
            }
            else if (!list.Contains(id))
            {
                problems.Add($"entity e{id.Value} records zone '{entity.Zone.Value}' but is not in that zone's list");
            }

            if (entity.Host is { } host && !state.Entities.ContainsKey(host))
            {
                problems.Add($"entity e{id.Value} is hosted by e{host.Value}, which does not exist");
            }
        }

        var placed = new List<EntityId>();
        foreach (var (zoneId, list) in state.Zones)
        {
            for (var slot = 0; slot < list.Count; slot++)
            {
                if (list[slot] is not { } occupant)
                {
                    continue;
                }

                if (placed.Contains(occupant))
                {
                    problems.Add($"entity e{occupant.Value} is listed in more than one zone");
                }
                else
                {
                    placed.Add(occupant);
                }

                if (!state.Entities.TryGetValue(occupant, out var entity))
                {
                    problems.Add($"zone '{zoneId.Value}' lists e{occupant.Value}, which does not exist");
                }
                else if (!entity.Zone.Equals(zoneId))
                {
                    problems.Add($"zone '{zoneId.Value}' lists e{occupant.Value}, whose own zone is '{entity.Zone.Value}'");
                }
            }
        }
    }

    private static void CheckNoDeadEnd(GameEngine engine, GameState state, ImmutableArray<string>.Builder problems)
    {
        if (state.Result is not null)
        {
            return;                                         // a finished game needs no decision
        }

        if (state.Decision is null)
        {
            problems.Add("a non-final state has no decision");
        }
        else if (engine.LegalActions(state).IsEmpty)
        {
            problems.Add("dead end: a non-final state offered no legal action");
        }
    }

    private static void CheckViewsDoNotLeak(GameEngine engine, GameState state, ImmutableArray<string>.Builder problems)
    {
        foreach (var viewer in engine.Compiled.Seats)
        {
            var view = engine.View(state, viewer);
            foreach (var (id, entity) in state.Entities)
            {
                if (ViewBuilder.SeatsThatSee(engine.Compiled, state, entity.Zone).Contains(viewer))
                {
                    continue;                               // the viewer may see this entity; not a leak
                }

                if (view.Entities.ContainsKey(id))
                {
                    problems.Add($"view for {viewer.Value} leaked hidden entity e{id.Value}");
                }
            }

            foreach (var (zoneId, zoneView) in view.Zones)
            {
                // A zone whose items are shown but which the viewer may not see is itself a leak.
                if (zoneView.Items is not null && !ViewBuilder.SeatsThatSee(engine.Compiled, state, zoneId).Contains(viewer))
                {
                    problems.Add($"view for {viewer.Value} exposed items of hidden zone '{zoneId.Value}'");
                }
            }
        }
    }

    private static void CheckAuthorInvariants(GameEngine engine, GameState state, ImmutableArray<string>.Builder problems)
    {
        var invariants = engine.Definition.Checks.Invariants;
        if (invariants.IsEmpty)
        {
            return;
        }

        var evaluator = new Evaluator(engine.Compiled, state);
        foreach (var invariant in invariants)
        {
            if (!evaluator.Holds(EvalEnv.ForPlayer(null), invariant.Holds))
            {
                problems.Add($"author invariant '{invariant.Id}' does not hold");
            }
        }
    }
}
