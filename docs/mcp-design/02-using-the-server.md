# MCP 02 · Using the Job B authoring server

A practical guide to the **TabletopEngine authoring MCP server** (`src/TabletopEngine.Mcp`)
— how to run it, how to connect a client, and every tool it exposes. It is written for
two readers:

- a **person** standing the server up (build, run, wire into an MCP client), and
- an **agent** driving the tools (the exact tool surface: arguments, return shapes,
  error codes, and the footguns the tools warn about).

For *why* the server is shaped this way, read the spec
[`01-authoring-server.md`](01-authoring-server.md); for the slice-by-slice build history and
known engine limitations, read the [build log](mcp-server-build-log.md). This doc is the
reference; those two are the rationale and the changelog.

---

## 1. What this server is

**Job B — the agent as author.** The server is a design collaborator over the frozen
TabletopEngine: it **builds and tunes a game definition**; it does **not** play. A human
says *"add a Crane-style discount that reduces construction cost by 3 and discards
itself"*, and the agent writes the JSON, validates it at the exact path, fuzzes the draft
to confirm the game still terminates and conserves its components, and reports back in
structured results. **The model drafts; the engine referees.**

It wraps two frozen engine assemblies (`TabletopEngine.Definitions` and
`TabletopEngine.Testing`, pulling in `Core`) and adds no engine capability — every tool is
one library-call sequence the CLI already performs, but holding the definition in an
in-memory **workspace** instead of re-reading the folder each call.

The **play tools** (`view_state` / `list_moves` / `play_move`, "Job A") are a named but
**deferred** seam — not implemented in V1.

---

## 2. Running the server

### Prerequisites

- **.NET 10 SDK.** On this machine it is installed at `/usr/local/share/dotnet` but not on
  `PATH`, so prefix commands:

  ```bash
  export PATH="/usr/local/share/dotnet:$PATH"
  ```

### Build

```bash
dotnet build TabletopEngine.slnx -c Release
```

This produces the server executable at:

```
src/TabletopEngine.Mcp/bin/Release/net10.0/TabletopEngine.Mcp.dll
```

(A Debug build lands under `bin/Debug/net10.0/` instead.)

### Run

The server speaks **MCP over stdio** — it is not a long-lived HTTP service; an MCP client
launches it as a subprocess and talks to it over stdin/stdout. To run it directly:

```bash
dotnet src/TabletopEngine.Mcp/bin/Release/net10.0/TabletopEngine.Mcp.dll
```

Nothing is printed to stdout except the JSON-RPC stream (the logger is silenced so the
transport owns stdout). If you run it in a terminal it will sit waiting for an MCP client
to speak — that is expected.

### Connect an MCP client

Point any MCP-capable client at the executable as a stdio server. The shape is the same
across clients; for a Claude Code / Claude Desktop style `mcpServers` block:

```json
{
  "mcpServers": {
    "tabletop-engine": {
      "command": "dotnet",
      "args": [
        "/absolute/path/to/TabletopEngine/src/TabletopEngine.Mcp/bin/Release/net10.0/TabletopEngine.Mcp.dll"
      ]
    }
  }
}
```

On connect the client sees the server advertise itself as **`tabletop-engine`**
(v0.1.0) and list its tools. The server also returns **instructions** summarizing the
surface and the author loop — a client that surfaces server instructions will show them
to the agent automatically.

> **Filesystem note.** `open_workspace` and `save_workspace` read and write the **server's**
> filesystem using absolute paths — there is no sandbox and no path translation. The server
> is a single-user, local, stdio process; it assumes it can see the game folders directly.

---

## 3. Core concepts (read this before the tool tables)

### Workspaces

The server holds a map of **workspace id → workspace**. A workspace is one in-memory
`GameDefinition` plus its provenance:

| Field | Meaning |
| --- | --- |
| `id` | Server-assigned, returned by `open_workspace` / `create_workspace`. |
| `origin` | The folder it loaded from (null for a `create_workspace` draft). |
| `hash` | `DefinitionHash` of the current definition — recomputed on **every** mutation. |
| `dirty` | Mutated since the last save-to-disk. |

The agent never re-sends the whole definition: it opens or creates a workspace once, then
all read / mutate / test tools reference the `workspaceId`. Workspaces live for the server
process or until `close_workspace`. **The in-memory workspace is authoritative** during a
session — disk is touched only by `open_workspace` (read) and `save_workspace` (write).

The **hash is the version spine**: every state-changing call hands it back, so you (or the
agent, or a human watching) always know exactly which version a validate / fuzz / balance
result pertains to.

### Element paths

Edits are **element-level, by path**, using the **same path scheme the validator's
diagnostics use** — so a diagnostic lands at exactly the path you edited. Paths are
`/`-separated:

- **Map sections** address by key: `entities/crane`, `procedures/playCard`, `archetypes/construction`.
- **Array sections** address by index: `actions/1`, `counters/0`, `zones/2`.
- **One-file sections** are the section name itself: `flow`, `scoring`, `game`.
- **Effect trees** descend by op path: `entities/crane/abilities/0/effect/steps/1`,
  `.../then`, `.../options/0/effect`.

The section taxonomy (all 17 keys always present in the canonical bundle, empty ones as
`[]` / `{}`):

| Class | Sections | Addressing |
| --- | --- | --- |
| One-file | `game`, `limits`, `flow`, `setup`, `scoring`, `checks` | section name |
| Array | `counters`, `zones`, `actions`, `rules` | by index |
| Map | `counterGroups`, `tables`, `selectors`, `archetypes`, `entities`, `events`, `procedures` | by key |

`write_element` to an array section at `index == count` **appends**.

### Result shape (every tool)

Every tool returns a `CallToolResult` whose payload is **camelCase, compact JSON**, written
identically into both a text block (for a human/console) and the structured content (for a
machine). Enums are camelCase strings; null fields are omitted.

### Errors are two-tier

- **Domain error** — a recoverable problem the agent should see and react to (bad argument,
  unknown op, unknown workspace, a path miss, a load/validate failure that blocks a call).
  It comes back as a **normal result** with `isError: true` and body:

  ```json
  { "error": { "code": "workspace.unknown", "message": "…", "detail": { } } }
  ```

  `code` is a **stable dotted string** (catalogued in §7). `detail` is optional — e.g.
  `load.invalid` carries the full validation report there. **It is not thrown.**

- **Protocol / caller bug** — an unknown tool name, a malformed request, cancellation — is
  left to the SDK, which answers with a JSON-RPC error. The tool layer does not model those.

### The honesty rule (the single most important thing an agent must know)

**A clean `validate` means _structurally sound_, not _correct_.** Validation is a
representative slice: scope errors, slot/table bounds, `invoke` ability names, and **most
in-effect references** (counters, zones, selectors, action params) are **not** statically
checked — they fizzle at run time. So:

> **`validate` passing ≠ done. `fuzz` is the real correctness net.** `balance` gives the
> (structural, under-uniform-random) balance signal.

Never treat `isValid: true` as "the game works". Run `fuzz`.

---

## 4. The tool surface

Four groups are implemented. Each table lists the tool, its arguments (required unless an
optional default is shown), and the shape it returns on success.

### Group 2 — Discovery ("what can I author?")

Read-only and workspace-independent — the agent's "read the manual" tools. An agent should
hit these **first** when orienting on an unfamiliar surface.

| Tool | Args | Returns |
| --- | --- | --- |
| `describe_vocabulary` | `op?` (one op name, or omit for all) | `{ opCount, ops: [{ name, group, recordType, emits[], fields: [{ name, refers, binds }] }] }` |
| `get_schema` | — | The definition JSON Schema (draft 2020-12), embedded verbatim. |
| `describe_events` | — | `{ eventCount: 16, events: [{ name, payload: [{ name, type, optional }], emittedBy }], caveats[] }` |
| `describe_diagnostics` | — | `{ codeCount, diagnostics: [{ code, phase, meaning }], notStaticallyCaught[] }` |

Notes an agent must internalize:

- **`describe_vocabulary` (OpCatalog) is the _authoritative_ op reference**, not
  `get_schema`. `group` is `control` / `choice` / `change`; `refers` is the reference kind
  of a field (`none` / `counter` / `procedure` / `event` / `ability` / `zone` / …); `binds:
  true` marks a field that introduces a variable. OpCatalog catalogues only the
  reference/binding fields of an op — an op's other, structurally-checked fields are
  documented in prose in `engine-reference/03-authoring.md §3` (so e.g. `pay` reports an
  empty `fields` but non-empty `emits`). There are **25 ops**.
- **`get_schema` is section / op-name level only.** It types the top-level sections
  (`game` / `flow` / `scoring` required) and constrains an effect's `op` to the op-name
  enum, but does **not** model op field shapes or the selector / expression / condition
  unions. Use it as a lightweight editor hint; use `describe_vocabulary` for op detail.
- **`describe_events`** lists the 16 **fixed engine events** you can LISTEN for in a trigger
  / rule `on` (reading a field as `$event.<field>`); you never raise them. Payload `type`
  is one of `player | entity | entity[] | zone | counter | number | text`.
  **Caveat:** `turnSkipped {player}` is emitted by the loop under `onNoAction:"skip"` but is
  **not** a recognized trigger event — `on:"turnSkipped"` fails with
  `references.undeclaredTriggerEvent`. Declare it as a game event to listen for it, or avoid it.
- **`describe_diagnostics` is mandatory discovery** — the tight validate loop is only useful
  if you can interpret codes and paths. `phase` is `parse` (structural; also carries
  file/line/column), `merge` (archetype resolution), or `semantic`
  (`DefinitionJson.Validate`). The `notStaticallyCaught` array is the explicit list of
  footguns `validate` will **not** flag (see §6).

### Group 1 — Workspace lifecycle

| Tool | Args | Returns |
| --- | --- | --- |
| `open_workspace` | `path` (absolute, a game folder) | `{ workspaceId, hash, parse: Diagnostic[], sections: string[] }` |
| `create_workspace` | `game` (the minimal game-section object) | `{ workspaceId, hash }` |
| `save_workspace` | `workspaceId`, `path?` (defaults to the open origin) | `{ path, files: string[], hash }` |
| `close_workspace` | `workspaceId` | `{ ok: true }` |
| `list_workspaces` | — | `{ workspaces: [{ id, origin, hash, dirty }] }` |

- `open_workspace` surfaces **parse** diagnostics immediately; a folder that parses with
  errors still opens, so you see exactly what to fix.
- `create_workspace`'s `game` arg is `{ id, name, version, schema, seats, kinds }`; every
  other section defaults empty — build them up with `write_element` / `write_section`. The
  new workspace starts `dirty: true` with no origin.
- `save_workspace` writes a **clean per-section file map** (`WriteDefinitionFiles`), so the
  stray-`.json`-breaks-validate gotcha never applies. A workspace with no origin needs an
  explicit `path`.

### Group 3 — Read

| Tool | Args | Returns |
| --- | --- | --- |
| `list_elements` | `workspaceId`, `section?` | `{ sections: [{ section, paths: string[] }] }` |
| `read_element` | `workspaceId`, `path` | The element's JSON at `path`, verbatim. |
| `read_definition` | `workspaceId` | The whole canonical bundle (escape hatch for whole-file reasoning). |

### Group 4 — Mutate (by element path)

The heart of Job B. Every mutation applies a pure `GameDefinition → GameDefinition` step
(edit the canonical bundle, read it back through the trusted parser), **recomputes the
hash, re-validates**, and returns the **full current report** — so you see the consequence
of each edit at its path, immediately.

| Tool | Args | Returns |
| --- | --- | --- |
| `write_element` | `workspaceId`, `path`, `json` | `{ hash, diagnostics: ValidationReport, newOrChanged: path }` |
| `delete_element` | `workspaceId`, `path` | `{ hash, diagnostics }` |
| `write_section` | `workspaceId`, `section`, `json` | `{ hash, diagnostics }` |

- `diagnostics` is the **full** report (parse diagnostics first, then semantic — the
  `ValidateFiles` ordering), not just the delta. To see only the new element's problems,
  filter by path prefix.
- `write_section`'s `json` is the section body: an **array** for `counters` / `zones` /
  `actions` / `rules`, an **object** for the map sections, the **section object** for a
  one-file section.
- `delete_element` surfaces a now-dangling reference in the report at its own path (e.g.
  deleting a procedure that a `call` still names → `references.unknownProcedure` at the
  call's path).

### Group 5 — Validate & test ("does it work? is it any good?")

| Tool | Args | Returns |
| --- | --- | --- |
| `validate` | `workspaceId` | `{ isValid, diagnostics: Diagnostic[] }` (the full report). |
| `fuzz` | `workspaceId`, `games?=200`, `seed?=1`, `jobs?=0`, `roundTrip?=0` | The `FuzzReport` (see below). |
| `balance` | `workspaceId`, `games?=200`, `seed?=1`, `jobs?=0`, `only?` | `BalanceReport.ToJson()`, verbatim. |
| `scenario` | `workspaceId`, `scenario` | `{ id, passed, failures: string[] }` |
| `replay` | `workspaceId`, `record` | `{ divergedAt, finalHash, actions, definitionHashMatches }` |

- **`fuzz`** plays many seeded random games, checking every correctness invariant after
  every action. Returns:
  `{ games, failures, failureReasons[], failureRecords[], meanGameMs, maxStepsInOneAction,
  maxTriggersInOneAction, nodesNeverReached[] }`. Each `failureRecords[i]` is a **replayable
  `GameRecord`** (parallel to `failureReasons[i]`) that feeds straight into `replay`.
  `nodesNeverReached` is dead content under random play. `meanGameMs` is the one
  non-deterministic field (wall-clock); everything else is deterministic for a given seed.
- **`balance`** returns the timing-free, deterministic machine product: per-seat win rate
  with Wilson intervals, length / score distributions, score composition, declared-metric
  summaries, and coverage (dead cards). A **non-empty `integrity` section means a logic
  flaw** (a faulted or invariant-broken game). `only` is a comma-separated list of declared
  metric ids to restrict the computed set.
- **`fuzz` and `balance` build the engine via `GameEngine.Load`, which validates first.** If
  the definition does **not** validate, the tool does **not run** — it returns the domain
  error `load.invalid` with the load report in `detail`. You cannot fuzz a structurally
  broken draft.
- **These are synchronous and slow on big games.** `games` defaults to a **quick draft
  (200)**; a deep check (thousands) is opt-in. Everdell is ~0.3–0.5 s/game, so a 10k-game run
  takes minutes and (see §6) holds the global lock the whole time. **Start small.**
- **`scenario`** starts from a fresh `NewGame` (seed `seed`, default 1), applies a scripted
  action list, and checks expectations. The `scenario` object:

  ```json
  {
    "id": "crane-discount",
    "seed": 1,
    "actions": [ { "actor": "p1", "type": "play", "args": { "card": "crane" } } ],
    "expectInvariants": true
  }
  ```

  A rejected or faulted scripted action stops the run and is itself a failure. When
  `expectInvariants` is true (the default) the definition's own `checks.invariants` are
  asserted on the final state. *(V1 ergonomics: start = `NewGame` + script only; a
  fully-authored starting `GameState` and caller-supplied expectations are a later helper.)*
- **`replay`** replays a saved `GameRecord` (as `fuzz` returns in its failures) and reports
  `divergedAt` (null on a clean, faithful repro, else the first failing / mismatched action
  index), the `finalHash`, the action count, and `definitionHashMatches` (false warns the
  record was made for a different definition version).

### The deferred seam (NOT in V1)

`view_state` / `list_moves` / `play_move` — the play tools (Job A). Named to fix the
boundary; a separate build. The server will host both, but V1 ships only the groups above.

---

## 5. The author loop, worked

The canonical Job B session — the loop is the product. Human: *"Add a Crane-style discount:
a construction card that reduces construction cost by 3 and discards itself when used."*

1. **Orient.** `describe_vocabulary` (recall that cost modifiers live on abilities, not the
   `pay` op) and `describe_diagnostics` (know the footguns before writing).
2. **Read.** `open_workspace("…/games/everdell-duo")`; `list_elements(ws, "archetypes")` to
   find the `construction` archetype to `extends`; `read_element(ws, "entities/…")` for a
   model card.
3. **Write.** `write_element(ws, "entities/mcpCrane", { … })` — returns `hash` +
   diagnostics. **Catch the `$this` footgun here**: author the self-discard give-up as a
   *selector* for the carrier, not `"from": "$this"` (which resolves empty — a silently free
   discount).
4. **Validate.** `validate(ws)` — path-precise, so any error points at
   `entities/mcpCrane/abilities/0/price/…`.
5. **Fuzz (the real net).** `fuzz(ws, 500)` — does the game still terminate and conserve
   components? (In the real acceptance run, a new card trips Everdell's `cardsConserved`
   invariant — caught by fuzz though `validate` was clean.) `nodesNeverReached` tells you
   whether random play even exercised the discount.
6. **Balance.** `balance(ws, 1000)` — dead weight or dominant? Composition and coverage
   answer "is it played, does it swing the win-rate" (**under uniform-random**).
7. **Report & save.** Narrate the structured findings; `save_workspace(ws)` when satisfied.

Every step is a **structured, deterministic, replayable** result — the agent narrates
findings instead of scraping CLI text.

---

## 6. Footguns an agent must know

These are surfaced in the live tool descriptions too (and in `describe_diagnostics →
notStaticallyCaught`), because `validate` will **not** catch any of them:

- **`checks.expect` is parsed but NEVER evaluated.** Enforce deck math / counts as a
  `checks.invariant`, not an `expect`.
- **A bare `$var` in a payload `where` or a `call` / `emit` arg is matched literally** (kept
  as literal text), so e.g. a trigger `where: { "player": "$you" }` rarely fires — prefer a
  seat id or the object form.
- **`$this` as a `giveUp` `from` target resolves to the empty set** — a silently free
  discount. Author the carrier give-up via a **selector**, not `"$this"`. (`$it` as a Target
  was fixed; `$this` was not.)
- **Scope errors, slot/table-row bounds, `invoke` ability names, and most in-effect
  references** (counters, zones, selectors, action params) are not statically checked — they
  fizzle at run time. **Fuzz is the real net.**
- **There are no Warning-severity diagnostics** — every code is Error.
- **A stray `.json` breaks a _folder_ load** (`structure.unknownSection`). Mitigated here
  because the workspace edits in memory and `save_workspace` writes a clean file map — but it
  bites a hand-edited folder you then `open_workspace`.

---

## 7. Domain error codes

Every error result carries a stable dotted `code`. The set the tools emit:

| Code | Emitted by | Meaning |
| --- | --- | --- |
| `badArgument` | most tools | A required argument is missing / the wrong JSON kind. |
| `vocabulary.unknownOp` | `describe_vocabulary` | The `op` is not one of the 25; `detail.knownOps` lists them. |
| `workspace.unknown` | any workspace tool | No open workspace with that id. |
| `workspace.openFailed` | `open_workspace` | The folder could not be read (IO / access / bad path). |
| `workspace.saveFailed` | `save_workspace` | The destination could not be written. |
| `workspace.noPath` | `save_workspace` | No origin and no `path` given. |
| `section.unknown` | `list_elements`, `write_section` | Not one of the 17 definition sections. |
| `path.invalid` | read/mutate | Empty path, or a path that descends into a non-navigable value / uses a non-index segment on an array. |
| `path.notFound` | read/mutate | No element at the path (missing parent, missing key, index out of range). |
| `edit.readBackFailed` | mutate | The edited bundle could not be parsed back into a definition. |
| `load.invalid` | `fuzz`, `balance`, `scenario`, `replay` | The definition does not validate, so it cannot be loaded or run. The full report is in `detail`. |
| `record.invalid` | `replay` | The `record` is not a readable `GameRecord`. |
| `scenario.invalidAction` | `scenario` | A scripted action is malformed (needs string `actor` + `type`). |
| `scenario.setupFailed` | `scenario` | `NewGame` faulted building the start state. |

Diagnostic **codes** inside a `diagnostics` report (e.g. `references.unknownProcedure`,
`structure.unknownOp`) are a separate, larger set — call `describe_diagnostics` for the full
catalogue with meanings and phases.

---

## 8. Known gaps & limitations (V1)

All deliberate; none block the V1 author loop. Full detail in the
[build log](mcp-server-build-log.md).

- **⚠ Archetype round-trip is not idempotent (a frozen-engine limitation).** The engine's own
  `WriteDefinition → ReadDefinition` re-appends archetype-inherited abilities, so for a game
  whose entities `extends` an archetype carrying abilities, **any** mutation (even an identity
  write) moves the hash, and a `save → reopen` moves it again. In this repo that is **only
  `everdell-duo`** (the other seven games round-trip byte-exact). The fix lives in the frozen
  engine and is left to the engine owner; the edit engine correctly stops and reports rather
  than working around a frozen-engine bug.
- **Synchronous `fuzz` / `balance`, one global lock.** A long run blocks and serializes all
  tool calls for its duration. Keep `games` small for interactive work; the async/streaming
  form is a noted follow-up, not built.
- **`scenario` start is `NewGame` + script only** — a fully-authored starting `GameState` and
  caller-supplied expectations are deferred.
- **Job A (play tools)** is a named, deferred seam — out of scope for Job B V1.
- **No auth / multi-tenant / sandbox** — V1 is a single-user local stdio server reading and
  writing the real filesystem with absolute paths.

---

## 9. Quick reference — every tool at a glance

```
Discovery (read-only, no workspace):
  describe_vocabulary(op?)          → the 25-op catalogue (authoritative op reference)
  get_schema()                      → JSON Schema (section/op-name level only)
  describe_events()                 → the 16 fixed engine events + payloads + caveats
  describe_diagnostics()            → every diagnostic code + the footguns validate misses

Lifecycle:
  open_workspace(path)              → { workspaceId, hash, parse[], sections[] }
  create_workspace(game)            → { workspaceId, hash }
  save_workspace(workspaceId,path?) → { path, files[], hash }
  close_workspace(workspaceId)      → { ok }
  list_workspaces()                 → { workspaces[] }

Read:
  list_elements(workspaceId,sec?)   → { sections: [{ section, paths[] }] }
  read_element(workspaceId,path)    → the element JSON
  read_definition(workspaceId)      → the whole canonical bundle

Mutate (re-validates, returns new hash + full report):
  write_element(workspaceId,path,json)      → { hash, diagnostics, newOrChanged }
  delete_element(workspaceId,path)          → { hash, diagnostics }
  write_section(workspaceId,section,json)   → { hash, diagnostics }

Validate & test:
  validate(workspaceId)                             → { isValid, diagnostics[] }
  fuzz(workspaceId,games=200,seed=1,jobs=0,rt=0)    → FuzzReport (failures replayable)
  balance(workspaceId,games=200,seed=1,jobs=0,only?)→ BalanceReport.ToJson()
  scenario(workspaceId,scenario)                    → { id, passed, failures[] }
  replay(workspaceId,record)                        → { divergedAt, finalHash, actions, definitionHashMatches }

Deferred (Job A, NOT in V1):  view_state · list_moves · play_move
```

Game folders in this repo you can `open_workspace` on: `games/everdell-duo`,
`games/crazy-eights`, `games/grant`, `games/harmonies`, `games/nim`, `games/pig`,
`games/high-card`, `games/collect`.
