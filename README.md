# Falling sand

A falling sand game in C# on .NET 11, with three interchangeable solvers:

| Solver | Project | Focus |
|---|---|---|
| Readable | `src/FallingSand.Readable` | Clear rules, easy to add elements to |
| CPU | `src/FallingSand.Fast` | AVX2, multithreading, sleeping chunks |
| GPU | `src/FallingSand.Fast.Gpu` | DirectX 12 compute shader, written in C# |

All three follow the same rules and produce **identical worlds, cell for cell**. The tests enforce this.

Sand, dust and stone pile up, water flows, freezes and boils, oil and wood burn, lava turns to stone in water. Every cell has a
temperature, and heat drives a simulated wind that carries dust, steam and flames.

## Run

```powershell
dotnet run --project src/FallingSand.Game -c Release
```

| Key | |
|---|---|
| Left / right mouse, wheel | paint / erase, brush size |
| 1-9, 0, F | sand, water, wall, stone, dust, wood, oil, lava, ice, steam, fire |
| Q, W | heat or cool what is there |
| V | show elements, heat or wind |
| Tab | move the running world to the next solver |
| N, R, C | next scenario, restart, clear |
| Space, `.`, Up / Down | pause, single step, speed |

Good starting points are the scenarios `volcano`, `forest` and `kettle`. Other settings:

```powershell
dotnet run --project src/FallingSand.Game -c Release -- --solver gpu --scenario volcano --size 1920x1024 --scale 1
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

In the readable solver an element is a set of numbers, and a reaction is a line of data:

```csharp
const byte acid = 40, salt = 41;

var elements = ElementSet.CreateDefault()
    .Add(new Material(acid, "Acid", Kind.Liquid) { Density = 1100, TerminalSpeed = 10, SlideSpeed = 5 })
    .Add(new Material(salt, "Salt", Kind.Powder) { Density = 1500, TerminalSpeed = 15, SlideSpeed = 2 })
    .Add(new Reaction(acid, ElementId.Wall,
        FirstBecomes: ElementId.Empty, SecondBecomes: ElementId.Empty, PercentChance: 20));

var world = new ReadableSimulation(640, 384, elements: elements);
```

Melting, boiling and burning are numbers too: see `Materials`. For new behaviour, subclass `Powder`, `Liquid`, `Gas` or `MovableElement`. To show new elements in the game, also
add their colours to `Palette`, a key in `GameWindow`, and pass the set in `Solvers.Create`.

The fast solvers know the elements listed in `Materials`, with ids below 15. An element that needs only new numbers can be added
there and works in all solvers. New behaviour and reactions must be ported; the parity tests will tell you when the port is right.
