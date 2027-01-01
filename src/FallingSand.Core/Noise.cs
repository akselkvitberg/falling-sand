using System.Runtime.CompilerServices;

namespace FallingSand.Core;

public enum PassId { Forces, Vertical0, Vertical1, Diagonal, Horizontal0, Horizontal1, Crack }

/// <summary>
/// Stateless randomness: a hash of position and time. Every solver, thread and GPU core computes the
/// same value for the same cell, so there is no generator to share and no order to depend on.
/// </summary>
public static class Noise
{
    public const ushort Multiplier1 = 0x88B5;
    public const ushort Multiplier2 = 0xDB2D;

    /// <summary>The part that is constant along a row. Computed once per row and pass.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint RowSeed(uint seed, int y, long tick, PassId pass) =>
        Mix(seed + (uint)y * 0x9E3779B1u + (uint)tick * 0x85EBCA6Bu + (uint)pass * 0xC2B2AE35u);

    /// <summary>16 random bits for column <paramref name="x"/>, using only 16-bit arithmetic.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ushort At(uint rowSeed, int x)
    {
        ushort h = (ushort)(x + rowSeed);
        h ^= (ushort)(h >> 8);
        h *= Multiplier1;
        h ^= (ushort)(h >> 7);
        h ^= (ushort)(rowSeed >> 16);
        h *= Multiplier2;
        h ^= (ushort)(h >> 9);
        return h;
    }

    /// <summary>
    /// The 2x2 block offset for a tick. Four consecutive ticks starting at a multiple of four always
    /// use all four offsets, in an order that varies from group to group.
    /// </summary>
    public static (int X, int Y) BlockOffset(uint seed, long tick)
    {
        uint offset = ((uint)tick & 3) ^ (Mix(seed ^ (uint)(tick >> 2)) >> 30);
        return ((int)(offset & 1), (int)(offset >> 1));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Mix(uint h)
    {
        h ^= h >> 16;
        h *= 0x85EBCA6Bu;
        h ^= h >> 13;
        h *= 0xC2B2AE35u;
        h ^= h >> 16;
        return h;
    }
}
