using System.Buffers.Binary;
using System.IO.Compression;

namespace FallingSand.Core;

/// <summary>A copy of a world at one moment. Moving air is not part of it.</summary>
public sealed record SavedWorld(int Width, int Height, Cell[] Cells)
{
    public static SavedWorld Of(ISimulation world)
    {
        var cells = new Cell[world.Width * world.Height];
        world.Save(cells);
        return new SavedWorld(world.Width, world.Height, cells);
    }
}

/// <summary>
/// Worlds on disk: "FSW1", width and height as 32-bit numbers, and then compressed: all elements, all Vx, all Vy,
/// all flags (1 for shade, 2 for settled), all low bytes of heat and all high bytes. Like next to like compresses best.
/// </summary>
public static class WorldFile
{
    public const string Extension = "sand";

    /// <summary>Solvers need sizes that are multiples of this.</summary>
    public const int SizeStep = 64;

    public const int MaxSize = 8192;
    private const int HeaderSize = 12, BytesPerCell = 6;
    private static ReadOnlySpan<byte> Signature => "FSW1"u8;

    /// <summary>Writes to a temporary file first, so that a failure never ruins an older file.</summary>
    public static void Save(string path, SavedWorld world)
    {
        string temporary = path + ".tmp";
        try
        {
            using (FileStream file = File.Create(temporary)) Write(file, world);
            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }

    /// <exception cref="InvalidDataException">The file is not a world, or is damaged.</exception>
    public static SavedWorld Open(string path)
    {
        using FileStream file = File.OpenRead(path);
        return Read(file);
    }

    public static void Write(Stream stream, SavedWorld world)
    {
        if (!IsValidSize(world.Width) || !IsValidSize(world.Height))
            throw new InvalidDataException($"Only worlds of up to {MaxSize}x{MaxSize} can be saved.");

        Span<byte> header = stackalloc byte[HeaderSize];
        Signature.CopyTo(header);
        BinaryPrimitives.WriteInt32LittleEndian(header[4..], world.Width);
        BinaryPrimitives.WriteInt32LittleEndian(header[8..], world.Height);
        stream.Write(header);

        int count = world.Cells.Length;
        var bytes = new byte[count * BytesPerCell];
        for (int i = 0; i < count; i++)
        {
            Cell cell = world.Cells[i];
            bytes[i] = cell.Element;
            bytes[count + i] = (byte)cell.Vx;
            bytes[2 * count + i] = (byte)cell.Vy;
            bytes[3 * count + i] = (byte)(cell.Shade | (cell.Settled ? 2 : 0));
            bytes[4 * count + i] = (byte)cell.Heat;
            bytes[5 * count + i] = (byte)(cell.Heat >> 8);
        }
        using var compressed = new ZLibStream(stream, CompressionLevel.Fastest, leaveOpen: true);
        compressed.Write(bytes);
    }

    public static SavedWorld Read(Stream stream)
    {
        try
        {
            Span<byte> header = stackalloc byte[HeaderSize];
            stream.ReadExactly(header);
            if (!header.StartsWith(Signature)) throw new InvalidDataException("This is not a falling sand world.");
            int width = BinaryPrimitives.ReadInt32LittleEndian(header[4..]), height = BinaryPrimitives.ReadInt32LittleEndian(header[8..]);
            if (!IsValidSize(width) || !IsValidSize(height)) throw new InvalidDataException("The world has a size that is not possible.");

            int count = width * height;
            var bytes = new byte[count * BytesPerCell];
            using var compressed = new ZLibStream(stream, CompressionMode.Decompress, leaveOpen: true);
            compressed.ReadExactly(bytes);

            var cells = new Cell[count];
            for (int i = 0; i < count; i++)
            {
                byte element = bytes[i], flags = bytes[3 * count + i];
                var cell = new Cell(element, flags & 1, (short)(bytes[4 * count + i] | bytes[5 * count + i] << 8))
                {
                    Vx = (sbyte)bytes[count + i],
                    Vy = (sbyte)bytes[2 * count + i],
                    Settled = (flags & 2) != 0,
                };
                // The solvers trust their input, so nothing impossible may get through.
                bool isClone = element == ElementId.Clone;
                if (!Materials.Exists(element) || flags > 3 || !isClone && Math.Abs((int)cell.Vx) > Cell.MaxSpeed || Math.Abs((int)cell.Vy) > Cell.MaxSpeed
                    || cell.Heat is < Heat.Min or > Heat.Max || cell.Settled && (cell.Vx | cell.Vy) != 0
                    || isClone && (cell.Vx is < -16 or > 15 || cell.Vy != 0 || cell.Settled || Clone.SourceOf(cell) is var source and not 0 && !(Materials.Exists(source) && Clone.CanCopy(source)))
                    || cell.Vx < 0 && !isClone && Materials.Get(element).Kind == Kind.Solid)
                    throw new InvalidDataException("The world is damaged.");
                cells[i] = cell;
            }
            return new SavedWorld(width, height, cells);
        }
        catch (EndOfStreamException)
        {
            throw new InvalidDataException("The world is damaged: the file ends too early.");
        }
    }

    private static bool IsValidSize(int size) => size is > 0 and <= MaxSize && size % SizeStep == 0;
}
