#nullable enable

using System;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.UI;

namespace Toolbox.Extension.FileExplorer.UI;

internal static class UiThemeHelper
{
    public static readonly FontFamily MonospaceFont = new("Cascadia Code, Consolas, Courier New");

    public static Brush GetBrush(FrameworkElement? scope, string resourceKey, Color darkFallback, Color lightFallback)
    {
        var appIsLight = Application.Current?.RequestedTheme == ApplicationTheme.Light;
        var isLight = scope?.ActualTheme switch
        {
            ElementTheme.Light => true,
            ElementTheme.Dark => false,
            _ => appIsLight
        };

        // Never fall back to unthemed flat Application.Current.Resources lookup when the element's
        // runtime ActualTheme differs from the App's startup RequestedTheme (WinUI 3 flat lookup
        // always returns the startup theme brush, causing white-on-white in Light theme).
        var allowUnthemedFallback = isLight == appIsLight;

        try
        {
            if (scope?.Resources is not null &&
                TryResolveFromDictionary(scope.Resources, resourceKey, isLight, allowUnthemedFallback, out var localBrush))
            {
                return localBrush;
            }

            if (Application.Current?.Resources is not null &&
                TryResolveFromDictionary(Application.Current.Resources, resourceKey, isLight, allowUnthemedFallback, out var appBrush))
            {
                return appBrush;
            }
        }
        catch
        {
            // Fall through to theme-aware solid fallback.
        }

        return new SolidColorBrush(isLight ? lightFallback : darkFallback);
    }

    public static Brush GetCardBackground(FrameworkElement? scope) =>
        GetBrush(
            scope,
            "CardBackgroundFillColorDefaultBrush",
            Color.FromArgb(0xFF, 0x25, 0x25, 0x26),
            Color.FromArgb(0xFF, 0xF8, 0xF8, 0xF8));

    public static Brush GetLayerBackground(FrameworkElement? scope) =>
        GetBrush(
            scope,
            "LayerFillColorDefaultBrush",
            Color.FromArgb(0xFF, 0x1E, 0x1E, 0x1E),
            Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF));

    public static Brush GetSubtleBackground(FrameworkElement? scope) =>
        GetBrush(
            scope,
            "CardBackgroundFillColorSecondaryBrush",
            Color.FromArgb(0xFF, 0x2D, 0x2D, 0x30),
            Color.FromArgb(0xFF, 0xF0, 0xF0, 0xF0));

    public static Brush GetBorderBrush(FrameworkElement? scope) =>
        GetBrush(
            scope,
            "CardStrokeColorDefaultBrush",
            Color.FromArgb(0xFF, 0x3E, 0x3E, 0x42),
            Color.FromArgb(0xFF, 0xDC, 0xDC, 0xDC));

    public static Brush GetDividerBrush(FrameworkElement? scope) =>
        GetBrush(
            scope,
            "DividerStrokeColorDefaultBrush",
            Color.FromArgb(0xFF, 0x38, 0x38, 0x3C),
            Color.FromArgb(0xFF, 0xE0, 0xE0, 0xE0));

    public static Brush GetPrimaryTextBrush(FrameworkElement? scope) =>
        GetBrush(
            scope,
            "TextFillColorPrimaryBrush",
            Color.FromArgb(0xFF, 0xF3, 0xF3, 0xF3),
            Color.FromArgb(0xFF, 0x1A, 0x1A, 0x1A));

    public static Brush GetSecondaryTextBrush(FrameworkElement? scope) =>
        GetBrush(
            scope,
            "TextFillColorSecondaryBrush",
            Color.FromArgb(0xFF, 0xB8, 0xB8, 0xB8),
            Color.FromArgb(0xFF, 0x5C, 0x5C, 0x5C));

    public static Brush GetAccentBrush(FrameworkElement? scope) =>
        GetBrush(
            scope,
            "AccentTextFillColorPrimaryBrush",
            Color.FromArgb(0xFF, 0x60, 0xCD, 0xFF),
            Color.FromArgb(0xFF, 0x00, 0x5F, 0xB8));

    public static Brush GetAccentFillBrush(FrameworkElement? scope) =>
        GetBrush(
            scope,
            "AccentFillColorDefaultBrush",
            Color.FromArgb(0xFF, 0x4C, 0xC2, 0xFF),
            Color.FromArgb(0xFF, 0x00, 0x5F, 0xB8));

    public static Brush GetSuccessBrush(FrameworkElement? scope) =>
        GetBrush(
            scope,
            "SystemFillColorSuccessBrush",
            Color.FromArgb(0xFF, 0x6C, 0xCB, 0x5F),
            Color.FromArgb(0xFF, 0x0F, 0x7B, 0x0F));

    public static Brush GetWarningBrush(FrameworkElement? scope) =>
        GetBrush(
            scope,
            "SystemFillColorCautionBrush",
            Color.FromArgb(0xFF, 0xFC, 0xE1, 0x00),
            Color.FromArgb(0xFF, 0x9D, 0x5D, 0x00));

    public static Brush GetErrorBrush(FrameworkElement? scope) =>
        GetBrush(
            scope,
            "SystemFillColorCriticalBrush",
            Color.FromArgb(0xFF, 0xFF, 0x99, 0xA4),
            Color.FromArgb(0xFF, 0xC4, 0x2B, 0x1C));

    public static Brush GetFolderIconBrush(FrameworkElement? scope)
    {
        var isLight = scope?.ActualTheme == ElementTheme.Light;
        return new SolidColorBrush(isLight
            ? Color.FromArgb(0xFF, 0xC6, 0x8A, 0x00)
            : Color.FromArgb(0xFF, 0xE8, 0xB8, 0x4B));
    }

    public static Brush GetJsonIconBrush(FrameworkElement? scope)
    {
        var isLight = scope?.ActualTheme == ElementTheme.Light;
        return new SolidColorBrush(isLight
            ? Color.FromArgb(0xFF, 0x0F, 0x7B, 0x0F)
            : Color.FromArgb(0xFF, 0x6C, 0xCB, 0x5F));
    }

    public static Brush GetImageIconBrush(FrameworkElement? scope)
    {
        var isLight = scope?.ActualTheme == ElementTheme.Light;
        return new SolidColorBrush(isLight
            ? Color.FromArgb(0xFF, 0x88, 0x39, 0xEF)
            : Color.FromArgb(0xFF, 0xC4, 0x90, 0xFF));
    }

    public static Brush GetEntryIconBrush(FrameworkElement? scope, bool isDirectory, bool isJson, bool isImage)
    {
        if (isDirectory)
        {
            return GetFolderIconBrush(scope);
        }

        if (isJson)
        {
            return GetJsonIconBrush(scope);
        }

        if (isImage)
        {
            return GetImageIconBrush(scope);
        }

        return GetSecondaryTextBrush(scope);
    }

    public static FontIcon CreateIcon(string glyph, double fontSize = 14, Brush? foreground = null)
    {
        var icon = new FontIcon
        {
            Glyph = string.IsNullOrEmpty(glyph) ? "\uE74C" : glyph,
            FontSize = fontSize
        };

        if (foreground is not null)
        {
            icon.Foreground = foreground;
        }

        return icon;
    }

    public static Button CreateIconButton(string glyph, string tooltip, double fontSize = 14)
    {
        var button = new Button
        {
            Content = CreateIcon(glyph, fontSize),
            Padding = new Thickness(7, 5, 7, 5),
            MinWidth = 30,
            MinHeight = 28,
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0)
        };

        ToolTipService.SetToolTip(button, tooltip);
        return button;
    }

    public static Button CreateActionButton(string glyph, string label, bool accent = false)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6
        };

        panel.Children.Add(CreateIcon(glyph, 13));
        panel.Children.Add(new TextBlock
        {
            Text = label,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 12
        });

        var button = new Button
        {
            Content = panel,
            Padding = new Thickness(10, 5, 10, 5)
        };

        if (accent)
        {
            ApplyAccentButtonStyle(button);
        }

        return button;
    }

    public static void ApplyAccentButtonStyle(Button button)
    {
        try
        {
            if (Application.Current?.Resources?.TryGetValue("AccentButtonStyle", out var styleObj) == true &&
                styleObj is Style accentStyle)
            {
                button.Style = accentStyle;
            }
        }
        catch
        {
            // Keep default button style if resource is unavailable.
        }
    }

    public static void ClearButtonStyle(Button button)
    {
        button.Style = null;
    }

    public static MenuFlyoutItem CreateMenuItem(string text, string? glyph, Action onClick)
    {
        var item = new MenuFlyoutItem
        {
            Text = text
        };

        if (!string.IsNullOrWhiteSpace(glyph))
        {
            item.Icon = CreateIcon(glyph, 14);
        }

        item.Click += (_, _) => onClick();
        return item;
    }

    public static bool CopyToClipboard(string text)
    {
        try
        {
            var package = new DataPackage();
            package.SetText(text);
            Clipboard.SetContent(package);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryResolveFromDictionary(
        ResourceDictionary dictionary,
        string resourceKey,
        bool isLight,
        bool allowUnthemedFallback,
        out Brush brush)
    {
        brush = null!;

        if (TryResolveFromThemeDictionariesRecursive(dictionary, resourceKey, isLight, depth: 0, out brush))
        {
            return true;
        }

        if (allowUnthemedFallback &&
            dictionary.TryGetValue(resourceKey, out var value) &&
            TryConvertToBrush(value, out brush))
        {
            return true;
        }

        return false;
    }

    private static bool TryResolveFromThemeDictionariesRecursive(
        ResourceDictionary dictionary,
        string resourceKey,
        bool isLight,
        int depth,
        out Brush brush)
    {
        brush = null!;
        if (depth > 8)
        {
            return false;
        }

        if (dictionary.ThemeDictionaries is not null)
        {
            var themeKey = isLight ? "Light" : "Dark";
            if (TryLookupThemeKey(dictionary, themeKey, resourceKey, out brush))
            {
                return true;
            }

            if (!isLight && TryLookupThemeKey(dictionary, "Default", resourceKey, out brush))
            {
                return true;
            }
        }

        if (dictionary.MergedDictionaries is not null)
        {
            for (var i = dictionary.MergedDictionaries.Count - 1; i >= 0; i--)
            {
                var merged = dictionary.MergedDictionaries[i];
                if (merged is not null &&
                    TryResolveFromThemeDictionariesRecursive(merged, resourceKey, isLight, depth + 1, out brush))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool TryLookupThemeKey(
        ResourceDictionary dictionary,
        string themeKey,
        string resourceKey,
        out Brush brush)
    {
        brush = null!;
        if (dictionary.ThemeDictionaries.TryGetValue(themeKey, out var themeObj) &&
            themeObj is ResourceDictionary themeDict &&
            themeDict.TryGetValue(resourceKey, out var themedValue) &&
            TryConvertToBrush(themedValue, out brush))
        {
            return true;
        }

        return false;
    }

    private static bool TryConvertToBrush(object? value, out Brush brush)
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

        brush = null!;
        return false;
    }
}
