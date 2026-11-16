# Build order

What to implement first, as vertical slices, and the test that proves each one.

## Slices

Thirteen slices. Each ends with something that runs and a test that proves it. A slice is not done until its proof is green in CI.

| # | Slice | What it adds | Proved by |
| --- | --- | --- | --- |
| 0 | Skeleton | The solution, four projects, three test projects, CI. Nullable on, warnings as errors. A banned-API list for the engine projects: `Random`, `Guid.NewGuid`, `DateTime.Now`, `Dictionary`, `HashSet`. | `dotnet build` and `dotnet test` pass. A planted `new Random()` in `TabletopEngine`.Core fails the build. |
| 1 | Ids, RNG, state, canonical JSON | Id types and converters, `Value`, PCG-32, every runtime record, `GameJson` for state. | RNG golden vector for seed 42. A hand-built state with frames round-trips byte for byte. A reflection test finds no mutable collection or settable property in the state graph. |
| 2 | Definition model, loader, static validation | Every definition, vocabulary and argument record; the custom converters; `OpCatalog`; folder loading and merging; `Validate`; `HashDefinition`; schema export. | The Nim fixture and every JSON example in this spec parse and round-trip. A corpus of broken definitions, one per diagnostic code, each yields exactly that code at the right path. |
| 3 | Flow, legality, legal actions, `Apply` on counters | `CompiledGame` and node numbering; expression and condition evaluation; the machine with `seq`, `if`, `let`, `gain`, `lose`, `set`, `transfer`, `chooseNumber`; `Advance`, `EndGame`, `NewGame`, `CheckLegal`, `LegalActions`, the log, `Replay`. | 1,000 random games of Nim finish. Every enumerated action applies; sampled illegal actions are rejected and return the same state object. Every record replays to identical bytes. |
| 4 | Entities, zones, the other change ops | Selectors and entity expressions; `move`, `attach`, `shuffle`, `refill`, `reveal`, `roll`, `emit`; components and setup; `forEach` in fixed order, `repeat` with `times`, `call`, `invoke`; the fizzle rules. | One scenario test per op. Two more fixture games, Pig (dice) and High Card (a deck and two hidden hands), each run 1,000 random games with the conservation invariants on. |
| 5 | Choices in full | `chooseEntity`, `chooseCounter`, `chooseBranch`; the pick loop; forced picks; both forms of `may`; `repeat` with `max`; `forEach` in chooser order; unwinding; free-action interrupts. | A scenario test for every row of the unwind table. A save-at-every-decision test: in 200 random games, serialize and reload at each decision, and the final bytes still match. The no-dead-end invariant holds. |
| 6 | Costs | `Cost`, `Price`, cost modifiers, the solver, `pay` planning and commit, `canPay`. | Table tests for reduce, substitute, replace, groups and give-ups. A property test over random costs and modifier sets: whenever `canPay` is true every path through the plan commits, and whenever it is false `pay` fails and changes nothing. |
| 7 | Triggers | `Emit` and matching, the queue, candidate order, `settle`, game rules, re-entrancy, limits and faults. | An order test: rule first, then the active player's, then the other's, oldest first. A deliberately looping fixture returns `Faulted` with the input state reference-equal. A invoking B invoking A is blocked. |
| 8 | Views | `View`, `ViewEvents`, log redaction, `Inspect`, `Describe`. | A leak test over fuzz runs of High Card: no view and no redacted event contains the id of a hidden entity. |
| 9 | Testing library and CLI | `Simulator`, the random agent, `InvariantChecker`, `Replayer`, the scenario runner, node coverage; CLI commands `validate`, `simulate`, `replay`, `play`. | `simulate games/pig --games 10000` runs clean. A planted invariant violation yields a failing record, and that record replays to the same failure. |
| 10 | Everdell Duo definition | The files in the Everdell Duo definition tab, completed as the missing data arrives. One scenario per card, Farm, River tile and Event tile. | `Validate` returns no errors, `expect` checks included. Every scenario passes. Coverage shows each card's nodes reached. |
| 11 | Everdell fuzz and golden master | Nothing new in the engine. | 10,000 random games pass every invariant. Mean game time is reported against the 10 ms goal. One recorded competitive game passes its checkpoints and final-state hash. |
| 12 | Anti-drift gate | A second full game, as definition files only. | See the next section. |

The engine is feature-complete at the end of slice 9. Slices 10 to 12 should change only `games/` and test projects. If one of them needs an engine change, it must be a general change to the vocabulary with its own op-level test, and it is logged in `docs/vocabulary-changes.md` with the card or rule that forced it.

Each slice's test project also carries the earlier slices' tests, so a later slice cannot quietly break determinism or serialization.

## Anti-drift criterion

**A second, different game must be authorable as pure definition files with zero engine-code changes.** This is an acceptance criterion for the implementation phase, equal in weight to "Everdell Duo plays end to end". It exists because this is software for building games, and one worked example cannot show that.

What "zero engine-code changes" means in practice:

- The change set that adds the second game touches only `games/<id>/` and its test project. A CI check fails if it touches `src/`.
- It runs on the engine exactly as built at the end of slice 11.

Where it is proven:

| When | What | What it proves |
| --- | --- | --- |
| Slices 3 to 5 | Three small fixture games (Nim, Pig, High Card), written before any Everdell file exists | The engine runs games that share nothing with Everdell: no workers, no costs, dice, a different end condition. This is the early warning. |
| Every build, from slice 0 | A source scan: no file under `src/` may contain an identifier from any game's definition, such as `twig`, `berry`, `meadow`, `critter` or `hare` | Nothing game-specific enters engine code by name. |
| Slice 12, the gate | A full second game, written after Everdell Duo is complete and the engine is frozen | The vocabulary that Everdell shaped is general, not Everdell-shaped. |

**The gate game.** I propose Crazy Eights for three seats. It stresses what Everdell does not: three players; a hand as the whole game; legality that comes from matching a card's props against the top of a pile; a wild card that sets a suit; reshuffling the discard pile into the deck; and ending the moment a hand is empty, not after a fixed number of turns.

**If the gate fails.** A game that cannot be written without touching `src/` is a result, not a blocker. The gap is recorded and fixed as a general op, argument or expression with its own op-level test, never as a special case. Then the gate runs again with a third game. The criterion is met when one game goes through clean.

Two things the gate is likely to press on, so they are no surprise: `$opponent` is meaningless at three seats, so that definition must name players explicitly; and "the suit currently called" has to be modelled as an entity or a counter, since props are fixed.

## Still ambiguous

Nothing here blocks slices 0 to 9. The data blocks slice 10. The rulings change only definition files, not engine code.

### Data I could not read

1. Cost and printed points for 72 cards.
2. Which cards carry the star icon.
3. 28 of the 32 Event tiles: name, set, points, requirement.
4. River tiles: how many of each kind, and what each plain tile gives.
5. A check of the sixth Event space reward and of the inferred card colours.

### Everdell Duo rulings

Each has the default I wrote into the definition. Tell me the ones to flip.

| # | Question | Default in the definition |
| --- | --- | --- |
| 1 | Do Gazette and Stargazer score for their own play? | Yes. Only Shopkeeper's text excludes itself. |
| 2 | Does Ranger's move count as placing a worker, for the Destination owner's point and for Clocktower? | No. |
| 3 | Are the "play a card for N fewer" effects (Inn, Locomotive, Storyteller, Teacher, Cemetery, Postal Pigeon, River tiles) star abilities? | No. They combine with one star card. |
| 4 | Do Dungeon and Trail Guide apply to a card played from the discard pile or from Postal Pigeon's two drawn cards? | No. Their text says hand or Meadow. |
| 5 | Bank: do point tokens sitting on Bridge, Clocktower or Courthouse count? | No. Only the player's own tokens. |
| 6 | King: does Journey count as an achieved Event? | Yes. |
| 7 | The deck runs out. | A draw from an empty deck does nothing. |
| 8 | Can you discard for a resource after your main action? | No. The turn ends when the main action resolves. |
| 9 | "Each activation effect is optional." | Pure gains are mandatory. Anything with a cost is optional. Hired Hoof may take fewer than three. |
| 10 | Are cards tucked under Dungeon and Trail Guide face up? | Yes. |

### Design calls I proceeded on

You answered the four requests at the end of the design. You did not comment on the eight design calls above them, so this spec assumes my recommendations: one pick per action, queued triggers with a fixed order, one flat `Entity`, game-declared events, system effects for automatic steps, the log inside state, stateless views, and automatic turn end. They are cheapest to change before slice 3.

### Calls this spec introduced

| # | Call | Why it is worth a look |
| --- | --- | --- |
| 1 | A fail stops the sequence but does not roll back changes already made in it. | Authors must write "choices first, then changes". A rollback would be safer for authors and costlier to implement. |
| 2 | A trigger's `where` and `if` are tested when the event is emitted, not when the trigger resolves. | It is simpler and deterministic. A trigger can then resolve after its condition has stopped being true. |
| 3 | Interchangeable entities collapse into one legal action. | It shortens option lists. It also means two identical cards in hand show as one choice. |
| 4 | `setup.steps` may not contain a choice. | Setup has nobody to ask. A game with a draft or a mulligan would put it in the first phase's `onEnter`. |
| 5 | The gate game is Crazy Eights for three seats. | Any game you would rather use is fine, as long as it differs from Everdell in player count, end condition and core loop. |
| 6 | The speed goal is reported, not enforced. | `FuzzOptions.FailAboveMeanGameMs` turns it into a gate if you want one later. |
