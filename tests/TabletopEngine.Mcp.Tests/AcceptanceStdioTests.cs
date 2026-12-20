using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ModelContextProtocol.Client;
using Xunit;
using static TabletopEngine.Mcp.Tests.McpTestServer;

namespace TabletopEngine.Mcp.Tests;

/// <summary>Job B V1 acceptance (docs/mcp-design/01-authoring-server.md §8): an agent, through these
/// tools alone and with NO hand-editing of files, opens Everdell Duo, reads and writes a card,
/// authors a NEW card end-to-end (the §5 worked Crane-style discount — avoiding the $this give-up
/// footgun by discarding the carrier via a selector, docs/engine-reference/03-authoring.md §4.1),
/// validates it clean, fuzzes and balances the result into structured reports, and saves a clean file
/// map whose hash it reports. Drives the real server over stdio.</summary>
public class AcceptanceStdioTests
{
    [Fact]
    public async Task Job_B_V1_closes_the_author_loop_on_everdell()
    {
        await using var client = await ConnectAsync();

        // 1. Open Everdell Duo; read its parse status + section map.
        var open = ResultJson(await client.CallToolAsync(
            "open_workspace",
            new Dictionary<string, object?> { ["path"] = GamePath("everdell-duo") }));
        var id = open["workspaceId"]!.GetValue<string>();
        Assert.False(string.IsNullOrEmpty(open["hash"]!.GetValue<string>()));
        Assert.True(open["parse"]!.AsArray().All(d => d!["severity"]!.GetValue<string>() != "error"),
            "everdell-duo should parse without errors");
        var sections = open["sections"]!.AsArray().Select(s => s!.GetValue<string>()).ToHashSet();
        foreach (var expected in new[] { "game", "entities", "actions", "flow", "scoring", "archetypes" })
        {
            Assert.Contains(expected, sections);
        }

        // 2. Read an existing card and write it back, re-validated at its path.
        var bank = ResultJson(await client.CallToolAsync(
            "read_element",
            new Dictionary<string, object?> { ["workspaceId"] = id, ["path"] = "entities/bank" }));
        var rewrite = ResultJson(await client.CallToolAsync("write_element", new Dictionary<string, object?>
        {
            ["workspaceId"] = id,
            ["path"] = "entities/bank",
            ["json"] = bank,
        }));
        Assert.Equal("entities/bank", rewrite["newOrChanged"]!.GetValue<string>());

        // 3. Author a NEW card end-to-end: a Crane-style discount — reduce any construction cost by 3,
        //    and discard the carrier when used. The self-discard give-up is authored as a SELECTOR
        //    (match the carrier in the active city by a unique prop), NOT { "from": "$this" }, which
        //    would resolve to the empty set (a silently free discount — §4.1).
        var newCard = new JsonObject
        {
            ["extends"] = new JsonArray("construction", "governance"),
            ["props"] = new JsonObject { ["points"] = 1, ["mcpTag"] = "mcpCrane" },
            ["cost"] = new JsonObject
            {
                ["giveUp"] = new JsonArray(new JsonObject
                {
                    ["from"] = new JsonObject { ["zone"] = "hand:$you" },
                    ["to"] = "discard",
                }),
            },
            ["abilities"] = new JsonArray(new JsonObject
            {
                ["type"] = "costModifier",
                ["id"] = "mcpCrane",
                ["group"] = "star",
                ["appliesTo"] = new JsonObject { ["where"] = new JsonObject { ["type"] = "construction" } },
                ["change"] = new JsonObject { ["type"] = "reduce", ["any"] = 3 },
                ["price"] = new JsonObject
                {
                    ["giveUp"] = new JsonArray(new JsonObject
                    {
                        // The carrier, selected — not "$this".
                        ["from"] = new JsonObject
                        {
                            ["zone"] = "city:$you",
                            ["where"] = new JsonObject { ["mcpTag"] = "mcpCrane" },
                        },
                        ["to"] = "discard",
                    }),
                },
            }),
        };

        var write = ResultJson(await client.CallToolAsync("write_element", new Dictionary<string, object?>
        {
            ["workspaceId"] = id,
            ["path"] = "entities/mcpCrane",
            ["json"] = newCard,
        }));
        Assert.Equal("entities/mcpCrane", write["newOrChanged"]!.GetValue<string>());
        Assert.True(write["diagnostics"]!["isValid"]!.GetValue<bool>(),
            "the new card must validate clean: " + write["diagnostics"]!.ToJsonString());

        // 4a. validate() confirms it clean, standalone — but STRUCTURALLY clean is not CORRECT (§6).
        var validate = ResultJson(await client.CallToolAsync(
            "validate", new Dictionary<string, object?> { ["workspaceId"] = id }));
        Assert.True(validate["isValid"]!.GetValue<bool>(), validate.ToJsonString());

        // 4b. fuzz is the real correctness net: Everdell's setup builds the deck from every kind:card
        //     entity, so the new card makes 81 cards and trips the authored cardsConserved invariant
        //     (count(kind card) == 80) — something validate cannot catch. This is the two-tier honesty
        //     in action: valid, but not yet correct.
        var caught = ResultJson(await client.CallToolAsync("fuzz", new Dictionary<string, object?>
        {
            ["workspaceId"] = id,
            ["games"] = 5,
            ["seed"] = 1,
        }));
        Assert.True(caught["failures"]!.GetValue<int>() > 0, "fuzz should catch the conservation break");
        Assert.Contains(caught["failureReasons"]!.AsArray(),
            r => r!.GetValue<string>().Contains("cardsConserved"));
        Assert.NotEmpty(caught["failureRecords"]!.AsArray());   // each failure is a replayable record

        // Fix the loop like a real author would: update the conservation count to 81.
        var inv = (JsonObject)ResultJson(await client.CallToolAsync("read_element",
            new Dictionary<string, object?> { ["workspaceId"] = id, ["path"] = "checks/invariants/0" }));
        inv["holds"]!["eq"]!.AsArray()[1] = 81;
        await client.CallToolAsync("write_element", new Dictionary<string, object?>
        {
            ["workspaceId"] = id,
            ["path"] = "checks/invariants/0",
            ["json"] = inv,
        });

        // 4c. Now fuzz() — a quick draft — returns a structured FuzzReport with no failures.
        var fuzz = ResultJson(await client.CallToolAsync("fuzz", new Dictionary<string, object?>
        {
            ["workspaceId"] = id,
            ["games"] = 20,
            ["seed"] = 1,
        }));
        Assert.Equal(20, fuzz["games"]!.GetValue<int>());
        Assert.NotNull(fuzz["nodesNeverReached"]);
        Assert.Equal(0, fuzz["failures"]!.GetValue<int>());
        Assert.Empty(fuzz["failureReasons"]!.AsArray());

        // 4c. balance() returns the canonical BalanceReport JSON with a clean integrity section.
        var balance = ResultJson(await client.CallToolAsync("balance", new Dictionary<string, object?>
        {
            ["workspaceId"] = id,
            ["games"] = 6,
            ["seed"] = 1,
        }));
        Assert.NotNull(balance["outcomes"]);
        Assert.NotNull(balance["coverage"]);
        var integrity = balance["integrity"]!;
        Assert.True(integrity["clean"]!.GetValue<bool>(), "balance integrity must be clean: " + integrity.ToJsonString());
        Assert.Equal(0, integrity["faults"]!.GetValue<int>());
        Assert.Equal(0, integrity["invariantBreaks"]!.GetValue<int>());

        // 5. Save a clean file map; report its hash.
        var saveDir = Path.Combine(Path.GetTempPath(), "mcp-accept-" + System.Guid.NewGuid().ToString("N"));
        try
        {
            var save = ResultJson(await client.CallToolAsync("save_workspace", new Dictionary<string, object?>
            {
                ["workspaceId"] = id,
                ["path"] = saveDir,
            }));
            Assert.NotEmpty(save["files"]!.AsArray());
            var savedHash = save["hash"]!.GetValue<string>();
            Assert.False(string.IsNullOrEmpty(savedHash));

            // The clean file map reopens and re-validates — a usable, loadable artifact.
            var reopen = ResultJson(await client.CallToolAsync(
                "open_workspace", new Dictionary<string, object?> { ["path"] = saveDir }));
            var reopenId = reopen["workspaceId"]!.GetValue<string>();
            var revalidate = ResultJson(await client.CallToolAsync(
                "validate", new Dictionary<string, object?> { ["workspaceId"] = reopenId }));
            Assert.True(revalidate["isValid"]!.GetValue<bool>(), revalidate.ToJsonString());

            // NOTE: the reopened hash is NOT asserted equal to the saved hash. For a game whose
            // entities `extends` an archetype carrying abilities (everdell-duo), the frozen engine's
            // WriteDefinition → ReadDefinition is not idempotent — it re-appends inherited abilities on
            // read, so a save→reopen moves the hash. This is the M1-reported engine round-trip
            // limitation (see the build log), not an MCP-layer bug; the test reports the saved hash per
            // §8 rather than asserting round-trip hash equality here.
        }
        finally
        {
            if (Directory.Exists(saveDir))
            {
                Directory.Delete(saveDir, recursive: true);
            }
        }
    }
}
