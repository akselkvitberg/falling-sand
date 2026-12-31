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

    /// <summary>What the left mouse button does: places an element, or changes the temperature.</summary>
    private sealed record Brush(KeyboardKey Key, string KeyName, string Name, byte Element = ElementId.Empty, int HeatChange = 0);

    private static readonly Brush[] Brushes =
    [
        new(KeyboardKey.One, "1", "sand", ElementId.Sand),
        new(KeyboardKey.Two, "2", "water", ElementId.Water),
        new(KeyboardKey.Three, "3", "wall", ElementId.Wall),
        new(KeyboardKey.Four, "4", "stone", ElementId.Stone),
        new(KeyboardKey.Five, "5", "dust", ElementId.Dust),
        new(KeyboardKey.Six, "6", "wood", ElementId.Wood),
        new(KeyboardKey.Seven, "7", "oil", ElementId.Oil),
        new(KeyboardKey.Eight, "8", "lava", ElementId.Lava),
        new(KeyboardKey.Nine, "9", "ice", ElementId.Ice),
        new(KeyboardKey.Zero, "0", "steam", ElementId.Steam),
        new(KeyboardKey.F, "F", "fire", ElementId.Fire),
        new(KeyboardKey.Q, "Q", "heat", HeatChange: 25 * Heat.UnitsPerDegree),
        new(KeyboardKey.W, "W", "cool", HeatChange: -10 * Heat.UnitsPerDegree),
        new(KeyboardKey.E, "E", "eraser"),
    ];

    private static readonly string BrushHelp = string.Join("  ", Brushes.Select(b => $"{b.KeyName} {b.Name}"));

    private readonly Options _options;
    private readonly uint[] _pixels;
    private readonly Random _random = new();
    private readonly Views _views;
    private readonly Texture2D _texture;
    private ISimulation _world;
    private int _solver;
    private int _scenario;
    private int _brush;
    private View _view;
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
        _view = options.View;
        _views = new Views(options.Width, options.Height);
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
        if (Raylib.IsKeyPressed(KeyboardKey.V)) _view = (View)(((int)_view + 1) % Enum.GetValues<View>().Length);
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
            Brush brush = erase ? Brushes[^1] : Brushes[_brush];
            int steps = Math.Max(1, (int)(Vector2.Distance(mouse, _lastMouse) / Math.Max(1, _brushRadius / 2f)));
            for (int i = 1; i <= steps; i++) Paint(Vector2.Lerp(_lastMouse, mouse, (float)i / steps), brush);
        }
        _lastMouse = mouse;
    }

    private void Paint(Vector2 centre, Brush brush)
    {
        // Loose material goes into free cells only; solids and the eraser cover everything.
        // It is scattered, except when it is hot: thinly spread lava would freeze at once.
        Core.Material material = Materials.Get(brush.Element);
        bool isLoose = material.IsMovable, isScattered = isLoose && material.InitialHeat <= 0;
        int cx = (int)centre.X, cy = (int)centre.Y;
        for (int y = Math.Max(0, cy - _brushRadius); y <= Math.Min(_world.Height - 1, cy + _brushRadius); y++)
            for (int x = Math.Max(0, cx - _brushRadius); x <= Math.Min(_world.Width - 1, cx + _brushRadius); x++)
            {
                int dx = x - cx, dy = y - cy;
                if (dx * dx + dy * dy > _brushRadius * _brushRadius) continue;
                if (brush.HeatChange != 0)
                {
                    Cell cell = _world[x, y];
                    cell.Heat = (short)Math.Clamp(cell.Heat + brush.HeatChange, Heat.Min, Heat.Max);
                    _world[x, y] = cell;
                    continue;
                }
                if (isLoose && !_world[x, y].IsEmpty || isScattered && _random.Next(4) != 0) continue;
                _world[x, y] = Materials.NewCell(brush.Element, _random.Next(2));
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
        Raylib.DrawTextureEx(_texture, Vector2.Zero, 0, _options.Scale, Color.White);
        Raylib.DrawCircleLinesV(Raylib.GetMousePosition(), Math.Max(1, _brushRadius * _options.Scale), Color.LightGray);

        Text($"{_world.Name} solver   {_msPerTick:F3} ms/tick   {_ticksLastFrame}/{_ticksPerFrame} ticks/frame   " +
             $"{Raylib.GetFPS()} fps   brush: {Brushes[_brush].Name}{ViewText}{(_paused ? "   PAUSED" : "")}", 0);
        if (_showHelp)
        {
            Text(BrushHelp, 1);
            Text("Right mouse erase  Wheel brush size  V heat and air views  Tab solver  Up/Down speed", 2);
            Text("N next scenario  R restart  C clear  Space pause  . step  H hide help", 3);
        }
        Raylib.EndDrawing();
    }

    private string ViewText => _view == View.Elements ? "" : $"   view: {_view.ToString().ToLowerInvariant()}";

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
