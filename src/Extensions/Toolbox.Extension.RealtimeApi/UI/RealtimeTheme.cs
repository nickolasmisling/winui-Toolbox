using System;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Toolbox.Extension.RealtimeApi.Core;
using Windows.UI;

namespace Toolbox.Extension.RealtimeApi.UI;

/// <summary>
/// Pure-C# WinUI 3 theming and control builder utilities.
/// Strictly uses recursive <c>ThemeDictionaries</c> lookup so Dark Fluent, Light Fluent,
/// Midnight Slate, and High Contrast host themes render with crisp contrast.
/// </summary>
internal static class RealtimeTheme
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
        GetBrush(host, "TextFillColorPrimaryBrush", Color.FromArgb(255, 244, 244, 248), Color.FromArgb(255, 24, 24, 28));

    public static Brush SecondaryText(FrameworkElement? host) =>
        GetBrush(host, "TextFillColorSecondaryBrush", Color.FromArgb(255, 180, 180, 192), Color.FromArgb(255, 96, 96, 108));

    public static Brush AccentBrush(FrameworkElement? host) =>
        GetBrush(host, "AccentFillColorDefaultBrush", Color.FromArgb(255, 76, 194, 255), Color.FromArgb(255, 0, 103, 192));

    public static Color ModeColor(RealtimeMode mode, bool isLight) => mode switch
    {
        RealtimeMode.WebSocket => isLight ? Color.FromArgb(255, 0, 120, 212) : Color.FromArgb(255, 76, 194, 255),
        RealtimeMode.Sse => isLight ? Color.FromArgb(255, 16, 124, 16) : Color.FromArgb(255, 108, 203, 95),
        RealtimeMode.GraphQl => isLight ? Color.FromArgb(255, 177, 45, 126) : Color.FromArgb(255, 232, 114, 186),
        _ => isLight ? Color.FromArgb(255, 0, 103, 192) : Color.FromArgb(255, 76, 194, 255)
    };

    public static string ModeShortLabel(RealtimeMode mode) => mode switch
    {
        RealtimeMode.WebSocket => "WS",
        RealtimeMode.Sse => "SSE",
        RealtimeMode.GraphQl => "GQL",
        _ => "API"
    };

    public static Brush SuccessBrush(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 16, 124, 16) : Color.FromArgb(255, 108, 203, 95));

    public static Brush WarningBrush(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 157, 93, 0) : Color.FromArgb(255, 252, 225, 0));

    public static Brush ErrorBrush(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 196, 43, 28) : Color.FromArgb(255, 255, 153, 164));

    public static FontIcon Icon(string glyph, double size = 14) =>
        new()
        {
            Glyph = glyph,
            FontFamily = SymbolFont,
            FontSize = size
        };

    public static Border CreateBadge(string text, Color accentColor, bool isLight)
    {
        var bg = new SolidColorBrush(Color.FromArgb(isLight ? (byte)28 : (byte)44, accentColor.R, accentColor.G, accentColor.B));
        var border = new SolidColorBrush(Color.FromArgb(120, accentColor.R, accentColor.G, accentColor.B));
        return new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(7, 2, 7, 2),
            Background = bg,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = text,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(accentColor)
            }
        };
    }

    public static TextBlock CreateSectionHeader(FrameworkElement? host, string text) =>
        new()
        {
            Text = text.ToUpperInvariant(),
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            CharacterSpacing = 60,
            Foreground = SecondaryText(host),
            Margin = new Thickness(0, 8, 0, 4)
        };

    public static Button CreateIconTextButton(string glyph, string label, bool accent = false)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6
        };
        panel.Children.Add(Icon(glyph, 13));
        panel.Children.Add(new TextBlock
        {
            Text = label,
            VerticalAlignment = VerticalAlignment.Center
        });

        var btn = new Button
        {
            Content = panel,
            Padding = new Thickness(10, 5, 10, 5)
        };
        if (accent && TryGetStyle("AccentButtonStyle") is { } style)
        {
            btn.Style = style;
        }

        return btn;
    }
}
