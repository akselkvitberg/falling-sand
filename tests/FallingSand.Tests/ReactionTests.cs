using FallingSand.Core;
using Xunit;

namespace FallingSand.Tests;

public class ElectricityTests : WorldTests
{
    private static int Sparks(ISimulation world, int fromX, int toX) =>
        Enumerable.Range(fromX, toX - fromX).Count(x => Charge.IsLive(world[x, 60].Vx));

    [Fact]
    public void A_single_spark_runs_along_the_wire_once_and_is_gone()
    {
        using var world = Create();
        Fill(world, ElementId.Copper, 10, 60, 100, 1);
        world[10, 60] = new Cell(ElementId.Copper) { Vx = Charge.Full };
        world.Step(30);
        Assert.InRange(Sparks(world, 50, 110), 1, 12);
        Assert.Equal(0, Sparks(world, 10, 40));
        world.Step(60);
        Assert.Equal(0, Sparks(world, 10, 110));
    }

    [Theory]
    [InlineData(0, false), InlineData(1, true)]
    public void Only_a_closed_switch_lets_sparks_through(int shade, bool passes)
    {
        using var world = Create();
        Fill(world, ElementId.Battery, 6, 58, 4, 4);
        Fill(world, ElementId.Copper, 10, 60, 100, 1);
        for (int x = 50; x < 54; x++) world[x, 60] = new Cell(ElementId.Switch, shade);
        world.Step(100);
        Assert.True(Sparks(world, 10, 50) > 5);
        Assert.Equal(passes, Sparks(world, 54, 110) > 5);
    }

    [Fact]
    public void Sparks_set_off_tnt_but_do_not_leak_through_wall()
    {
        using var world = Create();
        Fill(world, ElementId.Battery, 6, 58, 4, 4);
        Fill(world, ElementId.Copper, 10, 60, 40, 1);
        Fill(world, ElementId.Tnt, 50, 58, 5, 5);
        Fill(world, ElementId.Copper, 10, 100, 40, 1);
        Fill(world, ElementId.Battery, 6, 98, 4, 4);
        Fill(world, ElementId.Wall, 50, 95, 1, 10);
        Fill(world, ElementId.Tnt, 51, 98, 5, 5);
        world.Step(150);
        Assert.True(world[52, 60].Element != ElementId.Tnt);
        Assert.Equal(25, Count(world, ElementId.Tnt));
    }

    [Fact]
    public void Iron_wire_glows_copper_stays_cool_and_lead_melts()
    {
        using var world = Create();
        byte[] metals = [ElementId.Iron, ElementId.Copper, ElementId.Lead];
        for (int i = 0; i < 3; i++)
        {
            Fill(world, ElementId.Battery, 6, 20 + i * 30, 4, 4);
            Fill(world, metals[i], 10, 22 + i * 30, 60, 2);
        }
        world.Step(2500);
        Assert.InRange(Heat.ToCelsius(world[40, 22].Heat), 450, 1300);
        Assert.InRange(Heat.ToCelsius(world[40, 52].Heat), 20, 150);
        Assert.True(Count(world, ElementId.Lead) < 100);
    }
}

public class PlantTests : WorldTests
{
    [Fact]
    public void Plants_grow_upward_if_they_have_water()
    {
        int Grown(bool watered)
        {
            using var world = Create();
            Fill(world, ElementId.Sand, 0, 110, Size, 18);
            if (watered) Fill(world, ElementId.Water, 40, 110, 40, 8);
            Fill(world, ElementId.Plant, 60, 104, 2, 10);
            world.Step(3000);
            if (watered) Assert.True(Find(world, ElementId.Plant).Min(p => p.Y) < 80);
            return Count(world, ElementId.Plant);
        }
        Assert.Equal(20, Grown(watered: false));
        Assert.InRange(Grown(watered: true), 300, 661); // Each cell of water is enough for two of plant.
    }

    [Fact]
    public void Plants_burn()
    {
        using var world = Create();
        for (int x = 40; x < 80; x++)
            for (int y = 100; y < 120; y++) world[x, y] = new Cell(ElementId.Plant, heat: y > 115 ? Heat.FromCelsius(400) : (short)0);
        world.Step(6000);
        Assert.InRange(Count(world, ElementId.Plant), 0, 80);
    }
}

public class CorrosionTests : WorldTests
{
    private static int Eaten(byte element)
    {
        using var world = Create();
        Fill(world, element, 0, 100, Size, 28);
        Fill(world, ElementId.Acid, 40, 80, 40, 10);
        world.Step(300);
        return Size * 28 - Count(world, element);
    }

    [Fact]
    public void Acid_eats_soft_things_faster_and_spares_switches()
    {
        int wood = Eaten(ElementId.Wood), wall = Eaten(ElementId.Wall);
        Assert.True(wood > 2 * wall && wall > 5, $"wood {wood}, wall {wall}");
        Assert.Equal(0, Eaten(ElementId.Switch));
    }

    [Fact]
    public void Acid_is_used_up()
    {
        using var world = Create();
        Fill(world, ElementId.Wood, 0, 60, Size, 68);
        Fill(world, ElementId.Acid, 60, 40, 5, 4);
        world.Step(8000);
        Assert.InRange(Count(world, ElementId.Acid), 0, 2);
        Assert.InRange(Size * 68 - Count(world, ElementId.Wood), 60, 350);
    }

    [Fact]
    public void Iron_rusts_in_water_and_faster_in_brine_but_not_in_air()
    {
        int Rusted(byte liquid)
        {
            using var world = Create();
            Fill(world, liquid, 0, 80, Size, 48);
            Fill(world, ElementId.Iron, 20, 118, 80, 10);
            world.Step(100); // Later, a layer of rust protects what is below.
            return Count(world, ElementId.Rust);
        }
        int water = Rusted(ElementId.Water), brine = Rusted(ElementId.Brine);
        Assert.True(brine > 4 * water && water > 5, $"water {water}, brine {brine}");
        Assert.Equal(0, Rusted(ElementId.Empty));
    }
}

public class ShadingTests
{
    private static readonly uint[] Black = new uint[2 * ElementId.Limit];

    private static uint ColorOf(byte element, int celsius, int charge = 0) =>
        Shading.ColorOf(new Cell(element, heat: Heat.FromCelsius(celsius)) { Vx = (sbyte)charge }, Black);

    [Fact]
    public void Hot_metal_glows_red_first_and_then_brighter()
    {
        Assert.Equal(0u, ColorOf(ElementId.Iron, 300));
        uint red = ColorOf(ElementId.Iron, 640), bright = ColorOf(ElementId.Iron, 1300);
        Assert.True((red & 255) > 50 && red >> 8 == 0);
        Assert.True((bright & 255) > (red & 255) && (bright >> 8 & 255) > 100);
        Assert.Equal(0u, ColorOf(ElementId.Water, 1300));
    }

    [Fact]
    public void Live_wires_flash()
    {
        Assert.Equal(Shading.Spark, ColorOf(ElementId.Copper, 20, Charge.Full));
        Assert.Equal(0u, ColorOf(ElementId.Copper, 20, Charge.Spent));
        Assert.Equal(0u, ColorOf(ElementId.Plant, 20, Charge.Full));
    }
}
