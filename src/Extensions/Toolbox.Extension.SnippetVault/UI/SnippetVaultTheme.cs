using System;
using System.Globalization;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Toolbox.Extension.SnippetVault.Core;
using Windows.UI;

namespace Toolbox.Extension.SnippetVault.UI;

/// <summary>
/// Pure-C# WinUI 3 theming, language &amp; clipboard badge palettes, and Fluent control builders.
/// Strictly follows the WinUI Toolbox recursive ThemeDictionaries lookup rule so Dark Fluent,
/// Light Fluent, Midnight Slate, and High Contrast host themes render with crisp contrast.
/// </summary>
internal static class SnippetVaultTheme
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
                // differs from Application.Current.RequestedTheme (flat lookup always resolves the startup theme).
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

    public static Brush SelectedRowBackground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host)
            ? Color.FromArgb(42, 0, 103, 192)
            : Color.FromArgb(64, 76, 194, 255));

    public static Brush CodeSurface(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host)
            ? Color.FromArgb(255, 250, 250, 252)
            : Color.FromArgb(255, 22, 22, 26));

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

    public static Brush SuccessForeground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 15, 123, 15) : Color.FromArgb(255, 108, 203, 95));

    public static Brush SuccessBackground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(38, 16, 137, 62) : Color.FromArgb(52, 46, 160, 67));

    public static Brush ErrorForeground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 196, 43, 28) : Color.FromArgb(255, 255, 138, 148));

    public static Brush ErrorBackground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(36, 196, 43, 28) : Color.FromArgb(54, 248, 81, 73));

    public static Brush WarningForeground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 157, 93, 0) : Color.FromArgb(255, 252, 211, 77));

    public static Brush WarningBackground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(40, 217, 119, 6) : Color.FromArgb(52, 210, 153, 34));

    public static Brush FavoriteGold(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 180, 118, 0) : Color.FromArgb(255, 255, 209, 71));

    public static (Brush Foreground, Brush Background) LanguageBadgeColors(FrameworkElement? host, string? language)
    {
        bool light = IsLight(host);
        Color accent = (language ?? string.Empty).Trim().ToUpperInvariant() switch
        {
            "C#" => light ? Color.FromArgb(255, 108, 43, 182) : Color.FromArgb(255, 198, 152, 255),
            "SQL" => light ? Color.FromArgb(255, 0, 110, 158) : Color.FromArgb(255, 102, 208, 255),
            "POWERSHELL" => light ? Color.FromArgb(255, 0, 92, 184) : Color.FromArgb(255, 112, 188, 255),
            "JSON" => light ? Color.FromArgb(255, 15, 123, 15) : Color.FromArgb(255, 118, 216, 122),
            "GIT" => light ? Color.FromArgb(255, 186, 62, 20) : Color.FromArgb(255, 255, 158, 112),
            "DOCKER" => light ? Color.FromArgb(255, 0, 120, 148) : Color.FromArgb(255, 86, 218, 232),
            "REGEX" => light ? Color.FromArgb(255, 168, 42, 106) : Color.FromArgb(255, 248, 146, 196),
            "HTTP" => light ? Color.FromArgb(255, 158, 92, 0) : Color.FromArgb(255, 255, 202, 92),
            _ => light ? Color.FromArgb(255, 76, 86, 102) : Color.FromArgb(255, 186, 196, 212)
        };

        Color bg = Color.FromArgb((byte)(light ? 30 : 44), accent.R, accent.G, accent.B);
        return (new SolidColorBrush(accent), new SolidColorBrush(bg));
    }

    public static (Brush Foreground, Brush Background) ClipboardKindColors(FrameworkElement? host, ClipboardContentKind kind)
    {
        bool light = IsLight(host);
        Color accent = kind switch
        {
            ClipboardContentKind.Json => light ? Color.FromArgb(255, 15, 123, 15) : Color.FromArgb(255, 118, 216, 122),
            ClipboardContentKind.Jwt => light ? Color.FromArgb(255, 178, 44, 112) : Color.FromArgb(255, 250, 142, 198),
            ClipboardContentKind.Url => light ? Color.FromArgb(255, 0, 95, 184) : Color.FromArgb(255, 110, 198, 255),
            ClipboardContentKind.Uuid => light ? Color.FromArgb(255, 118, 52, 190) : Color.FromArgb(255, 204, 156, 255),
            ClipboardContentKind.HexColor => light ? Color.FromArgb(255, 176, 78, 0) : Color.FromArgb(255, 255, 186, 98),
            ClipboardContentKind.Sql => light ? Color.FromArgb(255, 0, 122, 142) : Color.FromArgb(255, 86, 218, 232),
            ClipboardContentKind.Base64 => light ? Color.FromArgb(255, 156, 98, 0) : Color.FromArgb(255, 252, 212, 94),
            ClipboardContentKind.Multiline => light ? Color.FromArgb(255, 82, 92, 110) : Color.FromArgb(255, 182, 194, 214),
            _ => light ? Color.FromArgb(255, 92, 92, 102) : Color.FromArgb(255, 176, 176, 186)
        };

        Color bg = Color.FromArgb((byte)(light ? 30 : 46), accent.R, accent.G, accent.B);
        return (new SolidColorBrush(accent), new SolidColorBrush(bg));
    }

    public static bool TryParseHexColor(string? hex, out Color color)
    {
        color = Colors.Transparent;
        if (string.IsNullOrWhiteSpace(hex))
        {
            return false;
        }

        string s = hex.Trim();
        if (!s.StartsWith('#'))
        {
            return false;
        }

        string raw = s[1..];
        try
        {
            if (raw.Length == 3)
            {
                byte r = byte.Parse(new string(raw[0], 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                byte g = byte.Parse(new string(raw[1], 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                byte b = byte.Parse(new string(raw[2], 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                color = Color.FromArgb(255, r, g, b);
                return true;
            }
            if (raw.Length == 4)
            {
                byte r = byte.Parse(new string(raw[0], 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                byte g = byte.Parse(new string(raw[1], 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                byte b = byte.Parse(new string(raw[2], 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                byte a = byte.Parse(new string(raw[3], 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                color = Color.FromArgb(a, r, g, b);
                return true;
            }
            if (raw.Length == 6)
            {
                byte r = byte.Parse(raw[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                byte g = byte.Parse(raw[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                byte b = byte.Parse(raw[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                color = Color.FromArgb(255, r, g, b);
                return true;
            }
            if (raw.Length == 8)
            {
                byte r = byte.Parse(raw[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                byte g = byte.Parse(raw[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                byte b = byte.Parse(raw[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                byte a = byte.Parse(raw[6..8], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                color = Color.FromArgb(a, r, g, b);
                return true;
            }
        }
        catch
        {
            return false;
        }

        return false;
    }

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

    public static Button MakeCompactIconButton(string glyph, string tooltip, double fontSize = 12.5)
    {
        var button = new Button
        {
            Content = MakeIcon(glyph, fontSize),
            Padding = new Thickness(6, 4, 6, 4),
            MinWidth = 28,
            MinHeight = 28
        };
        ToolTipService.SetToolTip(button, tooltip);
        return button;
    }

    public static Button MakeSmallActionButton(string glyph, string text, bool accent = false, string? tooltip = null)
    {
        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            VerticalAlignment = VerticalAlignment.Center
        };
        content.Children.Add(MakeIcon(glyph, 11.5));
        content.Children.Add(new TextBlock
        {
            Text = text,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 11.5
        });

        var button = new Button
        {
            Content = content,
            Padding = new Thickness(8, 3, 8, 3),
            MinHeight = 26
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
        Brush? borderBrush = null)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = foreground ?? SecondaryText(host)
        };

        var border = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 2, 6, 2),
            Background = background ?? SubtleSurface(host),
            BorderBrush = borderBrush ?? CardBorder(host),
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
    /// Creates a monospace multi-line or single-line TextBox with AcceptsReturn configured
    /// strictly BEFORE any .Text property assignment.
    /// </summary>
    public static TextBox MakeMonospaceEditor(
        string placeholder,
        bool acceptsReturn = true,
        bool isReadOnly = false,
        double minHeight = 110)
    {
        var tb = new TextBox
        {
            AcceptsReturn = acceptsReturn,
            PlaceholderText = placeholder,
            IsReadOnly = isReadOnly,
            FontFamily = MonospaceFont,
            FontSize = 12.5,
            TextWrapping = TextWrapping.NoWrap,
            MinHeight = minHeight,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };

        if (acceptsReturn)
        {
            ScrollViewer.SetVerticalScrollBarVisibility(tb, ScrollBarVisibility.Auto);
            ScrollViewer.SetHorizontalScrollBarVisibility(tb, ScrollBarVisibility.Auto);
        }

        return tb;
    }
}
