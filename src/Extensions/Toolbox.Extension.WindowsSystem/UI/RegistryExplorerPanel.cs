using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Toolbox.Contracts;
using Toolbox.Extension.WindowsSystem.Core;
using Windows.System;

namespace Toolbox.Extension.WindowsSystem.UI;

/// <summary>
/// Mode 1: Native Windows Registry Explorer with Hive Selector, Path Navigation,
/// bounded recursive Search, split Subkeys &amp; Values panes, .reg Export,
/// and safety-first Read-Only badge with guarded HKCU-only edit toggle.
/// </summary>
internal sealed class RegistryExplorerPanel : UserControl
{
    private readonly IExtensionContext _context;
    private readonly RegistryExplorerService _registryService;

    private RegistryHiveKind _currentHive = RegistryHiveKind.HKCU;
    private string _currentSubKeyPath = "Environment";
    private RegistryBrowseResult? _lastBrowseResult;
    private RegistryValueItem? _selectedValue;
    private IReadOnlyList<RegistrySearchHit> _searchHits = Array.Empty<RegistrySearchHit>();
    private bool _hkcuEditModeEnabled;
    private bool _suppressHiveChange;
    private CancellationTokenSource? _searchCts;

    private readonly ComboBox _hiveCombo;
    private readonly TextBox _pathBox;
    private readonly TextBox _searchBox;
    private readonly Button _searchBtn;
    private readonly Button _clearSearchBtn;
    private readonly Border _safetyBadgeHost;
    private readonly ToggleButton _hkcuEditToggle;
    private readonly Button _addValueBtn;
    private readonly Button _addSubKeyBtn;
    private readonly Button _editValueBtn;
    private readonly Button _deleteValueBtn;
    private readonly Border _statusBanner;
    private readonly TextBlock _statusBannerText;
    private readonly Border _searchResultsCard;
    private readonly TextBlock _searchResultsHeader;
    private readonly StackPanel _searchResultsList;
    private readonly TextBlock _subKeysHeader;
    private readonly StackPanel _subKeysList;
    private readonly TextBlock _valuesHeader;
    private readonly StackPanel _valuesList;
    private readonly Border _valueDetailCard;
    private readonly TextBlock _valueDetailTitle;
    private readonly TextBox _valueDetailBox;

    public RegistryExplorerPanel(IExtensionContext context, RegistryExplorerService registryService)
    {
        _context = context;
        _registryService = registryService;

        var root = new Grid { RowSpacing = 8 };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Row 0: Navigation bar
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Row 1: Search + Safety/Edit toolbar
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Row 2: Optional warning/error banner
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Row 3: Optional search hits panel
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Row 4: Split subkeys + values
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Row 5: Value inspector footer

        // Row 0: Hive selector + Up + Path Box + Go + Refresh + Copy Path + Export .reg
        var navGrid = new Grid { ColumnSpacing = 6 };
        navGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Hive
        navGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Up
        navGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // Path
        navGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Go
        navGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Refresh
        navGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Copy
        navGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Export .reg

        _hiveCombo = new ComboBox { MinWidth = 96 };
        foreach (RegistryHiveKind h in Enum.GetValues<RegistryHiveKind>())
        {
            _hiveCombo.Items.Add(h.ToShortName());
        }
        _hiveCombo.SelectedIndex = 0;
        _hiveCombo.SelectionChanged += (_, _) =>
        {
            if (_suppressHiveChange) return;
            if (_hiveCombo.SelectedIndex >= 0 && _hiveCombo.SelectedIndex < 5)
            {
                var nextHive = (RegistryHiveKind)_hiveCombo.SelectedIndex;
                if (!nextHive.IsSafeWritable())
                {
                    _hkcuEditModeEnabled = false;
                    if (_hkcuEditToggle is not null)
                    {
                        _hkcuEditToggle.IsChecked = false;
                    }
                }
                Navigate(nextHive, string.Empty);
            }
        };
        Grid.SetColumn(_hiveCombo, 0);
        navGrid.Children.Add(_hiveCombo);

        Button upBtn = WindowsSystemTheme.MakeCompactIconButton("\uE74A", "Go up one parent key");
        upBtn.Click += (_, _) => Navigate(_currentHive, RegistryExplorerService.GetParentPath(_currentSubKeyPath));
        Grid.SetColumn(upBtn, 1);
        navGrid.Children.Add(upBtn);

        _pathBox = new TextBox
        {
            PlaceholderText = @"Subkey path (e.g. Environment or HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion)",
            FontFamily = WindowsSystemTheme.MonospaceFont,
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        _pathBox.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter)
            {
                NavigateFromAddressBar();
            }
        };
        Grid.SetColumn(_pathBox, 2);
        navGrid.Children.Add(_pathBox);

        Button goBtn = WindowsSystemTheme.MakeIconTextButton("\uE72A", "Go", accent: false, "Navigate to entered registry path");
        goBtn.Click += (_, _) => NavigateFromAddressBar();
        Grid.SetColumn(goBtn, 3);
        navGrid.Children.Add(goBtn);

        Button refreshBtn = WindowsSystemTheme.MakeCompactIconButton("\uE72C", "Refresh current key");
        refreshBtn.Click += (_, _) => BrowseCurrentKey();
        Grid.SetColumn(refreshBtn, 4);
        navGrid.Children.Add(refreshBtn);

        Button copyPathBtn = WindowsSystemTheme.MakeIconTextButton("\uE8C8", "Copy Path", accent: false, "Copy full registry key path");
        copyPathBtn.Click += (_, _) =>
        {
            string full = RegistryExplorerService.BuildFullPath(_currentHive, _currentSubKeyPath);
            _context.Workbench.CopyToClipboard(full);
            _context.Workbench.ShowNotification("Copied", full, NotificationLevel.Info);
        };
        Grid.SetColumn(copyPathBtn, 5);
        navGrid.Children.Add(copyPathBtn);

        Button exportRegBtn = WindowsSystemTheme.MakeIconTextButton("\uE74E", "Export .reg", accent: false, "Export current key & values to Windows Registry Editor 5.00 (.reg) file");
        exportRegBtn.Click += async (_, _) => await ExportCurrentKeyAsync();
        Grid.SetColumn(exportRegBtn, 6);
        navGrid.Children.Add(exportRegBtn);

        Grid.SetRow(navGrid, 0);
        root.Children.Add(navGrid);

        // Row 1: Search bar + Safety badge + Guarded HKCU edit controls
        var toolsGrid = new Grid { ColumnSpacing = 8 };
        toolsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toolsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var searchPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        _searchBox = new TextBox
        {
            PlaceholderText = "Search subkeys & values under current key…",
            MinWidth = 260,
            Width = 300
        };
        _searchBox.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter)
            {
                _ = StartSearchAsync();
            }
        };
        searchPanel.Children.Add(_searchBox);

        _searchBtn = WindowsSystemTheme.MakeIconTextButton("\uE721", "Search", accent: false, "Bounded recursive search under current key");
        _searchBtn.Click += (_, _) => _ = StartSearchAsync();
        searchPanel.Children.Add(_searchBtn);

        _clearSearchBtn = WindowsSystemTheme.MakeCompactIconButton("\uE711", "Clear search results");
        _clearSearchBtn.Visibility = Visibility.Collapsed;
        _clearSearchBtn.Click += (_, _) => ClearSearchResults();
        searchPanel.Children.Add(_clearSearchBtn);

        Grid.SetColumn(searchPanel, 0);
        toolsGrid.Children.Add(searchPanel);

        var editPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        _safetyBadgeHost = new Border();
        editPanel.Children.Add(_safetyBadgeHost);

        _hkcuEditToggle = new ToggleButton
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                Children =
                {
                    WindowsSystemTheme.MakeIcon("\uE70F", 12),
                    new TextBlock { Text = "HKCU Edit", FontSize = 12, VerticalAlignment = VerticalAlignment.Center }
                }
            },
            Padding = new Thickness(9, 4, 9, 4)
        };
        ToolTipService.SetToolTip(_hkcuEditToggle, "Enable guarded create/edit/delete for HKCU only. HKLM/HKCR/HKU/HKCC are always locked Read-Only.");
        _hkcuEditToggle.Checked += (_, _) =>
        {
            if (!_currentHive.IsSafeWritable())
            {
                _hkcuEditToggle.IsChecked = false;
                return;
            }
            _hkcuEditModeEnabled = true;
            UpdateSafetyAndEditControls();
        };
        _hkcuEditToggle.Unchecked += (_, _) =>
        {
            _hkcuEditModeEnabled = false;
            UpdateSafetyAndEditControls();
        };
        editPanel.Children.Add(_hkcuEditToggle);

        _addValueBtn = WindowsSystemTheme.MakeIconTextButton("\uE710", "Value", accent: false, "Create or overwrite a value in this HKCU key");
        _addValueBtn.Click += async (_, _) => await ShowEditValueDialogAsync(null);
        editPanel.Children.Add(_addValueBtn);

        _addSubKeyBtn = WindowsSystemTheme.MakeIconTextButton("\uE8F4", "SubKey", accent: false, "Create a child subkey under this HKCU key");
        _addSubKeyBtn.Click += async (_, _) => await ShowCreateSubKeyDialogAsync();
        editPanel.Children.Add(_addSubKeyBtn);

        _editValueBtn = WindowsSystemTheme.MakeCompactIconButton("\uE70F", "Edit selected HKCU value");
        _editValueBtn.Click += async (_, _) =>
        {
            if (_selectedValue is not null)
            {
                await ShowEditValueDialogAsync(_selectedValue);
            }
        };
        editPanel.Children.Add(_editValueBtn);

        _deleteValueBtn = WindowsSystemTheme.MakeCompactIconButton("\uE74D", "Delete selected HKCU value");
        _deleteValueBtn.Click += async (_, _) => await DeleteSelectedValueAsync();
        editPanel.Children.Add(_deleteValueBtn);

        Grid.SetColumn(editPanel, 1);
        toolsGrid.Children.Add(editPanel);

        Grid.SetRow(toolsGrid, 1);
        root.Children.Add(toolsGrid);

        // Row 2: Warning / Access-Denied banner
        _statusBannerText = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };
        _statusBanner = new Border
        {
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(10, 6, 10, 6),
            BorderThickness = new Thickness(1),
            Visibility = Visibility.Collapsed,
            Child = _statusBannerText
        };
        Grid.SetRow(_statusBanner, 2);
        root.Children.Add(_statusBanner);

        // Row 3: Search Results drawer
        var searchResultsBody = new StackPanel { Spacing = 6 };
        _searchResultsHeader = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold };
        searchResultsBody.Children.Add(_searchResultsHeader);
        _searchResultsList = new StackPanel { Spacing = 3 };
        searchResultsBody.Children.Add(new ScrollViewer
        {
            MaxHeight = 165,
            Content = _searchResultsList,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        });
        _searchResultsCard = WindowsSystemTheme.MakeCard(this, searchResultsBody, new Thickness(10, 8, 10, 8));
        _searchResultsCard.Visibility = Visibility.Collapsed;
        Grid.SetRow(_searchResultsCard, 3);
        root.Children.Add(_searchResultsCard);

        // Row 4: Split view — Left Subkeys (1.1*), Right Values (1.9*)
        var splitGrid = new Grid { ColumnSpacing = 10 };
        splitGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star), MinWidth = 220 });
        splitGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.9, GridUnitType.Star), MinWidth = 300 });

        // Subkeys Card
        var subKeysContainer = new Grid { RowSpacing = 6 };
        subKeysContainer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        subKeysContainer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _subKeysHeader = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold };
        Grid.SetRow(_subKeysHeader, 0);
        subKeysContainer.Children.Add(_subKeysHeader);

        _subKeysList = new StackPanel { Spacing = 2 };
        var subKeysScroll = new ScrollViewer
        {
            Content = _subKeysList,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        Grid.SetRow(subKeysScroll, 1);
        subKeysContainer.Children.Add(subKeysScroll);

        Border subKeysCard = WindowsSystemTheme.MakeCard(this, subKeysContainer, new Thickness(8));
        Grid.SetColumn(subKeysCard, 0);
        splitGrid.Children.Add(subKeysCard);

        // Values Card
        var valuesContainer = new Grid { RowSpacing = 6 };
        valuesContainer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        valuesContainer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _valuesHeader = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold };
        Grid.SetRow(_valuesHeader, 0);
        valuesContainer.Children.Add(_valuesHeader);

        _valuesList = new StackPanel { Spacing = 2 };
        var valuesScroll = new ScrollViewer
        {
            Content = _valuesList,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        Grid.SetRow(valuesScroll, 1);
        valuesContainer.Children.Add(valuesScroll);

        Border valuesCard = WindowsSystemTheme.MakeCard(this, valuesContainer, new Thickness(8));
        Grid.SetColumn(valuesCard, 1);
        splitGrid.Children.Add(valuesCard);

        Grid.SetRow(splitGrid, 4);
        root.Children.Add(splitGrid);

        // Row 5: Selected value detail inspector
        var detailStack = new StackPanel { Spacing = 4 };
        var detailTop = new Grid();
        detailTop.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        detailTop.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _valueDetailTitle = new TextBlock
        {
            Text = "Select a registry value to inspect full data",
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(_valueDetailTitle, 0);
        detailTop.Children.Add(_valueDetailTitle);

        Button copyValBtn = WindowsSystemTheme.MakeCompactIconButton("\uE8C8", "Copy selected value data");
        copyValBtn.Click += (_, _) =>
        {
            if (_selectedValue is not null)
            {
                _context.Workbench.CopyToClipboard(_selectedValue.DisplayData);
                _context.Workbench.ShowNotification("Copied", $"Copied value '{_selectedValue.DisplayName}'.", NotificationLevel.Info);
            }
        };
        Grid.SetColumn(copyValBtn, 1);
        detailTop.Children.Add(copyValBtn);
        detailStack.Children.Add(detailTop);

        _valueDetailBox = WindowsSystemTheme.MakeMonospaceEditor("Value data preview…", acceptsReturn: true, isReadOnly: true, minHeight: 54);
        _valueDetailBox.MaxHeight = 84;
        detailStack.Children.Add(_valueDetailBox);

        _valueDetailCard = WindowsSystemTheme.MakeCard(this, detailStack, new Thickness(8, 6, 8, 6));
        Grid.SetRow(_valueDetailCard, 5);
        root.Children.Add(_valueDetailCard);

        Content = root;

        ActualThemeChanged += (_, _) => ApplyTheme();
        Loaded += (_, _) => ApplyTheme();

        // Explicit initial load in constructor
        BrowseCurrentKey();
        ApplyTheme();
    }

    public void Navigate(RegistryHiveKind hive, string subKeyPath)
    {
        _currentHive = hive;
        _currentSubKeyPath = RegistryExplorerService.NormalizeSubKeyPath(subKeyPath);
        _selectedValue = null;

        if (!_currentHive.IsSafeWritable())
        {
            _hkcuEditModeEnabled = false;
            _hkcuEditToggle.IsChecked = false;
        }

        _suppressHiveChange = true;
        _hiveCombo.SelectedIndex = (int)hive;
        _suppressHiveChange = false;

        _pathBox.Text = _currentSubKeyPath;
        BrowseCurrentKey();
    }

    public void NavigateRawPath(string rawPath)
    {
        if (RegistryExplorerService.TryParseFullPath(rawPath, out RegistryHiveKind hive, out string subKey))
        {
            Navigate(hive, subKey);
        }
        else
        {
            Navigate(_currentHive, rawPath);
        }
    }

    private void NavigateFromAddressBar()
    {
        string raw = _pathBox.Text?.Trim() ?? string.Empty;
        if (RegistryExplorerService.TryParseFullPath(raw, out RegistryHiveKind parsedHive, out string parsedSub))
        {
            Navigate(parsedHive, parsedSub);
        }
        else
        {
            Navigate(_currentHive, raw);
        }
    }

    private void BrowseCurrentKey()
    {
        _pathBox.Text = _currentSubKeyPath;
        _lastBrowseResult = _registryService.BrowseKey(_currentHive, _currentSubKeyPath);
        _selectedValue = _lastBrowseResult.Values.FirstOrDefault();
        RenderBrowseResult();
        UpdateSafetyAndEditControls();
    }

    private void RenderBrowseResult()
    {
        _subKeysList.Children.Clear();
        _valuesList.Children.Clear();

        if (_lastBrowseResult is null)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(_lastBrowseResult.ErrorMessage))
        {
            _statusBanner.Visibility = Visibility.Visible;
            _statusBannerText.Text = _lastBrowseResult.ErrorMessage;
            _statusBanner.Background = _lastBrowseResult.AccessDenied
                ? WindowsSystemTheme.WarningBackground(this)
                : WindowsSystemTheme.ErrorBackground(this);
            _statusBanner.BorderBrush = _lastBrowseResult.AccessDenied
                ? WindowsSystemTheme.WarningForeground(this)
                : WindowsSystemTheme.ErrorForeground(this);
            _statusBannerText.Foreground = _lastBrowseResult.AccessDenied
                ? WindowsSystemTheme.WarningForeground(this)
                : WindowsSystemTheme.ErrorForeground(this);
        }
        else
        {
            _statusBanner.Visibility = Visibility.Collapsed;
        }

        _subKeysHeader.Text = $"Subkeys ({_lastBrowseResult.SubKeys.Count}) — {_lastBrowseResult.FullPath}";
        _subKeysHeader.Foreground = WindowsSystemTheme.PrimaryText(this);

        // Parent shortcut row when nested
        if (!string.IsNullOrEmpty(_lastBrowseResult.SubKeyPath))
        {
            var parentRow = MakeSubKeyRow("..", "Parent key", isDenied: false, isParent: true, () =>
            {
                Navigate(_currentHive, RegistryExplorerService.GetParentPath(_currentSubKeyPath));
            });
            _subKeysList.Children.Add(parentRow);
        }

        const int subKeyRenderCap = 400;
        int renderedSubKeys = 0;
        foreach (RegistryNodeInfo node in _lastBrowseResult.SubKeys)
        {
            if (renderedSubKeys >= subKeyRenderCap)
            {
                _subKeysList.Children.Add(new TextBlock
                {
                    Text = $"Showing first {subKeyRenderCap} of {_lastBrowseResult.SubKeys.Count} subkeys. Use the address bar or Search to jump directly.",
                    FontSize = 11,
                    Margin = new Thickness(6, 6, 6, 4),
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = WindowsSystemTheme.SecondaryText(this)
                });
                break;
            }

            string meta = node.AccessDenied
                ? "Locked"
                : (node.SubKeyCount >= 0 ? $"{node.SubKeyCount}k · {node.ValueCount}v" : string.Empty);

            RegistryNodeInfo captured = node;
            _subKeysList.Children.Add(MakeSubKeyRow(
                captured.Name,
                meta,
                captured.AccessDenied,
                isParent: false,
                () => Navigate(captured.Hive, captured.SubKeyPath)));
            renderedSubKeys++;
        }

        if (_lastBrowseResult.SubKeys.Count == 0)
        {
            _subKeysList.Children.Add(new TextBlock
            {
                Text = "No child subkeys.",
                FontSize = 11.5,
                Margin = new Thickness(6, 4, 6, 4),
                Foreground = WindowsSystemTheme.SecondaryText(this)
            });
        }

        _valuesHeader.Text = $"Values ({_lastBrowseResult.Values.Count})";
        _valuesHeader.Foreground = WindowsSystemTheme.PrimaryText(this);

        int idx = 0;
        foreach (RegistryValueItem item in _lastBrowseResult.Values)
        {
            bool isSelected = _selectedValue is not null &&
                              string.Equals(_selectedValue.Name, item.Name, StringComparison.OrdinalIgnoreCase);

            var rowGrid = new Grid { ColumnSpacing = 8 };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star), MinWidth = 110 });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.6, GridUnitType.Star), MinWidth = 140 });

            var nameText = new TextBlock
            {
                Text = item.DisplayName,
                FontFamily = WindowsSystemTheme.MonospaceFont,
                FontSize = 11.5,
                FontWeight = isSelected ? FontWeights.SemiBold : FontWeights.Normal,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = WindowsSystemTheme.PrimaryText(this)
            };
            Grid.SetColumn(nameText, 0);
            rowGrid.Children.Add(nameText);

            (Microsoft.UI.Xaml.Media.Brush fg, Microsoft.UI.Xaml.Media.Brush bg) = WindowsSystemTheme.RegistryKindColors(this, item.Kind);
            Border kindBadge = WindowsSystemTheme.MakePillBadge(item.Kind, this, fg, bg, monospace: true);
            Grid.SetColumn(kindBadge, 1);
            rowGrid.Children.Add(kindBadge);

            var dataText = new TextBlock
            {
                Text = item.DisplayData,
                FontFamily = WindowsSystemTheme.MonospaceFont,
                FontSize = 11.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = WindowsSystemTheme.SecondaryText(this)
            };
            Grid.SetColumn(dataText, 2);
            rowGrid.Children.Add(dataText);

            var btn = new Button
            {
                Content = rowGrid,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(8, 5, 8, 5),
                BorderThickness = new Thickness(0),
                Background = isSelected
                    ? WindowsSystemTheme.SelectedRowBackground(this)
                    : (idx % 2 == 1 ? WindowsSystemTheme.ZebraRowBackground(this) : new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent))
            };
            ToolTipService.SetToolTip(btn, $"{item.DisplayName} ({item.Kind})\n{item.DisplayData}");
            RegistryValueItem capturedItem = item;
            btn.Click += (_, _) =>
            {
                _selectedValue = capturedItem;
                RenderBrowseResult();
                UpdateSafetyAndEditControls();
            };

            _valuesList.Children.Add(btn);
            idx++;
        }

        if (_lastBrowseResult.Values.Count == 0)
        {
            _valuesList.Children.Add(new TextBlock
            {
                Text = "No values in this key.",
                FontSize = 11.5,
                Margin = new Thickness(6, 4, 6, 4),
                Foreground = WindowsSystemTheme.SecondaryText(this)
            });
        }

        RenderSelectedValueDetail();
    }

    private Button MakeSubKeyRow(string label, string meta, bool isDenied, bool isParent, Action onClick)
    {
        var grid = new Grid { ColumnSpacing = 6 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        string glyph = isParent ? "\uE74A" : (isDenied ? "\uE72E" : "\uE8B7");
        Microsoft.UI.Xaml.Media.Brush iconColor = isDenied
            ? WindowsSystemTheme.WarningForeground(this)
            : WindowsSystemTheme.AccentText(this);

        FontIcon icon = WindowsSystemTheme.MakeIcon(glyph, 12, iconColor);
        Grid.SetColumn(icon, 0);
        grid.Children.Add(icon);

        var nameBlock = new TextBlock
        {
            Text = label,
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = WindowsSystemTheme.PrimaryText(this)
        };
        Grid.SetColumn(nameBlock, 1);
        grid.Children.Add(nameBlock);

        if (!string.IsNullOrEmpty(meta))
        {
            var metaBlock = new TextBlock
            {
                Text = meta,
                FontSize = 10.5,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = isDenied ? WindowsSystemTheme.WarningForeground(this) : WindowsSystemTheme.SecondaryText(this)
            };
            Grid.SetColumn(metaBlock, 2);
            grid.Children.Add(metaBlock);
        }

        var btn = new Button
        {
            Content = grid,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(7, 4, 7, 4),
            BorderThickness = new Thickness(0),
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent)
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private void RenderSelectedValueDetail()
    {
        if (_selectedValue is null)
        {
            _valueDetailTitle.Text = "Select a registry value to inspect full data";
            _valueDetailTitle.Foreground = WindowsSystemTheme.SecondaryText(this);
            _valueDetailBox.Text = string.Empty;
            return;
        }

        _valueDetailTitle.Text = $"{_selectedValue.DisplayName}  [{_selectedValue.Kind}]";
        _valueDetailTitle.Foreground = WindowsSystemTheme.PrimaryText(this);
        _valueDetailBox.Text = _selectedValue.DisplayData;
    }

    private void UpdateSafetyAndEditControls()
    {
        bool isHkcu = _currentHive.IsSafeWritable();
        bool canEditNow = isHkcu && _hkcuEditModeEnabled && !string.IsNullOrEmpty(_currentSubKeyPath);

        if (!isHkcu)
        {
            _safetyBadgeHost.Child = WindowsSystemTheme.MakePillBadge(
                $"Read-Only ({_currentHive.ToShortName()} Locked)",
                this,
                WindowsSystemTheme.InfoForeground(this),
                WindowsSystemTheme.InfoBackground(this));
        }
        else if (_hkcuEditModeEnabled)
        {
            _safetyBadgeHost.Child = WindowsSystemTheme.MakePillBadge(
                "HKCU Guarded Edit ON",
                this,
                WindowsSystemTheme.WarningForeground(this),
                WindowsSystemTheme.WarningBackground(this));
        }
        else
        {
            _safetyBadgeHost.Child = WindowsSystemTheme.MakePillBadge(
                "Read-Only (Safe)",
                this,
                WindowsSystemTheme.SuccessForeground(this),
                WindowsSystemTheme.SuccessBackground(this));
        }

        _hkcuEditToggle.IsEnabled = isHkcu;
        _addValueBtn.Visibility = isHkcu && _hkcuEditModeEnabled ? Visibility.Visible : Visibility.Collapsed;
        _addSubKeyBtn.Visibility = isHkcu && _hkcuEditModeEnabled ? Visibility.Visible : Visibility.Collapsed;
        _editValueBtn.Visibility = isHkcu && _hkcuEditModeEnabled ? Visibility.Visible : Visibility.Collapsed;
        _deleteValueBtn.Visibility = isHkcu && _hkcuEditModeEnabled ? Visibility.Visible : Visibility.Collapsed;

        _addValueBtn.IsEnabled = canEditNow;
        _addSubKeyBtn.IsEnabled = isHkcu && _hkcuEditModeEnabled;
        _editValueBtn.IsEnabled = canEditNow && _selectedValue is not null;
        _deleteValueBtn.IsEnabled = canEditNow && _selectedValue is not null;
    }

    private async Task StartSearchAsync()
    {
        string query = _searchBox.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(query))
        {
            ClearSearchResults();
            return;
        }

        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = new CancellationTokenSource();
        CancellationToken ct = _searchCts.Token;

        RegistryHiveKind hive = _currentHive;
        string startPath = _currentSubKeyPath;

        _searchBtn.IsEnabled = false;
        _searchResultsCard.Visibility = Visibility.Visible;
        _clearSearchBtn.Visibility = Visibility.Visible;
        _searchResultsHeader.Text = $"Searching '{query}' under {RegistryExplorerService.BuildFullPath(hive, startPath)}…";
        _searchResultsList.Children.Clear();

        try
        {
            IReadOnlyList<RegistrySearchHit> hits = await Task.Run(
                () => _registryService.Search(hive, startPath, query, maxResults: 120, maxNodesVisited: 3500, ct),
                ct);

            if (ct.IsCancellationRequested) return;

            _searchHits = hits;
            RenderSearchHits(query);
        }
        catch (OperationCanceledException)
        {
            // Ignore cancelled search.
        }
        finally
        {
            _searchBtn.IsEnabled = true;
        }
    }

    private void RenderSearchHits(string query)
    {
        _searchResultsList.Children.Clear();
        _searchResultsHeader.Text = $"Search results for \"{query}\" — {_searchHits.Count} hit(s) (bounded recursive scan)";
        _searchResultsHeader.Foreground = WindowsSystemTheme.PrimaryText(this);

        if (_searchHits.Count == 0)
        {
            _searchResultsList.Children.Add(new TextBlock
            {
                Text = "No matching keys or values found within scan bounds.",
                FontSize = 11.5,
                Foreground = WindowsSystemTheme.SecondaryText(this)
            });
            return;
        }

        foreach (RegistrySearchHit hit in _searchHits)
        {
            var stack = new StackPanel { Spacing = 1 };
            stack.Children.Add(new TextBlock
            {
                Text = hit.FullPath,
                FontFamily = WindowsSystemTheme.MonospaceFont,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = WindowsSystemTheme.AccentText(this)
            });
            stack.Children.Add(new TextBlock
            {
                Text = hit.MatchSummary,
                FontFamily = WindowsSystemTheme.MonospaceFont,
                FontSize = 11,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = WindowsSystemTheme.SecondaryText(this)
            });

            var btn = new Button
            {
                Content = stack,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(7, 4, 7, 4),
                BorderThickness = new Thickness(0),
                Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent)
            };
            RegistrySearchHit captured = hit;
            btn.Click += (_, _) => Navigate(captured.Hive, captured.SubKeyPath);
            _searchResultsList.Children.Add(btn);
        }
    }

    private void ClearSearchResults()
    {
        _searchCts?.Cancel();
        _searchHits = Array.Empty<RegistrySearchHit>();
        _searchResultsCard.Visibility = Visibility.Collapsed;
        _clearSearchBtn.Visibility = Visibility.Collapsed;
    }

    private async Task ExportCurrentKeyAsync()
    {
        string regText = await Task.Run(() =>
            _registryService.ExportKeyToRegFormat(_currentHive, _currentSubKeyPath, includeSubKeys: false));

        string leaf = string.IsNullOrEmpty(_currentSubKeyPath)
            ? _currentHive.ToShortName()
            : _currentSubKeyPath.Split('\\').Last();
        string safeName = string.Concat(leaf.Select(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' ? ch : '_'));

        await WindowsSystemTheme.SaveTextWithPickerAsync(
            _context,
            $"{safeName}_export",
            "Windows Registry File",
            ".reg",
            regText);
    }

    private async Task ShowEditValueDialogAsync(RegistryValueItem? existing)
    {
        if (XamlRoot is null || !_currentHive.IsSafeWritable() || !_hkcuEditModeEnabled)
        {
            return;
        }

        var panel = new StackPanel { Spacing = 8, MinWidth = 380 };
        panel.Children.Add(new TextBlock
        {
            Text = $"Target Key: HKCU\\{_currentSubKeyPath}",
            FontFamily = WindowsSystemTheme.MonospaceFont,
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Foreground = WindowsSystemTheme.SecondaryText(this)
        });

        var nameBox = new TextBox
        {
            Header = "Value Name (leave empty for (Default))",
            Text = existing?.Name ?? string.Empty,
            IsReadOnly = existing is not null
        };
        panel.Children.Add(nameBox);

        var kindCombo = new ComboBox
        {
            Header = "Value Type",
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        string[] editableKinds = ["REG_SZ", "REG_EXPAND_SZ", "REG_DWORD", "REG_QWORD", "REG_MULTI_SZ", "REG_BINARY"];
        foreach (string k in editableKinds) kindCombo.Items.Add(k);
        int existingIdx = existing is not null ? Array.IndexOf(editableKinds, existing.Kind) : 0;
        kindCombo.SelectedIndex = existingIdx >= 0 ? existingIdx : 0;
        panel.Children.Add(kindCombo);

        TextBox dataBox = WindowsSystemTheme.MakeMonospaceEditor(
            "Enter value data (for REG_MULTI_SZ use one line per string; for REG_BINARY use hex bytes like '01 A4 FF')",
            acceptsReturn: true,
            isReadOnly: false,
            minHeight: 88);
        // AcceptsReturn already set before assigning Text!
        dataBox.Text = existing is not null ? RegistryExplorerService.FormatEditableRawInput(existing) : string.Empty;
        panel.Children.Add(dataBox);

        var dialog = new ContentDialog
        {
            Title = existing is null ? "Create HKCU Registry Value" : $"Edit HKCU Value '{existing.DisplayName}'",
            Content = panel,
            PrimaryButtonText = "Save to HKCU",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme
        };

        ContentDialogResult res = await dialog.ShowAsync();
        if (res != ContentDialogResult.Primary) return;

        string chosenKind = kindCombo.SelectedItem?.ToString() ?? "REG_SZ";
        RegistryWriteResult writeResult = _registryService.SetHkcuValue(
            _currentHive,
            _currentSubKeyPath,
            nameBox.Text ?? string.Empty,
            chosenKind,
            dataBox.Text ?? string.Empty);

        _context.Workbench.ShowNotification(
            writeResult.Succeeded ? "Registry Updated" : "Write Blocked",
            writeResult.Message,
            writeResult.Succeeded ? NotificationLevel.Success : NotificationLevel.Error);

        if (writeResult.Succeeded)
        {
            BrowseCurrentKey();
        }
    }

    private async Task ShowCreateSubKeyDialogAsync()
    {
        if (XamlRoot is null || !_currentHive.IsSafeWritable() || !_hkcuEditModeEnabled)
        {
            return;
        }

        var nameBox = new TextBox
        {
            Header = $"New Subkey under HKCU\\{_currentSubKeyPath}",
            PlaceholderText = "e.g. MyTestSubKey",
            MinWidth = 340
        };

        var dialog = new ContentDialog
        {
            Title = "Create HKCU Subkey",
            Content = nameBox,
            PrimaryButtonText = "Create",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        RegistryWriteResult res = _registryService.CreateHkcuSubKey(_currentHive, _currentSubKeyPath, nameBox.Text ?? string.Empty);
        _context.Workbench.ShowNotification(
            res.Succeeded ? "Subkey Created" : "Create Failed",
            res.Message,
            res.Succeeded ? NotificationLevel.Success : NotificationLevel.Error);

        if (res.Succeeded)
        {
            BrowseCurrentKey();
        }
    }

    private async Task DeleteSelectedValueAsync()
    {
        if (XamlRoot is null || _selectedValue is null || !_currentHive.IsSafeWritable() || !_hkcuEditModeEnabled)
        {
            return;
        }

        var dialog = new ContentDialog
        {
            Title = "Delete HKCU Value",
            Content = new TextBlock
            {
                Text = $"Delete value '{_selectedValue.DisplayName}' from HKCU\\{_currentSubKeyPath}?",
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 380
            },
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        RegistryWriteResult res = _registryService.DeleteHkcuValue(_currentHive, _currentSubKeyPath, _selectedValue.Name);
        _context.Workbench.ShowNotification(
            res.Succeeded ? "Value Deleted" : "Delete Blocked",
            res.Message,
            res.Succeeded ? NotificationLevel.Success : NotificationLevel.Error);

        if (res.Succeeded)
        {
            _selectedValue = null;
            BrowseCurrentKey();
        }
    }

    public void ApplyTheme()
    {
        RenderBrowseResult();
        UpdateSafetyAndEditControls();
        if (_searchHits.Count > 0 && _searchResultsCard.Visibility == Visibility.Visible)
        {
            RenderSearchHits(_searchBox.Text?.Trim() ?? string.Empty);
        }
    }
}
