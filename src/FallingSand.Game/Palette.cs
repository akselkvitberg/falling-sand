namespace FallingSand.Game;

/// <summary>Four RGBA shades per built-in element, indexed by <see cref="Core.Cell.PaletteIndex"/>.</summary>
public static class Palette
{
    public static readonly uint[] Colors =
    [
        .. Shades(0x12, 0x14, 0x1C, 0),
        .. Shades(0x2E, 0x7F, 0xD1, 5),
        .. Shades(0xDD, 0xB4, 0x62, 11),
        .. Shades(0x6B, 0x6F, 0x7B, 5),
    ];

    private static IEnumerable<uint> Shades(int r, int g, int b, int step) =>
        Enumerable.Range(0, 4).Select(i =>
        {
            int d = (i * 2 - 3) * step / 2;
            return (uint)(r + d) | (uint)(g + d) << 8 | (uint)(b + d) << 16 | 0xFF000000u;
        });
}
