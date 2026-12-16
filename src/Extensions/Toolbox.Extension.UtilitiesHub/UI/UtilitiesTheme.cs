using System;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Toolbox.Extension.UtilitiesHub.Core;
using Windows.UI;

namespace Toolbox.Extension.UtilitiesHub.UI;

/// <summary>
/// Pure-C# WinUI 3 theming, semantic color palette, and control builder utilities.
/// Strictly follows the WinUI Toolbox recursive ThemeDictionaries lookup rule so Dark Fluent,
/// Light Fluent, Midnight Slate, High Contrast Dark, and Classic98 render with crisp contrast.
/// </summary>
internal static class UtilitiesTheme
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
                // differs from Application.Current.RequestedTheme (flat lookup always resolves startup theme).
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

    public static Brush SelectedSurface(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host)
            ? Color.FromArgb(38, 0, 103, 192)
            : Color.FromArgb(56, 76, 194, 255));

    public static Brush CardBorder(FrameworkElement? host) =>
        GetBrush(host, "CardStrokeColorDefaultBrush", Color.FromArgb(255, 62, 62, 68), Color.FromArgb(255, 212, 212, 220));

    public static Brush DividerBrush(FrameworkElement? host) =>
        GetBrush(host, "DividerStrokeColorDefaultBrush", Color.FromArgb(255, 54, 54, 60), Color.FromArgb(255, 220, 220, 226));

    public static Brush PrimaryText(FrameworkElement? host) =>
        GetBrush(host, "TextFillColorPrimaryBrush", Colors.White, Color.FromArgb(255, 20, 20, 22));

    public static Brush SecondaryText(FrameworkElement? host) =>
        GetBrush(host, "TextFillColorSecondaryBrush", Color.FromArgb(255, 180, 180, 188), Color.FromArgb(255, 86, 86, 94));

    public static Brush AccentBrush(FrameworkElement? host) =>
        GetBrush(host, "AccentFillColorDefaultBrush", Color.FromArgb(255, 76, 194, 255), Color.FromArgb(255, 0, 103, 192));

    public static Brush AccentText(FrameworkElement? host) =>
        GetBrush(host, "AccentTextFillColorPrimaryBrush", Color.FromArgb(255, 118, 209, 255), Color.FromArgb(255, 0, 90, 176));

    public static Brush SuccessForeground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 15, 123, 15) : Color.FromArgb(255, 108, 203, 95));

    public static Brush SuccessBackground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(34, 16, 137, 62) : Color.FromArgb(50, 46, 160, 67));

    public static Brush WarningForeground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 157, 93, 0) : Color.FromArgb(255, 252, 211, 77));

    public static Brush WarningBackground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(38, 217, 119, 6) : Color.FromArgb(52, 210, 153, 34));

    public static Brush ErrorForeground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 196, 43, 28) : Color.FromArgb(255, 255, 138, 148));

    public static Brush ErrorBackground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(34, 196, 43, 28) : Color.FromArgb(52, 248, 81, 73));

    public static Brush InfoForeground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 0, 95, 184) : Color.FromArgb(255, 118, 209, 255));

    public static Brush InfoBackground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(30, 0, 103, 192) : Color.FromArgb(46, 56, 139, 253));

    public static Brush StrengthForeground(FrameworkElement? host, PasswordStrengthTier tier)
    {
        bool light = IsLight(host);
        return tier switch
        {
            PasswordStrengthTier.Weak => new SolidColorBrush(light ? Color.FromArgb(255, 196, 43, 28) : Color.FromArgb(255, 255, 118, 128)),
            PasswordStrengthTier.Fair => new SolidColorBrush(light ? Color.FromArgb(255, 178, 86, 0) : Color.FromArgb(255, 255, 184, 77)),
            PasswordStrengthTier.Strong => new SolidColorBrush(light ? Color.FromArgb(255, 0, 103, 192) : Color.FromArgb(255, 104, 192, 255)),
            PasswordStrengthTier.VeryStrong => new SolidColorBrush(light ? Color.FromArgb(255, 15, 123, 15) : Color.FromArgb(255, 108, 203, 95)),
            _ => new SolidColorBrush(light ? Color.FromArgb(255, 0, 118, 110) : Color.FromArgb(255, 64, 224, 186))
        };
    }

    public static Brush StrengthBackground(FrameworkElement? host, PasswordStrengthTier tier)
    {
        bool light = IsLight(host);
        return tier switch
        {
            PasswordStrengthTier.Weak => new SolidColorBrush(light ? Color.FromArgb(32, 196, 43, 28) : Color.FromArgb(50, 248, 81, 73)),
            PasswordStrengthTier.Fair => new SolidColorBrush(light ? Color.FromArgb(34, 217, 119, 6) : Color.FromArgb(50, 210, 153, 34)),
            PasswordStrengthTier.Strong => new SolidColorBrush(light ? Color.FromArgb(30, 0, 103, 192) : Color.FromArgb(48, 56, 139, 253)),
            PasswordStrengthTier.VeryStrong => new SolidColorBrush(light ? Color.FromArgb(32, 16, 137, 62) : Color.FromArgb(48, 46, 160, 67)),
            _ => new SolidColorBrush(light ? Color.FromArgb(34, 0, 128, 120) : Color.FromArgb(52, 45, 212, 191))
        };
    }

    public static Brush GaugeFillBrush(FrameworkElement? host, double ratio)
    {
        if (ratio >= 0.9) return ErrorForeground(host);
        if (ratio >= 0.7) return WarningForeground(host);
        return SuccessForeground(host);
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

    public static Button MakeChipButton(string text, string? tooltip = null)
    {
        var button = new Button
        {
            Content = new TextBlock
            {
                Text = text,
                FontFamily = MonospaceFont,
                FontSize = 11.5
            },
            Padding = new Thickness(9, 3, 9, 3),
            CornerRadius = new CornerRadius(12),
            MinHeight = 26
        };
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
        Brush? background = null)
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
            Padding = new Thickness(7, 2, 7, 2),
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

    public static Border MakeCard(FrameworkElement? host, UIElement child, Thickness? padding = null)
    {
        var border = new Border
        {
            Background = CardBackground(host),
            BorderBrush = CardBorder(host),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = padding ?? new Thickness(12),
            Child = child
        };
        border.ActualThemeChanged += (_, _) =>
        {
            border.Background = CardBackground(border);
            border.BorderBrush = CardBorder(border);
        };
        return border;
    }

    /// <summary>
    /// Creates a monospace editor with AcceptsReturn configured BEFORE any .Text assignment.
    /// </summary>
    public static TextBox MakeMonospaceEditor(
        string placeholder,
        bool acceptsReturn = true,
        bool isReadOnly = false,
        double minHeight = 140)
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
