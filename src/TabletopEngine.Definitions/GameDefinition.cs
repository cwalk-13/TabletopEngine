using System.Collections.Immutable;

namespace TabletopEngine.Definitions;

public sealed record GameDefinition(
    GameInfo Game,
    LimitsDef Limits,
    ImmutableArray<CounterDef> Counters,
    ImmutableSortedDictionary<string, ImmutableArray<string>> CounterGroups,
    ImmutableArray<ZoneDef> Zones,
    ImmutableSortedDictionary<string, ImmutableArray<ImmutableArray<int>>> Tables,
    ImmutableSortedDictionary<string, Selector> Selectors,
    ImmutableSortedDictionary<string, EntityDef> Archetypes,
    ImmutableSortedDictionary<string, EntityDef> Entities,
    ImmutableSortedDictionary<string, EventDef> Events,
    ImmutableSortedDictionary<string, ProcedureDef> Procedures,
    ImmutableArray<ActionDef> Actions,
    ImmutableArray<TriggerAbility> Rules,
    FlowDef Flow,
    SetupDef Setup,
    ScoringDef Scoring,
    ChecksDef Checks);

public sealed record GameInfo(
    string Id,
    string Name,
    string Version,
    int Schema,
    ImmutableArray<string> Seats,
    ImmutableArray<string> Kinds);

public sealed record LimitsDef(
    int MaxStepsPerAction = 10_000,
    int MaxTriggersPerAction = 256,
    int MaxStackDepth = 64,
    int MaxActionsPerGame = 5_000);

public enum CounterScope { Player, Entity, Game }

public enum Visibility { Public, Owner, Hidden }

public sealed record CounterDef(
    string Id,
    ImmutableArray<CounterScope> Scope,
    int Min,
    int? Max,
    int Start,
    Visibility Visibility);

public enum ZoneOwnership { Shared, Player }

public enum ZoneLayout { Stack, List, Slots }

public enum ZoneReset { Counters, Host }

public sealed record ZoneDef(
    string Id,
    ZoneOwnership Per,
    ZoneLayout Layout,
    int? Slots,
    Visibility Visibility,
    bool Active,
    ImmutableArray<ZoneReset> Reset);

/// <summary>Exactly one of Text/Number is set; the JSON is a bare string or a bare integer.</summary>
public readonly record struct PropValue(string? Text, int? Number);

public sealed record EntityDef(
    string Id,
    string? Kind,
    ImmutableArray<string> Extends,
    ImmutableSortedDictionary<string, PropValue> Props,
    Cost? Cost,
    ImmutableArray<Ability> Abilities,
    ImmutableSortedDictionary<string, Expr> Values,
    ImmutableSortedDictionary<string, Condition> Conditions);

public enum FieldType { Player, Entity, Zone, Counter, Number, Text }

public sealed record EventDef(ImmutableSortedDictionary<string, FieldType> Fields);

public sealed record ParamDef(string Name, FieldType Kind, bool Optional);

public sealed record ProcedureDef(ImmutableArray<ParamDef> Params, Effect Effect);

public enum ActionSlot { Main, Free }

public sealed record ActionDef(
    string Id,
    ActionSlot Slot,
    ImmutableSortedDictionary<string, Target> Params,
    Condition? Require,
    Effect Effect);

public enum TurnOrder { Alternate }

public enum NoActionPolicy { Skip, EndPhase }

public sealed record TurnsDef(PlayerRef First, TurnOrder Order, NoActionPolicy OnNoAction);

public sealed record PhaseDef(
    string Id,
    ImmutableArray<Effect> OnEnter,
    TurnsDef? Turns,
    Condition? EndWhen,
    ImmutableArray<Effect> OnExit,
    string? Next);

public sealed record FlowDef(string Start, ImmutableArray<PhaseDef> Phases, ImmutableArray<Condition> EndWhen);

public sealed record ComponentDef(
    string Zone,
    string? Def,
    string? Kind,
    ImmutableSortedDictionary<string, PropValue>? Where,
    int Count,
    bool PerSeat);

public sealed record SetupDef(ImmutableArray<ComponentDef> Components, ImmutableArray<Effect> Steps);

public enum WinRule { Highest, Lowest }

public sealed record ScoreLine(string Id, Expr Value);

public sealed record ScoringDef(ImmutableArray<ScoreLine> Lines, ImmutableArray<Expr> Tiebreakers, WinRule Winner);

/// <summary>JSON key "equals"; the property is named Expected because a positional parameter
/// literally named "Equals" collides with object.Equals.</summary>
public sealed record Expectation(string Id, Expr Value, int Expected);

public sealed record NamedCondition(string Id, Condition Holds);

public sealed record ChecksDef(ImmutableArray<Expectation> Expect, ImmutableArray<NamedCondition> Invariants);
