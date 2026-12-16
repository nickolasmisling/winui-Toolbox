using System;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Toolbox.Extension.LogInspector.Core;
using Windows.UI;

namespace Toolbox.Extension.LogInspector.UI;

/// <summary>
/// Pure-C# WinUI 3 theming, severity color palette, and control builders.
/// Recursively resolves <c>ThemeDictionaries[themeKey]</c> across <c>Application.Current.Resources</c>
/// and all <c>MergedDictionaries</c>, never falling back to flat lookup when runtime theme differs
/// from startup <c>RequestedTheme</c>.
/// </summary>
internal static class LogInspectorTheme
{
    public static readonly FontFamily MonospaceFont = new("Cascadia Mono, Cascadia Code, Consolas, Courier New");
    public static readonly FontFamily SymbolFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    public static bool IsLight(FrameworkElement? host) => host?.ActualTheme == ElementTheme.Light;

    public static Brush GetBrush(FrameworkElement? host, string resourceKey, Color darkFallback, Color lightFallback)
    {
        bool isLight = IsLight(host);
        try
        {
            ResourceDictionary? appResources = Application.Current?.Resources;
            if (appResources is not null)
            {
                string themeKey = isLight ? "Light" : "Dark";
                if (TryFindInThemeDictionaries(appResources, themeKey, resourceKey, out object? themedVal))
                {
                    if (themedVal is Brush themedBrush)
                    {
                        return themedBrush;
                    }

                    if (themedVal is Color themedColor)
                    {
                        return new SolidColorBrush(themedColor);
                    }
                }

                // Never fall back to flat Application.Current.Resources when runtime element theme
                // differs from startup Application.Current.RequestedTheme.
                bool appMatchesElementTheme = isLight == (Application.Current?.RequestedTheme == ApplicationTheme.Light);
                if (appMatchesElementTheme && appResources.TryGetValue(resourceKey, out object? value))
                {
                    if (value is Brush brush)
                    {
                        return brush;
                    }

                    if (value is Color color)
                    {
                        return new SolidColorBrush(color);
                    }
                }
            }
        }
        catch
        {
            // Fall through to safe theme-matched fallback brush.
        }

        return new SolidColorBrush(isLight ? lightFallback : darkFallback);
    }

    private static bool TryFindInThemeDictionaries(
        ResourceDictionary dictionary,
        string themeKey,
        string resourceKey,
        out object? found)
    {
        if (dictionary.ThemeDictionaries is not null &&
            dictionary.ThemeDictionaries.TryGetValue(themeKey, out object? themeDictObj) &&
            themeDictObj is ResourceDictionary themeDict &&
            themeDict.TryGetValue(resourceKey, out found))
        {
            return true;
        }

        if (dictionary.MergedDictionaries is not null)
        {
            for (int i = dictionary.MergedDictionaries.Count - 1; i >= 0; i--)
            {
                if (TryFindInThemeDictionaries(dictionary.MergedDictionaries[i], themeKey, resourceKey, out found))
                {
                    return true;
                }
            }
        }

        found = null;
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
            // Ignore style lookup issues.
        }

        return null;
    }

    // Standard Fluent surfaces & typography
    public static Brush PageBackground(FrameworkElement? host) =>
        GetBrush(host, "LayerFillColorDefaultBrush", Color.FromArgb(255, 28, 28, 30), Color.FromArgb(255, 246, 246, 248));

    public static Brush CardBackground(FrameworkElement? host) =>
        GetBrush(host, "CardBackgroundFillColorDefaultBrush", Color.FromArgb(255, 38, 38, 42), Color.FromArgb(255, 255, 255, 255));

    public static Brush SubtleSurface(FrameworkElement? host) =>
        GetBrush(host, "SubtleFillColorSecondaryBrush", Color.FromArgb(255, 48, 48, 54), Color.FromArgb(255, 236, 236, 240));

    public static Brush CodeSurface(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host)
            ? Color.FromArgb(255, 250, 250, 252)
            : Color.FromArgb(255, 24, 24, 28));

    public static Brush CardBorder(FrameworkElement? host) =>
        GetBrush(host, "CardStrokeColorDefaultBrush", Color.FromArgb(255, 62, 62, 68), Color.FromArgb(255, 216, 216, 222));

    public static Brush DividerBrush(FrameworkElement? host) =>
        GetBrush(host, "DividerStrokeColorDefaultBrush", Color.FromArgb(255, 54, 54, 60), Color.FromArgb(255, 224, 224, 228));

    public static Brush PrimaryText(FrameworkElement? host) =>
        GetBrush(host, "TextFillColorPrimaryBrush", Colors.White, Color.FromArgb(255, 24, 24, 24));

    public static Brush SecondaryText(FrameworkElement? host) =>
        GetBrush(host, "TextFillColorSecondaryBrush", Color.FromArgb(255, 180, 180, 188), Color.FromArgb(255, 92, 92, 100));

    public static Brush AccentBrush(FrameworkElement? host) =>
        GetBrush(host, "AccentFillColorDefaultBrush", Color.FromArgb(255, 76, 194, 255), Color.FromArgb(255, 0, 103, 192));

    public static Brush AccentText(FrameworkElement? host) =>
        GetBrush(host, "AccentTextFillColorPrimaryBrush", Color.FromArgb(255, 118, 209, 255), Color.FromArgb(255, 0, 95, 184));

    public static Brush LiveGreenBrush(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 16, 137, 62) : Color.FromArgb(255, 63, 212, 116));

    public static Brush LiveGreenBackground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(34, 16, 137, 62) : Color.FromArgb(46, 46, 160, 67));

    public static Brush PinGoldBrush(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 196, 127, 0) : Color.FromArgb(255, 252, 211, 77));

    public static Brush CorrelationForeground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 118, 52, 182) : Color.FromArgb(255, 202, 152, 255));

    public static Brush CorrelationBackground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(30, 118, 52, 182) : Color.FromArgb(48, 168, 85, 247));

    // Severity semantic palette
    public static Brush SeverityForeground(FrameworkElement? host, LogSeverity severity)
    {
        bool light = IsLight(host);
        return severity switch
        {
            LogSeverity.Fatal => new SolidColorBrush(light ? Color.FromArgb(255, 168, 12, 86) : Color.FromArgb(255, 255, 126, 190)),
            LogSeverity.Error => new SolidColorBrush(light ? Color.FromArgb(255, 196, 43, 28) : Color.FromArgb(255, 255, 134, 142)),
            LogSeverity.Warn => new SolidColorBrush(light ? Color.FromArgb(255, 157, 93, 0) : Color.FromArgb(255, 252, 211, 77)),
            LogSeverity.Info => new SolidColorBrush(light ? Color.FromArgb(255, 0, 95, 184) : Color.FromArgb(255, 118, 209, 255)),
            LogSeverity.Debug => new SolidColorBrush(light ? Color.FromArgb(255, 0, 122, 136) : Color.FromArgb(255, 92, 216, 224)),
            LogSeverity.Trace => new SolidColorBrush(light ? Color.FromArgb(255, 108, 108, 116) : Color.FromArgb(255, 156, 156, 168)),
            _ => SecondaryText(host)
        };
    }

    public static Brush SeverityBackground(FrameworkElement? host, LogSeverity severity)
    {
        bool light = IsLight(host);
        return severity switch
        {
            LogSeverity.Fatal => new SolidColorBrush(light ? Color.FromArgb(44, 184, 18, 96) : Color.FromArgb(64, 236, 72, 153)),
            LogSeverity.Error => new SolidColorBrush(light ? Color.FromArgb(36, 196, 43, 28) : Color.FromArgb(54, 248, 81, 73)),
            LogSeverity.Warn => new SolidColorBrush(light ? Color.FromArgb(40, 217, 119, 6) : Color.FromArgb(50, 210, 153, 34)),
            LogSeverity.Info => new SolidColorBrush(light ? Color.FromArgb(30, 0, 103, 192) : Color.FromArgb(46, 56, 139, 253)),
            LogSeverity.Debug => new SolidColorBrush(light ? Color.FromArgb(28, 0, 128, 140) : Color.FromArgb(42, 45, 212, 191)),
            LogSeverity.Trace => new SolidColorBrush(light ? Color.FromArgb(24, 110, 110, 120) : Color.FromArgb(36, 140, 140, 154)),
            _ => SubtleSurface(host)
        };
    }

    public static Brush SeverityRowTint(FrameworkElement? host, LogSeverity severity, bool alternate)
    {
        bool light = IsLight(host);
        return severity switch
        {
            LogSeverity.Fatal => new SolidColorBrush(light ? Color.FromArgb(26, 184, 18, 96) : Color.FromArgb(36, 236, 72, 153)),
            LogSeverity.Error => new SolidColorBrush(light ? Color.FromArgb(22, 196, 43, 28) : Color.FromArgb(30, 248, 81, 73)),
            LogSeverity.Warn => new SolidColorBrush(light ? Color.FromArgb(18, 217, 119, 6) : Color.FromArgb(22, 210, 153, 34)),
            _ => alternate
                ? new SolidColorBrush(light ? Color.FromArgb(255, 248, 248, 251) : Color.FromArgb(255, 33, 33, 37))
                : new SolidColorBrush(Colors.Transparent)
        };
    }

    // Histogram bar fills
    public static Brush HistogramErrorFill(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 214, 52, 42) : Color.FromArgb(255, 244, 86, 86));

    public static Brush HistogramWarnFill(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 217, 134, 12) : Color.FromArgb(255, 242, 184, 56));

    public static Brush HistogramInfoFill(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 16, 118, 206) : Color.FromArgb(255, 76, 168, 248));

    public static Brush HistogramSelectedOutline(FrameworkElement? host) =>
        AccentBrush(host);

    public static Brush HistogramHoverBackground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(24, 0, 103, 192) : Color.FromArgb(34, 76, 194, 255));

    public static Brush HistogramSelectedBackground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(44, 0, 103, 192) : Color.FromArgb(62, 76, 194, 255));

    // Control builders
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

    public static Button MakeIconTextButton(
        string glyph,
        string text,
        bool accent = false,
        string? tooltip = null)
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

    public static Button MakeCompactIconButton(string glyph, string tooltip)
    {
        var button = new Button
        {
            Content = MakeIcon(glyph, 13),
            Padding = new Thickness(6, 4, 6, 4),
            MinWidth = 28,
            MinHeight = 28
        };
        ToolTipService.SetToolTip(button, tooltip);
        return button;
    }

    public static TextBlock MakeSectionLabel(string text, FrameworkElement? host)
    {
        var tb = new TextBlock
        {
            Text = text.ToUpperInvariant(),
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            CharacterSpacing = 60,
            Foreground = SecondaryText(host)
        };
        tb.ActualThemeChanged += (_, _) => tb.Foreground = SecondaryText(tb);
        return tb;
    }

    public static Border MakePillBadge(
        string text,
        FrameworkElement? host,
        Brush? foreground = null,
        Brush? background = null,
        bool monospace = false)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = foreground ?? SecondaryText(host),
            VerticalAlignment = VerticalAlignment.Center
        };
        if (monospace)
        {
            tb.FontFamily = MonospaceFont;
        }

        var border = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 2, 6, 2),
            Background = background ?? SubtleSurface(host),
            BorderBrush = CardBorder(host),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = tb
        };
        if (foreground is null && background is null)
        {
            border.ActualThemeChanged += (_, _) =>
            {
                tb.Foreground = SecondaryText(border);
                border.Background = SubtleSurface(border);
                border.BorderBrush = CardBorder(border);
            };
        }
        return border;
    }

    /// <summary>
    /// Creates a multi-line monospace TextBox with AcceptsReturn configured BEFORE any .Text assignment.
    /// </summary>
    public static TextBox MakeMonospaceTextBox(
        string placeholder,
        bool isReadOnly = true,
        double minHeight = 80)
    {
        var tb = new TextBox
        {
            AcceptsReturn = true,
            PlaceholderText = placeholder,
            IsReadOnly = isReadOnly,
            FontFamily = MonospaceFont,
            FontSize = 12,
            TextWrapping = TextWrapping.NoWrap,
            MinHeight = minHeight,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        ScrollViewer.SetVerticalScrollBarVisibility(tb, ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(tb, ScrollBarVisibility.Auto);
        return tb;
    }
}
