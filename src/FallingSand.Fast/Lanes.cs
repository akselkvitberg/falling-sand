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

    /// <summary>One property for each of 64 elements. A shuffle can only look up 16 entries, so there are four parts.</summary>
    public readonly struct Table(byte[] values)
    {
        public readonly Vector256<byte> First = Part(values, 0), Second = Part(values, 1), Third = Part(values, 2), Fourth = Part(values, 3);

        /// <summary>Repeated in both 128-bit halves of the vector, as the shuffle instruction needs it.</summary>
        private static Vector256<byte> Part(byte[] values, int part) =>
            Create(Vector128.Create(values, part * 16), Vector128.Create(values, part * 16));
    }

    public static Table LowTable(short[] values) => new([.. values.Select(v => (byte)v)]);

    public static Table HighTable(short[] values) => new([.. values.Select(v => (byte)(v >> 8))]);

    /// <summary>
    /// Element ids prepared for lookups. The kernels are compiled once for each of the two implementations: most vectors
    /// hold only ids below 32, which need half the work.
    /// </summary>
    public interface IIds<T> where T : struct, IIds<T>
    {
        static abstract bool IsWide { get; }
        static abstract V ElementsOf(V cells, V heat);
        static abstract V WarmthOf(V heat);
        static abstract T For(V elements);
        static abstract V Find(in Table table, in T ids);
    }

    /// <summary>
    /// For ids below 32. A shuffle yields 0 where the top bit of an index byte is set. The
    /// additions set it in the upper byte of every lane, and in the lower byte if the id belongs to the other part.
    /// </summary>
    public readonly struct Ids : IIds<Ids>
    {
        public readonly Vector256<byte> First, Second;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Ids(V elements)
        {
            First = (elements + N(0x8070)).AsByte();
            Second = (elements + N(0x80F0)).AsByte();
        }


        public static bool IsWide => false;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static V ElementsOf(V cells, V heat) => cells & N(PackedCell.ElementMask);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static V WarmthOf(V heat) => heat;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Ids For(V elements) => new(elements);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static V Find(in Table table, in Ids ids) =>
            (Avx2.Shuffle(table.First, ids.First) | Avx2.Shuffle(table.Second, ids.Second)).AsInt16();
    }

    /// <summary>For all ids. The exclusive or turns the ids of one part into 0 to 15, and all others into more than that.</summary>
    public readonly struct WideIds : IIds<WideIds>
    {
        private readonly Vector256<byte> _first, _second, _third, _fourth;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public WideIds(V elements)
        {
            _first = (elements + N(0x8070)).AsByte();
            _second = ((elements ^ N(16)) + N(0x8070)).AsByte();
            _third = ((elements ^ N(32)) + N(0x8070)).AsByte();
            _fourth = ((elements ^ N(48)) + N(0x8070)).AsByte();
        }

        public static bool IsWide => true;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static V ElementsOf(V cells, V heat) => Elements(cells, heat);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static V WarmthOf(V heat) => Warmth(heat);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static WideIds For(V elements) => new(elements);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static V Find(in Table table, in WideIds ids) =>
            (Avx2.Shuffle(table.First, ids._first) | Avx2.Shuffle(table.Second, ids._second)
            | Avx2.Shuffle(table.Third, ids._third) | Avx2.Shuffle(table.Fourth, ids._fourth)).AsInt16();
    }

    /// <summary>Whether all elements have ids below 32, judging by the heat of their cells.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool AreNarrow(V heat) => Avx.TestZ(heat, N(PackedCell.HighElement));

    /// <summary>The bit of the element id that is stored with the heat.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static V HighBit(V heat) => heat & N(PackedCell.HighElement);

    /// <summary>The heat alone.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static V Warmth(V heat) => heat & N(~PackedCell.HighElement);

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
    public static V Lookup<T>(in Table table, in T ids) where T : struct, IIds<T> => T.Find(table, ids);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static V Lookup<T>(in Table low, in Table high, in T ids) where T : struct, IIds<T> => Lookup(low, ids) | Lookup(high, ids) << 8;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static V Elements(V cells, V heat) => cells & N(PackedCell.ElementMask) | HighBit(heat) << PackedCell.ElementBits;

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
