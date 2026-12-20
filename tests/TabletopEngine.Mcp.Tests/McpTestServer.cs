using System.Collections.Generic;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace TabletopEngine.Mcp.Tests;

/// <summary>Shared stdio-client plumbing for the MCP server tests: launch the built server over
/// stdio, pull the JSON out of a tool result, and locate the repo's game folders. Tests connect a
/// real MCP client to the real process — the same path the design collaborator takes.</summary>
internal static class McpTestServer
{
    public static async Task<McpClient> ConnectAsync()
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

    /// <summary>The JSON payload of a tool result (the text content block the server always writes
    /// alongside its structured content).</summary>
    public static JsonNode ResultJson(CallToolResult result)
    {
        var text = result.Content.OfType<TextContentBlock>().Single().Text;
        return JsonNode.Parse(text)!;
    }

    /// <summary>Absolute path to a repo game folder (games/&lt;name&gt;), found by walking up from
    /// the test output to the repo root.</summary>
    public static string GamePath(string name)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "games", name);
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new DirectoryNotFoundException($"Could not find games/{name} above {AppContext.BaseDirectory}.");
    }

    /// <summary>Absolute path to the engine's definitions source directory
    /// (src/TabletopEngine.Definitions), found by walking up from the test output to the repo root —
    /// so a test can cross-check a tool's reported data against the real source.</summary>
    public static string DefinitionsSourceDir()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "src", "TabletopEngine.Definitions");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new DirectoryNotFoundException(
            $"Could not find src/TabletopEngine.Definitions above {AppContext.BaseDirectory}.");
    }

    /// <summary>The built server executable; the test references the Mcp project, so `dotnet test`
    /// builds it into its own bin (with a runtimeconfig alongside, which a copied reference would
    /// lack). Walk up to the repo and resolve it in the matching config.</summary>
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
