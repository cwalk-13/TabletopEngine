using System.Collections.Immutable;

namespace TabletopEngine.Core;

/// <summary>What a player is handed: a pure projection of <see cref="GameState"/> with hidden
/// zones, entities and log args redacted. docs/engine-design/01-design.md, Legal actions and
/// views.</summary>
public sealed record PlayerView(
    PlayerId Viewer,
    FlowState Flow,
    ImmutableSortedDictionary<string, int> Globals,
    Decision? Decision,
    ImmutableSortedDictionary<PlayerId, PlayerState> Players,
    ImmutableSortedDictionary<ZoneId, ZoneView> Zones,
    ImmutableSortedDictionary<EntityId, Entity> Entities,
    GameResult? Result,
    ImmutableList<GameAction> Log);

/// <summary>Items is null when the zone's contents are hidden from the viewer; only the count
/// is visible then.</summary>
public sealed record ZoneView(int Count, ImmutableList<EntityId?>? Items);

public sealed record StateInspection(
    GameState State,
    ImmutableArray<LiveTrigger> Triggers,
    ImmutableArray<LiveModifier> Modifiers,
    ImmutableArray<FrameInfo> Stack);

public sealed record LiveTrigger(EntityId? Source, PlayerId? Controller, string On, string Path);

public sealed record LiveModifier(EntityId Source, PlayerId? Controller, string Id, string Path);

public sealed record FrameInfo(int Node, string Path, string Op, int Pc);
