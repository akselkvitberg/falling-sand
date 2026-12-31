using FallingSand.Core;

namespace FallingSand.Game;

public enum View { Elements, Heat, Air }

/// <summary>Turns a world into pixels, in one of several ways of looking at it.</summary>
public sealed class Views(int width, int height)
{
    private readonly Cell[] _cells = new Cell[width * height];
    private readonly Wind[] _wind = new Wind[width / AirRules.CellSize * (height / AirRules.CellSize)];

    public void Render(ISimulation world, View view, Span<uint> pixels)
    {
        world.Render(pixels, Palette.Colors);
        if (view == View.Elements) return;

        if (view == View.Heat) world.Save(_cells);
        else world.SaveWind(_wind);

        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int index = y * width + x;
                uint tint = view == View.Heat
                    ? HeatColor(_cells[index].Heat)
                    : WindColor(_wind[y / AirRules.CellSize * (width / AirRules.CellSize) + x / AirRules.CellSize]);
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

    /// <summary>A quarter of the picture below, three quarters of the tint.</summary>
    private static uint Blend(uint below, uint tint) =>
        ((below >> 2 & 0x3F3F3F) + (tint >> 1 & 0x7F7F7F) + (tint >> 2 & 0x3F3F3F)) | 0xFF000000u;
}
