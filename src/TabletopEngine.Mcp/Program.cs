using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TabletopEngine.Mcp;

// The Job B authoring server (docs/mcp-design/01-authoring-server.md). M0: a stdio MCP server
// hosting ONE real tool, describe_vocabulary. Later slices (M1+) add the workspace layer and the
// read / edit / validate / test tools; the play tools (Job A) are a named, deferred seam.
//
// Host-free bootstrap. The quickstart generic-host path (Host.CreateApplicationBuilder +
// AddMcpServer().WithStdioServerTransport()) would pull in Microsoft.Extensions.Hosting and a DI
// container as extra NuGet dependencies; the ModelContextProtocol package itself brings only
// *.Hosting.Abstractions. To keep the single-dependency rule (01-authoring-server.md §7), M0 uses
// the SDK's lower-level McpServer + StdioServerTransport directly. NullLoggerFactory means nothing
// is written to stdout except the JSON-RPC stream the transport owns.

var tools = new McpServerPrimitiveCollection<McpServerTool>(StringComparer.Ordinal);
tools.Add(VocabularyTool.Create());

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
        + "game definition; it does not play. M0 exposes one discovery tool, describe_vocabulary, "
        + "returning the engine's op catalogue. The workspace, read, edit, validate and test tools "
        + "arrive in later slices.",
    ToolCollection = tools,
};

await using var transport = new StdioServerTransport(options, NullLoggerFactory.Instance);
await using var server = McpServer.Create(transport, options, NullLoggerFactory.Instance, EmptyServiceProvider.Instance);
await server.RunAsync();
