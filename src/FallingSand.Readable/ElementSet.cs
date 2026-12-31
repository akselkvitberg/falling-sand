using FallingSand.Core;

namespace FallingSand.Readable;

/// <summary>What happens when two elements touch. Either side may turn into something else.</summary>
public sealed record Reaction(byte First, byte Second, byte FirstBecomes, byte SecondBecomes, int PercentChance);

/// <summary>
/// The elements and reactions of a world. To add an element, create a <see cref="Powder"/> or
/// <see cref="Liquid"/> (or a subclass) and pass it to <see cref="Add"/>.
/// </summary>
public sealed class ElementSet
{
    private readonly Element?[] _elements = new Element?[256];
    private readonly Dictionary<(byte, byte), Reaction> _reactions = [];

    public Element this[in Cell cell] => _elements[cell.Element]!;

    public bool HasReactions => _reactions.Count > 0;

    /// <summary>Empty, water, sand and wall.</summary>
    public static ElementSet CreateDefault() => new ElementSet()
        .Add(new StaticElement(ElementId.Empty, "Empty", density: 0))
        .Add(new Liquid(ElementId.Water, "Water", density: 1000) { TerminalSpeed = 12, SlideSpeed = 8 })
        .Add(new Powder(ElementId.Sand, "Sand", density: 1600) { TerminalSpeed = 15, SlideSpeed = 2 })
        .Add(new StaticElement(ElementId.Wall, "Wall", density: 2600));

    public ElementSet Add(Element element)
    {
        if (_elements[element.Id] is { } existing)
            throw new ArgumentException($"Id {element.Id} is already used by {existing.Name}.");
        _elements[element.Id] = element;
        return this;
    }

    public ElementSet Add(Reaction reaction)
    {
        _reactions.Add((reaction.First, reaction.Second), reaction);
        if (reaction.First != reaction.Second)
            _reactions.Add((reaction.Second, reaction.First), new Reaction(
                reaction.Second, reaction.First, reaction.SecondBecomes, reaction.FirstBecomes, reaction.PercentChance));
        return this;
    }

    public bool IsDefined(byte id) => _elements[id] is not null;

    /// <summary>Applies the reaction between two touching cells, if there is one and it triggers.</summary>
    public bool TryReact(ref Cell a, ref Cell b, Roll roll)
    {
        if (!_reactions.TryGetValue((a.Element, b.Element), out Reaction? reaction) || !roll.Chance(reaction.PercentChance))
            return false;
        a = new Cell(reaction.FirstBecomes, a.Shade);
        b = new Cell(reaction.SecondBecomes, b.Shade);
        return true;
    }
}
