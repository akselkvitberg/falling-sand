using FallingSand.Core;
using Xunit;

namespace FallingSand.Tests;

public class SaltTests : WorldTests
{
    [Fact]
    public void Salt_dissolves_and_comes_back_when_the_brine_boils_dry()
    {
        using var world = Create();
        Fill(world, ElementId.Water, 0, 100, Size, 28);
        Fill(world, ElementId.Salt, 40, 60, 20, 20);
        world.Step(6000);
        int left = Count(world, ElementId.Salt); // A few grains can end up on the floor with nothing but brine above them.
        Assert.InRange(left, 0, 4);
        Assert.Equal(800 - 2 * left, Count(world, ElementId.Brine));

        var cells = new Cell[Size * Size];
        world.Save(cells);
        foreach (ref Cell cell in cells.AsSpan())
            if (cell.Element is ElementId.Brine or ElementId.Water) cell.Heat = Heat.FromCelsius(300);
        world.Load(cells);
        world.Step(20);
        Assert.InRange(Count(world, ElementId.Salt), 250, 420);
    }

    [Fact]
    public void Salt_melts_ice()
    {
        using var world = Create();
        Fill(world, ElementId.Ice, 0, 120, Size, 8);
        Fill(world, ElementId.Salt, 0, 110, Size, 6);
        world.Step(60);
        Assert.True(Count(world, ElementId.Brine) > Size);
    }
}

public class MetalTests : WorldTests
{
    [Fact]
    public void Metal_carries_heat_further_than_wall()
    {
        int Reach(byte element)
        {
            using var world = Create();
            Fill(world, element, 0, 60, Size, 6);
            for (int i = 0; i < 100; i++)
            {
                for (int y = 60; y < 66; y++) world[0, y] = new Cell(element, heat: Heat.FromCelsius(1000));
                world.Step(4);
            }
            return Enumerable.Range(0, Size).Count(x => world[x, 63].Heat > 10 * Heat.UnitsPerDegree);
        }
        int wall = Reach(ElementId.Wall), iron = Reach(ElementId.Iron), copper = Reach(ElementId.Copper);
        Assert.True(iron > 2 * wall && copper > iron, $"wall {wall}, iron {iron}, copper {copper}");
    }

    [Fact]
    public void Lead_melts_and_drops_turn_solid_only_after_landing()
    {
        using var world = Create();
        Fill(world, ElementId.Wall, 0, 124, Size, 4);
        for (int x = 40; x < 60; x++)
            for (int y = 20; y < 26; y++) world[x, y] = new Cell(ElementId.Lead, heat: Heat.FromCelsius(700));
        world.Step(40);
        Assert.Equal(0, Count(world, ElementId.Lead));
        world.Step(4000);
        Assert.Equal(120, Count(world, ElementId.Lead));
        Assert.True(Find(world, ElementId.Lead).Count(p => p.Y > 100) >= 115);
    }

    [Fact]
    public void Stone_floats_on_mercury()
    {
        using var world = Create();
        Fill(world, ElementId.Mercury, 0, 100, Size, 28);
        Fill(world, ElementId.Stone, 50, 60, 10, 10);
        world.Step(1500);
        Assert.All(Find(world, ElementId.Stone), p => Assert.True(p.Y < 101));
    }
}

public class ExplosionTests : WorldTests
{
    [Fact]
    public void Tnt_throws_sand_out_of_a_crater()
    {
        using var world = Create();
        Fill(world, ElementId.Sand, 0, 80, Size, 48);
        Fill(world, ElementId.Tnt, 58, 88, 12, 6);
        world.Step(200);
        int before = Find(world, ElementId.Sand).Min(p => p.Y);
        world[60, 90] = new Cell(ElementId.Tnt, heat: Heat.Max);
        world.Step(60);
        Assert.Equal(0, Count(world, ElementId.Tnt));
        Assert.True(Find(world, ElementId.Sand).Min(p => p.Y) < before - 15);
        Assert.Equal(Size * 48 - 72, Count(world, ElementId.Sand));
        world.Step(3000);
        Assert.Equal(0, Count(world, ElementId.Blast) + Count(world, ElementId.Fire));
    }

    [Theory]
    [InlineData(ElementId.Gunpowder), InlineData(ElementId.Tnt), InlineData(ElementId.Nitroglycerin)]
    public void Explosives_rest_quietly_until_heated(byte explosive)
    {
        using var world = Create();
        Fill(world, explosive, 40, 118, 40, 10);
        world.Step(1000);
        Assert.Equal(400, Count(world, explosive));
        foreach (var (x, y) in Find(world, explosive))
            if (y > 0 && world[x, y - 1].IsEmpty) world[x, y - 1] = Materials.NewCell(ElementId.Fire);
        world.Step(1500);
        Assert.InRange(Count(world, explosive), 0, 60);
    }

    [Fact]
    public void Nitroglycerin_explodes_when_dropped()
    {
        int Left(int height)
        {
            using var world = Create();
            Fill(world, ElementId.Nitroglycerin, 60, Size - height - 4, 4, 4);
            world.Step(400);
            return Count(world, ElementId.Nitroglycerin);
        }
        Assert.Equal(16, Left(height: 3));
        Assert.True(Left(height: 100) < 8);
    }

    [Fact]
    public void A_fuse_burns_steadily_from_end_to_end()
    {
        using var world = Create();
        Fill(world, ElementId.Fuse, 4, 60, 120, 3);
        Fill(world, ElementId.Fire, 0, 58, 4, 6);
        world.Step(150);
        Assert.InRange(Count(world, ElementId.Fuse), 60, 358);
        world.Step(6000);
        Assert.InRange(Count(world, ElementId.Fuse), 0, 30);
    }
}

public class BreakingTests : WorldTests
{
    /// <summary>A block of TNT goes off against the middle of a thick plate of something solid.</summary>
    private static ISimulation Bombard(byte solid)
    {
        var world = Create();
        Fill(world, solid, 0, 100, Size, 28);
        Fill(world, ElementId.Tnt, 50, 88, 28, 12);
        world[60, 90] = new Cell(ElementId.Tnt, heat: Heat.Max);
        world.Step(100);
        return world;
    }

    [Fact]
    public void Blasts_break_walls_into_rubble()
    {
        using var world = Bombard(ElementId.Wall);
        Assert.InRange(Count(world, ElementId.Rubble), 60, 1200);
        Assert.Equal(Size * 28, Count(world, ElementId.Wall) + Count(world, ElementId.Rubble));
        world.Step(1500);
        int left = Count(world, ElementId.Wall);
        world.Step(500);
        Assert.Equal(left, Count(world, ElementId.Wall));
    }

    [Fact]
    public void Wood_breaks_more_easily_than_wall()
    {
        using ISimulation wood = Bombard(ElementId.Wood), wall = Bombard(ElementId.Wall);
        Assert.True(Count(wood, ElementId.Wood) < Count(wall, ElementId.Wall));
        Assert.True(Count(wood, ElementId.Splinters) > 0);
    }

    [Fact]
    public void Iron_withstands_blasts()
    {
        using var world = Bombard(ElementId.Iron);
        Assert.Equal(Size * 28, Count(world, ElementId.Iron));
    }

    [Theory]
    [InlineData(ElementId.Rubble), InlineData(ElementId.Stone), InlineData(ElementId.Sand)]
    public void Falling_alone_breaks_nothing(byte element)
    {
        using var world = Create();
        Fill(world, ElementId.Wall, 0, 120, Size, 8);
        Fill(world, element, 40, 0, 40, 20);
        world.Step(1000);
        Assert.Equal(Size * 8, Count(world, ElementId.Wall));
    }

    [Fact]
    public void Rubble_stays_on_top_of_sand()
    {
        using var world = Create();
        Fill(world, ElementId.Sand, 0, 100, Size, 28);
        Fill(world, ElementId.Rubble, 50, 60, 20, 10);
        world.Step(1500);
        Assert.All(Find(world, ElementId.Rubble), p => Assert.True(p.Y < 102));
    }

    [Fact]
    public void Splinters_float()
    {
        using var world = Create();
        Fill(world, ElementId.Water, 0, 100, Size, 28);
        Fill(world, ElementId.Splinters, 50, 110, 10, 6);
        world.Step(1500);
        Assert.Equal(60, Count(world, ElementId.Splinters));
        Assert.All(Find(world, ElementId.Splinters), p => Assert.True(p.Y < 102));
    }

    [Fact]
    public void Splinters_burn()
    {
        using var world = Create();
        for (int x = 40; x < 80; x++)
            for (int y = 118; y < 128; y++) world[x, y] = new Cell(ElementId.Splinters, heat: Heat.FromCelsius(300));
        world.Step(2000);
        Assert.InRange(Count(world, ElementId.Splinters), 0, 20);
    }
}
