# 1. Engine choice

**Decision: Raylib-cs 8.1 for window, input and drawing. ComputeSharp 3.2 for GPU compute. The solvers reference neither engine.**

A falling sand game needs very little from an engine: a window, the mouse, and one texture that is
replaced every frame. Nearly all the time goes to the simulation, so the question that matters is
*what does the engine let the C# code do?*

| Option | Runtime for our C# | GPU compute from C# | Verdict |
|---|---|---|---|
| **Raylib-cs 8.1** | Any. It is a library, so we run on .NET 11 | Paired with ComputeSharp | **Chosen**: no scene graph, `Main` stays ours |
| Godot 4.8 | Hosted; requires .NET 10. No confirmed .NET 11 support found | Yes, GLSL through `RenderingDevice` | Best choice for a full game with UI and levels; here it is mostly unused weight |
| Unity 6 | Mono/IL2CPP; the CoreCLR move is still in progress | Yes, HLSL | Burst is strong, but it is a C# subset, not the .NET toolbox |
| MonoGame 3.8 | Any | Not evaluated in depth | Close second; more setup for the same single texture |
| Stride 4.4 | Library-style, tied to its own .NET version | Yes | A 3D engine; far more than we need |
| Silk.NET 2.23 | Any | Yes, raw bindings | Most control, but we would hand-write what Raylib gives us |

ComputeSharp compiles C# structs to DirectX 12 compute shaders at build time, so the GPU solver is
C# too. The cost is that it is **Windows only**. It sits in its own project so that the rest does not
inherit that limit.

Raylib draws with OpenGL and ComputeSharp computes with DirectX 12, so a displayed GPU frame makes a
round trip through system memory. That is one copy per *frame*, not per simulation tick.

Versions were read from NuGet on 2026-12-31. Background:
[Godot C# docs](https://docs.godotengine.org/en/4.8/tutorials/scripting/c_sharp/c_sharp_basics.html),
[Godot compute shaders](https://docs.godotengine.org/en/4.8/tutorials/shaders/compute_shaders.html),
[Unity CoreCLR status](https://discussions.unity.com/t/coreclr-scripting-and-serialization-update-june-2026/1723299),
[ComputeSharp](https://www.nuget.org/packages/ComputeSharp),
[Raylib-cs](https://www.nuget.org/packages/Raylib-cs).
