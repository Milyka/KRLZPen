using System.Globalization;
using SkiaSharp;

namespace KRLZPen.Core.Models;

public sealed record NamedColor(string Name, SKColor Color)
{
    public string Hex => $"#{Color.Red:X2}{Color.Green:X2}{Color.Blue:X2}";
}

/// <summary>
/// Office-inspired 10x6 circular color matrix:
/// Row 0 = 10 vivid theme base colors; Rows 1..5 = 5 graduated light-to-dark tint/shade rows.
/// Also provides HSV/RGB/Hex conversion utilities for the inline More Colors spectrum picker.
/// </summary>
public static class ColorPaletteData
{
    public const int Columns = 10;
    public const int Rows = 6;

    public static readonly NamedColor DefaultColor = new("Crimson Red", new SKColor(0xFF, 0x3B, 0x5C));

    private static readonly NamedColor[] BaseRow =
    [
        new("White",      new SKColor(0xFF, 0xFF, 0xFF)),
        new("Black",      new SKColor(0x11, 0x12, 0x15)),
        new("Crimson",    new SKColor(0xFF, 0x3B, 0x5C)),
        new("Orange",     new SKColor(0xFF, 0x7A, 0x00)),
        new("Amber",      new SKColor(0xFF, 0xC4, 0x00)),
        new("Emerald",    new SKColor(0x10, 0xE5, 0x8B)),
        new("Cyan",       new SKColor(0x00, 0xD8, 0xFF)),
        new("Royal Blue", new SKColor(0x3B, 0x82, 0xF6)),
        new("Violet",     new SKColor(0x8B, 0x5C, 0xF6)),
        new("Magenta",    new SKColor(0xEC, 0x48, 0x99))
    ];

    public static readonly NamedColor[,] ThemeGrid = BuildGrid();

    private static NamedColor[,] BuildGrid()
    {
        var grid = new NamedColor[Rows, Columns];
        // Light-to-dark multipliers for color columns (Rows 1..5)
        // Positive = mix toward white (tint), Negative = mix toward black (shade)
        float[] colorSteps = [0.78f, 0.52f, 0.25f, -0.26f, -0.52f];
        // Special grayscale ramps for White (col 0) and Black (col 1)
        byte[] whiteRamp = [0xEB, 0xD1, 0xB4, 0x8F, 0x6B];
        byte[] blackRamp = [0x9E, 0x73, 0x52, 0x35, 0x1E];

        for (int c = 0; c < Columns; c++)
        {
            grid[0, c] = BaseRow[c];
            var baseCol = BaseRow[c].Color;

            for (int r = 1; r < Rows; r++)
            {
                if (c == 0)
                {
                    byte v = whiteRamp[r - 1];
                    grid[r, c] = new NamedColor($"Gray {r}", new SKColor(v, v, v));
                }
                else if (c == 1)
                {
                    byte v = blackRamp[r - 1];
                    grid[r, c] = new NamedColor($"Charcoal {r}", new SKColor(v, v, v));
                }
                else
                {
                    float factor = colorSteps[r - 1];
                    var shifted = factor >= 0
                        ? Blend(baseCol, SKColors.White, factor)
                        : Blend(baseCol, new SKColor(0x09, 0x0A, 0x0D), -factor);
                    string suffix = factor >= 0 ? $"Tint {r}" : $"Shade {r - 3}";
                    grid[r, c] = new NamedColor($"{BaseRow[c].Name} {suffix}", shifted);
                }
            }
        }

        return grid;
    }

    public static SKColor Blend(SKColor a, SKColor b, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        byte r = (byte)Math.Clamp(MathF.Round(a.Red + (b.Red - a.Red) * t), 0, 255);
        byte g = (byte)Math.Clamp(MathF.Round(a.Green + (b.Green - a.Green) * t), 0, 255);
        byte bl = (byte)Math.Clamp(MathF.Round(a.Blue + (b.Blue - a.Blue) * t), 0, 255);
        return new SKColor(r, g, bl);
    }

    public static SKColor FromHsv(float hDeg, float s, float v, byte alpha = 255)
    {
        float h = ((hDeg % 360f) + 360f) % 360f;
        s = Math.Clamp(s, 0f, 1f);
        v = Math.Clamp(v, 0f, 1f);

        float c = v * s;
        float x = c * (1f - MathF.Abs((h / 60f) % 2f - 1f));
        float m = v - c;

        float r1, g1, b1;
        if (h < 60f) { r1 = c; g1 = x; b1 = 0; }
        else if (h < 120f) { r1 = x; g1 = c; b1 = 0; }
        else if (h < 180f) { r1 = 0; g1 = c; b1 = x; }
        else if (h < 240f) { r1 = 0; g1 = x; b1 = c; }
        else if (h < 300f) { r1 = x; g1 = 0; b1 = c; }
        else { r1 = c; g1 = 0; b1 = x; }

        return new SKColor(
            (byte)Math.Clamp(MathF.Round((r1 + m) * 255f), 0, 255),
            (byte)Math.Clamp(MathF.Round((g1 + m) * 255f), 0, 255),
            (byte)Math.Clamp(MathF.Round((b1 + m) * 255f), 0, 255),
            alpha);
    }

    public static (float H, float S, float V) ToHsv(SKColor color)
    {
        float r = color.Red / 255f;
        float g = color.Green / 255f;
        float b = color.Blue / 255f;

        float max = MathF.Max(r, MathF.Max(g, b));
        float min = MathF.Min(r, MathF.Min(g, b));
        float delta = max - min;

        float h = 0f;
        if (delta > 1e-5f)
        {
            if (MathF.Abs(max - r) < 1e-5f)
                h = 60f * (((g - b) / delta) % 6f);
            else if (MathF.Abs(max - g) < 1e-5f)
                h = 60f * (((b - r) / delta) + 2f);
            else
                h = 60f * (((r - g) / delta) + 4f);
            if (h < 0f) h += 360f;
        }

        float s = max > 1e-5f ? delta / max : 0f;
        return (h, s, max);
    }

    public static bool TryParseHex(string input, out SKColor color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(input))
            return false;

        string clean = input.Trim();
        if (clean.StartsWith('#'))
            clean = clean[1..];

        if (clean.Length == 3)
        {
            clean = $"{clean[0]}{clean[0]}{clean[1]}{clean[1]}{clean[2]}{clean[2]}";
        }

        if (clean.Length != 6)
            return false;

        if (byte.TryParse(clean[0..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte r) &&
            byte.TryParse(clean[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte g) &&
            byte.TryParse(clean[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
        {
            color = new SKColor(r, g, b);
            return true;
        }

        return false;
    }

    public static string ToHex(SKColor color) => $"#{color.Red:X2}{color.Green:X2}{color.Blue:X2}";
}
