using System;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Toolbox.Extension.SqliteStudio.UI;

/// <summary>
/// Pure-C# WinUI 3 theming, badge styling, and control factory helpers for SQLite &amp; Data Studio.
/// Uses recursive ThemeDictionaries[themeKey] lookup so Dark Fluent, Light Fluent, Midnight Slate,
/// and High Contrast themes always render with crisp contrast and zero compiled XAML/XBF files.
/// </summary>
internal static class SqliteThemeHelper
{
    public static readonly FontFamily MonospaceFont = new("Cascadia Code, Consolas, Courier New");
    public static readonly FontFamily SymbolFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    public static Brush GetBrush(FrameworkElement? host, string resourceKey, Color darkFallback, Color lightFallback)
    {
        bool isLight = host?.ActualTheme == ElementTheme.Light;

        try
        {
            ResourceDictionary? appResources = Application.Current?.Resources;
            if (appResources is not null)
            {
                string themeKey = isLight ? "Light" : "Dark";
                if (TryResolveThemedBrush(appResources, themeKey, resourceKey, out Brush? themedBrush) &&
                    themedBrush is not null)
                {
                    return themedBrush;
                }

                // NEVER fall back to flat TryGetValue when active ElementTheme differs from Application.RequestedTheme.
                bool appIsLight = Application.Current?.RequestedTheme == ApplicationTheme.Light;
                if (isLight == appIsLight &&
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
            // Fall through to safe theme-aware fallback brush.
        }

        return new SolidColorBrush(isLight ? lightFallback : darkFallback);
    }

    private static bool TryResolveThemedBrush(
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
                ResourceDictionary merged = dictionary.MergedDictionaries[i];
                if (TryResolveThemedBrush(merged, themeKey, resourceKey, out brush))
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
        if (value is Brush b)
        {
            brush = b;
            return true;
        }

        if (value is Color c)
        {
            brush = new SolidColorBrush(c);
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

    public static Brush CardBackground(FrameworkElement? host) =>
        GetBrush(host, "CardBackgroundFillColorDefaultBrush", Color.FromArgb(255, 36, 36, 36), Color.FromArgb(255, 250, 250, 250));

    public static Brush LayerBackground(FrameworkElement? host) =>
        GetBrush(host, "LayerFillColorDefaultBrush", Color.FromArgb(255, 29, 29, 29), Color.FromArgb(255, 245, 245, 245));

    public static Brush SubtleSurface(FrameworkElement? host) =>
        GetBrush(host, "SubtleFillColorSecondaryBrush", Color.FromArgb(255, 45, 45, 48), Color.FromArgb(255, 236, 236, 236));

    public static Brush CardBorder(FrameworkElement? host) =>
        GetBrush(host, "CardStrokeColorDefaultBrush", Color.FromArgb(255, 58, 58, 58), Color.FromArgb(255, 218, 218, 218));

    public static Brush DividerBrush(FrameworkElement? host) =>
        GetBrush(host, "DividerStrokeColorDefaultBrush", Color.FromArgb(255, 52, 52, 52), Color.FromArgb(255, 224, 224, 224));

    public static Brush PrimaryText(FrameworkElement? host) =>
        GetBrush(host, "TextFillColorPrimaryBrush", Colors.White, Color.FromArgb(255, 24, 24, 24));

    public static Brush SecondaryText(FrameworkElement? host) =>
        GetBrush(host, "TextFillColorSecondaryBrush", Color.FromArgb(255, 184, 184, 184), Color.FromArgb(255, 96, 96, 96));

    public static Brush AccentBrush(FrameworkElement? host) =>
        GetBrush(host, "AccentFillColorDefaultBrush", Color.FromArgb(255, 76, 194, 255), Color.FromArgb(255, 0, 103, 192));

    public static Brush AccentText(FrameworkElement? host) =>
        GetBrush(host, "AccentTextFillColorPrimaryBrush", Color.FromArgb(255, 118, 209, 255), Color.FromArgb(255, 0, 95, 184));

    public static Brush SuccessBrush(FrameworkElement? host) =>
        GetBrush(host, "SystemFillColorSuccessBrush", Color.FromArgb(255, 108, 203, 95), Color.FromArgb(255, 15, 123, 15));

    public static Brush WarningBrush(FrameworkElement? host) =>
        GetBrush(host, "SystemFillColorCautionBrush", Color.FromArgb(255, 252, 201, 68), Color.FromArgb(255, 168, 98, 0));

    public static Brush ErrorBrush(FrameworkElement? host) =>
        GetBrush(host, "SystemFillColorCriticalBrush", Color.FromArgb(255, 255, 138, 150), Color.FromArgb(255, 196, 43, 28));

    public static Brush TableHeaderBackground(FrameworkElement? host)
    {
        bool isLight = host?.ActualTheme == ElementTheme.Light;
        return new SolidColorBrush(isLight
            ? Color.FromArgb(255, 236, 239, 244)
            : Color.FromArgb(255, 44, 46, 52));
    }

    public static Brush ZebraRowBackground(FrameworkElement? host, bool isAlternate)
    {
        if (!isAlternate)
        {
            return new SolidColorBrush(Colors.Transparent);
        }

        bool isLight = host?.ActualTheme == ElementTheme.Light;
        return new SolidColorBrush(isLight
            ? Color.FromArgb(255, 246, 248, 250)
            : Color.FromArgb(255, 34, 36, 40));
    }

    public static Brush SelectedRowBackground(FrameworkElement? host)
    {
        bool isLight = host?.ActualTheme == ElementTheme.Light;
        return new SolidColorBrush(isLight
            ? Color.FromArgb(40, 0, 103, 192)
            : Color.FromArgb(52, 76, 194, 255));
    }

    public static (Brush Foreground, Brush Background, Brush Border) GetPrimaryKeyBrushes(FrameworkElement? host)
    {
        bool isLight = host?.ActualTheme == ElementTheme.Light;
        return isLight
            ? (new SolidColorBrush(Color.FromArgb(255, 154, 88, 0)),
               new SolidColorBrush(Color.FromArgb(32, 217, 138, 0)),
               new SolidColorBrush(Color.FromArgb(90, 217, 138, 0)))
            : (new SolidColorBrush(Color.FromArgb(255, 252, 201, 68)),
               new SolidColorBrush(Color.FromArgb(42, 252, 201, 68)),
               new SolidColorBrush(Color.FromArgb(95, 252, 201, 68)));
    }

    public static (Brush Foreground, Brush Background) GetTypePillBrushes(FrameworkElement? host, string? dataType)
    {
        bool isLight = host?.ActualTheme == ElementTheme.Light;
        string upper = (dataType ?? string.Empty).ToUpperInvariant();
        byte alpha = isLight ? (byte)28 : (byte)38;

        if (upper.Contains("INT"))
        {
            return (
                new SolidColorBrush(isLight ? Color.FromArgb(255, 0, 95, 184) : Color.FromArgb(255, 114, 194, 255)),
                new SolidColorBrush(Color.FromArgb(alpha, 76, 168, 245)));
        }

        if (upper.Contains("REAL") || upper.Contains("FLOA") || upper.Contains("DOUB") || upper.Contains("NUM") || upper.Contains("DEC"))
        {
            return (
                new SolidColorBrush(isLight ? Color.FromArgb(255, 0, 122, 118) : Color.FromArgb(255, 92, 224, 208)),
                new SolidColorBrush(Color.FromArgb(alpha, 64, 204, 190)));
        }

        if (upper.Contains("BLOB"))
        {
            return (
                new SolidColorBrush(isLight ? Color.FromArgb(255, 168, 84, 0) : Color.FromArgb(255, 245, 180, 90)),
                new SolidColorBrush(Color.FromArgb(alpha, 235, 152, 52)));
        }

        // TEXT / VARCHAR / DATE / ANY
        return (
            new SolidColorBrush(isLight ? Color.FromArgb(255, 112, 52, 168) : Color.FromArgb(255, 204, 156, 248)),
            new SolidColorBrush(Color.FromArgb(alpha, 178, 118, 235)));
    }

    public static (Brush Foreground, Brush Background, Brush Border) GetNullPillBrushes(FrameworkElement? host)
    {
        bool isLight = host?.ActualTheme == ElementTheme.Light;
        return isLight
            ? (new SolidColorBrush(Color.FromArgb(255, 112, 118, 128)),
               new SolidColorBrush(Color.FromArgb(255, 236, 239, 244)),
               new SolidColorBrush(Color.FromArgb(255, 206, 212, 222)))
            : (new SolidColorBrush(Color.FromArgb(255, 166, 174, 190)),
               new SolidColorBrush(Color.FromArgb(255, 48, 52, 62)),
               new SolidColorBrush(Color.FromArgb(255, 76, 82, 96)));
    }

    public static (Brush Foreground, Brush Background) GetStatusToneBrushes(FrameworkElement? host, bool isSuccess, bool isWarning = false)
    {
        bool isLight = host?.ActualTheme == ElementTheme.Light;
        byte alpha = isLight ? (byte)28 : (byte)40;

        if (!isSuccess)
        {
            return (ErrorBrush(host), new SolidColorBrush(Color.FromArgb(alpha, 232, 68, 82)));
        }

        if (isWarning)
        {
            return (WarningBrush(host), new SolidColorBrush(Color.FromArgb(alpha, 235, 168, 52)));
        }

        return (SuccessBrush(host), new SolidColorBrush(Color.FromArgb(alpha, 74, 196, 102)));
    }

    public static FontIcon MakeIcon(string glyph, double fontSize = 14) => new()
    {
        Glyph = glyph,
        FontFamily = SymbolFont,
        FontSize = fontSize,
        VerticalAlignment = VerticalAlignment.Center
    };

    public static Button MakeIconTextButton(
        string glyph,
        string text,
        bool accent = false,
        string? tooltip = null,
        Thickness? padding = null)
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
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        var button = new Button
        {
            Content = content,
            Padding = padding ?? new Thickness(9, 5, 9, 5)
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

    public static Button MakeIconButton(string glyph, string tooltip, double fontSize = 13)
    {
        var button = new Button
        {
            Content = MakeIcon(glyph, fontSize),
            Padding = new Thickness(7, 5, 7, 5)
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
        Foreground = SecondaryText(host)
    };

    public static Border MakePillBadge(
        string text,
        FrameworkElement? host,
        Brush? foreground = null,
        Brush? background = null,
        Brush? border = null,
        bool monospace = false)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = foreground ?? SecondaryText(host),
            VerticalAlignment = VerticalAlignment.Center
        };

        if (monospace)
        {
            tb.FontFamily = MonospaceFont;
        }

        return new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 1.5, 6, 1.5),
            Background = background ?? SubtleSurface(host),
            BorderBrush = border ?? CardBorder(host),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = tb
        };
    }

    public static Border MakeNullPill(FrameworkElement? host)
    {
        (Brush fg, Brush bg, Brush border) = GetNullPillBrushes(host);
        return new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 1, 6, 1),
            Background = bg,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = "NULL",
                FontSize = 10.5,
                FontStyle = Windows.UI.Text.FontStyle.Italic,
                FontWeight = FontWeights.SemiBold,
                FontFamily = MonospaceFont,
                Foreground = fg
            }
        };
    }

    public static string FormatFileSize(long bytes)
    {
        if (bytes < 1024)
        {
            return $"{bytes} B";
        }

        double kb = bytes / 1024.0;
        if (kb < 1024)
        {
            return $"{kb:F1} KB";
        }

        double mb = kb / 1024.0;
        if (mb < 1024)
        {
            return $"{mb:F1} MB";
        }

        return $"{mb / 1024.0:F2} GB";
    }
}
