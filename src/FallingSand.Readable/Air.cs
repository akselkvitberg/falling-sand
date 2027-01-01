using FallingSand.Core;

namespace FallingSand.Readable;

/// <summary>
/// The air: pressure in the middle of each air cell, and air speed on the sides between them. Air is
/// pushed by heat, by moving grains, by fans and by flames, and is stopped by filled cells.
/// </summary>
public sealed class Air(int columns, int rows)
{
    /// <summary>What the grid cells inside an air cell do to the air.</summary>
    public record struct Source(bool Blocked, int HeatCelsius, int MomentumX, int MomentumY, int Pressure);

    private readonly Source[] _sources = new Source[columns * rows];
    private readonly int[] _pressure = new int[columns * rows];

    // Speed through the left side and the top side of each air cell. World edges are closed.
    private readonly int[] _speedX = new int[columns * rows];
    private readonly int[] _speedY = new int[columns * rows];

    // What grains feel. It follows the speeds only when the air moves on.
    private readonly Wind[] _wind = new Wind[columns * rows];

    public int Columns => columns;
    public int Rows => rows;

    public void Clear()
    {
        Array.Clear(_pressure);
        Array.Clear(_speedX);
        Array.Clear(_speedY);
        Array.Clear(_wind);
    }

    public void SetSource(int x, int y, Source source) => _sources[y * columns + x] = source;

    /// <summary>Zero outside the world.</summary>
    public int PressureAt(int x, int y) => x >= 0 && x < columns && y >= 0 && y < rows ? _pressure[y * columns + x] : 0;

    /// <summary>Changes the air from outside. The world edges stay closed.</summary>
    public void Push(AirPush push)
    {
        if (push.X < 0 || push.X >= columns || push.Y < 0 || push.Y >= rows) return;
        int index = push.Y * columns + push.X;
        _pressure[index] = AirRules.Clamp(_pressure[index] + push.Pressure);
        if (push.X > 0) _speedX[index] = AirRules.Clamp(_speedX[index] + push.SpeedX);
        if (push.Y > 0) _speedY[index] = AirRules.Clamp(_speedY[index] + push.SpeedY);
    }

    /// <summary>The wind that grains inside an air cell feel.</summary>
    public Wind WindAt(int x, int y) => _wind[y * columns + x];

    public void Step()
    {
        for (int y = 0; y < rows; y++)
            for (int x = 0; x < columns; x++)
                UpdatePressure(x, y);

        for (int y = 0; y < rows; y++)
            for (int x = 0; x < columns; x++)
                UpdateSpeed(x, y);

        for (int y = 0; y < rows; y++)
            for (int x = 0; x < columns; x++)
                _wind[y * columns + x] = new Wind(
                    AirRules.ToWind(SpeedX(x, y), SpeedX(x + 1, y)),
                    AirRules.ToWind(SpeedY(x, y), SpeedY(x, y + 1)));
    }

    /// <summary>Pressure drops where air flows out, and rises where it flows in or where there are flames and blasts.</summary>
    private void UpdatePressure(int x, int y)
    {
        int index = y * columns + x;
        if (_sources[index].Blocked)
        {
            _pressure[index] = 0;
            return;
        }

        int outflow = SpeedX(x + 1, y) - SpeedX(x, y) + SpeedY(x, y + 1) - SpeedY(x, y);
        int added = _sources[index].Pressure * AirRules.PressureUnit;
        _pressure[index] = AirRules.Damp(AirRules.Clamp(_pressure[index] - AirRules.Half(outflow) + added));
    }

    /// <summary>Air speeds up towards lower pressure, along with moving grains, and upward where it is hot.</summary>
    private void UpdateSpeed(int x, int y)
    {
        int index = y * columns + x;
        Source here = _sources[index];

        int speedX = 0;
        if (x > 0 && !here.Blocked && !_sources[index - 1].Blocked)
        {
            Source left = _sources[index - 1];
            int push = AirRules.Half(_pressure[index - 1] - _pressure[index]);
            int drag = (left.MomentumX + here.MomentumX) / 4;
            speedX = AirRules.Damp(AirRules.Clamp(_speedX[index] + push + drag));
        }
        _speedX[index] = speedX;

        int speedY = 0;
        if (y > 0 && !here.Blocked && !_sources[index - columns].Blocked)
        {
            Source above = _sources[index - columns];
            int push = AirRules.Half(_pressure[index - columns] - _pressure[index]);
            int drag = (above.MomentumY + here.MomentumY) / 4;
            int buoyancy = Math.Clamp((above.HeatCelsius / 2 + here.HeatCelsius / 2) / 32, -AirRules.MaxBuoyancy, AirRules.MaxBuoyancy);
            speedY = AirRules.Damp(AirRules.Clamp(_speedY[index] + push + drag - buoyancy));
        }
        _speedY[index] = speedY;
    }

    private int SpeedX(int x, int y) => x < columns ? _speedX[y * columns + x] : 0;

    private int SpeedY(int x, int y) => y < rows ? _speedY[y * columns + x] : 0;
}
