using System.Collections.Immutable;
using TabletopEngine.Definitions;

namespace TabletopEngine.Core;

/// <summary>The view layer: who sees what. Projects a <see cref="GameState"/> to a single seat's
/// <see cref="PlayerView"/>, redacts an event stream (<c>ViewEvents</c>), computes an event's
/// audience (<c>SeenBy</c>, called by the machine at emission), and builds the omniscient
/// <see cref="StateInspection"/> and a readable action label. All pure functions of the state they
/// are handed. docs/engine-design/06-core-loop.md, "Who sees an event" and "The view".</summary>
internal static class ViewBuilder
{
    /// <summary>The seats that may see a zone's contents, from its definition's visibility. A
    /// per-player zone's id is "&lt;base&gt;:&lt;seat&gt;"; the owner is that suffix. A shared zone
    /// has no owner, so Owner visibility there reveals to nobody. docs/engine-design/06-core-loop.md,
    /// "SeatsThatSee".</summary>
    public static ImmutableArray<PlayerId> SeatsThatSee(CompiledGame game, GameState state, ZoneId zone)
    {
        var value = zone.Value;
        var colon = value.IndexOf(':');
        var baseId = colon < 0 ? value : value[..colon];
        if (!game.ZonesById.TryGetValue(baseId, out var def))
        {
            return ImmutableArray<PlayerId>.Empty;                 // unknown zone: reveal to nobody
        }

        return def.Visibility switch
        {
            Visibility.Public => game.Seats,
            Visibility.Owner => colon < 0 ? ImmutableArray<PlayerId>.Empty : [new PlayerId(value[(colon + 1)..])],
            _ => ImmutableArray<PlayerId>.Empty,                    // Hidden
        };
    }

    /// <summary>The seats that see an event, computed against the state as it is right after the
    /// change, and stored in the <see cref="GameEvent"/>. A move or attach is seen by anyone who sees
    /// either end; a reveal by its target seat, or all when it names none; any other event by the
    /// seats that see every entity it names, in the zone that entity is in now; an event naming no
    /// entity by everyone. docs/engine-design/06-core-loop.md, "SeenBy".</summary>
    public static ImmutableArray<PlayerId> SeenBy(CompiledGame game, GameState state, string name, ImmutableSortedDictionary<string, Value> fields)
    {
        switch (name)
        {
            case "entityMoved":
            case "entityAttached":
                return game.Seats
                    .Where(seat => SeesZoneField(game, state, fields, "from", seat) || SeesZoneField(game, state, fields, "to", seat))
                    .ToImmutableArray();

            case "revealed":
                if (fields.TryGetValue("player", out var player) && player is { Kind: ValueKind.Player, Text: { } seatId })
                {
                    return [new PlayerId(seatId)];
                }

                return game.Seats;

            default:
                var named = fields.Values
                    .Where(v => v.Kind == ValueKind.Entities)
                    .SelectMany(v => v.Entities)
                    .ToImmutableArray();
                if (named.IsEmpty)
                {
                    return game.Seats;                             // no entity field: everyone sees it
                }

                return game.Seats
                    .Where(seat => named.All(id => Sees(game, state, id, seat)))
                    .ToImmutableArray();
        }
    }

    private static bool SeesZoneField(CompiledGame game, GameState state, ImmutableSortedDictionary<string, Value> fields, string key, PlayerId seat) =>
        fields.TryGetValue(key, out var value) && value is { Kind: ValueKind.Zone, Text: { } zone } &&
        SeatsThatSee(game, state, new ZoneId(zone)).Contains(seat);

    private static bool Sees(CompiledGame game, GameState state, EntityId entity, PlayerId seat) =>
        state.Entities.TryGetValue(entity, out var instance) && SeatsThatSee(game, state, instance.Zone).Contains(seat);

    /// <summary>Projects the state to one seat: zone contents it may see (else just a count), the
    /// entities in those zones, the counters it may see, and the log with the other players' hidden
    /// args masked. The stack, the trigger queue and the RNG are never included.
    /// docs/engine-design/06-core-loop.md, "The view".</summary>
    public static PlayerView Project(CompiledGame game, GameState state, PlayerId viewer)
    {
        var zones = ImmutableSortedDictionary.CreateBuilder<ZoneId, ZoneView>();
        foreach (var (zoneId, list) in state.Zones)
        {
            var count = 0;
            foreach (var slot in list)
            {
                if (slot is not null)
                {
                    count++;
                }
            }

            var visible = SeatsThatSee(game, state, zoneId).Contains(viewer);
            zones[zoneId] = new ZoneView(count, visible ? list : null);
        }

        var entities = ImmutableSortedDictionary.CreateBuilder<EntityId, Entity>();
        foreach (var (id, entity) in state.Entities)
        {
            if (SeatsThatSee(game, state, entity.Zone).Contains(viewer))
            {
                entities[id] = entity;
            }
        }

        var players = ImmutableSortedDictionary.CreateBuilder<PlayerId, PlayerState>();
        foreach (var (seat, player) in state.Players)
        {
            var counters = ImmutableSortedDictionary.CreateBuilder<string, int>(StringComparer.Ordinal);
            foreach (var (counterId, value) in player.Counters)
            {
                if (CounterVisible(game, counterId, seat, viewer))
                {
                    counters[counterId] = value;
                }
            }

            players[seat] = new PlayerState(counters.ToImmutable());
        }

        var globals = ImmutableSortedDictionary.CreateBuilder<string, int>(StringComparer.Ordinal);
        foreach (var (counterId, value) in state.Globals)
        {
            if (game.Counters.TryGetValue(counterId, out var def) && def.Visibility == Visibility.Public)
            {
                globals[counterId] = value;
            }
        }

        var log = ImmutableList.CreateBuilder<GameAction>();
        foreach (var logged in state.Log)
        {
            log.Add(RedactLogged(logged, viewer));
        }

        return new PlayerView(viewer, state.Flow, globals.ToImmutable(), state.Decision, players.ToImmutable(), zones.ToImmutable(), entities.ToImmutable(), state.Result, log.ToImmutable());
    }

    /// <summary>A player counter is visible to a viewer when it is Public, or Owner and the viewer owns
    /// it. A game (global) counter is visible only when Public.</summary>
    private static bool CounterVisible(CompiledGame game, string counterId, PlayerId owner, PlayerId viewer)
    {
        if (!game.Counters.TryGetValue(counterId, out var def))
        {
            return false;
        }

        return def.Visibility switch
        {
            Visibility.Public => true,
            Visibility.Owner => owner.Equals(viewer),
            _ => false,
        };
    }

    private static GameAction RedactLogged(LoggedAction logged, PlayerId viewer)
    {
        if (logged.Action.Actor.Equals(viewer) || logged.HiddenArgs.IsEmpty)
        {
            return logged.Action;
        }

        var args = logged.Action.Args;
        foreach (var key in logged.HiddenArgs)
        {
            if (args.ContainsKey(key))
            {
                args = args.SetItem(key, "hidden");
            }
        }

        return logged.Action with { Args = args };
    }

    /// <summary>Redacts an event stream for one viewer: an event the viewer is in the audience of is
    /// kept verbatim; otherwise every entity field is blanked to an empty list, so the event's shape
    /// survives but the hidden ids do not. docs/engine-design/06-core-loop.md, "ViewEvents".</summary>
    public static ImmutableArray<GameEvent> Redact(ImmutableArray<GameEvent> events, PlayerId viewer)
    {
        var result = ImmutableArray.CreateBuilder<GameEvent>(events.Length);
        foreach (var e in events)
        {
            if (e.SeenBy.Contains(viewer))
            {
                result.Add(e);
                continue;
            }

            var fields = ImmutableSortedDictionary.CreateBuilder<string, Value>(StringComparer.Ordinal);
            foreach (var (key, value) in e.Fields)
            {
                fields[key] = value.Kind == ValueKind.Entities ? value with { Entities = ImmutableArray<EntityId>.Empty } : value;
            }

            result.Add(e with { Fields = fields.ToImmutable() });
        }

        return result.ToImmutable();
    }

    /// <summary>The omniscient view for designers and the CLI: the whole state plus the facts the
    /// state does not store directly — the triggers and cost modifiers live right now, and the stack
    /// as readable frames. Never handed to an agent. docs/engine-design/01-design.md, "Inspect
    /// state".</summary>
    public static StateInspection Inspect(CompiledGame game, GameState state)
    {
        var triggers = ImmutableArray.CreateBuilder<LiveTrigger>();
        var modifiers = ImmutableArray.CreateBuilder<LiveModifier>();

        for (var i = 0; i < game.Def.Rules.Length; i++)
        {
            triggers.Add(new LiveTrigger(null, null, game.Def.Rules[i].On, $"rules/{i}"));
        }

        foreach (var (entity, controller) in LiveEntities(game, state))
        {
            if (!state.Entities.TryGetValue(entity, out var instance) || !game.Entities.TryGetValue(instance.Def, out var def))
            {
                continue;
            }

            for (var j = 0; j < def.Abilities.Length; j++)
            {
                var path = $"entities/{instance.Def}/abilities/{j}";
                switch (def.Abilities[j])
                {
                    case TriggerAbility trigger:
                        triggers.Add(new LiveTrigger(entity, controller, trigger.On, path));
                        break;
                    case CostModifierAbility modifier:
                        modifiers.Add(new LiveModifier(entity, controller, modifier.Id, path));
                        break;
                }
            }
        }

        var stack = ImmutableArray.CreateBuilder<FrameInfo>(state.Stack.Count);
        foreach (var frame in state.Stack)
        {
            var node = game.Nodes[frame.Node];
            stack.Add(new FrameInfo(frame.Node, node.Path, OpName(node.Effect), frame.Pc));
        }

        return new StateInspection(state, triggers.ToImmutable(), modifiers.ToImmutable(), stack.ToImmutable());
    }

    /// <summary>A short human label for an action, for UIs and the CLI log. docs/engine-design/02-types.md,
    /// "Engine surface".</summary>
    public static string Describe(CompiledGame game, GameState state, GameAction action)
    {
        var actor = action.Actor.Value;
        if (action.Type == "choose")
        {
            return action.Args.TryGetValue("pick", out var pick) ? $"{actor} chooses {pick}" : $"{actor} chooses";
        }

        if (action.Args.IsEmpty)
        {
            return $"{actor}: {action.Type}";
        }

        var args = string.Join(", ", action.Args.Select(pair => $"{pair.Key}={pair.Value}"));
        return $"{actor}: {action.Type}({args})";
    }

    /// <summary>Entities in active zones, where triggers and cost modifiers live: each shared active
    /// zone (definition order, controller null), then each seat (seat order) with its own active
    /// zones. Entities within a zone are in zone order.</summary>
    private static IEnumerable<(EntityId Entity, PlayerId? Controller)> LiveEntities(CompiledGame game, GameState state)
    {
        foreach (var zone in game.Def.Zones)
        {
            if (zone is { Active: true, Per: ZoneOwnership.Shared })
            {
                foreach (var id in ZoneEntities(state, new ZoneId(zone.Id)))
                {
                    yield return (id, null);
                }
            }
        }

        foreach (var seat in game.Seats)
        {
            foreach (var zone in game.Def.Zones)
            {
                if (zone is { Active: true, Per: ZoneOwnership.Player })
                {
                    foreach (var id in ZoneEntities(state, new ZoneId($"{zone.Id}:{seat.Value}")))
                    {
                        yield return (id, seat);
                    }
                }
            }
        }
    }

    private static IEnumerable<EntityId> ZoneEntities(GameState state, ZoneId zone)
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

    private static string OpName(Effect effect) =>
        OpCatalog.All.FirstOrDefault(info => info.RecordType == effect.GetType())?.Name ?? effect.GetType().Name;
}
