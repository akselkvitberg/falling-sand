using FallingSand.Core;

namespace FallingSand.Game;

/// <summary>Opens and closes the switches in a world.</summary>
public static class Switches
{
    /// <summary>
    /// Flips the whole switch, that is all switch cells connected to the one nearest to (x, y).
    /// Returns false if there is none within reach.
    /// </summary>
    public static bool Flip(ISimulation world, int x, int y, int reach)
    {
        var nearest = (X: -1, Y: -1);
        int best = int.MaxValue;
        for (int cy = Math.Max(0, y - reach); cy <= Math.Min(world.Height - 1, y + reach); cy++)
            for (int cx = Math.Max(0, x - reach); cx <= Math.Min(world.Width - 1, x + reach); cx++)
            {
                int distance = (cx - x) * (cx - x) + (cy - y) * (cy - y);
                if (distance >= best || world[cx, cy].Element != ElementId.Switch) continue;
                best = distance;
                nearest = (cx, cy);
            }
        if (best == int.MaxValue) return false;

        int from = world[nearest.X, nearest.Y].Shade;
        var open = new Stack<(int X, int Y)>([nearest]);
        while (open.TryPop(out var at))
        {
            if (at.X < 0 || at.X >= world.Width || at.Y < 0 || at.Y >= world.Height) continue;
            Cell cell = world[at.X, at.Y];
            if (cell.Element != ElementId.Switch || cell.Shade != from) continue;
            world[at.X, at.Y] = new Cell(ElementId.Switch, 1 - from, cell.Heat);
            open.Push((at.X + 1, at.Y));
            open.Push((at.X - 1, at.Y));
            open.Push((at.X, at.Y + 1));
            open.Push((at.X, at.Y - 1));
        }
        return true;
    }
}
