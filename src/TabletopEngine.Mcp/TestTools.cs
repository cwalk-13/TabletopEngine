using System.Collections.Generic;
using System.Collections.Immutable;
using System.ComponentModel;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TabletopEngine.Core;
using TabletopEngine.Definitions;
using TabletopEngine.Testing;

namespace TabletopEngine.Mcp;

/// <summary>Group 5 — validate &amp; test (01-authoring-server.md §4 Group 5, §6; the CLI is the
/// reference wiring, docs/engine-reference/04-testing.md §7). The second half of the author loop:
/// after discovery/read/mutate, an agent asks "does it work? is it any good?". Each tool wraps one
/// Testing-assembly call sequence over the workspace's live definition and returns the engine's own
/// deterministic, machine-readable product.
///
/// Honesty (spec §6): <c>validate</c> passing means STRUCTURALLY SOUND, not CORRECT — validation is a
/// representative slice (scope, most in-effect refs and invoke ability names are not caught). <c>fuzz</c>
/// is the real correctness net. The tool descriptions say so, so a caller never reads is_valid:true as
/// "done".</summary>
internal static class TestTools
{
    private static readonly ImmutableSortedDictionary<string, string> NoOptions =
        ImmutableSortedDictionary.Create<string, string>(StringComparer.Ordinal);

    public static IEnumerable<McpServerTool> CreateAll()
    {
        yield return Tool((Func<string, CallToolResult>)Validate, "validate", "Validate the definition",
            "Run DefinitionJson.Validate over the workspace's definition and return the full report "
            + "{ isValid, diagnostics[] } (each diagnostic has a code and a path; interpret them with "
            + "describe_diagnostics). IMPORTANT (spec §6): isValid:true means STRUCTURALLY SOUND, NOT "
            + "correct. Validation is a representative slice — scope errors, most in-effect references, "
            + "and invoke ability names are NOT statically caught; they fizzle at run time. fuzz is the "
            + "real correctness net — do not treat a clean validate as 'done'.", readOnly: true);

        yield return Tool((Func<string, int?, ulong?, int?, int?, CallToolResult>)Fuzz, "fuzz", "Fuzz the definition",
            "Play many seeded random games (Simulator.Fuzz), checking every correctness invariant after "
            + "every action — the real correctness net (spec §6), where validate is only structural. "
            + "Builds the engine via GameEngine.Load, which validates first: if the definition does not "
            + "validate it is NOT run and the load diagnostics are returned instead. Returns the FuzzReport "
            + "as JSON: failures (each a replayable GameRecord you can feed to replay, with its reason), "
            + "nodesNeverReached (dead content under random play), and the worst step/trigger counts. "
            + "'games' defaults to a QUICK DRAFT (200); a deep check (thousands) is opt-in. Runs "
            + "synchronously — a 10k-game run on a big game (Everdell ~0.3–0.5 s/game) takes minutes; "
            + "start small.", readOnly: true);

        yield return Tool((Func<string, int?, ulong?, int?, string?, CallToolResult>)Balance, "balance", "Balance-test the definition",
            "Run the balance pipeline (BalanceLab.Run → BalanceReport.Summarize) and return "
            + "BalanceReport.ToJson() — the timing-free, deterministic machine product: per-seat win rate "
            + "with Wilson intervals, length/score distributions, score composition, declared-metric "
            + "summaries, and coverage (dead cards/nodes). A non-empty 'integrity' section means a logic "
            + "flaw (a faulted or invariant-broken game). Like fuzz, builds via GameEngine.Load (invalid "
            + "⇒ not run, load diagnostics returned). Caveat: uniform-random play measures STRUCTURAL "
            + "balance, not skilled balance — read every number 'under uniform-random'. 'games' defaults "
            + "to a QUICK DRAFT (200); thousands is opt-in and takes minutes on a big game.", readOnly: true);

        yield return Tool((Func<string, JsonElement, CallToolResult>)Replay, "replay", "Replay a recorded game",
            "Replay a saved GameRecord (as produced by fuzz's failures) against the workspace's "
            + "definition via Replayer.Replay, and return { divergedAt, finalHash, actions, "
            + "definitionHashMatches }. divergedAt is null on a clean replay, or the first action index "
            + "that failed or whose checkpoint mismatched. 'record' is the GameRecord JSON "
            + "(GameJson.ReadRecord). A false definitionHashMatches warns the record was made for a "
            + "different definition version.", readOnly: true);

        yield return Tool((Func<string, JsonElement, CallToolResult>)Scenario, "scenario", "Run a scenario test",
            "Run an authored per-card scenario (ScenarioRunner.Run): start from a fresh NewGame, apply a "
            + "script of actions, and check expectations on the final state. The 'scenario' object is "
            + "{ id?: string, seed?: number (NewGame seed, default 1), actions?: [{ actor, type, args? }], "
            + "expectInvariants?: bool (default true) }. A rejected or faulted scripted action stops the "
            + "run and is itself a failure; if expectInvariants is true the definition's own "
            + "checks.invariants are asserted on the final state. Returns { id, passed, failures[] }. "
            + "(V1 ergonomics: the start position is NewGame + the action script — see the build log; a "
            + "fully-authored starting GameState is a later helper.)", readOnly: true);
    }

    private static McpServerTool Tool(Delegate handler, string name, string title, string description, bool readOnly) =>
        McpServerTool.Create(handler, new McpServerToolCreateOptions
        {
            Name = name,
            Title = title,
            Description = description,
            ReadOnly = readOnly,
            Destructive = false,
            OpenWorld = false,
        });

    // ---- validate ----------------------------------------------------------------------------

    private static CallToolResult Validate([Description("Workspace id.")] string workspaceId)
    {
        lock (WorkspaceStore.Gate)
        {
            if (!WorkspaceStore.TryGet(workspaceId, out var ws))
            {
                return UnknownWorkspace(workspaceId);
            }

            var semantic = DefinitionJson.Validate(ws.Definition);
            ws.LastValidate = semantic;

            // The full current report: any parse diagnostics from the load (a folder may open with
            // errors) then the semantic pass — the same ordering the mutate tools return.
            var combined = ws.LastParse is { } parse
                ? new ValidationReport(parse.Diagnostics.AddRange(semantic.Diagnostics))
                : semantic;

            return ToolResults.Ok(Dtos.ToReportDto(combined));
        }
    }

    // ---- fuzz --------------------------------------------------------------------------------

    private static CallToolResult Fuzz(
        [Description("Workspace id.")] string workspaceId,
        [Description("Games to play. Default 200 (a quick draft); thousands is a deep, slower check.")] int? games = null,
        [Description("Master seed. Default 1 — same seed ⇒ same report (bar wall-clock mean).")] ulong? seed = null,
        [Description("Worker threads (0 = one per core). Default 0.")] int? jobs = null,
        [Description("Round-trip the live state every N actions (0 = never). Default 0.")] int? roundTrip = null)
    {
        lock (WorkspaceStore.Gate)
        {
            if (!WorkspaceStore.TryGet(workspaceId, out var ws))
            {
                return UnknownWorkspace(workspaceId);
            }

            if (!TryLoad(ws, out var engine, out var loadError))
            {
                return loadError;
            }

            var options = new FuzzOptions(new SimOptions(RoundTripEvery: roundTrip ?? 0), Parallelism: jobs ?? 0);
            var report = Simulator.Fuzz(engine, games ?? 200, seed ?? 1, options);

            var failureRecords = report.Failures
                .Select(r => (JsonNode)JsonNode.Parse(GameJson.WriteRecord(r))!)
                .ToImmutableArray();

            return ToolResults.Ok(new FuzzResult(
                report.Games,
                report.Failures.Length,
                report.FailureReasons,
                failureRecords,
                report.MeanGameMs,
                report.MaxStepsInOneAction,
                report.MaxTriggersInOneAction,
                report.NodesNeverReached));
        }
    }

    // ---- balance -----------------------------------------------------------------------------

    private static CallToolResult Balance(
        [Description("Workspace id.")] string workspaceId,
        [Description("Games to play. Default 200 (a quick draft); thousands is a deep, slower check.")] int? games = null,
        [Description("Master seed. Default 1 — same seed ⇒ byte-identical report.")] ulong? seed = null,
        [Description("Worker threads (0 = one per core). Default 0.")] int? jobs = null,
        [Description("Comma-separated declared-metric ids to restrict the computed set. Omit for all.")] string? only = null)
    {
        lock (WorkspaceStore.Gate)
        {
            if (!WorkspaceStore.TryGet(workspaceId, out var ws))
            {
                return UnknownWorkspace(workspaceId);
            }

            if (!TryLoad(ws, out var engine, out var loadError))
            {
                return loadError;
            }

            var options = new BalanceOptions(
                Games: games ?? 200,
                Seed: seed ?? 1,
                OnlyMetrics: only is { } ids
                    ? ids.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToImmutableArray()
                    : null,
                MaxDegreeOfParallelism: jobs is > 0 ? jobs : null);

            var run = BalanceLab.Run(engine, options);
            var report = BalanceReport.Summarize(run, engine.Definition);

            // ToJson() is the canonical, deterministic, timing-free surface — embed it verbatim.
            return ToolResults.Ok(JsonNode.Parse(report.ToJson())!);
        }
    }

    // ---- replay ------------------------------------------------------------------------------

    private static CallToolResult Replay(
        [Description("Workspace id.")] string workspaceId,
        [Description("The GameRecord JSON (as fuzz returns in its failures).")] JsonElement record)
    {
        lock (WorkspaceStore.Gate)
        {
            if (!WorkspaceStore.TryGet(workspaceId, out var ws))
            {
                return UnknownWorkspace(workspaceId);
            }

            if (record.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            {
                return ToolResults.Error("badArgument", "replay needs a 'record' (a GameRecord JSON object).");
            }

            if (!TryLoad(ws, out var engine, out var loadError))
            {
                return loadError;
            }

            GameRecord parsed;
            try
            {
                parsed = GameJson.ReadRecord(record.GetRawText());
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
            {
                return ToolResults.Error("record.invalid", $"The 'record' is not a readable GameRecord: {ex.Message}");
            }

            var result = Replayer.Replay(engine, parsed);
            var matches = string.Equals(parsed.DefinitionHash, engine.DefinitionHash, StringComparison.Ordinal);
            return ToolResults.Ok(new ReplayResultDto(
                result.DivergedAt,
                GameJson.Hash(result.State),
                parsed.Actions.Length,
                matches));
        }
    }

    // ---- scenario ----------------------------------------------------------------------------

    private static CallToolResult Scenario(
        [Description("Workspace id.")] string workspaceId,
        [Description("The scenario: { id?, seed?, actions?: [{ actor, type, args? }], expectInvariants? }.")] JsonElement scenario)
    {
        lock (WorkspaceStore.Gate)
        {
            if (!WorkspaceStore.TryGet(workspaceId, out var ws))
            {
                return UnknownWorkspace(workspaceId);
            }

            if (scenario.ValueKind != JsonValueKind.Object)
            {
                return ToolResults.Error("badArgument", "scenario needs a 'scenario' object.");
            }

            if (!TryLoad(ws, out var engine, out var loadError))
            {
                return loadError;
            }

            var id = scenario.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String
                ? idEl.GetString()!
                : "scenario";
            var seed = scenario.TryGetProperty("seed", out var seedEl) && seedEl.ValueKind == JsonValueKind.Number
                ? seedEl.GetUInt64()
                : 1UL;
            var expectInvariants = !scenario.TryGetProperty("expectInvariants", out var exEl)
                || exEl.ValueKind != JsonValueKind.False;

            ImmutableArray<GameAction> actions;
            try
            {
                actions = ParseActions(scenario);
            }
            catch (ArgumentException ex)
            {
                return ToolResults.Error("scenario.invalidAction", ex.Message);
            }

            GameState start;
            try
            {
                start = engine.NewGame(new GameSetup(seed, NoOptions));
            }
            catch (Exception ex)
            {
                return ToolResults.Error("scenario.setupFailed", $"NewGame faulted building the start state: {ex.Message}");
            }

            var expect = expectInvariants && !engine.Definition.Checks.Invariants.IsDefaultOrEmpty
                ? engine.Definition.Checks.Invariants
                : ImmutableArray<NamedCondition>.Empty;

            var result = ScenarioRunner.Run(engine, new Scenario(id, start, actions, expect));
            return ToolResults.Ok(new ScenarioResultDto(result.Id, result.Passed, result.Failures));
        }
    }

    private static ImmutableArray<GameAction> ParseActions(JsonElement scenario)
    {
        if (!scenario.TryGetProperty("actions", out var actionsEl) || actionsEl.ValueKind == JsonValueKind.Null)
        {
            return ImmutableArray<GameAction>.Empty;
        }

        if (actionsEl.ValueKind != JsonValueKind.Array)
        {
            throw new ArgumentException("scenario.actions must be an array of { actor, type, args? }.");
        }

        var builder = ImmutableArray.CreateBuilder<GameAction>();
        foreach (var a in actionsEl.EnumerateArray())
        {
            if (a.ValueKind != JsonValueKind.Object
                || !a.TryGetProperty("actor", out var actor) || actor.ValueKind != JsonValueKind.String
                || !a.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String)
            {
                throw new ArgumentException("each scenario action needs a string 'actor' and 'type'.");
            }

            var args = ImmutableSortedDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
            if (a.TryGetProperty("args", out var argsEl) && argsEl.ValueKind == JsonValueKind.Object)
            {
                foreach (var arg in argsEl.EnumerateObject())
                {
                    args[arg.Name] = arg.Value.ValueKind == JsonValueKind.String
                        ? arg.Value.GetString()!
                        : arg.Value.GetRawText();
                }
            }

            builder.Add(new GameAction(new PlayerId(actor.GetString()!), type.GetString()!, args.ToImmutable()));
        }

        return builder.ToImmutable();
    }

    // ---- shared ------------------------------------------------------------------------------

    /// <summary>Build the engine from the workspace's definition. GameEngine.Load validates first; if
    /// the definition is invalid the engine is null — the tool returns the load diagnostics rather than
    /// running (the two-tier honesty: a run needs structural validity).</summary>
    private static bool TryLoad(Workspace ws, out GameEngine engine, out CallToolResult error)
    {
        var load = GameEngine.Load(ws.Definition);
        if (load.Engine is null)
        {
            engine = null!;
            error = ToolResults.Error(
                "load.invalid",
                "The definition does not validate, so it cannot be loaded or run. Fix the diagnostics "
                + "in 'detail' first (validate shows the same report).",
                McpJson.ToNode(Dtos.ToReportDto(load.Report)));
            return false;
        }

        engine = load.Engine;
        error = null!;
        return true;
    }

    private static CallToolResult UnknownWorkspace(string id) =>
        ToolResults.Error("workspace.unknown", $"No open workspace '{id}'. Open or create one first.");
}

/// <summary>fuzz's payload. <c>FailureRecords</c> carries each failing game as a replayable GameRecord
/// (GameJson.WriteRecord, embedded verbatim), parallel to <c>FailureReasons</c>. <c>MeanGameMs</c> is
/// wall-clock — the one non-deterministic field.</summary>
internal sealed record FuzzResult(
    int Games,
    int Failures,
    ImmutableArray<string> FailureReasons,
    ImmutableArray<JsonNode> FailureRecords,
    double MeanGameMs,
    int MaxStepsInOneAction,
    int MaxTriggersInOneAction,
    ImmutableArray<string> NodesNeverReached);

/// <summary>replay's payload: where (if anywhere) the record diverged, the final state hash, the action
/// count, and whether the record's definition hash matches this workspace's.</summary>
internal sealed record ReplayResultDto(int? DivergedAt, string FinalHash, int Actions, bool DefinitionHashMatches);

/// <summary>scenario's payload (ScenarioResult projected): pass/fail and the failing ids/reasons.</summary>
internal sealed record ScenarioResultDto(string Id, bool Passed, ImmutableArray<string> Failures);
