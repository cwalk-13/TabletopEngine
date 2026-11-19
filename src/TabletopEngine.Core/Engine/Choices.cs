using System.Collections.Immutable;
using System.Globalization;
using TabletopEngine.Definitions;

namespace TabletopEngine.Core;

/// <summary>The pick loop's state for one step of a choice op, recomputed from the frame each time
/// so options always reflect the current state. docs/engine-design/03-op-reference.md, "Choice
/// ops".</summary>
internal readonly record struct ChoicePlan(
    ImmutableArray<string> Picked,     // the frame's picks that are still valid candidates
    ImmutableArray<string> Options,    // candidates available now, minus what the picks have used
    int Lo,
    int Hi,
    bool CanStop,
    bool CanSkip,
    PlayerId Who);

/// <summary>The pure half of the pick loop shared by <c>chooseEntity</c>, <c>chooseCounter</c>,
/// <c>chooseNumber</c> and the picking phase of <c>chooseBranch</c>: it computes candidates and
/// bounds, and the handler (in <see cref="Machine"/>) and <see cref="Legal.Options"/> both read it.</summary>
internal static class Choices
{
    public const string Done = "done";
    public const string Skip = "skip";
    public const string Yes = "yes";
    public const string No = "no";

    private static readonly ImmutableArray<string> Reserved = [Done, Skip, Yes, No];

    public static ImmutableArray<string> StripReserved(IEnumerable<string> picks) =>
        picks.Where(p => !Reserved.Contains(p)).ToImmutableArray();

    public static bool IsPickLoopOp(Effect effect) =>
        effect is ChooseEntity or ChooseCounter or ChooseNumber or ChooseBranch;

    /// <summary>The keys offered at an Ask: the live options, then `done` when the count is met and
    /// `skip` when a folded `may` is waiting on this frame.</summary>
    public static ImmutableArray<string> Offered(ChoicePlan plan)
    {
        var offered = ImmutableArray.CreateBuilder<string>(plan.Options.Length + 2);
        offered.AddRange(plan.Options);
        if (plan.CanStop)
        {
            offered.Add(Done);
        }

        if (plan.CanSkip)
        {
            offered.Add(Skip);
        }

        return offered.ToImmutable();
    }

    public static ChoicePlan Plan(CompiledGame game, GameState state, Frame frame)
    {
        var evaluator = new Evaluator(game, state);
        var env = EvalEnv.ForFrame(frame);
        var real = StripReserved(frame.Picks);

        return game.Nodes[frame.Node].Effect switch
        {
            ChooseEntity ce => PlanEntity(evaluator, env, frame, ce, real),
            ChooseNumber cn => PlanNumber(evaluator, env, frame, cn, real),
            ChooseCounter cc => PlanCounter(game, evaluator, env, frame, cc, real),
            ChooseBranch cb => PlanBranch(evaluator, env, frame, cb, real),
            var other => throw new InvalidOperationException($"'{other.GetType().Name}' is not a pick-loop op."),
        };
    }

    private static ChoicePlan PlanEntity(Evaluator evaluator, EvalEnv env, Frame frame, ChooseEntity ce, ImmutableArray<string> real)
    {
        var candidates = evaluator.ResolveTarget(env, ce.From).Select(EntityIdFormat.Format).ToImmutableArray();
        var picked = real.Where(candidates.Contains).ToImmutableArray();
        var options = candidates.Where(c => !picked.Contains(c)).ToImmutableArray();        // each entity at most once
        var (lo, hi) = Bounds(evaluator, env, ce.Min, ce.Max);
        return Build(frame, picked, options, lo, hi, Who(evaluator, env, frame, ce.Who));
    }

    private static ChoicePlan PlanNumber(Evaluator evaluator, EvalEnv env, Frame frame, ChooseNumber cn, ImmutableArray<string> real)
    {
        var lo = evaluator.Eval(env, cn.Min);
        var hi = evaluator.Eval(env, cn.Max);
        var candidates = Range(lo, hi);
        var picked = real.Where(candidates.Contains).ToImmutableArray();
        var options = candidates.Where(c => !picked.Contains(c)).ToImmutableArray();
        return Build(frame, picked, options, 1, 1, Who(evaluator, env, frame, cn.Who));   // exactly one value
    }

    private static ChoicePlan PlanCounter(CompiledGame game, Evaluator evaluator, EvalEnv env, Frame frame, ChooseCounter cc, ImmutableArray<string> real)
    {
        var ids = cc.From.Group is { } group
            ? (game.Def.CounterGroups.TryGetValue(group, out var grouped) ? grouped : ImmutableArray<string>.Empty)
            : cc.From.Ids;
        var holder = cc.HeldBy is { } heldBy ? evaluator.ResolveHolder(env, heldBy) : null;

        var picked = real.Where(ids.Contains).ToImmutableArray();                           // a counter id may repeat
        var options = ids.Where(id => CanPickMore(cc, id, picked, holder, evaluator)).ToImmutableArray();
        var (lo, hi) = Bounds(evaluator, env, cc.Min, cc.Max);
        return Build(frame, picked, options, lo, hi, Who(evaluator, env, frame, cc.Who));
    }

    private static bool CanPickMore(ChooseCounter cc, string id, ImmutableArray<string> picked, Holder? holder, Evaluator evaluator)
    {
        var already = picked.Count(p => p == id);
        if (cc.Distinct)
        {
            return already < 1;
        }

        if (holder is not null)
        {
            return already < evaluator.ReadCounter(holder, id);
        }

        return true;
    }

    private static ChoicePlan PlanBranch(Evaluator evaluator, EvalEnv env, Frame frame, ChooseBranch cb, ImmutableArray<string> real)
    {
        var allIds = cb.Options.Select(b => b.Id).ToImmutableArray();
        var available = cb.Options.Where(b => b.Require is null || evaluator.Holds(env, b.Require)).Select(b => b.Id).ToImmutableArray();
        var picked = real.Where(allIds.Contains).ToImmutableArray();
        var options = available.Where(id => !picked.Contains(id)).ToImmutableArray();
        var (lo, hi) = Bounds(evaluator, env, cb.Min, cb.Max);
        return Build(frame, picked, options, lo, hi, Who(evaluator, env, frame, cb.Who));
    }

    private static ChoicePlan Build(Frame frame, ImmutableArray<string> picked, ImmutableArray<string> options, int lo, int hi, PlayerId who)
    {
        var canStop = picked.Length >= lo;
        var canSkip = frame.Skippable && picked.Length == 0 && lo >= 1;
        return new ChoicePlan(picked, options, lo, hi, canStop, canSkip, who);
    }

    private static (int Lo, int Hi) Bounds(Evaluator evaluator, EvalEnv env, Expr? min, Expr? max)
    {
        var lo = min is { } m ? evaluator.Eval(env, m) : 1;      // Shared rules: min and max default to 1
        var hi = max is { } x ? evaluator.Eval(env, x) : 1;
        return (lo, hi);
    }

    private static PlayerId Who(Evaluator evaluator, EvalEnv env, Frame frame, PlayerRef? who) =>
        who is { } w
            ? evaluator.ResolvePlayer(env, w) ?? frame.You ?? throw new InvalidOperationException("A choice's 'who' did not resolve.")
            : frame.You ?? throw new InvalidOperationException("A choice has no $you to ask.");

    /// <summary>What a chooser-order forEach offers now: the still-unprocessed elements, and whether
    /// `done` is available (only when an explicit `min` has been reached; the default is "all of
    /// them", which never stops early). The handler and <see cref="Legal.Options"/> both read it.</summary>
    public static (ImmutableArray<string> Remaining, bool CanStop) ForEachOffer(CompiledGame game, GameState state, Frame frame)
    {
        var forEach = (ForEach)game.Nodes[frame.Node].Effect;
        var evaluator = new Evaluator(game, state);
        var env = EvalEnv.ForFrame(frame);
        var processed = StripReserved(frame.Picks);
        var remaining = IterableKeys(game, state, env, forEach.Over).Where(k => !processed.Contains(k)).ToImmutableArray();
        var completed = frame.Pc / 2;
        var canStop = forEach.Min is { } min && completed >= evaluator.Eval(env, min);
        return (remaining, canStop);
    }

    public static ImmutableArray<string> IterableKeys(CompiledGame game, GameState state, EvalEnv env, Iterable over)
    {
        if (over.Players)
        {
            return game.Seats.Select(seat => seat.Value).ToImmutableArray();
        }

        if (over.Counters is { } group)
        {
            return game.Def.CounterGroups.TryGetValue(group, out var ids) ? ids : ImmutableArray<string>.Empty;
        }

        if (over.Entities is { } target)
        {
            return new Evaluator(game, state).ResolveTarget(env, target).Select(EntityIdFormat.Format).ToImmutableArray();
        }

        return ImmutableArray<string>.Empty;
    }

    private static ImmutableArray<string> Range(int lo, int hi)
    {
        if (hi < lo)
        {
            return ImmutableArray<string>.Empty;
        }

        var keys = ImmutableArray.CreateBuilder<string>(hi - lo + 1);
        for (var n = lo; n <= hi; n++)
        {
            keys.Add(n.ToString(CultureInfo.InvariantCulture));
        }

        return keys.ToImmutable();
    }
}
