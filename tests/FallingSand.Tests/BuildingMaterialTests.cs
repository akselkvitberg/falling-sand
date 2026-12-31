using FallingSand.Core;
using Xunit;

namespace FallingSand.Tests;

public class BuildingMaterialTests : WorldTests
{
    [Fact]
    public void Hot_sand_melts_to_glass_and_keeps_its_amount()
    {
        using var world = Create();
        Fill(world, ElementId.Wall, 40, 90, 30, 20);
        for (int y = 95; y < 105; y++)
            for (int x = 45; x < 65; x++) world[x, y] = new Cell(ElementId.Sand, heat: Heat.Max);
        world.Step(100);
        Assert.True(Count(world, ElementId.MoltenGlass) > 150);
        world.Step(6000);
        Assert.Equal(0, Count(world, ElementId.MoltenGlass));
        Assert.True(Count(world, ElementId.Glass) > 150);
        Assert.Equal(200, Count(world, ElementId.Glass) + Count(world, ElementId.Sand));
    }

    [Fact]
    public void Fire_does_not_melt_sand()
    {
        using var world = Create();
        Fill(world, ElementId.Sand, 40, 118, 40, 10);
        Fill(world, ElementId.Wood, 40, 98, 40, 20);
        Fill(world, ElementId.Fire, 40, 90, 40, 8);
        world.Step(3000);
        Assert.True(Count(world, ElementId.Wood) < 400);
        Assert.Equal(400, Count(world, ElementId.Sand));
    }

    [Fact]
    public void Dust_and_water_make_mud_that_dries_to_dust_in_the_heat()
    {
        using var world = Create();
        Fill(world, ElementId.Water, 0, 118, Size, 10);
        Fill(world, ElementId.Dust, 0, 108, Size, 10);
        world.Step(1000);
        int mud = Count(world, ElementId.Mud);
        Assert.True(mud > 200);
        Assert.Equal(10 * Size, Count(world, ElementId.Water) + mud / 2);
        Assert.Equal(10 * Size, Count(world, ElementId.Dust) + mud / 2);

        using var oven = Create();
        for (int x = 40; x < 60; x++) oven[x, 127] = new Cell(ElementId.Mud, heat: Heat.FromCelsius(400));
        oven.Step(300);
        Assert.Equal(0, Count(oven, ElementId.Mud));
        Assert.InRange(Count(oven, ElementId.Dust) + Count(oven, ElementId.Mud), 1, 19);
    }

    [Fact]
    public void Plants_drink_from_mud_and_leave_dust()
    {
        using var world = Create();
        Fill(world, ElementId.Mud, 0, 118, Size, 10);
        Fill(world, ElementId.Plant, 60, 112, 2, 6);
        world.Step(3000);
        int plants = Count(world, ElementId.Plant), dust = Count(world, ElementId.Dust);
        Assert.True(plants > 12 && dust > 0, $"{plants} plants, {dust} dust");
    }

    [Fact]
    public void Cement_and_water_flow_as_wet_concrete_and_then_set()
    {
        using var world = Create();
        Fill(world, ElementId.Water, 0, 118, Size, 10);
        Fill(world, ElementId.Cement, 40, 60, 40, 20);
        world.Step(400);
        Assert.True(Count(world, ElementId.WetConcrete) > 300);
        world.Step(12000);
        int wet = Count(world, ElementId.WetConcrete), hard = Count(world, ElementId.Concrete);
        Assert.True(hard > 10 * wet, $"{wet} wet, {hard} hard");
        Assert.Equal(800 + 10 * Size, Count(world, ElementId.Water) + Count(world, ElementId.Cement) + wet + hard);
    }

    [Fact]
    public void Cement_stays_a_powder_while_it_is_dry()
    {
        using var world = Create();
        Fill(world, ElementId.Cement, 40, 60, 20, 20);
        world.Step(3000);
        Assert.Equal(400, Count(world, ElementId.Cement));
    }

    [Theory]
    [InlineData(ElementId.Glass, ElementId.Sand), InlineData(ElementId.Concrete, ElementId.Rubble)]
    public void Blasts_break_it(byte solid, byte pieces)
    {
        using var world = Create();
        Fill(world, ElementId.Tnt, 50, 100, 12, 12);
        Fill(world, solid, 70, 90, 4, 38);
        world[55, 105] = new Cell(ElementId.Tnt, heat: Heat.Max);
        world.Step(300);
        Assert.True(Count(world, solid) < 4 * 38);
        Assert.True(Count(world, pieces) > 0);
    }

    [Fact]
    public void Gas_spreads_without_burning_until_it_is_lit()
    {
        using var world = Create();
        Fill(world, ElementId.Gas, 40, 60, 40, 40);
        world.Step(500);
        Assert.Equal(1600, Count(world, ElementId.Gas));
        Assert.Contains(Find(world, ElementId.Gas), p => p.Y < 5);

        using var room = Create();
        Fill(room, ElementId.Wall, 38, 58, 44, 44);
        Fill(room, ElementId.Gas, 40, 60, 40, 40);
        for (int y = 78; y < 83; y++)
            for (int x = 58; x < 63; x++) room[x, y] = new Cell(ElementId.Fire, heat: Materials.FlameHeat);
        var left = new List<int>();
        for (int i = 0; i < 6; i++)
        {
            room.Step(50);
            left.Add(Count(room, ElementId.Gas));
        }
        Assert.True(left[^1] < 100, string.Join(", ", left));
    }

    [Fact]
    public void Acid_leaves_glass_alone_but_eats_concrete()
    {
        int Left(byte solid)
        {
            using var world = Create();
            Fill(world, solid, 0, 118, Size, 10);
            Fill(world, ElementId.Acid, 0, 108, Size, 10);
            world.Step(1500);
            return Count(world, solid);
        }
        Assert.Equal(10 * Size, Left(ElementId.Glass));
        Assert.InRange(Left(ElementId.Concrete), 1, 10 * Size - 50);
    }
}
