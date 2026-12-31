namespace FallingSand.Fast;

/// <summary>
/// Tracks which 64x64 chunks can be skipped, and turns the rest into horizontal runs per chunk row.
/// A chunk is quiet after <see cref="QuietTicks"/> ticks in which nothing in it moved or could have moved.
/// </summary>
internal sealed unsafe class ChunkMap(int columns, int rows)
{
    /// <summary>Any 7 consecutive ticks include a whole group of 4, and so every diagonal block offset.</summary>
    private const int QuietTicks = 7;

    public readonly record struct Run(int First, int End);

    // Pinned so that the kernels can set flags through a pointer. Threads only ever write 1.
    private readonly byte[] _activity = GC.AllocateArray<byte>(columns * rows, pinned: true);
    private readonly int[] _quietFor = new int[columns * rows];
    private readonly bool[] _process = new bool[columns * rows];
    private readonly Run[] _runs = new Run[(columns / 2 + 1) * rows];
    private readonly int[] _runCounts = new int[rows];

    /// <summary>Number of chunks that will be processed in this batch.</summary>
    public int ProcessedChunks { get; private set; }

    public ReadOnlySpan<Run> RunsInRow(int chunkRow) =>
        _runs.AsSpan(chunkRow * (columns / 2 + 1), _runCounts[chunkRow]);

    public byte* ActivityOfRow(int chunkRow)
    {
        fixed (byte* flags = _activity) return flags + chunkRow * columns;
    }

    public void WakeAll() => Array.Clear(_quietFor);

    public void Wake(int column, int row) => _quietFor[row * columns + column] = 0;

    /// <summary>Selects every chunk that is not quiet, plus its neighbours.</summary>
    public void BeginBatch()
    {
        Array.Clear(_process);
        Array.Clear(_activity);
        for (int row = 0; row < rows; row++)
            for (int column = 0; column < columns; column++)
                if (_quietFor[row * columns + column] < QuietTicks)
                    MarkWithNeighbours(column, row);

        ProcessedChunks = 0;
        for (int row = 0; row < rows; row++) BuildRuns(row);
    }

    /// <summary>Updates the quiet counters from the flags that the kernels have set.</summary>
    public void EndBatch(int ticks)
    {
        for (int i = 0; i < _quietFor.Length; i++)
            _quietFor[i] = _activity[i] != 0 ? 0 : Math.Min(_quietFor[i] + ticks, QuietTicks);
    }

    private void MarkWithNeighbours(int column, int row)
    {
        int left = Math.Max(0, column - 1), right = Math.Min(columns - 1, column + 1);
        for (int y = Math.Max(0, row - 1); y <= Math.Min(rows - 1, row + 1); y++)
            _process.AsSpan(y * columns + left, right - left + 1).Fill(true);
    }

    private void BuildRuns(int row)
    {
        int count = 0;
        Span<Run> runs = _runs.AsSpan(row * (columns / 2 + 1), columns / 2 + 1);
        for (int column = 0; column < columns; column++)
        {
            if (!_process[row * columns + column]) continue;
            int first = column;
            while (column < columns && _process[row * columns + column]) column++;
            runs[count++] = new Run(first, column);
            ProcessedChunks += column - first;
        }
        _runCounts[row] = count;
    }
}
