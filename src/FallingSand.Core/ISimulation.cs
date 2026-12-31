namespace FallingSand.Core;

/// <summary>A falling sand world. All implementations follow docs/02-simulation-rules.md exactly.</summary>
public interface ISimulation : IDisposable
{
    string Name { get; }
    int Width { get; }
    int Height { get; }

    /// <summary>Number of ticks simulated so far.</summary>
    long Tick { get; }

    /// <summary>Reads or replaces a single cell. Intended for editing, not for bulk transfer.</summary>
    Cell this[int x, int y] { get; set; }

    void Step(int ticks = 1);

    /// <summary>Replaces the whole world, row by row, without resetting <see cref="Tick"/>. The air becomes still.</summary>
    void Load(ReadOnlySpan<Cell> cells);

    /// <summary>Copies the whole world out, row by row.</summary>
    void Save(Span<Cell> cells);

    /// <summary>Copies out the wind, one value per block of 4x4 cells, row by row.</summary>
    void SaveWind(Span<Wind> wind);

    /// <summary>Writes one RGBA pixel per cell, looked up by <see cref="Cell.PaletteIndex"/>.</summary>
    void Render(Span<uint> pixels, ReadOnlySpan<uint> palette);
}
