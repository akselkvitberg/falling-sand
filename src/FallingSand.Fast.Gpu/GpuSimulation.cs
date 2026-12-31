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

    private static readonly Lock ShaderLoading = new();

    private readonly uint _seed;
    private readonly GraphicsDevice _device;
    private readonly ushort[] _host;
    private readonly UploadBuffer<uint> _upload;
    private readonly ReadBackBuffer<uint> _readBack;
    private ReadWriteBuffer<uint> _front;
    private ReadWriteBuffer<uint> _back;
    private bool _hostIsCurrent = true;
    private bool _deviceIsCurrent;

    public GpuSimulation(int width, int height, uint seed = 1, GraphicsDevice? device = null)
    {
        if (width <= 0 || width % 2 != 0 || height <= 0)
            throw new ArgumentException("Width must be positive and even, and height positive.");

        Width = width;
        Height = height;
        _seed = seed;
        _device = device ?? GraphicsDevice.GetDefault();
        _host = new ushort[width * height];
        int length = width * height / 2;
        _upload = _device.AllocateUploadBuffer<uint>(length);
        _readBack = _device.AllocateReadBackBuffer<uint>(length);
        _front = _device.AllocateReadWriteBuffer<uint>(length);
        _back = _device.AllocateReadWriteBuffer<uint>(length);

        // Zero ticks: only loads the shader, so that the first real step does not stall. ComputeSharp
        // throws if two threads load the same shader at once, hence the lock.
        lock (ShaderLoading) _device.For(1, 1, new TileShader(_front, _back, width, height, 0, seed, 0));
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
            FetchFromDevice();
            return PackedCell.Unpack(_host[index]);
        }
        set
        {
            int index = IndexOf(x, y);
            ushort packed = PackedCell.Pack(value);
            FetchFromDevice();
            _host[index] = packed;
            _deviceIsCurrent = false;
        }
    }

    public void Step(int ticks = 1)
    {
        if (ticks <= 0) return;
        SendToDevice();

        // A thread group covers one tile, so there are as many groups as tile cores that fit the world.
        int threadsX = (Width + TileShader.CoreSize - 1) / TileShader.CoreSize * (TileShader.TileSize / 2);
        int threadsY = (Height + TileShader.CoreSize - 1) / TileShader.CoreSize * (TileShader.TileSize / 2);

        while (ticks > 0)
        {
            using ComputeContext context = _device.CreateComputeContext();
            for (int i = 0; i < MaxDispatchesPerSubmit && ticks > 0; i++)
            {
                int batch = Math.Min(ticks, TileShader.TicksPerDispatch);
                context.For(threadsX, threadsY,
                    new TileShader(_front, _back, Width, Height, batch, _seed, (uint)Tick));
                context.Barrier(_back);
                (_front, _back) = (_back, _front);
                Tick += batch;
                ticks -= batch;
            }
        }
        _hostIsCurrent = false;
    }

    public void Load(ReadOnlySpan<Cell> cells)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(cells.Length, _host.Length);
        for (int i = 0; i < cells.Length; i++) _host[i] = PackedCell.Pack(cells[i]);
        _hostIsCurrent = true;
        _deviceIsCurrent = false;
    }

    public void Save(Span<Cell> cells)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(cells.Length, _host.Length);
        FetchFromDevice();
        for (int i = 0; i < _host.Length; i++) cells[i] = PackedCell.Unpack(_host[i]);
    }

    public void Render(Span<uint> pixels, ReadOnlySpan<uint> palette)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(pixels.Length, _host.Length);
        ArgumentOutOfRangeException.ThrowIfLessThan(palette.Length, 16);
        FetchFromDevice();
        fixed (ushort* cells = _host)
        fixed (uint* target = pixels, colors = palette)
            PackedCell.Render(cells, target, _host.Length, colors);
    }

    public void Dispose()
    {
        _front.Dispose();
        _back.Dispose();
        _upload.Dispose();
        _readBack.Dispose();
    }

    private void SendToDevice()
    {
        if (_deviceIsCurrent) return;
        MemoryMarshal.Cast<ushort, uint>(_host).CopyTo(_upload.Span);
        _upload.CopyTo(_front);
        _deviceIsCurrent = true;
    }

    private void FetchFromDevice()
    {
        if (_hostIsCurrent) return;
        _front.CopyTo(_readBack);
        _readBack.Span.CopyTo(MemoryMarshal.Cast<ushort, uint>(_host));
        _hostIsCurrent = true;
    }

    private int IndexOf(int x, int y)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)x, (uint)Width, nameof(x));
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)y, (uint)Height, nameof(y));
        return y * Width + x;
    }
}
