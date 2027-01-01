using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using FallingSand.Core;

namespace FallingSand.Fast;

/// <summary>
/// The fast CPU solver: AVX2 kernels, trapezoid tiling over rows and ticks, and sleeping chunks.
/// See docs/03-performance-design.md.
/// </summary>
public sealed unsafe class CpuSimulation : ISimulation
{
    private const int MaxTicksPerBatch = 4;
    private const int PassesPerTick = 6;
    private const int BandHeight = 32;

    /// <summary>Below this many chunks, waking other threads costs more than it saves.</summary>
    private const int MinChunksForThreads = 12;

    private readonly uint _seed;
    private readonly int _stride;
    private readonly int _bandCount;
    private readonly short* _allocation;
    private readonly short* _cells;
    private readonly short* _heat;
    private readonly AirField _air;
    private readonly ChunkMap _chunks;
    private readonly WorkerPool _pool;
    private readonly WorkerPool _callerOnly = new(1);
    private readonly Action<int> _runBand;
    private readonly Action<int> _runSeam;
    private int _batchTicks, _hasCracked;
    private bool _disposed;

    /// <param name="threads">Number of threads including the caller; 0 means one per logical processor.</param>
    public CpuSimulation(int width, int height, uint seed = 1, int threads = 0)
    {
        if (!Avx2.IsSupported) throw new PlatformNotSupportedException("The fast CPU solver needs AVX2.");
        if (width <= 0 || width % Kernels.ChunkSize != 0 || height <= 0 || height % Kernels.ChunkSize != 0 || width > short.MaxValue)
            throw new ArgumentException($"Width and height must be positive multiples of {Kernels.ChunkSize}.");

        Width = width;
        Height = height;
        _seed = seed;
        _bandCount = height / BandHeight;
        _chunks = new ChunkMap(width / Kernels.ChunkSize, height / Kernels.ChunkSize);
        _pool = new WorkerPool(threads > 0 ? threads : Environment.ProcessorCount);
        _runBand = RunBand;
        _runSeam = RunSeam;

        // A border of 32 boundary cells at each side keeps rows aligned; one boundary row above and below.
        // Cells come first, then the heat of each cell in the same arrangement.
        _stride = width + 64;
        nuint count = (nuint)_stride * (nuint)(height + 2);
        _allocation = (short*)NativeMemory.AlignedAlloc(2 * count * sizeof(short), 64);
        NativeMemory.Clear(_allocation, 2 * count * sizeof(short));
        new Span<short>(_allocation, checked((int)count)).Fill((short)PackedCell.Boundary);
        _cells = _allocation + _stride + 32;
        _heat = _cells + count;
        for (int y = 0; y < height; y++) new Span<short>(RowAt(y).Cells, width).Clear();
        _air = new AirField(width / AirRules.CellSize, height / AirRules.CellSize, _chunks, RowAt, Crack);
    }

    public string Name => "CPU";
    public int Width { get; }
    public int Height { get; }
    public long Tick { get; private set; }

    /// <summary>Share of the world that was processed in the latest batch.</summary>
    public double ActiveFraction =>
        (double)_chunks.ProcessedChunks * Kernels.ChunkSize * Kernels.ChunkSize / ((long)Width * Height);

    public Cell this[int x, int y]
    {
        get
        {
            CheckPosition(x, y);
            return PackedCell.Unpack((ushort)RowAt(y).Cells[x], RowAt(y).Heat[x]);
        }
        set
        {
            CheckPosition(x, y);
            RowAt(y).Cells[x] = (short)PackedCell.Pack(value);
            RowAt(y).Heat[x] = PackedCell.PackHeat(value);
            _chunks.Wake(x / Kernels.ChunkSize, y / Kernels.ChunkSize);
        }
    }

    public void Step(int ticks = 1)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        while (ticks > 0)
        {
            // A batch never runs past the next move of the air.
            _batchTicks = Math.Min(ticks, MaxTicksPerBatch - (int)(Tick % AirRules.TicksPerStep));
            _chunks.BeginBatch();
            if (Tick % AirRules.TicksPerStep == 0) MoveAir();
            if (_chunks.ProcessedChunks > 0)
            {
                WorkerPool pool = _chunks.ProcessedChunks < MinChunksForThreads ? _callerOnly : _pool;
                pool.Run(_bandCount, _runBand);
                pool.Run(_bandCount - 1, _runSeam);
            }
            _chunks.EndBatch(_batchTicks);
            Tick += _batchTicks;
            ticks -= _batchTicks;
        }
    }

    private void MoveAir()
    {
        _hasCracked = 0;
        _air.Step(_pool);
        // What broke may have been in a chunk that was asleep, and must move in this batch already.
        if (_hasCracked != 0) _chunks.BeginBatch();
    }

    /// <summary>Breaks what cannot withstand the pressure in one air cell: the readable solver's method of the same name.</summary>
    private void Crack(int airX, int airY, int pushX, int pushY)
    {
        int strain = Math.Max(Math.Abs(pushX), Math.Abs(pushY));
        for (int y = airY * AirRules.CellSize; y < (airY + 1) * AirRules.CellSize; y++)
        {
            uint seed = Noise.RowSeed(_seed, y, Tick, PassId.Crack);
            for (int x = airX * AirRules.CellSize; x < (airX + 1) * AirRules.CellSize; x++)
            {
                Cell cell = PackedCell.Unpack((ushort)RowAt(y).Cells[x], RowAt(y).Heat[x]);
                int strength = Traits.Strength[cell.Element] * AirRules.PressureUnit;
                if (strength == 0 || strain < strength || (Noise.At(seed, x) & 3) != 0) continue;

                bool isSideways = Math.Abs(pushX) >= Math.Abs(pushY);
                var piece = new Cell(Traits.BreaksInto[cell.Element], cell.Shade, cell.Heat);
                if (isSideways) piece.Vx = (sbyte)(Math.Sign(pushX) * AirRules.CrackSpeed);
                else piece.Vy = (sbyte)(Math.Sign(pushY) * AirRules.CrackSpeed);
                RowAt(y).Cells[x] = (short)PackedCell.Pack(piece);
                RowAt(y).Heat[x] = PackedCell.PackHeat(piece);
                _chunks.Wake(x / Kernels.ChunkSize, y / Kernels.ChunkSize);
                Volatile.Write(ref _hasCracked, 1);
            }
        }
    }

    /// <summary>
    /// Phase A: all passes on one band. Each pass that pairs up rows leaves the outermost row on each
    /// side incomplete, so the next pass works on one row less there. World edges do not shrink.
    /// </summary>
    private void RunBand(int band)
    {
        bool first = band == 0, last = band == _bandCount - 1;
        int shrink = 0;
        for (int pass = 0; pass < _batchTicks * PassesPerTick; pass++)
        {
            int top = first ? -1 : band * BandHeight + shrink;
            int bottom = last ? Height + 1 : (band + 1) * BandHeight - shrink;
            if (PairsRows(pass))
            {
                RunPass(pass, top, bottom - 1);
                shrink++;
            }
            else RunPass(pass, Math.Max(top, 0), Math.Min(bottom, Height));
        }
    }

    /// <summary>Phase B: exactly the row operations around a band border that phase A left out.</summary>
    private void RunSeam(int seam)
    {
        int border = (seam + 1) * BandHeight;
        int reach = 0;
        for (int pass = 0; pass < _batchTicks * PassesPerTick; pass++)
        {
            if (PairsRows(pass))
            {
                RunPass(pass, border - reach - 1, border + reach);
                reach++;
            }
            else RunPass(pass, border - reach, border + reach);
        }
    }

    private static bool PairsRows(int pass) =>
        (PassId)(pass % PassesPerTick) is PassId.Vertical0 or PassId.Vertical1 or PassId.Diagonal;

    /// <summary>Runs one pass on the rows, or on the row pairs whose upper row is, in [firstY, endY).</summary>
    private void RunPass(int pass, int firstY, int endY)
    {
        var id = (PassId)(pass % PassesPerTick);
        long tick = Tick + pass / PassesPerTick;
        var offset = id == PassId.Diagonal ? Noise.BlockOffset(_seed, tick) : default;

        int step = 1;
        if (PairsRows(pass))
        {
            // Pairs start on even rows, or on odd rows (including -1) if the pass is offset.
            int parity = id == PassId.Vertical1 ? 1 : offset.Y;
            firstY += (firstY ^ parity) & 1;
            step = 2;
        }

        for (int y = firstY; y < endY; y += step)
        {
            int chunkRow = Math.Max(y, 0) / Kernels.ChunkSize;
            ReadOnlySpan<ChunkMap.Run> runs = _chunks.RunsInRow(chunkRow);
            if (runs.IsEmpty) continue;

            Row row = RowAt(y), below = RowAt(y + 1);
            uint seed = Noise.RowSeed(_seed, y, tick, id);
            short* windX = _air.HasWind ? _air.WindXOfRow(y) : null, windY = _air.HasWind ? _air.WindYOfRow(y) : null;
            foreach (var (first, end) in runs)
            {
                switch (id)
                {
                    case PassId.Forces:
                        Kernels.Forces(row, first, end, seed, windX, windY, _chunks.ActivityOfRow(chunkRow));
                        break;
                    case PassId.Vertical0 or PassId.Vertical1:
                        Kernels.Vertical(row, below, first, end, seed);
                        break;
                    case PassId.Diagonal:
                        Kernels.Diagonal(row, below, first, end, offset.X, seed, _chunks.ActivityOfRow(chunkRow));
                        break;
                    case PassId.Horizontal0:
                        Kernels.Horizontal(row, first, end, 0, seed);
                        break;
                    case PassId.Horizontal1:
                        Kernels.Horizontal(row, first, end, 1, seed);
                        break;
                }
            }
        }
    }

    public void Load(ReadOnlySpan<Cell> cells)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(cells.Length, Width * Height);
        for (int y = 0; y < Height; y++)
        {
            Row row = RowAt(y);
            ReadOnlySpan<Cell> source = cells.Slice(y * Width, Width);
            for (int x = 0; x < source.Length; x++)
            {
                row.Cells[x] = (short)PackedCell.Pack(source[x]);
                row.Heat[x] = PackedCell.PackHeat(source[x]);
            }
        }
        _air.Clear();
        _chunks.WakeAll();
    }

    public void Save(Span<Cell> cells)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(cells.Length, Width * Height);
        for (int y = 0; y < Height; y++)
        {
            Row row = RowAt(y);
            Span<Cell> target = cells.Slice(y * Width, Width);
            for (int x = 0; x < target.Length; x++) target[x] = PackedCell.Unpack((ushort)row.Cells[x], row.Heat[x]);
        }
    }

    public void SaveWind(Span<Wind> wind)
    {
        int columns = Width / AirRules.CellSize, rows = Height / AirRules.CellSize;
        ArgumentOutOfRangeException.ThrowIfNotEqual(wind.Length, columns * rows);
        for (int y = 0; y < rows; y++)
            for (int x = 0; x < columns; x++)
                wind[y * columns + x] = _air.WindAt(x, y);
    }

    public void SavePressure(Span<short> pressure)
    {
        int columns = Width / AirRules.CellSize, rows = Height / AirRules.CellSize;
        ArgumentOutOfRangeException.ThrowIfNotEqual(pressure.Length, columns * rows);
        for (int y = 0; y < rows; y++)
            for (int x = 0; x < columns; x++)
                pressure[y * columns + x] = _air.PressureAt(x, y);
    }

    public void PushAir(ReadOnlySpan<AirPush> pushes)
    {
        foreach (AirPush push in pushes) _air.Push(push);
    }

    public void Render(Span<uint> pixels, ReadOnlySpan<uint> palette)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(pixels.Length, Width * Height);
        ArgumentOutOfRangeException.ThrowIfLessThan(palette.Length, PackedCell.PaletteSize);
        fixed (uint* target = pixels, colors = palette)
        {
            // Lambdas cannot capture fixed locals, but plain pointer copies are fine while we stay in scope.
            uint* t = target, c = colors;
            _pool.Run(_bandCount, band =>
            {
                for (int y = band * BandHeight; y < (band + 1) * BandHeight; y++)
                    PackedCell.Render((ushort*)RowAt(y).Cells, RowAt(y).Heat, t + (long)y * Width, Width, c);
            });
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _pool.Dispose();
        _callerOnly.Dispose();
        _air.Dispose();
        NativeMemory.AlignedFree(_allocation);
    }

    private Row RowAt(int y) => new(_cells + (nint)y * _stride, _heat + (nint)y * _stride);

    private void CheckPosition(int x, int y)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)x, (uint)Width, nameof(x));
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)y, (uint)Height, nameof(y));
    }
}
