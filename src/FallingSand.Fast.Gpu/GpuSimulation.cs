using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using ComputeSharp;
using FallingSand.Core;

namespace FallingSand.Fast.Gpu;

/// <summary>
/// The GPU solver. The world lives in video memory, two cells per 32-bit element. System memory holds a
/// copy that is refreshed only when a cell is read, and sent back only after a cell has been written.
/// </summary>
public sealed unsafe class GpuSimulation : ISimulation
{
    /// <summary>Limits the length of one command list, so that Windows never sees the GPU as hung.</summary>
    private const int MaxDispatchesPerSubmit = 32;

    /// <summary>Rows that one thread turns into pixels at a time.</summary>
    private const int RowsPerStripe = 128;

    private const string TrimmingIsSafe = "ComputeSharp reads the fields of the element types. They are uint, int, int2 and int4, and the last two are kept.";

    private static readonly Lock ShaderLoading = new();

    /// <summary>One kind of cell data: its two buffers in video memory and its copy in system memory.</summary>
    [method: UnconditionalSuppressMessage("Trimming", "IL2026", Justification = TrimmingIsSafe)]
    private sealed class Plane<T>(GraphicsDevice device, int cells) : IDisposable where T : unmanaged
    {
        private readonly UploadBuffer<uint> _upload = device.AllocateUploadBuffer<uint>(cells / 2);
        private readonly ReadBackBuffer<uint> _readBack = device.AllocateReadBackBuffer<uint>(cells / 2);

        public readonly T[] Host = new T[cells];
        public ReadWriteBuffer<uint> Front = device.AllocateReadWriteBuffer<uint>(cells / 2);
        public ReadWriteBuffer<uint> Back = device.AllocateReadWriteBuffer<uint>(cells / 2);
        public bool HostIsCurrent = true;

        public void Swap()
        {
            (Front, Back) = (Back, Front);
            HostIsCurrent = false;
        }

        public void Send()
        {
            MemoryMarshal.Cast<T, uint>(Host).CopyTo(_upload.Span);
            _upload.CopyTo(Front);
        }

        public T[] Fetch()
        {
            if (!HostIsCurrent)
            {
                Front.CopyTo(_readBack);
                _readBack.Span.CopyTo(MemoryMarshal.Cast<T, uint>(Host));
                HostIsCurrent = true;
            }
            return Host;
        }

        public void Dispose()
        {
            Front.Dispose();
            Back.Dispose();
            _upload.Dispose();
            _readBack.Dispose();
        }
    }

    private readonly uint _seed;
    private readonly GraphicsDevice _device;
    private readonly Plane<ushort> _cells;
    private readonly Plane<short> _heat;
    private readonly ReadOnlyBuffer<uint> _traits;

    private readonly int _airColumns, _airRows;
    private readonly ReadWriteBuffer<int4> _airSources;
    private readonly ReadWriteBuffer<int> _airPressures;
    private readonly ReadWriteBuffer<int2> _airSpeeds;
    private readonly ReadWriteBuffer<int2> _winds;
    private bool _deviceIsCurrent;

    [DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(int2))]
    [DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(int4))]
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = TrimmingIsSafe)]
    public GpuSimulation(int width, int height, uint seed = 1, GraphicsDevice? device = null)
    {
        if (width <= 0 || width % AirRules.CellSize != 0 || height <= 0 || height % AirRules.CellSize != 0)
            throw new ArgumentException($"Width and height must be positive multiples of {AirRules.CellSize}.");

        Width = width;
        Height = height;
        _seed = seed;
        _device = device ?? GraphicsDevice.GetDefault();
        _cells = new Plane<ushort>(_device, width * height);
        _heat = new Plane<short>(_device, width * height);
        _traits = _device.AllocateReadOnlyBuffer(TraitWords.Create());

        _airColumns = width / AirRules.CellSize;
        _airRows = height / AirRules.CellSize;
        int airCells = _airColumns * _airRows;
        _airSources = _device.AllocateReadWriteBuffer<int4>(airCells);
        _airPressures = _device.AllocateReadWriteBuffer<int>(airCells, AllocationMode.Clear);
        _airSpeeds = _device.AllocateReadWriteBuffer<int2>(airCells, AllocationMode.Clear);
        _winds = _device.AllocateReadWriteBuffer<int2>(airCells, AllocationMode.Clear);

        // Runs everything once on the empty world, so that the first real step does not stall while
        // shaders load. ComputeSharp throws if two threads load the same shader at once, hence the lock.
        lock (ShaderLoading)
        {
            using ComputeContext context = _device.CreateComputeContext();
            MoveAir(context);
            MoveCells(context, ticks: 0);
        }
    }

    public string Name => "GPU";
    public string DeviceName => _device.Name;
    public int Width { get; }
    public int Height { get; }
    public long Tick { get; private set; }

    public Cell this[int x, int y]
    {
        get
        {
            int index = IndexOf(x, y);
            return PackedCell.Unpack(_cells.Fetch()[index], _heat.Fetch()[index]);
        }
        set
        {
            int index = IndexOf(x, y);
            ushort packed = PackedCell.Pack(value);
            _cells.Fetch()[index] = packed;
            _heat.Fetch()[index] = PackedCell.PackHeat(value);
            _deviceIsCurrent = false;
        }
    }

    public void Step(int ticks = 1)
    {
        if (ticks <= 0) return;
        if (!_deviceIsCurrent)
        {
            _cells.Send();
            _heat.Send();
            _deviceIsCurrent = true;
        }

        while (ticks > 0)
        {
            using ComputeContext context = _device.CreateComputeContext();
            for (int i = 0; i < MaxDispatchesPerSubmit && ticks > 0; i++)
            {
                int ticksUntilAirMoves = AirRules.TicksPerStep - (int)(Tick % AirRules.TicksPerStep);
                if (ticksUntilAirMoves == AirRules.TicksPerStep) MoveAir(context);

                int batch = Math.Min(Math.Min(ticks, TileShader.TicksPerDispatch), ticksUntilAirMoves);
                MoveCells(context, batch);
                Tick += batch;
                ticks -= batch;
            }
        }
    }

    private void MoveAir(in ComputeContext context)
    {
        context.For(_airColumns, _airRows, new GatherShader(_cells.Front, _heat.Front, _airSources, _traits, Width));
        context.Barrier(_airSources);
        context.For(_airColumns, _airRows, new PressureShader(_airSources, _airPressures, _airSpeeds, _airColumns, _airRows));
        context.Barrier(_airPressures);
        context.For(_airColumns, _airRows, new SpeedShader(_airSources, _airPressures, _airSpeeds, _airColumns));
        context.Barrier(_airSpeeds);
        context.For(_airColumns, _airRows, new WindShader(_airSpeeds, _winds, _airColumns, _airRows));
        context.Barrier(_winds);
        context.For(_airColumns, _airRows, new CrackShader(
            _cells.Front, _heat.Front, _airPressures, _traits, _airColumns, _airRows, _seed, (uint)Tick));
        context.Barrier(_cells.Front);
        context.Barrier(_heat.Front);
    }

    private void MoveCells(in ComputeContext context, int ticks)
    {
        // A thread group covers one tile, so there are as many groups as tile cores that fit the world.
        int threadsX = (Width + TileShader.CoreSize - 1) / TileShader.CoreSize * (TileShader.TileSize / 2);
        int threadsY = (Height + TileShader.CoreSize - 1) / TileShader.CoreSize * (TileShader.TileSize / 2);
        context.For(threadsX, threadsY, new TileShader(
            _cells.Front, _heat.Front, _cells.Back, _heat.Back, _winds, _traits, Width, Height, ticks, _seed, (uint)Tick));
        context.Barrier(_cells.Back);
        context.Barrier(_heat.Back);
        _cells.Swap();
        _heat.Swap();
    }

    public void Load(ReadOnlySpan<Cell> cells)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(cells.Length, Width * Height);
        for (int i = 0; i < cells.Length; i++)
        {
            _cells.Host[i] = PackedCell.Pack(cells[i]);
            _heat.Host[i] = PackedCell.PackHeat(cells[i]);
        }
        _cells.HostIsCurrent = _heat.HostIsCurrent = true;
        _deviceIsCurrent = false;

        using ComputeContext context = _device.CreateComputeContext();
        context.Clear(_airPressures);
        context.Clear(_airSpeeds);
        context.Clear(_winds);
    }

    public void Save(Span<Cell> cells)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(cells.Length, Width * Height);
        ushort[] packed = _cells.Fetch();
        short[] heat = _heat.Fetch();
        for (int i = 0; i < packed.Length; i++) cells[i] = PackedCell.Unpack(packed[i], heat[i]);
    }

    public void SaveWind(Span<Wind> wind)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(wind.Length, _airColumns * _airRows);
        int2[] values = _winds.ToArray();
        for (int i = 0; i < values.Length; i++) wind[i] = new Wind((sbyte)values[i].X, (sbyte)values[i].Y);
    }

    public void SavePressure(Span<short> pressure)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(pressure.Length, _airColumns * _airRows);
        int[] values = _airPressures.ToArray();
        for (int i = 0; i < values.Length; i++) pressure[i] = (short)values[i];
    }

    /// <summary>Takes the air to system memory and back, which is fast enough for a few times per frame.</summary>
    public void PushAir(ReadOnlySpan<AirPush> pushes)
    {
        if (pushes.IsEmpty) return;
        int[] pressures = _airPressures.ToArray();
        int2[] speeds = _airSpeeds.ToArray();
        foreach (AirPush push in pushes)
        {
            if (push.X < 0 || push.X >= _airColumns || push.Y < 0 || push.Y >= _airRows) continue;
            int index = push.Y * _airColumns + push.X;
            pressures[index] = AirRules.Clamp(pressures[index] + push.Pressure);
            if (push.X > 0) speeds[index].X = AirRules.Clamp(speeds[index].X + push.SpeedX);
            if (push.Y > 0) speeds[index].Y = AirRules.Clamp(speeds[index].Y + push.SpeedY);
        }
        _airPressures.CopyFrom(pressures);
        _airSpeeds.CopyFrom(speeds);
    }

    public void Render(Span<uint> pixels, ReadOnlySpan<uint> palette)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(pixels.Length, Width * Height);
        ArgumentOutOfRangeException.ThrowIfLessThan(palette.Length, PackedCell.PaletteSize);
        fixed (ushort* cells = _cells.Fetch())
        fixed (short* heats = _heat.Fetch())
        fixed (uint* target = pixels, colors = palette)
        {
            // Lambdas cannot capture fixed locals, but plain pointer copies are fine while we stay in scope.
            ushort* c = cells;
            short* h = heats;
            uint* t = target, p = colors;
            int cellsPerStripe = Width * RowsPerStripe;
            Parallel.For(0, (Height + RowsPerStripe - 1) / RowsPerStripe, stripe =>
            {
                long from = (long)stripe * cellsPerStripe;
                PackedCell.Render(c + from, h + from, t + from, (int)Math.Min(cellsPerStripe, (long)Width * Height - from), p);
            });
        }
    }

    public void Dispose()
    {
        _cells.Dispose();
        _heat.Dispose();
        _traits.Dispose();
        _airSources.Dispose();
        _airPressures.Dispose();
        _airSpeeds.Dispose();
        _winds.Dispose();
    }

    private int IndexOf(int x, int y)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)x, (uint)Width, nameof(x));
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)y, (uint)Height, nameof(y));
        return y * Width + x;
    }
}
