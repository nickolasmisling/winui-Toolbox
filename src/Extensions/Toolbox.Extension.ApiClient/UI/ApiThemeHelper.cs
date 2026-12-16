using System;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Toolbox.Extension.ApiClient.UI;

/// <summary>
/// Pure-C# WinUI 3 theming, color coding, and control factory helpers for API Studio.
/// Reads WinUI theme resources safely at runtime with zero compiled XAML/XBF files.
/// </summary>
internal static class ApiThemeHelper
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
            // Fall through to safe fallback brush.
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

    public static Brush GetMethodBrush(FrameworkElement? host, string? method)
    {
        bool isLight = host?.ActualTheme == ElementTheme.Light;
        string upper = (method ?? "GET").Trim().ToUpperInvariant();

        Color color = upper switch
        {
            "GET" => isLight ? Color.FromArgb(255, 14, 122, 13) : Color.FromArgb(255, 108, 214, 130),
            "POST" => isLight ? Color.FromArgb(255, 178, 104, 0) : Color.FromArgb(255, 245, 188, 72),
            "PUT" => isLight ? Color.FromArgb(255, 0, 95, 184) : Color.FromArgb(255, 96, 185, 255),
            "PATCH" => isLight ? Color.FromArgb(255, 132, 48, 180) : Color.FromArgb(255, 206, 145, 245),
            "DELETE" => isLight ? Color.FromArgb(255, 196, 43, 28) : Color.FromArgb(255, 255, 124, 134),
            "HEAD" => isLight ? Color.FromArgb(255, 0, 122, 138) : Color.FromArgb(255, 86, 214, 224),
            "OPTIONS" => isLight ? Color.FromArgb(255, 92, 104, 120) : Color.FromArgb(255, 168, 178, 194),
            _ => isLight ? Color.FromArgb(255, 80, 80, 80) : Color.FromArgb(255, 200, 200, 200)
        };

        return new SolidColorBrush(color);
    }

    public static Brush GetMethodBackgroundBrush(FrameworkElement? host, string? method)
    {
        bool isLight = host?.ActualTheme == ElementTheme.Light;
        string upper = (method ?? "GET").Trim().ToUpperInvariant();
        byte alpha = isLight ? (byte)28 : (byte)38;

        Color baseColor = upper switch
        {
            "GET" => Color.FromArgb(alpha, 78, 201, 120),
            "POST" => Color.FromArgb(alpha, 235, 168, 52),
            "PUT" => Color.FromArgb(alpha, 76, 168, 245),
            "PATCH" => Color.FromArgb(alpha, 185, 118, 235),
            "DELETE" => Color.FromArgb(alpha, 240, 84, 96),
            "HEAD" => Color.FromArgb(alpha, 72, 198, 210),
            _ => Color.FromArgb(alpha, 140, 150, 165)
        };

        return new SolidColorBrush(baseColor);
    }

    public static (Brush Foreground, Brush Background) GetStatusBrushes(
        FrameworkElement? host,
        int statusCode,
        bool hasError,
        bool isCancelled = false)
    {
        bool isLight = host?.ActualTheme == ElementTheme.Light;
        byte alpha = isLight ? (byte)30 : (byte)42;

        if (isCancelled)
        {
            return (SecondaryText(host), SubtleSurface(host));
        }

        if (hasError || statusCode >= 500 || statusCode == 0)
        {
            return (ErrorBrush(host), new SolidColorBrush(Color.FromArgb(alpha, 232, 68, 82)));
        }

        if (statusCode >= 200 && statusCode <= 299)
        {
            return (SuccessBrush(host), new SolidColorBrush(Color.FromArgb(alpha, 74, 196, 102)));
        }

        if (statusCode >= 300 && statusCode <= 399)
        {
            return (AccentText(host), new SolidColorBrush(Color.FromArgb(alpha, 76, 168, 245)));
        }

        // 4xx
        return (WarningBrush(host), new SolidColorBrush(Color.FromArgb(alpha, 235, 168, 52)));
    }

    public static FontIcon MakeIcon(string glyph, double fontSize = 14) => new()
    {
        Glyph = glyph,
        FontFamily = SymbolFont,
        FontSize = fontSize,
        VerticalAlignment = VerticalAlignment.Center
    };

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

    public static Border MakeMethodPill(string method, FrameworkElement? host, double minWidth = 46)
    {
        string normalized = string.IsNullOrWhiteSpace(method) ? "GET" : method.Trim().ToUpperInvariant();
        string display = normalized.Length > 6 ? normalized[..6] : normalized;

        return new Border
        {
            MinWidth = minWidth,
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(5, 2, 5, 2),
            Background = GetMethodBackgroundBrush(host, normalized),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = display,
                FontSize = 10.5,
                FontWeight = FontWeights.Bold,
                FontFamily = MonospaceFont,
                Foreground = GetMethodBrush(host, normalized),
                HorizontalAlignment = HorizontalAlignment.Center
            }
        };
    }

    public static Border MakePillBadge(string text, FrameworkElement? host, Brush? foreground = null, Brush? background = null)
    {
        return new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(7, 2, 7, 2),
            Background = background ?? SubtleSurface(host),
            BorderBrush = CardBorder(host),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = text,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = foreground ?? SecondaryText(host)
            }
        };
    }
}
