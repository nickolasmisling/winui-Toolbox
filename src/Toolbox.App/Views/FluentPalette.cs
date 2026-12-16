using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Toolbox.App.Views;

public enum WorkbenchThemeId
{
    DarkFluent = 0,
    LightFluent = 1,
    MidnightSlate = 2,
    HighContrastDark = 3,
    Classic98 = 4
}

internal sealed record FluentPalette(
    WorkbenchThemeId ThemeId,
    string DisplayName,
    ElementTheme BaseElementTheme,
    bool UseMicaBackdrop,
    SolidColorBrush RootBackground,
    SolidColorBrush ActivityBarBackground,
    SolidColorBrush SidebarBackground,
    SolidColorBrush StatusBarBackground,
    SolidColorBrush DividerBrush,
    SolidColorBrush CardBackground,
    SolidColorBrush CardAltBackground,
    SolidColorBrush CardBorder,
    SolidColorBrush SubtlePillBackground,
    SolidColorBrush CodeBackground,
    SolidColorBrush TextPrimary,
    SolidColorBrush TextSecondary,
    SolidColorBrush TextMuted,
    SolidColorBrush AccentBrush,
    SolidColorBrush AccentSubtleBackground,
    SolidColorBrush SuccessBackground,
    SolidColorBrush SuccessForeground,
    SolidColorBrush WarningBackground,
    SolidColorBrush WarningForeground,
    SolidColorBrush ErrorBackground,
    SolidColorBrush ErrorForeground,
    SolidColorBrush NeutralBadgeBackground,
    SolidColorBrush NeutralBadgeForeground)
{
    public static IReadOnlyList<FluentPalette> AllThemes =>
    [
        DarkFluent,
        LightFluent,
        MidnightSlate,
        HighContrastDark,
        Classic98
    ];

    public static WorkbenchThemeId ParseThemeId(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return WorkbenchThemeId.DarkFluent;
        }

        return name.Trim().ToLowerInvariant() switch
        {
            "light" or "light fluent" or "lightfluent" => WorkbenchThemeId.LightFluent,
            "midnight" or "midnight slate" or "midnightslate" => WorkbenchThemeId.MidnightSlate,
            "high contrast" or "high contrast dark" or "highcontrastdark" => WorkbenchThemeId.HighContrastDark,
            "classic98" or "classic 98" or "win98" => WorkbenchThemeId.Classic98,
            _ => WorkbenchThemeId.DarkFluent
        };
    }

    public static FluentPalette ForThemeId(WorkbenchThemeId id) => id switch
    {
        WorkbenchThemeId.LightFluent => LightFluent,
        WorkbenchThemeId.MidnightSlate => MidnightSlate,
        WorkbenchThemeId.HighContrastDark => HighContrastDark,
        WorkbenchThemeId.Classic98 => Classic98,
        _ => DarkFluent
    };

    public static FluentPalette ForTheme(ElementTheme theme) =>
        theme == ElementTheme.Light ? LightFluent : DarkFluent;

    public static FluentPalette DarkFluent { get; } = new(
        ThemeId: WorkbenchThemeId.DarkFluent,
        DisplayName: "Dark Fluent",
        BaseElementTheme: ElementTheme.Dark,
        UseMicaBackdrop: true,
        RootBackground: Solid(0x00, 0x00, 0x00, 0x00),
        ActivityBarBackground: Solid(0xB8, 0x1A, 0x1B, 0x1E),
        SidebarBackground: Solid(0xA6, 0x20, 0x21, 0x25),
        StatusBarBackground: Solid(0xCC, 0x18, 0x19, 0x1D),
        DividerBrush: Solid(0x2A, 0xFF, 0xFF, 0xFF),
        CardBackground: Solid(0xCC, 0x26, 0x26, 0x2B),
        CardAltBackground: Solid(0xB3, 0x1F, 0x1F, 0x24),
        CardBorder: Solid(0x38, 0xFF, 0xFF, 0xFF),
        SubtlePillBackground: Solid(0x22, 0xFF, 0xFF, 0xFF),
        CodeBackground: Solid(0xE0, 0x18, 0x18, 0x1D),
        TextPrimary: Solid(0xFF, 0xF3, 0xF3, 0xF5),
        TextSecondary: Solid(0xFF, 0xC2, 0xC5, 0xCE),
        TextMuted: Solid(0xFF, 0x8E, 0x93, 0x9F),
        AccentBrush: Solid(0xFF, 0x60, 0xCD, 0xFF),
        AccentSubtleBackground: Solid(0x28, 0x60, 0xCD, 0xFF),
        SuccessBackground: Solid(0x2E, 0x3F, 0xB9, 0x50),
        SuccessForeground: Solid(0xFF, 0x7E, 0xE7, 0x87),
        WarningBackground: Solid(0x30, 0xD2, 0x99, 0x22),
        WarningForeground: Solid(0xFF, 0xF2, 0xCC, 0x60),
        ErrorBackground: Solid(0x34, 0xF8, 0x51, 0x49),
        ErrorForeground: Solid(0xFF, 0xFF, 0x8B, 0x85),
        NeutralBadgeBackground: Solid(0x26, 0xFF, 0xFF, 0xFF),
        NeutralBadgeForeground: Solid(0xFF, 0xB8, 0xBC, 0xC6));

    public static FluentPalette LightFluent { get; } = new(
        ThemeId: WorkbenchThemeId.LightFluent,
        DisplayName: "Light Fluent",
        BaseElementTheme: ElementTheme.Light,
        UseMicaBackdrop: true,
        RootBackground: Solid(0x00, 0x00, 0x00, 0x00),
        ActivityBarBackground: Solid(0xCC, 0xEC, 0xEF, 0xF4),
        SidebarBackground: Solid(0xC2, 0xF5, 0xF7, 0xFA),
        StatusBarBackground: Solid(0xD8, 0xEA, 0xEE, 0xF3),
        DividerBrush: Solid(0x22, 0x00, 0x00, 0x00),
        CardBackground: Solid(0xE8, 0xFF, 0xFF, 0xFF),
        CardAltBackground: Solid(0xD6, 0xF6, 0xF7, 0xFA),
        CardBorder: Solid(0x22, 0x00, 0x00, 0x00),
        SubtlePillBackground: Solid(0x12, 0x00, 0x00, 0x00),
        CodeBackground: Solid(0xFF, 0xF2, 0xF4, 0xF8),
        TextPrimary: Solid(0xFF, 0x19, 0x1B, 0x1F),
        TextSecondary: Solid(0xFF, 0x4A, 0x4F, 0x5A),
        TextMuted: Solid(0xFF, 0x6E, 0x74, 0x82),
        AccentBrush: Solid(0xFF, 0x00, 0x5F, 0xB8),
        AccentSubtleBackground: Solid(0x1C, 0x00, 0x5F, 0xB8),
        SuccessBackground: Solid(0x24, 0x1A, 0x7F, 0x37),
        SuccessForeground: Solid(0xFF, 0x11, 0x63, 0x29),
        WarningBackground: Solid(0x2A, 0x9A, 0x67, 0x00),
        WarningForeground: Solid(0xFF, 0x7D, 0x4E, 0x00),
        ErrorBackground: Solid(0x24, 0xCF, 0x22, 0x2E),
        ErrorForeground: Solid(0xFF, 0xA4, 0x0E, 0x26),
        NeutralBadgeBackground: Solid(0x14, 0x00, 0x00, 0x00),
        NeutralBadgeForeground: Solid(0xFF, 0x52, 0x58, 0x66));

    public static FluentPalette MidnightSlate { get; } = new(
        ThemeId: WorkbenchThemeId.MidnightSlate,
        DisplayName: "Midnight Slate",
        BaseElementTheme: ElementTheme.Dark,
        UseMicaBackdrop: false,
        RootBackground: Solid(0xFF, 0x0F, 0x17, 0x2A),
        ActivityBarBackground: Solid(0xFF, 0x0B, 0x11, 0x20),
        SidebarBackground: Solid(0xFF, 0x13, 0x1C, 0x31),
        StatusBarBackground: Solid(0xFF, 0x0B, 0x11, 0x20),
        DividerBrush: Solid(0x40, 0x7D, 0xA2, 0xD8),
        CardBackground: Solid(0xFF, 0x1E, 0x29, 0x3B),
        CardAltBackground: Solid(0xFF, 0x17, 0x21, 0x33),
        CardBorder: Solid(0x4D, 0x7D, 0xA2, 0xD8),
        SubtlePillBackground: Solid(0x2E, 0x94, 0xA3, 0xB8),
        CodeBackground: Solid(0xFF, 0x0B, 0x12, 0x22),
        TextPrimary: Solid(0xFF, 0xF1, 0xF5, 0xF9),
        TextSecondary: Solid(0xFF, 0xCB, 0xD5, 0xE1),
        TextMuted: Solid(0xFF, 0x94, 0xA3, 0xB8),
        AccentBrush: Solid(0xFF, 0x38, 0xBD, 0xF8),
        AccentSubtleBackground: Solid(0x2B, 0x38, 0xBD, 0xF8),
        SuccessBackground: Solid(0x2E, 0x22, 0xC5, 0x5E),
        SuccessForeground: Solid(0xFF, 0x86, 0xEF, 0xAC),
        WarningBackground: Solid(0x30, 0xF5, 0x9E, 0x0B),
        WarningForeground: Solid(0xFF, 0xFD, 0xE6, 0x8A),
        ErrorBackground: Solid(0x34, 0xEF, 0x44, 0x44),
        ErrorForeground: Solid(0xFF, 0xFC, 0xA5, 0xA5),
        NeutralBadgeBackground: Solid(0x2A, 0x94, 0xA3, 0xB8),
        NeutralBadgeForeground: Solid(0xFF, 0xCB, 0xD5, 0xE1));

    public static FluentPalette HighContrastDark { get; } = new(
        ThemeId: WorkbenchThemeId.HighContrastDark,
        DisplayName: "High Contrast Dark",
        BaseElementTheme: ElementTheme.Dark,
        UseMicaBackdrop: false,
        RootBackground: Solid(0xFF, 0x00, 0x00, 0x00),
        ActivityBarBackground: Solid(0xFF, 0x05, 0x05, 0x05),
        SidebarBackground: Solid(0xFF, 0x0A, 0x0A, 0x0A),
        StatusBarBackground: Solid(0xFF, 0x05, 0x05, 0x05),
        DividerBrush: Solid(0xFF, 0x6F, 0xC3, 0xDF),
        CardBackground: Solid(0xFF, 0x0E, 0x0E, 0x10),
        CardAltBackground: Solid(0xFF, 0x06, 0x06, 0x08),
        CardBorder: Solid(0xCC, 0xFF, 0xFF, 0xFF),
        SubtlePillBackground: Solid(0x33, 0xFF, 0xFF, 0xFF),
        CodeBackground: Solid(0xFF, 0x00, 0x00, 0x00),
        TextPrimary: Solid(0xFF, 0xFF, 0xFF, 0xFF),
        TextSecondary: Solid(0xFF, 0xE8, 0xEA, 0xF0),
        TextMuted: Solid(0xFF, 0xC2, 0xCB, 0xD6),
        AccentBrush: Solid(0xFF, 0xFF, 0xD7, 0x00),
        AccentSubtleBackground: Solid(0x38, 0xFF, 0xD7, 0x00),
        SuccessBackground: Solid(0x40, 0x00, 0xE6, 0x76),
        SuccessForeground: Solid(0xFF, 0x7C, 0xFF, 0xB2),
        WarningBackground: Solid(0x45, 0xFF, 0xD6, 0x00),
        WarningForeground: Solid(0xFF, 0xFF, 0xEA, 0x00),
        ErrorBackground: Solid(0x4A, 0xFF, 0x52, 0x52),
        ErrorForeground: Solid(0xFF, 0xFF, 0x9E, 0x9E),
        NeutralBadgeBackground: Solid(0x3A, 0xFF, 0xFF, 0xFF),
        NeutralBadgeForeground: Solid(0xFF, 0xFF, 0xFF, 0xFF));

    public static FluentPalette Classic98 { get; } = new(
        ThemeId: WorkbenchThemeId.Classic98,
        DisplayName: "Classic98",
        BaseElementTheme: ElementTheme.Light,
        UseMicaBackdrop: false,
        RootBackground: Solid(0xFF, 0xD4, 0xD0, 0xC8),
        ActivityBarBackground: Solid(0xFF, 0xC0, 0xC0, 0xC0),
        SidebarBackground: Solid(0xFF, 0xD4, 0xD0, 0xC8),
        StatusBarBackground: Solid(0xFF, 0xC0, 0xC0, 0xC0),
        DividerBrush: Solid(0xFF, 0x80, 0x80, 0x80),
        CardBackground: Solid(0xFF, 0xEC, 0xE9, 0xD8),
        CardAltBackground: Solid(0xFF, 0xD4, 0xD0, 0xC8),
        CardBorder: Solid(0xFF, 0x80, 0x80, 0x80),
        SubtlePillBackground: Solid(0xFF, 0xC0, 0xC0, 0xC0),
        CodeBackground: Solid(0xFF, 0xFF, 0xFF, 0xFF),
        TextPrimary: Solid(0xFF, 0x00, 0x00, 0x00),
        TextSecondary: Solid(0xFF, 0x22, 0x22, 0x22),
        TextMuted: Solid(0xFF, 0x4E, 0x4E, 0x4E),
        AccentBrush: Solid(0xFF, 0x00, 0x00, 0x80),
        AccentSubtleBackground: Solid(0x28, 0x00, 0x00, 0x80),
        SuccessBackground: Solid(0x26, 0x00, 0x80, 0x00),
        SuccessForeground: Solid(0xFF, 0x00, 0x5A, 0x00),
        WarningBackground: Solid(0x32, 0x80, 0x60, 0x00),
        WarningForeground: Solid(0xFF, 0x6B, 0x4C, 0x00),
        ErrorBackground: Solid(0x28, 0xA8, 0x00, 0x00),
        ErrorForeground: Solid(0xFF, 0x8B, 0x00, 0x00),
        NeutralBadgeBackground: Solid(0xFF, 0xC0, 0xC0, 0xC0),
        NeutralBadgeForeground: Solid(0xFF, 0x1A, 0x1A, 0x1A));

    private static SolidColorBrush Solid(byte a, byte r, byte g, byte b) =>
        new(Color.FromArgb(a, r, g, b));
}
