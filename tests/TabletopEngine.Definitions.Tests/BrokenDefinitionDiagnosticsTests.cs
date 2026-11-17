namespace TabletopEngine.Definitions.Tests;

/// <summary>docs/engine-design/07-build-order.md slice 2: "A corpus of broken definitions, one
/// per diagnostic code, each yields exactly that code at the right path." Each case starts
/// from <see cref="Baseline"/> (asserted clean below) and injects exactly one problem.</summary>
public class BrokenDefinitionDiagnosticsTests
{
    private const string Baseline = """
        {
          "game": { "id": "broken-fixture", "name": "Broken Fixture", "version": "1.0.0", "schema": 1, "seats": ["a", "b"], "kinds": [] },
          "counters": [ { "id": "pile", "scope": "game", "start": 5 } ],
          "actions": [ { "id": "take", "slot": "main", "effect": { "op": "lose", "from": "game", "counter": "pile", "amount": 1 } } ],
          "flow": { "start": "play", "phases": [ { "id": "play", "turns": { "first": "a" } } ] },
          "scoring": { "lines": [ { "id": "score", "value": { "counter": "pile", "of": "game" } } ] }
        }
        """;

    private static Diagnostic[] DiagnosticsOf(string json)
    {
        var def = DefinitionJson.ReadDefinition(new Dictionary<string, string> { ["bundle.json"] = json }, out var parseReport);
        return [..parseReport.Diagnostics, ..DefinitionJson.Validate(def).Diagnostics];
    }

    private static Diagnostic[] DiagnosticsOf(IReadOnlyDictionary<string, string> files)
    {
        var def = DefinitionJson.ReadDefinition(files, out var parseReport);
        return [..parseReport.Diagnostics, ..DefinitionJson.Validate(def).Diagnostics];
    }

    private static void AssertExactly(string json, string code, string path)
    {
        var diagnostics = DiagnosticsOf(json);
        Assert.Contains(diagnostics, d => d.Code == code && d.Path == path);
    }

    [Fact]
    public void BaselineIsClean() => Assert.Empty(DiagnosticsOf(Baseline));

    [Fact]
    public void MissingRequiredField() =>
        AssertExactly(Baseline.Replace("\"id\": \"broken-fixture\", ", ""), "structure.missingField", "game");

    [Fact]
    public void UnknownProperty() =>
        AssertExactly(Baseline.Replace("\"kinds\": [] }", "\"kinds\": [], \"bogus\": true }"), "structure.unknownProperty", "game/bogus");

    [Fact]
    public void UnknownOp() =>
        AssertExactly(Baseline.Replace("\"op\": \"lose\"", "\"op\": \"losee\""), "structure.unknownOp", "actions/0/effect");

    [Fact]
    public void ExpectedInteger() =>
        AssertExactly(Baseline.Replace("\"schema\": 1", "\"schema\": \"one\""), "structure.expectedInteger", "game/schema");

    [Fact]
    public void InvalidEnumValue() =>
        AssertExactly(Baseline.Replace("\"scope\": \"game\"", "\"scope\": \"nonexistent\""), "structure.invalidEnumValue", "counters/0/scope");

    [Fact]
    public void UnknownSection() =>
        AssertExactly(Baseline.Replace("\"counters\":", "\"widgets\": [1, 2], \"counters\":"), "structure.unknownSection", "widgets");

    [Fact]
    public void DuplicateSectionAcrossFiles()
    {
        var files = new Dictionary<string, string>
        {
            ["a.json"] = Baseline,
            ["b.json"] = """{ "game": { "id": "other", "name": "Other", "version": "1.0.0", "schema": 1, "seats": ["a"], "kinds": [] } }""",
        };

        Assert.Contains(DiagnosticsOf(files), d => d.Code == "structure.duplicateSection" && d.Path == "game");
    }

    [Fact]
    public void DuplicateIdAcrossFiles()
    {
        var files = new Dictionary<string, string>
        {
            ["a.json"] = Baseline.Replace("\"counters\":", "\"entities\": { \"foo\": { \"kind\": \"x\" } }, \"counters\":"),
            ["b.json"] = """{ "entities": { "foo": { "kind": "y" } } }""",
        };

        Assert.Contains(DiagnosticsOf(files), d => d.Code == "identity.duplicateId" && d.Path == "entities/foo");
    }

    [Fact]
    public void DuplicateIdWithinArraySection() =>
        AssertExactly(
            Baseline.Replace("\"counters\": [ { \"id\": \"pile\", \"scope\": \"game\", \"start\": 5 } ]", "\"counters\": [ { \"id\": \"pile\", \"scope\": \"game\", \"start\": 5 }, { \"id\": \"pile\", \"scope\": \"game\" } ]"),
            "identity.duplicateId",
            "counters/pile");

    [Fact]
    public void UnknownProcedureReference() =>
        AssertExactly(
            Baseline.Replace("{ \"op\": \"lose\", \"from\": \"game\", \"counter\": \"pile\", \"amount\": 1 }", "{ \"op\": \"call\", \"procedure\": \"doesNotExist\" }"),
            "references.unknownProcedure",
            "actions/0/effect");

    [Fact]
    public void UnknownEventReference() =>
        AssertExactly(
            Baseline.Replace("{ \"op\": \"lose\", \"from\": \"game\", \"counter\": \"pile\", \"amount\": 1 }", "{ \"op\": \"emit\", \"event\": \"doesNotExist\" }"),
            "references.unknownEvent",
            "actions/0/effect");

    [Fact]
    public void UndeclaredTriggerEvent() =>
        AssertExactly(
            Baseline.Replace(
                "\"counters\":",
                """
                "entities": { "foo": { "abilities": [ { "type": "trigger", "on": "notDeclared", "effect": { "op": "settle" } } ] } },
                "counters":
                """),
            "references.undeclaredTriggerEvent",
            "entities/foo/abilities/0/on");

    [Fact]
    public void UnknownCounterInGroup() =>
        AssertExactly(
            Baseline.Replace("\"counters\":", "\"counterGroups\": { \"resources\": [\"doesNotExist\"] }, \"counters\":"),
            "references.unknownCounter",
            "counterGroups/resources/0");

    [Fact]
    public void MinAboveMax() =>
        AssertExactly(
            Baseline.Replace(
                "\"counters\": [ { \"id\": \"pile\", \"scope\": \"game\", \"start\": 5 } ]",
                "\"counters\": [ { \"id\": \"pile\", \"scope\": \"game\", \"start\": 5 }, { \"id\": \"bad\", \"scope\": \"player\", \"min\": 5, \"max\": 3 } ]"),
            "numbers.minAboveMax",
            "counters/bad");

    [Fact]
    public void StartOutOfBounds() =>
        AssertExactly(
            Baseline.Replace(
                "\"counters\": [ { \"id\": \"pile\", \"scope\": \"game\", \"start\": 5 } ]",
                "\"counters\": [ { \"id\": \"pile\", \"scope\": \"game\", \"start\": 5 }, { \"id\": \"bad\", \"scope\": \"player\", \"min\": 0, \"max\": 3, \"start\": 10 } ]"),
            "numbers.startOutOfBounds",
            "counters/bad");

    [Fact]
    public void MissingStartPhase() =>
        AssertExactly(Baseline.Replace("\"start\": \"play\"", "\"start\": \"nonexistent\""), "flow.missingStartPhase", "flow/start");

    [Fact]
    public void NextGoesNowhere() =>
        AssertExactly(
            Baseline.Replace("\"turns\": { \"first\": \"a\" } }", "\"turns\": { \"first\": \"a\" }, \"next\": \"nowhere\" }"),
            "flow.nextGoesNowhere",
            "flow/phases/0/next");

    [Fact]
    public void ProcedureRecursion() =>
        AssertExactly(
            Baseline.Replace(
                "\"counters\":",
                """
                "procedures": { "loopy": { "effect": { "op": "call", "procedure": "loopy" } } },
                "counters":
                """),
            "procedures.recursion",
            "procedures/loopy/effect");

    [Fact]
    public void UnknownArchetypeReference() =>
        AssertExactly(
            Baseline.Replace("\"counters\":", "\"entities\": { \"foo\": { \"extends\": [\"ghost\"] } }, \"counters\":"),
            "references.unknownArchetype",
            "entities/foo");

    [Fact]
    public void ArchetypeCycle()
    {
        var json = Baseline.Replace(
            "\"counters\":",
            """
            "archetypes": { "a": { "extends": ["b"] }, "b": { "extends": ["a"] } },
            "counters":
            """);

        Assert.Contains(DiagnosticsOf(json), d => d.Code == "flow.archetypeCycle");
    }
}
