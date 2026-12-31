using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using FallingSand.Core;
using static System.Runtime.Intrinsics.Vector256;
using V = System.Runtime.Intrinsics.Vector256<short>;

namespace FallingSand.Fast;

/// <summary>Building blocks for the kernels: 16 cells per vector, 16 bits per lane.</summary>
internal static unsafe class Lanes
{
    public const int Count = 16;

    /// <summary>One property for each of 32 elements. A shuffle can only look up 16 entries, so there are two halves.</summary>
    public readonly struct Table(byte[] values)
    {
        // Each half is repeated in both 128-bit halves of the vector, as the shuffle instruction needs it.
        public readonly Vector256<byte> First = Create(Vector128.Create(values), Vector128.Create(values));
        public readonly Vector256<byte> Second = Create(Vector128.Create(values, 16), Vector128.Create(values, 16));
    }

    public static Table LowTable(short[] values) => new([.. values.Select(v => (byte)v)]);

    public static Table HighTable(short[] values) => new([.. values.Select(v => (byte)(v >> 8))]);

    /// <summary>
    /// Element ids prepared for lookups. A shuffle yields 0 where the top bit of an index byte is set. The
    /// additions set it in the upper byte of every lane, and in the lower byte if the id belongs to the other half.
    /// </summary>
    public readonly struct Ids(V elements)
    {
        public readonly Vector256<byte> First = (elements + N(0x8070)).AsByte();
        public readonly Vector256<byte> Second = (elements + N(0x80F0)).AsByte();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static V N(int value) => Create((short)value);

    /// <summary>Lane-wise equality. A plain call to Equals would find object.Equals instead.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static V Same(V a, V b) => Vector256.Equals(a, b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static V IsZero(V value) => Vector256.Equals(value, V.Zero);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static V HasBit(V value, int bits) => ~IsZero(value & N(bits));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static V Lookup(in Table table, in Ids ids) =>
        (Avx2.Shuffle(table.First, ids.First) | Avx2.Shuffle(table.Second, ids.Second)).AsInt16();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static V Lookup(in Table low, in Table high, in Ids ids) => Lookup(low, ids) | Lookup(high, ids) << 8;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static V Elements(V cells) => cells & N(PackedCell.ElementMask);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static V IsSettled(V cells) => Same(cells & N(PackedCell.VyMask), N(PackedCell.Settled));

    /// <summary>Clears the settled mark, which leaves a speed of zero, in the lanes of <paramref name="where"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static V Unsettle(V cells, V where) => cells ^ (IsSettled(cells) & where & N(PackedCell.Settled));

    /// <summary>The size of <paramref name="value"/> with the sign of <paramref name="sign"/>, or 0 if that is 0.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static V WithSign(V value, V sign) => Avx2.Sign(value, sign);

    /// <summary>One step towards the target. Comparison masks are -1, which does the arithmetic for us.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static V Approach(V value, V target) => value - GreaterThan(target, value) + LessThan(target, value);

    /// <summary>Division by a power of two that rounds towards zero.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static V Divide(V value, int log2) => value + (value >> 15 & N((1 << log2) - 1)) >> log2;

    /// <summary>Vector version of <see cref="Noise.At"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static V NoiseAt(uint rowSeed, V x)
    {
        V h = x + N((int)rowSeed);
        h ^= h >>> 8;
        h *= N(Noise.Multiplier1);
        h ^= h >>> 7;
        h ^= N((int)(rowSeed >> 16));
        h *= N(Noise.Multiplier2);
        h ^= h >>> 9;
        return h;
    }

    /// <summary>Column of each pair's left cell, for the lane order of <see cref="SplitPairs"/>.</summary>
    public static readonly V PairColumns = Create(0, 2, 4, 6, 16, 18, 20, 22, 8, 10, 12, 14, 24, 26, 28, 30);

    /// <summary>Splits 32 neighbouring cells into left and right partners.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static (V Left, V Right) SplitPairs(short* cells)
    {
        Vector256<int> a = Load((int*)cells), b = Load((int*)(cells + Count));
        return (
            Avx2.PackUnsignedSaturate(a & Create(0xFFFF), b & Create(0xFFFF)).AsInt16(),
            Avx2.PackUnsignedSaturate(a >>> 16, b >>> 16).AsInt16());
    }

    /// <summary>The inverse of <see cref="SplitPairs"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void JoinPairs(V left, V right, short* cells)
    {
        Avx2.UnpackLow(left, right).Store(cells);
        Avx2.UnpackHigh(left, right).Store(cells + Count);
    }
}
