namespace FallingSand.Core;

/// <summary>Air speed at one place, in the same unit as <see cref="Cell.Vx"/>.</summary>
public readonly record struct Wind(sbyte X, sbyte Y);

/// <summary>
/// Constants and arithmetic of the air simulation. It uses whole numbers only, because processors and
/// GPUs round fractions differently and the solvers must agree exactly. Divisions round towards zero,
/// so that there is no drift in any direction.
/// </summary>
public static class AirRules
{
    /// <summary>An air cell covers 4x4 grid cells.</summary>
    public const int CellSize = 4;

    /// <summary>The air moves on before every fourth tick.</summary>
    public const int TicksPerStep = 4;

    /// <summary>An air cell with at least this many of its 16 grid cells filled blocks the air.</summary>
    public const int BlockingCells = 8;

    public const int Limit = 8191;
    public const int MaxBuoyancy = 256;
    /// <summary>See <see cref="Material.Pressure"/>.</summary>
    public const int PressureUnit = 64;

    public static int Clamp(int value) => Math.Clamp(value, -Limit, Limit);

    public static int Half(int value) => value / 2;

    /// <summary>Loses 1/32 and at least 1, so that everything reaches exactly zero in the end.</summary>
    public static int Damp(int value) => value - Math.Sign(value) * ((Math.Abs(value) >> 5) + 1);

    /// <summary>Converts the air speeds at two opposite sides of an air cell to the speed felt by grains.</summary>
    public static sbyte ToWind(int side, int oppositeSide) => (sbyte)Math.Clamp((side + oppositeSide) / 512, -Cell.MaxSpeed, Cell.MaxSpeed);
}
