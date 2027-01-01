using System.Globalization;

namespace FallingSand.Game;

/// <summary>Command line settings.</summary>
public sealed record Options
{
    public string Solver { get; init; } = "cpu";
    public string Scenario { get; init; } = "hourglass";
    public int Width { get; init; } = 640;
    public int Height { get; init; } = 384;
    public int Scale { get; init; } = 2;
    public int TicksPerFrame { get; init; } = 4;
    public View View { get; init; }

    /// <summary>A saved world to open instead of a scenario.</summary>
    public string? WorldPath { get; init; }

    /// <summary>If set, writes PNG files to this folder instead of opening a window.</summary>
    public string? SnapshotFolder { get; init; }

    public static readonly string Help = $"""
        Falling sand

          --solver {string.Join("|", Solvers.Names)}     (default cpu)
          --scenario {string.Join("|", ScenarioHints.Names)}
          --world <file>                a saved world, instead of a scenario
          --size 640x384                both multiples of 64
          --scale 2                     screen pixels per cell
          --ticks 4                     simulation ticks per frame
          --view elements|heat|wind|pressure
          --snapshots <folder>          write PNG files and exit
        """;

    public static Options Parse(string[] args)
    {
        var options = new Options();
        if (args.Length % 2 != 0) throw new ArgumentException("Every option needs a value.");
        for (int i = 0; i < args.Length; i += 2)
        {
            string value = args[i + 1];
            options = args[i] switch
            {
                "--solver" => options with { Solver = value },
                "--scenario" => options with { Scenario = value },
                "--size" when value.Split('x') is [var w, var h] => options with { Width = Number(w), Height = Number(h) },
                "--scale" => options with { Scale = Number(value) },
                "--ticks" => options with { TicksPerFrame = Number(value) },
                "--view" when Enum.TryParse(value, ignoreCase: true, out View view) => options with { View = view },
                "--world" => options with { WorldPath = Path.GetFullPath(value) },
                "--snapshots" => options with { SnapshotFolder = value },
                _ => throw new ArgumentException($"Unknown option: {args[i]} {value}"),
            };
        }
        if (options.Width % 64 != 0 || options.Height % 64 != 0)
            throw new ArgumentException("Width and height must be multiples of 64.");
        return options;
    }

    private static int Number(string text) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int number) && number > 0
            ? number
            : throw new ArgumentException($"'{text}' is not a positive whole number.");
}
