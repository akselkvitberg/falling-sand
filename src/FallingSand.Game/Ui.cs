using System.Numerics;
using Raylib_cs;

namespace FallingSand.Game;

/// <summary>
/// A few widgets in immediate mode: each call draws a widget and returns whether it was clicked in this frame.
/// </summary>
public sealed class Ui : IDisposable
{
    private const int FontSize = 17;

    /// <summary>The first one that exists is used: Windows, Debian and Ubuntu, Fedora, Arch.</summary>
    private static readonly string[] FontFiles =
    [
        @"C:\Windows\Fonts\segoeui.ttf",
        "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf",
        "/usr/share/fonts/dejavu-sans-fonts/DejaVuSans.ttf",
        "/usr/share/fonts/TTF/DejaVuSans.ttf",
    ];

    private static readonly Color Face = new(46, 50, 60, 255), HoverFace = new(62, 68, 82, 255);
    private static readonly Color SelectedFace = new(48, 98, 160, 255), OtherFace = new(150, 62, 58, 255);
    private static readonly Color TextColor = new(226, 230, 236, 255), DimColor = new(140, 148, 160, 255);

    /// <summary>Latin letters and signs, among them the degree sign.</summary>
    private static readonly int[] Characters = [.. Enumerable.Range(32, 95), .. Enumerable.Range(160, 96)];

    private readonly bool _ownsFont;
    private readonly Font _font;

    public Ui()
    {
        string? file = FontFiles.FirstOrDefault(File.Exists);
        _ownsFont = file is not null;
        _font = file is not null ? Raylib.LoadFontEx(file, FontSize, Characters, Characters.Length) : Raylib.GetFontDefault();
    }

    /// <summary>While set, widgets ignore the mouse. Used for everything behind an open list.</summary>
    public bool IsBlocked { get; set; }

    /// <summary>Explanation of the widget under the mouse, or empty.</summary>
    public string Hint { get; private set; } = "";

    public void BeginFrame() => Hint = "";

    public bool Button(Rectangle area, string text, string hint = "", bool selected = false, uint? swatch = null, string key = "")
    {
        bool hovered = !IsBlocked && Raylib.CheckCollisionPointRec(Raylib.GetMousePosition(), area);
        if (hovered && hint != "") Hint = hint;
        Raylib.DrawRectangleRec(area, selected ? SelectedFace : hovered ? HoverFace : Face);

        float textY = area.Y + (area.Height - FontSize) / 2;
        Label(area, text, swatch);
        if (key != "") Draw(key, area.X + area.Width - 7 - Measure(key), textY, DimColor);
        return hovered && Raylib.IsMouseButtonPressed(MouseButton.Left);
    }

    private void Label(Rectangle area, string text, uint? swatch)
    {
        float textX = area.X + 8;
        if (swatch is { } color)
        {
            float size = area.Height - 10;
            Raylib.DrawRectangleRec(new Rectangle(area.X + 5, area.Y + 5, size, size), FromRgba(color));
            textX = area.X + size + 12;
        }
        Draw(text, textX, area.Y + (area.Height - FontSize) / 2, TextColor);
    }

    /// <summary>
    /// Something in the menu that either mouse button can pick up. Blue marks what is on the left button, and red what is on
    /// the right one. Returns the button it was clicked with, or null.
    /// </summary>
    public MouseButton? Item(Rectangle area, string text, string hint, bool isLeft, bool isRight, uint swatch)
    {
        bool left = Button(area, text, hint, isLeft, swatch);
        if (isRight) Raylib.DrawRectangleRec(isLeft ? new Rectangle(area.X + area.Width - 6, area.Y, 6, area.Height) : area, OtherFace);
        if (isRight && !isLeft) Label(area, text, swatch);
        if (left) return MouseButton.Left;
        bool hovered = !IsBlocked && Raylib.CheckCollisionPointRec(Raylib.GetMousePosition(), area);
        return hovered && Raylib.IsMouseButtonPressed(MouseButton.Right) ? MouseButton.Right : null;
    }

    /// <summary>Buttons side by side, one of them selected. Returns the clicked index, or -1.</summary>
    public int Choice(Rectangle area, IReadOnlyList<string> options, int selected, string hint)
    {
        const float gap = 4;
        float width = (area.Width - gap * (options.Count - 1)) / options.Count;
        int clicked = -1;
        for (int i = 0; i < options.Count; i++)
            if (Button(new Rectangle(area.X + i * (width + gap), area.Y, width, area.Height), options[i], hint, i == selected))
                clicked = i;
        return clicked;
    }

    /// <summary>Marks a button that opens a list.</summary>
    public void DownArrow(Rectangle button)
    {
        float x = button.X + button.Width - 14, y = button.Y + button.Height / 2;
        Raylib.DrawTriangle(new Vector2(x - 5, y - 3), new Vector2(x, y + 4), new Vector2(x + 5, y - 3), DimColor);
    }

    public void Heading(float x, float y, string text) => Draw(text, x, y, DimColor);

    /// <summary>Text on a dark background, readable on top of the world.</summary>
    public void Overlay(float x, float y, string text)
    {
        Raylib.DrawRectangleRec(new Rectangle(x, y, Measure(text) + 16, FontSize + 8), new Color(0, 0, 0, 170));
        Draw(text, x + 8, y + 4, TextColor);
    }

    private void Draw(string text, float x, float y, Color color) =>
        Raylib.DrawTextEx(_font, text, new Vector2(MathF.Round(x), MathF.Round(y)), FontSize, 0, color);

    private float Measure(string text) => Raylib.MeasureTextEx(_font, text, FontSize, 0).X;

    private static Color FromRgba(uint rgba) => new((byte)rgba, (byte)(rgba >> 8), (byte)(rgba >> 16), (byte)255);

    public void Dispose()
    {
        if (_ownsFont) Raylib.UnloadFont(_font);
    }
}
