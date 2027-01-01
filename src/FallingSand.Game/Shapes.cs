namespace FallingSand.Game;

/// <summary>How a stroke of the mouse turns into cells.</summary>
public enum Shape { Brush, Line, Frame, Block, Fill }

public enum BrushKind { Circle, Square, Triangle }

/// <summary>What the mouse draws with. The radii do not count the cell in the middle.</summary>
public readonly record struct Brush(BrushKind Kind, int RadiusX, int RadiusY)
{
    public const int MaxRadius = 100;

    /// <summary>A round brush.</summary>
    public static implicit operator Brush(int radius) => new(BrushKind.Circle, radius, radius);

    public Brush Grow(int x, int y) =>
        this with { RadiusX = Math.Clamp(RadiusX + x, 0, MaxRadius), RadiusY = Math.Clamp(RadiusY + y, 0, MaxRadius) };

    /// <summary>How far the brush reaches to either side, <paramref name="dy"/> rows below its middle.</summary>
    public int HalfWidth(int dy)
    {
        if (RadiusY == 0 || Kind == BrushKind.Square) return RadiusX;
        double down = (double)dy / RadiusY;
        return (int)(RadiusX * (Kind == BrushKind.Circle ? Math.Sqrt(1 - down * down) : (1 + down) / 2) + 1e-9);
    }
}

public static class Shapes
{
    /// <summary>All cells of a shape between two corners or ends that lie in the world, each of them once.</summary>
    /// <param name="brush">Half the thickness of strokes, lines and frames.</param>
    public static IEnumerable<(int X, int Y)> Cells(Shape shape, (int X, int Y) from, (int X, int Y) to, Brush brush, int width, int height)
    {
        if (shape is Shape.Brush or Shape.Line) return Stroke(from, to, brush, width, height);

        int left = Math.Min(from.X, to.X), right = Math.Max(from.X, to.X), top = Math.Min(from.Y, to.Y), bottom = Math.Max(from.Y, to.Y);
        int marginX = shape == Shape.Block ? 0 : brush.RadiusX, marginY = shape == Shape.Block ? 0 : brush.RadiusY;
        return
            from y in Between(Math.Max(0, top - marginY), Math.Min(height - 1, bottom + marginY))
            from x in Between(Math.Max(0, left - marginX), Math.Min(width - 1, right + marginX))
            where shape == Shape.Block || x <= left + marginX || x >= right - marginX || y <= top + marginY || y >= bottom - marginY
            select (x, y);
    }

    /// <summary>All cells connected to a place side by side for which the same thing holds as there, such as being of the same element.</summary>
    public static List<(int X, int Y)> Connected((int X, int Y) start, int width, int height, Func<int, int, bool> belongs)
    {
        var found = new List<(int X, int Y)>();
        var seen = new bool[width * height];
        var open = new Stack<(int X, int Y)>([start]);
        while (open.TryPop(out var at))
        {
            if (at.X < 0 || at.X >= width || at.Y < 0 || at.Y >= height || seen[at.Y * width + at.X]) continue;
            seen[at.Y * width + at.X] = true;
            if (!belongs(at.X, at.Y)) continue;
            found.Add(at);
            open.Push((at.X + 1, at.Y));
            open.Push((at.X - 1, at.Y));
            open.Push((at.X, at.Y + 1));
            open.Push((at.X, at.Y - 1));
        }
        return found;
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

    /// <summary>
    /// Everything the brush covers on its way. The way moves one cell at a time and never turns back, so what is covered
    /// of a row is always in one piece, and it is enough to remember both ends of it.
    /// </summary>
    private static IEnumerable<(int X, int Y)> Stroke((int X, int Y) from, (int X, int Y) to, Brush brush, int width, int height)
    {
        int top = Math.Min(from.Y, to.Y) - brush.RadiusY, rows = Math.Abs(to.Y - from.Y) + 2 * brush.RadiusY + 1;
        int[] halfWidths = [.. Between(-brush.RadiusY, brush.RadiusY).Select(brush.HalfWidth)];
        int[] first = new int[rows], last = new int[rows];
        Array.Fill(first, int.MaxValue);
        Array.Fill(last, int.MinValue);
        foreach ((int x, int y) in ThinLine(from, to))
            for (int i = 0; i < halfWidths.Length; i++)
            {
                int row = y - brush.RadiusY + i - top;
                first[row] = Math.Min(first[row], x - halfWidths[i]);
                last[row] = Math.Max(last[row], x + halfWidths[i]);
            }
        for (int row = Math.Max(0, -top); row < Math.Min(rows, height - top); row++)
            for (int x = Math.Max(0, first[row]); x <= Math.Min(width - 1, last[row]); x++)
                yield return (x, top + row);
    }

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
}
