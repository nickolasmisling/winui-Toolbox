using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Toolbox.Contracts;
using Toolbox.Extension.PowerRename.Core;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using WinRT.Interop;

namespace Toolbox.Extension.PowerRename.UI;

/// <summary>
/// Main PowerRename workspace tab: folder &amp; filter bar, search/replace &amp; transform rule builder,
/// live preview table with conflict badges, atomic Apply, Undo Last Batch, and CSV export.
/// </summary>
internal sealed class PowerRenameTabView : UserControl
{
    private const int MaxRenderedRows = 400;

    private readonly IExtensionContext _context;
    private readonly PowerRenameEngine _engine;
    private readonly Action<string> _updateStatusBar;
    private readonly Action<string> _onFolderLoaded;
    private readonly Action _onUndoStateChanged;

    private readonly TextBox _folderBox;
    private readonly TextBox _filterBox;
    private readonly CheckBox _includeFilesCheck;
    private readonly CheckBox _includeFoldersCheck;
    private readonly CheckBox _includeSubfoldersCheck;

    private readonly TextBox _searchBox;
    private readonly TextBox _replaceBox;
    private readonly CheckBox _useRegexCheck;
    private readonly CheckBox _caseSensitiveCheck;
    private readonly CheckBox _matchAllCheck;
    private readonly CheckBox _enumerateCheck;
    private readonly TextBox _startBox;
    private readonly TextBox _stepBox;
    private readonly TextBox _padBox;
    private readonly ComboBox _scopeCombo;
    private readonly ComboBox _caseCombo;

    private readonly Border _errorBanner;
    private readonly TextBlock _errorText;
    private readonly CheckBox _selectAllCheck;
    private readonly Border _tableHeaderBorder;
    private readonly List<TextBlock> _headerCells = [];
    private readonly StackPanel _rowsPanel;
    private readonly TextBlock _summaryText;
    private readonly Button _exportCsvBtn;
    private readonly Button _undoBtn;
    private readonly Button _applyBtn;

    private readonly Border _folderCard;
    private readonly Border _rulesCard;
    private readonly Border _tableCard;

    private string _currentFolder = string.Empty;
    private IReadOnlyList<RenameItem> _scannedItems = Array.Empty<RenameItem>();
    private bool _scanTruncated;
    private RenamePreviewResult _preview = new();
    private bool _suppressUiEvents;

    public PowerRenameTabView(
        IExtensionContext context,
        PowerRenameEngine engine,
        Action<string> updateStatusBar,
        Action<string> onFolderLoaded,
        Action onUndoStateChanged)
    {
        _context = context;
        _engine = engine;
        _updateStatusBar = updateStatusBar;
        _onFolderLoaded = onFolderLoaded;
        _onUndoStateChanged = onUndoStateChanged;

        var root = new Grid
        {
            Padding = new Thickness(14, 12, 14, 12),
            RowSpacing = 10
        };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Folder & scan bar
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Rule builder
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Error banner
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Preview table
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Footer actions

        // 1. Folder & Scan Bar
        _folderBox = new TextBox
        {
            PlaceholderText = "Select or enter a folder path (e.g. C:\\Users\\...\\Photos)",
            FontFamily = PowerRenameTheme.MonospaceFont,
            FontSize = 12.5
        };
        _folderBox.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter)
            {
                string candidate = (_folderBox.Text ?? string.Empty).Trim().Trim('"');
                if (!string.IsNullOrWhiteSpace(candidate))
                {
                    LoadFolder(candidate);
                    e.Handled = true;
                }
            }
        };

        Button browseBtn = PowerRenameTheme.MakeIconTextButton("\uE8B7", "Browse…", accent: false, "Choose a folder to batch rename");
        browseBtn.Click += async (_, _) => await BrowseAndLoadFolderAsync();

        Button refreshBtn = PowerRenameTheme.MakeIconTextButton("\uE72C", "Rescan", accent: false, "Rescan the current folder");
        refreshBtn.Click += (_, _) =>
        {
            string candidate = (_folderBox.Text ?? string.Empty).Trim().Trim('"');
            if (!string.IsNullOrWhiteSpace(candidate))
            {
                LoadFolder(candidate);
            }
            else if (!string.IsNullOrWhiteSpace(_currentFolder))
            {
                RescanCurrentFolder();
            }
        };

        var folderRow = new Grid { ColumnSpacing = 8 };
        folderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        folderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        folderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_folderBox, 0);
        Grid.SetColumn(browseBtn, 1);
        Grid.SetColumn(refreshBtn, 2);
        folderRow.Children.Add(_folderBox);
        folderRow.Children.Add(browseBtn);
        folderRow.Children.Add(refreshBtn);

        _filterBox = new TextBox
        {
            Text = "*",
            PlaceholderText = "Filter (*.jpg;*.png)",
            FontFamily = PowerRenameTheme.MonospaceFont,
            FontSize = 12,
            Width = 170
        };
        _filterBox.TextChanged += (_, _) => RescanCurrentFolder();

        _includeFilesCheck = new CheckBox { Content = "Files", IsChecked = true, MinWidth = 0 };
        _includeFoldersCheck = new CheckBox { Content = "Folders", IsChecked = false, MinWidth = 0 };
        _includeSubfoldersCheck = new CheckBox { Content = "Subfolders", IsChecked = false, MinWidth = 0 };
        _includeFilesCheck.Checked += (_, _) => RescanCurrentFolder();
        _includeFilesCheck.Unchecked += (_, _) => RescanCurrentFolder();
        _includeFoldersCheck.Checked += (_, _) => RescanCurrentFolder();
        _includeFoldersCheck.Unchecked += (_, _) => RescanCurrentFolder();
        _includeSubfoldersCheck.Checked += (_, _) => RescanCurrentFolder();
        _includeSubfoldersCheck.Unchecked += (_, _) => RescanCurrentFolder();

        var scanOptsRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            VerticalAlignment = VerticalAlignment.Center
        };
        scanOptsRow.Children.Add(new TextBlock { Text = "Filter:", FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        scanOptsRow.Children.Add(_filterBox);
        scanOptsRow.Children.Add(_includeFilesCheck);
        scanOptsRow.Children.Add(_includeFoldersCheck);
        scanOptsRow.Children.Add(_includeSubfoldersCheck);

        var folderStack = new StackPanel { Spacing = 8 };
        folderStack.Children.Add(folderRow);
        folderStack.Children.Add(scanOptsRow);

        _folderCard = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10),
            Child = folderStack
        };
        Grid.SetRow(_folderCard, 0);
        root.Children.Add(_folderCard);

        // 2. Rule Builder Card
        _searchBox = new TextBox
        {
            PlaceholderText = "Search pattern (plain text or regex; leave empty to transform all)",
            FontFamily = PowerRenameTheme.MonospaceFont,
            FontSize = 12.5
        };
        _searchBox.TextChanged += (_, _) => OnRuleChanged();

        _replaceBox = new TextBox
        {
            PlaceholderText = "Replace with (supports $1, $2, ${counter:3})",
            FontFamily = PowerRenameTheme.MonospaceFont,
            FontSize = 12.5
        };
        _replaceBox.TextChanged += (_, _) => OnRuleChanged();

        var searchReplaceGrid = new Grid { ColumnSpacing = 10 };
        searchReplaceGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        searchReplaceGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(_searchBox, 0);
        Grid.SetColumn(_replaceBox, 1);
        searchReplaceGrid.Children.Add(_searchBox);
        searchReplaceGrid.Children.Add(_replaceBox);

        _useRegexCheck = new CheckBox { Content = "Use Regex", MinWidth = 0 };
        _caseSensitiveCheck = new CheckBox { Content = "Case Sensitive", MinWidth = 0 };
        _matchAllCheck = new CheckBox { Content = "Match All", IsChecked = true, MinWidth = 0 };
        _enumerateCheck = new CheckBox { Content = "Enumerate", MinWidth = 0 };

        foreach (CheckBox cb in new[] { _useRegexCheck, _caseSensitiveCheck, _matchAllCheck, _enumerateCheck })
        {
            cb.Checked += (_, _) => OnRuleChanged();
            cb.Unchecked += (_, _) => OnRuleChanged();
        }

        _startBox = new TextBox { Text = "1", Width = 54, FontFamily = PowerRenameTheme.MonospaceFont, FontSize = 12 };
        _stepBox = new TextBox { Text = "1", Width = 46, FontFamily = PowerRenameTheme.MonospaceFont, FontSize = 12 };
        _padBox = new TextBox { Text = "3", Width = 44, FontFamily = PowerRenameTheme.MonospaceFont, FontSize = 12 };
        _startBox.TextChanged += (_, _) => OnRuleChanged();
        _stepBox.TextChanged += (_, _) => OnRuleChanged();
        _padBox.TextChanged += (_, _) => OnRuleChanged();

        _scopeCombo = new ComboBox { MinWidth = 140 };
        _scopeCombo.Items.Add("Name Only");
        _scopeCombo.Items.Add("Extension Only");
        _scopeCombo.Items.Add("Name & Extension");
        _scopeCombo.SelectedIndex = 0;
        _scopeCombo.SelectionChanged += (_, _) => OnRuleChanged();

        _caseCombo = new ComboBox { MinWidth = 140 };
        _caseCombo.Items.Add("Case: Unchanged");
        _caseCombo.Items.Add("lowercase");
        _caseCombo.Items.Add("UPPERCASE");
        _caseCombo.Items.Add("Title Case");
        _caseCombo.Items.Add("camelCase");
        _caseCombo.Items.Add("snake_case");
        _caseCombo.Items.Add("kebab-case");
        _caseCombo.SelectedIndex = 0;
        _caseCombo.SelectionChanged += (_, _) => OnRuleChanged();

        var flagsRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            VerticalAlignment = VerticalAlignment.Center
        };
        flagsRow.Children.Add(_useRegexCheck);
        flagsRow.Children.Add(_caseSensitiveCheck);
        flagsRow.Children.Add(_matchAllCheck);
        flagsRow.Children.Add(_enumerateCheck);

        var optionsRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center
        };
        optionsRow.Children.Add(new TextBlock { Text = "Start:", FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center });
        optionsRow.Children.Add(_startBox);
        optionsRow.Children.Add(new TextBlock { Text = "Step:", FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center });
        optionsRow.Children.Add(_stepBox);
        optionsRow.Children.Add(new TextBlock { Text = "Pad:", FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center });
        optionsRow.Children.Add(_padBox);
        optionsRow.Children.Add(_scopeCombo);
        optionsRow.Children.Add(_caseCombo);

        var optionsScroller = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = optionsRow
        };

        var rulesStack = new StackPanel { Spacing = 8 };
        rulesStack.Children.Add(searchReplaceGrid);
        rulesStack.Children.Add(flagsRow);
        rulesStack.Children.Add(optionsScroller);

        _rulesCard = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10),
            Child = rulesStack
        };
        Grid.SetRow(_rulesCard, 1);
        root.Children.Add(_rulesCard);

        // 3. Error Banner
        _errorText = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };
        _errorBanner = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 6, 10, 6),
            Visibility = Visibility.Collapsed,
            Child = _errorText
        };
        Grid.SetRow(_errorBanner, 2);
        root.Children.Add(_errorBanner);

        // 4. Live Preview Table
        var tableGrid = new Grid();
        tableGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        tableGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _selectAllCheck = new CheckBox { IsChecked = true, MinWidth = 0, Padding = new Thickness(0) };
        _selectAllCheck.Checked += (_, _) => SetAllRowsSelected(true);
        _selectAllCheck.Unchecked += (_, _) => SetAllRowsSelected(false);

        var headerRow = BuildTableRowGrid();
        Grid.SetColumn(_selectAllCheck, 0);
        headerRow.Children.Add(_selectAllCheck);
        headerRow.Children.Add(MakeHeaderCell("Original Name", 1));
        headerRow.Children.Add(MakeHeaderCell("→", 2));
        headerRow.Children.Add(MakeHeaderCell("New Name", 3));
        headerRow.Children.Add(MakeHeaderCell("Status", 4));

        _tableHeaderBorder = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(10, 6, 10, 6),
            Child = headerRow
        };
        Grid.SetRow(_tableHeaderBorder, 0);
        tableGrid.Children.Add(_tableHeaderBorder);

        _rowsPanel = new StackPanel { Spacing = 0 };
        var tableScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = _rowsPanel
        };
        Grid.SetRow(tableScroll, 1);
        tableGrid.Children.Add(tableScroll);

        _tableCard = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Child = tableGrid
        };
        Grid.SetRow(_tableCard, 3);
        root.Children.Add(_tableCard);

        // 5. Footer Action Bar
        _summaryText = new TextBlock
        {
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center
        };

        _exportCsvBtn = PowerRenameTheme.MakeIconTextButton("\uEDE1", "Export CSV", accent: false, "Export rename preview table to CSV");
        _exportCsvBtn.Click += async (_, _) => await ExportCsvAsync();

        _undoBtn = PowerRenameTheme.MakeIconTextButton("\uE7A7", "Undo Last Batch", accent: false, "Restore original names from the last applied batch");
        _undoBtn.Click += (_, _) => UndoLastBatch();

        _applyBtn = PowerRenameTheme.MakeIconTextButton("\uE73E", "Apply Rename", accent: true, "Execute the selected renames on disk");
        _applyBtn.Click += (_, _) => ApplyRename();

        var footerGrid = new Grid { ColumnSpacing = 8 };
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_summaryText, 0);
        Grid.SetColumn(_exportCsvBtn, 1);
        Grid.SetColumn(_undoBtn, 2);
        Grid.SetColumn(_applyBtn, 3);
        footerGrid.Children.Add(_summaryText);
        footerGrid.Children.Add(_exportCsvBtn);
        footerGrid.Children.Add(_undoBtn);
        footerGrid.Children.Add(_applyBtn);

        Grid.SetRow(footerGrid, 4);
        root.Children.Add(footerGrid);

        Content = root;

        Loaded += (_, _) => ApplyThemeAndRender();
        ActualThemeChanged += (_, _) => ApplyThemeAndRender();

        // Explicit initial render
        ApplyThemeAndRender();
    }

    public async Task BrowseAndLoadFolderAsync()
    {
        var picker = new FolderPicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary
        };
        picker.FileTypeFilter.Add("*");

        if (_context.MainWindowHandle != IntPtr.Zero)
        {
            InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);
        }

        StorageFolder? folder = await picker.PickSingleFolderAsync();
        if (folder is not null && !string.IsNullOrWhiteSpace(folder.Path))
        {
            LoadFolder(folder.Path);
        }
    }

    public void LoadFolder(string folderPath, IReadOnlyList<string>? preselectedPaths = null)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
        {
            _context.Workbench.ShowNotification("Folder Not Found", $"Could not locate '{folderPath}'.", NotificationLevel.Error);
            return;
        }

        _currentFolder = folderPath;
        _suppressUiEvents = true;
        _folderBox.Text = folderPath;
        _suppressUiEvents = false;

        _onFolderLoaded(folderPath);
        RescanCurrentFolder(preselectedPaths);
    }

    public void ApplyPreset(RenamePreset preset)
    {
        RenameRuleOptions opts = preset.CreateOptions();
        _suppressUiEvents = true;
        _searchBox.Text = opts.SearchPattern;
        _replaceBox.Text = opts.ReplacePattern;
        _useRegexCheck.IsChecked = opts.UseRegex;
        _caseSensitiveCheck.IsChecked = opts.CaseSensitive;
        _matchAllCheck.IsChecked = opts.MatchAllOccurrences;
        _enumerateCheck.IsChecked = opts.EnumerateItems;
        _startBox.Text = opts.EnumerateStart.ToString(CultureInfo.InvariantCulture);
        _stepBox.Text = opts.EnumerateStep.ToString(CultureInfo.InvariantCulture);
        _padBox.Text = opts.EnumeratePadding.ToString(CultureInfo.InvariantCulture);
        _scopeCombo.SelectedIndex = (int)opts.Scope;
        _caseCombo.SelectedIndex = (int)opts.CaseTransform;
        _suppressUiEvents = false;

        RecomputeAndRenderPreview();
    }

    public void UndoLastBatch()
    {
        RenameApplyResult res = _engine.UndoLastBatch();
        _onUndoStateChanged();

        if (!res.Success)
        {
            _context.Workbench.ShowNotification("Undo Failed", res.Error ?? "Unknown error", NotificationLevel.Error);
            UpdateActionButtons();
            return;
        }

        _context.Workbench.ShowNotification(
            "Undo Complete",
            $"Restored {res.RenamedCount} item(s) to their original names.",
            NotificationLevel.Success);

        if (!string.IsNullOrEmpty(_currentFolder))
        {
            RescanCurrentFolder();
        }
        else
        {
            UpdateActionButtons();
        }
    }

    private void RescanCurrentFolder(IReadOnlyList<string>? preselectedPaths = null)
    {
        if (_suppressUiEvents || string.IsNullOrWhiteSpace(_currentFolder) || !Directory.Exists(_currentFolder))
        {
            return;
        }

        RenameRuleOptions opts = BuildRuleOptions();
        (_scannedItems, _scanTruncated) = PowerRenameEngine.ScanDirectory(_currentFolder, opts);
        RecomputeAndRenderPreview(preselectedPaths);
    }

    private void OnRuleChanged()
    {
        if (_suppressUiEvents)
        {
            return;
        }

        RecomputeAndRenderPreview();
    }

    private void RecomputeAndRenderPreview(IReadOnlyList<string>? preselectedPaths = null)
    {
        RenameRuleOptions opts = BuildRuleOptions();
        _preview = PowerRenameEngine.ComputePreview(_scannedItems, opts);
        _preview.Truncated = _scanTruncated;

        if (preselectedPaths is { Count: > 0 })
        {
            var selectedSet = new HashSet<string>(preselectedPaths, StringComparer.OrdinalIgnoreCase);
            foreach (RenamePreviewRow row in _preview.Rows)
            {
                row.IsSelected = selectedSet.Contains(row.OriginalFullPath);
            }

            PowerRenameEngine.RecomputeConflicts(_preview);
        }

        RenderPreview();
    }

    private void RenderPreview()
    {
        if (!string.IsNullOrEmpty(_preview.PatternError))
        {
            _errorText.Text = _preview.PatternError;
            _errorText.Foreground = PowerRenameTheme.ErrorForeground(this);
            _errorBanner.Background = PowerRenameTheme.ErrorBackground(this);
            _errorBanner.BorderBrush = PowerRenameTheme.ErrorForeground(this);
            _errorBanner.Visibility = Visibility.Visible;
        }
        else
        {
            _errorBanner.Visibility = Visibility.Collapsed;
        }

        _rowsPanel.Children.Clear();

        if (string.IsNullOrEmpty(_currentFolder))
        {
            _rowsPanel.Children.Add(new TextBlock
            {
                Text = "Choose a folder above or use 'Batch Rename in PowerRename' from File Explorer.",
                FontSize = 12.5,
                Foreground = PowerRenameTheme.SecondaryText(this),
                Margin = new Thickness(14, 18, 14, 18)
            });
            UpdateSummaryAndStatus();
            return;
        }

        if (_preview.Rows.Count == 0)
        {
            _rowsPanel.Children.Add(new TextBlock
            {
                Text = "No matching files or folders found in this directory.",
                FontSize = 12.5,
                Foreground = PowerRenameTheme.SecondaryText(this),
                Margin = new Thickness(14, 18, 14, 18)
            });
            UpdateSummaryAndStatus();
            return;
        }

        int renderCount = Math.Min(_preview.Rows.Count, MaxRenderedRows);
        Brush zebra = PowerRenameTheme.ZebraRowBackground(this);
        Brush primary = PowerRenameTheme.PrimaryText(this);
        Brush secondary = PowerRenameTheme.SecondaryText(this);
        Brush changedFg = PowerRenameTheme.InfoForeground(this);
        Brush changedBg = PowerRenameTheme.InfoBackground(this);
        Brush conflictFg = PowerRenameTheme.ErrorForeground(this);
        Brush conflictBg = PowerRenameTheme.ErrorBackground(this);

        for (int i = 0; i < renderCount; i++)
        {
            RenamePreviewRow row = _preview.Rows[i];
            Grid rowGrid = BuildTableRowGrid();

            var cb = new CheckBox { IsChecked = row.IsSelected, MinWidth = 0, Padding = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };
            RenamePreviewRow captured = row;
            cb.Checked += (_, _) => OnRowSelectionChanged(captured, true);
            cb.Unchecked += (_, _) => OnRowSelectionChanged(captured, false);
            Grid.SetColumn(cb, 0);
            rowGrid.Children.Add(cb);

            var origStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            origStack.Children.Add(PowerRenameTheme.MakeIcon(row.IsDirectory ? "\uE8B7" : "\uE8A5", 12, secondary));
            origStack.Children.Add(new TextBlock
            {
                Text = row.OriginalName,
                FontFamily = PowerRenameTheme.MonospaceFont,
                FontSize = 12,
                Foreground = row.WillChange ? primary : secondary,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            Grid.SetColumn(origStack, 1);
            rowGrid.Children.Add(origStack);

            var arrowTb = new TextBlock
            {
                Text = "→",
                FontSize = 12,
                Foreground = row.WillChange ? changedFg : secondary,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(arrowTb, 2);
            rowGrid.Children.Add(arrowTb);

            var newTb = new TextBlock
            {
                Text = row.NewName,
                FontFamily = PowerRenameTheme.MonospaceFont,
                FontSize = 12,
                FontWeight = row.WillChange ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = row.HasConflict ? conflictFg : (row.WillChange ? changedFg : secondary),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(newTb, 3);
            rowGrid.Children.Add(newTb);

            Border statusPill = row.HasConflict
                ? PowerRenameTheme.MakePillBadge("Conflict", this, conflictFg, conflictBg)
                : row.WillChange
                    ? PowerRenameTheme.MakePillBadge("Changed", this, changedFg, changedBg)
                    : PowerRenameTheme.MakePillBadge("Unchanged", this);

            if (row.HasConflict && !string.IsNullOrEmpty(row.ConflictReason))
            {
                ToolTipService.SetToolTip(statusPill, row.ConflictReason);
            }

            Grid.SetColumn(statusPill, 4);
            rowGrid.Children.Add(statusPill);

            var rowBorder = new Border
            {
                Padding = new Thickness(10, 5, 10, 5),
                Background = i % 2 == 1 ? zebra : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                Child = rowGrid
            };
            _rowsPanel.Children.Add(rowBorder);
        }

        if (_preview.Rows.Count > MaxRenderedRows)
        {
            _rowsPanel.Children.Add(new TextBlock
            {
                Text = $"Showing first {MaxRenderedRows} of {_preview.Rows.Count} items in UI (all {_preview.Rows.Count} items participate in conflict check & Apply).",
                FontSize = 11.5,
                Foreground = secondary,
                Margin = new Thickness(12, 8, 12, 8)
            });
        }

        UpdateSummaryAndStatus();
    }

    private void OnRowSelectionChanged(RenamePreviewRow row, bool isSelected)
    {
        if (_suppressUiEvents)
        {
            return;
        }

        row.IsSelected = isSelected;
        PowerRenameEngine.RecomputeConflicts(_preview);
        RenderPreview();
    }

    private void SetAllRowsSelected(bool isSelected)
    {
        if (_suppressUiEvents)
        {
            return;
        }

        foreach (RenamePreviewRow row in _preview.Rows)
        {
            row.IsSelected = isSelected;
        }

        PowerRenameEngine.RecomputeConflicts(_preview);
        RenderPreview();
    }

    private void ApplyRename()
    {
        if (string.IsNullOrEmpty(_currentFolder))
        {
            return;
        }

        RenameApplyResult res = _engine.Apply(_preview.Rows, _currentFolder);
        _onUndoStateChanged();

        if (!res.Success)
        {
            _context.Workbench.ShowNotification("Rename Failed", res.Error ?? "Unknown error", NotificationLevel.Error);
            UpdateActionButtons();
            return;
        }

        _context.Workbench.ShowNotification(
            "Rename Complete",
            $"Renamed {res.RenamedCount} item(s). Use Undo Last Batch to revert.",
            NotificationLevel.Success);

        RescanCurrentFolder();
    }

    private async Task ExportCsvAsync()
    {
        if (_preview.Rows.Count == 0)
        {
            return;
        }

        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = "power-rename-preview"
        };
        picker.FileTypeChoices.Add("CSV File", new List<string> { ".csv" });

        if (_context.MainWindowHandle != IntPtr.Zero)
        {
            InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);
        }

        StorageFile? file = await picker.PickSaveFileAsync();
        if (file is null)
        {
            return;
        }

        string csv = PowerRenameEngine.ExportPreviewCsv(_preview.Rows);
        await File.WriteAllTextAsync(file.Path, csv);
        _context.Workbench.ShowNotification("CSV Exported", $"Saved preview to '{Path.GetFileName(file.Path)}'.", NotificationLevel.Success);
    }

    private RenameRuleOptions BuildRuleOptions()
    {
        long start = long.TryParse(_startBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long s) ? s : 1;
        long step = long.TryParse(_stepBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long st) ? st : 1;
        int pad = int.TryParse(_padBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int p) ? Math.Clamp(p, 0, 12) : 0;

        return new RenameRuleOptions
        {
            SearchPattern = _searchBox.Text ?? string.Empty,
            ReplacePattern = _replaceBox.Text ?? string.Empty,
            UseRegex = _useRegexCheck.IsChecked == true,
            CaseSensitive = _caseSensitiveCheck.IsChecked == true,
            MatchAllOccurrences = _matchAllCheck.IsChecked == true,
            EnumerateItems = _enumerateCheck.IsChecked == true,
            EnumerateStart = start,
            EnumerateStep = step,
            EnumeratePadding = pad,
            Scope = (RenameScope)Math.Clamp(_scopeCombo.SelectedIndex, 0, 2),
            CaseTransform = (CaseTransform)Math.Clamp(_caseCombo.SelectedIndex, 0, 6),
            IncludeFiles = _includeFilesCheck.IsChecked == true,
            IncludeFolders = _includeFoldersCheck.IsChecked == true,
            IncludeSubfolders = _includeSubfoldersCheck.IsChecked == true,
            FileFilter = string.IsNullOrWhiteSpace(_filterBox.Text) ? "*" : _filterBox.Text.Trim()
        };
    }

    private void UpdateSummaryAndStatus()
    {
        if (string.IsNullOrEmpty(_currentFolder))
        {
            _summaryText.Text = "No folder loaded";
            _summaryText.Foreground = PowerRenameTheme.SecondaryText(this);
            _updateStatusBar("PowerRename: Ready");
        }
        else
        {
            string truncSuffix = _preview.Truncated ? " (scan capped)" : string.Empty;
            _summaryText.Text = $"{_preview.ChangedCount} of {_preview.TotalCount} items will rename · {_preview.ConflictCount} conflicts{truncSuffix}";
            _summaryText.Foreground = _preview.ConflictCount > 0
                ? PowerRenameTheme.ErrorForeground(this)
                : PowerRenameTheme.SecondaryText(this);

            _updateStatusBar(_preview.ChangedCount > 0
                ? $"PowerRename: {_preview.ChangedCount} pending renames"
                : "PowerRename: Ready");
        }

        UpdateActionButtons();
    }

    private void UpdateActionButtons()
    {
        _exportCsvBtn.IsEnabled = _preview.Rows.Count > 0;
        _undoBtn.IsEnabled = _engine.CanUndo;
        _applyBtn.IsEnabled =
            string.IsNullOrEmpty(_preview.PatternError) &&
            _preview.ChangedCount > 0 &&
            _preview.ConflictCount == 0;
    }

    private void ApplyThemeAndRender()
    {
        Brush cardBg = PowerRenameTheme.CardBackground(this);
        Brush cardBorder = PowerRenameTheme.CardBorder(this);
        Brush divider = PowerRenameTheme.DividerBrush(this);

        _folderCard.Background = cardBg;
        _folderCard.BorderBrush = cardBorder;
        _rulesCard.Background = cardBg;
        _rulesCard.BorderBrush = cardBorder;
        _tableCard.Background = cardBg;
        _tableCard.BorderBrush = cardBorder;
        _tableHeaderBorder.Background = PowerRenameTheme.SubtleSurface(this);
        _tableHeaderBorder.BorderBrush = divider;
        Brush headerFg = PowerRenameTheme.SecondaryText(this);
        foreach (TextBlock headerCell in _headerCells)
        {
            headerCell.Foreground = headerFg;
        }

        RenderPreview();
    }

    private static Grid BuildTableRowGrid()
    {
        var g = new Grid { ColumnSpacing = 8 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
        return g;
    }

    private TextBlock MakeHeaderCell(string text, int col)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = PowerRenameTheme.SecondaryText(this),
            VerticalAlignment = VerticalAlignment.Center
        };
        tb.ActualThemeChanged += (_, _) => tb.Foreground = PowerRenameTheme.SecondaryText(tb);
        _headerCells.Add(tb);
        if (col == 2)
        {
            tb.HorizontalAlignment = HorizontalAlignment.Center;
        }
        Grid.SetColumn(tb, col);
        return tb;
    }
}
