using System;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Toolbox.Extension.GitWorkbench.UI;

/// <summary>
/// Pure-C# WinUI 3 theme resource lookups and semantic Git styling helpers (zero XAML/XBF).
/// Strictly searches <c>ThemeDictionaries[themeKey]</c> across <c>Application.Current.Resources</c>
/// and merged dictionaries, and never falls back to mismatched startup-theme flat resources.
/// </summary>
internal static class GitThemeHelper
{
    public static readonly FontFamily MonospaceFont = new("Cascadia Mono, Cascadia Code, Consolas, Courier New");
    public static readonly FontFamily SymbolFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    public static bool IsLightTheme(FrameworkElement? host) =>
        host?.ActualTheme switch
        {
            ElementTheme.Light => true,
            ElementTheme.Dark => false,
            _ => Application.Current?.RequestedTheme == ApplicationTheme.Light
        };

    public static Brush GetBrush(FrameworkElement? host, string resourceKey, Color darkFallback, Color lightFallback)
    {
        bool isLight = IsLightTheme(host);

        try
        {
            ResourceDictionary? appResources = Application.Current?.Resources;
            if (appResources is not null)
            {
                string themeKey = isLight ? "Light" : "Dark";
                if (TryFindThemedBrush(appResources, themeKey, resourceKey, out Brush? themedBrush) &&
                    themedBrush is not null)
                {
                    return themedBrush;
                }

                // Never fall back to flat Application.Resources when host theme differs from startup RequestedTheme.
                bool appMatchesHostTheme = isLight == (Application.Current?.RequestedTheme == ApplicationTheme.Light);
                if (appMatchesHostTheme &&
                    appResources.TryGetValue(resourceKey, out object? value) &&
                    TryConvertToBrush(value, out Brush? flatBrush) &&
                    flatBrush is not null)
                {
                    return flatBrush;
                }
            }
        }
        catch
        {
            // Fall through to deterministic theme fallback.
        }

        return new SolidColorBrush(isLight ? lightFallback : darkFallback);
    }

    private static bool TryFindThemedBrush(
        ResourceDictionary dictionary,
        string themeKey,
        string resourceKey,
        out Brush? brush)
    {
        if (dictionary.ThemeDictionaries is not null &&
            dictionary.ThemeDictionaries.TryGetValue(themeKey, out object? themeDictObj) &&
            themeDictObj is ResourceDictionary themeDict &&
            themeDict.TryGetValue(resourceKey, out object? themedVal) &&
            TryConvertToBrush(themedVal, out brush))
        {
            return true;
        }

        if (dictionary.MergedDictionaries is not null)
        {
            for (int i = dictionary.MergedDictionaries.Count - 1; i >= 0; i--)
            {
                if (TryFindThemedBrush(dictionary.MergedDictionaries[i], themeKey, resourceKey, out brush))
                {
                    return true;
                }
            }
        }

        brush = null;
        return false;
    }

    private static bool TryConvertToBrush(object? value, out Brush? brush)
    {
        if (value is Brush existingBrush)
        {
            brush = existingBrush;
            return true;
        }

        if (value is Color color)
        {
            brush = new SolidColorBrush(color);
            return true;
        }

        brush = null;
        return false;
    }

    public static Style? TryGetStyle(string resourceKey)
    {
        try
        {
            if (Application.Current?.Resources is { } resources &&
                resources.TryGetValue(resourceKey, out object? value) &&
                value is Style style)
            {
                return style;
            }
        }
        catch
        {
            // Ignore style lookup failures.
        }

        return null;
    }

    // --- Core Surface & Text Brushes ---

    public static Brush CardBackground(FrameworkElement? host) =>
        GetBrush(host, "CardBackgroundFillColorDefaultBrush", Color.FromArgb(255, 34, 36, 40), Color.FromArgb(255, 250, 250, 252));

    public static Brush LayerBackground(FrameworkElement? host) =>
        GetBrush(host, "LayerFillColorDefaultBrush", Color.FromArgb(255, 26, 28, 32), Color.FromArgb(255, 243, 244, 246));

    public static Brush SubtleSurface(FrameworkElement? host) =>
        GetBrush(host, "SubtleFillColorSecondaryBrush", Color.FromArgb(255, 44, 47, 54), Color.FromArgb(255, 234, 236, 240));

    public static Brush SelectedSurface(FrameworkElement? host) =>
        IsLightTheme(host)
            ? new SolidColorBrush(Color.FromArgb(36, 0, 103, 192))
            : new SolidColorBrush(Color.FromArgb(52, 76, 194, 255));

    public static Brush CardBorder(FrameworkElement? host) =>
        GetBrush(host, "CardStrokeColorDefaultBrush", Color.FromArgb(255, 58, 62, 70), Color.FromArgb(255, 214, 218, 224));

    public static Brush DividerBrush(FrameworkElement? host) =>
        GetBrush(host, "DividerStrokeColorDefaultBrush", Color.FromArgb(255, 50, 54, 62), Color.FromArgb(255, 222, 226, 232));

    public static Brush PrimaryText(FrameworkElement? host) =>
        GetBrush(host, "TextFillColorPrimaryBrush", Colors.White, Color.FromArgb(255, 24, 24, 28));

    public static Brush SecondaryText(FrameworkElement? host) =>
        GetBrush(host, "TextFillColorSecondaryBrush", Color.FromArgb(255, 178, 184, 194), Color.FromArgb(255, 92, 98, 108));

    public static Brush AccentBrush(FrameworkElement? host) =>
        GetBrush(host, "AccentFillColorDefaultBrush", Color.FromArgb(255, 76, 194, 255), Color.FromArgb(255, 0, 103, 192));

    public static Brush AccentText(FrameworkElement? host) =>
        GetBrush(host, "AccentTextFillColorPrimaryBrush", Color.FromArgb(255, 118, 209, 255), Color.FromArgb(255, 0, 95, 184));

    public static Brush SuccessBrush(FrameworkElement? host) =>
        GetBrush(host, "SystemFillColorSuccessBrush", Color.FromArgb(255, 108, 203, 95), Color.FromArgb(255, 15, 123, 15));

    public static Brush ErrorBrush(FrameworkElement? host) =>
        GetBrush(host, "SystemFillColorCriticalBrush", Color.FromArgb(255, 255, 130, 138), Color.FromArgb(255, 196, 43, 28));

    public static Brush WarningBrush(FrameworkElement? host) =>
        GetBrush(host, "SystemFillColorCautionBrush", Color.FromArgb(255, 252, 212, 64), Color.FromArgb(255, 157, 93, 0));

    // --- Diff Viewer Palette (Theme-Adaptive Dark & Light Fluent) ---

    public static Brush DiffSurfaceBackground(FrameworkElement? host) =>
        new SolidColorBrush(IsLightTheme(host)
            ? Color.FromArgb(255, 252, 253, 255)
            : Color.FromArgb(255, 21, 24, 29));

    public static Brush DiffAddedBackground(FrameworkElement? host) =>
        new SolidColorBrush(IsLightTheme(host)
            ? Color.FromArgb(255, 224, 247, 229)
            : Color.FromArgb(56, 46, 160, 67));

    public static Brush DiffAddedForeground(FrameworkElement? host) =>
        new SolidColorBrush(IsLightTheme(host)
            ? Color.FromArgb(255, 17, 99, 41)
            : Color.FromArgb(255, 166, 243, 178));

    public static Brush DiffRemovedBackground(FrameworkElement? host) =>
        new SolidColorBrush(IsLightTheme(host)
            ? Color.FromArgb(255, 255, 232, 230)
            : Color.FromArgb(60, 248, 81, 73));

    public static Brush DiffRemovedForeground(FrameworkElement? host) =>
        new SolidColorBrush(IsLightTheme(host)
            ? Color.FromArgb(255, 164, 14, 38)
            : Color.FromArgb(255, 255, 180, 176));

    public static Brush DiffHunkBackground(FrameworkElement? host) =>
        new SolidColorBrush(IsLightTheme(host)
            ? Color.FromArgb(255, 222, 240, 255)
            : Color.FromArgb(56, 56, 139, 253));

    public static Brush DiffHunkForeground(FrameworkElement? host) =>
        new SolidColorBrush(IsLightTheme(host)
            ? Color.FromArgb(255, 9, 88, 184)
            : Color.FromArgb(255, 121, 192, 255));

    public static Brush DiffHeaderBackground(FrameworkElement? host) =>
        new SolidColorBrush(IsLightTheme(host)
            ? Color.FromArgb(255, 238, 241, 246)
            : Color.FromArgb(44, 139, 148, 158));

    public static Brush DiffHeaderForeground(FrameworkElement? host) =>
        new SolidColorBrush(IsLightTheme(host)
            ? Color.FromArgb(255, 76, 84, 96)
            : Color.FromArgb(255, 172, 182, 194));

    public static Brush DiffGutterForeground(FrameworkElement? host) =>
        new SolidColorBrush(IsLightTheme(host)
            ? Color.FromArgb(255, 108, 116, 128)
            : Color.FromArgb(255, 125, 133, 144));

    // --- Git Status & Ref Badge Colors ---

    public static (Brush Foreground, Brush Background) GetStatusBadgeColors(FrameworkElement? host, string statusBadge)
    {
        bool isLight = IsLightTheme(host);
        return statusBadge.ToUpperInvariant() switch
        {
            "A" or "?" => (
                new SolidColorBrush(isLight ? Color.FromArgb(255, 17, 114, 48) : Color.FromArgb(255, 86, 211, 100)),
                new SolidColorBrush(isLight ? Color.FromArgb(32, 26, 127, 55) : Color.FromArgb(42, 46, 160, 67))),
            "D" => (
                new SolidColorBrush(isLight ? Color.FromArgb(255, 185, 28, 28) : Color.FromArgb(255, 255, 123, 114)),
                new SolidColorBrush(isLight ? Color.FromArgb(32, 207, 34, 46) : Color.FromArgb(44, 248, 81, 73))),
            "R" or "C" => (
                new SolidColorBrush(isLight ? Color.FromArgb(255, 9, 105, 218) : Color.FromArgb(255, 121, 192, 255)),
                new SolidColorBrush(isLight ? Color.FromArgb(32, 9, 105, 218) : Color.FromArgb(44, 56, 139, 253))),
            "U" => (
                new SolidColorBrush(isLight ? Color.FromArgb(255, 130, 80, 223) : Color.FromArgb(255, 210, 168, 255)),
                new SolidColorBrush(isLight ? Color.FromArgb(32, 130, 80, 223) : Color.FromArgb(44, 163, 113, 247))),
            _ => ( // "M" modified
                new SolidColorBrush(isLight ? Color.FromArgb(255, 154, 103, 0) : Color.FromArgb(255, 227, 179, 65)),
                new SolidColorBrush(isLight ? Color.FromArgb(34, 191, 135, 0) : Color.FromArgb(44, 210, 153, 34)))
        };
    }

    public static (Brush Foreground, Brush Background, Brush Border) GetRefPillColors(FrameworkElement? host, string refLabel)
    {
        bool isLight = IsLightTheme(host);

        if (refLabel.StartsWith("HEAD", StringComparison.OrdinalIgnoreCase))
        {
            return (
                new SolidColorBrush(isLight ? Color.FromArgb(255, 0, 90, 175) : Color.FromArgb(255, 121, 192, 255)),
                new SolidColorBrush(isLight ? Color.FromArgb(36, 0, 103, 192) : Color.FromArgb(52, 56, 139, 253)),
                new SolidColorBrush(isLight ? Color.FromArgb(90, 0, 103, 192) : Color.FromArgb(110, 88, 166, 255)));
        }

        if (refLabel.StartsWith("tag:", StringComparison.OrdinalIgnoreCase))
        {
            return (
                new SolidColorBrush(isLight ? Color.FromArgb(255, 148, 94, 0) : Color.FromArgb(255, 240, 196, 86)),
                new SolidColorBrush(isLight ? Color.FromArgb(34, 191, 135, 0) : Color.FromArgb(46, 210, 153, 34)),
                new SolidColorBrush(isLight ? Color.FromArgb(90, 180, 125, 0) : Color.FromArgb(100, 210, 153, 34)));
        }

        if (refLabel.Contains('/'))
        {
            return (
                new SolidColorBrush(isLight ? Color.FromArgb(255, 112, 64, 200) : Color.FromArgb(255, 210, 168, 255)),
                new SolidColorBrush(isLight ? Color.FromArgb(30, 130, 80, 223) : Color.FromArgb(44, 163, 113, 247)),
                new SolidColorBrush(isLight ? Color.FromArgb(80, 130, 80, 223) : Color.FromArgb(96, 163, 113, 247)));
        }

        return (
            new SolidColorBrush(isLight ? Color.FromArgb(255, 17, 114, 48) : Color.FromArgb(255, 86, 211, 100)),
            new SolidColorBrush(isLight ? Color.FromArgb(32, 26, 127, 55) : Color.FromArgb(44, 46, 160, 67)),
            new SolidColorBrush(isLight ? Color.FromArgb(85, 26, 127, 55) : Color.FromArgb(96, 63, 185, 80)));
    }

    // --- Pure-C# Control Builders ---

    public static FontIcon MakeIcon(string glyph, double fontSize = 14, Brush? foreground = null)
    {
        var icon = new FontIcon
        {
            Glyph = glyph,
            FontFamily = SymbolFont,
            FontSize = fontSize,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (foreground is not null)
        {
            icon.Foreground = foreground;
        }

        return icon;
    }

    public static Button MakeIconTextButton(string glyph, string text, bool accent = false, string? tooltip = null)
    {
        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        content.Children.Add(MakeIcon(glyph, 13));
        content.Children.Add(new TextBlock
        {
            Text = text,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 12.5
        });

        var button = new Button
        {
            Content = content,
            Padding = new Thickness(10, 5, 10, 5)
        };

        if (accent && TryGetStyle("AccentButtonStyle") is { } accentStyle)
        {
            button.Style = accentStyle;
        }

        if (!string.IsNullOrEmpty(tooltip))
        {
            ToolTipService.SetToolTip(button, tooltip);
        }

        return button;
    }

    public static Button MakeIconOnlyButton(string glyph, string tooltip, double fontSize = 13, double minWidth = 28, double minHeight = 26)
    {
        var button = new Button
        {
            Content = MakeIcon(glyph, fontSize),
            Padding = new Thickness(6, 4, 6, 4),
            MinWidth = minWidth,
            MinHeight = minHeight
        };
        ToolTipService.SetToolTip(button, tooltip);
        return button;
    }

    public static TextBlock MakeSectionLabel(string text, FrameworkElement? host) => new()
    {
        Text = text.ToUpperInvariant(),
        FontSize = 11,
        FontWeight = FontWeights.SemiBold,
        CharacterSpacing = 60,
        Foreground = SecondaryText(host),
        VerticalAlignment = VerticalAlignment.Center
    };

    public static Border MakePillBadge(string text, FrameworkElement? host, out TextBlock label, Brush? foreground = null)
    {
        label = new TextBlock
        {
            Text = text,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = foreground ?? SecondaryText(host),
            VerticalAlignment = VerticalAlignment.Center
        };

        return new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 2, 6, 2),
            Background = SubtleSurface(host),
            BorderBrush = CardBorder(host),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = label
        };
    }

    public static Border MakeStatusBadge(string statusBadge, FrameworkElement? host)
    {
        (Brush fg, Brush bg) = GetStatusBadgeColors(host, statusBadge);
        return new Border
        {
            Width = 20,
            Height = 20,
            CornerRadius = new CornerRadius(4),
            Background = bg,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = statusBadge,
                FontSize = 11,
                FontWeight = FontWeights.Bold,
                FontFamily = MonospaceFont,
                Foreground = fg,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
    }

    public static Border MakeRefPill(string refLabel, FrameworkElement? host)
    {
        (Brush fg, Brush bg, Brush border) = GetRefPillColors(host, refLabel);
        return new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 1, 6, 1),
            Background = bg,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = refLabel,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = fg,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
    }
}
