using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using FallingSand.Core;

namespace FallingSand.Fast;

/// <summary>
/// The 16-bit cell format shared by the fast solvers:
/// Vy in bits 11-15, Vx in 6-10, shade in 5, element in 0-4. Heat is stored separately.
/// Vy = -16, which is not a valid speed, marks a settled cell. Settled cells never have any speed, so nothing is lost.
/// </summary>
public static unsafe class PackedCell
{
    public const int ElementMask = 0b11111;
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
        return (ushort)(cell.Element
            | cell.Shade << ShadeShift
            | (cell.Settled ? Settled : (cell.Vx & 0x1F) << VxShift | (cell.Vy & 0x1F) << VyShift));
    }

    public static Cell Unpack(ushort packed, short heat)
    {
        bool settled = (packed & VyMask) == Settled;
        return new Cell((byte)(packed & ElementMask), packed >> ShadeShift, heat)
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
            fixed (uint* glow = Shading.Glow)
            for (; i <= count - 8; i += 8)
            {
                Vector256<int> cell = Avx2.ConvertToVector256Int32(cells + i);
                Vector256<int> index = (cell & Vector256.Create(ElementMask)) << 1 | cell >> ShadeShift & Vector256.Create(1);
                Vector256<int> color = Avx2.GatherVector256((int*)palette, index, sizeof(int));

                Vector256<int> glowSteps = Avx2.ConvertToVector256Int32(heats + i) >> Shading.GlowShift;
                Vector256<int> isWarm = Vector256.GreaterThan(glowSteps, Vector256<int>.Zero);
                Vector256<int> isCharged = Vector256.GreaterThan(cell & Vector256.Create(VxMask), Vector256.Create(Charge.Spent << VxShift));
                if ((isWarm | isCharged) != Vector256<int>.Zero)
                {
                    Vector256<uint> element = (cell & Vector256.Create(ElementMask)).AsUInt32();
                    Vector256<int> light = Avx2.GatherVector256((int*)glow, glowSteps & isWarm, sizeof(int));
                    color = Avx2.AddSaturate(color.AsByte(), (light & IsIn(Shading.GlowingElements, element)).AsByte()).AsInt32();
                    Vector256<int> spark = Vector256.Create((int)Shading.Spark) & isCharged & IsIn(Shading.Conductors, element);
                    color = Avx2.AddSaturate(color.AsByte(), spark.AsByte()).AsInt32();
                }
                color.Store((int*)pixels + i);
            }
        }
        for (; i < count; i++) pixels[i] = Shading.ColorOf(Unpack(cells[i], heats[i]), new ReadOnlySpan<uint>(palette, PaletteSize));
    }

    /// <summary>All ones where the bit of the element is set.</summary>
    private static Vector256<int> IsIn(uint elements, Vector256<uint> element)
    {
        Vector256<uint> bit = Avx2.ShiftRightLogicalVariable(Vector256.Create(elements), element) & Vector256<uint>.One;
        return -bit.AsInt32();
    }
}
