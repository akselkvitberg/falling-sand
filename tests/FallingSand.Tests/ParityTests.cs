using FallingSand.Core;
using FallingSand.Fast;
using FallingSand.Readable;
using Xunit;

namespace FallingSand.Tests;

public delegate ISimulation SolverFactory(int width, int height, uint seed);

/// <summary>
/// Runs a fast solver next to the readable one and requires identical worlds, field by field.
/// There is one class per scenario because xUnit runs classes in parallel.
/// </summary>
public abstract class ScenarioParity(SolverFactory create, string scenario)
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
        using ISimulation actual = create(width, height, seed);
        expected.Load(start);
        actual.Load(start);

        for (int step = 0; step < 1200 / ticksPerStep; step++)
        {
            expected.Step(ticksPerStep);
            actual.Step(ticksPerStep);
            if (step < 20 || step % 25 == 0) Worlds.AssertSame(expected, actual);
        }
        Worlds.AssertSame(expected, actual);
    }
}

public abstract class EditingParity(SolverFactory create)
{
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
            byte element = (byte)random.Next(4);
            for (int y = top; y < top + 12; y++)
                for (int x = left; x < left + 12; x++)
                    expected[x, y] = actual[x, y] = new Cell(element, x);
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
    [Fact]
    public void Rendering_is_identical()
    {
        const int size = 128;
        uint[] palette = Enumerable.Range(1, 16).Select(i => (uint)i * 0x01020304).ToArray();
        using var expected = new ReadableSimulation(size, size);
        using ISimulation actual = create(size, size, 1);
        expected.Load(Scenarios.Create("storm", size, size));
        actual.Load(Scenarios.Create("storm", size, size));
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
            Assert.Fail($"Tick {expected.Tick}, ({difference % expected.Width}, {difference / expected.Width}): " +
                        $"expected {a[difference]} but was {b[difference]}");
    }
}

public static class Cpu
{
    public static ISimulation Create(int width, int height, uint seed) => new CpuSimulation(width, height, seed, threads: 6);
}

public class CpuStormTests() : ScenarioParity(Cpu.Create, "storm");
public class CpuHourglassTests() : ScenarioParity(Cpu.Create, "hourglass");
public class CpuDamTests() : ScenarioParity(Cpu.Create, "dam");
public class CpuBeachTests() : ScenarioParity(Cpu.Create, "beach");
public class CpuEditingTests() : EditingParity(Cpu.Create);

public class PackedCellTests
{
    [Fact]
    public void Packing_round_trips()
    {
        for (byte element = 0; element < 4; element++)
            for (int shade = 0; shade < 4; shade++)
                for (sbyte vx = -15; vx <= 15; vx++)
                    for (sbyte vy = -15; vy <= 15; vy++)
                    {
                        var cell = new Cell(element, shade) { Vx = vx, Vy = vy, Settled = vx == vy };
                        Assert.Equal(cell, PackedCell.Unpack(PackedCell.Pack(cell)));
                    }
    }
}
