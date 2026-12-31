using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using FallingSand.Core;

namespace FallingSand.Fast;

/// <summary>
/// The 16-bit cell format shared by the fast solvers:
/// Vy in bits 11-15, Vx in 6-10, shade in 5, settled in 4, element in 0-3. Heat is stored separately.
/// </summary>
public static unsafe class PackedCell
{
    public const int ElementMask = 0b1111;
    public const int SettledBit = 1 << 4;
    public const int ShadeShift = 5;
    public const int VxShift = 6;
    public const int VyShift = 11;
    public const int VxMask = 0x1F << VxShift;
    public const int VyMask = 0x1F << VyShift;
    public const ushort Boundary = ElementId.Boundary;
    public const int PaletteSize = 32;

    public static ushort Pack(Cell cell)
    {
        if (!Materials.IsPlaceable(cell.Element))
            throw new ArgumentException($"The fast solvers only know the built-in elements, not {cell.Element}.");
        return (ushort)(cell.Element
            | (cell.Settled ? SettledBit : 0)
            | cell.Shade << ShadeShift
            | (cell.Vx & 0x1F) << VxShift
            | (cell.Vy & 0x1F) << VyShift);
    }

    public static Cell Unpack(ushort packed, short heat) => new((byte)(packed & ElementMask), packed >> ShadeShift, heat)
    {
        Settled = (packed & SettledBit) != 0,
        Vx = (sbyte)((short)(packed << 5) >> 11),
        Vy = (sbyte)((short)packed >> 11),
    };

    /// <summary>Looks up the colour of each cell in a palette with two shades per element.</summary>
    public static void Render(ushort* cells, uint* pixels, int count, uint* palette)
    {
        int i = 0;
        if (Avx2.IsSupported)
        {
            // A 32-entry lookup, made of four 8-entry lookups. The two highest index bits choose between them.
            var colors = (int*)palette;
            Vector256<int> t0 = Vector256.Load(colors), t1 = Vector256.Load(colors + 8);
            Vector256<int> t2 = Vector256.Load(colors + 16), t3 = Vector256.Load(colors + 24);
            for (; i <= count - 8; i += 8)
            {
                Vector256<int> cell = Avx2.ConvertToVector256Int32(cells + i);
                Vector256<int> index = (cell & Vector256.Create(ElementMask)) << 1 | cell >> ShadeShift & Vector256.Create(1);
                Vector256<int> bit3 = index << 28 >> 31, bit4 = index << 27 >> 31;
                Vector256<int> low = Vector256.ConditionalSelect(bit3, Avx2.PermuteVar8x32(t1, index), Avx2.PermuteVar8x32(t0, index));
                Vector256<int> high = Vector256.ConditionalSelect(bit3, Avx2.PermuteVar8x32(t3, index), Avx2.PermuteVar8x32(t2, index));
                Vector256.ConditionalSelect(bit4, high, low).Store((int*)pixels + i);
            }
        }
        for (; i < count; i++) pixels[i] = palette[(cells[i] & ElementMask) << 1 | cells[i] >> ShadeShift & 1];
    }
}
