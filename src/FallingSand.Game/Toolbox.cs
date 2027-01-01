using FallingSand.Core;
using Raylib_cs;

namespace FallingSand.Game;

/// <summary>What the left mouse button does: places an element, or changes the temperature or the air.</summary>
public sealed record Tool(string Name, string Hint, byte Element = ElementId.Empty, int HeatChange = 0)
{
    /// <summary>Opens or closes the switch that is clicked, instead of painting.</summary>
    public bool FlipsSwitches { get; init; }

    /// <summary>Pressure added to the air under the brush, per frame.</summary>
    public int Pressure { get; init; }

    /// <summary>Pushes the air along with the mouse.</summary>
    public bool MakesWind { get; init; }

    /// <summary>Changes the air instead of the cells.</summary>
    public bool ActsOnAir => Pressure != 0 || MakesWind;

    /// <summary>Keyboard shortcut, if it has one.</summary>
    public KeyboardKey Key { get; init; } = KeyboardKey.Null;

    public string KeyName => Key switch
    {
        KeyboardKey.Null => "",
        >= KeyboardKey.Zero and <= KeyboardKey.Nine => ((char)('0' + (Key - KeyboardKey.Zero))).ToString(),
        _ => Key.ToString(),
    };
}

public sealed record ToolGroup(string Name, Tool[] Tools);

/// <summary>Everything that can be picked in the side panel. To show a new element in the game, add it here and to <see cref="Palette"/>.</summary>
public static class Toolbox
{
    public static readonly Tool Eraser = new("Eraser", "Removes everything. The right mouse button does this too.") { Key = KeyboardKey.E };

    /// <summary>One for each direction. The panel shows one of them, and picking it again turns it to the next.</summary>
    public static readonly Tool[] Fans =
    [
        .. from element in new[] { ElementId.FanRight, ElementId.FanDown, ElementId.FanLeft, ElementId.FanUp }
           select Of(element, "Blows while it gets sparks. Click again to turn it. Thick fans tear walls apart, so build around them in copper.", KeyboardKey.D),
    ];

    public static readonly ToolGroup[] Groups =
    [
        new("Powders",
        [
            Of(ElementId.Sand, "Piles up, avalanches and sinks in water. Melts to glass at 950 degrees.", KeyboardKey.One),
            Of(ElementId.Dust, "Falls slowly and is carried by the wind. Turns to mud in water.", KeyboardKey.Five),
            Of(ElementId.Stone, "Heavy. Drops fast through water. Melts to lava at 750 degrees.", KeyboardKey.Four),
            Of(ElementId.Salt, "Dissolves in water and melts ice.", KeyboardKey.S),
            Of(ElementId.Rubble, "Pieces of wall. Breaks things when a blast throws it."),
            Of(ElementId.Splinters, "Pieces of wood. Floats and burns."),
            Of(ElementId.Mud, "Dust and water. Plants drink from it, and heat dries it."),
            Of(ElementId.Cement, "Pour it into water to make concrete."),
        ]),
        new("Liquids",
        [
            Of(ElementId.Water, "Freezes at 0 and boils at 100 degrees.", KeyboardKey.Two),
            Of(ElementId.Brine, "Salt water. Never freezes, and leaves salt behind when it boils."),
            Of(ElementId.Oil, "Floats on water. Burns.", KeyboardKey.Seven),
            Of(ElementId.Lava, "Lights what burns. Turns to stone when it cools.", KeyboardKey.Eight),
            Of(ElementId.Acid, "Eats almost anything, soft things first. Water thins it out.", KeyboardKey.A),
            Of(ElementId.Mercury, "Liquid metal, so heavy that stone floats on it.", KeyboardKey.M),
            Of(ElementId.WetConcrete, "Pour it into a mould and leave it. Sets after a while."),
            Of(ElementId.MoltenGlass, "Pour it into a mould. Turns solid once it lies still and cools."),
        ]),
        new("Solids",
        [
            Of(ElementId.Wall, "Stays put, until a blast or very high air pressure breaks it.", KeyboardKey.Three),
            Of(ElementId.Wood, "Burns above 250 degrees. Blasts splinter it.", KeyboardKey.Six),
            Of(ElementId.Plant, "Drinks water and grows. Burns.", KeyboardKey.P),
            Of(ElementId.Concrete, "Stays put, until a blast or extreme air pressure breaks it. Acid eats it slowly."),
            Of(ElementId.Glass, "Acid cannot eat it, but blasts and high air pressure break it easily."),
            Of(ElementId.Ice, "Cools its surroundings and melts to water.", KeyboardKey.Nine),
        ]),
        new("Gases",
        [
            Of(ElementId.Steam, "Rises, and rains down when it cools.", KeyboardKey.Zero),
            Of(ElementId.Fire, "Hot and short-lived. Lights what it touches.", KeyboardKey.F),
            Of(ElementId.Gas, "Rises and spreads. Burns in a flash when a flame or sparks light it."),
        ]),
        new("Metals",
        [
            Of(ElementId.Iron, "A wire that gets hot. Never melts or breaks, but rusts in water, and faster in brine.", KeyboardKey.I),
            Of(ElementId.Rust, "What is left of iron after some time in water."),
            Of(ElementId.Copper, "The best wire, for heat and for sparks. Melts at 1085 degrees."),
            Of(ElementId.Lead, "A wire that melts through after a while. Melts at 327 degrees."),
            Of(ElementId.MoltenCopper, "Pour it into a mould. Turns solid once it lies still and cools."),
            Of(ElementId.MoltenLead, "Pour it into a mould. Turns solid once it lies still and cools."),
        ]),
        new("Electricity",
        [
            Of(ElementId.Battery, "Sends sparks into any metal it touches.", KeyboardKey.B),
            Of(ElementId.Switch, "A wire you can interrupt. Green is closed, red is open.", KeyboardKey.K),
            new Tool("Flip switch", "Click a switch to open or close it.", ElementId.Switch) { Key = KeyboardKey.X, FlipsSwitches = true },
            Fans[0],
        ]),
        new("Explosives",
        [
            Of(ElementId.Gunpowder, "A powder that burns off quickly and pushes hard.", KeyboardKey.G),
            Of(ElementId.Tnt, "A solid block that goes off all at once.", KeyboardKey.T),
            Of(ElementId.Nitroglycerin, "A liquid that explodes when it lands too hard."),
            Of(ElementId.Fuse, "Burns slowly from end to end."),
        ]),
        new("Tools",
        [
            new Tool("Heat", "Warms up what is there.", HeatChange: 25 * Heat.UnitsPerDegree) { Key = KeyboardKey.Q },
            new Tool("Cool", "Cools down what is there.", HeatChange: -10 * Heat.UnitsPerDegree) { Key = KeyboardKey.W },
            new Tool("Blow", "Presses air together, so that it rushes out. Bursts closed rooms.") { Key = KeyboardKey.O, Pressure = 1500 },
            new Tool("Suck", "Thins the air, so that it rushes in from all sides.") { Key = KeyboardKey.U, Pressure = -1500 },
            new Tool("Wind", "Drag to push the air that way.") { Key = KeyboardKey.J, MakesWind = true },
            Eraser,
        ]),
    ];

    public static readonly Tool[] All = [.. Groups.SelectMany(g => g.Tools)];

    private static Tool Of(byte element, string hint, KeyboardKey key = KeyboardKey.Null) =>
        new(Materials.Get(element).Name, hint, element) { Key = key };
}

/// <summary>A line about each scenario, for the selector.</summary>
public static class ScenarioHints
{
    public const string Empty = "empty";

    /// <summary>All scenarios in the order they are listed.</summary>
    public static readonly string[] Names = [.. Scenarios.Names, Empty];

    public static string For(string scenario) => scenario switch
    {
        "storm" => "Sand and water everywhere, all of it moving.",
        "hourglass" => "Sand runs through a narrow neck into water.",
        "dam" => "A column of water collapses onto sand.",
        "beach" => "Sand drops onto a quiet beach.",
        "volcano" => "Lava runs into the sea.",
        "forest" => "Burning oil sets wooden towers on fire.",
        "kettle" => "Water boils over lava, under a lid of ice.",
        "foundry" => "Molten metal runs out of iron pots.",
        "saltworks" => "Salt dissolves on one side and is boiled out on the other.",
        "demolition" => "Fuses burn towards TNT and a loaded cannon. A house stands under falling nitroglycerin.",
        "circuit" => "A battery boils water and sets off TNT. Close the red switch to melt the lead wire.",
        "garden" => "Seedlings drink from a pond and grow.",
        "acid" => "Acid eats what it can, and iron rusts in fresh and salt water.",
        "workshop" => "Mud, concrete and glass are made. Close the red switch to light a room full of gas.",
        "fans" => "Fans hold dust up and blow it aside. Close the red switch to press air against a window.",
        Empty => "Nothing at all. Build your own.",
        _ => "",
    };

    public static string Title(string scenario) => char.ToUpperInvariant(scenario[0]) + scenario[1..];
}
