# TabletopEngine

A generic, data-driven, **deterministic** engine for building and simulating tabletop games in
C#/.NET. Games are authored as JSON definitions (no engine code); the engine loads, validates,
runs and mass-fuzzes them. See [`docs/`](docs/README.md) for the full design and build spec.

The engine is **frozen** — its behavior, op vocabulary and public surface are stable. It is meant
to be consumed as a library by a separate game repository.

## Packages

Three library projects are published as NuGet packages. A game repo references whichever it needs;
dependencies pull the lower layers in automatically.

| Package | What it gives you | Key public types | Depends on |
| --- | --- | --- | --- |
| `TabletopEngine.Definitions` | Definition records, effect vocabulary, op catalogue, JSON read/write, static validation. The data-only layer an editor can use on its own. | `DefinitionJson`, `GameDefinition` | — |
| `TabletopEngine.Core` | Immutable state, the state machine, op handlers, event bus, cost pipeline, legality, views, deterministic PCG-32 RNG, JSON. | `GameEngine`, `GameJson` | `TabletopEngine.Definitions` |
| `TabletopEngine.Testing` | Parallel simulator, random/scripted agents, invariant checker, replayer, scenario runner, balance lab. For fuzzing and balancing a game's meta. | `Simulator`, `BalanceLab` | `TabletopEngine.Core` |

Referencing `TabletopEngine.Testing` transitively brings in `Core` and `Definitions`, so a repo that
fuzzes or balances its game only needs the one reference (though referencing all three explicitly is
fine and common). A repo that only loads and plays games can reference `TabletopEngine.Core` alone.

## Consuming this library

Target framework is **net10.0**. There are two supported ways to consume the engine.

### Option A — git submodule with project references

Vendor the engine source into your game repo and reference the projects directly. Best while you
want to step into engine source, or track engine `main` closely.

```bash
# from your game repo
git submodule add https://github.com/cwalk-13/TabletopEngine.git external/TabletopEngine
git submodule update --init --recursive
```

Then reference the projects from your game's `.csproj`:

```xml
<ItemGroup>
  <ProjectReference Include="external/TabletopEngine/src/TabletopEngine.Testing/TabletopEngine.Testing.csproj" />
  <ProjectReference Include="external/TabletopEngine/src/TabletopEngine.Core/TabletopEngine.Core.csproj" />
  <ProjectReference Include="external/TabletopEngine/src/TabletopEngine.Definitions/TabletopEngine.Definitions.csproj" />
</ItemGroup>
```

Pin to a released engine version with `git -C external/TabletopEngine checkout v1.0.0`, and bump the
submodule when you want a newer engine.

### Option B — NuGet package references

Reference the published packages. Best for a clean separation where the engine is a versioned
dependency you upgrade deliberately.

```xml
<ItemGroup>
  <PackageReference Include="TabletopEngine.Testing" Version="1.0.0" />
  <!-- Core and Definitions come in transitively; add them explicitly only if you reference them directly: -->
  <PackageReference Include="TabletopEngine.Core" Version="1.0.0" />
  <PackageReference Include="TabletopEngine.Definitions" Version="1.0.0" />
</ItemGroup>
```

The packages are not yet on nuget.org. Build them locally (see below) and point your repo at the
output folder with a `nuget.config`:

```xml
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <add key="tabletopengine-local" value="/path/to/TabletopEngine/artifacts" />
  </packageSources>
</configuration>
```

### Minimal usage

```csharp
using System.Collections.Immutable;
using TabletopEngine.Core;
using TabletopEngine.Definitions;
using TabletopEngine.Testing;

// Read + statically validate a data-only definition folder.
GameDefinition def = DefinitionJson.ReadDefinitionFolder("games/my-game", out ValidationReport report);
if (!report.IsValid) { /* inspect report.Diagnostics */ }

// Compile into an engine, then drive the public game loop.
GameEngine engine = GameEngine.Load(def).Engine!;
GameState state = engine.NewGame(new GameSetup(Seed: 42, ImmutableSortedDictionary<string, string>.Empty));
ImmutableArray<GameAction> legal = engine.LegalActions(state);
ApplyResult applied = engine.Apply(state, legal[0]);

// Mass-fuzz the meta for correctness-invariant violations.
FuzzReport fuzz = Simulator.Fuzz(engine, games: 10_000, seed: 1);
// fuzz.FailureReasons is empty on a healthy game.
```

## Building and packing

Requires the .NET 10 SDK. From the repo root:

```bash
dotnet build --configuration Release
dotnet test  --configuration Release
dotnet pack  --configuration Release
```

`dotnet pack` writes `.nupkg` (and symbol `.snupkg`) files for the three library projects to
`artifacts/` (gitignored). Package metadata and the shared version live in
[`Directory.Build.props`](Directory.Build.props); only `Definitions`, `Core` and `Testing` are
packable (`IsPackable`), while the CLI, MCP server and test projects are not.

## License

[MIT](LICENSE)
