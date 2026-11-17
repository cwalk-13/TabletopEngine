using TabletopEngine.Definitions;

namespace TabletopEngine.Core;

/// <summary>Per-load overrides. A non-null <see cref="Limits"/> replaces the definition's limits.
/// docs/engine-design/02-types.md, "Engine surface".</summary>
public sealed record EngineOptions(LimitsDef? Limits = null);

/// <summary>The result of <see cref="GameEngine.Load"/>: the engine, or null when the report has
/// errors, alongside the validation report either way.</summary>
public sealed record LoadResult(GameEngine? Engine, ValidationReport Report);

/// <summary>Thrown when running a game exceeds a fault limit at a point that has no caller to hand
/// a <see cref="Fault"/> back to — notably <see cref="GameEngine.NewGame"/>. docs/engine-design/02-types.md,
/// "Engine surface".</summary>
public sealed class EngineFaultException : Exception
{
    public EngineFaultException(Fault fault)
        : base($"The engine faulted ({fault.Code}): {fault.Message}") => Fault = fault;

    public Fault Fault { get; }
}
