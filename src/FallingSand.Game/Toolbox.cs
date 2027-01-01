using FallingSand.Core;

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

    /// <summary>Turns the air around the mouse.</summary>
    public bool MakesCyclone { get; init; }

    /// <summary>Gives a charge to metal.</summary>
    public bool Sparks { get; init; }

    /// <summary>Stirs what is loose.</summary>
    public bool Mixes { get; init; }

    /// <summary>Changes the air instead of the cells.</summary>
    public bool ActsOnAir => Pressure != 0 || MakesWind || MakesCyclone;

    /// <summary>Places an element, or removes them.</summary>
    public bool PlacesElement => HeatChange == 0 && !ActsOnAir && !Sparks && !Mixes && !FlipsSwitches;

    /// <summary>Colour in the menu.</summary>
    public uint Swatch { get; init; } = Palette.Colors[Element * 2 + 1];
}

public sealed record ToolGroup(string Name, Tool[] Tools);

/// <summary>
/// The menu, in the order of The Powder Toy. To show a new element in the game, add it here and to <see cref="Palette"/>.
/// </summary>
public static class Toolbox
{
    public static readonly Tool Eraser = new("Eraser", "Removes everything.") { Swatch = Palette.Rgb(0, 0, 0) };

    public static readonly Tool FlipSwitch = new("Flip switch", "Click a switch to open or close it.  Key: X", ElementId.Switch) { FlipsSwitches = true };

    /// <summary>One for each direction. The menu shows one of them, and picking it again turns it to the next.</summary>
    public static readonly Tool[] Fans =
    [
        .. from element in new[] { ElementId.FanRight, ElementId.FanDown, ElementId.FanLeft, ElementId.FanUp }
           select Of(element, "Blows while it gets sparks. Click again to turn it. Thick fans tear walls apart, so build around them in copper."),
    ];

    public static readonly ToolGroup[] Groups =
    [
        new("Electronics",
        [
            Of(ElementId.Copper, "The best wire, for heat and for sparks. Melts at 1085 degrees."),
            Of(ElementId.Iron, "A wire that gets hot. Never melts or breaks, but rusts in water, and faster in brine."),
            Of(ElementId.Lead, "A wire that melts through after a while. Melts at 327 degrees."),
            Of(ElementId.PSilicon, "Takes sparks from any metal, but not from N-silicon. The two side by side let sparks through from P to N only."),
            Of(ElementId.NSilicon, "Passes sparks on to any metal, but not to P-silicon."),
            Of(ElementId.Insulator, "Lets neither heat nor sparks through."),
            Of(ElementId.Battery, "Sends sparks into any metal it touches."),
            Of(ElementId.Switch, "A wire you can interrupt. Green is closed, red is open."),
            FlipSwitch,
            new Tool("Spark", "Draw on metal to send a single spark through it.") { Sparks = true, Swatch = Palette.Rgb(255, 255, 128) },
        ]),
        new("Force", [Fans[0]]),
        new("Explosives",
        [
            Of(ElementId.Fire, "Hot and short-lived. Lights what it touches."),
            Of(ElementId.Gunpowder, "A powder that burns off quickly and pushes hard."),
            Of(ElementId.Tnt, "A solid block that goes off all at once."),
            Of(ElementId.Nitroglycerin, "A liquid that explodes when it lands too hard."),
            Of(ElementId.Thermite, "A powder that burns to extremely hot lava. Needs a flame."),
            Of(ElementId.Fuse, "Burns slowly from end to end."),
        ]),
        new("Gases",
        [
            Of(ElementId.Steam, "Rises, and rains down when it cools."),
            Of(ElementId.Gas, "Rises and spreads. Burns in a flash when a flame or sparks light it."),
        ]),
        new("Liquids",
        [
            Of(ElementId.Water, "Freezes at 0 and boils at 100 degrees."),
            Of(ElementId.Brine, "Salt water. Never freezes, and leaves salt behind when it boils."),
            Of(ElementId.Oil, "Floats on water. Burns."),
            Of(ElementId.Lava, "Lights what burns. Turns to stone when it cools."),
            Of(ElementId.Acid, "Eats almost anything, soft things first. Water thins it out."),
            Of(ElementId.LiquidNitrogen, "So cold that it freezes water. Boils away to nothing."),
            Of(ElementId.Mercury, "Liquid metal, so heavy that stone floats on it."),
            Of(ElementId.MoltenWax, "Hardens below 42 degrees. Burns above 400."),
            Of(ElementId.WetConcrete, "Pour it into a mould and leave it. Sets after a while."),
            Of(ElementId.MoltenGlass, "Pour it into a mould. Turns solid once it lies still and cools."),
            Of(ElementId.MoltenCopper, "Pour it into a mould. Turns solid once it lies still and cools."),
            Of(ElementId.MoltenLead, "Pour it into a mould. Turns solid once it lies still and cools."),
        ]),
        new("Powders",
        [
            Of(ElementId.Sand, "Piles up, avalanches and sinks in water. Melts to glass at 950 degrees."),
            Of(ElementId.Dust, "Falls slowly and is carried by the wind. Turns to mud in water."),
            Of(ElementId.Stone, "Heavy. Drops fast through water. Melts to lava at 750 degrees."),
            Of(ElementId.Salt, "Dissolves in water and melts ice."),
            Of(ElementId.BrokenCoal, "Burns very slowly and glows."),
            Of(ElementId.Cement, "Pour it into water to make concrete."),
            Of(ElementId.Mud, "Dust and water. Plants drink from it, and heat dries it."),
            Of(ElementId.Rubble, "Pieces of wall. Breaks things when a blast throws it."),
            Of(ElementId.Splinters, "Pieces of wood. Floats and burns."),
            Of(ElementId.Rust, "What is left of iron after some time in water."),
        ]),
        new("Solids",
        [
            Of(ElementId.Wall, "Stays put, until a blast or very high air pressure breaks it."),
            Of(ElementId.Concrete, "Stays put, until a blast or extreme air pressure breaks it. Acid eats it slowly."),
            Of(ElementId.Glass, "Acid cannot eat it, but blasts and high air pressure break it easily."),
            Of(ElementId.Titanium, "A wire that never melts, rusts or breaks."),
            Of(ElementId.Wood, "Burns above 250 degrees. Blasts splinter it."),
            Of(ElementId.Coal, "Burns very slowly and glows. Blasts and high air pressure break it."),
            Of(ElementId.Plant, "Drinks water and grows. Burns."),
            Of(ElementId.Ice, "Cools its surroundings and melts to water."),
            Of(ElementId.Wax, "Melts at 46 degrees."),
        ]),
        new("Special",
        [
            Of(ElementId.Clone, "Makes more of the first thing that touches it. Draw an element on it to choose another."),
            Of(ElementId.Void, "Swallows whatever moves into it."),
            Of(ElementId.Diamond, "Nothing can destroy it. Passes heat on well."),
        ]),
        new("Tools",
        [
            new Tool("Heat", "Warms up what is there. Press Shift while drawing for more, Ctrl for less.", HeatChange: 25 * Heat.UnitsPerDegree) { Swatch = Palette.Rgb(230, 60, 40) },
            new Tool("Cool", "Cools down what is there. Press Shift while drawing for more, Ctrl for less.", HeatChange: -10 * Heat.UnitsPerDegree) { Swatch = Palette.Rgb(70, 140, 240) },
            new Tool("Air", "Presses air together, so that it rushes out. Bursts closed rooms.") { Pressure = 1500, Swatch = Palette.Rgb(240, 170, 60) },
            new Tool("Vacuum", "Thins the air, so that it rushes in from all sides.") { Pressure = -1500, Swatch = Palette.Rgb(90, 80, 200) },
            new Tool("Wind", "Drag to push the air that way.") { MakesWind = true, Swatch = Palette.Rgb(110, 200, 130) },
            new Tool("Cyclone", "Turns the air around the mouse.") { MakesCyclone = true, Swatch = Palette.Rgb(90, 190, 200) },
            new Tool("Mix", "Stirs powders, liquids and gases.") { Mixes = true, Swatch = Palette.Rgb(200, 150, 190) },
            Eraser,
        ]),
    ];

    public static readonly Tool[] All = [.. Groups.SelectMany(g => g.Tools)];

    /// <summary>The tool that places an element, or null if there is none, as for blast.</summary>
    public static Tool? For(byte element) =>
        element == ElementId.Empty ? Eraser : All.Concat(Fans).FirstOrDefault(t => t.PlacesElement && t.Element == element);

    public static ToolGroup GroupOf(Tool tool) => Groups.First(g => g.Tools.Contains(Fans.Contains(tool) ? Fans[0] : tool));

    /// <summary>Tools with the text in their name; those that start with it come first.</summary>
    public static Tool[] Search(string text) =>
    [
        .. All.Where(t => t.Name.Contains(text, StringComparison.OrdinalIgnoreCase))
              .OrderByDescending(t => t.Name.StartsWith(text, StringComparison.OrdinalIgnoreCase)),
    ];

    private static Tool Of(byte element, string hint) => new(Materials.Get(element).Name, hint, element);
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
        "machines" => "A clone, a void, thermite, liquid nitrogen, and diodes, of which one sets off TNT.",
        Empty => "Nothing at all. Build your own.",
        _ => "",
    };

    public static string Title(string scenario) => char.ToUpperInvariant(scenario[0]) + scenario[1..];
}
