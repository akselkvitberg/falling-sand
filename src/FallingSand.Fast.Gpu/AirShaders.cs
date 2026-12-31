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
    private const int CellSize = 4, BlockingCells = 8;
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
                added += (int)(traits[element + 5] >> 4 & 7);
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
