using System.Globalization;
using FallingSand.Core;

namespace FallingSand.Game;

/// <summary>Describes a cell in words.</summary>
public static class Readout
{
    public static string For(in Cell cell)
    {
        Core.Material material = Materials.Get(cell.Element);
        string name = cell.IsEmpty ? "Air" : material.Name;
        string state = cell.Element switch
        {
            ElementId.Switch when cell.Shade == 0 => ", open",
            ElementId.Switch => ", closed",
            ElementId.Plant => $", holds {cell.Vx} of {Cell.MaxSpeed} water",
            _ => "",
        };
        string spark = material.IsConductor && Charge.IsLive(cell.Vx) ? ", live" : "";
        return string.Create(CultureInfo.InvariantCulture, $"{name}{state}{spark}    {Heat.ToCelsius(cell.Heat):F0} °C");
    }
}
