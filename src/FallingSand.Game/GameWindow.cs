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

    private const int PanelWidth = 308, PanelHeight = 663, Margin = 10, RowHeight = 21, Gap = 2, HeadingHeight = 19;

    /// <summary>Room for the title bar above the window, and for the taskbar below it.</summary>
    private const int ScreenMargin = 40;

    /// <summary>World sizes to choose from. Those that are too large for the screen are not shown.</summary>
    private static readonly (int Width, int Height)[] Sizes =
    [
        (320, 192), (640, 384), (960, 576), (1280, 704), (1600, 896), (1920, 1024), (2240, 1280), (2880, 1600), (3520, 1984),
    ];

    private static readonly string[] ZoomNames = ["1x", "2x", "3x", "4x"];

    private static readonly string[] ViewNames = Enum.GetNames<View>();

    private static readonly string[] ShapeNames = Enum.GetNames<Shape>(), BrushNames = Enum.GetNames<BrushKind>();

    /// <summary>The longest group has this many tools, and a search shows no more.</summary>
    private static readonly int MenuRows = Toolbox.Groups.Max(g => g.Tools.Length);
    private static readonly TimeSpan MessageTime = TimeSpan.FromSeconds(5);

    /// <summary>A shape that is being dragged out. It is drawn when the button is released.</summary>
    private sealed record Drag((int X, int Y) From, Shape Shape, MouseButton Button);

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
    private Tool _left = Toolbox.For(ElementId.Sand)!, _right = Toolbox.Eraser;
    private ToolGroup _group = Toolbox.GroupOf(Toolbox.For(ElementId.Sand)!);

    /// <summary>What has been typed to find a tool, or null while the menu shows a group.</summary>
    private string? _search;
    private DrawMode _mode;
    private readonly CellBrush _cellBrush;
    private Tool _fan = Toolbox.Fans[0];
    private (int X, int Y) _windDirection;
    private short[] _pressure = [];
    private View _view;
    private Brush _brush = 8;
    private int _ticksPerFrame;
    private bool _paused;
    private bool _showStatus = true;
    private OpenList _openList;

    /// <summary>The button that is being held down to draw freehand.</summary>
    private MouseButton? _strokeButton;
    private double _msPerTick;
    private int _ticksLastFrame;
    private (int X, int Y) _lastCell;

    public GameWindow(Options options)
    {
        _options = options;
        _cellBrush = new CellBrush(_random);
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

    private static bool IsHeld(KeyboardKey left, KeyboardKey right) => Raylib.IsKeyDown(left) || Raylib.IsKeyDown(right);
    private static bool IsControlHeld => IsHeld(KeyboardKey.LeftControl, KeyboardKey.RightControl);
    private static bool IsShiftHeld => IsHeld(KeyboardKey.LeftShift, KeyboardKey.RightShift);
    private static bool IsAltHeld => IsHeld(KeyboardKey.LeftAlt, KeyboardKey.RightAlt);

    /// <summary>The same keys as in The Powder Toy, as far as it has them.</summary>
    private void HandleKeys()
    {
        ResizeBrush();
        if (_search is not null)
        {
            Type();
            return;
        }

        if (Raylib.IsKeyPressed(KeyboardKey.Escape))
        {
            if (_drag is null) _quit = true;
            _drag = null;
        }
        if (IsControlHeld)
        {
            if (Raylib.IsKeyPressed(KeyboardKey.Z)) Undo();
            if (Raylib.IsKeyPressed(KeyboardKey.Y)) Redo();
            if (Raylib.IsKeyPressed(KeyboardKey.S)) AskWhereToSave();
            if (Raylib.IsKeyPressed(KeyboardKey.O)) AskWhatToOpen();
            if (Raylib.IsKeyPressed(KeyboardKey.Equal)) CellBrush.ClearSparks(_world);
            return;
        }

        if (Raylib.IsKeyPressed(KeyboardKey.E)) StartSearch();
        if (Raylib.IsKeyPressed(KeyboardKey.X)) Select(Toolbox.FlipSwitch, MouseButton.Left);
        if (Raylib.IsKeyPressed(KeyboardKey.Tab)) _brush = _brush with { Kind = (BrushKind)(((int)_brush.Kind + 1) % BrushNames.Length) };
        if (Raylib.IsKeyPressed(KeyboardKey.Insert)) ToggleReplace();
        if (Raylib.IsKeyPressed(KeyboardKey.Equal)) _world.Load(SavedWorld.Of(_world).Cells); // Loading leaves the air still.
        if (Raylib.IsKeyPressed(KeyboardKey.Space)) _paused = !_paused;
        if (Raylib.IsKeyPressed(KeyboardKey.F)) StepOnce();
        if (Raylib.IsKeyPressed(KeyboardKey.H)) _showStatus = !_showStatus;
        for (int i = 0; i < ViewNames.Length; i++)
            if (Raylib.IsKeyPressed(KeyboardKey.One + i)) _view = (View)i;
        if (Raylib.IsKeyPressed(KeyboardKey.Up)) ChangeSpeed(faster: true);
        if (Raylib.IsKeyPressed(KeyboardKey.Down)) ChangeSpeed(faster: false);
        if (Raylib.IsKeyPressed(KeyboardKey.C)) LoadScenario(ScenarioHints.Empty);
        if (Raylib.IsKeyPressed(KeyboardKey.R)) Restart();
        if (Raylib.IsKeyPressed(KeyboardKey.N))
            LoadScenario(ScenarioHints.Names[(Array.IndexOf(ScenarioHints.Names, _scenario) + 1) % ScenarioHints.Names.Length]);
        if (Raylib.IsKeyPressed(KeyboardKey.F5)) SwitchSolver((_solver + 1) % Solvers.Names.Length);
    }

    /// <summary>The wheel changes the whole brush, or with Shift only its width and with Ctrl its height.</summary>
    private void ResizeBrush()
    {
        int notches = Math.Sign(Raylib.GetMouseWheelMove());
        if (notches != 0) _brush = _brush.Grow(IsControlHeld && !IsShiftHeld ? 0 : notches, IsShiftHeld && !IsControlHeld ? 0 : notches);
        if (_search is not null) return;
        int step = IsAltHeld ? 1 : 5;
        if (Raylib.IsKeyPressed(KeyboardKey.LeftBracket)) _brush = _brush.Grow(-step, -step);
        if (Raylib.IsKeyPressed(KeyboardKey.RightBracket)) _brush = _brush.Grow(step, step);
    }

    private void StartSearch()
    {
        _search = "";
        while (Raylib.GetCharPressed() != 0) { } // The key that started it is not part of the text.
    }

    private void Type()
    {
        for (int letter = Raylib.GetCharPressed(); letter != 0; letter = Raylib.GetCharPressed())
            if (letter is >= ' ' and < 127 && _search!.Length < 16) _search += (char)letter;
        if (_search != "" && (Raylib.IsKeyPressed(KeyboardKey.Backspace) || Raylib.IsKeyPressedRepeat(KeyboardKey.Backspace))) _search = _search![..^1];
        if (Raylib.IsKeyPressed(KeyboardKey.Escape)) _search = null;
        else if ((Raylib.IsKeyPressed(KeyboardKey.Enter) || Raylib.IsKeyPressed(KeyboardKey.KpEnter)) && Toolbox.Search(_search!) is [var first, ..])
            Select(first, MouseButton.Left);
    }

    private void StepOnce()
    {
        _paused = true;
        _world.Step();
    }

    private void ToggleReplace() => _mode = _mode == DrawMode.Normal ? DrawMode.Replace : DrawMode.Normal;

    private Tool ToolOn(MouseButton button) => button == MouseButton.Right ? _right : _left;

    /// <summary>Puts a tool on a mouse button. A fan that is there already turns instead.</summary>
    private void Select(Tool tool, MouseButton button)
    {
        if (Toolbox.Fans.Contains(tool))
        {
            if (ToolOn(button) == _fan) tool = Toolbox.Fans[(Array.IndexOf(Toolbox.Fans, _fan) + 1) % Toolbox.Fans.Length];
            else if (tool == Toolbox.Fans[0]) tool = _fan;
        }
        Put(tool, button);
    }

    private void Put(Tool tool, MouseButton button)
    {
        if (Toolbox.Fans.Contains(tool))
        {
            if (_left == _fan) _left = tool;
            if (_right == _fan) _right = tool;
            _fan = tool;
        }
        if (button == MouseButton.Right) _right = tool;
        else _left = tool;
        _group = Toolbox.GroupOf(tool);
        _search = null;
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
        _strokeButton = null;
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
                Paint(drag.Shape, drag.From, EndOf(drag, cell), drag.Button);
                _drag = null;
            }
            return;
        }

        // A stroke must start in the world, so that clicks in the panel never paint.
        if (IsInWorld(mouse) && _openList == OpenList.None && (Raylib.IsMouseButtonPressed(MouseButton.Middle) || left && IsAltHeld))
        {
            _strokeButton = null;
            if (Toolbox.For(_world[cell.X, cell.Y].Element) is { } sampled) Put(sampled, MouseButton.Left);
            return;
        }
        if (left || right)
        {
            _strokeButton = null;
            if (!IsInWorld(mouse) || _openList != OpenList.None) return;
            _search = null;
            MouseButton button = left ? MouseButton.Left : MouseButton.Right;
            if (ToolOn(button).FlipsSwitches)
            {
                Moment before = Now();
                if (Switches.Flip(_world, cell.X, cell.Y, Math.Max(_brush.RadiusX, _brush.RadiusY))) _history.Add(before);
                return;
            }
            Shape shape = (IsControlHeld, IsShiftHeld) switch
            {
                (true, true) => Shape.Fill,
                (true, false) => Shape.Block,
                (false, true) => Shape.Line,
                _ => _shape,
            };
            if (shape is not (Shape.Brush or Shape.Fill))
            {
                _drag = new Drag(cell, shape, button);
                return;
            }
            _history.Add(Now());
            if (shape == Shape.Fill)
            {
                Paint(shape, cell, cell, button);
                return;
            }
            _strokeButton = button;
            _lastCell = cell;
            _windDirection = default;
        }

        if (_strokeButton is not { } held) return;
        if (!Raylib.IsMouseButtonDown(held))
        {
            _strokeButton = null;
            return;
        }

        // The wind keeps blowing the same way while the mouse is held still.
        if (cell != _lastCell) _windDirection = (cell.X - _lastCell.X, cell.Y - _lastCell.Y);

        // From where the mouse was in the last frame, so that quick strokes have no gaps.
        Paint(Shape.Brush, _lastCell, cell, held, strength: IsShiftHeld ? 10 : IsControlHeld ? 0.1 : 1);
        _lastCell = cell;
    }

    private (int X, int Y) CellAt(Vector2 mouse) => ((int)MathF.Floor(mouse.X / _scale), (int)MathF.Floor(mouse.Y / _scale));

    private (int X, int Y) EndOf(Drag drag, (int X, int Y) mouse) =>
        IsAltHeld ? Shapes.Snap(drag.Shape, drag.From, mouse) : mouse;

    private bool IsInWorld(Vector2 mouse) => mouse.X >= 0 && mouse.X < _worldWidth && mouse.Y >= 0 && mouse.Y < _worldHeight;

    private void Paint(Shape shape, (int X, int Y) from, (int X, int Y) to, MouseButton button, double strength = 1)
    {
        Tool tool = ToolOn(button), other = ToolOn(button == MouseButton.Left ? MouseButton.Right : MouseButton.Left);
        byte? only = _mode == DrawMode.Replace && other.PlacesElement ? other.Element : null;
        IEnumerable<(int X, int Y)> cells;
        if (shape == Shape.Fill)
        {
            if (from.X < 0 || from.X >= _world.Width || from.Y < 0 || from.Y >= _world.Height) return;
            byte element = _world[from.X, from.Y].Element;
            cells = Shapes.Connected(from, _world.Width, _world.Height, (x, y) => _world[x, y].Element == element);
            only ??= element;
        }
        else cells = Shapes.Cells(shape, from, to, _brush, _world.Width, _world.Height);

        if (tool.ActsOnAir)
        {
            (int X, int Y) direction = shape == Shape.Brush ? _windDirection : (to.X - from.X, to.Y - from.Y);
            (int X, int Y) center = shape == Shape.Brush ? to : ((from.X + to.X) / 2, (from.Y + to.Y) / 2);
            _world.PushAir(AirBrush.Pushes(tool, cells, direction, center, strength));
        }
        else _cellBrush.Apply(_world, cells, tool, only, isScattered: shape == Shape.Brush, strength);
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
        else if (IsInWorld(mouse) && _shape is not (Shape.Block or Shape.Fill)) DrawBrush(mouse);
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

    private void DrawBrush(Vector2 mouse)
    {
        float x = Math.Max(1, (_brush.RadiusX + 0.5f) * _scale), y = Math.Max(1, (_brush.RadiusY + 0.5f) * _scale);
        switch (_brush.Kind)
        {
            case BrushKind.Circle:
                Raylib.DrawEllipseLines((int)mouse.X, (int)mouse.Y, x, y, Color.LightGray);
                break;
            case BrushKind.Square:
                Raylib.DrawRectangleLinesEx(new Rectangle(mouse.X - x, mouse.Y - y, 2 * x, 2 * y), 1, Color.LightGray);
                break;
            default:
                Raylib.DrawTriangleLines(mouse + new Vector2(0, -y), mouse + new Vector2(-x, y), mouse + new Vector2(x, y), Color.LightGray);
                break;
        }
    }

    /// <summary>Shows where the shape will go.</summary>
    private void DrawDrag(Drag drag, (int X, int Y) mouse)
    {
        var color = new Color(255, 255, 255, 110);
        (int X, int Y) to = EndOf(drag, mouse);
        if (drag.Shape == Shape.Line)
        {
            var half = new Vector2(0.5f);
            float thickness = (_brush.RadiusX + _brush.RadiusY + 1) * _scale;
            Raylib.DrawLineEx((new Vector2(drag.From.X, drag.From.Y) + half) * _scale, (new Vector2(to.X, to.Y) + half) * _scale, thickness, color);
            return;
        }
        bool isFrame = drag.Shape == Shape.Frame;
        int marginX = isFrame ? _brush.RadiusX : 0, marginY = isFrame ? _brush.RadiusY : 0;
        int left = Math.Min(drag.From.X, to.X) - marginX, top = Math.Min(drag.From.Y, to.Y) - marginY;
        int width = Math.Abs(to.X - drag.From.X) + 1 + 2 * marginX, height = Math.Abs(to.Y - drag.From.Y) + 1 + 2 * marginY;
        int sideX = 2 * marginX + 1, sideY = 2 * marginY + 1;
        void Box(int x, int y, int w, int h) => Raylib.DrawRectangle(x * _scale, y * _scale, w * _scale, h * _scale, color);
        if (!isFrame || 2 * sideX >= width || 2 * sideY >= height)
        {
            Box(left, top, width, height);
            return;
        }
        Box(left, top, width, sideY);
        Box(left, top + height - sideY, width, sideY);
        Box(left, top + sideY, sideX, height - 2 * sideY);
        Box(left + width - sideX, top + sideY, sideX, height - 2 * sideY);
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
        if (_ui.Button(Row(2 * (third + 4), third), "Step", "Pause, and go on by one tick at a time.", key: "F")) StepOnce();
        NextRow();
        if (_ui.Button(Row(0, quarter), "Save", "Save the world to a file.  Key: Ctrl+S")) AskWhereToSave();
        if (_ui.Button(Row(quarter + 4, quarter), "Open", "Open a saved world. You can also drop a file on the window.  Key: Ctrl+O")) AskWhatToOpen();
        if (_ui.Button(Row(2 * (quarter + 4), quarter), "Undo", "Take the whole world back to just before your last change.  Key: Ctrl+Z")) Undo();
        if (_ui.Button(Row(3 * (quarter + 4), quarter), "Redo", "Return to where you were before the undo.  Key: Ctrl+Y")) Redo();
        NextRow();

        Heading("View");
        int view = _ui.Choice(Row(), ViewNames, (int)_view, "What the picture shows.  Keys: 1 to 4");
        if (view >= 0) _view = (View)view;
        NextRow();

        Heading("Solver");
        int solver = _ui.Choice(Row(), Solvers.Titles, _solver, "Who does the work. The world stays the same.  Key: F5");
        if (solver >= 0 && solver != _solver) SwitchSolver(solver);
        NextRow();

        Heading("Draw with");
        int shape = _ui.Choice(Row(), ShapeNames, (int)_shape,
            "Or hold a key while you start: Shift for a line, Ctrl for a block, both to fill. Alt keeps lines straight.");
        if (shape >= 0) SelectShape((Shape)shape);
        NextRow();

        Heading("Brush");
        int kind = _ui.Choice(Row(0, 3 * quarter + 8), BrushNames, (int)_brush.Kind,
            "Size: mouse wheel, with Shift only the width, with Ctrl only the height.  Key: Tab");
        if (kind >= 0) _brush = _brush with { Kind = (BrushKind)kind };
        if (_ui.Button(Row(3 * (quarter + 4), quarter), "Replace", "Change nothing but the element on the other mouse button.  Key: Insert", _mode == DrawMode.Replace)) ToggleReplace();
        NextRow();

        DrawMenu(left, y, width);

        _ui.IsBlocked = false;
        if (openList == OpenList.Scenarios) DrawScenarioList(list);
        if (openList == OpenList.Sizes) DrawSizeList(sizes);
    }

    /// <summary>Groups on the left, and the tools of one of them on the right, or those that were searched for.</summary>
    private void DrawMenu(float left, float top, float width)
    {
        const float groupWidth = 100, row = RowHeight + Gap;
        _ui.Heading(left, top, $"Left: {_left.Name}    Right: {_right.Name}");
        top += HeadingHeight;

        string title = _search is null ? "Search" : _search + "_";
        if (_ui.Button(new Rectangle(left, top, width, RowHeight), title, "Type a part of a name. Enter picks the first one.", _search is not null, key: _search is null ? "E" : "Esc"))
        {
            if (_search is null) StartSearch();
            else _search = null;
        }
        top += row;

        for (int i = 0; i < Toolbox.Groups.Length; i++)
        {
            ToolGroup group = Toolbox.Groups[i];
            if (!_ui.Button(new Rectangle(left, top + i * row, groupWidth, RowHeight), group.Name, selected: _search is null && group == _group)) continue;
            _group = group;
            _search = null;
        }

        Tool[] tools = _search is null ? _group.Tools : Toolbox.Search(_search);
        for (int i = 0; i < Math.Min(tools.Length, MenuRows); i++)
        {
            Tool tool = Toolbox.Fans.Contains(tools[i]) ? _fan : tools[i];
            var area = new Rectangle(left + groupWidth + 4, top + i * row, width - groupWidth - 4, RowHeight);
            string hint = $"{tool.Hint}  Left or right click to put it on that button.";
            if (_ui.Item(area, tool.Name, hint, tool == _left, tool == _right, tool.Swatch) is { } button) Select(tools[i], button);
        }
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
