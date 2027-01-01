using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using FallingSand.Core;
using static System.Runtime.Intrinsics.Vector256;
using static FallingSand.Fast.Lanes;
using Flag = FallingSand.Fast.Traits.Flag;
using V = System.Runtime.Intrinsics.Vector256<short>;

namespace FallingSand.Fast;

/// <summary>
/// The air simulation of the readable solver's Air class, 16 air cells at a time. Every field is a grid of
/// 16-bit values with a border, so that the edges of the world need no special treatment.
/// Nothing is computed while the air is still and nothing disturbs it.
/// </summary>
internal sealed unsafe class AirField : IDisposable
{
    private const int RowsPerTask = 16;
    private const int CellsPerTask = RowsPerTask * AirRules.CellSize;
    private const int FieldCount = 10;

    /// <summary>Added pressure is summed up in the upper byte of a lane, filled cells in the lower.</summary>
    private const int PressureShift = 8;

    private static readonly Table Flags = new(Traits.Flags), Pressures = new(Traits.Pressure), Blows = new(Traits.Blows);

    private readonly int _columns, _rows, _stride, _taskCount;
    private readonly nuint _fieldLength;
    private readonly short* _allocation;

    // Sources, summed up from the grid cells. Blocked is a mask: -1 or 0.
    private readonly short* _blocked, _heat, _momentumX, _momentumY, _addedPressure;
    private readonly short* _pressure, _speedX, _speedY, _windX, _windY;

    private readonly ChunkMap _chunks;
    private readonly Func<int, Row> _rowAt;
    private readonly Action<int, int, int, int> _crack;
    private readonly Action<int> _gather, _updatePressure, _updateSpeed, _updateWind;
    private int _hasSources, _isMoving;

    /// <param name="crack">Called from many threads with column, row, and the push to the right and down, where the strain could break something.</param>
    public AirField(int columns, int rows, ChunkMap chunks, Func<int, Row> rowAt, Action<int, int, int, int> crack)
    {
        _crack = crack;
        _columns = columns;
        _rows = rows;
        _stride = columns + 2 * Lanes.Count;
        _taskCount = rows / RowsPerTask;
        _fieldLength = (nuint)_stride * (nuint)(rows + 2);
        _allocation = (short*)NativeMemory.AlignedAlloc(_fieldLength * FieldCount * sizeof(short), 64);
        _chunks = chunks;
        _rowAt = rowAt;
        (_gather, _updatePressure, _updateSpeed, _updateWind) = (Gather, UpdatePressure, UpdateSpeed, UpdateWind);

        short* Field(int index) => _allocation + (nuint)index * _fieldLength + _stride + Lanes.Count;
        _blocked = Field(0);
        _heat = Field(1);
        _momentumX = Field(2);
        _momentumY = Field(3);
        _addedPressure = Field(4);
        _pressure = Field(5);
        _speedX = Field(6);
        _speedY = Field(7);
        _windX = Field(8);
        _windY = Field(9);
        Clear();
    }

    /// <summary>False while there is no wind anywhere.</summary>
    public bool HasWind { get; private set; }

    public short* WindXOfRow(int cellY) => _windX + (nint)(cellY / AirRules.CellSize) * _stride;

    public short* WindYOfRow(int cellY) => _windY + (nint)(cellY / AirRules.CellSize) * _stride;

    /// <summary>Still air, and no sources until the next step has gathered them again.</summary>
    public void Clear()
    {
        NativeMemory.Clear(_allocation, _fieldLength * FieldCount * sizeof(short));
        new Span<short>(_allocation, checked((int)_fieldLength)).Fill(-1); // The first field, Blocked, including its border.
        for (int y = 0; y < _rows; y++) new Span<short>(_blocked + (nint)y * _stride, _columns).Clear();
        _isMoving = 0;
        HasWind = false;
    }

    public void Step(WorkerPool pool)
    {
        _hasSources = 0;
        pool.Run(_taskCount, _gather);
        if (_hasSources == 0 && _isMoving == 0)
        {
            HasWind = false;
            return;
        }

        _isMoving = 0;
        pool.Run(_taskCount, _updatePressure);
        pool.Run(_taskCount, _updateSpeed);
        pool.Run(_taskCount, _updateWind);
        HasWind = true;
    }

    /// <summary>
    /// Sums up each 4x4 block of cells. Chunks that are asleep are skipped: nothing in them has changed
    /// since they were last gathered.
    /// </summary>
    private void Gather(int task)
    {
        V anySource = V.Zero;
        foreach (var (first, end) in _chunks.RunsInRow(task * CellsPerTask / Kernels.ChunkSize))
            for (int y = task * RowsPerTask; y < (task + 1) * RowsPerTask; y++)
            {
                Row r0 = _rowAt(y * 4), r1 = _rowAt(y * 4 + 1), r2 = _rowAt(y * 4 + 2), r3 = _rowAt(y * 4 + 3);
                for (int x = first * Kernels.ChunkSize; x < end * Kernels.ChunkSize; x += Lanes.Count)
                {
                    V heat = V.Zero, momentumX = V.Zero, momentumY = V.Zero, counts = V.Zero;
                    Add(r0, x, ref heat, ref momentumX, ref momentumY, ref counts);
                    Add(r1, x, ref heat, ref momentumX, ref momentumY, ref counts);
                    Add(r2, x, ref heat, ref momentumX, ref momentumY, ref counts);
                    Add(r3, x, ref heat, ref momentumX, ref momentumY, ref counts);

                    // Sums of four neighbours. Each half then holds heat, momentum X, momentum Y and counts, two of each.
                    V sums = Avx2.HorizontalAdd(Avx2.HorizontalAdd(heat, momentumX), Avx2.HorizontalAdd(momentumY, counts));
                    V added = sums >> PressureShift & Create(0, 0, 0, 0, 0, 0, -1, -1, 0, 0, 0, 0, 0, 0, -1, -1);
                    V filled = sums & N((1 << PressureShift) - 1);
                    V blocked = GreaterThan(filled, N(AirRules.BlockingCells - 1));

                    nint at = (nint)y * _stride + x / 4;
                    StorePart(sums, 0, _heat + at);
                    StorePart(sums, 1, _momentumX + at);
                    StorePart(sums, 2, _momentumY + at);
                    StorePart(added, 3, _addedPressure + at);
                    StorePart(blocked, 3, _blocked + at);
                    anySource |= sums & Create(-1, -1, -1, -1, -1, -1, 0, 0, -1, -1, -1, -1, -1, -1, 0, 0) | added;
                }
            }
        if (anySource != V.Zero) Volatile.Write(ref _hasSources, 1);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Add(Row row, int x, ref V heat, ref V momentumX, ref V momentumY, ref V counts)
    {
        V cell = Load(row.Cells + x);
        V packedHeat = Load(row.Heat + x);
        if (AreNarrow(packedHeat)) Add<Ids>(cell, packedHeat, ref heat, ref momentumX, ref momentumY, ref counts);
        else Add<WideIds>(cell, packedHeat, ref heat, ref momentumX, ref momentumY, ref counts);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Add<T>(V cell, V packedHeat, ref V heat, ref V momentumX, ref V momentumY, ref V counts) where T : struct, IIds<T>
    {
        T ids = T.For(T.ElementsOf(cell, packedHeat));
        V flags = Lookup(Flags, ids);
        V filled = ~HasBit(flags, (int)Flag.Thin);
        heat += packedHeat >> 4;
        momentumX += filled & HasBit(flags, (int)Flag.Movable) & cell << 5 >> 11; // Solids keep other things there.
        momentumY += filled & Unsettle(cell, filled) >> PackedCell.VyShift;
        if (T.IsWide)
        {
            V blows = Lookup(Blows, ids) & GreaterThan(cell << 5 >> 11, V.Zero), force = N(AirRules.FanForce);
            momentumX += (HasBit(blows, Traits.BlowsRight) & force) - (HasBit(blows, Traits.BlowsLeft) & force);
            momentumY += (HasBit(blows, Traits.BlowsDown) & force) - (HasBit(blows, Traits.BlowsUp) & force);
        }
        counts += (filled & N(1)) + (Lookup(Pressures, ids) << PressureShift);
    }

    /// <summary>Stores the two values of pair <paramref name="part"/> from each half of the vector.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void StorePart(V value, int part, short* target)
    {
        ((int*)target)[0] = value.AsInt32().GetElement(part);
        ((int*)target)[1] = value.AsInt32().GetElement(part + 4);
    }

    private void UpdatePressure(int task)
    {
        for (int y = task * RowsPerTask; y < (task + 1) * RowsPerTask; y++)
        {
            nint row = (nint)y * _stride;
            for (nint at = row; at < row + _columns; at += Lanes.Count)
            {
                V outflow = Load(_speedX + at + 1) - Load(_speedX + at) + Load(_speedY + at + _stride) - Load(_speedY + at);
                V added = Load(_addedPressure + at) * N(AirRules.PressureUnit);
                V pressure = Damp(Clamp(Load(_pressure + at) - Divide(outflow, 1) + added));
                AndNot(pressure, Load(_blocked + at)).Store(_pressure + at);
            }
        }
    }

    private void UpdateSpeed(int task)
    {
        V moving = V.Zero;
        for (int y = task * RowsPerTask; y < (task + 1) * RowsPerTask; y++)
        {
            nint row = (nint)y * _stride;
            for (nint at = row; at < row + _columns; at += Lanes.Count)
            {
                V blocked = Load(_blocked + at), pressure = Load(_pressure + at);

                V pushX = Divide(Load(_pressure + at - 1) - pressure, 1);
                V dragX = Divide(Load(_momentumX + at - 1) + Load(_momentumX + at), 2);
                V speedX = Damp(Clamp(Load(_speedX + at) + pushX + dragX));
                speedX = AndNot(speedX, blocked | Load(_blocked + at - 1));
                speedX.Store(_speedX + at);

                nint above = at - _stride;
                V pushY = Divide(Load(_pressure + above) - pressure, 1);
                V dragY = Divide(Load(_momentumY + above) + Load(_momentumY + at), 2);
                V buoyancy = Divide(Divide(Load(_heat + above), 1) + Divide(Load(_heat + at), 1), 5);
                buoyancy = Min(Max(buoyancy, N(-AirRules.MaxBuoyancy)), N(AirRules.MaxBuoyancy));
                V speedY = Damp(Clamp(Load(_speedY + at) + pushY + dragY - buoyancy));
                speedY = AndNot(speedY, blocked | Load(_blocked + above));
                speedY.Store(_speedY + at);

                moving |= speedX | speedY | pressure;
            }
        }
        if (moving != V.Zero) Volatile.Write(ref _isMoving, 1);
    }

    private void UpdateWind(int task)
    {
        for (int y = task * RowsPerTask; y < (task + 1) * RowsPerTask; y++)
        {
            nint row = (nint)y * _stride;
            for (nint at = row; at < row + _columns; at += Lanes.Count)
            {
                ToWind(Load(_speedX + at) + Load(_speedX + at + 1)).Store(_windX + at);
                ToWind(Load(_speedY + at) + Load(_speedY + at + _stride)).Store(_windY + at);

                V pushX = Load(_pressure + at - 1) - Load(_pressure + at + 1);
                V pushY = Load(_pressure + at - _stride) - Load(_pressure + at + _stride);
                V strained = GreaterThan(Max(Abs(pushX), Abs(pushY)), N(Traits.LeastStrain - 1));
                if (strained == V.Zero) continue;
                for (int lane = 0; lane < Lanes.Count; lane++)
                    if (strained[lane] != 0) _crack((int)(at - row) + lane, y, pushX[lane], pushY[lane]);
            }
        }
    }

    public short PressureAt(int x, int y) => _pressure[(nint)y * _stride + x];

    /// <summary>Changes the air from outside. The world edges stay closed.</summary>
    public void Push(AirPush push)
    {
        if (push.X < 0 || push.X >= _columns || push.Y < 0 || push.Y >= _rows) return;
        nint at = (nint)push.Y * _stride + push.X;
        _pressure[at] = (short)AirRules.Clamp(_pressure[at] + push.Pressure);
        if (push.X > 0) _speedX[at] = (short)AirRules.Clamp(_speedX[at] + push.SpeedX);
        if (push.Y > 0) _speedY[at] = (short)AirRules.Clamp(_speedY[at] + push.SpeedY);
        _isMoving = 1;
    }

    public Wind WindAt(int x, int y) => HasWind
        ? new Wind((sbyte)_windX[(nint)y * _stride + x], (sbyte)_windY[(nint)y * _stride + x])
        : default;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static V Clamp(V value) => Min(Max(value, N(-AirRules.Limit)), N(AirRules.Limit));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static V Damp(V value) => value - WithSign((Abs(value) >> 5) + V.One, value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static V ToWind(V sum) => Min(Max(Divide(sum, 9), N(-Cell.MaxSpeed)), N(Cell.MaxSpeed));

    public void Dispose() => NativeMemory.AlignedFree(_allocation);
}
