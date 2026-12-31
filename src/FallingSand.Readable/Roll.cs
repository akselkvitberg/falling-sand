using FallingSand.Core;

namespace FallingSand.Readable;

/// <summary>Sixteen random bits, with a name for each use. Uses that overlap never occur together.</summary>
public readonly struct Roll(ushort bits)
{
    // All passes
    public bool Allows(int speed) => speed > 0 && speed >= (bits & 15);

    // Forces
    public bool Gravity => (bits & 3) == 0;
    public bool PowderDrag => (bits >> 2 & 31) == 0;
    public bool LiquidDrag => (bits >> 2 & 127) == 0;

    // Vertical and horizontal
    public bool PushThroughFluid => (bits >> 4 & 1) != 0;
    public int Sign => (bits >> 5 & 1) != 0 ? 1 : -1;
    public bool Friction => (bits >> 6 & 1) != 0;
    public bool Settle => (bits >> 7 & 3) == 0;
    public bool Splash => (bits >> 9 & 7) == 0;

    // Diagonal
    public bool KineticSlide => (bits & 3) != 0;
    public bool StaticSlide => (bits & 15) == 0;
    public bool SlideThroughFluid => (bits >> 6 & 1) != 0;

    /// <summary>True with probability <paramref name="percent"/>/100. Used by reactions.</summary>
    public bool Chance(int percent) => (bits >> 4) * 100 < percent * 4096;
}

public static class Speed
{
    public static sbyte Clamp(int speed) => (sbyte)Math.Clamp(speed, -Cell.MaxSpeed, Cell.MaxSpeed);

    /// <summary>One step closer to standing still.</summary>
    public static sbyte Damp(int speed) => (sbyte)(speed - Math.Sign(speed));
}
