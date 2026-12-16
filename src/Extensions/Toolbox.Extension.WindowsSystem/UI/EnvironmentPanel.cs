using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Toolbox.Contracts;
using Toolbox.Extension.WindowsSystem.Core;

namespace Toolbox.Extension.WindowsSystem.UI;

internal enum EnvSubTab
{
    Process = 0,
    User = 1,
    Machine = 2,
    PathInspector = 3,
    StudioProfiles = 4
}

/// <summary>
/// Mode 5: Environment Variable &amp; PATH Manager.
/// Scope tabs: Process / User / Machine / PATH Inspector / Studio Profiles.
/// Includes live variable filtering, PATH validation pills (Exists / Missing / Duplicate),
/// .env / JSON export, and persisted named Studio Override Profiles (non-destructive).
/// </summary>
internal sealed class EnvironmentPanel : UserControl
{
    private const string ProfilesSettingsKey = "studioEnvProfilesJson";

    private readonly IExtensionContext _context;
    private readonly EnvironmentManagerService _envService;

    private EnvSubTab _activeSubTab = EnvSubTab.Process;
    private EnvVarScope _pathScope = EnvVarScope.Process;
    private IReadOnlyList<EnvVarEntry> _currentVariables = Array.Empty<EnvVarEntry>();
    private IReadOnlyList<EnvVarEntry> _filteredVariables = Array.Empty<EnvVarEntry>();
    private IReadOnlyList<PathEntryInfo> _pathEntries = Array.Empty<PathEntryInfo>();
    private List<StudioEnvProfile> _profiles;
    private StudioEnvProfile? _selectedProfile;
    private bool _suppressProfileUi;

    private readonly Dictionary<EnvSubTab, Button> _subTabButtons = new();
    private readonly TextBox _filterBox;
    private readonly Border _countBadgeHost;
    private readonly ComboBox _pathScopeCombo;
    private readonly Button _exportDotEnvBtn;
    private readonly Button _exportJsonBtn;

    // Variables view
    private readonly Grid _variablesView;
    private readonly StackPanel _variablesRowsPanel;

    // PATH Inspector view
    private readonly Grid _pathInspectorView;
    private readonly StackPanel _pathSummaryPills;
    private readonly StackPanel _pathRowsPanel;

    // Studio Profiles view
    private readonly Grid _profilesView;
    private readonly StackPanel _profileListPanel;
    private readonly TextBox _profileNameBox;
    private readonly TextBox _profileDescBox;
    private readonly StackPanel _profileOverridesPanel;
    private readonly TextBox _profilePreviewBox;

    public EnvironmentPanel(IExtensionContext context, EnvironmentManagerService envService)
    {
        _context = context;
        _envService = envService;

        string? savedJson = _context.Settings.Get<string>(_context.ExtensionId, ProfilesSettingsKey, null);
        _profiles = EnvironmentManagerService.DeserializeProfilesJson(savedJson);
        _selectedProfile = _profiles.FirstOrDefault();

        var root = new Grid { RowSpacing = 8 };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Row 0: Sub-tabs + toolbar
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Row 1: Filter / Path scope bar
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Row 2: Active sub-view

        // Row 0: Sub-tabs strip
        var subTabStrip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        AddSubTabButton(subTabStrip, EnvSubTab.Process, "Process", "Current process environment variables");
        AddSubTabButton(subTabStrip, EnvSubTab.User, "User", "HKCU\\Environment user-level variables");
        AddSubTabButton(subTabStrip, EnvSubTab.Machine, "Machine", "System-wide machine environment variables");
        AddSubTabButton(subTabStrip, EnvSubTab.PathInspector, "PATH Inspector", "Split and validate PATH directories (Exists / Missing / Duplicate)");
        AddSubTabButton(subTabStrip, EnvSubTab.StudioProfiles, "Studio Profiles", "Named non-destructive override profiles for child processes");
        Grid.SetRow(subTabStrip, 0);
        root.Children.Add(subTabStrip);

        // Row 1: Filter + Path Scope + Export
        var toolbar = new Grid { ColumnSpacing = 8 };
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _filterBox = new TextBox
        {
            PlaceholderText = "Filter variables or PATH entries…",
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        _filterBox.TextChanged += (_, _) => RenderActiveSubView();
        Grid.SetColumn(_filterBox, 0);
        toolbar.Children.Add(_filterBox);

        _pathScopeCombo = new ComboBox { MinWidth = 135, Visibility = Visibility.Collapsed };
        _pathScopeCombo.Items.Add("Process PATH");
        _pathScopeCombo.Items.Add("User PATH");
        _pathScopeCombo.Items.Add("Machine PATH");
        _pathScopeCombo.SelectedIndex = 0;
        _pathScopeCombo.SelectionChanged += (_, _) =>
        {
            _pathScope = (EnvVarScope)Math.Clamp(_pathScopeCombo.SelectedIndex, 0, 2);
            RefreshData();
        };
        Grid.SetColumn(_pathScopeCombo, 1);
        toolbar.Children.Add(_pathScopeCombo);

        _countBadgeHost = new Border { VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(_countBadgeHost, 2);
        toolbar.Children.Add(_countBadgeHost);

        Button refreshBtn = WindowsSystemTheme.MakeCompactIconButton("\uE72C", "Reload environment variables");
        refreshBtn.Click += (_, _) => RefreshData();
        Grid.SetColumn(refreshBtn, 3);
        toolbar.Children.Add(refreshBtn);

        _exportDotEnvBtn = WindowsSystemTheme.MakeIconTextButton("\uE74E", "Export .env", accent: false, "Export current variables or profile to .env file");
        _exportDotEnvBtn.Click += async (_, _) => await ExportDotEnvAsync();
        Grid.SetColumn(_exportDotEnvBtn, 4);
        toolbar.Children.Add(_exportDotEnvBtn);

        _exportJsonBtn = WindowsSystemTheme.MakeIconTextButton("\uE943", "JSON", accent: false, "Export current variables to JSON");
        _exportJsonBtn.Click += async (_, _) => await ExportJsonAsync();
        Grid.SetColumn(_exportJsonBtn, 5);
        toolbar.Children.Add(_exportJsonBtn);

        Grid.SetRow(toolbar, 1);
        root.Children.Add(toolbar);

        // Row 2A: Variables Table View
        _variablesView = new Grid { RowSpacing = 6 };
        _variablesView.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _variablesView.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var varHeaderGrid = new Grid { ColumnSpacing = 10 };
        varHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star), MinWidth = 160 });
        varHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2.2, GridUnitType.Star), MinWidth = 240 });
        varHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        TextBlock colName = WindowsSystemTheme.MakeSectionLabel("Variable", this);
        Grid.SetColumn(colName, 0);
        varHeaderGrid.Children.Add(colName);
        TextBlock colVal = WindowsSystemTheme.MakeSectionLabel("Value", this);
        Grid.SetColumn(colVal, 1);
        varHeaderGrid.Children.Add(colVal);
        Border varHeaderCard = WindowsSystemTheme.MakeCard(this, varHeaderGrid, new Thickness(10, 6, 10, 6));
        Grid.SetRow(varHeaderCard, 0);
        _variablesView.Children.Add(varHeaderCard);

        _variablesRowsPanel = new StackPanel { Spacing = 2 };
        var varScroller = new ScrollViewer
        {
            Content = _variablesRowsPanel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        Border varCard = WindowsSystemTheme.MakeCard(this, varScroller, new Thickness(4));
        Grid.SetRow(varCard, 1);
        _variablesView.Children.Add(varCard);
        Grid.SetRow(_variablesView, 2);
        root.Children.Add(_variablesView);

        // Row 2B: PATH Inspector View
        _pathInspectorView = new Grid { RowSpacing = 8, Visibility = Visibility.Collapsed };
        _pathInspectorView.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _pathInspectorView.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _pathSummaryPills = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        Grid.SetRow(_pathSummaryPills, 0);
        _pathInspectorView.Children.Add(_pathSummaryPills);

        _pathRowsPanel = new StackPanel { Spacing = 3 };
        var pathScroller = new ScrollViewer
        {
            Content = _pathRowsPanel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        Border pathCard = WindowsSystemTheme.MakeCard(this, pathScroller, new Thickness(6));
        Grid.SetRow(pathCard, 1);
        _pathInspectorView.Children.Add(pathCard);
        Grid.SetRow(_pathInspectorView, 2);
        root.Children.Add(_pathInspectorView);

        // Row 2C: Studio Override Profiles View
        _profilesView = new Grid { ColumnSpacing = 10, Visibility = Visibility.Collapsed };
        _profilesView.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star), MinWidth = 220 });
        _profilesView.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2.0, GridUnitType.Star), MinWidth = 340 });

        // Left: Profile list + New/Delete
        var leftStack = new Grid { RowSpacing = 8 };
        leftStack.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        leftStack.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var leftHeader = new Grid();
        leftHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        leftHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        TextBlock profLbl = WindowsSystemTheme.MakeSectionLabel("Override Profiles", this);
        profLbl.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(profLbl, 0);
        leftHeader.Children.Add(profLbl);

        Button newProfBtn = WindowsSystemTheme.MakeIconTextButton("\uE710", "New", accent: true, "Create a new Studio Override Profile");
        newProfBtn.Click += (_, _) => CreateNewProfile();
        Grid.SetColumn(newProfBtn, 1);
        leftHeader.Children.Add(newProfBtn);
        Grid.SetRow(leftHeader, 0);
        leftStack.Children.Add(leftHeader);

        _profileListPanel = new StackPanel { Spacing = 4 };
        var profScroll = new ScrollViewer
        {
            Content = _profileListPanel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        Grid.SetRow(profScroll, 1);
        leftStack.Children.Add(profScroll);

        Border leftCard = WindowsSystemTheme.MakeCard(this, leftStack, new Thickness(10));
        Grid.SetColumn(leftCard, 0);
        _profilesView.Children.Add(leftCard);

        // Right: Profile editor + overrides + PowerShell/.env preview
        var rightStack = new StackPanel { Spacing = 8 };
        var profileMetaHeader = new Grid { ColumnSpacing = 8 };
        profileMetaHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        profileMetaHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        profileMetaHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        TextBlock safetyInfo = WindowsSystemTheme.MakeSectionLabel("Non-Destructive Child Process Overrides", this);
        safetyInfo.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(safetyInfo, 0);
        profileMetaHeader.Children.Add(safetyInfo);

        Button copyPsBtn = WindowsSystemTheme.MakeIconTextButton("\uE756", "Copy PowerShell", accent: false, "Copy $env:... commands for this profile");
        copyPsBtn.Click += (_, _) =>
        {
            if (_selectedProfile is null) return;
            string ps = EnvironmentManagerService.ExportProfileToPowerShell(_selectedProfile);
            _context.Workbench.CopyToClipboard(ps);
            _context.Workbench.ShowNotification("Copied", $"Copied PowerShell overrides for '{_selectedProfile.Name}'.", NotificationLevel.Info);
        };
        Grid.SetColumn(copyPsBtn, 1);
        profileMetaHeader.Children.Add(copyPsBtn);

        Button deleteProfBtn = WindowsSystemTheme.MakeCompactIconButton("\uE74D", "Delete selected profile");
        deleteProfBtn.Click += (_, _) => DeleteSelectedProfile();
        Grid.SetColumn(deleteProfBtn, 2);
        profileMetaHeader.Children.Add(deleteProfBtn);
        rightStack.Children.Add(profileMetaHeader);

        _profileNameBox = new TextBox { Header = "Profile Name", PlaceholderText = "e.g. Local API Debug" };
        _profileNameBox.TextChanged += (_, _) =>
        {
            if (_suppressProfileUi || _selectedProfile is null) return;
            _selectedProfile.Name = _profileNameBox.Text ?? string.Empty;
            _selectedProfile.UpdatedUtc = DateTimeOffset.UtcNow;
            PersistProfiles();
            RenderProfileList();
            RenderProfilePreview();
        };
        rightStack.Children.Add(_profileNameBox);

        _profileDescBox = new TextBox { Header = "Description", PlaceholderText = "Notes about when to use these overrides" };
        _profileDescBox.TextChanged += (_, _) =>
        {
            if (_suppressProfileUi || _selectedProfile is null) return;
            _selectedProfile.Description = _profileDescBox.Text ?? string.Empty;
            _selectedProfile.UpdatedUtc = DateTimeOffset.UtcNow;
            PersistProfiles();
        };
        rightStack.Children.Add(_profileDescBox);

        var overridesHeader = new Grid();
        overridesHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        overridesHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        TextBlock ovLbl = WindowsSystemTheme.MakeSectionLabel("Key / Value Overrides", this);
        ovLbl.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(ovLbl, 0);
        overridesHeader.Children.Add(ovLbl);

        Button addOvBtn = WindowsSystemTheme.MakeIconTextButton("\uE710", "Add Override", accent: false, "Add or update an override variable");
        addOvBtn.Click += async (_, _) => await ShowAddOverrideDialogAsync();
        Grid.SetColumn(addOvBtn, 1);
        overridesHeader.Children.Add(addOvBtn);
        rightStack.Children.Add(overridesHeader);

        _profileOverridesPanel = new StackPanel { Spacing = 4 };
        rightStack.Children.Add(_profileOverridesPanel);

        rightStack.Children.Add(WindowsSystemTheme.MakeSectionLabel("Effective Diff & Export Preview", this));
        _profilePreviewBox = WindowsSystemTheme.MakeMonospaceEditor("Select or create a Studio Override Profile…", acceptsReturn: true, isReadOnly: true, minHeight: 110);
        _profilePreviewBox.MaxHeight = 180;
        rightStack.Children.Add(_profilePreviewBox);

        var rightScroll = new ScrollViewer
        {
            Content = rightStack,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        Border rightCard = WindowsSystemTheme.MakeCard(this, rightScroll, new Thickness(12));
        Grid.SetColumn(rightCard, 1);
        _profilesView.Children.Add(rightCard);

        Grid.SetRow(_profilesView, 2);
        root.Children.Add(_profilesView);

        Content = root;

        ActualThemeChanged += (_, _) => ApplyTheme();
        Loaded += (_, _) => ApplyTheme();

        // Explicit initial load in constructor
        SwitchSubTab(EnvSubTab.Process);
        ApplyTheme();
    }

    private void AddSubTabButton(StackPanel strip, EnvSubTab tab, string label, string tooltip)
    {
        var btn = new Button
        {
            Content = new TextBlock { Text = label, FontSize = 12.5, FontWeight = FontWeights.SemiBold },
            Padding = new Thickness(11, 5, 11, 5)
        };
        ToolTipService.SetToolTip(btn, tooltip);
        btn.Click += (_, _) => SwitchSubTab(tab);
        _subTabButtons[tab] = btn;
        strip.Children.Add(btn);
    }

    private void SwitchSubTab(EnvSubTab tab)
    {
        _activeSubTab = tab;

        foreach (KeyValuePair<EnvSubTab, Button> kvp in _subTabButtons)
        {
            bool active = kvp.Key == tab;
            if (active && WindowsSystemTheme.TryGetStyle("AccentButtonStyle") is { } accentStyle)
            {
                kvp.Value.Style = accentStyle;
            }
            else
            {
                kvp.Value.Style = null;
            }
        }

        _variablesView.Visibility = tab is EnvSubTab.Process or EnvSubTab.User or EnvSubTab.Machine
            ? Visibility.Visible
            : Visibility.Collapsed;
        _pathInspectorView.Visibility = tab == EnvSubTab.PathInspector ? Visibility.Visible : Visibility.Collapsed;
        _profilesView.Visibility = tab == EnvSubTab.StudioProfiles ? Visibility.Visible : Visibility.Collapsed;

        _pathScopeCombo.Visibility = tab == EnvSubTab.PathInspector ? Visibility.Visible : Visibility.Collapsed;
        _filterBox.IsEnabled = tab != EnvSubTab.StudioProfiles;
        _exportJsonBtn.Visibility = tab is EnvSubTab.Process or EnvSubTab.User or EnvSubTab.Machine
            ? Visibility.Visible
            : Visibility.Collapsed;

        RefreshData();
    }

    private void RefreshData()
    {
        if (_activeSubTab is EnvSubTab.Process or EnvSubTab.User or EnvSubTab.Machine)
        {
            EnvVarScope scope = _activeSubTab switch
            {
                EnvSubTab.User => EnvVarScope.User,
                EnvSubTab.Machine => EnvVarScope.Machine,
                _ => EnvVarScope.Process
            };
            _currentVariables = _envService.GetVariables(scope);
        }
        else if (_activeSubTab == EnvSubTab.PathInspector)
        {
            _pathEntries = _envService.InspectPath(_pathScope);
        }

        RenderActiveSubView();
    }

    private void RenderActiveSubView()
    {
        switch (_activeSubTab)
        {
            case EnvSubTab.Process:
            case EnvSubTab.User:
            case EnvSubTab.Machine:
                RenderVariables();
                break;
            case EnvSubTab.PathInspector:
                RenderPathInspector();
                break;
            case EnvSubTab.StudioProfiles:
                RenderProfilesView();
                break;
        }
    }

    private void RenderVariables()
    {
        _filteredVariables = EnvironmentManagerService.FilterVariables(_currentVariables, _filterBox.Text);
        _countBadgeHost.Child = WindowsSystemTheme.MakePillBadge(
            $"{_filteredVariables.Count} / {_currentVariables.Count} vars",
            this,
            WindowsSystemTheme.InfoForeground(this),
            WindowsSystemTheme.InfoBackground(this));

        _variablesRowsPanel.Children.Clear();
        if (_filteredVariables.Count == 0)
        {
            _variablesRowsPanel.Children.Add(new TextBlock
            {
                Text = "No variables match the current filter.",
                FontSize = 12,
                Margin = new Thickness(10),
                Foreground = WindowsSystemTheme.SecondaryText(this)
            });
            return;
        }

        int idx = 0;
        foreach (EnvVarEntry entry in _filteredVariables)
        {
            var rowGrid = new Grid { ColumnSpacing = 10 };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star), MinWidth = 160 });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2.2, GridUnitType.Star), MinWidth = 240 });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var nameBlock = new TextBlock
            {
                Text = entry.Name,
                FontFamily = WindowsSystemTheme.MonospaceFont,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                IsTextSelectionEnabled = true,
                Foreground = WindowsSystemTheme.AccentText(this)
            };
            Grid.SetColumn(nameBlock, 0);
            rowGrid.Children.Add(nameBlock);

            var valBlock = new TextBlock
            {
                Text = entry.Value,
                FontFamily = WindowsSystemTheme.MonospaceFont,
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 3,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                IsTextSelectionEnabled = true,
                Foreground = WindowsSystemTheme.PrimaryText(this)
            };
            Grid.SetColumn(valBlock, 1);
            rowGrid.Children.Add(valBlock);

            Button copyBtn = WindowsSystemTheme.MakeCompactIconButton("\uE8C8", $"Copy {entry.Name}={entry.Value}");
            EnvVarEntry captured = entry;
            copyBtn.Click += (_, _) =>
            {
                _context.Workbench.CopyToClipboard($"{captured.Name}={captured.Value}");
                _context.Workbench.ShowNotification("Copied", $"Copied '{captured.Name}'.", NotificationLevel.Info);
            };
            Grid.SetColumn(copyBtn, 2);
            rowGrid.Children.Add(copyBtn);

            var rowBorder = new Border
            {
                Padding = new Thickness(8, 5, 8, 5),
                CornerRadius = new CornerRadius(4),
                Background = idx % 2 == 1
                    ? WindowsSystemTheme.ZebraRowBackground(this)
                    : new SolidColorBrush(Colors.Transparent),
                Child = rowGrid
            };
            _variablesRowsPanel.Children.Add(rowBorder);
            idx++;
        }
    }

    private void RenderPathInspector()
    {
        string needle = _filterBox.Text?.Trim() ?? string.Empty;
        List<PathEntryInfo> filtered = string.IsNullOrEmpty(needle)
            ? _pathEntries.ToList()
            : _pathEntries.Where(p => p.Directory.Contains(needle, StringComparison.OrdinalIgnoreCase)).ToList();

        int existsCount = _pathEntries.Count(p => p.Exists);
        int missingCount = _pathEntries.Count(p => !p.Exists);
        int dupCount = _pathEntries.Count(p => p.IsDuplicate);

        _countBadgeHost.Child = WindowsSystemTheme.MakePillBadge(
            $"{filtered.Count} entries",
            this,
            WindowsSystemTheme.InfoForeground(this),
            WindowsSystemTheme.InfoBackground(this));

        _pathSummaryPills.Children.Clear();
        _pathSummaryPills.Children.Add(WindowsSystemTheme.MakePillBadge(
            $"{existsCount} Exists",
            this,
            WindowsSystemTheme.SuccessForeground(this),
            WindowsSystemTheme.SuccessBackground(this)));
        _pathSummaryPills.Children.Add(WindowsSystemTheme.MakePillBadge(
            $"{missingCount} Missing",
            this,
            missingCount > 0 ? WindowsSystemTheme.ErrorForeground(this) : WindowsSystemTheme.SecondaryText(this),
            missingCount > 0 ? WindowsSystemTheme.ErrorBackground(this) : WindowsSystemTheme.SubtleSurface(this)));
        _pathSummaryPills.Children.Add(WindowsSystemTheme.MakePillBadge(
            $"{dupCount} Duplicate",
            this,
            dupCount > 0 ? WindowsSystemTheme.WarningForeground(this) : WindowsSystemTheme.SecondaryText(this),
            dupCount > 0 ? WindowsSystemTheme.WarningBackground(this) : WindowsSystemTheme.SubtleSurface(this)));

        _pathRowsPanel.Children.Clear();
        if (filtered.Count == 0)
        {
            _pathRowsPanel.Children.Add(new TextBlock
            {
                Text = "No PATH entries found for this scope/filter.",
                FontSize = 12,
                Margin = new Thickness(8),
                Foreground = WindowsSystemTheme.SecondaryText(this)
            });
            return;
        }

        int rowIdx = 0;
        foreach (PathEntryInfo entry in filtered)
        {
            var rowGrid = new Grid { ColumnSpacing = 8 };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var indexText = new TextBlock
            {
                Text = $"#{entry.Index}",
                FontFamily = WindowsSystemTheme.MonospaceFont,
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = WindowsSystemTheme.SecondaryText(this)
            };
            Grid.SetColumn(indexText, 0);
            rowGrid.Children.Add(indexText);

            var dirText = new TextBlock
            {
                Text = entry.Directory,
                FontFamily = WindowsSystemTheme.MonospaceFont,
                FontSize = 11.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                IsTextSelectionEnabled = true,
                Foreground = WindowsSystemTheme.PrimaryText(this)
            };
            Grid.SetColumn(dirText, 1);
            rowGrid.Children.Add(dirText);

            var pills = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
            if (entry.Exists)
            {
                pills.Children.Add(WindowsSystemTheme.MakePillBadge(
                    "Exists",
                    this,
                    WindowsSystemTheme.SuccessForeground(this),
                    WindowsSystemTheme.SuccessBackground(this)));
            }
            else
            {
                pills.Children.Add(WindowsSystemTheme.MakePillBadge(
                    "Missing",
                    this,
                    WindowsSystemTheme.ErrorForeground(this),
                    WindowsSystemTheme.ErrorBackground(this)));
            }

            if (entry.IsDuplicate)
            {
                pills.Children.Add(WindowsSystemTheme.MakePillBadge(
                    "Duplicate",
                    this,
                    WindowsSystemTheme.WarningForeground(this),
                    WindowsSystemTheme.WarningBackground(this)));
            }
            Grid.SetColumn(pills, 2);
            rowGrid.Children.Add(pills);

            Button openBtn = WindowsSystemTheme.MakeCompactIconButton("\uE8B7", "Reveal directory in File Explorer");
            openBtn.IsEnabled = entry.Exists;
            PathEntryInfo captured = entry;
            openBtn.Click += (_, _) => WindowsSystemTheme.RevealInExplorer(_context, captured.Directory, selectFile: false);
            Grid.SetColumn(openBtn, 3);
            rowGrid.Children.Add(openBtn);

            Button copyBtn = WindowsSystemTheme.MakeCompactIconButton("\uE8C8", "Copy directory path");
            copyBtn.Click += (_, _) =>
            {
                _context.Workbench.CopyToClipboard(captured.Directory);
                _context.Workbench.ShowNotification("Copied", captured.Directory, NotificationLevel.Info);
            };
            Grid.SetColumn(copyBtn, 4);
            rowGrid.Children.Add(copyBtn);

            _pathRowsPanel.Children.Add(new Border
            {
                Padding = new Thickness(8, 5, 8, 5),
                CornerRadius = new CornerRadius(4),
                Background = rowIdx % 2 == 1
                    ? WindowsSystemTheme.ZebraRowBackground(this)
                    : new SolidColorBrush(Colors.Transparent),
                Child = rowGrid
            });
            rowIdx++;
        }
    }

    private void RenderProfilesView()
    {
        _countBadgeHost.Child = WindowsSystemTheme.MakePillBadge(
            $"{_profiles.Count} profiles",
            this,
            WindowsSystemTheme.InfoForeground(this),
            WindowsSystemTheme.InfoBackground(this));

        RenderProfileList();
        RenderSelectedProfileEditor();
    }

    private void RenderProfileList()
    {
        _profileListPanel.Children.Clear();
        foreach (StudioEnvProfile profile in _profiles)
        {
            bool isSelected = _selectedProfile is not null &&
                              string.Equals(_selectedProfile.Id, profile.Id, StringComparison.Ordinal);

            var stack = new StackPanel { Spacing = 2 };
            stack.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(profile.Name) ? "(Unnamed Profile)" : profile.Name,
                FontSize = 12.5,
                FontWeight = isSelected ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = WindowsSystemTheme.PrimaryText(this)
            });
            stack.Children.Add(new TextBlock
            {
                Text = $"{profile.Overrides.Count} override(s)",
                FontSize = 11,
                Foreground = WindowsSystemTheme.SecondaryText(this)
            });

            var btn = new Button
            {
                Content = stack,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(9, 6, 9, 6),
                BorderThickness = new Thickness(0),
                Background = isSelected
                    ? WindowsSystemTheme.SelectedRowBackground(this)
                    : new SolidColorBrush(Colors.Transparent)
            };
            StudioEnvProfile captured = profile;
            btn.Click += (_, _) =>
            {
                _selectedProfile = captured;
                RenderProfileList();
                RenderSelectedProfileEditor();
            };
            _profileListPanel.Children.Add(btn);
        }
    }

    private void RenderSelectedProfileEditor()
    {
        _profileOverridesPanel.Children.Clear();

        if (_selectedProfile is null)
        {
            _suppressProfileUi = true;
            _profileNameBox.Text = string.Empty;
            _profileDescBox.Text = string.Empty;
            _profilePreviewBox.Text = string.Empty;
            _suppressProfileUi = false;
            return;
        }

        _suppressProfileUi = true;
        _profileNameBox.Text = _selectedProfile.Name;
        _profileDescBox.Text = _selectedProfile.Description;
        _suppressProfileUi = false;

        if (_selectedProfile.Overrides.Count == 0)
        {
            _profileOverridesPanel.Children.Add(new TextBlock
            {
                Text = "No overrides yet. Click '+ Add Override' to define a variable.",
                FontSize = 11.5,
                Foreground = WindowsSystemTheme.SecondaryText(this)
            });
        }
        else
        {
            foreach (KeyValuePair<string, string> kvp in _selectedProfile.Overrides.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
            {
                var row = new Grid { ColumnSpacing = 8 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star), MinWidth = 120 });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.6, GridUnitType.Star), MinWidth = 150 });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var kText = new TextBlock
                {
                    Text = kvp.Key,
                    FontFamily = WindowsSystemTheme.MonospaceFont,
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = WindowsSystemTheme.AccentText(this)
                };
                Grid.SetColumn(kText, 0);
                row.Children.Add(kText);

                var vText = new TextBlock
                {
                    Text = string.IsNullOrEmpty(kvp.Value) ? "(empty string)" : kvp.Value,
                    FontFamily = WindowsSystemTheme.MonospaceFont,
                    FontSize = 11.5,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = WindowsSystemTheme.PrimaryText(this)
                };
                Grid.SetColumn(vText, 1);
                row.Children.Add(vText);

                Button delBtn = WindowsSystemTheme.MakeCompactIconButton("\uE74D", $"Remove {kvp.Key}");
                string capturedKey = kvp.Key;
                delBtn.Click += (_, _) =>
                {
                    _selectedProfile.Overrides.Remove(capturedKey);
                    _selectedProfile.UpdatedUtc = DateTimeOffset.UtcNow;
                    PersistProfiles();
                    RenderProfileList();
                    RenderSelectedProfileEditor();
                };
                Grid.SetColumn(delBtn, 2);
                row.Children.Add(delBtn);

                _profileOverridesPanel.Children.Add(new Border
                {
                    Padding = new Thickness(8, 4, 8, 4),
                    CornerRadius = new CornerRadius(4),
                    Background = WindowsSystemTheme.SubtleSurface(this),
                    Child = row
                });
            }
        }

        RenderProfilePreview();
    }

    private void RenderProfilePreview()
    {
        if (_selectedProfile is null)
        {
            _profilePreviewBox.Text = string.Empty;
            return;
        }

        IReadOnlyList<EnvVarEntry> processVars = _envService.GetVariables(EnvVarScope.Process);
        var effects = EnvironmentManagerService.PreviewProfileEffects(processVars, _selectedProfile);

        var lines = new List<string>
        {
            $"# Profile: {_selectedProfile.Name} ({effects.Count} override(s))",
            string.Empty
        };

        foreach (var eff in effects)
        {
            string tag = eff.IsNew ? "[ADD]" : "[OVERRIDE]";
            string orig = eff.OriginalValue is null ? "(unset)" : eff.OriginalValue;
            lines.Add($"{tag} {eff.Name}={eff.EffectiveValue}   (was: {orig})");
        }

        lines.Add(string.Empty);
        lines.Add(EnvironmentManagerService.ExportProfileToPowerShell(_selectedProfile).TrimEnd());
        _profilePreviewBox.Text = string.Join(Environment.NewLine, lines);
    }

    private void CreateNewProfile()
    {
        var profile = new StudioEnvProfile
        {
            Id = Guid.NewGuid().ToString("N")[..10],
            Name = $"Custom Profile {_profiles.Count + 1}",
            Description = "Child-process environment overrides",
            Overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["APP_ENV"] = "development"
            },
            UpdatedUtc = DateTimeOffset.UtcNow
        };
        _profiles.Add(profile);
        _selectedProfile = profile;
        PersistProfiles();
        RenderProfilesView();
    }

    private void DeleteSelectedProfile()
    {
        if (_selectedProfile is null) return;
        _profiles.Remove(_selectedProfile);
        if (_profiles.Count == 0)
        {
            _profiles = EnvironmentManagerService.CreateDefaultProfiles();
        }
        _selectedProfile = _profiles.FirstOrDefault();
        PersistProfiles();
        RenderProfilesView();
    }

    private async Task ShowAddOverrideDialogAsync()
    {
        if (XamlRoot is null || _selectedProfile is null) return;

        var keyBox = new TextBox { Header = "Variable Name", PlaceholderText = "e.g. ASPNETCORE_ENVIRONMENT", MinWidth = 320 };
        var valBox = new TextBox { Header = "Override Value", PlaceholderText = "e.g. Staging", MinWidth = 320 };

        var dialog = new ContentDialog
        {
            Title = $"Add Override to '{_selectedProfile.Name}'",
            Content = new StackPanel { Spacing = 8, Children = { keyBox, valBox } },
            PrimaryButtonText = "Save Override",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        string key = keyBox.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(key)) return;

        _selectedProfile.Overrides[key] = valBox.Text ?? string.Empty;
        _selectedProfile.UpdatedUtc = DateTimeOffset.UtcNow;
        PersistProfiles();
        RenderProfileList();
        RenderSelectedProfileEditor();
    }

    private void PersistProfiles()
    {
        string json = EnvironmentManagerService.SerializeProfilesJson(_profiles);
        _context.Settings.Set(_context.ExtensionId, ProfilesSettingsKey, json);
    }

    private async Task ExportDotEnvAsync()
    {
        if (_activeSubTab == EnvSubTab.StudioProfiles && _selectedProfile is not null)
        {
            string envText = EnvironmentManagerService.ExportProfileToDotEnv(_selectedProfile);
            await WindowsSystemTheme.SaveTextWithPickerAsync(_context, "studio_profile", "Environment File", ".env", envText);
            return;
        }

        IReadOnlyList<EnvVarEntry> source = _activeSubTab == EnvSubTab.PathInspector
            ? _envService.GetVariables(_pathScope)
            : _filteredVariables;
        string content = EnvironmentManagerService.ExportToDotEnv(source);
        await WindowsSystemTheme.SaveTextWithPickerAsync(_context, $"windows_{_activeSubTab.ToString().ToLowerInvariant()}", "Environment File", ".env", content);
    }

    private async Task ExportJsonAsync()
    {
        string json = EnvironmentManagerService.ExportToJson(_filteredVariables);
        await WindowsSystemTheme.SaveTextWithPickerAsync(_context, $"windows_{_activeSubTab.ToString().ToLowerInvariant()}", "JSON File", ".json", json);
    }

    public void ApplyTheme()
    {
        RenderActiveSubView();
    }
}
