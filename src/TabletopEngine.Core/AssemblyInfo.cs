using System.Runtime.CompilerServices;

// The engine internals (CompiledGame, node numbering, the machine) are exercised directly by
// white-box tests alongside the public-surface Nim proof. docs/engine-design/07-build-order.md slice 3.
[assembly: InternalsVisibleTo("TabletopEngine.Core.Tests")]
