using System.Diagnostics;
using System.Numerics;
using FallingSand.Core;
using Raylib_cs;

namespace FallingSand.Game;

/// <summary>The interactive window: input, brush, drawing and the status text.</summary>
public sealed class GameWindow : IDisposable
{
    private const int FramesPerSecond = 60;

    /// <summary>If a solver cannot keep up, the world slows down instead of the user interface.</summary>
    private const double SimulationBudgetMs = 13;

    private static readonly (KeyboardKey Key, byte Element, string Name)[] Brushes =
    [
        (KeyboardKey.One, ElementId.Sand, "sand"),
        (KeyboardKey.Two, ElementId.Water, "water"),
        (KeyboardKey.Three, ElementId.Wall, "wall"),
        (KeyboardKey.Four, ElementId.Empty, "eraser"),
    ];

    private readonly Options _options;
    private readonly uint[] _pixels;
    private readonly Random _random = new();
    private readonly Texture2D _texture;
    private ISimulation _world;
    private int _solver;
    private int _scenario;
    private int _brush;
    private int _brushRadius = 8;
    private int _ticksPerFrame;
    private bool _paused;
    private bool _showHelp = true;
    private double _msPerTick;
    private int _ticksLastFrame;
    private Vector2 _lastMouse;

    public GameWindow(Options options)
    {
        _options = options;
        _ticksPerFrame = options.TicksPerFrame;
        _pixels = new uint[options.Width * options.Height];
        _solver = Array.IndexOf(Solvers.Names, options.Solver);
        _scenario = Math.Max(0, Array.IndexOf(Scenarios.Names, options.Scenario));

        Raylib.SetTraceLogLevel(TraceLogLevel.Warning);
        Raylib.InitWindow(options.Width * options.Scale, options.Height * options.Scale, "Falling sand");
        Raylib.SetTargetFPS(FramesPerSecond);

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
        for (int i = 0; i < Brushes.Length; i++)
            if (Raylib.IsKeyPressed(Brushes[i].Key)) _brush = i;

        if (Raylib.IsKeyPressed(KeyboardKey.Space)) _paused = !_paused;
        if (Raylib.IsKeyPressed(KeyboardKey.Period) && _paused) _world.Step();
        if (Raylib.IsKeyPressed(KeyboardKey.H)) _showHelp = !_showHelp;
        if (Raylib.IsKeyPressed(KeyboardKey.Up)) _ticksPerFrame = Math.Min(_ticksPerFrame * 2, 256);
        if (Raylib.IsKeyPressed(KeyboardKey.Down)) _ticksPerFrame = Math.Max(_ticksPerFrame / 2, 1);
        if (Raylib.IsKeyPressed(KeyboardKey.C)) LoadScenario("empty");
        if (Raylib.IsKeyPressed(KeyboardKey.R)) LoadScenario(Scenarios.Names[_scenario]);
        if (Raylib.IsKeyPressed(KeyboardKey.N))
        {
            _scenario = (_scenario + 1) % Scenarios.Names.Length;
            LoadScenario(Scenarios.Names[_scenario]);
        }
        if (Raylib.IsKeyPressed(KeyboardKey.Tab)) SwitchSolver((_solver + 1) % Solvers.Names.Length);

        _brushRadius = Math.Clamp(_brushRadius + Math.Sign(Raylib.GetMouseWheelMove()) * 2, 0, 60);
    }

    private void LoadScenario(string name) =>
        _world.Load(Scenarios.Create(name, _options.Width, _options.Height, _random.Next()));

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
        Vector2 mouse = Raylib.GetMousePosition() / _options.Scale;
        bool erase = Raylib.IsMouseButtonDown(MouseButton.Right);
        if (erase || Raylib.IsMouseButtonDown(MouseButton.Left))
        {
            // Fill in the path since the last frame, so that quick strokes have no gaps.
            byte element = erase ? ElementId.Empty : Brushes[_brush].Element;
            int steps = Math.Max(1, (int)(Vector2.Distance(mouse, _lastMouse) / Math.Max(1, _brushRadius / 2f)));
            for (int i = 1; i <= steps; i++) Paint(Vector2.Lerp(_lastMouse, mouse, (float)i / steps), element);
        }
        _lastMouse = mouse;
    }

    private void Paint(Vector2 centre, byte element)
    {
        // Loose material is scattered into free cells; walls and the eraser cover everything.
        bool isLoose = element is ElementId.Sand or ElementId.Water;
        int cx = (int)centre.X, cy = (int)centre.Y;
        for (int y = Math.Max(0, cy - _brushRadius); y <= Math.Min(_world.Height - 1, cy + _brushRadius); y++)
            for (int x = Math.Max(0, cx - _brushRadius); x <= Math.Min(_world.Width - 1, cx + _brushRadius); x++)
            {
                int dx = x - cx, dy = y - cy;
                if (dx * dx + dy * dy > _brushRadius * _brushRadius) continue;
                if (isLoose && (_random.Next(4) != 0 || !_world[x, y].IsEmpty)) continue;
                _world[x, y] = new Cell(element, _random.Next(4));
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
        _world.Render(_pixels, Palette.Colors);
        double sample = Stopwatch.GetElapsedTime(start).TotalMilliseconds / _ticksLastFrame;
        _msPerTick = _msPerTick == 0 ? sample : _msPerTick * 0.95 + sample * 0.05;
    }

    private void Draw()
    {
        if (_paused) _world.Render(_pixels, Palette.Colors);
        Raylib.UpdateTexture(_texture, _pixels);

        Raylib.BeginDrawing();
        Raylib.DrawTextureEx(_texture, Vector2.Zero, 0, _options.Scale, Color.White);
        Raylib.DrawCircleLinesV(Raylib.GetMousePosition(), Math.Max(1, _brushRadius * _options.Scale), Color.LightGray);

        Text($"{_world.Name} solver   {_msPerTick:F3} ms/tick   {_ticksLastFrame}/{_ticksPerFrame} ticks/frame   " +
             $"{Raylib.GetFPS()} fps   brush: {Brushes[_brush].Name}{(_paused ? "   PAUSED" : "")}", 0);
        if (_showHelp)
        {
            Text("1 sand  2 water  3 wall  4 / right mouse erase  wheel brush size", 1);
            Text("Tab solver  N next scenario  R restart  C clear  Space pause  . step  Up/Down speed  H hide help", 2);
        }
        Raylib.EndDrawing();
    }

    private static void Text(string text, int line)
    {
        const int size = 20;
        int y = 8 + line * (size + 6);
        Raylib.DrawRectangle(4, y - 3, Raylib.MeasureText(text, size) + 12, size + 6, new Color(0, 0, 0, 170));
        Raylib.DrawText(text, 10, y, size, Color.RayWhite);
    }

    public void Dispose()
    {
        _world.Dispose();
        Raylib.UnloadTexture(_texture);
        Raylib.CloseWindow();
    }
}
