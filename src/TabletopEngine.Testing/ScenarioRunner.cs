using System.Collections.Immutable;
using TabletopEngine.Core;
using TabletopEngine.Definitions;

namespace TabletopEngine.Testing;

/// <summary>A data-authored per-card test: a starting state, a script of actions, and conditions to
/// assert on the final state (written in the same condition language as the cards). Scenarios live
/// beside the game definition so a card and its test are authored together.
/// docs/engine-design/01-design.md, "Card scenarios".</summary>
public sealed record Scenario(
    string Id,
    GameState Start,
    ImmutableArray<GameAction> Actions,
    ImmutableArray<NamedCondition> Expect);

public sealed record ScenarioResult(string Id, bool Passed, ImmutableArray<string> Failures);

/// <summary>Plays a scenario's script from its starting state, then evaluates its expectations. A
/// rejected or faulted action stops the run and is itself a failure.</summary>
public static class ScenarioRunner
{
    public static ScenarioResult Run(GameEngine engine, Scenario scenario)
    {
        var failures = ImmutableArray.CreateBuilder<string>();
        var state = scenario.Start;

        for (var i = 0; i < scenario.Actions.Length; i++)
        {
            var action = scenario.Actions[i];
            var result = engine.Apply(state, action);
            if (result.Status != ApplyStatus.Applied)
            {
                var why = result.Status == ApplyStatus.Faulted
                    ? $"faulted: {result.Fault!.Code} — {result.Fault.Message}"
                    : $"rejected: {result.Rejection!.Code} — {result.Rejection.Message}";
                failures.Add($"action {i} '{action.Type}' by {action.Actor.Value} {why}");
                return new ScenarioResult(scenario.Id, false, failures.ToImmutable());
            }

            state = result.State;
        }

        var evaluator = new Evaluator(engine.Compiled, state);
        foreach (var expect in scenario.Expect)
        {
            if (!evaluator.Holds(EvalEnv.ForPlayer(null), expect.Holds))
            {
                failures.Add($"expectation '{expect.Id}' did not hold in the final state");
            }
        }

        return new ScenarioResult(scenario.Id, failures.Count == 0, failures.ToImmutable());
    }
}
