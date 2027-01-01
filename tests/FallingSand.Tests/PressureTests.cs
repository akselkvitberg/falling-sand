using FallingSand.Core;
using FallingSand.Readable;
using Xunit;

namespace FallingSand.Tests;

public class PressureTests : WorldTests
{
    private const int AirSize = Size / AirRules.CellSize;

    private static Wind WindAt(ISimulation world, int x, int y)
    {
        var wind = new Wind[AirSize * AirSize];
        world.SaveWind(wind);
        return wind[y / 4 * AirSize + x / 4];
    }

    private static int PressureAt(ISimulation world, int x, int y)
    {
        var pressure = new short[AirSize * AirSize];
        world.SavePressure(pressure);
        return pressure[y / 4 * AirSize + x / 4] / AirRules.PressureUnit;
    }

    [Theory]
    [InlineData(ElementId.FanRight, 1, 0), InlineData(ElementId.FanLeft, -1, 0), InlineData(ElementId.FanUp, 0, -1), InlineData(ElementId.FanDown, 0, 1)]
    public void A_fan_blows_its_own_way_as_long_as_it_has_power(byte fan, int x, int y)
    {
        using var world = Create();
        Fill(world, fan, 60, 60, 8, 8);
        world.Step(200);
        Assert.Equal(default, WindAt(world, 64 + 8 * x, 64 + 8 * y));
        world[59, 60] = new Cell(ElementId.Battery);
        world.Step(200);
        Wind wind = WindAt(world, 64 + 8 * x, 64 + 8 * y);
        Assert.True(wind.X * x + wind.Y * y >= 5, $"{wind}");
        world[59, 60] = default;
        world.Step(8000);
        Assert.Equal(default, WindAt(world, 64 + 8 * x, 64 + 8 * y));
    }

    [Fact]
    public void A_fan_keeps_dust_in_the_air()
    {
        double Height(bool power)
        {
            using var world = Create();
            Fill(world, ElementId.Wall, 50, 60, 4, 68);
            Fill(world, ElementId.Wall, 74, 60, 4, 68);
            Fill(world, ElementId.FanUp, 54, 118, 20, 8);
            if (power) Fill(world, ElementId.Battery, 54, 126, 20, 2);
            Fill(world, ElementId.Dust, 58, 100, 12, 4);
            world.Step(1000);
            return Find(world, ElementId.Dust).Average(p => p.Y);
        }
        double on = Height(power: true), off = Height(power: false);
        Assert.True(off > 110 && on < off - 15, $"on {on:F0}, off {off:F0}");
    }

    private static ReadableSimulation Room(byte shell)
    {
        ReadableSimulation world = Create();
        Fill(world, shell, 40, 40, 40, 40);
        Fill(world, ElementId.Empty, 44, 44, 32, 32);
        return world;
    }

    private static void Press(ISimulation world, int pressure, int steps)
    {
        for (int i = 0; i < steps; i++)
        {
            world.PushAir([.. from y in Enumerable.Range(11, 8) from x in Enumerable.Range(11, 8) select new AirPush(x, y, pressure, 0, 0)]);
            world.Step(4);
        }
    }

    [Theory]
    [InlineData(ElementId.Glass, ElementId.Sand), InlineData(ElementId.Wall, ElementId.Rubble), InlineData(ElementId.Concrete, ElementId.Rubble)]
    public void Too_much_pressure_bursts_a_closed_room(byte shell, byte pieces)
    {
        using var world = Room(shell);
        Press(world, 2000, 60);
        Assert.True(Count(world, pieces) > 50);
        Assert.Contains(Find(world, pieces), p => p.X < 36 || p.X > 84);
    }

    [Fact]
    public void Glass_breaks_long_before_wall()
    {
        using ReadableSimulation glass = Room(ElementId.Glass), wall = Room(ElementId.Wall);
        Press(glass, 120, 200);
        Press(wall, 120, 200);
        Assert.InRange(PressureAt(wall, 60, 60), 35, 85);
        Assert.Equal(0, Count(wall, ElementId.Rubble));
        Assert.True(Count(glass, ElementId.Sand) > 20);
    }

    [Fact]
    public void Suction_breaks_glass_inwards()
    {
        using var world = Room(ElementId.Glass);
        Press(world, -2000, 10);
        Assert.Contains(Find(world, ElementId.Sand), p => p.X is >= 46 and < 74);
    }

    [Fact]
    public void Equal_pressure_on_both_sides_breaks_nothing()
    {
        using var world = Create();
        Fill(world, ElementId.Glass, 60, 0, 4, Size); // One air cell thick.
        for (int i = 0; i < 50; i++)
        {
            world.PushAir([.. from y in Enumerable.Range(0, AirSize) from x in Enumerable.Range(0, AirSize) select new AirPush(x, y, 300, 0, 0)]);
            world.Step(4);
        }
        Assert.True(PressureAt(world, 30, 60) > 40);
        Assert.Equal(4 * Size, Count(world, ElementId.Glass));
    }

    [Fact]
    public void Gas_that_burns_in_a_closed_room_blows_it_open()
    {
        using var world = Room(ElementId.Wall);
        Fill(world, ElementId.Gas, 44, 44, 32, 32);
        Fill(world, ElementId.Fire, 55, 55, 6, 6);
        world.Step(600);
        Assert.True(Count(world, ElementId.Rubble) > 30);
    }
}
