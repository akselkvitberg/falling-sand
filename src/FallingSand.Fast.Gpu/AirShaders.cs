using ComputeSharp;

namespace FallingSand.Fast.Gpu;

// The air simulation of the readable solver's Air class, one air cell per thread. Integer division in
// shaders rounds towards zero, as in C#. Sources hold heat, momentum X, momentum Y, and in W the
// added pressure plus Blocked if the air cell is filled.

/// <summary>Sums up what each 4x4 block of grid cells does to the air.</summary>
[ThreadGroupSize(8, 8, 1)]
[GeneratedComputeShaderDescriptor]
internal readonly partial struct GatherShader(
    ReadWriteBuffer<uint> cells, ReadWriteBuffer<uint> heats, ReadWriteBuffer<int4> sources,
    ReadOnlyBuffer<uint> traits, int width) : IComputeShader
{
    public const int Blocked = 256;
    private const int CellSize = 4, BlockingCells = 8, FanForce = 300;
    private const uint Thin = 64u << 24, Movable = 1u << 24;

    public void Execute()
    {
        int heat = 0, momentumX = 0, momentumY = 0, added = 0, filled = 0;
        for (int y = 0; y < CellSize; y++)
            for (int x = 0; x < CellSize; x++)
            {
                int index = (ThreadIds.Y * CellSize + y) * width + ThreadIds.X * CellSize + x;
                int shift = (index & 1) * 16;
                int cell = (int)(cells[index >> 1] >> shift & 0xFFFF);
                int heatBits = (int)(heats[index >> 1] >> shift);
                int element = ((cell & 31) | (heatBits & 1) << 5) * TraitWords.WordsPerElement;
                heat += heatBits << 16 >> 20;
                uint more = traits[element + 5];
                added += (int)(more >> 4 & 7);
                if (more >> 26 != 0 && cell << 21 >> 27 > 0)
                {
                    momentumX += ((int)(more >> 26 & 1) - (int)(more >> 27 & 1)) * FanForce;
                    momentumY += ((int)(more >> 28 & 1) - (int)(more >> 29 & 1)) * FanForce;
                }
                if ((traits[element] & Thin) == 0)
                {
                    filled++;
                    if ((traits[element] & Movable) == 0) continue; // Solids keep other things in place of speed.
                    momentumX += cell << 21 >> 27;
                    int speedY = cell << 16 >> 27;
                    if (speedY != -16) momentumY += speedY; // -16 marks a settled cell
                }
            }
        sources[ThreadIds.Y * (width / CellSize) + ThreadIds.X] =
            new int4(heat, momentumX, momentumY, added + (filled >= BlockingCells ? Blocked : 0));
    }
}

[ThreadGroupSize(8, 8, 1)]
[GeneratedComputeShaderDescriptor]
internal readonly partial struct PressureShader(
    ReadWriteBuffer<int4> sources, ReadWriteBuffer<int> pressures, ReadWriteBuffer<int2> speeds,
    int columns, int rows) : IComputeShader
{
    public void Execute()
    {
        int index = ThreadIds.Y * columns + ThreadIds.X;
        int added = sources[index].W;
        if (added >= GatherShader.Blocked)
        {
            pressures[index] = 0;
            return;
        }

        int right = ThreadIds.X + 1 < columns ? speeds[index + 1].X : 0;
        int below = ThreadIds.Y + 1 < rows ? speeds[index + columns].Y : 0;
        int outflow = right - speeds[index].X + below - speeds[index].Y;
        int pressure = Hlsl.Clamp(pressures[index] - outflow / 2 + added * 64, -8191, 8191);
        pressures[index] = pressure - Hlsl.Sign(pressure) * ((Hlsl.Abs(pressure) >> 5) + 1);
    }
}

[ThreadGroupSize(8, 8, 1)]
[GeneratedComputeShaderDescriptor]
internal readonly partial struct SpeedShader(
    ReadWriteBuffer<int4> sources, ReadWriteBuffer<int> pressures, ReadWriteBuffer<int2> speeds,
    int columns) : IComputeShader
{
    public void Execute()
    {
        int index = ThreadIds.Y * columns + ThreadIds.X;
        int4 here = sources[index];
        int2 speed = 0;
        if (here.W < GatherShader.Blocked)
        {
            if (ThreadIds.X > 0 && sources[index - 1].W < GatherShader.Blocked)
            {
                int push = (pressures[index - 1] - pressures[index]) / 2;
                int drag = (sources[index - 1].Y + here.Y) / 4;
                speed.X = ClampAndDamp(speeds[index].X + push + drag);
            }
            if (ThreadIds.Y > 0 && sources[index - columns].W < GatherShader.Blocked)
            {
                int4 above = sources[index - columns];
                int push = (pressures[index - columns] - pressures[index]) / 2;
                int drag = (above.Z + here.Z) / 4;
                int buoyancy = Hlsl.Clamp((above.X / 2 + here.X / 2) / 32, -256, 256);
                speed.Y = ClampAndDamp(speeds[index].Y + push + drag - buoyancy);
            }
        }
        speeds[index] = speed;
    }

    private static int ClampAndDamp(int value)
    {
        int clamped = Hlsl.Clamp(value, -8191, 8191);
        return clamped - Hlsl.Sign(clamped) * ((Hlsl.Abs(clamped) >> 5) + 1);
    }
}

/// <summary>Turns speeds at the sides of air cells into the wind that grains feel.</summary>
[ThreadGroupSize(8, 8, 1)]
[GeneratedComputeShaderDescriptor]
internal readonly partial struct WindShader(
    ReadWriteBuffer<int2> speeds, ReadWriteBuffer<int2> winds, int columns, int rows) : IComputeShader
{
    public void Execute()
    {
        int index = ThreadIds.Y * columns + ThreadIds.X;
        int right = ThreadIds.X + 1 < columns ? speeds[index + 1].X : 0;
        int below = ThreadIds.Y + 1 < rows ? speeds[index + columns].Y : 0;
        winds[index] = Hlsl.Clamp((speeds[index] + new int2(right, below)) / 512, -15, 15);
    }
}

/// <summary>Breaks what cannot withstand the pressure: the readable solver's Crack, one air cell per thread. It works in place.</summary>
[ThreadGroupSize(8, 8, 1)]
[GeneratedComputeShaderDescriptor]
internal readonly partial struct CrackShader(
    ReadWriteBuffer<uint> cells, ReadWriteBuffer<uint> heats, ReadWriteBuffer<int> pressures, ReadOnlyBuffer<uint> traits,
    int columns, int rows, uint seed, uint tick) : IComputeShader
{
    private const int CellSize = 4, PressureUnit = 64, CrackSpeed = 8, Pass = 6;

    public void Execute()
    {
        int2 push = new int2(
            PressureAt(ThreadIds.X - 1, ThreadIds.Y) - PressureAt(ThreadIds.X + 1, ThreadIds.Y),
            PressureAt(ThreadIds.X, ThreadIds.Y - 1) - PressureAt(ThreadIds.X, ThreadIds.Y + 1));
        int2 size = Hlsl.Abs(push);
        int strain = Hlsl.Max(size.X, size.Y);
        if (strain < PressureUnit) return;
        int speed = size.X >= size.Y ? (Hlsl.Sign(push.X) * CrackSpeed & 31) << 6 : (Hlsl.Sign(push.Y) * CrackSpeed & 31) << 11;

        for (int y = ThreadIds.Y * CellSize; y < (ThreadIds.Y + 1) * CellSize; y++)
            for (int x = ThreadIds.X * CellSize; x < (ThreadIds.X + 1) * CellSize; x++)
            {
                // The two cells of a buffer element lie in the same air cell, so no other thread writes it.
                int index = y * columns * CellSize + x, shift = (index & 1) * 16;
                uint cell = cells[index >> 1] >> shift & 0xFFFF, heat = heats[index >> 1] >> shift & 0xFFFF;
                uint more = traits[(int)((cell & 31) | (heat & 1) << 5) * TraitWords.WordsPerElement + 5];
                int strength = (int)(more >> 19 & 127) * PressureUnit;
                if (strength == 0 || strain < strength || (TileShader.NoiseAt(seed, new int2(x, y), tick, Pass) & 3) != 0) continue;

                uint piece = more >> 12 & 63;
                cell = (cell & 32) | (piece & 31) | (uint)speed;
                heat = (heat & 0xFFFE) | piece >> 5;
                uint other = 0xFFFF0000u >> shift;
                cells[index >> 1] = (cells[index >> 1] & other) | cell << shift;
                heats[index >> 1] = (heats[index >> 1] & other) | heat << shift;
            }
    }

    private int PressureAt(int x, int y) => x >= 0 && x < columns && y >= 0 && y < rows ? pressures[y * columns + x] : 0;
}
