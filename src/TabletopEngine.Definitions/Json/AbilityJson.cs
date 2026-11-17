using System.Collections.Immutable;
using System.Text.Json.Nodes;
using static TabletopEngine.Definitions.Json.JsonReading;
using static TabletopEngine.Definitions.Json.JsonWriting;

namespace TabletopEngine.Definitions.Json;

/// <summary>Ability (keyed on "type") and the cost model it carries for costModifier
/// abilities and the pay op. docs/engine-design/04-definition-schema.md, "Ability, by type"
/// and "Cost, Price and change".</summary>
internal static class AbilityJson
{
    public static Ability ReadAbility(JsonNode? node, string path, ParseContext ctx)
    {
        var obj = AsObject(node, path, ctx);
        var type = GetRequiredString(obj, "type", path, ctx);
        return type switch
        {
            "named" => new NamedAbility(GetRequiredString(obj, "name", path, ctx), ReadEffect(obj, "effect", path, ctx)),
            "trigger" => new TriggerAbility(
                GetRequiredString(obj, "on", path, ctx),
                GetOptionalRef(obj, "where", path, ctx, EventFilterJson.ReadEventFilter),
                GetOptionalRef(obj, "if", path, ctx, ConditionJson.ReadCondition),
                ReadEffect(obj, "effect", path, ctx)),
            "costModifier" => new CostModifierAbility(
                GetRequiredString(obj, "id", path, ctx),
                GetOptionalRef(obj, "change", path, ctx, ReadCostChange) ?? new ReduceCost(EmptyMap<int>(), 0),
                GetOptionalString(obj, "group"),
                GetOptionalRef(obj, "appliesTo", path, ctx, ReferenceJson.ReadTarget),
                GetOptionalRef(obj, "require", path, ctx, ConditionJson.ReadCondition),
                GetOptionalRef(obj, "price", path, ctx, ReadPrice),
                GetOptionalRef(obj, "onUse", path, ctx, EffectJson.ReadEffect)),
            "action" => new ActionAbility(GetOptionalRef(obj, "action", path, ctx, ReadActionDef) ?? ReadActionDef(null, $"{path}/action", ctx)),
            _ => Placeholder(path, ctx, type),
        };
    }

    private static Ability Placeholder(string path, ParseContext ctx, string type)
    {
        ctx.Error("structure.unknownAbilityType", path, $"'{type}' is not a known ability type at '{path}'.");
        return new NamedAbility("", new Seq(ImmutableArray<Effect>.Empty));
    }

    private static Effect ReadEffect(JsonObject obj, string key, string path, ParseContext ctx) =>
        GetOptionalRef(obj, key, path, ctx, EffectJson.ReadEffect) ?? new Seq(ImmutableArray<Effect>.Empty);

    /// <summary>An action object: a top-level "actions" array entry, or one nested in an
    /// "action" ability. docs/engine-design/04-definition-schema.md, "actions (array)".</summary>
    public static ActionDef ReadActionDef(JsonNode? node, string path, ParseContext ctx)
    {
        var obj = AsObject(node, path, ctx);
        CheckUnknownKeys(obj, path, ctx, "id", "slot", "params", "require", "effect");
        return new ActionDef(
            GetRequiredString(obj, "id", path, ctx),
            ReadEnum(obj, "slot", path, ctx, ActionSlot.Main),
            GetStringMap(obj, "params", path, ctx, ReferenceJson.ReadTarget),
            GetOptionalRef(obj, "require", path, ctx, ConditionJson.ReadCondition),
            ReadEffect(obj, "effect", path, ctx));
    }

    public static JsonObject WriteAbility(Ability ability) => ability switch
    {
        NamedAbility n => new JsonObject { ["type"] = "named", ["name"] = n.Name, ["effect"] = EffectJson.WriteEffect(n.Effect) },
        TriggerAbility t => WriteTriggerAbility(t),
        CostModifierAbility c => WriteCostModifierAbility(c),
        ActionAbility a => new JsonObject { ["type"] = "action", ["action"] = WriteActionDef(a.Action) },
        _ => throw new NotSupportedException($"Unknown Ability type '{ability.GetType()}'."),
    };

    private static JsonObject WriteTriggerAbility(TriggerAbility t)
    {
        var obj = new JsonObject { ["type"] = "trigger", ["on"] = t.On };
        if (t.Where is { } where)
        {
            obj["where"] = EventFilterJson.WriteEventFilter(where);
        }

        if (t.If is { } ifCond)
        {
            obj["if"] = ConditionJson.WriteCondition(ifCond);
        }

        obj["effect"] = EffectJson.WriteEffect(t.Effect);
        return obj;
    }

    private static JsonObject WriteCostModifierAbility(CostModifierAbility c)
    {
        var obj = new JsonObject { ["type"] = "costModifier", ["id"] = c.Id, ["change"] = WriteCostChange(c.Change) };
        if (c.Group is { } group)
        {
            obj["group"] = group;
        }

        if (c.AppliesTo is { } appliesTo)
        {
            obj["appliesTo"] = ReferenceJson.WriteTarget(appliesTo);
        }

        if (c.Require is { } require)
        {
            obj["require"] = ConditionJson.WriteCondition(require);
        }

        if (c.Price is { } price)
        {
            obj["price"] = WritePrice(price);
        }

        if (c.OnUse is { } onUse)
        {
            obj["onUse"] = EffectJson.WriteEffect(onUse);
        }

        return obj;
    }

    public static JsonObject WriteActionDef(ActionDef a)
    {
        var obj = new JsonObject { ["id"] = a.Id, ["slot"] = EnumToJson(a.Slot) };
        if (!a.Params.IsEmpty)
        {
            obj["params"] = WriteStringMap(a.Params, ReferenceJson.WriteTarget);
        }

        if (a.Require is { } require)
        {
            obj["require"] = ConditionJson.WriteCondition(require);
        }

        obj["effect"] = EffectJson.WriteEffect(a.Effect);
        return obj;
    }

    public static CostChange ReadCostChange(JsonNode? node, string path, ParseContext ctx)
    {
        var obj = AsObject(node, path, ctx);
        var type = GetRequiredString(obj, "type", path, ctx);
        return type switch
        {
            "reduce" => new ReduceCost(GetStringMap(obj, "counters", path, ctx, AsInt), GetOptionalInt(obj, "any", 0, path, ctx)),
            "substitute" => new SubstituteCost(GetRequiredString(obj, "group", path, ctx), GetOptionalInt(obj, "count", 1, path, ctx)),
            "replace" => new ReplaceCost(GetOptionalRef(obj, "with", path, ctx, ReadCost) ?? new Cost(EmptyMap<int>(), [])),
            _ => UnknownCostChange(path, ctx, type),
        };
    }

    private static CostChange UnknownCostChange(string path, ParseContext ctx, string type)
    {
        ctx.Error("structure.unknownCostChangeType", path, $"'{type}' is not a known cost change type at '{path}'.");
        return new ReduceCost(EmptyMap<int>(), 0);
    }

    public static JsonObject WriteCostChange(CostChange change) => change switch
    {
        ReduceCost r => WriteReduceCost(r),
        SubstituteCost s => WriteSubstituteCost(s),
        ReplaceCost rp => new JsonObject { ["type"] = "replace", ["with"] = WriteCost(rp.With) },
        _ => throw new NotSupportedException($"Unknown CostChange type '{change.GetType()}'."),
    };

    private static JsonObject WriteReduceCost(ReduceCost r)
    {
        var obj = new JsonObject { ["type"] = "reduce" };
        if (!r.Counters.IsEmpty)
        {
            obj["counters"] = WriteIntMap(r.Counters);
        }

        if (r.Any != 0)
        {
            obj["any"] = r.Any;
        }

        return obj;
    }

    private static JsonObject WriteSubstituteCost(SubstituteCost s)
    {
        var obj = new JsonObject { ["type"] = "substitute", ["group"] = s.Group };
        if (s.Count != 1)
        {
            obj["count"] = s.Count;
        }

        return obj;
    }

    public static Cost ReadCost(JsonNode? node, string path, ParseContext ctx)
    {
        var obj = AsObject(node, path, ctx);
        CheckUnknownKeys(obj, path, ctx, "counters", "giveUp");
        return new Cost(GetStringMap(obj, "counters", path, ctx, AsInt), GetArray(obj, "giveUp", path, ctx, ReadGiveUp));
    }

    public static JsonObject WriteCost(Cost cost)
    {
        var obj = new JsonObject();
        if (!cost.Counters.IsEmpty)
        {
            obj["counters"] = WriteIntMap(cost.Counters);
        }

        if (!cost.GiveUp.IsDefaultOrEmpty)
        {
            obj["giveUp"] = WriteArray(cost.GiveUp, WriteGiveUp);
        }

        return obj;
    }

    public static GiveUp ReadGiveUp(JsonNode? node, string path, ParseContext ctx)
    {
        var obj = AsObject(node, path, ctx);
        CheckUnknownKeys(obj, path, ctx, "from", "to", "count", "under");
        return new GiveUp(
            GetOptionalRef(obj, "from", path, ctx, ReferenceJson.ReadTarget) ?? new Target("$error", null),
            GetOptionalRef(obj, "to", path, ctx, ReferenceJson.ReadZoneRef) ?? new ZoneRef("$error", null, null),
            GetOptionalInt(obj, "count", 1, path, ctx),
            GetOptionalRef(obj, "under", path, ctx, ReferenceJson.ReadEntityRef));
    }

    public static JsonObject WriteGiveUp(GiveUp g)
    {
        var obj = new JsonObject { ["from"] = ReferenceJson.WriteTarget(g.From), ["to"] = ReferenceJson.WriteZoneRef(g.To) };
        if (g.Count != 1)
        {
            obj["count"] = g.Count;
        }

        if (g.Under is { } under)
        {
            obj["under"] = ReferenceJson.WriteEntityRef(under);
        }

        return obj;
    }

    public static Price ReadPrice(JsonNode? node, string path, ParseContext ctx)
    {
        var obj = AsObject(node, path, ctx);
        CheckUnknownKeys(obj, path, ctx, "counters", "giveUp");
        return new Price(GetArray(obj, "counters", path, ctx, ReadCharge), GetArray(obj, "giveUp", path, ctx, ReadGiveUp));
    }

    public static JsonObject WritePrice(Price price)
    {
        var obj = new JsonObject();
        if (!price.Counters.IsDefaultOrEmpty)
        {
            obj["counters"] = WriteArray(price.Counters, WriteCharge);
        }

        if (!price.GiveUp.IsDefaultOrEmpty)
        {
            obj["giveUp"] = WriteArray(price.GiveUp, WriteGiveUp);
        }

        return obj;
    }

    public static Charge ReadCharge(JsonNode? node, string path, ParseContext ctx)
    {
        var obj = AsObject(node, path, ctx);
        CheckUnknownKeys(obj, path, ctx, "from", "counter", "amount");
        return new Charge(
            GetOptionalRef(obj, "from", path, ctx, ReferenceJson.ReadHolderRef) ?? new HolderRef("$error", null, null),
            GetRequiredString(obj, "counter", path, ctx),
            GetOptionalInt(obj, "amount", 1, path, ctx));
    }

    public static JsonObject WriteCharge(Charge c)
    {
        var obj = new JsonObject { ["from"] = ReferenceJson.WriteHolderRef(c.From), ["counter"] = c.Counter };
        if (c.Amount != 1)
        {
            obj["amount"] = c.Amount;
        }

        return obj;
    }
}
