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

    /// <summary>What walls break into.</summary>
    public const byte Rubble = 12;

    public const byte Copper = 13;
    public const byte MoltenCopper = 14;

    /// <summary>Conducts while it is closed, which its shade tells: 0 for open, 1 for closed.</summary>
    public const byte Switch = 15;

    /// <summary>
    /// What lies outside the world. An open switch is solid, conducts neither heat nor current and withstands
    /// everything, which is just what the edge needs.
    /// </summary>
    public const byte Boundary = Switch;

    public const byte Lead = 16;
    public const byte MoltenLead = 17;
    public const byte Mercury = 18;
    public const byte Salt = 19;
    public const byte Brine = 20;
    public const byte Gunpowder = 21;
    public const byte Tnt = 22;
    public const byte Nitroglycerin = 23;
    public const byte Fuse = 24;

    /// <summary>What wood breaks into.</summary>
    public const byte Splinters = 25;

    public const byte Rust = 26;

    // From here on: elements that do something to a neighbour even if both are at rest and at ambient temperature.
    public const byte FirstInitiator = Iron;
    public const byte Iron = 27;

    /// <summary>The short-lived gas of an explosion.</summary>
    public const byte Blast = 28;

    public const byte Acid = 29;
    public const byte Plant = 30;
    public const byte Battery = 31;

    // The fast solvers do more work where these occur, so the most common elements should stay below 32.
    public const byte Glass = 32;
    public const byte MoltenGlass = 33;

    /// <summary>Dust and water.</summary>
    public const byte Mud = 34;

    /// <summary>The dry powder.</summary>
    public const byte Cement = 35;

    /// <summary>Cement and water. Sets into <see cref="Concrete"/>.</summary>
    public const byte WetConcrete = 36;

    public const byte Concrete = 37;

    /// <summary>Flammable gas.</summary>
    public const byte Gas = 38;

    /// <summary>Blows as long as it gets sparks. There is one element for each direction.</summary>
    public const byte FanRight = 39;
    public const byte FanLeft = 40;
    public const byte FanUp = 41;
    public const byte FanDown = 42;

    // The elements from here on follow The Powder Toy.

    /// <summary>Fills the empty space around it with copies of one element. See <see cref="Core.Clone"/>.</summary>
    public const byte Clone = 43;

    /// <summary>Swallows whatever moves into it.</summary>
    public const byte Void = 44;

    public const byte Diamond = 45;
    public const byte Insulator = 46;

    /// <summary>Takes sparks from any conductor except <see cref="NSilicon"/>. The two side by side are a diode.</summary>
    public const byte PSilicon = 47;

    public const byte NSilicon = 48;
    public const byte Coal = 49;

    /// <summary>What coal breaks into.</summary>
    public const byte BrokenCoal = 50;

    public const byte Wax = 51;
    public const byte MoltenWax = 52;
    public const byte LiquidNitrogen = 53;
    public const byte Thermite = 54;
    public const byte Titanium = 55;

    /// <summary>Built-in ids are below this, which is what fits in the fast solvers' cells.</summary>
    public const int Limit = 64;
}

/// <summary>One grid cell, and the common currency between all solvers.</summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public record struct Cell
{
    public const int MaxSpeed = 15;
    private const byte SettledFlag = 0b10;
    private const byte ShadeMask = 0b01;

    public byte Element;

    /// <summary>
    /// Horizontal velocity, -15..15. Positive is right. Solids do not move, so they use the field for something
    /// else: electric charge in conductors (see <see cref="Core.Charge"/>), and stored water in plants.
    /// </summary>
    public sbyte Vx;

    /// <summary>Vertical velocity, -15..15. Positive is down.</summary>
    public sbyte Vy;

    private byte _flags;

    private short _heat;

    public Cell(byte element, int shade = 0, short heat = 0)
    {
        Element = element;
        _flags = (byte)(shade & ShadeMask);
        Heat = heat;
    }

    /// <summary>
    /// Temperature relative to the surroundings; see <see cref="Core.Heat"/>. Zero is ambient. Always an even number,
    /// because the fast solvers need the lowest bit for something else.
    /// </summary>
    public short Heat
    {
        readonly get => _heat;
        set => _heat = (short)(value & ~1);
    }

    /// <summary>At rest and held by static friction. A settled cell always has zero velocity.</summary>
    public bool Settled
    {
        readonly get => (_flags & SettledFlag) != 0;
        set => _flags = (byte)(value ? _flags | SettledFlag : _flags & ~SettledFlag);
    }

    /// <summary>Colour variation, 0 or 1. It travels with the grain. Only cosmetic, except in switches.</summary>
    public readonly int Shade => _flags & ShadeMask;

    public readonly bool IsEmpty => Element == ElementId.Empty;

    /// <summary>Index into a palette that holds two shades per element.</summary>
    public readonly int PaletteIndex => Element * 2 + Shade;
}

/// <summary>
/// A spark in a conductor counts down from <see cref="Full"/> to 0. While it is live it jumps to neighbours
/// that hold no charge. The remaining ticks keep it from jumping straight back.
/// </summary>
public static class Charge
{
    public const sbyte Full = 8;
    public const int Spent = 4;

    public static bool IsLive(int charge) => charge > Spent;
}

/// <summary>
/// What a clone copies. The element id is stored where solids have no use for the bits: the lower five in
/// <see cref="Cell.Vx"/>, which may therefore be -16 here, and the sixth in the shade. 0 means nothing yet.
/// </summary>
public static class Clone
{
    public static byte SourceOf(in Cell clone) => (byte)(clone.Vx & 31 | clone.Shade << 5);

    /// <summary>A clone that makes copies of <paramref name="source"/>.</summary>
    public static Cell Of(byte source, short heat = 0) =>
        new(ElementId.Clone, source >> 5, heat) { Vx = (sbyte)((source & 31) - (source & 16) * 2) };

    /// <summary>Whether a clone can be told to copy the element. By itself it only picks up what moves.</summary>
    public static bool CanCopy(byte element) => element is not (ElementId.Empty or ElementId.Clone or ElementId.Void or ElementId.Switch);
}

/// <summary>
/// Heat is stored in sixteenths of a degree above an ambient temperature of 20 degrees Celsius, in steps of two.
/// </summary>
public static class Heat
{
    public const int UnitsPerDegree = 16;
    public const int AmbientCelsius = 20;

    /// <summary>The coldest and hottest cells allowed. Differences between them must fit in 16 bits.</summary>
    public const short Min = -200 * UnitsPerDegree, Max = 1300 * UnitsPerDegree;

    /// <summary>
    /// Empty space holds this much less heat than anything else, as a power of two: when it gains 16 degrees,
    /// what warmed it loses 1.
    /// </summary>
    public const int AirCapacityShift = 4;

    public static short FromCelsius(int degrees) =>
        (short)Math.Clamp((degrees - AmbientCelsius) * UnitsPerDegree, Min, Max);

    public static double ToCelsius(int heat) => AmbientCelsius + (double)heat / UnitsPerDegree;
}
