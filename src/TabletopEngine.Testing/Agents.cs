using System.Collections.Immutable;
using TabletopEngine.Core;

namespace TabletopEngine.Testing;

/// <summary>Picks one action from the legal set for the seat whose decision is pending. An agent
/// sees only that seat's <see cref="PlayerView"/>, never the full state, so it cannot cheat.
/// docs/engine-design/01-design.md, Testability.</summary>
public interface IAgent
{
    GameAction Choose(PlayerView view, ImmutableArray<GameAction> legal);
}

/// <summary>The baseline fuzz agent: picks uniformly from <c>LegalActions</c>. Its randomness is the
/// engine's own PCG-32, seeded on its own stream so it is wholly separate from any game RNG — the
/// determinism rule the fuzz loop relies on. One instance per seat per game. docs/engine-design/01-design.md,
/// "Fuzz playthroughs".</summary>
public sealed class RandomAgent : IAgent
{
    private RngState _rng;

    public RandomAgent(ulong seed, ulong stream) => _rng = Pcg32.Seed(seed, stream);

    public RandomAgent(RngState rng) => _rng = rng;

    public GameAction Choose(PlayerView view, ImmutableArray<GameAction> legal)
    {
        if (legal.IsEmpty)
        {
            throw new InvalidOperationException("The random agent was asked to choose with no legal action.");
        }

        var (next, index) = Pcg32.NextBelow(_rng, (uint)legal.Length);
        _rng = next;
        return legal[(int)index];
    }
}
