using FallingSand.Core;

namespace FallingSand.Readable;

/// <summary>What particular elements do to each other on contact: explosions push and set off other explosives, and salt dissolves.</summary>
public sealed class ContactRules(ElementSet elements)
{
    public void TouchVertically(ref Cell top, ref Cell bottom, Roll roll)
    {
        Dissolve(ref top, ref bottom, roll);
        Dissolve(ref bottom, ref top, roll);
        SetOff(ref top, ref bottom);

        if (IsPushedBy(bottom, top)) Push(ref top, top.Vx, -Cell.MaxSpeed);
        else if (IsPushedBy(top, bottom)) Push(ref bottom, bottom.Vx, Cell.MaxSpeed);
    }

    public void TouchHorizontally(ref Cell left, ref Cell right)
    {
        SetOff(ref left, ref right);
        if (IsPushedBy(left, right)) Push(ref right, Cell.MaxSpeed, right.Vy);
        else if (IsPushedBy(right, left)) Push(ref left, -Cell.MaxSpeed, left.Vy);
    }

    /// <summary>A grain of salt and a cell of water become two of brine. Ice works too, only slower, and melts that way.</summary>
    private static void Dissolve(ref Cell salt, ref Cell water, Roll roll)
    {
        if (salt.Element != ElementId.Salt) return;
        if (water.Element == ElementId.Water && roll.DissolveInWater || water.Element == ElementId.Ice && roll.DissolveInIce)
        {
            salt.Element = water.Element = ElementId.Brine;
            salt.Settled = water.Settled = false;
        }
    }

    private void SetOff(ref Cell a, ref Cell b)
    {
        if (a.Element == ElementId.Blast && elements[b].Material.IsExplosive) b.Heat = Heat.Max;
        if (b.Element == ElementId.Blast && elements[a].Material.IsExplosive) a.Heat = Heat.Max;
    }

    private bool IsPushedBy(in Cell blast, in Cell other) =>
        blast.Element == ElementId.Blast && other.Element != ElementId.Blast && elements[other] is MovableElement;

    private static void Push(ref Cell cell, int vx, int vy)
    {
        cell.Vx = (sbyte)vx;
        cell.Vy = (sbyte)vy;
        cell.Settled = false;
    }
}
