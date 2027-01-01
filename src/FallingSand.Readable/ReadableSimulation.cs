using FallingSand.Core;

namespace FallingSand.Readable;

/// <summary>
/// The reference solver: one thread, one cell array, and the rules applied pair by pair.
/// This class only decides who meets whom. See <see cref="MotionRules"/>, <see cref="HeatRules"/>,
/// <see cref="ContactRules"/> and <see cref="Air"/> for what happens then.
/// </summary>
public sealed class ReadableSimulation : ISimulation
{
    private readonly Cell[] _cells;
    private readonly uint _seed;
    private readonly ElementSet _elements;
    private readonly MotionRules _motion;
    private readonly HeatRules _heat;
    private readonly ContactRules _contact;
    private readonly Air _air;
    private Cell _outside;

    public ReadableSimulation(int width, int height, uint seed = 1, ElementSet? elements = null)
    {
        if (width <= 0 || width % AirRules.CellSize != 0 || height <= 0 || height % AirRules.CellSize != 0)
            throw new ArgumentException($"Width and height must be positive multiples of {AirRules.CellSize}.");
        Width = width;
        Height = height;
        _seed = seed;
        _cells = new Cell[width * height];
        _elements = elements ?? ElementSet.CreateDefault();
        _motion = new MotionRules(_elements);
        _heat = new HeatRules(_elements);
        _contact = new ContactRules(_elements);
        _air = new Air(width / AirRules.CellSize, height / AirRules.CellSize);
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
            if (!_elements.IsPlaceable(value.Element))
                throw new ArgumentException($"Element {value.Element} is not part of this world.");
            _cells[IndexOf(x, y)] = value;
        }
    }

    public void Step(int ticks = 1)
    {
        for (int i = 0; i < ticks; i++, Tick++)
        {
            if (Tick % AirRules.TicksPerStep == 0) MoveAir();
            ForcesPass();
            VerticalPass(PassId.Vertical0, firstY: 0);
            VerticalPass(PassId.Vertical1, firstY: -1);
            DiagonalPass();
            HorizontalPass(PassId.Horizontal0, firstX: 0);
            HorizontalPass(PassId.Horizontal1, firstX: -1);
        }
    }

    private void MoveAir()
    {
        for (int y = 0; y < _air.Rows; y++)
            for (int x = 0; x < _air.Columns; x++)
                _air.SetSource(x, y, SourceAt(x * AirRules.CellSize, y * AirRules.CellSize));
        _air.Step();

        for (int y = 0; y < _air.Rows; y++)
            for (int x = 0; x < _air.Columns; x++)
                Crack(x, y);
    }

    /// <summary>Breaks what cannot withstand the difference in pressure between two opposite sides of an air cell.</summary>
    private void Crack(int airX, int airY)
    {
        int pushX = _air.PressureAt(airX - 1, airY) - _air.PressureAt(airX + 1, airY);
        int pushY = _air.PressureAt(airX, airY - 1) - _air.PressureAt(airX, airY + 1);
        int strain = Math.Max(Math.Abs(pushX), Math.Abs(pushY));
        if (strain < AirRules.PressureUnit) return;

        for (int y = airY * AirRules.CellSize; y < (airY + 1) * AirRules.CellSize; y++)
        {
            uint row = RowSeed(y, PassId.Crack);
            for (int x = airX * AirRules.CellSize; x < (airX + 1) * AirRules.CellSize; x++)
                _contact.Crack(ref At(x, y), strain, pushX, pushY, RollAt(row, x));
        }
    }

    /// <summary>Sums up what the 4x4 cells from (left, top) do to the air.</summary>
    private Air.Source SourceAt(int left, int top)
    {
        int filled = 0, heat = 0, momentumX = 0, momentumY = 0, pressure = 0;
        for (int y = top; y < top + AirRules.CellSize; y++)
            for (int x = left; x < left + AirRules.CellSize; x++)
            {
                ref Cell cell = ref At(x, y);
                heat += cell.Heat >> 4;
                Material material = _elements[cell].Material;
                pressure += material.Pressure;
                if (material.IsFan && cell.Vx > 0)
                {
                    momentumX += material.Blows.X * AirRules.FanForce;
                    momentumY += material.Blows.Y * AirRules.FanForce;
                }
                if (material.IsThin) continue;
                filled++;
                if (!material.IsMovable) continue;
                momentumX += cell.Vx;
                momentumY += cell.Vy;
            }
        return new Air.Source(filled >= AirRules.BlockingCells, heat, momentumX, momentumY, pressure);
    }

    /// <summary>Everything a cell does without a partner.</summary>
    private void ForcesPass()
    {
        for (int y = 0; y < Height; y++)
        {
            uint row = RowSeed(y, PassId.Forces);
            for (int x = 0; x < Width; x++)
            {
                ref Cell cell = ref At(x, y);
                Roll roll = RollAt(row, x);
                _heat.Lose(ref cell, roll);
                _motion.ApplyForces(ref cell, _air.WindAt(x / AirRules.CellSize, y / AirRules.CellSize), roll);
                _contact.FadeCharge(ref cell);
                _heat.ChangePhase(ref cell, roll);
            }
        }
    }

    private void VerticalPass(PassId pass, int firstY)
    {
        for (int y = firstY; y < Height; y += 2)
        {
            uint row = RowSeed(y, pass);
            for (int x = 0; x < Width; x++)
            {
                ref Cell top = ref At(x, y), bottom = ref At(x, y + 1);
                Roll roll = RollAt(row, x);
                _heat.Exchange(ref top, ref bottom);
                HeatRules.Convect(ref top, ref bottom, roll);
                _contact.Touch(ref top, ref bottom, isVertical: true, roll);
                _motion.MeetVertically(ref top, ref bottom, roll);
            }
        }
    }

    private void DiagonalPass()
    {
        var offset = Noise.BlockOffset(_seed, Tick);
        for (int y = -offset.Y; y < Height; y += 2)
        {
            uint row = RowSeed(y, PassId.Diagonal);
            for (int x = -offset.X; x < Width; x += 2)
                _motion.MeetInBlock(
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
            {
                ref Cell left = ref At(x, y), right = ref At(x + 1, y);
                _heat.Exchange(ref left, ref right);
                Roll roll = RollAt(row, x);
                _contact.Touch(ref left, ref right, isVertical: false, roll);
                _motion.MeetHorizontally(ref left, ref right, roll);
            }
        }
    }

    public void Load(ReadOnlySpan<Cell> cells)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(cells.Length, _cells.Length);
        cells.CopyTo(_cells);
        _air.Clear();
    }

    public void Save(Span<Cell> cells) => _cells.CopyTo(cells);

    public void SaveWind(Span<Wind> wind)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(wind.Length, _air.Columns * _air.Rows);
        for (int y = 0; y < _air.Rows; y++)
            for (int x = 0; x < _air.Columns; x++)
                wind[y * _air.Columns + x] = _air.WindAt(x, y);
    }

    public void SavePressure(Span<short> pressure)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(pressure.Length, _air.Columns * _air.Rows);
        for (int y = 0; y < _air.Rows; y++)
            for (int x = 0; x < _air.Columns; x++)
                pressure[y * _air.Columns + x] = (short)_air.PressureAt(x, y);
    }

    public void PushAir(ReadOnlySpan<AirPush> pushes)
    {
        foreach (AirPush push in pushes) _air.Push(push);
    }

    public void Render(Span<uint> pixels, ReadOnlySpan<uint> palette)
    {
        for (int i = 0; i < _cells.Length; i++)
            pixels[i] = Shading.ColorOf(_cells[i], palette);
    }

    public void Dispose() { }

    private uint RowSeed(int y, PassId pass) => Noise.RowSeed(_seed, y, Tick, pass);

    private static Roll RollAt(uint rowSeed, int x) => new(Noise.At(rowSeed, x));

    /// <summary>The cell at a position. Outside the world there is only boundary.</summary>
    private ref Cell At(int x, int y)
    {
        if ((uint)x < (uint)Width && (uint)y < (uint)Height)
            return ref _cells[y * Width + x];

        _outside = new Cell(ElementId.Boundary);
        return ref _outside;
    }

    private int IndexOf(int x, int y)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)x, (uint)Width, nameof(x));
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)y, (uint)Height, nameof(y));
        return y * Width + x;
    }
}
