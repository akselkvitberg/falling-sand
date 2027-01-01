using FallingSand.Core;

namespace FallingSand.Game;

/// <summary>Turns a stroke of the mouse into pushes to the air.</summary>
public static class AirBrush
{
    /// <summary>Speed that the wind tool adds per frame, in the unit of the air simulation.</summary>
    private const double WindForce = 1500;

    /// <param name="cells">Grid cells under the brush.</param>
    /// <param name="direction">Where the wind tool pushes. Only the direction counts, not the length.</param>
    public static AirPush[] Pushes(Tool tool, IEnumerable<(int X, int Y)> cells, (int X, int Y) direction)
    {
        double length = Math.Sqrt((double)direction.X * direction.X + (double)direction.Y * direction.Y);
        double force = tool.MakesWind && length > 0 ? WindForce / length : 0;
        int speedX = (int)(direction.X * force), speedY = (int)(direction.Y * force);
        if (tool.Pressure == 0 && speedX == 0 && speedY == 0) return [];
        return
        [
            .. from at in cells.Select(c => (X: c.X / AirRules.CellSize, Y: c.Y / AirRules.CellSize)).Distinct()
               select new AirPush(at.X, at.Y, tool.Pressure, speedX, speedY),
        ];
    }
}
