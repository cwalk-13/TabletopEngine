using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using TabletopEngine.Core.Json;

namespace TabletopEngine.Core;

/// <summary>JSON entry points that sit beside the engine. This slice covers state only
/// (<see cref="WriteState"/>, <see cref="ReadState"/>, <see cref="CanonicalBytes"/>,
/// <see cref="Hash"/>); the definition-related methods arrive with the loader.
/// docs/engine-design/01-design.md, Serialization.</summary>
public static class GameJson
{
    private static readonly JsonSerializerOptions PrettyOptions = BuildOptions(writeIndented: true);
    private static readonly JsonSerializerOptions CanonicalOptions = BuildOptions(writeIndented: false);

    public static string WriteState(GameState state) => JsonSerializer.Serialize(state, PrettyOptions);

    public static GameState ReadState(string json) =>
        JsonSerializer.Deserialize<GameState>(json, PrettyOptions)
        ?? throw new JsonException("The JSON document was \"null\".");

    /// <summary>The canonical form: the same converters, no indentation, as UTF-8 bytes.
    /// "Byte-identical" always means these bytes, never record equality.</summary>
    public static byte[] CanonicalBytes(GameState state) => JsonSerializer.SerializeToUtf8Bytes(state, CanonicalOptions);

    public static string Hash(GameState state) => Convert.ToHexStringLower(SHA256.HashData(CanonicalBytes(state)));

    public static string WriteRecord(GameRecord record) => JsonSerializer.Serialize(record, PrettyOptions);

    public static GameRecord ReadRecord(string json) =>
        JsonSerializer.Deserialize<GameRecord>(json, PrettyOptions)
        ?? throw new JsonException("The JSON document was \"null\".");

    private static JsonSerializerOptions BuildOptions(bool writeIndented)
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = writeIndented,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        };

        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        options.Converters.Add(new PlayerIdConverter());
        options.Converters.Add(new EntityIdConverter());
        options.Converters.Add(new ZoneIdConverter());
        options.Converters.Add(new ValueConverter());
        options.Converters.Add(new StringKeyedSortedDictionaryConverterFactory());
        options.Converters.Add(new IntKeyedSortedDictionaryConverterFactory());
        options.Converters.Add(new PlayerIdKeyedSortedDictionaryConverterFactory());
        options.Converters.Add(new EntityIdKeyedSortedDictionaryConverterFactory());
        options.Converters.Add(new ZoneIdKeyedSortedDictionaryConverterFactory());

        return options;
    }
}
