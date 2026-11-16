# Op reference

One entry per op: arguments and types, precondition, what it does to state, events emitted, and failure behaviour.

## Shared rules

**Defaults.** `who`, `payer`, `as`, `to` on `gain` and `from` on `lose` default to `$you`. `amount`, `min` and `max` default to 1. In chooser order, `forEach` defaults `min` and `max` to "all of them".

**Outcomes.** Stepping a frame produces exactly one of four outcomes.

| Outcome | Meaning |
| --- | --- |
| Done | The op finished. Its frame is popped and its bindings are handed to the parent. |
| Push | The op needs a child effect run first. The frame stays, with its `Pc` advanced. |
| Ask | The op needs a player. The machine stops and `state.Decision` is set. |
| Fail | The op could not be carried out. The machine unwinds. |

**Fizzle versus fail.** A fizzle is a Done that changed nothing, because the op's target was missing or empty. It emits `fizzled` and the sequence carries on. A fail means a required payment or choice was impossible, or the player declined. It stops the sequence it is in.

| Fizzle: carry on | Fail: stop |
| --- | --- |
| A reference or target resolves to nothing | A choice has fewer options than its `min` |
| `move`, `attach` with nothing to move or nowhere to put it | The player picks `skip` at a folded choice |
| `invoke` on an entity without that ability, or one already resolving | `lose` without `upTo` when the holder has too little |
| `gain`, `set`, `transfer` on a holder that cannot hold that counter | `pay` with no feasible plan |
| `roll` with fewer than one side | `chooseNumber` with `min` above `max` |

**How a fail unwinds.** The machine pops the failing frame, then keeps popping until it reaches a boundary.

| Boundary | What happens there |
| --- | --- |
| `may` | The `may` is over. The enclosing sequence continues. |
| `repeat` | The loop ends. The enclosing sequence continues. |
| `forEach` | That element is abandoned. The loop continues with the next. |
| `invoke` | The ability is over. The caller continues. |
| A root frame | That action, trigger or system effect is over. |

`seq`, `if`, `call`, `let` and `chooseBranch` are not boundaries, so a fail passes through them. Changes made before the failure stay made. That is why a payment is written "choices first, then changes".

**Variables.** A child frame starts with its parent's variables and hands its own back when it finishes, so a name bound by one step is visible to later steps. Three things start a fresh scope and hand nothing back: `call` (the callee sees only its parameters), `invoke` (the ability sees nothing), and a trigger (its effect sees only `$event.*`). Bindings made under a frame that failed are dropped.

**Engine events and their fields.** Every emitted event is matched against live triggers at once, and matches queue; see the Core loop tab. A `?` marks a field that may be absent.

| Event | Fields |
| --- | --- |
| `counterChanged` | `player?`, `entity?`, `counter`, `delta`, `value`. Neither holder field set means game scope. |
| `entityMoved` | `entity`, `from`, `to` |
| `entityAttached` | `entity`, `host`, `from`, `to` |
| `abilityInvoked` | `entity`, `ability`, `player?` |
| `zoneShuffled` | `zone` |
| `revealed` | `entities`, `player?` (absent = every seat) |
| `rolled` | `sides`, `value` |
| `choiceForced` | `player`, `pick` |
| `fizzled` | `op`, `reason` |
| `actionTaken` | `player`, `action` |
| `turnBegan`, `turnEnded`, `turnSkipped` | `player` |
| `phaseBegan`, `phaseEnded` | `phase` |
| `gameStarted`, `gameEnded` | none |

## Control ops

### seq

- **Arguments:** `steps` Effect[] (required; may be empty).
- **Does:** runs the steps in order. `Pc` is the index of the next step.
- **Emits:** nothing.
- **Cannot proceed:** a failing step fails the whole `seq`, and later steps do not run.

### if

- **Arguments:** `cond` Condition (required), `then` Effect (required), `else` Effect (optional).
- **Does:** evaluates `cond` once, then runs `then` when true, or `else` when false and present.
- **Emits:** nothing.
- **Cannot proceed:** never fails by itself; a fail in the branch passes through.

### may

- **Arguments:** `effect` Effect (required), `who` PlayerRef (default `$you`), `prompt` string (optional).
- **Does:** lets `who` decline `effect`. If the first op the effect reaches is a choice, no separate question is asked and that choice gains a `skip` option. "First op" looks through the first step of a `seq`, through `call`, through a nested `may`, and through `repeat` with `max`. Otherwise `who` is asked `yes` or `no` before the effect starts.
- **Emits:** nothing.
- **Cannot proceed:** never fails. A fail beneath it, `skip` included, ends the `may` and the enclosing sequence continues.

### forEach

- **Arguments:** `over` Iterable (required), `bind` string (required), `effect` Effect (required), `order` `fixed` or `chooser` (default `fixed`), `who` PlayerRef (the chooser), `min` and `max` Expr (chooser order only), `prompt` string.
- **Does, fixed order:** evaluates `over` once and runs `effect` once per element in canonical order, with the element bound to `bind`.
- **Does, chooser order:** before each iteration it re-evaluates `over`, removes elements already processed, and asks `who` to pick the next. `done` is offered once `min` elements have been processed. It stops after `max`, or when none remain.
- **Elements:** an entity (bound as a one-entity list), a seat, or a counter id.
- **Emits:** `choiceForced` when a pick is forced.
- **Cannot proceed:** an empty `over` is Done. A fail inside one iteration abandons that element only.

### repeat

- **Arguments:** `effect` Effect (required), and exactly one of `times` Expr or `max` Expr. `who` PlayerRef applies with `max`.
- **Does, ****`times`****:** evaluates it once and runs `effect` that many times.
- **Does, ****`max`****:** runs `effect` up to that many times. Each iteration is optional, exactly as if wrapped in `may`.
- **Emits:** nothing.
- **Cannot proceed:** a fail or a decline in any iteration ends the loop. The `repeat` never fails. A count of zero or less is Done.

### call

- **Arguments:** `procedure` string (required), `args` map of parameter name to value, `as` PlayerRef (optional; sets `$you` for the callee).
- **Requires:** every non-optional parameter has an argument. Validation enforces this.
- **Does:** evaluates the arguments in the caller's scope, then runs the procedure's effect in a fresh scope holding only its parameters. `$this` is inherited, and so is $you unless as is given.
- **Emits:** nothing.
- **Cannot proceed:** an argument that resolves to nothing is passed as an empty list or 0. A fail inside passes through to the caller.

### invoke

- **Arguments:** `target` EntityRef (required), `ability` string (required), `as` PlayerRef (default `$you`).
- **Requires:** the target exists, its definition has a named ability of that name, and that ability is not already on the stack for that entity.
- **Does:** runs the ability's effect in a fresh scope with `$this` set to the target and `$you` set to `as`. The resolved target is stored in `Picks[0]` for the re-entrancy test.
- **Emits:** `abilityInvoked`.
- **Cannot proceed:** an unmet requirement is a fizzle. A fail inside ends the ability, and the caller continues.

### let

- **Arguments:** `bind` string (required), and exactly one of `number` Expr, `player` PlayerRef, `entities` Target, `zone` ZoneRef, `counter` CounterRef, `text` string.
- **Does:** evaluates the value now and binds it. An `entities` value is a snapshot list.
- **Emits:** nothing.
- **Cannot proceed:** a value that cannot be resolved is a fizzle and the name stays unbound.

### settle

- **Arguments:** none.
- **Does:** if triggers are queued, resolves them now, each as its own root in queue order, including any they queue in turn. Then the sequence continues.
- **Emits:** nothing itself.
- **Cannot proceed:** never fails. Triggers resolved here count toward `maxTriggersPerAction`.

## Choice ops

All four share one pick loop. It runs every time the frame is stepped, so options are always computed from the current state.

```text
picked   = frame.Picks, minus any that are no longer valid candidates
options  = the op's candidates now, minus what picked has used up
lo, hi   = min and max, evaluated now

if picked.Count == hi or options is empty:
    if picked.Count < lo: return Fail
    bind the result; return Done

canStop = picked.Count >= lo
canSkip = frame.Skippable and picked.Count == 0 and lo >= 1

if not canStop and not canSkip and options.Count == 1:
    append that option to Picks; emit choiceForced; run the loop again
else:
    return Ask(who, options + ["done" if canStop] + ["skip" if canSkip])

when the answer arrives:
    "skip" -> Fail        "done" -> bind the result; Done        otherwise -> append to Picks; run the loop again
```

An answer is the action `{ "type": "choose", "args": { "pick": "<key>" } }`. Reserved keys are `done`, `skip`, `yes` and `no`.

### chooseEntity

- **Arguments:** `from` Target (required), `bind` string (required), `min` and `max` Expr, `who` PlayerRef, `prompt` string.
- **Options:** the entities in `from`, in canonical order. The key is the entity id, such as `e23`.
- **Does:** binds the picked entities, in pick order, as an entity list.
- **Emits:** `choiceForced` when a pick is forced.
- **Cannot proceed:** fails when fewer candidates exist than `min`, or on `skip`.

### chooseCounter

- **Arguments:** `from` CounterSet (required), `bind` string (required), `min` and `max` Expr, `distinct` bool (default false), `heldBy` HolderRef (optional), `who`, `prompt`.
- **Options:** the counter ids in `from`, in listed order. With `distinct`, an id can be picked once. With `heldBy`, an id can be picked at most as many times as that holder has of it.
- **Does:** binds a counter bag that counts the picks.
- **Emits:** `choiceForced` when a pick is forced.
- **Cannot proceed:** fails when `min` cannot be reached, or on `skip`.

### chooseNumber

- **Arguments:** `min` Expr (required), `max` Expr (required), `bind` string (required), `who`, `prompt`.
- **Options:** every integer from `min` to `max`, as decimal strings. One pick.
- **Does:** binds the number.
- **Emits:** `choiceForced` when `min` equals `max`.
- **Cannot proceed:** fails when `min` is above `max`, or on `skip`.

### chooseBranch

- **Arguments:** `options` Branch[] (required), `min` and `max` Expr, `who`, `prompt`. A Branch is `id` string (required), `require` Condition (optional), `effect` Effect (required).
- **Options:** the ids of branches whose `require` holds now. Each can be picked once.
- **Does:** once picking is finished, runs the chosen branches' effects in pick order. It binds nothing.
- **Emits:** `choiceForced` when a pick is forced.
- **Cannot proceed:** fails when fewer branches are available than `min`, or on `skip`. A fail inside a branch effect passes through.

## Change ops

### gain

- **Arguments:** either `counter` CounterRef with `amount` Expr, or `bag` (the name of a counter-bag variable). `to` HolderRef (default `$you`).
- **Requires:** the holder exists and the counter's `scope` allows that kind of holder.
- **Does:** adds the amount to each counter, capped at the counter's `max`.
- **Emits:** one `counterChanged` per counter whose value changed.
- **Cannot proceed:** an unmet requirement is a fizzle. An amount of zero or less does nothing and emits nothing.

### lose

- **Arguments:** `counter` with `amount`, or `bag`. `from` HolderRef (default `$you`). `upTo` bool (default false).
- **Does:** subtracts. With `upTo` it subtracts what is there and never goes below the counter's `min`.
- **Emits:** one `counterChanged` per counter whose value changed.
- **Cannot proceed:** without `upTo`, if any counter would fall below its `min` the op fails and nothing is subtracted. A missing holder is a fizzle.

### set

- **Arguments:** `of` HolderRef, `counter` CounterRef, `value` Expr. All required.
- **Does:** sets the counter, clamped to its `min` and `max`.
- **Emits:** `counterChanged` if the value changed.
- **Cannot proceed:** a missing holder or disallowed scope is a fizzle.

### transfer

- **Arguments:** `from` HolderRef, `to` HolderRef, `counter` CounterRef (all required), `amount` Expr (optional; default is everything `from` has).
- **Does:** moves the lesser of `amount` and what `from` has. The receiver's `max` caps what arrives; the rest stays with `from`.
- **Emits:** two `counterChanged` events, the giver's first.
- **Cannot proceed:** never fails. A missing holder is a fizzle.

### move

- **Arguments:** `what` Target (required), `to` ZoneRef (required), `position` `default`, `top` or `bottom`, `bind` string (optional).
- **Does, for each entity in order:** removes it from its zone (a slot becomes empty), clears its `Host`, applies the destination zone's `reset`, and inserts it. In a Stack it goes on top unless `bottom`. In a List it goes at the end unless `top`. In a Slots zone it takes the lowest empty slot.
- **Note:** entities attached to a moved entity are not moved and stay attached. Moving several cards onto a stack one at a time reverses their order.
- **Binds:** the entities actually moved.
- **Emits:** `entityMoved` per entity moved.
- **Cannot proceed:** an empty `what` or an unknown zone is a fizzle. An entity already in the destination zone, or a Slots zone with no empty slot, skips that entity.

### attach

- **Arguments:** `what` Target (required), `to` EntityRef (required), `zone` ZoneRef (required; where attached entities are kept), `bind` string (optional).
- **Does, for each entity:** moves it into `zone` as `move` would, then sets its `Host` to the target. An entity already in `zone` only changes host.
- **Emits:** `entityAttached` per entity.
- **Cannot proceed:** a missing host or an empty `what` is a fizzle.

### shuffle

- **Arguments:** `zone` ZoneRef (required; Stack or List layout).
- **Does:** a Fisher-Yates shuffle of the zone's list using `state.Rng`, and stores the advanced RNG.
- **Emits:** `zoneShuffled`.
- **Cannot proceed:** a zone with fewer than two entities is left alone and the RNG is not advanced.

### refill

- **Arguments:** `zone` ZoneRef (required; Slots layout), `from` ZoneRef (required).
- **Does:** for each empty slot in ascending index, moves the first entity of `from` into it. Stops when `from` is empty.
- **Emits:** `entityMoved` per entity.
- **Cannot proceed:** with no empty slot or an empty `from` it is Done and nothing happens.

### reveal

- **Arguments:** `what` Target (required), `to` PlayerRef (optional; default every seat).
- **Does:** nothing to state.
- **Emits:** one `revealed` event carrying the entity list, with `SeenBy` set to `to` plus anyone who could already see them.
- **Cannot proceed:** an empty `what` does nothing and emits nothing.

### roll

- **Arguments:** `sides` Expr (required), `bind` string (required).
- **Does:** draws a uniform integer from 1 to `sides` using `state.Rng`, stores the advanced RNG, and binds the number.
- **Emits:** `rolled`.
- **Cannot proceed:** `sides` below 1 is a fizzle.

### emit

- **Arguments:** `event` string (required; a game-declared event), `with` map of field name to value.
- **Does:** nothing to state.
- **Emits:** that event. `SeenBy` is computed from its entity fields.
- **Cannot proceed:** never fails. A field that resolves to nothing is left absent.

## pay

- **Arguments:** exactly one of `for` EntityRef (pay that entity's `cost`) or `cost` Cost (an explicit cost). `payer` PlayerRef (default `$you`). `discount` Discount (optional).
- **Requires:** at least one feasible plan. The condition `canPay` is exactly this test.
- **Does:** gathers a plan one pick at a time, then commits it atomically.
- **Emits:** `counterChanged`, `entityMoved`, `entityAttached`, `choiceForced`.
- **Cannot proceed:** with no feasible plan it fails and nothing changes. `skip` is offered at the first pick when the frame is skippable.

### Which modifiers are considered

1. Every `costModifier` on an entity in an active zone the payer controls, in zone-definition order, then zone order, then ability order.
2. Every `costModifier` on the definition of the entity being paid for. This is how an alternative cost printed on the card itself works.

A modifier is available when `appliesTo` matches the entity being paid for, `require` holds, and its `price` can be met. Inside a modifier, `$this` is its carrier, `$you` is the payer, and `$card` is the entity being paid for.

### What a plan is

A plan is a set of modifiers M, a counter vector v the payer will spend, and one entity for every give-up slot. It is feasible when all of these hold:

1. M has at most one modifier per `group`. If `discount.group` is set, M has none from that group.
2. M has at most one `replace` modifier. If it has one, it has no other modifier, and the discount is ignored.
3. v is reachable (below), and the payer holds at least v plus any price charges that name the payer.
4. Every other price charge can be met by its holder.
5. Every give-up slot gets a distinct entity from its `from` set. Slots are the cost's, then each modifier's, in M order. The entity being paid for is never eligible.

### Reachable vectors

Start from the cost's `counters`, or the `replace` cost's. Subtract each `reduce.counters` entry and each `discount.counters` entry, with a floor of 0. Let A be the sum of `reduce.any` across M plus `discount.any`. Let S be the sum of `substitute.count` across M.

A vector is reachable if it comes from removing up to A units in total, then swapping up to S of the remaining units, each for one unit of another counter in that substitute's `group`. Only minimal vectors are offered: a vector is dropped when another reachable vector is less than or equal to it in every counter.

### Planning

Three stages. Each pick is one action, and a forced pick is taken automatically.

| Stage | `Pc` | Options | Key |
| --- | --- | --- | --- |
| Modifiers | 0 | Each available modifier not yet in M whose addition still leaves a feasible plan; `done` when M is feasible as it stands | `<abilityId>@<entityId>`, `done` |
| Counters | 1 | The minimal reachable vectors the payer can afford | `berry=1,twig=2`, or `free` for the empty vector |
| Give-ups | 2 | For each slot in order, the eligible entities that leave the remaining slots fillable | the entity id |

While planning, nothing in state changes, free actions are not offered, and no trigger can run. Picks are stored in `frame.Picks` with a stage prefix: `m:`, `v:` and `g:`.

### Commit

Applied in this order, with events in the same order:

1. Each modifier's price charges, in M order.
2. Every give-up: a `move` to its `to` zone, or an `attach` when `under` is set.
3. The payer's vector v.
4. Each modifier's `onUse` effect, run as a child frame, in M order (`Pc` 3 and up).

### Solver

```text
Available(ctx)            -> modifiers in consideration order that pass appliesTo, require and price
Feasible(ctx, M)          -> rules 1 and 2 hold
                             and ReachableVectors(ctx, M) has a member the payer can afford (rule 3)
                             and rule 4 holds
                             and AssignGiveUps(ctx, M, slotIndex: 0, taken: {}) succeeds
ReachableVectors(ctx, M)  -> base = (replace in M ? replace.with.counters : cost.counters)
                             apply fixed reductions with floor 0
                             enumerate every way to remove up to A units
                             for each, enumerate every way to swap up to S units inside the group
                             keep the minimal ones
AssignGiveUps(ctx, M, i, taken)
                          -> if i is past the last slot: true
                             for each entity e in slot[i].from, not in taken, not the paid-for entity:
                                 if AssignGiveUps(ctx, M, i + 1, taken + e): true
                             false
CanPay(ctx)               -> any subset M of Available(ctx), built one modifier at a time, is Feasible
```

The sets are small: a handful of modifiers, a cost of a few units, a hand of cards. Brute force is the specified algorithm. A per-call memo keyed by cost shape is an allowed optimization.
