using FallingSand.Core;

namespace FallingSand.Readable;

/// <summary>
/// What a cell can be made of. The numbers are in <see cref="Core.Material"/>; subclasses add the
/// behaviour. Everything that differs from grain to grain lives in <see cref="Cell"/>.
/// </summary>
public abstract class Element(Material material)
{
    public Material Material { get; } = material;
    public byte Id => Material.Id;
    public string Name => Material.Name;
    public bool IsEmpty => Id == ElementId.Empty;

    /// <summary>True if <paramref name="other"/> gives way when a cell of this element pushes into it.</summary>
    public bool CanDisplace(Element other) =>
        this is MovableElement
        && (other.IsEmpty || other is MovableElement && other.Material.Density < Material.Density);

    /// <summary>Creates the behaviour that suits a material's kind.</summary>
    public static Element Create(Material material) => material.Kind switch
    {
        Kind.Powder => new Powder(material),
        Kind.Liquid => new Liquid(material),
        Kind.Gas => new Gas(material),
        _ => new StaticElement(material),
    };
}

/// <summary>An element that never moves: walls, and empty space.</summary>
public sealed class StaticElement(Material material) : Element(material);

/// <summary>An element that moves. The passes decide where cells meet; this decides how they respond.</summary>
public abstract class MovableElement(Material material) : Element(material)
{
    /// <summary>Slowest downward speed that counts as an impact instead of resting contact.</summary>
    protected const int ImpactThreshold = 3;

    /// <summary>One step of gravity, or of buoyancy for gases.</summary>
    public virtual int Accelerate(int vy) => vy < Material.TerminalSpeed ? vy + 1 : vy;

    /// <summary>Landed on something at rest. Vertical speed has already been cleared.</summary>
    public abstract void OnLanded(ref Cell self, ref Cell below, int impact, Roll roll);

    /// <summary>Was moving up and hit something. Vertical speed has already been cleared.</summary>
    public virtual void OnBumped(ref Cell self, Roll roll) { }

    /// <summary>Decides whether to slide down a slope that is open for sliding.</summary>
    public virtual bool WantsToSlide(in Cell self, bool throughLiquid, Roll roll) => false;

    /// <summary>Moved sideways into something that did not give way.</summary>
    public abstract void OnBlockedSideways(ref Cell self, ref Cell obstacle);
}

/// <summary>Grains with friction: they pile up, hold a slope and avalanche.</summary>
public class Powder(Material material) : MovableElement(material)
{
    private const int HardImpact = 6;

    public override void OnLanded(ref Cell self, ref Cell below, int impact, Roll roll)
    {
        if (impact >= ImpactThreshold)
        {
            self.Vx = Speed.Clamp(self.Vx + roll.Sign * (impact >> 2));
            if (impact >= HardImpact && below.Element == Id)
                below.Settled = false;
            return;
        }

        if (roll.Friction) self.Vx = Speed.Approach(self.Vx, 0);
        // Salt stays awake, so that it notices when water arrives.
        if (self.Vx == 0 && Id != ElementId.Salt && roll.Settle) self.Settled = true;
    }

    public override bool WantsToSlide(in Cell self, bool throughLiquid, Roll roll) =>
        (self.Settled ? roll.StaticSlide : roll.KineticSlide)
        && (!throughLiquid || Material.IsHeavy || roll.SlideThroughLiquid);

    public override void OnBlockedSideways(ref Cell self, ref Cell obstacle)
    {
        if (Math.Abs(self.Vx) >= ImpactThreshold && obstacle.Element == Id)
            obstacle.Settled = false;
        self.Vx = 0;
    }
}

/// <summary>Liquids and gases: they bounce off obstacles and pass speed on to their own kind.</summary>
public abstract class Fluid(Material material) : MovableElement(material)
{
    public override void OnBlockedSideways(ref Cell self, ref Cell obstacle) => self.Vx = (sbyte)-self.Vx;
}

/// <summary>Flows sideways, splashes and transmits pressure.</summary>
public class Liquid(Material material) : Fluid(material)
{
    private const int SplashImpact = 8;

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

    public override bool WantsToSlide(in Cell self, bool throughLiquid, Roll roll) => true;
}

/// <summary>Rises, spreads out under ceilings and never comes to rest.</summary>
public class Gas(Material material) : Fluid(material)
{
    private const int CeilingSpreadSpeed = 3;

    public override int Accelerate(int vy) => vy > -Material.TerminalSpeed ? vy - 1 : vy;

    public override void OnLanded(ref Cell self, ref Cell below, int impact, Roll roll) { }

    public override void OnBumped(ref Cell self, Roll roll)
    {
        if (self.Vx == 0) self.Vx = (sbyte)(roll.Sign * CeilingSpreadSpeed);
    }
}
