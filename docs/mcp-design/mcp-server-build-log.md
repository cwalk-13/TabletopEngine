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
