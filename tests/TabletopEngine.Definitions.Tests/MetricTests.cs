namespace TabletopEngine.Definitions.Tests;

/// <summary>Slice 13 (docs/engine-design/08-simulation-and-balance.md): checks.metrics parses and
/// round-trips, and a corpus of broken metrics each yields its diagnostic at the right path. The
/// collectors that evaluate these declarations are slice 14 (TabletopEngine.Testing); nothing here
/// runs a game.</summary>
public class MetricTests
{
    /// <summary>A minimal but valid definition carrying the counters, events and zones the Everdell
    /// metric examples name. The metrics array is injected verbatim; literal braces in the surrounding
    /// JSON are safe because only {{metricsJson}} is an interpolation hole.</summary>
    private static string Scaffold(string metricsJson) => $$"""
        {
          "game": { "id": "metric-fixture", "name": "Metric Fixture", "version": "1.0.0", "schema": 1, "seats": ["hare", "tortoise"], "kinds": ["card"] },
          "counters": [
            { "id": "twig", "scope": "player" }, { "id": "resin", "scope": "player" },
            { "id": "pebble", "scope": "player" }, { "id": "berry", "scope": "player" },
            { "id": "point", "scope": "player" }
          ],
          "zones": [ { "id": "city", "per": "player" } ],
          "events": {
            "cardPlayed":   { "fields": { "player": "player", "card": "entity" } },
            "workerPlaced": { "fields": { "player": "player", "space": "entity" } }
          },
          "flow": { "start": "play", "phases": [ { "id": "play", "turns": { "first": "hare" } } ] },
          "scoring": { "lines": [ { "id": "points", "value": { "counter": "point", "of": "$you" } } ] },
          "checks": { "metrics": {{metricsJson}} }
        }
        """;

    private static (GameDefinition Definition, Diagnostic[] Diagnostics) Load(string metricsJson)
    {
        var json = Scaffold(metricsJson);
        var def = DefinitionJson.ReadDefinition(new Dictionary<string, string> { ["bundle.json"] = json }, out var parseReport);
        return (def, [..parseReport.Diagnostics, ..DefinitionJson.Validate(def).Diagnostics]);
    }

    private static void AssertDiagnostic(string metricsJson, string code, string path)
    {
        var (_, diagnostics) = Load(metricsJson);
        Assert.Contains(diagnostics, d => d.Code == code && d.Path == path);
    }

    private static void AssertRoundTrips(GameDefinition def)
    {
        var hash1 = DefinitionJson.HashDefinition(def);
        var reread = DefinitionJson.ReadDefinition(new Dictionary<string, string> { ["bundle.json"] = DefinitionJson.WriteDefinition(def) }, out var report2);
        Assert.Empty(report2.Diagnostics);
        Assert.Equal(hash1, DefinitionJson.HashDefinition(reread));
    }

    /// <summary>The declared-metric examples from 08 "Example (Everdell Duo)", minus pointSpread:
    /// per the owner's open-call decision, score spread is an engine-general built-in collector
    /// (slice 15), not an @totals expression, so the card/metric language stays unchanged.</summary>
    private const string EverdellMetrics = """
        [
          { "id": "cardsPlayed",       "kind": "event", "on": "cardPlayed" },
          { "id": "cardsPlayedBySeat", "kind": "event", "on": "cardPlayed", "where": { "player": "$you" }, "per": "seat" },
          { "id": "workersPlaced",     "kind": "event", "on": "workerPlaced" },
          { "id": "finalCitySize",     "kind": "gauge", "per": "seat", "value": { "count": { "zone": "city:$you" } } },
          { "id": "leftoverResources", "kind": "gauge", "per": "seat",
            "value": { "add": [ { "counter": "twig",  "of": "$you" }, { "counter": "resin", "of": "$you" },
                                { "counter": "pebble","of": "$you" }, { "counter": "berry", "of": "$you" } ] } }
        ]
        """;

    [Fact]
    public void ScaffoldWithNoMetricsIsClean() => Assert.Empty(Load("[]").Diagnostics);

    [Fact]
    public void EverdellMetricExamplesParseValidateAndRoundTrip()
    {
        var (def, diagnostics) = Load(EverdellMetrics);
        Assert.Empty(diagnostics);

        var metrics = def.Checks.Metrics;
        Assert.Equal(5, metrics.Length);
        Assert.Equal(MetricKind.Event, metrics[0].Kind);
        Assert.Equal(MetricPer.Game, metrics[0].Per);
        Assert.Equal(MetricPer.Seat, metrics[1].Per);
        Assert.Equal("cardPlayed", metrics[1].On);
        Assert.Equal(["player"], metrics[1].Where!.Fields.Keys.ToArray());
        Assert.Equal(MetricKind.Gauge, metrics[3].Kind);
        Assert.Equal(MetricReduce.Last, metrics[3].Reduce);

        AssertRoundTrips(def);
    }

    [Fact]
    public void TallyMetricParsesValidatesAndRoundTripsWithReduce()
    {
        // A tally folds a per-step value with reduce; "peak berries" uses reduce: max (08, "Metric").
        var (def, diagnostics) = Load("""[ { "id": "peakBerries", "kind": "tally", "per": "seat", "reduce": "max", "value": { "counter": "berry", "of": "$you" } } ]""");
        Assert.Empty(diagnostics);
        Assert.Equal(MetricKind.Tally, def.Checks.Metrics[0].Kind);
        Assert.Equal(MetricReduce.Max, def.Checks.Metrics[0].Reduce);
        AssertRoundTrips(def);
    }

    [Fact]
    public void TallyDefaultsReduceToSumAndGaugeToLast()
    {
        var (def, diagnostics) = Load("""
            [ { "id": "t", "kind": "tally", "value": { "counter": "berry", "of": "game" } },
              { "id": "g", "kind": "gauge", "value": { "counter": "berry", "of": "game" } } ]
            """);
        Assert.Empty(diagnostics);
        Assert.Equal(MetricReduce.Sum, def.Checks.Metrics[0].Reduce);
        Assert.Equal(MetricReduce.Last, def.Checks.Metrics[1].Reduce);
    }

    // --- Broken corpus: each injects exactly one problem into the otherwise-clean scaffold. ---

    [Fact]
    public void UnknownKind() =>
        AssertDiagnostic("""[ { "id": "bad", "kind": "counter", "value": 1 } ]""", "structure.invalidEnumValue", "checks/metrics/0/kind");

    [Fact]
    public void UndeclaredOnEvent() =>
        AssertDiagnostic("""[ { "id": "bad", "kind": "event", "on": "doesNotExist" } ]""", "references.undeclaredMetricEvent", "checks/metrics/0/on");

    [Fact]
    public void AbsentWhereField() =>
        AssertDiagnostic("""[ { "id": "bad", "kind": "event", "on": "cardPlayed", "where": { "notAField": "x" } } ]""", "references.unknownEventField", "checks/metrics/0/where/notAField");

    [Fact]
    public void DanglingCounterInValue() =>
        AssertDiagnostic("""[ { "id": "bad", "kind": "gauge", "per": "seat", "value": { "add": [ { "counter": "doesNotExist", "of": "$you" } ] } } ]""", "references.unknownCounter", "checks/metrics/0/value/add/0/counter");

    [Fact]
    public void DanglingCounterGroupInValue() =>
        AssertDiagnostic("""[ { "id": "bad", "kind": "gauge", "value": { "counterSum": "noSuchGroup", "of": "game" } } ]""", "references.unknownCounterGroup", "checks/metrics/0/value/counterSum");

    [Fact]
    public void MissingKindIsRequired() =>
        AssertDiagnostic("""[ { "id": "bad", "value": 1 } ]""", "structure.missingField", "checks/metrics/0");

    [Fact]
    public void CrossKindFieldIsUnknownProperty() =>
        // 'on' does not belong on a gauge; the kind-specific key set rejects it.
        AssertDiagnostic("""[ { "id": "bad", "kind": "gauge", "value": 1, "on": "cardPlayed" } ]""", "structure.unknownProperty", "checks/metrics/0/on");
}
