using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TabletopEngine.Mcp;

// The Job B authoring server (docs/mcp-design/01-authoring-server.md). A stdio MCP server hosting
// the discovery tool describe_vocabulary (M0) and the M1 workspace layer: lifecycle
// (open/create/save/close/list), read (list_elements/read_element/read_definition), and the
// element-path edit engine (write_element/delete_element/write_section). The validate/fuzz/balance
// tools and the play tools (Job A) are named, deferred seams.
//
// Host-free bootstrap. The quickstart generic-host path (Host.CreateApplicationBuilder +
// AddMcpServer().WithStdioServerTransport()) would pull in Microsoft.Extensions.Hosting and a DI
// container as extra NuGet dependencies; the ModelContextProtocol package itself brings only
// *.Hosting.Abstractions. To keep the single-dependency rule (01-authoring-server.md §7), the server uses
// the SDK's lower-level McpServer + StdioServerTransport directly. NullLoggerFactory means nothing
// is written to stdout except the JSON-RPC stream the transport owns.

var tools = new McpServerPrimitiveCollection<McpServerTool>(StringComparer.Ordinal);
tools.Add(VocabularyTool.Create());
foreach (var tool in DiscoveryTools.CreateAll())
{
    tools.Add(tool);
}

foreach (var tool in WorkspaceTools.CreateAll())
{
    tools.Add(tool);
}

foreach (var tool in TestTools.CreateAll())
{
    tools.Add(tool);
}

var options = new McpServerOptions
{
    ServerInfo = new Implementation
    {
        Name = "tabletop-engine",
        Title = "TabletopEngine authoring server (Job B)",
        Version = "0.1.0",
    },
    ServerInstructions =
        "Job B design-collaborator surface over the frozen TabletopEngine: it builds and tunes a "
        + "game definition; it does not play. Discovery: describe_vocabulary (the op catalogue — the "
        + "authoritative op reference), get_schema (a shallow editor-hint JSON Schema), describe_events "
        + "(the 16 fixed engine events), describe_diagnostics (every diagnostic code + the known "
        + "behaviours validate does NOT catch — read it to interpret a report). "
        + "Workspaces: open_workspace / create_workspace / save_workspace / close_workspace / "
        + "list_workspaces. Read: list_elements / read_element / read_definition. Mutate (by element "
        + "path): write_element / delete_element / write_section — each re-validates and returns the "
        + "new hash with the full report. Validate & test: validate / fuzz / scenario / balance / "
        + "replay. A passing report means 'structurally valid', not 'correct': most in-effect "
        + "references are not statically checked, so fuzz is the real correctness net and balance gives "
        + "the (structural, under-random-play) balance signal. The author loop is "
        + "discover → read → mutate → validate → fuzz/scenario/balance. The play tools (Job A: "
        + "view_state / list_moves / play_move) remain a named, deferred seam.",
    ToolCollection = tools,
};

await using var transport = new StdioServerTransport(options, NullLoggerFactory.Instance);
await using var server = McpServer.Create(transport, options, NullLoggerFactory.Instance, EmptyServiceProvider.Instance);
await server.RunAsync();
