using FallingSand.Core;

namespace FallingSand.Readable;

/// <summary>Heat rules: losing it, passing it on, and what it does to elements.</summary>
public sealed class HeatRules(ElementSet elements)
{
    /// <summary>Hot air rises past air that is cooler by more than this.</summary>
    private const int ConvectionThreshold = 2 * Heat.UnitsPerDegree;

    /// <summary>Heat seeps away to the surroundings.</summary>
    public void Lose(ref Cell cell, Roll roll)
    {
        if (cell.Heat == 0) return;
        int size = Math.Abs((int)cell.Heat);
        int loss = (size * elements[cell].Material.HeatLoss >> 16) + roll.HeatRounding & ~1;
        if (roll.SmallHeatLoss) loss += 2;
        cell.Heat -= (short)(Math.Sign(cell.Heat) * loss);
    }

    /// <summary>Burning, melting, boiling, freezing and so on.</summary>
    public void ChangePhase(ref Cell cell, Roll roll)
    {
        Material material = elements[cell].Material;
        if (material.WhenHot is { } hot && cell.Heat >= hot.Limit)
        {
            if (material.BurnHeat > 0 && cell.Heat < Materials.FlameHeat)
                cell.Heat = (short)Math.Min(cell.Heat + material.BurnHeat, Materials.FlameHeat);
            Change(ref cell, hot, roll);
        }
        else if (material.WhenCold is { } cold && cell.Heat <= cold.Limit) Change(ref cell, cold, roll);
    }

    private void Change(ref Cell cell, PhaseChange change, Roll roll)
    {
        if (!roll.PhaseChange(change.Rarity) || change.AtRest && cell.Vy != 0) return;
        bool wasMovable = elements[cell] is MovableElement;
        cell.Element = change.OrBecomes is { } other && roll.OtherOutcome ? other : change.Becomes;
        cell.Settled = false;
        cell.Heat = change.NewHeat ?? cell.Heat;
        if (!wasMovable || elements[cell] is not MovableElement) cell.Vx = cell.Vy = 0;
    }

    /// <summary>Heat flows from the hotter of two neighbours to the colder. Air changes much, and what it touches little.</summary>
    public void Exchange(ref Cell a, ref Cell b)
    {
        int difference = a.Heat - b.Heat;
        if (difference == 0) return;
        int conductivity = Math.Min(elements[a].Material.Conductivity, elements[b].Material.Conductivity);
        int flow = Math.Abs(difference) * conductivity >> 8 & ~1, sign = Math.Sign(difference);
        a.Heat -= (short)(sign * (b.IsEmpty && !a.IsEmpty ? flow >> Heat.AirCapacityShift & ~1 : flow));
        b.Heat += (short)(sign * (a.IsEmpty && !b.IsEmpty ? flow >> Heat.AirCapacityShift & ~1 : flow));
    }

    /// <summary>Hot air trades places with cooler air above it.</summary>
    public static void Convect(ref Cell top, ref Cell bottom, Roll roll)
    {
        if (top.IsEmpty && bottom.IsEmpty && bottom.Heat - top.Heat > ConvectionThreshold && roll.Convection)
            (top.Heat, bottom.Heat) = (bottom.Heat, top.Heat);
    }
}
