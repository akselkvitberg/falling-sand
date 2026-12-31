using FallingSand.Core;
using Xunit;

namespace FallingSand.Tests;

public class HeatTests : WorldTests
{
    private static double TotalHeat(ISimulation world)
    {
        var cells = new Cell[Size * Size];
        world.Save(cells);
        return cells.Sum(c => (double)c.Heat);
    }

    [Fact]
    public void Heat_spreads_through_a_solid_and_fades_to_ambient()
    {
        using var world = Create();
        Fill(world, ElementId.Wall, 0, 0, Size, Size);
        world[64, 64] = new Cell(ElementId.Wall, heat: Heat.Max);
        world.Step(200);
        Assert.True(world[64, 66].Heat > 0);
        Assert.Equal(0, world[64, 100].Heat);
        double early = TotalHeat(world);
        world.Step(4000);
        Assert.InRange(TotalHeat(world), 0, early / 2);
    }

    [Fact]
    public void Everything_reaches_ambient_temperature_exactly()
    {
        using var world = Create();
        Fill(world, ElementId.Sand, 0, 100, Size, 28);
        for (int x = 0; x < Size; x++) world[x, 99] = new Cell(ElementId.Sand, heat: (short)(x % 2 == 0 ? 900 : -900));
        world.Step(12000);
        Assert.Equal(0, TotalHeat(world));
    }

    [Fact]
    public void Cold_water_freezes_and_the_ice_melts_again()
    {
        using var world = Create();
        Fill(world, ElementId.Water, 0, 108, Size, 20);
        for (int x = 0; x < Size; x++)
            for (int y = 108; y < 118; y++) world[x, y] = new Cell(ElementId.Water, heat: Heat.FromCelsius(-60));
        world.Step(50);
        Assert.InRange(Count(world, ElementId.Ice), Size * 5, Size * 20);
        world.Step(12000);
        Assert.Equal(0, Count(world, ElementId.Ice));
        Assert.Equal(Size * 20, Count(world, ElementId.Water));
    }

    [Fact]
    public void Hot_water_boils_and_steam_rises_and_rains_back()
    {
        using var world = Create();
        Fill(world, ElementId.Water, 0, 118, Size, 10);
        for (int x = 0; x < Size; x++) world[x, 118] = new Cell(ElementId.Water, heat: Heat.FromCelsius(150));
        world.Step(8);
        Assert.InRange(Count(world, ElementId.Steam), Size / 4, Size);
        world.Step(150);
        Assert.True(Find(world, ElementId.Steam).Average(p => p.Y) < 90);
        world.Step(10000);
        Assert.Equal(Size * 10, Count(world, ElementId.Water));
    }

    [Fact]
    public void Lava_hardens_in_water_and_the_stone_sinks_faster_than_sand()
    {
        using var world = Create();
        Fill(world, ElementId.Water, 0, 60, Size, 68);
        Fill(world, ElementId.Lava, 50, 40, 16, 10);
        world.Step(200);
        Assert.True(Count(world, ElementId.Stone) > 100);
        Assert.True(Count(world, ElementId.Steam) > 20);

        double DepthOf(byte element)
        {
            using var pool = Create();
            Fill(pool, ElementId.Water, 0, 1, Size, Size - 1);
            for (int x = 0; x < Size; x += 4) pool[x, 0] = new Cell(element);
            pool.Step(80);
            return Find(pool, element).Average(p => p.Y);
        }
        double stone = DepthOf(ElementId.Stone), sand = DepthOf(ElementId.Sand), dust = DepthOf(ElementId.Dust);
        Assert.True(stone > sand * 1.8 && sand > dust * 1.5, $"stone {stone:F1}, sand {sand:F1}, dust {dust:F1}");
    }
}

public class FireTests : WorldTests
{
    [Fact]
    public void Fire_spreads_along_wood()
    {
        using var world = Create();
        Fill(world, ElementId.Wood, 60, 40, 6, 88);
        Fill(world, ElementId.Fire, 54, 110, 6, 18);
        world.Step(6000);
        Assert.InRange(Count(world, ElementId.Wood), 0, 6 * 88 / 3);
    }

    [Fact]
    public void Fire_burns_oil_but_not_sand_and_then_dies()
    {
        using var world = Create();
        Fill(world, ElementId.Sand, 0, 118, Size, 10);
        Fill(world, ElementId.Oil, 0, 112, Size, 6);
        Fill(world, ElementId.Fire, 0, 104, 30, 8);
        world.Step(6000);
        Assert.InRange(Count(world, ElementId.Oil), 0, Size * 6 / 2);
        Assert.Equal(0, Count(world, ElementId.Fire));
        Assert.Equal(Size * 10, Count(world, ElementId.Sand));
    }

    [Fact]
    public void Water_puts_out_burning_wood()
    {
        int WoodLeft(bool water)
        {
            using var world = Create();
            Fill(world, ElementId.Wood, 40, 100, 48, 8);
            for (int x = 40; x < 88; x++) world[x, 100] = new Cell(ElementId.Wood, heat: Heat.FromCelsius(500));
            if (water) Fill(world, ElementId.Water, 0, 60, Size, 40);
            world.Step(3000);
            return Count(world, ElementId.Wood);
        }
        int wet = WoodLeft(water: true), dry = WoodLeft(water: false);
        Assert.True(wet > dry + 100, $"wet {wet}, dry {dry}");
    }
}

public class AirTests : WorldTests
{
    [Fact]
    public void Dust_falls_much_slower_than_sand()
    {
        double DepthOf(byte element)
        {
            using var world = Create();
            for (int x = 0; x < Size; x += 8) world[x, 0] = new Cell(element);
            world.Step(60);
            return Find(world, element).Average(p => p.Y);
        }
        Assert.True(DepthOf(ElementId.Sand) > 4 * DepthOf(ElementId.Dust));
    }

    [Fact]
    public void Heat_makes_an_updraft_that_carries_dust()
    {
        double DustHeight(bool hot)
        {
            using var world = Create();
            for (int x = 48; x < 80; x++)
                for (int y = 124; y < 128; y++)
                    world[x, y] = new Cell(ElementId.Wall, heat: hot ? Heat.Max : (short)0);
            for (int i = 0; i < 40; i++)
            {
                for (int x = 48; x < 80; x++)
                    world[x, 124] = new Cell(ElementId.Wall, heat: hot ? Heat.Max : (short)0);
                world.Step(20);
            }
            for (int x = 52; x < 76; x += 3) world[x, 80] = new Cell(ElementId.Dust);
            world.Step(60);
            var wind = new Wind[Size / 4 * (Size / 4)];
            world.SaveWind(wind);
            Assert.Equal(hot, wind[20 * (Size / 4) + 16].Y < 0);
            return Find(world, ElementId.Dust).Average(p => p.Y);
        }
        double hot = DustHeight(hot: true), cold = DustHeight(hot: false);
        Assert.True(hot < 79 && cold > 82, $"hot {hot:F1}, cold {cold:F1}");
    }

    [Fact]
    public void Air_becomes_exactly_still_again_and_does_not_pass_walls()
    {
        using var world = Create();
        Fill(world, ElementId.Wall, 64, 0, 8, Size);
        Fill(world, ElementId.Fire, 20, 60, 20, 20);
        world.Step(40);
        var wind = new Wind[Size / 4 * (Size / 4)];
        world.SaveWind(wind);
        Assert.Contains(wind, w => w != default);
        for (int y = 0; y < Size / 4; y++)
            for (int x = 17; x < Size / 4; x++) Assert.Equal(default, wind[y * (Size / 4) + x]);

        world.Step(8000);
        world.SaveWind(wind);
        Assert.All(wind, w => Assert.Equal(default, w));
    }
}
