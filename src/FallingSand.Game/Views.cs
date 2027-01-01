using FallingSand.Core;

namespace FallingSand.Game;

public enum View { Elements, Heat, Wind, Pressure }

/// <summary>Turns a world into pixels, in one of several ways of looking at it.</summary>
public sealed class Views(int width, int height)
{
    private readonly Cell[] _cells = new Cell[width * height];
    private readonly Wind[] _wind = new Wind[width / AirRules.CellSize * (height / AirRules.CellSize)];

    private readonly short[] _pressure = new short[width / AirRules.CellSize * (height / AirRules.CellSize)];

    public void Render(ISimulation world, View view, Span<uint> pixels)
    {
        world.Render(pixels, Palette.Colors);
        if (view == View.Elements) return;

        if (view == View.Heat) world.Save(_cells);
        else if (view == View.Wind) world.SaveWind(_wind);
        else world.SavePressure(_pressure);

        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int index = y * width + x, airIndex = y / AirRules.CellSize * (width / AirRules.CellSize) + x / AirRules.CellSize;
                uint tint = view switch
                {
                    View.Heat => HeatColor(_cells[index].Heat),
                    View.Wind => WindColor(_wind[airIndex]),
                    _ => PressureColor(_pressure[airIndex]),
                };
                pixels[index] = Blend(pixels[index], tint);
            }
    }

    /// <summary>Blue for cold; red, yellow and white for hot. Brightness follows the square root, to show small differences.</summary>
    private static uint HeatColor(int heat)
    {
        double strength = Math.Sqrt(Math.Abs(heat) / (double)Heat.Max) * 3;
        return heat < 0
            ? Palette.Rgb(0, strength * 255, strength * 510)
            : Palette.Rgb(strength * 255, (strength - 1) * 255, (strength - 2) * 255);
    }

    /// <summary>Green for up, magenta for down, blue and orange for left and right.</summary>
    private static uint WindColor(Wind wind)
    {
        int up = Math.Max(0, -wind.Y), down = Math.Max(0, (int)wind.Y);
        int left = Math.Max(0, -wind.X), right = Math.Max(0, (int)wind.X);
        return Palette.Rgb((down + right) * 32, up * 32 + right * 16, (down + left) * 32);
    }

    /// <summary>Red and yellow for high, blue for low. Yellow starts about where glass breaks.</summary>
    private static uint PressureColor(int pressure)
    {
        double strength = Math.Abs(pressure) / (30.0 * AirRules.PressureUnit);
        return pressure < 0
            ? Palette.Rgb(0, (strength - 1) * 128, strength * 255)
            : Palette.Rgb(strength * 255, (strength - 1) * 128, 0);
    }

    /// <summary>A quarter of the picture below, three quarters of the tint.</summary>
    private static uint Blend(uint below, uint tint) =>
        ((below >> 2 & 0x3F3F3F) + (tint >> 1 & 0x7F7F7F) + (tint >> 2 & 0x3F3F3F)) | 0xFF000000u;
}
