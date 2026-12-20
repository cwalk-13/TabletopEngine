using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;
using static TabletopEngine.Mcp.Tests.McpTestServer;

namespace TabletopEngine.Mcp.Tests;

/// <summary>M3 proof for the validate &amp; test group (01-authoring-server.md §4 Group 5, §6),
/// per tool, over stdio on the small fast games. The whole-loop §8 acceptance is in
/// <see cref="AcceptanceStdioTests"/>; these pin each tool's contract and the two-tier honesty
/// (valid ≠ correct; an invalid definition is not run).</summary>
public class TestToolsStdioTests
{
    [Fact]
    public async Task Validate_reports_clean_then_catches_an_edit_that_breaks_a_reference()
    {
        await using var client = await ConnectAsync();
        var id = await Open(client, "grant");

        var clean = ResultJson(await client.CallToolAsync(
            "validate", new Dictionary<string, object?> { ["workspaceId"] = id }));
        Assert.True(clean["isValid"]!.GetValue<bool>(), clean.ToJsonString());

        // Point an action's effect at a procedure that does not exist — a reference validate DOES catch.
        await client.CallToolAsync("write_element", new Dictionary<string, object?>
        {
            ["workspaceId"] = id,
            ["path"] = "actions/0/effect",
            ["json"] = new JsonObject { ["op"] = "call", ["procedure"] = "__missing__" },
        });

        var broken = ResultJson(await client.CallToolAsync(
            "validate", new Dictionary<string, object?> { ["workspaceId"] = id }));
        Assert.False(broken["isValid"]!.GetValue<bool>());
        Assert.Contains(broken["diagnostics"]!.AsArray(),
            d => d!["code"]!.GetValue<string>() == "references.unknownProcedure");
    }

    [Fact]
    public async Task Fuzz_runs_a_clean_game_and_returns_a_structured_report()
    {
        await using var client = await ConnectAsync();
        var id = await Open(client, "nim");

        var fuzz = ResultJson(await client.CallToolAsync("fuzz", new Dictionary<string, object?>
        {
            ["workspaceId"] = id,
            ["games"] = 10,
            ["seed"] = 1,
        }));

        Assert.Equal(10, fuzz["games"]!.GetValue<int>());
        Assert.Equal(0, fuzz["failures"]!.GetValue<int>());
        Assert.Empty(fuzz["failureReasons"]!.AsArray());
        Assert.True(fuzz["maxStepsInOneAction"]!.GetValue<int>() > 0);   // instrumentation ran
        Assert.NotNull(fuzz["nodesNeverReached"]);
    }

    [Fact]
    public async Task Fuzz_refuses_to_run_an_invalid_definition_and_returns_the_load_diagnostics()
    {
        await using var client = await ConnectAsync();
        var id = await Open(client, "nim");

        // Break a reference so Load (which validates first) fails.
        await client.CallToolAsync("write_element", new Dictionary<string, object?>
        {
            ["workspaceId"] = id,
            ["path"] = "actions/0/effect",
            ["json"] = new JsonObject { ["op"] = "call", ["procedure"] = "__missing__" },
        });

        var result = await client.CallToolAsync("fuzz", new Dictionary<string, object?>
        {
            ["workspaceId"] = id,
            ["games"] = 5,
        });

        Assert.True(result.IsError ?? false);
        var json = ResultJson(result);
        Assert.Equal("load.invalid", json["error"]!["code"]!.GetValue<string>());
        // The load report rides along so the agent can fix it.
        Assert.False(json["error"]!["detail"]!["isValid"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Balance_returns_the_canonical_report_with_a_clean_integrity_section()
    {
        await using var client = await ConnectAsync();
        var id = await Open(client, "nim");

        var balance = ResultJson(await client.CallToolAsync("balance", new Dictionary<string, object?>
        {
            ["workspaceId"] = id,
            ["games"] = 20,
            ["seed"] = 1,
        }));

        Assert.True(balance["integrity"]!["clean"]!.GetValue<bool>(), balance["integrity"]!.ToJsonString());
        Assert.NotNull(balance["outcomes"]!["seats"]);
        Assert.Equal(20, balance["games"]!.GetValue<int>());
    }

    [Fact]
    public async Task Scenario_passes_a_clean_script_and_fails_an_illegal_one()
    {
        await using var client = await ConnectAsync();
        var id = await Open(client, "nim");

        // Empty script, expecting the definition's invariants (nim has none) on the opening state: pass.
        var pass = ResultJson(await client.CallToolAsync("scenario", new Dictionary<string, object?>
        {
            ["workspaceId"] = id,
            ["scenario"] = new JsonObject { ["id"] = "opening", ["seed"] = 1 },
        }));
        Assert.True(pass["passed"]!.GetValue<bool>(), pass.ToJsonString());

        // A scripted action by a non-existent seat is rejected — the run stops and fails.
        var fail = ResultJson(await client.CallToolAsync("scenario", new Dictionary<string, object?>
        {
            ["workspaceId"] = id,
            ["scenario"] = new JsonObject
            {
                ["id"] = "wrong-seat",
                ["seed"] = 1,
                ["actions"] = new JsonArray(new JsonObject { ["actor"] = "nobody", ["type"] = "take" }),
            },
        }));
        Assert.False(fail["passed"]!.GetValue<bool>());
        Assert.NotEmpty(fail["failures"]!.AsArray());
    }

    [Fact]
    public async Task Replay_reproduces_a_fuzz_failure_record_with_no_divergence()
    {
        await using var client = await ConnectAsync();
        var id = await Open(client, "nim");

        // Plant an author invariant that cannot hold (pile is never -1), so fuzz produces a failing,
        // replayable record — the §3 property that a fuzz failure is a deterministic repro.
        await client.CallToolAsync("write_element", new Dictionary<string, object?>
        {
            ["workspaceId"] = id,
            ["path"] = "checks",
            ["json"] = new JsonObject
            {
                ["invariants"] = new JsonArray(new JsonObject
                {
                    ["id"] = "planted",
                    ["holds"] = new JsonObject
                    {
                        ["eq"] = new JsonArray(
                            new JsonObject { ["counter"] = "pile", ["of"] = "game" }, -1),
                    },
                }),
            },
        });

        var fuzz = ResultJson(await client.CallToolAsync("fuzz", new Dictionary<string, object?>
        {
            ["workspaceId"] = id,
            ["games"] = 3,
            ["seed"] = 1,
        }));
        Assert.True(fuzz["failures"]!.GetValue<int>() > 0);
        Assert.Contains(fuzz["failureReasons"]!.AsArray(), r => r!.GetValue<string>().Contains("planted"));

        var record = fuzz["failureRecords"]!.AsArray()[0]!;
        var replay = ResultJson(await client.CallToolAsync("replay", new Dictionary<string, object?>
        {
            ["workspaceId"] = id,
            ["record"] = record,
        }));

        Assert.Null(replay["divergedAt"]);                       // a faithful save: no divergence
        Assert.True(replay["definitionHashMatches"]!.GetValue<bool>());
        Assert.False(string.IsNullOrEmpty(replay["finalHash"]!.GetValue<string>()));
        Assert.True(replay["actions"]!.GetValue<int>() > 0);
    }

    private static async Task<string> Open(ModelContextProtocol.Client.McpClient client, string game)
    {
        var open = ResultJson(await client.CallToolAsync(
            "open_workspace", new Dictionary<string, object?> { ["path"] = GamePath(game) }));
        return open["workspaceId"]!.GetValue<string>();
    }
}
