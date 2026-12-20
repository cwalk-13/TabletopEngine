using System.Collections.Generic;
using System.Collections.Immutable;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TabletopEngine.Definitions;

namespace TabletopEngine.Mcp;

/// <summary>The rest of Group 2 — Discovery (docs/mcp-design/01-authoring-server.md §4, §6): the
/// "read the manual" tools an authoring agent uses to orient itself, completing the trio begun by
/// describe_vocabulary (M0). All three are read-only and workspace-independent:
///
/// <list type="bullet">
/// <item><c>get_schema</c> — the editor-hint JSON Schema (<see cref="DefinitionJson.ExportSchema"/>),
/// section/op-name level only.</item>
/// <item><c>describe_events</c> — the 16 fixed engine events and their payloads, so an agent knows
/// what a trigger/rule can listen for.</item>
/// <item><c>describe_diagnostics</c> — every diagnostic code a load/validate can produce, each with
/// its meaning, so an agent can interpret a report. Spec §6 calls this mandatory discovery.</item>
/// </list>
///
/// Per spec §6 the known behaviours that <c>validate</c> will NOT catch are surfaced here (and in the
/// mutate tools) as tool-doc / result text, since a clean report does not mean they are absent. The
/// event and diagnostic data are ground truth from docs/engine-reference/03-authoring.md §7 / §10,
/// mirroring TabletopEngine.Core/Engine/Machine.cs (the engine-event emitters) and
/// TabletopEngine.Definitions/DefinitionValidator.cs + the JSON readers (the code producers); a test
/// cross-checks the diagnostic list against those sources.</summary>
internal static class DiscoveryTools
{
    public static IEnumerable<McpServerTool> CreateAll()
    {
        yield return SchemaTool();
        yield return EventsTool();
        yield return DiagnosticsTool();
    }

    // ---- get_schema --------------------------------------------------------------------------

    private static McpServerTool SchemaTool() => McpServerTool.Create(
        (Func<CallToolResult>)GetSchema,
        new McpServerToolCreateOptions
        {
            Name = "get_schema",
            Title = "Get the definition JSON Schema",
            Description =
                "Return DefinitionJson.ExportSchema() — a JSON Schema (draft 2020-12) for the game "
                + "definition format, for editor tooling (completion / inline errors on hand-edited "
                + "files). IMPORTANT: this schema is SECTION and OP-NAME level only. It types the "
                + "top-level sections (game/flow/scoring required) and constrains an effect's 'op' to "
                + "the OpCatalog name enum, but it does NOT model op field shapes or the "
                + "selector / expression / condition / reference unions. For exact op fields, their "
                + "reference kinds, and bind markers, rely on describe_vocabulary (OpCatalog), which is "
                + "the authoritative op reference; use get_schema only as a lightweight editor hint.",
            ReadOnly = true,
            Idempotent = true,
            Destructive = false,
            OpenWorld = false,
        });

    // The schema node is embedded verbatim (it is already canonical JSON from the engine), per the
    // ToolResults convention — the result's structured content IS the schema.
    private static CallToolResult GetSchema() => ToolResults.Ok(DefinitionJson.ExportSchema());

    // ---- describe_events ---------------------------------------------------------------------

    private static McpServerTool EventsTool() => McpServerTool.Create(
        (Func<CallToolResult>)DescribeEvents,
        new McpServerToolCreateOptions
        {
            Name = "describe_events",
            Title = "Describe the engine events",
            Description =
                "Return the 16 fixed engine events and their payload fields — the events the engine "
                + "itself emits from primitive ops and the turn/phase/game loop. You LISTEN for these "
                + "in a trigger or rule 'on' (and read a field as $event.<field>); you never declare or "
                + "raise them. Each entry gives the event name, its payload fields (name, type, whether "
                + "optional), and which ops / loop stage emit it. CAVEAT (surfaced here because "
                + "validate will NOT help): 'turnSkipped' {player} is emitted by the loop under "
                + "onNoAction:\"skip\", but it is NOT in the validator's recognized-event set, so a "
                + "trigger on:\"turnSkipped\" is flagged references.undeclaredTriggerEvent. To listen "
                + "for it without a validation error, declare it as a game event; otherwise avoid it. "
                + "Game-declared events (the 'events' section) are separate — raise them with emit and "
                + "listen with a matching 'on'.",
            ReadOnly = true,
            Idempotent = true,
            Destructive = false,
            OpenWorld = false,
        });

    private static CallToolResult DescribeEvents() =>
        ToolResults.Ok(new EventsResult(EngineEvents.Length, EngineEvents, EventCaveats));

    // ---- describe_diagnostics ----------------------------------------------------------------

    private static McpServerTool DiagnosticsTool() => McpServerTool.Create(
        (Func<CallToolResult>)DescribeDiagnostics,
        new McpServerToolCreateOptions
        {
            Name = "describe_diagnostics",
            Title = "Describe the diagnostic codes",
            Description =
                "Return every diagnostic code a load/validate can produce, each with its meaning and "
                + "the phase that emits it — so you can interpret a parse / validate report (the "
                + "diagnostics the mutate and open tools return, parse codes first then semantic). "
                + "Phase is 'parse' (structural: bad JSON, unknown section/op/property, wrong shape — "
                + "these also carry file/line/column), 'merge' (archetype resolution), or 'semantic' "
                + "(DefinitionJson.Validate). CRITICAL — validation is a representative slice, not "
                + "total, so a clean report means 'structurally valid', NOT 'correct'. These are NOT "
                + "caught and will fizzle or misbehave at run time (fuzz is the real net): "
                + "(1) checks.expect is parsed but NEVER evaluated — write deck-math as an 'invariant', "
                + "not an 'expect'; (2) a bare $var in a payload 'where' or a call/emit arg is kept as "
                + "literal text and matched literally, so e.g. a trigger where:{\"player\":\"$you\"} "
                + "rarely fires — prefer a seat id or an object form; (3) $this as a giveUp target "
                + "resolves to the EMPTY set (a silently free discount) — author the carrier give-up "
                + "via a selector, not \"$this\"; (4) scope errors, slot/table bounds, invoke ability "
                + "names, and most in-effect counter/zone/selector references are not statically "
                + "checked. Every diagnostic is Error severity (there are no Warning-level checks).",
            ReadOnly = true,
            Idempotent = true,
            Destructive = false,
            OpenWorld = false,
        });

    private static CallToolResult DescribeDiagnostics() =>
        ToolResults.Ok(new DiagnosticsResult(DiagnosticCodes.Length, DiagnosticCodes, NotStaticallyCaught));

    // ---- ground-truth data -------------------------------------------------------------------

    // The 16 fixed engine events (docs/engine-reference/03-authoring.md §7), mirroring the emitters in
    // TabletopEngine.Core/Engine/Machine.cs. Types: player | entity | entity[] | zone | counter |
    // number | text. turnSkipped is deliberately NOT here (see the tool description / EventCaveats).
    private static readonly ImmutableArray<EngineEventInfo> EngineEvents =
    [
        new("counterChanged",
            [new("player", "player", true), new("entity", "entity", true), new("counter", "counter", false),
             new("delta", "number", false), new("value", "number", false)],
            "gain / lose / set / transfer / pay (neither holder field present = game scope)"),
        new("entityMoved",
            [new("entity", "entity", false), new("from", "zone", false), new("to", "zone", false)],
            "move, refill, pay"),
        new("entityAttached",
            [new("entity", "entity", false), new("host", "entity", false), new("from", "zone", false),
             new("to", "zone", false)],
            "attach, pay"),
        new("abilityInvoked",
            [new("entity", "entity", false), new("ability", "text", false), new("player", "player", true)],
            "invoke"),
        new("zoneShuffled",
            [new("zone", "zone", false)],
            "shuffle"),
        new("revealed",
            [new("entities", "entity[]", false), new("player", "player", true)],
            "reveal (player absent = seen by every seat)"),
        new("rolled",
            [new("sides", "number", false), new("value", "number", false)],
            "roll"),
        new("actionTaken",
            [new("player", "player", false), new("action", "text", false)],
            "every applied action"),
        new("turnBegan",
            [new("player", "player", false)],
            "the turn loop"),
        new("turnEnded",
            [new("player", "player", false)],
            "the turn loop"),
        new("phaseBegan",
            [new("phase", "text", false)],
            "the phase loop"),
        new("phaseEnded",
            [new("phase", "text", false)],
            "the phase loop"),
        new("gameStarted",
            [],
            "game start"),
        new("gameEnded",
            [],
            "game end"),
        new("choiceForced",
            [new("player", "player", false), new("pick", "text", false)],
            "any auto-taken (forced) choice pick"),
        new("fizzled",
            [new("op", "text", false), new("reason", "text", false)],
            "any fizzling op (a Done that changed nothing)"),
    ];

    private static readonly ImmutableArray<string> EventCaveats =
    [
        "turnSkipped {player} is emitted by the turn loop under onNoAction:\"skip\" but is NOT a "
        + "recognized trigger event — a trigger on:\"turnSkipped\" fails validation as "
        + "references.undeclaredTriggerEvent. Declare it as a game event to listen for it, or avoid it.",
    ];

    // Every diagnostic code the engine produces, ground truth from docs/engine-reference §10 and
    // verified against the source: 'semantic' codes from DefinitionValidator.cs, 'merge' codes from
    // the archetype resolver (Json/DefinitionSectionsJson), 'parse' (structure.*) codes from the JSON
    // readers. A test cross-checks this set against those sources — keep it exact, add no invented code.
    private static readonly ImmutableArray<DiagnosticInfo> DiagnosticCodes =
    [
        // --- semantic (DefinitionJson.Validate) ---
        new("identity.duplicateId", "semantic",
            "Two elements share an id (counters / zones / actions, or a duplicate map key at merge)."),
        new("numbers.minAboveMax", "semantic", "A counter's min is greater than its max."),
        new("numbers.startOutOfBounds", "semantic", "A counter's start lies outside [min, max]."),
        new("references.unknownCounter", "semantic",
            "A reference names a counter that is not declared (counter group, or a metric value expression)."),
        new("references.unknownCounterGroup", "semantic",
            "A metric value references a counter group that is not declared."),
        new("references.unknownProcedure", "semantic", "A 'call' names a procedure that is not declared."),
        new("references.unknownEvent", "semantic", "An 'emit' names an event that is not declared."),
        new("references.undeclaredTriggerEvent", "semantic",
            "A trigger/rule 'on' is neither a fixed engine event nor a declared game event."),
        new("references.undeclaredMetricEvent", "semantic",
            "An event metric's 'on' is neither a fixed engine event nor a declared game event."),
        new("references.unknownEventField", "semantic",
            "A metric 'where' names a field that the event's payload schema does not declare."),
        new("procedures.recursion", "semantic",
            "A procedure calls itself, directly or transitively (procedures must not recurse)."),
        new("flow.missingStartPhase", "semantic", "flow.start names a phase that is not declared."),
        new("flow.nextGoesNowhere", "semantic", "A phase's 'next' names a phase that is not declared."),
        // --- merge (archetype resolution, parse time) ---
        new("flow.archetypeCycle", "merge", "An archetype 'extends' itself, directly or through others."),
        new("references.unknownArchetype", "merge",
            "An 'extends' names an archetype that is not declared."),
        // --- parse (structural: the JSON readers; these also carry file/line/column) ---
        new("structure.parseError", "parse", "Malformed JSON (carries file / line / column)."),
        new("structure.unknownSection", "parse",
            "A top-level key is not a known section (any stray .json in the folder trips this)."),
        new("structure.duplicateSection", "parse", "A one-file section (game/flow/scoring/…) appears more than once."),
        new("structure.unknownOp", "parse", "An effect's 'op' is not one of the 25 engine ops."),
        new("structure.unknownProperty", "parse", "An object carries a key the shape does not allow."),
        new("structure.unknownAbilityType", "parse", "An ability 'type' is not named/trigger/costModifier/action."),
        new("structure.unknownConditionHead", "parse", "A condition object's head key is not a known condition."),
        new("structure.unknownExprHead", "parse", "An expression object's head key is not a known expression."),
        new("structure.unknownCostChangeType", "parse", "A costModifier 'change.type' is not reduce/substitute/replace."),
        new("structure.invalidEnumValue", "parse", "A field value is not one of its allowed enum values."),
        new("structure.missingField", "parse", "A required field is absent."),
        new("structure.expectedObject", "parse", "A value was expected to be a JSON object."),
        new("structure.expectedArray", "parse", "A value was expected to be a JSON array."),
        new("structure.expectedString", "parse", "A value was expected to be a string."),
        new("structure.expectedInteger", "parse", "A value was expected to be an integer."),
        new("structure.expectedBoolean", "parse", "A value was expected to be a boolean."),
        new("structure.expectedPair", "parse", "A value was expected to be a two-element pair."),
        new("structure.expectedArg", "parse", "A value was expected to be a call/emit argument."),
        new("structure.expectedExpr", "parse", "A value was expected to be an expression."),
        new("structure.expectedCondition", "parse", "A value was expected to be a condition."),
        new("structure.expectedTarget", "parse", "A value was expected to be a target (selector / entity set)."),
        new("structure.expectedEntityRef", "parse", "A value was expected to be an entity reference."),
        new("structure.expectedPlayerRef", "parse", "A value was expected to be a player reference."),
        new("structure.expectedZoneRef", "parse", "A value was expected to be a zone reference."),
        new("structure.expectedHolderRef", "parse", "A value was expected to be a holder reference."),
        new("structure.expectedCounterSet", "parse", "A value was expected to be a counter set (group id or id list)."),
        new("structure.expectedFieldMatch", "parse", "A value was expected to be a prop/field match."),
        new("structure.expectedIntMatch", "parse", "A value was expected to be an integer match."),
        new("structure.expectedPropValue", "parse", "A value was expected to be a prop value (string or int)."),
        new("structure.invalidEntityRef", "parse", "A string is not a valid entity reference."),
        new("structure.invalidPlayerRef", "parse", "A string is not a valid player reference."),
        new("structure.invalidZoneRef", "parse", "A string is not a valid zone reference."),
        new("structure.invalidHolderRef", "parse", "A string is not a valid holder reference."),
        new("structure.invalidPropMatch", "parse", "An object is not a valid prop match."),
        new("structure.invalidLet", "parse", "A 'let' op does not carry exactly one binding value."),
    ];

    private static readonly ImmutableArray<string> NotStaticallyCaught =
    [
        "checks.expect is parsed but NEVER evaluated — enforce deck math as a checks.invariant instead.",
        "A bare $var in a payload 'where' or a call/emit arg is kept as literal text and matched "
        + "literally, so some where:{\"player\":\"$you\"} triggers rarely fire — prefer a seat id or an object form.",
        "$this as a giveUp 'from' target resolves to the empty set (a silently free discount) — "
        + "author the carrier give-up via a selector, not \"$this\". ($it as a Target was fixed; $this was not.)",
        "Scope errors, slot/table-row bounds, invoke ability names, and most in-effect references "
        + "(counters, zones, selectors, action params) are not statically checked — they fizzle at run time; fuzz is the real net.",
        "There are no Warning-severity diagnostics — every code is Error.",
    ];
}

/// <summary>describe_events' payload.</summary>
internal sealed record EventsResult(int EventCount, ImmutableArray<EngineEventInfo> Events, ImmutableArray<string> Caveats);

/// <summary>One fixed engine event: its name, payload fields, and what emits it.</summary>
internal sealed record EngineEventInfo(string Name, ImmutableArray<EventFieldInfo> Payload, string EmittedBy);

/// <summary>One payload field. <c>Type</c> is player | entity | entity[] | zone | counter | number | text.</summary>
internal sealed record EventFieldInfo(string Name, string Type, bool Optional);

/// <summary>describe_diagnostics' payload: every code plus the behaviours validate will not catch.</summary>
internal sealed record DiagnosticsResult(int CodeCount, ImmutableArray<DiagnosticInfo> Diagnostics, ImmutableArray<string> NotStaticallyCaught);

/// <summary>One diagnostic code. <c>Phase</c> is parse | merge | semantic.</summary>
internal sealed record DiagnosticInfo(string Code, string Phase, string Meaning);
