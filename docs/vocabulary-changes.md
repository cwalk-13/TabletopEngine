# Vocabulary changes

Engine changes made after the slice-9 freeze, each a **general** change to the vocabulary (not a
special case) with its own op-level test. From docs/engine-design/07-build-order.md, "Slices": *"If
one of [slices 10–12] needs an engine change, it must be a general change to the vocabulary with its
own op-level test, and it is logged in `docs/vocabulary-changes.md` with the card or rule that forced
it."*

---

## 2026-11-18 — Per-param action binding and entity-granted actions

**Forced by (Everdell Duo, slice 10):**

- `placeWorker { space }`, `playCard { card }`, `takeCard { card }` — three main actions that take a
  `params` binding (`games/everdell-duo/actions.json`). `LegalActions` threw on any action whose
  `params` was non-empty, so Everdell could not reach its first move.
- **Bridge** (`games/everdell-duo/cards/blue.json`) — the one card whose ability is a granted action
  (`type: "action"`). `AvailableActions` never scanned entity abilities, so Bridge's alternate
  placement could not be expressed at all.

**Why it was missing (not a slice-4 bug).** The action layer documented in
docs/engine-design/04-definition-schema.md ("actions") and docs/engine-design/06-core-loop.md
("CheckLegal and LegalActions", lines 425–468) was never named as a deliverable of any slice in the
build-order table, and none of the slice 3–5 proof fixtures (Nim, Pig, High Card, collect) use a
parameterized or entity-granted action. So the two features were stubbed — tagged "slice 4" in the
code and listed as deferred in every build-log entry from slice 3 on — and never came due. The
slice-9 "engine feature-complete" claim overlooked this standing deferral. The definition model and
the apply/run/log paths were already complete (`ArgsToVars`, `HiddenArgs`, `PushRoot` carrier); only
legality enforcement in `Legal` was stubbed.

**What changed (general, no new vocabulary).** No new op, record, or JSON shape — the Definitions
side already parsed `params` and `type: "action"`. The change is `src/TabletopEngine.Core` only:

- `Legal.AvailableActions` now also offers every `ActionAbility` on an entity in an active zone the
  seat controls — shared active zones, then the seat's own, each entity's abilities in ability order
  — carried by that entity (so `$this` is the granting card).
- `Legal.Bindings` enumerates one entity per param in name (ordinal) order, candidates from the
  param's selector recomputed with the earlier params in scope (a later selector may name an earlier
  one), the combinations in candidate order. Interchangeable candidates — same def, zone, owner,
  host and counters, with nothing attached — collapse to one, the lower entity id (07-build-order.md
  design call #3). `require` is evaluated with the full binding in scope.
- `Legal.Check` validates each arg parses as an entity id and is a candidate of its param (recomputed
  with the earlier params bound), then tests `require` — `BadArgument` / `RequirementNotMet`.
- `CompiledGame.GrantedActionNode` records each granted action's effect node (it was numbered at
  compile, then discarded); `Machine` resolves a granted action's node from it instead of from
  `ActionNodeById`. A compile-time guard rejects a granted action id that collides with a top-level
  action id.

**Files:** `src/TabletopEngine.Core/Engine/Legal.cs`, `CompiledGame.cs`, `Machine.cs`. No change to
`TabletopEngine.Definitions`, the JSON parser, node numbering, or the frame protocol. Public surface
unchanged.

**Op-level test:** `games/grant/` (a fixture built only to exercise this) and
`tests/TabletopEngine.Core.Tests/GrantedActionTests.cs` — scenarios for candidate enumeration, the
interchangeable collapse (lower id), a later param naming an earlier one, `require` filtering a
binding, a granted action offered to every seat of a shared active zone, `Check` rejecting a
non-candidate and a failed `require`, and hidden-arg log redaction; plus 1,000 random games with the
conservation and no-dead-end invariants, 200 replay-to-identical-bytes, and `grant` added to the
save-at-every-decision suite. With this in place, `simulate games/everdell-duo` runs clean (it threw
before turn 1 before).

---

## 2026-11-20 — `$it` resolvable as a `Target`: `spread` can seed from the fold element

**Forced by (Harmonies, spatial gate):**

- **Buildings** (`games/harmonies/game.json`, rulebook p.9) — 5 points per red cell adjacent to ≥3
  differently-coloured neighbours. Authored faithfully as `sum` over red cells, each scoring a
  `spread(seed: "$it", via hexAdj, maxSteps 1)` over the scored cell's neighbourhood. Every Harmonies
  landscape scorer has this shape (score each cell/region by walking outward from *it*), so this is
  not one card — it is the whole class of board scoring.

**Why it was missing.** `spread` is the landed Layer-1 primitive (09-spatial-extension.md), and its
`SpreadSpec.Seed` is a `Target`. `Evaluator.ResolveEntity` already resolved `$it` → `env.It` for an
`EntityRef`, but `Evaluator.ResolveTarget` did not: it stripped the sigil and looked only in
`env.Vars`, which holds `forEach`/`let`/`roll` bindings (all **effects**), never `$it`. So a selector
`if` or a scoring `sum`/`groups` could *name* its current element with an `EntityRef`
(`{"prop":…,"of":"$it"}`) but could not **seed a `spread`** from it (the seed is a `Target`). The §7.2
param-ranging spike never caught this: it seeded `spread` from a `Vars`-bound action variable, the one
context where a `Target` already resolved. No game drove `spread` from a scoring/selector fold until
Harmonies, where the authored Buildings score silently returned 0 for every board (empty seed) —
caught by an independent cross-check, not by `validate`.

**What changed (general, no new vocabulary).** `src/TabletopEngine.Core/Engine/Evaluator.cs` only:
`ResolveTarget` now resolves `$it` → `[env.It]` (empty when unset) before the `Vars` lookup,
mirroring `ResolveEntity`. This closes a plain asymmetry (`$it` was first-class for an `EntityRef` but
not for a `Target`); `$it` is now usable wherever a `Target` is — a `spread` seed, a `count`/`sum`
argument, an `anyOf` member — not just `spread`. No new op, record or JSON shape; the Definitions side
already parsed `"$it"` as a `Target.Var`. Public surface unchanged. The change only *adds* resolution
where a `Target` was previously empty, and `$it` is only ever bound mid-fold, so no prior behaviour
moves (full suite unchanged).

**Scoped to `$it` here; `$this` followed separately (next section).** `ResolveEntity` resolves
`$this` too, so the same asymmetry existed for it — but extending `ResolveTarget` to `$this` is
**not** inert. Everdell's `giveUp { from: "$this" }` prices (`games/everdell-duo/cards/blue.json:44,82`
— `GiveUp.From` is a `Target`) resolved to an *empty* give-up. That is **not** a free discount (as
first flagged) but an **unpayable** one: a give-up slot with no candidate makes the modifier
infeasible (`Costs.AssignGiveUps` returns false), so Crane's and Innkeeper's discounts could never be
taken — the cards were dead, not free. A real latent Everdell bug; because fixing it re-records the
pinned golden master, it was split out of the `$it`-seed change and made separately below.

**Op-level test:** `tests/TabletopEngine.Core.Tests/SpreadSelectorTests.cs` ::
`SpreadSeedsFromTheFoldElementIt` — on the 5-cell path board, a `spread(seed:"$it", maxSteps 1)`
resolved with `env.It` bound to slot 2 returns {1,2,3}; bound to slot 0 returns {0,1}; with no `$it`
in scope it is empty (not a fault). Red before the change (all empty), green after. End-to-end, the
Harmonies Buildings score (`tests/Harmonies.Tests/GateTests.cs` ::
`SpreadBuildingScoreMatchesIndependentReference`) now matches an independent reference across 48
seats; it returned 0 everywhere before. (The other Harmonies scorings — Trees/Mountains heights,
Fields/Islands components, the River diameter, Animal-card patterns — still need the distance,
partition and pattern primitives proposed in the build log; those remain unbuilt.)

---

## 2026-11-20 — `$this` resolvable as a `Target`: a give-up price can surrender the carrier

**Forced by (Everdell Duo, Crane and Innkeeper):**

- **Crane** (`games/everdell-duo/cards/blue.json:44`) and **Innkeeper** (`:82`) — one-shot discount
  cards whose cost modifier is priced by giving up the card itself:
  `price: { giveUp: [ { from: "$this", to: "discard" } ] }`. `GiveUp.From` is a `Target`, resolved by
  `ResolveTarget` (via `Costs.Eligible`). `$this` was not handled there (only `$it`, from the section
  above), so it fell through to the `Vars` lookup — which never holds the carrier (the carrier is
  `env.This`). The candidate set came back empty.

**Why it was missing / what it did.** The same `ResolveTarget`/`ResolveEntity` asymmetry as `$it`:
`ResolveEntity` resolved `$this` → `env.This`, so every `of`/`to`/`from` counter use of `$this` (the
`lose`/`transfer`/counter-price uses) worked; only the give-up `Target` did not. An empty give-up slot
is **not vacuous** — `Costs.AssignGiveUps` returns false when a slot has no eligible entity, so the
modifier was never feasible and the solver never offered it. Crane and Innkeeper were therefore inert
1-point cards that each cost a hand card and whose discount could never fire — underpowered, not (as
first flagged) a free discount. No invariant caught it: the cards still conserve (Crane just stays in
the city instead of going to discard), there are no dead ends, and `checks.expect` is not evaluated.

**What changed (general, no new vocabulary).** `src/TabletopEngine.Core/Engine/Evaluator.cs` only:
`ResolveTarget` now resolves `$this` → `[env.This]` (empty when unset) beside the `$it` case,
mirroring `ResolveEntity`. This closes the last of the same asymmetry; no new op, record or JSON shape
(the Definitions side already parsed `"$this"` as a `Target.Var`). Public surface unchanged. The
change only *adds* resolution where a `Target` was previously empty, and `$this`-as-`Target` appears
nowhere else under `games/` (only Everdell's two give-up prices — the `of`/`to`/`from` uses are
`EntityRef`/holder, not `Target`), so the blast radius is exactly these two cards.

**Op-level test:** `tests/TabletopEngine.Core.Tests/SpreadSelectorTests.cs ::
ResolveTargetResolvesThisToTheCarrier` (a `Target` of `$this` resolves to the bound carrier, empty
when unset) and `tests/TabletopEngine.Core.Tests/CostScenarioTests.cs ::
AModifierPricedByGivingUpItselfIsOfferedAndConsumesTheCarrier` (the Crane/Innkeeper pattern through
the real cost solver: the discount is now offered, and taking it surrenders the carrier to discard and
covers the cost). End-to-end, Everdell's 1,000-game fuzz stays clean and the pinned golden master was
re-recorded (`tests/EverdellDuo.Tests/GoldenMasterTests.cs`, `golden.record.json`): making the two
discounts payable adds cost-solver options mid-game, so the seed re-derives a different — still
valid — competitive game and final-state hash. The Everdell-definition-level per-card coverage
scenarios (one per card, reaching Crane/Innkeeper's now-live discount nodes) remain part of the
separately-scoped slice-10 coverage suite.

---

## 2026-11-20 — `components` and `diameter`: connected-component reductions over a `tables` adjacency

**Forced by (Harmonies, spatial gate):**

- **Fields** (5 per contiguous yellow group ≥2), **Islands** (5 per non-blue region), **River** (the
  best blue string, scored by its shortest-path length). All three fold over the DISJOINT connected
  components of a cell set — none expressible before.

**Why it was missing.** The landed `spread` returns a membership SET (reachable cells). Harmonies'
region scorings need the set's *partition into components*: count them (Fields/Islands) or take the
longest shortest path within one (River). `groups` partitions by a shared prop value, not by
connectivity, and nothing turned a cell set into graph components or measured a path length. §7.1 of
09-spatial-extension.md flagged exactly this — "per-group scoring needs a visited-set accumulator" and
a distance-returning follow-up for the river diameter.

**What changed (general, two new read-only reductions).** `src/TabletopEngine.Definitions` (records +
JSON) and `src/TabletopEngine.Core/Engine/Evaluator.cs`:

- `ComponentsExpr(Over, Via, Min)` — JSON `{"components": <target>, "via": "<table>", "min": N}` — the
  number of connected components of the `Over` cells over the `Via` adjacency whose size ≥ `Min`. The
  graph analogue of `groups` (partition by connectivity instead of by a shared prop).
- `DiameterExpr(Over, Via)` — JSON `{"diameter": <target>, "via": "<table>"}` — the largest component
  diameter, counted in CELLS on the longest shortest path, both ends included (a lone cell is 1, no
  members 0).
- Both reuse `spread`'s model (members at slots over a `tables` row), determinism-safe (List +
  `ImmutableSortedDictionary`, never `HashSet`/`Dictionary`), scoped to the members' own slots, and
  degrade to 0 on an unknown table — exactly like `spread`. Diameter is exact for any component shape
  (all-pairs BFS over the board-sized component), not only trees (so a double-sweep's tree-only
  caveat never bites). No new op or control flow; pure expressions, usable anywhere an Expr is.

**Files:** `Expressions.cs` (+2 records), `Json/VocabularyJson.cs` (ReadExpr/WriteExpr),
`Json/EffectJson.cs` (ExprHeadKeys), `Core/Engine/Evaluator.cs` (2 Eval cases + `Components` /
`MaxDiameter` / `DiameterNodes`). Public surface unchanged; no existing game or test perturbed.

**Op-level test:** `tests/TabletopEngine.Core.Tests/SpreadSelectorTests.cs ::
ComponentsCountsConnectedMemberRegions` and `DiameterIsTheLongestShortestPathInCells` — a two-disjoint-path
board exercising component counts by minimum size and the best-component diameter (including the
empty-set 0); round-trips in `VocabularyRoundTripTests.cs`. End-to-end,
`tests/Harmonies.Tests/GateTests.cs :: SpatialScoresMatchIndependentReferences` cross-checks Harmonies'
Fields, Islands and River (plus Buildings) against hand references across 48 seats, every rule firing.

---

## 2026-11-20 — `pattern`: rotation-invariant hex pattern-match

**Forced by (Harmonies, spatial gate):**

- **Animal-card Habitats** (rulebook p.5–6) — a fixed arrangement of specific tokens that scores when
  recreated on the board in ANY of the 6 hex rotations. The one piece 09-spatial-extension.md §9 left
  open ("rotatable pattern-match … not covered by `spread` alone").

**Why it was missing.** `spread`, `components` and `diameter` are adjacency-only: they fold over who
is connected to whom, never "what SHAPE sits where." A habitat is geometry — these exact relative
positions hold these exact contents, up to rotation — which an unlabelled adjacency graph cannot
express. §9 named it the last open question of the spatial extension.

**What changed (general; geometry the engine may know, not games).** Cells carry axial `q`/`r` props;
a new read-only `PatternExpr`:

- JSON `{"pattern": <anchor-candidate target>, "reflect": <bool>, "cells": [{"dq":N, "dr":N,
  "is": <condition>}, …]}` → the number of DISTINCT placements of the template shape: each anchored at
  an `Over` cell, matched in any of the 6 hex rotations (12 with `reflect`), requiring the board cell
  at every rotated offset to exist (by its `q`/`r`) and satisfy its condition; placements covering the
  same cells count once.
- The engine knows only the hex rotation group — one 60° step is axial (q,r) → (−r, q+r), the mirror
  is (q,r) → (q, −q−r) — geometry, the same category as "a die has six sides" (09 §2, "the engine may
  know geometry and graphs; it may not know games"). The shape and the per-cell conditions are
  authored data; `pattern` names no colour or animal. Determinism-safe (List-based, no
  `HashSet`/`Dictionary`); the per-cell conditions reuse the existing condition vocabulary on `$it`.

**Files:** `Expressions.cs` (`PatternCell` + `PatternExpr`), `Json/VocabularyJson.cs` (ReadExpr /
WriteExpr / `WritePattern`), `Json/EffectJson.cs` (ExprHeadKeys), `Core/Engine/Evaluator.cs`
(`CountPatterns` + `Orient`). The Harmonies cells gained `q`/`r` props (each hex is now its own def,
placed in slot order). Public surface unchanged; no existing game or test perturbed.

**Op-level test:** `tests/TabletopEngine.Core.Tests/SpreadSelectorTests.cs ::
PatternMatchesAHexShapeUpToRotation` — on a radius-1 hex patch: a lone cell dedupes its 6 rotations; a
two-cell template finds its partner only by ROTATING (the literal east offset is the wrong colour); a
shape too large matches nowhere; round-trip in `VocabularyRoundTripTests.cs`. End-to-end,
`tests/Harmonies.Tests/GateTests.cs :: SpatialScoresMatchIndependentReferences` scores a sample Animal
habitat (a green with a blue and a gray in two adjacent directions, any rotation, 7 per occurrence) and
cross-checks it against an independent coordinate reference across 48 seats.
