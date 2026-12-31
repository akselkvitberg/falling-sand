using System.Runtime.InteropServices;

namespace FallingSand.Core;

/// <summary>The built-in element ids. They are ordered by density, which the fast solvers rely on.</summary>
public static class ElementId
{
    public const byte Empty = 0;
    public const byte Water = 1;
    public const byte Sand = 2;
    public const byte Wall = 3;
}

/// <summary>One grid cell. Four bytes, and the common currency between all solvers.</summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public record struct Cell
{
    public const int MaxSpeed = 15;
    private const byte SettledFlag = 0b100;
    private const byte ShadeMask = 0b011;

    public byte Element;

    /// <summary>Horizontal velocity, -15..15. Positive is right.</summary>
    public sbyte Vx;

    /// <summary>Vertical velocity, -15..15. Positive is down.</summary>
    public sbyte Vy;

    private byte _flags;

    public Cell(byte element, int shade = 0)
    {
        Element = element;
        _flags = (byte)(shade & ShadeMask);
    }

    /// <summary>At rest and held by static friction. A settled cell always has zero velocity.</summary>
    public bool Settled
    {
        readonly get => (_flags & SettledFlag) != 0;
        set => _flags = (byte)(value ? _flags | SettledFlag : _flags & ~SettledFlag);
    }

    /// <summary>Cosmetic colour variation, 0..3. It travels with the grain.</summary>
    public readonly int Shade => _flags & ShadeMask;

    public readonly bool IsEmpty => Element == ElementId.Empty;

    /// <summary>Index into a palette that holds four shades per element.</summary>
    public readonly int PaletteIndex => Element * 4 + Shade;
}
