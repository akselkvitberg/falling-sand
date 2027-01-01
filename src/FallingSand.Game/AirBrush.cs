using FallingSand.Core;

namespace FallingSand.Game;

/// <summary>Turns a stroke of the mouse into pushes to the air.</summary>
public static class AirBrush
{
    /// <summary>Speed that the wind and cyclone tools add per frame, in the unit of the air simulation.</summary>
    private const double WindForce = 1500;

    /// <param name="cells">Grid cells under the brush.</param>
    /// <param name="direction">Where the wind tool pushes. Only the direction counts, not the length.</param>
    /// <param name="center">What the cyclone turns around, in grid cells.</param>
    public static AirPush[] Pushes(
        Tool tool, IEnumerable<(int X, int Y)> cells, (int X, int Y) direction, (int X, int Y) center = default, double strength = 1)
    {
        int pressure = (int)(tool.Pressure * strength);
        return
        [
            .. from at in cells.Select(c => (X: c.X / AirRules.CellSize, Y: c.Y / AirRules.CellSize)).Distinct()
               let speed = tool.MakesWind ? Force(direction.X, direction.Y, strength)
                   : tool.MakesCyclone ? Force(Middle(center.Y) - Middle(at.Y * AirRules.CellSize), Middle(at.X * AirRules.CellSize) - Middle(center.X), strength)
                   : default
               where pressure != 0 || speed != default
               select new AirPush(at.X, at.Y, pressure, speed.X, speed.Y),
        ];
    }

    /// <summary>The middle of the air cell that a grid cell is in, along one axis.</summary>
    private static int Middle(int cell) => cell / AirRules.CellSize * AirRules.CellSize + AirRules.CellSize / 2;

    private static (int X, int Y) Force(int x, int y, double strength)
    {
        double length = Math.Sqrt((double)x * x + (double)y * y), force = length > 0 ? WindForce * strength / length : 0;
        return ((int)(x * force), (int)(y * force));
    }
}
