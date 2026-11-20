using System.Collections.Immutable;
using TabletopEngine.Definitions;

namespace TabletopEngine.Core;

/// <summary>The variables an expression, condition or reference sees while it is evaluated:
/// the player it runs for, the carrying entity, the per-candidate <c>$it</c>, and the bound
/// names in scope. docs/engine-design/02-types.md, "Variables available to references and
/// expressions".</summary>
internal readonly record struct EvalEnv(
    PlayerId? You,
    EntityId? This,
    EntityId? It,
    ImmutableSortedDictionary<string, Value> Vars)
{
    public static readonly ImmutableSortedDictionary<string, Value> EmptyVars =
        ImmutableSortedDictionary.Create<string, Value>(StringComparer.Ordinal);

    public static EvalEnv ForPlayer(PlayerId? you) => new(you, null, null, EmptyVars);

    public static EvalEnv ForFrame(Frame frame) => new(frame.You, frame.This, null, frame.Vars);
}

/// <summary>A resolved counter holder: the game, a seat, or an entity.</summary>
internal abstract record Holder;

internal sealed record GameHolder : Holder
{
    public static readonly GameHolder Instance = new();
}

internal sealed record PlayerHolder(PlayerId Player) : Holder;

internal sealed record EntityHolder(EntityId Entity) : Holder;

/// <summary>Pure evaluation of expressions, conditions, selectors and references over a read-only
/// state. Conditions and expressions never produce a new state. docs/engine-design/02-types.md,
/// "Expressions", "Conditions" and "Selectors".</summary>
/// <remarks>Slice 4 implements the entity/selector vocabulary. <c>canPay</c> (slice 6) and the
/// <c>$card</c> variable (set inside a cost modifier, slice 6) remain deferred; everything else is
/// evaluated.</remarks>
internal sealed class Evaluator(CompiledGame game, GameState state)
{
    private readonly CompiledGame _game = game;
    private readonly GameState _state = state;

    // ---- Expressions ---------------------------------------------------------------------

    public int Eval(EvalEnv env, Expr expr) => expr switch
    {
        ConstExpr c => c.Value,
        VarExpr v => env.Vars.TryGetValue(v.Name, out var value) && value.Kind == ValueKind.Number ? value.Number : 0,
        CounterExpr ce => ReadCounterOrZero(env, ce.Of, ce.Counter),
        CounterSumExpr cs => CounterGroup(cs.Group).Sum(id => ReadCounterOrZero(env, cs.Of, id)),
        CounterTypesExpr ct => CounterGroup(ct.Group).Count(id => ReadCounterOrZero(env, ct.Of, id) >= ct.Min),
        CountExpr co => CountTarget(env, co.Of),
        SumExpr sum => ResolveTarget(env, sum.Over).Sum(e => Eval(env with { It = e }, sum.Each)),
        GroupsExpr groups => CountGroups(env, groups),
        ComponentsExpr comp => Components(env, comp.Over, comp.Via).Count(c => c.Count >= comp.Min),
        DiameterExpr diam => MaxDiameter(env, diam),
        PatternExpr pat => CountPatterns(env, pat),
        PropExpr prop => GetProp(ResolveEntity(env, prop.Of), prop.Prop)?.Number ?? 0,
        ValueExpr value => EvalNamedValue(env, value),
        ArithExpr ar => Arith(env, ar),
        _ => throw new NotSupportedException($"Expression '{expr.GetType().Name}' is not evaluated yet."),
    };

    public bool Holds(EvalEnv env, Condition condition) => condition switch
    {
        AllCond all => all.Of.All(c => Holds(env, c)),
        AnyCond any => any.Of.Any(c => Holds(env, c)),
        NotCond not => !Holds(env, not.Of),
        CompareCond cmp => Compare(cmp.Op, Eval(env, cmp.Left), Eval(env, cmp.Right)),
        ExistsCond exists => CountTarget(env, exists.Of) > 0,
        HoldsCond holds => EvalHolds(env, holds),
        SamePlayerCond same => ResolvePlayer(env, same.A) is { } a && ResolvePlayer(env, same.B) is { } b && a.Equals(b),
        CanPayCond canPay => EvalCanPay(env, canPay),
        _ => throw new NotSupportedException($"Condition '{condition.GetType().Name}' is not evaluated."),
    };

    /// <summary>docs/engine-design/02-types.md: "canPay runs the payment solver in yes/no mode."
    /// False when <c>for</c> resolves to no entity.</summary>
    private bool EvalCanPay(EvalEnv env, CanPayCond canPay)
    {
        var solver = new CostSolver(_game, _state);
        return solver.BuildFromCanPay(env, canPay) is { } ctx && solver.CanPay(ctx);
    }

    // ---- Event-filter matching -----------------------------------------------------------

    /// <summary>Whether an event matches a trigger's <c>where</c> filter: every listed field must be
    /// present and match. A null filter matches. docs/engine-design/06-core-loop.md, "Matches".</summary>
    public bool MatchesEventFilter(EvalEnv env, EventFilter? where, GameEvent e)
    {
        if (where is null)
        {
            return true;
        }

        foreach (var (field, match) in where.Fields)
        {
            if (!e.Fields.TryGetValue(field, out var value) || !MatchesField(env, match, value))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>One field of an event against one <see cref="FieldMatch"/>, dispatched on whichever
    /// typed slot the match carries (exactly one is set, fixed by the field's declared type).</summary>
    private bool MatchesField(EvalEnv env, FieldMatch match, Value value)
    {
        if (match.Player is { } player)
        {
            return value.Text is { } text && ResolvePlayer(env, player) is { } seat && seat.Value == text;
        }

        if (match.Entity is { } entity)
        {
            var ids = ResolveTargetOrRef(env, entity);
            return value.Entities.Length > 0 && value.Entities.All(ids.Contains);   // the event's entity passes the selector/reference
        }

        if (match.Zone is { } zone)
        {
            return value.Text is { } text && ResolveZone(env, zone) is { } resolved && resolved.Value == text;
        }

        if (match.Number is { } number)
        {
            return value.Kind == ValueKind.Number && Compare(number.Op, value.Number, Eval(env, number.Value));
        }

        if (match.Text is { } matchText)
        {
            return value.Text == matchText;
        }

        return true;   // an empty FieldMatch matches any present value
    }

    /// <summary>Resolves a Target that may be a bare entity reference (<c>$this</c>, <c>$event.x</c>…)
    /// rather than a bound entity-list variable, so a filter can test equality with a reference.</summary>
    private ImmutableArray<EntityId> ResolveTargetOrRef(EvalEnv env, Target target)
    {
        if (target.Var is { } variable && !env.Vars.ContainsKey(StripSigil(variable)))
        {
            return ResolveEntity(env, new EntityRef(variable, null, null)) is { } id ? [id] : ImmutableArray<EntityId>.Empty;
        }

        return ResolveTarget(env, target);
    }

    private int Arith(EvalEnv env, ArithExpr ar)
    {
        var args = ar.Args;
        switch (ar.Op)
        {
            case ArithOp.Add:
                return args.Sum(a => Eval(env, a));
            case ArithOp.Mul:
                var product = 1;
                foreach (var a in args)
                {
                    product *= Eval(env, a);
                }

                return product;
            case ArithOp.Sub:
                return Eval(env, args[0]) - Eval(env, args[1]);
            case ArithOp.Div:
                var divisor = Eval(env, args[1]);
                return divisor == 0 ? 0 : Eval(env, args[0]) / divisor;   // int division truncates toward zero
            case ArithOp.Min:
                return args.Min(a => Eval(env, a));
            case ArithOp.Max:
                return args.Max(a => Eval(env, a));
            default:
                throw new NotSupportedException($"Unknown arithmetic op '{ar.Op}'.");
        }
    }

    private static bool Compare(CompareOp op, int left, int right) => op switch
    {
        CompareOp.Eq => left == right,
        CompareOp.Neq => left != right,
        CompareOp.Lt => left < right,
        CompareOp.Lte => left <= right,
        CompareOp.Gt => left > right,
        CompareOp.Gte => left >= right,
        _ => throw new NotSupportedException($"Unknown compare op '{op}'."),
    };

    private int CountTarget(EvalEnv env, Target target)
    {
        if (target.Var is { } variable)
        {
            if (!env.Vars.TryGetValue(StripSigil(variable), out var value))
            {
                return 0;
            }

            return value.Kind switch
            {
                ValueKind.Entities => value.Entities.Length,
                ValueKind.Bag => value.Bag is null ? 0 : value.Bag.Values.Sum(),
                _ => 0,
            };
        }

        return ResolveTarget(env, target).Length;
    }

    private int CountGroups(EvalEnv env, GroupsExpr groups)
    {
        var counts = new List<(PropValue Key, int Count)>();
        foreach (var entity in ResolveTarget(env, groups.Over))
        {
            if (GetProp(entity, groups.By) is not { } key)
            {
                continue;
            }

            var index = counts.FindIndex(pair => pair.Key.Equals(key));
            if (index < 0)
            {
                counts.Add((key, 1));
            }
            else
            {
                counts[index] = (key, counts[index].Count + 1);
            }
        }

        return counts.Count(pair => pair.Count >= groups.Min);
    }

    private int EvalNamedValue(EvalEnv env, ValueExpr value)
    {
        if (ResolveEntity(env, value.Of) is not { } entity || !_state.Entities.TryGetValue(entity, out var instance))
        {
            return 0;
        }

        return _game.Entities.TryGetValue(instance.Def, out var def) && def.Values.TryGetValue(value.Name, out var expr)
            ? Eval(env with { This = entity }, expr)
            : 0;
    }

    private bool EvalHolds(EvalEnv env, HoldsCond holds)
    {
        if (ResolveEntity(env, holds.Of) is not { } entity || !_state.Entities.TryGetValue(entity, out var instance))
        {
            return false;                                   // false when 'of' resolves to no entity
        }

        if (!_game.Entities.TryGetValue(instance.Def, out var def) || !def.Conditions.TryGetValue(holds.Name, out var condition))
        {
            return true;                                    // true when the entity defines no such condition
        }

        var you = holds.For is { } forRef ? ResolvePlayer(env, forRef) ?? env.You : env.You;
        return Holds(env with { This = entity, You = you }, condition);
    }

    // ---- Counters ------------------------------------------------------------------------

    private ImmutableArray<string> CounterGroup(string group) =>
        _game.Def.CounterGroups.TryGetValue(group, out var ids) ? ids : ImmutableArray<string>.Empty;

    private int ReadCounterOrZero(EvalEnv env, HolderRef of, string counterId) =>
        ResolveHolder(env, of) is { } holder ? ReadCounter(holder, counterId) : 0;

    public int ReadCounter(Holder holder, string counterId)
    {
        switch (holder)
        {
            case GameHolder:
                return _state.Globals.TryGetValue(counterId, out var g) ? g : CounterFloor(counterId);
            case PlayerHolder p:
                return _state.Players.TryGetValue(p.Player, out var ps) && ps.Counters.TryGetValue(counterId, out var v)
                    ? v
                    : CounterFloor(counterId);
            case EntityHolder e:
                return _state.Entities.TryGetValue(e.Entity, out var entity) && entity.Counters.TryGetValue(counterId, out var ev)
                    ? ev
                    : CounterFloor(counterId);
            default:
                return 0;
        }
    }

    public int CounterFloor(string counterId) =>
        _game.Counters.TryGetValue(counterId, out var def) ? def.Min : 0;

    public bool HolderExists(Holder holder) => holder switch
    {
        GameHolder => true,
        PlayerHolder p => _state.Players.ContainsKey(p.Player),
        EntityHolder e => _state.Entities.ContainsKey(e.Entity),
        _ => false,
    };

    public bool ScopeAllows(string counterId, Holder holder)
    {
        if (!_game.Counters.TryGetValue(counterId, out var def))
        {
            return false;
        }

        return holder switch
        {
            GameHolder => def.Scope.Contains(CounterScope.Game),
            PlayerHolder => def.Scope.Contains(CounterScope.Player),
            EntityHolder => def.Scope.Contains(CounterScope.Entity),
            _ => false,
        };
    }

    public string ResolveCounterId(EvalEnv env, CounterRef counter)
    {
        if (counter.Id is { } id)
        {
            return id;
        }

        var name = StripSigil(counter.Var ?? throw new InvalidOperationException("A counter reference has neither id nor var."));
        return env.Vars.TryGetValue(name, out var value) && value.Kind == ValueKind.Counter && value.Text is { } text
            ? text
            : throw new InvalidOperationException($"Counter variable '{counter.Var}' is not bound to a counter.");
    }

    public Holder? ResolveHolder(EvalEnv env, HolderRef holder)
    {
        if (holder.Player is { } playerRef)
        {
            return ResolvePlayer(env, playerRef) is { } p ? new PlayerHolder(p) : null;
        }

        if (holder.Entity is { } entityRef)
        {
            return ResolveEntity(env, entityRef) is { } heldEntity ? new EntityHolder(heldEntity) : null;
        }

        var name = holder.Name ?? throw new InvalidOperationException("A holder reference is empty.");
        if (name == "game")
        {
            return GameHolder.Instance;
        }

        if (name is "$you" or "$opponent" or "$active")
        {
            return ResolvePlayer(env, new PlayerRef(name, null, null, null)) is { } p ? new PlayerHolder(p) : null;
        }

        if (name is "$this" or "$it" or "$card")
        {
            return ResolveEntity(env, new EntityRef(name, null, null)) is { } e ? new EntityHolder(e) : null;
        }

        if (name.StartsWith('$'))
        {
            // A bound variable: route by what it holds — a seat or an entity.
            if (env.Vars.TryGetValue(name[1..], out var value))
            {
                if (value.Kind == ValueKind.Player && value.Text is { } seat)
                {
                    return new PlayerHolder(new PlayerId(seat));
                }

                if (value.Kind == ValueKind.Entities && value.Entities.Length > 0)
                {
                    return new EntityHolder(value.Entities[0]);
                }
            }

            return null;
        }

        if (_game.Seats.Contains(new PlayerId(name)))
        {
            return new PlayerHolder(new PlayerId(name));
        }

        return ResolveEntity(env, new EntityRef(name, null, null)) is { } namedEntity ? new EntityHolder(namedEntity) : null;
    }

    // ---- Players and entities ------------------------------------------------------------

    public PlayerId? ResolvePlayer(EvalEnv env, PlayerRef player)
    {
        if (player.OwnerOf is { } ownerOf)
        {
            return ResolveEntity(env, ownerOf) is { } e && _state.Entities.TryGetValue(e, out var entity) ? entity.Owner : null;
        }

        if (player.ZoneOwnerOf is { } zoneOwnerOf)
        {
            return ResolveEntity(env, zoneOwnerOf) is { } e && _state.Entities.TryGetValue(e, out var entity) ? ZoneOwner(entity.Zone) : null;
        }

        if (player.OpponentOf is { } opponentOf)
        {
            return ResolvePlayer(env, opponentOf) is { } other ? OtherSeat(other) : null;
        }

        var name = player.Name ?? throw new InvalidOperationException("A player reference is empty.");
        switch (name)
        {
            case "$you":
                return env.You;
            case "$active":
                return _state.Flow.Active;
            case "$opponent":
                return env.You is { } you ? OtherSeat(you) : null;
        }

        if (name.StartsWith('$'))
        {
            return env.Vars.TryGetValue(name[1..], out var value) && value.Kind == ValueKind.Player && value.Text is { } seat
                ? new PlayerId(seat)
                : null;
        }

        var candidate = new PlayerId(name);
        return _game.Seats.Contains(candidate) ? candidate : null;
    }

    public EntityId? ResolveEntity(EvalEnv env, EntityRef entity)
    {
        if (entity.HostOf is { } hostOf)
        {
            return ResolveEntity(env, hostOf) is { } e && _state.Entities.TryGetValue(e, out var instance) ? instance.Host : null;
        }

        if (entity.The is { } selector)
        {
            var matches = ResolveSelector(env, selector);
            return matches.Length > 0 ? matches[0] : null;
        }

        var variable = entity.Var ?? throw new InvalidOperationException("An entity reference is empty.");
        switch (variable)
        {
            case "$this":
                return env.This;
            case "$it":
                return env.It;

            // "$card" (the entity being paid for) is bound as the ordinary variable "card" inside a
            // cost modifier / onUse scope, so it falls through to the generic $-variable path below.
        }

        if (variable.StartsWith('$'))
        {
            return env.Vars.TryGetValue(variable[1..], out var value) && value.Kind == ValueKind.Entities && value.Entities.Length > 0
                ? value.Entities[0]
                : null;
        }

        return EntityIdFormat.TryParse(variable, out var id) ? id : null;
    }

    private PlayerId? OtherSeat(PlayerId seat)
    {
        foreach (var other in _game.Seats)
        {
            if (!other.Equals(seat))
            {
                return other;
            }
        }

        return null;
    }

    private PlayerId? ZoneOwner(ZoneId zone)
    {
        var (baseId, suffix) = SplitZone(zone.Value);
        return suffix is { } seat && _game.ZonesById.TryGetValue(baseId, out var def) && def.Per == ZoneOwnership.Player
            ? new PlayerId(seat)
            : null;
    }

    // ---- Targets, selectors and zones ----------------------------------------------------

    public ImmutableArray<EntityId> ResolveTarget(EvalEnv env, Target target)
    {
        if (target.Var is { } variable)
        {
            // $it is the current fold element (env.It), which lives OUTSIDE Vars — exactly as
            // ResolveEntity resolves it for an EntityRef. A Target must reach it too, or a
            // `sum`/`groups`/selector-`if` fold could name its element with an EntityRef but could
            // not SEED a `spread` from it (the seed is a Target), so no board-scoring game could
            // spread outward from the cell being scored. See docs/vocabulary-changes.md (Harmonies
            // forced this).
            if (variable == "$it")
            {
                return env.It is { } it ? [it] : ImmutableArray<EntityId>.Empty;
            }

            // $this is the carrying entity (env.This), also outside Vars — ResolveEntity already
            // resolves it for an EntityRef, so a Target must too. A `giveUp { from: "$this" }` price
            // (GiveUp.From is a Target) names the card itself as what it surrenders; without this it
            // resolved to the empty set, so the give-up had no candidate, the price was unpayable, and
            // the discount could never be taken. See docs/vocabulary-changes.md (Everdell Crane/Innkeeper).
            if (variable == "$this")
            {
                return env.This is { } self ? [self] : ImmutableArray<EntityId>.Empty;
            }

            return env.Vars.TryGetValue(StripSigil(variable), out var value) && value.Kind == ValueKind.Entities
                ? value.Entities
                : ImmutableArray<EntityId>.Empty;
        }

        return target.Select is { } selector ? ResolveSelector(env, selector) : ImmutableArray<EntityId>.Empty;
    }

    public ImmutableArray<EntityId> ResolveSelector(EvalEnv env, Selector selector)
    {
        List<EntityId> result;
        var fromRefOrAnyOf = false;

        if (selector.Spread is { } spreadSpec)
        {
            result = ResolveSpread(env, spreadSpec);
        }
        else if (selector.Ref is { } refName)
        {
            result = _game.Def.Selectors.TryGetValue(refName, out var named)
                ? [.. ResolveSelector(env, named)]
                : [];
            fromRefOrAnyOf = true;
        }
        else if (!selector.AnyOf.IsEmpty)
        {
            result = [];
            foreach (var part in selector.AnyOf)
            {
                foreach (var id in ResolveTarget(env, part))
                {
                    if (!result.Contains(id))
                    {
                        result.Add(id);
                    }
                }
            }

            fromRefOrAnyOf = true;
        }
        else if (!selector.Zone.IsEmpty)
        {
            result = EntitiesInZones(env, selector.Zone);
        }
        else
        {
            result = [.. _state.Entities.Keys];             // all entities, in id order
        }

        if (fromRefOrAnyOf && !selector.Zone.IsEmpty)
        {
            var zones = ResolveZoneSet(env, selector.Zone);
            result = result.Where(e => zones.Contains(_state.Entities[e].Zone)).ToList();
        }

        if (!selector.Kind.IsEmpty)
        {
            result = result.Where(e => KindOf(e) is { } k && selector.Kind.Contains(k)).ToList();
        }

        foreach (var (prop, match) in selector.Where)
        {
            result = result.Where(e => MatchesProp(env, e, prop, match)).ToList();
        }

        if (selector.Owner is { } ownerRef)
        {
            var owner = ResolvePlayer(env, ownerRef);
            result = result.Where(e => NullableSeatEquals(_state.Entities[e].Owner, owner)).ToList();
        }

        if (selector.Has is { } hasAbility)
        {
            result = result.Where(e => CarriesAbility(e, hasAbility) && !IsAbilityResolving(e, hasAbility)).ToList();
        }

        if (selector.HostedBy is { } hostedBy)
        {
            var host = ResolveEntity(env, hostedBy);
            result = result.Where(e => host is { } h && _state.Entities[e].Host is { } eh && eh.Equals(h)).ToList();
        }

        if (selector.Hosting is { } hosting)
        {
            result = result.Where(e => HasAttachedMatching(env, e, hosting)).ToList();
        }

        if (selector.SlotIn is { } slotIn)
        {
            var slots = TableRow(env, slotIn);
            result = result.Where(e => _state.Entities[e].Slot is { } s && slots.Contains(s)).ToList();
        }

        foreach (var (counterId, match) in selector.Counter)
        {
            result = result.Where(e => Compare(match.Op, EntityCounter(e, counterId), Eval(env, match.Value))).ToList();
        }

        if (!selector.Not.IsEmpty)
        {
            var excluded = selector.Not.Select(r => ResolveEntity(env, r)).Where(e => e is not null).Select(e => e!.Value).ToList();
            result = result.Where(e => !excluded.Contains(e)).ToList();
        }

        if (selector.If is { } cond)
        {
            result = result.Where(e => Holds(env with { It = e }, cond)).ToList();
        }

        if (selector.Top is { } topExpr)
        {
            var take = Math.Max(Eval(env, topExpr), 0);
            if (result.Count > take)
            {
                result = result.Take(take).ToList();
            }
        }

        return [.. result];
    }

    private List<EntityId> EntitiesInZones(EvalEnv env, ImmutableArray<ZoneRef> zoneRefs)
    {
        var result = new List<EntityId>();
        foreach (var zoneRef in zoneRefs)
        {
            foreach (var zone in ResolveZones(env, zoneRef))
            {
                foreach (var entity in EntitiesInZone(zone))
                {
                    if (!result.Contains(entity))
                    {
                        result.Add(entity);
                    }
                }
            }
        }

        return result;
    }

    public IEnumerable<EntityId> EntitiesInZone(ZoneId zone)
    {
        if (_state.Zones.TryGetValue(zone, out var contents))
        {
            foreach (var slot in contents)
            {
                if (slot is { } id)
                {
                    yield return id;
                }
            }
        }
    }

    private ImmutableSortedSet<ZoneId> ResolveZoneSet(EvalEnv env, ImmutableArray<ZoneRef> zoneRefs)
    {
        var builder = ImmutableSortedSet.CreateBuilder<ZoneId>();
        foreach (var zoneRef in zoneRefs)
        {
            builder.UnionWith(ResolveZones(env, zoneRef));
        }

        return builder.ToImmutable();
    }

    public ZoneId? ResolveZone(EvalEnv env, ZoneRef zoneRef)
    {
        var zones = ResolveZones(env, zoneRef);
        return zones.Length > 0 ? zones[0] : null;
    }

    public ImmutableArray<ZoneId> ResolveZones(EvalEnv env, ZoneRef zoneRef)
    {
        if (zoneRef.ZoneOf is { } zoneOf)
        {
            return ResolveEntity(env, zoneOf) is { } e && _state.Entities.TryGetValue(e, out var entity)
                ? [entity.Zone]
                : ImmutableArray<ZoneId>.Empty;
        }

        if (zoneRef.Of is { } of)
        {
            var baseId = zoneRef.Zone ?? throw new InvalidOperationException("A {zone, of} reference has no base zone.");
            return ResolvePlayer(env, of) is { } seat ? [new ZoneId($"{baseId}:{seat.Value}")] : ImmutableArray<ZoneId>.Empty;
        }

        var text = zoneRef.Zone ?? throw new InvalidOperationException("A zone reference is empty.");
        var colon = text.IndexOf(':', StringComparison.Ordinal);
        if (colon < 0)
        {
            if (text.StartsWith('$'))
            {
                return env.Vars.TryGetValue(text[1..], out var value) && value.Kind == ValueKind.Zone && value.Text is { } zoneId
                    ? [new ZoneId(zoneId)]
                    : ImmutableArray<ZoneId>.Empty;
            }

            return [new ZoneId(text)];
        }

        var baseName = text[..colon];
        var suffix = text[(colon + 1)..];
        if (suffix == "*")
        {
            return _game.Seats.Select(seat => new ZoneId($"{baseName}:{seat.Value}")).ToImmutableArray();
        }

        if (suffix.StartsWith('$'))
        {
            return ResolvePlayer(env, new PlayerRef(suffix, null, null, null)) is { } seat
                ? [new ZoneId($"{baseName}:{seat.Value}")]
                : ImmutableArray<ZoneId>.Empty;
        }

        return [new ZoneId(text)];
    }

    // ---- Selector helpers ----------------------------------------------------------------

    private bool MatchesProp(EvalEnv env, EntityId entity, string propName, PropMatch match)
    {
        var prop = GetProp(entity, propName);

        if (match.Is is { } isValue)
        {
            return prop is { } p && p.Equals(isValue);
        }

        if (!match.In.IsEmpty)
        {
            return prop is { } p && match.In.Contains(p);
        }

        if (match.SameAs is { } sameAs)
        {
            var other = ResolveEntity(env, sameAs) is { } o ? GetProp(o, propName) : null;
            return prop is { } p && other is { } op && p.Equals(op);
        }

        if (match.Not is { } notValue)
        {
            return prop is not { } p || !p.Equals(notValue);      // a missing prop matches {not: x}
        }

        return true;
    }

    private bool HasAttachedMatching(EvalEnv env, EntityId host, Selector hosting)
    {
        var matches = ResolveSelector(env, hosting);
        foreach (var candidate in matches)
        {
            if (_state.Entities[candidate].Host is { } h && h.Equals(host))
            {
                return true;
            }
        }

        return false;
    }

    private ImmutableArray<int> TableRow(EvalEnv env, SlotSet slotIn)
    {
        if (!_game.Def.Tables.TryGetValue(slotIn.Table, out var rows))
        {
            return ImmutableArray<int>.Empty;
        }

        var at = Eval(env, slotIn.At);
        return at >= 0 && at < rows.Length ? rows[at] : ImmutableArray<int>.Empty;
    }

    /// <summary>A bounded graph closure over a <c>tables</c>-defined adjacency
    /// (docs/engine-design/09-spatial-extension.md), reusing the same slot-row shape
    /// <see cref="TableRow"/> reads for <c>slotIn</c>. Pure and terminating — <c>visited</c> only
    /// grows, bounded by the number of cells.</summary>
    private List<EntityId> ResolveSpread(EvalEnv env, SpreadSpec spec)
    {
        var seeds = ResolveTarget(env, spec.Seed);
        if (seeds.IsEmpty || !_game.Def.Tables.TryGetValue(spec.Via, out var adjacency))
        {
            return [];
        }

        var maxSteps = spec.MaxSteps is { } m ? Eval(env, m) : int.MaxValue;

        // Cells are entities with a slot; adjacency rows are slot indices. Scope the slot->entity
        // map to the seeds' zone(s) so per-zone slot numbering never collides across boards.
        var zones = new List<ZoneId>();
        foreach (var seed in seeds)
        {
            if (_state.Entities.TryGetValue(seed, out var inst) && !zones.Contains(inst.Zone))
            {
                zones.Add(inst.Zone);
            }
        }

        var bySlot = ImmutableSortedDictionary.CreateBuilder<int, EntityId>();
        foreach (var (id, inst) in _state.Entities)
        {
            if (inst.Slot is { } s && zones.Contains(inst.Zone) && !bySlot.ContainsKey(s))
            {
                bySlot.Add(s, id);
            }
        }

        bool Enter(EntityId e) => spec.Enter is null || Holds(env with { It = e }, spec.Enter);
        bool Land(EntityId e) => spec.Land is null || Holds(env with { It = e }, spec.Land);

        var members = new List<EntityId>();
        var visited = new List<EntityId>();
        var frontier = new List<EntityId>();
        foreach (var seed in seeds)
        {
            if (_state.Entities.ContainsKey(seed) && !visited.Contains(seed))
            {
                visited.Add(seed);
                frontier.Add(seed);
                if (Land(seed))
                {
                    members.Add(seed);
                }
            }
        }

        var step = 0;
        while (frontier.Count > 0 && step < maxSteps)
        {
            step++;
            var next = new List<EntityId>();
            foreach (var node in frontier)
            {
                if (_state.Entities[node].Slot is not { } slot || slot < 0 || slot >= adjacency.Length)
                {
                    continue;
                }

                foreach (var nbrSlot in adjacency[slot])
                {
                    if (!bySlot.TryGetValue(nbrSlot, out var nbr))
                    {
                        continue;
                    }

                    if (!members.Contains(nbr) && Land(nbr))
                    {
                        members.Add(nbr);
                    }

                    if (!visited.Contains(nbr))
                    {
                        visited.Add(nbr);
                        if (Enter(nbr))
                        {
                            next.Add(nbr);
                        }
                    }
                }
            }

            frontier = next;
        }

        return members;
    }

    /// <summary>Partitions the <paramref name="over"/> cells into connected components over the
    /// <paramref name="via"/> adjacency — two members share a component iff a path of member-to-member
    /// adjacency links them. Each component is its member slots. Determinism-safe (List +
    /// ImmutableSortedDictionary, as <see cref="ResolveSpread"/>), scoped to the members' own slots and
    /// walked in ascending-slot order so the partition is stable.</summary>
    private List<List<int>> Components(EvalEnv env, Target over, string via)
    {
        var result = new List<List<int>>();
        if (!_game.Def.Tables.TryGetValue(via, out var adjacency))
        {
            return result;
        }

        var memberSlots = ImmutableSortedDictionary.CreateBuilder<int, bool>();
        foreach (var id in ResolveTarget(env, over))
        {
            if (_state.Entities.TryGetValue(id, out var inst) && inst.Slot is { } s && !memberSlots.ContainsKey(s))
            {
                memberSlots.Add(s, true);
            }
        }

        var slots = memberSlots.ToImmutable();
        var visited = new List<int>();
        foreach (var slot in slots.Keys)
        {
            if (visited.Contains(slot))
            {
                continue;
            }

            var component = new List<int>();
            var frontier = new List<int> { slot };
            visited.Add(slot);
            while (frontier.Count > 0)
            {
                var current = frontier[0];
                frontier.RemoveAt(0);
                component.Add(current);
                if (current < 0 || current >= adjacency.Length)
                {
                    continue;
                }

                foreach (var nbr in adjacency[current])
                {
                    if (slots.ContainsKey(nbr) && !visited.Contains(nbr))
                    {
                        visited.Add(nbr);
                        frontier.Add(nbr);
                    }
                }
            }

            result.Add(component);
        }

        return result;
    }

    /// <summary>The largest component diameter among the <paramref name="diam"/> cells' components, in
    /// cells (edges + 1), or 0 when there are no members. See <see cref="DiameterNodes"/>.</summary>
    private int MaxDiameter(EvalEnv env, DiameterExpr diam)
    {
        if (!_game.Def.Tables.TryGetValue(diam.Via, out var adjacency))
        {
            return 0;
        }

        var best = 0;
        foreach (var component in Components(env, diam.Over, diam.Via))
        {
            var d = DiameterNodes(component, adjacency);
            if (d > best)
            {
                best = d;
            }
        }

        return best;
    }

    /// <summary>One component's diameter — the longest shortest path within it, counted in CELLS (its
    /// edge length + 1, so a lone cell is 1). BFS from every member (eccentricity) and take the max,
    /// which is exact for any shape; the component is board-sized, so all-pairs BFS is cheap.
    /// Determinism-safe (List only).</summary>
    private static int DiameterNodes(List<int> component, ImmutableArray<ImmutableArray<int>> adjacency)
    {
        if (component.Count <= 1)
        {
            return component.Count; // 0 members -> 0, a lone cell -> 1
        }

        var diameterEdges = 0;
        foreach (var start in component)
        {
            var reached = new List<int> { start };
            var distance = new List<int> { 0 };
            var head = 0;
            while (head < reached.Count)
            {
                var slot = reached[head];
                var d = distance[head];
                head++;
                if (d > diameterEdges)
                {
                    diameterEdges = d;
                }

                if (slot < 0 || slot >= adjacency.Length)
                {
                    continue;
                }

                foreach (var nbr in adjacency[slot])
                {
                    if (component.Contains(nbr) && !reached.Contains(nbr))
                    {
                        reached.Add(nbr);
                        distance.Add(d + 1);
                    }
                }
            }
        }

        return diameterEdges + 1;
    }

    /// <summary>The number of distinct placements of the <paramref name="pattern"/>'s hex shape on the
    /// board, matched in any of the 6 rotations (12 with reflection). Each <c>Over</c> cell is a
    /// candidate anchor; a placement requires the board cell at every rotated offset to exist (by its
    /// <c>q</c>/<c>r</c> props) and satisfy its condition. Placements covering the same cells are counted
    /// once. Geometry (hex rotation) is engine-general; the shape and conditions are authored data.</summary>
    private int CountPatterns(EvalEnv env, PatternExpr pattern)
    {
        var over = ResolveTarget(env, pattern.Over);
        if (over.IsEmpty || pattern.Cells.IsEmpty)
        {
            return 0;
        }

        // Axial (q,r) -> cell, from the anchors' own props. A List searched linearly (board-sized),
        // so the result is order-stable and HashSet/Dictionary-free, like the other spatial reductions.
        var coords = new List<(int Q, int R, EntityId Id)>();
        foreach (var id in over)
        {
            if (GetProp(id, "q") is { Number: { } q } && GetProp(id, "r") is { Number: { } r })
            {
                coords.Add((q, r, id));
            }
        }

        EntityId? At(int q, int r)
        {
            foreach (var c in coords)
            {
                if (c.Q == q && c.R == r)
                {
                    return c.Id;
                }
            }

            return null;
        }

        var orientations = pattern.Reflect ? 12 : 6;
        var placements = new List<string>();
        foreach (var anchor in coords)
        {
            for (var o = 0; o < orientations; o++)
            {
                var members = new List<EntityId>();
                var matched = true;
                foreach (var cell in pattern.Cells)
                {
                    var (dq, dr) = Orient(cell.Dq, cell.Dr, o);
                    if (At(anchor.Q + dq, anchor.R + dr) is not { } target || !Holds(env with { It = target }, cell.Match))
                    {
                        matched = false;
                        break;
                    }

                    members.Add(target);
                }

                if (!matched)
                {
                    continue;
                }

                members.Sort();
                var key = string.Join(",", members);
                if (!placements.Contains(key))
                {
                    placements.Add(key);
                }
            }
        }

        return placements.Count;
    }

    /// <summary>Rotates an axial offset by <paramref name="o"/> hex steps: 0..5 are 60° rotations,
    /// 6..11 add a mirror. One 60° step is (q,r) → (−r, q+r); the mirror is (q,r) → (q, −q−r). Six
    /// steps return to the start, so the 6 (or 12) orientations are exactly the hex symmetry group.</summary>
    private static (int Dq, int Dr) Orient(int dq, int dr, int o)
    {
        var q = dq;
        var r = dr;
        if (o >= 6)
        {
            r = -q - r;
        }

        for (var i = 0; i < o % 6; i++)
        {
            (q, r) = (-r, q + r);
        }

        return (q, r);
    }

    private PropValue? GetProp(EntityId? entity, string propName)
    {
        if (entity is not { } id || !_state.Entities.TryGetValue(id, out var instance))
        {
            return null;
        }

        return _game.Entities.TryGetValue(instance.Def, out var def) && def.Props.TryGetValue(propName, out var prop)
            ? prop
            : null;
    }

    private string? KindOf(EntityId entity) =>
        _state.Entities.TryGetValue(entity, out var instance) && _game.Entities.TryGetValue(instance.Def, out var def)
            ? def.Kind
            : null;

    private int EntityCounter(EntityId entity, string counterId) =>
        _state.Entities.TryGetValue(entity, out var instance) && instance.Counters.TryGetValue(counterId, out var value)
            ? value
            : CounterFloor(counterId);

    private bool CarriesAbility(EntityId entity, string ability) =>
        _state.Entities.TryGetValue(entity, out var instance) && _game.AbilityNode.ContainsKey($"{instance.Def}/{ability}");

    /// <summary>True when a named ability of <paramref name="entity"/> is currently on the stack:
    /// the re-entrancy guard behind <c>has</c> and <c>invoke</c>. docs/engine-design/02-types.md,
    /// Selectors; docs/engine-design/03-op-reference.md, <c>invoke</c>.</summary>
    public bool IsAbilityResolving(EntityId entity, string ability)
    {
        if (!_state.Entities.TryGetValue(entity, out var instance) ||
            !_game.AbilityNode.TryGetValue($"{instance.Def}/{ability}", out var root))
        {
            return false;
        }

        var end = root + _game.SubtreeSize[root];
        foreach (var frame in _state.Stack)
        {
            if (frame.This is { } self && self.Equals(entity) && frame.Node >= root && frame.Node < end)
            {
                return true;
            }
        }

        return false;
    }

    private static bool NullableSeatEquals(PlayerId? a, PlayerId? b) =>
        a is { } x ? b is { } y && x.Equals(y) : b is null;

    private static string StripSigil(string name) => name.StartsWith('$') ? name[1..] : name;

    private static (string BaseId, string? Suffix) SplitZone(string zone)
    {
        var colon = zone.IndexOf(':', StringComparison.Ordinal);
        return colon < 0 ? (zone, null) : (zone[..colon], zone[(colon + 1)..]);
    }
}
