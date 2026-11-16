# Core loop

`Apply` in pseudocode, precise enough to implement. Names match the Types tab.

## The machine

`Apply` builds a `Machine` around the input state, runs it, and returns its state. The machine is internal and lives for one `Apply` call.

```csharp
internal sealed class CompiledGame                 // built once by GameEngine.Load
{
    public GameDefinition Def { get; }
    public string Hash { get; }
    public LimitsDef Limits { get; }
    public ImmutableArray<Node> Nodes { get; }                                      // every effect node, by id
    public ImmutableSortedDictionary<string, EntityDef> Entities { get; }           // archetypes already merged in
    public ImmutableSortedDictionary<string, ImmutableArray<TriggerRef>> TriggersByEvent { get; }
    public ImmutableSortedDictionary<string, int> AbilityNode { get; }              // "<defId>/<abilityName>" -> node id
    public ImmutableArray<ZoneId> ZoneIds { get; }                                  // concrete zones: definition order, then seat order
}

internal sealed record Node(
    int Id,
    Effect Effect,
    string Path,                  // e.g. "entities/spelunker/abilities/0/effect/effect/steps/1"
    ImmutableArray<int> Children, // node ids of nested effects, in field order
    bool FoldsIntoChoice);        // on may, and on repeat with max: the first op reached is a choice

internal sealed record TriggerRef(string? DefId, int AbilityIndex, int Node);      // DefId null = a game rule

internal sealed class Machine
{
    public GameState State;                        // the working state; replaced, never edited in place
    public List<GameEvent> Events = new();         // returned by Apply; not stored in state
    public int Steps, TriggersRun;                 // counted against the limits
}

internal abstract record Step;
internal sealed record Done : Step;                                   // pop the frame; hand its Vars to the parent
internal sealed record Push(Frame Self, Frame Child) : Step;          // replace the top with Self, then push Child
internal sealed record Ask(Frame Self, Decision Decision) : Step;     // replace the top with Self, set Decision, stop
internal sealed record Fail : Step;                                   // unwind
```

**Node ids.** `Load` walks every effect tree in a fixed order and numbers the nodes from 0 in preorder. The order is: `actions` in array order; `entities` in id order, each ability in order (the effect of a `named`, `trigger` or `action` ability, or a modifier's `onUse`); `rules`; `procedures` in name order; `flow.phases` in order, `onEnter` then `onExit`; `setup.steps`. The numbering depends only on the definition, so a saved frame's `Node` means the same thing whenever that definition is loaded.

**Folding.** `FoldsIntoChoice` is computed at load. Follow the effect of a `may`, or of a `repeat` with `max`: through the first step of a `seq`, through a `call` into the procedure's effect, and through a nested `may` or `repeat` with `max`. If the walk ends at a choice op or a `pay`, the node folds.

**Limits.** `Limits` is the definition's `limits` with any `EngineOptions` override applied.

### RNG

PCG-32, implemented in the engine. All arithmetic wraps.

```text
Next(rng):                                   // returns (32-bit value, next RngState)
    old   = rng.State
    state = old * 6364136223846793005 + (rng.Stream | 1)          // 64-bit
    x     = (uint)(((old >> 18) ^ old) >> 27)
    rot   = (int)(old >> 59)
    return (RotateRight(x, rot), RngState(state, rng.Stream))

Seed(seed):                                  // from GameSetup.Seed
    rng = RngState(State: 0, Stream: (54 << 1) | 1)
    (_, rng) = Next(rng)
    rng = rng with { State = rng.State + seed }
    (_, rng) = Next(rng)
    return rng

NextBelow(rng, bound):                       // uniform in [0, bound), no modulo bias
    threshold = (uint)(0 - bound) % bound    // 32-bit unsigned
    loop:
        (r, rng) = Next(rng)
        if r >= threshold: return (r % bound, rng)

Shuffle(list, rng):                          // Fisher-Yates
    for i from list.Count - 1 down to 1:
        (j, rng) = NextBelow(rng, i + 1)
        swap list[i] and list[j]
    return (list, rng)
```

The first slice pins this with a golden test: the first ten outputs for seed 42 are recorded once and asserted from then on.

## Apply, Run and Unwind

```text
Apply(s, a):
    legal = CheckLegal(s, a)
    if not legal.IsLegal: return ApplyResult(Rejected, s, [], legal.Rejection, null)

    m = Machine(State: s)
    hidden = the arg names of a whose value is an entity not visible to every seat in s

    if a.Type == "choose":
        m.DeliverPick(a.Args["pick"])                    // append to the top frame's Picks; clear Decision
    else:
        (def, carrier) = FindAction(s, a.Type, a.Actor)  // a definition action, or one granted by an entity
        m.Emit("actionTaken", player: a.Actor, action: a.Type)
        m.PushRoot(node: def.Effect,
                   root: def.Slot == Main ? MainAction : FreeAction,
                   you: a.Actor, this: carrier,
                   vars: each arg of a parsed to a one-entity list)
        m.State = m.State with { Decision = null }

    fault = m.Run()
    if fault != null: return ApplyResult(Faulted, s, [], null, fault)       // s is returned untouched

    final = m.State with { Seq = s.Seq + 1, Log = s.Log.Add(LoggedAction(a, hidden)) }
    return ApplyResult(Applied, final, m.Events, null, null)


Run():                                                   // returns a Fault, or null
    loop:
        Steps += 1
        if Steps > Limits.MaxStepsPerAction:           return Fault(StepLimit)
        if State.Stack.Count > Limits.MaxStackDepth:   return Fault(DepthLimit)
        if State.Result != null:                       return null

        if State.Stack is not empty:
            match StepTop():
                Done:               PopAndHandBack()
                Push(self, child):  replace the top with self; push child
                Ask(self, d):       replace the top with self; State.Decision = d; return null
                Fail:               Unwind()
            continue

        if State.Triggers is not empty:
            TriggersRun += 1
            if TriggersRun > Limits.MaxTriggersPerAction: return Fault(TriggerLimit)
            t = State.Triggers[0]; remove it from the queue
            PushRoot(node: t.Node, root: Trigger, you: t.Controller, this: t.Source,
                     vars: one "event.<field>" entry per field of t.Event)
            continue

        if any condition in Flow.EndWhen holds: EndGame(); return null
        if Advance() == Stop: return null                // Advance sets Decision when it stops


StepTop():
    f = the top frame; node = Nodes[f.Node]
    return OpHandlers[type of node.Effect](node, f, this)             // Done, Push, Ask or Fail


PopAndHandBack():
    f = pop
    if f.Root != null:
        if f.Root == MainAction: Flow.MainActionDone = true
        return                                           // a root has no parent
    parent = the top frame
    if Nodes[parent.Node].Effect is Call or Invoke: return            // fresh scope: nothing is handed back
    replace the top with parent with { Vars = f.Vars }


Unwind():                                                // the top frame returned Fail
    loop:
        f = pop                                          // its Vars are dropped
        if f.Root != null:
            if f.Root == MainAction: Flow.MainActionDone = true
            return
        t = the top frame; op = Nodes[t.Node].Effect
        if op is May:     pop; return                    // the may is over
        if op is Repeat:  pop; return                    // the loop is over
        if op is Invoke:  pop; return                    // the ability is over
        if op is ForEach: return                         // stay on it; it moves to its next element
        // Seq, If, Call, Let, ChooseBranch, Pay: keep unwinding


PushRoot(node, root, you, this, vars):
    push Frame(Node: node, Pc: 0, Root: root, You: you, This: this, Vars: vars, Picks: [], Skippable: false)

Child(parent, node, skippable = false):                  // the frame an op pushes for a nested effect
    return Frame(Node: node, Pc: 0, Root: null, You: parent.You, This: parent.This,
                 Vars: parent.Vars, Picks: [], Skippable: skippable)
```

What this fixes in place:

- `Apply` never returns a half-run state. On a fault the working state is dropped and the input state is returned.
- The bottom frame of every action, trigger and system effect carries `Root`. `Unwind` never pops past it, so a failing free action cannot disturb the choice it interrupted.
- Triggers are taken only when the stack is empty. A paused choice therefore keeps queued triggers waiting until its whole action has finished.
- `Flow.EndWhen` is tested before `Advance`, and only when nothing is running.
- `MainActionDone` is set when a main action's root pops, whether it finished or failed.
- `call` and `invoke` start their child with fresh variables instead of the parent's. `Child` shows the common case; those two handlers build the frame themselves.

## Pause and resume

**Pausing.** A handler returns `Ask(self, decision)`. `Run` stores `self` on top of the stack, sets `State.Decision`, and returns. `Apply` appends the action to the log and returns the state. The whole continuation is `State.Stack`.

**Resuming.** The next `Apply` receives a `choose` action. `CheckLegal` recomputes the top frame's options from the current state and checks the pick is among them. `DeliverPick` appends the key to that frame's `Picks`. `Run` then steps the same frame again, and its handler sees the new pick and carries on.

```text
DeliverPick(key):
    f = the top frame
    replace the top with f with { Picks = f.Picks.Add(key) }
    State = State with { Decision = null }

Options(s):                                   // pure; used by LegalActions, CheckLegal and the handlers
    f = the top frame of s; node = Nodes[f.Node]
    return the option keys node's handler would offer for f in s, changing nothing
```

A handler never trusts stored options. Each time it is stepped it rebuilds the candidates, drops picks that are no longer valid, and decides again whether to finish, auto-pick or ask. That is what lets a free action change the state underneath a pending choice.

**A `may` that does not fold.** It returns `Ask` with the options `yes` and `no`, at `Pc` 2. On `yes` it pushes its effect. On `no` it is Done.

**A `may` that folds.** It pushes its effect with `Skippable` true. `seq` passes the flag to step 0 only, and `call` passes it to the procedure's first frame. The first choice reached offers `skip`. Choosing `skip` returns Fail, which `Unwind` carries back to the `may`.

**Forced picks.** When exactly one option exists and neither `done` nor `skip` is allowed, the handler appends it, emits `choiceForced`, and continues. No action is logged. Replay reproduces it, because it is a function of state.

**Free-action interrupts.** A `free` action is legal at a pending choice when the decider is the active player in a turn, and no payment is being planned. `Apply` pushes it as a `FreeAction` root above the paused frame. When that root pops, `Run` steps the paused frame again, which asks again with fresh options.

```text
InterruptAllowed(s):
    return s.Decision.Kind == Choice
       and s.Flow.Stage == Turns
       and s.Decision.Player == s.Flow.Active
       and no frame f in s.Stack has (Nodes[f.Node].Effect is Pay and f.Pc < 3)
```

### Frame protocol

What `Pc` and `Picks` mean for each op. Everything a handler needs in order to resume is in its frame.

| Op | `Pc` | `Picks` |
| --- | --- | --- |
| `seq` | Index of the next step | Unused |
| `if` | 0 before branching, 1 after the branch returns | Unused |
| `may` | 0 at start, 1 while the effect runs, 2 while waiting for yes or no | The yes or no answer |
| `forEach`, fixed | 0 before the list is taken; then the next element's index plus 1 | The element keys, fixed at the first step |
| `forEach`, chooser | 0 while picking, 1 while the body runs | Keys already processed |
| `repeat` | Iterations started so far | With `times`: the evaluated count, once |
| `call` | 0 at start, 1 after the body returns | Unused |
| `invoke` | 0 at start, 1 after the body returns | The resolved target's key |
| `let`, `settle`, every change op but `pay` | A single step | Unused |
| `chooseEntity`, `chooseCounter`, `chooseNumber` | 0 | Picks so far |
| `chooseBranch` | 0 while picking; then 1 plus the index of the chosen branch being run | Chosen branch ids |
| `pay` | 0, 1, 2 for the planning stages; 3 plus the index of the `onUse` being run | Plan picks, prefixed `m:`, `v:`, `g:` |

`settle` is the one op that pushes a root rather than a child: while triggers are queued it pushes the next one above itself and stays on the stack, and it is Done when the queue is empty.

## Emit and trigger matching

Every change op and every `emit` calls `Emit`. Matching happens at once, against the state as it is right after the change.

```text
Emit(name, fields):
    e = GameEvent(name, fields, SeenBy(name, fields))
    Events.Add(e)
    for each candidate c in Candidates(name):                              // fixed order, below
        env = { $this: c.Source, $you: c.Controller, $event.<field>: each field of e }
        if Matches(c.Trigger.Where, e, env) and (c.Trigger.If is null or Holds(c.Trigger.If, env)):
            State.Triggers = State.Triggers.Add(PendingTrigger(c.Source, c.Controller, c.Node, e))


Candidates(name):                             // this order is the resolution order for one event
    1. each game rule with On == name, in definition order               (Source: null, Controller: null)
    2. each entity in a shared active zone: zones in definition order, then zone order
    3. for each seat, starting at Flow.Active (or the first seat when nobody is active), in seat order:
           each entity in that seat's active zones: zones in definition order, then zone order
    For an entity, take its definition's trigger abilities with On == name, in ability order.
    Controller is the seat that owns the entity's zone, and null in a shared zone.
    TriggersByEvent[name] says which definitions are worth looking at, so most entities are skipped.


Matches(where, e, env):                       // every listed field must match; a null where matches
    for each (field, m) in where:
        v = e.Fields[field]; if v is absent: return false
        by the field's declared type:
            Player:         v.Text == Resolve(m.Player, env)
            Entity:         the entity in v passes m.Entity (a selector's filters, or equality with a reference)
            Zone:           v.Text == Resolve(m.Zone, env)
            Counter, Text:  v.Text == m.Text
            Number:         Compare(m.Number.Op, v.Number, Eval(m.Number.Value, env))
    return true
```

Consequences:

- The queue is first-in first-out. Triggers from one event sit together in candidate order, and triggers from a later event sit behind them.
- A trigger is live because its entity is in an active zone at the moment the event is emitted. Nothing is registered or unregistered.
- `where` and `if` are evaluated at emission. The effect runs later, against the state as it is then, and its ops fizzle or fail in the normal way if things have changed.
- A card that enters an active zone and then causes an event can hear that event. Whether Shopkeeper hears its own `cardPlayed` is decided in data, by its `"not": "$this"` filter.

### Who sees an event

```text
SeatsThatSee(zone):
    Public zone -> every seat;   Owner zone -> the owning seat;   Hidden zone -> nobody

SeenBy(name, fields):
    entityMoved, entityAttached:  SeatsThatSee(from) union SeatsThatSee(to)
    revealed:                     the "player" field's seat, or every seat when it is absent
    any other event:              the seats that see every entity field in the zone it is in now
    an event with no entity field: every seat

ViewEvents(events, viewer):
    for each e:
        if viewer is in e.SeenBy: keep e as it is
        else: keep e with every entity field replaced by an empty list
```

## Advance, end of game, new game

`Advance` runs only when the stack and the trigger queue are both empty. Each call makes one transition and returns `Continue`, or sets the next decision and returns `Stop`. Anything it emits can queue triggers, which `Run` resolves before calling `Advance` again.

```text
Advance():
    phase = the PhaseDef whose Id == Flow.Phase
    match Flow.Stage:

      Entering:                                        // every onEnter effect has resolved
        if phase.Turns is null or Holds(phase.EndWhen):
            BeginExit(phase)
        else:
            Flow = Flow with { Stage: Turns, Active: Resolve(phase.Turns.First), Turn: 0,
                               TurnOpen: false, MainActionDone: false, Skips: 0 }
        return Continue

      Turns:
        if not Flow.TurnOpen:
            if LegalMainActions(Flow.Active) is empty:
                Emit("turnSkipped", player: Flow.Active)
                Flow.Skips += 1
                if phase.Turns.OnNoAction == EndPhase or Flow.Skips >= Seats.Count: BeginExit(phase)
                else: Flow.Active = NextSeat(Flow.Active)
            else:
                Flow = Flow with { TurnOpen: true, Turn: Flow.Turn + 1 }
                Emit("turnBegan", player: Flow.Active)
            return Continue

        if Flow.MainActionDone:
            Emit("turnEnded", player: Flow.Active)
            Flow = Flow with { TurnOpen: false, MainActionDone: false, Skips: 0 }
            if Holds(phase.EndWhen): BeginExit(phase)
            else: Flow.Active = NextSeat(Flow.Active)
            return Continue

        State.Decision = Decision(Player: Flow.Active, Kind: Turn, Node: null, Prompt: null)
        return Stop

      Exiting:                                         // every onExit effect has resolved
        Emit("phaseEnded", phase: phase.Id)
        if phase.Next is null: EndGame(); return Stop
        EnterPhase(phase.Next)
        return Continue

      Ended:
        return Stop


BeginExit(phase):
    Flow = Flow with { Stage: Exiting, Active: null, TurnOpen: false }
    PushSystemEffects(phase.OnExit)

EnterPhase(id):
    Flow = Flow with { Phase: id, Stage: Entering, Round: Flow.Round + 1, Active: null }
    Emit("phaseBegan", phase: id)
    PushSystemEffects(that phase's OnEnter)

PushSystemEffects(effects):                            // pushed last to first, so the first effect is on top
    for each effect e, from the last to the first:
        PushRoot(node: e, root: System, you: null, this: null, vars: {})

NextSeat(seat):          the seat after it in Game.Seats, wrapping
LegalMainActions(seat):  the Main-slot actions that TurnActions(state, seat) returns


EndGame():
    for each seat p, in seat order:
        lines  = for each ScoreLine l: l.Id -> Eval(l.Value, { $you: p })
        sheet[p] = ScoreSheet(lines, Total: the sum of lines, Tiebreakers: each Eval(t, { $you: p }))
    rank seats by Total, then by Tiebreakers left to right; highest first, or lowest first when Winner is Lowest
    winners = every seat equal to the best seat on Total and on every tiebreaker
    State = State with { Result: GameResult(winners, sheet), Decision: null,
                         Flow: Flow with { Stage: Ended, Active: null } }
    Emit("gameEnded")


NewGame(setup):
    s = an empty state with DefinitionHash, Setup: setup, Seq: 0, Rng: Seed(setup.Seed)
    s.Players[p].Counters[c] = c.Start      for each seat p and each counter c with Player scope
    s.Globals[c] = c.Start                  for each counter c with Game scope
    s.Zones[z] = empty                      for each concrete zone; a Slots zone is a list of nulls
    for each component in order; for each definition it names, in id order; Count times; per seat when PerSeat:
        create Entity(Id: the next id from e1, Def,
                      Owner: the seat when the zone is per-player, else null,
                      Zone, Slot: the lowest empty slot in a Slots zone, Host: null, Counters: {})
    s.Flow = FlowState(Phase: Flow.Start, Stage: Entering, Round: 0, Turn: 0, Active: null,
                       TurnOpen: false, MainActionDone: false, Skips: 0)

    m = Machine(s)
    m.Emit("gameStarted")
    m.PushSystemEffects(Setup.Steps)
    step until the stack and the trigger queue are empty           // setup may not ask for a decision
    m.EnterPhase(Flow.Start)                                       // Round becomes 1; the first onEnter is pushed
    fault = m.Run(); if fault != null: throw EngineFaultException(fault)
    return m.State                                                 // Seq 0, empty Log, first Decision set
```

Notes:

- A choice inside `setup.steps` is a validation error, because setup has nobody to ask. A choice inside a phase's `onEnter` is allowed, and is how Everdell Duo's first decision arises.
- Several `onEnter` effects sit on the stack together. Each is its own root, so one failing does not stop the next. Triggers they cause wait until all of them have resolved.
- `Round` counts phases entered. The four Everdell Duo seasons are rounds 1 to 4.
- `EndGame` only evaluates. Anything that must change state at the end, such as awarding Journey, is in the last phase's `onExit`.

## CheckLegal and LegalActions

Both are pure functions of the state. Neither runs an effect or builds a trial state.

```text
LegalActions(s):
    if s.Result != null: return []
    d = s.Decision
    if d.Kind == Turn:
        return TurnActions(s, d.Player)                        // main and free actions
    // d.Kind == Choice
    result = [ GameAction(d.Player, "choose", { pick: key }) for each key in Options(s) ]
    if InterruptAllowed(s):
        result += the Free-slot actions in TurnActions(s, d.Player)
    return result


TurnActions(s, seat):
    result = []
    for each (def, carrier) in AvailableActions(s, seat):      // fixed order, below
        for each binding b in Bindings(s, def, seat, carrier):
            env = { $you: seat, $this: carrier } + b
            if def.Require is null or Holds(def.Require, env):
                result.Add(GameAction(seat, def.Id, b written as entity-id strings))
    return result


AvailableActions(s, seat):
    1. every ActionDef in the definition, in array order                       (carrier: null)
    2. every ActionAbility on an entity in an active zone the seat controls:
       zones in definition order, then zone order, then ability order         (carrier: that entity)
    A granted action on an entity in a shared active zone is offered to every seat.


Bindings(s, def, seat, carrier):                               // one entity per param
    names = the keys of def.Params, in ordinal order
    bind them one at a time: the candidates for a name are Eval(def.Params[name]) with the earlier names bound
    the result is every combination, in candidate order; an action with no params has one empty binding
    two candidates that are interchangeable (same Def, Zone, Owner, Host and Counters, nothing attached)
    give one binding, using the lower entity id


CheckLegal(s, a):
    if s.Result != null:                          reject GameOver
    d = s.Decision
    if a.Actor != d.Player:                       reject NotYourDecision

    if a.Type == "choose":
        if d.Kind != Choice:                      reject WrongDecisionKind
        if a.Args is exactly { pick } and its value is in Options(s): legal
        otherwise:                                reject NotAnOption

    (def, carrier) = FindAction(s, a.Type, a.Actor)            // searches AvailableActions
    if not found:                                 reject UnknownAction
    if d.Kind == Choice and not (def.Slot == Free and InterruptAllowed(s)):
                                                  reject WrongDecisionKind
    if the keys of a.Args != the keys of def.Params: reject BadArgument
    bind each param in name order; its value must parse as an entity id and be among that param's candidates
        otherwise:                                reject BadArgument
    if def.Require is not null and not Holds(def.Require, env): reject RequirementNotMet
    legal
```

Guarantees, each asserted by the fuzz suite:

- Every action `LegalActions` returns passes `CheckLegal`, and `Apply` then returns `Applied`.
- A state that is not final has a decision and at least one legal action. `Advance` stops on a turn decision only after confirming a legal main action exists, and a choice op asks only when it has at least two answers to offer.
- `CheckLegal` tests one action without enumerating the others. Its cost is one membership test per param plus one `require`.
- At a turn decision `MainActionDone` is always false, so every main action that passes its `require` is offered.

### The view

```text
View(s, viewer):
    Zones[z]   = ZoneView(Count: the number of entities,
                          Items: the list when SeatsThatSee(z) contains viewer, else null)
    Entities   = the entities whose zone the viewer may see
    Players[p] = p's counters with Visibility Public, plus those with Owner when p == viewer
    Globals    = the game counters with Visibility Public
    Log        = each LoggedAction's Action; when Actor != viewer, every arg in HiddenArgs reads "hidden"
    Flow, Decision and Result are copied as they are
    Stack, Triggers and Rng are never included
```
