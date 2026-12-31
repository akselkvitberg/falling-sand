namespace FallingSand.Game;

/// <summary>How a stroke of the mouse turns into cells.</summary>
public enum Shape { Brush, Line, Frame, Block }

public static class Shapes
{
    /// <summary>All cells of a shape between two corners or ends that lie in the world, each of them once.</summary>
    /// <param name="radius">Half the thickness of the brush, lines and frames.</param>
    public static IEnumerable<(int X, int Y)> Cells(Shape shape, (int X, int Y) from, (int X, int Y) to, int radius, int width, int height)
    {
        if (radius == 0 && shape is (Shape.Brush or Shape.Line))
            return ThinLine(from, to).Where(c => c.X >= 0 && c.X < width && c.Y >= 0 && c.Y < height);

        int left = Math.Min(from.X, to.X), right = Math.Max(from.X, to.X), top = Math.Min(from.Y, to.Y), bottom = Math.Max(from.Y, to.Y);
        int margin = shape == Shape.Block ? 0 : radius;
        bool Contains(int x, int y) => shape switch
        {
            Shape.Block => true,
            Shape.Frame => x <= left + radius || x >= right - radius || y <= top + radius || y >= bottom - radius,
            _ => IsNear(x, y, from, to, radius),
        };
        return
            from y in Between(Math.Max(0, top - margin), Math.Min(height - 1, bottom + margin))
            from x in Between(Math.Max(0, left - margin), Math.Min(width - 1, right + margin))
            where Contains(x, y)
            select (x, y);
    }

    /// <summary>Makes a line horizontal, vertical or diagonal, whichever is closest, and other shapes square.</summary>
    public static (int X, int Y) Snap(Shape shape, (int X, int Y) from, (int X, int Y) to)
    {
        int dx = to.X - from.X, dy = to.Y - from.Y, size = Math.Max(Math.Abs(dx), Math.Abs(dy));
        if (shape is Shape.Brush or Shape.Line)
        {
            if (Math.Abs(dx) > 2 * Math.Abs(dy)) return (to.X, from.Y);
            if (Math.Abs(dy) > 2 * Math.Abs(dx)) return (from.X, to.Y);
        }
        return (from.X + (dx < 0 ? -size : size), from.Y + (dy < 0 ? -size : size));
    }

    private static IEnumerable<int> Between(int first, int last) => Enumerable.Range(first, Math.Max(0, last - first + 1));

    /// <summary>A line one cell wide. It never steps diagonally, because sparks and heat only pass between cells side by side.</summary>
    private static IEnumerable<(int X, int Y)> ThinLine((int X, int Y) from, (int X, int Y) to)
    {
        long stepsX = Math.Abs(to.X - from.X), stepsY = Math.Abs(to.Y - from.Y);
        int signX = Math.Sign(to.X - from.X), signY = Math.Sign(to.Y - from.Y);
        yield return from;
        for (int x = 0, y = 0; x < stepsX || y < stepsY;)
        {
            if ((1 + 2 * x) * stepsY < (1 + 2 * y) * stepsX) x++;
            else y++;
            yield return (from.X + x * signX, from.Y + y * signY);
        }
    }

    /// <summary>Whether a cell is at most the radius away from the line between two points.</summary>
    private static bool IsNear(int x, int y, (int X, int Y) from, (int X, int Y) to, int radius)
    {
        double dx = to.X - from.X, dy = to.Y - from.Y, lengthSquared = dx * dx + dy * dy;
        double along = lengthSquared == 0 ? 0 : Math.Clamp(((x - from.X) * dx + (y - from.Y) * dy) / lengthSquared, 0, 1);
        double awayX = x - from.X - along * dx, awayY = y - from.Y - along * dy;
        return awayX * awayX + awayY * awayY <= radius * radius + 1e-9;
    }
}
