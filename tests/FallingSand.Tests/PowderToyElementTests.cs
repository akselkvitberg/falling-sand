using FallingSand.Core;
using Xunit;

namespace FallingSand.Tests;

/// <summary>The elements that follow The Powder Toy.</summary>
public class PowderToyElementTests : WorldTests
{
    [Fact]
    public void A_clone_copies_the_first_thing_that_touches_it()
    {
        using var world = Create();
        Fill(world, ElementId.Clone, 60, 60, 4, 4);
        world.Step(200);
        Assert.Equal(16, Size * Size - Count(world, ElementId.Empty)); // Nothing to copy yet.
        Fill(world, ElementId.Water, 60, 59, 4, 1);
        world.Step(2000);
        Assert.True(Count(world, ElementId.Water) > 500);
        Assert.Contains(Find(world, ElementId.Clone), c => Clone.SourceOf(world[c.X, c.Y]) == ElementId.Water);
        Assert.Equal(16, Count(world, ElementId.Clone));
    }

    [Fact]
    public void Every_element_that_can_be_copied_is_remembered()
    {
        foreach (Material material in Materials.All.Where(m => Clone.CanCopy(m.Id)))
        {
            Assert.Equal(material.Id, Clone.SourceOf(Clone.Of(material.Id)));
            Assert.Equal(0, material.InitialHeat % Heat.UnitsPerDegree);
            using var world = new FallingSand.Readable.ReadableSimulation(16, 16);
            world[8, 8] = Clone.Of(material.Id);
            for (int i = 0; i < 400 && Count(world, ElementId.Empty) == 255; i++) world.Step();
            Assert.True(Count(world, ElementId.Empty) < 255, material.Name);
        }
    }

    [Fact]
    public void Clones_ignore_solids_until_told_otherwise()
    {
        using var world = Create();
        Fill(world, ElementId.Wall, 58, 58, 8, 8);
        Fill(world, ElementId.Clone, 60, 58, 4, 4);
        world.Step(500);
        Assert.All(Find(world, ElementId.Clone), c => Assert.Equal(ElementId.Empty, Clone.SourceOf(world[c.X, c.Y])));
    }

    [Fact]
    public void A_void_swallows_what_moves_and_leaves_solids_alone()
    {
        using var world = Create();
        Fill(world, ElementId.Void, 0, 120, Size, 8);
        Fill(world, ElementId.Wall, 0, 127, 10, 1);
        Fill(world, ElementId.Sand, 40, 40, 20, 20);
        Fill(world, ElementId.Water, 70, 40, 20, 20);
        world.Step(3000);
        Assert.Equal((0, 0, 10), (Count(world, ElementId.Sand), Count(world, ElementId.Water), Count(world, ElementId.Wall)));
    }

    [Theory]
    [InlineData(ElementId.PSilicon, ElementId.NSilicon, true)]
    [InlineData(ElementId.NSilicon, ElementId.PSilicon, false)]
    [InlineData(ElementId.Copper, ElementId.PSilicon, true)]
    [InlineData(ElementId.Copper, ElementId.NSilicon, true)]
    [InlineData(ElementId.Copper, ElementId.Insulator, false)]
    public void A_diode_lets_sparks_through_one_way(byte near, byte far, bool passes)
    {
        using var world = Create();
        Fill(world, ElementId.Battery, 20, 60, 2, 2);
        Fill(world, ElementId.Copper, 22, 60, 5, 2);
        Fill(world, near, 27, 60, 3, 2);
        Fill(world, far, 30, 60, 3, 2);
        Fill(world, ElementId.Copper, 33, 60, 5, 2);
        bool arrived = false;
        for (int i = 0; i < 200; i++)
        {
            world.Step();
            arrived |= world[37, 60].Vx > 0;
        }
        Assert.Equal(passes, arrived);
    }

    [Theory]
    [InlineData(ElementId.Insulator, false), InlineData(ElementId.Diamond, true)]
    public void Insulators_keep_heat_out_and_diamond_lets_it_through(byte element, bool passes)
    {
        using var world = Create();
        Fill(world, element, 40, 40, 20, 20);
        Fill(world, ElementId.Lava, 44, 44, 12, 12);
        Fill(world, element, 48, 48, 4, 4);
        world.Step(300);
        Assert.Equal(passes, world[49, 49].Heat > 0);
        Assert.Equal(passes, world[40, 50].Heat > 0);
    }

    [Fact]
    public void Coal_burns_longer_than_wood()
    {
        int Burnt(byte element)
        {
            using var world = Create();
            for (int y = 60; y < 70; y++)
                for (int x = 50; x < 70; x++) world[x, y] = new Cell(element, heat: Heat.FromCelsius(600));
            world.Step(200);
            return 200 - Count(world, element);
        }
        int coal = Burnt(ElementId.Coal), wood = Burnt(ElementId.Wood);
        Assert.InRange(coal, 10, wood / 2);
    }

    [Fact]
    public void Wax_melts_when_warm_and_hardens_again()
    {
        using var world = Create();
        for (int y = 118; y < 128; y++)
            for (int x = 40; x < 60; x++) world[x, y] = new Cell(ElementId.Wax, heat: Heat.FromCelsius(120));
        world.Step(50);
        Assert.Equal(200, Count(world, ElementId.MoltenWax));
        world.Step(6000);
        Assert.Equal(200, Count(world, ElementId.Wax));
    }

    [Fact]
    public void Liquid_nitrogen_freezes_water_and_is_gone()
    {
        using var world = Create();
        Fill(world, ElementId.Water, 0, 120, Size, 8);
        Fill(world, ElementId.LiquidNitrogen, 40, 90, 30, 20);
        int mostIce = 0;
        for (int i = 0; i < 60; i++)
        {
            world.Step(20);
            mostIce = Math.Max(mostIce, Count(world, ElementId.Ice));
        }
        Assert.True(mostIce > 30, $"{mostIce} ice");
        Assert.Equal(0, Count(world, ElementId.LiquidNitrogen));
    }

    [Fact]
    public void Thermite_needs_a_flame_and_burns_to_lava()
    {
        using var world = Create();
        Fill(world, ElementId.Titanium, 30, 120, 60, 8);
        Fill(world, ElementId.Thermite, 40, 110, 40, 10);
        world.Step(300);
        Assert.Equal(400, Count(world, ElementId.Thermite));
        Fill(world, ElementId.Fire, 40, 100, 40, 10);
        world.Step(600);
        Assert.True(Count(world, ElementId.Thermite) < 100);
        Assert.Equal(480, Count(world, ElementId.Titanium));
    }
}
