using System;
using System.Collections.Generic;
using System.IO;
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

/// <summary>
/// Mode 3: Installed Software Catalog with live search, Machine/User scope filter,
/// multi-column sorting, item count badge, and CSV / JSON export.
/// </summary>
internal sealed class InstalledSoftwarePanel : UserControl
{
    private readonly IExtensionContext _context;
    private readonly InstalledSoftwareService _softwareService;
    private readonly Action<int>? _onCountUpdated;

    private IReadOnlyList<InstalledSoftwareItem> _allItems = Array.Empty<InstalledSoftwareItem>();
    private IReadOnlyList<InstalledSoftwareItem> _filteredItems = Array.Empty<InstalledSoftwareItem>();
    private InstalledSoftwareItem? _selectedItem;
    private bool _isLoading;

    private readonly TextBox _searchBox;
    private readonly ComboBox _scopeCombo;
    private readonly ComboBox _sortCombo;
    private readonly Border _countBadgeHost;
    private readonly StackPanel _rowsPanel;
    private readonly TextBlock _detailTitle;
    private readonly TextBlock _detailMeta;
    private readonly Button _copyLocBtn;
    private readonly Button _revealLocBtn;

    public InstalledSoftwarePanel(
        IExtensionContext context,
        InstalledSoftwareService softwareService,
        Action<int>? onCountUpdated = null)
    {
        _context = context;
        _softwareService = softwareService;
        _onCountUpdated = onCountUpdated;

        var root = new Grid { RowSpacing = 8 };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Row 0: Search, Scope, Sort, Export
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Row 1: Column header bar
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Row 2: Scrollable catalog
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Row 3: Selected item footer

        // Row 0: Toolbar
        var toolbar = new Grid { ColumnSpacing = 8 };
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _searchBox = new TextBox
        {
            PlaceholderText = "Search installed applications by name, publisher, version, or install path…",
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        _searchBox.TextChanged += (_, _) => ApplyFilterAndRender();
        Grid.SetColumn(_searchBox, 0);
        toolbar.Children.Add(_searchBox);

        _scopeCombo = new ComboBox { MinWidth = 115 };
        _scopeCombo.Items.Add("All Scopes");
        _scopeCombo.Items.Add("Machine");
        _scopeCombo.Items.Add("User");
        _scopeCombo.SelectedIndex = 0;
        _scopeCombo.SelectionChanged += (_, _) => ApplyFilterAndRender();
        Grid.SetColumn(_scopeCombo, 1);
        toolbar.Children.Add(_scopeCombo);

        _sortCombo = new ComboBox { MinWidth = 145 };
        _sortCombo.Items.Add("Name (A → Z)");
        _sortCombo.Items.Add("Name (Z → A)");
        _sortCombo.Items.Add("Size (Largest)");
        _sortCombo.Items.Add("Install Date (Newest)");
        _sortCombo.Items.Add("Publisher (A → Z)");
        _sortCombo.Items.Add("Version");
        _sortCombo.SelectedIndex = 0;
        _sortCombo.SelectionChanged += (_, _) => ApplyFilterAndRender();
        Grid.SetColumn(_sortCombo, 2);
        toolbar.Children.Add(_sortCombo);

        _countBadgeHost = new Border { VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(_countBadgeHost, 3);
        toolbar.Children.Add(_countBadgeHost);

        Button refreshBtn = WindowsSystemTheme.MakeCompactIconButton("\uE72C", "Refresh installed software catalog");
        refreshBtn.Click += (_, _) => _ = LoadSoftwareAsync();
        Grid.SetColumn(refreshBtn, 4);
        toolbar.Children.Add(refreshBtn);

        Button exportCsvBtn = WindowsSystemTheme.MakeIconTextButton("\uE74E", "Export CSV", accent: false, "Export filtered catalog to CSV");
        exportCsvBtn.Click += async (_, _) =>
        {
            string csv = InstalledSoftwareService.ExportToCsv(_filteredItems);
            await WindowsSystemTheme.SaveTextWithPickerAsync(_context, "installed_software", "CSV File", ".csv", csv);
        };
        Grid.SetColumn(exportCsvBtn, 5);
        toolbar.Children.Add(exportCsvBtn);

        Button exportJsonBtn = WindowsSystemTheme.MakeIconTextButton("\uE943", "JSON", accent: false, "Export filtered catalog to JSON");
        exportJsonBtn.Click += async (_, _) =>
        {
            string json = InstalledSoftwareService.ExportToJson(_filteredItems);
            await WindowsSystemTheme.SaveTextWithPickerAsync(_context, "installed_software", "JSON File", ".json", json);
        };
        Grid.SetColumn(exportJsonBtn, 6);
        toolbar.Children.Add(exportJsonBtn);

        Grid.SetRow(toolbar, 0);
        root.Children.Add(toolbar);

        // Row 1: Column Headers
        var headerGrid = BuildRowGrid();
        headerGrid.Children.Add(MakeColumnHeader("Application", 0));
        headerGrid.Children.Add(MakeColumnHeader("Version", 1));
        headerGrid.Children.Add(MakeColumnHeader("Publisher", 2));
        headerGrid.Children.Add(MakeColumnHeader("Scope", 3));
        headerGrid.Children.Add(MakeColumnHeader("Size", 4));
        headerGrid.Children.Add(MakeColumnHeader("Installed", 5));

        Border headerCard = WindowsSystemTheme.MakeCard(this, headerGrid, new Thickness(10, 6, 10, 6));
        Grid.SetRow(headerCard, 1);
        root.Children.Add(headerCard);

        // Row 2: Rows List
        _rowsPanel = new StackPanel { Spacing = 1 };
        var scroller = new ScrollViewer
        {
            Content = _rowsPanel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        Border tableCard = WindowsSystemTheme.MakeCard(this, scroller, new Thickness(4));
        Grid.SetRow(tableCard, 2);
        root.Children.Add(tableCard);

        // Row 3: Selected item detail footer
        var footerGrid = new Grid { ColumnSpacing = 8 };
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var detailStack = new StackPanel { Spacing = 2 };
        _detailTitle = new TextBlock
        {
            Text = "Select an installed application to view install path and metadata",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold
        };
        _detailMeta = new TextBlock
        {
            Text = string.Empty,
            FontFamily = WindowsSystemTheme.MonospaceFont,
            FontSize = 11,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        detailStack.Children.Add(_detailTitle);
        detailStack.Children.Add(_detailMeta);
        Grid.SetColumn(detailStack, 0);
        footerGrid.Children.Add(detailStack);

        _copyLocBtn = WindowsSystemTheme.MakeIconTextButton("\uE8C8", "Copy Path", accent: false, "Copy InstallLocation or Registry Key");
        _copyLocBtn.IsEnabled = false;
        _copyLocBtn.Click += (_, _) =>
        {
            if (_selectedItem is null) return;
            string copyVal = !string.IsNullOrWhiteSpace(_selectedItem.InstallLocation)
                ? _selectedItem.InstallLocation
                : (_selectedItem.RegistryKeyPath ?? _selectedItem.DisplayName);
            _context.Workbench.CopyToClipboard(copyVal);
            _context.Workbench.ShowNotification("Copied", copyVal, NotificationLevel.Info);
        };
        Grid.SetColumn(_copyLocBtn, 1);
        footerGrid.Children.Add(_copyLocBtn);

        _revealLocBtn = WindowsSystemTheme.MakeIconTextButton("\uE8B7", "Reveal Folder", accent: false, "Open InstallLocation in File Explorer");
        _revealLocBtn.IsEnabled = false;
        _revealLocBtn.Click += (_, _) =>
        {
            if (_selectedItem is not null && !string.IsNullOrWhiteSpace(_selectedItem.InstallLocation))
            {
                WindowsSystemTheme.RevealInExplorer(_context, _selectedItem.InstallLocation, selectFile: false);
            }
        };
        Grid.SetColumn(_revealLocBtn, 2);
        footerGrid.Children.Add(_revealLocBtn);

        Border footerCard = WindowsSystemTheme.MakeCard(this, footerGrid, new Thickness(10, 7, 10, 7));
        Grid.SetRow(footerCard, 3);
        root.Children.Add(footerCard);

        Content = root;

        ActualThemeChanged += (_, _) => ApplyTheme();
        Loaded += (_, _) =>
        {
            ApplyTheme();
            if (_allItems.Count == 0 && !_isLoading)
            {
                _ = LoadSoftwareAsync();
            }
        };

        RenderLoadingState();
        _ = LoadSoftwareAsync();
    }

    public async Task LoadSoftwareAsync()
    {
        if (_isLoading) return;
        _isLoading = true;
        RenderLoadingState();

        try
        {
            IReadOnlyList<InstalledSoftwareItem> items = await Task.Run(() => _softwareService.GetInstalledSoftware());
            _allItems = items;
            _selectedItem = items.FirstOrDefault();
            _onCountUpdated?.Invoke(items.Count);

            _context.Workbench.DispatchOnUIThread(ApplyFilterAndRender);
        }
        catch (Exception ex)
        {
            _context.Logger.Error("WindowsSystem", "Installed software enumeration failed.", ex);
        }
        finally
        {
            _isLoading = false;
        }
    }

    private void RenderLoadingState()
    {
        _countBadgeHost.Child = WindowsSystemTheme.MakePillBadge("Loading…", this);
        if (_allItems.Count == 0)
        {
            _rowsPanel.Children.Clear();
            _rowsPanel.Children.Add(new TextBlock
            {
                Text = "Enumerating installed software from HKLM (64-bit / WOW6432Node) and HKCU…",
                FontSize = 12,
                Margin = new Thickness(8),
                Foreground = WindowsSystemTheme.SecondaryText(this)
            });
        }
    }

    private void ApplyFilterAndRender()
    {
        var scopeFilter = (SoftwareScopeFilter)Math.Clamp(_scopeCombo.SelectedIndex, 0, 2);
        var sortField = (SoftwareSortField)Math.Clamp(_sortCombo.SelectedIndex, 0, 5);
        _filteredItems = InstalledSoftwareService.FilterAndSort(_allItems, _searchBox.Text, scopeFilter, sortField);

        string badgeText = _filteredItems.Count == _allItems.Count
            ? $"{_allItems.Count} apps"
            : $"{_filteredItems.Count} / {_allItems.Count} apps";
        _countBadgeHost.Child = WindowsSystemTheme.MakePillBadge(
            badgeText,
            this,
            WindowsSystemTheme.InfoForeground(this),
            WindowsSystemTheme.InfoBackground(this));

        RenderRows();
        RenderSelectedFooter();
    }

    private void RenderRows()
    {
        _rowsPanel.Children.Clear();

        if (_filteredItems.Count == 0)
        {
            _rowsPanel.Children.Add(new TextBlock
            {
                Text = "No installed applications match your filter.",
                FontSize = 12,
                Margin = new Thickness(10, 8, 10, 8),
                Foreground = WindowsSystemTheme.SecondaryText(this)
            });
            return;
        }

        const int renderCap = 450;
        int idx = 0;
        foreach (InstalledSoftwareItem item in _filteredItems)
        {
            if (idx >= renderCap)
            {
                _rowsPanel.Children.Add(new TextBlock
                {
                    Text = $"Showing first {renderCap} of {_filteredItems.Count} apps. Filter by name or publisher to narrow results, or export full CSV/JSON.",
                    FontSize = 11,
                    Margin = new Thickness(10, 6, 10, 6),
                    Foreground = WindowsSystemTheme.SecondaryText(this)
                });
                break;
            }

            bool isSelected = _selectedItem is not null &&
                              string.Equals(_selectedItem.DisplayName, item.DisplayName, StringComparison.OrdinalIgnoreCase) &&
                              string.Equals(_selectedItem.Version, item.Version, StringComparison.OrdinalIgnoreCase) &&
                              _selectedItem.Scope == item.Scope;

            Grid rowGrid = BuildRowGrid();

            var nameBlock = new TextBlock
            {
                Text = item.DisplayName,
                FontSize = 12,
                FontWeight = isSelected ? FontWeights.SemiBold : FontWeights.Normal,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = WindowsSystemTheme.PrimaryText(this)
            };
            Grid.SetColumn(nameBlock, 0);
            rowGrid.Children.Add(nameBlock);

            var versionBlock = new TextBlock
            {
                Text = string.IsNullOrEmpty(item.Version) ? "—" : item.Version,
                FontFamily = WindowsSystemTheme.MonospaceFont,
                FontSize = 11,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = WindowsSystemTheme.SecondaryText(this)
            };
            Grid.SetColumn(versionBlock, 1);
            rowGrid.Children.Add(versionBlock);

            var pubBlock = new TextBlock
            {
                Text = string.IsNullOrEmpty(item.Publisher) ? "—" : item.Publisher,
                FontSize = 11.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = WindowsSystemTheme.SecondaryText(this)
            };
            Grid.SetColumn(pubBlock, 2);
            rowGrid.Children.Add(pubBlock);

            string shortScope = item.Scope switch
            {
                SoftwareInstallScope.User => "User",
                SoftwareInstallScope.Machine32 => "Win32",
                _ => "x64"
            };
            Border scopePill = item.Scope == SoftwareInstallScope.User
                ? WindowsSystemTheme.MakePillBadge(shortScope, this, WindowsSystemTheme.PurpleForeground(this), WindowsSystemTheme.PurpleBackground(this))
                : WindowsSystemTheme.MakePillBadge(shortScope, this, WindowsSystemTheme.InfoForeground(this), WindowsSystemTheme.InfoBackground(this));
            scopePill.HorizontalAlignment = HorizontalAlignment.Left;
            Grid.SetColumn(scopePill, 3);
            rowGrid.Children.Add(scopePill);

            var sizeBlock = new TextBlock
            {
                Text = item.SizeDisplay,
                FontFamily = WindowsSystemTheme.MonospaceFont,
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = WindowsSystemTheme.SecondaryText(this)
            };
            Grid.SetColumn(sizeBlock, 4);
            rowGrid.Children.Add(sizeBlock);

            var dateBlock = new TextBlock
            {
                Text = string.IsNullOrEmpty(item.InstallDate) ? "—" : item.InstallDate,
                FontFamily = WindowsSystemTheme.MonospaceFont,
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = WindowsSystemTheme.SecondaryText(this)
            };
            Grid.SetColumn(dateBlock, 5);
            rowGrid.Children.Add(dateBlock);

            var btn = new Button
            {
                Content = rowGrid,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(6, 5, 6, 5),
                BorderThickness = new Thickness(0),
                Background = isSelected
                    ? WindowsSystemTheme.SelectedRowBackground(this)
                    : (idx % 2 == 1 ? WindowsSystemTheme.ZebraRowBackground(this) : new SolidColorBrush(Colors.Transparent))
            };
            InstalledSoftwareItem captured = item;
            btn.Click += (_, _) =>
            {
                _selectedItem = captured;
                RenderRows();
                RenderSelectedFooter();
            };

            _rowsPanel.Children.Add(btn);
            idx++;
        }
    }

    private void RenderSelectedFooter()
    {
        if (_selectedItem is null)
        {
            _detailTitle.Text = "Select an installed application to view install path and metadata";
            _detailTitle.Foreground = WindowsSystemTheme.SecondaryText(this);
            _detailMeta.Text = string.Empty;
            _copyLocBtn.IsEnabled = false;
            _revealLocBtn.IsEnabled = false;
            return;
        }

        _detailTitle.Text = $"{_selectedItem.DisplayName}  {_selectedItem.Version}  ({_selectedItem.ScopeLabel})";
        _detailTitle.Foreground = WindowsSystemTheme.PrimaryText(this);

        string metaText = !string.IsNullOrWhiteSpace(_selectedItem.InstallLocation)
            ? $"Location: {_selectedItem.InstallLocation}"
            : $"Registry: {_selectedItem.RegistryKeyPath ?? "—"}";
        _detailMeta.Text = metaText;
        _detailMeta.Foreground = WindowsSystemTheme.SecondaryText(this);

        _copyLocBtn.IsEnabled = true;
        bool dirExists = !string.IsNullOrWhiteSpace(_selectedItem.InstallLocation) &&
                         Directory.Exists(Environment.ExpandEnvironmentVariables(_selectedItem.InstallLocation));
        _revealLocBtn.IsEnabled = dirExists;
    }

    private static Grid BuildRowGrid()
    {
        var g = new Grid { ColumnSpacing = 8 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2.2, GridUnitType.Star), MinWidth = 170 }); // Name
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.9, GridUnitType.Star), MinWidth = 85 });  // Version
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star), MinWidth = 120 }); // Publisher
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(68) }); // Scope
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) }); // Size
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) }); // Date
        return g;
    }

    private TextBlock MakeColumnHeader(string text, int col)
    {
        TextBlock lbl = WindowsSystemTheme.MakeSectionLabel(text, this);
        Grid.SetColumn(lbl, col);
        return lbl;
    }

    public void ApplyTheme()
    {
        ApplyFilterAndRender();
    }
}
