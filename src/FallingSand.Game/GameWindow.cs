using System.Diagnostics;
using System.Numerics;
using FallingSand.Core;
using Raylib_cs;

namespace FallingSand.Game;

/// <summary>The interactive window: the world on the left, and a panel with everything that can be chosen on the right.</summary>
public sealed class GameWindow : IDisposable
{
    private const int FramesPerSecond = 60;
    private const int MaxTicksPerFrame = 256;

    /// <summary>If a solver cannot keep up, the world slows down instead of the user interface.</summary>
    private const double SimulationBudgetMs = 13;

    private const int PanelWidth = 308, PanelHeight = 960, Margin = 10, RowHeight = 21, Gap = 2, HeadingHeight = 19;

    /// <summary>Room for the title bar above the window, and for the taskbar below it.</summary>
    private const int ScreenMargin = 40;

    /// <summary>World sizes to choose from. Those that are too large for the screen are not shown.</summary>
    private static readonly (int Width, int Height)[] Sizes =
    [
        (320, 192), (640, 384), (960, 576), (1280, 704), (1600, 896), (1920, 1024), (2240, 1280), (2880, 1600), (3520, 1984),
    ];

    private static readonly string[] ZoomNames = ["1x", "2x", "3x", "4x"];

    private static readonly string[] ViewNames = Enum.GetNames<View>();

    private static readonly string[] ShapeNames = Enum.GetNames<Shape>();
    private static readonly TimeSpan MessageTime = TimeSpan.FromSeconds(5);

    /// <summary>A shape that is being dragged out. It is drawn when the button is released.</summary>
    private sealed record Drag((int X, int Y) From, Tool Tool, MouseButton Button);

    private enum OpenList { None, Scenarios, Sizes }

    private readonly Options _options;
    private readonly Random _random = new();
    private readonly History _history = new();
    private readonly Ui _ui;
    private ISimulation _world;

    // These follow the size of the world. The last three are in screen pixels.
    private uint[] _pixels = [];
    private Views _views = null!;
    private Texture2D _texture;
    private int _scale, _worldWidth, _worldHeight;

    /// <summary>The chosen scale. The one in use is smaller if the screen has no room for it.</summary>
    private int _zoom;

    /// <summary>The file that the world came from, or null if it came from a scenario.</summary>
    private string? _file;
    private Task<string?>? _dialog;
    private SavedWorld? _worldToSave;
    private string _message = "";
    private long _messageStart;
    private Shape _shape;
    private Drag? _drag;
    private bool _quit;
    private int _solver;
    private string _scenario;
    private Tool _tool = Toolbox.All[0];
    private Tool _fan = Toolbox.Fans[0];
    private (int X, int Y) _windDirection;
    private short[] _pressure = [];
    private View _view;
    private int _brushRadius = 8;
    private int _ticksPerFrame;
    private bool _paused;
    private bool _showStatus = true;
    private OpenList _openList;
    private bool _isPainting;
    private double _msPerTick;
    private int _ticksLastFrame;
    private (int X, int Y) _lastCell;

    public GameWindow(Options options)
    {
        _options = options;
        _ticksPerFrame = options.TicksPerFrame;
        _view = options.View;
        _zoom = options.Scale;
        _solver = Array.IndexOf(Solvers.Names, options.Solver);
        _scenario = options.Scenario;

        Raylib.SetTraceLogLevel(TraceLogLevel.Warning);
        Raylib.InitWindow(options.Width * options.Scale + PanelWidth, Math.Max(options.Height * options.Scale, PanelHeight), "Falling sand");
        Raylib.SetExitKey(KeyboardKey.Null); // Escape is handled here, because it also cancels a shape.
        Raylib.SetTargetFPS(FramesPerSecond);
        _ui = new Ui();

        _world = Solvers.Create(options.Solver, options.Width, options.Height);
        PrepareDrawing();
        _world.Load(Scenarios.Create(options.Scenario, options.Width, options.Height));
        if (options.WorldPath is { } path) OpenWorld(path, isUndoable: false);
    }

    /// <summary>Creates everything that depends on the size of the world.</summary>
    private void PrepareDrawing()
    {
        _pixels = new uint[_world.Width * _world.Height];
        _views = new Views(_world.Width, _world.Height);
        _pressure = new short[_world.Width / AirRules.CellSize * (_world.Height / AirRules.CellSize)];
        if (_texture.Id != 0) Raylib.UnloadTexture(_texture);
        Image image = Raylib.GenImageColor(_world.Width, _world.Height, Color.Black);
        _texture = Raylib.LoadTextureFromImage(image);
        Raylib.UnloadImage(image);

        ApplyZoom();
    }

    private void ApplyZoom()
    {
        _scale = Math.Clamp(LargestZoom(_world.Width, _world.Height), 1, _zoom);
        // What was asked for on the command line is never changed.
        if (_world.Width == _options.Width && _world.Height == _options.Height && _zoom == _options.Scale) _scale = _zoom;
        _worldWidth = _world.Width * _scale;
        _worldHeight = _world.Height * _scale;
    }

    /// <summary>The largest scale at which a world fits on the screen, or 0 if it is too large.</summary>
    private static int LargestZoom(int width, int height)
    {
        int monitor = Raylib.GetCurrentMonitor();
        return Math.Min((Raylib.GetMonitorWidth(monitor) - PanelWidth) / width, (Raylib.GetMonitorHeight(monitor) - 2 * ScreenMargin) / height);
    }

    /// <summary>Makes the window as large as its contents, and moves it if it would reach outside the screen.</summary>
    private void FitWindow()
    {
        int monitor = Raylib.GetCurrentMonitor();
        int width = _worldWidth + PanelWidth, height = Math.Max(_worldHeight, PanelHeight);
        Vector2 screen = Raylib.GetMonitorPosition(monitor), window = Raylib.GetWindowPosition();
        int left = (int)screen.X, top = (int)screen.Y + ScreenMargin;
        int right = left + Raylib.GetMonitorWidth(monitor) - width, bottom = (int)screen.Y + Raylib.GetMonitorHeight(monitor) - ScreenMargin - height;
        Raylib.SetWindowSize(width, height);
        Raylib.SetWindowPosition(Math.Clamp((int)window.X, left, Math.Max(left, right)), Math.Clamp((int)window.Y, top, Math.Max(top, bottom)));
    }

    public void Run()
    {
        while (!Raylib.WindowShouldClose() && !_quit)
        {
            FinishDialog();
            if (Raylib.IsFileDropped() && Raylib.GetDroppedFiles() is [var dropped, ..]) OpenWorld(dropped);
            if (_dialog is null)
            {
                HandleKeys();
                HandleMouse();
            }
            if (!_paused) Simulate();
            Draw();
        }
    }

    private void HandleKeys()
    {
        if (Raylib.IsKeyPressed(KeyboardKey.Escape))
        {
            if (_drag is null) _quit = true;
            _drag = null;
        }
        if (Raylib.IsKeyDown(KeyboardKey.LeftControl) || Raylib.IsKeyDown(KeyboardKey.RightControl))
        {
            if (Raylib.IsKeyPressed(KeyboardKey.Z)) Undo();
            if (Raylib.IsKeyPressed(KeyboardKey.Y)) Redo();
            if (Raylib.IsKeyPressed(KeyboardKey.S)) AskWhereToSave();
            if (Raylib.IsKeyPressed(KeyboardKey.O)) AskWhatToOpen();
            return;
        }

        foreach (Tool tool in Toolbox.All)
            if (tool.Key != KeyboardKey.Null && Raylib.IsKeyPressed(tool.Key)) Select(tool);

        if (Raylib.IsKeyPressed(KeyboardKey.Space)) _paused = !_paused;
        if (Raylib.IsKeyPressed(KeyboardKey.Period) && _paused) _world.Step();
        if (Raylib.IsKeyPressed(KeyboardKey.H)) _showStatus = !_showStatus;
        if (Raylib.IsKeyPressed(KeyboardKey.L)) SelectShape((Shape)(((int)_shape + 1) % ShapeNames.Length));
        if (Raylib.IsKeyPressed(KeyboardKey.V)) _view = (View)(((int)_view + 1) % ViewNames.Length);
        if (Raylib.IsKeyPressed(KeyboardKey.Up)) ChangeSpeed(faster: true);
        if (Raylib.IsKeyPressed(KeyboardKey.Down)) ChangeSpeed(faster: false);
        if (Raylib.IsKeyPressed(KeyboardKey.C)) LoadScenario(ScenarioHints.Empty);
        if (Raylib.IsKeyPressed(KeyboardKey.R)) Restart();
        if (Raylib.IsKeyPressed(KeyboardKey.N))
            LoadScenario(ScenarioHints.Names[(Array.IndexOf(ScenarioHints.Names, _scenario) + 1) % ScenarioHints.Names.Length]);
        if (Raylib.IsKeyPressed(KeyboardKey.Tab)) SwitchSolver((_solver + 1) % Solvers.Names.Length);

        _brushRadius = Math.Clamp(_brushRadius + Math.Sign(Raylib.GetMouseWheelMove()) * 2, 0, 60);
    }

    /// <summary>Picks a tool. A fan that was picked already turns instead.</summary>
    private void Select(Tool tool)
    {
        if (Toolbox.Fans.Contains(tool))
        {
            if (_tool == _fan) _fan = Toolbox.Fans[(Array.IndexOf(Toolbox.Fans, _fan) + 1) % Toolbox.Fans.Length];
            tool = _fan;
        }
        _tool = tool;
    }

    private void ChangeSpeed(bool faster) =>
        _ticksPerFrame = Math.Clamp(faster ? _ticksPerFrame * 2 : _ticksPerFrame / 2, 1, MaxTicksPerFrame);

    private void SelectShape(Shape shape)
    {
        _shape = shape;
        _drag = null;
    }

    private void LoadScenario(string name)
    {
        _history.Add(Now());
        _scenario = name;
        _file = null;
        _world.Load(Scenarios.Create(name, _world.Width, _world.Height, _random.Next()));
    }

    /// <summary>Starts the scenario again in a world of another size.</summary>
    private void ChangeSize(int width, int height)
    {
        if (width == _world.Width && height == _world.Height) return;
        _history.Add(Now());
        Resize(width, height);
        _file = null;
        _world.Load(Scenarios.Create(_scenario, width, height, _random.Next()));
    }

    private void ChangeZoom(int zoom)
    {
        if (zoom > Math.Max(1, LargestZoom(_world.Width, _world.Height)))
        {
            Say($"The screen has no room for this world at {zoom}x.");
            return;
        }
        _zoom = zoom;
        ApplyZoom();
        FitWindow();
    }

    private void Restart()
    {
        if (_file is null) LoadScenario(_scenario);
        else OpenWorld(_file);
    }

    private Moment Now() => new(SavedWorld.Of(_world), _scenario, _file);

    private void Undo()
    {
        if (_history.Undo(Now) is { } moment) GoTo(moment);
        else Say("There is nothing to undo.");
    }

    private void Redo()
    {
        if (_history.Redo(Now) is { } moment) GoTo(moment);
        else Say("There is nothing to redo.");
    }

    private void GoTo(Moment moment)
    {
        Show(moment.World);
        _scenario = moment.Scenario;
        _file = moment.File;
    }

    private void AskWhereToSave()
    {
        // The world as it is now, however long it takes to find a name.
        _worldToSave = SavedWorld.Of(_world);
        StartDialog(save: true, _file ?? $"{ScenarioHints.Title(_scenario)}.{WorldFile.Extension}");
    }

    private void AskWhatToOpen()
    {
        _worldToSave = null;
        StartDialog(save: false, "");
    }

    private unsafe void StartDialog(bool save, string suggestion)
    {
        _drag = null;
        _isPainting = false;
        _dialog = FileDialogs.Ask(save, (nint)Raylib.GetWindowHandle(), suggestion);
    }

    private void FinishDialog()
    {
        if (_dialog is not { IsCompleted: true }) return;
        string? path = _dialog.IsCompletedSuccessfully ? _dialog.Result : null;
        if (_dialog.Exception is { } e) Say(e.InnerException!.Message);
        _dialog = null;
        if (path is null) return;
        if (_worldToSave is null) OpenWorld(path);
        else SaveWorld(path, _worldToSave);
        _worldToSave = null;
    }

    private void SaveWorld(string path, SavedWorld world)
    {
        try
        {
            WorldFile.Save(path, world);
            _file = path;
            Say($"Saved {Path.GetFileName(path)}.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Say($"Could not save. {e.Message}");
        }
    }

    private void OpenWorld(string path, bool isUndoable = true)
    {
        try
        {
            SavedWorld world = WorldFile.Open(path);
            if (isUndoable) _history.Add(Now());
            Show(world);
            _file = path;
            Say($"Opened {Path.GetFileName(path)}.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Say($"Could not open {Path.GetFileName(path)}. {e.Message}");
        }
    }

    /// <summary>Replaces the world, and changes the size of the window if the new one has another size.</summary>
    private void Show(SavedWorld saved)
    {
        _drag = null;
        if (saved.Width != _world.Width || saved.Height != _world.Height) Resize(saved.Width, saved.Height);
        _world.Load(saved.Cells);
    }

    /// <summary>Replaces the world with an empty one of another size, and fits the window to it.</summary>
    private void Resize(int width, int height)
    {
        _drag = null;
        ISimulation next = Solvers.Create(Solvers.Names[_solver], width, height);
        _world.Dispose();
        _world = next;
        PrepareDrawing();
        FitWindow();
        _msPerTick = 0;
    }

    private void Say(string message)
    {
        _message = message;
        _messageStart = Stopwatch.GetTimestamp();
    }

    /// <summary>Moves the current world over to another solver, in the middle of whatever is going on.</summary>
    private void SwitchSolver(int solver)
    {
        SavedWorld saved = SavedWorld.Of(_world);
        ISimulation next = Solvers.Create(Solvers.Names[solver], saved.Width, saved.Height);
        next.Load(saved.Cells);
        _world.Dispose();
        _world = next;
        _solver = solver;
        _msPerTick = 0;
    }

    private void HandleMouse()
    {
        Vector2 mouse = Raylib.GetMousePosition();
        (int X, int Y) cell = CellAt(mouse);
        bool left = Raylib.IsMouseButtonPressed(MouseButton.Left), right = Raylib.IsMouseButtonPressed(MouseButton.Right);

        if (_drag is { } drag)
        {
            if (drag.Button == MouseButton.Left ? right : left) _drag = null; // The other button cancels.
            else if (!Raylib.IsMouseButtonDown(drag.Button))
            {
                _history.Add(Now());
                Paint(_shape, drag.From, EndOf(drag, cell), drag.Tool);
                _drag = null;
            }
            return;
        }

        // A stroke must start in the world, so that clicks in the panel never paint.
        if (left || right)
        {
            _isPainting = false;
            if (!IsInWorld(mouse) || _openList != OpenList.None) return;
            Tool tool = right ? Toolbox.Eraser : _tool;
            if (tool.FlipsSwitches)
            {
                Moment before = Now();
                if (Switches.Flip(_world, cell.X, cell.Y, _brushRadius)) _history.Add(before);
                return;
            }
            if (_shape != Shape.Brush)
            {
                _drag = new Drag(cell, tool, right ? MouseButton.Right : MouseButton.Left);
                return;
            }
            _history.Add(Now());
            _isPainting = true;
            _lastCell = cell;
            _windDirection = default;
        }

        bool erase = Raylib.IsMouseButtonDown(MouseButton.Right);
        if (!erase && !Raylib.IsMouseButtonDown(MouseButton.Left)) _isPainting = false;
        if (!_isPainting) return;

        // The wind keeps blowing the same way while the mouse is held still.
        if (cell != _lastCell) _windDirection = (cell.X - _lastCell.X, cell.Y - _lastCell.Y);

        // From where the mouse was in the last frame, so that quick strokes have no gaps.
        if (erase || !_tool.FlipsSwitches) Paint(Shape.Brush, _lastCell, cell, erase ? Toolbox.Eraser : _tool);
        _lastCell = cell;
    }

    private (int X, int Y) CellAt(Vector2 mouse) => ((int)MathF.Floor(mouse.X / _scale), (int)MathF.Floor(mouse.Y / _scale));

    private (int X, int Y) EndOf(Drag drag, (int X, int Y) mouse) =>
        Raylib.IsKeyDown(KeyboardKey.LeftShift) || Raylib.IsKeyDown(KeyboardKey.RightShift) ? Shapes.Snap(_shape, drag.From, mouse) : mouse;

    private bool IsInWorld(Vector2 mouse) => mouse.X >= 0 && mouse.X < _worldWidth && mouse.Y >= 0 && mouse.Y < _worldHeight;

    private void Paint(Shape shape, (int X, int Y) from, (int X, int Y) to, Tool tool)
    {
        if (tool.ActsOnAir)
        {
            (int X, int Y) direction = shape == Shape.Brush ? _windDirection : (to.X - from.X, to.Y - from.Y);
            _world.PushAir(AirBrush.Pushes(tool, Shapes.Cells(shape, from, to, _brushRadius, _world.Width, _world.Height), direction));
            return;
        }

        // Loose material goes into free cells only; solids and the eraser cover everything.
        // The brush scatters it, except when it is hot: thinly spread lava would freeze at once.
        Core.Material material = Materials.Get(tool.Element);
        bool isLoose = material.IsMovable, isScattered = shape == Shape.Brush && isLoose && material.InitialHeat <= 0;
        foreach ((int x, int y) in Shapes.Cells(shape, from, to, _brushRadius, _world.Width, _world.Height))
        {
            if (tool.HeatChange != 0)
            {
                Cell cell = _world[x, y];
                cell.Heat = (short)Math.Clamp(cell.Heat + tool.HeatChange, Heat.Min, Heat.Max);
                _world[x, y] = cell;
                continue;
            }
            if (isLoose && !_world[x, y].IsEmpty || isScattered && _random.Next(4) != 0) continue;
            // New switches are closed, so that a new circuit works at once.
            _world[x, y] = Materials.NewCell(tool.Element, tool.Element == ElementId.Switch ? 1 : _random.Next(2));
        }
    }
    private void Simulate()
    {
        long start = Stopwatch.GetTimestamp();
        double elapsed = 0;
        _ticksLastFrame = 0;
        while (_ticksLastFrame < _ticksPerFrame && elapsed < SimulationBudgetMs)
        {
            int batch = Math.Min(_world is Readable.ReadableSimulation ? 1 : 32, _ticksPerFrame - _ticksLastFrame);
            _world.Step(batch);
            _ticksLastFrame += batch;
            elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }

        // Rendering is included, because for the GPU that is where the wait for the result happens.
        _views.Render(_world, _view, _pixels);
        double sample = Stopwatch.GetElapsedTime(start).TotalMilliseconds / _ticksLastFrame;
        _msPerTick = _msPerTick == 0 ? sample : _msPerTick * 0.95 + sample * 0.05;
    }

    private void Draw()
    {
        if (_paused) _views.Render(_world, _view, _pixels);
        Raylib.UpdateTexture(_texture, _pixels);

        Raylib.BeginDrawing();
        Raylib.ClearBackground(new Color(28, 31, 38, 255));
        Raylib.DrawTextureEx(_texture, Vector2.Zero, 0, _scale, Color.White);

        Vector2 mouse = Raylib.GetMousePosition();
        Raylib.BeginScissorMode(0, 0, _worldWidth, _worldHeight);
        if (_drag is not null) DrawDrag(_drag, CellAt(mouse));
        else if (IsInWorld(mouse) && _shape != Shape.Block) Raylib.DrawCircleLinesV(mouse, Math.Max(1, _brushRadius * _scale), Color.LightGray);
        Raylib.EndScissorMode();

        _ui.BeginFrame();
        _ui.IsBlocked = _dialog is not null;
        DrawPanel();
        if (_showStatus)
        {
            _ui.Overlay(6, 6, $"{Raylib.GetFPS()} fps    {_msPerTick:F3} ms per tick    {_ticksLastFrame} of {_ticksPerFrame} ticks per frame" +
                              (_paused ? "    PAUSED" : ""));
            if (IsInWorld(mouse)) _ui.Overlay(6, 35, DescribeMouse(CellAt(mouse)));
        }
        if (_ui.Hint != "") _ui.Overlay(6, _worldHeight - 32, _ui.Hint);
        if (_message != "" && Stopwatch.GetElapsedTime(_messageStart) < MessageTime) _ui.Overlay(6, _worldHeight - 61, _message);
        Raylib.EndDrawing();
    }

    private string DescribeMouse((int X, int Y) cell)
    {
        _world.SavePressure(_pressure);
        int pressure = _pressure[cell.Y / AirRules.CellSize * (_world.Width / AirRules.CellSize) + cell.X / AirRules.CellSize];
        string text = $"{Readout.For(_world[cell.X, cell.Y])}{Readout.ForPressure(pressure)}    at {cell.X}, {cell.Y}";
        if (_drag is null) return text;
        (int X, int Y) to = EndOf(_drag, cell);
        return $"{text}    {Math.Abs(to.X - _drag.From.X) + 1} x {Math.Abs(to.Y - _drag.From.Y) + 1}";
    }

    /// <summary>Shows where the shape will go.</summary>
    private void DrawDrag(Drag drag, (int X, int Y) mouse)
    {
        var color = new Color(255, 255, 255, 110);
        (int X, int Y) to = EndOf(drag, mouse);
        float thickness = (2 * _brushRadius + 1) * _scale;
        if (_shape == Shape.Line)
        {
            var half = new Vector2(0.5f);
            Raylib.DrawLineEx((new Vector2(drag.From.X, drag.From.Y) + half) * _scale, (new Vector2(to.X, to.Y) + half) * _scale, thickness, color);
            return;
        }
        int margin = _shape == Shape.Frame ? _brushRadius : 0;
        float width = Math.Abs(to.X - drag.From.X) + 1 + 2 * margin, height = Math.Abs(to.Y - drag.From.Y) + 1 + 2 * margin;
        var area = new Rectangle((Math.Min(drag.From.X, to.X) - margin) * _scale, (Math.Min(drag.From.Y, to.Y) - margin) * _scale, width * _scale, height * _scale);
        if (_shape == Shape.Block || 2 * thickness >= Math.Min(area.Width, area.Height)) Raylib.DrawRectangleRec(area, color);
        else Raylib.DrawRectangleLinesEx(area, thickness, color);
    }

    private void DrawPanel()
    {
        const int width = PanelWidth - 2 * Margin;
        float left = _worldWidth + Margin, y = 8;
        Rectangle Row(float x = 0, float w = width) => new(left + x, y, w, RowHeight);
        void NextRow() => y += RowHeight + Gap;
        void Heading(string text)
        {
            _ui.Heading(left, y, text);
            y += HeadingHeight;
        }

        const float third = (width - 2 * 4) / 3f, quarter = (width - 3 * 4) / 4f;
        _ui.IsBlocked = _openList != OpenList.None || _dialog is not null;
        OpenList openList = _openList;

        Heading("Scenario");
        Rectangle list = Row();
        if (_ui.Button(list, WorldTitle(), "Choose another starting world.  Next: N")) _openList = OpenList.Scenarios;
        _ui.DownArrow(list);
        NextRow();
        const float half = (width - 4) / 2f;
        Rectangle sizes = Row(0, half);
        if (_ui.Button(sizes, SizeName(_world.Width, _world.Height), "World size, in cells. Another size starts the scenario again.")) _openList = OpenList.Sizes;
        _ui.DownArrow(sizes);
        int zoom = _ui.Choice(Row(half + 4, half), ZoomNames, _scale - 1, "Screen pixels per cell. The world stays the same.");
        if (zoom >= 0) ChangeZoom(zoom + 1);
        NextRow();
        if (_ui.Button(Row(0, third), "Restart", "Start this world again.", key: "R")) Restart();
        if (_ui.Button(Row(third + 4, third), "Clear", "Empty the world.", key: "C")) LoadScenario(ScenarioHints.Empty);
        if (_ui.Button(Row(2 * (third + 4), third), _paused ? "Resume" : "Pause", "Stop time. You can still paint.  Key: Space", _paused)) _paused = !_paused;
        NextRow();
        if (_ui.Button(Row(0, third), "Slower", "Fewer ticks per frame.  Key: Down")) ChangeSpeed(faster: false);
        if (_ui.Button(Row(third + 4, third), "Faster", "More ticks per frame.  Key: Up")) ChangeSpeed(faster: true);
        if (_ui.Button(Row(2 * (third + 4), third), "Step", "One tick, while paused.", key: ".") && _paused) _world.Step();
        NextRow();
        if (_ui.Button(Row(0, quarter), "Save", "Save the world to a file.  Key: Ctrl+S")) AskWhereToSave();
        if (_ui.Button(Row(quarter + 4, quarter), "Open", "Open a saved world. You can also drop a file on the window.  Key: Ctrl+O")) AskWhatToOpen();
        if (_ui.Button(Row(2 * (quarter + 4), quarter), "Undo", "Take the whole world back to just before your last change.  Key: Ctrl+Z")) Undo();
        if (_ui.Button(Row(3 * (quarter + 4), quarter), "Redo", "Return to where you were before the undo.  Key: Ctrl+Y")) Redo();
        NextRow();

        Heading("View");
        int view = _ui.Choice(Row(), ViewNames, (int)_view, "What the picture shows.  Key: V");
        if (view >= 0) _view = (View)view;
        NextRow();

        Heading("Solver");
        int solver = _ui.Choice(Row(), Solvers.Titles, _solver, "Who does the work. The world stays the same.  Key: Tab");
        if (solver >= 0 && solver != _solver) SwitchSolver(solver);
        NextRow();

        Heading("Draw with");
        int shape = _ui.Choice(Row(), ShapeNames, (int)_shape, "Drag out a line, frame or block. Hold Shift for straight lines and squares.  Key: L");
        if (shape >= 0) SelectShape((Shape)shape);
        NextRow();

        foreach (ToolGroup group in Toolbox.Groups)
        {
            Heading(group.Name);
            for (int i = 0; i < group.Tools.Length; i++)
            {
                Tool tool = Toolbox.Fans.Contains(group.Tools[i]) ? _fan : group.Tools[i];
                uint swatch = tool switch
                {
                    { HeatChange: > 0 } => Palette.Rgb(230, 60, 40),
                    { HeatChange: < 0 } => Palette.Rgb(70, 140, 240),
                    { Pressure: > 0 } => Palette.Rgb(240, 170, 60),
                    { Pressure: < 0 } => Palette.Rgb(90, 80, 200),
                    { MakesWind: true } => Palette.Rgb(110, 200, 130),
                    _ => Palette.Colors[tool.Element * 2 + 1],
                };
                if (_ui.Button(Row(i % 2 * (half + 4), half), tool.Name, tool.Hint, tool == _tool, swatch, tool.KeyName)) Select(tool);
                if (i % 2 == 1 || i == group.Tools.Length - 1) NextRow();
            }
        }

        _ui.IsBlocked = false;
        if (openList == OpenList.Scenarios) DrawScenarioList(list);
        if (openList == OpenList.Sizes) DrawSizeList(sizes);
    }

    private string WorldTitle()
    {
        const int longest = 30;
        string title = _file is null ? ScenarioHints.Title(_scenario) : Path.GetFileNameWithoutExtension(_file);
        return title.Length <= longest ? title : title[..(longest - 3)] + "...";
    }

    private static string SizeName(int width, int height) => $"{width} x {height}";

    private void DrawScenarioList(Rectangle below)
    {
        string[] names = ScenarioHints.Names;
        int picked = DrawList(below, [.. names.Select(ScenarioHints.Title)], _file is null ? Array.IndexOf(names, _scenario) : -1, i => ScenarioHints.For(names[i]));
        if (picked >= 0) LoadScenario(names[picked]);
    }

    private void DrawSizeList(Rectangle below)
    {
        (int Width, int Height)[] sizes = [.. Sizes.Where(s => LargestZoom(s.Width, s.Height) >= 1)];
        int picked = DrawList(below, [.. sizes.Select(s => SizeName(s.Width, s.Height))], Array.IndexOf(sizes, (_world.Width, _world.Height)),
            _ => "Starts the scenario again in this size. Undo brings the old world back.");
        if (picked >= 0) ChangeSize(sizes[picked].Width, sizes[picked].Height);
    }

    /// <summary>Draws the open list below its button. Returns the clicked index, or -1.</summary>
    private int DrawList(Rectangle below, string[] titles, int selected, Func<int, string> hint)
    {
        const int row = RowHeight + 1;
        int picked = -1;
        var frame = new Rectangle(below.X - 2, below.Y + below.Height + 1, below.Width + 4, titles.Length * row + 3);
        Raylib.DrawRectangleRec(frame, Color.Black);
        for (int i = 0; i < titles.Length; i++)
        {
            var area = new Rectangle(below.X, frame.Y + 2 + i * row, below.Width, RowHeight);
            if (_ui.Button(area, titles[i], hint(i), i == selected)) picked = i;
        }
        if (Raylib.IsMouseButtonPressed(MouseButton.Left)) _openList = OpenList.None; // Picked one, or clicked elsewhere.
        return picked;
    }

    public void Dispose()
    {
        _world.Dispose();
        _ui.Dispose();
        Raylib.UnloadTexture(_texture);
        Raylib.CloseWindow();
    }
}
