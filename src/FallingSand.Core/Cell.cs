using System.Runtime.InteropServices;

namespace FallingSand.Core;

/// <summary>The built-in element ids. <see cref="Materials"/> describes how each one behaves.</summary>
public static class ElementId
{
    public const byte Empty = 0;
    public const byte Water = 1;
    public const byte Sand = 2;
    public const byte Wall = 3;
    public const byte Steam = 4;
    public const byte Dust = 5;
    public const byte Fire = 6;
    public const byte Lava = 7;
    public const byte Stone = 8;
    public const byte Ice = 9;
    public const byte Wood = 10;
    public const byte Oil = 11;
    public const byte Iron = 12;
    public const byte Copper = 13;
    public const byte MoltenCopper = 14;

    /// <summary>What lies outside the world: like wall, but it does not conduct heat.</summary>
    public const byte Boundary = 15;

    public const byte Lead = 16;
    public const byte MoltenLead = 17;
    public const byte Mercury = 18;
    public const byte Salt = 19;
    public const byte Brine = 20;
    public const byte Gunpowder = 21;
    public const byte Tnt = 22;
    public const byte Nitroglycerin = 23;
    public const byte Fuse = 24;

    /// <summary>The short-lived gas of an explosion.</summary>
    public const byte Blast = 25;

    /// <summary>What walls break into.</summary>
    public const byte Rubble = 26;

    /// <summary>What wood breaks into.</summary>
    public const byte Splinters = 27;

    /// <summary>Built-in ids are below this, which is what fits in the fast solvers' cells.</summary>
    public const int Limit = 32;
}

/// <summary>One grid cell, and the common currency between all solvers.</summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public record struct Cell
{
    public const int MaxSpeed = 15;
    private const byte SettledFlag = 0b10;
    private const byte ShadeMask = 0b01;

    public byte Element;

    /// <summary>Horizontal velocity, -15..15. Positive is right.</summary>
    public sbyte Vx;

    /// <summary>Vertical velocity, -15..15. Positive is down.</summary>
    public sbyte Vy;

    private byte _flags;

    /// <summary>Temperature relative to the surroundings; see <see cref="Core.Heat"/>. Zero is ambient.</summary>
    public short Heat;

    public Cell(byte element, int shade = 0, short heat = 0)
    {
        Element = element;
        _flags = (byte)(shade & ShadeMask);
        Heat = heat;
    }

    /// <summary>At rest and held by static friction. A settled cell always has zero velocity.</summary>
    public bool Settled
    {
        readonly get => (_flags & SettledFlag) != 0;
        set => _flags = (byte)(value ? _flags | SettledFlag : _flags & ~SettledFlag);
    }

    /// <summary>Cosmetic colour variation, 0 or 1. It travels with the grain.</summary>
    public readonly int Shade => _flags & ShadeMask;

    public readonly bool IsEmpty => Element == ElementId.Empty;

    /// <summary>Index into a palette that holds two shades per element.</summary>
    public readonly int PaletteIndex => Element * 2 + Shade;
}

/// <summary>Heat is stored in sixteenths of a degree above an ambient temperature of 20 degrees Celsius.</summary>
public static class Heat
{
    public const int UnitsPerDegree = 16;
    public const int AmbientCelsius = 20;

    /// <summary>The coldest and hottest cells allowed. Differences between them must fit in 16 bits.</summary>
    public const short Min = -200 * UnitsPerDegree, Max = 1300 * UnitsPerDegree;

    public static short FromCelsius(int degrees) =>
        (short)Math.Clamp((degrees - AmbientCelsius) * UnitsPerDegree, Min, Max);

    public static double ToCelsius(int heat) => AmbientCelsius + (double)heat / UnitsPerDegree;
}
