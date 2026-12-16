using System;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Toolbox.Extension.HostsServices.UI;

/// <summary>
/// Pure-C# WinUI 3 theming &amp; control builder utilities for Hosts &amp; Services.
/// Uses recursive ThemeDictionaries lookup so Dark Fluent, Light Fluent, Midnight Slate,
/// and High Contrast host themes render with crisp contrast.
/// </summary>
internal static class HostsServicesTheme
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

    public static Brush ZebraRowBackground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host)
            ? Color.FromArgb(255, 248, 248, 251)
            : Color.FromArgb(255, 33, 33, 37));

    public static Brush CodeSurface(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host)
            ? Color.FromArgb(255, 250, 250, 252)
            : Color.FromArgb(255, 24, 24, 28));

    public static Brush CardBorder(FrameworkElement? host) =>
        GetBrush(host, "CardStrokeColorDefaultBrush", Color.FromArgb(255, 62, 62, 68), Color.FromArgb(255, 216, 216, 222));

    public static Brush DividerBrush(FrameworkElement? host) =>
        GetBrush(host, "DividerStrokeColorDefaultBrush", Color.FromArgb(255, 54, 54, 60), Color.FromArgb(255, 224, 224, 228));

    public static Brush PrimaryText(FrameworkElement? host) =>
        GetBrush(host, "TextFillColorPrimaryBrush", Color.FromArgb(255, 243, 243, 247), Color.FromArgb(255, 26, 26, 30));

    public static Brush SecondaryText(FrameworkElement? host) =>
        GetBrush(host, "TextFillColorSecondaryBrush", Color.FromArgb(255, 168, 168, 178), Color.FromArgb(255, 96, 96, 108));

    public static Brush AccentBrush(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host)
            ? Color.FromArgb(255, 0, 103, 192)
            : Color.FromArgb(255, 96, 205, 255));

    public static Brush SuccessBackground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host)
            ? Color.FromArgb(30, 16, 124, 16)
            : Color.FromArgb(50, 108, 203, 95));

    public static Brush SuccessForeground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host)
            ? Color.FromArgb(255, 16, 124, 16)
            : Color.FromArgb(255, 108, 203, 95));

    public static Brush NeutralPillBackground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host)
            ? Color.FromArgb(26, 96, 96, 108)
            : Color.FromArgb(40, 168, 168, 178));

    public static Brush WarningBackground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host)
            ? Color.FromArgb(28, 197, 120, 0)
            : Color.FromArgb(45, 252, 225, 0));

    public static Brush WarningForeground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host)
            ? Color.FromArgb(255, 157, 93, 0)
            : Color.FromArgb(255, 252, 225, 0));

    public static Brush ErrorForeground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host)
            ? Color.FromArgb(255, 196, 43, 28)
            : Color.FromArgb(255, 255, 153, 164));

    public static TextBlock CreateSectionHeader(FrameworkElement? host, string text) => new()
    {
        Text = text,
        FontSize = 11,
        FontWeight = FontWeights.SemiBold,
        Foreground = SecondaryText(host),
        Margin = new Thickness(0, 4, 0, 2)
    };

    public static Border CreateCard(FrameworkElement? host, UIElement child, Thickness? padding = null) => new()
    {
        Background = CardBackground(host),
        BorderBrush = CardBorder(host),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(8),
        Padding = padding ?? new Thickness(12),
        Child = child
    };

    public static Border CreatePill(Brush background, Brush foreground, string text) => new()
    {
        Background = background,
        CornerRadius = new CornerRadius(10),
        Padding = new Thickness(8, 2, 8, 2),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock
        {
            Text = text,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = foreground
        }
    };

    public static Button CreateIconButton(string glyph, string label, string? tooltip = null)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6
        };
        panel.Children.Add(new FontIcon
        {
            FontFamily = SymbolFont,
            Glyph = glyph,
            FontSize = 13
        });
        panel.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center
        });

        var btn = new Button
        {
            Content = panel,
            Padding = new Thickness(10, 5, 10, 5)
        };
        if (!string.IsNullOrWhiteSpace(tooltip))
        {
            ToolTipService.SetToolTip(btn, tooltip);
        }

        return btn;
    }

    public static Button CreateAccentButton(string glyph, string label, string? tooltip = null)
    {
        Button btn = CreateIconButton(glyph, label, tooltip);
        if (TryGetStyle("AccentButtonStyle") is Style accent)
        {
            btn.Style = accent;
        }

        return btn;
    }
}
