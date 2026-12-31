namespace FallingSand.Core;

/// <summary>
/// How a cell looks beyond the colour of its element: hot things glow and live wires flash. The light is added
/// to the element's colour, and each channel stops at 255.
/// </summary>
public static class Shading
{
    /// <summary>One step of glow is this power of two in heat, which is 32 degrees.</summary>
    public const int GlowShift = 9;

    /// <summary>Added to live conductors.</summary>
    public const uint Spark = 0x0040C0C0;

    /// <summary>Added light for each step of heat above ambient.</summary>
    public static readonly uint[] Glow = CreateGlow();

    /// <summary>One mask per element id: all bits set, or none.</summary>
    public static readonly uint[] GlowMasks = Masks(m => m.Glows), SparkMasks = Masks(m => m.IsConductor);

    public static uint ColorOf(in Cell cell, ReadOnlySpan<uint> palette)
    {
        uint color = palette[cell.PaletteIndex];
        if (cell.Element >= ElementId.Limit) return color;
        color = Add(color, Glow[Math.Max(cell.Heat >> GlowShift, 0)] & GlowMasks[cell.Element]);
        return Charge.IsLive(cell.Vx) ? Add(color, Spark & SparkMasks[cell.Element]) : color;
    }

    private static uint Add(uint a, uint b)
    {
        uint sum = 0;
        for (int shift = 0; shift < 32; shift += 8)
            sum |= Math.Min((a >> shift & 255) + (b >> shift & 255), 255) << shift;
        return sum;
    }

    /// <summary>Dark red from 450 degrees, then orange, then nearly white.</summary>
    private static uint[] CreateGlow()
    {
        var glow = new uint[(short.MaxValue >> GlowShift) + 1];
        for (int i = 0; i < glow.Length; i++)
        {
            double celsius = Heat.ToCelsius(i << GlowShift);
            uint Channel(double from, double to, int most) => (uint)(Math.Clamp((celsius - from) / (to - from), 0, 1) * most);
            glow[i] = Channel(450, 900, 190) | Channel(650, 1200, 130) << 8 | Channel(950, 1400, 110) << 16;
        }
        return glow;
    }

    private static uint[] Masks(Func<Material, bool> property)
    {
        var masks = new uint[ElementId.Limit];
        foreach (Material material in Materials.All.Where(property)) masks[material.Id] = uint.MaxValue;
        return masks;
    }
}
