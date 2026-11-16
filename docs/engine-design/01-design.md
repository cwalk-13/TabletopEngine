> Live doc: https://claude.ai/artifact/DetnBr3oKCRwFgz4oTbiUe · Snapshot of the "Design" tab, Nov 16, 2026. The spec continues in 02-types.md through 07-build-order.md.

# Engine Design

Nov 15, 2026 · @Cha

This is the design for the generic game engine, built inside the four locked decisions in `engine-domain-model.md`. Nothing here is implemented; code blocks are signature sketches. It is ready for your review, and the last section lists the calls I want you to make before any code is written.

**Implementation spec.** This design is extended to implementation detail in six further tabs: Types, Op reference, Definition schema, Everdell Duo definition, Core loop and Build order. Where a tab differs from a sketch on this tab, the tab is authoritative. Names are final: the solution is `TabletopEngine`, with projects `TabletopEngine.Definitions`, `TabletopEngine.Core`, `TabletopEngine.Testing` and `TabletopEngine.Cli`.

## Design at a glance

Seven ideas carry the design. Each later section expands one of them.

1. **One operation runs the game.** `Apply(state, action)` returns a new state that has run forward until someone must decide. Every stable state names exactly one pending decision.
2. **The interpreter is a stack machine, and its stack is part of state.** An effect that needs a choice simply stops. The half-finished effect is plain data, so a paused game saves, replays and forks like any other state.
3. **Every action is one pick.** "Play a card" picks the card. Paying, targeting and optional parts are follow-up picks through the same door. Legal-action lists stay short.
4. **One flat `Entity` type.** Cards, tiles, workers and board spaces are all entities with a `kind` label. Resources and tokens are counters, not entities.
5. **Behaviour attaches to entities in four data shapes.** Named abilities (run on demand), triggers (listen on the bus), cost modifiers, and granted actions. All four are built from the same effect vocabulary.
6. **Two tiers of events.** The engine emits a fixed set of primitive events. A game definition declares its own semantic events, such as `cardPlayed`, and raises them from its own procedures.
7. **Determinism is a set of hard coding rules.** Sorted collections only, an engine-owned RNG, integers only, no clock. The state section lists them.

| Open question | Proposed answer | Section |
| --- | --- | --- |
| Trigger order and loop guard | Triggers queue until the running effect finishes, then resolve first-in first-out; ties go to the active player first. A re-entrancy rule plus a per-action step budget stops loops. | Events and triggers |
| Mid-action choices | A choice is an op that stops the machine and sets the pending decision. The answer is an ordinary logged action. Priority is whoever the pending decision names. | Decisions and mid-action choices |
| Card versus GameObject | Generalize the instance now, into one flat `Entity`. Do not build a type hierarchy or a component system. | Entities |

Two places refine the domain model instead of following it to the letter. The event list is fixed per game definition, not hard-coded in the engine. Automatic game steps run as system effects, not as a seated "environment" agent. Both are flagged in the last section.

## Public surface

The engine is one class with pure methods. It holds a loaded definition and no game state.

```csharp
namespace TabletopEngine.Core;

public sealed class GameEngine
{
    // Authoring time
    public static ValidationReport Validate(GameDefinition def);
    public static LoadResult Load(GameDefinition def);     // Validate, then compile; fails on any error
    public GameDefinition Definition { get; }
    public string DefinitionHash { get; }

    // Play time: pure, thread-safe, never mutate their inputs
    public GameState NewGame(GameSetup setup);
    public ImmutableArray<GameAction> LegalActions(GameState state);
    public Legality CheckLegal(GameState state, GameAction action);
    public ApplyResult Apply(GameState state, GameAction action);
    public PlayerView View(GameState state, PlayerId viewer);
    public ImmutableArray<GameEvent> ViewEvents(ImmutableArray<GameEvent> events, PlayerId viewer);
    public StateInspection Inspect(GameState state);
    public ReplayResult Replay(GameRecord record);
}
```

Core types:

```csharp
public sealed record GameSetup(ulong Seed, ImmutableSortedDictionary<string, string> Options);

public sealed record GameAction(
    PlayerId Actor,
    string Type,                                        // "placeWorker", "playCard", ... or "choose"
    ImmutableSortedDictionary<string, string> Args);    // {"space":"e91"} or {"pick":"e23"}

public enum ApplyStatus { Applied, Rejected, Faulted }

public sealed record ApplyResult(
    ApplyStatus Status,
    GameState State,                                    // the input state itself unless Applied
    ImmutableArray<GameEvent> Events,                   // everything that happened, in order
    Rejection? Rejection);

public sealed record Decision(PlayerId Player, DecisionKind Kind, string Prompt, int? Node);
public enum DecisionKind { Turn, Choice }

public sealed record GameRecord(string DefinitionHash, GameSetup Setup, ImmutableArray<GameAction> Actions);

public sealed record ValidationReport(ImmutableArray<Diagnostic> Diagnostics) { public bool IsValid { get; } }
public sealed record Diagnostic(Severity Severity, string Code, string Message, string Path);
```

The operations the MCP server and UI need map one to one onto methods:

| Need | Operation | Notes |
| --- | --- | --- |
| Read a player's view | `View(state, viewer)` | The only thing an agent is handed. |
| List legal actions | `LegalActions(state)` | The answers to `state.Decision`. Never empty unless the game is over. |
| Emit an action | `Apply(state, action)` | Checks legality first. |
| Inspect state | `Inspect(state)` | Full state plus derived facts: live triggers, live cost modifiers, a readable stack. For designers and debugging, never for agents. |
| Validate a definition | `GameEngine.Validate(def)` | Static; needs no game in progress. |

Contract points:

- `Apply` never throws for a bad move. An illegal action returns `Rejected` with a reason and the same state object.
- `Faulted` means the definition misbehaved, for example a resolution budget ran out. It also returns the input state untouched.
- Exceptions are reserved for caller bugs, such as a state that belongs to a different definition.
- Args are always strings: an entity id (`"e23"`), a counter id (`"berry"`), a number, a branch id, or `"skip"` / `"done"`.
- JSON entry points sit beside the engine: `GameJson.ReadDefinition`, `WriteDefinition`, `ReadState`, `WriteState`, `CanonicalBytes`, `Hash`.

## State shape

`GameState` holds only primary facts, in immutable records and sorted immutable collections. Anything derivable (legal actions, live triggers, scores) is computed, not stored.

```csharp
public sealed record GameState(
    string DefinitionHash,                                       // which definition this state belongs to
    GameSetup Setup,                                             // seed and options, fixed for the game
    int Seq,                                                     // actions applied so far
    RngState Rng,
    FlowState Flow,
    ImmutableSortedDictionary<PlayerId, PlayerState> Players,
    ImmutableSortedDictionary<string, int> Globals,              // global counters: sun, moon
    ImmutableSortedDictionary<EntityId, Entity> Entities,
    ImmutableSortedDictionary<ZoneId, ImmutableList<EntityId?>> Zones,   // ordered contents; null = empty slot
    ImmutableList<Frame> Stack,                                  // the paused interpreter
    ImmutableList<PendingTrigger> Triggers,                      // queued, not yet resolved
    Decision? Decision,                                          // null only when the game is over
    GameResult? Result,
    ImmutableList<GameAction> Log);

public sealed record PlayerState(ImmutableSortedDictionary<string, int> Counters);

public sealed record Entity(
    EntityId Id,
    string Def,                                                  // id of its definition
    PlayerId? Owner,
    ZoneId Zone, int? Slot,
    EntityId? Host,                                              // the entity this one sits on or under
    ImmutableSortedDictionary<string, int> Counters);

public sealed record FlowState(string Phase, int Round, PlayerId? Active, int Turn, bool MainActionDone, int Skips);

public sealed record Frame(
    int Node,                                                    // which effect node, by compile-time index
    int Pc,                                                      // progress inside it
    PlayerId? You, EntityId? This,
    ImmutableSortedDictionary<string, Value> Vars,               // params and bound names
    ImmutableList<string> Picks);                                // answers gathered so far

public sealed record PendingTrigger(EntityId? Source, int Node, PlayerId? Controller, GameEvent Event);
public readonly record struct RngState(ulong State, ulong Stream);
public sealed record GameResult(ImmutableArray<PlayerId> Winners, ImmutableSortedDictionary<PlayerId, ScoreSheet> Scores);
```

Points that matter:

- **Zones own order; entities know where they are.** Location is stored twice (`Zones` and `Entity.Zone`). One internal `Move` primitive updates both, and the fuzz invariants check they agree.
- **Frames point at code, they do not contain it.** `Node` is the effect node's index in the compiled definition. State stays small, and `DefinitionHash` guarantees the index means the same thing on reload.
- **`Value` is a small closed union:** integer, string, entity list, or counter bag. It serializes with a short type tag.
- **The log is in state.** Appends share structure, so carrying it costs little. A hash used for search can skip it.

### Serialization

- One shared `JsonSerializerOptions` on System.Text.Json. Records become objects with property order pinned explicitly. Ids are strings: `"e17"`, `"hand:hare"`.
- Sorted dictionaries serialize in ordinal key order, so output is stable without a custom writer.
- The canonical form is the same serializer with no indentation, as UTF-8 bytes. `Hash(state)` is SHA-256 of those bytes.
- "Byte-identical" always means canonical bytes. Record `==` is not usable here: records compare collection members by reference.
- The definition is not embedded in a save. A state loads only against the definition whose hash it carries.

### Determinism rules

These are coding rules for the engine, enforced by tests and review:

1. No `Dictionary`, `HashSet` or `ImmutableDictionary` in state or in engine iteration. .NET randomizes string hashes per process, so their enumeration order can change between runs. Use `ImmutableSortedDictionary`, `ImmutableList` and `ImmutableArray` with ordinal comparers.
2. The RNG is a small, fully specified generator implemented in the engine (PCG-32, 16 bytes of state). `System.Random` cannot be serialized, and its algorithm is not a contract.
3. Integers only. No floating point, no decimal. Division floors.
4. No clock, GUIDs, culture-sensitive string operations, or threads inside `Apply`.
5. Entity ids are assigned in order from the definition's `components` list, before any shuffle.

The locked decision names `ImmutableDictionary` as an example. Rule 1 narrows that to the sorted types in the same library, for the reason given; it does not reopen the decision.

## Effect vocabulary

An effect is a JSON tree of op objects. There are 25 ops in three groups: the 24 tabled here, plus `let`, a control op the real cards forced. Every card, tile, board space, player action, season step and setup step is written with them. The Op reference tab defines each one exactly.

### Control ops

These shape how other ops run and change nothing themselves.

| Op | Fields | Meaning |
| --- | --- | --- |
| `seq` | `steps[]` | Run in order. |
| `if` | `cond`, `then`, `else?` | Branch on a condition. |
| `may` | `effect` | The player may decline. If the effect starts with a choice, "skip" is folded into that choice, so there is one prompt, not two. |
| `forEach` | `over`, `bind`, `order?`, `effect` | Once per entity, player or counter. `order: "chooser"` lets a player pick the order. |
| `repeat` | `times` or `max`, `effect` | A fixed count, or "up to N" that stops at the first decline. |
| `call` | `procedure`, `args?` | Run a named procedure from the definition. |
| `invoke` | `target`, `ability`, `as?` | Run a named ability of an entity, on behalf of a player. |
| `settle` | none | Resolve queued triggers now, before the next step. |

### Choice ops

These stop the machine and ask a player.

| Op | Fields | Meaning |
| --- | --- | --- |
| `chooseEntity` | `who`, `from`, `min?`, `max?`, `bind` | Pick entities that match a selector. |
| `chooseCounter` | `who`, `from`, `count`, `distinct?`, `bind` | Pick counter types, as in "3 of any resource". |
| `chooseNumber` | `who`, `min`, `max`, `bind` | Pick an amount, as in "pay up to 2". |
| `chooseBranch` | `who`, `options[]` | Pick one of several effects. Each option has an `id`, an optional `require`, and an `effect`. |

### Change ops

These alter state and emit events.

| Op | Fields | Meaning |
| --- | --- | --- |
| `gain` | `to`, `counter`, `amount` | Add to a counter on a player, an entity, or the game. |
| `lose` | `from`, `counter`, `amount` | Remove. If the holder has less than the amount, the op fizzles, unless an upTo flag is set. |
| `set` | `of`, `counter`, `value` | Set outright. |
| `transfer` | `from`, `to`, `counter`, `amount` | Move an amount between holders. |
| `move` | `what`, `to`, `position?` | Move entities to a zone, a slot, the top or the bottom. Clears any host. |
| `attach` | `what`, `to`, `zone` | Put an entity on or under another entity. |
| `shuffle` | `zone` | Shuffle with the state RNG. |
| `refill` | `zone`, `from` | Fill empty slots, in slot order, from the top of another zone. |
| `reveal` | `what`, `to` | Show entities to players. An event only; no state change. |
| `roll` | `sides`, `bind` | Roll with the state RNG. |
| `pay` | `for` or `cost`, `payer`, `discount?` | Run the cost pipeline, below. |
| `emit` | `event`, `with` | Raise a game-declared event. |

### Arguments

Ops take four kinds of argument. All are plain JSON.

- **References:** `$you` (the player the effect runs for), `$opponent`, `$this` (the entity carrying the ability), `$event.x` (trigger payload), `game`, and any name bound by a param or a `bind`.
- **Selectors** pick entities: `{ "zone": "city:$you", "where": { "color": "green" }, "not": "$this" }`. Keys are `zone`, `kind`, `where`, `owner`, `has`, `hostedBy`, `hosting`, `slotIn`, `top`, `counter` and `not`.
- **Expressions** produce integers: a literal, `count`, `counter`, `sum`, `value`, `lookup`, `var`, and `add` / `sub` / `mul` / `div` / `min` / `max`.
- **Conditions** produce booleans: `all` / `any` / `not`, comparisons such as `eq` and `gte`, `exists`, `canPay`, and `holds` (a named condition carried by an entity).

### Cost pipeline

Paying is engine machinery, because discounts cut across cards.

- A definition's `cost` is counter amounts plus entities to give up: `{ "counters": { "twig": 1, "resin": 1 } }` or `{ "giveUp": [ { "from": { "zone": "hand:$you" }, "to": "discard" } ] }`.
- **Cost modifiers** are abilities on other entities, or on the card itself. Each has a filter (`appliesTo`), a `change` to the cost (`reduce`, `substitute` or `replace`), an optional structured `price`, and an optional exclusivity `group`.
- A `pay` op can carry a contextual `discount`, as in "play a card for 2 fewer".
- **Plan, then commit.** The payer picks which modifiers to use and which counters to spend. Only combinations that can be completed are offered. Nothing changes until the plan is complete; then prices and payment apply together and their events fire.
- `canPay` is the same solver in yes/no mode. Legality uses it, so "play this card" is offered only when it can be paid for.
- The price is structured, not a free-form effect, so the solver can prove a payment is possible before offering it. The Op reference tab has the full rules.

### Interpreter dispatch

Effect records are data only. They live in a different assembly from the code that runs them.

```csharp
// TabletopEngine.Definitions: data, no behaviour
public abstract record Effect;
public sealed record Seq(ImmutableArray<Effect> Steps) : Effect;
public sealed record Gain(CounterRef? Counter, Expr? Amount, string? Bag, HolderRef? To) : Effect;
public sealed record ChooseEntity(Target From, string Bind, Expr? Min, Expr? Max, PlayerRef? Who, string? Prompt) : Effect;
// ... one sealed record per op; the full list is in the Types tab

public static class OpCatalog            // name <-> record type, what each op can emit, which fields are references
{
    public static ImmutableArray<OpInfo> All { get; }
}

// TabletopEngine.Core: behaviour, no data
internal delegate Step OpHandler<in T>(Node node, Frame frame, Machine m) where T : Effect;

internal static class OpHandlers         // Type -> handler; a test fails if any catalogued op lacks one
{
    internal static Step Gain(Node node, Frame f, Machine m) { ... }
    internal static Step ChooseEntity(Node node, Frame f, Machine m) { ... }
}

internal abstract record Step;           // what a handler asks the machine to do next
internal sealed record Done : Step;                                   // op finished
internal sealed record Push(Frame Self, Frame Child) : Step;          // run a child, then come back
internal sealed record Ask(Frame Self, Decision Decision) : Step;     // stop for a player
internal sealed record Fail : Step;                                   // could not be carried out; unwind
```

- JSON polymorphism keys on `"op"`. The derived-type list is built from `OpCatalog` through a type-info modifier, not attributes, so the catalogue is the single list of ops.
- `AllowOutOfOrderMetadataProperties` is switched on, so `"op"` need not be the first key in hand-edited JSON. That option arrived in .NET 9 ([source](https://jaliyaudagedara.blogspot.com/2024/10/net-90-out-of-order-metadata-reading-in.html)); the design targets .NET 10.
- Adding an op is one record, one catalogue line, one handler, and tests. JSON reading, validation and the exported schema all follow from the catalogue.
- **Ops are total.** A stale target or an empty source makes the op fizzle with a `fizzled` event. Handlers never throw on game-state grounds and never decide legality.

There is no `custom` op and no hook for per-card code. If a later game needs the escape hatch the domain model describes, the catalogue is the one place it would be added.

**Steps that cannot happen.** A choice with too few options, a `skip`, or a `lose` the holder cannot cover is a *fail*. A fail stops the sequence it is in and unwinds to the nearest `may`, `repeat`, `forEach`, `invoke` or root. So "pay X to do Y" does nothing when X cannot be paid, and a declined `may` ends only that `may`. Any other op with a stale target or an empty source *fizzles*, and the sequence carries on. The Op reference tab has the exact rules.

## Events and triggers

This section answers open question 1: resolution order and the loop guard.

### The bus

Every change op emits events as it runs. Effects never know who listens. There are two tiers.

**Engine events** are fixed in the engine and tied to primitive ops:

| Event | Payload | Emitted by |
| --- | --- | --- |
| `counterChanged` | holder, counter, delta, value | `gain`, `lose`, `set`, `transfer`, `pay` |
| `entityMoved` | entity, from, to | `move`, `refill`, `pay` |
| `entityAttached` | entity, host | `attach` |
| `abilityInvoked` | entity, ability, player | `invoke` |
| `zoneShuffled` | zone | `shuffle` |
| `revealed` | entities, to | `reveal` |
| `rolled` | sides, value | `roll` |
| `actionTaken` | player, action | the loop |
| `turnBegan`, `turnEnded` | player | the loop |
| `phaseBegan`, `phaseEnded` | phase | the loop |
| `gameStarted`, `gameEnded` | result | the loop |
| `choiceForced`, `fizzled` | node, reason | the machine |

**Game events** are declared by the definition and raised with `emit`. The engine cannot know what "playing a card" means in every game, so the definition names it. Everdell Duo declares `cardPlayed`, `workerPlaced` and `eventAchieved`. Validation rejects a trigger that listens for an undeclared name, so the list is still fixed and closed, per definition.

### Triggers

A trigger is data on an entity definition, or on the game itself as a rule:

```json
{ "type": "trigger", "on": "cardPlayed",
  "where": { "player": "$opponent", "card": { "where": { "type": "critter" } } },
  "effect": { "op": "gain", "to": "$you", "counter": "point", "amount": 1 } }
```

- `where` is a match over the event payload. Entity fields take the same filters as selectors.
- **Registration is derived, not stored.** A trigger is live while its entity sits in a zone marked `active`. There is no subscription table to keep in sync and nothing extra to serialize.
- At load the engine builds an index from event name to the definitions that listen for it. Matching an event checks only entities in active zones whose definition is in that index.
- When an event matches, a `PendingTrigger` holding a snapshot of the payload is appended to `state.Triggers`.

A card's own "when played" effect is deliberately not a trigger. It is a named ability, `onPlay`, that the game's `playCard` procedure invokes directly, so it finishes before the Meadow refills and the Moon moves. Triggers are for other entities reacting.

### Resolution order (proposal)

1. **Triggers never interrupt the effect that caused them.** They queue. Resolution starts when the stack empties, or at an explicit `settle` op.
2. **The queue is first-in first-out by event order.**
3. **Several triggers on one event** resolve in this order: game rules, then the active player's entities, then other players in turn order. Within one player, by position in the zone (oldest first), then by ability order on the card.
4. **Each trigger resolves completely**, choices included, before the next starts. Events it emits queue behind the rest.
5. **No player chooses the order** in v1.

Why this: the order is fully determined without adding decisions, and "after X, do Y" reads the way the cards do. An effect is never interleaved with reactions to its first half, so a reaction such as Diplomat's sees the finished play.

What it gives up, and the upgrade paths:

- "Instead of" and "before" effects cannot be expressed. Those are replacement effects, a different mechanism. Everdell Duo has none in its rulebook, so it is left out.
- Letting a controller order their own simultaneous triggers would be an `order: "controller"` flag later. It costs an extra decision on every multi-trigger event.
- Resolving triggers depth-first the instant they fire was rejected. It makes outcomes depend on the step order inside unrelated effects.

### Loop guard (proposal)

Three layers, cheapest first:

1. **Static.** Procedures may not call themselves, directly or through each other. Validation rejects it.
2. **Re-entrancy rule.** An ability already on the stack for the same entity cannot be invoked again. It is left out of choices, or fizzles. This stops "A activates B activates A" without counting anything.
3. **Budget.** Each `Apply` has limits: 10,000 machine steps, 256 trigger resolutions, stack depth 64. A definition can tune them. Hitting one returns `Faulted` and the untouched input state.

The budget is a backstop, not a game rule. A fault is always a definition bug, and the fuzz tests assert that none occur. Immutability makes the abort free: the half-run state is simply dropped.

## Decisions and mid-action choices

This section answers open question 2.

### Proposal

- **A choice is an op.** When the machine reaches a choice op it stops, sets `state.Decision`, and `Apply` returns. Nothing calls out to an agent.
- **The answer is an ordinary action:** `{ "actor": "hare", "type": "choose", "args": { "pick": "e23" } }`. It goes through `Apply`, is checked for legality, and is logged.
- **Options are computed, not stored.** `LegalActions` evaluates the choice against the current state, so a paused state never holds a stale option list.
- **Priority is `state.Decision.Player`.** The turn owner is `Flow.Active`. The two differ whenever an effect asks someone else, or a season step asks a specific seat.
- **Multi-picks are answered one pick at a time,** with a `done` option once the minimum is met. Picks so far live in the frame.
- **Free actions can interrupt your own choice.** An action marked `slot: "free"` is legal at the root of your turn, and at a pending choice of yours during your turn unless a payment plan is open. It runs to completion on top of the stack. The interrupted choice is then offered again with fresh options.

### No dead ends

Every decision must have at least one legal answer. Four rules guarantee it:

1. A mandatory choice with no options fails instead of blocking, and ends the sequence it is part of.
2. A mandatory choice with exactly one option is taken automatically and reported as `choiceForced`. No action is logged for it.
3. `may` always offers `skip`.
4. Payment plans only offer options that can be completed.

### Worked example

Hare plays Postal Pigeon (draw two, optionally play one of them for 2 fewer, discard the other):

1. Turn decision for Hare. Hare sends `playCard { card: e31 }`. There is one way to pay, so payment needs no prompt.
2. The effect moves two cards, `e07` and `e52`, to Hare's private `drawn` zone and stops at a choice. The options are the drawn cards Hare can afford at 2 fewer, plus `skip`. Right now that is `e07` and `skip`.
3. Hare wants `e52` but is one pebble short, so sends the free action `discardForResource`, then picks two hand cards and `pebble`.
4. The same choice is offered again, now with `e52` listed. Hare sends `choose { pick: e52 }`.
5. `e52` is paid for and its own effect runs. The other drawn card is discarded, the Moon advances, and the turn passes.

That is six logged actions for one turn, each a pick from a short list.

### Why not the alternatives

- **One composite action with every sub-choice filled in up front.** Step 2 above cannot be answered in advance, because it depends on cards not yet drawn. Enumeration also explodes (card × payment × targets), and the engine would need two mechanisms instead of one.
- **A callback or `await` inside `Apply`.** The half-finished effect would live on the CLR stack. It could not be serialized, replayed or forked for search, and `Apply` would block on a human.

### What it costs

Turns are several small actions, so logs are longer and an agent's turn is several calls. `LegalActions` is cheap by design, and a helper `ApplyAll(state, actions)` covers scripted sequences.

## Core loop

`Apply` is the whole loop. It checks legality, then runs the machine until a player must decide or the game ends.

*[Diagram: run-to-decision loop · 4 checks, 4 ways out. Interactive in the live doc only.]*

A choice hands control back to the caller. Everything else keeps running until the stack and the trigger queue are both empty.

The seven steps of the domain model's loop map onto it like this:

1. **Legality.** `CheckLegal(state, action)`: the actor holds the pending decision, and the action is one of its options. For a turn action, its params are in range and its `require` condition holds. Failing returns `Rejected`. This step evaluates conditions only.
2. **Start.** A turn action pushes a frame for its `effect` with params bound, and emits `actionTaken`. A `choose` action hands its pick to the frame on top of the stack.
3. **Effects.** The machine steps the top frame. Handlers change state and emit events. A choice op stops the machine here.
4. **Events and triggers.** Each event is matched against live triggers as it is emitted, and matches queue. When the stack empties, the next queued trigger is pushed and step 3 resumes. This repeats until stack and queue are both empty.
5. **End check.** The definition's end conditions are evaluated. If the game is over, scoring runs, `Result` is set, and `Decision` becomes null.
6. **Turn advance.** If the turn's main action has resolved, the turn ends. If the phase's `endWhen` holds, its `onExit` effects run, the phase changes, and the next phase's `onEnter` effects run. Those are ordinary effects, so the loop returns to step 3 and may stop for a choice. Otherwise the next player becomes active. A player with no legal main action is skipped; if everyone is skipped, the phase ends.
7. **Log.** The action is appended to `state.Log` and `Seq` increases. The pending decision is set for whoever acts next, and `Apply` returns the new state with its events.

Notes:

- Steps 5 and 6 run only when the stack and the trigger queue are both empty. End-of-season work therefore always waits for triggers.
- `NewGame` uses the same loop. It builds the initial state from `components`, pushes the `setup` effects, and runs to the first decision. In Everdell Duo that first decision belongs to Tortoise, who picks a Meadow card during the Winter steps.
- Automatic game steps (setup, season changes, scoring) are effects the engine runs with no acting player. They are a pure function of state, so they need no logged actions.
- `Apply` may use a mutable builder internally for speed. The contract is unchanged: the input state is never altered. Start with plain `with` expressions and measure first.

## Entities: how far to generalize "card"

This section answers open question 3.

**Proposal: generalize the instance on day one, and nothing else.** There is one runtime type, `Entity`, and one definition type, `EntityDef`. "Card" is a `kind` label in data, not a C# type.

```csharp
public sealed record EntityDef(
    string Id,
    string Kind,                                               // "card", "space", "worker", "riverTile", "eventTile"
    ImmutableArray<string> Extends,                            // archetypes merged in
    ImmutableSortedDictionary<string, PropValue> Props,        // color, type, points ... (string or integer)
    Cost? Cost,
    ImmutableArray<Ability> Abilities,                         // named | trigger | costModifier | action
    ImmutableSortedDictionary<string, Expr> Values,            // named numbers, e.g. "bonus"
    ImmutableSortedDictionary<string, Condition> Conditions);  // named tests, e.g. "requirement"
```

Why now and not later: Everdell Duo alone has five kinds of thing that need a location, an owner, abilities, or something sitting on them.

| Thing | What it needs |
| --- | --- |
| Cards | A cost, abilities, counters on them, cards tucked under them, workers on them |
| River tiles | An ability; sit on a board space; swapped each season |
| Event tiles | A requirement and points; sit on a board space; move to a player |
| Workers | An owner; sit on a space or on a card |
| Board spaces | An ability; hold a worker and sometimes a tile |

The rule "place a worker on a Farm, a River space, an Event, or a red card in either city" treats four of those alike. With a concrete `Card` type, that rule needs a shared interface on day one anyway. One flat record is less code than five parallel types plus the interface.

What stays concrete, deliberately:

- **Resources and tokens are counters,** never entities. Fungible things do not get identity.
- **No type hierarchy and no component system.** `kind` is a string checked against the definition's declared kinds. It carries no behaviour.
- **No custom schema per kind.** Every entity has the same fixed fields plus an open `props` bag.
- **One level of "on or under".** `Host` covers a worker on a space, a tile on a space, and a card under a card. Nothing is designed for deeper nesting.
- **No creating or destroying entities at runtime** in v1. Everything exists from setup.

The risk is the `props` bag becoming an untyped dumping ground. The guard is validation: a selector that tests a prop or value no definition carries is reported, which catches typos on either side.

## Authoring model

**Proposal: a set of files on disk that loads into one document in memory.** The engine only ever sees a single `GameDefinition`. A loader builds it from a folder, and an exporter writes it back as a folder or as one bundled JSON file.

A set keeps one card to one small diff, lets an agent edit a card without loading the whole game, and maps cleanly onto UI panels. One document in memory keeps validation, hashing and loading simple.

```csharp
public sealed record GameDefinition(
    // ... the full shape is in the Types tab
);
```

```text
games/everdell-duo/
  game.json          id, name, version, schema version, seats, counter groups
  counters.json      resources, tokens, tracks
  zones.json         zones and lookup tables
  archetypes.json    shared templates: critter, construction, the five colours
  cards/             critters.json, constructions.json
  tiles/             river.json, events.json
  board.json         board spaces: farms, river spaces, event spaces
  events.json        game-declared bus events
  procedures.json    reusable effects: playCard, refreshRiver, seasonCleanup ...
  actions.json       player actions
  rules.json         game-level triggers
  flow.json          phases, turn order, end of game
  setup.json         components and setup effects
  scoring.json       score categories and tiebreakers
  checks.json        author assertions and simulation invariants
```

Every element has a stable `id`. Diagnostics and coverage refer to elements by path, such as `cards/spelunker/abilities/0/effect/steps/1`.

### Editing

- A definition is immutable records, like state. An edit is a pure function from one `GameDefinition` to the next, so an editor gets undo for free and can validate after every change.
- The engine can export a JSON Schema for the whole format, using the schema exporter in System.Text.Json ([docs](https://learn.microsoft.com/dotnet/api/system.text.json.schema)). VS Code then gives completion and inline errors on hand-edited files.
- Changing a definition changes its hash. Saved games and replay records are tied to the hash they were made with. Replaying an old record against an edited definition is a deliberate regression test, not a load.

## Legal actions and views

### Enumerating legal actions

`LegalActions(state)` returns every legal answer to the pending decision. It evaluates conditions only. It never runs effects or builds trial states.

- **At a turn decision:** for each action in the definition, and each action granted by an entity in an active zone, enumerate its `params` from their selectors and keep the bindings whose `require` holds. Free actions are appended.
- **At a choice:** evaluate the choice's selector or option list against the current state, minus picks already made. Add `skip` or `done` where allowed.
- `CheckLegal(state, action)` tests one action directly, without enumerating the rest. `Apply` uses it.

What keeps it fast:

1. **Short lists by construction.** One pick per action means the branching factor is the size of one selector. An Everdell Duo turn decision has roughly 15 to 45 options.
2. **A compiled definition.** `Load` resolves every id to an index, builds the trigger index, and prepares action params. No string lookups happen at play time.
3. **Zone lists in state.** Selectors read a zone's contents directly and do not scan all entities.
4. **One payment solver,** with a memo per call, since many cards share a cost shape.
5. **Identical options collapse.** Three interchangeable workers give one `placeWorker` option per space, not three.

Targets to confirm during implementation, not measurements: `LegalActions` under 50 microseconds at an Everdell Duo turn decision, and a full random game under 10 milliseconds.

### Views

`View(state, viewer)` is a pure projection. Agents get a `PlayerView`, never a `GameState`.

```csharp
public sealed record PlayerView(
    PlayerId Viewer,
    FlowView Flow,                                          // phase, active player, global counters
    Decision? Decision,                                     // who must act
    ImmutableSortedDictionary<PlayerId, PlayerState> Players,
    ImmutableSortedDictionary<ZoneId, ZoneView> Zones,      // visible contents, or just a count
    ImmutableSortedDictionary<EntityId, Entity> Entities,   // visible entities only
    GameResult? Result,
    ImmutableList<GameAction> Log);                         // redacted
```

- **Zone visibility decides.** `public` shows contents to all, `owner` to the owning player, `hidden` to nobody. A zone the viewer cannot see appears as a count.
- **Hidden entities have no id in a view.** That stops a viewer tracking a card through the deck by its id.
- **Events are redacted by the same rule.** An entity's identity in an event is visible to a viewer who could see it in the zone it left or the zone it entered. When Hare draws, Tortoise sees "a card moved from the deck to Hare's hand".
- **The log is redacted too.** A pick that names a hidden entity shows as `"pick": "hidden"`.
- **RNG state, the stack and the trigger queue never appear** in a view.
- **Views are stateless in v1.** They show what is visible now, not what the viewer once saw. An agent that wants perfect recall keeps the redacted event stream.
- `LegalActions` is for the player named by `Decision`. The MCP layer serves it only to that player.

## Static validation

`GameEngine.Validate(def)` checks a definition for coherence without running a game. It is pure, takes a whole definition, and returns every problem it finds, not just the first.

```csharp
public static ValidationReport Validate(GameDefinition def);
public static ValidationReport ValidateFiles(IReadOnlyDictionary<string, string> jsonByPath);   // adds parse errors with line and column
```

Each `Diagnostic` has a severity, a stable code, a message, and the path of the element at fault, so a UI can underline the exact field. `Load` refuses a definition with any error. Warnings do not block.

The check lives in `TabletopEngine.Definitions`, and `GameEngine.Validate` forwards to it. An editor can therefore validate without loading the runtime.

| Check | Examples | Severity |
| --- | --- | --- |
| Structure | Unknown `op`; missing or mistyped field; unknown property, such as a misspelled key | Error |
| Identity | Duplicate id; an id with a reserved character | Error |
| References | A card, zone, counter, procedure, table, archetype, event or ability name that does not exist; a `$name` used before it is bound; a trigger on an undeclared event | Error |
| Scope | A counter used on a holder its `scope` does not allow; a slot index beyond a zone's slot count; a lookup-table entry out of range | Error |
| Numbers | Negative cost or amount; `min` above `max`; a start value outside a counter's bounds | Error |
| Deck math | Component counts against the author's `expect` assertions ("deck holds 80", "7 purple critters"); setup that deals more than a zone holds, where that is a literal sum; tiles dealt versus spaces to hold them | Error |
| Flow | Missing start phase; a `next` that goes nowhere; no path to an end; a turn phase with no main action | Error |
| Procedures | A procedure that calls itself, directly or through others | Error |
| Likely typos | A selector testing a prop value no definition has; an ability nothing invokes; a declared event nothing emits or hears | Warning |

Design points:

- **It reads definition records, not JSON text.** The same checks run on a loaded folder, a bundle, or a definition an editor holds in memory.
- **It is driven by the op catalogue.** Each op declares which of its fields are references and to what. A new op gets reference checking without new validation code.
- **It is cheap enough to call on every edit.** The work is linear in the size of the definition. No incremental mode is planned.
- **It stops at coherence.** Whether a game can deadlock, whether a card dominates, whether a trigger chain terminates: those belong to simulation. The one loop-related static check is procedure recursion, which is a plain graph cycle test.

## Testability

Everything here follows from three facts: `Apply` is pure, every input is an action, and state serializes canonically. `TabletopEngine.Testing` packages them.

```csharp
public interface IAgent { GameAction Choose(PlayerView view, ImmutableArray<GameAction> legal); }

public static class Simulator
{
    public static GameRecord Play(GameEngine engine, GameSetup setup, Func<PlayerId, IAgent> agents, SimOptions? options = null);
    public static FuzzReport Fuzz(GameEngine engine, int games, ulong seed, SimOptions? options = null);
}

public static class Replayer
{
    public static ReplayResult Replay(GameEngine engine, GameRecord record);   // final state plus per-step hashes
}
```

### Replay tests

- A `GameRecord` is the definition hash, the setup (seed and options), and the action list. It is the save format and the bug-report format.
- The test: play a game, keep its record and the canonical bytes of the final state, replay the record, and compare bytes.
- A stronger variant runs inside fuzzing. At a random step it serializes the state, reads it back, and continues from the copy. The final bytes must still match, which proves a paused stack survives a save.
- Records can carry a state hash every N actions. When a replay diverges, the report names the first action where it did.

### Fuzz playthroughs

`Fuzz` plays thousands of games with a seeded random agent that picks uniformly from `LegalActions`. The agent's randomness is separate from the game's RNG. After every `Apply` it checks:

| Invariant | Check |
| --- | --- |
| Counters stay in bounds | Every counter is within its declared `min` and `max`. This covers "resources never negative". |
| Entities are conserved | Each entity is in exactly one zone; zone lists and entity locations agree; hosts exist; a slot holds at most one entity. |
| No dead ends | A non-final state has a decision and at least one legal action. |
| Enumeration and legality agree | Every enumerated action passes `CheckLegal` and applies without rejection. Sampled illegal actions are rejected and return the same state object. |
| The settle loop halts | No `Apply` returns `Faulted`. The report keeps the highest step and trigger counts seen in one action. |
| The game terminates | Each game ends within an action cap set by the definition. |
| Views do not leak | No view contains the id of an entity in a zone hidden from that viewer. |
| State round-trips | Sampled states survive a JSON round trip byte for byte. |
| Author invariants hold | Conditions listed in the definition's `checks.json`, written in the same condition language as cards. |

- A failure saves the game's record. Because replay is exact, that record is a complete, deterministic reproduction.
- Games are independent and the engine holds no state, so fuzzing spreads across cores with no extra design.
- The machine counts executions per effect node. The fuzz report lists nodes never reached, which shows the cards or branches random play did not exercise.

### Golden master

One scripted competitive game of Everdell Duo, stored as a `GameRecord` with checkpoints.

- The script is chosen for coverage: every action type, each card colour, a visit to the opponent's Destination, an Event claimed, an Occupied token used, a star discount, a River refresh, and the Journey award.
- Checkpoints assert the state hash after setup and after each season, then the final scores and the full final state.
- It is recorded by playing through the text CLI with a fixed seed, then reviewed by hand against the rulebook.
- Entity ids come from component order, so reordering components in the definition invalidates the script. Appending does not. An intended rules change means re-recording and re-reviewing, which is what a golden master is for.

### Card scenarios

Per-card tests are data too: a starting-state patch, a list of actions, and conditions to assert. They live beside the game definition, so a card and its test can be authored together, by a person or an agent.

## Project layout

Four projects, one direction of dependency.

```text
TabletopEngine.sln
src/
  TabletopEngine.Definitions/   definition records, effect vocabulary, op catalogue, JSON, static validation
  TabletopEngine.Core/          state, machine, op handlers, event bus, cost pipeline, flow, legality, views, RNG
  TabletopEngine.Testing/       simulator, random agent, invariant checker, replayer, scenario runner
  TabletopEngine.Cli/           validate | simulate | replay | play (text)
games/
  nim/  pig/  high-card/        fixture games; JSON only
  everdell-duo/                 JSON definition files and card scenarios; no code
tests/
  TabletopEngine.Definitions.Tests/   JSON round trips, validation diagnostics
  TabletopEngine.Core.Tests/          one fixture per op, selectors, cost solver, serialization, determinism
  EverdellDuo.Tests/                  definition validates, card scenarios, fuzz, golden master
docs/
  vocabulary-changes.md         every change to the op vocabulary, and the card or rule that forced it
```

| Project | References | Why it is separate |
| --- | --- | --- |
| `TabletopEngine.Definitions` | Nothing | It cannot see `GameState`, so an `Apply(state)` method on an effect record cannot compile there. Locked decision 4 is enforced by the reference graph. A UI can also validate with this assembly alone. |
| `TabletopEngine.Core` | Definitions | The runtime. Everything public is on `GameEngine`, `GameJson` and the state records. |
| `TabletopEngine.Testing` | Core | A library, not code buried in a test project, so the CLI, the MCP server and the UI can all run simulations. |
| `TabletopEngine.Cli` | Testing | The way to play, fuzz and record the golden game before any UI exists. |

Later projects attach without touching these. `TabletopEngine.Mcp` wraps `GameEngine` methods as tools with the `ModelContextProtocol` SDK, and `TabletopEngine.Ui` calls the same methods.

The target framework is .NET 10, the current long-term-support release. Tests use xUnit. The root name is `TabletopEngine` and every namespace sits under it.

## Everdell Duo mapping

The mapping covers the competitive two-player game, which is the acceptance test. It was built from the rulebook's rules and its card index.

(See 05-everdell-duo-definition.md for the full worked definition. The mapping tables that were in this tab — components, turn structure, player actions, card colours, the cards that stress the design, River tiles, Events and seasons, end and scoring, and the named events Everdell Duo requires — are reproduced and extended there.)

## Invariants by construction

| Invariant | What makes it true | How it is checked |
| --- | --- | --- |
| State is fully serializable | State is records and sorted immutable collections of primitives. A paused effect is data in `Stack`. There are no delegates, no object references into the definition, and nothing held outside state. | Fuzz round-trips sampled states, including mid-effect ones. |
| The action log reconstructs state | State changes only inside `Apply`, which is a pure function of definition, state and action. Every agent input, sub-choices included, is an action. Setup is a function of the seed. | Replay test: the same definition, seed and actions give identical bytes. |
| One seeded RNG, in state | `RngState` is a field of `GameState`. Only `shuffle`, `roll` and setup read it, and each returns the next `RngState`. The engine never touches `System.Random`. | Replay test, plus a build check that the engine project does not reference `Random` or `Guid`. |
| Per-player views hide hidden information | Agents receive `PlayerView`. Zone visibility is declared in data and applied in one projection function. Events and the log pass through the same rule. Hidden entities carry no id. | Fuzz leak check on every view. |
| Legality and effects are separate | Legality is conditions (`params`, `require`, `canPay`), evaluated by `CheckLegal` and `LegalActions`. Effects are ops run by handlers. Handlers cannot reject, and condition code has no way to produce a new state. | Fuzz: every enumerated action applies, and illegal ones are rejected with the same state object. |
| Effect data is separate from the interpreter | They are different assemblies, and the data assembly cannot reference state. | The compiler. |
| Immutability reaches the collections | State and definition types use only `System.Collections.Immutable` collections. | A reflection test walks both type graphs and fails on any mutable collection or settable property. |

## Decisions for you

Status on 16 November: the four requests under "What I need from you" are answered, and the answers are recorded there. The design calls and rulings in the two tables stand as the working assumptions of the implementation spec. What is still open is listed in the Build order tab, under Still ambiguous.

### Design calls

| # | Decision | I recommend | If you choose otherwise |
| --- | --- | --- | --- |
| 1 | One pick per action, with sub-choices as separate logged actions | Yes | Composite actions need a second mechanism for choices that depend on revealed cards, and enumeration grows fast. |
| 2 | Triggers queue until the running effect ends; fixed order, active player first; no player-chosen order | Yes | Player-chosen order adds a decision to every multi-trigger event. "Instead of" effects need a separate replacement mechanism either way. |
| 3 | One flat `Entity` for cards, tiles, workers and spaces | Yes | A concrete `Card` type means parallel types for tiles, workers and spaces, plus a shared interface for worker placement. |
| 4 | Game-declared events such as `cardPlayed`, on top of fixed engine events | Yes. This refines the domain model, which describes one fixed engine list. | A purely engine-defined list forces the engine to know what "play" means in every game. |
| 5 | Automatic steps (setup, seasons, scoring) run as system effects, not as actions from an "environment" seat | Yes. This also refines the domain model. | Environment actions in the log are redundant with determinism and need a driver outside `Apply`. A scripted bot in a real seat is still an ordinary agent. |
| 6 | The log lives inside `GameState` | Yes, as the domain model says | A separate record makes states smaller and equal positions directly comparable, at the cost of a second object to carry. |
| 7 | Views are stateless: no memory of cards a player once saw | Yes, for v1 | Tracking knowledge adds a known-to set per entity and rules for when knowledge is lost. |
| 8 | The turn ends automatically when the main action resolves | Yes | The rulebook allows the discard-for-a-resource action "at any time on your turn". With auto-end, cards gained by your main action cannot be discarded until your next turn. An explicit `endTurn` fixes that and adds one action to every turn. |

### Everdell Duo rulings the rulebook leaves open

| # | Question | I would assume |
| --- | --- | --- |
| 9 | Two Chip Sweeps can activate each other. Is that a loop? | No. An ability that is already resolving cannot be invoked again. |
| 10 | What happens when the deck runs out? | A draw from an empty deck does nothing. The rulebook is silent. |
| 11 | "Each activation effect is optional." | Pure gains are written as mandatory, to avoid a prompt nobody would decline. Anything with a cost stays optional. |
| 12 | A player has no legal main action. | The turn is skipped, and the season ends if both players are skipped in a row. |

### What I need from you

- **The missing card data.** Answered: transcribe from the two PDFs in the Project. Done in the Everdell Duo definition tab, with a list of what the PDFs do not contain.
- **Scope of the first definition.** Answered: competitive two-player only. Co-op and challenge are later variants.
- **Budgets.** Answered: accepted as starting guesses, and all four are configuration. The fault limits are generous safety caps. The speed figure is a goal of 10 to 20 ms a game, not a hard requirement.
- **Names and tooling.** Answered: .NET 10, xUnit, a text CLI in this phase, and the root name `TabletopEngine`.
