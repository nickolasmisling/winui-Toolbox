using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Toolbox.Contracts;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.UI;
using WinRT.Interop;

namespace Toolbox.Extension.WindowsSystem.UI;

/// <summary>
/// Pure-C# WinUI 3 theming, semantic badges, and control builder helpers for Windows System Suite.
/// Strictly enforces recursive <c>ThemeDictionaries</c> lookup so Dark Fluent, Light Fluent,
/// Midnight Slate, High Contrast Dark, and Classic98 render with crisp contrast.
/// </summary>
internal static class WindowsSystemTheme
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

                // Never fall back to flat Application.Current.Resources when the element's runtime theme
                // differs from Application.Current.RequestedTheme (flat lookup always resolves startup theme).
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

    // Standard surfaces & text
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

    public static Brush SelectedRowBackground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host)
            ? Color.FromArgb(42, 0, 103, 192)
            : Color.FromArgb(64, 76, 194, 255));

    public static Brush CodeSurface(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host)
            ? Color.FromArgb(255, 250, 250, 252)
            : Color.FromArgb(255, 24, 24, 28));

    public static Brush CardBorder(FrameworkElement? host) =>
        GetBrush(host, "CardStrokeColorDefaultBrush", Color.FromArgb(255, 62, 62, 68), Color.FromArgb(255, 212, 212, 218));

    public static Brush DividerBrush(FrameworkElement? host) =>
        GetBrush(host, "DividerStrokeColorDefaultBrush", Color.FromArgb(255, 54, 54, 60), Color.FromArgb(255, 220, 220, 224));

    public static Brush PrimaryText(FrameworkElement? host) =>
        GetBrush(host, "TextFillColorPrimaryBrush", Colors.White, Color.FromArgb(255, 24, 24, 24));

    public static Brush SecondaryText(FrameworkElement? host) =>
        GetBrush(host, "TextFillColorSecondaryBrush", Color.FromArgb(255, 180, 180, 188), Color.FromArgb(255, 88, 88, 96));

    public static Brush AccentBrush(FrameworkElement? host) =>
        GetBrush(host, "AccentFillColorDefaultBrush", Color.FromArgb(255, 76, 194, 255), Color.FromArgb(255, 0, 103, 192));

    public static Brush AccentText(FrameworkElement? host) =>
        GetBrush(host, "AccentTextFillColorPrimaryBrush", Color.FromArgb(255, 118, 209, 255), Color.FromArgb(255, 0, 95, 184));

    // Semantic status colors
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

    public static Brush InfoForeground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 0, 95, 184) : Color.FromArgb(255, 118, 209, 255));

    public static Brush InfoBackground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(34, 0, 103, 192) : Color.FromArgb(48, 56, 139, 253));

    public static Brush PurpleForeground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(255, 126, 48, 180) : Color.FromArgb(255, 210, 162, 255));

    public static Brush PurpleBackground(FrameworkElement? host) =>
        new SolidColorBrush(IsLight(host) ? Color.FromArgb(34, 126, 48, 180) : Color.FromArgb(48, 163, 113, 247));

    public static (Brush Fg, Brush Bg) RegistryKindColors(FrameworkElement? host, string kind) => kind switch
    {
        "REG_SZ" => (InfoForeground(host), InfoBackground(host)),
        "REG_EXPAND_SZ" => (PurpleForeground(host), PurpleBackground(host)),
        "REG_DWORD" => (SuccessForeground(host), SuccessBackground(host)),
        "REG_QWORD" => (SuccessForeground(host), SuccessBackground(host)),
        "REG_BINARY" => (WarningForeground(host), WarningBackground(host)),
        "REG_MULTI_SZ" => (PurpleForeground(host), PurpleBackground(host)),
        _ => (SecondaryText(host), SubtleSurface(host))
    };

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
        bool monospace = false)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = foreground ?? SecondaryText(host)
        };
        if (monospace)
        {
            tb.FontFamily = MonospaceFont;
        }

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
            Padding = padding ?? new Thickness(10),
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
    /// Creates a monospace TextBox with AcceptsReturn configured BEFORE any .Text assignment.
    /// </summary>
    public static TextBox MakeMonospaceEditor(
        string placeholder,
        bool acceptsReturn = true,
        bool isReadOnly = false,
        double minHeight = 80)
    {
        var tb = new TextBox
        {
            AcceptsReturn = acceptsReturn,
            PlaceholderText = placeholder,
            IsReadOnly = isReadOnly,
            FontFamily = MonospaceFont,
            FontSize = 12,
            TextWrapping = acceptsReturn ? TextWrapping.NoWrap : TextWrapping.NoWrap,
            MinHeight = minHeight,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };

        if (acceptsReturn)
        {
            ScrollViewer.SetVerticalScrollBarVisibility(tb, ScrollBarVisibility.Auto);
            ScrollViewer.SetHorizontalScrollBarVisibility(tb, ScrollBarVisibility.Auto);
        }

        return tb;
    }

    /// <summary>
    /// Saves text using a single-dot FileSavePicker (.reg, .json, .csv, .env).
    /// </summary>
    public static async Task SaveTextWithPickerAsync(
        IExtensionContext context,
        string suggestedFileName,
        string fileTypeLabel,
        string singleDotExtension,
        string content)
    {
        try
        {
            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = suggestedFileName
            };
            // Critical WinUI 3 rule: single-dot extensions ONLY in FileSavePicker!
            picker.FileTypeChoices.Add(fileTypeLabel, [singleDotExtension]);

            if (context.MainWindowHandle != IntPtr.Zero)
            {
                InitializeWithWindow.Initialize(picker, context.MainWindowHandle);
            }

            StorageFile? file = await picker.PickSaveFileAsync();
            if (file is null)
            {
                return;
            }

            await File.WriteAllTextAsync(file.Path, content);
            context.Workbench.ShowNotification("Export Saved", $"Saved '{file.Name}'.", NotificationLevel.Success);
        }
        catch (Exception ex)
        {
            context.Logger.Error("WindowsSystem", "Failed to export file.", ex);
            context.Workbench.ShowNotification("Export Failed", ex.Message, NotificationLevel.Error);
        }
    }

    public static void RevealInExplorer(IExtensionContext context, string path, bool selectFile)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            string expanded = Environment.ExpandEnvironmentVariables(path);
            if (selectFile && File.Exists(expanded))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"/select,\"{expanded}\"",
                    UseShellExecute = true
                });
            }
            else if (Directory.Exists(expanded))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"\"{expanded}\"",
                    UseShellExecute = true
                });
            }
            else
            {
                context.Workbench.ShowNotification("Not Found", $"Path does not exist: {expanded}", NotificationLevel.Warning);
            }
        }
        catch (Exception ex)
        {
            context.Logger.Error("WindowsSystem", $"Failed to reveal '{path}' in File Explorer.", ex);
            context.Workbench.ShowNotification("Explorer Error", ex.Message, NotificationLevel.Error);
        }
    }
}
