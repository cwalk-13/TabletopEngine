using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ModelContextProtocol.Protocol;

namespace TabletopEngine.Mcp.Tests;

/// <summary>M1 proof (docs/mcp-design/01-authoring-server.md §8, "the load-bearing slice"): the
/// workspace session layer and the element-path edit engine, exercised end to end over stdio.
///
/// The edit engine edits a definition through its canonical JSON bundle and reads it back through
/// the engine's own parser (see <see cref="DefinitionBundle"/>). Two properties must hold, and are
/// asserted here:
/// <list type="number">
/// <item>Round-trip identity — reading any element and writing the identical JSON back may not drift
/// a single byte of the definition hash (proven across <em>every</em> element of several games).</item>
/// <item>Path fidelity — the path the agent edits is the path a resulting diagnostic reports, because
/// both are the same walk over the same node tree (proven on a deep effect-tree path).</item>
/// </list>
/// Round-trip identity is proven on archetype-free games. For a game whose entities `extends` an
/// archetype carrying abilities (everdell-duo), the engine's own WriteDefinition → ReadDefinition is
/// not idempotent — it re-appends inherited abilities on every read — so any mutation moves the hash;
/// that engine limitation is pinned by its own test below and reported in the build log, since the
/// frozen engine forbids the fix. The targeted edit/delete/section tests run on games/grant — a
/// small, self-contained golden game — opened read-only (mutations stay in memory; only
/// save_workspace touches disk).</summary>
public class WorkspaceToolsStdioTests
{
    [Theory]
    [InlineData("grant")]
    [InlineData("crazy-eights")]
    [InlineData("nim")]
    public async Task Writing_every_element_back_unchanged_never_drifts_a_byte(string game)
    {
        await using var client = await McpTestServer.ConnectAsync();

        var open = McpTestServer.ResultJson(await client.CallToolAsync(
            "open_workspace",
            new Dictionary<string, object?> { ["path"] = McpTestServer.GamePath(game) }));
        var id = open["workspaceId"]!.GetValue<string>();
        var hash0 = open["hash"]!.GetValue<string>();
        Assert.False(string.IsNullOrEmpty(hash0));

        var list = McpTestServer.ResultJson(await client.CallToolAsync(
            "list_elements",
            new Dictionary<string, object?> { ["workspaceId"] = id }));
        var paths = list["sections"]!.AsArray()
            .SelectMany(s => s!["paths"]!.AsArray().Select(p => p!.GetValue<string>()))
            .ToList();
        Assert.NotEmpty(paths);

        // Read every element and write the identical JSON back; not one byte of the hash may drift.
        foreach (var path in paths)
        {
            var element = McpTestServer.ResultJson(await client.CallToolAsync(
                "read_element",
                new Dictionary<string, object?> { ["workspaceId"] = id, ["path"] = path }));

            var write = McpTestServer.ResultJson(await client.CallToolAsync(
                "write_element",
                new Dictionary<string, object?> { ["workspaceId"] = id, ["path"] = path, ["json"] = element }));

            Assert.Equal(hash0, write["hash"]!.GetValue<string>());
        }
    }

    [Fact]
    public async Task An_archetype_game_round_trip_is_blocked_by_an_engine_remerge()
    {
        // KNOWN LIMITATION, reported for the (frozen) engine owner. The engine's
        // WriteDefinition → ReadDefinition is not idempotent for a game whose entities `extends` an
        // archetype that carries abilities: DefinitionSectionsJson.MergeChain concatenates abilities
        // and retains `extends`, and WriteDefinition emits both the merged entity and the archetype,
        // so re-reading re-appends the inherited abilities (everdell's event1 grows 2 → 3 → 4 per
        // pass). The edit engine re-reads the whole canonical bundle on every mutation, so even an
        // identity write to the trivial `game` section moves the hash. This test pins that behaviour
        // so it stays visible; byte-exact editing of archetype games needs an engine change.
        await using var client = await McpTestServer.ConnectAsync();

        var open = McpTestServer.ResultJson(await client.CallToolAsync(
            "open_workspace",
            new Dictionary<string, object?> { ["path"] = McpTestServer.GamePath("everdell-duo") }));
        var id = open["workspaceId"]!.GetValue<string>();
        var hash0 = open["hash"]!.GetValue<string>();

        var element = McpTestServer.ResultJson(await client.CallToolAsync(
            "read_element",
            new Dictionary<string, object?> { ["workspaceId"] = id, ["path"] = "game" }));
        var write = McpTestServer.ResultJson(await client.CallToolAsync(
            "write_element",
            new Dictionary<string, object?> { ["workspaceId"] = id, ["path"] = "game", ["json"] = element }));

        Assert.NotEqual(hash0, write["hash"]!.GetValue<string>());
    }

    [Fact]
    public async Task Editing_an_element_reads_the_change_back_and_moves_the_hash()
    {
        await using var client = await McpTestServer.ConnectAsync();
        var (id, hash0) = await OpenGrant(client);

        var counter = (JsonObject)McpTestServer.ResultJson(await client.CallToolAsync(
            "read_element",
            new Dictionary<string, object?> { ["workspaceId"] = id, ["path"] = "counters/0" }));
        Assert.Equal("points", counter["id"]!.GetValue<string>());

        counter["start"] = 5;
        var write = McpTestServer.ResultJson(await client.CallToolAsync(
            "write_element",
            new Dictionary<string, object?> { ["workspaceId"] = id, ["path"] = "counters/0", ["json"] = counter }));

        // The edit is structurally valid, the hash moved, and the write reports the path it changed.
        Assert.True(write["diagnostics"]!["isValid"]!.GetValue<bool>());
        Assert.NotEqual(hash0, write["hash"]!.GetValue<string>());
        Assert.Equal("counters/0", write["newOrChanged"]!.GetValue<string>());

        var reread = (JsonObject)McpTestServer.ResultJson(await client.CallToolAsync(
            "read_element",
            new Dictionary<string, object?> { ["workspaceId"] = id, ["path"] = "counters/0" }));
        Assert.Equal(5, reread["start"]!.GetValue<int>());
    }

    [Fact]
    public async Task Deleting_an_element_surfaces_a_now_dangling_reference()
    {
        await using var client = await McpTestServer.ConnectAsync();
        var (id, _) = await OpenGrant(client);

        // Add a procedure and make an action step call it — a reference the validator checks
        // statically (unlike in-effect counter refs). The wired-up definition is valid...
        await client.CallToolAsync("write_section", new Dictionary<string, object?>
        {
            ["workspaceId"] = id,
            ["section"] = "procedures",
            ["json"] = new JsonObject
            {
                ["helper"] = new JsonObject
                {
                    ["effect"] = new JsonObject { ["op"] = "gain", ["counter"] = "points", ["amount"] = 1, ["to"] = "$you" },
                },
            },
        });
        const string callPath = "actions/0/effect/steps/1";
        var wired = McpTestServer.ResultJson(await client.CallToolAsync("write_element", new Dictionary<string, object?>
        {
            ["workspaceId"] = id,
            ["path"] = callPath,
            ["json"] = new JsonObject { ["op"] = "call", ["procedure"] = "helper" },
        }));
        Assert.True(wired["diagnostics"]!["isValid"]!.GetValue<bool>());

        // ...until the procedure it calls is removed: the dangling call must show up as an error.
        var delete = McpTestServer.ResultJson(await client.CallToolAsync("delete_element",
            new Dictionary<string, object?> { ["workspaceId"] = id, ["path"] = "procedures/helper" }));

        Assert.False(delete["diagnostics"]!["isValid"]!.GetValue<bool>());
        Assert.Contains(
            delete["diagnostics"]!["diagnostics"]!.AsArray(),
            d => d!["code"]!.GetValue<string>() == "references.unknownProcedure"
                && d["path"]!.GetValue<string>() == callPath);
    }

    [Fact]
    public async Task A_broken_reference_reports_a_diagnostic_at_the_exact_edited_path()
    {
        await using var client = await McpTestServer.ConnectAsync();
        var (id, hash0) = await OpenGrant(client);

        // actions[0] ("place") is a seq; replace its step 1 with a call to a procedure that does not
        // exist. The reference error must land at the very path we wrote — this is the fidelity
        // guarantee: the edit path and the diagnostic path are the same walk over the same tree.
        const string path = "actions/0/effect/steps/1";
        var write = McpTestServer.ResultJson(await client.CallToolAsync("write_element", new Dictionary<string, object?>
        {
            ["workspaceId"] = id,
            ["path"] = path,
            ["json"] = new JsonObject { ["op"] = "call", ["procedure"] = "__missing__" },
        }));

        Assert.NotEqual(hash0, write["hash"]!.GetValue<string>());
        Assert.Contains(
            write["diagnostics"]!["diagnostics"]!.AsArray(),
            d => d!["code"]!.GetValue<string>() == "references.unknownProcedure"
                && d["path"]!.GetValue<string>() == path);

        // And the edit actually landed at that path.
        var reread = (JsonObject)McpTestServer.ResultJson(await client.CallToolAsync(
            "read_element",
            new Dictionary<string, object?> { ["workspaceId"] = id, ["path"] = path }));
        Assert.Equal("__missing__", reread["procedure"]!.GetValue<string>());
    }

    [Fact]
    public async Task Write_section_replaces_the_whole_section()
    {
        await using var client = await McpTestServer.ConnectAsync();
        var (id, hash0) = await OpenGrant(client);

        var replacement = new JsonArray
        {
            new JsonObject { ["id"] = "points", ["scope"] = "player", ["start"] = 0 },
            new JsonObject { ["id"] = "extra", ["scope"] = "game", ["start"] = 0 },
        };
        var write = McpTestServer.ResultJson(await client.CallToolAsync(
            "write_section",
            new Dictionary<string, object?> { ["workspaceId"] = id, ["section"] = "counters", ["json"] = replacement }));

        Assert.NotEqual(hash0, write["hash"]!.GetValue<string>());

        var list = McpTestServer.ResultJson(await client.CallToolAsync(
            "list_elements",
            new Dictionary<string, object?> { ["workspaceId"] = id, ["section"] = "counters" }));
        var counterPaths = list["sections"]!.AsArray().Single()!["paths"]!.AsArray()
            .Select(p => p!.GetValue<string>()).ToList();
        Assert.Equal(["counters/0", "counters/1"], counterPaths);

        var added = (JsonObject)McpTestServer.ResultJson(await client.CallToolAsync(
            "read_element",
            new Dictionary<string, object?> { ["workspaceId"] = id, ["path"] = "counters/1" }));
        Assert.Equal("extra", added["id"]!.GetValue<string>());
    }

    [Fact]
    public async Task Create_list_and_close_manage_the_workspace_lifecycle()
    {
        await using var client = await McpTestServer.ConnectAsync();

        var game = new JsonObject
        {
            ["id"] = "probe",
            ["name"] = "Probe",
            ["version"] = "1.0.0",
            ["schema"] = 1,
            ["seats"] = new JsonArray { "a", "b" },
            ["kinds"] = new JsonArray { "card" },
        };
        var create = McpTestServer.ResultJson(await client.CallToolAsync(
            "create_workspace",
            new Dictionary<string, object?> { ["game"] = game }));
        var id = create["workspaceId"]!.GetValue<string>();
        Assert.False(string.IsNullOrEmpty(id));
        Assert.False(string.IsNullOrEmpty(create["hash"]!.GetValue<string>()));

        var list = McpTestServer.ResultJson(await client.CallToolAsync("list_workspaces"));
        var mine = list["workspaces"]!.AsArray().Single(w => w!["id"]!.GetValue<string>() == id)!;
        Assert.True(mine["dirty"]!.GetValue<bool>());
        Assert.True(mine["origin"] is null);

        var close = McpTestServer.ResultJson(await client.CallToolAsync(
            "close_workspace",
            new Dictionary<string, object?> { ["workspaceId"] = id }));
        Assert.True(close["ok"]!.GetValue<bool>());

        var after = McpTestServer.ResultJson(await client.CallToolAsync("list_workspaces"));
        Assert.DoesNotContain(after["workspaces"]!.AsArray(), w => w!["id"]!.GetValue<string>() == id);
    }

    [Fact]
    public async Task Save_then_reopen_preserves_the_definition_hash()
    {
        await using var client = await McpTestServer.ConnectAsync();
        var (id, hash0) = await OpenGrant(client);

        var dir = Directory.CreateTempSubdirectory("tte-mcp-save-");
        try
        {
            var save = McpTestServer.ResultJson(await client.CallToolAsync(
                "save_workspace",
                new Dictionary<string, object?> { ["workspaceId"] = id, ["path"] = dir.FullName }));
            Assert.Equal(hash0, save["hash"]!.GetValue<string>());
            Assert.Contains(save["files"]!.AsArray(), f => f!.GetValue<string>() == "game.json");

            var reopen = McpTestServer.ResultJson(await client.CallToolAsync(
                "open_workspace",
                new Dictionary<string, object?> { ["path"] = dir.FullName }));
            Assert.Equal(hash0, reopen["hash"]!.GetValue<string>());
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Unknown_workspace_and_bad_path_are_domain_errors()
    {
        await using var client = await McpTestServer.ConnectAsync();

        var unknown = await client.CallToolAsync(
            "read_definition",
            new Dictionary<string, object?> { ["workspaceId"] = "ws-nope" });
        Assert.True(unknown.IsError ?? false);
        Assert.Equal("workspace.unknown", McpTestServer.ResultJson(unknown)["error"]!["code"]!.GetValue<string>());

        var (id, _) = await OpenGrant(client);
        var badPath = await client.CallToolAsync(
            "read_element",
            new Dictionary<string, object?> { ["workspaceId"] = id, ["path"] = "entities/does-not-exist" });
        Assert.True(badPath.IsError ?? false);
        Assert.Equal("path.notFound", McpTestServer.ResultJson(badPath)["error"]!["code"]!.GetValue<string>());
    }

    private static async Task<(string Id, string Hash)> OpenGrant(ModelContextProtocol.Client.McpClient client)
    {
        var open = McpTestServer.ResultJson(await client.CallToolAsync(
            "open_workspace",
            new Dictionary<string, object?> { ["path"] = McpTestServer.GamePath("grant") }));
        return (open["workspaceId"]!.GetValue<string>(), open["hash"]!.GetValue<string>());
    }
}
