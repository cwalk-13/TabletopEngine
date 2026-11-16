# Types

Every core type as a C# record, with all fields, types and nullability. These replace the sketches in the Design tab where they differ.

## Conventions

- **Assemblies.** `TabletopEngine.Definitions` holds every type under "Definition types", "Vocabulary types" and "Argument types". `TabletopEngine`.Core holds the runtime types. Namespaces match assembly names.
- **Records.** Every type is a `sealed record`, or a `readonly record struct` for ids, with init-only positional properties. Collections are `ImmutableArray<T>`, `ImmutableList<T>` or `ImmutableSortedDictionary<TKey, TValue>` with ordinal comparers. A missing JSON array or map reads as empty, never null.
- **Nullability.** `T?` means the JSON field is optional. A parameter with a default value is optional and takes that default. Everything else is required.
- **JSON names.** Properties are camelCase and enums are camelCase strings. Unknown properties are an error. Definition files may contain `//` comments and trailing commas; states and records may not.
- **Polymorphism.** `Effect` keys on `"op"`. `Ability` and `CostChange` key on `"type"`. `Expr`, `Condition` and the reference types use small custom converters, described beside each type.
- **One-or-many.** Where a field is marked *one-or-many*, JSON may give a single value in place of an array.

```csharp
public readonly record struct PlayerId(string Value) : IComparable<PlayerId>;   // a seat id from the definition; JSON "hare"
public readonly record struct EntityId(int Value) : IComparable<EntityId>;      // JSON "e17"; assigned 1..N in component order
public readonly record struct ZoneId(string Value) : IComparable<ZoneId>;       // JSON "deck" or "hand:hare"
```

Each id has a converter that reads and writes the string form, including as a dictionary key. Strings compare ordinally and entity ids numerically.

## Definition types

```csharp
public sealed record GameDefinition(
    GameInfo Game,
    LimitsDef Limits,                                                        // optional as a whole; defaults below
    ImmutableArray<CounterDef> Counters,
    ImmutableSortedDictionary<string, ImmutableArray<string>> CounterGroups, // group id -> counter ids
    ImmutableArray<ZoneDef> Zones,
    ImmutableSortedDictionary<string, ImmutableArray<ImmutableArray<int>>> Tables,   // table id -> row -> integers
    ImmutableSortedDictionary<string, Selector> Selectors,                   // named selectors
    ImmutableSortedDictionary<string, EntityDef> Archetypes,
    ImmutableSortedDictionary<string, EntityDef> Entities,
    ImmutableSortedDictionary<string, EventDef> Events,                      // game-declared bus events
    ImmutableSortedDictionary<string, ProcedureDef> Procedures,
    ImmutableArray<ActionDef> Actions,
    ImmutableArray<TriggerAbility> Rules,                                    // game-level triggers
    FlowDef Flow,
    SetupDef Setup,
    ScoringDef Scoring,
    ChecksDef Checks);

public sealed record GameInfo(
    string Id,
    string Name,
    string Version,
    int Schema,                                   // definition format version; this spec is 1
    ImmutableArray<string> Seats,                 // seat ids in turn order; at least one
    ImmutableArray<string> Kinds);                // the entity kinds this game uses

public sealed record LimitsDef(
    int MaxStepsPerAction = 10_000,
    int MaxTriggersPerAction = 256,
    int MaxStackDepth = 64,
    int MaxActionsPerGame = 5_000);

public sealed record CounterDef(
    string Id,
    ImmutableArray<CounterScope> Scope,           // where it may live; at least one
    int Min = 0,
    int? Max = null,
    int Start = 0,                                // initial value in player and game scope
    Visibility Visibility = Visibility.Public);
public enum CounterScope { Player, Entity, Game }
public enum Visibility { Public, Owner, Hidden }

public sealed record ZoneDef(
    string Id,
    ZoneOwnership Per = ZoneOwnership.Shared,     // Player: one zone per seat, with id "<id>:<seat>"
    ZoneLayout Layout = ZoneLayout.List,
    int? Slots = null,                            // required when Layout is Slots
    Visibility Visibility = Visibility.Public,
    bool Active = false,                          // triggers, cost modifiers and granted actions are live here
    ImmutableArray<ZoneReset> Reset = default);   // applied to an entity as it enters
public enum ZoneOwnership { Shared, Player }
public enum ZoneLayout { Stack, List, Slots }     // Stack: index 0 is the top. List: insertion order. Slots: fixed positions.
public enum ZoneReset { Counters, Host }

public sealed record EntityDef(
    string Id,                                    // the map key; not repeated inside the JSON object
    string? Kind,                                 // required once archetypes are merged; optional on an archetype
    ImmutableArray<string> Extends,               // archetype ids, merged left to right, then this definition
    ImmutableSortedDictionary<string, PropValue> Props,
    Cost? Cost,
    ImmutableArray<Ability> Abilities,
    ImmutableSortedDictionary<string, Expr> Values,            // named numbers, e.g. "bonus"
    ImmutableSortedDictionary<string, Condition> Conditions);  // named tests, e.g. "requirement"
public readonly record struct PropValue(string? Text, int? Number);   // exactly one is set; JSON string or integer

public sealed record EventDef(ImmutableSortedDictionary<string, FieldType> Fields);
public enum FieldType { Player, Entity, Zone, Counter, Number, Text }

public sealed record ProcedureDef(ImmutableArray<ParamDef> Params, Effect Effect);
public sealed record ParamDef(string Name, FieldType Kind, bool Optional = false);   // Entity means a list of entities; an omitted optional Number is 0

public sealed record ActionDef(
    string Id,
    ActionSlot Slot,
    ImmutableSortedDictionary<string, Target> Params,   // name -> candidates; a legal action binds one entity per param
    Condition? Require,
    Effect Effect);
public enum ActionSlot { Main, Free }

public sealed record FlowDef(
    string Start,
    ImmutableArray<PhaseDef> Phases,
    ImmutableArray<Condition> EndWhen);           // game-level end conditions, checked whenever the machine is idle

public sealed record PhaseDef(
    string Id,
    ImmutableArray<Effect> OnEnter,
    TurnsDef? Turns,                              // null: the phase has no player turns
    Condition? EndWhen,                           // checked after OnEnter and after every turn
    ImmutableArray<Effect> OnExit,
    string? Next);                                // null: the game ends when this phase ends
public sealed record TurnsDef(
    PlayerRef First,
    TurnOrder Order = TurnOrder.Alternate,
    NoActionPolicy OnNoAction = NoActionPolicy.Skip);
public enum TurnOrder { Alternate }               // seat order, wrapping, starting at First
public enum NoActionPolicy { Skip, EndPhase }

public sealed record SetupDef(ImmutableArray<ComponentDef> Components, ImmutableArray<Effect> Steps);
public sealed record ComponentDef(
    string Zone,                                  // a zone id; for a per-player zone "<id>:<seat>", or the bare id with PerSeat
    string? Def = null,                           // one entity definition id ...
    string? Kind = null,                          // ... or every definition of this kind, in id order
    ImmutableSortedDictionary<string, PropValue>? Where = null,   // filter used with Kind
    int Count = 1,                                // copies of each definition
    bool PerSeat = false);                        // make Count copies for every seat, owned by that seat

public sealed record ScoringDef(
    ImmutableArray<ScoreLine> Lines,
    ImmutableArray<Expr> Tiebreakers,             // compared in order when totals tie
    WinRule Winner = WinRule.Highest);
public sealed record ScoreLine(string Id, Expr Value);   // evaluated once per seat with $you set to that seat
public enum WinRule { Highest, Lowest }

public sealed record ChecksDef(ImmutableArray<Expectation> Expect, ImmutableArray<NamedCondition> Invariants);
public sealed record Expectation(string Id, Expr Value, int Equals);   // static: evaluated on the components before any setup step
public sealed record NamedCondition(string Id, Condition Holds);       // dynamic: checked by the simulator after every action
```

Archetype merge, applied at load: for each name in `Extends`, left to right, then the definition itself. `Props`, `Values` and `Conditions` merge by key with later entries winning. `Abilities` concatenate in merge order. `Kind` and `Cost` take the last non-null value. Archetypes may extend other archetypes; cycles are a validation error.

An entity created in a per-player zone is owned by that seat for the whole game. An entity created in a shared zone has no owner.

## Vocabulary types

The 25 ops, one record each. Field meanings, defaults and behaviour are in the Op reference tab. The quoted name after each record is its `"op"` value.

```csharp
public abstract record Effect;               // polymorphic on "op"; derived types are registered from OpCatalog

// Control
public sealed record Seq(ImmutableArray<Effect> Steps) : Effect;                                         // "seq"
public sealed record If(Condition Cond, Effect Then, Effect? Else) : Effect;                             // "if"
public sealed record May(Effect Effect, PlayerRef? Who, string? Prompt) : Effect;                        // "may"
public sealed record ForEach(Iterable Over, string Bind, Effect Effect,
                             IterOrder Order = IterOrder.Fixed, PlayerRef? Who = null,
                             Expr? Min = null, Expr? Max = null, string? Prompt = null) : Effect;        // "forEach"
public sealed record Repeat(Effect Effect, Expr? Times, Expr? Max, PlayerRef? Who) : Effect;            // "repeat"
public sealed record Call(string Procedure, ImmutableSortedDictionary<string, Arg> Args, PlayerRef? As) : Effect;   // "call"
public sealed record Invoke(EntityRef Target, string Ability, PlayerRef? As) : Effect;                   // "invoke"
public sealed record Let(string Bind, Expr? Number, PlayerRef? Player, Target? Entities,
                         ZoneRef? Zone, CounterRef? Counter, string? Text) : Effect;                     // "let"; exactly one value field
public sealed record Settle() : Effect;                                                                  // "settle"

// Choice
public sealed record ChooseEntity(Target From, string Bind, Expr? Min, Expr? Max,
                                  PlayerRef? Who, string? Prompt) : Effect;                              // "chooseEntity"
public sealed record ChooseCounter(CounterSet From, string Bind, Expr? Min, Expr? Max,
                                   bool Distinct, HolderRef? HeldBy,
                                   PlayerRef? Who, string? Prompt) : Effect;                             // "chooseCounter"
public sealed record ChooseNumber(Expr Min, Expr Max, string Bind,
                                  PlayerRef? Who, string? Prompt) : Effect;                              // "chooseNumber"
public sealed record ChooseBranch(ImmutableArray<Branch> Options, Expr? Min, Expr? Max,
                                  PlayerRef? Who, string? Prompt) : Effect;                              // "chooseBranch"
public sealed record Branch(string Id, Condition? Require, Effect Effect);

// Change
public sealed record Gain(CounterRef? Counter, Expr? Amount, string? Bag, HolderRef? To) : Effect;                 // "gain"
public sealed record Lose(CounterRef? Counter, Expr? Amount, string? Bag, HolderRef? From, bool UpTo) : Effect;    // "lose"
public sealed record Set(HolderRef Of, CounterRef Counter, Expr Value) : Effect;                                   // "set"
public sealed record Transfer(HolderRef From, HolderRef To, CounterRef Counter, Expr? Amount) : Effect;            // "transfer"
public sealed record Move(Target What, ZoneRef To, Position Position = Position.Default, string? Bind = null) : Effect;   // "move"
public sealed record Attach(Target What, EntityRef To, ZoneRef Zone, string? Bind) : Effect;                       // "attach"
public sealed record Shuffle(ZoneRef Zone) : Effect;                                                               // "shuffle"
public sealed record Refill(ZoneRef Zone, ZoneRef From) : Effect;                                                  // "refill"
public sealed record Reveal(Target What, PlayerRef? To) : Effect;                                                  // "reveal"; To null = every seat
public sealed record Roll(Expr Sides, string Bind) : Effect;                                                       // "roll"
public sealed record Pay(EntityRef? For, Cost? Cost, PlayerRef? Payer, Discount? Discount) : Effect;               // "pay"
public sealed record Emit(string Event, ImmutableSortedDictionary<string, Arg> With) : Effect;                     // "emit"

public enum IterOrder { Fixed, Chooser }
public enum Position { Default, Top, Bottom }

// What forEach walks. JSON: a Target, or {"counters": "<group>"}, or the string "players". Exactly one is set.
public sealed record Iterable(Target? Entities, string? Counters, bool Players);

// Counter types to choose among. JSON: a group id ("resource") or a list of counter ids.
public sealed record CounterSet(string? Group, ImmutableArray<string> Ids);

// A contextual discount on a pay op.
public sealed record Discount(Expr? Any, ImmutableSortedDictionary<string, Expr> Counters, string? Group);

// A typed argument for call and emit. Exactly one field is set; which one is fixed by the
// parameter's or event field's declared FieldType, so JSON gives the bare value.
public sealed record Arg(Expr? Number, PlayerRef? Player, Target? Entities, ZoneRef? Zone, CounterRef? Counter, string? Text);
```

Abilities and costs:

```csharp
public abstract record Ability;              // polymorphic on "type"
public sealed record NamedAbility(string Name, Effect Effect) : Ability;                         // "named"
public sealed record TriggerAbility(string On, EventFilter? Where, Condition? If, Effect Effect) : Ability;   // "trigger"
public sealed record CostModifierAbility(
    string Id,                               // unique on its entity definition
    CostChange Change,
    string? Group,                           // at most one modifier per group in a payment
    Target? AppliesTo,                       // the entity being paid for must match; null = anything
    Condition? Require,
    Price? Price,                            // what using the modifier costs
    Effect? OnUse) : Ability;                // "costModifier"; OnUse runs after the payment commits
public sealed record ActionAbility(ActionDef Action) : Ability;                                  // "action"

public sealed record Cost(
    ImmutableSortedDictionary<string, int> Counters,   // paid from the payer's own counters; the only part discounts touch
    ImmutableArray<GiveUp> GiveUp);                    // entities the payer must surrender
public sealed record GiveUp(Target From, ZoneRef To, int Count = 1, EntityRef? Under = null);   // Under: attach beneath this entity
public sealed record Price(ImmutableArray<Charge> Counters, ImmutableArray<GiveUp> GiveUp);
public sealed record Charge(HolderRef From, string Counter, int Amount = 1);

public abstract record CostChange;           // polymorphic on "type"
public sealed record ReduceCost(ImmutableSortedDictionary<string, int> Counters, int Any = 0) : CostChange;   // "reduce"
public sealed record SubstituteCost(string Group, int Count = 1) : CostChange;                                 // "substitute"
public sealed record ReplaceCost(Cost With) : CostChange;                                                      // "replace"

// A match over an event's payload. Each entry's shape is fixed by the field's declared FieldType.
public sealed record EventFilter(ImmutableSortedDictionary<string, FieldMatch> Fields);
public sealed record FieldMatch(PlayerRef? Player, Target? Entity, ZoneRef? Zone, string? Text, IntMatch? Number);
public sealed record IntMatch(CompareOp Op, Expr Value);   // JSON: 3 (equals) or {"gte": 1}
public enum CompareOp { Eq, Neq, Lt, Lte, Gt, Gte }
```

The op catalogue is the single list of ops. JSON reading, validation and schema export are driven from it:

```csharp
public sealed record OpInfo(
    string Name,                             // the "op" value
    Type RecordType,
    OpGroup Group,
    ImmutableArray<string> Emits,            // engine events this op can emit
    ImmutableArray<OpField> Fields);         // per field: what it refers to, for reference validation
public sealed record OpField(string Name, RefKind Refers, bool Binds);
public enum OpGroup { Control, Choice, Change }
public enum RefKind { None, Counter, CounterGroup, Zone, Procedure, Event, Ability, Table, Selector, Variable }

public static class OpCatalog
{
    public static ImmutableArray<OpInfo> All { get; }
    public static OpInfo Get(string name);
}
```

## Argument types

### References

```csharp
// One entity. JSON: "$this", "$it", "$card", "$event.space", "$name" - or an object:
//   {"hostOf": ref}     the entity that ref is attached to
//   {"the": selector}   the first match of a selector
public sealed record EntityRef(string? Var, EntityRef? HostOf, Selector? The);

// A set of entities. JSON: a variable string ("$drawn") or a selector object.
public sealed record Target(string? Var, Selector? Select);

// A player. JSON: "$you", "$opponent", "$active", "$name", "$event.player", a seat id - or an object:
//   {"ownerOf": ref}        the entity's owner
//   {"zoneOwnerOf": ref}    the seat that owns the zone the entity is in
//   {"opponentOf": player}  the other seat (two-seat games only)
public sealed record PlayerRef(string? Name, EntityRef? OwnerOf, EntityRef? ZoneOwnerOf, PlayerRef? OpponentOf);

// Something that holds counters. JSON: "game", any PlayerRef string, any EntityRef string -
// or {"player": PlayerRef} / {"entity": EntityRef}.
public sealed record HolderRef(string? Name, PlayerRef? Player, EntityRef? Entity);

// A zone. JSON: "deck", "hand:$you", "hand:hare", "city:$seat" (a player variable), "$set" (a zone variable), "city:*" (selectors only) - or an object:
//   {"zone": "workers", "of": PlayerRef}
//   {"zoneOf": EntityRef}   the zone an entity is in now
public sealed record ZoneRef(string? Zone, PlayerRef? Of, EntityRef? ZoneOf);

// A counter type. JSON: "berry", or "$r" for a variable that holds exactly one counter.
public sealed record CounterRef(string? Id, string? Var);
```

Variables available to references and expressions:

| Name | Meaning | Set by |
| --- | --- | --- |
| `$you` | The player the effect runs for | The acting player, a trigger's controller, or an `as` field |
| `$opponent` | The other seat | Derived; two-seat games only |
| `$active` | Whose turn it is | The flow |
| `$this` | The entity carrying the ability | `invoke`, triggers, cost modifiers, granted actions |
| `$it` | The candidate or element being tested | Selector `if`, `sum`'s `each` |
| `$card` | The entity being paid for | Inside a cost modifier |
| `$event.<field>` | A trigger's payload field | Trigger frames |
| `$<param>` | An action or procedure parameter | The action or `call` |
| `$<bind>` | A bound name | `choose*`, `let`, `move`, `attach`, `roll`, `forEach` |

The controller of an entity is the seat that owns the zone it is in, and is null in a shared zone. A reference that resolves to nothing makes its op fizzle; see the Op reference.

### Selectors

```csharp
public sealed record Selector(
    string? Ref,                                         // start from a named selector
    ImmutableArray<Target> AnyOf,                        // or from the union of these
    ImmutableArray<ZoneRef> Zone,                        // one-or-many
    ImmutableArray<string> Kind,                         // one-or-many
    ImmutableSortedDictionary<string, PropMatch> Where,  // every listed prop must match
    PlayerRef? Owner,
    string? Has,                                         // carries this named ability, and it is not already resolving
    EntityRef? HostedBy,                                 // is attached to this entity
    Selector? Hosting,                                   // has an attached entity that matches
    SlotSet? SlotIn,
    ImmutableSortedDictionary<string, IntMatch> Counter, // counter id -> test on the entity's counter
    ImmutableArray<EntityRef> Not,                       // one-or-many
    Condition? If,                                       // per candidate, with $it bound
    Expr? Top);                                          // keep only the first N

// JSON: "green" | 3 | ["green","blue"] | {"sameAs": "$card"} | {"not": "event"}
public sealed record PropMatch(PropValue? Is, ImmutableArray<PropValue> In, EntityRef? SameAs, PropValue? Not);

// The slot indices in one row of a lookup table.
public sealed record SlotSet(string Table, Expr At);
```

Evaluation, in this order:

1. **Start set.** `ref` gives that selector's result. Otherwise `anyOf` gives the union in listed order. Otherwise `zone` gives the entities in those zones, zone by zone in listed order, each in zone order. Otherwise `hostedBy` gives the entities attached to it, in id order. Otherwise all entities in id order.
2. **Filters.** `zone` (when the start set came from `ref` or `anyOf`), `kind`, `where`, `owner`, `has`, `hostedBy`, `hosting`, `slotIn`, `counter`, `not`, then `if`.
3. **Top.** Keep the first N.

The result keeps the start set's order and has no duplicates. `"city:*"` expands to that per-player zone for every seat, in seat order. A missing prop equals nothing, so `{"not": x}` is true for it. `has` excludes an entity whose named ability is on the stack, which is the re-entrancy rule.

### Expressions

```csharp
public abstract record Expr;                                                        // custom converter
public sealed record ConstExpr(int Value) : Expr;                                   // 3
public sealed record VarExpr(string Name) : Expr;                                   // {"var": "n"}
public sealed record CountExpr(Target Of) : Expr;                                   // {"count": selector | "$var"}
public sealed record CounterExpr(string Counter, HolderRef Of) : Expr;              // {"counter": "berry", "of": "$you"}
public sealed record CounterSumExpr(string Group, HolderRef Of) : Expr;             // {"counterSum": "resource", "of": "$you"}
public sealed record CounterTypesExpr(string Group, HolderRef Of, int Min = 1) : Expr;   // {"counterTypes": "resource", "of": "$you"}
public sealed record SumExpr(Target Over, Expr Each) : Expr;                        // {"sum": selector, "each": expr}
public sealed record GroupsExpr(Target Over, string By, int Min = 1) : Expr;        // {"groups": selector, "by": "color", "min": 3}
public sealed record PropExpr(string Prop, EntityRef Of) : Expr;                    // {"prop": "points", "of": "$it"}
public sealed record ValueExpr(string Name, EntityRef Of) : Expr;                   // {"value": "bonus", "of": "$it"}
public sealed record ArithExpr(ArithOp Op, ImmutableArray<Expr> Args) : Expr;       // {"add": [a, b]} sub mul div min max
public enum ArithOp { Add, Sub, Mul, Div, Min, Max }
```

- The converter reads a JSON number as `ConstExpr`, and an object by its head key: `var`, `count`, `counter`, `counterSum`, `counterTypes`, `sum`, `groups`, `prop`, `value`, or an arithmetic name.
- `count` of a variable gives the number of entities in a list, or the total units in a counter bag.
- `counterTypes` is how many counters of the group the holder has at `min` or more. `groups` is how many distinct values of prop `by` have at least `min` matching entities.
- `prop` is 0 when the prop is missing or is text. `value` evaluates the entity's named value with `$this` set to that entity, and is 0 when the entity defines none.
- Arithmetic is on 32-bit integers. `sub` and `div` take exactly two arguments. `div` truncates toward zero, and division by zero yields 0.

### Conditions

```csharp
public abstract record Condition;                                                   // custom converter
public sealed record AllCond(ImmutableArray<Condition> Of) : Condition;             // {"all": [...]}
public sealed record AnyCond(ImmutableArray<Condition> Of) : Condition;             // {"any": [...]}
public sealed record NotCond(Condition Of) : Condition;                             // {"not": c}
public sealed record CompareCond(CompareOp Op, Expr Left, Expr Right) : Condition;  // {"gte": [a, b]} eq neq lt lte gt
public sealed record ExistsCond(Target Of) : Condition;                             // {"exists": selector}
public sealed record HoldsCond(string Name, EntityRef Of, PlayerRef? For) : Condition;        // {"holds": "requirement", "of": ref}
public sealed record CanPayCond(EntityRef For, PlayerRef? Payer, Discount? Discount) : Condition;   // {"canPay": "$card", "discount": {...}}
public sealed record SamePlayerCond(PlayerRef A, PlayerRef B) : Condition;          // {"samePlayer": [a, b]}
```

- `holds` looks up the named condition on the entity's definition and evaluates it with `$this` set to that entity and `$you` set to `for` (default: the current `$you`). It is true when the entity defines no such condition, and false when `of` resolves to no entity.
- `canPay` runs the payment solver in yes/no mode; see `pay` in the Op reference.
- Conditions and expressions are pure. Their evaluator takes a read-only state and cannot produce a new one.

## Runtime types

### State

```csharp
public sealed record GameSetup(ulong Seed, ImmutableSortedDictionary<string, string> Options);

public sealed record GameState(
    string DefinitionHash,
    GameSetup Setup,
    int Seq,                                                         // actions applied so far
    RngState Rng,
    FlowState Flow,
    ImmutableSortedDictionary<PlayerId, PlayerState> Players,
    ImmutableSortedDictionary<string, int> Globals,                  // game-scope counters
    ImmutableSortedDictionary<EntityId, Entity> Entities,
    ImmutableSortedDictionary<ZoneId, ImmutableList<EntityId?>> Zones,   // null marks an empty slot
    ImmutableList<Frame> Stack,                                      // the last element is the top
    ImmutableList<PendingTrigger> Triggers,                          // the first element resolves next
    Decision? Decision,                                              // null only when Result is set
    GameResult? Result,
    ImmutableList<LoggedAction> Log);

public readonly record struct RngState(ulong State, ulong Stream);   // PCG-32

public sealed record PlayerState(ImmutableSortedDictionary<string, int> Counters);

public sealed record Entity(
    EntityId Id,
    string Def,
    PlayerId? Owner,                                                 // set at creation for per-seat components; never changes
    ZoneId Zone,
    int? Slot,                                                       // index in a Slots zone, else null
    EntityId? Host,
    ImmutableSortedDictionary<string, int> Counters);

public sealed record FlowState(
    string Phase,
    FlowStage Stage,
    int Round,                                                       // phases entered, counting from 1
    int Turn,                                                        // turns begun in this phase
    PlayerId? Active,                                                // null outside the Turns stage
    bool TurnOpen,                                                   // turnBegan has been emitted and the turn has not ended
    bool MainActionDone,
    int Skips);                                                      // consecutive skipped turns
public enum FlowStage { Entering, Turns, Exiting, Ended }
```

### The paused interpreter

```csharp
public sealed record Frame(
    int Node,                                                        // effect node id in the compiled definition
    int Pc,                                                          // progress inside the node; meaning is per op
    RootKind? Root,                                                  // set on the bottom frame of an action, trigger or system effect
    PlayerId? You,
    EntityId? This,
    ImmutableSortedDictionary<string, Value> Vars,
    ImmutableList<string> Picks,                                     // answers and loop progress gathered by this node
    bool Skippable);                                                 // a folded `may` is waiting on this frame's first choice
public enum RootKind { MainAction, FreeAction, Trigger, System }

public sealed record Value(
    ValueKind Kind,
    int Number,                                                      // Kind Number
    string? Text,                                                    // Kind Player (seat id), Counter, Zone, Text
    ImmutableArray<EntityId> Entities,                               // Kind Entities, in bound order
    ImmutableSortedDictionary<string, int>? Bag);                    // Kind Bag: counter id -> amount
public enum ValueKind { Number, Player, Entities, Counter, Zone, Text, Bag }

public sealed record PendingTrigger(EntityId? Source, PlayerId? Controller, int Node, GameEvent Event);

public sealed record GameEvent(
    string Name,
    ImmutableSortedDictionary<string, Value> Fields,
    ImmutableArray<PlayerId> SeenBy);                                // seats allowed to see the entity fields

public sealed record Decision(PlayerId Player, DecisionKind Kind, int? Node, string? Prompt);
public enum DecisionKind { Turn, Choice }
```

### Actions, results, records

```csharp
public sealed record GameAction(PlayerId Actor, string Type, ImmutableSortedDictionary<string, string> Args);
public sealed record LoggedAction(GameAction Action, ImmutableArray<string> HiddenArgs);   // args that named non-public entities when applied

public enum ApplyStatus { Applied, Rejected, Faulted }
public sealed record ApplyResult(
    ApplyStatus Status,
    GameState State,                                                 // the input state itself unless Applied
    ImmutableArray<GameEvent> Events,
    Rejection? Rejection,
    Fault? Fault);
public sealed record Rejection(RejectionCode Code, string Message);
public enum RejectionCode { GameOver, NotYourDecision, UnknownAction, WrongDecisionKind, BadArgument, RequirementNotMet, NotAnOption }
public sealed record Fault(FaultCode Code, string Message, int? Node);
public enum FaultCode { StepLimit, TriggerLimit, DepthLimit }
public sealed record Legality(bool IsLegal, Rejection? Rejection);

public sealed record GameResult(ImmutableArray<PlayerId> Winners, ImmutableSortedDictionary<PlayerId, ScoreSheet> Scores);
public sealed record ScoreSheet(ImmutableSortedDictionary<string, int> Lines, int Total, ImmutableArray<int> Tiebreakers);

public sealed record GameRecord(
    string DefinitionHash,
    GameSetup Setup,
    ImmutableArray<GameAction> Actions,
    ImmutableSortedDictionary<int, string> Checkpoints);            // Seq -> state hash; may be empty
public sealed record ReplayResult(GameState State, ImmutableArray<string> Hashes, int? DivergedAt);
```

### Views, inspection, diagnostics

```csharp
public sealed record PlayerView(
    PlayerId Viewer,
    FlowState Flow,
    ImmutableSortedDictionary<string, int> Globals,
    Decision? Decision,
    ImmutableSortedDictionary<PlayerId, PlayerState> Players,        // only counters the viewer may see
    ImmutableSortedDictionary<ZoneId, ZoneView> Zones,
    ImmutableSortedDictionary<EntityId, Entity> Entities,            // only entities in zones the viewer may see
    GameResult? Result,
    ImmutableList<GameAction> Log);                                  // hidden args read "hidden" unless the viewer was the actor
public sealed record ZoneView(int Count, ImmutableList<EntityId?>? Items);   // Items is null when contents are hidden from the viewer

public sealed record StateInspection(
    GameState State,
    ImmutableArray<LiveTrigger> Triggers,
    ImmutableArray<LiveModifier> Modifiers,
    ImmutableArray<FrameInfo> Stack);
public sealed record LiveTrigger(EntityId? Source, PlayerId? Controller, string On, string Path);
public sealed record LiveModifier(EntityId Source, PlayerId? Controller, string Id, string Path);
public sealed record FrameInfo(int Node, string Path, string Op, int Pc);

public sealed record Diagnostic(Severity Severity, string Code, string Message, string Path, string? File, int? Line, int? Column);
public enum Severity { Error, Warning }
public sealed record ValidationReport(ImmutableArray<Diagnostic> Diagnostics)
{
    public bool IsValid => !Diagnostics.Any(d => d.Severity == Severity.Error);
}
```

### Engine surface

```csharp
public sealed record EngineOptions(LimitsDef? Limits = null);        // overrides the definition's limits when set
public sealed record LoadResult(GameEngine? Engine, ValidationReport Report);   // Engine is null when the report has errors

public sealed class GameEngine
{
    public static ValidationReport Validate(GameDefinition def);
    public static LoadResult Load(GameDefinition def, EngineOptions? options = null);
    public GameDefinition Definition { get; }
    public string DefinitionHash { get; }
    public LimitsDef Limits { get; }

    public GameState NewGame(GameSetup setup);                       // throws EngineFaultException if setup exceeds a limit
    public ImmutableArray<GameAction> LegalActions(GameState state);
    public Legality CheckLegal(GameState state, GameAction action);
    public ApplyResult Apply(GameState state, GameAction action);
    public PlayerView View(GameState state, PlayerId viewer);
    public ImmutableArray<GameEvent> ViewEvents(ImmutableArray<GameEvent> events, PlayerId viewer);
    public StateInspection Inspect(GameState state);
    public ReplayResult Replay(GameRecord record);
    public string Describe(GameState state, GameAction action);      // a readable label for UIs and the CLI
}

public static class GameJson
{
    public static GameDefinition ReadDefinitionFolder(string path, out ValidationReport parseReport);
    public static GameDefinition ReadDefinition(IReadOnlyDictionary<string, string> jsonByPath, out ValidationReport parseReport);
    public static string WriteDefinition(GameDefinition def);                          // one bundled document
    public static IReadOnlyDictionary<string, string> WriteDefinitionFiles(GameDefinition def);
    public static string HashDefinition(GameDefinition def);                           // lowercase hex SHA-256 of the canonical bundle
    public static string WriteState(GameState state);
    public static GameState ReadState(string json);
    public static byte[] CanonicalBytes(GameState state);
    public static string Hash(GameState state);                                        // lowercase hex SHA-256 of CanonicalBytes
    public static string WriteRecord(GameRecord record);
    public static GameRecord ReadRecord(string json);
    public static JsonNode ExportSchema();                                             // JSON Schema for definition files
}
```

### Testing library

```csharp
public interface IAgent { GameAction Choose(PlayerView view, ImmutableArray<GameAction> legal); }

public sealed record SimOptions(
    int RoundTripEvery = 0,                  // serialize and reload the state every N actions; 0 = never
    int CheckpointEvery = 0);                // record a state hash every N actions; 0 = never
public sealed record FuzzOptions(
    SimOptions Sim,
    bool CheckInvariants = true,
    int Parallelism = 0,                     // 0 = one worker per core
    double GoalMeanGameMs = 10,              // reported against; never fails a run on its own
    double? FailAboveMeanGameMs = null);     // set to make speed a hard gate
public sealed record FuzzReport(
    int Games,
    ImmutableArray<GameRecord> Failures,     // one record per failing game
    ImmutableArray<string> FailureReasons,
    double MeanGameMs,
    int MaxStepsInOneAction,
    int MaxTriggersInOneAction,
    ImmutableArray<string> NodesNeverReached);   // definition paths

public static class Simulator
{
    public static GameRecord Play(GameEngine engine, GameSetup setup, Func<PlayerId, IAgent> agents, SimOptions? options = null);
    public static FuzzReport Fuzz(GameEngine engine, int games, ulong seed, FuzzOptions? options = null);
}
public static class Replayer
{
    public static ReplayResult Replay(GameEngine engine, GameRecord record);
}
public static class InvariantChecker
{
    public static ImmutableArray<string> Check(GameEngine engine, GameState before, GameAction action, ApplyResult result);
}
```

The four budgets are configuration, not constants. The three fault limits and the action cap live in the definition's `limits` and can be overridden through `EngineOptions`. The speed goal lives in `FuzzOptions`.
