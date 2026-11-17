namespace TabletopEngine.Definitions.Tests;

/// <summary>Feeds JSON lifted verbatim from the design docs through the public DefinitionJson
/// API (wrapped in the minimal scaffolding a standalone snippet needs to be a loadable
/// definition). docs/engine-design/07-build-order.md slice 2: "every JSON example in this spec
/// parse[s] and round-trip[s]."</summary>
public class DocExampleTests
{
    private static (GameDefinition Definition, ValidationReport Report) Load(string json)
    {
        var def = DefinitionJson.ReadDefinition(new Dictionary<string, string> { ["bundle.json"] = json }, out var report);
        return (def, report);
    }

    private static void AssertParsesAndRoundTrips(string json)
    {
        var (def, report) = Load(json);
        Assert.True(report.IsValid, string.Join("; ", report.Diagnostics.Select(d => $"{d.Code} at {d.Path}: {d.Message}")));

        var hash1 = DefinitionJson.HashDefinition(def);
        var reread = DefinitionJson.ReadDefinition(new Dictionary<string, string> { ["bundle.json"] = DefinitionJson.WriteDefinition(def) }, out var report2);
        Assert.Empty(report2.Diagnostics);
        Assert.Equal(hash1, DefinitionJson.HashDefinition(reread));
    }

    [Fact]
    public void TriggerAbilityExample()
    {
        // Verbatim from docs/engine-design/01-design.md, "Events and triggers" > "Triggers".
        const string triggerSnippet = """
            { "type": "trigger", "on": "cardPlayed",
              "where": { "player": "$opponent", "card": { "where": { "type": "critter" } } },
              "effect": { "op": "gain", "to": "$you", "counter": "point", "amount": 1 } }
            """;

        var json = $$"""
            {
              "game": { "id": "doc-trigger-example", "name": "Doc Trigger Example", "version": "1.0.0", "schema": 1, "seats": ["hare", "tortoise"], "kinds": ["card"] },
              "counters": [ { "id": "point", "scope": "player" } ],
              "events": { "cardPlayed": { "fields": { "player": "player", "card": "entity" } } },
              "entities": { "diplomat": { "kind": "card", "abilities": [ {{triggerSnippet}} ] } },
              "flow": { "start": "play", "phases": [ { "id": "play", "turns": { "first": "hare" } } ] },
              "scoring": { "lines": [ { "id": "points", "value": { "counter": "point", "of": "$you" } } ] }
            }
            """;

        AssertParsesAndRoundTrips(json);
    }

    [Fact]
    public void CostModifierCraneAndCourthouseExample()
    {
        // Verbatim from docs/engine-design/04-definition-schema.md, "Cost, Price and change".
        const string entitiesSnippet = """
            "crane": {
              "kind": "card", "extends": ["construction", "governance"],
              "cost": { "giveUp": [ { "from": { "zone": "hand:$you" }, "to": "discard" } ] },
              "abilities": [
                { "type": "costModifier", "id": "crane", "group": "star",
                  "appliesTo": { "where": { "type": "construction" } },
                  "change": { "type": "reduce", "any": 3 },
                  "price": { "giveUp": [ { "from": "$this", "to": "discard" } ] } } ] },
            "courthouse": {
              "kind": "card", "extends": ["construction", "governance"],
              "abilities": [
                { "type": "named", "name": "onPlay",
                  "effect": { "op": "gain", "to": "$this", "counter": "point", "amount": 3 } },
                { "type": "costModifier", "id": "courthouse",
                  "require": { "gte": [ { "counter": "point", "of": "$this" }, 1 ] },
                  "change": { "type": "reduce", "any": 1 },
                  "price": { "counters": [ { "from": "$this", "counter": "point" } ] } } ] }
            """;

        var json = $$"""
            {
              "game": { "id": "doc-cost-example", "name": "Doc Cost Example", "version": "1.0.0", "schema": 1, "seats": ["hare", "tortoise"], "kinds": ["card"] },
              "counters": [ { "id": "point", "scope": ["entity", "player"] } ],
              "zones": [ { "id": "hand", "per": "player" }, { "id": "discard" } ],
              "archetypes": { "construction": {}, "governance": {} },
              "entities": { {{entitiesSnippet}} },
              "flow": { "start": "play", "phases": [ { "id": "play", "turns": { "first": "hare" } } ] },
              "scoring": { "lines": [ { "id": "points", "value": { "counter": "point", "of": "$you" } } ] }
            }
            """;

        var (def, report) = Load(json);
        Assert.True(report.IsValid, string.Join("; ", report.Diagnostics.Select(d => $"{d.Code} at {d.Path}: {d.Message}")));

        // The archetype merge applies "construction" and "governance" onto both cards (02-types.md:
        // "Archetype merge, applied at load"); kind is inherited from the entity's own declaration here.
        Assert.Equal("card", def.Entities["crane"].Kind);
        Assert.Equal(["construction", "governance"], def.Entities["crane"].Extends.ToArray());

        AssertParsesAndRoundTrips(json);
    }
}
