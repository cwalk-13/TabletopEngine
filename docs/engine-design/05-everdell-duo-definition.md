# Everdell Duo definition

The competitive game written in the engine's own vocabulary. Nothing here is engine code; it is the content of `games/everdell-duo/`.

## Sources and what is missing

Every card effect below was read from the card index PDF. Board spaces, River tiles, season steps and the Event tiles that appear in photos come from the index and the rulebook. Nothing was filled in from memory or from the base game.

| Component | Source | Status |
| --- | --- | --- |
| Effects of all 80 cards (40 Constructions, 40 Critters) | Card index text | Complete |
| Card colours | Inferred from each effect's wording | Complete. The inferred split is 12 green and 7 each of tan, red, blue and purple, for Constructions and again for Critters, which matches the box contents exactly. |
| Card costs and printed points | Printed on the cards | **8 of 80 legible:** Mine, Spelunker, Trail Guide, Air Balloon, Monk, Conductor, Harvester, Fool |
| Which cards carry the star icon | Printed on the cards | **1 legible:** Trail Guide |
| 4 Farm spaces | Card index | Complete |
| 6 Event space rewards | Rulebook setup photo | Read as twig, resin, pebble, berry, draw from the deck, pick from the Meadow. The sixth is partly covered in the photo. |
| River tiles (20) | Card index | The 8 special kinds are complete. How many copies of each, and what each plain "gain what is shown" tile gives, is not stated. |
| Event tiles (32) | Rulebook photos | **4 legible:** Faire, Tourism, Farshore Treaty, Journey. 5 more are partly legible in the setup photo. 23 are not shown. |
| Season tiles | Rulebook | Complete |

### What I need from you

1. **Cost and printed points for the other 72 cards.** A photo of the cards laid out, or a typed list, is enough.
2. **Which cards show the star icon.** It decides which discounts cannot be combined.
3. **All 32 Event tiles:** name, set letter, points and requirement.
4. **River tiles:** how many of each kind, and what each plain tile gives.
5. **A check of two readings:** the sixth Event space reward, and the colours.

The five partly legible Event tiles, as far as the photo allows, are below. Treat every cell as unconfirmed.

| Name as read | Points | Requirement as read |
| --- | --- | --- |
| Joyful Citizens | 5 | 3 Constructions and 3 Critters |
| Age of Peace | 7 | 2 cards of each colour |
| Bountiful Harvest | 5 | 4 green cards |
| Unreadable, set E | 6 | More of two things than the opponent, minimum 3 |
| Unreadable, set D | 6 | More Constructions plus resin than the opponent, minimum 5 |

None of this blocks engine work. Slices 1 to 9 in the Build order tab need no Everdell data at all, and the definition files can be completed card by card as the data arrives.

## Shared files

These are the files of `games/everdell-duo/` that are not cards. They are complete for the competitive game.

### game.json and counters.json

```json
{ "game": { "id": "everdell-duo", "name": "Everdell Duo (competitive)", "version": "0.1.0", "schema": 1,
            "seats": ["hare", "tortoise"],
            "kinds": ["card", "space", "worker", "riverTile", "eventTile"] },

  "counters": [
    { "id": "twig",          "scope": ["player", "entity"] },
    { "id": "resin",         "scope": ["player", "entity"] },
    { "id": "pebble",        "scope": ["player", "entity"] },
    { "id": "berry",         "scope": ["player", "entity"] },
    { "id": "point",         "scope": ["player", "entity"] },
    { "id": "occupiedToken", "scope": "player" },
    { "id": "occupied",      "scope": "entity", "max": 1 },
    { "id": "uses",          "scope": "entity", "max": 2 },
    { "id": "sun",           "scope": "game", "max": 6 },
    { "id": "moon",          "scope": "game", "max": 6 } ],
  "counterGroups": { "resource": ["twig", "resin", "pebble", "berry"] } }
```

### zones.json

```json
{ "zones": [
    { "id": "deck",         "layout": "stack", "visibility": "hidden" },
    { "id": "discard",      "layout": "stack", "visibility": "hidden", "reset": ["counters"] },
    { "id": "meadow",       "layout": "slots", "slots": 12 },
    { "id": "board",        "active": true },
    { "id": "placed" },                                   // workers on spaces and cards
    { "id": "tucked" },                                   // cards under Dungeon and Trail Guide
    { "id": "riverStack",   "layout": "stack", "visibility": "hidden" },
    { "id": "riverRow" },
    { "id": "riverDiscard", "layout": "stack" },
    { "id": "eventsA",      "layout": "stack", "visibility": "hidden" },
    { "id": "eventsB",      "layout": "stack", "visibility": "hidden" },
    { "id": "eventsC",      "layout": "stack", "visibility": "hidden" },
    { "id": "eventsD",      "layout": "stack", "visibility": "hidden" },
    { "id": "eventsE",      "layout": "stack", "visibility": "hidden" },
    { "id": "eventPool",    "layout": "stack", "visibility": "hidden" },
    { "id": "eventRow" },
    { "id": "journey" },
    { "id": "hand",     "per": "player", "visibility": "owner" },
    { "id": "drawn",    "per": "player", "visibility": "owner" },   // cards being looked at
    { "id": "city",     "per": "player", "active": true },
    { "id": "workers",  "per": "player" },
    { "id": "achieved", "per": "player" } ],

  // Meadow slots: top row 0-5, bottom row 6-11. Row p lists the slots a token at position p touches.
  "tables": {
    "meadowReach": [ [0, 6], [0, 6, 1, 7], [1, 7, 2, 8], [2, 8, 3, 9], [3, 9, 4, 10], [4, 10, 5, 11], [5, 11] ] },

  "selectors": {
    "bySun":     { "zone": "meadow", "slotIn": { "table": "meadowReach", "at": { "counter": "sun",  "of": "game" } } },
    "byMoon":    { "zone": "meadow", "slotIn": { "table": "meadowReach", "at": { "counter": "moon", "of": "game" } } },
    "playable":  { "anyOf": [ { "zone": "hand:$you" }, { "ref": "bySun" }, { "ref": "byMoon" } ] },
    "myGreen":   { "zone": "city:$you", "where": { "color": "green" }, "has": "production" },
    "visitable": { "zone": ["board", "city:*"], "has": "visit", "if": { "holds": "canVisit", "of": "$it" } },
    "occupiable": {
      "zone": "city:$you", "where": { "type": "construction", "color": { "sameAs": "$card" } },
      "if": { "not": { "exists": { "zone": "city:$you", "where": { "color": { "sameAs": "$card" } },
                                    "counter": { "occupied": { "gte": 1 } } } } } } } }
```

### events.json and archetypes.json

```json
{ "events": {
    "cardPlayed":    { "fields": { "player": "player", "card": "entity", "from": "zone" } },
    "workerPlaced":  { "fields": { "player": "player", "space": "entity" } },
    "eventAchieved": { "fields": { "player": "player", "tile": "entity" } } },

  "archetypes": {
    "construction": { "kind": "card", "props": { "type": "construction" } },

    // Every Critter may be paid for with an Occupied token placed on a same-colour Construction.
    "critter": { "kind": "card", "props": { "type": "critter" },
      "abilities": [
        { "type": "costModifier", "id": "occupied",
          "require": { "exists": { "ref": "occupiable" } },
          "change": { "type": "replace", "with": { "counters": { "occupiedToken": 1 } } },
          "onUse": { "op": "seq", "steps": [
            { "op": "chooseEntity", "from": { "ref": "occupiable" }, "bind": "home" },
            { "op": "gain", "to": "$home", "counter": "occupied" } ] } } ] },

    // Green cards run their production when played.
    "production": { "props": { "color": "green" },
      "abilities": [
        { "type": "named", "name": "onPlay",
          "effect": { "op": "invoke", "target": "$this", "ability": "production" } } ] },
    "traveler":    { "props": { "color": "tan" } },
    "destination": { "props": { "color": "red" } },
    "governance":  { "props": { "color": "blue" } },
    "prosperity":  { "props": { "color": "purple" } },

    // The six Event spaces differ only in their reward.
    "eventSpace": { "kind": "space", "props": { "area": "event" },
      "conditions": {
        "canVisit": { "holds": "requirement", "of": { "the": { "kind": "eventTile", "hostedBy": "$this" } } } },
      "abilities": [
        { "type": "named", "name": "visit", "effect": { "op": "seq", "steps": [
            { "op": "let", "bind": "tile", "entities": { "kind": "eventTile", "hostedBy": "$this" } },
            { "op": "move", "what": "$tile", "to": "achieved:$you" },
            { "op": "emit", "event": "eventAchieved", "with": { "player": "$you", "tile": "$tile" } },
            { "op": "invoke", "target": "$this", "ability": "reward" } ] } } ] },

    "riverSpace": { "kind": "space", "props": { "area": "river" },
      "abilities": [
        { "type": "named", "name": "visit",
          "effect": { "op": "invoke", "target": { "the": { "kind": "riverTile", "hostedBy": "$this" } }, "ability": "visit" } } ] } } }
```

### procedures.json

```json
{ "procedures": {
    "draw": { "params": [ { "name": "n", "kind": "number" } ],
      "effect": { "op": "move", "what": { "zone": "deck", "top": { "var": "n" } }, "to": "hand:$you" } },

    "takeMeadow": { "effect": { "op": "seq", "steps": [
        { "op": "chooseEntity", "from": { "zone": "meadow" }, "bind": "c" },
        { "op": "move", "what": "$c", "to": "hand:$you" } ] } },

    "drawMeadow": { "effect": { "op": "seq", "steps": [
        { "op": "call", "procedure": "takeMeadow" },
        { "op": "refill", "zone": "meadow", "from": "deck" } ] } },

    "gainAny": { "params": [ { "name": "n", "kind": "number" } ],
      "effect": { "op": "seq", "steps": [
        { "op": "chooseCounter", "from": "resource", "min": { "var": "n" }, "max": { "var": "n" }, "bind": "r" },
        { "op": "gain", "bag": "$r" } ] } },

    // Shared by the Play a Card action and by every "play a card" effect.
    "playCard": { "params": [ { "name": "from", "kind": "entity" }, { "name": "less", "kind": "number", "optional": true } ],
      "effect": { "op": "seq", "steps": [
        { "op": "chooseEntity", "bind": "card",
          "from": { "anyOf": ["$from"], "if": { "canPay": "$it", "discount": { "any": { "var": "less" } } } } },
        { "op": "let", "bind": "src", "zone": { "zoneOf": "$card" } },
        { "op": "pay", "for": "$card", "discount": { "any": { "var": "less" } } },
        { "op": "move", "what": "$card", "to": "city:$you" },
        { "op": "emit", "event": "cardPlayed", "with": { "player": "$you", "card": "$card", "from": "$src" } },
        { "op": "invoke", "target": "$card", "ability": "onPlay" },
        { "op": "refill", "zone": "meadow", "from": "deck" } ] } },

    "placeOn": { "params": [ { "name": "space", "kind": "entity" } ],
      "effect": { "op": "seq", "steps": [
        { "op": "attach", "what": { "zone": "workers:$you", "top": 1 }, "to": "$space", "zone": "placed" },
        { "op": "emit", "event": "workerPlaced", "with": { "player": "$you", "space": "$space" } },
        { "op": "invoke", "target": "$space", "ability": "visit" },
        { "op": "gain", "to": "game", "counter": "sun" } ] } },

    "advanceEither": { "effect": { "op": "chooseBranch", "options": [
        { "id": "sun",  "require": { "lt": [ { "counter": "sun",  "of": "game" }, 6 ] },
          "effect": { "op": "gain", "to": "game", "counter": "sun" } },
        { "id": "moon", "require": { "lt": [ { "counter": "moon", "of": "game" }, 6 ] },
          "effect": { "op": "gain", "to": "game", "counter": "moon" } } ] } },

    // "Activate up to N different green cards": pick one, run it, pick the next.
    "activateGreen": { "params": [ { "name": "from", "kind": "entity" }, { "name": "max", "kind": "number" } ],
      "effect": { "op": "forEach", "over": "$from", "order": "chooser", "min": 0, "max": { "var": "max" }, "bind": "g",
                  "effect": { "op": "invoke", "target": "$g", "ability": "production" } } },

    // Spring and autumn: a seat runs every green card in its city, in the order it chooses.
    "seasonProduction": { "params": [ { "name": "seat", "kind": "player" } ],
      "effect": { "op": "forEach", "order": "chooser", "who": "$seat", "bind": "g",
                  "over": { "zone": "city:$seat", "where": { "color": "green" }, "has": "production" },
                  "effect": { "op": "invoke", "target": "$g", "ability": "production", "as": "$seat" } } },

    "refreshRiver": { "effect": { "op": "seq", "steps": [
        { "op": "move", "what": { "zone": "riverRow" }, "to": "riverDiscard" },
        { "op": "forEach", "over": { "zone": "board", "where": { "area": "river" } }, "bind": "s",
          "effect": { "op": "attach", "what": { "zone": "riverStack", "top": 1 }, "to": "$s", "zone": "riverRow" } } ] } },

    "seasonCleanup": { "effect": { "op": "seq", "steps": [
        { "op": "forEach", "over": { "zone": "placed", "kind": "worker" }, "bind": "w",
          "effect": { "op": "move", "what": "$w", "to": { "zone": "workers", "of": { "ownerOf": "$w" } } } },
        { "op": "set", "of": "game", "counter": "sun",  "value": 0 },
        { "op": "set", "of": "game", "counter": "moon", "value": 0 } ] } },

    "dealEvent": { "params": [ { "name": "set", "kind": "zone" } ],
      "effect": { "op": "seq", "steps": [
        { "op": "shuffle", "zone": "$set" },
        { "op": "move", "what": { "zone": "$set", "top": 1 }, "to": "eventPool" } ] } },

    // End of game: most cards in hand plus city takes the Journey tile; a tie awards nobody.
    "awardJourney": { "effect": { "op": "seq", "steps": [
        { "op": "let", "bind": "h", "number": { "count": { "zone": ["hand:hare", "city:hare"] } } },
        { "op": "let", "bind": "t", "number": { "count": { "zone": ["hand:tortoise", "city:tortoise"] } } },
        { "op": "if", "cond": { "gt": [ { "var": "h" }, { "var": "t" } ] },
          "then": { "op": "move", "what": { "zone": "journey" }, "to": "achieved:hare" } },
        { "op": "if", "cond": { "gt": [ { "var": "t" }, { "var": "h" } ] },
          "then": { "op": "move", "what": { "zone": "journey" }, "to": "achieved:tortoise" } } ] } } } }
```

### actions.json and rules.json

The design tab's single `pickCard` action is two actions here, because a param must be an entity and "the deck" is not one.

```json
{ "actions": [
    { "id": "placeWorker", "slot": "main",
      "params": { "space": { "ref": "visitable" } },
      "require": { "all": [
        { "lt": [ { "counter": "sun", "of": "game" }, 6 ] },
        { "exists": { "zone": "workers:$you" } },
        { "not": { "exists": { "kind": "worker", "hostedBy": "$space" } } } ] },
      "effect": { "op": "call", "procedure": "placeOn", "args": { "space": "$space" } } },

    { "id": "playCard", "slot": "main",
      "params": { "card": { "ref": "playable" } },
      "require": { "all": [ { "lt": [ { "counter": "moon", "of": "game" }, 6 ] }, { "canPay": "$card" } ] },
      "effect": { "op": "seq", "steps": [
        { "op": "call", "procedure": "playCard", "args": { "from": "$card" } },
        { "op": "gain", "to": "game", "counter": "moon" } ] } },

    // Pick a Card, from the deck. min(sun, moon) < 6 means at least one token can still move.
    { "id": "drawCard", "slot": "main",
      "require": { "all": [
        { "exists": { "zone": "deck" } },
        { "lt": [ { "min": [ { "counter": "sun", "of": "game" }, { "counter": "moon", "of": "game" } ] }, 6 ] } ] },
      "effect": { "op": "seq", "steps": [
        { "op": "call", "procedure": "draw", "args": { "n": 1 } },
        { "op": "call", "procedure": "advanceEither" } ] } },

    // Pick a Card, from the Meadow.
    { "id": "takeCard", "slot": "main",
      "params": { "card": { "zone": "meadow" } },
      "require": { "lt": [ { "min": [ { "counter": "sun", "of": "game" }, { "counter": "moon", "of": "game" } ] }, 6 ] },
      "effect": { "op": "seq", "steps": [
        { "op": "move", "what": "$card", "to": "hand:$you" },
        { "op": "refill", "zone": "meadow", "from": "deck" },
        { "op": "call", "procedure": "advanceEither" } ] } },

    { "id": "discardForResource", "slot": "free",
      "require": { "gte": [ { "count": { "zone": "hand:$you" } }, 2 ] },
      "effect": { "op": "seq", "steps": [
        { "op": "chooseEntity", "from": { "zone": "hand:$you" }, "min": 2, "max": 2, "bind": "cards" },
        { "op": "chooseCounter", "from": "resource", "bind": "r" },
        { "op": "move", "what": "$cards", "to": "discard" },
        { "op": "gain", "bag": "$r" } ] } } ],

  // A worker placed on a card in the other player's city gives that player a point.
  "rules": [
    { "type": "trigger", "on": "workerPlaced",
      "where": { "space": { "kind": "card" } },
      "if": { "not": { "samePlayer": [ "$event.player", { "zoneOwnerOf": "$event.space" } ] } },
      "effect": { "op": "gain", "to": { "player": { "zoneOwnerOf": "$event.space" } }, "counter": "point" } } ] }
```

### flow.json

Each season is a phase. Its entry effects are the season tile; its exit is the season cleanup. Both tokens at the end of the track means their sum is 12.

```json
{ "flow": { "start": "winter", "phases": [

    { "id": "winter",
      "onEnter": [
        { "op": "call", "procedure": "draw", "as": "hare", "args": { "n": 1 } },
        { "op": "call", "procedure": "draw", "as": "tortoise", "args": { "n": 1 } },
        { "op": "call", "procedure": "drawMeadow", "as": "tortoise" } ],
      "turns": { "first": "hare" },
      "endWhen": { "eq": [ { "add": [ { "counter": "sun", "of": "game" }, { "counter": "moon", "of": "game" } ] }, 12 ] },
      "onExit": [ { "op": "call", "procedure": "seasonCleanup" } ],
      "next": "spring" },

    { "id": "spring",
      "onEnter": [
        { "op": "call", "procedure": "refreshRiver" },
        { "op": "call", "procedure": "seasonProduction", "args": { "seat": "tortoise" } },
        { "op": "call", "procedure": "seasonProduction", "args": { "seat": "hare" } },
        { "op": "call", "procedure": "draw", "as": "hare", "args": { "n": 1 } } ],
      "turns": { "first": "tortoise" },
      "endWhen": { "eq": [ { "add": [ { "counter": "sun", "of": "game" }, { "counter": "moon", "of": "game" } ] }, 12 ] },
      "onExit": [ { "op": "call", "procedure": "seasonCleanup" } ],
      "next": "summer" },

    // Summer: both seats take a Meadow card before it is refilled once.
    { "id": "summer",
      "onEnter": [
        { "op": "call", "procedure": "refreshRiver" },
        { "op": "call", "procedure": "takeMeadow", "as": "hare" },
        { "op": "call", "procedure": "takeMeadow", "as": "tortoise" },
        { "op": "call", "procedure": "gainAny", "as": "tortoise", "args": { "n": 1 } },
        { "op": "refill", "zone": "meadow", "from": "deck" } ],
      "turns": { "first": "hare" },
      "endWhen": { "eq": [ { "add": [ { "counter": "sun", "of": "game" }, { "counter": "moon", "of": "game" } ] }, 12 ] },
      "onExit": [ { "op": "call", "procedure": "seasonCleanup" } ],
      "next": "autumn" },

    // Autumn has no "next", so its end is the end of the game.
    { "id": "autumn",
      "onEnter": [
        { "op": "call", "procedure": "refreshRiver" },
        { "op": "call", "procedure": "seasonProduction", "args": { "seat": "tortoise" } },
        { "op": "call", "procedure": "seasonProduction", "args": { "seat": "hare" } },
        { "op": "call", "procedure": "gainAny", "as": "hare", "args": { "n": 1 } } ],
      "turns": { "first": "tortoise" },
      "endWhen": { "eq": [ { "add": [ { "counter": "sun", "of": "game" }, { "counter": "moon", "of": "game" } ] }, 12 ] },
      "onExit": [
        { "op": "call", "procedure": "seasonCleanup" },
        { "op": "call", "procedure": "awardJourney" } ] } ] } }
```

### setup.json

```json
{ "setup": {
    "components": [
      { "kind": "space",     "zone": "board" },                       // event1-6, the four farms, river1-2, in id order
      { "def": "worker",     "zone": "workers", "count": 3, "perSeat": true },
      { "kind": "card",      "zone": "deck" },                        // all 80; every card is unique
      { "kind": "riverTile", "zone": "riverStack" },                  // copies per tile still to be supplied
      { "kind": "eventTile", "where": { "set": "A" }, "zone": "eventsA" },
      { "kind": "eventTile", "where": { "set": "B" }, "zone": "eventsB" },
      { "kind": "eventTile", "where": { "set": "C" }, "zone": "eventsC" },
      { "kind": "eventTile", "where": { "set": "D" }, "zone": "eventsD" },
      { "kind": "eventTile", "where": { "set": "E" }, "zone": "eventsE" },
      { "def": "faire",      "zone": "eventPool" },
      { "def": "journey",    "zone": "journey" } ],

    "steps": [
      { "op": "shuffle", "zone": "deck" },
      { "op": "refill", "zone": "meadow", "from": "deck" },
      { "op": "shuffle", "zone": "riverStack" },
      { "op": "call", "procedure": "refreshRiver" },
      { "op": "call", "procedure": "dealEvent", "args": { "set": "eventsA" } },
      { "op": "call", "procedure": "dealEvent", "args": { "set": "eventsB" } },
      { "op": "call", "procedure": "dealEvent", "args": { "set": "eventsC" } },
      { "op": "call", "procedure": "dealEvent", "args": { "set": "eventsD" } },
      { "op": "call", "procedure": "dealEvent", "args": { "set": "eventsE" } },
      { "op": "shuffle", "zone": "eventPool" },
      { "op": "forEach", "over": { "zone": "board", "where": { "area": "event" } }, "bind": "s",
        "effect": { "op": "attach", "what": { "zone": "eventPool", "top": 1 }, "to": "$s", "zone": "eventRow" } },
      { "op": "call", "procedure": "draw", "as": "hare", "args": { "n": 2 } },
      { "op": "call", "procedure": "draw", "as": "tortoise", "args": { "n": 2 } } ] } }
```

### scoring.json and checks.json

```json
{ "scoring": {
    "lines": [
      { "id": "cards",      "value": { "sum": { "zone": "city:$you" }, "each": { "prop": "points", "of": "$it" } } },
      { "id": "prosperity", "value": { "sum": { "zone": "city:$you" }, "each": { "value": "bonus", "of": "$it" } } },
      { "id": "tokens",     "value": { "add": [
          { "counter": "point", "of": "$you" },
          { "sum": { "zone": "city:$you" }, "each": { "counter": "point", "of": "$it" } } ] } },
      { "id": "events",     "value": { "sum": { "zone": "achieved:$you" }, "each": { "prop": "points", "of": "$it" } } } ],
    "tiebreakers": [
      { "count": { "zone": "achieved:$you" } },
      { "counterSum": "resource", "of": "$you" },
      { "count": { "zone": "city:$you" } },
      { "count": { "zone": "hand:$you" } } ] },

  "checks": {
    "expect": [
      { "id": "deckSize",      "value": { "count": { "zone": "deck" } }, "equals": 80 },
      { "id": "greenCards",    "value": { "count": { "zone": "deck", "where": { "color": "green" } } }, "equals": 24 },
      { "id": "constructions", "value": { "count": { "zone": "deck", "where": { "type": "construction" } } }, "equals": 40 },
      { "id": "riverTiles",    "value": { "count": { "zone": "riverStack" } }, "equals": 20 },
      { "id": "eventTiles",    "value": { "count": { "kind": "eventTile" } }, "equals": 32 } ],
    "invariants": [
      { "id": "cardsConserved", "holds": { "eq": [ { "count": { "kind": "card" } }, 80 ] } },
      { "id": "workersConserved", "holds": { "eq": [ { "count": { "kind": "worker" } }, 6 ] } } ] } }
```

The `expect` entries for River and Event tiles will fail validation until the missing tiles are supplied. That is the check doing its job.

## Board, River tiles, Event tiles

### board.json

The four Farm payouts are from the card index. The six Event rewards are read from the setup photo, left to right.

```json
{ "entities": {
    "worker": { "kind": "worker" },

    "farmTwigs": { "kind": "space", "props": { "area": "farm" }, "abilities": [
      { "type": "named", "name": "visit", "effect": { "op": "gain", "counter": "twig", "amount": 3 } } ] },

    "farmResinOrBerries": { "kind": "space", "props": { "area": "farm" }, "abilities": [
      { "type": "named", "name": "visit", "effect": { "op": "chooseBranch", "options": [
          { "id": "resin",   "effect": { "op": "gain", "counter": "resin", "amount": 2 } },
          { "id": "berries", "effect": { "op": "gain", "counter": "berry", "amount": 2 } } ] } } ] },

    "farmCardAndAny": { "kind": "space", "props": { "area": "farm" }, "abilities": [
      { "type": "named", "name": "visit", "effect": { "op": "seq", "steps": [
          { "op": "call", "procedure": "draw", "args": { "n": 1 } },
          { "op": "call", "procedure": "gainAny", "args": { "n": 1 } } ] } } ] },

    "farmMeadowAndToken": { "kind": "space", "props": { "area": "farm" }, "abilities": [
      { "type": "named", "name": "visit", "effect": { "op": "seq", "steps": [
          { "op": "call", "procedure": "drawMeadow" },
          { "op": "gain", "counter": "occupiedToken" } ] } } ] },

    "river1": { "extends": ["riverSpace"] },
    "river2": { "extends": ["riverSpace"] },

    "event1": { "extends": ["eventSpace"], "abilities": [
      { "type": "named", "name": "reward", "effect": { "op": "gain", "counter": "twig" } } ] },
    "event2": { "extends": ["eventSpace"], "abilities": [
      { "type": "named", "name": "reward", "effect": { "op": "gain", "counter": "resin" } } ] },
    "event3": { "extends": ["eventSpace"], "abilities": [
      { "type": "named", "name": "reward", "effect": { "op": "gain", "counter": "pebble" } } ] },
    "event4": { "extends": ["eventSpace"], "abilities": [
      { "type": "named", "name": "reward", "effect": { "op": "gain", "counter": "berry" } } ] },
    "event5": { "extends": ["eventSpace"], "abilities": [
      { "type": "named", "name": "reward", "effect": { "op": "call", "procedure": "draw", "args": { "n": 1 } } } ] },
    "event6": { "extends": ["eventSpace"], "abilities": [
      { "type": "named", "name": "reward", "effect": { "op": "call", "procedure": "drawMeadow" } } ] } } }
```

### tiles/river.json

Each River tile is `{ "kind": "riverTile", "abilities": [ { "type": "named", "name": "visit", "effect": <below> } ] }`. The listing gives the `visit` effect for each of the eight special kinds.

```json
{
  // Activate two different green cards in your city.
  "riverCityGreen":   { "op": "call", "procedure": "activateGreen", "args": { "from": { "ref": "myGreen" }, "max": 2 } },

  // Activate two different green cards in the Meadow.
  "riverMeadowGreen": { "op": "call", "procedure": "activateGreen", "args": {
                          "from": { "zone": "meadow", "where": { "color": "green" }, "has": "production" }, "max": 2 } },

  // Activate any space or card that has a worker on it, yours or the opponent's.
  // An Event already claimed has no tile left, so its canVisit is false and it is not offered.
  "riverAnyWorker":   { "op": "may", "effect": { "op": "seq", "steps": [
                          { "op": "chooseEntity", "from": { "ref": "visitable", "hosting": { "kind": "worker" } }, "bind": "s" },
                          { "op": "invoke", "target": "$s", "ability": "visit" } ] } },

  // Discard a card to activate two different Farms.
  "riverTwoFarms":    { "op": "seq", "steps": [
                          { "op": "chooseEntity", "from": { "zone": "hand:$you" }, "bind": "c" },
                          { "op": "move", "what": "$c", "to": "discard" },
                          { "op": "forEach", "over": { "zone": "board", "where": { "area": "farm" } },
                            "order": "chooser", "min": 0, "max": 2, "bind": "f",
                            "effect": { "op": "invoke", "target": "$f", "ability": "visit" } } ] },

  // Draw from the deck, then you may play a card for 1 fewer.
  "riverDrawThenPlay": { "op": "seq", "steps": [
                          { "op": "call", "procedure": "draw", "args": { "n": 1 } },
                          { "op": "may", "effect": { "op": "call", "procedure": "playCard",
                                                      "args": { "from": { "ref": "playable" }, "less": 1 } } } ] },

  // Take from the Meadow, then you may play a card for 1 fewer. The Meadow refills only afterwards.
  "riverMeadowThenPlay": { "op": "seq", "steps": [
                          { "op": "call", "procedure": "takeMeadow" },
                          { "op": "may", "effect": { "op": "call", "procedure": "playCard",
                                                      "args": { "from": { "ref": "playable" }, "less": 1 } } },
                          { "op": "refill", "zone": "meadow", "from": "deck" } ] },

  // Play a card for 2 fewer.
  "riverPlay":        { "op": "may", "effect": { "op": "call", "procedure": "playCard",
                                                  "args": { "from": { "ref": "playable" }, "less": 2 } } },

  // Trade 1 resource for 3.
  "riverTrade":       { "op": "seq", "steps": [
                          { "op": "chooseCounter", "from": "resource", "heldBy": "$you", "bind": "paid" },
                          { "op": "lose", "bag": "$paid" },
                          { "op": "call", "procedure": "gainAny", "args": { "n": 3 } } ] }
}
```

The remaining River tiles are plain gains, each a `seq` of `gain` ops. Their contents are in the missing-data list.

### tiles/events.json

Only the four fully legible tiles are written. A requirement is a named condition, evaluated for the player who wants the tile.

```json
{ "entities": {
    // At least one card of each of the five colours.
    "faire": { "kind": "eventTile", "props": { "points": 5 },
      "conditions": { "requirement": { "gte": [ { "groups": { "zone": "city:$you" }, "by": "color" }, 5 ] } } },

    // More Critters plus berries than the opponent; at least one of each; at least 4 in total.
    "tourism": { "kind": "eventTile", "props": { "set": "D", "points": 6 },
      "values": {
        "mine":   { "add": [ { "count": { "zone": "city:$you", "where": { "type": "critter" } } },
                             { "counter": "berry", "of": "$you" } ] },
        "theirs": { "add": [ { "count": { "zone": "city:$opponent", "where": { "type": "critter" } } },
                             { "counter": "berry", "of": "$opponent" } ] } },
      "conditions": { "requirement": { "all": [
        { "exists": { "zone": "city:$you", "where": { "type": "critter" } } },
        { "gte": [ { "counter": "berry", "of": "$you" }, 1 ] },
        { "gte": [ { "value": "mine", "of": "$this" }, 4 ] },
        { "gt":  [ { "value": "mine", "of": "$this" }, { "value": "theirs", "of": "$this" } ] } ] } } },

    // Six cards in hand.
    "farshoreTreaty": { "kind": "eventTile", "props": { "set": "B", "points": 5 },
      "conditions": { "requirement": { "gte": [ { "count": { "zone": "hand:$you" } }, 6 ] } } },

    // Awarded by the awardJourney procedure, never visited.
    "journey": { "kind": "eventTile", "props": { "points": 5 } } } }
```

## The 80 cards

Every card is unique, so there are 80 definitions: 40 Constructions and 40 Critters. Each listing states its wrapper once, then gives one entry per card. A trailing comment gives the cost and printed points where they could be read. Every other card still needs them.

### Green Production (24)

Each is `"<id>": { "extends": ["construction" or "critter", "production"], "abilities": [ { "type": "named", "name": "production", "effect": <below> } ] }`. The `production` archetype supplies the `onPlay` that runs it when the card is played.

```json
{
  // ---- Constructions ----
  "barn":            { "op": "gain", "counter": "berry" },

  "carnival":        { "op": "may", "effect": { "op": "seq", "steps": [
                         { "op": "chooseEntity", "bind": "g",
                           "from": { "zone": "meadow", "where": { "color": "green" }, "has": "production" } },
                         { "op": "invoke", "target": "$g", "ability": "production" } ] } },

  "fairgrounds":     { "op": "seq", "steps": [
                         { "op": "call", "procedure": "draw", "args": { "n": 1 } },
                         { "op": "gain", "counter": "berry" } ] },

  "ferry":           { "op": "seq", "steps": [
                         { "op": "call", "procedure": "drawMeadow" },
                         { "op": "gain", "counter": "pebble" } ] },

  "generalStore":    { "op": "call", "procedure": "gainAny", "args": { "n": 1 } },

  "harbor":          { "op": "seq", "steps": [
                         { "op": "chooseCounter", "from": "resource", "min": 2, "max": 2, "distinct": true, "bind": "r" },
                         { "op": "gain", "bag": "$r" } ] },

  "mine":            { "op": "gain", "counter": "pebble" },                 // cost: twig 1, resin 1; points 1

  "resinRefinery":   { "op": "gain", "counter": "resin" },

  "scurrbleStadium": { "op": "call", "procedure": "draw", "args": { "n": 2 } },

  // Either stock 2 resources on the card, or take everything on it.
  "storehouse":      { "op": "chooseBranch", "options": [
                         { "id": "stock", "effect": { "op": "seq", "steps": [
                             { "op": "chooseCounter", "from": "resource", "min": 2, "max": 2, "bind": "r" },
                             { "op": "gain", "to": "$this", "bag": "$r" } ] } },
                         { "id": "collect",
                           "require": { "gte": [ { "counterSum": "resource", "of": "$this" }, 1 ] },
                           "effect": { "op": "forEach", "over": { "counters": "resource" }, "bind": "c",
                                       "effect": { "op": "transfer", "from": "$this", "to": "$you", "counter": "$c" } } } ] },

  "teaHouse":        { "op": "gain", "counter": "point", "amount": 2 },

  "twigBarge":       { "op": "gain", "counter": "twig", "amount": 2 },

  // ---- Critters ----
  // Pay up to 2 berries; for each, gain 1 of any resource and 1 point.
  "baker":           { "op": "may", "effect": { "op": "seq", "steps": [
                         { "op": "chooseNumber", "min": 1, "max": { "min": [2, { "counter": "berry", "of": "$you" }] }, "bind": "n" },
                         { "op": "lose", "counter": "berry", "amount": { "var": "n" } },
                         { "op": "call", "procedure": "gainAny", "args": { "n": { "var": "n" } } },
                         { "op": "gain", "counter": "point", "amount": { "var": "n" } } ] } },

  "bargeToad":       { "op": "seq", "steps": [
                         { "op": "chooseCounter", "from": ["twig", "resin"], "bind": "r" },
                         { "op": "gain", "bag": "$r" } ] },

  "chipSweep":       { "op": "may", "effect": { "op": "seq", "steps": [
                         { "op": "chooseEntity", "from": { "ref": "myGreen", "not": "$this" }, "bind": "g" },
                         { "op": "invoke", "target": "$g", "ability": "production" } ] } },

  // Pay up to 2 berries; 2 points each.
  "doctor":          { "op": "may", "effect": { "op": "seq", "steps": [
                         { "op": "chooseNumber", "min": 1, "max": { "min": [2, { "counter": "berry", "of": "$you" }] }, "bind": "n" },
                         { "op": "lose", "counter": "berry", "amount": { "var": "n" } },
                         { "op": "gain", "counter": "point", "amount": { "mul": [2, { "var": "n" }] } } ] } },

  "farmer":          { "op": "call", "procedure": "gainAny", "args": { "n": 1 } },

  "miller":          { "op": "gain", "counter": "berry" },

  // Activate a green card in your hand, showing it.
  "minerMole":       { "op": "may", "effect": { "op": "seq", "steps": [
                         { "op": "chooseEntity", "bind": "g",
                           "from": { "zone": "hand:$you", "where": { "color": "green" }, "has": "production" } },
                         { "op": "reveal", "what": "$g" },
                         { "op": "invoke", "target": "$g", "ability": "production" } ] } },

  // Pay up to 3 different resources; 2 points each.
  "monk":            { "op": "may", "effect": { "op": "seq", "steps": [      // cost: berry 2; points 0
                         { "op": "chooseCounter", "from": "resource", "min": 1, "max": 3, "distinct": true,
                           "heldBy": "$you", "bind": "paid" },
                         { "op": "lose", "bag": "$paid" },
                         { "op": "gain", "counter": "point", "amount": { "mul": [2, { "count": "$paid" }] } } ] } },

  // Pay 1 resource to gain 2 of any.
  "peddler":         { "op": "may", "effect": { "op": "seq", "steps": [
                         { "op": "chooseCounter", "from": "resource", "heldBy": "$you", "bind": "paid" },
                         { "op": "lose", "bag": "$paid" },
                         { "op": "call", "procedure": "gainAny", "args": { "n": 2 } } ] } },

  // Discard a card to draw a card and gain a point.
  "spelunker":       { "op": "may", "effect": { "op": "seq", "steps": [      // cost: berry 1; points 1
                         { "op": "chooseEntity", "from": { "zone": "hand:$you" }, "bind": "c" },
                         { "op": "move", "what": "$c", "to": "discard" },
                         { "op": "call", "procedure": "draw", "args": { "n": 1 } },
                         { "op": "gain", "counter": "point" } ] } },

  "townCrier":       { "op": "call", "procedure": "draw", "args": { "n": 1 } },

  // Pay up to 2 twigs; for each, gain 1 of any resource and 1 point.
  "woodcarver":      { "op": "may", "effect": { "op": "seq", "steps": [
                         { "op": "chooseNumber", "min": 1, "max": { "min": [2, { "counter": "twig", "of": "$you" }] }, "bind": "n" },
                         { "op": "lose", "counter": "twig", "amount": { "var": "n" } },
                         { "op": "call", "procedure": "gainAny", "args": { "n": { "var": "n" } } },
                         { "op": "gain", "counter": "point", "amount": { "var": "n" } } ] } }
}
```

### Tan Traveler (14)

Each is `"<id>": { "extends": ["construction" or "critter", "traveler"], "abilities": [ { "type": "named", "name": "onPlay", "effect": <below> } ] }`. Pirate Ship and Fool also carry `"cost": { "giveUp": [ { "from": { "zone": "hand:$you" }, "to": "discard" } ] }`.

```json
{
  // ---- Constructions ----
  // Activate any red card in the Meadow or either city. No worker is placed, so nobody gains the visit point.
  "airBalloon":   { "op": "may", "effect": { "op": "seq", "steps": [         // cost: twig 1, resin 2; points 2
                      { "op": "chooseEntity", "bind": "d",
                        "from": { "zone": ["meadow", "city:*"], "where": { "color": "red" }, "has": "visit" } },
                      { "op": "invoke", "target": "$d", "ability": "visit" } ] } },

  "greenhouse":   { "op": "call", "procedure": "activateGreen", "args": { "from": { "ref": "myGreen" }, "max": 2 } },

  // Show up to 5 Critters from hand; for each, gain 1 of any resource or 1 point.
  "hotel":        { "op": "seq", "steps": [
                      { "op": "chooseEntity", "min": 0, "max": 5, "bind": "shown",
                        "from": { "zone": "hand:$you", "where": { "type": "critter" } } },
                      { "op": "reveal", "what": "$shown" },
                      { "op": "repeat", "times": { "count": "$shown" }, "effect": { "op": "chooseBranch", "options": [
                          { "id": "resource", "effect": { "op": "call", "procedure": "gainAny", "args": { "n": 1 } } },
                          { "id": "point",    "effect": { "op": "gain", "counter": "point" } } ] } } ] },

  // Up to twice: pay 1 resource and discard 1 card for 3 points. Choices first, then changes.
  "monastery":    { "op": "repeat", "max": 2, "effect": { "op": "seq", "steps": [
                      { "op": "chooseCounter", "from": "resource", "heldBy": "$you", "bind": "paid" },
                      { "op": "chooseEntity", "from": { "zone": "hand:$you" }, "bind": "c" },
                      { "op": "lose", "bag": "$paid" },
                      { "op": "move", "what": "$c", "to": "discard" },
                      { "op": "gain", "counter": "point", "amount": 3 } ] } },

  // Activate a space or card the opponent has a worker on, except an Event.
  "pirateShip":   { "op": "may", "effect": { "op": "seq", "steps": [         // cost: give up 1 hand card
                      { "op": "chooseEntity", "bind": "s",
                        "from": { "ref": "visitable", "where": { "area": { "not": "event" } },
                                  "hosting": { "kind": "worker", "owner": "$opponent" } } },
                      { "op": "invoke", "target": "$s", "ability": "visit" } ] } },

  "road":         { "op": "seq", "steps": [
                      { "op": "call", "procedure": "draw", "args": { "n": 2 } },
                      { "op": "gain", "counter": "occupiedToken" } ] },

  // 1 point per Construction in your city, this one included, up to 5.
  "wall":         { "op": "gain", "counter": "point",
                    "amount": { "min": [5, { "count": { "zone": "city:$you", "where": { "type": "construction" } } }] } },

  // ---- Critters ----
  // Take an Occupied marker back off a card in your city.
  "fool":         { "op": "may", "effect": { "op": "seq", "steps": [         // cost: give up 1 hand card; points -1
                      { "op": "chooseEntity", "from": { "zone": "city:$you", "counter": { "occupied": { "gte": 1 } } }, "bind": "c" },
                      { "op": "lose", "from": "$c", "counter": "occupied" },
                      { "op": "gain", "counter": "occupiedToken" } ] } },

  // Choose up to 3 different options from seven.
  "hiredHoof":    { "op": "chooseBranch", "min": 0, "max": 3, "options": [
                      { "id": "twig",   "effect": { "op": "gain", "counter": "twig" } },
                      { "id": "resin",  "effect": { "op": "gain", "counter": "resin" } },
                      { "id": "pebble", "effect": { "op": "gain", "counter": "pebble" } },
                      { "id": "berry",  "effect": { "op": "gain", "counter": "berry" } },
                      { "id": "deck",   "effect": { "op": "call", "procedure": "draw", "args": { "n": 1 } } },
                      { "id": "meadow", "effect": { "op": "call", "procedure": "drawMeadow" } },
                      { "id": "point",  "effect": { "op": "gain", "counter": "point" } } ] },

  // Claim any unclaimed Event you qualify for, blocked or not. No board reward.
  "juggler":      { "op": "may", "effect": { "op": "seq", "steps": [
                      { "op": "chooseEntity", "bind": "t",
                        "from": { "zone": "eventRow", "if": { "holds": "requirement", "of": "$it" } } },
                      { "op": "move", "what": "$t", "to": "achieved:$you" },
                      { "op": "emit", "event": "eventAchieved", "with": { "player": "$you", "tile": "$t" } } ] } },

  // 1 point per Critter in your city, this one included, up to 5.
  "messenger":    { "op": "gain", "counter": "point",
                    "amount": { "min": [5, { "count": { "zone": "city:$you", "where": { "type": "critter" } } }] } },

  // Draw 2 aside; you may play one for 2 fewer; discard what is left.
  "postalPigeon": { "op": "seq", "steps": [
                      { "op": "move", "what": { "zone": "deck", "top": 2 }, "to": "drawn:$you" },
                      { "op": "may", "effect": { "op": "call", "procedure": "playCard",
                                                  "args": { "from": { "zone": "drawn:$you" }, "less": 2 } } },
                      { "op": "move", "what": { "zone": "drawn:$you" }, "to": "discard" } ] },

  // Move one of your placed workers to a different space or card and activate it, occupied or not.
  "ranger":       { "op": "may", "effect": { "op": "seq", "steps": [
                      { "op": "chooseEntity", "from": { "zone": "placed", "kind": "worker", "owner": "$you" }, "bind": "w" },
                      { "op": "chooseEntity", "from": { "ref": "visitable", "not": { "hostOf": "$w" } }, "bind": "s" },
                      { "op": "attach", "what": "$w", "to": "$s", "zone": "placed" },
                      { "op": "invoke", "target": "$s", "ability": "visit" } ] } },

  // Show up to 5 Constructions from hand; for each, gain 1 of any resource or 1 point.
  "wanderer":     { "op": "seq", "steps": [
                      { "op": "chooseEntity", "min": 0, "max": 5, "bind": "shown",
                        "from": { "zone": "hand:$you", "where": { "type": "construction" } } },
                      { "op": "reveal", "what": "$shown" },
                      { "op": "repeat", "times": { "count": "$shown" }, "effect": { "op": "chooseBranch", "options": [
                          { "id": "resource", "effect": { "op": "call", "procedure": "gainAny", "args": { "n": 1 } } },
                          { "id": "point",    "effect": { "op": "gain", "counter": "point" } } ] } } ] }
}
```

### Red Destination (14)

Each is `"<id>": { "extends": ["construction" or "critter", "destination"], "abilities": [ { "type": "named", "name": "visit", "effect": <below> } ] }`. Carrying a `visit` ability is what makes a card a legal target for `placeWorker`. `$you` is whoever visits, in either city.

```json
{
  // ---- Constructions ----
  // Look at the top 4 of the discard pile; you may play one for 4 fewer; the rest go back.
  "cemetery":    { "op": "seq", "steps": [
                     { "op": "move", "what": { "zone": "discard", "top": 4 }, "to": "drawn:$you" },
                     { "op": "may", "effect": { "op": "call", "procedure": "playCard",
                                                 "args": { "from": { "zone": "drawn:$you" }, "less": 4 } } },
                     { "op": "move", "what": { "zone": "drawn:$you" }, "to": "discard" } ] },

  "chapel":      { "op": "seq", "steps": [
                     { "op": "call", "procedure": "draw", "args": { "n": 1 } },
                     { "op": "call", "procedure": "drawMeadow" },
                     { "op": "call", "procedure": "gainAny", "args": { "n": 1 } },
                     { "op": "gain", "counter": "point" } ] },

  // Play a Meadow card beside the Moon token for 3 fewer.
  "inn":         { "op": "may", "effect": { "op": "call", "procedure": "playCard",
                                             "args": { "from": { "ref": "byMoon" }, "less": 3 } } },

  // Play a Meadow card beside the Sun token for 3 fewer.
  "locomotive":  { "op": "may", "effect": { "op": "call", "procedure": "playCard",
                                             "args": { "from": { "ref": "bySun" }, "less": 3 } } },

  // Activate one Farm, occupied or not, and gain a point.
  "lookout":     { "op": "may", "effect": { "op": "seq", "steps": [
                     { "op": "chooseEntity", "from": { "zone": "board", "where": { "area": "farm" } }, "bind": "f" },
                     { "op": "invoke", "target": "$f", "ability": "visit" },
                     { "op": "gain", "counter": "point" } ] } },

  "market":      { "op": "seq", "steps": [
                     { "op": "gain", "counter": "twig" },
                     { "op": "gain", "counter": "resin" },
                     { "op": "gain", "counter": "pebble" },
                     { "op": "gain", "counter": "berry" } ] },

  // Discard a card to gain 3 of any resources and a point.
  "postOffice":  { "op": "may", "effect": { "op": "seq", "steps": [
                     { "op": "chooseEntity", "from": { "zone": "hand:$you" }, "bind": "c" },
                     { "op": "move", "what": "$c", "to": "discard" },
                     { "op": "call", "procedure": "gainAny", "args": { "n": 3 } },
                     { "op": "gain", "counter": "point" } ] } },

  // ---- Critters ----
  "chipsmith":   { "op": "call", "procedure": "activateGreen", "args": { "from": { "ref": "myGreen" }, "max": 2 } },

  // Activate one River space, occupied or not, and gain a point.
  "conductor":   { "op": "may", "effect": { "op": "seq", "steps": [          // cost: berry 4; points 3
                     { "op": "chooseEntity", "from": { "zone": "board", "where": { "area": "river" } }, "bind": "r" },
                     { "op": "invoke", "target": "$r", "ability": "visit" },
                     { "op": "gain", "counter": "point" } ] } },

  // Pay up to 4 resources; for each, gain 1 of any resource and 1 point.
  "inventor":    { "op": "may", "effect": { "op": "seq", "steps": [
                     { "op": "chooseCounter", "from": "resource", "min": 1, "max": 4, "heldBy": "$you", "bind": "paid" },
                     { "op": "lose", "bag": "$paid" },
                     { "op": "call", "procedure": "gainAny", "args": { "n": { "count": "$paid" } } },
                     { "op": "gain", "counter": "point", "amount": { "count": "$paid" } } ] } },

  // Activate any red card in your city or the Meadow, occupied or not.
  // "has" leaves out this card itself, because its own visit is already resolving.
  "mapMaker":    { "op": "may", "effect": { "op": "seq", "steps": [
                     { "op": "chooseEntity", "bind": "d",
                       "from": { "zone": ["city:$you", "meadow"], "where": { "color": "red" }, "has": "visit" } },
                     { "op": "invoke", "target": "$d", "ability": "visit" } ] } },

  "shepherd":    { "op": "seq", "steps": [
                     { "op": "call", "procedure": "drawMeadow" },
                     { "op": "gain", "counter": "occupiedToken" },
                     { "op": "gain", "counter": "point" } ] },

  // Play a card from your hand for 3 fewer.
  "storyteller": { "op": "may", "effect": { "op": "call", "procedure": "playCard",
                                             "args": { "from": { "zone": "hand:$you" }, "less": 3 } } },

  // Take 2 Meadow cards, then you may play one of them for 2 fewer.
  "teacher":     { "op": "seq", "steps": [
                     { "op": "chooseEntity", "from": { "zone": "meadow" }, "min": 2, "max": 2, "bind": "two" },
                     { "op": "move", "what": "$two", "to": "hand:$you" },
                     { "op": "refill", "zone": "meadow", "from": "deck" },
                     { "op": "may", "effect": { "op": "call", "procedure": "playCard",
                                                 "args": { "from": "$two", "less": 2 } } } ] }
}
```

### Blue Governance (14)

Each is `"<id>": { "extends": ["construction" or "critter", "governance"], "abilities": <below> }`. Crane and Innkeeper also carry the give-up-one-hand-card cost. The `star` group is my assumption for Crane, Innkeeper and Dungeon; only Trail Guide's star is legible.

```json
{
  // ---- Constructions ----
  // 3 points on the card; spend one to place a worker on an occupied space that is not an Event.
  "bridge": [
    { "type": "named", "name": "onPlay", "effect": { "op": "gain", "to": "$this", "counter": "point", "amount": 3 } },
    { "type": "action", "action": {
        "id": "placeWorkerByBridge", "slot": "main",
        "params": { "space": { "ref": "visitable", "where": { "area": { "not": "event" } }, "hosting": { "kind": "worker" } } },
        "require": { "all": [
          { "lt": [ { "counter": "sun", "of": "game" }, 6 ] },
          { "exists": { "zone": "workers:$you" } },
          { "gte": [ { "counter": "point", "of": "$this" }, 1 ] } ] },
        "effect": { "op": "seq", "steps": [
          { "op": "lose", "from": "$this", "counter": "point" },
          { "op": "call", "procedure": "placeOn", "args": { "space": "$space" } } ] } } } ],

  // 2 points on the card; when you place a worker on a Farm, spend one to activate that Farm again.
  "clocktower": [
    { "type": "named", "name": "onPlay", "effect": { "op": "gain", "to": "$this", "counter": "point", "amount": 2 } },
    { "type": "trigger", "on": "workerPlaced",
      "where": { "player": "$you", "space": { "where": { "area": "farm" } } },
      "if": { "gte": [ { "counter": "point", "of": "$this" }, 1 ] },
      "effect": { "op": "may", "effect": { "op": "seq", "steps": [
        { "op": "lose", "from": "$this", "counter": "point" },
        { "op": "invoke", "target": "$event.space", "ability": "visit" } ] } } } ],

  // 3 points on the card; spend one to pay 1 fewer of any resource. Combines with a star discount.
  "courthouse": [
    { "type": "named", "name": "onPlay", "effect": { "op": "gain", "to": "$this", "counter": "point", "amount": 3 } },
    { "type": "costModifier", "id": "courthouse",
      "require": { "gte": [ { "counter": "point", "of": "$this" }, 1 ] },
      "change": { "type": "reduce", "any": 1 },
      "price": { "counters": [ { "from": "$this", "counter": "point" } ] } } ],

  // Discard the Crane from your city to play a Construction for 3 fewer.
  "crane": [
    { "type": "costModifier", "id": "crane", "group": "star",
      "appliesTo": { "where": { "type": "construction" } },
      "change": { "type": "reduce", "any": 3 },
      "price": { "giveUp": [ { "from": "$this", "to": "discard" } ] } } ],

  // Tuck a Critter from hand under the Dungeon to play another card for 3 fewer. Twice per game.
  "dungeon": [
    { "type": "costModifier", "id": "dungeon", "group": "star",
      "appliesTo": { "zone": ["hand:$you", "meadow"] },
      "require": { "lt": [ { "counter": "uses", "of": "$this" }, 2 ] },
      "change": { "type": "reduce", "any": 3 },
      "price": { "giveUp": [ { "from": { "zone": "hand:$you", "where": { "type": "critter" } }, "to": "tucked", "under": "$this" } ] },
      "onUse": { "op": "gain", "to": "$this", "counter": "uses" } } ],

  // After you play a card from your hand, gain a point.
  "gazette": [
    { "type": "trigger", "on": "cardPlayed", "where": { "player": "$you", "from": "hand:$you" },
      "effect": { "op": "gain", "counter": "point" } } ],

  // After the other player plays a Construction, gain a point.
  "skyBridge": [
    { "type": "trigger", "on": "cardPlayed",
      "where": { "player": "$opponent", "card": { "where": { "type": "construction" } } },
      "effect": { "op": "gain", "counter": "point" } } ],

  // ---- Critters ----
  // After the other player plays a Critter, gain a point.
  "diplomat": [
    { "type": "trigger", "on": "cardPlayed",
      "where": { "player": "$opponent", "card": { "where": { "type": "critter" } } },
      "effect": { "op": "gain", "counter": "point" } } ],

  // Discard the Innkeeper from your city to play a Critter for 3 fewer berries.
  "innkeeper": [
    { "type": "costModifier", "id": "innkeeper", "group": "star",
      "appliesTo": { "where": { "type": "critter" } },
      "change": { "type": "reduce", "counters": { "berry": 3 } },
      "price": { "giveUp": [ { "from": "$this", "to": "discard" } ] } } ],

  // Replace 1 resource of a cost with 1 of another. Combines with a star discount.
  "judge": [
    { "type": "costModifier", "id": "judge", "change": { "type": "substitute", "group": "resource", "count": 1 } } ],

  // After you play a Construction, gain 1 twig, resin or pebble.
  "masterBuilder": [
    { "type": "trigger", "on": "cardPlayed",
      "where": { "player": "$you", "card": { "where": { "type": "construction" } } },
      "effect": { "op": "seq", "steps": [
        { "op": "chooseCounter", "from": ["twig", "resin", "pebble"], "bind": "r" },
        { "op": "gain", "bag": "$r" } ] } } ],

  // After you play a Critter other than this one, gain a berry.
  "shopkeeper": [
    { "type": "trigger", "on": "cardPlayed",
      "where": { "player": "$you", "card": { "where": { "type": "critter" }, "not": "$this" } },
      "effect": { "op": "gain", "counter": "berry" } } ],

  // After you play a card from the Meadow, gain a point.
  "stargazer": [
    { "type": "trigger", "on": "cardPlayed", "where": { "player": "$you", "from": "meadow" },
      "effect": { "op": "gain", "counter": "point" } } ],

  // Tuck a Construction from hand under the Trail Guide to play another card for 3 fewer. Twice per game.
  "trailGuide": [                                                           // cost: berry 3; points 2; star
    { "type": "costModifier", "id": "trailGuide", "group": "star",
      "appliesTo": { "zone": ["hand:$you", "meadow"] },
      "require": { "lt": [ { "counter": "uses", "of": "$this" }, 2 ] },
      "change": { "type": "reduce", "any": 3 },
      "price": { "giveUp": [ { "from": { "zone": "hand:$you", "where": { "type": "construction" } }, "to": "tucked", "under": "$this" } ] },
      "onUse": { "op": "gain", "to": "$this", "counter": "uses" } } ]
}
```

### Purple Prosperity (14)

Each is `"<id>": { "extends": ["construction" or "critter", "prosperity"], "values": { "bonus": <below> } }`. A purple card has no abilities. Scoring reads its `bonus` with `$you` set to the seat being scored.

```json
{
  // ---- Constructions ----
  "bank":          { "div": [ { "counter": "point", "of": "$you" }, 3 ] },                          // 1 per 3 point tokens
  "castle":        { "count": { "zone": "city:$you", "where": { "type": "construction" } } },       // 1 per Construction
  "everTree":      { "mul": [2, { "count": { "zone": "city:$you", "where": { "color": "purple" } } }] },
  "hallOfRecords": { "count": { "zone": "city:$you", "where": { "color": "blue" } } },
  "hiddenSpring":  { "mul": [2, { "count": { "zone": "city:$you", "where": { "color": "tan" } } }] },
  "palace":        { "mul": [2, { "groups": { "zone": "city:$you" }, "by": "color", "min": 3 }] },   // 2 per colour with 3 or more cards
  "theater":       { "mul": [2, { "add": [                                                          // 2 per Occupied token, used or not
                       { "counter": "occupiedToken", "of": "$you" },
                       { "sum": { "zone": "city:$you" }, "each": { "counter": "occupied", "of": "$it" } } ] }] },

  // ---- Critters ----
  "architect":     { "mul": [2, { "counterTypes": "resource", "of": "$you" }] },                    // 2 per resource type held
  "bard":          { "mul": [2, { "count": { "zone": "city:$you", "where": { "color": "red" } } }] },
  "chancellor":    { "min": [ { "count": { "zone": "city:$you", "where": { "type": "construction" } } },
                              { "count": { "zone": "city:$you", "where": { "type": "critter" } } } ] },
  "harvester":     { "count": { "zone": "city:$you", "where": { "color": "green" } } },             // cost: berry 3; points 2
  "historian":     { "count": { "zone": "hand:$you" } },
  "king":          { "mul": [2, { "count": { "zone": "achieved:$you" } }] },
  "queen":         { "count": { "zone": "city:$you", "where": { "type": "critter" } } }
}
```

For reference, one card written out in full, as it will appear in `cards/critters.json`:

```json
{ "entities": {
    "harvester": {
      "extends": ["critter", "prosperity"],
      "props": { "points": 2 },
      "cost": { "counters": { "berry": 3 } },
      "values": { "bonus": { "count": { "zone": "city:$you", "where": { "color": "green" } } } } } } }
```

## Verdict on the vocabulary

All 80 cards, the 4 Farms, the 6 Event spaces, the 8 special River tiles, the season steps and the legible Event tiles are expressed above. None needed card-specific code or a `custom` op.

### Final op list (25)

| Group | Ops |
| --- | --- |
| Control (9) | `seq`, `if`, `may`, `forEach`, `repeat`, `call`, `invoke`, `let`, `settle` |
| Choice (4) | `chooseEntity`, `chooseCounter`, `chooseNumber`, `chooseBranch` |
| Change (12) | `gain`, `lose`, `set`, `transfer`, `move`, `attach`, `shuffle`, `refill`, `reveal`, `roll`, `pay`, `emit` |

Competitive Everdell Duo does not use `settle` or `roll`. They stay because the second game and the co-op variants need them.

### What the real cards forced

One new op, and changes to existing ones. None of this was in the first design.

| Forced by | Change |
| --- | --- |
| Gazette, Stargazer | **New op `let`.** They react to where a card was played from, so `playCard` must capture the card's zone before moving it. `cardPlayed` gained a `from` field. |
| Hired Hoof | `chooseBranch` gained `min` and `max`: pick several different options. |
| Inventor, Monk, Peddler, Harbor, Barge Toad | `chooseCounter` gained `min`, `max`, `distinct`, `heldBy` and explicit id lists. `gain` and `lose` accept a counter bag. |
| Greenhouse, Chipsmith, River tiles, season production | `forEach` gained chooser order with `min` and `max`: pick one, run it, pick the next. |
| Monastery | `repeat` with `max` became an optional loop that stops at the first decline. |
| Crane, Innkeeper, Dungeon, Trail Guide, Courthouse, Judge, Occupied tokens | The cost model changed shape. A cost is counters plus give-ups, and a modifier has a structured price instead of a free-form activation effect. The solver can then prove a payment is possible before offering it. |
| Dungeon, Trail Guide | A give-up can attach under an entity. `appliesTo` can test the zone a card is played from. |
| Palace, Faire | Expression `groups`: how many prop values have at least N cards. |
| Architect, Theater, Bank | Expressions `counterTypes` and `sum`, and integer `div`. |
| Ranger | Reference `hostOf`. `attach` re-homes an entity that is already attached. |
| Map Maker, Chip Sweep, the "any worker" River tile | Selector `has` leaves out an ability that is already resolving. That is the re-entrancy rule, made visible to choices. |
| The Destination visit rule | Player reference `zoneOwnerOf` and condition `samePlayer`. |
| Postal Pigeon, Cemetery, Teacher | `playCard` takes a set of candidates. A private per-player `drawn` zone holds cards being looked at. |
| Postal Pigeon | A correction: a declined `may` ends only the `may`, not the sequence around it. The first design said otherwise. |
| Season tiles | `call` gained `as`, to run a procedure for a named seat. |
| Tourism | Named `values` on an entity, so a requirement can compare "mine" with "theirs". |

### Cards I could not finish

No card effect was unreadable or inexpressible. What is unfinished is data the two PDFs do not contain: costs and points for 72 cards, the star icons, 28 of the 32 Event tiles, and the River tile counts. The request list is at the top of this tab.
