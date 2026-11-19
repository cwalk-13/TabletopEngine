using System.Collections.Immutable;
using System.Text.Json.Nodes;
using static TabletopEngine.Definitions.Json.JsonReading;
using static TabletopEngine.Definitions.Json.JsonWriting;

namespace TabletopEngine.Definitions.Json;

/// <summary>Per-section readers and writers, matching docs/engine-design/04-definition-schema.md
/// section by section.</summary>
internal static class DefinitionSectionsJson
{
    public static GameInfo ReadGameInfo(JsonNode? node, string path, ParseContext ctx)
    {
        var obj = AsObject(node, path, ctx);
        CheckUnknownKeys(obj, path, ctx, "id", "name", "version", "schema", "seats", "kinds");
        return new GameInfo(
            GetRequiredString(obj, "id", path, ctx),
            GetRequiredString(obj, "name", path, ctx),
            GetRequiredString(obj, "version", path, ctx),
            GetRequiredInt(obj, "schema", path, ctx),
            GetStringArray(obj, "seats", path, ctx),
            GetStringArray(obj, "kinds", path, ctx));
    }

    public static JsonObject WriteGameInfo(GameInfo g) => new()
    {
        ["id"] = g.Id,
        ["name"] = g.Name,
        ["version"] = g.Version,
        ["schema"] = g.Schema,
        ["seats"] = WriteStringArray(g.Seats),
        ["kinds"] = WriteStringArray(g.Kinds),
    };

    public static LimitsDef ReadLimitsDef(JsonNode? node, string path, ParseContext ctx)
    {
        var defaults = new LimitsDef();
        if (node is null)
        {
            return defaults;
        }

        var obj = AsObject(node, path, ctx);
        CheckUnknownKeys(obj, path, ctx, "maxStepsPerAction", "maxTriggersPerAction", "maxStackDepth", "maxActionsPerGame");
        return new LimitsDef(
            GetOptionalInt(obj, "maxStepsPerAction", defaults.MaxStepsPerAction, path, ctx),
            GetOptionalInt(obj, "maxTriggersPerAction", defaults.MaxTriggersPerAction, path, ctx),
            GetOptionalInt(obj, "maxStackDepth", defaults.MaxStackDepth, path, ctx),
            GetOptionalInt(obj, "maxActionsPerGame", defaults.MaxActionsPerGame, path, ctx));
    }

    public static JsonObject WriteLimitsDef(LimitsDef l) => new()
    {
        ["maxStepsPerAction"] = l.MaxStepsPerAction,
        ["maxTriggersPerAction"] = l.MaxTriggersPerAction,
        ["maxStackDepth"] = l.MaxStackDepth,
        ["maxActionsPerGame"] = l.MaxActionsPerGame,
    };

    public static CounterDef ReadCounterDef(JsonNode? node, string path, ParseContext ctx)
    {
        var obj = AsObject(node, path, ctx);
        CheckUnknownKeys(obj, path, ctx, "id", "scope", "min", "max", "start", "visibility");
        return new CounterDef(
            GetRequiredString(obj, "id", path, ctx),
            GetOneOrMany(obj, "scope", path, ctx, ReadCounterScope),
            GetOptionalInt(obj, "min", 0, path, ctx),
            GetOptionalNullableInt(obj, "max", path, ctx),
            GetOptionalInt(obj, "start", 0, path, ctx),
            ReadEnum(obj, "visibility", path, ctx, Visibility.Public));
    }

    private static CounterScope ReadCounterScope(JsonNode? node, string path, ParseContext ctx) =>
        ParseEnumToken(AsString(node, path, ctx), path, ctx, CounterScope.Player);

    public static JsonObject WriteCounterDef(CounterDef c)
    {
        var obj = new JsonObject { ["id"] = c.Id, ["scope"] = WriteArray(c.Scope, s => JsonValue.Create(EnumToJson(s))!) };
        if (c.Min != 0)
        {
            obj["min"] = c.Min;
        }

        if (c.Max is { } max)
        {
            obj["max"] = max;
        }

        if (c.Start != 0)
        {
            obj["start"] = c.Start;
        }

        if (c.Visibility != Visibility.Public)
        {
            obj["visibility"] = EnumToJson(c.Visibility);
        }

        return obj;
    }

    public static ZoneDef ReadZoneDef(JsonNode? node, string path, ParseContext ctx)
    {
        var obj = AsObject(node, path, ctx);
        CheckUnknownKeys(obj, path, ctx, "id", "per", "layout", "slots", "visibility", "active", "reset");
        return new ZoneDef(
            GetRequiredString(obj, "id", path, ctx),
            ReadEnum(obj, "per", path, ctx, ZoneOwnership.Shared),
            ReadEnum(obj, "layout", path, ctx, ZoneLayout.List),
            GetOptionalNullableInt(obj, "slots", path, ctx),
            ReadEnum(obj, "visibility", path, ctx, Visibility.Public),
            GetOptionalBool(obj, "active", false, path, ctx),
            GetArray(obj, "reset", path, ctx, ReadZoneReset));
    }

    private static ZoneReset ReadZoneReset(JsonNode? node, string path, ParseContext ctx) =>
        ParseEnumToken(AsString(node, path, ctx), path, ctx, ZoneReset.Counters);

    public static JsonObject WriteZoneDef(ZoneDef z)
    {
        var obj = new JsonObject { ["id"] = z.Id };
        if (z.Per != ZoneOwnership.Shared)
        {
            obj["per"] = EnumToJson(z.Per);
        }

        if (z.Layout != ZoneLayout.List)
        {
            obj["layout"] = EnumToJson(z.Layout);
        }

        if (z.Slots is { } slots)
        {
            obj["slots"] = slots;
        }

        if (z.Visibility != Visibility.Public)
        {
            obj["visibility"] = EnumToJson(z.Visibility);
        }

        if (z.Active)
        {
            obj["active"] = true;
        }

        if (!z.Reset.IsDefaultOrEmpty)
        {
            obj["reset"] = WriteArray(z.Reset, r => JsonValue.Create(EnumToJson(r))!);
        }

        return obj;
    }

    private static readonly string[] EntityDefKeys = ["kind", "extends", "props", "cost", "abilities", "values", "conditions"];

    public static EntityDef ReadEntityDef(string id, JsonNode? node, string path, ParseContext ctx)
    {
        var obj = AsObject(node, path, ctx);
        CheckUnknownKeys(obj, path, ctx, EntityDefKeys);
        return new EntityDef(
            id,
            GetOptionalString(obj, "kind"),
            GetStringArray(obj, "extends", path, ctx),
            GetStringMap(obj, "props", path, ctx, ReferenceJson.ReadPropValue),
            GetOptionalRef(obj, "cost", path, ctx, AbilityJson.ReadCost),
            GetArray(obj, "abilities", path, ctx, AbilityJson.ReadAbility),
            GetStringMap(obj, "values", path, ctx, ExprJson.ReadExpr),
            GetStringMap(obj, "conditions", path, ctx, ConditionJson.ReadCondition));
    }

    public static JsonObject WriteEntityDef(EntityDef e)
    {
        var obj = new JsonObject();
        if (e.Kind is { } k)
        {
            obj["kind"] = k;
        }

        if (!e.Extends.IsDefaultOrEmpty)
        {
            obj["extends"] = WriteStringArray(e.Extends);
        }

        if (!e.Props.IsEmpty)
        {
            obj["props"] = WriteStringMap(e.Props, ReferenceJson.WritePropValue);
        }

        if (e.Cost is { } cost)
        {
            obj["cost"] = AbilityJson.WriteCost(cost);
        }

        if (!e.Abilities.IsDefaultOrEmpty)
        {
            obj["abilities"] = WriteArray(e.Abilities, AbilityJson.WriteAbility);
        }

        if (!e.Values.IsEmpty)
        {
            obj["values"] = WriteStringMap(e.Values, ExprJson.WriteExpr);
        }

        if (!e.Conditions.IsEmpty)
        {
            obj["conditions"] = WriteStringMap(e.Conditions, ConditionJson.WriteCondition);
        }

        return obj;
    }

    public static EventDef ReadEventDef(JsonNode? node, string path, ParseContext ctx)
    {
        var obj = AsObject(node, path, ctx);
        CheckUnknownKeys(obj, path, ctx, "fields");
        return new EventDef(GetStringMap(obj, "fields", path, ctx, ReadFieldType));
    }

    private static FieldType ReadFieldType(JsonNode? node, string path, ParseContext ctx) =>
        ParseEnumToken(AsString(node, path, ctx), path, ctx, FieldType.Text);

    public static JsonObject WriteEventDef(EventDef e) => new() { ["fields"] = WriteStringMap(e.Fields, t => JsonValue.Create(EnumToJson(t))!) };

    public static ProcedureDef ReadProcedureDef(JsonNode? node, string path, ParseContext ctx)
    {
        var obj = AsObject(node, path, ctx);
        CheckUnknownKeys(obj, path, ctx, "params", "effect");
        return new ProcedureDef(
            GetArray(obj, "params", path, ctx, ReadParamDef),
            GetOptionalRef(obj, "effect", path, ctx, EffectJson.ReadEffect) ?? new Seq(ImmutableArray<Effect>.Empty));
    }

    private static ParamDef ReadParamDef(JsonNode? node, string path, ParseContext ctx)
    {
        var obj = AsObject(node, path, ctx);
        CheckUnknownKeys(obj, path, ctx, "name", "kind", "optional");
        return new ParamDef(GetRequiredString(obj, "name", path, ctx), ReadFieldType(obj["kind"], $"{path}/kind", ctx), GetOptionalBool(obj, "optional", false, path, ctx));
    }

    public static JsonObject WriteProcedureDef(ProcedureDef p)
    {
        var obj = new JsonObject();
        if (!p.Params.IsDefaultOrEmpty)
        {
            obj["params"] = WriteArray(p.Params, WriteParamDef);
        }

        obj["effect"] = EffectJson.WriteEffect(p.Effect);
        return obj;
    }

    private static JsonObject WriteParamDef(ParamDef p)
    {
        var obj = new JsonObject { ["name"] = p.Name, ["kind"] = EnumToJson(p.Kind) };
        if (p.Optional)
        {
            obj["optional"] = true;
        }

        return obj;
    }

    public static ActionDef ReadActionDef(JsonNode? node, string path, ParseContext ctx) => AbilityJson.ReadActionDef(node, path, ctx);

    public static JsonObject WriteActionDef(ActionDef a) => AbilityJson.WriteActionDef(a);

    public static TriggerAbility ReadRuleTrigger(JsonNode? node, string path, ParseContext ctx)
    {
        var obj = AsObject(node, path, ctx);
        CheckUnknownKeys(obj, path, ctx, "on", "where", "if", "effect");
        return new TriggerAbility(
            GetRequiredString(obj, "on", path, ctx),
            GetOptionalRef(obj, "where", path, ctx, EventFilterJson.ReadEventFilter),
            GetOptionalRef(obj, "if", path, ctx, ConditionJson.ReadCondition),
            GetOptionalRef(obj, "effect", path, ctx, EffectJson.ReadEffect) ?? new Seq(ImmutableArray<Effect>.Empty));
    }

    public static JsonObject WriteRuleTrigger(TriggerAbility t)
    {
        var obj = new JsonObject { ["on"] = t.On };
        if (t.Where is { } w)
        {
            obj["where"] = EventFilterJson.WriteEventFilter(w);
        }

        if (t.If is { } i)
        {
            obj["if"] = ConditionJson.WriteCondition(i);
        }

        obj["effect"] = EffectJson.WriteEffect(t.Effect);
        return obj;
    }

    public static FlowDef ReadFlowDef(JsonNode? node, string path, ParseContext ctx)
    {
        var obj = AsObject(node, path, ctx);
        CheckUnknownKeys(obj, path, ctx, "start", "phases", "endWhen");
        return new FlowDef(
            GetRequiredString(obj, "start", path, ctx),
            GetArray(obj, "phases", path, ctx, ReadPhaseDef),
            GetArray(obj, "endWhen", path, ctx, ConditionJson.ReadCondition));
    }

    public static JsonObject WriteFlowDef(FlowDef f)
    {
        var obj = new JsonObject { ["start"] = f.Start, ["phases"] = WriteArray(f.Phases, WritePhaseDef) };
        if (!f.EndWhen.IsDefaultOrEmpty)
        {
            obj["endWhen"] = WriteArray(f.EndWhen, ConditionJson.WriteCondition);
        }

        return obj;
    }

    private static PhaseDef ReadPhaseDef(JsonNode? node, string path, ParseContext ctx)
    {
        var obj = AsObject(node, path, ctx);
        CheckUnknownKeys(obj, path, ctx, "id", "onEnter", "turns", "endWhen", "onExit", "next");
        return new PhaseDef(
            GetRequiredString(obj, "id", path, ctx),
            GetArray(obj, "onEnter", path, ctx, EffectJson.ReadEffect),
            GetOptionalRef(obj, "turns", path, ctx, ReadTurnsDef),
            GetOptionalRef(obj, "endWhen", path, ctx, ConditionJson.ReadCondition),
            GetArray(obj, "onExit", path, ctx, EffectJson.ReadEffect),
            GetOptionalString(obj, "next"));
    }

    private static JsonObject WritePhaseDef(PhaseDef p)
    {
        var obj = new JsonObject { ["id"] = p.Id };
        if (!p.OnEnter.IsDefaultOrEmpty)
        {
            obj["onEnter"] = WriteArray(p.OnEnter, EffectJson.WriteEffect);
        }

        if (p.Turns is { } turns)
        {
            obj["turns"] = WriteTurnsDef(turns);
        }

        if (p.EndWhen is { } endWhen)
        {
            obj["endWhen"] = ConditionJson.WriteCondition(endWhen);
        }

        if (!p.OnExit.IsDefaultOrEmpty)
        {
            obj["onExit"] = WriteArray(p.OnExit, EffectJson.WriteEffect);
        }

        if (p.Next is { } next)
        {
            obj["next"] = next;
        }

        return obj;
    }

    private static TurnsDef ReadTurnsDef(JsonNode? node, string path, ParseContext ctx)
    {
        var obj = AsObject(node, path, ctx);
        CheckUnknownKeys(obj, path, ctx, "first", "order", "onNoAction");
        return new TurnsDef(
            GetOptionalRef(obj, "first", path, ctx, ReferenceJson.ReadPlayerRef) ?? new PlayerRef("$error", null, null, null),
            ReadEnum(obj, "order", path, ctx, TurnOrder.Alternate),
            ReadEnum(obj, "onNoAction", path, ctx, NoActionPolicy.Skip));
    }

    private static JsonObject WriteTurnsDef(TurnsDef t)
    {
        var obj = new JsonObject { ["first"] = ReferenceJson.WritePlayerRef(t.First) };
        if (t.Order != TurnOrder.Alternate)
        {
            obj["order"] = EnumToJson(t.Order);
        }

        if (t.OnNoAction != NoActionPolicy.Skip)
        {
            obj["onNoAction"] = EnumToJson(t.OnNoAction);
        }

        return obj;
    }

    public static SetupDef ReadSetupDef(JsonNode? node, ParseContext ctx)
    {
        if (node is null)
        {
            return new SetupDef(ImmutableArray<ComponentDef>.Empty, ImmutableArray<Effect>.Empty);
        }

        var obj = AsObject(node, "setup", ctx);
        CheckUnknownKeys(obj, "setup", ctx, "components", "steps");
        return new SetupDef(
            GetArray(obj, "components", "setup", ctx, ReadComponentDef),
            GetArray(obj, "steps", "setup", ctx, EffectJson.ReadEffect));
    }

    private static ComponentDef ReadComponentDef(JsonNode? node, string path, ParseContext ctx)
    {
        var obj = AsObject(node, path, ctx);
        CheckUnknownKeys(obj, path, ctx, "zone", "def", "kind", "where", "count", "perSeat");
        return new ComponentDef(
            GetRequiredString(obj, "zone", path, ctx),
            GetOptionalString(obj, "def"),
            GetOptionalString(obj, "kind"),
            obj.ContainsKey("where") ? GetStringMap(obj, "where", path, ctx, ReferenceJson.ReadPropValue) : null,
            GetOptionalInt(obj, "count", 1, path, ctx),
            GetOptionalBool(obj, "perSeat", false, path, ctx));
    }

    public static JsonObject WriteSetupDef(SetupDef s)
    {
        var obj = new JsonObject();
        if (!s.Components.IsDefaultOrEmpty)
        {
            obj["components"] = WriteArray(s.Components, WriteComponentDef);
        }

        if (!s.Steps.IsDefaultOrEmpty)
        {
            obj["steps"] = WriteArray(s.Steps, EffectJson.WriteEffect);
        }

        return obj;
    }

    private static JsonObject WriteComponentDef(ComponentDef c)
    {
        var obj = new JsonObject { ["zone"] = c.Zone };
        if (c.Def is { } def)
        {
            obj["def"] = def;
        }

        if (c.Kind is { } kind)
        {
            obj["kind"] = kind;
        }

        if (c.Where is { } where)
        {
            obj["where"] = WriteStringMap(where, ReferenceJson.WritePropValue);
        }

        if (c.Count != 1)
        {
            obj["count"] = c.Count;
        }

        if (c.PerSeat)
        {
            obj["perSeat"] = true;
        }

        return obj;
    }

    public static ScoringDef ReadScoringDef(JsonNode? node, string path, ParseContext ctx)
    {
        var obj = AsObject(node, path, ctx);
        CheckUnknownKeys(obj, path, ctx, "lines", "tiebreakers", "winner");
        return new ScoringDef(
            GetArray(obj, "lines", path, ctx, ReadScoreLine),
            GetArray(obj, "tiebreakers", path, ctx, ExprJson.ReadExpr),
            ReadEnum(obj, "winner", path, ctx, WinRule.Highest));
    }

    private static ScoreLine ReadScoreLine(JsonNode? node, string path, ParseContext ctx)
    {
        var obj = AsObject(node, path, ctx);
        CheckUnknownKeys(obj, path, ctx, "id", "value");
        return new ScoreLine(GetRequiredString(obj, "id", path, ctx), GetOptionalRef(obj, "value", path, ctx, ExprJson.ReadExpr) ?? new ConstExpr(0));
    }

    public static JsonObject WriteScoringDef(ScoringDef s)
    {
        var obj = new JsonObject { ["lines"] = WriteArray(s.Lines, WriteScoreLine) };
        if (!s.Tiebreakers.IsDefaultOrEmpty)
        {
            obj["tiebreakers"] = WriteArray(s.Tiebreakers, ExprJson.WriteExpr);
        }

        if (s.Winner != WinRule.Highest)
        {
            obj["winner"] = EnumToJson(s.Winner);
        }

        return obj;
    }

    private static JsonObject WriteScoreLine(ScoreLine l) => new() { ["id"] = l.Id, ["value"] = ExprJson.WriteExpr(l.Value) };

    public static ChecksDef ReadChecksDef(JsonNode? node, ParseContext ctx)
    {
        if (node is null)
        {
            return new ChecksDef(ImmutableArray<Expectation>.Empty, ImmutableArray<NamedCondition>.Empty, ImmutableArray<Metric>.Empty);
        }

        var obj = AsObject(node, "checks", ctx);
        CheckUnknownKeys(obj, "checks", ctx, "expect", "invariants", "metrics");
        return new ChecksDef(
            GetArray(obj, "expect", "checks", ctx, ReadExpectation),
            GetArray(obj, "invariants", "checks", ctx, ReadNamedCondition),
            GetArray(obj, "metrics", "checks", ctx, ReadMetric));
    }

    /// <summary>docs/engine-design/08-simulation-and-balance.md, "Metric". The known keys depend on
    /// <c>kind</c>: a <c>tally</c>/<c>gauge</c> takes <c>value</c>/<c>reduce</c>, an <c>event</c> takes
    /// <c>on</c>/<c>where</c>; a cross-kind field is therefore an unknown property. Reference and scope
    /// checks (event declared, where fields present, counters exist) are semantic — see
    /// DefinitionValidator.</summary>
    private static Metric ReadMetric(JsonNode? node, string path, ParseContext ctx)
    {
        var obj = AsObject(node, path, ctx);
        var id = GetRequiredString(obj, "id", path, ctx);
        var kind = ReadRequiredEnum(obj, "kind", path, ctx, MetricKind.Gauge);
        var per = ReadEnum(obj, "per", path, ctx, MetricPer.Game);

        if (kind == MetricKind.Event)
        {
            CheckUnknownKeys(obj, path, ctx, "id", "kind", "per", "on", "where");
            var on = GetRequiredString(obj, "on", path, ctx);
            var where = GetOptionalRef(obj, "where", path, ctx, EventFilterJson.ReadEventFilter);
            return new Metric(id, kind, per, MetricReduce.Last, Value: null, on, where);
        }

        CheckUnknownKeys(obj, path, ctx, "id", "kind", "per", "value", "reduce");
        var reduceDefault = kind == MetricKind.Tally ? MetricReduce.Sum : MetricReduce.Last;
        var reduce = ReadEnum(obj, "reduce", path, ctx, reduceDefault);
        Expr value;
        if (obj.TryGetPropertyValue("value", out var valueNode) && valueNode is not null)
        {
            value = ExprJson.ReadExpr(valueNode, $"{path}/value", ctx);
        }
        else
        {
            ctx.Error("structure.missingField", path, $"'value' is required at '{path}'.");
            value = new ConstExpr(0);
        }

        return new Metric(id, kind, per, reduce, value, On: null, Where: null);
    }

    private static Expectation ReadExpectation(JsonNode? node, string path, ParseContext ctx)
    {
        var obj = AsObject(node, path, ctx);
        CheckUnknownKeys(obj, path, ctx, "id", "value", "equals");
        return new Expectation(
            GetRequiredString(obj, "id", path, ctx),
            GetOptionalRef(obj, "value", path, ctx, ExprJson.ReadExpr) ?? new ConstExpr(0),
            GetOptionalInt(obj, "equals", 0, path, ctx));
    }

    private static NamedCondition ReadNamedCondition(JsonNode? node, string path, ParseContext ctx)
    {
        var obj = AsObject(node, path, ctx);
        CheckUnknownKeys(obj, path, ctx, "id", "holds");
        return new NamedCondition(
            GetRequiredString(obj, "id", path, ctx),
            GetOptionalRef(obj, "holds", path, ctx, ConditionJson.ReadCondition) ?? new AllCond(ImmutableArray<Condition>.Empty));
    }

    public static JsonObject WriteChecksDef(ChecksDef c)
    {
        var obj = new JsonObject();
        if (!c.Expect.IsDefaultOrEmpty)
        {
            obj["expect"] = WriteArray(c.Expect, WriteExpectation);
        }

        if (!c.Invariants.IsDefaultOrEmpty)
        {
            obj["invariants"] = WriteArray(c.Invariants, WriteNamedCondition);
        }

        if (!c.Metrics.IsDefaultOrEmpty)
        {
            obj["metrics"] = WriteArray(c.Metrics, WriteMetric);
        }

        return obj;
    }

    private static JsonObject WriteExpectation(Expectation e) =>
        new() { ["id"] = e.Id, ["value"] = ExprJson.WriteExpr(e.Value), ["equals"] = e.Expected };

    private static JsonObject WriteNamedCondition(NamedCondition n) => new() { ["id"] = n.Id, ["holds"] = ConditionJson.WriteCondition(n.Holds) };

    /// <summary>Canonical output writes only the fields that apply to the kind, so read-back
    /// reconstructs the same Metric: a <c>tally</c>/<c>gauge</c> writes <c>value</c> and the resolved
    /// <c>reduce</c>; an <c>event</c> writes <c>on</c> and any <c>where</c>. <c>per</c> is written only
    /// when it is not the default <c>game</c>.</summary>
    private static JsonObject WriteMetric(Metric m)
    {
        var obj = new JsonObject { ["id"] = m.Id, ["kind"] = EnumToJson(m.Kind) };
        if (m.Per != MetricPer.Game)
        {
            obj["per"] = EnumToJson(m.Per);
        }

        if (m.Kind == MetricKind.Event)
        {
            obj["on"] = m.On ?? "";
            if (m.Where is { } where)
            {
                obj["where"] = EventFilterJson.WriteEventFilter(where);
            }
        }
        else
        {
            if (m.Value is { } value)
            {
                obj["value"] = ExprJson.WriteExpr(value);
            }

            obj["reduce"] = EnumToJson(m.Reduce);
        }

        return obj;
    }
}

/// <summary>Resolves EntityDef.Extends against archetypes, which may themselves extend other
/// archetypes. docs/engine-design/02-types.md: "Props, Values and Conditions merge by key with
/// later entries winning. Abilities concatenate in merge order. Kind and Cost take the last
/// non-null value. Archetypes may extend other archetypes; cycles are a validation error."</summary>
internal static class ArchetypeMerge
{
    public static (ImmutableSortedDictionary<string, EntityDef> Archetypes, ImmutableSortedDictionary<string, EntityDef> Entities) Apply(
        ImmutableSortedDictionary<string, EntityDef> rawArchetypes,
        ImmutableSortedDictionary<string, EntityDef> rawEntities,
        ParseContext ctx)
    {
        var resolved = ImmutableSortedDictionary.CreateBuilder<string, EntityDef>(StringComparer.Ordinal);
        var inProgress = new List<string>();

        EntityDef ResolveArchetype(string name, string path)
        {
            if (resolved.TryGetValue(name, out var cached))
            {
                return cached;
            }

            if (inProgress.Contains(name))
            {
                ctx.Error("flow.archetypeCycle", path, $"Archetype '{name}' extends itself, directly or through others.");
                return Empty(name);
            }

            if (!rawArchetypes.TryGetValue(name, out var raw))
            {
                ctx.Error("references.unknownArchetype", path, $"'{name}' is not a declared archetype, referenced at '{path}'.");
                return Empty(name);
            }

            inProgress.Add(name);
            var merged = MergeChain(name, raw, ResolveArchetype, path);
            inProgress.RemoveAt(inProgress.Count - 1);
            resolved[name] = merged;
            return merged;
        }

        foreach (var name in rawArchetypes.Keys)
        {
            ResolveArchetype(name, $"archetypes/{name}");
        }

        var entities = ImmutableSortedDictionary.CreateBuilder<string, EntityDef>(StringComparer.Ordinal);
        foreach (var (id, raw) in rawEntities)
        {
            entities[id] = MergeChain(id, raw, ResolveArchetype, $"entities/{id}");
        }

        return (resolved.ToImmutable(), entities.ToImmutable());
    }

    private static EntityDef Empty(string id) => new(id, null, ImmutableArray<string>.Empty, EmptyMap<PropValue>(), null, ImmutableArray<Ability>.Empty, EmptyMap<Expr>(), EmptyMap<Condition>());

    private static EntityDef MergeChain(string id, EntityDef self, Func<string, string, EntityDef> resolveArchetype, string path)
    {
        var merged = Empty(id);
        foreach (var parentName in self.Extends)
        {
            merged = Combine(merged, resolveArchetype(parentName, path));
        }

        merged = Combine(merged, self);
        return merged with { Extends = self.Extends };
    }

    private static EntityDef Combine(EntityDef into, EntityDef from) => new(
        into.Id,
        from.Kind ?? into.Kind,
        into.Extends,
        MergeByKey(into.Props, from.Props),
        from.Cost ?? into.Cost,
        into.Abilities.AddRange(from.Abilities),
        MergeByKey(into.Values, from.Values),
        MergeByKey(into.Conditions, from.Conditions));

    private static ImmutableSortedDictionary<string, T> MergeByKey<T>(ImmutableSortedDictionary<string, T> into, ImmutableSortedDictionary<string, T> from)
    {
        var builder = into.ToBuilder();
        foreach (var (key, value) in from)
        {
            builder[key] = value;
        }

        return builder.ToImmutable();
    }
}
