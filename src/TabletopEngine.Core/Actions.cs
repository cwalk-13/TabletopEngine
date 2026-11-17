using System.Collections.Immutable;

namespace TabletopEngine.Core;

public sealed record GameAction(PlayerId Actor, string Type, ImmutableSortedDictionary<string, string> Args);

/// <summary>A logged action plus which of its args named a non-public entity when it was
/// applied, so a later view can redact them consistently even if visibility has since
/// changed.</summary>
public sealed record LoggedAction(GameAction Action, ImmutableArray<string> HiddenArgs);

public enum ApplyStatus { Applied, Rejected, Faulted }

public sealed record ApplyResult(
    ApplyStatus Status,
    GameState State,
    ImmutableArray<GameEvent> Events,
    Rejection? Rejection,
    Fault? Fault);

public enum RejectionCode { GameOver, NotYourDecision, UnknownAction, WrongDecisionKind, BadArgument, RequirementNotMet, NotAnOption }

public sealed record Rejection(RejectionCode Code, string Message);

public enum FaultCode { StepLimit, TriggerLimit, DepthLimit }

public sealed record Fault(FaultCode Code, string Message, int? Node);

public sealed record Legality(bool IsLegal, Rejection? Rejection);
