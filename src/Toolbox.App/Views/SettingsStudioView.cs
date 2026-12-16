using System.Diagnostics;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Toolbox.App.Services;

namespace Toolbox.App.Views;

internal sealed class SettingsStudioView : UserControl
{
    private readonly JsonSettingsStore _settingsStore;
    private readonly ExtensionManager _extensionManager;
    private readonly WorkspaceProfileService _profileService;
    private readonly Func<FluentPalette> _getCurrentPalette;
    private readonly Func<int> _getEditorFontSize;
    private readonly Func<bool> _getSidebarOnRight;
    private readonly Func<bool> _getAutoRestoreLayout;
    private readonly Action<WorkbenchThemeId> _onThemeSelected;
    private readonly Action<int> _onFontSizeChanged;
    private readonly Action<bool> _onSidebarSideChanged;
    private readonly Action<bool> _onAutoRestoreChanged;
    private readonly Action _onToggleSplit;
    private readonly Action _onReloadExtensions;
    private readonly Action _onOpenExtensionsFolder;
    private readonly Action _onInstallPackage;

    private readonly StackPanel _rootStack;

    public SettingsStudioView(
        JsonSettingsStore settingsStore,
        ExtensionManager extensionManager,
        WorkspaceProfileService profileService,
        Func<FluentPalette> getCurrentPalette,
        Func<int> getEditorFontSize,
        Func<bool> getSidebarOnRight,
        Func<bool> getAutoRestoreLayout,
        Action<WorkbenchThemeId> onThemeSelected,
        Action<int> onFontSizeChanged,
        Action<bool> onSidebarSideChanged,
        Action<bool> onAutoRestoreChanged,
        Action onToggleSplit,
        Action onReloadExtensions,
        Action onOpenExtensionsFolder,
        Action onInstallPackage)
    {
        _settingsStore = settingsStore;
        _extensionManager = extensionManager;
        _profileService = profileService;
        _getCurrentPalette = getCurrentPalette;
        _getEditorFontSize = getEditorFontSize;
        _getSidebarOnRight = getSidebarOnRight;
        _getAutoRestoreLayout = getAutoRestoreLayout;
        _onThemeSelected = onThemeSelected;
        _onFontSizeChanged = onFontSizeChanged;
        _onSidebarSideChanged = onSidebarSideChanged;
        _onAutoRestoreChanged = onAutoRestoreChanged;
        _onToggleSplit = onToggleSplit;
        _onReloadExtensions = onReloadExtensions;
        _onOpenExtensionsFolder = onOpenExtensionsFolder;
        _onInstallPackage = onInstallPackage;

        _rootStack = new StackPanel
        {
            Spacing = 22,
            Padding = new Thickness(32, 26, 32, 36),
            MaxWidth = 980,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };

        Content = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _rootStack
        };

        ActualThemeChanged += (_, _) => Rebuild();
        Loaded += (_, _) => Rebuild();
    }

    public void Refresh() => Rebuild();

    private void Rebuild()
    {
        var palette = _getCurrentPalette();
        _rootStack.Children.Clear();

        // Header
        var headerStack = new StackPanel { Spacing = 4 };
        headerStack.Children.Add(new TextBlock
        {
            Text = "Settings & Theme Studio",
            FontSize = 24,
            FontWeight = FontWeights.SemiBold,
            Foreground = palette.TextPrimary
        });
        headerStack.Children.Add(new TextBlock
        {
            Text = "Customize workbench appearance, layout preferences, extension discovery paths, and inspect persisted extension settings.",
            FontSize = 13,
            Foreground = palette.TextSecondary,
            TextWrapping = TextWrapping.Wrap
        });
        _rootStack.Children.Add(headerStack);

        // 1. Theme Studio Swatch Grid
        _rootStack.Children.Add(BuildThemeStudioSection(palette));

        // 2. Workspace Profiles & Activity Bar Presets
        _rootStack.Children.Add(BuildWorkspaceProfilesSection(palette));

        // 3. Workbench Layout & Editor Preferences
        _rootStack.Children.Add(BuildLayoutSection(palette));

        // 4. Extension Discovery Paths & Packaging
        _rootStack.Children.Add(BuildDiscoverySection(palette));

        // 5. Per-Extension Settings Inspector
        _rootStack.Children.Add(BuildSettingsInspectorSection(palette));
    }

    private FrameworkElement BuildWorkspaceProfilesSection(FluentPalette palette)
    {
        var card = CreateCard(palette);
        var stack = new StackPanel { Spacing = 12 };

        var topRow = new Grid();
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var headerCol = new StackPanel { Spacing = 2 };
        headerCol.Children.Add(new TextBlock
        {
            Text = "Workspace Profiles & Activity Bar",
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Foreground = palette.TextPrimary
        });
        headerCol.Children.Add(new TextBlock
        {
            Text = "Focus the Activity Bar rail on a curated toolset without disabling any extension commands.",
            FontSize = 12,
            Foreground = palette.TextSecondary
        });
        Grid.SetColumn(headerCol, 0);
        topRow.Children.Add(headerCol);

        var resetBtn = new Button { Content = "Reset Pins & Order", VerticalAlignment = VerticalAlignment.Center };
        resetBtn.Click += (_, _) =>
        {
            _profileService.ResetOrderAndPins();
            Rebuild();
        };
        Grid.SetColumn(resetBtn, 1);
        topRow.Children.Add(resetBtn);
        stack.Children.Add(topRow);

        var grid = new Grid { ColumnSpacing = 10, RowSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var profileRowCount = (WorkspaceProfileService.BuiltInProfiles.Count + 1) / 2;
        for (var r = 0; r < profileRowCount; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }

        var loadedCount = _extensionManager.Extensions.Count(e => e.Status == Toolbox.Contracts.ExtensionLoadStatus.Loaded);
        for (var i = 0; i < WorkspaceProfileService.BuiltInProfiles.Count; i++)
        {
            var profile = WorkspaceProfileService.BuiltInProfiles[i];
            var isSelected = string.Equals(profile.Id, _profileService.ActiveProfileId, StringComparison.OrdinalIgnoreCase);

            var box = new Border
            {
                Background = palette.CardAltBackground,
                BorderBrush = isSelected ? palette.AccentBrush : palette.CardBorder,
                BorderThickness = new Thickness(isSelected ? 2 : 1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(12, 10, 12, 10)
            };

            var bStack = new StackPanel { Spacing = 4 };
            var titleRow = new Grid();
            titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var title = new TextBlock
            {
                Text = profile.IncludesAll ? $"{profile.Name} ({loadedCount})" : profile.Name,
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = palette.TextPrimary
            };
            Grid.SetColumn(title, 0);
            titleRow.Children.Add(title);

            var pill = new Border
            {
                Background = isSelected ? palette.AccentSubtleBackground : palette.SubtlePillBackground,
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 1, 6, 2),
                Child = new TextBlock
                {
                    Text = isSelected ? "Active" : "Select",
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = isSelected ? palette.AccentBrush : palette.TextMuted
                }
            };
            Grid.SetColumn(pill, 1);
            titleRow.Children.Add(pill);

            bStack.Children.Add(titleRow);
            bStack.Children.Add(new TextBlock
            {
                Text = profile.Description,
                FontSize = 11.5,
                Foreground = palette.TextSecondary,
                TextWrapping = TextWrapping.Wrap
            });
            box.Child = bStack;

            var btn = new Button
            {
                Content = box,
                Padding = new Thickness(0),
                Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            var capturedProfileId = profile.Id;
            btn.Click += (_, _) =>
            {
                _profileService.SetActiveProfile(capturedProfileId);
                Rebuild();
            };

            Grid.SetRow(btn, i / 2);
            Grid.SetColumn(btn, i % 2);
            grid.Children.Add(btn);
        }

        stack.Children.Add(grid);
        card.Child = stack;
        return card;
    }

    private FrameworkElement BuildThemeStudioSection(FluentPalette activePalette)
    {
        var card = CreateCard(activePalette);
        var stack = new StackPanel { Spacing = 14 };

        stack.Children.Add(new TextBlock
        {
            Text = "Theme Studio",
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Foreground = activePalette.TextPrimary
        });

        var grid = new Grid { ColumnSpacing = 12, RowSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var themeRowCount = (FluentPalette.AllThemes.Count + 1) / 2;
        for (var r = 0; r < themeRowCount; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }

        for (var i = 0; i < FluentPalette.AllThemes.Count; i++)
        {
            var theme = FluentPalette.AllThemes[i];
            var isSelected = theme.ThemeId == activePalette.ThemeId;

            var swatch = new Border
            {
                Background = theme.CardBackground,
                BorderBrush = isSelected ? activePalette.AccentBrush : theme.CardBorder,
                BorderThickness = new Thickness(isSelected ? 2 : 1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14, 12, 14, 12)
            };

            var swatchStack = new StackPanel { Spacing = 10 };

            // Miniature window chrome preview strip
            var previewGrid = new Grid { Height = 26, ColumnSpacing = 4 };
            previewGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
            previewGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
            previewGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var pAct = new Border { Background = theme.ActivityBarBackground, CornerRadius = new CornerRadius(3), BorderBrush = theme.CardBorder, BorderThickness = new Thickness(1) };
            Grid.SetColumn(pAct, 0);
            previewGrid.Children.Add(pAct);

            var pSide = new Border { Background = theme.SidebarBackground, CornerRadius = new CornerRadius(3), BorderBrush = theme.CardBorder, BorderThickness = new Thickness(1) };
            Grid.SetColumn(pSide, 1);
            previewGrid.Children.Add(pSide);

            var pMain = new Border
            {
                Background = theme.CodeBackground,
                CornerRadius = new CornerRadius(3),
                BorderBrush = theme.AccentBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(6, 0, 6, 0),
                Child = new TextBlock
                {
                    Text = theme.UseMicaBackdrop ? "Mica" : "Solid",
                    FontSize = 10,
                    Foreground = theme.AccentBrush,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            Grid.SetColumn(pMain, 2);
            previewGrid.Children.Add(pMain);

            swatchStack.Children.Add(previewGrid);

            var footerRow = new Grid();
            footerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var nameBlock = new TextBlock
            {
                Text = theme.DisplayName,
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = theme.TextPrimary,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(nameBlock, 0);
            footerRow.Children.Add(nameBlock);

            var badge = new Border
            {
                Background = isSelected ? theme.AccentSubtleBackground : theme.SubtlePillBackground,
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(7, 2, 7, 2),
                Child = new TextBlock
                {
                    Text = isSelected ? "Active" : "Apply",
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = isSelected ? theme.AccentBrush : theme.TextSecondary
                }
            };
            Grid.SetColumn(badge, 1);
            footerRow.Children.Add(badge);

            swatchStack.Children.Add(footerRow);
            swatch.Child = swatchStack;

            var btn = new Button
            {
                Content = swatch,
                Padding = new Thickness(0),
                Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            var capturedThemeId = theme.ThemeId;
            btn.Click += (_, _) =>
            {
                _onThemeSelected(capturedThemeId);
                Rebuild();
            };

            Grid.SetRow(btn, i / 2);
            Grid.SetColumn(btn, i % 2);
            grid.Children.Add(btn);
        }

        stack.Children.Add(grid);
        card.Child = stack;
        return card;
    }

    private FrameworkElement BuildLayoutSection(FluentPalette palette)
    {
        var card = CreateCard(palette);
        var stack = new StackPanel { Spacing = 14 };

        stack.Children.Add(new TextBlock
        {
            Text = "Workbench & Editor Preferences",
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Foreground = palette.TextPrimary
        });

        // Editor Font Size
        var fontSizeRow = CreateSettingRow(palette, "Output & Monospace Font Size", "Applied to the Output Panel and host code snippets.");
        var fontSizeControl = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        var fontValText = new TextBlock
        {
            Text = $"{_getEditorFontSize()} px",
            FontFamily = ThemeHelper.MonospaceFont,
            FontSize = 12.5,
            Foreground = palette.TextPrimary,
            VerticalAlignment = VerticalAlignment.Center,
            MinWidth = 42
        };
        var slider = new Slider
        {
            Minimum = 10,
            Maximum = 20,
            StepFrequency = 1,
            Width = 160,
            Value = _getEditorFontSize(),
            VerticalAlignment = VerticalAlignment.Center
        };
        slider.ValueChanged += (_, args) =>
        {
            var size = (int)Math.Round(args.NewValue);
            fontValText.Text = $"{size} px";
            _onFontSizeChanged(size);
        };
        fontSizeControl.Children.Add(slider);
        fontSizeControl.Children.Add(fontValText);
        Grid.SetColumn(fontSizeControl, 1);
        fontSizeRow.Children.Add(fontSizeControl);
        stack.Children.Add(fontSizeRow);

        // Sidebar Position (Left / Right)
        var posRow = CreateSettingRow(palette, "Sidebar Position", "Dock the Activity Bar and collapsible Sidebar on the left or right edge.");
        var posCombo = new ComboBox
        {
            MinWidth = 140,
            SelectedIndex = _getSidebarOnRight() ? 1 : 0
        };
        posCombo.Items.Add("Left");
        posCombo.Items.Add("Right");
        posCombo.SelectionChanged += (_, _) =>
        {
            _onSidebarSideChanged(posCombo.SelectedIndex == 1);
        };
        Grid.SetColumn(posCombo, 1);
        posRow.Children.Add(posCombo);
        stack.Children.Add(posRow);

        // Auto-restore layout
        var restoreRow = CreateSettingRow(palette, "Auto-Restore Workspace Session", "Persist and restore sidebar state, width, split pane, and active tool on launch.");
        var restoreToggle = new ToggleSwitch
        {
            IsOn = _getAutoRestoreLayout(),
            OnContent = "Enabled",
            OffContent = "Disabled",
            MinWidth = 0
        };
        restoreToggle.Toggled += (_, _) => _onAutoRestoreChanged(restoreToggle.IsOn);
        Grid.SetColumn(restoreToggle, 1);
        restoreRow.Children.Add(restoreToggle);
        stack.Children.Add(restoreRow);

        // Split Pane Action
        var splitRow = CreateSettingRow(palette, "Side-by-Side Split Workbench", "Toggle the right split editor pane (Ctrl+\\) to work with two tools at once.");
        var splitBtn = new Button { Content = "Toggle Split Pane (Ctrl+\\)" };
        splitBtn.Click += (_, _) => _onToggleSplit();
        Grid.SetColumn(splitBtn, 1);
        splitRow.Children.Add(splitBtn);
        stack.Children.Add(splitRow);

        card.Child = stack;
        return card;
    }

    private FrameworkElement BuildDiscoverySection(FluentPalette palette)
    {
        var card = CreateCard(palette);
        var stack = new StackPanel { Spacing = 12 };

        var topRow = new Grid();
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var heading = new TextBlock
        {
            Text = "Extension Discovery Paths",
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Foreground = palette.TextPrimary,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(heading, 0);
        topRow.Children.Add(heading);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var installBtn = new Button { Content = "Install .tbx / .zip..." };
        installBtn.Click += (_, _) => _onInstallPackage();
        actions.Children.Add(installBtn);

        var reloadBtn = new Button { Content = "Reload Extensions Live" };
        reloadBtn.Click += (_, _) => _onReloadExtensions();
        actions.Children.Add(reloadBtn);

        var folderBtn = new Button { Content = "Open Extensions Folder" };
        folderBtn.Click += (_, _) => _onOpenExtensionsFolder();
        actions.Children.Add(folderBtn);

        Grid.SetColumn(actions, 1);
        topRow.Children.Add(actions);
        stack.Children.Add(topRow);

        foreach (var dir in _extensionManager.SearchDirectories)
        {
            var exists = Directory.Exists(dir);
            var row = new Border
            {
                Background = palette.CodeBackground,
                BorderBrush = palette.CardBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 8, 12, 8)
            };

            var rowGrid = new Grid { ColumnSpacing = 10 };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var pathBlock = new TextBlock
            {
                Text = dir,
                FontFamily = ThemeHelper.MonospaceFont,
                FontSize = 12,
                Foreground = palette.TextPrimary,
                IsTextSelectionEnabled = true,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(pathBlock, 0);
            rowGrid.Children.Add(pathBlock);

            var statusPill = new Border
            {
                Background = exists ? palette.SuccessBackground : palette.NeutralBadgeBackground,
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(7, 2, 7, 2),
                Child = new TextBlock
                {
                    Text = exists ? "Active" : "Not Created",
                    FontSize = 11,
                    Foreground = exists ? palette.SuccessForeground : palette.NeutralBadgeForeground
                }
            };
            Grid.SetColumn(statusPill, 1);
            rowGrid.Children.Add(statusPill);

            row.Child = rowGrid;
            stack.Children.Add(row);
        }

        card.Child = stack;
        return card;
    }

    private FrameworkElement BuildSettingsInspectorSection(FluentPalette palette)
    {
        var card = CreateCard(palette);
        var stack = new StackPanel { Spacing = 12 };

        var headerGrid = new Grid();
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleCol = new StackPanel { Spacing = 2 };
        titleCol.Children.Add(new TextBlock
        {
            Text = "Persisted Host & Extension Settings",
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Foreground = palette.TextPrimary
        });
        titleCol.Children.Add(new TextBlock
        {
            Text = _settingsStore.SettingsFilePath,
            FontFamily = ThemeHelper.MonospaceFont,
            FontSize = 11.5,
            Foreground = palette.TextMuted
        });
        Grid.SetColumn(titleCol, 0);
        headerGrid.Children.Add(titleCol);

        var btns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        var refreshBtn = new Button { Content = "Refresh" };
        refreshBtn.Click += (_, _) => Rebuild();
        btns.Children.Add(refreshBtn);

        var openJsonBtn = new Button { Content = "Open settings.json" };
        openJsonBtn.Click += (_, _) =>
        {
            try
            {
                if (File.Exists(_settingsStore.SettingsFilePath))
                {
                    Process.Start(new ProcessStartInfo(_settingsStore.SettingsFilePath) { UseShellExecute = true });
                }
                else
                {
                    var dir = Path.GetDirectoryName(_settingsStore.SettingsFilePath);
                    if (!string.IsNullOrEmpty(dir))
                    {
                        Directory.CreateDirectory(dir);
                        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
                    }
                }
            }
            catch
            {
                // Ignore OS open failures.
            }
        };
        btns.Children.Add(openJsonBtn);
        Grid.SetColumn(btns, 1);
        headerGrid.Children.Add(btns);
        stack.Children.Add(headerGrid);

        var snapshot = _settingsStore.GetAllSettingsSnapshot();
        if (snapshot.Count == 0)
        {
            stack.Children.Add(new TextBlock
            {
                Text = "No persisted settings recorded yet.",
                FontSize = 12.5,
                Foreground = palette.TextMuted
            });
        }
        else
        {
            foreach (var (sectionId, entries) in snapshot)
            {
                var sectionBorder = new Border
                {
                    Background = palette.CodeBackground,
                    BorderBrush = palette.CardBorder,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(12, 10, 12, 10)
                };

                var secStack = new StackPanel { Spacing = 4 };
                secStack.Children.Add(new TextBlock
                {
                    Text = sectionId,
                    FontFamily = ThemeHelper.MonospaceFont,
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = palette.AccentBrush
                });

                foreach (var (key, val) in entries)
                {
                    var kv = new TextBlock
                    {
                        Text = $"  {key}: {(val.Length > 140 ? val[..140] + "…" : val)}",
                        FontFamily = ThemeHelper.MonospaceFont,
                        FontSize = 11.5,
                        Foreground = palette.TextSecondary,
                        TextWrapping = TextWrapping.Wrap,
                        IsTextSelectionEnabled = true
                    };
                    secStack.Children.Add(kv);
                }

                sectionBorder.Child = secStack;
                stack.Children.Add(sectionBorder);
            }
        }

        card.Child = stack;
        return card;
    }

    private static Border CreateCard(FluentPalette palette) => new()
    {
        Background = palette.CardBackground,
        BorderBrush = palette.CardBorder,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(20, 18, 20, 18)
    };

    private static Grid CreateSettingRow(FluentPalette palette, string title, string subtitle)
    {
        var grid = new Grid { ColumnSpacing = 16 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var textCol = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        textCol.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 13.5,
            FontWeight = FontWeights.Medium,
            Foreground = palette.TextPrimary
        });
        textCol.Children.Add(new TextBlock
        {
            Text = subtitle,
            FontSize = 12,
            Foreground = palette.TextSecondary,
            TextWrapping = TextWrapping.Wrap
        });
        Grid.SetColumn(textCol, 0);
        grid.Children.Add(textCol);

        return grid;
    }
}
