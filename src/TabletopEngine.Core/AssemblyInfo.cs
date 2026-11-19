using System.Runtime.CompilerServices;

// The engine internals (CompiledGame, node numbering, the machine) are exercised directly by
// white-box tests alongside the public-surface Nim proof. docs/engine-design/07-build-order.md slice 3.
[assembly: InternalsVisibleTo("TabletopEngine.Core.Tests")]

// The testing library (Simulator, InvariantChecker, scenario runner) drives the engine through its
// public surface but also reads a few internals: the compiled game (node table/paths for coverage),
// the Evaluator (author invariants and scenario expectations) and the view projection (leak check),
// plus the node-count overloads of Machine.NewGame/Apply. docs/engine-design/07-build-order.md slice 9.
[assembly: InternalsVisibleTo("TabletopEngine.Testing")]
