using FallingSand.Core;

namespace FallingSand.Readable;

/// <summary>The movement rules: what happens to a cell on its own, and when cells meet.</summary>
public sealed class MotionRules(ElementSet elements)
{
    private const int WanderSpeed = 2;

    /// <summary>From this speed on, a blocked grain passes its speed on, so that explosions can throw a whole heap.</summary>
    private const int ShockSpeed = Material.ShockSpeed;

    /// <summary>Sideways speed that a grain gets when a shock passes it upward.</summary>
    private const int ShockScatter = 2;

    /// <summary>Gravity, buoyancy and the pull of the wind.</summary>
    public void ApplyForces(ref Cell cell, Wind wind, Roll roll)
    {
        if (cell.Settled || elements[cell] is not MovableElement element) return;
        Material material = element.Material;

        if (roll.Gravity) cell.Vy = (sbyte)element.Accelerate(cell.Vy);
        if (roll.Drag(material.DragRarity))
        {
            cell.Vx = Speed.Approach(cell.Vx, wind.X);
            if (material.IsLight) cell.Vy = Speed.Approach(cell.Vy, wind.Y);
        }
        if (material.IsLight && roll.Wander) cell.Vx = Speed.Clamp(cell.Vx + roll.WanderSign * WanderSpeed);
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

        int speedAbove = top.Vy, speedBelow = bottom.Vy;
        if (speedBelow < 0)
        {
            bool topIsRising = speedAbove < -1;
            if (topIsRising) bottom.Vy = (sbyte)Math.Max(speedAbove, speedBelow);
            else if (speedBelow <= -ShockSpeed && IsDense(top) && IsDense(bottom))
            {
                top.Vy = (sbyte)(speedBelow + roll.ShockLoss);
                top.Vx = Speed.Clamp(top.Vx + roll.Sign * ShockScatter);
                top.Settled = false;
                bottom.Vy = 0;
            }
            else if (!top.IsEmpty)
            {
                bottom.Vy = 0;
                ((MovableElement)elements[bottom]).OnBumped(ref bottom, roll);
            }
            else if (roll.Allows(-speedBelow)) Swap(ref top, ref bottom);
        }

        if (elements[top] is MovableElement element && top.Vy >= 0)
        {
            bool bottomIsFalling = speedBelow >= Material.FallingSpeed;
            if (bottomIsFalling)
            {
                // Moving liquid is left out, as a pool is full of small gaps and would sag instead of spreading out.
                if (top.Settled || element is not Liquid) LoseSupport(ref top);
                top.Vy = (sbyte)Math.Min(top.Vy, speedBelow);
                return;
            }

            int impact = top.Vy;
            top.Vy = 0;
            if (element.Material.IgnitionImpact is > 0 and var limit && impact >= limit) top.Heat = Materials.FlameHeat;
            element.OnLanded(ref top, ref bottom, impact, roll);
        }
    }

    private void Fall(ref Cell top, ref Cell bottom, Roll roll)
    {
        top.Settled = false;
        LoseSupport(ref top);
        if (!roll.Allows(top.Vy)) return;

        if (!elements[bottom].Material.IsThin)
        {
            Material material = elements[top].Material;
            if (!material.IsHeavy && !roll.PushThroughLiquid) return;
            bottom.Settled = false;
            bottom.Vy = (sbyte)-(top.Vy >> 2);
            top.Vy = Math.Min(top.Vy, (sbyte)material.SinkSpeed);
            top.Vx = Speed.Approach(top.Vx, 0);
        }
        Swap(ref top, ref bottom);
    }

    /// <summary>
    /// A grain without support falls at once, so that a lump falls as a whole instead of crumbling from below.
    /// Light elements are left to the wind, which can hold them up.
    /// </summary>
    private void LoseSupport(ref Cell cell)
    {
        if (cell.Vy < 0 || !elements[cell].Material.FallsAtOnce) return;
        cell.Settled = false;
        cell.Vy = Math.Max(cell.Vy, (sbyte)Material.FallingSpeed);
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
        if (elements[self] is not (Powder or Liquid) || self.Vy < 0) return;
        var element = (MovableElement)elements[self];
        if (element.CanDisplace(elements[below]) || !element.CanDisplace(elements[target])) return;

        // Grains that fall together do not carry each other. Without this, lumps and streams would fan out in mid-air.
        bool fallTogether = self.Vy > 0 && below.Vy > 0;
        if (fallTogether) return;

        if (element.CanDisplace(elements[beside]))
        {
            if (!element.WantsToSlide(self, throughLiquid: !elements[target].Material.IsThin, roll)) return;
            self.Settled = false;
            self.Vx = (sbyte)(direction * Math.Max(Math.Abs(self.Vx), element.Material.SlideSpeed));
            target.Settled = false;
            Swap(ref self, ref target);
        }
        else if (element is Liquid && below.Element == self.Element)
        {
            below.Settled = false;
            below.Vx = (sbyte)(direction * element.Material.SlideSpeed);
        }
    }

    /// <summary>Rolling, flowing and sideways collisions.</summary>
    public void MeetHorizontally(ref Cell left, ref Cell right, Roll roll)
    {
        if (elements.HasReactions && elements.TryReact(ref left, ref right, roll)) return;

        if (left.Element == right.Element && elements[left] is Fluid)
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
            int leftSpeed = left.Vx, rightSpeed = right.Vx;
            if (leftPushes) Block(ref left, ref right);
            if (rightPushes) Block(ref right, ref left);
            if (IsDense(left) && IsDense(right)) PassShockOn(ref left, ref right, leftSpeed, rightSpeed, roll);
        }
    }

    private static void PassShockOn(ref Cell left, ref Cell right, int leftSpeed, int rightSpeed, Roll roll)
    {
        bool toRight = leftSpeed >= ShockSpeed, toLeft = rightSpeed <= -ShockSpeed;
        if (toRight)
        {
            right.Vx = (sbyte)Math.Max(rightSpeed, leftSpeed - roll.ShockLoss);
            right.Settled = false;
            if (!toLeft) left.Vx = 0;
        }
        if (toLeft)
        {
            left.Vx = (sbyte)Math.Min(leftSpeed, rightSpeed + roll.ShockLoss);
            left.Settled = false;
            if (!toRight) right.Vx = 0;
        }
    }

    private bool IsDense(in Cell cell) => elements[cell] is Powder or Liquid;

    private void MoveSideways(ref Cell self, ref Cell other, Roll roll)
    {
        if (!roll.Allows(Math.Abs(self.Vx))) return;
        if (!elements[other].Material.IsThin)
        {
            if (!elements[self].Material.IsHeavy && !roll.PushThroughLiquid) return;
            other.Settled = false;
            self.Vx = Speed.Approach(self.Vx, 0);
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
