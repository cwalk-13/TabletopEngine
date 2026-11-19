using System.Collections.Immutable;
using System.Globalization;
using TabletopEngine.Definitions;

namespace TabletopEngine.Core;

/// <summary>One cost modifier available during a payment: its carrying entity (<c>$this</c>), the
/// ability, the node id of its <c>onUse</c> effect (or null) and the stable option key
/// <c>&lt;abilityId&gt;@&lt;entityId&gt;</c>. docs/engine-design/03-op-reference.md,
/// "Which modifiers are considered".</summary>
internal sealed record ModifierInstance(EntityId Carrier, CostModifierAbility Ability, int? OnUseNode, string Key);

/// <summary>One give-up slot to fill while paying: the candidate set, where the surrendered entity
/// goes, an optional host to attach it beneath, and the scope the three are resolved in (the cost's
/// slots resolve in the pay env; a modifier's price slots in that modifier's env).</summary>
internal sealed record GiveUpSlot(Target From, ZoneRef To, EntityRef? Under, EvalEnv Env);

/// <summary>Everything a <c>pay</c> op or <c>canPay</c> test is resolved against: the entity being
/// paid for (<c>$card</c>), the payer (<c>$you</c>), the cost, an optional discount, the modifiers in
/// consideration order, and the two scopes used while planning. docs/engine-design/03-op-reference.md,
/// "pay".</summary>
internal sealed record PayContext(
    EntityId? Card,
    PlayerId Payer,
    Cost Cost,
    Discount? Discount,
    ImmutableArray<ModifierInstance> Available,
    EvalEnv PayEnv,                                       // You = payer, $card bound, the pay frame's vars
    ImmutableSortedDictionary<string, Value> CardVars);   // { card: <paid-for> } or empty, for modifier / onUse scopes

/// <summary>The payment solver: pure, read-only, shared by the <c>pay</c> handler (planning stages
/// and option lists), <see cref="Legal.Options"/> and the <c>canPay</c> condition. It never changes
/// state; the handler in <see cref="Machine"/> commits. docs/engine-design/03-op-reference.md,
/// "pay" — "Which modifiers are considered", "What a plan is", "Reachable vectors", "Solver".</summary>
internal sealed class CostSolver(CompiledGame game, GameState state)
{
    public const string ModifierPrefix = "m:";
    public const string VectorPrefix = "v:";
    public const string GiveUpPrefix = "g:";
    public const string FreeVector = "free";

    private static readonly ImmutableSortedDictionary<string, int> EmptyVector =
        ImmutableSortedDictionary.Create<string, int>(StringComparer.Ordinal);

    private readonly CompiledGame _game = game;
    private readonly GameState _state = state;
    private readonly Evaluator _evaluator = new(game, state);

    // ---- Context construction ------------------------------------------------------------

    /// <summary>Builds the context for a <c>pay</c> op stepping on <paramref name="frame"/>. Returns
    /// null when there is nothing to pay for (a <c>for</c> that resolves to no entity, or no cost
    /// source at all): the handler then fails, since a payment with no plan cannot commit.</summary>
    public PayContext? BuildFromPay(Pay pay, Frame frame)
    {
        var frameEnv = EvalEnv.ForFrame(frame);
        var payer = pay.Payer is { } payerRef
            ? _evaluator.ResolvePlayer(frameEnv, payerRef) ?? frame.You
            : frame.You;
        if (payer is not { } who)
        {
            return null;
        }

        EntityId? card;
        Cost cost;
        if (pay.Cost is { } explicitCost)
        {
            card = pay.For is { } forRef ? _evaluator.ResolveEntity(frameEnv, forRef) : null;
            cost = explicitCost;
        }
        else if (pay.For is { } forRef)
        {
            card = _evaluator.ResolveEntity(frameEnv, forRef);
            if (card is not { } cardId || !_state.Entities.TryGetValue(cardId, out var instance))
            {
                return null;                              // paying for nothing: no feasible plan
            }

            cost = _game.Entities.TryGetValue(instance.Def, out var def) && def.Cost is { } c
                ? c
                : new Cost(EmptyVector, ImmutableArray<GiveUp>.Empty);
        }
        else
        {
            return null;                                  // a pay with neither 'for' nor 'cost'
        }

        var cardVars = CardVars(card);
        var payEnv = frameEnv with { You = who, Vars = Inject(frameEnv.Vars, card) };
        return BuildContext(card, who, cost, pay.Discount, payEnv, cardVars);
    }

    /// <summary>Builds the context for a <c>canPay</c> condition evaluated in <paramref name="env"/>.
    /// Returns null when <c>for</c> resolves to no entity (canPay is then false).</summary>
    public PayContext? BuildFromCanPay(EvalEnv env, CanPayCond cond)
    {
        var payer = cond.Payer is { } payerRef ? _evaluator.ResolvePlayer(env, payerRef) ?? env.You : env.You;
        if (payer is not { } who)
        {
            return null;
        }

        var card = _evaluator.ResolveEntity(env, cond.For);
        if (card is not { } cardId || !_state.Entities.TryGetValue(cardId, out var instance))
        {
            return null;
        }

        var cost = _game.Entities.TryGetValue(instance.Def, out var def) && def.Cost is { } c
            ? c
            : new Cost(EmptyVector, ImmutableArray<GiveUp>.Empty);
        var payEnv = env with { You = who, Vars = Inject(env.Vars, card) };
        return BuildContext(card, who, cost, cond.Discount, payEnv, CardVars(card));
    }

    private PayContext BuildContext(
        EntityId? card,
        PlayerId payer,
        Cost cost,
        Discount? discount,
        EvalEnv payEnv,
        ImmutableSortedDictionary<string, Value> cardVars)
    {
        var available = GatherModifiers(card, payer, cardVars);
        return new PayContext(card, payer, cost, discount, available, payEnv, cardVars);
    }

    private static ImmutableSortedDictionary<string, Value> CardVars(EntityId? card) =>
        card is { } id
            ? EvalEnv.EmptyVars.SetItem("card", new Value(ValueKind.Entities, 0, null, [id], null))
            : EvalEnv.EmptyVars;

    private static ImmutableSortedDictionary<string, Value> Inject(ImmutableSortedDictionary<string, Value> vars, EntityId? card) =>
        card is { } id ? vars.SetItem("card", new Value(ValueKind.Entities, 0, null, [id], null)) : vars;

    /// <summary>The scope a modifier's <c>require</c>, <c>price</c>, give-ups and <c>onUse</c> run in:
    /// <c>$this</c> is the carrier, <c>$you</c> is the payer, <c>$card</c> is the entity being paid
    /// for. docs/engine-design/03-op-reference.md, "Which modifiers are considered".</summary>
    public EvalEnv ModEnv(PayContext ctx, ModifierInstance mod) =>
        new(ctx.Payer, mod.Carrier, null, ctx.CardVars);

    // ---- Gathering modifiers in consideration order --------------------------------------

    private ImmutableArray<ModifierInstance> GatherModifiers(EntityId? card, PlayerId payer, ImmutableSortedDictionary<string, Value> cardVars)
    {
        var result = ImmutableArray.CreateBuilder<ModifierInstance>();
        var seen = ImmutableSortedSet<string>.Empty;      // dedupe by option key (carrier + ability id)

        void Consider(EntityId carrier, string defId, CostModifierAbility cm)
        {
            var key = $"{cm.Id}@{EntityIdFormat.Format(carrier)}";
            if (seen.Contains(key))
            {
                return;
            }

            var inst = new ModifierInstance(carrier, cm, OnUseNodeFor(defId, cm.Id), key);
            if (Passes(inst, card, payer, cardVars))
            {
                seen = seen.Add(key);
                result.Add(inst);
            }
        }

        // 1. Modifiers on entities in active zones the payer controls: zone-definition order, then
        //    zone (contents) order, then ability order.
        foreach (var zoneDef in _game.Def.Zones)
        {
            if (!zoneDef.Active)
            {
                continue;
            }

            foreach (var zone in ControlledConcreteZones(zoneDef, payer))
            {
                foreach (var entity in _evaluator.EntitiesInZone(zone))
                {
                    if (!_state.Entities.TryGetValue(entity, out var instance) ||
                        !_game.Entities.TryGetValue(instance.Def, out var def))
                    {
                        continue;
                    }

                    foreach (var ability in def.Abilities)
                    {
                        if (ability is CostModifierAbility cm)
                        {
                            Consider(entity, instance.Def, cm);
                        }
                    }
                }
            }
        }

        // 2. Modifiers on the definition of the entity being paid for (an alternative cost printed
        //    on the card itself); its carrier is the card.
        if (card is { } cardId && _state.Entities.TryGetValue(cardId, out var cardInstance) &&
            _game.Entities.TryGetValue(cardInstance.Def, out var cardDef))
        {
            foreach (var ability in cardDef.Abilities)
            {
                if (ability is CostModifierAbility cm)
                {
                    Consider(cardId, cardInstance.Def, cm);
                }
            }
        }

        return result.ToImmutable();
    }

    private IEnumerable<ZoneId> ControlledConcreteZones(ZoneDef zoneDef, PlayerId payer)
    {
        if (zoneDef.Per == ZoneOwnership.Player)
        {
            yield return new ZoneId($"{zoneDef.Id}:{payer.Value}");   // only the payer's own copy
        }
        else
        {
            yield return new ZoneId(zoneDef.Id);                      // a shared active zone is controlled by everyone
        }
    }

    private int? OnUseNodeFor(string defId, string modifierId) =>
        _game.ModifierOnUseNode.TryGetValue($"{defId}/{modifierId}", out var node) ? node : null;

    /// <summary>Whether a modifier is available at all: its <c>appliesTo</c> matches the paid-for
    /// entity, its <c>require</c> holds, and its price's counter charges can each be met by their
    /// holder. Give-up feasibility is left to <see cref="Feasible"/>.</summary>
    private bool Passes(ModifierInstance mod, EntityId? card, PlayerId payer, ImmutableSortedDictionary<string, Value> cardVars)
    {
        var env = new EvalEnv(payer, mod.Carrier, null, cardVars);

        if (mod.Ability.AppliesTo is { } appliesTo)
        {
            if (card is not { } cardId || !_evaluator.ResolveTarget(env, appliesTo).Contains(cardId))
            {
                return false;
            }
        }

        if (mod.Ability.Require is { } require && !_evaluator.Holds(env, require))
        {
            return false;
        }

        if (mod.Ability.Price is { } price)
        {
            foreach (var charge in price.Counters)
            {
                var holder = _evaluator.ResolveHolder(env, charge.From);
                if (holder is null || Spendable(holder, charge.Counter) < charge.Amount)
                {
                    return false;
                }
            }
        }

        return true;
    }

    // ---- CanPay and feasibility ----------------------------------------------------------

    public bool CanPay(PayContext ctx) => CanCompleteFrom(ctx, ImmutableArray<ModifierInstance>.Empty);

    /// <summary>Whether some superset of <paramref name="m"/> (adding only available modifiers, under
    /// rules 1 and 2) is feasible: the search behind <c>CanPay</c> and the stage-0 option filter.</summary>
    public bool CanCompleteFrom(PayContext ctx, ImmutableArray<ModifierInstance> m)
    {
        if (Feasible(ctx, m))
        {
            return true;
        }

        foreach (var mod in ctx.Available)
        {
            if (!InSet(m, mod) && ValidToAdd(ctx, m, mod) && CanCompleteFrom(ctx, m.Add(mod)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The five feasibility rules of "What a plan is".</summary>
    public bool Feasible(PayContext ctx, ImmutableArray<ModifierInstance> m)
    {
        // Rule 1: at most one modifier per group; none from a discounted group.
        var groups = ImmutableSortedSet<string>.Empty;
        foreach (var mod in m)
        {
            if (mod.Ability.Group is { } g)
            {
                if (groups.Contains(g) || (ctx.Discount?.Group is { } dg && dg == g))
                {
                    return false;
                }

                groups = groups.Add(g);
            }
        }

        // Rule 2: at most one replace, and if present it is the only modifier.
        var replaceCount = m.Count(mod => mod.Ability.Change is ReplaceCost);
        if (replaceCount > 1 || (replaceCount == 1 && m.Length > 1))
        {
            return false;
        }

        // Rule 3: some reachable vector the payer can afford (its own spend plus payer-named charges).
        var payerCharge = PayerCharge(ctx, m);
        var affordable = false;
        foreach (var v in MinimalReachable(ctx, m))
        {
            if (Affordable(ctx, v, payerCharge))
            {
                affordable = true;
                break;
            }
        }

        if (!affordable)
        {
            return false;
        }

        // Rule 4: every price charge not naming the payer is met by its holder.
        if (!NonPayerChargesMeetable(ctx, m))
        {
            return false;
        }

        // Rule 5: every give-up slot can be filled with a distinct eligible entity.
        return AssignGiveUps(ctx, GiveUpSlots(ctx, m), 0, ImmutableArray<EntityId>.Empty);
    }

    private bool ValidToAdd(PayContext ctx, ImmutableArray<ModifierInstance> m, ModifierInstance mod)
    {
        if (mod.Ability.Change is ReplaceCost)
        {
            return m.IsEmpty;                             // a replace stands alone
        }

        if (m.Any(x => x.Ability.Change is ReplaceCost))
        {
            return false;
        }

        if (mod.Ability.Group is { } g)
        {
            if (ctx.Discount?.Group is { } dg && dg == g)
            {
                return false;
            }

            if (m.Any(x => x.Ability.Group == g))
            {
                return false;
            }
        }

        return true;
    }

    private static bool InSet(ImmutableArray<ModifierInstance> m, ModifierInstance mod) =>
        m.Any(x => x.Key == mod.Key);

    // ---- Reachable vectors ---------------------------------------------------------------

    /// <summary>The minimal reachable counter vectors for <paramref name="m"/>: start from the cost
    /// (or a replace's cost), apply fixed reductions, remove up to A units, swap up to S, then keep
    /// only the Pareto-minimal results. docs/engine-design/03-op-reference.md, "Reachable vectors".</summary>
    public ImmutableArray<ImmutableSortedDictionary<string, int>> MinimalReachable(PayContext ctx, ImmutableArray<ModifierInstance> m)
    {
        var raw = ReachableRaw(ctx, m);
        var minimal = ImmutableArray.CreateBuilder<ImmutableSortedDictionary<string, int>>();
        foreach (var v in raw)
        {
            if (!raw.Any(w => !ReferenceEquals(w, v) && CanonKey(w) != CanonKey(v) && Dominates(w, v)))
            {
                minimal.Add(v);
            }
        }

        return minimal.ToImmutable();
    }

    private List<ImmutableSortedDictionary<string, int>> ReachableRaw(PayContext ctx, ImmutableArray<ModifierInstance> m)
    {
        var replace = m.FirstOrDefault(mod => mod.Ability.Change is ReplaceCost);
        ImmutableSortedDictionary<string, int> baseVec;
        var anyReduce = 0;
        var swapGroups = new List<string>();

        if (replace is { Ability.Change: ReplaceCost rc })
        {
            baseVec = Normalize(rc.With.Counters);        // the replace cost; discount and other modifiers are ignored
        }
        else
        {
            baseVec = Normalize(ctx.Cost.Counters);
            var reductions = EmptyVector;
            foreach (var mod in m)
            {
                switch (mod.Ability.Change)
                {
                    case ReduceCost reduce:
                        foreach (var (counter, amount) in reduce.Counters)
                        {
                            reductions = reductions.SetItem(counter, Get(reductions, counter) + amount);
                        }

                        anyReduce += reduce.Any;
                        break;
                    case SubstituteCost substitute:
                        for (var i = 0; i < substitute.Count; i++)
                        {
                            swapGroups.Add(substitute.Group);
                        }

                        break;
                }
            }

            if (ctx.Discount is { } discount)
            {
                foreach (var (counter, expr) in discount.Counters)
                {
                    reductions = reductions.SetItem(counter, Get(reductions, counter) + _evaluator.Eval(ctx.PayEnv, expr));
                }

                anyReduce += discount.Any is { } anyExpr ? _evaluator.Eval(ctx.PayEnv, anyExpr) : 0;
            }

            foreach (var (counter, amount) in reductions)
            {
                baseVec = baseVec.SetItem(counter, Math.Max(0, Get(baseVec, counter) - amount));
            }

            baseVec = Normalize(baseVec);
        }

        var afterRemoval = EnumerateRemovals(baseVec, Math.Max(0, anyReduce));
        var result = new List<ImmutableSortedDictionary<string, int>>();
        var seen = new List<string>();
        foreach (var v in afterRemoval)
        {
            foreach (var w in EnumerateSwaps(v, swapGroups))
            {
                var key = CanonKey(w);
                if (!seen.Contains(key))
                {
                    seen.Add(key);
                    result.Add(w);
                }
            }
        }

        return result;
    }

    private static List<ImmutableSortedDictionary<string, int>> EnumerateRemovals(ImmutableSortedDictionary<string, int> baseVec, int a)
    {
        var all = new List<ImmutableSortedDictionary<string, int>> { baseVec };
        var seen = new List<string> { CanonKey(baseVec) };
        var frontier = new List<ImmutableSortedDictionary<string, int>> { baseVec };

        for (var step = 0; step < a; step++)
        {
            var next = new List<ImmutableSortedDictionary<string, int>>();
            foreach (var v in frontier)
            {
                foreach (var (counter, amount) in v)
                {
                    if (amount <= 0)
                    {
                        continue;
                    }

                    var reduced = Normalize(v.SetItem(counter, amount - 1));
                    var key = CanonKey(reduced);
                    if (!seen.Contains(key))
                    {
                        seen.Add(key);
                        all.Add(reduced);
                        next.Add(reduced);
                    }
                }
            }

            if (next.Count == 0)
            {
                break;
            }

            frontier = next;
        }

        return all;
    }

    private List<ImmutableSortedDictionary<string, int>> EnumerateSwaps(ImmutableSortedDictionary<string, int> vec, List<string> slots)
    {
        var results = new List<ImmutableSortedDictionary<string, int>> { vec };
        var seen = new List<string> { CanonKey(vec) };

        void Recurse(ImmutableSortedDictionary<string, int> v, int index)
        {
            if (index >= slots.Count)
            {
                return;
            }

            Recurse(v, index + 1);                        // skip this swap slot

            foreach (var member in CounterGroup(slots[index]))   // use it: one unit of some counter -> one of `member`
            {
                foreach (var (counter, amount) in v)
                {
                    if (amount <= 0 || counter == member)
                    {
                        continue;
                    }

                    var swapped = Normalize(v.SetItem(counter, amount - 1).SetItem(member, Get(v, member) + 1));
                    var key = CanonKey(swapped);
                    if (!seen.Contains(key))
                    {
                        seen.Add(key);
                        results.Add(swapped);
                    }

                    Recurse(swapped, index + 1);
                }
            }
        }

        Recurse(vec, 0);
        return results;
    }

    private ImmutableArray<string> CounterGroup(string group) =>
        _game.Def.CounterGroups.TryGetValue(group, out var ids) ? ids : ImmutableArray<string>.Empty;

    // ---- Affordability and price charges -------------------------------------------------

    private bool Affordable(PayContext ctx, ImmutableSortedDictionary<string, int> v, ImmutableSortedDictionary<string, int> payerCharge)
    {
        var payer = new PlayerHolder(ctx.Payer);
        foreach (var (counter, amount) in v)
        {
            if (Spendable(payer, counter) < amount + Get(payerCharge, counter))
            {
                return false;
            }
        }

        foreach (var (counter, amount) in payerCharge)
        {
            if (Spendable(payer, counter) < amount + Get(v, counter))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Per counter, how much the payer must spend on price charges that name the payer.</summary>
    public ImmutableSortedDictionary<string, int> PayerCharge(PayContext ctx, ImmutableArray<ModifierInstance> m)
    {
        var result = EmptyVector;
        foreach (var mod in m)
        {
            if (mod.Ability.Price is not { } price)
            {
                continue;
            }

            var env = ModEnv(ctx, mod);
            foreach (var charge in price.Counters)
            {
                if (_evaluator.ResolveHolder(env, charge.From) is PlayerHolder p && p.Player.Equals(ctx.Payer))
                {
                    result = result.SetItem(charge.Counter, Get(result, charge.Counter) + charge.Amount);
                }
            }
        }

        return result;
    }

    private bool NonPayerChargesMeetable(PayContext ctx, ImmutableArray<ModifierInstance> m)
    {
        // Aggregate each non-payer charge by holder and counter, then check each holder can afford it.
        var holders = new List<(Holder Holder, string Counter, int Amount)>();
        foreach (var mod in m)
        {
            if (mod.Ability.Price is not { } price)
            {
                continue;
            }

            var env = ModEnv(ctx, mod);
            foreach (var charge in price.Counters)
            {
                var holder = _evaluator.ResolveHolder(env, charge.From);
                if (holder is null)
                {
                    return false;
                }

                if (holder is PlayerHolder p && p.Player.Equals(ctx.Payer))
                {
                    continue;                             // payer charges are handled in Affordable
                }

                var index = holders.FindIndex(h => h.Holder.Equals(holder) && h.Counter == charge.Counter);
                if (index < 0)
                {
                    holders.Add((holder, charge.Counter, charge.Amount));
                }
                else
                {
                    holders[index] = (holder, charge.Counter, holders[index].Amount + charge.Amount);
                }
            }
        }

        foreach (var (holder, counter, amount) in holders)
        {
            if (Spendable(holder, counter) < amount)
            {
                return false;
            }
        }

        return true;
    }

    private int Spendable(Holder holder, string counter) =>
        _evaluator.ReadCounter(holder, counter) - _evaluator.CounterFloor(counter);

    // ---- Give-up slots -------------------------------------------------------------------

    /// <summary>Every give-up slot in commit order: the cost's, then each modifier's price slots in
    /// M order. A <c>count</c> of n expands to n separate one-entity slots. docs/engine-design/03-op-reference.md,
    /// "What a plan is", rule 5.</summary>
    public ImmutableArray<GiveUpSlot> GiveUpSlots(PayContext ctx, ImmutableArray<ModifierInstance> m)
    {
        var slots = ImmutableArray.CreateBuilder<GiveUpSlot>();

        void Add(GiveUp giveUp, EvalEnv env)
        {
            for (var i = 0; i < Math.Max(1, giveUp.Count); i++)
            {
                slots.Add(new GiveUpSlot(giveUp.From, giveUp.To, giveUp.Under, env));
            }
        }

        foreach (var giveUp in ctx.Cost.GiveUp)
        {
            Add(giveUp, ctx.PayEnv);
        }

        foreach (var mod in m)
        {
            if (mod.Ability.Price is { } price)
            {
                foreach (var giveUp in price.GiveUp)
                {
                    Add(giveUp, ModEnv(ctx, mod));
                }
            }
        }

        return slots.ToImmutable();
    }

    /// <summary>Backtracking assignment: each slot from <paramref name="index"/> onward gets a
    /// distinct eligible entity that is not already taken and not the entity being paid for.</summary>
    public bool AssignGiveUps(PayContext ctx, ImmutableArray<GiveUpSlot> slots, int index, ImmutableArray<EntityId> taken)
    {
        if (index >= slots.Length)
        {
            return true;
        }

        foreach (var entity in Eligible(ctx, slots[index]))
        {
            if (!taken.Contains(entity) && AssignGiveUps(ctx, slots, index + 1, taken.Add(entity)))
            {
                return true;
            }
        }

        return false;
    }

    private IEnumerable<EntityId> Eligible(PayContext ctx, GiveUpSlot slot) =>
        _evaluator.ResolveTarget(slot.Env, slot.From).Where(e => ctx.Card is not { } card || !e.Equals(card));

    // ---- Stage option lists (shared by the handler and Legal.Options) --------------------

    /// <summary>Stage 0 keys: each addable modifier whose addition still leaves a feasible plan,
    /// each prefixed <c>m:</c>.</summary>
    public ImmutableArray<string> ModifierOptions(PayContext ctx, ImmutableArray<ModifierInstance> m)
    {
        var options = ImmutableArray.CreateBuilder<string>();
        foreach (var mod in ctx.Available)
        {
            if (!InSet(m, mod) && ValidToAdd(ctx, m, mod) && CanCompleteFrom(ctx, m.Add(mod)))
            {
                options.Add(ModifierPrefix + mod.Key);
            }
        }

        return options.ToImmutable();
    }

    /// <summary>Stage 1 keys: the minimal reachable vectors the payer can afford, each prefixed
    /// <c>v:</c> (the empty vector is <c>v:free</c>).</summary>
    public ImmutableArray<string> VectorOptions(PayContext ctx, ImmutableArray<ModifierInstance> m)
    {
        var payerCharge = PayerCharge(ctx, m);
        var options = ImmutableArray.CreateBuilder<string>();
        foreach (var v in MinimalReachable(ctx, m))
        {
            if (Affordable(ctx, v, payerCharge))
            {
                options.Add(VectorPrefix + CanonKey(v));
            }
        }

        return options.ToImmutable();
    }

    /// <summary>Stage 2 keys for the next unfilled slot (index = <paramref name="taken"/>.Length):
    /// each eligible entity that leaves the remaining slots fillable, prefixed <c>g:</c>.</summary>
    public ImmutableArray<string> GiveUpOptions(PayContext ctx, ImmutableArray<ModifierInstance> m, ImmutableArray<EntityId> taken)
    {
        var slots = GiveUpSlots(ctx, m);
        var index = taken.Length;
        if (index >= slots.Length)
        {
            return ImmutableArray<string>.Empty;
        }

        var options = ImmutableArray.CreateBuilder<string>();
        foreach (var entity in Eligible(ctx, slots[index]))
        {
            if (!taken.Contains(entity) && AssignGiveUps(ctx, slots, index + 1, taken.Add(entity)))
            {
                options.Add(GiveUpPrefix + EntityIdFormat.Format(entity));
            }
        }

        return options.ToImmutable();
    }

    // ---- Resolving picks back to modifiers / vectors / entities --------------------------

    /// <summary>The modifiers chosen so far, resolved from the <c>m:</c> picks in pick order.
    /// Resolution is by key only (no <c>appliesTo</c>/<c>require</c>/price re-check), so the set is
    /// stable across the commit even as state changes.</summary>
    public ImmutableArray<ModifierInstance> ModifiersFrom(PayContext ctx, IEnumerable<string> picks)
    {
        var result = ImmutableArray.CreateBuilder<ModifierInstance>();
        foreach (var pick in picks)
        {
            if (pick.StartsWith(ModifierPrefix, StringComparison.Ordinal) &&
                ResolveModifierKey(ctx, pick[ModifierPrefix.Length..]) is { } mod)
            {
                result.Add(mod);
            }
        }

        return result.ToImmutable();
    }

    private ModifierInstance? ResolveModifierKey(PayContext ctx, string key)
    {
        foreach (var mod in ctx.Available)
        {
            if (mod.Key == key)
            {
                return mod;
            }
        }

        // The modifier left Available (its require/price now fails after the commit began); resolve
        // it structurally so its onUse still runs.
        var at = key.IndexOf('@', StringComparison.Ordinal);
        if (at < 0 || !EntityIdFormat.TryParse(key[(at + 1)..], out var carrier) ||
            !_state.Entities.TryGetValue(carrier, out var instance) ||
            !_game.Entities.TryGetValue(instance.Def, out var def))
        {
            return null;
        }

        var modifierId = key[..at];
        foreach (var ability in def.Abilities)
        {
            if (ability is CostModifierAbility cm && cm.Id == modifierId)
            {
                return new ModifierInstance(carrier, cm, OnUseNodeFor(instance.Def, cm.Id), key);
            }
        }

        return null;
    }

    public ImmutableSortedDictionary<string, int> VectorFrom(IEnumerable<string> picks)
    {
        foreach (var pick in picks)
        {
            if (pick.StartsWith(VectorPrefix, StringComparison.Ordinal))
            {
                return ParseVector(pick[VectorPrefix.Length..]);
            }
        }

        return EmptyVector;
    }

    public ImmutableArray<EntityId> GiveUpsFrom(IEnumerable<string> picks)
    {
        var result = ImmutableArray.CreateBuilder<EntityId>();
        foreach (var pick in picks)
        {
            if (pick.StartsWith(GiveUpPrefix, StringComparison.Ordinal) &&
                EntityIdFormat.TryParse(pick[GiveUpPrefix.Length..], out var id))
            {
                result.Add(id);
            }
        }

        return result.ToImmutable();
    }

    public bool ModifierStageDone(IEnumerable<string> picks) => picks.Any(p => p == Choices.Done);

    // ---- Vector arithmetic ---------------------------------------------------------------

    public static string CanonKey(ImmutableSortedDictionary<string, int> vector)
    {
        var parts = vector.Where(kv => kv.Value > 0)
            .OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => $"{kv.Key}={kv.Value.ToString(CultureInfo.InvariantCulture)}")
            .ToList();
        return parts.Count == 0 ? FreeVector : string.Join(",", parts);
    }

    public static ImmutableSortedDictionary<string, int> ParseVector(string key)
    {
        if (key == FreeVector || key.Length == 0)
        {
            return EmptyVector;
        }

        var builder = ImmutableSortedDictionary.CreateBuilder<string, int>(StringComparer.Ordinal);
        foreach (var term in key.Split(','))
        {
            var eq = term.IndexOf('=', StringComparison.Ordinal);
            if (eq > 0 && int.TryParse(term.AsSpan(eq + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var amount))
            {
                builder[term[..eq]] = amount;
            }
        }

        return builder.ToImmutable();
    }

    private static ImmutableSortedDictionary<string, int> Normalize(ImmutableSortedDictionary<string, int> vector)
    {
        var builder = ImmutableSortedDictionary.CreateBuilder<string, int>(StringComparer.Ordinal);
        foreach (var (counter, amount) in vector)
        {
            if (amount > 0)
            {
                builder[counter] = amount;
            }
        }

        return builder.ToImmutable();
    }

    private static bool Dominates(ImmutableSortedDictionary<string, int> w, ImmutableSortedDictionary<string, int> v)
    {
        // w <= v in every counter (w is no larger than v anywhere).
        foreach (var (counter, amount) in w)
        {
            if (amount > Get(v, counter))
            {
                return false;
            }
        }

        return true;
    }

    private static int Get(ImmutableSortedDictionary<string, int> vector, string counter) =>
        vector.TryGetValue(counter, out var value) ? value : 0;
}
