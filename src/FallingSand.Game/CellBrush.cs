using FallingSand.Core;

namespace FallingSand.Game;

/// <summary>Which cells a stroke may change.</summary>
public enum DrawMode
{
    /// <summary>Elements go into empty space. The eraser removes everything.</summary>
    Normal,

    /// <summary>Only the element on the other mouse button is drawn over or erased.</summary>
    Replace,
}

/// <summary>Uses a tool on cells. For those that change the air, see <see cref="AirBrush"/>.</summary>
public sealed class CellBrush(Random random)
{
    /// <summary>How far the mix tool carries a grain.</summary>
    private const int MixReach = 8;

    /// <param name="only">If set, elements and the eraser change nothing but this element.</param>
    /// <param name="isScattered">Loose material falls in separate grains instead of filling the brush.</param>
    /// <param name="strength">1 is normal. Makes no difference to elements.</param>
    public void Apply(ISimulation world, IEnumerable<(int X, int Y)> cells, Tool tool, byte? only = null, bool isScattered = false, double strength = 1)
    {
        if (tool.Mixes)
        {
            Mix(world, cells, strength);
            return;
        }

        // Lava would freeze at once if it were spread thinly.
        Material material = Materials.Get(tool.Element);
        isScattered &= material.IsMovable && material.InitialHeat <= 0;
        foreach ((int x, int y) in cells)
        {
            Cell cell = world[x, y];
            if (tool.HeatChange != 0)
            {
                cell.Heat = (short)Math.Clamp(cell.Heat + tool.HeatChange * strength, Heat.Min, Heat.Max);
                world[x, y] = cell;
            }
            else if (tool.Sparks)
            {
                if (!Materials.Get(cell.Element).IsConductor || cell.Element == ElementId.Switch && cell.Shade == 0 || cell.Vx != 0) continue;
                cell.Vx = Charge.Full;
                world[x, y] = cell;
            }
            else if (only is { } element ? cell.Element == element : tool.Element == ElementId.Empty || cell.IsEmpty)
            {
                if (isScattered && random.Next(4) != 0) continue;
                world[x, y] = NewCell(tool.Element);
            }
            else if (only is null && cell.Element == ElementId.Clone && Clone.CanCopy(tool.Element)) world[x, y] = Clone.Of(tool.Element, cell.Heat);
        }
    }

    private Cell NewCell(byte element) => Materials.NewCell(element, element switch
    {
        ElementId.Switch => 1, // Closed, so that a new circuit works at once.
        ElementId.Clone => 0, // Its shade is part of what it copies.
        _ => random.Next(2),
    });

    /// <summary>Lets grains trade places with others of the same kind nearby.</summary>
    private void Mix(ISimulation world, IEnumerable<(int X, int Y)> cells, double strength)
    {
        foreach ((int x, int y) in cells)
        {
            Cell cell = world[x, y];
            if (!Materials.Get(cell.Element).IsMovable || random.NextDouble() >= 0.25 * strength) continue;
            int otherX = x + random.Next(-MixReach, MixReach + 1), otherY = y + random.Next(-MixReach, MixReach + 1);
            if (otherX < 0 || otherX >= world.Width || otherY < 0 || otherY >= world.Height) continue;
            Cell other = world[otherX, otherY];
            if (Materials.Get(other.Element).Kind != Materials.Get(cell.Element).Kind) continue;
            cell.Settled = other.Settled = false;
            world[x, y] = other;
            world[otherX, otherY] = cell;
        }
    }

    /// <summary>Takes the charge out of all metal.</summary>
    public static void ClearSparks(ISimulation world)
    {
        for (int y = 0; y < world.Height; y++)
            for (int x = 0; x < world.Width; x++)
            {
                Cell cell = world[x, y];
                if (!Materials.Get(cell.Element).IsConductor || cell.Vx == 0) continue;
                cell.Vx = 0;
                world[x, y] = cell;
            }
    }
}
