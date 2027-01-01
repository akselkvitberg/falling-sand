using FallingSand.Core;
using FallingSand.Fast;
using FallingSand.Game;
using FallingSand.Readable;
using Xunit;

namespace FallingSand.Tests;

public class WorldFileTests : WorldTests
{
    private static SavedWorld Written(SavedWorld world, Action<byte[]>? damage = null, int? length = null)
    {
        var stream = new MemoryStream();
        WorldFile.Write(stream, world);
        byte[] bytes = stream.ToArray();
        damage?.Invoke(bytes);
        return WorldFile.Read(new MemoryStream(bytes, 0, length ?? bytes.Length));
    }

    public static TheoryData<string> AllScenarios => [.. Scenarios.Names];

    [Theory, MemberData(nameof(AllScenarios))]
    public void A_saved_world_comes_back_exactly(string scenario)
    {
        using var world = new CpuSimulation(256, 128);
        world.Load(Scenarios.Create(scenario, 256, 128));
        foreach (int ticks in new[] { 0, 30, 300, 2000 })
        {
            world.Step(ticks);
            SavedWorld saved = SavedWorld.Of(world), read = Written(saved);
            Assert.Equal((256, 128), (read.Width, read.Height));
            Assert.True(saved.Cells.AsSpan().SequenceEqual(read.Cells));
        }
    }

    [Fact]
    public void Damaged_files_are_refused()
    {
        var world = new SavedWorld(64, 64, new Cell[64 * 64]);
        Assert.Throws<InvalidDataException>(() => Written(world, b => b[0] = 0));
        Assert.Throws<InvalidDataException>(() => Written(world, b => b[4] = 65));
        Assert.Throws<InvalidDataException>(() => Written(world, b => b[7] = 0x7F));
        Assert.Throws<InvalidDataException>(() => Written(world, length: 5));
        Assert.Throws<InvalidDataException>(() => Written(world, length: 20));
    }

    [Fact]
    public void Impossible_cells_are_refused()
    {
        Cell[] impossible =
        [
            new(63), new(255), new(ElementId.Sand) { Vx = 16 }, new(ElementId.Sand) { Vy = -128 },
            new(ElementId.Clone) { Vx = 31 }, new(ElementId.Clone) { Vy = 1 }, Clone.Of(63), Clone.Of(ElementId.Void), Clone.Of(ElementId.Switch),
            new(ElementId.Sand) { Vy = 3, Settled = true }, new(ElementId.Copper) { Vx = -1 }, new(ElementId.Sand, heat: Heat.Max + 2),
        ];
        foreach (Cell cell in impossible)
        {
            var cells = new Cell[64 * 64];
            cells[100] = cell;
            Assert.Throws<InvalidDataException>(() => Written(new SavedWorld(64, 64, cells)));
        }
    }

    [Fact]
    public void Clones_remember_what_they_copy()
    {
        var cells = new Cell[64 * 64];
        cells[0] = Clone.Of(ElementId.Lead); // Has the one Vx that no other cell can have.
        cells[1] = Clone.Of(ElementId.Titanium);
        Assert.Equal(cells, Written(new SavedWorld(64, 64, cells)).Cells);
    }

    [Fact]
    public void Saving_replaces_the_file_and_a_failure_leaves_it_alone()
    {
        string folder = Directory.CreateTempSubdirectory("falling-sand-").FullName;
        try
        {
            string path = Path.Combine(folder, "world.sand");
            File.WriteAllText(path, "old");
            Assert.Throws<InvalidDataException>(() => WorldFile.Save(path, new SavedWorld(65, 64, new Cell[65 * 64])));
            Assert.Equal("old", File.ReadAllText(path));
            WorldFile.Save(path, new SavedWorld(64, 128, new Cell[64 * 128]));
            Assert.Equal(128, WorldFile.Open(path).Height);
            Assert.Single(Directory.GetFiles(folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}

public class HistoryTests
{
    private static Moment At(int number) => new(new SavedWorld(1, 10, new Cell[10]), number.ToString(), null);

    [Fact]
    public void Undo_and_redo_walk_back_and_forth()
    {
        var history = new History();
        history.Add(At(1));
        history.Add(At(2));
        Assert.Equal("2", history.Undo(() => At(3))?.Scenario);
        Assert.Equal("1", history.Undo(() => At(2))?.Scenario);
        Assert.Null(history.Undo(() => At(1)));
        Assert.Equal("2", history.Redo(() => At(1))?.Scenario);
        Assert.Equal("3", history.Redo(() => At(2))?.Scenario);
        Assert.Null(history.Redo(() => At(3)));
    }

    [Fact]
    public void A_new_change_discards_what_was_undone()
    {
        var history = new History();
        history.Add(At(1));
        history.Undo(() => At(2));
        history.Add(At(1));
        Assert.Null(history.Redo(() => At(3)));
    }

    [Theory]
    [InlineData(3, 1000, 3), InlineData(100, 25, 2), InlineData(100, 5, 1)]
    public void The_oldest_moments_are_dropped_but_never_the_latest(int maxMoments, long maxCells, int expected)
    {
        var history = new History(maxMoments, maxCells);
        for (int i = 1; i <= 6; i++) history.Add(At(i));
        for (int i = 0; i < expected; i++) Assert.Equal((6 - i).ToString(), history.Undo(() => At(0))?.Scenario);
        Assert.Null(history.Undo(() => At(0)));
    }
}

public class ShapeTests : WorldTests
{
    private static HashSet<(int X, int Y)> Cells(Shape shape, (int, int) from, (int, int) to, int radius)
    {
        var cells = Shapes.Cells(shape, from, to, radius, Size, Size).ToList();
        Assert.Equal(cells.Count, cells.Distinct().Count());
        Assert.All(cells, c => Assert.True(c.X is >= 0 and < Size && c.Y is >= 0 and < Size));
        return [.. cells];
    }

    [Theory]
    [InlineData(0), InlineData(1), InlineData(2), InlineData(7)]
    public void Lines_in_every_direction_carry_sparks_from_end_to_end(int radius)
    {
        for (int i = 0; i < 24; i++)
        {
            double angle = i * Math.PI / 12 + 0.1;
            (int X, int Y) from = (60, 60), to = (60 + (int)(40 * Math.Cos(angle)), 60 + (int)(40 * Math.Sin(angle)));
            var cells = Cells(Shape.Line, from, to, radius);
            var reached = new HashSet<(int, int)>();
            var open = new Stack<(int X, int Y)>([from]);
            while (open.TryPop(out var c))
                if (cells.Contains(c) && reached.Add(c))
                    foreach (var next in new[] { (c.X + 1, c.Y), (c.X - 1, c.Y), (c.X, c.Y + 1), (c.X, c.Y - 1) }) open.Push(next);
            Assert.Contains(to, reached);
            Assert.Equal(cells.Count, reached.Count);
        }
    }

    [Fact]
    public void Frames_are_hollow_and_blocks_are_not()
    {
        Assert.Equal(20 * 10, Cells(Shape.Block, (29, 39), (10, 30), 5).Count);
        Assert.Equal(20 * 10 - 18 * 8, Cells(Shape.Frame, (10, 30), (29, 39), 0).Count);
        Assert.Equal(22 * 12 - 16 * 6, Cells(Shape.Frame, (10, 30), (29, 39), 1).Count);
    }

    [Fact]
    public void Shapes_are_cut_off_at_the_edge_of_the_world()
    {
        foreach (Shape shape in new[] { Shape.Brush, Shape.Line, Shape.Frame, Shape.Block })
            foreach (int radius in new[] { 0, 3 })
            {
                // A frame around the whole world has nothing in it, so one side is put inside.
                Assert.NotEmpty(Cells(shape, (-20, -20), (300, shape == Shape.Frame ? 60 : 300), radius));
                Assert.Empty(Cells(shape, (-20, -20), (-10, -30), radius));
            }
    }

    [Fact]
    public void Alt_straightens()
    {
        Assert.Equal((50, 10), Shapes.Snap(Shape.Line, (10, 10), (50, 18)));
        Assert.Equal((10, -30), Shapes.Snap(Shape.Line, (10, 10), (5, -30)));
        Assert.Equal((-20, 40), Shapes.Snap(Shape.Line, (10, 10), (-20, 30)));
        Assert.Equal((50, 50), Shapes.Snap(Shape.Frame, (10, 10), (50, 18)));
    }
}

public class BrushTests
{
    private static HashSet<(int X, int Y)> Dab(BrushKind kind, int radiusX, int radiusY) =>
        [.. Shapes.Cells(Shape.Brush, (50, 50), (50, 50), new Brush(kind, radiusX, radiusY), 100, 100)];

    [Fact]
    public void Every_kind_of_brush_has_its_shape()
    {
        Assert.Equal(11 * 5, Dab(BrushKind.Square, 5, 2).Count);
        var circle = Dab(BrushKind.Circle, 8, 4);
        Assert.Contains((58, 50), circle);
        Assert.Contains((50, 46), circle);
        Assert.DoesNotContain((57, 47), circle);
        var triangle = Dab(BrushKind.Triangle, 6, 6);
        Assert.Single(triangle, c => c.Y == 44);
        Assert.Equal(13, triangle.Count(c => c.Y == 56));
        foreach (BrushKind kind in Enum.GetValues<BrushKind>()) Assert.Equal([(50, 50)], Dab(kind, 0, 0));
    }

    [Theory]
    [InlineData(BrushKind.Circle), InlineData(BrushKind.Square), InlineData(BrushKind.Triangle)]
    public void A_stroke_covers_all_dabs_along_it(BrushKind kind)
    {
        var brush = new Brush(kind, 5, 3);
        foreach (var to in new[] { (80, 62), (20, 61), (47, 15), (50, 90) })
        {
            List<(int X, int Y)> stroke = [.. Shapes.Cells(Shape.Line, (50, 50), to, brush, 100, 100)];
            Assert.Equal(stroke.Count, stroke.Distinct().Count());
            var dabs = Shapes.Cells(Shape.Line, (50, 50), to, 0, 100, 100).SelectMany(c => Shapes.Cells(Shape.Brush, c, c, brush, 100, 100)).ToHashSet();
            Assert.True(dabs.SetEquals(stroke));
        }
    }

    [Fact]
    public void Sizes_stay_within_limits()
    {
        Assert.Equal(new Brush(BrushKind.Circle, 0, 8), ((Brush)8).Grow(-20, 0));
        Assert.Equal(Brush.MaxRadius, ((Brush)8).Grow(0, 1000).RadiusY);
    }
}

public class CellBrushTests : WorldTests
{
    private static readonly (int X, int Y)[] Area = [.. Shapes.Cells(Shape.Block, (10, 10), (29, 19), 0, Size, Size)];

    private static Tool Named(string name) => Toolbox.All.Single(t => t.Name == name);

    private static void Draw(ISimulation world, string tool, byte? only = null, double strength = 1) =>
        new CellBrush(new Random(1)).Apply(world, Area, Named(tool), only, strength: strength);

    [Fact]
    public void Elements_go_into_empty_space_only()
    {
        using var world = Create();
        Fill(world, ElementId.Water, 10, 10, 10, 10);
        Draw(world, "Wall");
        Assert.Equal((100, 100), (Count(world, ElementId.Water), Count(world, ElementId.Wall)));
        Draw(world, "Eraser");
        Assert.Equal(Size * Size, Count(world, ElementId.Empty));
    }

    [Fact]
    public void Replacing_touches_one_element_only()
    {
        using var world = Create();
        Fill(world, ElementId.Water, 10, 10, 10, 10);
        Fill(world, ElementId.Sand, 20, 10, 5, 10);
        Draw(world, "Oil", only: ElementId.Water);
        Assert.Equal((100, 50, 0), (Count(world, ElementId.Oil), Count(world, ElementId.Sand), Count(world, ElementId.Water)));
        Draw(world, "Eraser", only: ElementId.Oil);
        Assert.Equal((0, 50), (Count(world, ElementId.Oil), Count(world, ElementId.Sand)));
    }

    [Fact]
    public void Drawing_on_a_clone_tells_it_what_to_copy()
    {
        using var world = Create();
        Draw(world, "Clone");
        Assert.All(Area, c => Assert.Equal(ElementId.Empty, Clone.SourceOf(world[c.X, c.Y])));
        Draw(world, "Titanium");
        Draw(world, "Void");
        Assert.All(Area, c => Assert.Equal(ElementId.Titanium, Clone.SourceOf(world[c.X, c.Y])));
        Assert.Equal("Clone, makes titanium    20 °C", Readout.For(world[10, 10]));
    }

    [Fact]
    public void Sparks_take_to_closed_conductors_only()
    {
        using var world = Create();
        Fill(world, ElementId.Copper, 10, 10, 5, 10);
        Fill(world, ElementId.Wood, 15, 10, 5, 10);
        Fill(world, ElementId.Switch, 20, 10, 5, 10); // Open.
        Draw(world, "Spark");
        Assert.All(Area, c => Assert.Equal(c.X < 15 ? Charge.Full : 0, world[c.X, c.Y].Vx));
        CellBrush.ClearSparks(world);
        Assert.All(Area, c => Assert.Equal(0, world[c.X, c.Y].Vx));
    }

    [Fact]
    public void Heat_follows_the_strength_and_stays_within_limits()
    {
        using var world = Create();
        Draw(world, "Heat", strength: 0.1);
        int little = world[10, 10].Heat;
        Draw(world, "Heat", strength: 10);
        Assert.InRange(world[10, 10].Heat, 90 * little, 110 * little);
        for (int i = 0; i < 100; i++) Draw(world, "Cool", strength: 10);
        Assert.Equal(Heat.Min, world[10, 10].Heat);
    }

    [Fact]
    public void Mixing_stirs_but_loses_nothing_and_leaves_solids_alone()
    {
        using var world = Create();
        Fill(world, ElementId.Sand, 10, 10, 10, 10);
        Fill(world, ElementId.Salt, 20, 10, 5, 10);
        Fill(world, ElementId.Wood, 25, 10, 5, 10);
        var brush = new CellBrush(new Random(1));
        for (int i = 0; i < 20; i++) brush.Apply(world, Area, Named("Mix"));
        Assert.Equal((100, 50), (Count(world, ElementId.Sand), Count(world, ElementId.Salt)));
        int moved = Find(world, ElementId.Salt).Count(c => c.X < 20);
        Assert.True(moved > 15, $"{moved} moved");
        Assert.All(Find(world, ElementId.Wood), c => Assert.InRange(c.X, 25, 29));
    }

    [Fact]
    public void Filling_stays_inside()
    {
        using var world = Create();
        foreach ((int x, int y) in Shapes.Cells(Shape.Frame, (20, 20), (60, 50), 1, Size, Size)) world[x, y] = Materials.NewCell(ElementId.Wall);
        var inside = Shapes.Connected((40, 30), Size, Size, (x, y) => world[x, y].IsEmpty);
        Assert.Equal(37 * 27, inside.Count);
        Assert.All(inside, c => Assert.True(c.X is > 21 and < 59 && c.Y is > 21 and < 49));
    }

    [Fact]
    public void Every_element_but_blast_is_in_the_menu_and_can_be_found()
    {
        Assert.All(Materials.All.Where(m => m.Id != ElementId.Blast), m => Assert.Equal(m.Id, Toolbox.For(m.Id)?.Element));
        Assert.Null(Toolbox.For(ElementId.Blast));
        Assert.Equal("Coal", Toolbox.Search("coal")[0].Name);
        Assert.Equal(2, Toolbox.Search("COAL").Length);
        Assert.All(Toolbox.All, t => Assert.Contains(t, Toolbox.GroupOf(t).Tools));
    }
}

public class EditingToolTests : WorldTests
{
    [Fact]
    public void Flipping_changes_the_whole_nearest_switch_only()
    {
        using var world = Create();
        Fill(world, ElementId.Switch, 20, 20, 5, 3);
        Fill(world, ElementId.Switch, 40, 20, 5, 3);
        Assert.False(Switches.Flip(world, 80, 80, 8));
        Assert.True(Switches.Flip(world, 27, 21, 8));
        Assert.All(Find(world, ElementId.Switch), c => Assert.Equal(c.X < 30 ? 1 : 0, world[c.X, c.Y].Shade));
    }

    [Theory]
    [InlineData(ElementId.Empty, 0, 0, 20, "Air    20 °C")]
    [InlineData(ElementId.Switch, 1, 0, 20, "Switch, closed    20 °C")]
    [InlineData(ElementId.Copper, 0, 8, 100, "Copper, live    100 °C")]
    [InlineData(ElementId.Copper, 0, 4, 100, "Copper    100 °C")]
    [InlineData(ElementId.Plant, 0, 5, 20, "Plant, holds 5 of 15 water    20 °C")]
    [InlineData(ElementId.Ice, 0, 0, -40, "Ice    -40 °C")]
    public void The_readout_describes_a_cell(byte element, int shade, int vx, int celsius, string expected) =>
        Assert.Equal(expected, Readout.For(new Cell(element, shade, Heat.FromCelsius(celsius)) { Vx = (sbyte)vx }));
}

public class AirBrushTests
{
    private static Tool Named(string name) => Toolbox.All.Single(t => t.Name == name);

    [Fact]
    public void Each_air_cell_is_pushed_once()
    {
        AirPush[] pushes = AirBrush.Pushes(Named("Air"), Shapes.Cells(Shape.Block, (4, 4), (11, 7), 0, 64, 64), default);
        Assert.Equal([(1, 1), (2, 1)], pushes.Select(p => (p.X, p.Y)));
        Assert.All(pushes, p => Assert.True(p is { Pressure: > 0, SpeedX: 0, SpeedY: 0 }));
    }

    [Fact]
    public void Wind_follows_the_mouse_at_the_same_force_however_quickly_it_moves()
    {
        Assert.Empty(AirBrush.Pushes(Named("Wind"), [(8, 8)], default));
        AirPush slow = AirBrush.Pushes(Named("Wind"), [(8, 8)], (-1, 0)).Single(), quick = AirBrush.Pushes(Named("Wind"), [(8, 8)], (-30, 0)).Single();
        Assert.Equal(slow, quick);
        Assert.True(slow is { SpeedX: < 0, SpeedY: 0, Pressure: 0 });
    }

    [Fact]
    public void A_cyclone_turns_around_the_mouse()
    {
        AirPush[] pushes = AirBrush.Pushes(Named("Cyclone"), Shapes.Cells(Shape.Block, (16, 16), (47, 47), 0, 64, 64), default, center: (30, 30));
        Assert.All(pushes, p => Assert.Equal(0, p.Pressure));
        Assert.True(pushes.Single(p => (p.X, p.Y) == (11, 7)).SpeedY > 0); // Right of it, and so down.
        Assert.True(pushes.Single(p => (p.X, p.Y) == (4, 7)).SpeedY < 0);
        Assert.True(pushes.Single(p => (p.X, p.Y) == (7, 4)).SpeedX > 0);
        Assert.DoesNotContain(pushes, p => (p.X, p.Y) == (7, 7));
    }

    [Fact]
    public void The_readout_shows_pressure_only_where_there_is_some()
    {
        Assert.Equal("", Readout.ForPressure(63));
        Assert.Equal("    pressure +30", Readout.ForPressure(30 * AirRules.PressureUnit));
        Assert.Equal("    pressure -2", Readout.ForPressure(-2 * AirRules.PressureUnit));
    }
}
