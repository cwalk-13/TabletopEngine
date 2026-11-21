# 02 · Playing a game

What this doc is: the **runtime-interaction manual** — the complete loop a client follows to drive a
game through the engine, move by move, from `NewGame` to a scored `Result`. Who it is for: anyone
building the play UI or an MCP "agent-as-player" on top of the engine. It is written in client-usage
terms: a client calls `GameEngine` and reads records; it never sees the interpreter (the `Machine`,
the compiled nodes, the stack internals), so this doc does not describe them except where their
shadow — the paused `Decision` — reaches the client.

**Prerequisites:** [00-overview.md](00-overview.md) for the properties, the glossary and the surface
map. Exact field-by-field type shapes are in [01-api.md](01-api.md); authoring the game being
played is [03-authoring.md](03-authoring.md); fuzzing and balancing it is
[04-testing.md](04-testing.md). This doc assumes you already have a loaded `GameEngine` (how you get
one is [03-authoring.md](03-authoring.md)).

## Contents

- [1. The play loop](#1-the-play-loop) — the one canonical loop, plus a real Nim transcript
- [2. Starting a game](#2-starting-a-game) — `GameSetup`, `NewGame`, determinism, faults
- [3. Decisions: Turn and Choice](#3-decisions-turn-and-choice) — the two kinds, whose turn it is
- [4. Actions: the `GameAction` shape](#4-actions-the-gameaction-shape) — turn actions and `choose`
- [5. The one-pick model](#5-the-one-pick-model--a-turn-is-a-conversation) — a turn is several `Apply` calls
- [6. Choices in detail](#6-choices-in-detail) — multi-pick, forced picks, `may`/`skip`, free-action interrupts
- [7. Views: what a seat may see](#7-views-what-a-seat-may-see) — `View`, `ViewEvents`, the MCP rule
- [8. Inspect and Describe](#8-inspect-and-describe) — designer/debug, not for agents
- [9. Replay and save](#9-replay-and-save) — `GameRecord`, `Replay`, persisting a game
- [10. Events](#10-events) — the two tiers, `ApplyResult.Events`, per-seat redaction
- [Known gaps / caveats](#known-gaps--caveats)
- [Source files](#source-files)

---

## 1. The play loop

Driving a game is **one loop**. Every stable state is either final (it carries a `Result` and no
`Decision`) or it names exactly one pending `Decision`. A client reads that decision, lists the legal
actions, chooses one, applies it, and repeats until the state is final.

Only five calls appear in the loop, all on `GameEngine`:

| Call | Returns | Role in the loop |
| --- | --- | --- |
| `NewGame(GameSetup)` | `GameState` | Start a game; the returned state already carries the first `Decision`. |
| `View(GameState, PlayerId)` | `PlayerView` | What the deciding seat may see. Hand **this**, never the raw state, to an agent (§7). |
| `LegalActions(GameState)` | `ImmutableArray<GameAction>` | Every legal move right now. Never empty for a non-final state (§3). |
| `Apply(GameState, GameAction)` | `ApplyResult` | Run one action. `ApplyResult.State` is the next state. |
| *(loop ends)* `GameState.Result` | `GameResult?` | Non-null exactly when the game is over. |

### The canonical loop (pseudocode)

```csharp
// engine : GameEngine        (already loaded)
// agents : one decision-maker per seat — e.g. IAgent.Choose(PlayerView, ImmutableArray<GameAction>)

GameState state = engine.NewGame(setup);                 // Seq 0, first Decision set, empty Log
while (state.Result is null)                             // equivalently: while state.Decision is not null
{
    PlayerId decider = state.Decision!.Player;           // whose decision — NOT necessarily Flow.Active (§3)
    PlayerView view   = engine.View(state, decider);     // serve the view, not the GameState (§7)
    ImmutableArray<GameAction> legal = engine.LegalActions(state);   // always ≥ 1 here

    GameAction action = agents[decider].Choose(view, legal);        // your decision maker picks one

    ApplyResult result = engine.Apply(state, action);
    switch (result.Status)
    {
        case ApplyStatus.Applied:  state = result.State; break;     // advanced to the next decision
        case ApplyStatus.Rejected: /* illegal: result.State == old state, result.Rejection says why */ break;
        case ApplyStatus.Faulted:  /* definition bug: result.State == old state, result.Fault says why */ break;
    }
    // orchestrator may also fan out result.Events to each seat via ViewEvents (§10)
}

GameResult outcome = state.Result;                       // Winners + per-seat Scores
```

A few contracts make this loop safe to write exactly as above:

- **If you only ever apply an action that came out of `LegalActions`**, `Apply` returns `Applied`.
  `Rejected` and `Faulted` are there for a client that constructs its own actions or loads a stale
  one; a loop that chooses from `legal` never hits them.
- **`Apply` is total.** It never throws on game grounds. `Rejected` (illegal action) and `Faulted`
  (a misbehaving definition blew a fault limit) both hand back the **input state unchanged, by
  reference**, with an empty event list — so `state = result.State` on a non-`Applied` result is a
  no-op, and you can retry with a different action. Exceptions are reserved for caller bugs.
- **The decider can change between iterations.** Most turns the decider is the active seat, but a
  mid-action choice can ask a different seat (§3). Always re-read `state.Decision.Player`; never
  assume it is the seat whose turn it is.

> The loop reads `state.Decision.Player` and `engine.LegalActions(state)` straight off the full
> `GameState` — that is correct for the **orchestrator**, which is omniscient. What you must not do is
> hand that full `GameState`, or another seat's legal list, to an **agent**. See §7 for the exact rule.

### A full game, move by move

One legal line of play through [`games/nim`](../../games/nim/) — the simplest fixture. Nim: a shared
`pile` counter starts at 15, two seats `a`/`b`; the only action, `take`, chooses a number `n` of
1..min(3, pile), subtracts it, and the seat that empties the pile scores a `win`. Each row is a
`{ state.Decision → chosen action }` step; `Seq` advances by one per `Apply`.

```text
NewGame(seed 7)             state.Decision = Turn / a       (pile 15)        ← Seq 0
  a: take                → state.Decision = Choice / a       options 1,2,3    ← Seq 1  (take paused at chooseNumber)
  a: choose pick=3       → state.Decision = Turn / b        (pile 12)        ← Seq 2  (a's take resolved; turn passed)
  b: take                → state.Decision = Choice / b       options 1,2,3    ← Seq 3
  b: choose pick=2       → state.Decision = Turn / a        (pile 10)        ← Seq 4
      … several turns later, the pile is down to 1 on b's turn …
  b: take                → (chooseNumber is forced to 1 — one option, auto-taken, no separate action; §6)
                           pile 0  →  b gains its win  →  game ends
                         → state.Result = { Winners: [b], Scores: { a: 0, b: 1 } }
```

Two things a client must internalise, both visible here:

1. **One `take` is two `Apply` calls** (`take`, then `choose pick=…`) — because choosing `n` is a
   pending decision inside the action. This is the one-pick model (§5).
2. **The final `take` is a *single* `Apply`.** At pile 1, `chooseNumber`'s only option is `1`; the
   engine auto-takes it *inside the same `Apply`*, so no `choose` action is logged and `Seq` ticks
   once. The client never sees a `Choice` decision for it (§6, "Forced picks").

`games/pig` shows the contrast between a *decision* and *engine randomness*: a Pig turn is
`take` → `Choice` (how many dice, 1–6) → `choose pick=3`, and then **three dice are rolled inside the
engine** (`roll` reads the state RNG) with no decision — the client is asked which *number* of rolls
to commit to, never the dice results. Randomness is not a decision; only `choose*` ops are.

## 2. Starting a game

```csharp
public sealed record GameSetup(ulong Seed, ImmutableSortedDictionary<string, string> Options);

GameState NewGame(GameSetup setup);                       // on GameEngine
```

`NewGame` builds the opening position and runs it forward to the **first decision**:

- It seeds the state RNG from `setup.Seed`, initialises counters to their `start`, creates the setup
  components (the deck, the tiles, the workers) into their zones, then runs `gameStarted`, the
  `setup.steps`, and the first phase's `onEnter` — stopping the instant something must be decided.
- The returned `GameState` has **`Seq` 0, an empty `Log`, and `Decision` already set** (or, for a
  game that ends during setup — unusual — `Result` set and `Decision` null). You do not call anything
  to "begin the first turn"; it is begun.
- `setup.Options` is a free-form string→string map the definition may read (variant toggles, player
  count knobs). Like every value a client passes, the entries are strings.

**Setup is deterministic from the seed.** Same definition + same `Seed` + same `Options` ⇒ the
**byte-identical** opening `GameState` (canonical bytes; see §9). All randomness flows through the one
PCG-32 RNG held in `GameState.Rng`, seeded here — nothing reads an ambient clock or global RNG. This
is what makes a whole game reproducible from its record.

**`NewGame` throws where `Apply` would fault.** Running setup can in principle blow a fault limit (a
runaway trigger loop in a bad definition). Setup has no caller to hand a `Fault` back to, so
`NewGame` throws **`EngineFaultException`** (which carries the `Fault`). This is the one place the
runtime throws on game grounds. Contrast `Apply`, which *returns* `ApplyStatus.Faulted` with the
input state intact — a fault mid-game never crashes the loop, but a fault during `NewGame` does, by
design, because there is no valid state to continue from. (Load-time problems — a malformed
definition — are caught earlier still, by `Validate`/`Load`; see [03-authoring.md](03-authoring.md).)

## 3. Decisions: Turn and Choice

```csharp
public enum DecisionKind { Turn, Choice }
public sealed record Decision(PlayerId Player, DecisionKind Kind, int? Node, string? Prompt);
```

Every non-final state carries exactly one `Decision`. There are two kinds:

| Kind | Who is asked | What is being asked | `Node` / `Prompt` |
| --- | --- | --- | --- |
| **`Turn`** | the active seat | pick a top-level action (a main action, or a free action) | `Node` null, `Prompt` null |
| **`Choice`** | the seat the paused effect names | answer a mid-action choice — a pick / number / branch, or `yes`/`no`/`skip`/`done` | `Node` = the choice op's compiled node id; `Prompt` = the op's author text, if any |

- **`Decision.Player` is who must act now.** Serve *that* seat's view and ask *that* seat. At a
  `Turn` it is the active seat; at a `Choice` it is whoever the asking op named.
- **`Decision.Player` and `Flow.Active` can differ.** `Flow.Active` is the seat whose *turn* it is;
  `Decision.Player` is who the *current decision* belongs to. They coincide for a turn action and for
  a choice the active player answers, but an effect may ask the opponent (e.g. "your rival discards a
  card") — then `Flow.Active` is still you while `Decision.Player` is them. **Drive off
  `Decision.Player`,** never off `Flow.Active`.
- **`Decision.Prompt`** is an optional human-readable string the author attached to the choice op
  (e.g. Crazy Eights' suit choice prompts `"Name a suit: 1=clubs 2=diamonds 3=hearts 4=spades"`).
  Show it in a UI; it is advisory, not an option list.

### The never-empty-unless-over guarantee

> **While `state.Result is null`, `state.Decision` is non-null and `LegalActions(state)` returns at
> least one action.** When `state.Result` is non-null, `state.Decision` is null and `LegalActions`
> returns an empty array.

This is guaranteed by construction (and asserted by the fuzz suite): the engine stops on a `Turn`
decision only after confirming a legal main action exists, and a choice op pauses only when it has at
least two answers to offer — if it has exactly one, it auto-resolves (§6). So a client's loop never
has to handle "a live state with nothing to do". If you ever see an empty legal list, the state is
final; check `Result`.

## 4. Actions: the `GameAction` shape

```csharp
public sealed record GameAction(
    PlayerId Actor,
    string Type,
    ImmutableSortedDictionary<string, string> Args);     // every value is a string
```

An action is `{ actor, type, args }`. There are exactly two kinds, matching the two decision kinds:

**A turn action** answers a `Turn` decision. `Type` is an action id — a definition action (`"take"`,
`"playCard"`, `"placeWorker"`) or an id an entity in play grants — and `Args` binds its `params`, one
entity per param:

```json
{ "actor": "tortoise", "type": "playCard",    "args": { "card": "e94" } }
{ "actor": "hare",     "type": "placeWorker",  "args": { "space": "e11" } }
{ "actor": "a",        "type": "take",         "args": {} }
```

**A choice answer** answers a `Choice` decision. `Type` is the literal string `"choose"` and `Args`
is exactly one entry, `pick`:

```json
{ "actor": "a",        "type": "choose", "args": { "pick": "3" } }
{ "actor": "tortoise", "type": "choose", "args": { "pick": "g:e82" } }
```

### Two rules that make the arg model uniform

**Args are always strings.** `Args` is a `string → string` map. An entity is referenced by its id
string `"eN"` (entities are numbered `e1..eN` in setup order — `"e94"` is entity 94). A number is the
number written as a string (`"3"`). There are no typed arg values to marshal; a client builds and
reads plain strings.

**Never hand-craft a `pick` key — echo back the one from `LegalActions`.** The `pick` value is one of
a small set of key kinds, and some are opaque. You do not need to know which kind applies; you choose
a `GameAction` from the legal list and apply it verbatim. For reference, the kinds are:

| `pick` key | Comes from | Example |
| --- | --- | --- |
| an entity id `"eN"` | `chooseEntity`, a chooser-order `forEach` element | `"e2"` |
| a number as a string | `chooseNumber` | `"3"` |
| a counter id | `chooseCounter` (a bag; a counter may repeat) | `"red"` |
| a branch id | `chooseBranch` | `"small"`, `"one"` |
| `"done"` | stop a multi-pick, or finish a planning stage | `"done"` |
| `"skip"` | decline a folded `may` / an optional step | `"skip"` |
| `"yes"` / `"no"` | a non-folding `may`, a `repeat`-with-`max` iteration | `"yes"` |
| a prefixed payment key | a `pay` planning stage — modifier `m:…`, vector `v:…`, give-up `g:…` | `"g:e82"` |

The payment keys (`m:`/`v:`/`g:`) are the clearest reason not to synthesise picks: they are produced
by the cost solver and mean nothing a client should reconstruct. The `"g:e82"` in the Everdell
example above is "pay by giving up entity 82", offered by the `pay` op — the client just applies the
legal action carrying it.

### How `LegalActions` presents each kind

- **At a `Turn`:** one `GameAction` per legal *(action, binding)*. An action with parameters is
  offered once per legal binding of its params, so two targets are two actions differing only in
  `Args`. Crazy Eights' `play` has `params: { card: myPlayable }`, so if two cards in hand are
  playable you get two `play` actions — `{card:"e17"}` and `{card:"e23"}` — and picking one *is* the
  "which card" decision, in a single `Apply`.
- **At a `Choice`:** one `{ type:"choose", args:{ pick:k } }` per option key `k`, plus — when a free
  action may interrupt (§6) — the legal free actions as well. So at a choice the legal list can mix
  `choose` actions and turn-shaped free actions; a client filters by `action.Type == "choose"` when
  it only wants the answers.

## 5. The one-pick model — a turn is a conversation

**One logical turn is several `Apply` calls, each a pick from a short list.** This is the single most
important thing to get right when building a UI or an MCP server: do not model a turn as "send one
action and the engine runs the whole thing". Model it as a loop. After every `Applied` result,
re-read `state.Decision` and `state.Result` and go again.

The engine decomposes a turn this way on purpose — it keeps every legal-action list short and every
step individually logged and legal-checkable. A turn is a conversation of small picks:

- **`games/collect`** — `take` is: choose 1–2 gems from the pool (which holds eight, `e1`–`e8`),
  move them, then *maybe* take a points bonus by a branch. Played out:

  ```text
  Turn / a        a: take                 → Choice / a   (chooseEntity 1–2 of the pool: e1 … e8)
  Choice / a      a: choose pick=e5       → Choice / a   (one picked; "done" now offered: the rest, + done)
  Choice / a      a: choose pick=done     → Choice / a   (the trailing `may` folds into its chooseBranch: one, two, skip)
  Choice / a      a: choose pick=two      → Turn / b     (took the "two" bonus; pick=skip would decline the may)
  ```

  Four `Apply` calls for one turn, each answering exactly one pending `Decision`. The `may` here
  wraps a `chooseBranch`, so it **folds** into that branch choice and offers `skip` rather than a
  separate `yes`/`no` step (§6) — the client just reads the offered keys and picks.

- **`games/everdell-duo`** — the real acceptance game. `playCard` is "play this card *and pay for
  it*": `{ type:"playCard", args:{ card:"e94" } }` pauses in the card's cost, and the next decision
  is the payment — `{ type:"choose", args:{ pick:"g:e82" } }` ("give up card 82"). In the committed
  golden game, **of ~170 logged actions, 95 are `choose` picks** — more than half of every turn is
  follow-up answers to mid-action choices. A client that assumed one action per turn would be wrong
  about the majority of the game.

Some of a turn's branching lives in the **legal list** (parameter bindings — "which card", "which
space") and some lives in **follow-up choices** (`chooseNumber`, `chooseBranch`, `pay`, a `may`). A
client does not need to tell the two apart: it uniformly reads `Decision`, lists `LegalActions`,
picks one, applies, repeats.

## 6. Choices in detail

A `Choice` decision is answered with `{ type:"choose", args:{ pick:k } }`. This section covers the
shapes a choice can take and — critically — the cases where the client is *not* asked at all.

### Multi-pick and `done`

A `chooseEntity` or `chooseCounter` with `max > 1` collects several picks across several `Apply`
calls. After the running count reaches the op's `min`, the key `"done"` appears in the options; the
client keeps picking or applies `"done"` to stop:

```text
a: take (pickUpToTwo)     → Choice: options e1, e2, e3          (min 1, max 2)
a: choose pick=e1         → Choice: options e2, e3, done        (min reached → "done" offered)
a: choose pick=done       → … move on
```

`chooseEntity` offers each entity **at most once** (a picked entity leaves the option list).
`chooseCounter` builds a *bag* and a counter id **may repeat**, bounded by how many are held (picking
`red` twice gains two red). The options are **recomputed from the live state on every step**, so a
pick that a prior pick invalidated simply will not be offered next time.

### Forced picks — you will not always be asked

**When a choice op has exactly one legal answer and neither `done` nor `skip` applies, the engine
takes that answer itself, inside the same `Apply`, and does not pause.** It emits a `choiceForced`
event (§10) and continues. The consequence for a client is concrete:

> A client does **not** get a `Decision` for every choice op in the definition. It must drive off
> `state.Decision`, never off the game's structure. "This action contains three `chooseNumber`s" does
> **not** mean three decisions will arrive — any of them may be forced away.

Nim's endgame is the canonical case: the final `take` reaches `chooseNumber` with one option (`1`),
auto-resolves, and the whole move is a single `Apply` with no `choose` logged (§1). In `games/collect`
the `forcedPick` action behaves the same — `Apply` returns straight to a `Turn` decision, carrying a
`choiceForced` event, having never asked. Forced picks are a pure function of state, so replay
reproduces them and the save format never records them (§9).

### `may`: yes/no versus folded `skip`

A `may` wraps an optional effect. The client sees one `Choice` decision either way, but its shape
depends on whether the effect *starts with its own choice*:

- **A `may` that does not fold** (its effect has no immediate choice) asks a plain **`yes` / `no`**.
  `yes` runs the effect; `no` skips it.

  ```text
  a: mayGain               → Choice: yes, no
  a: choose pick=yes       → gold +3        (pick=no → nothing happens)
  ```

- **A `may` that folds** (its effect's first op is itself a choice, or a `pay`) merges into that
  choice, which then offers an extra **`skip`**. Picking a real option commits to the whole `may`;
  picking `skip` declines it entirely (nothing happens).

  ```text
  a: mayPick               → Choice: e1, skip       (the inner chooseEntity, plus skip)
  a: choose pick=skip      → nothing happens        (pick=e1 → the gem is taken)
  ```

A `repeat` with a `max` is "each iteration is optional, as if wrapped in `may`": a non-folding body
asks `yes`/`no` per iteration (`repeatUp`: `yes`, `yes`, `no` runs it twice), a folding body offers
`skip` on the iteration's own choice. Again, the client just reads the offered keys and picks.

### Free-action interrupts

A `free`-slot action can be injected *while a `Choice` is pending* — this is how "you may play an
instant before answering" works. It is allowed only when all of:

- `Decision.Kind == Choice`, and
- the flow is in its `Turns` stage, and
- `Decision.Player` is the active seat (`Flow.Active`), and
- no payment is mid-plan (no `pay` frame before its commit stage).

When allowed, `LegalActions` at the choice includes the legal free actions **alongside** the `choose`
options. Applying a free action runs it, then the engine **asks the original choice again with fresh
options** (recomputed against the now-changed state):

```text
a: pickOne               → Choice: e1, e2, e3   +  free action "freebie" also legal here
a: freebie               → gold +1, and → Choice: e1, e2, e3   (the same choice, re-asked)
a: choose pick=e1        → … the interrupted choice resolves normally
```

So from the client's side: at a choice, the legal list may contain both `choose` actions and
free-slot turn actions; after applying a free action, the next state is **another `Choice`** (the
same one), not a resolution. Keep looping.

## 7. Views: what a seat may see

```csharp
PlayerView View(GameState state, PlayerId viewer);       // on GameEngine
```

`View` projects the full `GameState` down to what one seat is allowed to know. It is a pure function
of the state (it changes nothing) and is driven entirely by zone/counter **visibility** declared in
the game (`public` / `owner` / `hidden`).

| In the `PlayerView` | What the viewer gets |
| --- | --- |
| **Zones** (`ZoneView { Count, Items? }`) | `Items` is the real entity list only when the viewer may see the zone (public, or owner and the viewer owns it); otherwise `Items` is **null** and only `Count` is given. |
| **Entities** | Only entities in zones the viewer may see. A hidden entity is **absent entirely — it carries no id** in the view, so an agent cannot even name it. |
| **Counters** | A player counter shows when it is `public`, or `owner` and the viewer owns it; a game (global) counter shows only when `public`. |
| **Log** | Each logged action, but an action by *another* seat has any arg that named a then-non-public entity masked to the literal `"hidden"`. |
| **Flow, Decision, Result** | Copied as-is. |
| **Stack, Triggers, Rng** | **Structurally absent.** A `PlayerView` has no field for them — an agent never sees the paused interpreter or the RNG. |

### The hard rule for an MCP server

> **Serve an agent its `PlayerView`, never a `GameState`. Call `LegalActions` only for
> `Decision.Player`, and give that seat only its own view and its own legal list.**

`GameState` is omniscient — it holds every hand, the deck order, the RNG and the stack. An agent that
receives it can read hidden information whether or not it is "supposed" to. The engine makes the safe
path a pure projection: `View(state, seat)` is the agent's entire window on the game, and a hidden
entity has no id in it to leak. The fuzz suite proves this end to end (500 random High Card games,
asserting no seat's view or redacted event stream ever contains an entity it cannot see).

### An opening `PlayerView`

Seat `a`'s view of the opening position in [`games/high-card`](../../games/high-card/) — a hidden
`deck`, `owner`-visibility `hand`s, public `played` piles. After setup deals 6 cards to each hand:

```text
View(state, "a"):
  Zones:
    deck      → { Count 0, Items null }                 // hidden from everyone
    hand:a    → { Count 6, Items [e3,e7,e9,e10,e2,e12] }// owner == a: visible, with ids
    hand:b    → { Count 6, Items null }                 // owner == b: a sees only "six cards"
    played:a  → { Count 0, Items [] }                   // public (empty)
    played:b  → { Count 0, Items [] }                   // public (empty)
  Entities: the 6 cards in hand:a, each with its `rank` prop
            // b's six cards are absent — no ids for a to reference at all
  Decision: Turn / a      Stack/Triggers/Rng: not present
```

`a` sees its own hand with full ids and ranks, and its opponent's hand only as a count — exactly the
information a player at the table has. (The `deck` is both hidden *and* empty here, since High Card
deals all twelve cards; the live hidden information is `hand:b`.)

## 8. Inspect and Describe

Two helpers that are **not** part of the play loop and, in `Inspect`'s case, must never be shown to an
agent.

```csharp
StateInspection Inspect(GameState state);                // omniscient — designers / debug / CLI only
string          Describe(GameState state, GameAction action);   // a short human label
```

**`Inspect`** returns the omniscient debug picture: the whole `GameState`, plus the facts the state
does not store directly — the **live triggers** and **live cost modifiers** right now (the rules, and
the trigger/modifier abilities on entities currently in active zones, each with its `On`/`Id` and a
readable definition path), and the **stack as readable frames** (`FrameInfo { Node, Path, Op, Pc }`).
It is for a designer inspecting a position, a debugger, or the CLI — it exposes the entire state and
the interpreter stack, so it is **explicitly not for agents**. Use `View` for anything an agent or a
per-seat UI touches.

**`Describe`** returns a short, human-readable label for an action, for logs and UIs — `"a: take"`,
`"a chooses 3"`, `"tortoise: playCard(card=e94)"`. It is readable and deterministic but its exact
format is **not a pinned contract** (it may change); parse actions from the `GameAction` record, not
from a `Describe` string.

## 9. Replay and save

Two representations let a client persist and reproduce a game. They are the same facts at different
grains, and both are first-class.

### The full state — resume exactly where you are

```csharp
string    WriteState(GameState state);     // on GameJson (Core) — pretty JSON
GameState ReadState(string json);
```

`GameState` serialises completely, **including mid-choice**. The paused interpreter (`Stack`, each
`Frame`'s `Pc` and `Picks`, the trigger queue) is part of the state, so a game paused at any
`Decision` — even deep inside a payment or a multi-pick — writes to JSON, reads back, and resumes
identically. Round-tripping the state between two `Apply` calls changes nothing; the save-at-every-
decision fuzz and the paused-reload scenario tests prove a paused stack reloads byte-for-byte. To
suspend and resume a live game, persist `WriteState(state)` and continue the loop from
`ReadState(json)`.

### The record — the save, bug-report and replay format, in one

```csharp
public sealed record GameRecord(
    string DefinitionHash,
    GameSetup Setup,
    ImmutableArray<GameAction> Actions,
    ImmutableSortedDictionary<int, string> Checkpoints);  // Seq → state hash; may be empty

ReplayResult Replay(GameRecord record);                   // on GameEngine
public sealed record ReplayResult(GameState State, ImmutableArray<string> Hashes, int? DivergedAt);
```

A `GameRecord` is `(definitionHash, setup, the action list)` — everything needed to reconstruct the
game from nothing. `Replay` starts a fresh `NewGame(record.Setup)`, applies each action in order,
hashes the state after each, and checks any `Checkpoints`:

- Because setup is deterministic from the seed and all randomness is in-state, replaying the same
  record yields **byte-identical** states — a bug reproduces exactly from its record.
- **`DivergedAt`** is the index of the first action that failed to apply or whose checkpoint hash
  mismatched, else `null`. A clean replay is `DivergedAt == null`; a divergence is localised to one
  action.
- `Checkpoints` maps a `Seq` to the expected state hash and may be empty. The record is also the
  format the fuzzer retains for a failing game and the CLI writes with `play --out`.

**What a client persists to resume a game**, by need:

| You want to… | Persist | Resume with |
| --- | --- | --- |
| suspend and continue this exact position | `GameJson.WriteState(state)` (carries the paused stack) | `GameJson.ReadState(json)`, keep calling `Apply` |
| save compactly / file a bug / reproduce a game | the `GameRecord` (`GameJson.WriteRecord`) | `engine.Replay(record)` → the rebuilt state |

`DefinitionHash` on both guards against a changed definition — a replay against a different build is
caught, not silently wrong. "Byte-identical" always means the canonical bytes
(`GameJson.CanonicalBytes` / `GameJson.Hash`), **never** record `==`.

## 10. Events

Each `Apply` returns the events it produced, for an orchestrator to log and fan out. Events are **not
part of `GameState`** — they are not stored and do not affect replay bytes; they are a side channel
describing what just happened.

```csharp
public sealed record ApplyResult(
    ApplyStatus Status, GameState State,
    ImmutableArray<GameEvent> Events,                     // the full, unredacted stream from this Apply
    Rejection? Rejection, Fault? Fault);

public sealed record GameEvent(string Name, ImmutableSortedDictionary<string, Value> Fields, ImmutableArray<PlayerId> SeenBy);

ImmutableArray<GameEvent> ViewEvents(ImmutableArray<GameEvent> events, PlayerId viewer);   // on GameEngine
```

### The two tiers, at a glance

- **Engine events** — a fixed set the primitive ops and the loop emit. As built, the seventeen are:
  `actionTaken`, `counterChanged`, `entityMoved`, `entityAttached`, `revealed`, `rolled`,
  `zoneShuffled`, `fizzled`, `choiceForced`, `abilityInvoked`, `turnBegan`, `turnEnded`,
  `turnSkipped`, `phaseBegan`, `phaseEnded`, `gameStarted`, `gameEnded`.
- **Game events** — declared by the definition (`EventDef`) and raised with the `emit` op (e.g.
  Everdell's `cardPlayed`). The set is per-game.

The full catalogue — each engine event's payload fields, and how a game declares and emits its own —
belongs to [03-authoring.md](03-authoring.md). For the play loop you need only two facts: the
orchestrator gets the whole stream back, and each seat gets a redacted copy.

### What a client gets, and how it is redacted per seat

`ApplyResult.Events` is the **complete, unredacted** list of events that one `Apply` produced, in
emission order. Hand it to the **orchestrator** (for logging, animation, derived UI). To show events
to a **seat**, redact first:

```csharp
foreach (var seat in seats)
    send(seat, engine.ViewEvents(result.Events, seat));
```

`ViewEvents(events, viewer)` keeps an event **verbatim** when the viewer is in its audience
(`SeenBy`); otherwise it keeps the event's name and shape but **blanks every entity field to an empty
list**, so a seat learns *that* something moved without learning *which* hidden card. The audience is
computed by the engine at emission time and stored on the event: a move/attach is seen by anyone who
sees either end; a `revealed` by its target seat (or everyone if it names none); any other event by
the seats that see every entity it names; an event naming no entity by everyone. A client does not
compute `SeenBy` — it reads it, via `ViewEvents`.

## Known gaps / caveats

- **This doc is the runtime contract only.** It does not define the field-level shape of each type
  (that is [01-api.md](01-api.md)), how to author the game being played
  ([03-authoring.md](03-authoring.md)), or how to fuzz/balance it
  ([04-testing.md](04-testing.md)). The per-engine-event payload fields and the game-event
  declaration mechanism are deferred to [03-authoring.md](03-authoring.md).
- **`IAgent` is a `TabletopEngine.Testing` type, not Core.** The loop in §1 is shown in terms of its
  shape (`Choose(PlayerView, ImmutableArray<GameAction>) → GameAction`) because it is the natural
  decision-maker interface, but a client is free to drive `GameEngine` directly without it. Its home
  and the bundled `RandomAgent` are covered in [04-testing.md](04-testing.md).
- **`Describe`'s output format is not a pinned contract** (noted in the build log). Treat its strings
  as display-only; never parse them.
- **Everdell action/`Seq` counts are illustrative,** read from the committed golden record
  (`tests/EverdellDuo.Tests/golden.record.json`, seed 20261118); a different seed or line of play
  gives different totals. The *shape* (over half of a real game is `choose` picks) is the durable
  point.
- **Transcripts are hand-authored legal lines of play,** chosen for clarity; the engine permits any
  legal action at each step, and the specific picks shown are not the only legal ones.

## Source files

Verified against (branch `docs/engine-reference`):

- `src/TabletopEngine.Core/Engine/GameEngine.cs` — the public play surface (`NewGame`, `LegalActions`,
  `CheckLegal`, `Apply`, `View`, `ViewEvents`, `Inspect`, `Describe`, `Replay`)
- `src/TabletopEngine.Core/Engine/Machine.cs` — `Apply` / `Run` / `NewGame`, the pick delivery,
  `Emit` / `SeenBy`, the engine-event names
- `src/TabletopEngine.Core/Engine/Legal.cs` — `Actions` / `Check` / `Options` / `InterruptAllowed`,
  per-param binding, the reserved-key handling
- `src/TabletopEngine.Core/Engine/Choices.cs` — the pick loop, `done` / `skip` / `yes` / `no`
- `src/TabletopEngine.Core/Engine/ViewBuilder.cs` — `Project` (`View`), `Redact` (`ViewEvents`),
  `SeenBy`, `Inspect`, `Describe`
- `src/TabletopEngine.Core/{Actions,GameState,Frame,GameResult,GameRecord,Views,Value,Ids}.cs` — the
  runtime records (`GameAction`, `ApplyResult`, `Decision`, `GameSetup`, `GameState`, `GameRecord`,
  `PlayerView`, `ZoneView`, `StateInspection`, `GameEvent`, `Value`, the id structs)
- `src/TabletopEngine.Core/GameJson.cs` — state + record JSON (`WriteState`/`ReadState`/
  `CanonicalBytes`/`Hash`/`WriteRecord`/`ReadRecord`)
- `src/TabletopEngine.Testing/Agents.cs` — `IAgent` / `RandomAgent` (the loop's decision-maker shape)
- `games/{nim,pig,high-card,collect,crazy-eights}/` — the fixtures the examples are drawn from
- `tests/TabletopEngine.Core.Tests/{NimEngineTests,ChoiceScenarioTests}.cs` — the real action
  sequences in §1 and §6
- `tests/EverdellDuo.Tests/golden.record.json` — the real Everdell action shapes and counts in §5
- `docs/engine-design/06-core-loop.md` — the design archive for the loop (superseded here where it
  differs; verified against the source above)
