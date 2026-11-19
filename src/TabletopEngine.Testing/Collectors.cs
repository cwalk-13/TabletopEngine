using System.Collections.Immutable;
using TabletopEngine.Core;
using TabletopEngine.Definitions;

namespace TabletopEngine.Testing;

/// <summary>The observer that turns one game into one number. A fresh set is built per game (per
/// thread) and discarded after producing its row. Collection is passive — it only reads the state,
/// the per-step event stream and the final result; it never calls back into the engine.
/// docs/engine-design/08-simulation-and-balance.md, "Collectors".</summary>
internal interface ICollector
{
    /// <summary>The GameOutcome.Metrics key this collector contributes under: the metric id, or
    /// <c>id:&lt;seat&gt;</c> for a per-seat metric.</summary>
    string Id { get; }

    /// <summary>Fed the result of each applied action: the post-action state and that action's events.</summary>
    void OnStep(GameState state, ImmutableArray<GameEvent> events);

    /// <summary>Fed once at game end, with the final state and the computed result.</summary>
    void OnEnd(GameState state, GameResult result);

    /// <summary>The game's contribution to this metric.</summary>
    long Value { get; }
}

/// <summary>A <c>tally</c>: evaluate <see cref="Metric.Value"/> on the state after each action and fold
/// the per-step values with <see cref="Metric.Reduce"/>. "Total berries spent" is a sum; "peak hand
/// size" is a max.</summary>
internal sealed class TallyCollector(string id, CompiledGame game, Metric metric, PlayerId? seat) : ICollector
{
    private long _value;
    private bool _seen;

    public string Id => id;

    public long Value => _value;

    public void OnStep(GameState state, ImmutableArray<GameEvent> events)
    {
        var v = new Evaluator(game, state).Eval(EvalEnv.ForPlayer(seat), metric.Value!);
        _value = metric.Reduce switch
        {
            MetricReduce.Sum => _value + v,
            MetricReduce.Max => _seen ? Math.Max(_value, v) : v,
            MetricReduce.Min => _seen ? Math.Min(_value, v) : v,
            MetricReduce.Last => v,
            _ => _value,
        };
        _seen = true;
    }

    public void OnEnd(GameState state, GameResult result)
    {
    }
}

/// <summary>A <c>gauge</c>: evaluate <see cref="Metric.Value"/> once, at game end. "Final city size",
/// "leftover resources". The cheapest kind — one evaluation per game.</summary>
internal sealed class GaugeCollector(string id, CompiledGame game, Metric metric, PlayerId? seat) : ICollector
{
    private long _value;

    public string Id => id;

    public long Value => _value;

    public void OnStep(GameState state, ImmutableArray<GameEvent> events)
    {
    }

    public void OnEnd(GameState state, GameResult result) =>
        _value = new Evaluator(game, state).Eval(EvalEnv.ForPlayer(seat), metric.Value!);
}

/// <summary>An <c>event</c>: count emissions of <paramref name="on"/> whose payload matches
/// <paramref name="where"/>, reusing the engine's own event-filter matcher. "Times a card was played"
/// counts <c>cardPlayed</c>; a per-seat variant with <c>where: { player: $you }</c> counts only that
/// seat's. The <paramref name="where"/> passed in is already retyped against the event's declared
/// field types (see <see cref="MetricCollectors"/>) so a bare <c>$you</c> resolves as a player.</summary>
internal sealed class EventCollector(string id, CompiledGame game, string on, EventFilter? where, PlayerId? seat) : ICollector
{
    private long _count;

    public string Id => id;

    public long Value => _count;

    public void OnStep(GameState state, ImmutableArray<GameEvent> events)
    {
        if (events.IsDefaultOrEmpty)
        {
            return;
        }

        var evaluator = new Evaluator(game, state);
        var env = EvalEnv.ForPlayer(seat);
        foreach (var e in events)
        {
            if (e.Name == on && evaluator.MatchesEventFilter(env, where, e))
            {
                _count++;
            }
        }
    }

    public void OnEnd(GameState state, GameResult result)
    {
    }
}

/// <summary>Builds the declared-metric collectors for one game from <c>checks.metrics</c>: a per-game
/// metric yields one collector keyed by its id; a per-seat metric yields one per seat keyed
/// <c>id:&lt;seat&gt;</c> (so asymmetries show). <paramref name="only"/>, when set, restricts to those
/// metric ids (BalanceOptions.OnlyMetrics).</summary>
internal static class MetricCollectors
{
    public static ImmutableArray<ICollector> Build(CompiledGame game, ImmutableArray<string>? only)
    {
        var builder = ImmutableArray.CreateBuilder<ICollector>();
        foreach (var metric in game.Def.Checks.Metrics)
        {
            if (only is { } ids && !ids.Contains(metric.Id))
            {
                continue;
            }

            if (metric.Per == MetricPer.Seat)
            {
                foreach (var seat in game.Seats)
                {
                    builder.Add(Make(game, metric, seat, $"{metric.Id}:{seat.Value}"));
                }
            }
            else
            {
                builder.Add(Make(game, metric, null, metric.Id));
            }
        }

        return builder.ToImmutable();
    }

    private static ICollector Make(CompiledGame game, Metric metric, PlayerId? seat, string id) => metric.Kind switch
    {
        MetricKind.Tally => new TallyCollector(id, game, metric, seat),
        MetricKind.Gauge => new GaugeCollector(id, game, metric, seat),
        MetricKind.Event => new EventCollector(id, game, metric.On!, RetypeWhere(metric.Where, game.Def, metric.On!), seat),
        _ => throw new NotSupportedException($"Unknown metric kind '{metric.Kind}'."),
    };

    /// <summary>Resolves a <c>where</c> filter against the event's declared field types, which the
    /// definition parser leaves ambiguous: a bare string on a <c>player</c>/<c>zone</c>/<c>entity</c>
    /// field is stored as literal text (see <c>FieldMatch</c>), so <c>{ player: "$you" }</c> would
    /// otherwise compare the event's seat id to the literal "$you". Converting it to the matching
    /// reference lets the engine's own matcher resolve <c>$you</c> to the seat — the "resolved against
    /// that declared type" the schema intends. Engine events have no declared schema here, so their
    /// filters are matched as written.</summary>
    private static EventFilter? RetypeWhere(EventFilter? where, GameDefinition def, string on)
    {
        if (where is null || !def.Events.TryGetValue(on, out var eventDef))
        {
            return where;
        }

        var builder = ImmutableSortedDictionary.CreateBuilder<string, FieldMatch>(StringComparer.Ordinal);
        foreach (var (field, match) in where.Fields)
        {
            builder[field] = match.Text is { } text && eventDef.Fields.TryGetValue(field, out var type)
                ? type switch
                {
                    FieldType.Player => new FieldMatch(new PlayerRef(text, null, null, null), null, null, null, null),
                    FieldType.Zone => new FieldMatch(null, null, new ZoneRef(text, null, null), null, null),
                    FieldType.Entity => new FieldMatch(null, new Target(text, null), null, null, null),
                    _ => match,
                }
                : match;
        }

        return new EventFilter(builder.ToImmutable());
    }
}
