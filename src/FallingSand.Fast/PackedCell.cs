using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using FallingSand.Core;

namespace FallingSand.Fast;

/// <summary>
/// The 16-bit cell format shared by the fast solvers:
/// Vy in bits 11-15, Vx in 6-10, shade in 5, and the lower five bits of the element in 0-4. Heat is stored separately.
/// It is always even, and its lowest bit holds the sixth bit of the element. The common elements have ids below 32, so
/// where nothing is warm and nothing unusual, the heat is 0 and can be left alone.
/// Vy = -16, which is not a valid speed, marks a settled cell. Settled cells never have any speed, so nothing is lost.
/// </summary>
public static unsafe class PackedCell
{
    /// <summary>The part of the element id that is in the cell. The rest is <see cref="HighElement"/> in the heat.</summary>
    public const int ElementMask = 0b11111;
    public const int ElementBits = 5;
    public const int HighElement = 1;
    public const int ShadeShift = 5;
    public const int VxShift = 6;
    public const int VyShift = 11;
    public const int VxMask = 0x1F << VxShift;
    public const int VyMask = 0x1F << VyShift;
    public const int Settled = 0x10 << VyShift;
    public const ushort Boundary = ElementId.Boundary;
    public const int PaletteSize = 2 * ElementId.Limit;

    public static ushort Pack(Cell cell)
    {
        if (!Materials.Exists(cell.Element))
            throw new ArgumentException($"The fast solvers only know the built-in elements, not {cell.Element}.");
        return (ushort)(cell.Element & ElementMask
            | cell.Shade << ShadeShift
            | (cell.Settled ? Settled : (cell.Vx & 0x1F) << VxShift | (cell.Vy & 0x1F) << VyShift));
    }

    public static short PackHeat(Cell cell) => (short)(cell.Heat + (cell.Element >> ElementBits));

    public static Cell Unpack(ushort packed, short packedHeat)
    {
        bool settled = (packed & VyMask) == Settled;
        return new Cell((byte)(packed & ElementMask | (packedHeat & HighElement) << ElementBits), packed >> ShadeShift, packedHeat)
        {
            Settled = settled,
            Vx = (sbyte)((short)(packed << 5) >> 11),
            Vy = settled ? (sbyte)0 : (sbyte)((short)packed >> 11),
        };
    }

    /// <summary>Same as <see cref="Shading.ColorOf"/> for every cell.</summary>
    public static void Render(ushort* cells, short* heats, uint* pixels, int count, uint* palette)
    {
        int i = 0;
        if (Avx2.IsSupported)
        {
            fixed (uint* glow = Shading.Glow, glowMasks = Shading.GlowMasks, sparkMasks = Shading.SparkMasks)
            for (; i <= count - 8; i += 8)
            {
                Vector256<int> cell = Avx2.ConvertToVector256Int32(cells + i);
                Vector256<int> heat = Avx2.ConvertToVector256Int32(heats + i);
                Vector256<int> element = cell & Vector256.Create(ElementMask) | (heat & Vector256.Create(HighElement)) << ElementBits;
                Vector256<int> index = element << 1 | cell >> ShadeShift & Vector256.Create(1);
                Vector256<int> color = Avx2.GatherVector256((int*)palette, index, sizeof(int));

                Vector256<int> glowSteps = heat >> Shading.GlowShift;
                Vector256<int> isWarm = Vector256.GreaterThan(glowSteps, Vector256<int>.Zero);
                Vector256<int> isCharged = Vector256.GreaterThan(cell & Vector256.Create(VxMask), Vector256.Create(Charge.Spent << VxShift));
                if ((isWarm | isCharged) != Vector256<int>.Zero)
                {
                    Vector256<int> light = Avx2.GatherVector256((int*)glow, glowSteps & isWarm, sizeof(int));
                    color = Avx2.AddSaturate(color.AsByte(), (light & Avx2.GatherVector256((int*)glowMasks, element, sizeof(int))).AsByte()).AsInt32();
                    Vector256<int> spark = Vector256.Create((int)Shading.Spark) & isCharged & Avx2.GatherVector256((int*)sparkMasks, element, sizeof(int));
                    color = Avx2.AddSaturate(color.AsByte(), spark.AsByte()).AsInt32();
                }
                color.Store((int*)pixels + i);
            }
        }
        for (; i < count; i++) pixels[i] = Shading.ColorOf(Unpack(cells[i], heats[i]), new ReadOnlySpan<uint>(palette, PaletteSize));
    }
}
