using FallingSand.Core;
using FallingSand.Fast;
using FallingSand.Fast.Gpu;
using FallingSand.Game;
using FallingSand.Readable;

Options options;
try
{
    options = Options.Parse(args);
    if (options.Scenario != "empty" && !Scenarios.Names.Contains(options.Scenario))
        throw new ArgumentException($"Unknown scenario '{options.Scenario}'.");
    if (!Solvers.Names.Contains(options.Solver))
        throw new ArgumentException($"Unknown solver '{options.Solver}'.");
}
catch (ArgumentException e)
{
    Console.Error.WriteLine($"{e.Message}\n\n{Options.Help}");
    return 1;
}

if (options.SnapshotFolder is { } folder)
{
    using ISimulation world = Solvers.Create(options.Solver, options.Width, options.Height);
    world.Load(Scenarios.Create(options.Scenario, options.Width, options.Height));
    Snapshots.Write(world, options.View, options.Scenario, folder, [40, 160, 600, 2400]);
    return 0;
}

using (var game = new GameWindow(options)) game.Run();
return 0;

namespace FallingSand.Game
{
    public static class Solvers
    {
        public static readonly string[] Names = ["readable", "cpu", "gpu"];

        public static ISimulation Create(string name, int width, int height) => name switch
        {
            "readable" => new ReadableSimulation(width, height),
            "cpu" => new CpuSimulation(width, height),
            "gpu" => new GpuSimulation(width, height),
            _ => throw new ArgumentException($"Unknown solver '{name}'."),
        };
    }
}
