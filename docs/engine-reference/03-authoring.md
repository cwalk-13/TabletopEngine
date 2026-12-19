# 03 · Authoring a game

What this doc is: the complete reference for the **game-definition format** — everything needed to
author, or to build a tool or agent that authors, a game the engine can load, validate, and run. A
game is pure JSON: a folder of section files (or one bundled document) describing counters, zones,
entities, a turn structure, setup, scoring, and reusable effects, interpreted by one frozen engine
with **no per-game code**. Who it is for: the authoring UI and the MCP "design collaborator" that
generate and edit definitions, and anyone hand-writing one.

**Prerequisites:** [00-overview.md](00-overview.md) for the glossary and the properties the engine
guarantees. This doc is self-contained for authoring; it does not cover *running* a loaded game (the
action/decision loop — [02-play.md](02-play.md)) or *simulating* one (fuzz, scenarios, balance —
[04-testing.md](04-testing.md)). The exact C# record shapes are the [type catalogue](01-api.md);
here they appear as JSON.

> **Ground truth.** Every detail below is verified against the source listed in
> [Source files](#source-files) — the records in `TabletopEngine.Definitions`, the **`OpCatalog`**
> (the single source of op truth, from which the op reference here is built), the hand-written JSON
> parser (which defines what JSON is actually accepted), and the `DefinitionValidator` (what is
> actually checked). The design archive under [`docs/engine-design/`](../engine-design/) predates the
> build; where it differs, the source wins and this doc flags it.

## Contents

- [1. The file set](#1-the-file-set) — the folder-of-files model, merging, and the sections
- [2. Core concepts as data](#2-core-concepts-as-data) — counters, zones, entities, archetypes, seats
- [3. The effect vocabulary](#3-the-effect-vocabulary) — the 25 ops, from `OpCatalog`
- [4. Arguments](#4-arguments) — references, selectors, expressions, conditions
- [5. Abilities](#5-abilities) — named, trigger, costModifier, action
- [6. The cost pipeline](#6-the-cost-pipeline) — costs, modifiers, `pay` / `canPay`
- [7. Events](#7-events) — the fixed engine events and game-declared events
- [8. Flow, setup, scoring](#8-flow-setup-scoring)
- [9. Checks](#9-checks) — `expect`, `invariants`, `metrics`
- [10. Validation](#10-validation) — what `Validate` checks today, and what it does not
- [11. Schema export](#11-schema-export) — `ExportSchema()` and its limits
- [12. A complete minimal game](#12-a-complete-minimal-game) — Nim, annotated
- [Known gaps / caveats](#known-gaps--caveats)
- [Source files](#source-files)

---

## 1. The file set

A definition is a **folder of `*.json` files**. The loader
(`DefinitionJson.ReadDefinitionFolder(path, out report)`) reads **every `.json` file under the folder,
recursively** (`SearchOption.AllDirectories`), parses each, and merges them into one
`GameDefinition`. File names carry no meaning — a section is placed by the **top-level key** inside a
file, not by the file it lives in. You may split sections across as many files and subfolders as you
like (Everdell Duo uses `cards/blue.json`, `tiles/river.json`, …) or put everything in one.

Each file is a single JSON **object** whose keys are section names. The parser accepts **JSONC**:
`//` line comments and trailing commas are allowed (the real `games/harmonies/zones.json` is
commented). Files are read in ordinal-sorted path order, which only matters for the order of
array-section entries.

> **Gotcha — a stray file breaks `validate`.** Because *every* `.json` under the folder is parsed as a
> definition file, any top-level key that is not a known section is a `structure.unknownSection`
> error, and a file with a known section key but the wrong shape corrupts that section. A saved
> `GameRecord`, a balance report, or scratch JSON left in the game folder will fail validation. Keep
> records and reports **outside** the game folder — the Everdell golden master lives in the test
> project for exactly this reason.

### How sections merge

Sections fall into three merge classes. Declaring the same **id** twice (within a map section, or
across the array sections that carry ids) is an `identity.duplicateId` error.

| Class | Sections | Merge rule |
| --- | --- | --- |
| **One-file** | `game`, `limits`, `flow`, `setup`, `scoring`, `checks` | May appear in **one file only**. A second occurrence is `structure.duplicateSection`. |
| **Array** | `counters`, `zones`, `actions`, `rules` | Entries from every file are **concatenated** (file order, then in-file order). |
| **Map** | `counterGroups`, `tables`, `selectors`, `archetypes`, `entities`, `events`, `procedures` | Entries **merge by key**; a key defined in two files is `identity.duplicateId`. |

### One bundled document

A single file that holds **all** the sections as keys of one object is equally valid — that is exactly
the canonical form `DefinitionJson.WriteDefinition(def)` emits. `games/collect/game.json` and
`games/grant/game.json` are whole games in one file. `DefinitionJson.WriteDefinitionFiles(def)` emits
the other direction: one `<section>.json` per non-empty section, each wrapping `{ "<section>": … }`.

### The sections at a glance

Every section, its JSON container shape, and where it is detailed below. All sections are optional
except `game`, `flow`, and `scoring` in practice (the schema marks those three required); an omitted
section reads as empty/default.

| Section | Container | Purpose | Detail |
| --- | --- | --- | --- |
| `game` | object | Id, name, version, schema number, **seats** (turn order), entity **kinds**. | [§2](#seats-and-game-identity) |
| `limits` | object | Step / trigger / stack-depth / action-count budgets (all default). | [§2](#limits) |
| `counters` | array | Named integer quantities (resources, tracks, flags). | [§2](#counters) |
| `counterGroups` | map | Named sets of counter ids (e.g. `resource`). | [§2](#counters) |
| `zones` | array | Containers of entities, with layout / visibility / ownership. | [§2](#zones) |
| `tables` | map | Lookup tables of integer rows (adjacency for `slotIn` / `spread`). | [§4](#42-selectors) |
| `selectors` | map | Named, reusable selectors, referenced by `{ "ref": "<id>" }`. | [§4](#42-selectors) |
| `archetypes` | map | Partial entity templates merged into entities via `extends`. | [§2](#entities-and-archetypes) |
| `entities` | map | Every individuated object — cards, tiles, workers, board spaces. | [§2](#entities-and-archetypes) |
| `events` | map | Game-declared bus events and their typed payload fields. | [§7](#game-declared-events) |
| `procedures` | map | Reusable, named, parameterized effects, run by `call`. | [§3](#control-ops) |
| `actions` | array | Player actions (the top-level moves a seat can take). | [§8](#actions) |
| `rules` | array | Game-level triggers with no carrying entity (**bare** triggers). | [§5](#triggers) |
| `flow` | object | Phases, turn order, end conditions. | [§8](#flow) |
| `setup` | object | Components to create and one-time setup effects. | [§8](#setup) |
| `scoring` | object | Score lines, tiebreakers, the win rule. | [§8](#scoring) |
| `checks` | object | Author assertions (`expect`), fuzz invariants, balance metrics. | [§9](#9-checks) |

---

## 2. Core concepts as data

Two primitives carry all game state. Everything **fungible** — resources, tokens, points, tracks,
flags — is a **counter** (a named integer). Everything **individuated** — a card, tile, worker, board
space — is an **entity** (a flat record with a `kind` label). No entities are created or destroyed at
runtime; the component pool is fixed at setup. State that a real game would call "the card's X" is
either a fixed **prop** (string/int, set in the definition) or, when it must change, an
**entity-scope counter** on that entity.

### Seats and game identity

```json
{ "game": {
  "id": "everdell-duo", "name": "Everdell Duo (competitive)",
  "version": "0.1.0", "schema": 1,
  "seats": ["hare", "tortoise"],
  "kinds": ["card", "space", "worker", "riverTile", "eventTile"]
} }
```

| Field | Type | Meaning |
| --- | --- | --- |
| `id`, `name`, `version` | string (required) | Identity and display. |
| `schema` | int (required) | Definition schema version (currently `1`). |
| `seats` | string[] | The fixed decision loci, **in turn order**. Seat ids are used verbatim as `PlayerId`s and as the `:<seat>` suffix of per-player zones. |
| `kinds` | string[] | The entity `kind` labels this game uses. Declarative; a `kind` is a data label, not a type. |

Two seats support `$opponent` / `opponentOf`; at three or more seats those are meaningless (base
Crazy Eights, three seats, uses named seats and turn rotation instead — it contains no `$opponent`).

### Limits

```json
{ "limits": {
  "maxStepsPerAction": 10000, "maxTriggersPerAction": 256,
  "maxStackDepth": 64, "maxActionsPerGame": 5000
} }
```

All four are optional with the defaults shown — they are runaway guards (an action that exceeds
`maxStepsPerAction`, overflows the trigger queue, or recurses past `maxStackDepth` is **faulted**, not
run). Most games omit the section.

### Counters

An array of counter declarations. A counter's **scope** is where instances live: `game` (one global),
`player` (one per seat), `entity` (one per entity). `scope` is **one-or-many** — a list means the
counter exists at each listed scope (Everdell's `twig` is both a player stock and an entity-held
amount).

```json
{ "counters": [
  { "id": "twig",  "scope": ["player", "entity"] },
  { "id": "sun",   "scope": "game", "max": 6 },
  { "id": "wins",  "scope": "player" },
  { "id": "pile",  "scope": "game", "start": 15 }
] }

{ "counterGroups": { "resource": ["twig", "resin", "pebble", "berry"] } }
```

| Field | Type | Default | Meaning |
| --- | --- | --- | --- |
| `id` | string (required) | — | The counter name. |
| `scope` | `game` \| `player` \| `entity`, one-or-many | — | Where instances live. |
| `min` | int | `0` | Floor. A `lose`/`set` clamps here; a read of an absent counter returns `min`. |
| `max` | int \| *(omitted)* | *(unbounded)* | Cap. A `gain`/`set` clamps here. Omit for no ceiling. |
| `start` | int | `0` | Initial value for game- and player-scope counters at `NewGame`. |
| `visibility` | `public` \| `owner` \| `hidden` | `public` | Who sees the value in a `View` (owner = the owning seat only; game-scope `owner` shows to nobody). |

`counterGroups` names reusable sets of counter ids — used by `chooseCounter from: "<group>"`, by the
`counterSum` / `counterTypes` expressions, and by `substitute` cost modifiers. Every id in a group
must be a declared counter (else `references.unknownCounter`).

A **bounds error** is caught by `Validate`: `min` above `max` is `numbers.minAboveMax`; a `start`
outside `[min, max]` is `numbers.startOutOfBounds`.

### Zones

An array of zone declarations. A zone is a named container of entities with a **layout**, a
**visibility**, and an **ownership**.

```json
{ "zones": [
  { "id": "deck",  "layout": "stack", "visibility": "hidden" },
  { "id": "hand",  "per": "player", "layout": "list", "visibility": "owner" },
  { "id": "city",  "per": "player", "active": true, "visibility": "public" },
  { "id": "board", "layout": "slots", "slots": 19, "active": true }
] }
```

| Field | Type | Default | Meaning |
| --- | --- | --- | --- |
| `id` | string (required) | — | The zone name. |
| `per` | `shared` \| `player` | `shared` | `player` makes one zone **per seat**, addressed `<id>:<seat>` (`hand:hare`). |
| `layout` | `stack` \| `list` \| `slots` | `list` | **Stack**: ordered, `move` adds on top (or `bottom`). **List**: ordered, `move` appends (or `top`). **Slots**: fixed-size indexed; `move` takes the lowest empty slot; needs `slots`. |
| `slots` | int \| *(omitted)* | *(none)* | Slot count for a `slots` zone. |
| `visibility` | `public` \| `owner` \| `hidden` | `public` | What a `View` shows of the contents: **public** = full; **owner** = only to the owning seat (a shared owner-zone reveals to nobody); **hidden** = only a count. |
| `active` | bool | `false` | When true, triggers, cost modifiers, and granted actions on entities **in this zone** are **live** (see [§5](#active-zones)). An inactive zone's entities are dormant. |
| `reset` | (`counters` \| `host`)[] | `[]` | On a `move` *into* this zone, `counters` zeroes the entity's entity-scope counters. `host` is accepted but currently **inert** — a `move` already clears the host link unconditionally, so declaring it adds nothing. |

Ownership of an `owner`-visibility zone is read from the id suffix: `hand:hare` is owned by `hare`.

### Entities and archetypes

`entities` is a **map** from entity id to its definition. The map key **is** the id.

```json
{ "entities": {
  "gem1":   { "kind": "gem", "props": { "value": 1 } },
  "crane":  { "extends": ["construction", "governance"], "props": { "points": 1 },
              "cost": { "giveUp": [ { "from": { "zone": "hand:$you" }, "to": "discard" } ] },
              "abilities": [ /* … */ ] }
} }
```

| Field | Type | Meaning |
| --- | --- | --- |
| `kind` | string | The data label (one of `game.kinds`). Optional; inherited through `extends`. |
| `extends` | string[] | Archetype ids to merge in (see below). |
| `props` | map of string→(string\|int) | **Fixed** data: `points`, `color`, `type`, `value`, axial `q`/`r`. Read by `prop`, matched by a selector `where`. |
| `cost` | Cost object | What it costs to play/acquire — counters + give-ups (see [§6](#6-the-cost-pipeline)). |
| `abilities` | Ability[] | Named / trigger / costModifier / action behaviours (see [§5](#5-abilities)). |
| `values` | map of string→Expr | Named, computed integers on the entity, read by `value` (e.g. Everdell's `bonus`). |
| `conditions` | map of string→Condition | Named booleans on the entity, read by `holds` (e.g. a card's `requirement`). |

**Archetype merge happens at parse time** (in `ArchetypeMerge.Apply`, not the runtime). An
`archetypes` entry has the same shape as an entity; entities and archetypes pull templates in via
`extends`. The merge, for an entity's own fields applied *last* over its parents in `extends` order:

- **`props`, `values`, `conditions`** merge by key — a later entry (the entity's own) **wins**.
- **`abilities`** **concatenate** in merge order (each parent's, then the entity's own).
- **`kind`** and **`cost`** take the **last non-null** value.
- Archetypes may extend other archetypes; a cycle is `flow.archetypeCycle`, an undeclared parent is
  `references.unknownArchetype`. The merged entity keeps its own `extends` as provenance only.

```json
{ "archetypes": {
  "construction": { "kind": "card", "props": { "type": "construction" } },
  "governance":   { "props": { "color": "blue" } },
  "production":   { "props": { "color": "green" },
    "abilities": [ { "type": "named", "name": "onPlay",
      "effect": { "op": "invoke", "target": "$this", "ability": "production" } } ] }
} }
```

A card `{"extends": ["construction", "governance"]}` is merged to
`kind: "card"`, `props: { "type": "construction", "color": "blue" }` plus its own props/abilities.

---

## 3. The effect vocabulary

Behaviour is a **tree of op objects**. Every op is `{ "op": "<name>", …fields }`. The vocabulary is
exactly **25 ops** in three groups, and `OpCatalog` is the single source of truth for their names,
record shapes, which fields are references, and which engine events each can emit — the JSON parser,
the validator, and the schema exporter all read from it. There is no other op; an unknown `"op"` is a
`structure.unknownOp` error.

> **Reading the tables.** *Ref* marks a field `OpCatalog` flags for reference-checking or binding:
> **→counter / →proc / →event / →ability** means the value must name a declared element; **binds**
> means the field introduces a new variable name. Other fields hold [arguments](#4-arguments)
> (references, selectors, expressions, conditions) checked at run time, not statically.

### Fizzle vs fail (the two failure modes)

Every op, when its frame is stepped, resolves to one of four outcomes — **Done**, **Push** (run a
child first), **Ask** (stop for a player decision), or **Fail**. Authors need the distinction between
the two kinds of "it didn't happen":

- **Fizzle** = a Done that changed nothing, because the target resolved to nothing or the source was
  empty. It emits `fizzled` (`{op, reason}`) and **the sequence carries on**.
- **Fail** = a required choice or payment was impossible, or a player declined. It **stops the
  sequence** and unwinds to the nearest boundary.

A Fail pops frames until it reaches a **boundary**: a `may` (the may is over, enclosing seq
continues), a `repeat` (loop ends), a `forEach` (that element abandoned, loop continues), an `invoke`
(ability over), or a **root** frame (the whole action/trigger ends). `seq`, `if`, `call`, `let`, and
`chooseBranch` are **not** boundaries — a Fail passes straight through them, and **changes already
made stay made**. That is why a payment is always "choices first, then changes": a Fail after a change
cannot roll it back.

| Fizzle — carry on | Fail — stop & unwind |
| --- | --- |
| A reference / target resolves to nothing | A choice has fewer candidates than its `min` |
| `move` / `attach` with nothing to move or nowhere to put it | A player picks `skip` at a folded choice |
| `invoke` of an absent ability, or one already resolving | `lose` without `upTo` when the holder has too little |
| `gain` / `set` / `transfer` on a holder whose scope forbids that counter | `pay` with no feasible plan |
| `roll` with fewer than one side | `chooseNumber` with `min` above `max` |

### Shared defaults

`who`, `payer`, `as`, `to` (on `gain`), and `from` (on `lose`) default to **`$you`** (the player the
effect runs for). `amount`, and a choice's `min`/`max`, default to **1**. A chooser-order `forEach`
with no `min`/`max` processes **all** elements.

### Control ops

| Op | Fields | Does / Emits / Fails |
| --- | --- | --- |
| **`seq`** | `steps` Effect[] | Runs the steps in order. A failing step fails the whole `seq`. Emits nothing. |
| **`if`** | `cond` Condition, `then` Effect, `else` Effect? | Evaluates `cond` once; runs `then` or `else`. Never fails by itself. |
| **`may`** | `effect` Effect, `who` PlayerRef?, `prompt` string? | Lets `who` decline. If `effect`'s first op is a choice, that choice gains a `skip` option (no separate yes/no); otherwise `who` is asked yes/no first. A Fail beneath it (`skip` included) ends the `may` cleanly. |
| **`forEach`** | `over` Iterable, `bind` string **(binds)**, `effect` Effect, `order` `fixed`\|`chooser`, `who` PlayerRef?, `min`/`max` Expr?, `prompt` string? | **Fixed:** evaluates `over` once, runs `effect` per element (bound to `bind`). **Chooser:** re-evaluates `over` each step, asks `who` to pick the next; `done` offered after `min`, stops at `max`. An empty `over` is Done; a Fail in one iteration abandons only that element. |
| **`repeat`** | `effect` Effect, **one of** `times` Expr or `max` Expr, `who` PlayerRef? | `times`: run exactly that many. `max`: run up to that many, each iteration optional (as if wrapped in `may`). Zero is Done; a decline/Fail ends the loop. Never fails. |
| **`call`** | `procedure` string **(→proc)**, `args` map→Arg, `as` PlayerRef? | Runs a `procedures` entry in a fresh scope holding only its evaluated args. `$this` is inherited; `$you` is `as` if given. A Fail inside passes through to the caller. |
| **`invoke`** | `target` EntityRef *(default `$this`)*, `ability` string **(→ability)**, `as` PlayerRef? | Runs `target`'s **named** ability in a fresh scope (`$this` = target, `$you` = `as`). An absent/already-resolving ability **fizzles**. **Emits `abilityInvoked`.** |
| **`let`** | `bind` string **(binds)**, **one of** `number` Expr / `player` PlayerRef / `entities` Target / `zone` ZoneRef / `counter` CounterRef / `text` string | Evaluates the value now and binds it (`entities` is a snapshot). An unresolvable value fizzles and the name stays unbound. |
| **`settle`** | *(none)* | Resolves any queued triggers now, each as its own root in queue order, then continues. Counts toward `maxTriggersPerAction`. |

```json
{ "op": "seq", "steps": [
  { "op": "chooseNumber", "min": 1, "max": { "min": [3, { "counter": "pile", "of": "game" }] }, "bind": "n" },
  { "op": "lose", "from": "game", "counter": "pile", "amount": { "var": "n" } }
] }
```

```json
{ "op": "forEach", "order": "chooser", "who": "$seat", "bind": "g",
  "over": { "zone": "city:$seat", "where": { "color": "green" }, "has": "production" },
  "effect": { "op": "invoke", "target": "$g", "ability": "production", "as": "$seat" } }
```

The `forEach.over` **Iterable** is one of: a Target (entities), `{ "counters": "<group>" }` (counter
ids), or the string `"players"` (seats).

### Choice ops

All four share one **pick loop**, re-run every time the frame is stepped, so options are always
computed from current state. The loop auto-takes a **forced** pick (emitting `choiceForced`), offers
`done` once `min` is met, offers `skip` when the frame is skippable, binds when `max` is reached or
candidates run out, and **fails** when `min` cannot be reached or the player picks `skip`. A choice
answer is the action `{ "type": "choose", "args": { "pick": "<key>" } }`; `done`, `skip`, `yes`, `no`
are reserved keys.

| Op | Fields | Options / Binds |
| --- | --- | --- |
| **`chooseEntity`** | `from` Target, `bind` string **(binds)**, `min`/`max` Expr?, `who` PlayerRef?, `prompt`? | Options: the entities in `from` (key = entity id). Binds the picks as an entity list. |
| **`chooseCounter`** | `from` CounterSet, `bind` **(binds)**, `min`/`max`?, `distinct` bool, `heldBy` HolderRef?, `who`?, `prompt`? | Options: the counter ids in `from` (a group id or a list). `distinct` = each id once; `heldBy` caps an id by what that holder has. Binds a counter **bag**. |
| **`chooseNumber`** | `min` Expr, `max` Expr, `bind` **(binds)**, `who`?, `prompt`? | Options: each integer `min..max`. Binds the number. |
| **`chooseBranch`** | `options` Branch[], `min`/`max`?, `who`?, `prompt`? | Options: the ids of branches whose `require` holds now. Runs the chosen branches' effects in pick order; binds nothing. |

A **Branch** is `{ "id": string, "require": Condition?, "effect": Effect }`. A **CounterSet** is a
group id (`"resource"`) or a list of ids (`["twig","resin","pebble"]`).

```json
{ "op": "chooseBranch", "options": [
  { "id": "sun",  "require": { "lt": [ { "counter": "sun",  "of": "game" }, 6 ] },
    "effect": { "op": "gain", "to": "game", "counter": "sun" } },
  { "id": "moon", "require": { "lt": [ { "counter": "moon", "of": "game" }, 6 ] },
    "effect": { "op": "gain", "to": "game", "counter": "moon" } }
] }
```

A **counter bag** (what `chooseCounter` binds) is spent by a bare `gain`/`lose` with `bag`:

```json
{ "op": "seq", "steps": [
  { "op": "chooseCounter", "from": "resource", "min": 1, "max": 1, "bind": "r" },
  { "op": "gain", "bag": "$r" }
] }
```

### Change ops

| Op | Fields | Does / Emits |
| --- | --- | --- |
| **`gain`** | `counter` CounterRef? **(→counter)** + `amount` Expr?, **or** `bag` string; `to` HolderRef? *(def `$you`)* | Adds to each counter, capped at `max`. **Emits `counterChanged`** per changed counter. Disallowed scope fizzles. |
| **`lose`** | `counter` + `amount`, **or** `bag`; `from` HolderRef? *(def `$you`)*; `upTo` bool | Subtracts. Without `upTo`, if any counter would drop below `min` the op **fails** and nothing changes; with `upTo`, floors at `min`. **Emits `counterChanged`.** |
| **`set`** | `of` HolderRef, `counter` CounterRef **(→counter)**, `value` Expr | Sets, clamped to `[min,max]`. **Emits `counterChanged`** if changed. Missing holder/scope fizzles. |
| **`transfer`** | `from` HolderRef, `to` HolderRef, `counter` CounterRef **(→counter)**, `amount` Expr? *(def: all)* | Moves the lesser of `amount` and what `from` has; receiver's `max` caps arrival. **Emits two `counterChanged`** (giver first). Never fails. |
| **`move`** | `what` Target, `to` ZoneRef, `position` `default`\|`top`\|`bottom`, `bind` string? **(binds)** | Per entity: remove from its zone, clear host, apply the destination's `reset`, insert. **Emits `entityMoved`.** Empty `what`/unknown zone fizzles; already-there or full-Slots skips that entity. |
| **`attach`** | `what` Target, `to` EntityRef, `zone` ZoneRef, `bind` string? **(binds)** | Moves each entity into `zone` and sets its host to `to`. **Emits `entityAttached`.** Missing host/empty `what` fizzles. |
| **`shuffle`** | `zone` ZoneRef | Fisher-Yates on the zone's list using `state.Rng`. **Emits `zoneShuffled`.** Under two entities: left alone, RNG not advanced. |
| **`refill`** | `zone` ZoneRef *(Slots)*, `from` ZoneRef | Fills each empty slot (ascending) from the front of `from`. **Emits `entityMoved`.** No empty slot / empty `from` → Done. |
| **`reveal`** | `what` Target, `to` PlayerRef? *(def: every seat)* | Changes no state. **Emits `revealed`** carrying the entities, seen by `to` plus whoever could already see them. Empty `what` does nothing. |
| **`roll`** | `sides` Expr *(def 6)*, `bind` string **(binds)** | Draws a uniform `1..sides` from `state.Rng`, binds it. **Emits `rolled`.** `sides` below 1 fizzles. |
| **`pay`** | `for` EntityRef? **or** `cost` Cost?, `payer` PlayerRef?, `discount` Discount? | Plans a payment, then commits atomically (see [§6](#6-the-cost-pipeline)). **Emits `counterChanged` / `entityMoved` / `entityAttached`.** No feasible plan → **fails**. |
| **`emit`** | `event` string **(→event)**, `with` map→Arg | Raises a **game-declared** event with resolved payload fields; matches live triggers. Changes no state; never fails. A field that resolves to nothing is left absent. |

```json
{ "op": "move", "what": { "zone": "deck", "top": { "var": "n" } }, "to": "hand:$you" }
```
```json
{ "op": "emit", "event": "cardPlayed", "with": { "player": "$you", "card": "$card", "from": "$src" } }
```

> `move`/`attach`/`roll` **bind** the entities actually moved / the number rolled, visible to later
> steps when `bind` is given. `OpCatalog`'s catalogued *Ref* per op is the one field it validates or
> binds; other reference-shaped fields (`to`, `of`, `from`, `zone`, `event` payload) are resolved, not
> statically checked.

---

## 4. Arguments

Op fields draw on four argument kinds. All four are **mutually recursive** (a selector holds a
condition, which holds an expression, which holds an entity reference, which holds a selector), so the
grammar below is one web. Each kind has a JSON shape verified against the parser.

### 4.1 References

A reference names a player, entity, zone, holder, or counter. The sigil `$` marks a **magic
reference** or a **bound variable**; everything else is a literal id.

**The magic references:**

| Sigil | Means | Valid where |
| --- | --- | --- |
| `$you` | The player this effect runs for (the actor, the `as` of a `call`, the `who` of a choice). | player |
| `$opponent` | The other seat (**2-player only**). | player |
| `$active` | The seat whose turn it is now. | player |
| `$this` | The entity carrying the current ability. | entity |
| `$it` | The current element of a fold (`sum`/`forEach`) or a selector `if`/`spread` predicate. | entity |
| `$card` | The entity being paid for, inside a cost modifier's `require`/`price`/`onUse`. | entity |
| `$event.<field>` | A field of the event that fired the current trigger (`$event.player`, `$event.space`). | player/entity/zone per the field's type |
| `$<name>` | A variable bound by `let` / `forEach` / `choose*` / `roll` / an action param. | per what it holds |

**Per-reference-kind JSON** (string form, or an object form):

| Kind | String form | Object forms |
| --- | --- | --- |
| **PlayerRef** | `"$you"`, `"$opponent"`, `"$active"`, `"$event.player"`, a seat id (`"hare"`) | `{"ownerOf": entityRef}`, `{"zoneOwnerOf": entityRef}`, `{"opponentOf": playerRef}` |
| **EntityRef** (one entity) | `"$this"`, `"$it"`, `"$card"`, `"$event.space"`, a bound var | `{"hostOf": entityRef}`, `{"the": selector}` (the single entity a selector picks out) |
| **Target** (a set of entities) | a bound var (`"$drawn"`) | a **selector** object (see below) |
| **ZoneRef** | `"deck"`, `"hand:$you"`, `"city:hare"` | `{"zone": id, "of": playerRef}`, `{"zoneOf": entityRef}` |
| **HolderRef** (holds counters) | `"game"`, any player string, any entity string | `{"player": playerRef}`, `{"entity": entityRef}` |
| **CounterRef** | `"berry"` (an id), `"$r"` (a var holding one counter) | — |

A per-player zone has two equivalent spellings: the compact string `"city:$you"` and the object
`{"zone": "city", "of": "$you"}`. The `zone`/`not`/`kind` selector keys accept **one or many** (a bare
value or an array).

> **`$it` as a `Target` — the spatial seed.** A post-freeze fix made `$it` resolve as a `Target`
> (not just an EntityRef), so a scoring/selector fold can seed a `spread` from the element it is
> scoring: `{ "spread": { "seed": "$it", … } }`. Before the fix this resolved to the empty set and
> every per-cell scorer silently scored 0.
>
> **`$this` as a `Target` is still broken.** The same resolution was **not** extended to `$this`: a
> `giveUp { "from": "$this" }` price resolves to the **empty set** (a silently free discount). This is
> a known latent Everdell bug, deliberately left unfixed because resolving it would change those costs
> and break the pinned golden master. Author a give-up of the carrier via a selector, not `"$this"`.

### 4.2 Selectors

A selector yields a **set of entities**. It is a JSON object; **unknown keys are an error**
(`structure.unknownProperty`). Keys combine as a conjunction (all must hold), and most are filters
over a base set. The keys, verified against `SelectorJson`:

| Key | Type | Selects / filters |
| --- | --- | --- |
| `ref` | string | Pull in a named selector from the `selectors` section (`{"ref": "visitable"}`). |
| `zone` | ZoneRef, one-or-many | Entities in the zone(s) (`"deck"`, `["hand:a","city:a"]`). |
| `kind` | string, one-or-many | Entities of that `kind`. |
| `where` | map of prop→PropMatch | Prop filter: `{"color": "green"}`, `{"type": ["critter","construction"]}`, `{"x": {"not": 0}}`, `{"c": {"sameAs": "$card"}}`. |
| `counter` | map of counter→IntMatch | Entity-counter filter: `{"terrain": {"eq": 6}}`, `{"uses": {"lt": 2}}`, `{"occupied": 0}`. |
| `owner` | PlayerRef | Entities owned by that seat. |
| `has` | string | Entities whose definition has a named ability of that name (`"production"`). |
| `hostedBy` | EntityRef | Entities whose host is that entity. |
| `hosting` | selector | Entities hosting an entity the sub-selector matches. |
| `slotIn` | `{table, at}` | Entities at the slot indices in row `at` of a `tables` adjacency. |
| `not` | EntityRef, one-or-many | Exclude these entities (`{"not": "$this"}`). |
| `if` | Condition | Keep only entities for which the condition holds (the candidate is `$it`). |
| `top` | Expr | The top-N of an ordered zone (`{"zone": "deck", "top": 1}`). |
| `anyOf` | Target[] | Union of several targets. |
| `spread` | SpreadSpec | A graph walk over a `tables` adjacency (below). |

A **PropMatch** is a bare value (equals), an array (one-of), `{"not": value}`, or `{"sameAs":
entityRef}` (equals that entity's same prop). An **IntMatch** is a bare int (equals) or
`{"gte": expr}` / `{"lt": expr}` etc.

A **SpreadSpec** (`spread`) is a bounded closure over a `tables` adjacency — the spatial primitive:

```json
{ "count": { "spread": { "seed": "$it", "via": "hexAdj", "maxSteps": 1 },
             "not": ["$it"], "counter": { "terrain": { "eq": 1 } } } }
```

| Key | Type | Meaning |
| --- | --- | --- |
| `seed` | Target (required) | The entities to start from. |
| `via` | string (required) | A `tables` id; row `via[slot]` lists the neighbouring **slots** of the cell at that slot. |
| `enter` | Condition? | Expand through a node only when this holds (default: always); candidate seen as `$it`. |
| `land` | Condition? | Include a node in the result only when this holds (default: always). |
| `maxSteps` | Expr? | Depth bound: absent = closure to a fixpoint; `1` = immediate neighbours. |

`spread` is a selector **source** — it composes with `not`, `counter`, `where`, etc., and feeds
`count`/`components`/`diameter` reductions. `games/harmonies/` is the worked spatial example. Its
documented limits: it returns a **membership set**, not per-node distance, so river length uses the
`diameter` expression (not `spread`), and it needs a hand-authored `tables` adjacency (there is no
coordinate→adjacency compiler).

### 4.3 Expressions

An expression produces an **integer**. A bare JSON number is a constant; an object is read by its head
key. Every variant, verified against `ExprJson`:

| Head | Shape | Produces |
| --- | --- | --- |
| *(bare int)* | `3` | The constant. |
| `var` | `{"var": "n"}` | A bound number variable. |
| `count` | `{"count": target}` | The size of a target set. |
| `counter` | `{"counter": "twig", "of": holder}` | A counter's value (`of` default `$you`). |
| `counterSum` | `{"counterSum": "resource", "of": holder}` | Sum of a counter group on a holder. |
| `counterTypes` | `{"counterTypes": "resource", "of": holder, "min": 1}` | How many distinct counters in the group the holder has ≥ `min` of. |
| `sum` | `{"sum": target, "each": expr}` | Sum of `each` over the target (element = `$it`). |
| `groups` | `{"groups": target, "by": "color", "min": 1}` | Count of distinct `by`-prop values with ≥ `min` members. |
| `components` | `{"components": target, "via": "hexAdj", "min": 1}` | Connected-component count over the adjacency, members ≥ `min` (connectivity analogue of `groups`). |
| `diameter` | `{"diameter": target, "via": "hexAdj"}` | Longest shortest path **in cells** within a component (lone cell = 1; 0 if none). |
| `pattern` | `{"pattern": target, "cells": [{dq,dr,is}…], "reflect": false}` | Distinct placements of a hex template, matched in any of the 6 rotations (12 with `reflect`). |
| `prop` | `{"prop": "value", "of": entityRef}` | An entity's fixed prop (`of` default `$it`). |
| `value` | `{"value": "bonus", "of": entityRef}` | An entity's named computed value (`of` default `$it`). |
| `add`/`sub`/`mul`/`div`/`min`/`max` | `{"add": [expr, expr, …]}` | Arithmetic over the argument list. |

```json
{ "sum": { "zone": "city:$you" }, "each": { "prop": "points", "of": "$it" } }
```

### 4.4 Conditions

A condition produces a **boolean**, read by its head key. Every variant, verified against
`ConditionJson`:

| Head | Shape | True when |
| --- | --- | --- |
| `all` | `{"all": [cond, …]}` | Every sub-condition holds (empty = true). |
| `any` | `{"any": [cond, …]}` | Some sub-condition holds. |
| `not` | `{"not": cond}` | The sub-condition fails. |
| `eq`/`neq`/`lt`/`lte`/`gt`/`gte` | `{"gte": [exprLeft, exprRight]}` | The comparison of two expressions. |
| `exists` | `{"exists": target}` | The target set is non-empty. |
| `holds` | `{"holds": "requirement", "of": entityRef, "for": playerRef?}` | A named condition on an entity holds (`of` default `$this`). |
| `canPay` | `{"canPay": entityRef, "payer": playerRef?, "discount": discount?}` | A payment for the entity has a feasible plan (see [§6](#6-the-cost-pipeline)). |
| `samePlayer` | `{"samePlayer": [playerRef, playerRef]}` | Two player references resolve to the same seat. |

```json
{ "all": [
  { "lt": [ { "counter": "sun", "of": "game" }, 6 ] },
  { "exists": { "zone": "workers:$you" } },
  { "not": { "exists": { "kind": "worker", "hostedBy": "$space" } } }
] }
```

> **A bare `$var` in a payload `where` or a `call`/`emit` arg stays untyped.** The parser cannot tell
> whether a bare string is a player, zone, counter, or text without the target's declared `FieldType`,
> so it keeps it as **text**, and the frozen trigger-matcher compares it **literally**. A trigger
> `where: { "player": "$you" }` therefore compares the event's seat id to the literal string `"$you"`
> and rarely fires. This is why several Everdell `player: $you` triggers are in the "rarely fired"
> list, and why the balance collectors **retype** `where` fields out-of-core before matching. Prefer a
> seat id or an unambiguous object form in a `where` where you need it to match reliably.

---

## 5. Abilities

An ability is behaviour attached to an entity definition, keyed on `"type"`. There are four types;
all four are built from the same effect vocabulary. An unknown type is
`structure.unknownAbilityType`.

| Type | Shape | When it runs |
| --- | --- | --- |
| **named** | `{"type":"named", "name": string, "effect": Effect}` | On demand, when another effect `invoke`s it by name (e.g. `onPlay`, `production`, `visit`). |
| **trigger** | `{"type":"trigger", "on": string, "where": EventFilter?, "if": Condition?, "effect": Effect}` | When a matching event fires **and** the carrier is in an **active** zone (below). |
| **costModifier** | `{"type":"costModifier", "id": string, "change": CostChange, "group": string?, "appliesTo": Target?, "require": Condition?, "price": Price?, "onUse": Effect?}` | During a `pay`/`canPay` for an entity it applies to ([§6](#6-the-cost-pipeline)). |
| **action** | `{"type":"action", "action": ActionDef}` | Grants a player action while the carrier is in an active zone (below). |

### Triggers

A trigger listens on an event `on` (an [engine or game event](#7-events)), optionally narrowed by a
`where` **payload match** and an `if` **condition**, and runs `effect` when both hold. Inside the
effect, `$event.<field>` names the event's payload; `$this` is the carrier.

```json
{ "type": "trigger", "on": "cardPlayed",
  "where": { "player": "$you", "card": { "where": { "type": "construction" } } },
  "if": { "gte": [ { "counter": "point", "of": "$this" }, 1 ] },
  "effect": { "op": "gain", "counter": "berry" } }
```

A `where` is a map from the event's field name to a match: a player/zone match, an **entity** match (a
selector the payload entity must satisfy — `{"card": {"where": {"type": "critter"}}}`), a number
match, or a literal. (Recall the bare-`$var` caveat in [§4.4](#44-conditions).)

### `rules` — game-level triggers

A `rules[]` entry is a **bare trigger with no `"type"` field** — the one shape difference from an
entity trigger. It fires regardless of any carrier (it has none), so it is always live.

```json
{ "rules": [
  { "on": "workerPlaced",
    "where": { "space": { "kind": "card" } },
    "if": { "not": { "samePlayer": [ "$event.player", { "zoneOwnerOf": "$event.space" } ] } },
    "effect": { "op": "gain", "to": { "player": { "zoneOwnerOf": "$event.space" } }, "counter": "point" } }
] }
```

> **Gotcha.** The design archive (doc 05) wrote `rules` entries with `"type": "trigger"`; the parser
> **rejects** that as a `structure.unknownProperty`. A `rules` entry's known keys are exactly `on`,
> `where`, `if`, `effect`.

### Active zones

Triggers, cost modifiers, and granted actions are **live only while their carrier sits in a zone
declared `"active": true`**. This registration is **derived, not stored** — the engine scans active
zones when an event fires or legal actions are listed; nothing in the definition "registers" an
ability. Put a card in an inactive zone (a hand, a deck, a discard) and its triggers are dormant; move
it to an active zone (a tableau like Everdell's `city`) and they wake. Declare `active: true` on every
zone whose entities' abilities should be live.

### Granted actions

An `action` ability grants a **player action** sourced from an entity rather than the top-level
`actions` list — the post-freeze action layer, built and proven on `games/grant/` (and used by
Everdell's Bridge). While the carrier is in an active zone, its granted action appears in
`LegalActions` for the eligible seat(s), alongside the top-level actions, enumerated and bound the
same way ([§8](#actions)). A granted action's `id` must not collide with a top-level action id.

```json
{ "bridge": { "kind": "card", "abilities": [
  { "type": "action", "action": {
    "id": "cross", "slot": "main",
    "effect": { "op": "gain", "counter": "points", "amount": 1, "to": "$you" } } } ] } }
```

### Cost modifiers

A `costModifier` alters a payment for entities it applies to. Its `change` is one of:

| Change | Shape | Effect |
| --- | --- | --- |
| **reduce** | `{"type":"reduce", "counters": {id:int}?, "any": int?}` | Subtract specific counters and/or `any` units of the payer's choice (floored at 0). |
| **substitute** | `{"type":"substitute", "group": string, "count": int?}` | Allow up to `count` units of one group counter to be paid with another in the group (`count` default 1). |
| **replace** | `{"type":"replace", "with": Cost}` | Replace the whole cost; a `replace` ignores other modifiers and the discount. |

`appliesTo` (a selector the paid-for entity must match), `require` (a condition), `group` (modifiers
in one group are mutually exclusive in a plan), `price` (what using the modifier costs — a `Charge`
list and/or give-ups), and `onUse` (an effect run on commit) tune it. Inside a modifier, `$this` is
the carrier, `$you` is the payer, `$card` is the entity being paid for.

```json
{ "type": "costModifier", "id": "crane", "group": "star",
  "appliesTo": { "where": { "type": "construction" } },
  "change": { "type": "reduce", "any": 3 },
  "price": { "giveUp": [ { "from": "$this", "to": "discard" } ] } }
```

---

## 6. The cost pipeline

A **Cost** is `{ "counters": {id:int}, "giveUp": GiveUp[] }` — counters to spend, and entities to give
up. A **GiveUp** is `{ "from": Target, "to": ZoneRef, "count": int?, "under": EntityRef? }` — give
`count` (default 1) distinct entities from `from` to the `to` zone (or **attach** them under `under`).
A cost lives on an entity's `cost` field, or inline on a `pay` op's `cost`.

```json
{ "cost": { "counters": { "twig": 3, "resin": 1 } } }
{ "cost": { "giveUp": [ { "from": { "zone": "hand:$you" }, "to": "discard" } ] } }
```

**Paying** is `{ "op": "pay", "for": entityRef, "payer": playerRef?, "discount": discount? }` (pay that
entity's `cost`) or `pay` with an inline `cost`. The op **plans one pick at a time, then commits
atomically** — choices first, then changes, so a failed plan changes nothing. `canPay` is the exact
yes/no test of whether a feasible plan exists, used in an action's `require` to gate legality
cheaply without running the payment.

```json
{ "id": "playCard", "slot": "main",
  "params": { "card": { "ref": "playable" } },
  "require": { "all": [ { "lt": [ { "counter": "moon", "of": "game" }, 6 ] }, { "canPay": "$card" } ] },
  "effect": { "op": "pay", "for": "$card" } }
```

**Which modifiers apply:** every `costModifier` on an entity in an **active** zone the payer controls
(in zone-definition, then zone, then ability order), plus every modifier on the paid-for entity's own
definition. A modifier is available when its `appliesTo` matches, `require` holds, and its `price` can
be met.

**A plan** is a set of modifiers (at most one per `group`, at most one `replace`), a counter vector
the payer can afford, and one distinct entity per give-up slot. The payer plans in three stages
(modifiers → counter vector → give-ups), each a logged pick; a forced pick is auto-taken. On commit,
in order: each modifier's price charges, the give-ups, the payer's vector, then each modifier's
`onUse`. A **Discount** on the `pay`/`canPay` (`{"any": expr, "counters": {id:expr}, "group": string}`)
is a context reduction applied the same way. The full solver and feasibility rules are in
[02-play.md](02-play.md); for authoring, the contract is: declare the `cost`, declare modifiers as
abilities, gate with `canPay`, and the engine finds a legal payment or reports none.

---

## 7. Events

Events are the trigger bus. There are **two tiers**.

### Engine events (fixed)

Sixteen events the engine itself emits from primitive ops and the loop. Their names and payloads are
fixed — you **listen** for them (in a trigger/rule `on`), you never declare or raise them. A `?` marks
a field that may be absent.

| Event | Payload | Emitted by |
| --- | --- | --- |
| `counterChanged` | `player?` \| `entity?`, `counter`, `delta`, `value` | `gain`/`lose`/`set`/`transfer`/`pay` (neither holder field = game scope) |
| `entityMoved` | `entity`, `from`, `to` | `move`, `refill`, `pay` |
| `entityAttached` | `entity`, `host`, `from`, `to` | `attach`, `pay` |
| `abilityInvoked` | `entity`, `ability`, `player?` | `invoke` |
| `zoneShuffled` | `zone` | `shuffle` |
| `revealed` | `entities`, `player?` *(absent = every seat)* | `reveal` |
| `rolled` | `sides`, `value` | `roll` |
| `actionTaken` | `player`, `action` | every applied action |
| `turnBegan` / `turnEnded` | `player` | the turn loop |
| `phaseBegan` / `phaseEnded` | `phase` | the phase loop |
| `gameStarted` / `gameEnded` | *(none)* | game start / end |
| `choiceForced` | `player`, `pick` | any auto-taken choice pick |
| `fizzled` | `op`, `reason` | any fizzling op |

> **Gotcha — `turnSkipped`.** The engine also emits a `turnSkipped` (`{player}`) event when a seat has
> no legal action under `onNoAction: "skip"`, and the design archive lists it as an engine event — but
> `turnSkipped` is **not** in the validator's recognized-event set, so a trigger `on: "turnSkipped"`
> is flagged `references.undeclaredTriggerEvent`. Declare it as a game event (below) to listen for it
> without a validation error, or avoid it.

### Game-declared events

A game declares its own events in the `events` section — each a name mapped to a typed **payload
schema**. A declared event must exist to be `emit`ted or listened for, and `emit`'s `with` fields are
resolved against the declared `FieldType` of each field.

```json
{ "events": {
  "cardPlayed":    { "fields": { "player": "player", "card": "entity", "from": "zone" } },
  "workerPlaced":  { "fields": { "player": "player", "space": "entity" } },
  "eventAchieved": { "fields": { "player": "player", "tile": "entity" } }
} }
```

A field's type is one of `player`, `entity`, `zone`, `counter`, `number`, `text`. You raise the event
with `emit` and listen with a trigger/rule `on`:

```json
{ "op": "emit", "event": "cardPlayed", "with": { "player": "$you", "card": "$card", "from": "$src" } }
```

`Validate` checks that an `emit`'s event is declared (`references.unknownEvent`) and that a trigger's
`on` is an engine or declared event (`references.undeclaredTriggerEvent`); it does **not** check that
`with` supplies the right fields.

---

## 8. Flow, setup, scoring

### Flow

`flow` is `{ "start": phaseId, "phases": PhaseDef[], "endWhen": Condition[] }`. The game begins in
`start`; `flow.endWhen` (any condition true) ends the whole game. A **phase** is:

| Field | Type | Meaning |
| --- | --- | --- |
| `id` | string (required) | Phase name. |
| `onEnter` | Effect[] | Run on entering (setup draws, refreshes — **may contain choices**). |
| `turns` | TurnsDef? | The turn loop for this phase (omit for a one-shot phase of just `onEnter`/`onExit`). |
| `endWhen` | Condition? | End this phase when it holds. |
| `onExit` | Effect[] | Run on leaving (cleanup, scoring-adjacent effects). |
| `next` | string? | The phase to continue to; omit to end the game when this phase ends. |

A **TurnsDef** is `{ "first": PlayerRef, "order": "alternate"?, "onNoAction": "skip" | "endPhase"? }`
— who acts first, the rotation (`alternate`), and what happens when the active seat has no legal
action (`skip` the seat, default, or `endPhase`).

Two end-of-game patterns, both real: a **flow-level `endWhen`** (Nim: end when `pile == 0`, one phase,
no `next`), or **chained phases** where each `endWhen` + `next` leads on and the **last phase has no
`next`** (Everdell: winter → spring → summer → autumn, game over when autumn ends).

```json
{ "flow": { "start": "winter", "phases": [
  { "id": "winter",
    "onEnter": [ { "op": "call", "procedure": "draw", "as": "hare", "args": { "n": 1 } } ],
    "turns": { "first": "hare" },
    "endWhen": { "eq": [ { "add": [ { "counter": "sun", "of": "game" }, { "counter": "moon", "of": "game" } ] }, 12 ] },
    "onExit": [ { "op": "call", "procedure": "seasonCleanup" } ],
    "next": "spring" }
] } }
```

#### Actions

`actions[]` are the top-level moves a seat may take. An **ActionDef** is:

| Field | Type | Meaning |
| --- | --- | --- |
| `id` | string (required) | Action name (the `GameAction.Type`). |
| `slot` | `main` \| `free` | `main` is the turn's main action; `free` is a free interrupt (default `main`). |
| `params` | map of name→Target | **Candidate-binding** params: each maps a name to a selector of candidates; `LegalActions` enumerates one legal action per combination. |
| `require` | Condition? | Legality gate, evaluated against each candidate binding. |
| `effect` | Effect | What the action does; params are bound as `$<name>`. |

Per-param candidate binding means two playable cards are two distinct legal actions. A later param's
selector may reference an earlier one and the candidate as `$it`:

```json
{ "id": "pair", "slot": "main",
  "params": {
    "first":  { "zone": "board" },
    "second": { "zone": "board",
                "if": { "not": { "eq": [ { "prop": "value", "of": "$it" }, { "prop": "value", "of": "$first" } ] } } } },
  "effect": { "op": "gain", "counter": "points", "amount": 1, "to": "$you" } }
```

### Setup

`setup` is `{ "components": ComponentDef[], "steps": Effect[] }`. **Components** create the fixed
entity pool; **steps** run once during `NewGame`.

A **ComponentDef** creates `count` entities in a `zone` (one per seat if `perSeat`), either from a
named `def` (an entity id) or by `kind` (+ optional `where` prop filter to pick which defs):

```json
{ "setup": {
  "components": [
    { "def": "spotA", "zone": "board", "count": 1 },
    { "zone": "pool", "kind": "gem", "count": 2 }
  ],
  "steps": [ { "op": "shuffle", "zone": "pool" } ]
} }
```

| Field | Type | Meaning |
| --- | --- | --- |
| `zone` | string (required) | Destination zone. |
| `def` | string? | Create copies of this entity id. |
| `kind` | string? | …or create from entities of this kind. |
| `where` | map of prop→value? | Narrow `kind` by props. |
| `count` | int (default 1) | How many. |
| `perSeat` | bool (default false) | Create the set once per seat (into `zone:<seat>`). |

> **Rule — setup steps must not pause on a choice.** `setup.steps` run during `NewGame`, which
> produces the opening state in one pass; a choice there has no one to ask. Put any opening effect that
> asks a player in the **start phase's `onEnter`** instead, which runs inside the normal loop and can
> pause. `onEnter` may contain choices; `setup.steps` may not.

### Scoring

`scoring` is `{ "lines": ScoreLine[], "tiebreakers": Expr[], "winner": "highest" | "lowest" }`. Each
**line** is `{ "id": string, "value": Expr }`, evaluated per seat (with `$you` = that seat); a seat's
total is the sum of its lines. `winner` is `highest` (default) or `lowest`. `tiebreakers` are
expressions compared in order when totals tie.

```json
{ "scoring": {
  "lines": [
    { "id": "cards",  "value": { "sum": { "zone": "city:$you" }, "each": { "prop": "points", "of": "$it" } } },
    { "id": "tokens", "value": { "counter": "point", "of": "$you" } }
  ],
  "tiebreakers": [ { "count": { "zone": "achieved:$you" } }, { "counterSum": "resource", "of": "$you" } ]
} }
```

---

## 9. Checks

`checks` carries three independent lists, each serving a different stage of the toolchain.

```json
{ "checks": {
  "expect":     [ { "id": "deckSize", "value": { "count": { "zone": "deck" } }, "equals": 80 } ],
  "invariants": [ { "id": "cardsConserved", "holds": { "eq": [ { "count": { "kind": "card" } }, 80 ] } } ],
  "metrics":    [ { "id": "cardsPlayed", "kind": "event", "on": "cardPlayed" } ]
} }
```

### `expect` — static deck-math assertions

Each is `{ "id": string, "value": Expr, "equals": int }` — an assertion about counts in the
fresh-from-setup components (deck size, colour distribution, tile counts).

> **Gotcha — `expect` is parsed but never evaluated.** The `Expectation` type round-trips, but
> **nothing** in `Validate`, `Load`, or the engine evaluates it (confirmed as-built). It is documented
> intent, not an enforced check. Conservation is instead enforced **dynamically** by the fuzz
> conservation invariant and by author `invariants`. Do not rely on `expect` to catch a miscount —
> write the same assertion as an `invariant`. ([Doc 04](04-testing.md) covers where `expect`
> evaluation would live.)

### `invariants` — dynamic fuzz checks

Each is `{ "id": string, "holds": Condition }` — a condition that must hold after **every** action.
The fuzz harness ([04-testing.md](04-testing.md)) evaluates them across thousands of games;
`ScenarioRunner` also uses the card language for per-card expectations. This is where conservation and
non-negativity belong (Collect's `gemsConserved`, Everdell's `cardsConserved`).

### `metrics` — balance measurements

Each is a declared balance **metric** measured per game by `BalanceLab` ([04-testing.md](04-testing.md)).
A metric is `{ "id", "kind", "per"?, … }` with **kind-specific** keys:

| `kind` | Keys | Measures |
| --- | --- | --- |
| `event` | `on` (event), `where`? (EventFilter) | Count of matching emissions of `on`. |
| `tally` | `value` Expr, `reduce`? (`sum`\|`max`\|`min`\|`last`, default `sum`) | Per-step `value` folded with `reduce`. |
| `gauge` | `value` Expr, `reduce`? (default `last`) | `value` evaluated once at game end. |

`per` is `game` (default, one value) or `seat` (one per seat, id suffixed `:<seat>`, `$you` = the
seat). A cross-kind key (e.g. `on` on a gauge) is a `structure.unknownProperty`.

```json
{ "metrics": [
  { "id": "cardsPlayedBySeat", "kind": "event", "on": "cardPlayed", "where": { "player": "$you" }, "per": "seat" },
  { "id": "finalCitySize",     "kind": "gauge", "per": "seat", "value": { "count": { "zone": "city:$you" } } }
] }
```

---

## 10. Validation

`DefinitionJson.Validate(def)` (also `GameEngine.Validate`) is the **semantic** pass; it returns a
`ValidationReport` of `Diagnostic`s and is pure — an editor runs it with **no runtime reference**. A
definition that does not validate cannot be loaded. Structural problems (bad JSON, unknown op/section,
mistyped or unknown field) surface earlier, in the **parse report** from
`ReadDefinition(Folder)`; `ValidateFiles(map)` runs both and returns the parse diagnostics first, then
the semantic ones.

### What `Validate` checks today

| Check | Catches | Code(s) |
| --- | --- | --- |
| **Identity** | Duplicate ids in `counters` / `zones` / `actions` (and duplicate map keys, at merge) | `identity.duplicateId` |
| **Numbers** | Counter `min` > `max`; `start` outside `[min,max]` | `numbers.minAboveMax`, `numbers.startOutOfBounds` |
| **Counter groups** | A group naming an undeclared counter | `references.unknownCounter` |
| **Flow** | `start` not a declared phase; a `next` going nowhere | `flow.missingStartPhase`, `flow.nextGoesNowhere` |
| **Procedures** | A procedure that calls itself directly or transitively | `procedures.recursion` |
| **Archetypes** | A cycle in `extends`; an undeclared parent | `flow.archetypeCycle`, `references.unknownArchetype` |
| **Effect references** | `call` to an undeclared procedure; `emit` of an undeclared event; a trigger/rule `on` that is neither engine nor declared event | `references.unknownProcedure`, `references.unknownEvent`, `references.undeclaredTriggerEvent` |
| **Metrics** | An event metric's `on` undeclared; a `where` field not on the event; a tally/gauge `value` counter / counter-group that does not exist | `references.undeclaredMetricEvent`, `references.unknownEventField`, `references.unknownCounter`, `references.unknownCounterGroup` |

The effect-reference walk covers every effect-bearing site: entity abilities (named / trigger /
costModifier `onUse` / granted action), top-level `actions`, `procedures`, flow `onEnter`/`onExit`,
`setup.steps`, and `rules`.

### What `Validate` does **not** check (design-doc checks not implemented)

The authoring UI/agent must not assume these are caught:

- **Scope** — a counter used on a holder its scope forbids, or a slot/table-row index out of bounds,
  is **not** statically caught (it fizzles at run time).
- **Deck math** — `checks.expect` is **never evaluated** (see [§9](#9-checks)).
- **Likely-typo warnings** — no Warning-severity checks exist; every diagnostic is an Error.
- **`invoke` ability names** — the target entity is generally not statically known, so an `invoke` of
  a missing ability is not reference-checked (it fizzles at run time).
- **Most references inside effects** — counter refs in `gain`/`lose`/`set`/`transfer`, zone refs,
  selector refs, entity defs, action `params`, and `value`/`where` references beyond the metric
  counter checks are **not** walked. The reference checks above are a representative slice, not total.

### Diagnostic paths

Every `Diagnostic` has a `Path`: a slash-separated **id/index path** to the offending element,
mirroring the JSON structure. Examples:

```text
counters/pile                                  numbers.startOutOfBounds
entities/crane/abilities/0/onUse/steps/1       (effect node path)
flow/phases/2/next                             flow.nextGoesNowhere
checks/metrics/0/value/add/0/counter           references.unknownCounter
actions/1/effect/steps/0                       (effect node path)
```

Array sections index by position (`actions/1`), map sections by key (`entities/crane`), effect trees
by op path (`.../steps/1`, `.../then`, `.../options/0/effect`). A raw JSON **parse** error additionally
carries `File`, `Line`, and `Column` (`structure.parseError`). A report `IsValid` iff it has no
`Error`-severity diagnostic.

---

## 11. Schema export

`DefinitionJson.ExportSchema()` returns a JSON Schema (draft 2020-12) for the format, generated from
`OpCatalog` so the op list has one source. It is meant for editor tooling (VS Code completion and
inline errors on hand-edited files).

**What it covers:** the top-level object with every section typed and described, `game`/`flow`/`scoring`
marked **required**, and a single generic `effect` `$def` whose only constraint is `op` ∈ the
`OpCatalog` name enum.

**What it does not:** it does **not** model each op's field shapes, nor the selector / expression /
condition / reference unions. It validates "is this a known section, is this a known op", not "are this
op's fields correct".

> **For a tool-builder:** rely on **`OpCatalog`** (via the `TabletopEngine.Definitions` assembly), not
> `ExportSchema()`, for exact op names, field reference kinds, and bind markers. `OpCatalog.All` is the
> enumerable source the parser, validator, and exporter themselves read; it is the authoritative list
> of the 25 ops and their catalogued reference fields. Use `ExportSchema()` for a lightweight
> editor hint, and the parser's diagnostics (the parse report) for real structural validation.

`HashDefinition(def)` gives a stable identity: the lowercase-hex SHA-256 of the canonical (unindented)
bundle bytes. Two definitions hash equal iff they serialize to identical canonical JSON.

---

## 12. A complete minimal game

**Nim** (`games/nim/`) is the smallest full game — the base loop with nothing else. Two seats remove
1–3 from a shared pile of 15; taking the last wins. Five files, annotated.

`game.json` — identity and seats (no entity kinds, so `kinds` is empty):

```json
{ "game": { "id": "nim", "name": "Nim", "version": "1.0.0", "schema": 1, "seats": ["a", "b"], "kinds": [] } }
```

`counters.json` — a shared pile starting at 15, and a per-seat win flag:

```json
{ "counters": [
  { "id": "pile", "scope": "game", "start": 15 },
  { "id": "wins", "scope": "player" }
] }
```

`flow.json` — one phase, `a` first; the whole game ends the moment `pile` hits 0 (a flow-level
`endWhen`, no `next`):

```json
{ "flow": {
  "start": "play",
  "endWhen": [ { "eq": [ { "counter": "pile", "of": "game" }, 0 ] } ],
  "phases": [ { "id": "play", "turns": { "first": "a" } } ]
} }
```

`actions.json` — the one move: pick `n` in `1..min(3, pile)`, subtract it, and if that emptied the
pile, score the win:

```json
{ "actions": [
  { "id": "take", "slot": "main",
    "effect": { "op": "seq", "steps": [
      { "op": "chooseNumber", "min": 1, "max": { "min": [3, { "counter": "pile", "of": "game" }] }, "bind": "n" },
      { "op": "lose", "from": "game", "counter": "pile", "amount": { "var": "n" } },
      { "op": "if", "cond": { "eq": [ { "counter": "pile", "of": "game" }, 0 ] },
        "then": { "op": "gain", "counter": "wins" } }
    ] } }
] }
```

`scoring.json` — one line, `wins` for `$you`; `winner` defaults to `highest`:

```json
{ "scoring": { "lines": [ { "id": "wins", "value": { "counter": "wins", "of": "$you" } } ] } }
```

That is a complete, loadable, fuzz-clean game. `games/collect/` is a slightly richer single-file
example (zones, entities, `chooseEntity`, `may`, `chooseBranch`, setup components, `sum`/`prop`
scoring, an `invariant`). For the **full reference** — archetypes, procedures, triggers, cost
modifiers, granted actions, multi-phase flow, events, tiebreakers, and all three `checks` lists in a
real competitive game — read **`games/everdell-duo/`** (every file), and **`games/harmonies/`** for
the spatial selector (`spread`/`components`/`diameter`/`pattern`) over a `tables` adjacency.

---

## Known gaps / caveats

- **`checks.expect` is inert.** It parses and round-trips but is never evaluated by `Validate`,
  `Load`, or the engine. Enforce deck math with an `invariant` and the fuzz conservation check
  instead. ([04-testing.md](04-testing.md).)
- **Validation is a representative slice, not total.** Scope, slot/table bounds, `invoke` ability
  names, and most in-effect references (counters, zones, selectors, action params) are **not**
  checked; there are no Warning-severity checks. See [§10](#10-validation).
- **A bare `$var` in a payload `where` or a `call`/`emit` arg is kept as text and matched literally**,
  so some `player: $you` triggers rarely fire; the balance collectors retype out-of-core. See the
  caveat in [§4.4](#44-conditions).
- **`$this` does not resolve as a `Target`.** A `giveUp { "from": "$this" }` price resolves empty (a
  silently free discount) — a known latent Everdell bug, left unfixed to preserve the golden master.
  `$it`-as-Target **was** fixed. See [§4.1](#41-references).
- **`turnSkipped` is emitted but not a recognized trigger event** — a trigger on it fails validation
  as `references.undeclaredTriggerEvent`. See [§7](#engine-events-fixed).
- **A stray `.json` in the game folder breaks `validate`** — the loader parses every file as a
  definition. Keep records/reports elsewhere. See [§1](#1-the-file-set).
- **`ExportSchema()` is shallow** — section + op-name level only; it does not model op field shapes or
  the selector/expr/condition unions. Rely on `OpCatalog`. See [§11](#11-schema-export).
- This doc covers **authoring** only. Running the action/decision loop is [02-play.md](02-play.md);
  fuzz, scenarios, and balance are [04-testing.md](04-testing.md); the exact record shapes are
  [01-api.md](01-api.md).
- Everything is as-built in this checkout (branch `docs/engine-reference`), including the gated
  post-freeze vocabulary changes in [`vocabulary-changes.md`](../vocabulary-changes.md) (action layer;
  `$it` as Target; `components` / `diameter` / `pattern`).

## Source files

Verified against:

- `src/TabletopEngine.Definitions/OpCatalog.cs` (the 25 ops, groups, emits, reference fields — the op
  reference is built from this)
- `src/TabletopEngine.Definitions/{GameDefinition,Effects,Abilities,Costs,Conditions,Expressions,Selectors,References,EventFilters,Diagnostics}.cs`
  (every definition / vocabulary / argument record)
- `src/TabletopEngine.Definitions/Json/{DefinitionReader,DefinitionSectionsJson,EffectJson,VocabularyJson,AbilityJson,JsonReading,DefinitionWriter,SchemaExporter}.cs`
  (what JSON is actually accepted, the merge model, the writers, schema export)
- `src/TabletopEngine.Definitions/DefinitionValidator.cs` (what `Validate` checks; the engine-event list)
- `src/TabletopEngine.Definitions/DefinitionJson.cs` (the public facade)
- `src/TabletopEngine.Core/Engine/Machine.cs` (the emitted engine events and their payload fields)
- `games/nim/` (the minimal worked example, in full), `games/collect/`, `games/grant/` (choice
  vocabulary, granted actions + per-param binding)
- `games/everdell-duo/` (the full reference — `game`, `counters`, `events`, `archetypes`,
  `procedures`, `actions`+`rules`, `flow`, `scoring`+`checks`, `cards/`), `games/harmonies/`
  (`zones.json` tables + the `spread`/`components`/`diameter`/`pattern` scoring)
- `docs/build-log.md` (full — the as-built deviations and gaps), `docs/vocabulary-changes.md`
  (post-freeze changes)
- Design archive (background, superseded where it differs): `docs/engine-design/02-types.md`,
  `03-op-reference.md`, `04-definition-schema.md`, `05-everdell-duo-definition.md`,
  `09-spatial-extension.md`
