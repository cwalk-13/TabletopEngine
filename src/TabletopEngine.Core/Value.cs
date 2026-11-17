using System.Collections.Immutable;

namespace TabletopEngine.Core;

public enum ValueKind { Number, Player, Entities, Counter, Zone, Text, Bag }

/// <summary>A small closed union: integer, string, entity list, or counter bag. Exactly the
/// fields for <see cref="Kind"/> are meaningful; the converter writes only those.</summary>
public sealed record Value(
    ValueKind Kind,
    int Number,
    string? Text,
    ImmutableArray<EntityId> Entities,
    ImmutableSortedDictionary<string, int>? Bag);
