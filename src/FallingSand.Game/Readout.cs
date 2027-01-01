using System.Globalization;
using FallingSand.Core;

namespace FallingSand.Game;

/// <summary>Describes a cell in words.</summary>
public static class Readout
{
    /// <summary>Air pressure in the unit that <see cref="Core.Material.Strength"/> uses, or nothing where it is normal.</summary>
    public static string ForPressure(int pressure) =>
        pressure / AirRules.PressureUnit is var units and not 0 ? string.Create(CultureInfo.InvariantCulture, $"    pressure {units:+0;-0}") : "";

    public static string For(in Cell cell)
    {
        Core.Material material = Materials.Get(cell.Element);
        string name = cell.IsEmpty ? "Air" : material.Name;
        string state = cell.Element switch
        {
            ElementId.Switch when cell.Shade == 0 => ", open",
            ElementId.Switch => ", closed",
            ElementId.Plant => $", holds {cell.Vx} of {Cell.MaxSpeed} water",
            ElementId.Clone when Clone.SourceOf(cell) is var source and not ElementId.Empty => $", makes {Materials.Get(source).Name.ToLowerInvariant()}",
            ElementId.Clone => ", waits for something to copy",
            _ => "",
        };
        string spark = material.IsConductor && Charge.IsLive(cell.Vx) ? ", live" : "";
        return string.Create(CultureInfo.InvariantCulture, $"{name}{state}{spark}    {Heat.ToCelsius(cell.Heat):F0} °C");
    }
}
