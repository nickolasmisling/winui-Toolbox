using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Toolbox.Extension.TerminalRunner.UI;

/// <summary>
/// Pure-C# WinUI 3 theme resource lookups and control factory helpers for Terminal &amp; System Workbench.
/// Adapts seamlessly to Dark, Light, Midnight Slate, and High Contrast themes without XAML/XBF files.
/// </summary>
internal static class TerminalThemeHelper
{
    public static readonly FontFamily MonospaceFont = new("Cascadia Mono, Cascadia Code, Consolas, Courier New");
    public static readonly FontFamily SymbolFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    // Dedicated high-contrast dark console palette (consistent terminal readability across Light & Dark host themes).
    public static readonly Color ConsoleBackgroundColor = Color.FromArgb(255, 20, 22, 26);
    public static readonly Color ConsoleBorderDarkColor = Color.FromArgb(255, 48, 54, 61);
    public static readonly Color ConsoleBorderLightColor = Color.FromArgb(255, 160, 170, 184);
    public static readonly Color ConsoleStdOutColor = Color.FromArgb(255, 230, 237, 243);
    public static readonly Color ConsoleStdErrColor = Color.FromArgb(255, 255, 123, 114);
    public static readonly Color ConsolePromptColor = Color.FromArgb(255, 88, 166, 255);
    public static readonly Color ConsoleCommandColor = Color.FromArgb(255, 240, 246, 252);
    public static readonly Color ConsoleMetaColor = Color.FromArgb(255, 139, 148, 158);
    public static readonly Color ConsoleSuccessColor = Color.FromArgb(255, 63, 185, 80);
    public static readonly Color ConsoleWarningColor = Color.FromArgb(255, 210, 153, 34);

    public static Brush GetBrush(FrameworkElement? host, string resourceKey, Color darkFallback, Color lightFallback)
    {
        bool isLight = host?.ActualTheme switch
        {
            ElementTheme.Light => true,
            ElementTheme.Dark => false,
            _ => Application.Current?.RequestedTheme == ApplicationTheme.Light
        };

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

                // Only fall back to flat Application.Resources lookup when the host's active theme
                // matches the app's startup RequestedTheme; otherwise flat lookup returns startup-theme
                // (Dark) brushes even after switching to Light Fluent at runtime.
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
            // Fall through to deterministic fallback brush.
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
            // Search merged dictionaries from last to first (WinUI override precedence).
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

    public static Brush CardBackground(FrameworkElement? host) =>
        GetBrush(host, "CardBackgroundFillColorDefaultBrush", Color.FromArgb(255, 34, 36, 40), Color.FromArgb(255, 250, 250, 252));

    public static Brush LayerBackground(FrameworkElement? host) =>
        GetBrush(host, "LayerFillColorDefaultBrush", Color.FromArgb(255, 26, 28, 32), Color.FromArgb(255, 243, 244, 246));

    public static Brush SubtleSurface(FrameworkElement? host) =>
        GetBrush(host, "SubtleFillColorSecondaryBrush", Color.FromArgb(255, 44, 47, 54), Color.FromArgb(255, 234, 236, 240));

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

    public static Brush ConsoleBackground() => new SolidColorBrush(ConsoleBackgroundColor);

    public static Brush ConsoleBorder(FrameworkElement? host)
    {
        bool isLight = host?.ActualTheme == ElementTheme.Light;
        return new SolidColorBrush(isLight ? ConsoleBorderLightColor : ConsoleBorderDarkColor);
    }

    public static Brush MemoryUsageBrush(FrameworkElement? host, double usagePercent)
    {
        if (usagePercent >= 85.0)
        {
            return ErrorBrush(host);
        }

        if (usagePercent >= 70.0)
        {
            return WarningBrush(host);
        }

        return SuccessBrush(host);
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

    public static Button MakeIconOnlyButton(string glyph, string tooltip, double fontSize = 13)
    {
        var button = new Button
        {
            Content = MakeIcon(glyph, fontSize),
            Padding = new Thickness(7, 5, 7, 5),
            MinWidth = 30,
            MinHeight = 28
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
}
