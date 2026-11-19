using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TabletopEngine.Definitions.Json;

/// <summary>
/// Accumulates diagnostics while reading a definition, so one broken element does not stop the
/// reader from finding problems elsewhere. docs/engine-design/01-design.md, Static validation:
/// "It is pure, takes a whole definition, and returns every problem it finds, not just the first."
/// This is a parse-time counterpart to that for structural problems (unknown op, mistyped or
/// unknown field) — see DefinitionValidator for the separate semantic pass.
/// </summary>
internal sealed class ParseContext
{
    private readonly List<Diagnostic> _diagnostics = [];

    public IReadOnlyList<Diagnostic> Diagnostics => _diagnostics;

    public void Error(string code, string path, string message, string? file = null, int? line = null, int? column = null) =>
        _diagnostics.Add(new Diagnostic(Severity.Error, code, message, path, file, line, column));

    public void Warning(string code, string path, string message) =>
        _diagnostics.Add(new Diagnostic(Severity.Warning, code, message, path));
}

/// <summary>Shared, best-effort readers over JsonNode: a problem is reported and a safe
/// placeholder is returned, so a sibling element can still be read. Field names below are
/// camelCase JSON keys; docs/engine-design/04-definition-schema.md has the shape per section.</summary>
internal static class JsonReading
{
    public static JsonObject AsObject(JsonNode? node, string path, ParseContext ctx)
    {
        if (node is JsonObject obj)
        {
            return obj;
        }

        ctx.Error("structure.expectedObject", path, $"Expected an object at '{path}'.");
        return new JsonObject();
    }

    public static JsonArray AsArray(JsonNode? node, string path, ParseContext ctx)
    {
        if (node is JsonArray array)
        {
            return array;
        }

        ctx.Error("structure.expectedArray", path, $"Expected an array at '{path}'.");
        return new JsonArray();
    }

    public static string AsString(JsonNode? node, string path, ParseContext ctx)
    {
        if (node is JsonValue value && value.TryGetValue(out string? s) && s is not null)
        {
            return s;
        }

        ctx.Error("structure.expectedString", path, $"Expected a string at '{path}'.");
        return "";
    }

    public static int AsInt(JsonNode? node, string path, ParseContext ctx)
    {
        if (node is JsonValue value && value.TryGetValue(out int i))
        {
            return i;
        }

        ctx.Error("structure.expectedInteger", path, $"Expected an integer at '{path}'.");
        return 0;
    }

    public static bool AsBool(JsonNode? node, string path, ParseContext ctx)
    {
        if (node is JsonValue value && value.TryGetValue(out bool b))
        {
            return b;
        }

        ctx.Error("structure.expectedBoolean", path, $"Expected a boolean at '{path}'.");
        return false;
    }

    public static string GetRequiredString(JsonObject obj, string key, string path, ParseContext ctx)
    {
        if (!obj.TryGetPropertyValue(key, out var node) || node is null)
        {
            ctx.Error("structure.missingField", path, $"'{key}' is required at '{path}'.");
            return "";
        }

        return AsString(node, $"{path}/{key}", ctx);
    }

    public static string? GetOptionalString(JsonObject obj, string key) =>
        obj.TryGetPropertyValue(key, out var node) && node is JsonValue value && value.TryGetValue(out string? s) ? s : null;

    public static int GetOptionalInt(JsonObject obj, string key, int fallback, string path, ParseContext ctx)
    {
        if (!obj.TryGetPropertyValue(key, out var node) || node is null)
        {
            return fallback;
        }

        return AsInt(node, $"{path}/{key}", ctx);
    }

    public static int GetRequiredInt(JsonObject obj, string key, string path, ParseContext ctx)
    {
        if (!obj.TryGetPropertyValue(key, out var node) || node is null)
        {
            ctx.Error("structure.missingField", path, $"'{key}' is required at '{path}'.");
            return 0;
        }

        return AsInt(node, $"{path}/{key}", ctx);
    }

    public static int? GetOptionalNullableInt(JsonObject obj, string key, string path, ParseContext ctx)
    {
        if (!obj.TryGetPropertyValue(key, out var node) || node is null)
        {
            return null;
        }

        return AsInt(node, $"{path}/{key}", ctx);
    }

    public static bool GetOptionalBool(JsonObject obj, string key, bool fallback, string path, ParseContext ctx)
    {
        if (!obj.TryGetPropertyValue(key, out var node) || node is null)
        {
            return fallback;
        }

        return AsBool(node, $"{path}/{key}", ctx);
    }

    public static ImmutableArray<T> GetArray<T>(JsonObject obj, string key, string path, ParseContext ctx, Func<JsonNode?, string, ParseContext, T> itemReader)
    {
        if (!obj.TryGetPropertyValue(key, out var node) || node is null)
        {
            return ImmutableArray<T>.Empty;
        }

        var array = AsArray(node, $"{path}/{key}", ctx);
        var builder = ImmutableArray.CreateBuilder<T>(array.Count);
        for (var i = 0; i < array.Count; i++)
        {
            builder.Add(itemReader(array[i], $"{path}/{key}/{i}", ctx));
        }

        return builder.ToImmutable();
    }

    public static T? GetOptionalRef<T>(JsonObject obj, string key, string path, ParseContext ctx, Func<JsonNode?, string, ParseContext, T> reader) where T : class =>
        obj.TryGetPropertyValue(key, out var node) && node is not null ? reader(node, $"{path}/{key}", ctx) : null;

    /// <summary>A field where JSON may give a single value in place of an array.
    /// docs/engine-design/02-types.md, Conventions: "One-or-many".</summary>
    public static ImmutableArray<T> GetOneOrMany<T>(JsonObject obj, string key, string path, ParseContext ctx, Func<JsonNode?, string, ParseContext, T> itemReader)
    {
        if (!obj.TryGetPropertyValue(key, out var node) || node is null)
        {
            return ImmutableArray<T>.Empty;
        }

        if (node is JsonArray array)
        {
            var builder = ImmutableArray.CreateBuilder<T>(array.Count);
            for (var i = 0; i < array.Count; i++)
            {
                builder.Add(itemReader(array[i], $"{path}/{key}/{i}", ctx));
            }

            return builder.ToImmutable();
        }

        return [itemReader(node, $"{path}/{key}", ctx)];
    }

    public static ImmutableSortedDictionary<string, T> GetStringMap<T>(JsonObject obj, string key, string path, ParseContext ctx, Func<JsonNode?, string, ParseContext, T> valueReader)
    {
        if (!obj.TryGetPropertyValue(key, out var node) || node is null)
        {
            return EmptyMap<T>();
        }

        var mapObj = AsObject(node, $"{path}/{key}", ctx);
        return ReadMapBody(mapObj, $"{path}/{key}", ctx, valueReader);
    }

    /// <summary>Reads a map's entries directly (the map object itself, not a named field holding
    /// one) - used for merged top-level sections such as "entities" and "procedures".</summary>
    public static ImmutableSortedDictionary<string, T> ReadMapBody<T>(JsonObject mapObj, string path, ParseContext ctx, Func<JsonNode?, string, ParseContext, T> valueReader)
    {
        var builder = ImmutableSortedDictionary.CreateBuilder<string, T>(StringComparer.Ordinal);
        foreach (var (name, node) in mapObj)
        {
            builder[name] = valueReader(node, $"{path}/{name}", ctx);
        }

        return builder.ToImmutable();
    }

    public static ImmutableSortedDictionary<string, T> EmptyMap<T>() =>
        ImmutableSortedDictionary.Create<string, T>(StringComparer.Ordinal);

    public static ImmutableArray<string> GetStringArray(JsonObject obj, string key, string path, ParseContext ctx) =>
        GetArray(obj, key, path, ctx, AsString);

    public static ImmutableArray<string> GetOneOrManyStrings(JsonObject obj, string key, string path, ParseContext ctx) =>
        GetOneOrMany(obj, key, path, ctx, AsString);

    /// <summary>Reports an unknown-key diagnostic for every property not named here.
    /// docs/engine-design/02-types.md: "Unknown properties are an error."</summary>
    public static void CheckUnknownKeys(JsonObject obj, string path, ParseContext ctx, params ReadOnlySpan<string> knownKeys)
    {
        foreach (var (name, _) in obj)
        {
            var known = false;
            foreach (var key in knownKeys)
            {
                if (key == name)
                {
                    known = true;
                    break;
                }
            }

            if (!known)
            {
                ctx.Error("structure.unknownProperty", $"{path}/{name}", $"Unknown property '{name}' at '{path}'.");
            }
        }
    }

    public static TEnum ReadEnum<TEnum>(JsonObject obj, string key, string path, ParseContext ctx, TEnum fallback) where TEnum : struct, Enum
    {
        var text = GetOptionalString(obj, key);
        if (text is null)
        {
            return fallback;
        }

        foreach (var value in Enum.GetValues<TEnum>())
        {
            if (JsonNamingPolicy.CamelCase.ConvertName(value.ToString()) == text)
            {
                return value;
            }
        }

        ctx.Error("structure.invalidEnumValue", $"{path}/{key}", $"'{text}' is not a valid value for '{key}' at '{path}'.");
        return fallback;
    }

    /// <summary>Like <see cref="ReadEnum{TEnum}"/> but reports <c>structure.missingField</c> when the
    /// key is absent, for an enum the schema marks required (e.g. a metric's <c>kind</c>).</summary>
    public static TEnum ReadRequiredEnum<TEnum>(JsonObject obj, string key, string path, ParseContext ctx, TEnum fallback) where TEnum : struct, Enum
    {
        if (!obj.TryGetPropertyValue(key, out var node) || node is null)
        {
            ctx.Error("structure.missingField", path, $"'{key}' is required at '{path}'.");
            return fallback;
        }

        return ReadEnum(obj, key, path, ctx, fallback);
    }

    public static TEnum ParseEnumToken<TEnum>(string text, string path, ParseContext ctx, TEnum fallback) where TEnum : struct, Enum
    {
        foreach (var value in Enum.GetValues<TEnum>())
        {
            if (JsonNamingPolicy.CamelCase.ConvertName(value.ToString()) == text)
            {
                return value;
            }
        }

        ctx.Error("structure.invalidEnumValue", path, $"'{text}' is not a valid value at '{path}'.");
        return fallback;
    }

    public static string EnumToJson<TEnum>(TEnum value) where TEnum : struct, Enum =>
        JsonNamingPolicy.CamelCase.ConvertName(value.ToString());
}
