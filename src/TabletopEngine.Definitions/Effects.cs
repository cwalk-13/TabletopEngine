using System.Collections.Immutable;

namespace TabletopEngine.Definitions;

/// <summary>An effect is a JSON tree of op objects, keyed on "op". Data only - no behaviour;
/// TabletopEngine.Core supplies the interpreter. docs/engine-design/01-design.md, Effect
/// vocabulary.</summary>
public abstract record Effect;

public enum IterOrder { Fixed, Chooser }

public enum Position { Default, Top, Bottom }

/// <summary>What forEach walks. JSON: a Target, {"counters": group}, or the string "players".
/// Exactly one field is set.</summary>
public sealed record Iterable(Target? Entities, string? Counters, bool Players);

/// <summary>Counter types to choose among. JSON: a group id ("resource") or a list of counter
/// ids.</summary>
public sealed record CounterSet(string? Group, ImmutableArray<string> Ids);

/// <summary>A contextual discount on a pay op or canPay condition.</summary>
public sealed record Discount(Expr? Any, ImmutableSortedDictionary<string, Expr> Counters, string? Group);

/// <summary>A typed argument for call and emit. Exactly one field is set, chosen by the target
/// parameter's or event field's declared FieldType - see the note on FieldMatch; the same
/// simplification applies here.</summary>
public sealed record Arg(Expr? Number, PlayerRef? Player, Target? Entities, ZoneRef? Zone, CounterRef? Counter, string? Text);

public sealed record Branch(string Id, Condition? Require, Effect Effect);

// Control
public sealed record Seq(ImmutableArray<Effect> Steps) : Effect;
public sealed record If(Condition Cond, Effect Then, Effect? Else) : Effect;
public sealed record May(Effect Effect, PlayerRef? Who, string? Prompt) : Effect;

public sealed record ForEach(
    Iterable Over,
    string Bind,
    Effect Effect,
    IterOrder Order = IterOrder.Fixed,
    PlayerRef? Who = null,
    Expr? Min = null,
    Expr? Max = null,
    string? Prompt = null) : Effect;

public sealed record Repeat(Effect Effect, Expr? Times, Expr? Max, PlayerRef? Who) : Effect;
public sealed record Call(string Procedure, ImmutableSortedDictionary<string, Arg> Args, PlayerRef? As) : Effect;
public sealed record Invoke(EntityRef Target, string Ability, PlayerRef? As) : Effect;

/// <summary>Exactly one of Number/Player/Entities/Zone/Counter/Text is set.</summary>
public sealed record Let(
    string Bind,
    Expr? Number,
    PlayerRef? Player,
    Target? Entities,
    ZoneRef? Zone,
    CounterRef? Counter,
    string? Text) : Effect;

public sealed record Settle() : Effect;

// Choice
public sealed record ChooseEntity(Target From, string Bind, Expr? Min, Expr? Max, PlayerRef? Who, string? Prompt) : Effect;

public sealed record ChooseCounter(
    CounterSet From,
    string Bind,
    Expr? Min,
    Expr? Max,
    bool Distinct,
    HolderRef? HeldBy,
    PlayerRef? Who,
    string? Prompt) : Effect;

public sealed record ChooseNumber(Expr Min, Expr Max, string Bind, PlayerRef? Who, string? Prompt) : Effect;

public sealed record ChooseBranch(ImmutableArray<Branch> Options, Expr? Min, Expr? Max, PlayerRef? Who, string? Prompt) : Effect;

// Change
public sealed record Gain(CounterRef? Counter, Expr? Amount, string? Bag, HolderRef? To) : Effect;
public sealed record Lose(CounterRef? Counter, Expr? Amount, string? Bag, HolderRef? From, bool UpTo) : Effect;
public sealed record Set(HolderRef Of, CounterRef Counter, Expr Value) : Effect;
public sealed record Transfer(HolderRef From, HolderRef To, CounterRef Counter, Expr? Amount) : Effect;
public sealed record Move(Target What, ZoneRef To, Position Position = Position.Default, string? Bind = null) : Effect;
public sealed record Attach(Target What, EntityRef To, ZoneRef Zone, string? Bind) : Effect;
public sealed record Shuffle(ZoneRef Zone) : Effect;
public sealed record Refill(ZoneRef Zone, ZoneRef From) : Effect;
public sealed record Reveal(Target What, PlayerRef? To) : Effect;
public sealed record Roll(Expr Sides, string Bind) : Effect;
public sealed record Pay(EntityRef? For, Cost? Cost, PlayerRef? Payer, Discount? Discount) : Effect;
public sealed record Emit(string Event, ImmutableSortedDictionary<string, Arg> With) : Effect;
