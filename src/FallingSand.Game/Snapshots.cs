using FallingSand.Core;
using Raylib_cs;

namespace FallingSand.Game;

/// <summary>Renders a scenario to PNG files without opening a window.</summary>
public static class Snapshots
{
    public static unsafe void Write(ISimulation world, View view, string scenario, string folder, IEnumerable<int> ticks)
    {
        Directory.CreateDirectory(folder);
        var pixels = new uint[world.Width * world.Height];
        var views = new Views(world.Width, world.Height);
        foreach (int tick in ticks)
        {
            world.Step((int)(tick - world.Tick));
            views.Render(world, view, pixels);
            fixed (uint* data = pixels)
            {
                var image = new Image
                {
                    Data = data, Width = world.Width, Height = world.Height,
                    Mipmaps = 1, Format = PixelFormat.UncompressedR8G8B8A8,
                };
                Raylib.ExportImage(image, Path.Combine(folder, $"{scenario}-{tick:D5}.png"));
            }
        }
    }
}
