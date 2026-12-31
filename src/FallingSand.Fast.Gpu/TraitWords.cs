using FallingSand.Core;

namespace FallingSand.Fast.Gpu;

/// <summary>
/// Packs <see cref="Traits"/> into five 32-bit words per element for the shaders:
/// <code>
/// 0: rank 0-3, terminal speed 4-7, sink speed 8-11, slide speed 12-15, conductivity 16-22, flags 24-30
/// 1: drag rarity 0-7, burn heat 8-15, hot rarity 16-23, cold rarity 24-31
/// 2: hot becomes 0-3, cold becomes 4-7, heat loss 16-31
/// 3: hot limit 0-15, cold limit 16-31
/// 4: new heat when hot 0-15, new heat when cold 16-31
/// </code>
/// </summary>
internal static class TraitWords
{
    public const int WordsPerElement = 5;
    public const int Count = 16 * WordsPerElement;

    public static uint[] Create()
    {
        var words = new uint[Count];
        for (int id = 0; id < 16; id++)
        {
            Span<uint> w = words.AsSpan(id * WordsPerElement, WordsPerElement);
            w[0] = Traits.Rank[id] | (uint)Traits.TerminalSpeed[id] << 4 | (uint)Traits.SinkSpeed[id] << 8
                 | (uint)Traits.SlideSpeed[id] << 12 | (uint)Traits.Conductivity[id] << 16 | (uint)Traits.Flags[id] << 24;
            w[1] = Traits.DragRarity[id] | (uint)Traits.BurnHeat[id] << 8
                 | (uint)Traits.HotRarity[id] << 16 | (uint)Traits.ColdRarity[id] << 24;
            w[2] = Traits.HotBecomes[id] | (uint)Traits.ColdBecomes[id] << 4 | (uint)(ushort)Traits.HeatLoss[id] << 16;
            w[3] = Pair(Traits.HotLimit[id], Traits.ColdLimit[id]);
            w[4] = Pair(Traits.HotNewHeat[id], Traits.ColdNewHeat[id]);
        }
        return words;
    }

    /// <summary>One bit per element: set for empty space and gases.</summary>
    public static uint CreateThinMask()
    {
        uint mask = 0;
        foreach (Material material in Materials.All)
            if (material.IsThin) mask |= 1u << material.Id;
        return mask;
    }

    private static uint Pair(short low, short high) => (ushort)low | (uint)(ushort)high << 16;
}
