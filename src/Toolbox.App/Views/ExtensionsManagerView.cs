using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Toolbox.App.Services;
using Toolbox.Contracts;

namespace Toolbox.App.Views;

internal sealed class ExtensionsManagerView : Grid
{
    private readonly ExtensionManager _extensionManager;
    private readonly ICommandRegistry _commandRegistry;
    private readonly ExtensionPackageService _packageService;
    private readonly WorkspaceProfileService _profileService;
    private readonly Func<FluentPalette> _getPalette;
    private readonly Action _openExtensionsFolder;
    private readonly Action _reloadExtensionsLive;
    private readonly Action _createExtensionWizard;
    private readonly Action _installPackage;
    private readonly Action<ExtensionDescriptor> _exportPackage;
    private readonly Action<ExtensionDescriptor> _uninstallExtension;
    private readonly Action<string, int> _moveExtensionOrder;

    private readonly TextBox _filterBox;
    private readonly ComboBox _profileCombo;
    private readonly StackPanel _listHost;
    private readonly StackPanel _searchPathsHost;

    private bool _suppressProfileSelection;

    public ExtensionsManagerView(
        ExtensionManager extensionManager,
        ICommandRegistry commandRegistry,
        ExtensionPackageService packageService,
        WorkspaceProfileService profileService,
        Func<FluentPalette> getPalette,
        Action openExtensionsFolder,
        Action reloadExtensionsLive,
        Action createExtensionWizard,
        Action installPackage,
        Action<ExtensionDescriptor> exportPackage,
        Action<ExtensionDescriptor> uninstallExtension,
        Action<string, int> moveExtensionOrder)
    {
        _extensionManager = extensionManager;
        _commandRegistry = commandRegistry;
        _packageService = packageService;
        _profileService = profileService;
        _getPalette = getPalette;
        _openExtensionsFolder = openExtensionsFolder;
        _reloadExtensionsLive = reloadExtensionsLive;
        _createExtensionWizard = createExtensionWizard;
        _installPackage = installPackage;
        _exportPackage = exportPackage;
        _uninstallExtension = uninstallExtension;
        _moveExtensionOrder = moveExtensionOrder;

        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Top toolbar: Filter + Profile Selector + Action buttons
        var topPanel = new StackPanel
        {
            Spacing = 7,
            Padding = new Thickness(12, 10, 12, 8)
        };

        _filterBox = new TextBox
        {
            PlaceholderText = "Filter extensions...",
            FontSize = 12.5
        };
        _filterBox.TextChanged += (_, _) => RebuildList();
        topPanel.Children.Add(_filterBox);

        // Workspace Profile switcher
        var profileRow = new Grid { ColumnSpacing = 6 };
        profileRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        profileRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var profLabel = new TextBlock
        {
            Text = "Profile:",
            FontSize = 11.5,
            Opacity = 0.78,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(profLabel, 0);
        profileRow.Children.Add(profLabel);

        _profileCombo = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            FontSize = 12
        };
        foreach (var profile in WorkspaceProfileService.BuiltInProfiles)
        {
            _profileCombo.Items.Add(profile.Name);
        }
        _profileCombo.SelectionChanged += (_, _) =>
        {
            if (_suppressProfileSelection) return;
            var idx = _profileCombo.SelectedIndex;
            if (idx >= 0 && idx < WorkspaceProfileService.BuiltInProfiles.Count)
            {
                _profileService.SetActiveProfile(WorkspaceProfileService.BuiltInProfiles[idx].Id);
            }
        };
        Grid.SetColumn(_profileCombo, 1);
        profileRow.Children.Add(_profileCombo);
        topPanel.Children.Add(profileRow);

        // Primary action buttons: + New | Install .tbx | Reload | Open Folder
        var primaryBtnGrid = new Grid { ColumnSpacing = 5 };
        primaryBtnGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        primaryBtnGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        primaryBtnGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        primaryBtnGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var createBtn = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Padding = new Thickness(6, 5, 6, 5),
            Content = CreateIconLabel("\uE710", "New")
        };
        ToolTipService.SetToolTip(createBtn, "Launch Create New Extension Scaffold Wizard");
        createBtn.Click += (_, _) => _createExtensionWizard();
        Grid.SetColumn(createBtn, 0);
        primaryBtnGrid.Children.Add(createBtn);

        var installBtn = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Padding = new Thickness(6, 5, 6, 5),
            Content = CreateIconLabel("\uE896", "Install .tbx")
        };
        ToolTipService.SetToolTip(installBtn, "Hot-Install Extension from .tbx / .zip package");
        installBtn.Click += (_, _) => _installPackage();
        Grid.SetColumn(installBtn, 1);
        primaryBtnGrid.Children.Add(installBtn);

        var reloadBtn = new Button
        {
            Padding = new Thickness(7, 5, 7, 5),
            Content = new FontIcon { FontFamily = ThemeHelper.IconFont, Glyph = "\uE72C", FontSize = 13 }
        };
        ToolTipService.SetToolTip(reloadBtn, "Hot-Reload All Extensions Live");
        reloadBtn.Click += (_, _) => _reloadExtensionsLive();
        Grid.SetColumn(reloadBtn, 2);
        primaryBtnGrid.Children.Add(reloadBtn);

        var openFolderBtn = new Button
        {
            Padding = new Thickness(7, 5, 7, 5),
            Content = new FontIcon { FontFamily = ThemeHelper.IconFont, Glyph = "\uE8B7", FontSize = 13 }
        };
        ToolTipService.SetToolTip(openFolderBtn, "Open Extensions Folder");
        openFolderBtn.Click += (_, _) => _openExtensionsFolder();
        Grid.SetColumn(openFolderBtn, 3);
        primaryBtnGrid.Children.Add(openFolderBtn);

        topPanel.Children.Add(primaryBtnGrid);

        Grid.SetRow(topPanel, 0);
        Children.Add(topPanel);

        // Extensions list
        _listHost = new StackPanel
        {
            Spacing = 9,
            Padding = new Thickness(12, 4, 12, 12)
        };

        var scroller = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _listHost
        };
        Grid.SetRow(scroller, 1);
        Children.Add(scroller);

        // Footer: search locations
        _searchPathsHost = new StackPanel
        {
            Spacing = 3,
            Padding = new Thickness(12, 6, 12, 8)
        };
        Grid.SetRow(_searchPathsHost, 2);
        Children.Add(_searchPathsHost);

        ActualThemeChanged += (_, _) => RebuildList();
        Loaded += (_, _) => RebuildList();
    }

    public void Refresh() => RebuildList();

    private void RebuildList()
    {
        var palette = _getPalette();
        _listHost.Children.Clear();
        _searchPathsHost.Children.Clear();

        // Sync active profile dropdown
        _suppressProfileSelection = true;
        var activeIdx = WorkspaceProfileService.BuiltInProfiles
            .ToList()
            .FindIndex(p => string.Equals(p.Id, _profileService.ActiveProfileId, StringComparison.OrdinalIgnoreCase));
        _profileCombo.SelectedIndex = activeIdx >= 0 ? activeIdx : 0;
        _suppressProfileSelection = false;

        var filter = _filterBox.Text?.Trim() ?? string.Empty;
        var allCommands = _commandRegistry.GetCommands()
            .ToDictionary(c => c.Id, StringComparer.OrdinalIgnoreCase);
        var allFileActions = _extensionManager.FileActions.GetAllActions();

        var extensions = _extensionManager.Extensions
            .Where(ext => string.IsNullOrEmpty(filter) ||
                ext.Manifest.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                ext.Manifest.Id.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                ext.Manifest.Description.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (extensions.Count == 0)
        {
            _listHost.Children.Add(new TextBlock
            {
                Text = _extensionManager.Extensions.Count == 0
                    ? "No extensions discovered. Click 'New' to scaffold one, 'Install .tbx' to import a package, or drop an extension folder into extensions/ and click Reload."
                    : "No extensions match your filter.",
                FontSize = 12.5,
                Foreground = palette.TextMuted,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(4, 12, 4, 12)
            });
        }
        else
        {
            foreach (var ext in extensions)
            {
                var fileActionCount = allFileActions.Count(a =>
                    string.Equals(a.ExtensionId, ext.Manifest.Id, StringComparison.OrdinalIgnoreCase));
                _listHost.Children.Add(BuildExtensionCard(palette, ext, allCommands, fileActionCount));
            }
        }

        _searchPathsHost.Children.Add(new TextBlock
        {
            Text = "DISCOVERY PATHS (LIVE HOT-RELOAD)",
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
            Foreground = palette.TextMuted
        });

        foreach (var dir in _extensionManager.SearchDirectories)
        {
            var tb = new TextBlock
            {
                Text = dir,
                FontSize = 10.5,
                FontFamily = ThemeHelper.MonospaceFont,
                Foreground = palette.TextMuted,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1
            };
            ToolTipService.SetToolTip(tb, dir);
            _searchPathsHost.Children.Add(tb);
        }
    }

    private UIElement BuildExtensionCard(
        FluentPalette palette,
        ExtensionDescriptor ext,
        Dictionary<string, CommandContribution> allCommands,
        int fileActionCount)
    {
        var card = new Border
        {
            Background = palette.CardBackground,
            BorderBrush = palette.CardBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(11, 9, 11, 9)
        };

        var stack = new StackPanel { Spacing = 7 };

        // Header row: icon + title/version + status badge
        var headerGrid = new Grid { ColumnSpacing = 9 };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var iconBorder = new Border
        {
            Width = 30,
            Height = 30,
            CornerRadius = new CornerRadius(6),
            Background = palette.AccentSubtleBackground,
            Child = new FontIcon
            {
                FontFamily = ThemeHelper.IconFont,
                Glyph = string.IsNullOrWhiteSpace(ext.Manifest.IconGlyph) ? "\uE74C" : ext.Manifest.IconGlyph,
                FontSize = 14,
                Foreground = palette.AccentBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        Grid.SetColumn(iconBorder, 0);
        headerGrid.Children.Add(iconBorder);

        var titleCol = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        titleCol.Children.Add(new TextBlock
        {
            Text = ext.Manifest.Name,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = palette.TextPrimary,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        titleCol.Children.Add(new TextBlock
        {
            Text = $"v{ext.Manifest.Version} • {ext.Manifest.Id}",
            FontSize = 10.5,
            FontFamily = ThemeHelper.MonospaceFont,
            Foreground = palette.TextMuted,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        Grid.SetColumn(titleCol, 1);
        headerGrid.Children.Add(titleCol);

        var (badgeText, badgeBg, badgeFg) = ext.Status switch
        {
            ExtensionLoadStatus.Loaded => ("Loaded", palette.SuccessBackground, palette.SuccessForeground),
            ExtensionLoadStatus.Disabled => ("Disabled", palette.NeutralBadgeBackground, palette.NeutralBadgeForeground),
            _ => ("Failed", palette.ErrorBackground, palette.ErrorForeground)
        };

        var statusBadge = new Border
        {
            Background = badgeBg,
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 2, 6, 2),
            VerticalAlignment = VerticalAlignment.Top,
            Child = new TextBlock
            {
                Text = badgeText,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = badgeFg
            }
        };
        Grid.SetColumn(statusBadge, 2);
        headerGrid.Children.Add(statusBadge);

        stack.Children.Add(headerGrid);

        if (!string.IsNullOrWhiteSpace(ext.Manifest.Description))
        {
            stack.Children.Add(new TextBlock
            {
                Text = ext.Manifest.Description,
                FontSize = 11.5,
                Foreground = palette.TextSecondary,
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 3,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }

        if (ext.Status == ExtensionLoadStatus.Failed && !string.IsNullOrWhiteSpace(ext.ErrorMessage))
        {
            stack.Children.Add(new Border
            {
                Background = palette.ErrorBackground,
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8, 5, 8, 5),
                Child = new TextBlock
                {
                    Text = ext.ErrorMessage,
                    FontSize = 11,
                    Foreground = palette.ErrorForeground,
                    TextWrapping = TextWrapping.Wrap
                }
            });
        }

        // Live Enable/Disable Toggle + Meta
        var toggleRow = new Grid();
        toggleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toggleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var metaStack = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        var inProfile = _profileService.ActiveProfile.IncludesExtension(ext.Manifest.Id);
        var isPinned = _profileService.IsPinned(ext.Manifest.Id);
        var railState = !inProfile ? "Hidden by Profile" : (isPinned ? "Pinned on Rail" : "Unpinned");

        metaStack.Children.Add(new TextBlock
        {
            Text = $"{railState}{(fileActionCount > 0 ? $" · {fileActionCount} menu" : "")}",
            FontSize = 10.5,
            Foreground = (inProfile && isPinned) ? palette.AccentBrush : palette.TextMuted
        });
        Grid.SetColumn(metaStack, 0);
        toggleRow.Children.Add(metaStack);

        var isEnabled = ext.Status == ExtensionLoadStatus.Loaded ||
                        (ext.Status == ExtensionLoadStatus.Failed && !_extensionManager.IsExtensionDisabled(ext.Manifest.Id));
        var toggle = new ToggleSwitch
        {
            IsOn = isEnabled,
            OnContent = "Active",
            OffContent = "Off",
            MinWidth = 0
        };
        var capturedId = ext.Manifest.Id;
        toggle.Toggled += (_, _) =>
        {
            _extensionManager.SetExtensionEnabledLive(capturedId, toggle.IsOn);
        };
        Grid.SetColumn(toggle, 1);
        toggleRow.Children.Add(toggle);
        stack.Children.Add(toggleRow);

        // Action Bar: Pin/Unpin | Move Up | Move Down | Export .tbx | Uninstall (if user-installed)
        var toolsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };

        var pinBtn = new Button
        {
            Padding = new Thickness(6, 3, 6, 3),
            Content = new FontIcon
            {
                FontFamily = ThemeHelper.IconFont,
                Glyph = isPinned ? "\uE718" : "\uE77A",
                FontSize = 11.5
            }
        };
        ToolTipService.SetToolTip(pinBtn, isPinned ? "Unpin from Activity Bar" : "Pin to Activity Bar");
        pinBtn.Click += (_, _) => _profileService.SetPinned(capturedId, !isPinned);
        toolsRow.Children.Add(pinBtn);

        var upBtn = new Button
        {
            Padding = new Thickness(6, 3, 6, 3),
            Content = new FontIcon { FontFamily = ThemeHelper.IconFont, Glyph = "\uE74A", FontSize = 11 }
        };
        ToolTipService.SetToolTip(upBtn, "Move Up in Activity Bar");
        upBtn.Click += (_, _) => _moveExtensionOrder(capturedId, -1);
        toolsRow.Children.Add(upBtn);

        var downBtn = new Button
        {
            Padding = new Thickness(6, 3, 6, 3),
            Content = new FontIcon { FontFamily = ThemeHelper.IconFont, Glyph = "\uE74B", FontSize = 11 }
        };
        ToolTipService.SetToolTip(downBtn, "Move Down in Activity Bar");
        downBtn.Click += (_, _) => _moveExtensionOrder(capturedId, 1);
        toolsRow.Children.Add(downBtn);

        if (ext.Status == ExtensionLoadStatus.Loaded)
        {
            var exportBtn = new Button
            {
                Padding = new Thickness(7, 3, 7, 3),
                Content = CreateIconLabel("\uEDE1", "Export .tbx", 11)
            };
            ToolTipService.SetToolTip(exportBtn, "Export this extension as a portable .tbx package");
            var capturedExt = ext;
            exportBtn.Click += (_, _) => _exportPackage(capturedExt);
            toolsRow.Children.Add(exportBtn);
        }

        if (_packageService.IsUserInstalledExtension(ext.Directory))
        {
            var uninstallBtn = new Button
            {
                Padding = new Thickness(7, 3, 7, 3),
                Content = CreateIconLabel("\uE74D", "Uninstall", 11)
            };
            ToolTipService.SetToolTip(uninstallBtn, "Unload and delete user-installed extension");
            var capturedExt = ext;
            uninstallBtn.Click += (_, _) => _uninstallExtension(capturedExt);
            toolsRow.Children.Add(uninstallBtn);
        }

        stack.Children.Add(toolsRow);

        // Contributed commands (compact)
        if (ext.ContributedCommandIds.Count > 0)
        {
            var cmdSection = new StackPanel { Spacing = 2 };
            cmdSection.Children.Add(new TextBlock
            {
                Text = $"COMMANDS ({ext.ContributedCommandIds.Count})",
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Foreground = palette.TextMuted
            });

            foreach (var cmdId in ext.ContributedCommandIds)
            {
                var label = allCommands.TryGetValue(cmdId, out var cmd)
                    ? (string.IsNullOrWhiteSpace(cmd.Category) ? cmd.Title : $"{cmd.Category}: {cmd.Title}")
                    : cmdId;

                var runBtn = new HyperlinkButton
                {
                    Content = label,
                    FontSize = 11.5,
                    Padding = new Thickness(4, 1, 4, 1)
                };
                ToolTipService.SetToolTip(runBtn, $"Run command: {cmdId}");
                var capturedCmdId = cmdId;
                runBtn.Click += async (_, _) =>
                {
                    try
                    {
                        await _commandRegistry.ExecuteCommandAsync(capturedCmdId);
                    }
                    catch
                    {
                        // Logged by CommandRegistry.
                    }
                };
                cmdSection.Children.Add(runBtn);
            }

            stack.Children.Add(cmdSection);
        }

        card.Child = stack;
        return card;
    }

    private static StackPanel CreateIconLabel(string glyph, string text, double fontSize = 12)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        sp.Children.Add(new FontIcon { FontFamily = ThemeHelper.IconFont, Glyph = glyph, FontSize = fontSize });
        sp.Children.Add(new TextBlock { Text = text, FontSize = fontSize, VerticalAlignment = VerticalAlignment.Center });
        return sp;
    }
}
