using System.Collections.Immutable;

namespace TabletopEngine.Definitions;

/// <summary>JSON: "green" | 3 | ["green","blue"] | {"sameAs": "$card"} | {"not": value}. Exactly
/// one field is set.</summary>
public sealed record PropMatch(PropValue? Is, ImmutableArray<PropValue> In, EntityRef? SameAs, PropValue? Not);

/// <summary>The slot indices in one row of a lookup table.</summary>
public sealed record SlotSet(string Table, Expr At);

/// <summary>A bounded graph closure over a <c>tables</c>-defined adjacency
/// (docs/engine-design/09-spatial-extension.md). Starts from the <paramref name="Seed"/> entities and walks neighbours —
/// row <c>Via[slot]</c> lists the neighbouring slots of a cell at that slot, the same adjacency
/// shape <c>slotIn</c> already reads. A node joins the result when <paramref name="Land"/> holds
/// (null = always); the walk expands through it when <paramref name="Enter"/> holds (null =
/// always); <paramref name="MaxSteps"/> bounds the depth (null = to fixpoint, 1 = immediate
/// neighbours). Both predicates see the candidate as <c>$it</c>. Terminates by construction: the
/// visited set only grows, bounded by the number of cells.</summary>
public sealed record SpreadSpec(Target Seed, string Via, Condition? Enter, Condition? Land, Expr? MaxSteps);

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
    Expr? Top,
    SpreadSpec? Spread = null);
