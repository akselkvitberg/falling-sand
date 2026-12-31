using System.Diagnostics;
using FallingSand.Core;

namespace FallingSand.Benchmarks;

/// <summary>One measured result. Rates are in grid cells per second, counting resting cells too.</summary>
public sealed record Measurement(string Solver, string Scenario, int Width, int Height, double TicksPerSecond)
{
    public double MillisecondsPerTick => 1000 / TicksPerSecond;
    public double MegaCellsPerSecond => TicksPerSecond * Width * Height / 1e6;
}

/// <summary>
/// Times a solver on an evolving world. A general micro-benchmark tool fits badly here, because each
/// iteration changes the state that the next one measures. Instead, every repetition restarts from
/// the same world and covers the same ticks, and the median repetition is reported.
/// </summary>
public static class Harness
{
    /// <summary>
    /// Laptops lower their clock speed after some seconds of full load, which can change results by a
    /// factor of four. A pause before each measurement lets the processor recover.
    /// </summary>
    private static readonly TimeSpan CoolDown = TimeSpan.FromSeconds(4);

    public static Measurement Run(
        Func<int, int, ISimulation> create, string scenario, int width, int height,
        int warmupTicks, int batch, double secondsPerRun, int repetitions = 5)
    {
        Cell[] start = Scenarios.Create(scenario, width, height);
        using ISimulation world = create(width, height);

        // Untimed runs. The JIT compiles a method again in the background after some calls, first to observe it
        // and then for good. It waits for a pause before each of these, and until then code runs up to ten times slower.
        var clock = new Stopwatch();
        int ticks = 0;
        for (int stage = 0; stage < 3; stage++)
        {
            world.Load(start);
            world.Step(warmupTicks);
            ticks = 0;
            clock.Restart();
            while (clock.Elapsed.TotalSeconds < secondsPerRun)
            {
                StepAndFinish(world, batch);
                ticks += batch;
            }
            Thread.Sleep(300);
        }

        Thread.Sleep(CoolDown);
        var rates = new double[repetitions];
        for (int i = 0; i < repetitions; i++)
        {
            world.Load(start);
            StepAndFinish(world, warmupTicks);
            clock.Restart();
            for (int done = 0; done < ticks; done += batch) world.Step(batch);
            Finish(world);
            rates[i] = ticks / clock.Elapsed.TotalSeconds;
        }
        Array.Sort(rates);
        return new Measurement(world.Name, scenario, width, height, rates[repetitions / 2]);
    }

    private static void StepAndFinish(ISimulation world, int ticks)
    {
        world.Step(ticks);
        Finish(world);
    }

    /// <summary>Reading a cell forces a GPU solver to complete its queued work.</summary>
    private static void Finish(ISimulation world) => _ = world[0, 0];
}
