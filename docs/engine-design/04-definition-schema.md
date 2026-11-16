# Definition schema

The exact JSON shape of each definition-file kind, with required and optional fields.

## Files and merging

A definition on disk is a folder of JSON files. Each file is one JSON object whose keys are top-level sections. The loader reads every `.json` file under the folder in ordinal path order and merges them into one `GameDefinition`.

| Section | JSON type | Required | Merge rule |
| --- | --- | --- | --- |
| `game` | object | Yes | One file only |
| `limits` | object | No | One file only |
| `counters` | array | No | Concatenate |
| `counterGroups` | map | No | Merge by key |
| `zones` | array | No | Concatenate |
| `tables` | map | No | Merge by key |
| `selectors` | map | No | Merge by key |
| `archetypes` | map | No | Merge by key |
| `entities` | map | No | Merge by key |
| `events` | map | No | Merge by key |
| `procedures` | map | No | Merge by key |
| `actions` | array | No | Concatenate |
| `rules` | array | No | Concatenate |
| `flow` | object | Yes | One file only |
| `setup` | object | No | One file only |
| `scoring` | object | Yes | One file only |
| `checks` | object | No | One file only |

- The same key in two files, or a one-file section in two files, is an error.
- File and folder names carry no meaning. The layout shown in the Design tab is a convention.
- A bundle is the same object in a single file. `WriteDefinition` produces it, and its bytes are what `HashDefinition` hashes.
- Definition files may use `//` comments and trailing commas. Unknown keys are errors everywhere.

The smallest complete definition, used as the first test fixture:

```json
{
  "game": { "id": "nim", "name": "Nim", "version": "1.0.0", "schema": 1, "seats": ["a", "b"], "kinds": [] },
  "counters": [
    { "id": "pile", "scope": "game", "start": 15 },
    { "id": "wins", "scope": "player" } ],
  "actions": [
    { "id": "take", "slot": "main",
      "effect": { "op": "seq", "steps": [
        { "op": "chooseNumber", "min": 1, "max": { "min": [3, { "counter": "pile", "of": "game" }] }, "bind": "n" },
        { "op": "lose", "from": "game", "counter": "pile", "amount": { "var": "n" } },
        { "op": "if", "cond": { "eq": [{ "counter": "pile", "of": "game" }, 0] },
          "then": { "op": "gain", "counter": "wins" } } ] } } ],
  "flow": {
    "start": "play",
    "endWhen": [ { "eq": [{ "counter": "pile", "of": "game" }, 0] } ],
    "phases": [ { "id": "play", "turns": { "first": "a" } } ] },
  "scoring": { "lines": [ { "id": "wins", "value": { "counter": "wins", "of": "$you" } } ] }
}
```

## game, limits, counters, zones, tables, selectors

### game

| Field | Type | Required | Notes |
| --- | --- | --- | --- |
| `id` | string | Yes | Letters, digits and hyphens |
| `name` | string | Yes |  |
| `version` | string | Yes | The author's version of this game |
| `schema` | integer | Yes | Must be 1 |
| `seats` | string[] | Yes | Seat ids in turn order; at least one |
| `kinds` | string[] | Yes | Entity kinds in use; may be empty |

### limits

| Field | Type | Default |
| --- | --- | --- |
| `maxStepsPerAction` | integer | 10000 |
| `maxTriggersPerAction` | integer | 256 |
| `maxStackDepth` | integer | 64 |
| `maxActionsPerGame` | integer | 5000 |

### counters (array)

| Field | Type | Required | Default | Notes |
| --- | --- | --- | --- | --- |
| `id` | string | Yes |  |  |
| `scope` | one-or-many of `player`, `entity`, `game` | Yes |  | Where the counter may live |
| `min` | integer | No | 0 |  |
| `max` | integer | No | none |  |
| `start` | integer | No | 0 | Initial value in player and game scope |
| `visibility` | `public`, `owner`, `hidden` | No | `public` |  |

`counterGroups` is a map from a group id to a list of counter ids.

### zones (array)

| Field | Type | Required | Default | Notes |
| --- | --- | --- | --- | --- |
| `id` | string | Yes |  | No colon |
| `per` | `shared`, `player` | No | `shared` | `player` makes one zone per seat, named `<id>:<seat>` |
| `layout` | `stack`, `list`, `slots` | No | `list` |  |
| `slots` | integer | With `slots` layout |  | Number of positions |
| `visibility` | `public`, `owner`, `hidden` | No | `public` | `owner` needs `per: player` |
| `active` | boolean | No | false | Triggers, cost modifiers and granted actions are live here |
| `reset` | array of `counters`, `host` | No | empty | Applied to an entity as it enters |

### tables and selectors

`tables` is a map from a table id to an array of rows. Each row is an array of integers. `{ "table": id, "at": expr }` reads one row.

`selectors` is a map from a name to a selector. Anywhere a selector is expected, `{ "ref": name }` uses it, and further keys narrow it.

### Selector object

| Key | Type | Notes |
| --- | --- | --- |
| `ref` | string | A named selector to start from |
| `anyOf` | array of selector or variable | Union to start from |
| `zone` | one-or-many zone reference | `"city:*"` means that zone for every seat |
| `kind` | one-or-many string |  |
| `where` | map of prop to match | `"green"`, `3`, `["a","b"]`, `{"sameAs": ref}`, `{"not": value}` |
| `owner` | player reference |  |
| `has` | string | A named ability the entity carries and is not already resolving |
| `hostedBy` | entity reference |  |
| `hosting` | selector |  |
| `slotIn` | `{ "table": id, "at": expr }` |  |
| `counter` | map of counter id to integer match | `{ "occupied": { "gte": 1 } }` |
| `not` | one-or-many entity reference |  |
| `if` | condition | `$it` is the candidate |
| `top` | expression | Keep the first N |

All keys are optional. A selector may also be written as a bare variable string, such as `"$drawn"`, wherever a set of entities is expected.

## Entities, archetypes, abilities, costs

`entities` and `archetypes` are maps from an id to the same object shape. An archetype is a partial entity that others pull in with `extends`.

| Field | Type | Required | Notes |
| --- | --- | --- | --- |
| `kind` | string | On entities, after merging | One of `game.kinds` |
| `extends` | string[] | No | Archetype ids, merged left to right |
| `props` | map of string to string or integer | No | Read by selectors, expressions and scoring |
| `cost` | Cost | No | Used by `pay` with `for` |
| `abilities` | Ability[] | No |  |
| `values` | map of string to expression | No | Named numbers, read with `{ "value": name, "of": ref }` |
| `conditions` | map of string to condition | No | Named tests, read with `{ "holds": name, "of": ref }` |

### Ability, by `type`

| `type` | Fields | Notes |
| --- | --- | --- |
| `named` | `name`, `effect` (both required) | Run with `invoke`. Names are free; a game's procedures give them meaning. |
| `trigger` | `on`, `effect` (required); `where`, `if` | `on` is an engine event or a declared game event. `where` maps payload fields to matches. `if` is a condition with `$event.*` bound. |
| `costModifier` | `id`, `change` (required); `group`, `appliesTo`, `require`, `price`, `onUse` | See `pay` in the Op reference. |
| `action` | `action` (required): an action object | Offered to the entity's controller while the entity is in an active zone. `$this` is the entity. |

A `where` entry is written according to the field's type: a player reference for a player field, a selector or entity reference for an entity field, a zone reference for a zone field, a string for counter and text fields, and an integer or `{ "gte": n }` for a number field.

### Cost, Price and change

| Object | Field | Type | Required | Default |
| --- | --- | --- | --- | --- |
| Cost | `counters` | map of counter id to integer | No | empty |
| Cost | `giveUp` | GiveUp[] | No | empty |
| GiveUp | `from` | selector or entity reference | Yes |  |
| GiveUp | `to` | zone reference | Yes |  |
| GiveUp | `count` | integer | No | 1 |
| GiveUp | `under` | entity reference | No | none |
| Price | `counters` | array of `{ from, counter, amount }` | No | empty; `amount` defaults to 1 |
| Price | `giveUp` | GiveUp[] | No | empty |
| change `reduce` | `counters` map, `any` integer |  | No | empty, 0 |
| change `substitute` | `group` string, `count` integer |  | `group` | `count` 1 |
| change `replace` | `with` Cost |  | Yes |  |

The design tab's early examples wrote a cost as a bare map and a modifier's price as an `activation` effect. This shape replaces both, because the payment solver has to be able to reason about every part.

```json
{ "entities": {
    "crane": {
      "kind": "card", "extends": ["construction", "governance"],
      "cost": { "giveUp": [ { "from": { "zone": "hand:$you" }, "to": "discard" } ] },
      "abilities": [
        { "type": "costModifier", "id": "crane", "group": "star",
          "appliesTo": { "where": { "type": "construction" } },
          "change": { "type": "reduce", "any": 3 },
          "price": { "giveUp": [ { "from": "$this", "to": "discard" } ] } } ] },
    "courthouse": {
      "kind": "card", "extends": ["construction", "governance"],
      "abilities": [
        { "type": "named", "name": "onPlay",
          "effect": { "op": "gain", "to": "$this", "counter": "point", "amount": 3 } },
        { "type": "costModifier", "id": "courthouse",
          "require": { "gte": [ { "counter": "point", "of": "$this" }, 1 ] },
          "change": { "type": "reduce", "any": 1 },
          "price": { "counters": [ { "from": "$this", "counter": "point" } ] } } ] } } }
```

## Events, procedures, actions, rules

### events (map)

Each entry declares one game event and its payload: `{ "fields": { name: type } }`. The types are `player`, `entity`, `zone`, `counter`, `number` and `text`. Engine event names are reserved.

### procedures (map)

| Field | Type | Required | Notes |
| --- | --- | --- | --- |
| `params` | array of `{ name, kind, optional }` | No | `kind` is one of the six types. `entity` means a list. |
| `effect` | Effect | Yes |  |

A `call` passes each argument as the bare value for its declared kind: an expression for `number`, a player reference for `player`, a selector or variable for `entity`, and so on. An omitted optional `number` is 0, and an omitted optional `entity` is the empty list. Procedures may call procedures, but never recursively.

### actions (array)

| Field | Type | Required | Notes |
| --- | --- | --- | --- |
| `id` | string | Yes | Becomes the action's `type` |
| `slot` | `main`, `free` | Yes | One `main` action per turn. A `free` action does not end the turn. |
| `params` | map of name to selector | No | One entity is bound per param. Params bind in name order, and a later one may refer to an earlier one. |
| `require` | Condition | No | Evaluated with the params bound and `$you` set to the actor |
| `effect` | Effect | Yes |  |

A legal action is one binding of every param for which `require` holds. Legality reads only `params` and `require`.

### rules (array)

Each entry is a `trigger` ability with no carrier. `$this` and `$you` are unbound in a rule, so its effect names players through `$event.*`.

### Effect objects

Every effect is `{ "op": name, ...fields }`. Field names are the camelCase record properties in the Types tab, and their meaning is in the Op reference. `"op"` may appear anywhere in the object.

## Flow, setup, scoring, checks

### flow

| Field | Type | Required | Notes |
| --- | --- | --- | --- |
| `start` | string | Yes | Id of the first phase |
| `phases` | Phase[] | Yes |  |
| `endWhen` | Condition[] | No | The game ends as soon as any of these holds while the machine is idle |

### Phase

| Field | Type | Required | Notes |
| --- | --- | --- | --- |
| `id` | string | Yes |  |
| `onEnter` | Effect[] | No | Run in order, with no acting player |
| `turns` | `{ first, order, onNoAction }` | No | Omit for a phase with no player turns |
| `endWhen` | Condition | No | Checked after `onEnter` and after each turn |
| `onExit` | Effect[] | No |  |
| `next` | string | No | Omit to end the game after this phase |

In `turns`, `first` is a required player reference. `order` is `alternate`, the default and only value: seat order, wrapping, starting at `first`. `onNoAction` is `skip` (default) or `endPhase`.

A phase with turns and no `endWhen` ends only through `flow.endWhen`, or when every seat is skipped in a row.

### setup

| Field | Type | Required | Notes |
| --- | --- | --- | --- |
| `components` | Component[] | No | Entities are created in this order and numbered from `e1` |
| `steps` | Effect[] | No | Run once, in order, before the first phase is entered. May not contain a choice, a may or a pay |

### Component

| Field | Type | Required | Notes |
| --- | --- | --- | --- |
| `zone` | string | Yes | A shared zone id, a concrete per-player zone such as `workers:hare`, or a bare per-player id with `perSeat` |
| `def` | string | One of `def` or `kind` | A single entity definition |
| `kind` | string | One of `def` or `kind` | Every definition of that kind, in id order |
| `where` | map of prop to value | No | Narrows `kind` |
| `count` | integer | No | Copies of each definition; default 1 |
| `perSeat` | boolean | No | Repeat for every seat, each copy owned by its seat; default false |

Entities enter a Stack or List zone in creation order, and a Slots zone at the lowest empty slot.

### scoring

| Field | Type | Required | Notes |
| --- | --- | --- | --- |
| `lines` | array of `{ id, value }` | Yes | Each `value` is evaluated per seat with `$you` set to that seat |
| `tiebreakers` | Expression[] | No | Compared in order when totals tie |
| `winner` | `highest`, `lowest` | No | Default `highest` |

Scoring is evaluation only. Anything that changes state at the end of the game belongs in the last phase's `onExit`.

### checks

| Field | Type | Notes |
| --- | --- | --- |
| `expect` | array of `{ id, value, equals }` | Static. `value` is evaluated on the freshly created components, before any setup step. A mismatch is a validation error. |
| `invariants` | array of `{ id, holds }` | Dynamic. The simulator checks each one after every action. |
