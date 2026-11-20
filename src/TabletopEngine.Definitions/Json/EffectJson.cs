using System.Collections.Immutable;
using System.Text.Json.Nodes;
using static TabletopEngine.Definitions.Json.JsonReading;
using static TabletopEngine.Definitions.Json.JsonWriting;

namespace TabletopEngine.Definitions.Json;

/// <summary>Reads and writes Effect, keyed on "op", plus the small vocabulary types an op's
/// fields use (Iterable, CounterSet, Branch, Arg). docs/engine-design/01-design.md, Effect
/// vocabulary. The dispatch below is a hand-written switch rather than the
/// AllowOutOfOrderMetadataProperties/type-info-modifier mechanism the design doc sketches for
/// System.Text.Json's own polymorphism support — see the build log for why.</summary>
internal static class EffectJson
{
    public static Effect ReadEffect(JsonNode? node, string path, ParseContext ctx)
    {
        var obj = AsObject(node, path, ctx);
        var op = GetRequiredString(obj, "op", path, ctx);

        if (OpCatalog.TryGet(op) is null && op.Length > 0)
        {
            ctx.Error("structure.unknownOp", path, $"'{op}' is not a known op at '{path}'.");
        }

        return op switch
        {
            "seq" => new Seq(GetArray(obj, "steps", path, ctx, ReadEffect)),
            "if" => ReadIf(obj, path, ctx),
            "may" => new May(ReadChildEffect(obj, "effect", path, ctx), GetOptionalRef(obj, "who", path, ctx, ReferenceJson.ReadPlayerRef), GetOptionalString(obj, "prompt")),
            "forEach" => ReadForEach(obj, path, ctx),
            "repeat" => new Repeat(
                ReadChildEffect(obj, "effect", path, ctx),
                GetOptionalRef(obj, "times", path, ctx, ExprJson.ReadExpr),
                GetOptionalRef(obj, "max", path, ctx, ExprJson.ReadExpr),
                GetOptionalRef(obj, "who", path, ctx, ReferenceJson.ReadPlayerRef)),
            "call" => new Call(
                GetRequiredString(obj, "procedure", path, ctx),
                GetStringMap(obj, "args", path, ctx, ReadArg),
                GetOptionalRef(obj, "as", path, ctx, ReferenceJson.ReadPlayerRef)),
            "invoke" => new Invoke(
                GetOptionalRef(obj, "target", path, ctx, ReferenceJson.ReadEntityRef) ?? new EntityRef("$this", null, null),
                GetRequiredString(obj, "ability", path, ctx),
                GetOptionalRef(obj, "as", path, ctx, ReferenceJson.ReadPlayerRef)),
            "let" => ReadLet(obj, path, ctx),
            "settle" => new Settle(),
            "chooseEntity" => new ChooseEntity(
                GetOptionalRef(obj, "from", path, ctx, ReferenceJson.ReadTarget) ?? new Target("$error", null),
                GetRequiredString(obj, "bind", path, ctx),
                GetOptionalRef(obj, "min", path, ctx, ExprJson.ReadExpr),
                GetOptionalRef(obj, "max", path, ctx, ExprJson.ReadExpr),
                GetOptionalRef(obj, "who", path, ctx, ReferenceJson.ReadPlayerRef),
                GetOptionalString(obj, "prompt")),
            "chooseCounter" => new ChooseCounter(
                GetOptionalRef(obj, "from", path, ctx, ReadCounterSet) ?? new CounterSet(null, []),
                GetRequiredString(obj, "bind", path, ctx),
                GetOptionalRef(obj, "min", path, ctx, ExprJson.ReadExpr),
                GetOptionalRef(obj, "max", path, ctx, ExprJson.ReadExpr),
                GetOptionalBool(obj, "distinct", false, path, ctx),
                GetOptionalRef(obj, "heldBy", path, ctx, ReferenceJson.ReadHolderRef),
                GetOptionalRef(obj, "who", path, ctx, ReferenceJson.ReadPlayerRef),
                GetOptionalString(obj, "prompt")),
            "chooseNumber" => new ChooseNumber(
                GetOptionalRef(obj, "min", path, ctx, ExprJson.ReadExpr) ?? new ConstExpr(0),
                GetOptionalRef(obj, "max", path, ctx, ExprJson.ReadExpr) ?? new ConstExpr(0),
                GetRequiredString(obj, "bind", path, ctx),
                GetOptionalRef(obj, "who", path, ctx, ReferenceJson.ReadPlayerRef),
                GetOptionalString(obj, "prompt")),
            "chooseBranch" => new ChooseBranch(
                GetArray(obj, "options", path, ctx, ReadBranch),
                GetOptionalRef(obj, "min", path, ctx, ExprJson.ReadExpr),
                GetOptionalRef(obj, "max", path, ctx, ExprJson.ReadExpr),
                GetOptionalRef(obj, "who", path, ctx, ReferenceJson.ReadPlayerRef),
                GetOptionalString(obj, "prompt")),
            "gain" => new Gain(
                GetOptionalRef(obj, "counter", path, ctx, ReferenceJson.ReadCounterRef),
                GetOptionalRef(obj, "amount", path, ctx, ExprJson.ReadExpr),
                GetOptionalString(obj, "bag"),
                GetOptionalRef(obj, "to", path, ctx, ReferenceJson.ReadHolderRef)),
            "lose" => new Lose(
                GetOptionalRef(obj, "counter", path, ctx, ReferenceJson.ReadCounterRef),
                GetOptionalRef(obj, "amount", path, ctx, ExprJson.ReadExpr),
                GetOptionalString(obj, "bag"),
                GetOptionalRef(obj, "from", path, ctx, ReferenceJson.ReadHolderRef),
                GetOptionalBool(obj, "upTo", false, path, ctx)),
            "set" => new Set(
                GetOptionalRef(obj, "of", path, ctx, ReferenceJson.ReadHolderRef) ?? new HolderRef("$error", null, null),
                GetOptionalRef(obj, "counter", path, ctx, ReferenceJson.ReadCounterRef) ?? new CounterRef("$error", null),
                GetOptionalRef(obj, "value", path, ctx, ExprJson.ReadExpr) ?? new ConstExpr(0)),
            "transfer" => new Transfer(
                GetOptionalRef(obj, "from", path, ctx, ReferenceJson.ReadHolderRef) ?? new HolderRef("$error", null, null),
                GetOptionalRef(obj, "to", path, ctx, ReferenceJson.ReadHolderRef) ?? new HolderRef("$error", null, null),
                GetOptionalRef(obj, "counter", path, ctx, ReferenceJson.ReadCounterRef) ?? new CounterRef("$error", null),
                GetOptionalRef(obj, "amount", path, ctx, ExprJson.ReadExpr)),
            "move" => new Move(
                GetOptionalRef(obj, "what", path, ctx, ReferenceJson.ReadTarget) ?? new Target("$error", null),
                GetOptionalRef(obj, "to", path, ctx, ReferenceJson.ReadZoneRef) ?? new ZoneRef("$error", null, null),
                ReadEnum(obj, "position", path, ctx, Position.Default),
                GetOptionalString(obj, "bind")),
            "attach" => new Attach(
                GetOptionalRef(obj, "what", path, ctx, ReferenceJson.ReadTarget) ?? new Target("$error", null),
                GetOptionalRef(obj, "to", path, ctx, ReferenceJson.ReadEntityRef) ?? new EntityRef("$error", null, null),
                GetOptionalRef(obj, "zone", path, ctx, ReferenceJson.ReadZoneRef) ?? new ZoneRef("$error", null, null),
                GetOptionalString(obj, "bind")),
            "shuffle" => new Shuffle(GetOptionalRef(obj, "zone", path, ctx, ReferenceJson.ReadZoneRef) ?? new ZoneRef("$error", null, null)),
            "refill" => new Refill(
                GetOptionalRef(obj, "zone", path, ctx, ReferenceJson.ReadZoneRef) ?? new ZoneRef("$error", null, null),
                GetOptionalRef(obj, "from", path, ctx, ReferenceJson.ReadZoneRef) ?? new ZoneRef("$error", null, null)),
            "reveal" => new Reveal(
                GetOptionalRef(obj, "what", path, ctx, ReferenceJson.ReadTarget) ?? new Target("$error", null),
                GetOptionalRef(obj, "to", path, ctx, ReferenceJson.ReadPlayerRef)),
            "roll" => new Roll(
                GetOptionalRef(obj, "sides", path, ctx, ExprJson.ReadExpr) ?? new ConstExpr(6),
                GetRequiredString(obj, "bind", path, ctx)),
            "pay" => new Pay(
                GetOptionalRef(obj, "for", path, ctx, ReferenceJson.ReadEntityRef),
                GetOptionalRef(obj, "cost", path, ctx, AbilityJson.ReadCost),
                GetOptionalRef(obj, "payer", path, ctx, ReferenceJson.ReadPlayerRef),
                GetOptionalRef(obj, "discount", path, ctx, ConditionJson.ReadDiscount)),
            "emit" => new Emit(GetRequiredString(obj, "event", path, ctx), GetStringMap(obj, "with", path, ctx, ReadArg)),
            _ => new Seq(ImmutableArray<Effect>.Empty),
        };
    }

    private static Effect ReadChildEffect(JsonObject obj, string key, string path, ParseContext ctx) =>
        GetOptionalRef(obj, key, path, ctx, ReadEffect) ?? new Seq(ImmutableArray<Effect>.Empty);

    private static If ReadIf(JsonObject obj, string path, ParseContext ctx) => new(
        GetOptionalRef(obj, "cond", path, ctx, ConditionJson.ReadCondition) ?? new AllCond(ImmutableArray<Condition>.Empty),
        ReadChildEffect(obj, "then", path, ctx),
        GetOptionalRef(obj, "else", path, ctx, ReadEffect));

    private static ForEach ReadForEach(JsonObject obj, string path, ParseContext ctx) => new(
        GetOptionalRef(obj, "over", path, ctx, ReadIterable) ?? new Iterable(null, null, true),
        GetRequiredString(obj, "bind", path, ctx),
        ReadChildEffect(obj, "effect", path, ctx),
        ReadEnum(obj, "order", path, ctx, IterOrder.Fixed),
        GetOptionalRef(obj, "who", path, ctx, ReferenceJson.ReadPlayerRef),
        GetOptionalRef(obj, "min", path, ctx, ExprJson.ReadExpr),
        GetOptionalRef(obj, "max", path, ctx, ExprJson.ReadExpr),
        GetOptionalString(obj, "prompt"));

    private static Let ReadLet(JsonObject obj, string path, ParseContext ctx)
    {
        var bind = GetRequiredString(obj, "bind", path, ctx);
        if (obj.TryGetPropertyValue("number", out var numberNode))
        {
            return new Let(bind, ExprJson.ReadExpr(numberNode, $"{path}/number", ctx), null, null, null, null, null);
        }

        if (obj.TryGetPropertyValue("player", out var playerNode))
        {
            return new Let(bind, null, ReferenceJson.ReadPlayerRef(playerNode, $"{path}/player", ctx), null, null, null, null);
        }

        if (obj.TryGetPropertyValue("entities", out var entitiesNode))
        {
            return new Let(bind, null, null, ReferenceJson.ReadTarget(entitiesNode, $"{path}/entities", ctx), null, null, null);
        }

        if (obj.TryGetPropertyValue("zone", out var zoneNode))
        {
            return new Let(bind, null, null, null, ReferenceJson.ReadZoneRef(zoneNode, $"{path}/zone", ctx), null, null);
        }

        if (obj.TryGetPropertyValue("counter", out var counterNode))
        {
            return new Let(bind, null, null, null, null, ReferenceJson.ReadCounterRef(counterNode, $"{path}/counter", ctx), null);
        }

        if (obj.TryGetPropertyValue("text", out var textNode))
        {
            return new Let(bind, null, null, null, null, null, AsString(textNode, $"{path}/text", ctx));
        }

        ctx.Error("structure.invalidLet", path, $"'let' needs one of number/player/entities/zone/counter/text at '{path}'.");
        return new Let(bind, new ConstExpr(0), null, null, null, null, null);
    }

    public static Iterable ReadIterable(JsonNode? node, string path, ParseContext ctx)
    {
        if (node is JsonValue v && v.TryGetValue(out string? s) && s == "players")
        {
            return new Iterable(null, null, true);
        }

        if (node is JsonObject obj && obj.TryGetPropertyValue("counters", out var countersNode))
        {
            return new Iterable(null, AsString(countersNode, $"{path}/counters", ctx), false);
        }

        return new Iterable(ReferenceJson.ReadTarget(node, path, ctx), null, false);
    }

    public static JsonNode WriteIterable(Iterable it)
    {
        if (it.Players)
        {
            return JsonValue.Create("players")!;
        }

        if (it.Counters is { } c)
        {
            return new JsonObject { ["counters"] = c };
        }

        return it.Entities is { } e ? ReferenceJson.WriteTarget(e) : JsonValue.Create("$error")!;
    }

    public static CounterSet ReadCounterSet(JsonNode? node, string path, ParseContext ctx)
    {
        if (node is JsonValue v && v.TryGetValue(out string? s) && s is not null)
        {
            return new CounterSet(s, ImmutableArray<string>.Empty);
        }

        if (node is JsonArray array)
        {
            var builder = ImmutableArray.CreateBuilder<string>(array.Count);
            for (var i = 0; i < array.Count; i++)
            {
                builder.Add(AsString(array[i], $"{path}/{i}", ctx));
            }

            return new CounterSet(null, builder.ToImmutable());
        }

        ctx.Error("structure.expectedCounterSet", path, $"Expected a group id or a list of counter ids at '{path}'.");
        return new CounterSet(null, ImmutableArray<string>.Empty);
    }

    public static JsonNode WriteCounterSet(CounterSet cs) => cs.Group is { } g ? JsonValue.Create(g)! : WriteStringArray(cs.Ids);

    public static Branch ReadBranch(JsonNode? node, string path, ParseContext ctx)
    {
        var obj = AsObject(node, path, ctx);
        CheckUnknownKeys(obj, path, ctx, "id", "require", "effect");
        var id = GetRequiredString(obj, "id", path, ctx);
        var require = GetOptionalRef(obj, "require", path, ctx, ConditionJson.ReadCondition);
        var effect = ReadChildEffect(obj, "effect", path, ctx);
        return new Branch(id, require, effect);
    }

    public static JsonObject WriteBranch(Branch b)
    {
        var obj = new JsonObject { ["id"] = b.Id };
        if (b.Require is { } r)
        {
            obj["require"] = ConditionJson.WriteCondition(r);
        }

        obj["effect"] = WriteEffect(b.Effect);
        return obj;
    }

    /// <summary>A typed argument for call/emit. The declared FieldType of the target parameter
    /// or event field resolves which Arg field is meant; that context is not available here, so
    /// an ambiguous bare string is kept as Text. See the Arg doc comment and the build log.</summary>
    public static Arg ReadArg(JsonNode? node, string path, ParseContext ctx)
    {
        if (node is JsonValue v)
        {
            if (v.TryGetValue(out int i))
            {
                return new Arg(new ConstExpr(i), null, null, null, null, null);
            }

            if (v.TryGetValue(out string? s) && s is not null)
            {
                return new Arg(null, null, null, null, null, s);
            }
        }

        if (node is JsonObject obj)
        {
            if (obj.ContainsKey("ownerOf") || obj.ContainsKey("zoneOwnerOf") || obj.ContainsKey("opponentOf"))
            {
                return new Arg(null, ReferenceJson.ReadPlayerRef(node, path, ctx), null, null, null, null);
            }

            if (obj.ContainsKey("zone") || obj.ContainsKey("zoneOf"))
            {
                return new Arg(null, null, null, ReferenceJson.ReadZoneRef(node, path, ctx), null, null);
            }

            if (IsExprHead(obj))
            {
                return new Arg(ExprJson.ReadExpr(node, path, ctx), null, null, null, null, null);
            }

            return new Arg(null, null, ReferenceJson.ReadTarget(node, path, ctx), null, null, null);
        }

        ctx.Error("structure.expectedArg", path, $"Expected an argument value at '{path}'.");
        return new Arg(null, null, null, null, null, "");
    }

    private static bool IsExprHead(JsonObject obj)
    {
        foreach (var key in ExprHeadKeys)
        {
            if (obj.ContainsKey(key))
            {
                return true;
            }
        }

        return false;
    }

    private static readonly string[] ExprHeadKeys =
        ["var", "count", "counter", "counterSum", "counterTypes", "sum", "groups", "components", "diameter", "pattern", "prop", "value", "add", "sub", "mul", "div", "min", "max"];

    public static JsonNode WriteArg(Arg a)
    {
        if (a.Number is { } n)
        {
            return ExprJson.WriteExpr(n);
        }

        if (a.Player is { } p)
        {
            return ReferenceJson.WritePlayerRef(p);
        }

        if (a.Entities is { } e)
        {
            return ReferenceJson.WriteTarget(e);
        }

        if (a.Zone is { } z)
        {
            return ReferenceJson.WriteZoneRef(z);
        }

        if (a.Counter is { } c)
        {
            return ReferenceJson.WriteCounterRef(c);
        }

        return JsonValue.Create(a.Text ?? "")!;
    }

    public static JsonObject WriteEffect(Effect effect)
    {
        return effect switch
        {
            Seq s => Wrap("seq", new JsonObject { ["steps"] = WriteArray(s.Steps, WriteEffect) }),
            If i => Wrap("if", WriteIfBody(i)),
            May m => Wrap("may", WriteMayBody(m)),
            ForEach f => Wrap("forEach", WriteForEachBody(f)),
            Repeat r => Wrap("repeat", WriteRepeatBody(r)),
            Call c => Wrap("call", WriteCallBody(c)),
            Invoke iv => Wrap("invoke", WriteInvokeBody(iv)),
            Let l => Wrap("let", WriteLetBody(l)),
            Settle => Wrap("settle", new JsonObject()),
            ChooseEntity ce => Wrap("chooseEntity", WriteChooseEntityBody(ce)),
            ChooseCounter cc => Wrap("chooseCounter", WriteChooseCounterBody(cc)),
            ChooseNumber cn => Wrap("chooseNumber", WriteChooseNumberBody(cn)),
            ChooseBranch cb => Wrap("chooseBranch", WriteChooseBranchBody(cb)),
            Gain g => Wrap("gain", WriteGainBody(g)),
            Lose l => Wrap("lose", WriteLoseBody(l)),
            Set s => Wrap("set", new JsonObject { ["of"] = ReferenceJson.WriteHolderRef(s.Of), ["counter"] = ReferenceJson.WriteCounterRef(s.Counter), ["value"] = ExprJson.WriteExpr(s.Value) }),
            Transfer t => Wrap("transfer", WriteTransferBody(t)),
            Move mv => Wrap("move", WriteMoveBody(mv)),
            Attach at => Wrap("attach", WriteAttachBody(at)),
            Shuffle sh => Wrap("shuffle", new JsonObject { ["zone"] = ReferenceJson.WriteZoneRef(sh.Zone) }),
            Refill rf => Wrap("refill", new JsonObject { ["zone"] = ReferenceJson.WriteZoneRef(rf.Zone), ["from"] = ReferenceJson.WriteZoneRef(rf.From) }),
            Reveal rv => Wrap("reveal", WriteRevealBody(rv)),
            Roll ro => Wrap("roll", new JsonObject { ["sides"] = ExprJson.WriteExpr(ro.Sides), ["bind"] = ro.Bind }),
            Pay pa => Wrap("pay", WritePayBody(pa)),
            Emit em => Wrap("emit", new JsonObject { ["event"] = em.Event, ["with"] = WriteStringMap(em.With, WriteArg) }),
            _ => throw new NotSupportedException($"Unknown Effect type '{effect.GetType()}'."),
        };
    }

    private static JsonObject Wrap(string op, JsonObject body)
    {
        body.Insert(0, "op", JsonValue.Create(op));
        return body;
    }

    private static JsonObject WriteIfBody(If i)
    {
        var obj = new JsonObject { ["cond"] = ConditionJson.WriteCondition(i.Cond), ["then"] = WriteEffect(i.Then) };
        if (i.Else is { } e)
        {
            obj["else"] = WriteEffect(e);
        }

        return obj;
    }

    private static JsonObject WriteMayBody(May m)
    {
        var obj = new JsonObject { ["effect"] = WriteEffect(m.Effect) };
        if (m.Who is { } w)
        {
            obj["who"] = ReferenceJson.WritePlayerRef(w);
        }

        if (m.Prompt is { } p)
        {
            obj["prompt"] = p;
        }

        return obj;
    }

    private static JsonObject WriteForEachBody(ForEach f)
    {
        var obj = new JsonObject
        {
            ["over"] = WriteIterable(f.Over),
            ["bind"] = f.Bind,
            ["effect"] = WriteEffect(f.Effect),
        };

        if (f.Order != IterOrder.Fixed)
        {
            obj["order"] = EnumToJson(f.Order);
        }

        if (f.Who is { } w)
        {
            obj["who"] = ReferenceJson.WritePlayerRef(w);
        }

        if (f.Min is { } min)
        {
            obj["min"] = ExprJson.WriteExpr(min);
        }

        if (f.Max is { } max)
        {
            obj["max"] = ExprJson.WriteExpr(max);
        }

        if (f.Prompt is { } prompt)
        {
            obj["prompt"] = prompt;
        }

        return obj;
    }

    private static JsonObject WriteRepeatBody(Repeat r)
    {
        var obj = new JsonObject { ["effect"] = WriteEffect(r.Effect) };
        if (r.Times is { } times)
        {
            obj["times"] = ExprJson.WriteExpr(times);
        }

        if (r.Max is { } max)
        {
            obj["max"] = ExprJson.WriteExpr(max);
        }

        if (r.Who is { } who)
        {
            obj["who"] = ReferenceJson.WritePlayerRef(who);
        }

        return obj;
    }

    private static JsonObject WriteCallBody(Call c)
    {
        var obj = new JsonObject { ["procedure"] = c.Procedure };
        if (!c.Args.IsEmpty)
        {
            obj["args"] = WriteStringMap(c.Args, WriteArg);
        }

        if (c.As is { } a)
        {
            obj["as"] = ReferenceJson.WritePlayerRef(a);
        }

        return obj;
    }

    private static JsonObject WriteInvokeBody(Invoke iv)
    {
        var obj = new JsonObject { ["target"] = ReferenceJson.WriteEntityRef(iv.Target), ["ability"] = iv.Ability };
        if (iv.As is { } a)
        {
            obj["as"] = ReferenceJson.WritePlayerRef(a);
        }

        return obj;
    }

    private static JsonObject WriteLetBody(Let l)
    {
        var obj = new JsonObject { ["bind"] = l.Bind };
        if (l.Number is { } n)
        {
            obj["number"] = ExprJson.WriteExpr(n);
        }
        else if (l.Player is { } p)
        {
            obj["player"] = ReferenceJson.WritePlayerRef(p);
        }
        else if (l.Entities is { } e)
        {
            obj["entities"] = ReferenceJson.WriteTarget(e);
        }
        else if (l.Zone is { } z)
        {
            obj["zone"] = ReferenceJson.WriteZoneRef(z);
        }
        else if (l.Counter is { } c)
        {
            obj["counter"] = ReferenceJson.WriteCounterRef(c);
        }
        else if (l.Text is { } t)
        {
            obj["text"] = t;
        }

        return obj;
    }

    private static JsonObject WriteChooseEntityBody(ChooseEntity ce)
    {
        var obj = new JsonObject { ["from"] = ReferenceJson.WriteTarget(ce.From), ["bind"] = ce.Bind };
        AddChoiceTail(obj, ce.Min, ce.Max, ce.Who, ce.Prompt);
        return obj;
    }

    private static JsonObject WriteChooseCounterBody(ChooseCounter cc)
    {
        var obj = new JsonObject { ["from"] = WriteCounterSet(cc.From), ["bind"] = cc.Bind };
        if (cc.Distinct)
        {
            obj["distinct"] = true;
        }

        if (cc.HeldBy is { } heldBy)
        {
            obj["heldBy"] = ReferenceJson.WriteHolderRef(heldBy);
        }

        AddChoiceTail(obj, cc.Min, cc.Max, cc.Who, cc.Prompt);
        return obj;
    }

    private static JsonObject WriteChooseNumberBody(ChooseNumber cn)
    {
        var obj = new JsonObject { ["min"] = ExprJson.WriteExpr(cn.Min), ["max"] = ExprJson.WriteExpr(cn.Max), ["bind"] = cn.Bind };
        if (cn.Who is { } who)
        {
            obj["who"] = ReferenceJson.WritePlayerRef(who);
        }

        if (cn.Prompt is { } prompt)
        {
            obj["prompt"] = prompt;
        }

        return obj;
    }

    private static JsonObject WriteChooseBranchBody(ChooseBranch cb)
    {
        var obj = new JsonObject { ["options"] = WriteArray(cb.Options, WriteBranch) };
        AddChoiceTail(obj, cb.Min, cb.Max, cb.Who, cb.Prompt);
        return obj;
    }

    private static void AddChoiceTail(JsonObject obj, Expr? min, Expr? max, PlayerRef? who, string? prompt)
    {
        if (min is { } m)
        {
            obj["min"] = ExprJson.WriteExpr(m);
        }

        if (max is { } mx)
        {
            obj["max"] = ExprJson.WriteExpr(mx);
        }

        if (who is { } w)
        {
            obj["who"] = ReferenceJson.WritePlayerRef(w);
        }

        if (prompt is { } p)
        {
            obj["prompt"] = p;
        }
    }

    private static JsonObject WriteGainBody(Gain g)
    {
        var obj = new JsonObject();
        if (g.Counter is { } c)
        {
            obj["counter"] = ReferenceJson.WriteCounterRef(c);
        }

        if (g.Amount is { } a)
        {
            obj["amount"] = ExprJson.WriteExpr(a);
        }

        if (g.Bag is { } b)
        {
            obj["bag"] = b;
        }

        if (g.To is { } t)
        {
            obj["to"] = ReferenceJson.WriteHolderRef(t);
        }

        return obj;
    }

    private static JsonObject WriteLoseBody(Lose l)
    {
        var obj = new JsonObject();
        if (l.Counter is { } c)
        {
            obj["counter"] = ReferenceJson.WriteCounterRef(c);
        }

        if (l.Amount is { } a)
        {
            obj["amount"] = ExprJson.WriteExpr(a);
        }

        if (l.Bag is { } b)
        {
            obj["bag"] = b;
        }

        if (l.From is { } f)
        {
            obj["from"] = ReferenceJson.WriteHolderRef(f);
        }

        if (l.UpTo)
        {
            obj["upTo"] = true;
        }

        return obj;
    }

    private static JsonObject WriteTransferBody(Transfer t)
    {
        var obj = new JsonObject
        {
            ["from"] = ReferenceJson.WriteHolderRef(t.From),
            ["to"] = ReferenceJson.WriteHolderRef(t.To),
            ["counter"] = ReferenceJson.WriteCounterRef(t.Counter),
        };

        if (t.Amount is { } a)
        {
            obj["amount"] = ExprJson.WriteExpr(a);
        }

        return obj;
    }

    private static JsonObject WriteMoveBody(Move m)
    {
        var obj = new JsonObject { ["what"] = ReferenceJson.WriteTarget(m.What), ["to"] = ReferenceJson.WriteZoneRef(m.To) };
        if (m.Position != Position.Default)
        {
            obj["position"] = EnumToJson(m.Position);
        }

        if (m.Bind is { } b)
        {
            obj["bind"] = b;
        }

        return obj;
    }

    private static JsonObject WriteAttachBody(Attach a)
    {
        var obj = new JsonObject
        {
            ["what"] = ReferenceJson.WriteTarget(a.What),
            ["to"] = ReferenceJson.WriteEntityRef(a.To),
            ["zone"] = ReferenceJson.WriteZoneRef(a.Zone),
        };

        if (a.Bind is { } b)
        {
            obj["bind"] = b;
        }

        return obj;
    }

    private static JsonObject WriteRevealBody(Reveal r)
    {
        var obj = new JsonObject { ["what"] = ReferenceJson.WriteTarget(r.What) };
        if (r.To is { } to)
        {
            obj["to"] = ReferenceJson.WritePlayerRef(to);
        }

        return obj;
    }

    private static JsonObject WritePayBody(Pay p)
    {
        var obj = new JsonObject();
        if (p.For is { } f)
        {
            obj["for"] = ReferenceJson.WriteEntityRef(f);
        }

        if (p.Cost is { } c)
        {
            obj["cost"] = AbilityJson.WriteCost(c);
        }

        if (p.Payer is { } payer)
        {
            obj["payer"] = ReferenceJson.WritePlayerRef(payer);
        }

        if (p.Discount is { } discount)
        {
            obj["discount"] = ConditionJson.WriteDiscount(discount);
        }

        return obj;
    }
}
