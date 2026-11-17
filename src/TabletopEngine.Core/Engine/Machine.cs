using System.Collections.Immutable;
using System.Globalization;
using TabletopEngine.Definitions;

namespace TabletopEngine.Core;

/// <summary>The four outcomes of stepping a frame. docs/engine-design/06-core-loop.md, "The
/// machine". <c>Push</c> and <c>Ask</c> carry the updated self-frame the pseudocode replaces the
/// top with; <c>Done</c> likewise carries the final frame whose Vars are handed back, so a handler
/// that binds a name does it by returning that frame.</summary>
internal abstract record Step;

internal sealed record Done(Frame Self) : Step;

internal sealed record Push(Frame Self, Frame Child) : Step;

internal sealed record Ask(Frame Self, Decision Decision) : Step;

internal sealed record Fail : Step;

internal enum AdvanceResult { Continue, Stop }

/// <summary>Built around one state, run, then discarded: the interpreter that <c>Apply</c> and
/// <c>NewGame</c> drive. The working state is replaced, never edited in place.
/// docs/engine-design/06-core-loop.md.</summary>
/// <remarks>Slice 3 implements seq, if, let, chooseNumber, gain, lose, set and transfer; flow
/// (<c>Advance</c>, <c>EndGame</c>, <c>NewGame</c>); and the Run/Unwind loop. Trigger matching in
/// <see cref="Emit"/> is a no-op until slice 7 — slice-3 fixtures declare no triggers, so no event
/// has a candidate — and the remaining ops throw until their slices.</remarks>
internal sealed class Machine
{
    private static readonly HolderRef SelfHolder = new("$you", null, null);

    private readonly CompiledGame _game;
    private GameState _state;
    private readonly List<GameEvent> _events = [];
    private int _steps;
    private int _triggersRun;

    private Machine(CompiledGame game, GameState state)
    {
        _game = game;
        _state = state;
    }

    // ---- Public entry points -------------------------------------------------------------

    public static ApplyResult Apply(CompiledGame game, GameState input, GameAction action)
    {
        var legal = Legal.Check(game, input, action);
        if (!legal.IsLegal)
        {
            // The input state is returned untouched, by reference: "Apply never returns a half-run state."
            return new ApplyResult(ApplyStatus.Rejected, input, ImmutableArray<GameEvent>.Empty, legal.Rejection, null);
        }

        var m = new Machine(game, input);
        var hidden = HiddenArgs(game, input, action);

        if (action.Type == "choose")
        {
            m.DeliverPick(action.Args["pick"]);
        }
        else
        {
            var found = Legal.FindAction(game, input, action.Type, action.Actor)
                ?? throw new InvalidOperationException("CheckLegal accepted an action that FindAction cannot locate.");
            m.EmitActionTaken(action.Actor, action.Type);
            var node = game.ActionNodeById[found.Def.Id];
            var root = found.Def.Slot == ActionSlot.Main ? RootKind.MainAction : RootKind.FreeAction;
            m.PushRoot(node, root, action.Actor, found.Carrier, ArgsToVars(action.Args));
            m._state = m._state with { Decision = null };
        }

        var fault = m.Run();
        if (fault is not null)
        {
            return new ApplyResult(ApplyStatus.Faulted, input, ImmutableArray<GameEvent>.Empty, null, fault);
        }

        var final = m._state with
        {
            Seq = input.Seq + 1,
            Log = input.Log.Add(new LoggedAction(action, hidden)),
        };
        return new ApplyResult(ApplyStatus.Applied, final, [.. m._events], null, null);
    }

    public static GameState NewGame(CompiledGame game, GameSetup setup)
    {
        var def = game.Def;

        var players = ImmutableSortedDictionary.CreateBuilder<PlayerId, PlayerState>(Comparer<PlayerId>.Default);
        foreach (var seat in game.Seats)
        {
            var counters = ImmutableSortedDictionary.CreateBuilder<string, int>(StringComparer.Ordinal);
            foreach (var counter in def.Counters)
            {
                if (counter.Scope.Contains(CounterScope.Player))
                {
                    counters[counter.Id] = counter.Start;
                }
            }

            players[seat] = new PlayerState(counters.ToImmutable());
        }

        var globals = ImmutableSortedDictionary.CreateBuilder<string, int>(StringComparer.Ordinal);
        foreach (var counter in def.Counters)
        {
            if (counter.Scope.Contains(CounterScope.Game))
            {
                globals[counter.Id] = counter.Start;
            }
        }

        var zones = ImmutableSortedDictionary.CreateBuilder<ZoneId, ImmutableList<EntityId?>>(Comparer<ZoneId>.Default);
        foreach (var zone in def.Zones)
        {
            if (zone.Per == ZoneOwnership.Player)
            {
                foreach (var seat in game.Seats)
                {
                    zones[new ZoneId($"{zone.Id}:{seat.Value}")] = InitZone(zone);
                }
            }
            else
            {
                zones[new ZoneId(zone.Id)] = InitZone(zone);
            }
        }

        // Component instantiation (entities): slice 4. No slice-3 fixture declares components.
        var flow = new FlowState(def.Flow.Start, FlowStage.Entering, 0, 0, null, false, false, 0);

        var state = new GameState(
            DefinitionHash: game.Hash,
            Setup: setup,
            Seq: 0,
            Rng: Pcg32.Seed(setup.Seed, 54),
            Flow: flow,
            Players: players.ToImmutable(),
            Globals: globals.ToImmutable(),
            Entities: ImmutableSortedDictionary.Create<EntityId, Entity>(Comparer<EntityId>.Default),
            Zones: zones.ToImmutable(),
            Stack: ImmutableList<Frame>.Empty,
            Triggers: ImmutableList<PendingTrigger>.Empty,
            Decision: null,
            Result: null,
            Log: ImmutableList<LoggedAction>.Empty);

        var m = new Machine(game, state);
        m.Emit("gameStarted");
        m.PushSystemEffects(game.SetupStepNodes);
        m.Drain();
        m.EnterPhase(def.Flow.Start);
        var fault = m.Run();
        if (fault is not null)
        {
            throw new EngineFaultException(fault);
        }

        return m._state;
    }

    private static ImmutableList<EntityId?> InitZone(ZoneDef zone) =>
        zone is { Layout: ZoneLayout.Slots, Slots: { } count }
            ? ImmutableList.CreateRange(Enumerable.Repeat<EntityId?>(null, count))
            : ImmutableList<EntityId?>.Empty;

    private static ImmutableSortedDictionary<string, Value> ArgsToVars(ImmutableSortedDictionary<string, string> args)
    {
        var vars = ImmutableSortedDictionary.CreateBuilder<string, Value>(StringComparer.Ordinal);
        foreach (var (name, text) in args)
        {
            var id = EntityIdFormat.Parse(text);   // every action parameter binds one entity
            vars[name] = new Value(ValueKind.Entities, 0, null, [id], null);
        }

        return vars.ToImmutable();
    }

    private static ImmutableArray<string> HiddenArgs(CompiledGame game, GameState state, GameAction action)
    {
        var hidden = ImmutableArray.CreateBuilder<string>();
        foreach (var (name, text) in action.Args)
        {
            if (EntityIdFormat.TryParse(text, out var id) &&
                state.Entities.TryGetValue(id, out var entity) &&
                !IsZonePublic(game, entity.Zone))
            {
                hidden.Add(name);
            }
        }

        return hidden.ToImmutable();
    }

    private static bool IsZonePublic(CompiledGame game, ZoneId zone)
    {
        var baseId = zone.Value;
        var colon = baseId.IndexOf(':', StringComparison.Ordinal);
        if (colon >= 0)
        {
            baseId = baseId[..colon];
        }

        foreach (var def in game.Def.Zones)
        {
            if (def.Id == baseId)
            {
                return def.Visibility == Visibility.Public;
            }
        }

        return true;   // an unknown zone does not redact; full visibility rules land with Views (slice 8)
    }

    // ---- The Run loop --------------------------------------------------------------------

    private Fault? Run()
    {
        while (true)
        {
            _steps++;
            if (_steps > _game.Limits.MaxStepsPerAction)
            {
                return new Fault(FaultCode.StepLimit, $"An action exceeded {_game.Limits.MaxStepsPerAction} steps.", TopNode());
            }

            if (_state.Stack.Count > _game.Limits.MaxStackDepth)
            {
                return new Fault(FaultCode.DepthLimit, $"The stack exceeded depth {_game.Limits.MaxStackDepth}.", TopNode());
            }

            if (_state.Result is not null)
            {
                return null;
            }

            if (_state.Stack.Count > 0)
            {
                switch (StepTop())
                {
                    case Done done:
                        SetTop(done.Self);
                        PopAndHandBack();
                        break;
                    case Push push:
                        SetTop(push.Self);
                        PushFrame(push.Child);
                        break;
                    case Ask ask:
                        SetTop(ask.Self);
                        _state = _state with { Decision = ask.Decision };
                        return null;
                    case Fail:
                        Unwind();
                        break;
                    default:
                        throw new NotSupportedException("Unknown step outcome.");
                }

                continue;
            }

            if (_state.Triggers.Count > 0)
            {
                _triggersRun++;
                if (_triggersRun > _game.Limits.MaxTriggersPerAction)
                {
                    return new Fault(FaultCode.TriggerLimit, $"An action queued more than {_game.Limits.MaxTriggersPerAction} triggers.", null);
                }

                var trigger = _state.Triggers[0];
                _state = _state with { Triggers = _state.Triggers.RemoveAt(0) };
                PushRoot(trigger.Node, RootKind.Trigger, trigger.Controller, trigger.Source, EventVars(trigger.Event));
                continue;
            }

            if (AnyEndWhenHolds())
            {
                EndGame();
                return null;
            }

            if (Advance() == AdvanceResult.Stop)
            {
                return null;
            }
        }
    }

    private int? TopNode() => _state.Stack.Count > 0 ? _state.Stack[^1].Node : null;

    private static ImmutableSortedDictionary<string, Value> EventVars(GameEvent e)
    {
        // Trigger frames see one "event.<field>" binding per payload field (slice 7 resolves them).
        var vars = ImmutableSortedDictionary.CreateBuilder<string, Value>(StringComparer.Ordinal);
        foreach (var (field, value) in e.Fields)
        {
            vars[$"event.{field}"] = value;
        }

        return vars.ToImmutable();
    }

    // ---- Stack mechanics -----------------------------------------------------------------

    private Frame Top => _state.Stack[^1];

    private void SetTop(Frame frame) => _state = _state with { Stack = _state.Stack.SetItem(_state.Stack.Count - 1, frame) };

    private void PushFrame(Frame frame) => _state = _state with { Stack = _state.Stack.Add(frame) };

    private Frame PopFrame()
    {
        var frame = Top;
        _state = _state with { Stack = _state.Stack.RemoveAt(_state.Stack.Count - 1) };
        return frame;
    }

    private void PushRoot(int node, RootKind root, PlayerId? you, EntityId? self, ImmutableSortedDictionary<string, Value> vars) =>
        PushFrame(new Frame(node, 0, root, you, self, vars, ImmutableList<string>.Empty, false));

    private static Frame Child(Frame parent, int node, bool skippable = false) =>
        new(node, 0, null, parent.You, parent.This, parent.Vars, ImmutableList<string>.Empty, skippable);

    private void PopAndHandBack()
    {
        var frame = PopFrame();
        if (frame.Root is { } root)
        {
            if (root == RootKind.MainAction)
            {
                MarkMainActionDone();
            }

            return;                                      // a root has no parent
        }

        var parent = Top;
        if (_game.Nodes[parent.Node].Effect is Call or Invoke)
        {
            return;                                      // fresh scope: nothing is handed back
        }

        SetTop(parent with { Vars = frame.Vars });
    }

    private void Unwind()
    {
        while (true)
        {
            var frame = PopFrame();                       // its Vars are dropped
            if (frame.Root is { } root)
            {
                if (root == RootKind.MainAction)
                {
                    MarkMainActionDone();
                }

                return;
            }

            var op = _game.Nodes[Top.Node].Effect;
            if (op is May or Repeat or Invoke)
            {
                // The may / loop / ability is over. A main-action root in this slot still records done.
                var popped = PopFrame();
                if (popped.Root == RootKind.MainAction)
                {
                    MarkMainActionDone();
                }

                return;
            }

            if (op is ForEach)
            {
                return;                                   // stay on it; it moves to its next element
            }

            // Seq, If, Call, Let, ChooseBranch, Pay: keep unwinding.
        }
    }

    private void MarkMainActionDone() => _state = _state with { Flow = _state.Flow with { MainActionDone = true } };

    private void DeliverPick(string key)
    {
        SetTop(Top with { Picks = Top.Picks.Add(key) });
        _state = _state with { Decision = null };
    }

    private void Drain()
    {
        while (_state.Stack.Count > 0 || _state.Triggers.Count > 0)
        {
            if (_state.Stack.Count == 0)
            {
                throw new InvalidOperationException("A setup step queued a trigger; trigger resolution lands in slice 7.");
            }

            switch (StepTop())
            {
                case Done done:
                    SetTop(done.Self);
                    PopAndHandBack();
                    break;
                case Push push:
                    SetTop(push.Self);
                    PushFrame(push.Child);
                    break;
                case Ask:
                    throw new InvalidOperationException("setup.steps may not contain a choice (docs/engine-design/06-core-loop.md).");
                case Fail:
                    Unwind();
                    break;
                default:
                    throw new NotSupportedException("Unknown step outcome.");
            }
        }
    }

    // ---- Op handlers ---------------------------------------------------------------------

    private Step StepTop()
    {
        var frame = Top;
        var node = _game.Nodes[frame.Node];
        return node.Effect switch
        {
            Seq seq => HandleSeq(seq, node, frame),
            If ifEffect => HandleIf(ifEffect, node, frame),
            Let let => HandleLet(let, frame),
            ChooseNumber chooseNumber => HandleChooseNumber(chooseNumber, node, frame),
            Gain gain => HandleGain(gain, frame),
            Lose lose => HandleLose(lose, frame),
            Set set => HandleSet(set, frame),
            Transfer transfer => HandleTransfer(transfer, frame),
            _ => throw new NotSupportedException(
                $"Op '{node.Effect.GetType().Name}' (node {node.Id}, {node.Path}) is implemented in a later slice."),
        };
    }

    private Step HandleSeq(Seq seq, Node node, Frame frame)
    {
        if (frame.Pc >= seq.Steps.Length)
        {
            return new Done(frame);
        }

        var skippable = frame.Pc == 0 && frame.Skippable;   // a folded may passes the flag to step 0 (slice 5)
        var child = Child(frame, node.Children[frame.Pc], skippable);
        return new Push(frame with { Pc = frame.Pc + 1 }, child);
    }

    private Step HandleIf(If ifEffect, Node node, Frame frame)
    {
        if (frame.Pc == 0)
        {
            if (new Evaluator(_game, _state).Holds(EvalEnv.ForFrame(frame), ifEffect.Cond))
            {
                return new Push(frame with { Pc = 1 }, Child(frame, node.Children[0]));
            }

            if (ifEffect.Else is not null)
            {
                return new Push(frame with { Pc = 1 }, Child(frame, node.Children[1]));
            }

            return new Done(frame);
        }

        return new Done(frame);                             // Pc 1: the branch returned
    }

    private Step HandleLet(Let let, Frame frame)
    {
        var value = EvaluateLetValue(let, EvalEnv.ForFrame(frame));
        if (value is null)
        {
            EmitFizzle("let", "unresolved");
            return new Done(frame);
        }

        return new Done(frame with { Vars = frame.Vars.SetItem(let.Bind, value) });
    }

    private Value? EvaluateLetValue(Let let, EvalEnv env)
    {
        var evaluator = new Evaluator(_game, _state);
        if (let.Number is { } number)
        {
            return new Value(ValueKind.Number, evaluator.Eval(env, number), null, ImmutableArray<EntityId>.Empty, null);
        }

        if (let.Player is { } player)
        {
            return evaluator.ResolvePlayer(env, player) is { } seat
                ? new Value(ValueKind.Player, 0, seat.Value, ImmutableArray<EntityId>.Empty, null)
                : null;
        }

        if (let.Counter is { } counter)
        {
            return new Value(ValueKind.Counter, 0, evaluator.ResolveCounterId(env, counter), ImmutableArray<EntityId>.Empty, null);
        }

        if (let.Text is { } text)
        {
            return new Value(ValueKind.Text, 0, text, ImmutableArray<EntityId>.Empty, null);
        }

        if (let.Entities is not null || let.Zone is not null)
        {
            throw new NotSupportedException("let binding an entity list or a zone arrives with selectors and zones (slice 4).");
        }

        throw new InvalidOperationException("A let has no value field.");
    }

    private Step HandleChooseNumber(ChooseNumber chooseNumber, Node node, Frame frame)
    {
        var env = EvalEnv.ForFrame(frame);
        var evaluator = new Evaluator(_game, _state);
        var lo = evaluator.Eval(env, chooseNumber.Min);
        var hi = evaluator.Eval(env, chooseNumber.Max);

        foreach (var pick in frame.Picks)
        {
            if (int.TryParse(pick, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value >= lo && value <= hi)
            {
                var bound = new Value(ValueKind.Number, value, null, ImmutableArray<EntityId>.Empty, null);
                return new Done(frame with { Vars = frame.Vars.SetItem(chooseNumber.Bind, bound) });
            }
        }

        if (hi < lo)
        {
            return new Fail();
        }

        if (lo == hi)
        {
            var forced = lo.ToString(CultureInfo.InvariantCulture);
            EmitChoiceForced(ResolveWho(chooseNumber.Who, frame), forced);
            return HandleChooseNumber(chooseNumber, node, frame with { Picks = frame.Picks.Add(forced) });
        }

        var asker = ResolveWho(chooseNumber.Who, frame);
        return new Ask(frame, new Decision(asker, DecisionKind.Choice, node.Id, chooseNumber.Prompt));
    }

    private Step HandleGain(Gain gain, Frame frame)
    {
        if (gain.Bag is not null)
        {
            throw new NotSupportedException("gain from a counter bag arrives with chooseCounter (slice 5).");
        }

        var env = EvalEnv.ForFrame(frame);
        var evaluator = new Evaluator(_game, _state);
        var holder = evaluator.ResolveHolder(env, gain.To ?? SelfHolder);
        var counterId = evaluator.ResolveCounterId(env, gain.Counter ?? throw new InvalidOperationException("gain has neither counter nor bag."));

        if (holder is null || !evaluator.HolderExists(holder) || !evaluator.ScopeAllows(counterId, holder))
        {
            EmitFizzle("gain", "holderCannotHold");
            return new Done(frame);
        }

        var amount = gain.Amount is { } a ? evaluator.Eval(env, a) : 1;
        if (amount <= 0)
        {
            return new Done(frame);                         // nothing to add; emits nothing
        }

        var old = evaluator.ReadCounter(holder, counterId);
        var max = _game.Counters[counterId].Max;
        var updated = max is { } cap ? Math.Min(old + amount, cap) : old + amount;
        if (updated != old)
        {
            WriteCounter(holder, counterId, updated);
            EmitCounterChanged(holder, counterId, updated - old, updated);
        }

        return new Done(frame);
    }

    private Step HandleLose(Lose lose, Frame frame)
    {
        if (lose.Bag is not null)
        {
            throw new NotSupportedException("lose of a counter bag arrives with chooseCounter (slice 5).");
        }

        var env = EvalEnv.ForFrame(frame);
        var evaluator = new Evaluator(_game, _state);
        var holder = evaluator.ResolveHolder(env, lose.From ?? SelfHolder);
        var counterId = evaluator.ResolveCounterId(env, lose.Counter ?? throw new InvalidOperationException("lose has neither counter nor bag."));

        if (holder is null || !evaluator.HolderExists(holder))
        {
            EmitFizzle("lose", "missingHolder");
            return new Done(frame);
        }

        var amount = lose.Amount is { } a ? evaluator.Eval(env, a) : 1;
        var old = evaluator.ReadCounter(holder, counterId);
        var floor = _game.Counters[counterId].Min;

        if (lose.UpTo)
        {
            var updated = Math.Max(old - amount, floor);
            if (updated != old)
            {
                WriteCounter(holder, counterId, updated);
                EmitCounterChanged(holder, counterId, updated - old, updated);
            }

            return new Done(frame);
        }

        if (old - amount < floor)
        {
            return new Fail();                              // would fall below min: fail, nothing subtracted
        }

        var result = old - amount;
        if (result != old)
        {
            WriteCounter(holder, counterId, result);
            EmitCounterChanged(holder, counterId, result - old, result);
        }

        return new Done(frame);
    }

    private Step HandleSet(Set set, Frame frame)
    {
        var env = EvalEnv.ForFrame(frame);
        var evaluator = new Evaluator(_game, _state);
        var holder = evaluator.ResolveHolder(env, set.Of);
        var counterId = evaluator.ResolveCounterId(env, set.Counter);

        if (holder is null || !evaluator.HolderExists(holder) || !evaluator.ScopeAllows(counterId, holder))
        {
            EmitFizzle("set", "holderCannotHold");
            return new Done(frame);
        }

        var def = _game.Counters[counterId];
        var target = evaluator.Eval(env, set.Value);
        var clamped = target < def.Min ? def.Min : def.Max is { } cap && target > cap ? cap : target;
        var old = evaluator.ReadCounter(holder, counterId);
        if (clamped != old)
        {
            WriteCounter(holder, counterId, clamped);
            EmitCounterChanged(holder, counterId, clamped - old, clamped);
        }

        return new Done(frame);
    }

    private Step HandleTransfer(Transfer transfer, Frame frame)
    {
        var env = EvalEnv.ForFrame(frame);
        var evaluator = new Evaluator(_game, _state);
        var from = evaluator.ResolveHolder(env, transfer.From);
        var to = evaluator.ResolveHolder(env, transfer.To);
        var counterId = evaluator.ResolveCounterId(env, transfer.Counter);

        if (from is null || to is null || !evaluator.HolderExists(from) || !evaluator.HolderExists(to))
        {
            EmitFizzle("transfer", "missingHolder");
            return new Done(frame);
        }

        var def = _game.Counters[counterId];
        var fromOld = evaluator.ReadCounter(from, counterId);
        var toOld = evaluator.ReadCounter(to, counterId);
        var giveable = Math.Max(fromOld - def.Min, 0);
        var requested = transfer.Amount is { } a ? evaluator.Eval(env, a) : fromOld;
        var moved = Math.Min(requested, giveable);
        var room = def.Max is { } cap ? Math.Max(cap - toOld, 0) : moved;
        var arrived = Math.Max(Math.Min(moved, room), 0);

        if (arrived > 0)
        {
            var fromNew = fromOld - arrived;
            WriteCounter(from, counterId, fromNew);
            EmitCounterChanged(from, counterId, -arrived, fromNew);

            var toNew = toOld + arrived;
            WriteCounter(to, counterId, toNew);
            EmitCounterChanged(to, counterId, arrived, toNew);
        }

        return new Done(frame);
    }

    private PlayerId ResolveWho(PlayerRef? who, Frame frame)
    {
        if (who is null)
        {
            return frame.You ?? throw new InvalidOperationException("A choice has no $you to ask.");
        }

        return new Evaluator(_game, _state).ResolvePlayer(EvalEnv.ForFrame(frame), who)
            ?? throw new InvalidOperationException("A choice's 'who' did not resolve to a seat.");
    }

    // ---- Counter writes ------------------------------------------------------------------

    private void WriteCounter(Holder holder, string counterId, int newValue)
    {
        switch (holder)
        {
            case GameHolder:
                _state = _state with { Globals = _state.Globals.SetItem(counterId, newValue) };
                break;
            case PlayerHolder p:
                var playerState = _state.Players[p.Player];
                _state = _state with
                {
                    Players = _state.Players.SetItem(p.Player, playerState with { Counters = playerState.Counters.SetItem(counterId, newValue) }),
                };
                break;
            case EntityHolder e:
                var entity = _state.Entities[e.Entity];
                _state = _state with
                {
                    Entities = _state.Entities.SetItem(e.Entity, entity with { Counters = entity.Counters.SetItem(counterId, newValue) }),
                };
                break;
        }
    }

    // ---- Flow ----------------------------------------------------------------------------

    private bool AnyEndWhenHolds()
    {
        var evaluator = new Evaluator(_game, _state);
        var env = EvalEnv.ForPlayer(_state.Flow.Active);
        foreach (var condition in _game.Def.Flow.EndWhen)
        {
            if (evaluator.Holds(env, condition))
            {
                return true;
            }
        }

        return false;
    }

    private AdvanceResult Advance()
    {
        var phaseIndex = _game.PhaseIndexById[_state.Flow.Phase];
        var phase = _game.Def.Flow.Phases[phaseIndex];

        switch (_state.Flow.Stage)
        {
            case FlowStage.Entering:
                if (phase.Turns is null || PhaseEndWhenHolds(phase))
                {
                    BeginExit(phaseIndex);
                }
                else
                {
                    var first = new Evaluator(_game, _state).ResolvePlayer(EvalEnv.ForPlayer(null), phase.Turns.First)
                        ?? throw new InvalidOperationException($"Phase '{phase.Id}' first-turn seat did not resolve.");
                    SetFlow(_state.Flow with
                    {
                        Stage = FlowStage.Turns,
                        Active = first,
                        Turn = 0,
                        TurnOpen = false,
                        MainActionDone = false,
                        Skips = 0,
                    });
                }

                return AdvanceResult.Continue;

            case FlowStage.Turns:
                return AdvanceTurns(phaseIndex, phase);

            case FlowStage.Exiting:
                Emit("phaseEnded", PhaseField(phase.Id));
                if (phase.Next is null)
                {
                    EndGame();
                    return AdvanceResult.Stop;
                }

                EnterPhase(phase.Next);
                return AdvanceResult.Continue;

            case FlowStage.Ended:
                return AdvanceResult.Stop;

            default:
                throw new NotSupportedException($"Unknown flow stage '{_state.Flow.Stage}'.");
        }
    }

    private AdvanceResult AdvanceTurns(int phaseIndex, PhaseDef phase)
    {
        var flow = _state.Flow;
        var active = flow.Active ?? throw new InvalidOperationException("The Turns stage has no active seat.");

        if (!flow.TurnOpen)
        {
            if (Legal.MainActions(_game, _state, active).IsEmpty)
            {
                Emit("turnSkipped", PlayerField(active));
                var skips = flow.Skips + 1;
                SetFlow(_state.Flow with { Skips = skips });
                if (phase.Turns!.OnNoAction == NoActionPolicy.EndPhase || skips >= _game.Seats.Length)
                {
                    BeginExit(phaseIndex);
                }
                else
                {
                    SetFlow(_state.Flow with { Active = NextSeat(active) });
                }
            }
            else
            {
                SetFlow(flow with { TurnOpen = true, Turn = flow.Turn + 1 });
                Emit("turnBegan", PlayerField(active));
            }

            return AdvanceResult.Continue;
        }

        if (flow.MainActionDone)
        {
            Emit("turnEnded", PlayerField(active));
            SetFlow(_state.Flow with { TurnOpen = false, MainActionDone = false, Skips = 0 });
            if (PhaseEndWhenHolds(phase))
            {
                BeginExit(phaseIndex);
            }
            else
            {
                SetFlow(_state.Flow with { Active = NextSeat(active) });
            }

            return AdvanceResult.Continue;
        }

        _state = _state with { Decision = new Decision(active, DecisionKind.Turn, null, null) };
        return AdvanceResult.Stop;
    }

    private bool PhaseEndWhenHolds(PhaseDef phase) =>
        phase.EndWhen is { } condition && new Evaluator(_game, _state).Holds(EvalEnv.ForPlayer(_state.Flow.Active), condition);

    private void BeginExit(int phaseIndex)
    {
        SetFlow(_state.Flow with { Stage = FlowStage.Exiting, Active = null, TurnOpen = false });
        PushSystemEffects(_game.PhaseExitNodes[phaseIndex]);
    }

    private void EnterPhase(string id)
    {
        var index = _game.PhaseIndexById[id];
        SetFlow(_state.Flow with { Phase = id, Stage = FlowStage.Entering, Round = _state.Flow.Round + 1, Active = null });
        Emit("phaseBegan", PhaseField(id));
        PushSystemEffects(_game.PhaseEnterNodes[index]);
    }

    private void PushSystemEffects(ImmutableArray<int> nodeIds)
    {
        for (var i = nodeIds.Length - 1; i >= 0; i--)
        {
            PushRoot(nodeIds[i], RootKind.System, null, null, EvalEnv.EmptyVars);
        }
    }

    private PlayerId NextSeat(PlayerId seat)
    {
        var index = _game.Seats.IndexOf(seat);
        if (index < 0)
        {
            throw new InvalidOperationException($"Seat '{seat.Value}' is not in the seat order.");
        }

        return _game.Seats[(index + 1) % _game.Seats.Length];
    }

    private void EndGame()
    {
        var scoring = _game.Def.Scoring;
        var sheets = ImmutableSortedDictionary.CreateBuilder<PlayerId, ScoreSheet>(Comparer<PlayerId>.Default);

        foreach (var seat in _game.Seats)
        {
            var evaluator = new Evaluator(_game, _state);
            var env = EvalEnv.ForPlayer(seat);
            var lines = ImmutableSortedDictionary.CreateBuilder<string, int>(StringComparer.Ordinal);
            var total = 0;
            foreach (var line in scoring.Lines)
            {
                var value = evaluator.Eval(env, line.Value);
                lines[line.Id] = value;
                total += value;
            }

            var tiebreakers = scoring.Tiebreakers.Select(t => evaluator.Eval(env, t)).ToImmutableArray();
            sheets[seat] = new ScoreSheet(lines.ToImmutable(), total, tiebreakers);
        }

        var sheetMap = sheets.ToImmutable();

        PlayerId? best = null;
        foreach (var seat in _game.Seats)
        {
            if (best is null || Better(sheetMap[seat], sheetMap[best.Value], scoring.Winner))
            {
                best = seat;
            }
        }

        var winners = _game.Seats
            .Where(seat => best is { } b && RankCompare(sheetMap[seat], sheetMap[b]) == 0)
            .ToImmutableArray();

        _state = _state with
        {
            Result = new GameResult(winners, sheetMap),
            Decision = null,
            Flow = _state.Flow with { Stage = FlowStage.Ended, Active = null },
        };

        Emit("gameEnded");
    }

    private static bool Better(ScoreSheet candidate, ScoreSheet incumbent, WinRule winner)
    {
        var comparison = RankCompare(candidate, incumbent);
        return winner == WinRule.Highest ? comparison > 0 : comparison < 0;
    }

    private static int RankCompare(ScoreSheet left, ScoreSheet right)
    {
        if (left.Total != right.Total)
        {
            return left.Total.CompareTo(right.Total);
        }

        var shared = Math.Min(left.Tiebreakers.Length, right.Tiebreakers.Length);
        for (var i = 0; i < shared; i++)
        {
            if (left.Tiebreakers[i] != right.Tiebreakers[i])
            {
                return left.Tiebreakers[i].CompareTo(right.Tiebreakers[i]);
            }
        }

        return left.Tiebreakers.Length.CompareTo(right.Tiebreakers.Length);
    }

    private void SetFlow(FlowState flow) => _state = _state with { Flow = flow };

    // ---- Events --------------------------------------------------------------------------

    public void Emit(string name) => Emit(name, EvalEnv.EmptyVars);

    private void Emit(string name, ImmutableSortedDictionary<string, Value> fields)
    {
        var e = new GameEvent(name, fields, SeenBy(name, fields));
        _events.Add(e);

        // Trigger matching happens here, against the state right after the change
        // (docs/engine-design/06-core-loop.md, "Emit and trigger matching"). Slice 7 adds it;
        // slice-3 fixtures declare no triggers, so no event has a candidate.
    }

    private ImmutableArray<PlayerId> SeenBy(string name, ImmutableSortedDictionary<string, Value> fields)
    {
        // Slice-3 fixtures have no entities, so every event is seen by every seat. Per-entity zone
        // visibility (SeatsThatSee) arrives with Views (slice 8).
        return _game.Seats;
    }

    private void EmitActionTaken(PlayerId player, string actionType) =>
        Emit("actionTaken", Fields(("player", PlayerValue(player)), ("action", TextValue(actionType))));

    private void EmitChoiceForced(PlayerId player, string pick) =>
        Emit("choiceForced", Fields(("player", PlayerValue(player)), ("pick", TextValue(pick))));

    private void EmitFizzle(string op, string reason) =>
        Emit("fizzled", Fields(("op", TextValue(op)), ("reason", TextValue(reason))));

    private void EmitCounterChanged(Holder holder, string counterId, int delta, int value)
    {
        var fields = ImmutableSortedDictionary.CreateBuilder<string, Value>(StringComparer.Ordinal);
        switch (holder)
        {
            case PlayerHolder p:
                fields["player"] = PlayerValue(p.Player);
                break;
            case EntityHolder e:
                fields["entity"] = new Value(ValueKind.Entities, 0, null, [e.Entity], null);
                break;
            // GameHolder: neither holder field, which means game scope.
        }

        fields["counter"] = CounterValue(counterId);
        fields["delta"] = NumberValue(delta);
        fields["value"] = NumberValue(value);
        Emit("counterChanged", fields.ToImmutable());
    }

    private static ImmutableSortedDictionary<string, Value> Fields(params (string Key, Value Value)[] pairs)
    {
        var fields = ImmutableSortedDictionary.CreateBuilder<string, Value>(StringComparer.Ordinal);
        foreach (var (key, value) in pairs)
        {
            fields[key] = value;
        }

        return fields.ToImmutable();
    }

    private static ImmutableSortedDictionary<string, Value> PlayerField(PlayerId player) => Fields(("player", PlayerValue(player)));

    private static ImmutableSortedDictionary<string, Value> PhaseField(string phase) => Fields(("phase", TextValue(phase)));

    private static Value PlayerValue(PlayerId player) => new(ValueKind.Player, 0, player.Value, ImmutableArray<EntityId>.Empty, null);

    private static Value TextValue(string text) => new(ValueKind.Text, 0, text, ImmutableArray<EntityId>.Empty, null);

    private static Value CounterValue(string counter) => new(ValueKind.Counter, 0, counter, ImmutableArray<EntityId>.Empty, null);

    private static Value NumberValue(int number) => new(ValueKind.Number, number, null, ImmutableArray<EntityId>.Empty, null);
}
