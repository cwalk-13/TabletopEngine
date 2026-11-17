namespace TabletopEngine.Core.Tests;

public class Pcg32Tests
{
    // Locks in the output sequence of Pcg32.Seed(42, 42) as a regression guard: the RNG is a
    // fully specified part of the engine's contract (docs/engine-design/01-design.md,
    // Determinism rules #2), so this sequence must never change under the same inputs.
    private static readonly uint[] GoldenVectorForSeed42 =
    [
        1085446021, 176895750, 789123591, 1684778745,
        4229066268, 1793278615, 1312053665, 893493426,
    ];

    [Fact]
    public void GoldenVectorForSeed42Reproduces()
    {
        var state = Pcg32.Seed(42, 42);

        foreach (var expected in GoldenVectorForSeed42)
        {
            var (next, value) = Pcg32.Next(state);
            Assert.Equal(expected, value);
            state = next;
        }
    }

    [Fact]
    public void NextIsPureAndAdvancesTheState()
    {
        var state = Pcg32.Seed(1, 1);

        var (nextA, valueA) = Pcg32.Next(state);
        var (nextB, valueB) = Pcg32.Next(state);

        Assert.Equal(valueA, valueB);
        Assert.Equal(nextA, nextB);
        Assert.NotEqual(state, nextA);
    }

    [Fact]
    public void DifferentSeedsDiverge()
    {
        var a = Pcg32.Seed(1, 1);
        var b = Pcg32.Seed(2, 1);

        Assert.NotEqual(Pcg32.Next(a).Value, Pcg32.Next(b).Value);
    }

    [Fact]
    public void DifferentStreamsDiverge()
    {
        var a = Pcg32.Seed(42, 1);
        var b = Pcg32.Seed(42, 2);

        Assert.NotEqual(Pcg32.Next(a).Value, Pcg32.Next(b).Value);
    }
}
