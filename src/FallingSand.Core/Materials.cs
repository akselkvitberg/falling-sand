namespace FallingSand.Core;

public enum Kind { Empty, Solid, Gas, Liquid, Powder }

/// <summary>
/// Turns a cell into another element when its heat passes <paramref name="Limit"/>. Each tick, the
/// change happens with probability 1/(<paramref name="Rarity"/>+1); Rarity is one less than a power of two, up to 127.
/// </summary>
/// <param name="NewHeat">Heat after the change, or null to keep it.</param>
public sealed record PhaseChange(short Limit, byte Becomes, byte Rarity = 0, short? NewHeat = null);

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

    /// <summary>Heat produced per tick while above the ignition temperature, which is <see cref="WhenHot"/>'s limit.</summary>
    public byte BurnHeat { get; init; }

    /// <summary>Heat that a newly placed cell starts with.</summary>
    public short InitialHeat { get; init; }

    public PhaseChange? WhenHot { get; init; }
    public PhaseChange? WhenCold { get; init; }

    public bool IsMovable => Kind is Kind.Gas or Kind.Liquid or Kind.Powder;
    public bool IsFluid => Kind is Kind.Gas or Kind.Liquid;

    /// <summary>Empty space and gases: they offer no resistance to whatever moves into them.</summary>
    public bool IsThin => Kind is Kind.Empty or Kind.Gas;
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
            Density = 1, TerminalSpeed = 10, DragRarity = 7, IsLight = true, Conductivity = 2,
            InitialHeat = Heat.FromCelsius(110),
            WhenCold = new(Heat.FromCelsius(50), ElementId.Water, Rarity: 31),
        },
        new(ElementId.Fire, "Fire", Kind.Gas)
        {
            Density = 1, TerminalSpeed = 7, DragRarity = 7, IsLight = true, Conductivity = 24,
            InitialHeat = FlameHeat,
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
            Density = 1200, TerminalSpeed = 6, SinkSpeed = 4, SlideSpeed = 3, DragRarity = 63, Conductivity = 24,
            InitialHeat = Heat.FromCelsius(1200),
            WhenCold = new(Heat.FromCelsius(650), ElementId.Stone),
        },
        new(ElementId.Dust, "Dust", Kind.Powder)
        {
            Density = 1400, TerminalSpeed = 3, SinkSpeed = 2, SlideSpeed = 1, DragRarity = 1, IsLight = true,
            Conductivity = 8, HeatLoss = 20,
        },
        new(ElementId.Sand, "Sand", Kind.Powder)
        {
            Density = 1600, TerminalSpeed = 15, SlideSpeed = 2, DragRarity = 31, Conductivity = 12, HeatLoss = 20,
        },
        new(ElementId.Stone, "Stone", Kind.Powder)
        {
            Density = 2600, TerminalSpeed = 15, SinkSpeed = 13, SlideSpeed = 2, IsHeavy = true, Conductivity = 14, HeatLoss = 20,
            WhenHot = new(Heat.FromCelsius(1000), ElementId.Lava),
        },
        new(ElementId.Ice, "Ice", Kind.Solid)
        {
            Conductivity = 40, InitialHeat = Heat.FromCelsius(-40),
            WhenHot = new(Heat.FromCelsius(2), ElementId.Water),
        },
        new(ElementId.Wood, "Wood", Kind.Solid)
        {
            Conductivity = 16, HeatLoss = 20, BurnHeat = 128,
            WhenHot = new(Heat.FromCelsius(250), ElementId.Fire, Rarity: 127, FlameHeat),
        },
        new(ElementId.Wall, "Wall", Kind.Solid) { Conductivity = 5, HeatLoss = 20 },
        new(ElementId.Boundary, "Boundary", Kind.Solid),
    ];

    private static readonly Material?[] ById = CreateIndex();

    public static Material Get(byte id) =>
        ById[id] ?? throw new ArgumentException($"There is no built-in element {id}.");

    /// <summary>True for elements that a world can contain, which excludes the boundary.</summary>
    public static bool IsPlaceable(byte id) => id != ElementId.Boundary && ById[id] is not null;

    /// <summary>A new cell at the element's usual starting temperature.</summary>
    public static Cell NewCell(byte id, int shade = 0) => new(id, shade, Get(id).InitialHeat);

    private static Material?[] CreateIndex()
    {
        var index = new Material?[256];
        foreach (Material material in All) index[material.Id] = material;
        return index;
    }
}
