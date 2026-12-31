# Falling sand

A falling sand game in C# on .NET 11, with walls, sand and water, and three interchangeable solvers:

| Solver | Project | Focus |
|---|---|---|
| Readable | `src/FallingSand.Readable` | Clear rules, easy to add elements to |
| CPU | `src/FallingSand.Fast` | AVX2, multithreading, sleeping chunks |
| GPU | `src/FallingSand.Fast.Gpu` | DirectX 12 compute shader, written in C# |

All three follow the same rules and produce **identical worlds, cell for cell**. The tests enforce this.

## Run

```powershell
dotnet run --project src/FallingSand.Game -c Release
```

Press Tab in the game to move the running world to the next solver. Other settings:

```powershell
dotnet run --project src/FallingSand.Game -c Release -- --solver gpu --scenario storm --size 1920x1024 --scale 1
```

Tests, and benchmarks (a few minutes; close other programs first):

```powershell
dotnet run --project tests/FallingSand.Tests -c Release
```

```powershell
dotnet run --project src/FallingSand.Benchmarks -c Release
```

Needs Windows, the .NET 11 SDK, a processor with AVX2 and a DirectX 12 GPU.

## Documents

1. [Engine choice](docs/01-engine-choice.md)
2. [Simulation rules](docs/02-simulation-rules.md)
3. [Performance design](docs/03-performance-design.md)
4. [Results](docs/04-results.md)

## Adding an element

In the readable solver an element is an object, and a reaction is a line of data:

```csharp
const byte oil = 10, lava = 11;

var elements = ElementSet.CreateDefault()
    .Add(new Liquid(oil, "Oil", density: 800) { TerminalSpeed = 10, SlideSpeed = 3 })
    .Add(new Liquid(lava, "Lava", density: 1500) { TerminalSpeed = 6, SlideSpeed = 1 })
    .Add(new Reaction(lava, ElementId.Water,
        FirstBecomes: ElementId.Wall, SecondBecomes: ElementId.Empty, PercentChance: 50));

var world = new ReadableSimulation(640, 384, elements: elements);
```

For new behaviour, subclass `Powder`, `Liquid` or `MovableElement`. To show new elements in the game, also
add their colours to `Palette`, a key in `GameWindow`, and pass the set in `Solvers.Create`.

The fast solvers know only the four built-in elements. Try a new one in the readable solver first,
then port it; the parity tests will tell you when the port is right.
