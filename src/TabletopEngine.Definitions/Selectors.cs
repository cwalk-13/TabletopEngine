using System.Collections.Immutable;

namespace TabletopEngine.Definitions;

/// <summary>JSON: "green" | 3 | ["green","blue"] | {"sameAs": "$card"} | {"not": value}. Exactly
/// one field is set.</summary>
public sealed record PropMatch(PropValue? Is, ImmutableArray<PropValue> In, EntityRef? SameAs, PropValue? Not);

/// <summary>The slot indices in one row of a lookup table.</summary>
public sealed record SlotSet(string Table, Expr At);

public sealed record Selector(
    string? Ref,
    ImmutableArray<Target> AnyOf,
    ImmutableArray<ZoneRef> Zone,
    ImmutableArray<string> Kind,
    ImmutableSortedDictionary<string, PropMatch> Where,
    PlayerRef? Owner,
    string? Has,
    EntityRef? HostedBy,
    Selector? Hosting,
    SlotSet? SlotIn,
    ImmutableSortedDictionary<string, IntMatch> Counter,
    ImmutableArray<EntityRef> Not,
    Condition? If,
    Expr? Top);
