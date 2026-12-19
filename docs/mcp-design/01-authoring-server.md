# MCP 01 · Job B authoring server — specification

This is the **implementation specification** for the first MCP server we ship:
the **Job B "design collaborator"** — an agent that *builds and tunes a game
definition* (it does not play). It does for the MCP layer what
`ui-design/01–04` did for the UI: it locks the tool surface, the session model,
the V1 scope, and the project boundary, so the server is wiring rather than a
redesign.

It is **additive** and depends only on the frozen engine as documented in the
engine reference (`engine/00-overview.md` through `engine/04-testing.md`, the
bare-path docs). Where this doc names an engine behaviour it is verified against
that reference; where it names a *suggested* tool it is the concrete form of the
"mapping for the MCP designer" already sketched in `engine/04-testing.md`. The
stance doc `engine-design/10-mcp-and-ui.md` still holds: the MCP server and the
UI are two front-ends on one engine surface, and Job B drives the **same**
authoring surface the UI's co-author seam will.

## 0. The decisions this doc makes

Stated up front so they can be reacted to; each is justified below.

1. **Ship Job B first; Job A is a named, deferred seam.** One
   `TabletopEngine.Mcp` project hosts the authoring tools now. The play tools
   (`view_state` / `list_moves` / `play_move`) are named in the surface and
   stubbed out, so Job A attaches later with no restructure.
2. **The server owns a workspace, keyed by id.** A workspace is one in-memory
   `GameDefinition` plus its provenance (where it loaded from, its current
   `DefinitionHash`). Edit / read / validate / test tools reference the
   workspace id; the agent never re-sends the whole definition.
3. **Edits are element-level, by path.** `read_element(path)` /
   `write_element(path, json)` / `delete_element(path)` operate on one
   card / action / procedure / zone at a time, keyed by the **same path scheme
   the validator's diagnostics use**. "One card = one small diff" is the folder
   model's native grain and the right grain for "vibe-code a card".
4. **V1 is the full author loop.** Discovery → read → mutate → validate → test
   (fuzz / scenario / balance). The loop is the product; a server that can edit
   but not test-drive is half of Job B.

## 1. What Job B is (and is not)

**Job B is the agent as author.** The human says *"add a Crane-style discount
that reduces construction cost by 3 and discards itself"*; the agent writes the
JSON, validates it at the exact path, fuzzes the draft to confirm it still
terminates and conserves components, and reports back — in structured results,
not parsed prose. The slogan from the UI docs holds: **the model drafts, the
engine referees.**

It is **not** the agent as player. Job B never calls `View` / `LegalActions` /
`Apply` to sit in a seat. (It *does* call `Simulator`/`BalanceLab`, which play
thousands of games headless with the built-in `RandomAgent` — but that is
*testing a definition*, not an agent taking a turn. The distinction matters for
the surface: Job B needs no per-seat view redaction, no "whose decision is it",
no play-session state.)

Why Job B first: it is the **differentiated** half (per
`engine-design/10-mcp-and-ui.md`) — the clearest reason the server is worth
having beyond "agents can play" — and it is the surface the authoring UI's V2
co-author seam reuses verbatim, so speccing it now de-risks that seam.

## 2. The authoring surface this wraps

Everything Job B does is a call into two frozen assemblies. This is the ground
truth the tools sit on; nothing here adds engine capability.

| Capability | Engine call | Reference |
| --- | --- | --- |
| Load a definition folder | `DefinitionJson.ReadDefinitionFolder(path, out report)` | `engine/03-authoring.md` §1 |
| Load from an in-memory file map | `DefinitionJson.ReadDefinition(map, out report)` | §1 |
| Serialize a definition (bundle) | `DefinitionJson.WriteDefinition(def)` | §1 |
| Serialize to a file map | `DefinitionJson.WriteDefinitionFiles(def)` | §1 |
| Validate (semantic) | `DefinitionJson.Validate(def)` → `ValidationReport` | §10 |
| Validate files (parse + semantic) | `DefinitionJson.ValidateFiles(map)` | §10 |
| Stable identity | `DefinitionJson.HashDefinition(def)` | §11 |
| Editor schema | `DefinitionJson.ExportSchema()` | §11 |
| Op catalogue (the op truth) | `OpCatalog.All` / `OpCatalog.Get(name)` | §3 |
| Fuzz a draft | `Simulator.Fuzz(engine, games, seed, opts)` → `FuzzReport` | `engine/04-testing.md` §3 |
| One recorded game | `Simulator.Play(engine, setup, agents, opts)` → `GameRecord` | §2 |
| Scenario test | `ScenarioRunner.Run(engine, scenario)` → `ScenarioResult` | §5 |
| Balance pass | `BalanceLab.Run(...)` → `BalanceReport.Summarize(...)` → `ToJson()` | §6 |
| Replay a record | `Replayer.Replay(engine, record)` → `ReplayResult` | §4 |

Two machine surfaces are the stable ground to build on, called out in
`engine/04-testing.md`: **`BalanceReport.ToJson()`** (deterministic, timing-free)
and **`GameJson.WriteRecord` / `ReadRecord`**. The text renderings are for
humans; Job B tools return the JSON.

The CLI (`TabletopEngine.Cli/Program.cs`, five commands) is the **reference
wiring** — each MCP tool is one CLI-command-equivalent library call sequence.
A Job B tool call and a CLI invocation differ only in that the tool holds the
definition in a workspace instead of re-reading the folder each time.

## 3. The session model: workspaces

The server holds a map of **workspace id → Workspace**. A workspace is the unit
the agent authors against.

```
Workspace {
  id            : string            // server-assigned, returned by open/create
  definition    : GameDefinition    // the live, in-memory definition
  origin        : string?           // the folder it loaded from, if any
  hash          : string            // DefinitionJson.HashDefinition(definition), recomputed on every mutation
  lastParse     : ValidationReport? // parse diagnostics from the last load, if loaded from JSON
  lastValidate  : ValidationReport? // cached result of the last validate call
  dirty         : bool              // mutated since last save-to-disk
}
```

Design points:

- **One definition, many tool calls — the engine discipline, pushed up.** This
  is the same "one definition in memory, pure functions over it" model the
  engine and the UI (`ui-design/01`) run on. The agent mutates the workspace's
  definition through element edits; every mutation is a pure
  `GameDefinition → GameDefinition` step, and the server recomputes `hash` after
  each.
- **The workspace is in-memory and authoritative during a session.** Disk is
  touched only by explicit `open_workspace` (read) and `save_workspace` (write).
  This sidesteps the stray-`.json`-breaks-validate gotcha
  (`engine/03-authoring.md` §1): the agent edits the in-memory `GameDefinition`,
  which has no notion of stray files, and a save writes a clean file map via
  `WriteDefinitionFiles`.
- **Hash is the version spine, surfaced for free.** Every mutation and every
  save reports the new `DefinitionHash`. This is the same identity the UI docs
  make first-class for "which version did my playtesters play" — the server
  hands it back on every state-changing call so an agent (or the human watching)
  always knows which version a validate/fuzz/balance result pertains to.
- **Lifecycle.** Workspaces live for the server process (or until
  `close_workspace`). A V1 server may cap concurrent workspaces at a small
  number; a single-user desktop context (the UI's `ui-design/02` platform
  decision) realistically holds one.

### Why not the alternatives

- **Stateless (pass the whole definition each call)** keeps the server trivially
  restartable, but a real Everdell-sized definition is large, and the agent
  would re-send it on every `write_element` → `validate` → `write_element`
  cycle. The authoring loop is many small edits; the payload cost dominates.
  Rejected for V1; the server *can* expose a stateless `validate_definition(def)`
  convenience without making it the primary model.
- **Filesystem-as-session** (tools read/write `games/<id>/` directly) is natural
  for an agent also shelling the CLI, but it reintroduces the stray-file gotcha
  on every scratch write, and concurrent edits race. `save_workspace` gives the
  agent the on-disk artifact when it wants it, without making the disk the
  live model.

## 4. The tool surface

Five groups, mapping to the stages of the author loop. Tool names are the
suggested V1 contract; shapes are the concrete form of the
`engine/04-testing.md` mapping. Every state-changing tool returns the new `hash`
and the current validation summary, so the agent never edits blind.

### Group 1 — Workspace lifecycle

| Tool | Args | Returns |
| --- | --- | --- |
| `open_workspace` | `path` (a game folder) | `{ workspace_id, hash, parse: Diagnostic[], sections: string[] }` |
| `create_workspace` | `game` (minimal `{id,name,seats,…}`) | `{ workspace_id, hash }` — a new, nearly-empty definition |
| `save_workspace` | `workspace_id`, `path?` | `{ path, files: string[], hash }` — writes a clean file map via `WriteDefinitionFiles` |
| `close_workspace` | `workspace_id` | `{ ok }` |
| `list_workspaces` | — | `{ workspaces: [{id, origin, hash, dirty}] }` |

`open_workspace` surfaces the **parse** diagnostics immediately (a stray file,
an unknown section, malformed JSON — `engine/03-authoring.md` §10). A definition
that parses with errors still opens; the agent sees exactly what to fix.

### Group 2 — Discovery (what can I author?)

Read-only; workspace-independent. These are the agent's "read the manual" tools,
and they are the single biggest ergonomic win over "write JSON blind + shell the
CLI".

| Tool | Args | Returns |
| --- | --- | --- |
| `describe_vocabulary` | `op?` (one op, or all) | From `OpCatalog`: each op's name, group (control/choice/change), every field with type, **which fields are references** (→counter/→proc/→event/→ability) and **which bind** a variable, and which engine events it emits. |
| `get_schema` | — | `DefinitionJson.ExportSchema()` (JSON Schema). |
| `describe_events` | — | The 16 fixed engine events with payloads (`engine/03-authoring.md` §7), so the agent knows what it can listen for. |
| `describe_diagnostics` | — | The diagnostic codes the validator actually emits, each with its meaning — so the agent can interpret a validate result. |

**Rely on `describe_vocabulary` (OpCatalog), not `get_schema`, for op detail.**
`engine/03-authoring.md` §11 is explicit: `ExportSchema()` is shallow — it
models sections and the op-name enum, not op field shapes or the
selector/expr/condition unions. `describe_vocabulary` is the authoritative op
reference because `OpCatalog` *is* the source the parser/validator/exporter read.
`get_schema` is a lightweight editor hint, offered for completeness.

### Group 3 — Read the definition under construction

| Tool | Args | Returns |
| --- | --- | --- |
| `list_elements` | `workspace_id`, `section?` | The ids/paths of every authorable element (every entity, action, procedure, zone, counter…), grouped by section — the navigable map of the definition. |
| `read_element` | `workspace_id`, `path` | The JSON of the element at `path` (e.g. `entities/crane`, `actions/1`, `procedures/playCard`). |
| `read_definition` | `workspace_id` | The whole definition as the canonical bundle (`WriteDefinition`) — an escape hatch for whole-file reasoning. |

Paths use the validator's scheme (`engine/03-authoring.md` §10): map sections by
key (`entities/crane`), array sections by index (`actions/1`), effect trees by op
path (`.../steps/1`, `.../then`, `.../options/0/effect`).

### Group 4 — Mutate the definition

The heart of Job B. Every mutation applies a pure
`GameDefinition → GameDefinition` step, recomputes `hash`, **re-validates**, and
returns the validation delta — so the agent sees the consequence of each edit
at its path, immediately.

| Tool | Args | Returns |
| --- | --- | --- |
| `write_element` | `workspace_id`, `path`, `json` | Creates or replaces the element at `path`. `{ hash, diagnostics: Diagnostic[], new_or_changed: path }` |
| `delete_element` | `workspace_id`, `path` | Removes the element. `{ hash, diagnostics }` |
| `write_section` | `workspace_id`, `section`, `json` | Replaces a whole section (the coarse escape hatch — all entities, all actions). `{ hash, diagnostics }` |

The return's `diagnostics` is the **full** current `ValidationReport`, not just
deltas — cheap (validate is pure and fast, `engine/03-authoring.md` §10), and it
means the agent always has the complete picture after a write. If the agent
wants only the new element's problems it filters by path prefix.

> **Implementation note — how a path write lands in `GameDefinition`.** The
> definition is immutable records; a `write_element` rebuilds the containing
> section with the one element replaced (map sections by key; array sections by
> index or append) and returns a new `GameDefinition`. This is the same
> structural-sharing edit the UI's command-stream spine performs
> (`ui-design/02`); the two share this apply-point conceptually, which is what
> lets the UI's agent-as-command-source seam reuse exactly these semantics later.

### Group 5 — Validate & test (does it work? is it any good?)

| Tool | Args | Returns |
| --- | --- | --- |
| `validate` | `workspace_id` | The full `ValidationReport` (`Diagnostic[]`, each with code + path) plus `is_valid`. |
| `fuzz` | `workspace_id`, `games?`, `seed?`, `opts?` | `FuzzReport` as JSON: failures (each a replayable `GameRecord` + reason), `nodes_never_reached` (dead content), worst step/trigger counts. |
| `scenario` | `workspace_id`, `scenario` | `ScenarioResult`: pass + failures by id. The per-card test the agent authors alongside a card. |
| `balance` | `workspace_id`, `games?`, `seed?`, `only?`, `opts?` | `BalanceReport.ToJson()`: seat win-rate + Wilson intervals, length distribution, score composition, declared-metric summaries, coverage → dead cards. Integrity section non-empty ⇒ a logic flaw. |
| `replay` | `workspace_id`, `record` | `ReplayResult`: `diverged_at`, final hash. Reproduce a flagged game. |

`fuzz` and `balance` each build a `GameEngine` from the workspace's definition
via `GameEngine.Load` (which validates first — a definition that fails `validate`
cannot be loaded, so the tool returns the load diagnostics rather than running).
These tools are **slow for big games** — `engine/04-testing.md` records
Everdell at ~330–535 ms/game, ~173 actions/game. V1 implication: `fuzz`/`balance`
take an explicit `games` count, default to a **quick draft (hundreds)**, and a
deep check (thousands) is opt-in. A long-running MCP call should stream or
return a handle; the simplest V1 is a synchronous call with a modest default and
a documented "this scales to minutes at 10k games" note. (This mirrors the UI's
"quick draft vs deep check" distinction in `ui-design/01`.)

### The seam: Job A, named and deferred

The play tools are part of the surface's *shape* but **not implemented in V1**.
Naming them now fixes the boundary so Job A attaches with no restructure:

| Tool (deferred) | Engine call | Note |
| --- | --- | --- |
| `view_state` | `GameEngine.View(state, viewer)` | Serve `PlayerView`, never `GameState` — the hard rule for an agent-as-player (`engine/02-play.md`). |
| `list_moves` | `GameEngine.LegalActions(state)` | The answers to the pending decision. |
| `play_move` | `GameEngine.Apply(state, action)` | One pick; a turn is several calls (the one-pick model). |

Job A needs a **play-session** store (a live `GameState` + whose-decision-it-is)
distinct from the authoring workspace — hence a separate build, deferred. The
`TabletopEngine.Mcp` project hosts both; V1 ships only Group 1–5.

## 5. The author loop, worked

The canonical Job B session, to prove the surface closes the loop (the same way
`engine/05-everdell-duo-definition.md` worked an example to prove the engine
design). Human, in a chat or the UI's side panel: *"Add a Crane-style discount:
a construction card that reduces construction cost by 3 and discards itself when
used."*

1. `describe_vocabulary(op: "pay")` and the agent recalls cost modifiers live on
   abilities (`engine/03-authoring.md` §5–6), not the `pay` op — it reads the
   `costModifier` shape it already knows.
2. `read_element(ws, "entities/crane")` — is there a Crane already? If authoring
   fresh, `list_elements(ws, "archetypes")` to find the `construction` archetype
   to `extends`.
3. `write_element(ws, "entities/newCrane", { "extends": ["construction"],
   "cost": {…}, "abilities": [{ "type": "costModifier", "id": "newCrane",
   "group": "star", "appliesTo": { "where": { "type": "construction" } },
   "change": { "type": "reduce", "any": 3 }, "price": { "giveUp": [ … ] } }] })`.
   - Returns `hash` + diagnostics. **The agent catches the `$this` footgun here**
     (`engine/03-authoring.md` §4.1): it must author the self-discard give-up as
     a *selector* for the carrier, not `"from": "$this"` (which resolves empty —
     a silently free discount). This is exactly the kind of gap
     `describe_diagnostics` and the agent's knowledge of the reference doc let it
     avoid, where a blind JSON write would not.
4. `validate(ws)` — clean? The report is path-precise, so any error points at
   `entities/newCrane/abilities/0/price/...`.
5. `fuzz(ws, games: 500)` — does the game still terminate and conserve
   components with the new card? `nodes_never_reached` tells the agent whether
   random play even exercised the discount.
6. `balance(ws, games: 1000)` — is the card dead weight or dominant? The
   composition and coverage sections answer "is it played, and does it swing the
   seat win-rate".
7. The agent reports: "Added `newCrane`; validates clean; 500-game fuzz is
   invariant-clean; it's reached in ~X% of games." The human tweaks the cost;
   back to step 3. `save_workspace(ws)` when satisfied.

Every step returns a **structured, deterministic, replayable** result, so the
agent narrates findings rather than scraping CLI text — the Job B property
`engine/04-testing.md` calls out.

## 6. What the agent must be told (surfaced via tools or docs)

The authoring doc's gotchas are not edge cases for an authoring agent — they are
the daily footguns. The server earns its keep by making them visible. Three
carry into the spec:

- **`describe_diagnostics` is mandatory discovery**, not optional, because the
  value of the tight validate loop is only realized if the agent can interpret
  codes and paths.
- **The known-inert / known-latent behaviours must be in the server's own tool
  docs** (the descriptions the MCP client shows the agent), since `validate`
  will *not* catch them: `checks.expect` is never evaluated (use an `invariant`);
  a bare `$var` in a `where`/`emit` arg is matched literally (prefer the object
  form); `$this` as a give-up target resolves empty; `turnSkipped` isn't a
  recognized trigger event; a stray `.json` breaks a *folder* load (mitigated
  here because the workspace edits in memory and saves clean). All are in
  `engine/03-authoring.md` "Known gaps".
- **Validation is a representative slice, not total** (`engine/03-authoring.md`
  §10): scope errors, most in-effect references, and `invoke` ability names are
  *not* statically caught — they fizzle at run time. So `validate` passing is
  "structurally sound", and **`fuzz` is the real correctness net**. The server
  must not let an agent treat `is_valid: true` as "correct" — the two-tier
  "structurally valid vs fuzz-clean" honesty the UI docs insist on applies
  identically here.

## 7. Project & transport

- **Project:** `TabletopEngine.Mcp`, referencing `TabletopEngine.Testing` (and
  transitively `Core` + `Definitions`) — the same reference shape as
  `TabletopEngine.Cli`, per `engine/01-design.md` project layout ("the CLI, the
  MCP server and the UI can all run simulations"). Built on the
  **`ModelContextProtocol` NuGet SDK**, the intended path from
  `engine-build-brief.md`.
- **Transport:** stdio is the V1 default (a single desktop user, the
  `ui-design/02` platform; a local engine in-process). HTTP is a later option if
  a hosted/multi-client context appears. The spec does not require it.
- **Not in V1:** auth, multi-tenant isolation, and the shared-session plumbing
  that `engine-design/10-mcp-and-ui.md` flags for *tandem* mode (UI + agent on
  one live definition). V1 Job B is a standalone author loop; tandem is the UI's
  V2 seam, and it attaches by pointing this server's workspace store at the same
  definition the UI holds — named here, not built.

## 8. V1 acceptance

Job B V1 is done when an agent can, through these tools alone and with no file
editing of its own:

1. `open` the Everdell folder, see its parse status and section map;
2. `read` and `write` individual cards/actions, each re-validated at its path;
3. author a **new** card end-to-end (the §5 worked loop) that `validate`s clean;
4. `fuzz` and `balance` the result and read structured reports;
5. `save` a clean file map back to disk whose `hash` it can report.

The proving ground is the same corpus the engine reference uses: Everdell Duo
(the full case), Crazy Eights, and the fixtures. If an agent can add a card to
Everdell and confirm it fuzz-clean without touching a file by hand, the server
is the Job B tool the stance doc promised.

## Open / to decide at build time

- **Async for long `fuzz`/`balance` runs.** V1 can be synchronous with a modest
  default `games`; a streaming/handle form is the obvious follow-up if 10k-game
  runs in-call prove awkward. Not a blocker.
- **Scenario authoring ergonomics.** `ScenarioRunner` takes a full starting
  `GameState` (`engine/04-testing.md` §5). An agent authoring a scenario needs a
  way to build that state — likely `create_workspace` → `NewGame` → a patch, or
  a scenario-builder helper. Left to the build; it does not change the surface.
- **Whether `get_schema` earns its place** given `describe_vocabulary` is the
  authoritative op source. Keep it for editor-style clients; drop if unused.