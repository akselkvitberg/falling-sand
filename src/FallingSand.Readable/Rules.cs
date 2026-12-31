using FallingSand.Core;

namespace FallingSand.Readable;

/// <summary>The rules: what happens to a cell on its own, and when cells meet.</summary>
public sealed class Rules(ElementSet elements)
{
    private const int MaxSinkSpeed = 6;

    /// <summary>Gravity and drag.</summary>
    public void ApplyForces(ref Cell cell, Roll roll)
    {
        if (cell.Settled || elements[cell] is not MovableElement element) return;
        if (roll.Gravity) cell.Vy = (sbyte)Math.Min(cell.Vy + 1, element.TerminalSpeed);
        if (element.FeelsDrag(roll)) cell.Vx = Speed.Damp(cell.Vx);
    }

    /// <summary>Falling, sinking, rising and landing.</summary>
    public void MeetVertically(ref Cell top, ref Cell bottom, Roll roll)
    {
        if (elements.HasReactions && elements.TryReact(ref top, ref bottom, roll)) return;

        if (elements[top].CanDisplace(elements[bottom]))
        {
            Fall(ref top, ref bottom, roll);
            return;
        }

        int speedBelow = bottom.Vy;
        if (speedBelow < 0)
        {
            if (!top.IsEmpty) bottom.Vy = 0;
            else if (roll.Allows(-speedBelow)) Swap(ref top, ref bottom);
        }

        if (elements[top] is MovableElement element && top.Vy >= 0)
        {
            bool bottomIsFalling = speedBelow > 1;
            if (bottomIsFalling)
            {
                top.Vy = (sbyte)Math.Min(top.Vy, speedBelow);
                return;
            }

            int impact = top.Vy;
            top.Vy = 0;
            element.OnLanded(ref top, ref bottom, impact, roll);
        }
    }

    private static void Fall(ref Cell top, ref Cell bottom, Roll roll)
    {
        top.Settled = false;
        if (!roll.Allows(top.Vy)) return;

        if (!bottom.IsEmpty)
        {
            if (!roll.PushThroughFluid) return;
            bottom.Settled = false;
            bottom.Vy = (sbyte)-(top.Vy >> 2);
            top.Vy = (sbyte)Math.Min((int)top.Vy, MaxSinkSpeed);
            top.Vx = Speed.Damp(top.Vx);
        }
        Swap(ref top, ref bottom);
    }

    /// <summary>Sliding down slopes, and liquid pushed out by the liquid above it.</summary>
    public void MeetInBlock(ref Cell topLeft, ref Cell topRight, ref Cell bottomLeft, ref Cell bottomRight, Roll roll)
    {
        // At most one of these can apply: sliding right needs an open right column, and the reverse.
        SlideOrSqueeze(ref topLeft, ref bottomLeft, ref topRight, ref bottomRight, direction: 1, roll);
        SlideOrSqueeze(ref topRight, ref bottomRight, ref topLeft, ref bottomLeft, direction: -1, roll);
    }

    private void SlideOrSqueeze(ref Cell self, ref Cell below, ref Cell beside, ref Cell target, int direction, Roll roll)
    {
        if (elements[self] is not MovableElement element || self.Vy < 0) return;
        if (element.CanDisplace(elements[below]) || !element.CanDisplace(elements[target])) return;

        if (element.CanDisplace(elements[beside]))
        {
            if (!element.WantsToSlide(self, throughFluid: !target.IsEmpty, roll)) return;
            self.Settled = false;
            self.Vx = (sbyte)(direction * Math.Max(Math.Abs(self.Vx), element.SlideSpeed));
            target.Settled = false;
            Swap(ref self, ref target);
        }
        else if (element is Liquid liquid && below.Element == self.Element)
        {
            below.Settled = false;
            below.Vx = (sbyte)(direction * liquid.PressureSpeed);
        }
    }

    /// <summary>Rolling, flowing and sideways collisions.</summary>
    public void MeetHorizontally(ref Cell left, ref Cell right, Roll roll)
    {
        if (elements.HasReactions && elements.TryReact(ref left, ref right, roll)) return;

        if (left.Element == right.Element && elements[left] is Liquid)
        {
            if (left.Vx > right.Vx) ExchangeMomentum(ref left, ref right);
            return;
        }

        bool leftPushes = left.Vx > 0;
        bool rightPushes = right.Vx < 0;
        if (leftPushes && elements[left].CanDisplace(elements[right])) MoveSideways(ref left, ref right, roll);
        else if (rightPushes && elements[right].CanDisplace(elements[left])) MoveSideways(ref right, ref left, roll);
        else
        {
            if (leftPushes) Block(ref left, ref right);
            if (rightPushes) Block(ref right, ref left);
        }
    }

    private static void MoveSideways(ref Cell self, ref Cell other, Roll roll)
    {
        if (!roll.Allows(Math.Abs(self.Vx))) return;
        if (!other.IsEmpty)
        {
            if (!roll.PushThroughFluid) return;
            other.Settled = false;
            self.Vx = Speed.Damp(self.Vx);
        }
        Swap(ref self, ref other);
    }

    private void Block(ref Cell self, ref Cell obstacle)
    {
        if (elements[self] is MovableElement element) element.OnBlockedSideways(ref self, ref obstacle);
    }

    private static void ExchangeMomentum(ref Cell left, ref Cell right)
    {
        (left.Vx, right.Vx) = (right.Vx, left.Vx);
        left.Settled &= left.Vx == 0;
        right.Settled &= right.Vx == 0;
    }

    private static void Swap(ref Cell a, ref Cell b) => (a, b) = (b, a);
}
