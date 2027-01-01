# Falling sand

A falling sand game in C# on .NET 11, with three interchangeable solvers:

| Solver | Project | Focus |
|---|---|---|
| Readable | `src/FallingSand.Readable` | Clear rules, easy to add elements to |
| CPU | `src/FallingSand.Fast` | AVX2, multithreading, sleeping chunks |
| GPU | `src/FallingSand.Fast.Gpu` | DirectX 12 compute shader, written in C# |

All three follow the same rules and produce **identical worlds, cell for cell**. The tests enforce this.

Sand, dust and stone pile up, water flows, freezes and boils, oil and wood burn, lava turns to stone in water. Metals conduct heat
and can be melted and cast, and glow when hot. Batteries send sparks through wires, which heat iron and set off TNT. Plants drink and grow, acid eats, iron rusts,
salt dissolves, sand melts to glass, cement and water set into concrete, gas burns in a flash, explosives blow craters and break walls, fans blow while they get sparks, clones make more of whatever touches them, and diodes let sparks through one way. Every cell has a temperature, and heat drives a simulated
wind that carries dust, steam and flames. Where the air pressure gets too high, windows and walls burst.

## Run

```powershell
dotnet run --project src/FallingSand.Game -c Release
```

The elements, tools and controls follow [The Powder Toy](https://github.com/The-Powder-Toy/The-Powder-Toy). Pick a group in the panel on the
right, and then click a tool with the left or the right mouse button to put it on that button. Point at anything for an explanation.

| | |
|---|---|
| Left, right button | use the tool on that button; at the start, sand and the eraser |
| Middle button, or Alt+click | pick up the element under the mouse |
| Shift+drag, Ctrl+drag | line, block; Alt makes them straight or square |
| Ctrl+Shift+click | fill everything connected |
| Shift or Ctrl while drawing freehand | ten times or a tenth of the strength, for heat, cool, mix and the air tools |
| Wheel, `[` `]` | brush size; Shift+wheel changes only the width, Ctrl+wheel only the height, Alt+`[` by one |
| Tab | round, square or triangular brush |
| Insert | replace: change nothing but the element on the other mouse button |
| E | search for a tool by name |
| X | flip switches |
| Space, F | pause, go on by one tick |
| 1 to 4 | view: elements, heat, wind, pressure |
| `=`, Ctrl+`=` | still the air, take all sparks away |
| Ctrl+Z, Ctrl+Y | undo, redo |
| Ctrl+S, Ctrl+O | save, open |
| Up, Down, R, C, N, F5, H | faster, slower, restart, clear, next scenario, next solver, hide the readout |

The signs `[`, `]` and `=` stand for the keys in those places on an American keyboard. Elements only go into empty space, so erase first or use replace. Draw an element on a clone to choose what it makes. What is under the mouse, how warm it
is and the air pressure there are shown in the top left corner. Undo takes the whole world back to just before your last change. You can also open a saved
world by dropping it on the window or starting the game with `--world <file>`. The wind is not saved: the air starts out still.

The world size and the zoom are chosen just below the scenario. Another size starts the scenario again, and Ctrl+Z brings the old world back.
Sizes that do not fit on the screen are not listed.

Changing the solver moves the running world over to it. Good starting points are the scenarios `volcano`, `foundry`, `demolition`, `circuit`, `workshop` and `fans` (in the last three, press X and click the red switch), and `machines`. Other settings:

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

Needs the .NET 11 SDK and a processor with AVX2. The GPU solver, the tests and the benchmarks also need Windows and a DirectX 12 GPU.
On Linux the game runs without the GPU solver, and the file dialogs use `zenity` or `kdialog`.

## Release

Pushing a version tag builds native programs for Windows and Linux (x64), which run without .NET, and publishes them as a GitHub release.
A tag with a suffix, such as `v1.0.0-beta.1`, becomes a prerelease.

```powershell
git tag v1.0.0
```

```powershell
git push origin v1.0.0
```

## Documents

1. [Engine choice](docs/01-engine-choice.md)
2. [Simulation rules](docs/02-simulation-rules.md)
3. [Performance design](docs/03-performance-design.md)
4. [Results](docs/04-results.md)

## Adding an element

In the readable solver an element is a set of numbers, and a reaction is a line of data:

```csharp
const byte lye = 60, soap = 61;

var elements = ElementSet.CreateDefault()
    .Add(new Material(lye, "Lye", Kind.Liquid) { Density = 1100, TerminalSpeed = 10, SlideSpeed = 5 })
    .Add(new Material(soap, "Soap", Kind.Powder) { Density = 1500, TerminalSpeed = 15, SlideSpeed = 2 })
    .Add(new Reaction(lye, ElementId.Oil,
        FirstBecomes: ElementId.Empty, SecondBecomes: soap, PercentChance: 20));

var world = new ReadableSimulation(640, 384, elements: elements);
```

Melting, boiling and burning are numbers too: see `Materials`. For new behaviour, subclass `Powder`, `Liquid`, `Gas` or `MovableElement`. To show new elements in the game, also
add their colours to `Palette`, a line in `Toolbox`, and pass the set in `Solvers.Create`.

The fast solvers know the elements listed in `Materials`, with room for 64 ids. Changing the numbers of an existing element there
works in all solvers, and so does adding one that is only numbers. New behaviour and reactions must be ported; the parity tests will tell you when the port is right.
