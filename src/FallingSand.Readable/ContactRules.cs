using FallingSand.Core;

namespace FallingSand.Readable;

/// <summary>
/// What particular elements do to a neighbour: explosions push, break and set off, salt and acid dissolve,
/// sparks jump, iron rusts, plants grow, dust turns to mud, concrete sets, clones copy and voids swallow.
/// </summary>
public sealed class ContactRules(ElementSet elements)
{
    private const int GrowthCost = 4, DrinkSize = 8, MaxWater = 15;
    private static readonly short AcidHeat = 60 * Heat.UnitsPerDegree;

    /// <summary>First one cell acts on the other, then the reverse.</summary>
    public void Touch(ref Cell topOrLeft, ref Cell bottomOrRight, bool isVertical, Roll roll)
    {
        Act(ref topOrLeft, ref bottomOrRight, isVertical, direction: 1, roll);
        Act(ref bottomOrRight, ref topOrLeft, isVertical, direction: -1, roll);
    }

    /// <param name="direction">Where <paramref name="other"/> is: 1 for below or right, -1 for above or left.</param>
    private void Act(ref Cell self, ref Cell other, bool isVertical, int direction, Roll roll)
    {
        switch (self.Element)
        {
            case ElementId.Blast:
                if (elements[other].Material.IsExplosive) other.Heat = Heat.Max;
                Break(ref self, ref other, isVertical, direction, roll);
                if (elements[other] is MovableElement && other.Element != ElementId.Blast)
                    Throw(ref other, isVertical, direction * Cell.MaxSpeed);
                break;
            case ElementId.Salt when isVertical:
                Dissolve(ref self, ref other, roll);
                break;
            case ElementId.Dust when isVertical && other.Element == ElementId.Water:
                Become(ref self, ElementId.Mud);
                Become(ref other, ElementId.Mud);
                break;
            case ElementId.Cement when other.Element == ElementId.Water:
                Become(ref self, ElementId.WetConcrete);
                Become(ref other, ElementId.WetConcrete);
                break;
            case ElementId.WetConcrete:
                // Not in mid-air, so that it can be poured.
                if (self.Vy == 0 && roll.Sets) Become(ref self, ElementId.Concrete);
                break;
            case ElementId.Acid:
                Corrode(ref self, ref other, roll);
                break;
            case ElementId.Plant:
                Live(ref self, ref other, isVertical, direction, roll);
                break;
            case ElementId.Battery:
                if (Conducts(other) && other.Vx == 0) other.Vx = Charge.Full;
                break;
            case ElementId.Clone:
                Copy(ref self, ref other, roll);
                break;
            case ElementId.Void:
                if (elements[other] is MovableElement) other = default;
                break;
            default:
                if (elements[self].Material.IsDebris && SpeedOf(self, isVertical) * direction >= Material.ShockSpeed)
                    Break(ref self, ref other, isVertical, direction, roll);
                if (Conducts(self) && Charge.IsLive(self.Vx)) Spark(self, ref other, roll);
                if (self.Element == ElementId.Iron) Rust(ref self, other, roll);
                break;
        }
    }

    /// <summary>Air pressure breaks the cell, and pushes the piece towards the side with less.</summary>
    public void Crack(ref Cell cell, int strain, int pushX, int pushY, Roll roll)
    {
        Material material = elements[cell].Material;
        if (material.Strength == 0 || strain < material.Strength * AirRules.PressureUnit || !roll.Cracks) return;
        Become(ref cell, material.BreaksInto);
        bool isSideways = Math.Abs(pushX) >= Math.Abs(pushY);
        Throw(ref cell, !isSideways, Math.Sign(isSideways ? pushX : pushY) * AirRules.CrackSpeed);
    }

    /// <summary>What hits stops, and the broken piece flies on, one step slower.</summary>
    private void Break(ref Cell self, ref Cell other, bool isVertical, int direction, Roll roll)
    {
        Material material = elements[other].Material;
        if (!roll.Breaks(material.Fragility)) return;
        int speed = SpeedOf(self, isVertical);
        Become(ref other, material.BreaksInto);
        Throw(ref other, isVertical, speed - direction);
        Throw(ref self, isVertical, 0);
    }

    /// <summary>A grain of salt and a cell of water become two of brine. Ice works too, only slower, and melts that way.</summary>
    private static void Dissolve(ref Cell salt, ref Cell water, Roll roll)
    {
        if (water.Element == ElementId.Water && roll.DissolveInWater || water.Element == ElementId.Ice && roll.DissolveInIce)
        {
            salt.Element = water.Element = ElementId.Brine;
            salt.Settled = water.Settled = false;
        }
    }

    /// <summary>Acid eats its neighbour, gets warm and is used up in the end. Water thins it out.</summary>
    private void Corrode(ref Cell acid, ref Cell other, Roll roll)
    {
        if (other.Element is ElementId.Water or ElementId.Brine)
        {
            if (roll.Dilutes) acid.Element = ElementId.Water;
            return;
        }
        byte rarity = elements[other].Material.AcidRarity;
        if (rarity == 0 || !roll.Corrodes(rarity)) return;
        Become(ref other, ElementId.Empty);
        acid.Heat = Math.Min((short)(acid.Heat + AcidHeat), Heat.Max);
        if (roll.AcidIsSpent) Become(ref acid, ElementId.Empty);
    }

    private bool Conducts(in Cell cell) =>
        elements[cell].Material.IsConductor && (cell.Element != ElementId.Switch || cell.Shade == 1);

    /// <summary>A fresh clone copies the first thing that moves into it, from then on into all empty space it touches.</summary>
    private void Copy(ref Cell clone, ref Cell other, Roll roll)
    {
        byte source = Clone.SourceOf(clone);
        if (source == ElementId.Empty)
        {
            if (elements[other] is MovableElement) clone = Clone.Of(other.Element, clone.Heat);
        }
        else if (other.IsEmpty && roll.Clones)
            other = new Cell(source, roll.Shade, elements[new Cell(source)].Material.InitialHeat);
    }

    private void Spark(in Cell self, ref Cell other, Roll roll)
    {
        // Together with N-silicon, P-silicon lets sparks through one way only.
        if (self.Element == ElementId.NSilicon && other.Element == ElementId.PSilicon) return;
        if (Conducts(other) && other.Vx == 0) other.Vx = Charge.Full;
        else if (elements[other].Material.IsIgnitable && roll.Ignites) other.Heat = Math.Max(other.Heat, Materials.FlameHeat);
    }

    private static void Rust(ref Cell iron, in Cell other, Roll roll)
    {
        if (other.Element == ElementId.Water && roll.RustsInWater
            || other.Element is ElementId.Brine or ElementId.Salt && roll.RustsInSalt) Become(ref iron, ElementId.Rust);
    }

    /// <summary>Plants drink from water and mud, pass water on to each other, mostly upward, and use it to grow into empty space.</summary>
    private static void Live(ref Cell plant, ref Cell other, bool isVertical, int direction, Roll roll)
    {
        bool isUp = isVertical && direction < 0;
        switch (other.Element)
        {
            case ElementId.Water or ElementId.Mud when plant.Vx < DrinkSize && roll.Drinks:
                Become(ref other, other.Element == ElementId.Mud ? ElementId.Dust : ElementId.Empty);
                plant.Vx += DrinkSize;
                break;
            case ElementId.Plant:
                bool gives = isUp ? plant.Vx > 0 && other.Vx < MaxWater : !isVertical && plant.Vx > other.Vx + 1;
                if (!gives) break;
                plant.Vx--;
                other.Vx++;
                break;
            case ElementId.Empty when plant.Vx >= GrowthCost && roll.Grows(isUp ? (byte)31 : (byte)255):
                other = new Cell(ElementId.Plant, roll.Shade, other.Heat);
                plant.Vx -= GrowthCost;
                break;
        }
    }

    /// <summary>A spark fades and warms the metal it is in.</summary>
    public void FadeCharge(ref Cell cell)
    {
        Material material = elements[cell].Material;
        if (!material.IsConductor || cell.Vx == 0) return;
        if (Charge.IsLive(cell.Vx)) cell.Heat = (short)Math.Min(cell.Heat + material.Resistance, Heat.Max);
        cell.Vx--;
    }

    private static int SpeedOf(in Cell cell, bool isVertical) => isVertical ? cell.Vy : cell.Vx;

    private static void Throw(ref Cell cell, bool isVertical, int speed)
    {
        if (isVertical) cell.Vy = (sbyte)speed;
        else cell.Vx = (sbyte)speed;
        cell.Settled = false;
    }

    /// <summary>Another element in the same place, at rest and just as warm.</summary>
    private static void Become(ref Cell cell, byte element) => cell = new Cell(element, cell.Shade, cell.Heat);
}
