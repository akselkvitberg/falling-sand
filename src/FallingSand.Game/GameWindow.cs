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

    private const int PanelWidth = 308, PanelHeight = 828, Margin = 10, RowHeight = 23, Gap = 2, HeadingHeight = 19;

    private static readonly string[] ViewNames = Enum.GetNames<View>();
    private static readonly string[] SolverTitles = ["Readable", "CPU", "GPU"];

    private readonly Options _options;
    private readonly uint[] _pixels;
    private readonly Random _random = new();
    private readonly Views _views;
    private readonly Ui _ui;
    private readonly Texture2D _texture;
    private readonly int _worldWidth, _worldHeight;
    private ISimulation _world;
    private int _solver;
    private string _scenario;
    private Tool _tool = Toolbox.All[0];
    private View _view;
    private int _brushRadius = 8;
    private int _ticksPerFrame;
    private bool _paused;
    private bool _showStatus = true;
    private bool _listIsOpen;
    private bool _isPainting;
    private double _msPerTick;
    private int _ticksLastFrame;
    private Vector2 _lastMouse;

    public GameWindow(Options options)
    {
        _options = options;
        _ticksPerFrame = options.TicksPerFrame;
        _view = options.View;
        _views = new Views(options.Width, options.Height);
        _pixels = new uint[options.Width * options.Height];
        _solver = Array.IndexOf(Solvers.Names, options.Solver);
        _scenario = options.Scenario;
        _worldWidth = options.Width * options.Scale;
        _worldHeight = options.Height * options.Scale;

        Raylib.SetTraceLogLevel(TraceLogLevel.Warning);
        Raylib.InitWindow(_worldWidth + PanelWidth, Math.Max(_worldHeight, PanelHeight), "Falling sand");
        Raylib.SetTargetFPS(FramesPerSecond);
        _ui = new Ui();

        Image image = Raylib.GenImageColor(options.Width, options.Height, Color.Black);
        _texture = Raylib.LoadTextureFromImage(image);
        Raylib.UnloadImage(image);

        _world = Solvers.Create(options.Solver, options.Width, options.Height);
        _world.Load(Scenarios.Create(options.Scenario, options.Width, options.Height));
    }

    public void Run()
    {
        while (!Raylib.WindowShouldClose())
        {
            HandleKeys();
            HandleMouse();
            if (!_paused) Simulate();
            Draw();
        }
    }

    private void HandleKeys()
    {
        foreach (Tool tool in Toolbox.All)
            if (tool.Key != KeyboardKey.Null && Raylib.IsKeyPressed(tool.Key)) _tool = tool;

        if (Raylib.IsKeyPressed(KeyboardKey.Space)) _paused = !_paused;
        if (Raylib.IsKeyPressed(KeyboardKey.Period) && _paused) _world.Step();
        if (Raylib.IsKeyPressed(KeyboardKey.H)) _showStatus = !_showStatus;
        if (Raylib.IsKeyPressed(KeyboardKey.V)) _view = (View)(((int)_view + 1) % ViewNames.Length);
        if (Raylib.IsKeyPressed(KeyboardKey.Up)) ChangeSpeed(faster: true);
        if (Raylib.IsKeyPressed(KeyboardKey.Down)) ChangeSpeed(faster: false);
        if (Raylib.IsKeyPressed(KeyboardKey.C)) LoadScenario(ScenarioHints.Empty);
        if (Raylib.IsKeyPressed(KeyboardKey.R)) LoadScenario(_scenario);
        if (Raylib.IsKeyPressed(KeyboardKey.N))
            LoadScenario(ScenarioHints.Names[(Array.IndexOf(ScenarioHints.Names, _scenario) + 1) % ScenarioHints.Names.Length]);
        if (Raylib.IsKeyPressed(KeyboardKey.Tab)) SwitchSolver((_solver + 1) % Solvers.Names.Length);

        _brushRadius = Math.Clamp(_brushRadius + Math.Sign(Raylib.GetMouseWheelMove()) * 2, 0, 60);
    }

    private void ChangeSpeed(bool faster) =>
        _ticksPerFrame = Math.Clamp(faster ? _ticksPerFrame * 2 : _ticksPerFrame / 2, 1, MaxTicksPerFrame);

    private void LoadScenario(string name)
    {
        _scenario = name;
        _world.Load(Scenarios.Create(name, _options.Width, _options.Height, _random.Next()));
    }

    /// <summary>Moves the current world over to another solver, in the middle of whatever is going on.</summary>
    private void SwitchSolver(int solver)
    {
        var cells = new Cell[_world.Width * _world.Height];
        _world.Save(cells);
        ISimulation next = Solvers.Create(Solvers.Names[solver], _options.Width, _options.Height);
        next.Load(cells);
        _world.Dispose();
        _world = next;
        _solver = solver;
        _msPerTick = 0;
    }

    private void HandleMouse()
    {
        Vector2 mouse = Raylib.GetMousePosition();
        bool pressed = Raylib.IsMouseButtonPressed(MouseButton.Left) || Raylib.IsMouseButtonPressed(MouseButton.Right);
        bool erase = Raylib.IsMouseButtonDown(MouseButton.Right);
        bool down = erase || Raylib.IsMouseButtonDown(MouseButton.Left);

        // A stroke must start in the world, so that clicks in the panel never paint.
        if (pressed) _isPainting = IsInWorld(mouse) && !_listIsOpen;
        Vector2 position = mouse / _options.Scale;
        if (pressed && _isPainting && !erase && _tool.FlipsSwitches) Switches.Flip(_world, (int)position.X, (int)position.Y, _brushRadius);
        else if (down && _isPainting && (erase || !_tool.FlipsSwitches))
        {
            // Fill in the path since the last frame, so that quick strokes have no gaps.
            Tool tool = erase ? Toolbox.Eraser : _tool;
            int steps = Math.Max(1, (int)(Vector2.Distance(position, _lastMouse) / Math.Max(1, _brushRadius / 2f)));
            for (int i = 1; i <= steps; i++) Paint(Vector2.Lerp(_lastMouse, position, (float)i / steps), tool);
        }
        _lastMouse = position;
    }

    private bool IsInWorld(Vector2 mouse) => mouse.X >= 0 && mouse.X < _worldWidth && mouse.Y >= 0 && mouse.Y < _worldHeight;

    private void Paint(Vector2 centre, Tool tool)
    {
        // Loose material goes into free cells only; solids and the eraser cover everything.
        // It is scattered, except when it is hot: thinly spread lava would freeze at once.
        Core.Material material = Materials.Get(tool.Element);
        bool isLoose = material.IsMovable, isScattered = isLoose && material.InitialHeat <= 0;
        int cx = (int)centre.X, cy = (int)centre.Y;
        for (int y = Math.Max(0, cy - _brushRadius); y <= Math.Min(_world.Height - 1, cy + _brushRadius); y++)
            for (int x = Math.Max(0, cx - _brushRadius); x <= Math.Min(_world.Width - 1, cx + _brushRadius); x++)
            {
                int dx = x - cx, dy = y - cy;
                if (dx * dx + dy * dy > _brushRadius * _brushRadius) continue;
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
        Raylib.DrawTextureEx(_texture, Vector2.Zero, 0, _options.Scale, Color.White);

        Vector2 mouse = Raylib.GetMousePosition();
        if (IsInWorld(mouse))
        {
            Raylib.BeginScissorMode(0, 0, _worldWidth, _worldHeight);
            Raylib.DrawCircleLinesV(mouse, Math.Max(1, _brushRadius * _options.Scale), Color.LightGray);
            Raylib.EndScissorMode();
        }

        _ui.BeginFrame();
        DrawPanel();
        if (_showStatus)
            _ui.Overlay(6, 6, $"{Raylib.GetFPS()} fps    {_msPerTick:F3} ms per tick    {_ticksLastFrame} of {_ticksPerFrame} ticks per frame" +
                              (_paused ? "    PAUSED" : ""));
        if (_ui.Hint != "") _ui.Overlay(6, _worldHeight - 32, _ui.Hint);
        Raylib.EndDrawing();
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

        const float third = (width - 2 * 4) / 3f;
        _ui.IsBlocked = _listIsOpen;
        bool wasOpen = _listIsOpen;

        Heading("Scenario");
        Rectangle list = Row();
        if (_ui.Button(list, ScenarioHints.Title(_scenario), "Choose another starting world.  Next: N")) _listIsOpen = true;
        _ui.DownArrow(list);
        NextRow();
        if (_ui.Button(Row(0, third), "Restart", "Start this scenario again.", key: "R")) LoadScenario(_scenario);
        if (_ui.Button(Row(third + 4, third), "Clear", "Empty the world.", key: "C")) LoadScenario(ScenarioHints.Empty);
        if (_ui.Button(Row(2 * (third + 4), third), _paused ? "Resume" : "Pause", "Stop time. You can still paint.  Key: Space", _paused)) _paused = !_paused;
        NextRow();
        if (_ui.Button(Row(0, third), "Slower", "Fewer ticks per frame.  Key: Down")) ChangeSpeed(faster: false);
        if (_ui.Button(Row(third + 4, third), "Faster", "More ticks per frame.  Key: Up")) ChangeSpeed(faster: true);
        if (_ui.Button(Row(2 * (third + 4), third), "Step", "One tick, while paused.", key: ".") && _paused) _world.Step();
        NextRow();

        Heading("View");
        int view = _ui.Choice(Row(), ViewNames, (int)_view, "What the picture shows.  Key: V");
        if (view >= 0) _view = (View)view;
        NextRow();

        Heading("Solver");
        int solver = _ui.Choice(Row(), SolverTitles, _solver, "Who does the work. The world stays the same.  Key: Tab");
        if (solver >= 0 && solver != _solver) SwitchSolver(solver);
        NextRow();

        foreach (ToolGroup group in Toolbox.Groups)
        {
            Heading(group.Name);
            const float half = (width - 4) / 2f;
            for (int i = 0; i < group.Tools.Length; i++)
            {
                Tool tool = group.Tools[i];
                uint swatch = tool.HeatChange switch
                {
                    > 0 => Palette.Rgb(230, 60, 40),
                    < 0 => Palette.Rgb(70, 140, 240),
                    _ => Palette.Colors[tool.Element * 2 + 1],
                };
                if (_ui.Button(Row(i % 2 * (half + 4), half), tool.Name, tool.Hint, tool == _tool, swatch, tool.KeyName)) _tool = tool;
                if (i % 2 == 1 || i == group.Tools.Length - 1) NextRow();
            }
        }

        _ui.IsBlocked = false;
        if (wasOpen) DrawScenarioList(list);
    }

    private void DrawScenarioList(Rectangle below)
    {
        const int row = RowHeight + 1;
        int count = ScenarioHints.Names.Length;
        var frame = new Rectangle(below.X - 2, below.Y + below.Height + 1, below.Width + 4, count * row + 3);
        Raylib.DrawRectangleRec(frame, Color.Black);
        for (int i = 0; i < count; i++)
        {
            string name = ScenarioHints.Names[i];
            var area = new Rectangle(below.X, frame.Y + 2 + i * row, below.Width, RowHeight);
            if (_ui.Button(area, ScenarioHints.Title(name), ScenarioHints.For(name), name == _scenario)) LoadScenario(name);
        }
        if (Raylib.IsMouseButtonPressed(MouseButton.Left)) _listIsOpen = false; // Picked one, or clicked elsewhere.
    }

    public void Dispose()
    {
        _world.Dispose();
        _ui.Dispose();
        Raylib.UnloadTexture(_texture);
        Raylib.CloseWindow();
    }
}
