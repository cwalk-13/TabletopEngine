namespace TabletopEngine.Core;

/// <summary>Opt-in fuzz instrumentation handed to <see cref="Machine"/>. When present, the machine
/// counts each node execution into <see cref="NodeHits"/> (indexed by node id) and keeps the
/// high-water step and trigger counts of the Applies that shared it. Internal: only the testing
/// harness builds one, so the public engine surface and the serialized state are unchanged, and a
/// plain <c>Apply</c> pays nothing. docs/engine-design/01-design.md, "Fuzz playthroughs".</summary>
internal sealed class RunTrace
{
    public int[]? NodeHits;
    public int MaxSteps;
    public int MaxTriggers;
}
