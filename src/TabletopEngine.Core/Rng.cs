namespace TabletopEngine.Core;

/// <summary>PCG-32 state: the LCG state and the (already odd) stream increment. 16 bytes.</summary>
public readonly record struct RngState(ulong State, ulong Stream);

/// <summary>
/// The engine's one RNG: PCG XSH-RR 64/32 (the "pcg32" variant from O'Neill's reference
/// implementation). Fully specified so it is a stable contract across runs and machines,
/// unlike <see cref="Random"/>. Pure: every call takes a state and returns the next one.
/// docs/engine-design/01-design.md, Determinism rules #2.
/// </summary>
public static class Pcg32
{
    private const ulong Multiplier = 6364136223846793005UL;

    /// <summary>Seeds a stream the way pcg32_srandom_r does: advance once on a zero state, add
    /// the seed, advance again.</summary>
    public static RngState Seed(ulong initState, ulong initSequence)
    {
        var state = new RngState(0UL, (initSequence << 1) | 1UL);
        state = Step(state).State;
        state = state with { State = state.State + initState };
        return Step(state).State;
    }

    /// <summary>Advances the generator and returns the next state together with the 32-bit output
    /// for the state it was called with.</summary>
    public static (RngState State, uint Value) Next(RngState state) => Step(state);

    private static (RngState State, uint Value) Step(RngState state)
    {
        var oldState = state.State;
        var nextState = unchecked(oldState * Multiplier + state.Stream);

        var xorShifted = unchecked((uint)(((oldState >> 18) ^ oldState) >> 27));
        var rot = (int)(oldState >> 59);
        var output = unchecked((xorShifted >> rot) | (xorShifted << ((-rot) & 31)));

        return (state with { State = nextState }, output);
    }
}
