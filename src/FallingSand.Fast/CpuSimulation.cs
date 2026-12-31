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
    private readonly ushort* _allocation;
    private readonly ushort* _cells;
    private readonly ChunkMap _chunks;
    private readonly WorkerPool _pool;
    private readonly WorkerPool _callerOnly = new(1);
    private readonly Action<int> _runBand;
    private readonly Action<int> _runSeam;
    private int _batchTicks;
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

        // A border of 32 wall cells at each side keeps rows aligned; one wall row above and below.
        _stride = width + 64;
        nuint count = (nuint)_stride * (nuint)(height + 2);
        _allocation = (ushort*)NativeMemory.AlignedAlloc(count * sizeof(ushort), 64);
        new Span<ushort>(_allocation, checked((int)count)).Fill(PackedCell.Wall);
        _cells = _allocation + _stride + 32;
        for (int y = 0; y < height; y++) new Span<ushort>(Row(y), width).Clear();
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
        get => PackedCell.Unpack(*CellAt(x, y));
        set
        {
            *CellAt(x, y) = PackedCell.Pack(value);
            _chunks.Wake(x / Kernels.ChunkSize, y / Kernels.ChunkSize);
        }
    }

    public void Step(int ticks = 1)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        while (ticks > 0)
        {
            _batchTicks = Math.Min(ticks, MaxTicksPerBatch);
            _chunks.BeginBatch();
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

            ushort* row = Row(y);
            uint seed = Noise.RowSeed(_seed, y, tick, id);
            foreach (var (first, end) in runs)
            {
                switch (id)
                {
                    case PassId.Forces:
                        Kernels.Forces(row, first, end, seed, _chunks.ActivityOfRow(chunkRow));
                        break;
                    case PassId.Vertical0 or PassId.Vertical1:
                        Kernels.Vertical(row, row + _stride, first, end, seed);
                        break;
                    case PassId.Diagonal:
                        Kernels.Diagonal(row, row + _stride, first, end, offset.X, seed, _chunks.ActivityOfRow(chunkRow));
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
            ushort* row = Row(y);
            ReadOnlySpan<Cell> source = cells.Slice(y * Width, Width);
            for (int x = 0; x < source.Length; x++) row[x] = PackedCell.Pack(source[x]);
        }
        _chunks.WakeAll();
    }

    public void Save(Span<Cell> cells)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(cells.Length, Width * Height);
        for (int y = 0; y < Height; y++)
        {
            ushort* row = Row(y);
            Span<Cell> target = cells.Slice(y * Width, Width);
            for (int x = 0; x < target.Length; x++) target[x] = PackedCell.Unpack(row[x]);
        }
    }

    public void Render(Span<uint> pixels, ReadOnlySpan<uint> palette)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(pixels.Length, Width * Height);
        ArgumentOutOfRangeException.ThrowIfLessThan(palette.Length, 16);
        fixed (uint* target = pixels, colors = palette)
        {
            // Lambdas cannot capture fixed locals, but plain pointer copies are fine while we stay in scope.
            uint* t = target, c = colors;
            _pool.Run(_bandCount, band =>
            {
                for (int y = band * BandHeight; y < (band + 1) * BandHeight; y++)
                    PackedCell.Render(Row(y), t + (long)y * Width, Width, c);
            });
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _pool.Dispose();
        _callerOnly.Dispose();
        NativeMemory.AlignedFree(_allocation);
    }

    private ushort* Row(int y) => _cells + (nint)y * _stride;

    private ushort* CellAt(int x, int y)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)x, (uint)Width, nameof(x));
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)y, (uint)Height, nameof(y));
        return Row(y) + x;
    }
}
