using FallingSand.Core;

namespace FallingSand.Readable;

/// <summary>
/// The reference solver: one thread, one cell array, and the rules applied pair by pair.
/// This class only decides who meets whom. See <see cref="Rules"/> for what happens then.
/// </summary>
public sealed class ReadableSimulation : ISimulation
{
    private readonly Cell[] _cells;
    private readonly uint _seed;
    private readonly ElementSet _elements;
    private readonly Rules _rules;
    private Cell _outside;

    public ReadableSimulation(int width, int height, uint seed = 1, ElementSet? elements = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        Width = width;
        Height = height;
        _seed = seed;
        _cells = new Cell[width * height];
        _elements = elements ?? ElementSet.CreateDefault();
        _rules = new Rules(_elements);
    }

    public string Name => "Readable";
    public int Width { get; }
    public int Height { get; }
    public long Tick { get; private set; }

    public Cell this[int x, int y]
    {
        get => _cells[IndexOf(x, y)];
        set
        {
            if (!_elements.IsDefined(value.Element))
                throw new ArgumentException($"Element {value.Element} is not part of this world.");
            _cells[IndexOf(x, y)] = value;
        }
    }

    public void Step(int ticks = 1)
    {
        for (int i = 0; i < ticks; i++, Tick++)
        {
            ForcesPass();
            VerticalPass(PassId.Vertical0, firstY: 0);
            VerticalPass(PassId.Vertical1, firstY: -1);
            DiagonalPass();
            HorizontalPass(PassId.Horizontal0, firstX: 0);
            HorizontalPass(PassId.Horizontal1, firstX: -1);
        }
    }

    private void ForcesPass()
    {
        for (int y = 0; y < Height; y++)
        {
            uint row = RowSeed(y, PassId.Forces);
            for (int x = 0; x < Width; x++)
                _rules.ApplyForces(ref At(x, y), RollAt(row, x));
        }
    }

    private void VerticalPass(PassId pass, int firstY)
    {
        for (int y = firstY; y < Height; y += 2)
        {
            uint row = RowSeed(y, pass);
            for (int x = 0; x < Width; x++)
                _rules.MeetVertically(ref At(x, y), ref At(x, y + 1), RollAt(row, x));
        }
    }

    private void DiagonalPass()
    {
        var offset = Noise.BlockOffset(_seed, Tick);
        for (int y = -offset.Y; y < Height; y += 2)
        {
            uint row = RowSeed(y, PassId.Diagonal);
            for (int x = -offset.X; x < Width; x += 2)
                _rules.MeetInBlock(
                    ref At(x, y), ref At(x + 1, y),
                    ref At(x, y + 1), ref At(x + 1, y + 1), RollAt(row, x));
        }
    }

    private void HorizontalPass(PassId pass, int firstX)
    {
        for (int y = 0; y < Height; y++)
        {
            uint row = RowSeed(y, pass);
            for (int x = firstX; x < Width; x += 2)
                _rules.MeetHorizontally(ref At(x, y), ref At(x + 1, y), RollAt(row, x));
        }
    }

    public void Load(ReadOnlySpan<Cell> cells)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(cells.Length, _cells.Length);
        cells.CopyTo(_cells);
    }

    public void Save(Span<Cell> cells) => _cells.CopyTo(cells);

    public void Render(Span<uint> pixels, ReadOnlySpan<uint> palette)
    {
        for (int i = 0; i < _cells.Length; i++)
            pixels[i] = palette[_cells[i].PaletteIndex];
    }

    public void Dispose() { }

    private uint RowSeed(int y, PassId pass) => Noise.RowSeed(_seed, y, Tick, pass);

    private static Roll RollAt(uint rowSeed, int x) => new(Noise.At(rowSeed, x));

    /// <summary>The cell at a position. Everything outside the world is wall.</summary>
    private ref Cell At(int x, int y)
    {
        if ((uint)x < (uint)Width && (uint)y < (uint)Height)
            return ref _cells[y * Width + x];

        _outside = new Cell(ElementId.Wall);
        return ref _outside;
    }

    private int IndexOf(int x, int y)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)x, (uint)Width, nameof(x));
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)y, (uint)Height, nameof(y));
        return y * Width + x;
    }
}
