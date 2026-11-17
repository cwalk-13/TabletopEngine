using System.Collections.Immutable;
using TabletopEngine.Definitions;

namespace TabletopEngine.Core;

/// <summary>One node of a compiled effect tree. Node ids are assigned once, at load, in a fixed
/// preorder walk of every effect in the definition, so a <see cref="Frame.Node"/> stored in a
/// saved game means the same thing whenever that definition is loaded. docs/engine-design/06-core-loop.md,
/// "Node ids".</summary>
internal sealed record Node(
    int Id,
    Effect Effect,
    string Path,
    ImmutableArray<int> Children,
    bool FoldsIntoChoice);

/// <summary>The definition compiled for play: node table plus the lookups the machine needs.
/// Built once by <see cref="GameLoader.Compile"/> and shared by every <see cref="Machine"/> and
/// legality query. docs/engine-design/06-core-loop.md, "The machine".</summary>
/// <remarks>Slice 3 holds what flow, counters and the implemented ops need. Merged archetypes,
/// trigger indexing (<c>TriggersByEvent</c>), <c>AbilityNode</c> and concrete <c>ZoneIds</c> from
/// the design's wider shape arrive with entities, triggers and costs in later slices.</remarks>
internal sealed class CompiledGame
{
    public required GameDefinition Def { get; init; }
    public required string Hash { get; init; }
    public required LimitsDef Limits { get; init; }
    public required ImmutableArray<Node> Nodes { get; init; }
    public required ImmutableSortedDictionary<string, CounterDef> Counters { get; init; }
    public required ImmutableArray<PlayerId> Seats { get; init; }
    public required ImmutableSortedDictionary<string, int> ActionNodeById { get; init; }
    public required ImmutableArray<ImmutableArray<int>> PhaseEnterNodes { get; init; }
    public required ImmutableArray<ImmutableArray<int>> PhaseExitNodes { get; init; }
    public required ImmutableArray<int> SetupStepNodes { get; init; }
    public required ImmutableSortedDictionary<string, int> PhaseIndexById { get; init; }
}

/// <summary>Numbers every effect node and builds the <see cref="CompiledGame"/>. The walk order is
/// the contract in docs/engine-design/06-core-loop.md, "Node ids": actions in array order;
/// entities in id order, each ability in order; rules; procedures in name order; flow phases in
/// order, onEnter then onExit; setup steps.</summary>
internal static class GameLoader
{
    private sealed class NodeBuilder
    {
        public int Id;
        public required Effect Effect;
        public required string Path;
        public ImmutableArray<int> Children = ImmutableArray<int>.Empty;
    }

    public static CompiledGame Compile(GameDefinition def, EngineOptions? options)
    {
        var builders = new List<NodeBuilder>();

        int Number(Effect effect, string path)
        {
            var nb = new NodeBuilder { Effect = effect, Path = path };
            nb.Id = builders.Count;
            builders.Add(nb);                       // reserve this id before descending: preorder

            var children = new List<int>();
            switch (effect)
            {
                case Seq s:
                    for (var i = 0; i < s.Steps.Length; i++)
                    {
                        children.Add(Number(s.Steps[i], $"{path}/steps/{i}"));
                    }

                    break;
                case If ifEffect:
                    children.Add(Number(ifEffect.Then, $"{path}/then"));
                    if (ifEffect.Else is { } elseEffect)
                    {
                        children.Add(Number(elseEffect, $"{path}/else"));
                    }

                    break;
                case May may:
                    children.Add(Number(may.Effect, $"{path}/effect"));
                    break;
                case ForEach forEach:
                    children.Add(Number(forEach.Effect, $"{path}/effect"));
                    break;
                case Repeat repeat:
                    children.Add(Number(repeat.Effect, $"{path}/effect"));
                    break;
                case ChooseBranch chooseBranch:
                    for (var i = 0; i < chooseBranch.Options.Length; i++)
                    {
                        children.Add(Number(chooseBranch.Options[i].Effect, $"{path}/options/{i}/effect"));
                    }

                    break;
            }

            nb.Children = [..children];
            return nb.Id;
        }

        // 1. actions, in array order.
        var actionNodeById = ImmutableSortedDictionary.CreateBuilder<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < def.Actions.Length; i++)
        {
            actionNodeById[def.Actions[i].Id] = Number(def.Actions[i].Effect, $"actions/{i}/effect");
        }

        // 2. entities, in id order (sorted dictionary), each ability in order. Numbered here so ids
        //    stay stable once entity abilities run (slice 4+); their root-node lookups are added then.
        foreach (var (id, entity) in def.Entities)
        {
            for (var j = 0; j < entity.Abilities.Length; j++)
            {
                var abilityPath = $"entities/{id}/abilities/{j}";
                switch (entity.Abilities[j])
                {
                    case NamedAbility named:
                        Number(named.Effect, $"{abilityPath}/effect");
                        break;
                    case TriggerAbility trigger:
                        Number(trigger.Effect, $"{abilityPath}/effect");
                        break;
                    case ActionAbility action:
                        Number(action.Action.Effect, $"{abilityPath}/action/effect");
                        break;
                    case CostModifierAbility { OnUse: { } onUse }:
                        Number(onUse, $"{abilityPath}/onUse");
                        break;
                }
            }
        }

        // 3. rules, in array order.
        for (var i = 0; i < def.Rules.Length; i++)
        {
            Number(def.Rules[i].Effect, $"rules/{i}/effect");
        }

        // 4. procedures, in name order (sorted dictionary).
        foreach (var (name, proc) in def.Procedures)
        {
            Number(proc.Effect, $"procedures/{name}/effect");
        }

        // 5. flow phases, in order: onEnter then onExit.
        var phaseEnter = ImmutableArray.CreateBuilder<ImmutableArray<int>>();
        var phaseExit = ImmutableArray.CreateBuilder<ImmutableArray<int>>();
        var phaseIndex = ImmutableSortedDictionary.CreateBuilder<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < def.Flow.Phases.Length; i++)
        {
            var phase = def.Flow.Phases[i];
            phaseIndex[phase.Id] = i;

            var enter = ImmutableArray.CreateBuilder<int>();
            for (var j = 0; j < phase.OnEnter.Length; j++)
            {
                enter.Add(Number(phase.OnEnter[j], $"flow/phases/{i}/onEnter/{j}"));
            }

            phaseEnter.Add(enter.ToImmutable());

            var exit = ImmutableArray.CreateBuilder<int>();
            for (var j = 0; j < phase.OnExit.Length; j++)
            {
                exit.Add(Number(phase.OnExit[j], $"flow/phases/{i}/onExit/{j}"));
            }

            phaseExit.Add(exit.ToImmutable());
        }

        // 6. setup steps.
        var setupNodes = ImmutableArray.CreateBuilder<int>();
        for (var j = 0; j < def.Setup.Steps.Length; j++)
        {
            setupNodes.Add(Number(def.Setup.Steps[j], $"setup/steps/{j}"));
        }

        var nodes = builders
            .Select(b => new Node(b.Id, b.Effect, b.Path, b.Children, FoldsIntoChoice: false))
            .ToImmutableArray();

        var counters = ImmutableSortedDictionary.CreateBuilder<string, CounterDef>(StringComparer.Ordinal);
        foreach (var counter in def.Counters)
        {
            counters[counter.Id] = counter;
        }

        return new CompiledGame
        {
            Def = def,
            Hash = DefinitionJson.HashDefinition(def),
            Limits = options?.Limits ?? def.Limits,
            Nodes = nodes,
            Counters = counters.ToImmutable(),
            Seats = def.Game.Seats.Select(s => new PlayerId(s)).ToImmutableArray(),
            ActionNodeById = actionNodeById.ToImmutable(),
            PhaseEnterNodes = phaseEnter.ToImmutable(),
            PhaseExitNodes = phaseExit.ToImmutable(),
            SetupStepNodes = setupNodes.ToImmutable(),
            PhaseIndexById = phaseIndex.ToImmutable(),
        };
    }
}
