namespace FallingSand.Core;

/// <summary>Starting worlds shared by the game, the tests and the benchmarks.</summary>
public static class Scenarios
{
    public static readonly string[] Names = ["storm", "hourglass", "dam", "beach", "volcano", "forest", "kettle", "foundry", "saltworks", "demolition", "circuit", "garden", "acid", "workshop", "fans", "machines"];

    public static Cell[] Create(string name, int width, int height, int seed = 1)
    {
        var painter = new Painter(width, height, seed);
        switch (name)
        {
            case "empty":
                break;

            // Everything in motion: the worst case for a solver.
            case "storm":
                painter.Sprinkle(ElementId.Sand, 0.3);
                painter.Sprinkle(ElementId.Water, 0.3);
                for (int y = height / 6; y < height; y += height / 6)
                    for (int x = (y / (height / 6) % 2) * width / 16; x < width; x += width / 8)
                        painter.Fill(ElementId.Wall, x, y, width / 16, 3);
                break;

            // Sand running through a narrow neck into water.
            case "hourglass":
                for (int y = 0; y < height; y++)
                {
                    int distance = Math.Abs(y - height / 2);
                    int halfGap = Math.Max(4, distance * width / height);
                    painter.Fill(ElementId.Wall, 0, y, width / 2 - halfGap, 1);
                    painter.Fill(ElementId.Wall, width / 2 + halfGap, y, width / 2 - halfGap, 1);
                }
                painter.Replace(ElementId.Empty, ElementId.Sand, 0, height / 10, width, height * 3 / 10);
                painter.Replace(ElementId.Empty, ElementId.Water, 0, height * 7 / 8, width, height / 8);
                break;

            // A tall column of water that collapses onto a ridge of sand.
            case "dam":
                painter.Fill(ElementId.Water, 0, height / 5, width / 3, height * 4 / 5);
                painter.Fill(ElementId.Sand, width / 2, height * 2 / 3, width / 8, height / 3);
                break;

            // Mostly resting material with one small disturbance: the typical state of a real game.
            case "beach":
                painter.Fill(ElementId.Water, 0, height * 3 / 4, width, height / 4);
                painter.Fill(ElementId.Sand, 0, height * 7 / 8, width, height / 8);
                painter.Settle();
                painter.Fill(ElementId.Sand, width / 2 - width / 40, height / 4, width / 20, height / 8);
                break;

            // Lava breaks out of a mountain and runs into the sea.
            case "volcano":
                for (int y = height / 3; y < height; y++)
                {
                    int half = width / 14 + (y - height / 3) * width / height / 3;
                    painter.Fill(ElementId.Wall, width / 3 - half, y, half * 2, 1);
                }
                painter.Fill(ElementId.Empty, width / 3 - width / 24, height / 3, width / 12, height / 2);
                painter.Fill(ElementId.Lava, width / 3 - width / 24, height / 3, width / 12, height / 2);
                painter.Fill(ElementId.Lava, width / 3 - width / 10, height / 24, width / 5, height / 4);
                painter.Replace(ElementId.Empty, ElementId.Water, 0, height * 3 / 4, width, height / 4);
                break;

            // Wooden towers, one of them on fire, with a puddle of oil and dust in the air.
            case "forest":
                painter.Fill(ElementId.Sand, 0, height * 15 / 16, width, height / 16);
                for (int i = 0; i < 6; i++)
                {
                    int x = width * (2 * i + 1) / 12;
                    painter.Fill(ElementId.Wood, x, height / 2, Math.Max(3, width / 80), height * 7 / 16);
                    painter.Fill(ElementId.Wood, x - width / 24, height / 2, width / 12, height / 16);
                    painter.Fill(ElementId.Dust, x - width / 30, height * 7 / 16, width / 15, height / 16);
                }
                painter.Fill(ElementId.Oil, width / 4, height * 7 / 8, width / 3, height / 16);
                painter.Fill(ElementId.Fire, width / 4 - width / 40, height * 13 / 16, width / 20, height / 8);
                break;

            // A basin of water over lava, under a cold lid of ice.
            case "kettle":
                painter.Fill(ElementId.Wall, width / 4, height * 5 / 8, width / 2, height * 3 / 8);
                painter.Fill(ElementId.Water, width / 4 + 4, height * 5 / 8, width / 2 - 8, height / 8);
                painter.Fill(ElementId.Lava, width / 4 + 8, height * 3 / 4 + 3, width / 2 - 16, height / 5);
                painter.Fill(ElementId.Ice, width / 8, height / 8, width * 3 / 4, height / 16);
                break;

            // Lead and copper melt in iron pots over lava, and run out into moulds.
            case "foundry":
                painter.Fill(ElementId.Sand, 0, height * 15 / 16, width, height / 16);
                for (int i = 0; i < 2; i++)
                {
                    int left = width / 16 + i * width / 2, pot = width / 4, wall = Math.Max(3, width / 80);
                    int top = height / 4, bottom = height / 2, metal = i == 0 ? height / 12 : height / 5;
                    painter.Fill(ElementId.Lava, left - wall, bottom + wall, pot + 2 * wall, height / 8);
                    painter.Fill(ElementId.Wall, left - 2 * wall, bottom + wall, wall, height / 8 + wall);
                    painter.Fill(ElementId.Wall, left + pot + wall, bottom + wall, wall, height / 8 + wall);
                    painter.Fill(ElementId.Wall, left - 2 * wall, bottom + wall + height / 8, pot + 4 * wall, wall);
                    painter.Fill(ElementId.Iron, left - wall, top, pot + 2 * wall, bottom - top + wall);
                    painter.Fill(ElementId.Empty, left, top, pot, bottom - top);
                    painter.Fill(i == 0 ? ElementId.Lead : ElementId.MoltenCopper, left, bottom - metal, pot, metal);
                    painter.Replace(ElementId.Iron, ElementId.Empty, left + pot, bottom - wall - 2, wall, wall + 2);
                    painter.Fill(ElementId.Mercury, left, height * 7 / 8, pot / 2, height / 16);
                }
                break;

            // Salt dissolves in water on the left; brine boils dry in an iron pan on the right.
            case "saltworks":
                painter.Fill(ElementId.Wall, 0, height * 15 / 16, width, height / 16);
                painter.Fill(ElementId.Wall, width / 2 - 4, height / 2, 8, height / 2);
                painter.Fill(ElementId.Water, 0, height * 11 / 16, width / 2 - 4, height / 4);
                painter.Fill(ElementId.Salt, width / 8, height / 4, width / 8, height / 6);
                painter.Fill(ElementId.Ice, width * 5 / 16, height * 5 / 8, width / 8, height / 16);
                painter.Fill(ElementId.Salt, width * 5 / 16, height / 2, width / 8, height / 16);
                painter.Fill(ElementId.Lava, width / 2 + 4, height * 13 / 16, width / 2 - 4, height / 8);
                painter.Fill(ElementId.Iron, width / 2 + 4, height * 25 / 32, width / 2 - 4, height / 32);
                painter.Fill(ElementId.Brine, width / 2 + 4, height * 11 / 16, width / 2 - 4, height * 3 / 32);
                break;

            // One fire lights two fuses: to TNT buried in a hill, and to an iron cannon loaded with salt.
            // Nitroglycerin drops onto a house on the right.
            case "demolition":
                painter.Fill(ElementId.Sand, 0, height * 3 / 4, width, height / 4);
                painter.Fill(ElementId.Sand, width / 16, height * 5 / 8, width / 4, height / 8);
                painter.Fill(ElementId.Tnt, width / 8, height * 3 / 4, width / 10, height / 20);
                painter.Fill(ElementId.Fuse, width / 6, height / 2, 3, height / 4);
                painter.Fill(ElementId.Fuse, width / 6, height / 2, width * 7 / 24, 3);
                painter.Fill(ElementId.Fuse, width * 11 / 24 - 3, height / 2, 3, height / 4 - 3);

                int bore = Math.Max(4, width / 32), barrel = height / 4, cannon = width * 11 / 24 + 4, breech = height * 3 / 4;
                painter.Fill(ElementId.Iron, cannon - 4, breech - barrel, bore + 8, barrel + 4);
                painter.Fill(ElementId.Empty, cannon, breech - barrel, bore, barrel);
                painter.Fill(ElementId.Gunpowder, cannon, breech - barrel / 3, bore, barrel / 3);
                painter.Fill(ElementId.Salt, cannon, breech - barrel * 2 / 3, bore, barrel / 3);
                painter.Fill(ElementId.Fuse, cannon - 7, breech - 8, 7, 5);

                painter.Fill(ElementId.Water, width * 5 / 8, height * 3 / 4, width / 8, height / 8);
                painter.Fill(ElementId.Nitroglycerin, width * 7 / 8, height / 16, width / 32, height / 32);
                int house = width * 13 / 16, thick = Math.Max(3, width / 100);
                painter.Fill(ElementId.Wall, house, height * 5 / 8, width * 5 / 32, height / 8);
                painter.Fill(ElementId.Empty, house + thick, height * 5 / 8, width * 5 / 32 - 2 * thick, height / 8);
                painter.Fill(ElementId.Wood, house - thick, height * 5 / 8 - thick, width * 5 / 32 + 2 * thick, thick);
                painter.Fill(ElementId.Fire, width / 3, height / 2 - 6, 8, 6);
                break;

            // A battery drives a heating coil under a pan of water. A second, broken circuit waits for its switch
            // to be closed; it leads to a charge of TNT and a lead wire that melts through.
            case "circuit":
                int wire = Math.Max(2, height / 96), ground = height * 15 / 16;
                painter.Fill(ElementId.Sand, 0, ground, width, height / 16);
                painter.Fill(ElementId.Battery, width / 16, height * 5 / 8, width / 16, height / 16);
                painter.Fill(ElementId.Copper, width / 8, height * 5 / 8, width / 8, wire);
                painter.Fill(ElementId.Iron, width / 4, height * 5 / 8, width / 4, wire);
                painter.Fill(ElementId.Water, width / 4 + wire, height / 2, width / 4 - 2 * wire, height / 8);
                painter.Fill(ElementId.Wall, width / 4, height * 5 / 8 - 1, width / 4, 1); // Keeps the iron from rusting.
                painter.Fill(ElementId.Wall, width / 4, height / 2, wire, height / 8);
                painter.Fill(ElementId.Wall, width / 2 - wire, height / 2, wire, height / 8);
                painter.Fill(ElementId.Copper, width / 2, height * 5 / 8, width / 8, wire);
                painter.Fill(ElementId.Switch, width * 5 / 8, height * 5 / 8 - wire, width / 32, 3 * wire, shade: 1);
                painter.Fill(ElementId.Copper, width * 21 / 32, height * 5 / 8, width / 8, wire);
                painter.Fill(ElementId.Copper, width * 25 / 32 - wire, height * 5 / 8, wire, ground - height * 5 / 8);
                painter.Fill(ElementId.Tnt, width * 24 / 32, ground, width / 16, height / 32);
                painter.Fill(ElementId.Copper, width / 16 + wire, height * 11 / 16, wire, height / 8);
                painter.Fill(ElementId.Copper, width / 16 + wire, height * 13 / 16, width / 4, wire);
                painter.Fill(ElementId.Switch, width * 5 / 16 + wire, height * 13 / 16 - wire, width / 32, 3 * wire, shade: 0);
                painter.Fill(ElementId.Lead, width * 11 / 32 + wire, height * 13 / 16, width / 8, wire);
                painter.Fill(ElementId.Oil, width * 11 / 32, ground - height / 32, width / 4, height / 32);
                break;

            // Seedlings at the water's edge, a pond in the middle, and rain.
            case "garden":
                painter.Fill(ElementId.Sand, 0, height * 7 / 8, width, height / 8);
                painter.Fill(ElementId.Water, width / 4, height * 7 / 8, width / 2, height / 16);
                for (int i = 1; i < 16; i++)
                    painter.Fill(ElementId.Plant, width * i / 16, height * 7 / 8 - 2, 2, i % 4 == 0 ? height / 16 : 6);
                for (int i = 0; i < 5; i++)
                    painter.Fill(ElementId.Water, width * (2 * i + 1) / 10, height / 16 + i % 2 * height / 8, width / 20, height / 24);
                break;

            // Acid drips on one block of everything it can and cannot eat. Iron rods stand in fresh and in salt water.
            case "acid":
                byte[] blocks = [ElementId.Wood, ElementId.Iron, ElementId.Wall, ElementId.Copper, ElementId.Stone, ElementId.Plant];
                painter.Fill(ElementId.Wall, 0, height * 15 / 16, width, height / 16);
                for (int i = 0; i < blocks.Length; i++)
                {
                    painter.Fill(blocks[i], width * i / 6 + width / 48, height / 2, width / 8, height / 8);
                    painter.Fill(ElementId.Acid, width * i / 6 + width / 24, height / 4, width / 12, height / 12);
                }
                painter.Fill(ElementId.Wall, width / 2 - 2, height * 3 / 4, 4, height * 3 / 16);
                painter.Fill(ElementId.Water, 0, height * 13 / 16, width / 2 - 2, height / 8);
                painter.Fill(ElementId.Brine, width / 2 + 2, height * 13 / 16, width / 2 - 2, height / 8);
                for (int i = 0; i < 6; i++)
                    painter.Fill(ElementId.Iron, width * (2 * i + 1) / 12, height * 12 / 16, Math.Max(3, width / 80), height * 3 / 16);
                break;

            // From left to right: dust falls into a pond with plants, cement is poured into water behind planks,
            // molten glass runs into a mould, and a room full of gas has a battery and a broken wire in it.
            case "workshop":
                int floor = height * 7 / 8, plank = Math.Max(3, width / 100);
                painter.Fill(ElementId.Sand, 0, floor, width, height / 8);

                painter.Fill(ElementId.Water, width / 32, floor - height / 32, width * 3 / 16, height * 3 / 32);
                painter.Fill(ElementId.Dust, width / 16, height / 4, width / 8, height / 8);
                for (int i = 0; i < 4; i++) painter.Fill(ElementId.Plant, width / 32 + width * i / 18, floor - height / 16, 2, height / 12);

                painter.Fill(ElementId.Wood, width / 4, height * 5 / 8, plank, height / 4);
                painter.Fill(ElementId.Wood, width * 7 / 16, height * 5 / 8, plank, height / 4);
                painter.Fill(ElementId.Water, width / 4 + plank, floor - height / 10, width * 3 / 16 - plank, height / 10);
                painter.Fill(ElementId.Cement, width * 9 / 32, height / 4, width / 8, height / 6);

                painter.Fill(ElementId.Iron, width / 2, height / 4, width / 6, height / 6);
                painter.Fill(ElementId.Empty, width / 2 + plank, height / 4, width / 6 - 2 * plank, height / 6 - plank);
                painter.Fill(ElementId.Empty, width * 7 / 12 - 2, height * 5 / 12 - plank, 4, plank);
                painter.Fill(ElementId.MoltenGlass, width / 2 + plank, height / 4 + 2, width / 6 - 2 * plank, height / 6 - plank - 2);
                painter.Fill(ElementId.Wall, width / 2, height * 3 / 4, width / 6, height / 8);
                painter.Fill(ElementId.Empty, width / 2 + plank, height * 3 / 4, width / 6 - 2 * plank, height / 8 - plank);

                int room = width * 23 / 32, roomWidth = width / 4, roomTop = height / 2;
                painter.Fill(ElementId.Concrete, room, roomTop, roomWidth, floor - roomTop);
                painter.Fill(ElementId.Empty, room + plank, roomTop + plank, roomWidth - 2 * plank, floor - roomTop - 2 * plank);
                painter.Fill(ElementId.Glass, room + roomWidth - plank, roomTop + height / 8, plank, height / 8);
                painter.Replace(ElementId.Empty, ElementId.Gas, room + plank, roomTop + plank, roomWidth - 2 * plank, floor - roomTop - 2 * plank);
                painter.Fill(ElementId.Battery, room + plank, floor - plank - height / 32, width / 40, height / 32);
                painter.Fill(ElementId.Switch, room + plank + width / 40, floor - plank - height / 32, width / 32, height / 32, shade: 0);
                painter.Fill(ElementId.Copper, room + plank + width / 40 + width / 32, floor - plank - height / 64, width / 16, height / 64);
                break;

            // From left to right: a fan keeps dust up in a shaft, a duct blows falling dust aside, and a fan
            // presses air into a closed room with a window once the switch is closed.
            case "fans":
                int ground2 = height * 7 / 8, shell = Math.Max(3, width / 100), blades = Math.Max(8, width / 60);
                painter.Fill(ElementId.Sand, 0, ground2, width, height / 8);

                int shaft = width / 16, shaftWidth = width / 8;
                int shaftEnd = height * 3 / 4; // The fan needs room below it to draw in air.
                painter.Fill(ElementId.Copper, shaft - shell, height * 3 / 8, shell, shaftEnd - height * 3 / 8);
                painter.Fill(ElementId.Copper, shaft + shaftWidth, height * 3 / 8, shell, shaftEnd - height * 3 / 8);
                painter.Fill(ElementId.FanUp, shaft, shaftEnd - blades, shaftWidth, blades);
                painter.Fill(ElementId.Battery, shaft, shaftEnd, shell, ground2 - shaftEnd);
                painter.Fill(ElementId.Dust, shaft, height / 2, shaftWidth, height / 48);

                int duct = width * 5 / 16, ductTop = height / 2, ductHeight = height / 6, ductWidth = width / 8;
                painter.Fill(ElementId.Copper, duct, ductTop - shell, ductWidth, shell);
                painter.Fill(ElementId.Copper, duct, ductTop + ductHeight, ductWidth, shell);
                painter.Fill(ElementId.FanRight, duct + shell, ductTop, blades, ductHeight);
                painter.Fill(ElementId.Battery, duct + shell, ductTop + ductHeight, blades, shell);
                painter.Fill(ElementId.Dust, duct + ductWidth + width / 64, height / 8, width / 16, height / 4);

                int cabin = width * 3 / 4, cabinWidth = width * 3 / 16, cabinTop = height * 5 / 8, cabinHeight = ground2 - cabinTop;
                painter.Fill(ElementId.Copper, cabin, cabinTop, cabinWidth, cabinHeight);
                painter.Fill(ElementId.Empty, cabin + shell, cabinTop + shell, cabinWidth - 2 * shell, cabinHeight - 2 * shell);
                painter.Fill(ElementId.Glass, cabin + cabinWidth - shell, cabinTop + 2 * shell, shell, cabinHeight - 4 * shell);
                painter.Fill(ElementId.FanRight, cabin, cabinTop + shell, blades, cabinHeight - 2 * shell);
                painter.Fill(ElementId.Switch, cabin, cabinTop - height / 32, blades, height / 32 + shell, shade: 0);
                painter.Fill(ElementId.Battery, cabin, cabinTop - height / 16, blades, height / 32);
                break;

            // From left to right: a clone feeds a stream of water that a void drinks up, thermite over titanium next to
            // coal and wax, and a battery behind two diodes, of which only the right one lets sparks through to the TNT.
            // Liquid nitrogen drips into a pond.
            case "machines":
                int base2 = height * 7 / 8, unit = Math.Max(4, width / 64);
                painter.Fill(ElementId.Diamond, 0, base2, width, height / 8);
                painter.Fill(ElementId.Clone, width / 8, height / 8, unit, unit);
                painter.Fill(ElementId.Water, width / 8, height / 8 - 2, unit, 2);
                painter.Fill(ElementId.Void, width / 16, base2 - unit, width / 8, unit);

                painter.Fill(ElementId.Titanium, width * 5 / 16, height / 2, width / 8, unit);
                painter.Fill(ElementId.Thermite, width * 5 / 16, height * 3 / 8, width / 8, height / 8);
                painter.Fill(ElementId.Fire, width * 5 / 16, height * 3 / 8 - 4, width / 8, 4);
                painter.Fill(ElementId.Coal, width * 5 / 16, base2 - height / 8, width / 16, height / 8);
                painter.Fill(ElementId.BrokenCoal, width * 3 / 8, base2 - height / 8, width / 16, height / 8);
                painter.Fill(ElementId.Insulator, width * 15 / 32, height / 2, unit, base2 - height / 2);
                painter.Fill(ElementId.Wax, width * 9 / 32, height * 5 / 8, unit, base2 - height * 5 / 8);

                painter.Fill(ElementId.Water, width / 2 + unit, base2 - height / 8, width / 8, height / 8);
                painter.Fill(ElementId.Wall, width * 5 / 8 + unit, base2 - height / 6, unit, height / 6);
                painter.Fill(ElementId.LiquidNitrogen, width / 2 + 2 * unit, height / 4, width / 12, height / 12);

                int row = height / 2, middle = width * 13 / 16;
                painter.Fill(ElementId.Battery, middle, row, unit, unit);
                for (int side = -1; side <= 1; side += 2)
                {
                    byte near = side > 0 ? ElementId.PSilicon : ElementId.NSilicon, far = side > 0 ? ElementId.NSilicon : ElementId.PSilicon;
                    int At(int step) => middle + side * step * unit;
                    painter.Fill(ElementId.Copper, At(1), row, unit, unit);
                    painter.Fill(near, At(2), row, unit, unit);
                    painter.Fill(far, At(3), row, unit, unit);
                    painter.Fill(ElementId.Copper, At(4), row, unit, unit);
                    painter.Fill(ElementId.Tnt, At(4), row + unit, unit, 2 * unit);
                }
                break;

            default:
                throw new ArgumentException($"Unknown scenario '{name}'.", nameof(name));
        }
        return painter.Cells;
    }

    private sealed class Painter(int width, int height, int seed)
    {
        private readonly Random _random = new(seed);
        public Cell[] Cells { get; } = new Cell[width * height];

        public void Fill(byte element, int left, int top, int w, int h, int? shade = null) =>
            Paint(left, top, w, h, element, static _ => true, shade);

        public void Replace(byte from, byte to, int left, int top, int w, int h) =>
            Paint(left, top, w, h, to, cell => cell.Element == from);

        public void Sprinkle(byte element, double density) =>
            Paint(0, 0, width, height, element, _ => _random.NextDouble() < density);

        public void Settle()
        {
            foreach (ref Cell cell in Cells.AsSpan())
            {
                if (cell.Element is not (ElementId.Sand or ElementId.Water)) continue;
                cell.Settled = true;
                cell.Vy = 0;
            }
        }

        private void Paint(int left, int top, int w, int h, byte element, Func<Cell, bool> where, int? shade = null)
        {
            for (int y = Math.Max(0, top); y < Math.Min(height, top + h); y++)
                for (int x = Math.Max(0, left); x < Math.Min(width, left + w); x++)
                    if (where(Cells[y * width + x]))
                        Cells[y * width + x] = Materials.NewCell(element, shade ?? _random.Next(2));
        }
    }
}
