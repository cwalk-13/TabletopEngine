# Engine Build Brief (for Fable)

Nov 15, 2026 · Cha · Live doc: https://claude.ai/artifact/AyjAtrGNDieeYGgUoJPUC6

This is the brief to hand Fable 5.2 to build the engine. The four load-bearing decisions are already made (in `engine-domain-model.md`, also in this Project) — Fable's job is to *design and implement* within them, not re-open them. The brief is deliberately design-first with a stop gate: Fable produces a concrete system design and an Everdell Duo mapping, flags the still-open forks, waits for sign-off, and only then writes code. Two prompts total: design now, implement later. (A spec pass was added after the design came back; its prompt is sent in chat rather than kept here. The post-design status, purpose guardrail, and the answers given to Fable's open questions are recorded at the end.)

## Mission + acceptance test

**Mission:** build the generic game engine described in the domain-model doc — the primitives and the core loop — in C#/.NET.

**Acceptance test (the definition of done):** the engine can represent and play a full game of **Everdell Duo** end-to-end, from setup to a final score, driven entirely by emitting action objects. The Everdell Duo rules PDF is in this Project. This is a far better target than an abstract feature list — it's concrete, testable, and exercises most of the hard primitives (worker placement → actions + zones; a card tableau with ongoing and triggered effects → objects + events/triggers; resource conversion → resources; a fixed end condition).

## Locked decisions — inherit, don't re-open

These four are settled. Full reasoning is in `engine-domain-model.md` ("Decisions made" section):

1. **Cards are pure JSON data, never code.** Behavior is a tree of effect-objects from a fixed vocabulary the engine interprets. When the vocabulary can't express a card, *add an op-type* — not a code escape hatch (the `custom`-op hybrid is deferred, not for this phase).
2. **State is immutable at the contract level.** `ApplyAction(state, action)` returns a new state and never edits its input. C# `record` + `with` for objects, `System.Collections.Immutable` for collections so the *whole* state graph is immutable.
3. **Triggers are data; the engine is an event bus.** `{ on: event, effect: ... }` data on cards; effects emit named events without knowing who listens; the engine matches and resolves in a settle-loop. No per-card `shouldReact()`.
4. **C#/.NET.** Keep effect-*data* separate from the *interpreter* (no `Apply()` on effect classes). `System.Text.Json` polymorphism for the vocabulary. `ModelContextProtocol` NuGet SDK is the intended MCP path later.

## Scope: engine only, this phase

Build **only the engine** now (the Project's instruction: "first we must create the engine; the MCP server and UI can come next").

- **In scope:** the primitives, core loop, effect vocabulary + interpreter, event bus, state + serialization, legality checking, the Everdell Duo game definition (as data) and its setup/config loader, and a test harness that plays it through.
- **Out of scope (not yet):** MCP server, UI, networking, persistence beyond save/load of state, an AI opponent beyond a minimal scripted/environment agent to run a game to completion.
- **But design for them.** Make "read a player's view / list legal actions / emit an action / inspect state" first-class engine operations now, so attaching the server/UI later is wiring, not a redesign.

## Two prompts: design now, implement later

- **Prompt 1 (below) — design only.** Fable defines what the engine should do and produces a design plan; no implementation code (type/signature sketches fine, not a working build). Deliverable: a design doc covering the public surface, state shape, effect vocabulary, event/trigger mechanism, core loop, module layout, and — critically — **a mapping of Everdell Duo onto the design**, which proves it's adequate before building.
- **Prompt 2 (later) — implement.** After you review and sign off on the design (and the spec pass), a second prompt tells Fable to build it, Everdell Duo end-to-end as the acceptance test. Drafted separately.

The design prompt must **surface the open forks and propose answers rather than silently picking**.

## Open forks the design must address

Fable should **propose a resolution for each, with reasoning** — not quietly pick:

- **Trigger resolution order + loop guard.** Order when several fire at once; what stops an infinite chain (e.g. active-player-first, FIFO, depth cap).
- **Mid-action choices / targeting.** How an effect pauses to ask the acting agent for a sub-decision ("choose which card"), and how that fits the priority model. Everdell has these — design in, don't bolt on.
- **Card → object generalization.** How far to generalize "card" into a general `GameObject` on day one vs. staying concrete until more games exist.
- **The event vocabulary.** The concrete list of named events — should fall out of mapping Everdell Duo.

## Capabilities the engine must enable

Not bolt-on features — demands on the architecture, mostly *purchased* by the four locked decisions.

**Authoring — definitions are first-class, editable artifacts.** Users define cards/zones/resources/turn-structure/setup and add/remove/update freely. A game is a JSON document (or small set) the engine *ingests* — never hardcoded. (Open sub-question: one document or a set — cards / zones / setup?)

**Validation — a "check" for logic flaws, in two deliberately separate layers:**

- **Static coherence check (build now).** Before any game runs: every effect's `op` is known; every referenced card/zone/resource exists; costs aren't negative; the deck adds up; no dangling references. Cheap, deterministic, the "red-squiggly" for a definition — falls out almost for free *because* cards are pure data. Expose as an operation the UI can call on every edit.
- **Semantic / dynamic analysis (deferred).** Deadlock detection, dominant-card analysis, non-terminating chains — much harder (some undecidable), belongs to the simulation/testing path, out of scope for the static check.

**Testing — the engine must be testable by simulation.** Because state is immutable and a game is reconstructable from (seed + action log):

- **Replay / regression:** an action log replays to a byte-identical final state (the determinism test).
- **Fuzz playthroughs:** thousands of random-but-legal games asserting invariants hold throughout (resources never negative, game always terminates, settle-loop always halts, no illegal state reachable).
- **Golden master:** one scripted Everdell Duo game as the canonical end-to-end test.

The design consequence: **"enumerate all legal actions from a state" must be a first-class, fast operation** — fuzzing, the UI, and agents all need it.

## What a good design satisfies

Use as a checklist when reviewing Fable's plan:

- **State fully serializable** — whole game round-trips to JSON, play identical.
- **Action log reconstructs state** — initial state + ordered actions = current state, exactly (also the replay/undo mechanism).
- **One seeded RNG, in state** — same seed + same actions = same game.
- **Per-player views** — engine projects state from any player's perspective; agents get the view, never raw state.
- **Legality and effects are separate functions.**
- **Effect-data separate from the interpreter** — effects are data records; one interpreter executes them.
- **Immutability reaches the collections** — deck/hands/tableau immutable, not just the top record.

Concrete determinism test to ask for: *same definition + same seed + same action sequence replays to a byte-identical final state.* If that passes, serialization, RNG, and action-log invariants all hold at once.

## Prompt 1 — the design prompt (paste-ready)

Give Fable this in a session with the Project attached (so it can read the domain-model doc and the Everdell Duo PDF). The implement prompt comes after you've reviewed its design.

```
You're designing a generic board-game engine in C#/.NET. This is the DESIGN phase only — produce a design plan, write no implementation (type/signature sketches are fine; a working build is not).

Read these in the attached Project first:
- claude/engine-domain-model.md — the primitives, the core loop, and the four locked decisions. Treat the "Decisions made" section as fixed constraints, not open questions.
- everdell_duo_rules_eng_compresse.pdf — the reference game.

The four locked decisions you must design WITHIN (do not re-open them):
1. Cards are pure JSON data, never code — behavior is a tree of effect-objects from a fixed vocabulary the engine interprets. When the vocabulary can't express a card, the answer is to add an op-type, never a code handler.
2. State is immutable at the contract level — ApplyAction returns a new state, never edits its input. C# records + with for objects; System.Collections.Immutable for collections so the whole state graph is immutable.
3. Triggers are data; the engine is an event bus — {on: event, effect: ...} data on cards; effects emit named events without knowing who listens; the engine matches and resolves in a settle-loop. No per-card shouldReact() method.
4. C#/.NET — keep effect-DATA separate from the INTERPRETER that runs it (no Apply() on effect classes). System.Text.Json polymorphism for the vocabulary. ModelContextProtocol NuGet SDK is the intended MCP path later.

SCOPE: design the ENGINE only. Not the MCP server or UI yet — but make "read a player's view / list legal actions / emit an action / inspect state" first-class engine operations so those attach later as wiring, not a redesign.

Deliverables (a design document):
- The engine's public surface — the core types and operations, with signatures.
- The state shape — what's in game state, how it's structured, how it serializes to/from JSON.
- The effect vocabulary — the set of op-types, their shape, and how the interpreter dispatches them.
- The event/trigger mechanism — the event bus, trigger registration, and the settle-loop.
- The core loop — how action → legality → effects → events/triggers → end-check → turn-advance → log is implemented.
- Module / project layout.
- Authoring model: how a game definition is structured as editable JSON (one document or a set: cards / zones / setup) that the engine ingests, never hardcoded.
- Validation: a STATIC coherence check over a definition (unknown ops, dangling card/zone/resource references, negative costs, deck math), exposed as an operation the UI can call on every edit. Semantic/deadlock analysis is OUT of scope for this check (it belongs to simulation) - don't design a theorem prover.
- Testability: how the engine supports (a) replay tests - an action log replays to a byte-identical final state; (b) fuzz playthroughs - thousands of random-but-legal games asserting invariants hold throughout (resources never negative, game always terminates, settle-loop always halts, no illegal state reachable); (c) one scripted Everdell Duo game as the golden-master end-to-end test. "Enumerate all legal actions from a state" must be a first-class, fast operation - fuzzing, the UI, and agents all need it.
- EVERDELL DUO MAPPING — how its workers, cards (including ongoing and triggered effects), resources, turn structure, and end condition express in your design, AND the concrete list of named events it requires. This is what proves the design is adequate.

For each of these OPEN questions, PROPOSE a resolution with reasoning as part of the design — do not silently pick one:
- Trigger resolution order when several fire at once, plus the infinite-loop guard.
- Mid-action choices / targeting: how an effect pauses to ask the acting agent for a sub-decision, and how that fits the priority model.
- How far to generalize "card" into a general GameObject on day one vs. keeping it concrete.

The design should make these invariants true by construction: state fully serializable; action-log reconstructs state exactly; one seeded RNG living in state; per-player views that hide hidden info; legality and effects as separate functions. Call out how your design satisfies each. Design the authoring, static-validation, and simulation-testing capabilities in from the start (they're mostly purchased by the invariants above) - in particular make "enumerate legal actions from a state" and "validate a definition" first-class engine operations.

End with any decisions you're unsure about or that you think I should weigh in on before implementation.
```

---

# Post-design: status

Fable's design is in (artifact "Engine Design"). It's a sound design but still prose-deep in the effect-op vocabulary — the load-bearing part. Decision: one more gated pass (the spec prompt, sent in chat) turns the design into an implementation spec and finalizes the vocabulary against the real card data, before the implement pass. The spec pass deepens Fable's own design doc into: complete C# type definitions, a per-op effect reference, the op vocabulary validated against the real card texts (two PDFs in the Project), the JSON definition schema, the core-loop pseudocode (with choice pause/resume), and a build order with per-slice tests. Review the spec it produces — especially the finalized op list and any cards that forced new ops — before green-lighting implementation.

## Keep the purpose in view: a game *builder*, not an Everdell player

The real product is **software for building board games** — an authoring system whose runtime happens to run the games you author. It's easy for a design to drift into reading like "a board-game engine that plays Everdell," because the play-runtime gets described before the authoring layer. The runtime is the *foundation* of the builder (you can't author, validate, and simulate a game without one), so building it first is the right dependency order — not a loss of focus. But the focus must stay explicit:

- **Everdell Duo is the worked example, never the subject.** It's one definition expressed in the system's own vocabulary — never hardcoded into the engine.
- **The authoring / definition / validation layer is first-class**, not a feature bolted onto a play-engine.
- **Anti-drift acceptance criterion (add to the implement phase):** a second, different game — even a trivial one (tic-tac-toe, a tiny card game) — can be authored **purely as definition files, with zero engine-code changes.** That's the real test of whether we built a *builder* vs. an Everdell-player. If the second game needs engine code, the boundary leaked.

Fable's design does honor this (`GameDefinition` / `EntityDef`, a JSON authoring model, and `Validate` are all present). The note is to keep that the headline through the spec and implement phases.

## Answers to Fable's open questions (post-design)

1. **Card data** — the two PDFs in the Project cover it (card index + rulebook with photos). Transcribe from those; flag anything unreadable rather than guessing; any card the vocabulary can't express becomes a new op (locked decision 1).
2. **Scope** — competitive 2-player only for the first definition. Co-op / challenge are later variants, authored as separate definitions.
3. **Budgets** — accept all four as starting guesses. Fault limits (10,000 steps / 256 triggers / depth 64) are safety circuit-breakers, generously sized — fine. 10ms/game is a goal not a hard requirement (~20ms acceptable; don't contort the design). Make all four configurable.
4. **Names & tooling** — .NET 10 (released + LTS), xUnit, text CLI this phase. Root name **`TabletopEngine`** (namespaces `TabletopEngine.*`).
