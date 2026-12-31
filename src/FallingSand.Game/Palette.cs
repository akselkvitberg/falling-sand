using FallingSand.Core;

namespace FallingSand.Game;

/// <summary>Two RGBA shades per element, indexed by <see cref="Cell.PaletteIndex"/>.</summary>
public static class Palette
{
    public static readonly uint[] Colors = Create();

    public static uint Rgb(double r, double g, double b) =>
        (uint)Math.Clamp(r, 0, 255) | (uint)Math.Clamp(g, 0, 255) << 8 | (uint)Math.Clamp(b, 0, 255) << 16 | 0xFF000000u;

    private static uint[] Create()
    {
        var colors = new uint[32];
        void Set(byte element, int first, int second)
        {
            colors[element * 2] = Rgb(first >> 16, first >> 8 & 255, first & 255);
            colors[element * 2 + 1] = Rgb(second >> 16, second >> 8 & 255, second & 255);
        }

        Set(ElementId.Empty, 0x12141C, 0x12141C);
        Set(ElementId.Water, 0x2B79CB, 0x3185D7);
        Set(ElementId.Sand, 0xD6AB58, 0xE4BD6C);
        Set(ElementId.Wall, 0x676B77, 0x6F737F);
        Set(ElementId.Steam, 0xAEBCCB, 0xC3CFDB);
        Set(ElementId.Dust, 0xA58F7B, 0xB7A18C);
        Set(ElementId.Fire, 0xFF7A1A, 0xFFC338);
        Set(ElementId.Lava, 0xD93A0E, 0xF25C14);
        Set(ElementId.Stone, 0x4B4744, 0x57524E);
        Set(ElementId.Ice, 0xA6DCF2, 0xB9E6F8);
        Set(ElementId.Wood, 0x6E4524, 0x7C5030);
        Set(ElementId.Oil, 0x3A2C3F, 0x45354A);
        return colors;
    }
}
