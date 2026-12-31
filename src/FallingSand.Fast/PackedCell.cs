using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using FallingSand.Core;

namespace FallingSand.Fast;

/// <summary>
/// The 16-bit cell format shared by the fast solvers:
/// Vy in bits 11-15, Vx in 6-10, shade in 4-5, settled in 2, element in 0-1.
/// </summary>
public static unsafe class PackedCell
{
    public const int ElementMask = 0b11;
    public const int SettledBit = 1 << 2;
    public const int ShadeShift = 4;
    public const int VxShift = 6;
    public const int VyShift = 11;
    public const int VxMask = 0x1F << VxShift;
    public const int VyMask = 0x1F << VyShift;
    public const ushort Wall = ElementId.Wall;

    public static ushort Pack(Cell cell)
    {
        if (cell.Element > ElementId.Wall)
            throw new ArgumentException($"The fast solvers only know the four built-in elements, not {cell.Element}.");
        return (ushort)(cell.Element
            | (cell.Settled ? SettledBit : 0)
            | cell.Shade << ShadeShift
            | (cell.Vx & 0x1F) << VxShift
            | (cell.Vy & 0x1F) << VyShift);
    }

    public static Cell Unpack(ushort packed) => new((byte)(packed & ElementMask), packed >> ShadeShift)
    {
        Settled = (packed & SettledBit) != 0,
        Vx = (sbyte)((short)(packed << 5) >> 11),
        Vy = (sbyte)((short)packed >> 11),
    };

    /// <summary>Looks up the colour of each cell in a 16-entry palette.</summary>
    public static void Render(ushort* cells, uint* pixels, int count, uint* palette)
    {
        int i = 0;
        if (Avx2.IsSupported)
        {
            // Two 8-entry table lookups, chosen between by the top index bit.
            Vector256<int> low = Vector256.Load((int*)palette), high = Vector256.Load((int*)palette + 8);
            for (; i <= count - 8; i += 8)
            {
                Vector256<int> cell = Avx2.ConvertToVector256Int32(cells + i);
                Vector256<int> index = (cell & Vector256.Create(3)) << 2 | (cell >> ShadeShift) & Vector256.Create(3);
                Vector256<int> color = Vector256.ConditionalSelect(
                    Vector256.GreaterThan(index, Vector256.Create(7)),
                    Avx2.PermuteVar8x32(high, index), Avx2.PermuteVar8x32(low, index));
                color.Store((int*)pixels + i);
            }
        }
        for (; i < count; i++) pixels[i] = palette[PaletteIndex(cells[i])];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int PaletteIndex(int cell) => (cell & 3) << 2 | cell >> ShadeShift & 3;
}
