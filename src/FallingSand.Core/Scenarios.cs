namespace FallingSand.Core;

/// <summary>Starting worlds shared by the game, the tests and the benchmarks.</summary>
public static class Scenarios
{
    public static readonly string[] Names = ["storm", "hourglass", "dam", "beach", "volcano", "forest", "kettle"];

    public static Cell[] Create(string name, int width, int height, int seed = 1)
    {
        var painter = new Painter(width, height, seed);
        switch (name)
        {
            case "empty":
                break;

            // Everything in motion: the worst case for a solver.
            case "storm":
                painter.Sprinkle(ElementId.Sand, 0.3);
                painter.Sprinkle(ElementId.Water, 0.3);
                for (int y = height / 6; y < height; y += height / 6)
                    for (int x = (y / (height / 6) % 2) * width / 16; x < width; x += width / 8)
                        painter.Fill(ElementId.Wall, x, y, width / 16, 3);
                break;

            // Sand running through a narrow neck into water.
            case "hourglass":
                for (int y = 0; y < height; y++)
                {
                    int distance = Math.Abs(y - height / 2);
                    int halfGap = Math.Max(4, distance * width / height);
                    painter.Fill(ElementId.Wall, 0, y, width / 2 - halfGap, 1);
                    painter.Fill(ElementId.Wall, width / 2 + halfGap, y, width / 2 - halfGap, 1);
                }
                painter.Replace(ElementId.Empty, ElementId.Sand, 0, height / 10, width, height * 3 / 10);
                painter.Replace(ElementId.Empty, ElementId.Water, 0, height * 7 / 8, width, height / 8);
                break;

            // A tall column of water that collapses onto a ridge of sand.
            case "dam":
                painter.Fill(ElementId.Water, 0, height / 5, width / 3, height * 4 / 5);
                painter.Fill(ElementId.Sand, width / 2, height * 2 / 3, width / 8, height / 3);
                break;

            // Mostly resting material with one small disturbance: the typical state of a real game.
            case "beach":
                painter.Fill(ElementId.Water, 0, height * 3 / 4, width, height / 4);
                painter.Fill(ElementId.Sand, 0, height * 7 / 8, width, height / 8);
                painter.Settle();
                painter.Fill(ElementId.Sand, width / 2 - width / 40, height / 4, width / 20, height / 8);
                break;

            // Lava breaks out of a mountain and runs into the sea.
            case "volcano":
                for (int y = height / 3; y < height; y++)
                {
                    int half = width / 14 + (y - height / 3) * width / height / 3;
                    painter.Fill(ElementId.Wall, width / 3 - half, y, half * 2, 1);
                }
                painter.Fill(ElementId.Empty, width / 3 - width / 24, height / 3, width / 12, height / 2);
                painter.Fill(ElementId.Lava, width / 3 - width / 24, height / 3, width / 12, height / 2);
                painter.Fill(ElementId.Lava, width / 3 - width / 10, height / 24, width / 5, height / 4);
                painter.Replace(ElementId.Empty, ElementId.Water, 0, height * 3 / 4, width, height / 4);
                break;

            // Wooden towers, one of them on fire, with a puddle of oil and dust in the air.
            case "forest":
                painter.Fill(ElementId.Sand, 0, height * 15 / 16, width, height / 16);
                for (int i = 0; i < 6; i++)
                {
                    int x = width * (2 * i + 1) / 12;
                    painter.Fill(ElementId.Wood, x, height / 2, Math.Max(3, width / 80), height * 7 / 16);
                    painter.Fill(ElementId.Wood, x - width / 24, height / 2, width / 12, height / 16);
                    painter.Fill(ElementId.Dust, x - width / 30, height * 7 / 16, width / 15, height / 16);
                }
                painter.Fill(ElementId.Oil, width / 4, height * 7 / 8, width / 3, height / 16);
                painter.Fill(ElementId.Fire, width / 4 - width / 40, height * 13 / 16, width / 20, height / 8);
                break;

            // A basin of water over lava, under a cold lid of ice.
            case "kettle":
                painter.Fill(ElementId.Wall, width / 4, height * 5 / 8, width / 2, height * 3 / 8);
                painter.Fill(ElementId.Water, width / 4 + 4, height * 5 / 8, width / 2 - 8, height / 8);
                painter.Fill(ElementId.Lava, width / 4 + 8, height * 3 / 4 + 3, width / 2 - 16, height / 5);
                painter.Fill(ElementId.Ice, width / 8, height / 8, width * 3 / 4, height / 16);
                break;

            default:
                throw new ArgumentException($"Unknown scenario '{name}'.", nameof(name));
        }
        return painter.Cells;
    }

    private sealed class Painter(int width, int height, int seed)
    {
        private readonly Random _random = new(seed);
        public Cell[] Cells { get; } = new Cell[width * height];

        public void Fill(byte element, int left, int top, int w, int h) =>
            Paint(left, top, w, h, element, static _ => true);

        public void Replace(byte from, byte to, int left, int top, int w, int h) =>
            Paint(left, top, w, h, to, cell => cell.Element == from);

        public void Sprinkle(byte element, double density) =>
            Paint(0, 0, width, height, element, _ => _random.NextDouble() < density);

        public void Settle()
        {
            foreach (ref Cell cell in Cells.AsSpan())
                cell.Settled = cell.Element is ElementId.Sand or ElementId.Water;
        }

        private void Paint(int left, int top, int w, int h, byte element, Func<Cell, bool> where)
        {
            for (int y = Math.Max(0, top); y < Math.Min(height, top + h); y++)
                for (int x = Math.Max(0, left); x < Math.Min(width, left + w); x++)
                    if (where(Cells[y * width + x]))
                        Cells[y * width + x] = Materials.NewCell(element, _random.Next(2));
        }
    }
}
