using FallingSand.Core;

namespace FallingSand.Fast;

/// <summary>
/// The numbers from <see cref="Materials"/>, rearranged into one 64-entry table per property. The fast
/// solvers look them up by element id. Properties that need 16 bits are split into two byte tables.
/// </summary>
public static class Traits
{
    [Flags]
    public enum Flag : byte { Movable = 1, Gas = 2, Liquid = 4, Powder = 8, Heavy = 16, Light = 32, Thin = 64, Reactive = 128 }

    /// <summary>Set in <see cref="ColdRarity"/> if the change happens only at rest. The rarity itself is the lower 7 bits.</summary>
    public const byte AtRest = 128;

    /// <summary>Marks a phase change that keeps the heat of the cell.</summary>
    public const short KeepHeat = short.MinValue;

    /// <summary>Order of density: 0 for empty, 1 to 14 for movable elements, 15 for the rest.</summary>
    public static readonly byte[] Rank = CreateRanks();

    public static readonly byte[] Flags = Bytes(m => (byte)(
        (m.IsMovable ? Flag.Movable : 0) | (m.Kind == Kind.Gas ? Flag.Gas : 0) | (m.Kind == Kind.Liquid ? Flag.Liquid : 0)
        | (m.Kind == Kind.Powder ? Flag.Powder : 0) | (m.IsHeavy ? Flag.Heavy : 0) | (m.IsLight ? Flag.Light : 0)
        | (m.IsThin ? Flag.Thin : 0) | (m.Id is ElementId.Salt or ElementId.Cement or ElementId.WetConcrete or ElementId.Clone or ElementId.Void or >= ElementId.FirstInitiator and <= ElementId.Battery || m.IsDebris || m.IsConductor ? Flag.Reactive : 0)));

    public static readonly byte[] TerminalSpeed = Bytes(m => m.TerminalSpeed);
    public static readonly byte[] SinkSpeed = Bytes(m => m.SinkSpeed);
    public static readonly byte[] SlideSpeed = Bytes(m => m.SlideSpeed);
    public static readonly byte[] DragRarity = Bytes(m => m.DragRarity);
    public static readonly byte[] Conductivity = Bytes(m => m.Conductivity);
    public static readonly byte[] IgnitionImpact = Bytes(m => m.IgnitionImpact);
    public static readonly byte[] Pressure = Bytes(m => m.Pressure);

    /// <summary>Directions in <see cref="Blows"/>.</summary>
    public const int BlowsRight = 1, BlowsLeft = 2, BlowsDown = 4, BlowsUp = 8;

    public static readonly byte[] Blows = Bytes(m => (byte)(
        (m.Blows.X > 0 ? BlowsRight : m.Blows.X < 0 ? BlowsLeft : 0) | (m.Blows.Y > 0 ? BlowsDown : m.Blows.Y < 0 ? BlowsUp : 0)));

    /// <summary>In units of <see cref="AirRules.PressureUnit"/>.</summary>
    public static readonly byte[] Strength = Bytes(m => m.Strength);

    /// <summary>The smallest difference in pressure that breaks anything.</summary>
    public static readonly int LeastStrain = Materials.All.Where(m => m.Strength > 0).Min(m => m.Strength) * AirRules.PressureUnit;

    public static readonly byte[] BreaksInto = Bytes(m => m.BreaksInto);
    public static readonly byte[] Fragility = Bytes(m => m.Fragility);
    public static readonly byte[] IsDebris = Bytes(m => (byte)(m.IsDebris ? 1 : 0));

    public static readonly byte[] AcidRarity = Bytes(m => m.AcidRarity);
    public static readonly byte[] IsConductor = Bytes(m => (byte)(m.IsConductor ? 1 : 0));
    public static readonly byte[] Resistance = Bytes(m => m.Resistance);

    public static readonly byte[] BurnHeat = Bytes(m => m.BurnHeat);
    public static readonly byte[] HotBecomes = Bytes(m => m.WhenHot?.Becomes ?? 0);
    public static readonly byte[] HotOrBecomes = Bytes(m => m.WhenHot?.OrBecomes ?? m.WhenHot?.Becomes ?? 0);
    public static readonly byte[] HotRarity = Bytes(m => m.WhenHot?.Rarity ?? 0);
    public static readonly byte[] ColdBecomes = Bytes(m => m.WhenCold?.Becomes ?? 0);
    public static readonly byte[] ColdRarity = Bytes(m => (byte)((m.WhenCold?.Rarity ?? 0) | (m.WhenCold?.AtRest == true ? AtRest : 0)));

    public static readonly short[] InitialHeat = Shorts(m => m.InitialHeat, 0);
    public static readonly short[] HeatLoss = Shorts(m => m.HeatLoss, 0);
    public static readonly short[] HotLimit = Shorts(m => m.WhenHot?.Limit ?? short.MaxValue, short.MaxValue);
    public static readonly short[] ColdLimit = Shorts(m => m.WhenCold?.Limit ?? short.MinValue, short.MinValue);

    /// <summary>1 for elements that change at the temperature of the surroundings, such as fire and ice, or that must stay awake for other reasons.</summary>
    public static readonly byte[] Unstable = Bytes(m => (byte)(m.IsRestless || m.WhenHot?.Limit <= 0 || m.WhenCold?.Limit >= 0 ? 1 : 0));
    public static readonly short[] HotNewHeat = Shorts(m => m.WhenHot?.NewHeat ?? KeepHeat, KeepHeat);
    public static readonly short[] ColdNewHeat = Shorts(m => m.WhenCold?.NewHeat ?? KeepHeat, KeepHeat);

    private static byte[] CreateRanks()
    {
        int[] densities = Materials.All.Where(m => m.IsMovable).Select(m => m.Density).Distinct().Order().ToArray();
        if (densities.Length > 14) throw new InvalidOperationException("A rank must fit in 4 bits, with 15 for what cannot move.");
        return Bytes(m => m.Kind == Kind.Empty ? (byte)0
            : m.IsMovable ? (byte)(Array.IndexOf(densities, m.Density) + 1)
            : (byte)15);
    }

    private static byte[] Bytes(Func<Material, byte> property)
    {
        var table = new byte[ElementId.Limit];
        foreach (Material material in Materials.All) table[material.Id] = property(material);
        return table;
    }

    private static short[] Shorts(Func<Material, short> property, short unused)
    {
        var table = new short[ElementId.Limit];
        Array.Fill(table, unused);
        foreach (Material material in Materials.All) table[material.Id] = property(material);
        return table;
    }
}
