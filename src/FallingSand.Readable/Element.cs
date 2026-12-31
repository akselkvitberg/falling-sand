using FallingSand.Core;

namespace FallingSand.Readable;

/// <summary>
/// What a cell can be made of. An element describes behaviour only; everything that differs from
/// grain to grain lives in <see cref="Cell"/>.
/// </summary>
public abstract class Element(byte id, string name, int density)
{
    public byte Id { get; } = id;
    public string Name { get; } = name;

    /// <summary>Heavier movable elements displace lighter ones.</summary>
    public int Density { get; } = density;

    public bool IsEmpty => Id == ElementId.Empty;

    /// <summary>True if <paramref name="other"/> gives way when a cell of this element pushes into it.</summary>
    public bool CanDisplace(Element other) =>
        this is MovableElement && (other.IsEmpty || other is MovableElement && other.Density < Density);
}

/// <summary>An element that never moves: walls, and empty space.</summary>
public sealed class StaticElement(byte id, string name, int density) : Element(id, name, density);

/// <summary>An element that falls. The passes decide where cells meet; this decides how they respond.</summary>
public abstract class MovableElement(byte id, string name, int density) : Element(id, name, density)
{
    /// <summary>Slowest downward speed that counts as an impact instead of resting contact.</summary>
    protected const int ImpactThreshold = 3;

    public required int TerminalSpeed { get; init; }

    /// <summary>Sideways speed gained by sliding off an edge.</summary>
    public required int SlideSpeed { get; init; }

    /// <summary>Whether air resistance takes one step off the sideways speed this tick.</summary>
    public abstract bool FeelsDrag(Roll roll);

    /// <summary>Landed on something at rest. Vertical speed has already been cleared.</summary>
    public abstract void OnLanded(ref Cell self, ref Cell below, int impact, Roll roll);

    /// <summary>Decides whether to slide down a slope that is open for sliding.</summary>
    public abstract bool WantsToSlide(in Cell self, bool throughFluid, Roll roll);

    /// <summary>Moved sideways into something that did not give way.</summary>
    public abstract void OnBlockedSideways(ref Cell self, ref Cell obstacle);
}

/// <summary>Grains with friction: they pile up, hold a slope and avalanche.</summary>
public class Powder(byte id, string name, int density) : MovableElement(id, name, density)
{
    private const int HardImpact = 6;

    public override bool FeelsDrag(Roll roll) => roll.PowderDrag;

    public override void OnLanded(ref Cell self, ref Cell below, int impact, Roll roll)
    {
        if (impact >= ImpactThreshold)
        {
            self.Vx = Speed.Clamp(self.Vx + roll.Sign * (impact >> 2));
            if (impact >= HardImpact && below.Element == Id)
                below.Settled = false;
            return;
        }

        if (roll.Friction) self.Vx = Speed.Damp(self.Vx);
        if (self.Vx == 0 && roll.Settle) self.Settled = true;
    }

    public override bool WantsToSlide(in Cell self, bool throughFluid, Roll roll) =>
        (self.Settled ? roll.StaticSlide : roll.KineticSlide) && (!throughFluid || roll.SlideThroughFluid);

    public override void OnBlockedSideways(ref Cell self, ref Cell obstacle)
    {
        if (Math.Abs(self.Vx) >= ImpactThreshold && obstacle.Element == Id)
            obstacle.Settled = false;
        self.Vx = 0;
    }
}

/// <summary>Flows sideways, splashes, bounces and transmits pressure.</summary>
public class Liquid(byte id, string name, int density) : MovableElement(id, name, density)
{
    private const int SplashImpact = 8;

    /// <summary>Speed at which liquid is squeezed out of an opening by liquid above it.</summary>
    public int PressureSpeed { get; init; } = 8;

    public override void OnLanded(ref Cell self, ref Cell below, int impact, Roll roll)
    {
        if (impact >= ImpactThreshold)
        {
            self.Vx = Speed.Clamp(self.Vx + roll.Sign * (impact >> 1));
            if (impact >= SplashImpact && roll.Splash) self.Vy = (sbyte)-(impact >> 1);
            return;
        }

        if (self.Vx == 0 && roll.Settle) self.Settled = true;
    }

    public override bool FeelsDrag(Roll roll) => roll.LiquidDrag;

    public override bool WantsToSlide(in Cell self, bool throughFluid, Roll roll) => true;

    public override void OnBlockedSideways(ref Cell self, ref Cell obstacle) => self.Vx = (sbyte)-self.Vx;
}
