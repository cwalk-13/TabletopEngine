# MCP server — build log (Job B authoring server)

This log tracks the build of the **Job B MCP authoring server** (`src/TabletopEngine.Mcp`),
specified in [`01-authoring-server.md`](01-authoring-server.md). It is the MCP-layer counterpart of
the engine's [`docs/build-log.md`](../build-log.md): an **append-only, per-slice handoff**. Newest
entries at the **bottom**; one section per slice; **never rewrite an earlier section**. Read the
latest entry first to see the public surface added, the decisions and deviations, and the known gaps
the next slice inherits.

The server is **additive over the frozen engine** — it calls `TabletopEngine.{Core,Definitions,Testing}`
by project reference and changes none of them. Slices are labelled `M0, M1, …` and are gated: do one
at a time.

---

## M0 — project skeleton + MCP harness (one real tool)

- **Slice:** M0 — the project, the stdio transport, and exactly one real tool, proving the SDK wiring
  and the result-serialization convention end to end. No workspace, no editing (M1+).
- **Branch:** `mcp/job-b`.
- **Status:** 🟢 green. Clean build (warnings-as-errors) and full test suite pass in **both Debug and
  Release**. 253 tests total, 0 warnings — 4 new in `TabletopEngine.Mcp.Tests`, 249 pre-existing
  engine tests unchanged (the engine is frozen; only new projects were added).

### Public surface added

- **Project `src/TabletopEngine.Mcp`** (.NET 10, `OutputType=Exe`) — a stdio MCP server. Same
  reference shape as `TabletopEngine.Cli`: `<ProjectReference>` to `TabletopEngine.Testing` (pulls in
  Core + Definitions transitively). Sole NuGet dependency: `ModelContextProtocol` 2.5.0. Added to
  `TabletopEngine.slnx` under `/src/`.
- **Tool `describe_vocabulary(op?)`** — Group 2 "describe the vocabulary" discovery tool
  (01-authoring-server.md §4). Returns the engine's `OpCatalog`: per op its name, group
  (control/choice/change), the fields OpCatalog catalogues as a reference (`refers` = the `RefKind`)
  or as binding a variable (`binds`), the backing record type, and the engine events it can emit.
  `op` given → that one op; omitted → all 25.
- **Test project `tests/TabletopEngine.Mcp.Tests`** — the M0 proof (4 tests), added to the solution
  under `/tests/`.

### Key decisions & deviations (with the section each touches)

- **SDK choice — `ModelContextProtocol` 2.5.0** (01-authoring-server.md §7; the "intended path" from
  the engine build brief). Confirmed the current package via `dotnet package search ModelContextProtocol`
  — the official `ModelContextProtocol` org publishes `ModelContextProtocol` (hosting + stdio),
  `ModelContextProtocol.Core` (protocol/transport only), and `.AspNetCore` (HTTP), all at 2.5.0, a
  **stable** release (no prerelease flag). We take the main `ModelContextProtocol` package.
- **Deviation — host-free bootstrap** (01-authoring-server.md §7). The SDK quickstart bootstrap is the
  generic host: `Host.CreateApplicationBuilder(args)` + `AddMcpServer().WithStdioServerTransport().WithToolsFromAssembly()`.
  That path needs **`Microsoft.Extensions.Hosting`** (the full package) and a DI container as
  *additional* NuGet dependencies — the `ModelContextProtocol` package itself resolves only
  `Microsoft.Extensions.Hosting.Abstractions` / `DependencyInjection.Abstractions`, so `Host` and
  `ServiceCollection` are not available transitively. To honour the hard rule "the only NuGet
  dependency is the ModelContextProtocol SDK", M0 uses the SDK's **lower-level, host-free** API
  instead: build `McpServerTool.Create(delegate, McpServerToolCreateOptions)` into a
  `McpServerPrimitiveCollection<McpServerTool>` → `McpServerOptions.ToolCollection`, then
  `new StdioServerTransport(options, NullLoggerFactory.Instance)`,
  `McpServer.Create(transport, options, NullLoggerFactory.Instance, EmptyServiceProvider.Instance)`,
  `await server.RunAsync()`. The spec's **intent** (a stdio MCP server on the SDK that advertises its
  tools and serves `tools/list` / `tools/call`) is met; only the bootstrap *shape* differs from the
  quickstart. `NullLoggerFactory` keeps **stdout clean** (it carries only the JSON-RPC stream); a
  trivial `EmptyServiceProvider` satisfies `McpServer.Create`'s non-null service-provider parameter
  without taking a DI-container dependency (M0's one tool injects nothing).
- **Result-serialization convention** (01-authoring-server.md §4; engine `01-api.md` house style),
  implemented in `McpJson` + `ToolResults`, to be followed by M2/M3:
  - **One serializer, `McpJson.Options`** — `System.Text.Json` with camelCase property names,
    enums as camelCase strings (`JsonStringEnumConverter`), nulls omitted, and **compact** (no
    indentation → deterministic). This mirrors the engine's own JSON (01-api.md: "JSON is camelCase
    and strict").
  - **Success** — the tool's payload is a small **DTO declared in the Mcp project** (not an engine
    record), written into BOTH a single text block and the result's `StructuredContent` (a
    `JsonElement`), `IsError = false`. (`CallToolResult.StructuredContent` is a `JsonElement?`, not a
    `JsonNode?` — note for M2/M3.)
  - **Engine records with a canonical form are embedded verbatim**, not re-serialized: a
    `ValidationReport` via a DTO projection, `BalanceReport` via `ToJson()`, a `GameRecord` via
    `GameJson.WriteRecord` — parse that canonical text to a node/element and pass it through, so the
    engine's deterministic ordering survives.
  - **Errors are two-tier.** A **domain error** (recoverable; the agent should see and react — a bad
    argument, an unknown op, later an unknown workspace, or a load/validate failure that blocks a
    call) is returned as a *normal* result with `IsError = true` and body
    `{ "error": { "code", "message", "detail"? } }`, `code` a **stable dotted string**; it is **not
    thrown**. A **protocol / caller bug** (unknown tool, malformed request, cancellation) is left to
    the SDK, which answers with a JSON-RPC error. M0 exercises the domain-error tier end to end via
    `vocabulary.unknownOp`.
- **`describe_vocabulary` reads `OpCatalog`, not `ExportSchema`** (01-authoring-server.md §4 Group 2;
  `03-authoring.md` §11). Confirmed `OpCatalog.All` is the 25-op source
  (9 control, 4 choice, 12 change). Caveat carried forward: OpCatalog catalogues **only the
  reference/binding fields** of an op; an op's other, structurally-checked fields (e.g. `seq.steps`,
  `if.cond`, `pay.for`/`cost`) are documented in prose in `03-authoring.md` §3, not in OpCatalog — so
  the tool's `fields` array lists the ref/bind fields by design (e.g. `pay` reports an empty
  `fields` but non-empty `emits`). The tool's own description states this so an agent reading it is
  not misled.

### Proof (01-authoring-server.md §8)

`tests/TabletopEngine.Mcp.Tests/McpServerStdioTests.cs` launches the **built server executable** as a
subprocess over **stdio** (`StdioClientTransport`, `dotnet <TabletopEngine.Mcp.dll>` resolved from the
repo in the running configuration), connects an `McpClient`, and:

1. lists tools and finds `describe_vocabulary`;
2. calls it with no args → asserts `opCount == OpCatalog.All.Length` (25) and that `pay` reports group
   `change` + emits `counterChanged`/`entityMoved`, `gain` catalogues a `counter` reference field, and
   `forEach` catalogues a `bind` field (`binds: true`);
3. calls it with `op: "pay"` → a single-op result;
4. calls it with an unknown op → an `IsError` result carrying `error.code == "vocabulary.unknownOp"`
   (proving the domain-error branch is a result, not an exception).

### Known gaps for later slices

- **No workspace layer and no read/edit/validate/test tools yet** — that is M1 onward
  (`open_workspace`/`create_workspace`/… and `read_element`/`write_element`/`validate`/`fuzz`/
  `balance`). The play tools (`view_state`/`list_moves`/`play_move`, Job A) remain a named, deferred
  seam.
- The **other Group 2 discovery tools** (`get_schema`, `describe_events`, `describe_diagnostics`) are
  not built — M1.
- The serialization convention is **specified** above but only `describe_vocabulary` exercises it;
  M2/M3 must map `ValidationReport` / `FuzzReport` / `BalanceReport` / `Diagnostic` to JSON by it
  (DTO projection + embed canonical engine JSON where it exists).
- **Host-free ⇒ no DI.** If a future tool genuinely needs injected services, revisit the bootstrap
  (either wire a minimal `IServiceProvider` or reconsider taking the hosting dependency); the
  single-dependency rule was the reason for the current shape.
- **Async for long `fuzz`/`balance`** (01-authoring-server.md "Open / to decide") is untouched; M0
  adds no long-running tool.

### Exact build / test commands (all green, Debug **and** Release)

```
export PATH="/usr/local/share/dotnet:$PATH"   # dotnet 10 is installed but not on PATH here

dotnet build TabletopEngine.slnx -c Debug      # 0 warnings, 0 errors
dotnet test  TabletopEngine.slnx -c Debug      # 253 passed, 0 failed
dotnet build TabletopEngine.slnx -c Release    # 0 warnings, 0 errors
dotnet test  TabletopEngine.slnx -c Release    # 253 passed, 0 failed
```

---

## M1 — workspace session layer + element-path edit engine

- **Slice:** M1 — the load-bearing, highest-risk slice: in-memory authoring **workspaces** and the
  **element-path edit engine**. Group 1 lifecycle, Group 3 read, Group 4 mutate
  (01-authoring-server.md §3, §4). No standalone validate/fuzz/balance tool yet (later slices); every
  mutation already re-validates and returns the report.
- **Branch:** `mcp/job-b` (continues from M0 `e85faef`).
- **Status:** 🟢 green, with **one reported engine limitation** (archetype round-trip — see decisions).
  Clean build (warnings-as-errors) and full suite pass in **both Debug and Release**: **264 tests, 0
  warnings** — 15 in `TabletopEngine.Mcp.Tests` (+11 over M0), the 249 engine/game tests unchanged
  (engine frozen; only the Mcp project and its tests changed).

### Public surface added

- **Tools (11), registered in `Program.cs` via `WorkspaceTools.CreateAll()`:**
  - *Lifecycle (Group 1):* `open_workspace(path)` → `{ workspaceId, hash, parse[], sections[] }`;
    `create_workspace(game)` → `{ workspaceId, hash }`; `save_workspace(workspaceId, path?)` →
    `{ path, files[], hash }`; `close_workspace(workspaceId)` → `{ ok }`; `list_workspaces()` →
    `{ workspaces: [{ id, origin, hash, dirty }] }`.
  - *Read (Group 3):* `list_elements(workspaceId, section?)` → `{ sections: [{ section, paths[] }] }`;
    `read_element(workspaceId, path)` → the element's JSON; `read_definition(workspaceId)` → the whole
    canonical bundle.
  - *Mutate (Group 4):* `write_element(workspaceId, path, json)` → `{ hash, diagnostics, newOrChanged }`;
    `delete_element(workspaceId, path)` → `{ hash, diagnostics }`;
    `write_section(workspaceId, section, json)` → `{ hash, diagnostics }`. `diagnostics` is the full
    current report (parse then semantic) projected with the M0 DTO convention.
- **`Workspace` + `WorkspaceStore`** (`Workspace.cs`) — a workspace holds the live `GameDefinition`, its
  `Origin` path, the current `Hash`, last parse/validate reports, and a `Dirty` flag. The store is a
  process-wide registry behind one **reentrant** gate (ample for the single-user stdio server; revisit
  for long fuzz/balance runs).
- **`DefinitionBundle`** (`DefinitionBundle.cs`) — the edit engine proper: `ToBundle`/`FromBundle`
  (def ⇄ canonical bundle) and a path navigator (`Resolve`/`SetAt`/`DeleteAt`) over the bundle node
  tree, plus the section taxonomy mirroring `DefinitionReader`.
- **DTOs** (`WorkspaceDtos.cs`) — the result payloads and the `ValidationReport` → DTO projection.
- **Tests** (`WorkspaceToolsStdioTests.cs` + shared `McpTestServer.cs`) — 11 M1 tests over stdio.

### Key decisions & deviations

- **THE FORK — edit through the canonical JSON bundle, not the records directly** (01-authoring-server.md
  §3). Two options: **(A)** edit the immutable `GameDefinition` records directly, or **(B)** serialize
  to the canonical bundle (`DefinitionJson.WriteDefinition`), navigate/edit the JSON node tree, and read
  back (`DefinitionJson.ReadDefinition`). **Chose B**, for two reasons A cannot match from outside the
  engine assembly:
  1. **Edit path == validator path.** The bundle node tree *is* the validator's diagnostic-path scheme
     (DefinitionValidator `EffectWalk` + section walks, DefinitionReader): map sections by key, array
     sections by index, effect trees by op path (`.../effect/steps/1`, `.../then`,
     `.../options/0/effect`). One navigator drives list/read/write/delete, and a diagnostic lands at the
     exact path the agent edited (proven below).
  2. **Byte-exact where the engine round-trips.** B reuses the engine's own writer + parser, so a
     read-then-write of identical JSON reproduces the definition byte-for-byte — *wherever the engine's
     `WriteDefinition → ReadDefinition` is itself idempotent*. A would need per-element (de)serializers
     for the effect/selector/expr/condition unions; those readers exist but on **`internal`** classes
     (`EffectJson`, `DefinitionSectionsJson`, …), unreachable from the Mcp assembly — so A is **not
     buildable here** without an engine change.

- **⚠ REPORTED ENGINE LIMITATION — archetype round-trip is not idempotent.** The spec's headline proof
  ("open everdell-duo; write every element back identical; not one byte may drift") **cannot pass on
  everdell-duo**, because the *engine's own* `WriteDefinition → ReadDefinition` is not idempotent for a
  game whose entities `extends` an archetype carrying abilities:
  - `DefinitionSectionsJson.MergeChain` (~line 692) returns the merged entity **retaining `Extends`**,
    and `Combine` (~line 701) **concatenates** abilities (`into.Abilities.AddRange(from.Abilities)`).
  - `DefinitionWriter` emits **both** the merged entity (still carrying `extends`) **and** the
    `archetypes` section, so re-reading **re-applies the merge and re-appends** the inherited abilities.
    Measured: everdell `event1` abilities grow **2 → 3 → 4** on each successive read-back; the hash
    changes every pass.
  - The edit engine re-reads the whole bundle on every mutation (to get a normalized `GameDefinition`
    for hash + validation), so **any** mutation to an archetype game — even an identity write to the
    trivial `game` section — moves the hash and, over repeated edits, duplicates inherited abilities.
    This affects **only** games using archetypes-with-abilities; **everdell-duo is the only one in the
    repo** (the other seven games are archetype-free and round-trip byte-exact).
  - **This is an engine round-trip property, not an edit-engine bug, and the fix lives in the frozen
    engine** (emit unmerged entities, or skip re-merge for already-resolved entities, or make
    `MergeChain` idempotent and drop `extends` from the merged form). Per the hard rule (engine frozen →
    STOP and report), **left to the engine owner to decide.** Option A would avoid the re-read doubling
    for untouched entities but is not buildable at this layer (internal readers), so it is not a
    workaround.
  - **Pinned by a test** (`An_archetype_game_round_trip_is_blocked_by_an_engine_remerge`) so it stays
    visible; the round-trip identity proof runs on the archetype-free games where byte-exactness holds.

- **Diagnostics follow the M0 two-tier convention.** Domain errors are `IsError` *results* with a stable
  dotted `code` — `workspace.unknown`, `path.notFound` / `path.invalid`, `section.unknown`,
  `badArgument`, `edit.readBackFailed` (an edit that cannot be read back), and the IO/open/save family
  (`workspace.openFailed` / `workspace.saveFailed` / `workspace.noPath`); protocol/caller bugs are left
  to the SDK. Each mutation returns the **full current report** = parse diagnostics then semantic
  (`DefinitionJson.Validate`), matching `ValidateFiles`' ordering.

- **`create_workspace` reads a one-key bundle** `{ "game": <arg> }`; the engine fills the other sections
  from defaults (DefinitionReader seeds empty arrays/maps, defaults one-file sections from null). Created
  workspaces start `dirty = true` with no origin.

- **"Structurally valid" ≠ "correct".** The validator statically checks only *some* references
  (`references.unknownProcedure` / `unknownEvent` in effect trees; `unknownCounter` in counter groups and
  metric expressions; trigger/metric events). In-effect **counter** references (e.g. `gain.counter`) are
  **not** statically checked — fuzz (a later slice) is the real correctness net. The mutate tools say so
  in their descriptions.

### Proof (01-authoring-server.md §8)

`WorkspaceToolsStdioTests.cs` drives the **built server over stdio** (reusing the M0 harness,
`McpTestServer.cs`):

1. **Round-trip identity** — a `[Theory]` over the archetype-free games **grant, crazy-eights, nim**:
   open, `list_elements`, then for **every** element `read_element` → `write_element` the identical
   JSON; the hash equals the opened hash at **every** step. Not one byte drifts.
2. **Archetype limitation pinned** — opening everdell-duo and writing even `game` back unchanged *moves*
   the hash (the engine re-merge above), asserted with the cause documented in the test.
3. **Edit correctness** — change `counters/0.start` on grant: the read-back shows the change, the hash
   moves, the report stays valid, `newOrChanged` names the path.
4. **Delete surfaces a dangling reference** — add a procedure + a `call` to it (valid), then
   `delete_element` the procedure: the report turns invalid with `references.unknownProcedure` at the
   call's path.
5. **Path fidelity** — write a `call` to a missing procedure at `actions/0/effect/steps/1`: the
   diagnostic reports `references.unknownProcedure` at **exactly** `actions/0/effect/steps/1`, and the
   edit is read back there. Edit path == diagnostic path.
6. **`write_section`** replaces a whole section (counters → two counters; the added one is listed and
   readable).
7. **Lifecycle** — `create_workspace` → `list_workspaces` (dirty, no origin) → `close_workspace` → gone.
8. **`save_workspace` round-trips to disk** — save grant to a temp dir, reopen, same hash.
9. **Domain errors** — an unknown workspace and a bad path are `IsError` results with stable codes.

### Known gaps for later slices

- **Archetype round-trip (above)** — blocks byte-exact editing of everdell-duo until the engine owner
  resolves it; a decision is needed before an agent edits archetype games through this server.
- **No `validate` / `fuzz` / `balance` / `scenario` tool yet**, and the remaining Group 2 discovery
  tools (`get_schema`, `describe_events`, `describe_diagnostics`) are still unbuilt.
- **One global lock + synchronous tools** — fine now; long-running tools (fuzz/balance) will want
  per-workspace locking and the async decision (01-authoring-server.md "Open / to decide").
- **`open_workspace` / `save_workspace` take server-side filesystem paths** (the stdio server reads and
  writes the real FS); absolute paths assumed, no sandbox.

### Exact build / test commands (all green, Debug **and** Release)

```
export PATH="/usr/local/share/dotnet:$PATH"   # dotnet 10 is installed but not on PATH here

dotnet build TabletopEngine.slnx -c Debug      # 0 warnings, 0 errors
dotnet test  TabletopEngine.slnx -c Debug      # 264 passed, 0 failed
dotnet build TabletopEngine.slnx -c Release    # 0 warnings, 0 errors
dotnet test  TabletopEngine.slnx -c Release    # 264 passed, 0 failed
```

---

## M2 — Discovery group completed (get_schema / describe_events / describe_diagnostics)

- **Slice:** M2 — rounds out Group 2 (Discovery) and confirms Group 3 (Read) (01-authoring-server.md
  §4 Group 2/3, §6). The three remaining "read the manual" tools, so an authoring agent has the full
  discovery trio alongside M0's `describe_vocabulary`. No test group (validate/fuzz/scenario/balance/
  replay) — that is M3.
- **Branch:** `mcp/job-b` (continues from M1 `49bdf64`).
- **Status:** 🟢 green. Clean build (warnings-as-errors) and full suite pass in **both Debug and
  Release**: **270 tests, 0 warnings** — 21 in `TabletopEngine.Mcp.Tests` (+6 over M1), the engine/game
  tests unchanged (engine frozen; only the Mcp project and its tests changed).

### Public surface added

- **Tools (3), in `DiscoveryTools.cs`, registered in `Program.cs` via `DiscoveryTools.CreateAll()`:**
  - `get_schema()` → `DefinitionJson.ExportSchema()` embedded verbatim (the structured content *is* the
    schema node). Read-only. Its description states the schema is **section / op-name level only** and
    points op-field detail at `describe_vocabulary` (the authoritative op source, per §4/§11).
  - `describe_events()` → `{ eventCount: 16, events: [{ name, payload: [{ name, type, optional }],
    emittedBy }], caveats[] }`. The 16 fixed engine events with payloads (03-authoring.md §7, mirroring
    `Machine.cs`). Types are `player | entity | entity[] | zone | counter | number | text`.
  - `describe_diagnostics()` → `{ codeCount: 50, diagnostics: [{ code, phase, meaning }],
    notStaticallyCaught[] }`. Every diagnostic code load/validate can produce — **13 `semantic`**
    (DefinitionValidator), **2 `merge`** (archetype resolution), **35 `parse`** (`structure.*` from the
    JSON readers) — each with its meaning. Spec §6's mandatory discovery tool.

- **Read group (Group 3) confirmed complete** — `list_elements` / `read_element` / `read_definition`
  (M1) drive off the canonical bundle, which carries **all 17 section keys**, so every section
  (one-file by its own path, array by index, map by key) is already enumerable/readable/consistent. No
  gap to fill; M1's round-trip theory already exercises every element across the archetype-free games.

### Key decisions & deviations

- **Known-gap warnings placed as tool-doc / result text (spec §6).** The behaviours `validate` will
  **not** catch are surfaced where the client shows them:
  - `describe_diagnostics` → a top-level **`notStaticallyCaught`** array (inert `checks.expect` → use an
    `invariant`; a bare `$var` in a `where`/`emit`/`call` arg matched literally; `$this` give-up target
    resolves empty; scope / slot-bounds / `invoke`-name / most in-effect refs unchecked; no
    Warning-severity codes) **and** a "representative slice, not total ⇒ valid ≠ correct" note in its
    description.
  - `describe_events` → a **`caveats`** array + description note for the `turnSkipped` gotcha (emitted
    by the loop under `onNoAction:"skip"` but **not** a recognized trigger event → a trigger on it is
    `references.undeclaredTriggerEvent`; declare it as a game event or avoid it). `turnSkipped` is
    deliberately **absent** from the 16-event list.
  - `write_element` (mutate) description extended with the `expect` / `$var` / `$this` footguns, since
    they bite at author time.
- **Diagnostic data is ground truth, cross-checked against source, not hand-maintained in hope.** The
  code list is pinned by a test that scans the real engine source (below), so it cannot silently drift
  from or invent against `DefinitionValidator.cs` + the readers.
- **`describe_diagnostics` reports parse + merge + semantic, not just semantic.** The mutate/open tools
  return the **full** report (parse diagnostics first, then semantic — the M1 convention / `ValidateFiles`
  ordering), so an agent needs every code it can see to interpret a result; listing only the 13 semantic
  codes would leave `structure.*` parse errors uninterpretable. Phased so the agent knows which pass
  emitted each.
- **Serialization follows the M0/M1 convention.** New DTOs (`EventsResult` / `EngineEventInfo` /
  `EventFieldInfo`, `DiagnosticsResult` / `DiagnosticInfo`) are Mcp-project records serialized via
  `McpJson`; the schema is an engine-canonical node embedded verbatim through `ToolResults.Ok`.

### Proof (01-authoring-server.md §8)

`DiscoveryToolsStdioTests.cs` drives the built server over stdio (shared `McpTestServer` harness,
extended with `DefinitionsSourceDir()` for source cross-checks), 6 tests:

1. **All three tools are listed.**
2. **`get_schema`** returns a draft-2020-12 schema with every section typed and `required` = exactly
   `{game, flow, scoring}` — section/op-name level, as the doc promises.
3. **`describe_events`** returns 16 events whose names **equal the validator's `EngineEvents` set read
   straight from `DefinitionValidator.cs`**; `turnSkipped` is absent from the list and named in
   `caveats`; payload spot-checks match `Machine.cs` (`counterChanged.player/entity` optional,
   `counter`/`delta` types; `phaseBegan.phase` text; `revealed.entities` = `entity[]`; `gameStarted`
   empty).
4. **`describe_diagnostics` semantic codes == the codes `DefinitionValidator.cs` actually produces**
   (scanned from source) — no missing, none invented.
5. **`describe_diagnostics` lists exactly the engine's codes** — the reported set equals every
   diagnostic-code literal scanned across `src/TabletopEngine.Definitions` (parse + merge + semantic),
   `codeCount` matches, and all §10-named codes are present.
6. **The known gaps are surfaced** — `notStaticallyCaught` mentions `checks.expect`, `$var`, `$this`,
   and the no-Warning fact.

### Known gaps for later slices

- **No `validate` / `fuzz` / `scenario` / `balance` / `replay` tool yet** — that is **M3** (the test
  group). Every mutation already re-validates and returns the report, but there is no standalone
  validate tool and no simulation.
- **Async for long `fuzz`/`balance`** (01-authoring-server.md "Open / to decide") remains untouched;
  M2 adds only read-only, instant tools.
- **Archetype round-trip** (M1's reported engine limitation) is unchanged and still gates byte-exact
  editing of everdell-duo until the engine owner resolves it.
- **`describe_diagnostics` is a code catalogue, not a severity oracle** — every code is Error today
  (stated in the result); if the engine ever adds Warning-severity checks, the data and its note need
  updating (the source-scan test will still pin the code set, not severities).

### Exact build / test commands (all green, Debug **and** Release)

```
export PATH="/usr/local/share/dotnet:$PATH"   # dotnet 10 is installed but not on PATH here

dotnet build TabletopEngine.slnx -c Debug      # 0 warnings, 0 errors
dotnet test  TabletopEngine.slnx -c Debug      # 270 passed, 0 failed
dotnet build TabletopEngine.slnx -c Release    # 0 warnings, 0 errors
dotnet test  TabletopEngine.slnx -c Release    # 270 passed, 0 failed
```

---

## M3 — validate & test group + V1 acceptance (Job B V1 done)

- **Slice:** M3 — Group 5 (validate/fuzz/scenario/balance/replay) and the §8 whole-server acceptance
  test. This closes **Job B V1**: discover → read → mutate → **validate → fuzz/scenario/balance** is
  now a complete loop through the tools alone (01-authoring-server.md §4 Group 5, §5, §6, §8; the CLI
  is the reference wiring, engine-reference/04-testing.md §7). Job A (play tools) remains the named,
  deferred seam.
- **Branch:** `mcp/job-b` (continues from M2).
- **Status:** 🟢 green. Clean build (warnings-as-errors) and full suite pass in **both Debug and
  Release**: **277 tests, 0 warnings** — 28 in `TabletopEngine.Mcp.Tests` (+7 over M2), the engine/game
  tests unchanged (engine frozen; only the Mcp project and its tests changed).

### Public surface added

- **Tools (5), in `TestTools.cs`, registered in `Program.cs` via `TestTools.CreateAll()`:**
  - `validate(workspaceId)` → `{ isValid, diagnostics[] }` (the full report = any parse diagnostics then
    `DefinitionJson.Validate`). Read-only.
  - `fuzz(workspaceId, games?=200, seed?=1, jobs?=0, roundTrip?=0)` → the `FuzzReport` as JSON:
    `{ games, failures, failureReasons[], failureRecords[] (each a replayable GameRecord via
    GameJson.WriteRecord), meanGameMs, maxStepsInOneAction, maxTriggersInOneAction, nodesNeverReached[] }`.
    Built via `GameEngine.Load` (validates first; invalid ⇒ not run, see gating below).
  - `balance(workspaceId, games?=200, seed?=1, jobs?=0, only?)` → `BalanceReport.ToJson()` embedded
    verbatim (`BalanceLab.Run` → `BalanceReport.Summarize`): the timing-free, deterministic machine
    product. Same Load gating.
  - `replay(workspaceId, record)` → `{ divergedAt, finalHash, actions, definitionHashMatches }`
    (`GameJson.ReadRecord` → `Replayer.Replay`). `record` is a GameRecord JSON (as fuzz returns).
  - `scenario(workspaceId, scenario)` → `{ id, passed, failures[] }` (`ScenarioRunner.Run`). See the
    starting-state decision below.

### Key decisions & deviations

- **RESOLVED — scenario starting-state ergonomics (spec Open question).** `ScenarioRunner` needs a full
  `GameState`, which an agent cannot hand-author as JSON (and the engine's state readers are internal).
  **Chosen: the simplest workable form — `NewGame` from the workspace + a scripted action list.** The
  `scenario` arg is `{ id?, seed? (the NewGame seed, default 1), actions?: [{ actor, type, args? }],
  expectInvariants? (default true) }`. `Start = engine.NewGame(new GameSetup(seed, {}))`; `Expect` =
  the definition's own `checks.invariants` when `expectInvariants` (reusing the authored invariants as
  the per-card expectation, exactly as the worked pig scenario does), else none. **Why:** it uses only
  public types (`GameAction`, and `NamedCondition` taken from the definition itself), needs no state-JSON
  authoring and no condition parser, and covers the per-card pattern (script a position, assert the
  authored invariants hold). **Deferred:** a fully-authored `GameState` start (a scenario-builder or a
  public `ReadState` path) and caller-supplied `Expect` conditions — a later helper, noted in spec §Open.
- **Call shape — synchronous (spec §4 Group 5).** fuzz/balance are blocking calls with a **quick-draft
  default of `games: 200`**; the tool descriptions state that thousands take minutes on a big game
  (Everdell ~0.3–0.5 s/game). Async/streaming remains the noted build-time option, not built for V1.
- **Two-tier honesty wired into the gate (spec §6).** fuzz/balance build via `GameEngine.Load`, which
  validates first; if invalid the engine is null and the tool returns a domain-error result
  `code: "load.invalid"` carrying the load report in `detail` **instead of running** — an agent cannot
  fuzz a structurally-broken draft. The `validate` and `fuzz` descriptions state plainly that
  `isValid:true` means *structurally sound*, not correct, and that fuzz is the real correctness net.
- **Serialization follows M0–M2.** New DTOs (`FuzzResult`, `ReplayResultDto`, `ScenarioResultDto`) are
  Mcp-project records via `McpJson`; `BalanceReport.ToJson()` and each failing `GameRecord`
  (`GameJson.WriteRecord`) are embedded verbatim as parsed nodes, so the engine's canonical, replayable
  forms survive (a `failureRecords[i]` feeds straight back into `replay`).

### V1 acceptance result (§8)

`AcceptanceStdioTests.Job_B_V1_closes_the_author_loop_on_everdell` drives the real tools over stdio with
**no hand-editing of files**, and passes:

1. **open** `games/everdell-duo` — parses without errors; the section map includes game/entities/
   actions/flow/scoring/archetypes.
2. **read + write** `entities/bank` identically — re-validated, `newOrChanged` names the path.
3. **author a NEW card** `entities/mcpCrane` — a Crane-style discount (reduce any construction cost by
   3) that **avoids the `$this` give-up footgun**: the self-discard give-up is a **selector**
   (`{ zone: "city:$you", where: { mcpTag: "mcpCrane" } }`), not `{ from: "$this" }` (which resolves
   empty — §4.1). It **validates clean**.
4. **fuzz catches what validate cannot (the §6 net in action).** Everdell's setup builds the deck from
   every `kind:card` entity, so the new card makes 81 cards and trips the authored `cardsConserved`
   (count == 80) invariant — `fuzz` returns failures (each a replayable record) naming `cardsConserved`,
   though `validate` was clean. The test then fixes the loop (updates the invariant to 81 via
   `write_element checks/invariants/0`), after which **fuzz is clean (0 failures)** and **balance**
   returns the canonical report with a **clean integrity** section.
5. **save** a clean file map to a temp dir and report its hash; the reopened map **re-validates clean**.

Per-tool contracts are pinned in `TestToolsStdioTests` (6 tests): validate clean→catches a broken
`call`; fuzz clean on nim with instrumentation; **fuzz refuses an invalid definition** with
`load.invalid` + the report in `detail`; balance clean integrity on nim; scenario pass (clean script) /
fail (illegal scripted action); and **replay reproduces a planted fuzz-failure record with
`divergedAt: null`** (a faithful, deterministic repro).

### Known gaps / follow-ups

- **⚠ Carried-forward engine limitation bites save-round-trip on archetype games.** The M1-reported
  non-idempotency (the frozen engine's `WriteDefinition → ReadDefinition` re-appends archetype-inherited
  abilities) means a **save→reopen moves the hash** for everdell-duo. The acceptance test therefore
  *reports* the saved hash and asserts the reopened map re-validates, but does **not** assert
  save/reopen hash equality (it would fail for exactly this reason). An **identity** mutation still
  fuzzes clean (verified while building this slice); the hash drift is the open issue for the engine
  owner, unchanged by M3.
- **Async for large fuzz/balance runs** (01-authoring-server.md "Open / to decide") is still not built —
  a 10k-game Everdell run blocks for minutes. The single global `WorkspaceStore.Gate` serializes all
  tool calls, so a long fuzz holds the lock; per-workspace locking + a streaming/handle form is the
  follow-up.
- **scenario** supplies the start via `NewGame` + script only (above); a fully-authored starting state
  and caller-supplied expectations are the deferred ergonomics.
- **Job A (play tools: `view_state` / `list_moves` / `play_move`)** remains the named, deferred seam —
  out of scope for Job B V1.

### Exact build / test commands (all green, Debug **and** Release)

```
export PATH="/usr/local/share/dotnet:$PATH"   # dotnet 10 is installed but not on PATH here

dotnet build TabletopEngine.slnx -c Debug      # 0 warnings, 0 errors
dotnet test  TabletopEngine.slnx -c Debug      # 277 passed, 0 failed
dotnet build TabletopEngine.slnx -c Release    # 0 warnings, 0 errors
dotnet test  TabletopEngine.slnx -c Release    # 277 passed, 0 failed
```
