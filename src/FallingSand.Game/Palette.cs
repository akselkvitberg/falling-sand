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
        var colors = new uint[2 * ElementId.Limit];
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
        Set(ElementId.Iron, 0x8C929C, 0x969CA6);
        Set(ElementId.Copper, 0xB8683C, 0xC27446);
        Set(ElementId.MoltenCopper, 0xFF9A3C, 0xFFB257);
        Set(ElementId.Lead, 0x5A6374, 0x636D7F);
        Set(ElementId.MoltenLead, 0xC9A9B4, 0xD8BAC4);
        Set(ElementId.Mercury, 0xC4CAD4, 0xDCE1EA);
        Set(ElementId.Salt, 0xE9E6E1, 0xF8F6F2);
        Set(ElementId.Brine, 0x3B9DB5, 0x46A9C0);
        Set(ElementId.Gunpowder, 0x32343A, 0x44474F);
        Set(ElementId.Tnt, 0xB32430, 0xC02E3A);
        Set(ElementId.Nitroglycerin, 0xB9C94A, 0xC6D65A);
        Set(ElementId.Fuse, 0x7E8A4E, 0x8B975A);
        Set(ElementId.Rubble, 0x7F7A78, 0x918B87);
        Set(ElementId.Splinters, 0x9A6B3C, 0xAE7E4B);
        Set(ElementId.Rust, 0x8A4B2C, 0x9C5936);
        Set(ElementId.Switch, 0xA83228, 0x2F6B3C);
        Set(ElementId.Acid, 0xB7E61E, 0xC8F23C);
        Set(ElementId.Plant, 0x2F8F2C, 0x3FA538);
        Set(ElementId.Battery, 0xA8942A, 0xB8A436);
        Set(ElementId.Glass, 0x7FA9B8, 0x8AB6C4);
        Set(ElementId.MoltenGlass, 0xFF8A3A, 0xFFA04C);
        Set(ElementId.Mud, 0x5A4330, 0x654C37);
        Set(ElementId.Cement, 0xB4B1A6, 0xC2BFB4);
        Set(ElementId.WetConcrete, 0x7C7B75, 0x86857E);
        Set(ElementId.Concrete, 0x9A9A96, 0xA3A39F);
        Set(ElementId.Gas, 0x4C5A3C, 0x586846);
        foreach (byte fan in new[] { ElementId.FanRight, ElementId.FanLeft, ElementId.FanUp, ElementId.FanDown }) Set(fan, 0x3E7F80, 0x4A9091);
        Set(ElementId.Clone, 0xD6C410, 0xD6C410);
        Set(ElementId.Void, 0x6E2030, 0x7A2838);
        Set(ElementId.Diamond, 0xBFF4FF, 0xD4F8FF);
        Set(ElementId.Insulator, 0x8C8C78, 0x989884);
        Set(ElementId.PSilicon, 0x7A4658, 0x865064);
        Set(ElementId.NSilicon, 0x465A80, 0x50668E);
        Set(ElementId.Coal, 0x202022, 0x2A2A2D);
        Set(ElementId.BrokenCoal, 0x2C2C30, 0x3A3A3F);
        Set(ElementId.Wax, 0xE6DDB4, 0xEEE6C2);
        Set(ElementId.MoltenWax, 0xD9C878, 0xE2D288);
        Set(ElementId.LiquidNitrogen, 0x80A0DF, 0x8FAFEA);
        Set(ElementId.Thermite, 0x8E5A50, 0xA06A5E);
        Set(ElementId.Titanium, 0x8F9AB2, 0x9AA5BD);
        Set(ElementId.Blast, 0xFFF0B0, 0xFFFFFF);
        return colors;
    }
}
