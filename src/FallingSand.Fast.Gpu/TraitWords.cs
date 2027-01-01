using FallingSand.Core;

namespace FallingSand.Fast.Gpu;

/// <summary>
/// Packs <see cref="Traits"/> into seven 32-bit words per element for the shaders:
/// <code>
/// 0: rank 0-3, terminal speed 4-7, sink speed 8-11, slide speed 12-15, conductivity 16-22, flags 24-31
/// 1: drag rarity 0-7, burn heat 8-15, hot rarity 16-23, cold rarity 24-31
/// 2: hot becomes 0-5, or becomes 6-11, cold becomes 12-17, heat loss 18-31
/// 3: hot limit 0-15, cold limit 16-31
/// 4: new heat when hot 0-15, new heat when cold 16-31
/// 5: ignition impact 0-3, pressure 4-6, fragility 8-11, breaks into 12-17, is debris 18, strength 19-25, blows 26-29
/// 6: acid rarity 0-7, resistance 8-15, is conductor 16, unstable 17, initial heat in degrees above ambient 18-31
/// </code>
/// </summary>
internal static class TraitWords
{
    public const int WordsPerElement = 7;
    public const int Count = ElementId.Limit * WordsPerElement;

    public static uint[] Create()
    {
        var words = new uint[Count];
        for (int id = 0; id < ElementId.Limit; id++)
        {
            Span<uint> w = words.AsSpan(id * WordsPerElement, WordsPerElement);
            w[0] = Traits.Rank[id] | (uint)Traits.TerminalSpeed[id] << 4 | (uint)Traits.SinkSpeed[id] << 8
                 | (uint)Traits.SlideSpeed[id] << 12 | (uint)Traits.Conductivity[id] << 16 | (uint)Traits.Flags[id] << 24;
            w[1] = Traits.DragRarity[id] | (uint)Traits.BurnHeat[id] << 8
                 | (uint)Traits.HotRarity[id] << 16 | (uint)Traits.ColdRarity[id] << 24;
            w[2] = Traits.HotBecomes[id] | (uint)Traits.HotOrBecomes[id] << 6 | (uint)Traits.ColdBecomes[id] << 12 | (uint)Traits.HeatLoss[id] << 18;
            w[3] = Pair(Traits.HotLimit[id], Traits.ColdLimit[id]);
            w[4] = Pair(Traits.HotNewHeat[id], Traits.ColdNewHeat[id]);
            w[5] = Traits.IgnitionImpact[id] | (uint)Traits.Pressure[id] << 4 | (uint)Traits.Fragility[id] << 8
                 | (uint)Traits.BreaksInto[id] << 12 | (uint)Traits.IsDebris[id] << 18
                 | (uint)Traits.Strength[id] << 19 | (uint)Traits.Blows[id] << 26;
            w[6] = Traits.AcidRarity[id] | (uint)Traits.Resistance[id] << 8 | (uint)Traits.IsConductor[id] << 16 | (uint)Traits.Unstable[id] << 17
                 | (uint)(Traits.InitialHeat[id] / Heat.UnitsPerDegree) << 18;
        }
        return words;
    }

    private static uint Pair(short low, short high) => (ushort)low | (uint)(ushort)high << 16;
}
