using System.Collections.Immutable;
using System.Text.Json.Nodes;

namespace TabletopEngine.Definitions.Json;

/// <summary>Shared writers, mirroring JsonReading. One-or-many fields are always written as an
/// array; the bare-value shorthand is a reading convenience only, so canonical output has one
/// shape per field.</summary>
internal static class JsonWriting
{
    public static JsonArray WriteArray<T>(ImmutableArray<T> items, Func<T, JsonNode?> writer)
    {
        var array = new JsonArray();
        foreach (var item in items)
        {
            array.Add(writer(item));
        }

        return array;
    }

    public static JsonArray WriteStringArray(ImmutableArray<string> items)
    {
        var array = new JsonArray();
        foreach (var item in items)
        {
            array.Add(JsonValue.Create(item));
        }

        return array;
    }

    public static JsonObject WriteStringMap<T>(ImmutableSortedDictionary<string, T> map, Func<T, JsonNode?> writer)
    {
        var obj = new JsonObject();
        foreach (var (key, value) in map)
        {
            obj[key] = writer(value);
        }

        return obj;
    }

    public static JsonObject WriteIntMap(ImmutableSortedDictionary<string, int> map)
    {
        var obj = new JsonObject();
        foreach (var (key, value) in map)
        {
            obj[key] = value;
        }

        return obj;
    }
}
