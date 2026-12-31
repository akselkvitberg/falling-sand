using FallingSand.Core;

namespace FallingSand.Fast;

/// <summary>
/// The numbers from <see cref="Materials"/>, rearranged into one 16-entry table per property. The fast
/// solvers look them up by element id. Properties that need 16 bits are split into two byte tables.
/// </summary>
public static class Traits
{
    [Flags]
    public enum Flag : byte { Movable = 1, Gas = 2, Liquid = 4, Powder = 8, Heavy = 16, Light = 32, Thin = 64 }

    /// <summary>Marks a phase change that keeps the heat of the cell.</summary>
    public const short KeepHeat = short.MinValue;

    /// <summary>Order of density: 0 for empty, 1 and up for movable elements, 15 for the rest.</summary>
    public static readonly byte[] Rank = CreateRanks();

    public static readonly byte[] Flags = Bytes(m => (byte)(
        (m.IsMovable ? Flag.Movable : 0) | (m.Kind == Kind.Gas ? Flag.Gas : 0) | (m.Kind == Kind.Liquid ? Flag.Liquid : 0)
        | (m.Kind == Kind.Powder ? Flag.Powder : 0) | (m.IsHeavy ? Flag.Heavy : 0) | (m.IsLight ? Flag.Light : 0)
        | (m.IsThin ? Flag.Thin : 0)));

    public static readonly byte[] TerminalSpeed = Bytes(m => m.TerminalSpeed);
    public static readonly byte[] SinkSpeed = Bytes(m => m.SinkSpeed);
    public static readonly byte[] SlideSpeed = Bytes(m => m.SlideSpeed);
    public static readonly byte[] DragRarity = Bytes(m => m.DragRarity);
    public static readonly byte[] Conductivity = Bytes(m => m.Conductivity);
    public static readonly byte[] BurnHeat = Bytes(m => m.BurnHeat);
    public static readonly byte[] HotBecomes = Bytes(m => m.WhenHot?.Becomes ?? 0);
    public static readonly byte[] HotRarity = Bytes(m => m.WhenHot?.Rarity ?? 0);
    public static readonly byte[] ColdBecomes = Bytes(m => m.WhenCold?.Becomes ?? 0);
    public static readonly byte[] ColdRarity = Bytes(m => m.WhenCold?.Rarity ?? 0);

    public static readonly short[] HeatLoss = Shorts(m => m.HeatLoss, 0);
    public static readonly short[] HotLimit = Shorts(m => m.WhenHot?.Limit ?? short.MaxValue, short.MaxValue);
    public static readonly short[] ColdLimit = Shorts(m => m.WhenCold?.Limit ?? short.MinValue, short.MinValue);
    public static readonly short[] HotNewHeat = Shorts(m => m.WhenHot?.NewHeat ?? KeepHeat, KeepHeat);
    public static readonly short[] ColdNewHeat = Shorts(m => m.WhenCold?.NewHeat ?? KeepHeat, KeepHeat);

    private static byte[] CreateRanks()
    {
        int[] densities = Materials.All.Where(m => m.IsMovable).Select(m => m.Density).Distinct().Order().ToArray();
        return Bytes(m => m.Kind == Kind.Empty ? (byte)0
            : m.IsMovable ? (byte)(Array.IndexOf(densities, m.Density) + 1)
            : (byte)15);
    }

    private static byte[] Bytes(Func<Material, byte> property)
    {
        var table = new byte[16];
        foreach (Material material in Materials.All) table[material.Id] = property(material);
        return table;
    }

    private static short[] Shorts(Func<Material, short> property, short unused)
    {
        var table = new short[16];
        Array.Fill(table, unused);
        foreach (Material material in Materials.All) table[material.Id] = property(material);
        return table;
    }
}
