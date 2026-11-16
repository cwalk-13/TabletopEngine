# Game Engine Domain Model

Nov 15, 2026 · Cha · Live doc: https://claude.ai/artifact/M81YLM6jLXP476efdbTp8D

This is the reference model for the engine: the vocabulary of things the engine knows about, and how they fit together. It sits deliberately upstream of any code or file format — it should hold true whether a card ends up being a row of JSON or a little script.

The one idea everything hangs off: **a game is a state machine.** There is *state* (everything true about the game right now) and a *transition function* (given the current state, what may happen next, and what the state becomes afterward). Almost every primitive below is either part of the state or part of the transition. Keep that seam clean and the rest falls out; blur it and the rules engine turns to mush.

## The core reframe: state vs transitions

It's tempting to list everything in a game as sibling nouns — state, players, cards, resources, turns, actions. But those things aren't all the same *kind* of thing. Most are **state**; a few are the **machinery that changes state**. Sorting every concept into one pile or the other is the single most useful move in the whole model, because the two piles have completely different shapes in code.

**State pile — what is true right now:**

- Game state (the whole), Players, Cards / objects, Resources, Zones — plus the bookkeeping pieces: whose priority it is, the RNG seed, the history log, and the visibility of each fact.

**Transition pile — what may happen and what results:**

- Actions (a choice someone makes), Rules (which actions are legal, and what each one does), Events / triggers (things that fire automatically off state changes), Turn structure (whose decision is next), and End conditions (when it stops and who won).

Everything a game *does* is: an agent picks an action → the rules check it's legal → the rules apply its effects, mutating state → those changes fire triggers → end-conditions are checked → the turn structure decides who acts next. That loop is written out in full below. The primitives are just the pieces that loop touches.

## Primitives

Each primitive below is defined by *what it is*, its *key fields*, and the *one trait that distinguishes it* from its neighbours. The starred ones (★) weren't in the original brainstorm and are the gaps worth closing.

### Game state

The total state: everything needed to resume the game from scratch. The test for whether something belongs here: *if I serialized it to JSON and reloaded, could play continue identically?* If yes, it's state. This includes the obvious (whose turn, each player's hand and score) and the easily-forgotten (the RNG seed, the deck order, whose priority it is). A decision to make early: is state **immutable** (each action yields a *new* state — gives you undo, replay, and AI move-search almost for free) or **mutated in place** (simpler and faster, but undo/replay is painful)? For a simulation engine that wants agents exploring move trees, an immutable-ish "apply action → new state" function is worth a great deal. *(Resolved under Decisions made: immutable.)*

### Players

A **locus of decisions and private state** — nothing about "opposition" baked in (co-op and solo-vs-system games exist). A player owns private state: hand, score, their resource pool, their tableau. Crucially, separate the *player* (a seat at the table) from the *agent* that controls it (see Agents below). Fields: an id, ownership of zones/resources, and a link to whichever controller is driving it.

### Zones ★

*Where objects live.* Deck, hand, discard, play area, exile, each player's tableau, the board. This is the biggest missing primitive: most card games are mechanically just *moving objects between zones*. "Draw" = move top object from deck-zone to hand-zone; "discard" = hand-zone to discard-zone. Zones have properties: ordered vs. unordered, face-up vs. face-down, public vs. private, owned-by-a-player vs. shared. Get zones right and half of all card logic becomes trivial.

### Objects / Cards

The "cards are objects that manipulate state" instinct is the most important realization on the list — push it further. An object has three separable parts: **identity/data** (what's printed on it — static), **location** (which zone it's in — state), and **behavior** (what it does when played or triggered — an effect, i.e. a rule). A physical card, a token, a tile, a board-space ability — all the same underlying shape. So the general primitive is a **GameObject** that can carry effects, and "card" is just a *type* of object. Don't over-generalize on day one, but know that's the direction.

### Resources

A **quantity**, owned by a player or a zone, that is spent, gained, and compared. The defining trait is **fungibility**: 3 gold is 3 gold, one unit interchangeable with another — which is exactly what separates a resource from a card (a specific, individuated object). The "a resource is just information" idea is real but belongs under Visibility, not here; keep resources as countable quantities.

### Actions

The atomic unit of "a thing someone chose to do." Model it as a small serializable object: **who** is acting, **what kind** of action, and **params** (which card, which target, how much) — roughly `{actor, type, params}`. This is the backbone of the agent/MCP goal: "an agent plays the game" becomes "an agent emits action objects," and the engine's job is *validate → apply effects → advance*. Distinguish an **action** (a choice a player makes) from an **effect** (a state change the rules produce) — a card may, as one effect, force another player to take an action, so they nest.

### Rules (legality + effect)

Split "rules" into two kinds that behave completely differently in code:

- **Legality rules** — which actions are *allowed* right now (can't play a card you don't hold; can't move into an occupied square). These are *filters* on the action space; they answer "can I?"
- **Effect rules** — what *happens* to state when an action resolves (this card draws two more; this resource converts to that). These are *transformations*; they answer "what then?"

Lumping the two together is the number one thing that turns a rules engine to mush. Keep them apart.

### Events / Triggers ★

"When X happens, do Y." *When a creature dies, draw a card. At the start of each turn, gain one gold.* A huge fraction of board-game rules are triggered effects, and they are **not** player actions — they fire automatically off state changes. You need an event bus: actions and effects *emit* events, and triggers *listen*. Without this you hard-code special cases forever. *(Resolved under Decisions made: event bus, triggers as data.)*

### Agents / controllers ★

The decision-maker plugged into a player's seat: a human, an AI, or a scripted bot. Keeping this separate from the player object is what makes swapping a human for an agent trivial. Design note that simplifies the whole turn loop: **the "game itself" is just another agent** — the environment / automa — driven by scripted rules rather than a person. Then "the game takes a turn" is "the environment agent emits actions," using the exact same machinery as a player turn, instead of a special code path. (This is the clean home for the original brainstorm's "game's turn" idea.)

### Turn structure

Not one concept but a small hierarchy:

- **Phase** — a named segment within a turn (draw, main, combat, cleanup). Some games have them, some don't.
- **Turn** — one player's "it's my go," usually a sequence of phases.
- **Round** — everyone has had a turn.
- **Priority / active player** — *whose decision is it right now.* Subtle but critical: the active player and the player who currently gets to decide often differ (I attack, you choose how to block). Model priority as explicit state and save yourself endless pain.

### End conditions ★

When does the game stop, and who won? Not always "most points" — could be last-player-standing, first-to-N, a specific board state, or a final scoring phase. Model end-conditions as rules checked against state after each transition. The original list had no concept of the game *ending* at all; it needs one.

### Visibility / hidden information ★

Who can see what. My hand is hidden from you; the deck order is hidden from everyone; the discard is public. For an engine that supports AI agents this is essential — an agent must only "see" what its player legally knows. Give each piece of state a visibility, and give the engine a *"view state from player P's perspective"* function. (This is where the "resource could be information" insight actually lands.)

### Randomness / RNG ★

Dice, shuffles, random draws — all routed through a single **seedable** RNG that lives in state. Don't scatter `random()` calls through the code; thread one seed through, so a simulation is reproducible and a game can be replayed exactly.

### History / log ★

A record of every action taken. If actions are serializable objects, the log is just a list of them — and the entire game state becomes reconstructable by replaying the log from the initial state. That one invariant buys undo, replay, debugging, networking (sync clients by shipping actions), and a trace for agents to learn from.

### Setup / configuration ★

How a *specific* game is defined and initialized: starting deck, starting resources, board layout, player count. This is the boundary between the generic **engine** and an authored **game** on top of it — and keeping that line sharp is the whole point of a "build games with it" tool. (Expanded in the last section.)

## How it all fits: the core loop

Compressed, the whole engine is one loop. State sits at the center; an agent in the active seat drives it forward one action at a time:

1. **The active agent emits an action** — `{actor, type, params}`. The agent only sees state through its player's *visibility* view, so it can't act on hidden information.
2. **Legality rules check the action** against current state. Illegal → rejected, nothing changes, the agent tries again.
3. **Effect rules apply** the action, transforming state — moving objects between zones, adjusting resources, drawing cards.
4. **State changes emit events**, and matching **triggers fire** — which are themselves effects, so they can change state and emit further events. This sub-loop runs until it settles (watch for infinite trigger chains — a resolution order and a guard are worth designing in).
5. **End conditions are checked** against the new state. Met → the game stops and a winner (or draw) is recorded.
6. **Turn structure advances priority** — next phase, next player, or back to the same player — deciding who acts next.
7. **The action is appended to the history log.** Repeat from step 1.

Two things thread through every step: the single **seeded RNG** (any shuffle or die roll in steps 3–4 draws from it) and the **history log** (step 7), which together make the whole run reproducible and replayable. Because the system is just another agent, "the game's turn" is this same loop with the environment agent in the active seat — no separate path.

## Invariants worth designing toward

These are properties to hold as true from day one. They cost discipline early and save enormous pain later — especially for the simulation and agent goals.

- **State is fully serializable.** The complete game can round-trip to JSON and back with play continuing identically. If some fact can't be serialized, it doesn't belong in state. This is what makes saving, networking, and AI search possible at all.
- **The action log reconstructs state.** Initial state + the ordered list of actions = the current state, exactly. Keep this true and undo, replay, debugging, and client sync all come almost for free.
- **All randomness flows through one seeded RNG, stored in state.** No stray `random()` calls. Same seed + same actions = same game, every time.
- **Agents only see their own view.** The engine can project state from any player's perspective, hiding what that player shouldn't know. An agent is handed the view, never the raw state — so hidden information stays hidden by construction, not by politeness.
- **Legality and effects stay separate.** "Can I?" and "what then?" are different functions. Never let an effect quietly decide legality or vice versa.

If these four or five hold, a surprising range of games fits on top of the engine without touching its core.

## Decisions made

The four load-bearing decisions are settled (below). Reversing any of them later is a rewrite, not a tweak — they're locked so the implementation inherits them instead of re-deciding. A few smaller forks remain open at the end.

### 1. Cards are pure JSON data — not code

**Decided: pure data.** A card's behavior is a tree of effect-objects drawn from a fixed vocabulary the engine interprets — `{ "op": "gainResource", "resource": "berry", "amount": 1 }` and the like. No card ever contains code. This is what lets the MCP server and UI author *every* card, lets a game definition be serialized and diffed whole, and keeps loading a game safe (the engine only interprets a known vocabulary). The trade-off that was weighed — pure data vs. a hybrid that allows code escape hatches:

|  | Rules as data | Rules as code |
| --- | --- | --- |
| Flexibility | Limited to effects you pre-build | Essentially unlimited |
| Authoring by UI / agents | Easy — pick from a vocabulary | Hard — means writing code |
| Serialize / save / diff | Trivial | Hard |
| Sandboxing (safe to run) | Safe by construction | Needs a sandbox |
| Expose cleanly over MCP | Natural fit | Awkward |

**On the hybrid escape hatch:** hybrid (a `custom` op naming an engine-code handler for the weird 5% of cards) is the right *eventual* answer but the wrong *starting* one — the moment some cards are code, every benefit above is punctured, and because handlers are easier to write than new op-types, it's a slippery slope toward a half-code card set. So the stance is: **build pure data, leave the escape-hatch-shaped hole framed but unfilled.** Treat every card the vocabulary can't yet express as a signal to *add an op-type*, not a handler. Everdell Duo is the forcing function — rich enough to exercise the vocabulary hard, small enough that we almost certainly get through it in pure data, which proves the vocabulary works. Only add the `custom` op later, if a future game hits something genuinely unexpressible.

### 2. State is immutable (at the contract level)

**Decided: immutable contract.** `ApplyAction(state, action)` returns a *new* state and never edits the one it's given; callers hold both before and after. This is close to a forced move for a simulation engine — it's what makes agent move-search cheap and safe (try an action, look at the result, back up and try another, all without touching the real game), makes undo/redo free (just keep the previous state), and makes aliasing bugs structurally impossible. In C# the *contract* is immutable via `record` types and `with` expressions; immutable *collections* (`System.Collections.Immutable`) carry the same guarantee down to the deck/hands/tableau (see decision 4). Mutable-in-place was rejected: it's simpler to write naively but forces manual deep-copying for every agent exploration anyway — immutability done by hand, error-prone.

### 3. Triggers are data; the engine is an event bus

**Decided: event bus.** Reactive card behavior ("when a Critter is played, gain a berry") is expressed as data — a trigger is an `{ on: event, effect: ... }` pair a card carries, where `effect` is drawn from the same vocabulary a player action uses. This is a structural consequence of choosing pure data, not a separate choice: a card can't contain the code to *decide* whether it reacts, so it can only *declare* which event it listens for, and the engine matches declarations to events. That machinery is an event bus. It works in three pieces:

- **Events** — a fixed, named list the engine defines (`critterPlayed`, `resourceGained`, `turnBegan`, `workerPlaced`, …). Every effect that changes state emits the events describing what it did, *without knowing or caring who is listening*. That ignorance is the payoff: you add a hundred reactive cards without ever editing the code that plays a critter.
- **Triggers** — `{ on: event, effect: ... }` pairs cards carry as data. When a card enters play, the engine registers its triggers against the events they name.
- **The bus** — engine machinery (never a card concern) that, after each effect, matches fired events to listening triggers and resolves their effects — which emit more events, so it loops until nothing new fires.

The alternative — the engine polling every card after each change via a `shouldReact()` method — was ruled out because that method is code on the card, which pure data forbids. The event list itself will be pinned down by building Everdell Duo (likely ~a dozen events).

### 4. Language / runtime: C# / .NET

**Decided: C#/.NET.** Home turf (the backend microservices work) and a genuinely good fit, with a couple of sharp edges to hold the line on.

Where it *helps*:

- **`record` types + `with` expressions implement the immutable-state decision natively.** `state with { Score = state.Score + 3 }` returns a new record, original untouched — exactly the immutable contract, as a language feature, no Immer or persistent-collection library needed for the object case.
- **`System.Text.Json`** is first-class for the pure-data card vocabulary; **strong typing + pattern-matching** (switch expressions over effect types) make the effect interpreter clean and catch vocabulary errors at compile time.
- **MCP is supported**: the `ModelContextProtocol` NuGet SDK (Anthropic/Microsoft-backed) means exposing the engine over MCP is a real path, not a reimplementation.

Sharp edges to design around:

- **Immutable *collections* need a deliberate choice.** Records make objects immutable, but a plain `List<T>` *inside* a record is still mutable — someone can `.Add()` to it and break the contract silently. Use `System.Collections.Immutable` (`ImmutableList<T>`, `ImmutableDictionary<K,V>`) for the deck/hands/tableau so the *whole* state graph is immutable, not just the top record. This is the one bit the language won't enforce for you.
- **Polymorphic JSON for the effect vocabulary takes setup.** Cards are a discriminated set of shapes keyed by `op`; wire it with `System.Text.Json` polymorphism (`[JsonPolymorphic]` / `[JsonDerivedType]`) or a small custom converter reading `op`. Standard, just not zero-config.
- **Keep effect-data separate from the interpreter.** C# tempts you to make each effect a class with an `Apply(state)` method (polymorphism via inheritance) — but that reintroduces "behavior lives on the object," the code-not-data path that was ruled out. The effect stays a pure-data record; a separate interpreter executes it.

### Smaller forks to decide as they come up

- **Trigger resolution order.** When several triggers fire at once, what order do they resolve in, and how do you stop infinite loops? (Real games have detailed rules here; you'll need *a* rule, even a simple one.)
- **Mid-action choices / targeting.** Some effects need a sub-decision partway through ("destroy *target* creature — which one?"). This interacts with the priority system and is easier designed in early than bolted on.
- **How much to generalize "card" → "object" on day one.** The generalization is correct long-term; the risk is over-engineering before you have real cards to test against.

## Engine vs. game: the line that matters most

The whole value of a "build games with it" tool rests on one boundary: what is **generic engine** vs. what is an **authored game** on top of it.

- **The engine** knows about primitives in the abstract: state, zones, objects, resources, actions, the legality/effect split, events and triggers, agents, turn structure, end conditions, visibility, RNG, history. It knows *how* to run the loop — but nothing about any particular game.
- **A game** is a *configuration* authored in the engine's vocabulary: these zones, these card definitions with these effects, this turn structure, these win conditions, this starting setup. Setup/config is literally the handoff point between the two.

Keep that line sharp and the Project's four pieces line up cleanly against it:

- **The engine** — the primitives and the loop above.
- **Instructions for the engine** — documentation of the vocabulary a game author writes in (this doc is the first seed of it).
- **The MCP server** — exposes the engine to agents: read the current view, list legal actions, emit an action, inspect state. Note how directly the invariants enable this — "legal actions" and "a player's view" are already first-class.
- **The UI** — lets a human do the same things an agent does through MCP: see state, pick from legal actions, author a game's config. If actions and views are clean primitives, the UI and the MCP server are two faces of the same underlying surface.

The data-vs-code decision bears directly here: the more a game is *data*, the more the MCP server and UI can let agents and humans author games without writing engine code — which is exactly what this boundary is for.
