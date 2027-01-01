using FallingSand.Core;

namespace FallingSand.Readable;

/// <summary>Sixteen random bits, with a name for each use. Uses that overlap never matter to each other.</summary>
public readonly struct Roll(ushort bits)
{
    // Movement in any direction
    public bool Allows(int speed) => speed > 0 && speed >= (bits & 15);

    // Changes on the cell's own account
    public bool Gravity => (bits & 3) == 0;
    public bool Drag(byte rarity) => (bits >> 2 & rarity) == 0;
    public bool PhaseChange(byte rarity) => (bits & rarity) == 0;
    public bool SmallHeatLoss => (bits >> 9 & 15) == 0;

    /// <summary>Added before a heat loss is rounded down to an even number, so that it is right on average.</summary>
    public int HeatRounding => bits >> 13 & 1;

    public bool OtherOutcome => (bits >> 8 & 1) != 0;
    public bool Wander => (bits >> 12 & 7) == 0;
    public int WanderSign => (bits >> 15) != 0 ? 1 : -1;

    // Vertical and horizontal meetings
    public bool PushThroughLiquid => (bits >> 4 & 1) != 0;
    public int Sign => (bits >> 5 & 1) != 0 ? 1 : -1;
    public bool Friction => (bits >> 6 & 1) != 0;
    public bool Settle => (bits >> 7 & 3) == 0;
    public bool Splash => (bits >> 9 & 7) == 0;
    public bool DissolveInWater => (bits >> 10 & 15) == 0;
    public bool DissolveInIce => (bits >> 10 & 63) == 0;
    public int ShockLoss => (bits >> 10 & 7) == 0 ? 1 : 0;
    public bool Breaks(byte fragility) => (bits >> 6 & fragility) != 0;
    public bool Corrodes(byte rarity) => (bits >> 6 & rarity) == 0;
    public bool AcidIsSpent => (bits & 7) == 0;
    public bool Dilutes => (bits >> 10) == 0;
    public bool Ignites => (bits >> 6 & 15) == 0;
    public bool RustsInWater => (bits >> 6) == 0;
    public bool RustsInSalt => (bits >> 6 & 63) == 0;
    public bool Drinks => (bits >> 6 & 15) == 0;
    public bool Grows(byte rarity) => (bits >> 6 & rarity) == 0;
    public bool Clones => (bits >> 6 & 15) == 0;
    public bool Sets => (bits >> 3) == 0;
    public int Shade => bits >> 15;
    public bool Convection => (bits >> 13 & 1) != 0;

    // Air pressure
    public bool Cracks => (bits & 3) == 0;

    // Diagonal meetings
    public bool KineticSlide => (bits & 3) != 0;
    public bool StaticSlide => (bits & 15) == 0;
    public bool SlideThroughLiquid => (bits >> 6 & 1) != 0;

    /// <summary>True with probability <paramref name="percent"/>/100. Used by reactions.</summary>
    public bool Chance(int percent) => (bits >> 4) * 100 < percent * 4096;
}

public static class Speed
{
    public static sbyte Clamp(int speed) => (sbyte)Math.Clamp(speed, -Cell.MaxSpeed, Cell.MaxSpeed);

    /// <summary>One step closer to <paramref name="target"/>.</summary>
    public static sbyte Approach(int speed, int target) => (sbyte)(speed + Math.Sign(target - speed));
}
