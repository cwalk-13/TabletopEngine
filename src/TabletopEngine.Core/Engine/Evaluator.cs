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

/// <summary>Pure evaluation of expressions, conditions and references over a read-only state.
/// Conditions and expressions never produce a new state. docs/engine-design/02-types.md,
/// "Expressions" and "Conditions".</summary>
/// <remarks>Slice 3 evaluates the counter, arithmetic and boolean vocabulary that flow and the
/// implemented ops need. The entity- and selector-shaped forms (<c>count</c> over a selector,
/// <c>sum</c>, <c>groups</c>, <c>prop</c>, <c>value</c>, <c>exists</c> over a selector,
/// <c>holds</c>, <c>canPay</c>, and host/selector references) throw until selectors (slice 4),
/// costs (slice 6) land. No slice-3 fixture reaches them.</remarks>
internal sealed class Evaluator(CompiledGame game, GameState state)
{
    private readonly CompiledGame _game = game;
    private readonly GameState _state = state;

    public int Eval(EvalEnv env, Expr expr) => expr switch
    {
        ConstExpr c => c.Value,
        VarExpr v => env.Vars.TryGetValue(v.Name, out var value) && value.Kind == ValueKind.Number ? value.Number : 0,
        CounterExpr ce => ReadCounterOrZero(env, ce.Of, ce.Counter),
        CounterSumExpr cs => CounterGroup(cs.Group).Sum(id => ReadCounterOrZero(env, cs.Of, id)),
        CounterTypesExpr ct => CounterGroup(ct.Group).Count(id => ReadCounterOrZero(env, ct.Of, id) >= ct.Min),
        CountExpr co => CountTarget(env, co.Of),
        ArithExpr ar => Arith(env, ar),
        _ => throw new NotSupportedException(
            $"Expression '{expr.GetType().Name}' is not evaluated until a later slice (selectors: slice 4)."),
    };

    public bool Holds(EvalEnv env, Condition condition) => condition switch
    {
        AllCond all => all.Of.All(c => Holds(env, c)),
        AnyCond any => any.Of.Any(c => Holds(env, c)),
        NotCond not => !Holds(env, not.Of),
        CompareCond cmp => Compare(cmp.Op, Eval(env, cmp.Left), Eval(env, cmp.Right)),
        ExistsCond exists => CountTarget(env, exists.Of) > 0,
        SamePlayerCond same => ResolvePlayer(env, same.A) is { } a && ResolvePlayer(env, same.B) is { } b && a.Equals(b),
        _ => throw new NotSupportedException(
            $"Condition '{condition.GetType().Name}' is not evaluated until a later slice (selectors: slice 4; canPay: slice 6)."),
    };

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

        throw new NotSupportedException("Counting a selector target is not supported until selectors (slice 4).");
    }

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

        if (IsPlayerName(name))
        {
            return ResolvePlayer(env, new PlayerRef(name, null, null, null)) is { } p ? new PlayerHolder(p) : null;
        }

        return ResolveEntity(env, new EntityRef(name, null, null)) is { } namedEntity ? new EntityHolder(namedEntity) : null;
    }

    public PlayerId? ResolvePlayer(EvalEnv env, PlayerRef player)
    {
        if (player.OwnerOf is { } ownerOf)
        {
            return ResolveEntity(env, ownerOf) is { } e && _state.Entities.TryGetValue(e, out var entity) ? entity.Owner : null;
        }

        if (player.OpponentOf is { } opponentOf)
        {
            return ResolvePlayer(env, opponentOf) is { } other ? OtherSeat(other) : null;
        }

        if (player.ZoneOwnerOf is not null)
        {
            throw new NotSupportedException("zoneOwnerOf is not resolved until zones carry owners (slice 4).");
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
        if (entity.HostOf is not null || entity.The is not null)
        {
            throw new NotSupportedException("hostOf and selector entity references are not resolved until selectors (slice 4).");
        }

        var variable = entity.Var ?? throw new InvalidOperationException("An entity reference is empty.");
        switch (variable)
        {
            case "$this":
                return env.This;
            case "$it":
                return env.It;
            case "$card":
                return null;       // the entity being paid for; set inside a cost modifier (slice 6)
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

    private bool IsPlayerName(string name)
    {
        if (name is "$you" or "$opponent" or "$active")
        {
            return true;
        }

        if (name is "$this" or "$it" or "$card")
        {
            return false;
        }

        if (name.StartsWith('$'))
        {
            // A bound variable: a player if it is bound to a player value, otherwise treat as an entity.
            return false;
        }

        return _game.Seats.Contains(new PlayerId(name));
    }

    private static string StripSigil(string name) => name.StartsWith('$') ? name[1..] : name;
}
