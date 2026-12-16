using System;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Toolbox.Extension.DiagramStudio.Core;
using Windows.UI;

namespace Toolbox.Extension.DiagramStudio.UI;

/// <summary>
/// Pure-C# WinUI 3 theming, diagram shape palette, and control builder helpers.
/// Uses strict recursive <c>ThemeDictionaries</c> lookup so Dark Fluent, Light Fluent,
/// Midnight Slate, and High Contrast host themes always render with crisp contrast.
/// </summary>
internal static class DiagramTheme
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
                    if (themedVal is Brush themedBrush) return themedBrush;
                    if (themedVal is Color themedColor) return new SolidColorBrush(themedColor);
                }

                // NEVER fall back to flat Application.Current.Resources when runtime theme differs from RequestedTheme!
                bool appMatchesElementTheme = isLight == (Application.Current?.RequestedTheme == ApplicationTheme.Light);
                if (appMatchesElementTheme && appResources.TryGetValue(resourceKey, out object? value))
                {
                    if (value is Brush brush) return brush;
                    if (value is Color color) return new SolidColorBrush(color);
                }
            }
        }
        catch
        {
            // Fall through to theme-matched fallback brush.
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
            // Ignore style lookup errors.
        }
        return null;
    }

    // ==================== STANDARD WORKBENCH SURFACES ====================

    public static Brush PageBackground(FrameworkElement? host) =>
        GetBrush(host, "LayerFillColorDefaultBrush", Color.FromArgb(255, 28, 28, 30), Color.FromArgb(255, 246, 246, 248));

    public static Brush CardBackground(FrameworkElement? host) =>
        GetBrush(host, "CardBackgroundFillColorDefaultBrush", Color.FromArgb(255, 38, 38, 42), Color.FromArgb(255, 255, 255, 255));

    public static Brush SubtleSurface(FrameworkElement? host) =>
        GetBrush(host, "SubtleFillColorSecondaryBrush", Color.FromArgb(255, 48, 48, 54), Color.FromArgb(255, 236, 236, 240));

    public static Brush CodeSurface(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 250, 250, 253) : Color.FromArgb(255, 23, 24, 29));

    public static Brush CardBorder(FrameworkElement? host) =>
        GetBrush(host, "CardStrokeColorDefaultBrush", Color.FromArgb(255, 62, 62, 70), Color.FromArgb(255, 214, 216, 224));

    public static Brush DividerBrush(FrameworkElement? host) =>
        GetBrush(host, "DividerStrokeColorDefaultBrush", Color.FromArgb(255, 54, 54, 62), Color.FromArgb(255, 222, 224, 230));

    public static Brush PrimaryText(FrameworkElement? host) =>
        GetBrush(host, "TextFillColorPrimaryBrush", Color.FromArgb(255, 244, 246, 250), Color.FromArgb(255, 24, 27, 34));

    public static Brush SecondaryText(FrameworkElement? host) =>
        GetBrush(host, "TextFillColorSecondaryBrush", Color.FromArgb(255, 178, 184, 198), Color.FromArgb(255, 86, 94, 108));

    public static Brush AccentBrush(FrameworkElement? host) =>
        GetBrush(host, "AccentFillColorDefaultBrush", Color.FromArgb(255, 76, 194, 255), Color.FromArgb(255, 0, 103, 192));

    public static Brush SegmentActiveBackground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 0, 103, 192) : Color.FromArgb(255, 76, 194, 255));

    public static Brush SegmentActiveForeground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Colors.White : Color.FromArgb(255, 16, 18, 22));

    public static Brush SuccessForeground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 15, 123, 15) : Color.FromArgb(255, 108, 203, 95));

    public static Brush SuccessBackground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(32, 16, 137, 62) : Color.FromArgb(46, 46, 160, 67));

    public static Brush ErrorForeground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 196, 43, 28) : Color.FromArgb(255, 255, 138, 148));

    public static Brush ErrorBackground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(32, 196, 43, 28) : Color.FromArgb(52, 248, 81, 73));

    // ==================== DIAGRAM CANVAS PALETTE ====================

    public static Brush CanvasBackground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 248, 249, 252) : Color.FromArgb(255, 24, 25, 29));

    public static Brush CanvasGridLine(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 232, 236, 244) : Color.FromArgb(255, 36, 38, 46));

    public static Brush EdgeStroke(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 99, 112, 134) : Color.FromArgb(255, 142, 152, 174));

    public static Brush BackEdgeStroke(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 194, 109, 0) : Color.FromArgb(255, 245, 166, 35));

    public static Brush SelectedHighlightBrush(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 0, 103, 192) : Color.FromArgb(255, 76, 194, 255));

    public static Brush SelectedHaloBrush(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(52, 0, 103, 192) : Color.FromArgb(68, 76, 194, 255));

    public static Brush LabelPillFill(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(245, 255, 255, 255) : Color.FromArgb(242, 31, 34, 43));

    public static Brush LabelPillBorder(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 203, 211, 225) : Color.FromArgb(255, 62, 68, 84));

    public static Brush LifelineStroke(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 152, 164, 184) : Color.FromArgb(255, 91, 100, 120));

    public static Brush NoteFill(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 255, 247, 224) : Color.FromArgb(255, 51, 43, 26));

    public static Brush NoteBorder(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 217, 155, 0) : Color.FromArgb(255, 210, 153, 34));

    public static Brush NoteText(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 115, 75, 0) : Color.FromArgb(255, 252, 224, 155));

    public static Brush ErHeaderFill(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 238, 243, 250) : Color.FromArgb(255, 43, 48, 62));

    public static Brush ErCardFill(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 255, 255, 255) : Color.FromArgb(255, 36, 39, 49));

    public static Brush ErZebraFill(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 245, 247, 251) : Color.FromArgb(255, 31, 34, 43));

    public static Brush PkBackground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 254, 243, 199) : Color.FromArgb(255, 66, 51, 21));

    public static Brush PkForeground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 146, 64, 14) : Color.FromArgb(255, 252, 211, 77));

    public static Brush FkBackground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 219, 234, 254) : Color.FromArgb(255, 22, 50, 74));

    public static Brush FkForeground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 30, 64, 175) : Color.FromArgb(255, 118, 209, 255));

    public static Brush UkBackground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 243, 232, 255) : Color.FromArgb(255, 53, 33, 74));

    public static Brush UkForeground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 107, 33, 168) : Color.FromArgb(255, 214, 168, 255));

    public static Brush KindAccent(FrameworkElement? host, DiagramKind kind)
    {
        bool light = IsLight(host);
        return kind switch
        {
            DiagramKind.Flowchart => new SolidColorBrush(light ? Color.FromArgb(255, 0, 95, 184) : Color.FromArgb(255, 96, 184, 255)),
            DiagramKind.Sequence => new SolidColorBrush(light ? Color.FromArgb(255, 124, 58, 237) : Color.FromArgb(255, 192, 132, 252)),
            DiagramKind.EntityRelationship => new SolidColorBrush(light ? Color.FromArgb(255, 13, 138, 114) : Color.FromArgb(255, 45, 212, 191)),
            _ => AccentBrush(host)
        };
    }

    public static (Brush Fill, Brush Stroke, Brush CapFill) GetShapePalette(FrameworkElement? host, NodeShape shape)
    {
        bool light = IsLight(host);
        return shape switch
        {
            NodeShape.Diamond => (
                new SolidColorBrush(light ? Color.FromArgb(255, 255, 251, 235) : Color.FromArgb(255, 47, 38, 26)),
                new SolidColorBrush(light ? Color.FromArgb(255, 217, 119, 6) : Color.FromArgb(255, 251, 191, 36)),
                new SolidColorBrush(light ? Color.FromArgb(255, 254, 243, 199) : Color.FromArgb(255, 62, 48, 28))),
            NodeShape.Cylinder => (
                new SolidColorBrush(light ? Color.FromArgb(255, 240, 253, 250) : Color.FromArgb(255, 27, 43, 43)),
                new SolidColorBrush(light ? Color.FromArgb(255, 13, 148, 136) : Color.FromArgb(255, 45, 212, 191)),
                new SolidColorBrush(light ? Color.FromArgb(255, 218, 247, 242) : Color.FromArgb(255, 36, 58, 58))),
            NodeShape.Hexagon => (
                new SolidColorBrush(light ? Color.FromArgb(255, 250, 245, 255) : Color.FromArgb(255, 42, 32, 54)),
                new SolidColorBrush(light ? Color.FromArgb(255, 124, 58, 237) : Color.FromArgb(255, 192, 132, 252)),
                new SolidColorBrush(light ? Color.FromArgb(255, 243, 232, 255) : Color.FromArgb(255, 52, 40, 68))),
            NodeShape.Stadium => (
                new SolidColorBrush(light ? Color.FromArgb(255, 240, 253, 244) : Color.FromArgb(255, 26, 43, 34)),
                new SolidColorBrush(light ? Color.FromArgb(255, 21, 128, 61) : Color.FromArgb(255, 74, 222, 128)),
                new SolidColorBrush(light ? Color.FromArgb(255, 220, 252, 231) : Color.FromArgb(255, 34, 56, 44))),
            NodeShape.Rounded => (
                new SolidColorBrush(light ? Color.FromArgb(255, 239, 246, 255) : Color.FromArgb(255, 29, 40, 58)),
                new SolidColorBrush(light ? Color.FromArgb(255, 37, 99, 235) : Color.FromArgb(255, 96, 165, 250)),
                new SolidColorBrush(light ? Color.FromArgb(255, 219, 234, 254) : Color.FromArgb(255, 38, 52, 74))),
            _ => (
                new SolidColorBrush(light ? Color.FromArgb(255, 255, 255, 255) : Color.FromArgb(255, 36, 39, 49)),
                new SolidColorBrush(light ? Color.FromArgb(255, 0, 103, 192) : Color.FromArgb(255, 76, 194, 255)),
                new SolidColorBrush(light ? Color.FromArgb(255, 241, 245, 250) : Color.FromArgb(255, 44, 49, 64)))
        };
    }

    public static (Brush Fill, Brush Stroke) GetSubgraphPalette(FrameworkElement? host, int colorIndex)
    {
        bool light = IsLight(host);
        return (Math.Abs(colorIndex) % 4) switch
        {
            0 => (
                new SolidColorBrush(light ? Color.FromArgb(145, 235, 245, 255) : Color.FromArgb(135, 28, 39, 58)),
                new SolidColorBrush(light ? Color.FromArgb(255, 0, 103, 192) : Color.FromArgb(255, 76, 194, 255))),
            1 => (
                new SolidColorBrush(light ? Color.FromArgb(145, 245, 238, 255) : Color.FromArgb(135, 42, 31, 58)),
                new SolidColorBrush(light ? Color.FromArgb(255, 124, 58, 237) : Color.FromArgb(255, 192, 132, 252))),
            2 => (
                new SolidColorBrush(light ? Color.FromArgb(145, 234, 252, 244) : Color.FromArgb(135, 25, 46, 42)),
                new SolidColorBrush(light ? Color.FromArgb(255, 15, 123, 69) : Color.FromArgb(255, 74, 222, 128))),
            _ => (
                new SolidColorBrush(light ? Color.FromArgb(145, 255, 246, 234) : Color.FromArgb(135, 50, 39, 26)),
                new SolidColorBrush(light ? Color.FromArgb(255, 194, 109, 0) : Color.FromArgb(255, 251, 191, 36)))
        };
    }

    public static Brush GetSeriesAccent(FrameworkElement? host, int colorIndex)
    {
        bool light = IsLight(host);
        return (Math.Abs(colorIndex) % 5) switch
        {
            0 => new SolidColorBrush(light ? Color.FromArgb(255, 0, 103, 192) : Color.FromArgb(255, 76, 194, 255)),
            1 => new SolidColorBrush(light ? Color.FromArgb(255, 124, 58, 237) : Color.FromArgb(255, 192, 132, 252)),
            2 => new SolidColorBrush(light ? Color.FromArgb(255, 13, 148, 136) : Color.FromArgb(255, 45, 212, 191)),
            3 => new SolidColorBrush(light ? Color.FromArgb(255, 217, 119, 6) : Color.FromArgb(255, 251, 191, 36)),
            _ => new SolidColorBrush(light ? Color.FromArgb(255, 190, 18, 60) : Color.FromArgb(255, 251, 113, 133))
        };
    }

    // ==================== CONTROL BUILDERS ====================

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
            Foreground = SecondaryText(host),
            VerticalAlignment = VerticalAlignment.Center
        };
        tb.ActualThemeChanged += (_, _) => tb.Foreground = SecondaryText(tb);
        return tb;
    }

    public static Border MakePillBadge(
        string text,
        FrameworkElement? host,
        Brush? foreground = null,
        Brush? background = null)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = foreground ?? SecondaryText(host)
        };

        var border = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 1.5, 6, 1.5),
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
}
