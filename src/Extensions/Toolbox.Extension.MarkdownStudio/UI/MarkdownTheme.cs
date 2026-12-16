using System;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Windows.UI.Text;

namespace Toolbox.Extension.MarkdownStudio.UI;

/// <summary>
/// Pure-C# WinUI 3 theming, semantic color palette, and control builder utilities for Markdown Studio.
/// Recursively resolves WinUI <c>ThemeDictionaries</c> across <see cref="Application.Current"/> and
/// <see cref="ResourceDictionary.MergedDictionaries"/> so Light Fluent, Dark Fluent, Midnight Slate,
/// and High Contrast themes always render with crisp contrast.
/// </summary>
internal static class MarkdownTheme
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

                // Never fall back to flat Application.Current.Resources when the element's runtime theme
                // differs from Application.Current.RequestedTheme (flat lookup always returns startup theme).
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
            // Fall through to safe fallback brush.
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

    // Core surfaces & borders
    public static Brush PageBackground(FrameworkElement? host) =>
        GetBrush(host, "LayerFillColorDefaultBrush", Color.FromArgb(255, 28, 28, 30), Color.FromArgb(255, 246, 246, 248));

    public static Brush CardBackground(FrameworkElement? host) =>
        GetBrush(host, "CardBackgroundFillColorDefaultBrush", Color.FromArgb(255, 36, 36, 40), Color.FromArgb(255, 255, 255, 255));

    public static Brush ToolbarBackground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 249, 250, 252) : Color.FromArgb(255, 32, 32, 36));

    public static Brush SubtleSurface(FrameworkElement? host) =>
        GetBrush(host, "SubtleFillColorSecondaryBrush", Color.FromArgb(255, 46, 46, 52), Color.FromArgb(255, 236, 238, 242));

    public static Brush PaneHeaderBackground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 241, 243, 247) : Color.FromArgb(255, 34, 34, 39));

    public static Brush PreviewSurface(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 255, 255, 255) : Color.FromArgb(255, 27, 27, 30));

    public static Brush CodeCardBackground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 247, 248, 250) : Color.FromArgb(255, 22, 22, 26));

    public static Brush CodeHeaderBackground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 235, 239, 245) : Color.FromArgb(255, 35, 35, 42));

    public static Brush BlockquoteBackground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 239, 246, 255) : Color.FromArgb(255, 29, 39, 51));

    public static Brush BlockquoteAccent(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 0, 103, 192) : Color.FromArgb(255, 76, 194, 255));

    public static Brush TableHeaderBackground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 236, 240, 246) : Color.FromArgb(255, 40, 40, 47));

    public static Brush TableStripeBackground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 248, 249, 252) : Color.FromArgb(255, 33, 33, 38));

    public static Brush CardBorder(FrameworkElement? host) =>
        GetBrush(host, "CardStrokeColorDefaultBrush", Color.FromArgb(255, 62, 62, 68), Color.FromArgb(255, 214, 218, 224));

    public static Brush DividerBrush(FrameworkElement? host) =>
        GetBrush(host, "DividerStrokeColorDefaultBrush", Color.FromArgb(255, 56, 56, 62), Color.FromArgb(255, 222, 226, 232));

    // Typography
    public static Brush PrimaryText(FrameworkElement? host) =>
        GetBrush(host, "TextFillColorPrimaryBrush", Color.FromArgb(255, 245, 245, 247), Color.FromArgb(255, 24, 24, 28));

    public static Brush SecondaryText(FrameworkElement? host) =>
        GetBrush(host, "TextFillColorSecondaryBrush", Color.FromArgb(255, 182, 182, 190), Color.FromArgb(255, 82, 82, 92));

    public static Brush MutedText(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 104, 104, 114) : Color.FromArgb(255, 146, 146, 156));

    public static Brush InlineCodeForeground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 154, 52, 18) : Color.FromArgb(255, 255, 203, 139));

    public static Brush AccentBrush(FrameworkElement? host) =>
        GetBrush(host, "AccentFillColorDefaultBrush", Color.FromArgb(255, 76, 194, 255), Color.FromArgb(255, 0, 103, 192));

    public static Brush AccentText(FrameworkElement? host) =>
        GetBrush(host, "AccentTextFillColorPrimaryBrush", Color.FromArgb(255, 118, 209, 255), Color.FromArgb(255, 0, 95, 184));

    public static Brush LinkBrush(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 0, 95, 184) : Color.FromArgb(255, 118, 209, 255));

    // Semantic badges & active states
    public static Brush TagBackground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(28, 0, 103, 192) : Color.FromArgb(42, 76, 194, 255));

    public static Brush TagForeground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 0, 82, 155) : Color.FromArgb(255, 146, 220, 255));

    public static Brush ActiveItemBackground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(26, 0, 103, 192) : Color.FromArgb(44, 76, 194, 255));

    public static Brush ActiveItemBorder(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(140, 0, 103, 192) : Color.FromArgb(150, 76, 194, 255));

    public static Brush SegmentActiveBackground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 0, 103, 192) : Color.FromArgb(255, 0, 120, 212));

    public static Brush SegmentActiveForeground() =>
        new SolidColorBrush(Colors.White);

    public static Brush SuccessForeground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 15, 123, 15) : Color.FromArgb(255, 108, 203, 95));

    public static Brush SuccessBackground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(32, 16, 137, 62) : Color.FromArgb(46, 46, 160, 67));

    public static Brush WarningForeground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 157, 93, 0) : Color.FromArgb(255, 252, 211, 77));

    public static Brush JsonAccentBackground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(28, 124, 58, 237) : Color.FromArgb(48, 167, 139, 250));

    public static Brush JsonAccentForeground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 109, 40, 217) : Color.FromArgb(255, 196, 181, 253));

    public static FontIcon MakeIcon(string glyph, double fontSize = 13.5, Brush? foreground = null)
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
        content.Children.Add(MakeIcon(glyph, 12.5));
        content.Children.Add(new TextBlock
        {
            Text = text,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 12
        });

        var button = new Button
        {
            Content = content,
            Padding = new Thickness(9, 4, 9, 4),
            MinHeight = 28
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

    public static Button MakeCompactFormatButton(
        string label,
        string tooltip,
        bool bold = false,
        bool italic = false,
        bool monospace = false)
    {
        var tb = new TextBlock
        {
            Text = label,
            FontSize = 12,
            FontWeight = bold ? FontWeights.Bold : FontWeights.SemiBold,
            FontStyle = italic ? FontStyle.Italic : FontStyle.Normal,
            FontFamily = monospace ? MonospaceFont : FontFamily.XamlAutoFontFamily,
            VerticalAlignment = VerticalAlignment.Center
        };

        var button = new Button
        {
            Content = tb,
            Padding = new Thickness(8, 3, 8, 3),
            MinHeight = 26,
            MinWidth = 28
        };
        ToolTipService.SetToolTip(button, tooltip);
        return button;
    }

    public static TextBlock MakeSectionLabel(string text, FrameworkElement? host)
    {
        var tb = new TextBlock
        {
            Text = text.ToUpperInvariant(),
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            CharacterSpacing = 60,
            Foreground = SecondaryText(host),
            VerticalAlignment = VerticalAlignment.Center
        };
        tb.ActualThemeChanged += (_, _) => tb.Foreground = SecondaryText(tb);
        return tb;
    }

    public static Border MakeTagPill(string text, FrameworkElement? host)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = TagForeground(host)
        };

        var border = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(6, 1, 6, 1),
            Background = TagBackground(host),
            VerticalAlignment = VerticalAlignment.Center,
            Child = tb
        };

        border.ActualThemeChanged += (_, _) =>
        {
            tb.Foreground = TagForeground(border);
            border.Background = TagBackground(border);
        };

        return border;
    }
}
