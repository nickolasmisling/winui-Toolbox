using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Toolbox.Extension.DevTools.Core;

/// <summary>
/// Represents an RGBA color value in 8-bit channels.
/// </summary>
public readonly record struct RgbaColor(byte A, byte R, byte G, byte B)
{
    public static RgbaColor FromRgb(byte r, byte g, byte b) => new(255, r, g, b);

    public string ToHexRgb() => $"#{R:X2}{G:X2}{B:X2}";

    public string ToHexArgb() => $"#{A:X2}{R:X2}{G:X2}{B:X2}";

    public string ToRgbString() =>
        A == 255
            ? $"rgb({R}, {G}, {B})"
            : string.Create(CultureInfo.InvariantCulture, $"rgba({R}, {G}, {B}, {A / 255.0:0.##})");

    public HslColor ToHsl() => ColorContrastService.RgbToHsl(this);

    public string ToHslString()
    {
        HslColor hsl = ToHsl();
        return string.Create(CultureInfo.InvariantCulture, $"hsl({hsl.H:0.#}, {hsl.S:0.#}%, {hsl.L:0.#}%)");
    }
}

/// <summary>
/// HSL color representation: Hue [0, 360), Saturation [0, 100], Lightness [0, 100].
/// </summary>
public readonly record struct HslColor(double H, double S, double L);

/// <summary>
/// WCAG 2.1 contrast ratio and AA/AAA compliance breakdown.
/// </summary>
public sealed record WcagContrastResult
{
    public required RgbaColor Foreground { get; init; }
    public required RgbaColor Background { get; init; }
    public required double ForegroundLuminance { get; init; }
    public required double BackgroundLuminance { get; init; }
    public required double ContrastRatio { get; init; }
    public required bool PassAaNormal { get; init; }
    public required bool PassAaLarge { get; init; }
    public required bool PassAaaNormal { get; init; }
    public required bool PassAaaLarge { get; init; }
    public required string RatingLabel { get; init; }

    public string RatioFormatted => string.Create(CultureInfo.InvariantCulture, $"{ContrastRatio:0.00}:1");
}

/// <summary>
/// Preset color pair for rapid WCAG contrast exploration.
/// </summary>
public sealed record ColorPresetPair(string Name, string ForegroundHex, string BackgroundHex);

/// <summary>
/// Pure-C# color parser, HEX/RGB/HSL converter, and WCAG 2.1 relative luminance &amp; contrast analyzer.
/// </summary>
public static partial class ColorContrastService
{
    public const double WcagAaNormalThreshold = 4.5;
    public const double WcagAaLargeThreshold = 3.0;
    public const double WcagAaaNormalThreshold = 7.0;
    public const double WcagAaaLargeThreshold = 4.5;

    public static IReadOnlyList<ColorPresetPair> PresetPairs { get; } =
    [
        new ColorPresetPair("Fluent Dark", "#FFFFFF", "#1E1E1E"),
        new ColorPresetPair("Fluent Light", "#181818", "#F9F9F9"),
        new ColorPresetPair("WinUI Accent on Dark", "#4CC2FF", "#202020"),
        new ColorPresetPair("WinUI Accent on Light", "#0067C0", "#FFFFFF"),
        new ColorPresetPair("Warning Contrast Check", "#FCE100", "#FFFFFF"),
        new ColorPresetPair("High Contrast Amber", "#FFD700", "#0D1117")
    ];

    /// <summary>
    /// Parses a color from HEX (<c>#RGB</c>, <c>#RRGGBB</c>, <c>#AARRGGBB</c>),
    /// RGB (<c>rgb(r, g, b)</c>, <c>rgba(r, g, b, a)</c>, <c>r, g, b</c>), or HSL (<c>hsl(h, s%, l%)</c>).
    /// </summary>
    public static bool TryParseColor(string? input, out RgbaColor color, out string? error)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(input))
        {
            error = "Color input is empty.";
            return false;
        }

        string trimmed = input.Trim();

        if (TryParseHex(trimmed, out color))
        {
            error = null;
            return true;
        }

        if (TryParseRgb(trimmed, out color))
        {
            error = null;
            return true;
        }

        if (TryParseHsl(trimmed, out color))
        {
            error = null;
            return true;
        }

        error = $"Unrecognized color format '{trimmed}'. Supported: #RGB, #RRGGBB, #AARRGGBB, rgb(r,g,b), hsl(h,s%,l%).";
        return false;
    }

    public static RgbaColor ParseColor(string input)
    {
        if (!TryParseColor(input, out RgbaColor color, out string? error))
        {
            throw new FormatException(error ?? "Invalid color string.");
        }

        return color;
    }

    /// <summary>
    /// Computes WCAG 2.1 relative luminance in range [0.0, 1.0].
    /// </summary>
    public static double ComputeRelativeLuminance(RgbaColor color)
    {
        double r = LinearizeChannel(color.R / 255.0);
        double g = LinearizeChannel(color.G / 255.0);
        double b = LinearizeChannel(color.B / 255.0);
        return (0.2126 * r) + (0.7152 * g) + (0.0722 * b);
    }

    /// <summary>
    /// Alpha-composites <paramref name="foreground"/> over an opaque <paramref name="background"/>.
    /// </summary>
    public static RgbaColor AlphaCompositeOver(RgbaColor foreground, RgbaColor background)
    {
        if (foreground.A == 255)
        {
            return foreground;
        }

        double alpha = foreground.A / 255.0;
        double inv = 1.0 - alpha;

        byte r = (byte)Math.Clamp(Math.Round((foreground.R * alpha) + (background.R * inv)), 0, 255);
        byte g = (byte)Math.Clamp(Math.Round((foreground.G * alpha) + (background.G * inv)), 0, 255);
        byte b = (byte)Math.Clamp(Math.Round((foreground.B * alpha) + (background.B * inv)), 0, 255);
        return new RgbaColor(255, r, g, b);
    }

    /// <summary>
    /// Computes the WCAG 2.1 contrast ratio and AA/AAA compliance badges between foreground and background.
    /// </summary>
    public static WcagContrastResult EvaluateContrast(RgbaColor foreground, RgbaColor background)
    {
        RgbaColor effectiveFg = AlphaCompositeOver(foreground, background);
        double lFg = ComputeRelativeLuminance(effectiveFg);
        double lBg = ComputeRelativeLuminance(background);

        double lighter = Math.Max(lFg, lBg);
        double darker = Math.Min(lFg, lBg);
        double ratio = (lighter + 0.05) / (darker + 0.05);

        bool aaNormal = ratio >= WcagAaNormalThreshold;
        bool aaLarge = ratio >= WcagAaLargeThreshold;
        bool aaaNormal = ratio >= WcagAaaNormalThreshold;
        bool aaaLarge = ratio >= WcagAaaLargeThreshold;

        string rating = aaaNormal
            ? "AAA"
            : aaNormal
                ? "AA"
                : aaLarge
                    ? "AA Large"
                    : "Fail";

        return new WcagContrastResult
        {
            Foreground = foreground,
            Background = background,
            ForegroundLuminance = lFg,
            BackgroundLuminance = lBg,
            ContrastRatio = ratio,
            PassAaNormal = aaNormal,
            PassAaLarge = aaLarge,
            PassAaaNormal = aaaNormal,
            PassAaaLarge = aaaLarge,
            RatingLabel = rating
        };
    }

    public static HslColor RgbToHsl(RgbaColor color)
    {
        double r = color.R / 255.0;
        double g = color.G / 255.0;
        double b = color.B / 255.0;

        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double delta = max - min;
        double l = (max + min) / 2.0;

        double h = 0.0;
        double s = 0.0;

        if (delta > 1e-9)
        {
            s = l > 0.5 ? delta / (2.0 - max - min) : delta / (max + min);

            if (Math.Abs(max - r) < 1e-9)
            {
                h = ((g - b) / delta) + (g < b ? 6.0 : 0.0);
            }
            else if (Math.Abs(max - g) < 1e-9)
            {
                h = ((b - r) / delta) + 2.0;
            }
            else
            {
                h = ((r - g) / delta) + 4.0;
            }

            h *= 60.0;
        }

        h = ((h % 360.0) + 360.0) % 360.0;
        return new HslColor(
            Math.Round(h, 1),
            Math.Round(s * 100.0, 1),
            Math.Round(l * 100.0, 1));
    }

    public static RgbaColor HslToRgb(double h, double sPercent, double lPercent, byte alpha = 255)
    {
        double hue = ((h % 360.0) + 360.0) % 360.0;
        double s = Math.Clamp(sPercent, 0.0, 100.0) / 100.0;
        double l = Math.Clamp(lPercent, 0.0, 100.0) / 100.0;

        double c = (1.0 - Math.Abs((2.0 * l) - 1.0)) * s;
        double x = c * (1.0 - Math.Abs(((hue / 60.0) % 2.0) - 1.0));
        double m = l - (c / 2.0);

        (double r1, double g1, double b1) = hue switch
        {
            < 60.0 => (c, x, 0.0),
            < 120.0 => (x, c, 0.0),
            < 180.0 => (0.0, c, x),
            < 240.0 => (0.0, x, c),
            < 300.0 => (x, 0.0, c),
            _ => (c, 0.0, x)
        };

        byte r = (byte)Math.Clamp(Math.Round((r1 + m) * 255.0), 0, 255);
        byte g = (byte)Math.Clamp(Math.Round((g1 + m) * 255.0), 0, 255);
        byte b = (byte)Math.Clamp(Math.Round((b1 + m) * 255.0), 0, 255);
        return new RgbaColor(alpha, r, g, b);
    }

    private static double LinearizeChannel(double srgb)
    {
        return srgb <= 0.04045
            ? srgb / 12.92
            : Math.Pow((srgb + 0.055) / 1.055, 2.4);
    }

    private static bool TryParseHex(string input, out RgbaColor color)
    {
        color = default;
        string hex = input.StartsWith('#') ? input[1..] : input;

        if (hex.Length is not (3 or 6 or 8))
        {
            return false;
        }

        foreach (char c in hex)
        {
            if (!Uri.IsHexDigit(c))
            {
                return false;
            }
        }

        if (hex.Length == 3)
        {
            byte r = (byte)(ParseHexNibble(hex[0]) * 17);
            byte g = (byte)(ParseHexNibble(hex[1]) * 17);
            byte b = (byte)(ParseHexNibble(hex[2]) * 17);
            color = new RgbaColor(255, r, g, b);
            return true;
        }

        if (hex.Length == 6)
        {
            byte r = byte.Parse(hex.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            byte g = byte.Parse(hex.AsSpan(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            byte b = byte.Parse(hex.AsSpan(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            color = new RgbaColor(255, r, g, b);
            return true;
        }

        // #AARRGGBB (WinUI / XAML convention)
        byte a = byte.Parse(hex.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        byte r8 = byte.Parse(hex.AsSpan(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        byte g8 = byte.Parse(hex.AsSpan(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        byte b8 = byte.Parse(hex.AsSpan(6, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        color = new RgbaColor(a, r8, g8, b8);
        return true;
    }

    private static bool TryParseRgb(string input, out RgbaColor color)
    {
        color = default;
        Match m = RgbRegex().Match(input);
        if (!m.Success)
        {
            return false;
        }

        if (!int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int r) ||
            !int.TryParse(m.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int g) ||
            !int.TryParse(m.Groups[3].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int b) ||
            r is < 0 or > 255 || g is < 0 or > 255 || b is < 0 or > 255)
        {
            return false;
        }

        byte a = 255;
        if (m.Groups[4].Success)
        {
            if (!double.TryParse(m.Groups[4].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double alphaVal) ||
                alphaVal < 0.0)
            {
                return false;
            }

            a = alphaVal <= 1.0
                ? (byte)Math.Clamp(Math.Round(alphaVal * 255.0), 0, 255)
                : (byte)Math.Clamp(Math.Round(alphaVal), 0, 255);
        }

        color = new RgbaColor(a, (byte)r, (byte)g, (byte)b);
        return true;
    }

    private static bool TryParseHsl(string input, out RgbaColor color)
    {
        color = default;
        Match m = HslRegex().Match(input);
        if (!m.Success)
        {
            return false;
        }

        if (!double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double h) ||
            !double.TryParse(m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double s) ||
            !double.TryParse(m.Groups[3].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double l) ||
            s is < 0 or > 100 || l is < 0 or > 100)
        {
            return false;
        }

        color = HslToRgb(h, s, l);
        return true;
    }

    private static int ParseHexNibble(char c) => c switch
    {
        >= '0' and <= '9' => c - '0',
        >= 'a' and <= 'f' => (c - 'a') + 10,
        >= 'A' and <= 'F' => (c - 'A') + 10,
        _ => 0
    };

    [GeneratedRegex(@"^(?:rgba?\s*\(\s*)?(\d{1,3})\s*,\s*(\d{1,3})\s*,\s*(\d{1,3})(?:\s*,\s*([0-9]*\.?[0-9]+))?\s*\)?$", RegexOptions.IgnoreCase)]
    private static partial Regex RgbRegex();

    [GeneratedRegex(@"^hsl\s*\(\s*(-?\d+(?:\.\d+)?)\s*(?:deg|°)?\s*,\s*(\d+(?:\.\d+)?)\s*%?\s*,\s*(\d+(?:\.\d+)?)\s*%?\s*\)$", RegexOptions.IgnoreCase)]
    private static partial Regex HslRegex();
}
