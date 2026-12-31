using System.Runtime.Intrinsics.X86;
using ComputeSharp;
using FallingSand.Benchmarks;
using FallingSand.Core;
using FallingSand.Fast;
using FallingSand.Fast.Gpu;
using FallingSand.Readable;

// Usage: FallingSand.Benchmarks [seconds per run] [compare|threads|all] [largest world] [scenarios, separated by commas]
double seconds = args.Length > 0 ? double.Parse(args[0]) : 0.4;
string part = args.Length > 1 ? args[1] : "all";
int largest = args.Length > 2 ? int.Parse(args[2]) : 4096;
string[] scenarios = args.Length > 3 ? args[3].Split(",") : ["storm", "beach", "volcano", "forest"];

Console.WriteLine($".NET {Environment.Version}, {Environment.ProcessorCount} logical processors, " +
                  $"AVX2 {Avx2.IsSupported}, GPU {GraphicsDevice.GetDefault().Name}");

if (part is "all" or "compare")
{
    Console.WriteLine();
    Console.WriteLine("| World | Scenario | Solver | ms/tick | Mcells/s | Speed-up |");
    Console.WriteLine("|---|---|---|--:|--:|--:|");
    foreach (int size in new[] { 1024, 2048, 4096 }.Where(size => size <= largest))
        foreach (string scenario in scenarios)
        {
            // The readable solver needs over half a second per tick on the largest world.
            Measurement? baseline = size > 2048 ? null : Measure(ReadableSolver, scenario, size, batch: 1, repetitions: 3);
            if (baseline is not null) Print(baseline, baseline);
            Print(Measure((w, h) => new CpuSimulation(w, h, threads: 1), scenario, size) with { Solver = "CPU, 1 thread" }, baseline);
            Print(Measure((w, h) => new CpuSimulation(w, h), scenario, size), baseline);
            Print(Measure((w, h) => new GpuSimulation(w, h), scenario, size, batch: 64), baseline);
        }
}

if (part is "all" or "threads")
{
    Console.WriteLine();
    Console.WriteLine("| Threads (storm, 2048x2048) | ms/tick | Mcells/s |");
    Console.WriteLine("|---|--:|--:|");
    foreach (int threads in new[] { 1, 2, 4, 6, 8, 14, 20 }.Where(t => t <= Environment.ProcessorCount))
    {
        var m = Measure((w, h) => new CpuSimulation(w, h, threads: threads), "storm", 2048);
        Console.WriteLine($"| {threads} | {m.MillisecondsPerTick:F2} | {m.MegaCellsPerSecond:F0} |");
    }
}

static ISimulation ReadableSolver(int width, int height) => new ReadableSimulation(width, height);

Measurement Measure(Func<int, int, ISimulation> create, string scenario, int size, int batch = 8, int repetitions = 5) =>
    Harness.Run(create, scenario, size, size, warmupTicks: 8, batch, seconds, repetitions);

static void Print(Measurement m, Measurement? baseline)
{
    string speedUp = baseline is null ? "-" : $"{m.TicksPerSecond / baseline.TicksPerSecond:F1}x";
    Console.WriteLine($"| {m.Width}x{m.Height} | {m.Scenario} | {m.Solver} | {m.MillisecondsPerTick:F3} | {m.MegaCellsPerSecond:F0} | {speedUp} |");
}
