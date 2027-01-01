using FallingSand.Core;
using FallingSand.Fast;
using FallingSand.Fast.Gpu;
using FallingSand.Readable;
using Xunit;

namespace FallingSand.Tests;

public delegate ISimulation SolverFactory(int width, int height, uint seed);

/// <summary>
/// Runs the fast solvers next to the readable one and requires identical worlds, field by field.
/// There is one class per scenario because xUnit runs classes in parallel.
/// </summary>
public abstract class ScenarioParity(string scenario)
{
    [Theory]
    [InlineData(64, 64, 2)]
    [InlineData(64, 256, 5)]
    [InlineData(512, 64, 4)]
    [InlineData(192, 128, 1)]
    [InlineData(256, 192, 3)]
    [InlineData(320, 256, 4)]
    [InlineData(128, 192, 7)]
    public void Worlds_stay_identical(int width, int height, int ticksPerStep)
    {
        uint seed = (uint)(width * 31 + ticksPerStep);
        Cell[] start = Scenarios.Create(scenario, width, height, seed: ticksPerStep);
        using var expected = new ReadableSimulation(width, height, seed);
        using ISimulation cpu = Cpu.Create(width, height, seed);
        using ISimulation gpu = Gpu.Create(width, height, seed);
        expected.Load(start);
        cpu.Load(start);
        gpu.Load(start);

        for (int step = 0; step < 1200 / ticksPerStep; step++)
        {
            expected.Step(ticksPerStep);
            cpu.Step(ticksPerStep);
            gpu.Step(ticksPerStep);
            if (step < 20 || step % 25 == 0) AssertBoth();
        }
        AssertBoth();

        void AssertBoth()
        {
            Worlds.AssertSame(expected, cpu);
            Worlds.AssertSame(expected, gpu);
        }
    }
}

public abstract class EditingParity(SolverFactory create)
{
    private static readonly byte[] Elements = [.. Materials.All.Select(m => m.Id)];

    private static byte Any(Random random) => Elements[random.Next(Elements.Length)];

    /// <summary>Disturbs a world that has come to rest, which is where wrongly skipped chunks would show.</summary>
    [Fact]
    public void Edits_to_a_resting_world_stay_identical()
    {
        const int width = 512, height = 256;
        using var expected = new ReadableSimulation(width, height, 5);
        using ISimulation actual = create(width, height, 5);
        Cell[] start = Scenarios.Create("beach", width, height);
        expected.Load(start);
        actual.Load(start);
        var random = new Random(3);

        for (int round = 0; round < 25; round++)
        {
            int left = random.Next(width - 12), top = random.Next(height - 12);
            byte element = (byte)Any(random);
            for (int y = top; y < top + 12; y++)
                for (int x = left; x < left + 12; x++)
                    expected[x, y] = actual[x, y] = Materials.NewCell(element, x);
            int ticks = random.Next(1, 90);
            expected.Step(ticks);
            actual.Step(ticks);
            Worlds.AssertSame(expected, actual);
        }
    }

    /// <summary>
    /// A settled pillar can slide only in one of the four block offsets, and then only sometimes. The
    /// chunk looks quiet until that happens, so this fails if chunks are put to sleep too early.
    /// </summary>
    [Fact]
    public void Resting_pillars_still_collapse()
    {
        const int size = 128;
        for (uint seed = 1; seed <= 20; seed++)
        {
            using var expected = new ReadableSimulation(size, size, seed);
            using ISimulation actual = create(size, size, seed);
            for (int y = size - 3; y < size; y++)
                expected[90, y] = actual[90, y] = new Cell(ElementId.Sand) { Settled = true };

            for (int tick = 0; tick < 150; tick++)
            {
                expected.Step();
                actual.Step();
            }
            Worlds.AssertSame(expected, actual);
            Assert.True(expected[90, size - 3].IsEmpty);
        }
    }

    /// <summary>
    /// Slow reactions between cells that are all at rest, each alone in a chunk far from anything that moves.
    /// This fails if a solver puts them to sleep.
    /// </summary>
    [Fact]
    public void Slow_reactions_go_on_in_a_resting_world()
    {
        const int width = 1152, height = 64;
        using var expected = new ReadableSimulation(width, height, 9);
        using ISimulation actual = create(width, height, 9);
        (byte, byte)[] pairs =
        [
            (ElementId.Iron, ElementId.Water), (ElementId.Iron, ElementId.Brine), (ElementId.Salt, ElementId.Ice),
            (ElementId.Acid, ElementId.Wall), (ElementId.Plant, ElementId.Water), (ElementId.Plant, ElementId.Mud),
            (ElementId.WetConcrete, ElementId.WetConcrete), (ElementId.Clone, ElementId.Water), (ElementId.Void, ElementId.Stone),
        ];
        for (int i = 0; i < pairs.Length; i++)
        {
            // One cell on top of another in a shaft, so that nothing can slide.
            int x = 96 + i * 128;
            for (int y = 28; y < 32; y++)
            {
                byte element = y == 30 ? pairs[i].Item1 : y == 31 ? pairs[i].Item2 : ElementId.Wall;
                for (int dx = -1; dx <= 1; dx++)
                {
                    Cell cell = Materials.NewCell(dx == 0 && y > 29 ? element : ElementId.Wall);
                    cell.Heat = 0;
                    cell.Settled = Materials.Get(cell.Element).IsMovable;
                    expected[x + dx, y] = actual[x + dx, y] = cell;
                }
            }
            for (int dx = -1; dx <= 1; dx++) expected[x + dx, 32] = actual[x + dx, 32] = Materials.NewCell(ElementId.Wall);
        }
        for (int step = 0; step < 12; step++)
        {
            expected.Step(250);
            actual.Step(250);
            Worlds.AssertSame(expected, actual);
        }
    }

    /// <summary>Wind must die down the same way when whatever caused it is gone.</summary>
    [Fact]
    public void Wind_without_a_source_fades_identically()
    {
        const int size = 128;
        using var expected = new ReadableSimulation(size, size);
        using ISimulation actual = create(size, size, 1);
        for (int i = 0; i < 400; i++)
            expected[50 + i % 20, 50 + i / 20] = actual[50 + i % 20, 50 + i / 20] = Materials.NewCell(ElementId.Fire);
        expected.Step(16);
        actual.Step(16);
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
                expected[x, y] = actual[x, y] = default;

        var wind = new Wind[size * size / 16];
        actual.SaveWind(wind);
        Assert.Contains(wind, w => w != default);
        for (int step = 0; step < 150; step++)
        {
            expected.Step(4);
            actual.Step(4);
            Worlds.AssertSame(expected, actual);
        }
        actual.SaveWind(wind);
        Assert.DoesNotContain(wind, w => w != default);
    }

    /// <summary>
    /// Pushes the air around in a world at rest, hard enough to break things. Whatever breaks starts out asleep.
    /// </summary>
    [Fact]
    public void Pushing_the_air_stays_identical()
    {
        const int width = 512, height = 256;
        using var expected = new ReadableSimulation(width, height, 7);
        using ISimulation actual = create(width, height, 7);
        var random = new Random(11);
        byte[] solids = [ElementId.Wall, ElementId.Glass, ElementId.Concrete, ElementId.Wood, ElementId.FanUp];
        var start = new Cell[width * height];
        for (int i = 0; i < 60; i++)
        {
            int left = random.Next(width - 40), top = random.Next(height - 40), w = random.Next(2, 40), h = random.Next(2, 40);
            byte element = solids[random.Next(solids.Length)];
            for (int y = top; y < top + h; y++)
                for (int x = left; x < left + w; x++) start[y * width + x] = Materials.NewCell(element, x & 1);
        }
        expected.Load(start);
        actual.Load(start);
        for (int round = 0; round < 40; round++)
        {
            int x = random.Next(-2, width / 4), y = random.Next(-2, height / 4), pressure = random.Next(-9000, 9000);
            if (round % 8 == 0) x = y = -2; // Random places hardly ever touch the closed edges.
            AirPush[] pushes =
            [
                .. from dy in Enumerable.Range(0, 6) from dx in Enumerable.Range(0, 6)
                   select new AirPush(x + dx, y + dy, pressure, random.Next(-3000, 3000), random.Next(-3000, 3000)),
            ];
            expected.PushAir(pushes);
            actual.PushAir(pushes);
            int ticks = random.Next(1, 60);
            expected.Step(ticks);
            actual.Step(ticks);
            Worlds.AssertSame(expected, actual);
        }
        var end = new Cell[start.Length];
        actual.Save(end);
        Assert.Contains(end, c => c.Element == ElementId.Rubble);
        Assert.Contains(end, c => c.Element == ElementId.Sand);
    }

    /// <summary>Every element next to every other, at any temperature and speed: states that scenarios rarely reach.</summary>
    [Fact]
    public void Random_mixtures_stay_identical()
    {
        const int size = 128;
        for (int seed = 1; seed <= 12; seed++)
        {
            var random = new Random(seed);
            var start = new Cell[size * size];
            foreach (ref Cell cell in start.AsSpan())
            {
                byte element = (byte)Any(random);
                short heat = (short)(random.Next(3) == 0 ? 0 : random.Next(Heat.Min, Heat.Max + 1));
                cell = new Cell(element, random.Next(2), heat);
                if (Materials.Get(element).IsConductor) cell.Vx = (sbyte)random.Next(Charge.Full + 1);
                if (element == ElementId.Clone && random.Next(4) != 0)
                {
                    byte source = Any(random);
                    if (Clone.CanCopy(source)) cell = Clone.Of(source, heat);
                }
                if (element == ElementId.Plant) cell.Vx = (sbyte)random.Next(16);
                if (!Materials.Get(element).IsMovable) continue;
                cell.Vx = (sbyte)random.Next(-15, 16);
                cell.Vy = (sbyte)random.Next(-15, 16);
            }
            using var expected = new ReadableSimulation(size, size, (uint)seed);
            using ISimulation actual = create(size, size, (uint)seed);
            expected.Load(start);
            actual.Load(start);
            for (int step = 0; step < 60; step++)
            {
                int ticks = step < 30 ? 1 : 6;
                expected.Step(ticks);
                actual.Step(ticks);
                Worlds.AssertSame(expected, actual);
            }
        }
    }

    [Theory]
    [InlineData("storm"), InlineData("circuit"), InlineData("foundry")]
    public void Rendering_is_identical(string scenario)
    {
        const int size = 128;
        uint[] palette = Enumerable.Range(1, 2 * ElementId.Limit).Select(i => (uint)i * 0x01020304).ToArray();
        using var expected = new ReadableSimulation(size, size);
        using ISimulation actual = create(size, size, 1);
        expected.Load(Scenarios.Create(scenario, size, size));
        actual.Load(Scenarios.Create(scenario, size, size));
        expected.Step(100);
        actual.Step(100);
        var a = new uint[size * size];
        var b = new uint[size * size];
        expected.Render(a, palette);
        actual.Render(b, palette);
        Assert.Equal(a, b);
    }
}

public static class Worlds
{
    public static void AssertSame(ISimulation expected, ISimulation actual)
    {
        var a = new Cell[expected.Width * expected.Height];
        var b = new Cell[a.Length];
        expected.Save(a);
        actual.Save(b);
        int difference = a.AsSpan().CommonPrefixLength(b);
        if (difference < a.Length)
            Assert.Fail($"{actual.Name}, tick {expected.Tick}, ({difference % expected.Width}, {difference / expected.Width}): " +
                        $"expected {a[difference]} but was {b[difference]}");

        var windA = new Wind[a.Length / 16];
        var windB = new Wind[a.Length / 16];
        expected.SaveWind(windA);
        actual.SaveWind(windB);
        Assert.Equal(windA, windB);

        var pressureA = new short[windA.Length];
        var pressureB = new short[windA.Length];
        expected.SavePressure(pressureA);
        actual.SavePressure(pressureB);
        Assert.Equal(pressureA, pressureB);
    }
}

public static class Cpu
{
    public static ISimulation Create(int width, int height, uint seed) => new CpuSimulation(width, height, seed, threads: 6);
}

public static class Gpu
{
    public static ISimulation Create(int width, int height, uint seed) => new GpuSimulation(width, height, seed);
}

public class StormParity() : ScenarioParity("storm");
public class HourglassParity() : ScenarioParity("hourglass");
public class DamParity() : ScenarioParity("dam");
public class BeachParity() : ScenarioParity("beach");
public class VolcanoParity() : ScenarioParity("volcano");
public class ForestParity() : ScenarioParity("forest");
public class KettleParity() : ScenarioParity("kettle");
public class FoundryParity() : ScenarioParity("foundry");
public class SaltworksParity() : ScenarioParity("saltworks");
public class DemolitionParity() : ScenarioParity("demolition");
public class CircuitParity() : ScenarioParity("circuit");
public class GardenParity() : ScenarioParity("garden");
public class AcidParity() : ScenarioParity("acid");
public class WorkshopParity() : ScenarioParity("workshop");
public class FansParity() : ScenarioParity("fans");
public class MachinesParity() : ScenarioParity("machines");
public class CpuEditingParity() : EditingParity(Cpu.Create);
public class GpuEditingParity() : EditingParity(Gpu.Create);

public class PackedCellTests
{
    [Fact]
    public void Packing_round_trips()
    {
        foreach (byte element in Materials.All.Select(m => m.Id))
            for (int shade = 0; shade < 2; shade++)
                for (sbyte vx = -15; vx <= 15; vx++)
                    for (sbyte vy = -15; vy <= 15; vy++)
                    {
                        var cell = new Cell(element, shade, heat: (short)(vx * 1000)) { Vx = vx, Vy = vy, Settled = vx == 0 && vy == 0 };
                        Assert.Equal(cell, PackedCell.Unpack(PackedCell.Pack(cell), PackedCell.PackHeat(cell)));
                    }
    }
}
