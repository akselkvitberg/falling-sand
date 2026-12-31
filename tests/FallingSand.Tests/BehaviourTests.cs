using FallingSand.Core;
using FallingSand.Readable;
using Xunit;

namespace FallingSand.Tests;

/// <summary>Helpers for checking that the rules behave as intended, using the readable solver.</summary>
public abstract class WorldTests
{
    protected const int Size = 128;

    protected static ReadableSimulation Create(uint seed = 1, ElementSet? elements = null) => new(Size, Size, seed, elements);

    protected static void Fill(ISimulation world, byte element, int left, int top, int width, int height)
    {
        for (int y = top; y < top + height; y++)
            for (int x = left; x < left + width; x++)
                world[x, y] = new Cell(element);
    }

    protected static List<(int X, int Y)> Find(ISimulation world, byte element)
    {
        var found = new List<(int, int)>();
        for (int y = 0; y < world.Height; y++)
            for (int x = 0; x < world.Width; x++)
                if (world[x, y].Element == element) found.Add((x, y));
        return found;
    }

    protected static int[] ColumnHeights(ISimulation world, byte element) =>
        Enumerable.Range(0, world.Width)
            .Select(x => Enumerable.Range(0, world.Height).Count(y => world[x, y].Element == element))
            .ToArray();
}

public class MatterTests : WorldTests
{
    [Theory]
    [InlineData("storm"), InlineData("hourglass"), InlineData("dam"), InlineData("beach")]
    public void Matter_is_conserved(string scenario)
    {
        using var world = Create();
        world.Load(Scenarios.Create(scenario, Size, Size));
        int[] Count() => new[] { ElementId.Water, ElementId.Sand, ElementId.Wall }.Select(e => Find(world, e).Count).ToArray();

        int[] before = Count();
        world.Step(1000);

        Assert.Equal(before, Count());
    }

    [Fact]
    public void Settled_cells_never_have_velocity()
    {
        using var world = Create();
        world.Load(Scenarios.Create("storm", Size, Size));
        var cells = new Cell[Size * Size];
        for (int i = 0; i < 300; i++)
        {
            world.Step();
            world.Save(cells);
            Assert.DoesNotContain(cells, c => c.Settled && (c.Vx != 0 || c.Vy != 0));
        }
    }
}

public class SandTests : WorldTests
{
    [Fact]
    public void Falling_sand_accelerates()
    {
        using var world = Create();
        Fill(world, ElementId.Sand, 0, 0, Size, 1);
        double AverageY() => Find(world, ElementId.Sand).Average(p => p.Y);

        world.Step(20);
        double early = AverageY();
        world.Step(20);
        double late = AverageY() - early;

        Assert.True(late > early * 1.8, $"first 20 ticks: {early:F1} cells, next 20: {late:F1}");
    }

    [Fact]
    public void Sideways_velocity_carries_through_a_fall()
    {
        using var world = Create();
        for (int y = 0; y < 20; y += 2)
            world[10, y] = new Cell(ElementId.Sand) { Vx = 12 };
        world.Step(40);

        Assert.True(Find(world, ElementId.Sand).Average(p => p.X) > 30);
    }

    [Fact]
    public void Sand_sinks_through_water_and_slower_than_through_air()
    {
        double DepthAfter(int ticks, bool water)
        {
            using var world = Create();
            if (water) Fill(world, ElementId.Water, 0, 1, Size, Size - 1);
            for (int x = 0; x < Size; x += 4) world[x, 0] = new Cell(ElementId.Sand);
            world.Step(ticks);
            return Find(world, ElementId.Sand).Average(p => p.Y);
        }

        double air = DepthAfter(60, water: false);
        double wet = DepthAfter(60, water: true);
        Assert.InRange(wet, 2, air / 2);
        Assert.True(DepthAfter(2000, water: true) > Size - 4);
    }

    [Fact]
    public void Poured_sand_rests_at_a_natural_angle_and_comes_to_rest()
    {
        using var world = Create();
        for (int i = 0; i < 1500; i++)
        {
            if (i % 2 == 0) world[Size / 2 + i / 2 % 3 - 1, 0] = new Cell(ElementId.Sand);
            world.Step();
        }
        world.Step(6000);

        int[] heights = ColumnHeights(world, ElementId.Sand);
        int peak = heights.Max();
        int baseWidth = heights.Count(h => h > 0);
        double angle = Math.Atan2(peak, baseWidth / 2.0) * 180 / Math.PI;
        Assert.InRange(angle, 20, 46);
        Assert.All(Enumerable.Range(1, Size - 1), x => Assert.InRange(Math.Abs(heights[x] - heights[x - 1]), 0, 1));
        Assert.All(Find(world, ElementId.Sand), p => Assert.True(world[p.X, p.Y].Settled));
    }
}

public class WaterTests : WorldTests
{
    [Fact]
    public void Water_levels_out_and_comes_to_rest()
    {
        using var world = Create();
        Fill(world, ElementId.Water, 0, 28, 30, 100);
        world.Step(8000);

        int[] heights = ColumnHeights(world, ElementId.Water);
        Assert.InRange(heights.Max() - heights.Min(), 0, 3);
        Assert.All(Find(world, ElementId.Water), p => Assert.True(world[p.X, p.Y].Settled));
    }

    [Fact]
    public void Water_under_pressure_jets_out_of_a_hole()
    {
        using var world = Create();
        Fill(world, ElementId.Wall, 40, 40, 1, Size - 40);
        Fill(world, ElementId.Water, 0, 60, 40, Size - 60);
        world[40, 100] = default;
        world.Step(60);

        Assert.True(Find(world, ElementId.Water).Max(p => p.X) > 46);
    }
}

public class BiasTests : WorldTests
{
    [Fact]
    public void There_is_no_sideways_bias()
    {
        double sand = 0, water = 0;
        const int runs = 40;
        for (uint seed = 1; seed <= runs; seed++)
        {
            foreach (byte element in new[] { ElementId.Sand, ElementId.Water })
            {
                using var world = Create(seed);
                Fill(world, element, Size / 2 - 5, 60, 10, 40);
                world.Step(150);
                double drift = Find(world, element).Average(p => p.X) - (Size - 1) / 2.0;
                if (element == ElementId.Sand) sand += drift / runs; else water += drift / runs;
            }
        }
        Assert.InRange(sand, -0.5, 0.5);
        Assert.InRange(water, -1.5, 1.5);
    }
}

public class ExtensionTests : WorldTests
{
    [Fact]
    public void New_elements_and_reactions_need_no_solver_changes()
    {
        const byte oil = 10, lava = 11;
        var elements = ElementSet.CreateDefault()
            .Add(new Liquid(oil, "Oil", density: 800) { TerminalSpeed = 10, SlideSpeed = 3 })
            .Add(new Liquid(lava, "Lava", density: 1500) { TerminalSpeed = 6, SlideSpeed = 1 })
            .Add(new Reaction(lava, ElementId.Water, FirstBecomes: ElementId.Wall, SecondBecomes: ElementId.Empty, PercentChance: 50));

        using var floating = Create(elements: elements);
        Fill(floating, ElementId.Water, 0, 60, Size, 20);
        Fill(floating, oil, 0, 80, Size, 20);
        floating.Step(3000);
        Assert.True(Find(floating, oil).Average(p => p.Y) < Find(floating, ElementId.Water).Average(p => p.Y) - 10);

        using var reacting = Create(elements: elements);
        Fill(reacting, ElementId.Water, 0, 100, Size, 28);
        Fill(reacting, lava, 40, 60, 20, 10);
        reacting.Step(1000);
        Assert.NotEmpty(Find(reacting, ElementId.Wall));
        Assert.True(Find(reacting, lava).Count < 200);
    }
}
