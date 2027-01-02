namespace FallingSand.Core;

public enum Kind { Empty, Solid, Gas, Liquid, Powder }

/// <summary>
/// Turns a cell into another element when its heat passes <paramref name="Limit"/>. Each tick, the
/// change happens with probability 1/(<paramref name="Rarity"/>+1); Rarity is one less than a power of two, up to 127, or 255 for hot changes.
/// </summary>
/// <param name="NewHeat">Heat after the change, or null to keep it.</param>
/// <param name="OrBecomes">For hot changes: a second outcome that is just as likely.</param>
/// <param name="AtRest">For cold changes: happens only while the cell is not moving up or down.</param>
public sealed record PhaseChange(
    short Limit, byte Becomes, byte Rarity = 0, short? NewHeat = null, byte? OrBecomes = null, bool AtRest = false);

/// <summary>Everything about an element that is plain data. All solvers read the same definitions.</summary>
public sealed record Material(byte Id, string Name, Kind Kind)
{
    /// <summary>Heavier movable elements displace lighter ones.</summary>
    public int Density { get; init; }

    /// <summary>Fastest speed that gravity gives: downward, or upward for gases.</summary>
    public byte TerminalSpeed { get; init; }

    /// <summary>Fastest speed while sinking through a liquid.</summary>
    public byte SinkSpeed { get; init; } = 6;

    /// <summary>Sideways speed gained by sliding off an edge or, for liquids, by being squeezed out.</summary>
    public byte SlideSpeed { get; init; }

    /// <summary>Each tick, with probability 1/(DragRarity+1), speed moves one step towards the wind's.</summary>
    public byte DragRarity { get; init; } = 127;

    /// <summary>Heavy elements are not slowed down by pushing liquid aside.</summary>
    public bool IsHeavy { get; init; }

    /// <summary>Light elements are carried by the wind vertically too, and wander at random.</summary>
    public bool IsLight { get; init; }

    /// <summary>Share of a temperature difference that passes to a neighbour per tick, in 1/256. At most 127.</summary>
    public byte Conductivity { get; init; }

    /// <summary>Share of its heat that a cell loses to the surroundings per tick, in 1/65536.</summary>
    public short HeatLoss { get; init; }

    /// <summary>Heat produced per tick while above the ignition temperature, which is <see cref="WhenHot"/>'s limit. An even number.</summary>
    public byte BurnHeat { get; init; }

    /// <summary>Landing at this speed or faster ignites the cell. 0 for never.</summary>
    public byte IgnitionImpact { get; init; }

    /// <summary>Pressure that a cell adds to the air, in units of <see cref="AirRules.PressureUnit"/>. At most 7.</summary>
    public byte Pressure { get; init; }

    /// <summary>What a blast turns the cell into, if <see cref="Fragility"/> is not 0. That must be movable. If it has <see cref="IsDebris"/>, it breaks more in turn.</summary>
    public byte BreaksInto { get; init; }

    /// <summary>A hit breaks the cell with probability 1-1/(Fragility+1). One less than a power of two, up to 15. 0 withstands blasts.</summary>
    public byte Fragility { get; init; }

    /// <summary>
    /// Breaks into <see cref="BreaksInto"/> where the air pressure on opposite sides differs by this much, in units of
    /// <see cref="AirRules.PressureUnit"/>. At most 127. 0 withstands everything.
    /// </summary>
    public byte Strength { get; init; }

    /// <summary>Direction in which the element blows while it holds a charge. Air passes through such elements.</summary>
    public (sbyte X, sbyte Y) Blows { get; init; }

    public bool IsFan => Blows != default;

    /// <summary>
    /// Pieces of something broken: they break what they are thrown against. Their terminal speed must be below
    /// <see cref="ShockSpeed"/>, so that merely falling is harmless.
    /// </summary>
    public bool IsDebris { get; init; }

    /// <summary>Only explosions make things this fast in every direction. From here on, speed is passed on to whatever is in the way.</summary>
    public const int ShockSpeed = 10;

    /// <summary>
    /// A cell at least this fast is in free fall. A single step of gravity on a cell at rest stays below it. Cells that
    /// lose their support get this speed at once.
    /// </summary>
    public const int FallingSpeed = 2;

    /// <summary>Falls as soon as nothing holds it up. Light elements are left to the wind instead, which can carry them.</summary>
    public bool FallsAtOnce => Kind is Kind.Liquid or Kind.Powder && !IsLight;

    /// <summary>Acid eats the cell with probability 1/(AcidRarity+1) per meeting. One less than a power of two, up to 255. 0 for never.</summary>
    public byte AcidRarity { get; init; }

    /// <summary>Sparks run through it. Switches must also be closed.</summary>
    public bool IsConductor { get; init; }

    /// <summary>Heat gained per tick with a live spark. An even number.</summary>
    public byte Resistance { get; init; }

    /// <summary>
    /// The element does something slow and random to resting neighbours, such as rusting. The fast CPU solver
    /// must not put it to sleep.
    /// </summary>
    public bool IsRestless { get; init; }

    /// <summary>Shines when it is hot.</summary>
    public bool Glows { get; init; }

    /// <summary>Heat that a newly placed cell starts with.</summary>
    /// <remarks>Whole degrees only, which is how the GPU stores it.</remarks>
    public short InitialHeat { get; init; }

    public PhaseChange? WhenHot { get; init; }
    public PhaseChange? WhenCold { get; init; }

    /// <summary>Turns into <see cref="ElementId.Blast"/> when hot, and so is set off by a blast next to it.</summary>
    public bool IsExplosive => WhenHot?.Becomes == ElementId.Blast;

    /// <summary>Lit by a spark.</summary>
    public bool IsIgnitable => WhenHot?.Becomes is ElementId.Fire or ElementId.Blast;

    public bool IsMovable => Kind is Kind.Gas or Kind.Liquid or Kind.Powder;
    public bool IsFluid => Kind is Kind.Gas or Kind.Liquid;

    /// <summary>Does not stop the air. Empty space and gases also offer no resistance to whatever moves into them.</summary>
    public bool IsThin => Kind is Kind.Empty or Kind.Gas || IsFan;
}

/// <summary>The built-in materials.</summary>
public static class Materials
{
    /// <summary>Burning never heats a cell beyond this.</summary>
    public static readonly short FlameHeat = Heat.FromCelsius(900);

    public static readonly Material[] All =
    [
        new(ElementId.Empty, "Empty", Kind.Empty) { Conductivity = 3, HeatLoss = 300 },
        new(ElementId.Steam, "Steam", Kind.Gas)
        {
            Density = 1, TerminalSpeed = 10, DragRarity = 7, IsLight = true, Conductivity = 2, HeatLoss = 1500,
            InitialHeat = Heat.FromCelsius(110),
            WhenCold = new(Heat.FromCelsius(50), ElementId.Water, Rarity: 31),
        },
        new(ElementId.Fire, "Fire", Kind.Gas)
        {
            Density = 1, TerminalSpeed = 7, DragRarity = 7, IsLight = true, Conductivity = 24,
            InitialHeat = FlameHeat, Pressure = 1,
            WhenCold = new(short.MaxValue, ElementId.Empty, Rarity: 63), // Always "cold": it simply burns out.
        },
        new(ElementId.Oil, "Oil", Kind.Liquid)
        {
            Density = 800, TerminalSpeed = 10, SlideSpeed = 6, Conductivity = 16, HeatLoss = 20, BurnHeat = 200,
            WhenHot = new(Heat.FromCelsius(200), ElementId.Fire, Rarity: 63, FlameHeat),
        },
        new(ElementId.Water, "Water", Kind.Liquid)
        {
            Density = 1000, TerminalSpeed = 12, SlideSpeed = 8, Conductivity = 48, HeatLoss = 20,
            WhenHot = new(Heat.FromCelsius(100), ElementId.Steam, Rarity: 7),
            WhenCold = new(Heat.FromCelsius(0), ElementId.Ice),
        },
        new(ElementId.Lava, "Lava", Kind.Liquid)
        {
            Density = 1200, TerminalSpeed = 6, SinkSpeed = 4, SlideSpeed = 3, DragRarity = 63, Conductivity = 12,
            InitialHeat = Heat.FromCelsius(1200),
            WhenCold = new(Heat.FromCelsius(700), ElementId.Stone, Rarity: 31),
        },
        new(ElementId.Dust, "Dust", Kind.Powder)
        {
            AcidRarity = 63, Density = 1400, TerminalSpeed = 3, SinkSpeed = 2, SlideSpeed = 1, DragRarity = 1, IsLight = true,
            Conductivity = 8, HeatLoss = 20,
        },
        new(ElementId.Sand, "Sand", Kind.Powder)
        {
            AcidRarity = 255, Glows = true, Density = 1600, TerminalSpeed = 15, SlideSpeed = 2, DragRarity = 31, Conductivity = 4, HeatLoss = 20,
            WhenHot = new(Heat.FromCelsius(950), ElementId.MoltenGlass, Rarity: 31), // Hotter than any flame.
        },
        new(ElementId.Stone, "Stone", Kind.Powder)
        {
            AcidRarity = 255, Glows = true, Density = 2600, TerminalSpeed = 15, SinkSpeed = 13, SlideSpeed = 2, IsHeavy = true, Conductivity = 5, HeatLoss = 20,
            WhenHot = new(Heat.FromCelsius(750), ElementId.Lava, Rarity: 7),
        },
        new(ElementId.Ice, "Ice", Kind.Solid)
        {
            AcidRarity = 63, Conductivity = 40, InitialHeat = Heat.FromCelsius(-40),
            WhenHot = new(Heat.FromCelsius(2), ElementId.Water),
        },
        new(ElementId.Wood, "Wood", Kind.Solid)
        {
            Conductivity = 16, HeatLoss = 20, BurnHeat = 128,
            WhenHot = new(Heat.FromCelsius(250), ElementId.Fire, Rarity: 127, FlameHeat),
            BreaksInto = ElementId.Splinters, Fragility = 15, AcidRarity = 63,
        },
        new(ElementId.Wall, "Wall", Kind.Solid)
        {
            Conductivity = 5, HeatLoss = 20, BreaksInto = ElementId.Rubble, Fragility = 3, Strength = 90, AcidRarity = 255, Glows = true,
        },
        new(ElementId.Rubble, "Rubble", Kind.Powder)
        {
            AcidRarity = 255, Glows = true, Density = 1600, TerminalSpeed = 9, // As dense as sand, so that it stays on top of it.
            SlideSpeed = 1, IsHeavy = true, Conductivity = 5, HeatLoss = 20, IsDebris = true,
        },
        new(ElementId.Splinters, "Splinters", Kind.Powder)
        {
            AcidRarity = 63, Density = 600, TerminalSpeed = 7, SlideSpeed = 1, DragRarity = 15, Conductivity = 16, HeatLoss = 20, BurnHeat = 128,
            IsDebris = true,
            WhenHot = new(Heat.FromCelsius(250), ElementId.Fire, Rarity: 63, FlameHeat),
        },

        // Metals conduct well. Iron melts at a higher temperature than anything here reaches.
        new(ElementId.Iron, "Iron", Kind.Solid)
        {
            Conductivity = 80, HeatLoss = 10, AcidRarity = 31, IsConductor = true, Resistance = 24, IsRestless = true, Glows = true,
        },
        new(ElementId.Rust, "Rust", Kind.Powder)
        {
            Density = 1600, TerminalSpeed = 12, SlideSpeed = 1, DragRarity = 31, Conductivity = 30, HeatLoss = 20,
            AcidRarity = 63, Glows = true,
        },
        new(ElementId.Copper, "Copper", Kind.Solid)
        {
            Conductivity = 127, HeatLoss = 10, AcidRarity = 255, IsConductor = true, Resistance = 2, Glows = true,
            WhenHot = new(Heat.FromCelsius(1085), ElementId.MoltenCopper, Rarity: 7),
        },
        new(ElementId.MoltenCopper, "Molten copper", Kind.Liquid)
        {
            Density = 8000, TerminalSpeed = 13, SlideSpeed = 5, Conductivity = 60,
            InitialHeat = Heat.FromCelsius(1280),
            WhenCold = new(Heat.FromCelsius(900), ElementId.Copper, Rarity: 15, AtRest: true),
        },
        new(ElementId.Lead, "Lead", Kind.Solid)
        {
            Conductivity = 50, HeatLoss = 10, AcidRarity = 255, IsConductor = true, Resistance = 8,
            WhenHot = new(Heat.FromCelsius(327), ElementId.MoltenLead, Rarity: 7),
        },
        new(ElementId.MoltenLead, "Molten lead", Kind.Liquid)
        {
            Density = 10700, TerminalSpeed = 14, SlideSpeed = 6, Conductivity = 40,
            InitialHeat = Heat.FromCelsius(600),
            WhenCold = new(Heat.FromCelsius(250), ElementId.Lead, Rarity: 15, AtRest: true),
        },
        new(ElementId.Mercury, "Mercury", Kind.Liquid)
        {
            Density = 13500, TerminalSpeed = 15, SinkSpeed = 12, SlideSpeed = 9, IsHeavy = true, Conductivity = 40, HeatLoss = 20,
        },

        new(ElementId.Salt, "Salt", Kind.Powder)
        {
            Density = 1500, TerminalSpeed = 15, SlideSpeed = 2, DragRarity = 31, Conductivity = 12, HeatLoss = 20,
            AcidRarity = 63, IsRestless = true,
        },
        new(ElementId.Brine, "Brine", Kind.Liquid)
        {
            Density = 1100, TerminalSpeed = 12, SlideSpeed = 8, Conductivity = 48, HeatLoss = 20,
            WhenHot = new(Heat.FromCelsius(105), ElementId.Steam, Rarity: 7, OrBecomes: ElementId.Salt),
        },

        new(ElementId.Gunpowder, "Gunpowder", Kind.Powder)
        {
            AcidRarity = 63, Density = 1500, TerminalSpeed = 15, SlideSpeed = 2, DragRarity = 31, Conductivity = 16, HeatLoss = 20,
            WhenHot = new(Heat.FromCelsius(130), ElementId.Blast, Rarity: 3, Heat.Max),
        },
        new(ElementId.Tnt, "TNT", Kind.Solid)
        {
            AcidRarity = 63, Conductivity = 16, HeatLoss = 20,
            WhenHot = new(Heat.FromCelsius(200), ElementId.Blast, NewHeat: Heat.Max),
        },
        new(ElementId.Nitroglycerin, "Nitroglycerin", Kind.Liquid)
        {
            Density = 1600, TerminalSpeed = 12, SlideSpeed = 5, Conductivity = 40, HeatLoss = 20, IgnitionImpact = 12,
            WhenHot = new(Heat.FromCelsius(120), ElementId.Blast, NewHeat: Heat.Max),
        },
        new(ElementId.Fuse, "Fuse", Kind.Solid)
        {
            AcidRarity = 63, Conductivity = 16, HeatLoss = 20, BurnHeat = 254,
            WhenHot = new(Heat.FromCelsius(150), ElementId.Fire, Rarity: 31, FlameHeat),
        },
        new(ElementId.Blast, "Blast", Kind.Gas)
        {
            Density = 1, TerminalSpeed = 4, DragRarity = 1, IsLight = true, Conductivity = 127,
            InitialHeat = Heat.Max, Pressure = 7,
            WhenCold = new(short.MaxValue, ElementId.Fire, Rarity: 15), // Always "cold", like fire.
        },
        new(ElementId.Acid, "Acid", Kind.Liquid)
        {
            Density = 1100, TerminalSpeed = 12, SlideSpeed = 8, Conductivity = 32, HeatLoss = 20, IsRestless = true,
        },
        new(ElementId.Plant, "Plant", Kind.Solid)
        {
            Conductivity = 16, HeatLoss = 20, BurnHeat = 128, IsRestless = true, AcidRarity = 31,
            WhenHot = new(Heat.FromCelsius(250), ElementId.Fire, Rarity: 63, FlameHeat),
            BreaksInto = ElementId.Splinters, Fragility = 15,
        },
        new(ElementId.Battery, "Battery", Kind.Solid) { Conductivity = 16, HeatLoss = 20, AcidRarity = 255 },

        // Glass resists acid. It melts far too hot to do so in a fire.
        new(ElementId.Glass, "Glass", Kind.Solid)
        {
            Conductivity = 10, HeatLoss = 20, Glows = true, BreaksInto = ElementId.Sand, Fragility = 15, Strength = 30,
            WhenHot = new(Heat.FromCelsius(950), ElementId.MoltenGlass, Rarity: 31),
        },
        new(ElementId.MoltenGlass, "Molten glass", Kind.Liquid)
        {
            Density = 2600, TerminalSpeed = 8, SinkSpeed = 4, SlideSpeed = 3, DragRarity = 31, Conductivity = 12, HeatLoss = 20,
            InitialHeat = Heat.FromCelsius(1250),
            WhenCold = new(Heat.FromCelsius(700), ElementId.Glass, Rarity: 31, AtRest: true),
        },

        // Half of the mud was water, and that boils off first.
        new(ElementId.Mud, "Mud", Kind.Powder)
        {
            Density = 1500, TerminalSpeed = 10, SlideSpeed = 1, Conductivity = 24, HeatLoss = 20, AcidRarity = 63,
            WhenHot = new(Heat.FromCelsius(105), ElementId.Steam, Rarity: 31, OrBecomes: ElementId.Dust),
        },

        new(ElementId.Cement, "Cement", Kind.Powder)
        {
            Density = 1400, TerminalSpeed = 10, SlideSpeed = 1, DragRarity = 15, Conductivity = 6, HeatLoss = 20, AcidRarity = 63,
        },
        new(ElementId.WetConcrete, "Wet concrete", Kind.Liquid)
        {
            Density = 1600, TerminalSpeed = 10, SinkSpeed = 8, SlideSpeed = 2, DragRarity = 7, IsHeavy = true, Conductivity = 24, HeatLoss = 20,
            IsRestless = true,
        },
        new(ElementId.Concrete, "Concrete", Kind.Solid)
        {
            Conductivity = 6, HeatLoss = 20, BreaksInto = ElementId.Rubble, Fragility = 1, Strength = 110, AcidRarity = 255, Glows = true,
        },

        new(ElementId.Gas, "Gas", Kind.Gas)
        {
            Density = 1, TerminalSpeed = 5, DragRarity = 7, IsLight = true, Conductivity = 16, HeatLoss = 20, BurnHeat = 254,
            WhenHot = new(Heat.FromCelsius(150), ElementId.Fire, Rarity: 7, FlameHeat),
        },

        Fan(ElementId.FanRight, "Fan right", 1, 0),
        Fan(ElementId.FanLeft, "Fan left", -1, 0),
        Fan(ElementId.FanUp, "Fan up", 0, -1),
        Fan(ElementId.FanDown, "Fan down", 0, 1),

        // From The Powder Toy. Clone, void and diamond cannot be destroyed.
        new(ElementId.Clone, "Clone", Kind.Solid) { Conductivity = 16, HeatLoss = 20, IsRestless = true },
        new(ElementId.Void, "Void", Kind.Solid) { IsRestless = true },
        new(ElementId.Diamond, "Diamond", Kind.Solid) { Conductivity = 100, HeatLoss = 10 },
        new(ElementId.Insulator, "Insulator", Kind.Solid)
        {
            AcidRarity = 63, BreaksInto = ElementId.Dust, Fragility = 7, Strength = 60, // No conductivity at all.
        },
        new(ElementId.PSilicon, "P-silicon", Kind.Solid)
        {
            Conductivity = 80, HeatLoss = 10, AcidRarity = 255, IsConductor = true, Resistance = 2, Glows = true,
        },
        new(ElementId.NSilicon, "N-silicon", Kind.Solid)
        {
            Conductivity = 80, HeatLoss = 10, AcidRarity = 255, IsConductor = true, Resistance = 2, Glows = true,
        },

        // Half of the time, burning coal just goes on being coal.
        new(ElementId.Coal, "Coal", Kind.Solid)
        {
            Conductivity = 24, HeatLoss = 20, BurnHeat = 128, AcidRarity = 63, Glows = true,
            WhenHot = new(Heat.FromCelsius(300), ElementId.Fire, Rarity: 255, FlameHeat, OrBecomes: ElementId.Coal),
            BreaksInto = ElementId.BrokenCoal, Fragility = 15, Strength = 50,
        },
        new(ElementId.BrokenCoal, "Broken coal", Kind.Powder)
        {
            Density = 1400, TerminalSpeed = 15, SlideSpeed = 2, DragRarity = 31, Conductivity = 24, HeatLoss = 20, BurnHeat = 128,
            AcidRarity = 63, Glows = true,
            WhenHot = new(Heat.FromCelsius(300), ElementId.Fire, Rarity: 255, FlameHeat, OrBecomes: ElementId.BrokenCoal),
        },
        new(ElementId.Wax, "Wax", Kind.Solid)
        {
            Conductivity = 24, HeatLoss = 150, AcidRarity = 63,
            WhenHot = new(Heat.FromCelsius(46), ElementId.MoltenWax, Rarity: 7),
        },
        new(ElementId.MoltenWax, "Molten wax", Kind.Liquid)
        {
            Density = 800, TerminalSpeed = 9, SlideSpeed = 4, Conductivity = 24, HeatLoss = 150, BurnHeat = 128,
            InitialHeat = Heat.FromCelsius(60),
            WhenHot = new(Heat.FromCelsius(400), ElementId.Fire, Rarity: 63, FlameHeat),
            WhenCold = new(Heat.FromCelsius(42), ElementId.Wax, Rarity: 15, AtRest: true),
        },
        new(ElementId.LiquidNitrogen, "Liquid nitrogen", Kind.Liquid)
        {
            Density = 800, TerminalSpeed = 12, SlideSpeed = 8, Conductivity = 48, InitialHeat = Heat.Min,
            WhenHot = new(Heat.FromCelsius(-170), ElementId.Empty, Rarity: 31), // Leaves cold air.
        },
        new(ElementId.Thermite, "Thermite", Kind.Powder)
        {
            Density = 1600, TerminalSpeed = 15, SlideSpeed = 2, DragRarity = 31, Conductivity = 4, HeatLoss = 20, BurnHeat = 254, AcidRarity = 63, Glows = true,
            WhenHot = new(Heat.FromCelsius(250), ElementId.Lava, Rarity: 31, Heat.Max),
        },
        new(ElementId.Titanium, "Titanium", Kind.Solid)
        {
            Conductivity = 60, HeatLoss = 10, AcidRarity = 255, IsConductor = true, Resistance = 4, Glows = true,
        },

        // Also the edge of the world, so nothing may ever change it. See ElementId.Boundary.
        new(ElementId.Switch, "Switch", Kind.Solid) { IsConductor = true },
    ];

    private static Material Fan(byte id, string name, sbyte x, sbyte y) =>
        new(id, name, Kind.Solid) { Blows = (x, y), IsConductor = true, AcidRarity = 255, HeatLoss = 10, Conductivity = 16 };

    private static readonly Material?[] ById = CreateIndex();

    public static Material Get(byte id) =>
        ById[id] ?? throw new ArgumentException($"There is no built-in element {id}.");

    public static bool Exists(byte id) => ById[id] is not null;

    /// <summary>
    /// A new cell at the element's usual starting temperature. It starts out falling, so that what is placed in mid-air
    /// falls as a whole. Ground stops it at once.
    /// </summary>
    public static Cell NewCell(byte id, int shade = 0)
    {
        Material material = Get(id);
        return new Cell(id, shade, material.InitialHeat) { Vy = (sbyte)(material.FallsAtOnce ? Material.FallingSpeed : 0) };
    }

    private static Material?[] CreateIndex()
    {
        var index = new Material?[256];
        foreach (Material material in All) index[material.Id] = material;
        return index;
    }
}
