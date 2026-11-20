using System.Collections.Immutable;
using System.Text.Json.Nodes;
using static TabletopEngine.Definitions.Json.JsonReading;
using static TabletopEngine.Definitions.Json.JsonWriting;

namespace TabletopEngine.Definitions.Json;

/// <summary>References, selectors, expressions, conditions and event filters are mutually
/// recursive (a selector can hold a condition, which holds an expression, which can hold an
/// entity reference, which can hold a selector), so they are read and written together.
/// docs/engine-design/02-types.md, Argument types.</summary>
internal static class ReferenceJson
{
    public static EntityRef ReadEntityRef(JsonNode? node, string path, ParseContext ctx)
    {
        if (node is JsonValue v && v.TryGetValue(out string? s) && s is not null)
        {
            return new EntityRef(s, null, null);
        }

        if (node is JsonObject obj)
        {
            if (obj.TryGetPropertyValue("hostOf", out var hostOfNode))
            {
                return new EntityRef(null, ReadEntityRef(hostOfNode, $"{path}/hostOf", ctx), null);
            }

            if (obj.TryGetPropertyValue("the", out var theNode))
            {
                return new EntityRef(null, null, SelectorJson.ReadSelector(theNode, $"{path}/the", ctx));
            }

            ctx.Error("structure.invalidEntityRef", path, $"Expected \"hostOf\" or \"the\" at '{path}'.");
            return new EntityRef("$error", null, null);
        }

        ctx.Error("structure.expectedEntityRef", path, $"Expected an entity reference at '{path}'.");
        return new EntityRef("$error", null, null);
    }

    public static JsonNode WriteEntityRef(EntityRef r) => r switch
    {
        { Var: { } v } => JsonValue.Create(v)!,
        { HostOf: { } h } => new JsonObject { ["hostOf"] = WriteEntityRef(h) },
        { The: { } t } => new JsonObject { ["the"] = SelectorJson.WriteSelector(t) },
        _ => JsonValue.Create("$error")!,
    };

    public static Target ReadTarget(JsonNode? node, string path, ParseContext ctx)
    {
        if (node is JsonValue v && v.TryGetValue(out string? s) && s is not null)
        {
            return new Target(s, null);
        }

        if (node is JsonObject)
        {
            return new Target(null, SelectorJson.ReadSelector(node, path, ctx));
        }

        ctx.Error("structure.expectedTarget", path, $"Expected a variable or a selector at '{path}'.");
        return new Target("$error", null);
    }

    public static JsonNode WriteTarget(Target t) => t switch
    {
        { Var: { } v } => JsonValue.Create(v)!,
        { Select: { } s } => SelectorJson.WriteSelector(s),
        _ => JsonValue.Create("$error")!,
    };

    public static PlayerRef ReadPlayerRef(JsonNode? node, string path, ParseContext ctx)
    {
        if (node is JsonValue v && v.TryGetValue(out string? s) && s is not null)
        {
            return new PlayerRef(s, null, null, null);
        }

        if (node is JsonObject obj)
        {
            if (obj.TryGetPropertyValue("ownerOf", out var ownerOfNode))
            {
                return new PlayerRef(null, ReadEntityRef(ownerOfNode, $"{path}/ownerOf", ctx), null, null);
            }

            if (obj.TryGetPropertyValue("zoneOwnerOf", out var zoneOwnerOfNode))
            {
                return new PlayerRef(null, null, ReadEntityRef(zoneOwnerOfNode, $"{path}/zoneOwnerOf", ctx), null);
            }

            if (obj.TryGetPropertyValue("opponentOf", out var opponentOfNode))
            {
                return new PlayerRef(null, null, null, ReadPlayerRef(opponentOfNode, $"{path}/opponentOf", ctx));
            }

            ctx.Error("structure.invalidPlayerRef", path, $"Expected \"ownerOf\", \"zoneOwnerOf\" or \"opponentOf\" at '{path}'.");
            return new PlayerRef("$error", null, null, null);
        }

        ctx.Error("structure.expectedPlayerRef", path, $"Expected a player reference at '{path}'.");
        return new PlayerRef("$error", null, null, null);
    }

    public static JsonNode WritePlayerRef(PlayerRef p) => p switch
    {
        { Name: { } n } => JsonValue.Create(n)!,
        { OwnerOf: { } o } => new JsonObject { ["ownerOf"] = WriteEntityRef(o) },
        { ZoneOwnerOf: { } z } => new JsonObject { ["zoneOwnerOf"] = WriteEntityRef(z) },
        { OpponentOf: { } op } => new JsonObject { ["opponentOf"] = WritePlayerRef(op) },
        _ => JsonValue.Create("$error")!,
    };

    public static ZoneRef ReadZoneRef(JsonNode? node, string path, ParseContext ctx)
    {
        if (node is JsonValue v && v.TryGetValue(out string? s) && s is not null)
        {
            return new ZoneRef(s, null, null);
        }

        if (node is JsonObject obj)
        {
            if (obj.TryGetPropertyValue("zoneOf", out var zoneOfNode))
            {
                return new ZoneRef(null, null, ReadEntityRef(zoneOfNode, $"{path}/zoneOf", ctx));
            }

            if (obj.TryGetPropertyValue("zone", out var zoneNode))
            {
                var of = GetOptionalRef(obj, "of", path, ctx, ReadPlayerRef);
                return new ZoneRef(AsString(zoneNode, $"{path}/zone", ctx), of, null);
            }

            ctx.Error("structure.invalidZoneRef", path, $"Expected \"zone\" or \"zoneOf\" at '{path}'.");
            return new ZoneRef("$error", null, null);
        }

        ctx.Error("structure.expectedZoneRef", path, $"Expected a zone reference at '{path}'.");
        return new ZoneRef("$error", null, null);
    }

    public static JsonNode WriteZoneRef(ZoneRef z) => z switch
    {
        { ZoneOf: { } zo } => new JsonObject { ["zoneOf"] = WriteEntityRef(zo) },
        { Zone: { } zone, Of: { } of } => new JsonObject { ["zone"] = zone, ["of"] = WritePlayerRef(of) },
        { Zone: { } zone } => JsonValue.Create(zone)!,
        _ => JsonValue.Create("$error")!,
    };

    public static HolderRef ReadHolderRef(JsonNode? node, string path, ParseContext ctx)
    {
        if (node is JsonValue v && v.TryGetValue(out string? s) && s is not null)
        {
            return new HolderRef(s, null, null);
        }

        if (node is JsonObject obj)
        {
            if (obj.TryGetPropertyValue("player", out var playerNode))
            {
                return new HolderRef(null, ReadPlayerRef(playerNode, $"{path}/player", ctx), null);
            }

            if (obj.TryGetPropertyValue("entity", out var entityNode))
            {
                return new HolderRef(null, null, ReadEntityRef(entityNode, $"{path}/entity", ctx));
            }

            ctx.Error("structure.invalidHolderRef", path, $"Expected \"player\" or \"entity\" at '{path}'.");
            return new HolderRef("$error", null, null);
        }

        ctx.Error("structure.expectedHolderRef", path, $"Expected a holder reference at '{path}'.");
        return new HolderRef("$error", null, null);
    }

    public static JsonNode WriteHolderRef(HolderRef h) => h switch
    {
        { Name: { } n } => JsonValue.Create(n)!,
        { Player: { } p } => new JsonObject { ["player"] = WritePlayerRef(p) },
        { Entity: { } e } => new JsonObject { ["entity"] = WriteEntityRef(e) },
        _ => JsonValue.Create("$error")!,
    };

    public static CounterRef ReadCounterRef(JsonNode? node, string path, ParseContext ctx)
    {
        var s = AsString(node, path, ctx);
        return s.StartsWith('$') ? new CounterRef(null, s) : new CounterRef(s, null);
    }

    public static JsonNode WriteCounterRef(CounterRef c) => JsonValue.Create(c.Var ?? c.Id ?? "$error")!;

    public static PropValue ReadPropValue(JsonNode? node, string path, ParseContext ctx)
    {
        if (node is JsonValue v)
        {
            if (v.TryGetValue(out string? s) && s is not null)
            {
                return new PropValue(s, null);
            }

            if (v.TryGetValue(out int i))
            {
                return new PropValue(null, i);
            }
        }

        ctx.Error("structure.expectedPropValue", path, $"Expected a string or integer at '{path}'.");
        return new PropValue("", null);
    }

    public static JsonNode WritePropValue(PropValue p) => p.Text is { } t ? JsonValue.Create(t)! : JsonValue.Create(p.Number ?? 0)!;
}

internal static class SelectorJson
{
    private static readonly string[] Keys =
        ["ref", "anyOf", "zone", "kind", "where", "owner", "has", "hostedBy", "hosting", "slotIn", "counter", "not", "if", "top", "spread"];

    public static Selector ReadSelector(JsonNode? node, string path, ParseContext ctx)
    {
        var obj = AsObject(node, path, ctx);
        CheckUnknownKeys(obj, path, ctx, Keys);

        return new Selector(
            Ref: GetOptionalString(obj, "ref"),
            AnyOf: GetArray(obj, "anyOf", path, ctx, ReferenceJson.ReadTarget),
            Zone: GetOneOrMany(obj, "zone", path, ctx, ReferenceJson.ReadZoneRef),
            Kind: GetOneOrManyStrings(obj, "kind", path, ctx),
            Where: GetStringMap(obj, "where", path, ctx, ReadPropMatch),
            Owner: GetOptionalRef(obj, "owner", path, ctx, ReferenceJson.ReadPlayerRef),
            Has: GetOptionalString(obj, "has"),
            HostedBy: GetOptionalRef(obj, "hostedBy", path, ctx, ReferenceJson.ReadEntityRef),
            Hosting: GetOptionalRef(obj, "hosting", path, ctx, ReadSelector),
            SlotIn: GetOptionalRef(obj, "slotIn", path, ctx, ReadSlotSet),
            Counter: GetStringMap(obj, "counter", path, ctx, EventFilterJson.ReadIntMatch),
            Not: GetOneOrMany(obj, "not", path, ctx, ReferenceJson.ReadEntityRef),
            If: GetOptionalRef(obj, "if", path, ctx, ConditionJson.ReadCondition),
            Top: GetOptionalRef(obj, "top", path, ctx, ExprJson.ReadExpr),
            Spread: GetOptionalRef(obj, "spread", path, ctx, ReadSpreadSpec));
    }

    public static JsonObject WriteSelector(Selector s)
    {
        var obj = new JsonObject();
        if (s.Ref is { } r)
        {
            obj["ref"] = r;
        }

        if (!s.AnyOf.IsDefaultOrEmpty)
        {
            obj["anyOf"] = WriteArray(s.AnyOf, ReferenceJson.WriteTarget);
        }

        if (!s.Zone.IsDefaultOrEmpty)
        {
            obj["zone"] = WriteArray(s.Zone, ReferenceJson.WriteZoneRef);
        }

        if (!s.Kind.IsDefaultOrEmpty)
        {
            obj["kind"] = WriteStringArray(s.Kind);
        }

        if (!s.Where.IsEmpty)
        {
            obj["where"] = WriteStringMap(s.Where, WritePropMatch);
        }

        if (s.Owner is { } owner)
        {
            obj["owner"] = ReferenceJson.WritePlayerRef(owner);
        }

        if (s.Has is { } has)
        {
            obj["has"] = has;
        }

        if (s.HostedBy is { } hostedBy)
        {
            obj["hostedBy"] = ReferenceJson.WriteEntityRef(hostedBy);
        }

        if (s.Hosting is { } hosting)
        {
            obj["hosting"] = WriteSelector(hosting);
        }

        if (s.SlotIn is { } slotIn)
        {
            obj["slotIn"] = WriteSlotSet(slotIn);
        }

        if (!s.Counter.IsEmpty)
        {
            obj["counter"] = WriteStringMap(s.Counter, EventFilterJson.WriteIntMatch);
        }

        if (!s.Not.IsDefaultOrEmpty)
        {
            obj["not"] = WriteArray(s.Not, ReferenceJson.WriteEntityRef);
        }

        if (s.If is { } ifCond)
        {
            obj["if"] = ConditionJson.WriteCondition(ifCond);
        }

        if (s.Top is { } top)
        {
            obj["top"] = ExprJson.WriteExpr(top);
        }

        if (s.Spread is { } spread)
        {
            obj["spread"] = WriteSpreadSpec(spread);
        }

        return obj;
    }

    public static PropMatch ReadPropMatch(JsonNode? node, string path, ParseContext ctx)
    {
        if (node is JsonArray array)
        {
            var builder = ImmutableArray.CreateBuilder<PropValue>(array.Count);
            for (var i = 0; i < array.Count; i++)
            {
                builder.Add(ReferenceJson.ReadPropValue(array[i], $"{path}/{i}", ctx));
            }

            return new PropMatch(null, builder.ToImmutable(), null, null);
        }

        if (node is JsonObject obj)
        {
            if (obj.TryGetPropertyValue("sameAs", out var sameAsNode))
            {
                return new PropMatch(null, ImmutableArray<PropValue>.Empty, ReferenceJson.ReadEntityRef(sameAsNode, $"{path}/sameAs", ctx), null);
            }

            if (obj.TryGetPropertyValue("not", out var notNode))
            {
                return new PropMatch(null, ImmutableArray<PropValue>.Empty, null, ReferenceJson.ReadPropValue(notNode, $"{path}/not", ctx));
            }

            ctx.Error("structure.invalidPropMatch", path, $"Expected \"sameAs\" or \"not\" at '{path}'.");
            return new PropMatch(new PropValue("", null), ImmutableArray<PropValue>.Empty, null, null);
        }

        return new PropMatch(ReferenceJson.ReadPropValue(node, path, ctx), ImmutableArray<PropValue>.Empty, null, null);
    }

    public static JsonNode WritePropMatch(PropMatch m)
    {
        if (m.Is is { } isValue)
        {
            return ReferenceJson.WritePropValue(isValue);
        }

        if (!m.In.IsDefaultOrEmpty)
        {
            return WriteArray(m.In, ReferenceJson.WritePropValue);
        }

        if (m.SameAs is { } sameAs)
        {
            return new JsonObject { ["sameAs"] = ReferenceJson.WriteEntityRef(sameAs) };
        }

        if (m.Not is { } not)
        {
            return new JsonObject { ["not"] = ReferenceJson.WritePropValue(not) };
        }

        return JsonValue.Create("$error")!;
    }

    public static SlotSet ReadSlotSet(JsonNode? node, string path, ParseContext ctx)
    {
        var obj = AsObject(node, path, ctx);
        CheckUnknownKeys(obj, path, ctx, "table", "at");
        var table = GetRequiredString(obj, "table", path, ctx);
        var at = GetOptionalRef(obj, "at", path, ctx, ExprJson.ReadExpr) ?? new ConstExpr(0);
        return new SlotSet(table, at);
    }

    public static JsonObject WriteSlotSet(SlotSet s) => new() { ["table"] = s.Table, ["at"] = ExprJson.WriteExpr(s.At) };

    public static SpreadSpec ReadSpreadSpec(JsonNode? node, string path, ParseContext ctx)
    {
        var obj = AsObject(node, path, ctx);
        CheckUnknownKeys(obj, path, ctx, "seed", "via", "enter", "land", "maxSteps");
        var seedNode = obj.TryGetPropertyValue("seed", out var sn) ? sn : null;
        return new SpreadSpec(
            Seed: ReferenceJson.ReadTarget(seedNode, $"{path}/seed", ctx),
            Via: GetRequiredString(obj, "via", path, ctx),
            Enter: GetOptionalRef(obj, "enter", path, ctx, ConditionJson.ReadCondition),
            Land: GetOptionalRef(obj, "land", path, ctx, ConditionJson.ReadCondition),
            MaxSteps: GetOptionalRef(obj, "maxSteps", path, ctx, ExprJson.ReadExpr));
    }

    public static JsonObject WriteSpreadSpec(SpreadSpec s)
    {
        var obj = new JsonObject { ["seed"] = ReferenceJson.WriteTarget(s.Seed), ["via"] = s.Via };
        if (s.Enter is { } enter)
        {
            obj["enter"] = ConditionJson.WriteCondition(enter);
        }

        if (s.Land is { } land)
        {
            obj["land"] = ConditionJson.WriteCondition(land);
        }

        if (s.MaxSteps is { } max)
        {
            obj["maxSteps"] = ExprJson.WriteExpr(max);
        }

        return obj;
    }
}

internal static class ExprJson
{
    private static readonly (string Key, ArithOp Op)[] ArithKeys =
    [
        ("add", ArithOp.Add), ("sub", ArithOp.Sub), ("mul", ArithOp.Mul),
        ("div", ArithOp.Div), ("min", ArithOp.Min), ("max", ArithOp.Max),
    ];

    public static Expr ReadExpr(JsonNode? node, string path, ParseContext ctx)
    {
        if (node is JsonValue v && v.TryGetValue(out int i))
        {
            return new ConstExpr(i);
        }

        if (node is not JsonObject obj)
        {
            ctx.Error("structure.expectedExpr", path, $"Expected a number or an expression object at '{path}'.");
            return new ConstExpr(0);
        }

        if (obj.TryGetPropertyValue("var", out var varNode))
        {
            return new VarExpr(AsString(varNode, $"{path}/var", ctx));
        }

        if (obj.TryGetPropertyValue("count", out var countNode))
        {
            return new CountExpr(ReferenceJson.ReadTarget(countNode, $"{path}/count", ctx));
        }

        if (obj.TryGetPropertyValue("counter", out var counterNode))
        {
            var of = GetOptionalRef(obj, "of", path, ctx, ReferenceJson.ReadHolderRef) ?? new HolderRef("$you", null, null);
            return new CounterExpr(AsString(counterNode, $"{path}/counter", ctx), of);
        }

        if (obj.TryGetPropertyValue("counterSum", out var counterSumNode))
        {
            var of = GetOptionalRef(obj, "of", path, ctx, ReferenceJson.ReadHolderRef) ?? new HolderRef("$you", null, null);
            return new CounterSumExpr(AsString(counterSumNode, $"{path}/counterSum", ctx), of);
        }

        if (obj.TryGetPropertyValue("counterTypes", out var counterTypesNode))
        {
            var of = GetOptionalRef(obj, "of", path, ctx, ReferenceJson.ReadHolderRef) ?? new HolderRef("$you", null, null);
            var min = GetOptionalInt(obj, "min", 1, path, ctx);
            return new CounterTypesExpr(AsString(counterTypesNode, $"{path}/counterTypes", ctx), of, min);
        }

        if (obj.TryGetPropertyValue("sum", out var sumNode))
        {
            var each = GetOptionalRef(obj, "each", path, ctx, ReadExpr) ?? new ConstExpr(0);
            return new SumExpr(ReferenceJson.ReadTarget(sumNode, $"{path}/sum", ctx), each);
        }

        if (obj.TryGetPropertyValue("groups", out var groupsNode))
        {
            var by = GetRequiredString(obj, "by", path, ctx);
            var min = GetOptionalInt(obj, "min", 1, path, ctx);
            return new GroupsExpr(ReferenceJson.ReadTarget(groupsNode, $"{path}/groups", ctx), by, min);
        }

        if (obj.TryGetPropertyValue("components", out var componentsNode))
        {
            var via = GetRequiredString(obj, "via", path, ctx);
            var min = GetOptionalInt(obj, "min", 1, path, ctx);
            return new ComponentsExpr(ReferenceJson.ReadTarget(componentsNode, $"{path}/components", ctx), via, min);
        }

        if (obj.TryGetPropertyValue("diameter", out var diameterNode))
        {
            var via = GetRequiredString(obj, "via", path, ctx);
            return new DiameterExpr(ReferenceJson.ReadTarget(diameterNode, $"{path}/diameter", ctx), via);
        }

        if (obj.TryGetPropertyValue("pattern", out var patternNode))
        {
            var over = ReferenceJson.ReadTarget(patternNode, $"{path}/pattern", ctx);
            var reflect = GetOptionalBool(obj, "reflect", false, path, ctx);
            var cellsNode = obj.TryGetPropertyValue("cells", out var cn) ? cn : null;
            var cellsArray = AsArray(cellsNode, $"{path}/cells", ctx);
            var cellsBuilder = ImmutableArray.CreateBuilder<PatternCell>(cellsArray.Count);
            for (var ci = 0; ci < cellsArray.Count; ci++)
            {
                var cellPath = $"{path}/cells/{ci}";
                var cellObj = AsObject(cellsArray[ci], cellPath, ctx);
                var dq = GetOptionalInt(cellObj, "dq", 0, cellPath, ctx);
                var dr = GetOptionalInt(cellObj, "dr", 0, cellPath, ctx);
                var isNode = cellObj.TryGetPropertyValue("is", out var inode) ? inode : null;
                cellsBuilder.Add(new PatternCell(dq, dr, ConditionJson.ReadCondition(isNode, $"{cellPath}/is", ctx)));
            }

            return new PatternExpr(over, cellsBuilder.ToImmutable(), reflect);
        }

        if (obj.TryGetPropertyValue("prop", out var propNode))
        {
            var of = GetOptionalRef(obj, "of", path, ctx, ReferenceJson.ReadEntityRef) ?? new EntityRef("$it", null, null);
            return new PropExpr(AsString(propNode, $"{path}/prop", ctx), of);
        }

        if (obj.TryGetPropertyValue("value", out var valueNode))
        {
            var of = GetOptionalRef(obj, "of", path, ctx, ReferenceJson.ReadEntityRef) ?? new EntityRef("$it", null, null);
            return new ValueExpr(AsString(valueNode, $"{path}/value", ctx), of);
        }

        foreach (var (key, op) in ArithKeys)
        {
            if (obj.TryGetPropertyValue(key, out var argsNode))
            {
                var args = AsArray(argsNode, $"{path}/{key}", ctx);
                var builder = ImmutableArray.CreateBuilder<Expr>(args.Count);
                for (var i2 = 0; i2 < args.Count; i2++)
                {
                    builder.Add(ReadExpr(args[i2], $"{path}/{key}/{i2}", ctx));
                }

                return new ArithExpr(op, builder.ToImmutable());
            }
        }

        ctx.Error("structure.unknownExprHead", path, $"No recognized expression key at '{path}'.");
        return new ConstExpr(0);
    }

    public static JsonNode WriteExpr(Expr expr) => expr switch
    {
        ConstExpr c => JsonValue.Create(c.Value)!,
        VarExpr v => new JsonObject { ["var"] = v.Name },
        CountExpr c => new JsonObject { ["count"] = ReferenceJson.WriteTarget(c.Of) },
        CounterExpr c => new JsonObject { ["counter"] = c.Counter, ["of"] = ReferenceJson.WriteHolderRef(c.Of) },
        CounterSumExpr c => new JsonObject { ["counterSum"] = c.Group, ["of"] = ReferenceJson.WriteHolderRef(c.Of) },
        CounterTypesExpr c => new JsonObject { ["counterTypes"] = c.Group, ["of"] = ReferenceJson.WriteHolderRef(c.Of), ["min"] = c.Min },
        SumExpr s => new JsonObject { ["sum"] = ReferenceJson.WriteTarget(s.Over), ["each"] = WriteExpr(s.Each) },
        GroupsExpr g => new JsonObject { ["groups"] = ReferenceJson.WriteTarget(g.Over), ["by"] = g.By, ["min"] = g.Min },
        ComponentsExpr c => new JsonObject { ["components"] = ReferenceJson.WriteTarget(c.Over), ["via"] = c.Via, ["min"] = c.Min },
        DiameterExpr d => new JsonObject { ["diameter"] = ReferenceJson.WriteTarget(d.Over), ["via"] = d.Via },
        PatternExpr p => WritePattern(p),
        PropExpr p => new JsonObject { ["prop"] = p.Prop, ["of"] = ReferenceJson.WriteEntityRef(p.Of) },
        ValueExpr v => new JsonObject { ["value"] = v.Name, ["of"] = ReferenceJson.WriteEntityRef(v.Of) },
        ArithExpr a => new JsonObject { [ArithKeyFor(a.Op)] = WriteArray(a.Args, WriteExpr) },
        _ => throw new NotSupportedException($"Unknown Expr type '{expr.GetType()}'."),
    };

    private static JsonObject WritePattern(PatternExpr p)
    {
        var obj = new JsonObject
        {
            ["pattern"] = ReferenceJson.WriteTarget(p.Over),
            ["cells"] = WriteArray(p.Cells, c => new JsonObject
            {
                ["dq"] = c.Dq,
                ["dr"] = c.Dr,
                ["is"] = ConditionJson.WriteCondition(c.Match),
            }),
        };
        if (p.Reflect)
        {
            obj["reflect"] = true;
        }

        return obj;
    }

    private static string ArithKeyFor(ArithOp op)
    {
        foreach (var (key, candidate) in ArithKeys)
        {
            if (candidate == op)
            {
                return key;
            }
        }

        throw new NotSupportedException($"Unknown ArithOp '{op}'.");
    }
}

internal static class ConditionJson
{
    private static readonly (string Key, CompareOp Op)[] CompareKeys =
    [
        ("eq", CompareOp.Eq), ("neq", CompareOp.Neq), ("lt", CompareOp.Lt),
        ("lte", CompareOp.Lte), ("gt", CompareOp.Gt), ("gte", CompareOp.Gte),
    ];

    public static Condition ReadCondition(JsonNode? node, string path, ParseContext ctx)
    {
        if (node is not JsonObject obj)
        {
            ctx.Error("structure.expectedCondition", path, $"Expected a condition object at '{path}'.");
            return new AllCond(ImmutableArray<Condition>.Empty);
        }

        if (obj.TryGetPropertyValue("all", out var allNode))
        {
            return new AllCond(ReadConditionArray(allNode, $"{path}/all", ctx));
        }

        if (obj.TryGetPropertyValue("any", out var anyNode))
        {
            return new AnyCond(ReadConditionArray(anyNode, $"{path}/any", ctx));
        }

        if (obj.TryGetPropertyValue("not", out var notNode))
        {
            return new NotCond(ReadCondition(notNode, $"{path}/not", ctx));
        }

        foreach (var (key, op) in CompareKeys)
        {
            if (obj.TryGetPropertyValue(key, out var cmpNode))
            {
                var pair = AsArray(cmpNode, $"{path}/{key}", ctx);
                if (pair.Count != 2)
                {
                    ctx.Error("structure.expectedPair", $"{path}/{key}", $"'{key}' needs exactly two expressions at '{path}/{key}'.");
                    return new CompareCond(op, new ConstExpr(0), new ConstExpr(0));
                }

                return new CompareCond(op, ExprJson.ReadExpr(pair[0], $"{path}/{key}/0", ctx), ExprJson.ReadExpr(pair[1], $"{path}/{key}/1", ctx));
            }
        }

        if (obj.TryGetPropertyValue("exists", out var existsNode))
        {
            return new ExistsCond(ReferenceJson.ReadTarget(existsNode, $"{path}/exists", ctx));
        }

        if (obj.TryGetPropertyValue("holds", out var holdsNode))
        {
            var of = GetOptionalRef(obj, "of", path, ctx, ReferenceJson.ReadEntityRef) ?? new EntityRef("$this", null, null);
            var forPlayer = GetOptionalRef(obj, "for", path, ctx, ReferenceJson.ReadPlayerRef);
            return new HoldsCond(AsString(holdsNode, $"{path}/holds", ctx), of, forPlayer);
        }

        if (obj.TryGetPropertyValue("canPay", out var canPayNode))
        {
            var payer = GetOptionalRef(obj, "payer", path, ctx, ReferenceJson.ReadPlayerRef);
            var discount = GetOptionalRef(obj, "discount", path, ctx, ReadDiscount);
            return new CanPayCond(ReferenceJson.ReadEntityRef(canPayNode, $"{path}/canPay", ctx), payer, discount);
        }

        if (obj.TryGetPropertyValue("samePlayer", out var sameNode))
        {
            var pair = AsArray(sameNode, $"{path}/samePlayer", ctx);
            if (pair.Count != 2)
            {
                ctx.Error("structure.expectedPair", $"{path}/samePlayer", $"'samePlayer' needs exactly two player references at '{path}/samePlayer'.");
                var error = new PlayerRef("$error", null, null, null);
                return new SamePlayerCond(error, error);
            }

            return new SamePlayerCond(ReferenceJson.ReadPlayerRef(pair[0], $"{path}/samePlayer/0", ctx), ReferenceJson.ReadPlayerRef(pair[1], $"{path}/samePlayer/1", ctx));
        }

        ctx.Error("structure.unknownConditionHead", path, $"No recognized condition key at '{path}'.");
        return new AllCond(ImmutableArray<Condition>.Empty);
    }

    private static ImmutableArray<Condition> ReadConditionArray(JsonNode? node, string path, ParseContext ctx)
    {
        var array = AsArray(node, path, ctx);
        var builder = ImmutableArray.CreateBuilder<Condition>(array.Count);
        for (var i = 0; i < array.Count; i++)
        {
            builder.Add(ReadCondition(array[i], $"{path}/{i}", ctx));
        }

        return builder.ToImmutable();
    }

    public static JsonNode WriteCondition(Condition c) => c switch
    {
        AllCond a => new JsonObject { ["all"] = WriteArray(a.Of, WriteCondition) },
        AnyCond a => new JsonObject { ["any"] = WriteArray(a.Of, WriteCondition) },
        NotCond n => new JsonObject { ["not"] = WriteCondition(n.Of) },
        CompareCond cc => new JsonObject { [CompareKeyFor(cc.Op)] = new JsonArray(ExprJson.WriteExpr(cc.Left), ExprJson.WriteExpr(cc.Right)) },
        ExistsCond e => new JsonObject { ["exists"] = ReferenceJson.WriteTarget(e.Of) },
        HoldsCond h => WriteHoldsCond(h),
        CanPayCond cp => WriteCanPayCond(cp),
        SamePlayerCond sp => new JsonObject { ["samePlayer"] = new JsonArray(ReferenceJson.WritePlayerRef(sp.A), ReferenceJson.WritePlayerRef(sp.B)) },
        _ => throw new NotSupportedException($"Unknown Condition type '{c.GetType()}'."),
    };

    private static JsonObject WriteHoldsCond(HoldsCond h)
    {
        var obj = new JsonObject { ["holds"] = h.Name, ["of"] = ReferenceJson.WriteEntityRef(h.Of) };
        if (h.For is { } f)
        {
            obj["for"] = ReferenceJson.WritePlayerRef(f);
        }

        return obj;
    }

    private static JsonObject WriteCanPayCond(CanPayCond cp)
    {
        var obj = new JsonObject { ["canPay"] = ReferenceJson.WriteEntityRef(cp.For) };
        if (cp.Payer is { } payer)
        {
            obj["payer"] = ReferenceJson.WritePlayerRef(payer);
        }

        if (cp.Discount is { } discount)
        {
            obj["discount"] = WriteDiscount(discount);
        }

        return obj;
    }

    private static string CompareKeyFor(CompareOp op)
    {
        foreach (var (key, candidate) in CompareKeys)
        {
            if (candidate == op)
            {
                return key;
            }
        }

        throw new NotSupportedException($"Unknown CompareOp '{op}'.");
    }

    public static Discount ReadDiscount(JsonNode? node, string path, ParseContext ctx)
    {
        var obj = AsObject(node, path, ctx);
        CheckUnknownKeys(obj, path, ctx, "any", "counters", "group");
        var any = GetOptionalRef(obj, "any", path, ctx, ExprJson.ReadExpr);
        var counters = GetStringMap(obj, "counters", path, ctx, ExprJson.ReadExpr);
        var group = GetOptionalString(obj, "group");
        return new Discount(any, counters, group);
    }

    public static JsonObject WriteDiscount(Discount d)
    {
        var obj = new JsonObject();
        if (d.Any is { } any)
        {
            obj["any"] = ExprJson.WriteExpr(any);
        }

        if (!d.Counters.IsEmpty)
        {
            obj["counters"] = WriteStringMap(d.Counters, ExprJson.WriteExpr);
        }

        if (d.Group is { } group)
        {
            obj["group"] = group;
        }

        return obj;
    }
}

internal static class EventFilterJson
{
    private static readonly (string Key, CompareOp Op)[] CompareKeys =
    [
        ("eq", CompareOp.Eq), ("neq", CompareOp.Neq), ("lt", CompareOp.Lt),
        ("lte", CompareOp.Lte), ("gt", CompareOp.Gt), ("gte", CompareOp.Gte),
    ];

    public static IntMatch ReadIntMatch(JsonNode? node, string path, ParseContext ctx)
    {
        if (node is JsonValue v && v.TryGetValue(out int i))
        {
            return new IntMatch(CompareOp.Eq, new ConstExpr(i));
        }

        if (node is JsonObject obj)
        {
            foreach (var (key, op) in CompareKeys)
            {
                if (obj.TryGetPropertyValue(key, out var valNode))
                {
                    return new IntMatch(op, ExprJson.ReadExpr(valNode, $"{path}/{key}", ctx));
                }
            }
        }

        ctx.Error("structure.expectedIntMatch", path, $"Expected an integer or a comparison object at '{path}'.");
        return new IntMatch(CompareOp.Eq, new ConstExpr(0));
    }

    public static JsonNode WriteIntMatch(IntMatch m)
    {
        if (m.Op == CompareOp.Eq && m.Value is ConstExpr c)
        {
            return JsonValue.Create(c.Value)!;
        }

        foreach (var (key, candidate) in CompareKeys)
        {
            if (candidate == m.Op)
            {
                return new JsonObject { [key] = ExprJson.WriteExpr(m.Value) };
            }
        }

        throw new NotSupportedException($"Unknown CompareOp '{m.Op}'.");
    }

    /// <summary>A bare string is ambiguous among Player/Zone/Entity/Text (the declared FieldType
    /// of the event field being matched resolves it, which is external context this parser does
    /// not have); it is kept as Text. See the FieldMatch doc comment and the build log.</summary>
    public static FieldMatch ReadFieldMatch(JsonNode? node, string path, ParseContext ctx)
    {
        if (node is JsonValue v)
        {
            if (v.TryGetValue(out int i))
            {
                return new FieldMatch(null, null, null, null, new IntMatch(CompareOp.Eq, new ConstExpr(i)));
            }

            if (v.TryGetValue(out string? s) && s is not null)
            {
                return new FieldMatch(null, null, null, s, null);
            }
        }

        if (node is JsonObject obj)
        {
            foreach (var (key, op) in CompareKeys)
            {
                if (obj.TryGetPropertyValue(key, out var cmpNode))
                {
                    return new FieldMatch(null, null, null, null, new IntMatch(op, ExprJson.ReadExpr(cmpNode, $"{path}/{key}", ctx)));
                }
            }

            if (obj.ContainsKey("ownerOf") || obj.ContainsKey("zoneOwnerOf") || obj.ContainsKey("opponentOf"))
            {
                return new FieldMatch(ReferenceJson.ReadPlayerRef(node, path, ctx), null, null, null, null);
            }

            if (obj.ContainsKey("zone") || obj.ContainsKey("zoneOf"))
            {
                return new FieldMatch(null, null, ReferenceJson.ReadZoneRef(node, path, ctx), null, null);
            }

            return new FieldMatch(null, ReferenceJson.ReadTarget(node, path, ctx), null, null, null);
        }

        ctx.Error("structure.expectedFieldMatch", path, $"Expected a field match at '{path}'.");
        return new FieldMatch(null, null, null, "", null);
    }

    public static JsonNode WriteFieldMatch(FieldMatch m)
    {
        if (m.Number is { } n)
        {
            return WriteIntMatch(n);
        }

        if (m.Player is { } p)
        {
            return ReferenceJson.WritePlayerRef(p);
        }

        if (m.Zone is { } z)
        {
            return ReferenceJson.WriteZoneRef(z);
        }

        if (m.Entity is { } e)
        {
            return ReferenceJson.WriteTarget(e);
        }

        return JsonValue.Create(m.Text ?? "")!;
    }

    public static EventFilter ReadEventFilter(JsonNode? node, string path, ParseContext ctx)
    {
        var obj = AsObject(node, path, ctx);
        return new EventFilter(ReadMapBody(obj, path, ctx, ReadFieldMatch));
    }

    public static JsonObject WriteEventFilter(EventFilter f) => WriteStringMap(f.Fields, WriteFieldMatch);
}
