using System.Collections.Immutable;

namespace TabletopEngine.Core;

public enum RootKind { MainAction, FreeAction, Trigger, System }

/// <summary>A paused effect: which compiled node it is at, progress inside that node, and the
/// bindings gathered so far. Frames are plain data so a paused game saves and forks like any
/// other state. docs/engine-design/01-design.md, State shape.</summary>
public sealed record Frame(
    int Node,
    int Pc,
    RootKind? Root,
    PlayerId? You,
    EntityId? This,
    ImmutableSortedDictionary<string, Value> Vars,
    ImmutableList<string> Picks,
    bool Skippable);

public sealed record PendingTrigger(EntityId? Source, PlayerId? Controller, int Node, GameEvent Event);

public sealed record GameEvent(
    string Name,
    ImmutableSortedDictionary<string, Value> Fields,
    ImmutableArray<PlayerId> SeenBy);

public enum DecisionKind { Turn, Choice }

public sealed record Decision(PlayerId Player, DecisionKind Kind, int? Node, string? Prompt);
