using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using TabletopEngine.Definitions;

namespace TabletopEngine.Mcp.Tests;

/// <summary>M0 proof (docs/mcp-design/01-authoring-server.md §8): a real MCP client connects to the
/// server over stdio, lists its tools, and calls describe_vocabulary. Asserts the whole 25-op
/// catalogue comes back; that a known op ("pay") reports its group and emitted events and that
/// reference/binding fields are catalogued (gain → counter, forEach → bind); and that an unknown op
/// is a domain-error result (IsError) carrying a stable code, not a thrown exception. Exercising the
/// SDK wiring and the result-serialization convention end to end.</summary>
public class McpServerStdioTests
{
    private static async Task<McpClient> ConnectAsync()
    {
        var transport = new StdioClientTransport(
            new StdioClientTransportOptions
            {
                Name = "tabletop-engine-mcp",
                Command = "dotnet",
                Arguments = [ServerDllPath()],
                InheritEnvironmentVariables = true,
                EnvironmentVariables = new Dictionary<string, string?>
                {
                    ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1",
                    ["DOTNET_NOLOGO"] = "1",
                },
            },
            NullLoggerFactory.Instance);

        return await McpClient.CreateAsync(transport);
    }

    [Fact]
    public async Task Server_lists_the_describe_vocabulary_tool()
    {
        await using var client = await ConnectAsync();

        var tools = await client.ListToolsAsync();

        Assert.Contains(tools, t => t.Name == "describe_vocabulary");
    }

    [Fact]
    public async Task Describe_vocabulary_returns_the_whole_catalogue()
    {
        await using var client = await ConnectAsync();

        var result = await client.CallToolAsync("describe_vocabulary");

        Assert.False(result.IsError ?? false);
        var json = ResultJson(result);

        Assert.Equal(OpCatalog.All.Length, json["opCount"]!.GetValue<int>());
        Assert.Equal(OpCatalog.All.Length, json["ops"]!.AsArray().Count);

        // A known op reports its group and the engine events it emits (OpCatalog.Emits).
        var pay = Op(json, "pay");
        Assert.Equal("change", pay["group"]!.GetValue<string>());
        var payEmits = pay["emits"]!.AsArray().Select(n => n!.GetValue<string>()).ToArray();
        Assert.Contains("counterChanged", payEmits);
        Assert.Contains("entityMoved", payEmits);

        // A reference field is catalogued with its ref kind: gain's `counter` → refers "counter".
        var gainCounter = Op(json, "gain")["fields"]!.AsArray()
            .Single(f => f!["name"]!.GetValue<string>() == "counter")!;
        Assert.Equal("counter", gainCounter["refers"]!.GetValue<string>());
        Assert.False(gainCounter["binds"]!.GetValue<bool>());

        // A binding field is catalogued with binds = true: forEach's `bind`.
        var forEachBind = Op(json, "forEach")["fields"]!.AsArray()
            .Single(f => f!["name"]!.GetValue<string>() == "bind")!;
        Assert.True(forEachBind["binds"]!.GetValue<bool>());
        Assert.Equal("none", forEachBind["refers"]!.GetValue<string>());
    }

    [Fact]
    public async Task Describe_vocabulary_can_describe_a_single_op()
    {
        await using var client = await ConnectAsync();

        var result = await client.CallToolAsync(
            "describe_vocabulary",
            new Dictionary<string, object?> { ["op"] = "pay" });

        Assert.False(result.IsError ?? false);
        var json = ResultJson(result);

        Assert.Equal(1, json["opCount"]!.GetValue<int>());
        Assert.Equal("pay", json["ops"]!.AsArray().Single()!["name"]!.GetValue<string>());
    }

    [Fact]
    public async Task Describe_vocabulary_unknown_op_is_a_domain_error()
    {
        await using var client = await ConnectAsync();

        var result = await client.CallToolAsync(
            "describe_vocabulary",
            new Dictionary<string, object?> { ["op"] = "definitelyNotAnOp" });

        Assert.True(result.IsError ?? false);
        var json = ResultJson(result);
        Assert.Equal("vocabulary.unknownOp", json["error"]!["code"]!.GetValue<string>());
    }

    private static JsonNode Op(JsonNode catalogue, string name) =>
        catalogue["ops"]!.AsArray().Single(o => o!["name"]!.GetValue<string>() == name)!;

    private static JsonNode ResultJson(CallToolResult result)
    {
        var text = result.Content.OfType<TextContentBlock>().Single().Text;
        return JsonNode.Parse(text)!;
    }

    /// <summary>The built server executable. The test references the Mcp project, so `dotnet test`
    /// builds it into its own bin (with a runtimeconfig alongside, which a copied reference would
    /// lack); walk up from the test's output to the repo and resolve it in the matching config.</summary>
    private static string ServerDllPath()
    {
        var config = AppContext.BaseDirectory.Replace('\\', '/').Contains("/bin/Release/")
            ? "Release"
            : "Debug";

        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(
                dir.FullName, "src", "TabletopEngine.Mcp", "bin", config, "net10.0", "TabletopEngine.Mcp.dll");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException(
            $"Could not find the built TabletopEngine.Mcp.dll ({config}) above {AppContext.BaseDirectory}.");
    }
}
