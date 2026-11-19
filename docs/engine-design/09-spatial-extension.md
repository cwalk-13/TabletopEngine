# Spatial extension — design skeleton

Nov 17, 2026 ·

**Status: Layer 1 LANDED on the mainline; Layer 2 reserved.** The spikes in §7 have reported (§7.1–§7.3) and the scope is decided (§8). This doc captures the direction while it is fresh, so the three freeze-time invariants (§5) are on record before the slice-9 vocabulary freeze closes the door on them. It is not an endorsement to build. It is the record of a two-analysis convergence, its agreed scope, its honestly-costed residuals, and a validation plan that proves the cheap part before the expensive part.

**Progress — 2026-11-18:** All three spikes ran and passed (§7.1–§7.3). **Layer 1 (`spread`) is now on the mainline** (`engine/slices-6-9`, commit `02cf4e8`) with tests — see §8. Layer 2 (`wouldHold`) is proven but reserved (§7.3, §8). Distance/path `spread` and the topology→relation compiler are deferred, additive follow-ups.

## 0. Why this exists

The engine's vocabulary (`docs/engine-design/02-types.md`, `03-op-reference.md`) models games as **entities in zones, with host-stacking and counters, scored by non-spatial expressions**. That is an excellent fit for the card/token/worker family (Everdell Duo, Sushi Go, Crazy Eights). It has **no representation of 2D position or adjacency**. A Slots zone is a 1D list of indices; slot 4 does not know it neighbours slots 3, 7, 11 on a grid. There is no coordinate, no neighbour relation, no direction.

Three probe games mark the edges of what the engine creates:

| Game | Verdict | Why |
| --- | --- | --- |
| Sushi Go | **Core fit** | Card-drafting + set-collection. The engine is for this. (Separate feasibility work; not this doc.) |
| Avalon | **Out of scope by nature** | Design lives in human conversation and private-knowledge-driven judgement. Not engineerable, and deliberately so. Documented elsewhere as a scope boundary. |
| Harmonies | **Out of scope by structure — but fixable** | Fully mechanical, deterministic, board-state scoring. The gap is purely spatial: adjacency, contiguous regions, path-length, rotatable pattern-match. Unlike Avalon, this *can* be engineered generally. |

Chess and checkers sit past Harmonies: they need everything Harmonies needs (geometry) **plus** move-generation and check/checkmate (look-ahead). That extra piece is the fork this doc exists to scope.

## 1. The thesis (settled between both analyses)

The spatial gap closes with **one primitive plus one geometry compiler**, authored entirely as definition data, with zero game-specific engine code.

**`spread` — bounded graph closure.** Start from a seed set, follow edges matching a predicate, until you stop. Everything spatial is this one operator:

```
spread(seed, via <edge-labels>, enter <predicate>, land <predicate>?, maxSteps?)
```

- `neighbors(x)` = `spread(x, via all, maxSteps 1)` — adjacency is `maxSteps 1`.
- bishop = the **union of four single-label spreads**, one per diagonal — `spread(here, via {NE}, enter "empty", land "empty-or-enemy")`, …NW, SE, SW — slide through empties, capture the blocker. A ray is a *single-label* spread: with one label the walk cannot turn a corner. (Following all four diagonal labels in one spread would instead flood a diagonal region — spike-corrected, §7.1.)
- Harmonies field = `spread(here, via all, enter "topColor == mine")` then count — connected region.
- Harmonies river = the shortest-path length between the river's two ends (a *diameter*), which needs `spread` to return reached-**distance**, not a component *count* — rulebook-corrected, §7.1. (Harmonies "islands", by contrast, *are* component-count.)
- Go group = `spread(stone, via orthogonal, enter "sameColor")`; liberties = `neighbors(group)` filtered empty.
- knight = `spread(here, via knightOffsets, maxSteps 1)` — a different edge set, same operator, no special case.

**Return type (Step-1 refinement).** `spread` returns a **distance-labeled reachable set** (node → first-reached step), not a bare set. The plain set is its keys; component size is `count`; a **path / river length** is the max distance (the Harmonies river forced this — §7.1). The enrichment is free in the same bounded traversal, so termination is unaffected.

**Why it stays general and not "board-shaped":** `spread` is to a relation what `count`/`sum` are to a flat set — a fold over edges. It is as useful to a non-spatial game (tech trees, influence networks, tableau adjacency) as to a board. That is the test it must keep passing.

**The termination unlock (this is the key technical point).** Closure over a *finite* relation is a monotone fixpoint: the reached set only grows, bounded by the number of cells, so it settles in ≤ |cells| steps, always. It is a fold over edges, not a `while` loop. **The engine's determinism and guaranteed-termination invariants survive intact.** This is why the earlier "flood-fill is unbounded iteration that breaks the termination guarantee" worry was wrong, and why adjacency (A) and traversal (B) are *one* primitive, not two difficulty tiers.

## 2. The boundary principle (keeper-grade — carve this in)

> **The engine may know geometry and graphs; it may not know games.**

A hex tiling, "reachable along an edge label," and "does the next state satisfy P" are general. A bishop, a ko, a river's point value are authored data. Geometry enters only as a thin generator that compiles down to the one general thing the core understands — a relation. The core never commits to Euclidean space, so it never becomes a grid engine; it is a graph engine with geometry plug-ins. A 3D board, a torus, a triangular grid later = add a topology expander, not a core change.

## 3. The two layers, and the honest cost split

### Layer 1 — the spatial half (GENUINELY CHEAP)

Covers Harmonies' look-around scoring (adjacency/region/line), Cascadia, checkers *movement*, and any adjacency/region/path scoring. (Harmonies' animal pattern-match is a separate open question — see §9 — not covered by `spread` alone.) Three additions, all data-driven:

1. **`relation`** — labeled directed edges over entities. "Tables, but typed as a graph." You do **not** hand-author 64×8 ray tables: give cells an opaque coordinate tuple and name a topology (`square4`, `square8`, `hex6`, or a custom edge-list). The engine expands coords → edges at compile time, labeling each edge by its generating offset (so "NE" and "forward-for-white" are free; direction is just an edge label). The engine learns "a hex tiling is these six offsets" — geometry, same category as knowing a die has six sides. It never learns a game.
2. **`spread`** — the operator in §1 (returns a distance-labeled reachable set — §7.1), usable in expressions/selectors.
3. **Param-ranging** — letting an action's target param range over a `spread` result (see §6, residual #2).

### Layer 2 — the look-ahead half (ONE REAL NEW CAPABILITY)

Covers Go (ko, suicide) and chess (check, checkmate, stalemate). It needs a **resulting-state condition**:

```
wouldHold(P after <this action>)
```

Apply the candidate action, evaluate a pure predicate P on the *resulting* state, reject the action if P holds. Checkmate/stalemate then fall out of the existing `LegalActions` (slice 3) for free the moment legality can see one ply: checkmate = `LegalActions` empty ∧ king attacked; stalemate = empty ∧ not attacked. No search tree. Depth-1 only.

**This is NOT a reuse of `canPay` — budget it as new.** This was the load-bearing correction, conceded by both analyses against the proposing agent's own first claim. The receipts, from this project's own tree:
- `06-core-loop.md`: "Both are pure functions of the state. Neither runs an effect or builds a trial state."
- `02-types.md`: "Conditions and expressions are pure. Their evaluator takes a read-only state and cannot produce a new one."
- `01-design.md`: "LegalActions(state) … evaluates conditions only. It never runs effects or builds trial states."
- `Legal.cs`: "Pure legality … neither running an effect nor building a trial state."
- `Costs.cs`: the `CostSolver` is "pure, read-only"; `Legal.cs` uses `solver.Feasible(ctx, m)` — a yes/no "does a completable plan exist," never an apply.

So `canPay` **proves a plan exists without producing a state**. `wouldHold` **must produce the next state and inspect it**. Different operations. The engine's `CheckLegal`/`LegalActions` are architected *against* building a trial state, in four places. `wouldHold` is a narrow, **opt-in** breach of that purity invariant: base legality (pseudo-legal = geometry via `spread`) stays pure and fast; only a *declared* king-safety clause takes the slow path; **non-spatial games pay nothing**.

It is not "build a simulator" either — `Apply` is already a pure `(game, state, action) → state`, so one legality clause calls the `Apply` that exists. The blast radius is bounded. But see §4 for two costs that bound *when* it can be built.

## 4. Two costs on Layer 2 that constrain scheduling

1. **`wouldHold` depends on slice 7 (hard ordering constraint).** It must test the *settled* next state: a pawn reaching the back rank promotes (a triggered effect) **before** you ask "am I in check?". So the probe runs `Apply` **plus the trigger/settle cascade**. You literally cannot build `wouldHold` correctly before the event engine (slice 7) exists. The look-ahead half is a **post-slice-7** item — a concrete technical reason, not a preference.
2. **`wouldHold` is only well-defined for fully-determined actions.** Check-detection is fine (concrete moves). But an action with unresolved interactive sub-choices has no single "resulting state." **Name this boundary before the freeze**, or the vocabulary over-promises: `wouldHold` requires a fully-determined action; anything with sub-choices needs a stated resolution policy (or is disallowed). DECISION PENDING — decide in prose before slice 9.

## 5. The three invariants to freeze (decide before slice-9 freeze)

These are the parts the freeze actually closes the door on. State them now.

1. **No condition may query the action space.** This is what makes stratification automatic instead of policed. The existing purity invariant *already* prevents the feared infinite regress ("a legality predicate that calls `LegalActions` which calls legality…"), because conditions are pure and have no `LegalActions` primitive — they cannot reach into the legality layer at all. King-safety written as a pure `spread` over the trial state ("king's square ∈ enemies' attack closure") never recurses. The **one** way you'd break it: a condition that asks about the legal-action set. Checkers' mandatory-capture will tempt you exactly there ("if a capturing action is legal, non-captures are illegal"). **The enforceable rule: express "a capture exists" as a pure `exists` over a `spread`, never as "does any capture action pass legality."** Hold this line and stratification is free.
2. **`wouldHold` requires a fully-determined action** (from §4.2). Resolution policy for sub-choices named explicitly, or such actions disallowed under `wouldHold`.
3. **`wouldHold` is post-slice-7** (from §4.1). It runs the settle cascade, so it cannot predate the event engine. Leave room for its hooks at freeze; build the capability after 7.

## 6. Honest residuals

- **Residual #1 — `wouldHold` is new, costs as new** (§3, §4). The elegant confirmation that it is the *right* primitive: Go's ko and suicide need the exact same "predicate on the resulting state," and **ko reuses the state hash the engine already computes** (`Hash(GameState)`). A primitive that independently falls out of two unrelated games (chess check, Go ko) is the right primitive. But both are gated on building `wouldHold` — so it is one new capability amortized across chess + Go, not two cheap things. **UPDATE (§7.3): prototyped — confirmed new (legality now builds a trial state), but narrow/opt-in (all 187 pre-existing tests unchanged). And the recursion ran deeper than §5.1 foresaw: the trial's own turn-advance re-enters legality, so the trial must run effect+settle only.**
- **Residual #2 — param-ranging is the single riskiest interface.** Letting a target param range over a `spread` result is where the new primitive reaches *out of expressions and into the frozen choice/legality core* (`Bindings → Check → Options → the pick-loop`, slices 3–5). Receipt: `Legal.cs` throws `NotSupportedException` on any action with params today, so per-param candidate binding is exactly the surface `spread` must plug into. This is the one place prose reasoning is least trustworthy; prototype it directly (§7). **UPDATE (§7.2): prototyped — and prose was indeed wrong, in the *safe* direction. Targeting flows through `ResolveSelector`, not action params, so `spread` is a new selector source that touches none of `Legal.cs`/`Choices.cs`/the pick-loop. Residual #2 is downgraded.**
- **Residual #3 — the `enter`/`land` distinction in `spread` is load-bearing.** It is what makes "slide through empties, capture the blocker" work. Get that interface right and rays, regions, and jumps all share it. Get it wrong and the whole primitive wobbles.
- **Perf is a non-issue.** Checkmate = my pseudo-moves × a king-attack check. Depth-1, dozens of moves. Not a search explosion. Deep search stays an **agent/MCP concern**, which is what keeps "zero game-specific code" true — the design already draws that line.

## 7. Validation plan — prove the cheap part before the expensive part

Each game adds exactly one new mechanism, in increasing architectural depth, so cost is learned incrementally. **Prove the data primitive before touching any control surface.**

| Step | Game / spike | Adds | Touches frozen core? |
| --- | --- | --- | --- |
| 1 | **Harmonies `spread` spike — ✅ DONE 2026-11-17 (§7.1)** | `relation` + `spread` in **scoring expressions only** | **No.** Zero legality/action-space changes. |
| 2 | Checkers | current-state legality `exists` (mandatory capture) + first param-ranging | **Param-ranging ✅ proven 2026-11-17 (§7.2)** — far cheaper than feared; no look-ahead |
| 3 | Go | resulting-state condition (ko via existing hash, suicide) — first `wouldHold` | **`wouldHold` ✅ proven 2026-11-17 (§7.3)** — real new capability, narrow/opt-in; requires slice 7 |
| 4 | Chess | only the pseudo/legal split for recursion-bounding | Yes |

**Step 1 is nearly free, earns this doc, and proves `spread`'s shape** (can `enter`/`land`/`via` express fields, rivers, islands, building-adjacency?). Crucially it touches **neither** freeze-blocking risk.

**But — and both analyses agree on this — a green Harmonies spike does NOT retire the freeze risk.** Harmonies-scoring deliberately avoids both the things the freeze closes the door on. And armchair reasoning about the look-ahead half has *already misfired once* (the `canPay` error). So before the slice-9 freeze lands, also poke the two core risks directly:
- a throwaway **param-ranging** spike (target ranges over a `spread` set);
- a minimal **`wouldHold`** (necessarily after slice 7).

Those are where the freeze actually matters and where prose has proven unreliable. Do not let a pretty Harmonies prototype convince you the core-integration risk is retired.

### 7.1 Step 1 results — PASS (2026-11-17)

Throwaway C# spike (in the session scratchpad, **not** `src/` — respects the gated build). One generic `Spread(seed, via, enter, land, maxSteps)` with **zero game vocabulary**, plus the four look-around scorings authored as data over it. **6/6 hand-computed asserts green.**

- **The primitive holds.** Building-adjacency (neighbours' distinct colours ≥3 → 5), yellow fields (region + size→pts), blue rivers (region + size→pts), and region-count all reduced to `Spread` + ordinary reductions (`count`, `countDistinct`, a size→points table). `Spread` names no colour, field, river, or "Harmonies" — the generality test passes.
- **New, load-bearing finding — `via` is the ray/region knob.** Following *all* labels in `via` = connectivity (a flood-fill region; corner-turning is correct). A **straight ray is a SINGLE-label `spread`** — with one label there is no corner to turn. A sliding piece (bishop) is the **union of per-direction single-label spreads**, *not* one spread over all four diagonals (that would flood a diagonal blob). No `straight` flag, no second operator needed. §1's bishop line is corrected to match.
- **`spread` returns a set; scoring is reduction over it.** The operator stays a pure set-returning fold; `count`/`countDistinct`/table-lookup live in the scoring expression — as hoped (§1).
- **Partition scoring is `spread` inside a dedup loop.** A single-group query (one region, a piece's neighbours) is one `spread`. Per-group scoring (fields/rivers *total*) is `forEach` cell + `spread` + a visited-set accumulator. Both clean, but per-group needs the accumulator — a small requirement on how `forEach` and `spread` compose.
- **enter≠land confirmed general — but NOT by Harmonies.** Harmonies only uses enter==land (regions) or maxSteps=1 (neighbours). The asymmetric case (slide-through-empty, land-on-empty-or-enemy, stop-at-blocker) was exercised only by a deliberately-added bishop probe, which passed. This confirms §7's warning: a green Harmonies run does not test residual #3 — its real test is the checkers/chess rung.
- **Confirmed:** `Spread` is pure/read-only and terminates by construction (the visited set only grows, bounded by |cells|) — candidate **4th freeze invariant** for §5.
- **RESOLVED — the river rule (rulebook, 2026-11-17).** Harmonies water has two board sides. **Side A (River):** score = tokens on the **shortest path between the river's two ends** (ends included), *best river only*, +4 per token beyond 6; a branch is excluded ("not part of the shortest path"). This is a **path / diameter** computation — `spread`-returns-a-set is **insufficient** (the Step-1 set model scores the 7-token blob as 7; the real answer is 6 → 15). **Side B (Islands):** count of non-blue regions separated by blue, 5 each — plain **component-count**, which the set-`spread` already does. **The fix, now demonstrated:** `spread` returns a **distance-labeled** reachable set (node → BFS depth); river length = component diameter via a double-sweep of distance-spreads. The spike reproduces the rulebook's 15-point example exactly (now 8/8 asserts). This is a refinement of the operator's *return type*, not a new primitive — still bounded, monotone, terminating. **Caveat:** only the *water* page is verified; trees/mountains/fields/buildings/spirit-animal scoring remain modelled-but-unconfirmed.

Net: Layer 1's data primitive is validated as small and general. The next rung (checkers) is where param-ranging (residual #2) and the enter≠land asymmetry first meet the frozen core.

### 7.2 Step 2 results — param-ranging PROVEN, residual #2 is LOWER risk (2026-11-17)

Done on branch **`spike/param-ranging`** (isolated off `engine/slices-6-9`; discard the branch to revert). **Build clean (0 warnings); full suite green — 187 tests (+1).**

**Key finding — residual #2 was over-stated.** The `Legal.cs:98` `NotSupportedException` on action params is a **red herring**: targeting in this engine is *not* done via action params. Every `chooseEntity`'s candidates come from **`Evaluator.ResolveSelector`** (`ResolveTarget(env, ce.From)`, `Choices.cs`), the one function the choice / Options / `LegalActions` path all call. So `spread` is just a **new selector SOURCE** — it flows through that path transparently, with **zero changes to `Legal.cs`, `Choices.cs`, or the pick-loop** — and it reuses the existing `tables` adjacency (the same slot-row shape `slotIn` reads via `TableRow`). Param-ranging is real but far cheaper than "the single riskiest interface."

**What the spike proves:** a `spread` selector authored in JSON → compiled → resolves a bounded graph closure over a `tables` adjacency; `maxSteps 1` = seed + immediate neighbours, `maxSteps 2` = the whole reachable path — through the exact `ResolveSelector` the choice machinery uses. Pure and terminating; `enter`/`land` carried as conditions on `$it`.

**Affected files (what the freeze would absorb):**

| File | Change |
| --- | --- |
| `Definitions/Selectors.cs` | + `SpreadSpec` record; + `Spread` field on `Selector` (**defaulted null** — existing constructors untouched) |
| `Definitions/Json/VocabularyJson.cs` | + `"spread"` selector key; read/write in `ReadSelector`/`WriteSelector`; + `ReadSpreadSpec`/`WriteSpreadSpec` (mirrors `slotIn`) |
| `Core/Engine/Evaluator.cs` | + `spread` source branch in `ResolveSelector`; + `ResolveSpread` closure (List + `ImmutableSortedDictionary` only — `HashSet`/`Dictionary` are **banned** for determinism) |
| `tests/…/VocabularyRoundTripTests.cs` | `SelectorFullShape` now round-trips a `SpreadSpec` |
| `tests/…/SpreadSpikeTests.cs` | **new** — the end-to-end proof |
| **UNTOUCHED** | `Legal.cs`, `Choices.cs`, `Machine.cs`, the pick-loop — the feared interface needed no change |

**Not yet built (noted):** direction-labelled rays (the §7.1 single-label-`via` trick needs per-direction tables or labelled edges; this spike used undirected slot-adjacency); a full playable game driving `LegalActions` to a pending `chooseEntity { from: {spread} }` (proven at the `ResolveSelector` level, which *is* the function that feeds Options/`LegalActions`); the topology→relation compiler (§3.1 — the adjacency here is a hand-authored `tables` row). `wouldHold` (Layer 2) is still untouched and remains the one real new capability (§3, §4).

### 7.3 Step 3 results — `wouldHold` PROVEN; recursion was subtler than §5.1 (2026-11-17)

Done on branch **`spike/wouldhold`** (isolated off `engine/slices-6-9`; discard to revert). **Build clean (0 warnings); full suite green — 187 tests, all pre-existing tests unchanged.**

**The capability works, and it is genuinely new.** A `wouldHold(P)` legality condition applies the candidate action to a trial state and evaluates P on the *settled* result. The test: two actions with the **identical** effect (`+1 danger`) differ in legality purely by their wouldHold threshold — so the decision comes from the resulting state. Confirmed **not** a `canPay` reuse — legality now builds a trial state (residual #1). But a **narrow, opt-in breach**: all 187 existing tests pass untouched; a game with no wouldHold pays nothing.

**New finding — stratification is subtler than invariant §5.1.** §5.1 said "keep the predicate out of the action space and the regress can't be authored." True but **insufficient**: the first run **stack-overflowed**. Bypassing the `Legal.Check` gate on the trial apply was not enough, because the trial's *own* `Run` → turn `Advance` → `Legal.MainActions` re-entered legality → `wouldHold` at depth 0 → re-applied → ∞. **Fix: a wouldHold trial runs the effect and its settle cascade ONLY (`Run(settleOnly)`), stopping before the end-check and the turn advance** — which is also *semantically* righter (the predicate should see "the state after my move settles," not "after the opponent's turn begins"). **Freeze invariant to record: a wouldHold trial runs no turn-structure / legality — only the effect and its settle.** (A depth-1 guard in the evaluator is a second, belt-and-suspenders bound.)

**Confirmed dependencies/properties:** the trial runs the **settle cascade** (effect + triggers), so wouldHold genuinely could not predate slice 7 (§4.1). Immutability held — the trial did not leak (real `danger` stayed 0). Checkmate/stalemate would fall out of the existing `LegalActions` (§3) once a king-safety wouldHold exists.

**Affected files:**

| File | Change |
| --- | --- |
| `Definitions/Conditions.cs` | + `WouldHoldCond` |
| `Definitions/Json/VocabularyJson.cs` | `wouldHold` read/write in `ReadCondition`/`WriteCondition` |
| `Core/Engine/Machine.cs` | + `ApplyForLookahead` (gate-less trial); + `Run(settleOnly)` stop |
| `Core/Engine/Evaluator.cs` | ctor gains `candidateAction`/`lookaheadDepth`; + `EvalWouldHold` (depth-1 bound) |
| `Core/Engine/Legal.cs` | pass the candidate action to the Evaluator (`Check` + a per-candidate Evaluator in `EnumerateTurnActions`) |
| `tests/…/WouldHoldSpikeTests.cs` | **new** — the proof |

**Caveats (noted):** `EnumerateTurnActions` now builds a per-candidate `Evaluator` so a wouldHold trials the right action — for games *without* wouldHold that is a minor extra allocation a real impl would gate on "the require mentions wouldHold." The `Evaluator → Machine.ApplyForLookahead` call is the documented layering cycle (the opt-in breach). Not built: a real check/checkmate (needs a king-safety predicate via `spread` — Layers 1 + 2 together, which these two isolated branches don't yet combine).

## 8. Scope decision — DECIDED 2026-11-18

Adjacency/region games are a current goal, so **Layer 1 (`spread`) is now on the mainline** (`engine/slices-6-9`, commit `02cf4e8`): the set-returning closure over `tables` adjacency, resolved as a selector source, with tests. It enables Harmonies look-around scoring, Go groups, checkers movement, and Cascadia-style tile adjacency as pure authoring.

**The reframe the spikes earned:** the whole extension is *additive* — new selector / condition types, existing semantics untouched (every pre-existing test stayed green across all three spikes). So the freeze is **not a cliff**: a later piece *adds*, it does not rewrite. That is why the deferrals below carry no risk.

- **Landed — Layer 1 core:** `spread` — adjacency, regions, component-count, param-ranging, over hand-authored `tables` adjacency rows.
- **Deferred, additive follow-ups:** (a) distance-returning `spread` for path/river scoring (Harmonies *Side A* rivers only — *Side B* islands already work via component-count); (b) the topology→relation compiler (coords + `square4`/`hex6`/custom → edges, so boards need not be hand-authored row by row).
- **Reserved — Layer 2 (`wouldHold`; Go/chess check):** proven and narrow/opt-in (§7.3), but it breaches the purity invariant and touches the legality hot path, so it is a deliberate build gated on chess/Go becoming a target — not now. Its one open question is answered: `wouldHold` requires a fully-determined action (§5.2). The two spike branches (`spike/wouldhold`, and the superseded `spike/param-ranging`) can be discarded once this is noted.

## 9. Open questions

1. Which rung are we actually reaching for — "adjacency/region games like Harmonies and Cascadia" (Layer 1, pursue it) or "chess and checkers specifically" (Layer 1 + Layer 2, bigger, post-slice-7)? This sets how much hook-room the freeze must leave.
2. Resolution policy for §4.2 / invariant #5.2: do sub-choice actions get a resolution policy under `wouldHold`, or are they disallowed? Decide in prose before slice 9.
3. Does the slice-9 freeze leave hooks for Layer 2, or stay strictly Layer 1 with Layer 2 deferred to a later minor version?

---

*Provenance: direction and `spread` primitive from an agent review of the slice-6 tree; the A=B / termination unlock and the `canPay`-vs-`wouldHold` correction from a second analysis; both converged after cross-checking this project's source. Residual costs (#1 new-capability, #2 param-ranging) and the Harmonies-first-but-don't-trust-it validation plan are the corrected scope. All of it provisional until §7 spikes run.*
