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
