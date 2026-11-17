using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using TabletopEngine.Definitions.Json;

namespace TabletopEngine.Definitions;

/// <summary>JSON entry points for definitions: folder loading and merging, writing, hashing
/// and schema export, plus the two validation entry points. docs/engine-design/02-types.md,
/// Engine surface (the definition-related half of GameJson; see the build log for why this
/// lives here rather than as part of a single Core-hosted GameJson class).</summary>
public static class DefinitionJson
{
    public static GameDefinition ReadDefinitionFolder(string path, out ValidationReport parseReport)
    {
        var (definition, report) = DefinitionReader.ReadFolder(path);
        parseReport = report;
        return definition;
    }

    public static GameDefinition ReadDefinition(IReadOnlyDictionary<string, string> jsonByPath, out ValidationReport parseReport)
    {
        var (definition, report) = DefinitionReader.Read(jsonByPath);
        parseReport = report;
        return definition;
    }

    public static string WriteDefinition(GameDefinition def) => DefinitionWriter.WriteDefinitionText(def);

    public static IReadOnlyDictionary<string, string> WriteDefinitionFiles(GameDefinition def) => DefinitionWriter.WriteFiles(def);

    public static string HashDefinition(GameDefinition def) => Convert.ToHexStringLower(SHA256.HashData(DefinitionWriter.WriteCanonicalBytes(def)));

    public static JsonNode ExportSchema() => SchemaExporter.Export();

    /// <summary>The semantic checks only; structural problems surface through the parse report
    /// returned by ReadDefinition(Folder). An editor can call this with no TabletopEngine.Core
    /// reference at all - see docs/engine-design/01-design.md, Static validation.</summary>
    public static ValidationReport Validate(GameDefinition def) => DefinitionValidator.Validate(def);

    /// <summary>Parses and merges, then validates: the parse report's diagnostics first, then
    /// the semantic ones, in that order.</summary>
    public static ValidationReport ValidateFiles(IReadOnlyDictionary<string, string> jsonByPath)
    {
        var def = ReadDefinition(jsonByPath, out var parseReport);
        var semantic = Validate(def);
        return new ValidationReport(parseReport.Diagnostics.AddRange(semantic.Diagnostics));
    }
}
