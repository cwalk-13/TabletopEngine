using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using TabletopEngine.Definitions;
using Xunit;
using static TabletopEngine.Mcp.Tests.McpTestServer;

namespace TabletopEngine.Mcp.Tests;

/// <summary>M2 proof (docs/mcp-design/01-authoring-server.md §4 Group 2, §6, §8): the rest of the
/// Discovery group over stdio. get_schema returns the (shallow) editor schema; describe_events
/// returns all 16 fixed engine events with payloads; describe_diagnostics returns every diagnostic
/// code, cross-checked against the engine source (DefinitionValidator.cs + the JSON readers) so the
/// list cannot drift or invent a code, plus the known-gap warnings spec §6 makes mandatory.</summary>
public class DiscoveryToolsStdioTests
{
    private static readonly string[] DotCodePrefixes =
        ["structure", "identity", "numbers", "references", "flow", "procedures"];

    [Fact]
    public async Task Server_lists_all_three_discovery_tools()
    {
        await using var client = await ConnectAsync();

        var tools = (await client.ListToolsAsync()).Select(t => t.Name).ToHashSet();

        Assert.Contains("get_schema", tools);
        Assert.Contains("describe_events", tools);
        Assert.Contains("describe_diagnostics", tools);
    }

    [Fact]
    public async Task Get_schema_returns_the_section_level_editor_schema()
    {
        await using var client = await ConnectAsync();

        var result = await client.CallToolAsync("get_schema");

        Assert.False(result.IsError ?? false);
        var schema = ResultJson(result);

        // A JSON Schema with the sections typed and game/flow/scoring required — but op-name level
        // only, which is why the tool doc points op detail at describe_vocabulary.
        Assert.StartsWith("https://json-schema.org/draft/2020-12", schema["$schema"]!.GetValue<string>());
        var properties = schema["properties"]!.AsObject();
        foreach (var section in new[] { "game", "flow", "scoring", "entities", "actions", "counters" })
        {
            Assert.True(properties.ContainsKey(section), $"schema is missing section '{section}'");
        }

        var required = schema["required"]!.AsArray().Select(n => n!.GetValue<string>()).ToHashSet();
        Assert.Equal(new HashSet<string> { "game", "flow", "scoring" }, required);
    }

    [Fact]
    public async Task Describe_events_returns_all_sixteen_engine_events_matching_the_validator()
    {
        await using var client = await ConnectAsync();

        var result = await client.CallToolAsync("describe_events");

        Assert.False(result.IsError ?? false);
        var json = ResultJson(result);

        Assert.Equal(16, json["eventCount"]!.GetValue<int>());
        var events = json["events"]!.AsArray();
        Assert.Equal(16, events.Count);

        var reported = events.Select(e => e!["name"]!.GetValue<string>()).ToHashSet();
        // Cross-check: the reported names are exactly the validator's recognized engine-event set.
        Assert.Equal(RecognizedEngineEventsFromSource(), reported);

        // turnSkipped is emitted by the engine but is NOT a recognized trigger event — it must be
        // absent from the list and called out as a caveat instead (spec §6 / §7 gotcha).
        Assert.DoesNotContain("turnSkipped", reported);
        Assert.Contains(
            json["caveats"]!.AsArray(),
            c => c!.GetValue<string>().Contains("turnSkipped"));

        // Payload spot-checks against Machine.cs ground truth.
        var counterChanged = Event(json, "counterChanged");
        Assert.True(Field(counterChanged, "player")["optional"]!.GetValue<bool>());
        Assert.True(Field(counterChanged, "entity")["optional"]!.GetValue<bool>());
        Assert.False(Field(counterChanged, "counter")["optional"]!.GetValue<bool>());
        Assert.Equal("counter", Field(counterChanged, "counter")["type"]!.GetValue<string>());
        Assert.Equal("number", Field(counterChanged, "delta")["type"]!.GetValue<string>());

        Assert.Equal("text", Field(Event(json, "phaseBegan"), "phase")["type"]!.GetValue<string>());
        Assert.Equal("entity[]", Field(Event(json, "revealed"), "entities")["type"]!.GetValue<string>());
        Assert.Empty(Event(json, "gameStarted")["payload"]!.AsArray());
    }

    [Fact]
    public async Task Describe_diagnostics_semantic_codes_match_the_validator_source()
    {
        await using var client = await ConnectAsync();

        var json = ResultJson(await client.CallToolAsync("describe_diagnostics"));

        var reportedSemantic = json["diagnostics"]!.AsArray()
            .Where(d => d!["phase"]!.GetValue<string>() == "semantic")
            .Select(d => d!["code"]!.GetValue<string>())
            .ToHashSet();

        var validatorSource = File.ReadAllText(Path.Combine(DefinitionsSourceDir(), "DefinitionValidator.cs"));
        var inValidator = DotCodesIn(validatorSource);

        // Every code DefinitionValidator.cs actually produces is reported as semantic, and no semantic
        // code is reported that the validator does not produce (no invented codes).
        Assert.Equal(inValidator, reportedSemantic);
    }

    [Fact]
    public async Task Describe_diagnostics_lists_exactly_the_codes_the_engine_produces()
    {
        await using var client = await ConnectAsync();

        var json = ResultJson(await client.CallToolAsync("describe_diagnostics"));

        var reported = json["diagnostics"]!.AsArray()
            .Select(d => d!["code"]!.GetValue<string>())
            .ToHashSet();
        Assert.Equal(reported.Count, json["codeCount"]!.GetValue<int>());

        // Scan every diagnostic-code literal in the Definitions assembly (parse readers, archetype
        // merge, and the validator). The reported set must equal it exactly — no missing, none invented.
        var inSource = new HashSet<string>();
        foreach (var file in Directory.EnumerateFiles(DefinitionsSourceDir(), "*.cs", SearchOption.AllDirectories))
        {
            inSource.UnionWith(DotCodesIn(File.ReadAllText(file)));
        }

        Assert.Equal(inSource, reported);

        // And the codes the engine reference §10 names are all present (belt and suspenders).
        foreach (var known in new[]
        {
            "identity.duplicateId", "numbers.minAboveMax", "numbers.startOutOfBounds",
            "references.unknownCounter", "references.unknownCounterGroup", "references.unknownProcedure",
            "references.unknownEvent", "references.undeclaredTriggerEvent", "references.undeclaredMetricEvent",
            "references.unknownEventField", "references.unknownArchetype", "procedures.recursion",
            "flow.missingStartPhase", "flow.nextGoesNowhere", "flow.archetypeCycle",
            "structure.unknownOp", "structure.unknownSection", "structure.unknownProperty", "structure.parseError",
        })
        {
            Assert.Contains(known, reported);
        }
    }

    [Fact]
    public async Task Describe_diagnostics_surfaces_the_known_gaps_validate_cannot_catch()
    {
        await using var client = await ConnectAsync();

        var json = ResultJson(await client.CallToolAsync("describe_diagnostics"));
        var gaps = string.Join("\n", json["notStaticallyCaught"]!.AsArray().Select(n => n!.GetValue<string>()));

        Assert.Contains("checks.expect", gaps);           // inert — use an invariant
        Assert.Contains("$var", gaps);                     // matched literally
        Assert.Contains("$this", gaps);                    // give-up resolves empty
        Assert.Contains("Warning", gaps);                  // no warning-severity checks
    }

    // ---- helpers -----------------------------------------------------------------------------

    private static HashSet<string> DotCodesIn(string source)
    {
        var rx = new Regex("\"(" + string.Join('|', DotCodePrefixes) + ")\\.[A-Za-z]+\"");
        return rx.Matches(source).Select(m => m.Value.Trim('"')).ToHashSet();
    }

    /// <summary>The validator's recognized engine-event names, read straight from the EngineEvents
    /// array literal in DefinitionValidator.cs — the authority for what a trigger 'on' may name.</summary>
    private static HashSet<string> RecognizedEngineEventsFromSource()
    {
        var text = File.ReadAllText(Path.Combine(DefinitionsSourceDir(), "DefinitionValidator.cs"));
        var start = text.IndexOf("EngineEvents", System.StringComparison.Ordinal);
        Assert.True(start >= 0, "EngineEvents not found in DefinitionValidator.cs");
        var open = text.IndexOf('[', start);
        var close = text.IndexOf(']', open);
        var block = text.Substring(open, close - open);
        return Regex.Matches(block, "\"([a-zA-Z]+)\"").Select(m => m.Groups[1].Value).ToHashSet();
    }

    private static System.Text.Json.Nodes.JsonNode Event(System.Text.Json.Nodes.JsonNode json, string name) =>
        json["events"]!.AsArray().Single(e => e!["name"]!.GetValue<string>() == name)!;

    private static System.Text.Json.Nodes.JsonNode Field(System.Text.Json.Nodes.JsonNode ev, string field) =>
        ev["payload"]!.AsArray().Single(f => f!["name"]!.GetValue<string>() == field)!;
}
