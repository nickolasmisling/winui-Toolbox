using System;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Toolbox.Extension.JsonSchemaBuilder.UI;

/// <summary>
/// Pure-C# WinUI 3 theming and control factory helpers.
/// Looks up WinUI theme resources safely at runtime so Dark and Light themes both render natively
/// without any compiled XAML/XBF files.
/// </summary>
internal static class WinUiThemeHelper
{
    public static readonly FontFamily MonospaceFont = new("Cascadia Code, Consolas, Courier New");
    public static readonly FontFamily SymbolFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    public static Brush GetBrush(FrameworkElement? host, string resourceKey, Color darkFallback, Color lightFallback)
    {
        bool isLight = host?.ActualTheme == ElementTheme.Light;

        try
        {
            string themeKey = isLight ? "Light" : "Dark";

            if (host?.Resources is { } hostResources &&
                TryFindInThemeDictionaries(hostResources, themeKey, resourceKey, out Brush? hostBrush) &&
                hostBrush is not null)
            {
                return hostBrush;
            }

            ResourceDictionary? appResources = Application.Current?.Resources;
            if (appResources is not null)
            {
                if (TryFindInThemeDictionaries(appResources, themeKey, resourceKey, out Brush? themedBrush) &&
                    themedBrush is not null)
                {
                    return themedBrush;
                }

                // Only consult flat unthemed App.Resources when runtime ActualTheme matches startup ApplicationTheme;
                // otherwise flat TryGetValue returns the startup theme's brush (e.g. white text on Light theme!).
                bool appStartupIsLight = Application.Current?.RequestedTheme == ApplicationTheme.Light;
                if (isLight == appStartupIsLight &&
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

    private static bool TryFindInThemeDictionaries(ResourceDictionary dict, string themeKey, string resourceKey, out Brush? brush)
    {
        brush = null;

        // Check this dictionary's ThemeDictionaries first (explicit overrides beat merged defaults).
        if (dict.ThemeDictionaries is not null)
        {
            if (dict.ThemeDictionaries.TryGetValue(themeKey, out object? themeDictObj) &&
                themeDictObj is ResourceDictionary themeDict &&
                themeDict.TryGetValue(resourceKey, out object? themedVal) &&
                TryConvertToBrush(themedVal, out brush))
            {
                return true;
            }

            // WinUI 3 uses "Default" as the Dark theme dictionary key in many system dictionaries.
            if (string.Equals(themeKey, "Dark", StringComparison.Ordinal) &&
                dict.ThemeDictionaries.TryGetValue("Default", out object? defaultDictObj) &&
                defaultDictObj is ResourceDictionary defaultDict &&
                defaultDict.TryGetValue(resourceKey, out object? defaultVal) &&
                TryConvertToBrush(defaultVal, out brush))
            {
                return true;
            }
        }

        // Recursively search MergedDictionaries in reverse order (last merged wins, matching XAML lookup).
        if (dict.MergedDictionaries is { Count: > 0 } merged)
        {
            for (int i = merged.Count - 1; i >= 0; i--)
            {
                if (TryFindInThemeDictionaries(merged[i], themeKey, resourceKey, out brush))
                {
                    return true;
                }
            }
        }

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
            // Ignore lookup failures.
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

    public static Brush ErrorBrush(FrameworkElement? host) =>
        GetBrush(host, "SystemFillColorCriticalBrush", Color.FromArgb(255, 255, 153, 164), Color.FromArgb(255, 196, 43, 28));

    public static Brush WarningBrush(FrameworkElement? host) =>
        GetBrush(host, "SystemFillColorCautionBrush", Color.FromArgb(255, 252, 225, 0), Color.FromArgb(255, 157, 93, 0));

    public static Brush GetTypeAccentBrush(FrameworkElement? host, string schemaType)
    {
        bool isLight = host?.ActualTheme == ElementTheme.Light;
        return schemaType switch
        {
            "object" => new SolidColorBrush(isLight ? Color.FromArgb(255, 0, 95, 184) : Color.FromArgb(255, 96, 185, 255)),
            "array" => new SolidColorBrush(isLight ? Color.FromArgb(255, 132, 60, 180) : Color.FromArgb(255, 200, 146, 255)),
            "string" => new SolidColorBrush(isLight ? Color.FromArgb(255, 16, 124, 16) : Color.FromArgb(255, 115, 212, 120)),
            "integer" => new SolidColorBrush(isLight ? Color.FromArgb(255, 178, 86, 0) : Color.FromArgb(255, 255, 184, 92)),
            "number" => new SolidColorBrush(isLight ? Color.FromArgb(255, 178, 86, 0) : Color.FromArgb(255, 255, 205, 112)),
            "boolean" => new SolidColorBrush(isLight ? Color.FromArgb(255, 0, 125, 140) : Color.FromArgb(255, 86, 214, 224)),
            "null" => SecondaryText(host),
            _ => SecondaryText(host)
        };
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

    public static TextBlock MakeSectionLabel(string text, FrameworkElement? host) => new()
    {
        Text = text.ToUpperInvariant(),
        FontSize = 11,
        FontWeight = FontWeights.SemiBold,
        CharacterSpacing = 60,
        Foreground = SecondaryText(host)
    };

    public static Border MakePillBadge(string text, FrameworkElement? host, Brush? foreground = null)
    {
        var textBlock = new TextBlock
        {
            Text = text,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = foreground ?? SecondaryText(host)
        };

        return new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 2, 6, 2),
            Background = SubtleSurface(host),
            BorderBrush = CardBorder(host),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = textBlock
        };
    }
}
