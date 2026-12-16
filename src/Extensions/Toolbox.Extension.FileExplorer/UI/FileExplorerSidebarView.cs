#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Toolbox.Contracts;
using Toolbox.Extension.FileExplorer.Core;
using Windows.System;

namespace Toolbox.Extension.FileExplorer.UI;

internal sealed class FileExplorerSidebarView : Grid
{
    private const int MaxTreeChildrenPerFolder = 300;

    private enum SidebarMode
    {
        Explorer = 0,
        Find = 1,
        Disk = 2
    }

    private readonly FileExplorerExtension _extension;
    private readonly FileSystemService _fs;
    private readonly IExtensionContext _context;

    // Mode switcher pills
    private readonly Button _explorerModeBtn;
    private readonly Button _findModeBtn;
    private readonly Button _diskModeBtn;
    private readonly Border _modeDivider;

    // Mode panels
    private readonly Grid _explorerPanel;
    private readonly Grid _findPanel;
    private readonly Grid _diskPanel;

    // Explorer mode controls
    private readonly Button _pinRootBtn;
    private readonly Border _pinnedSectionBorder;
    private readonly StackPanel _pinnedListPanel;
    private readonly ComboBox _rootComboBox;
    private readonly TextBox _filterBox;
    private readonly TreeView _treeView;
    private readonly TextBlock _emptyStateText;
    private readonly TextBlock _statusFooterText;
    private readonly Border _footerBorder;

    // Find in Files controls
    private readonly TextBlock _findScopeText;
    private readonly TextBox _findQueryBox;
    private readonly TextBox _findGlobsBox;
    private readonly ToggleButton _findContentToggle;
    private readonly ToggleButton _findNamesToggle;
    private readonly ToggleButton _findCaseToggle;
    private readonly ToggleButton _findRegexToggle;
    private readonly Button _findRunBtn;
    private readonly ProgressBar _findProgress;
    private readonly TextBlock _findSummaryText;
    private readonly ListView _findResultsList;

    // Disk Usage controls
    private readonly TextBlock _diskScopeText;
    private readonly Button _diskRunBtn;
    private readonly ProgressBar _diskProgress;
    private readonly TextBlock _diskSummaryText;
    private readonly StackPanel _diskResultsStack;

    // State
    private readonly Dictionary<TreeViewNode, FileEntryItem> _nodeMap = new();
    private readonly List<QuickAccessLocation> _rootLocations = new();

    private SidebarMode _mode = SidebarMode.Explorer;
    private ElementTheme _lastAppliedTheme = ElementTheme.Default;
    private string _currentRootPath = string.Empty;
    private FileEntryItem? _selectedEntry;
    private bool _suppressRootSelectionChanged;
    private CancellationTokenSource? _findCts;
    private CancellationTokenSource? _diskCts;
    private DiskAnalysisResult? _lastDiskResult;

    public FileExplorerSidebarView(
        FileExplorerExtension extension,
        FileSystemService fs,
        IExtensionContext context,
        string initialDirectory)
    {
        _extension = extension;
        _fs = fs;
        _context = context;

        Padding = new Thickness(0);
        RowSpacing = 0;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;

        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Mode switcher pill strip
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Divider
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Active mode panel
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Footer

        // ============================================================
        // ROW 0: Mode Switcher Pill Strip (Explorer | Find | Disk)
        // ============================================================
        var modeGrid = new Grid
        {
            Padding = new Thickness(8, 6, 8, 6),
            ColumnSpacing = 4
        };
        modeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        modeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        modeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        _explorerModeBtn = CreateModePillButton("\uE8B7", "Explorer", SidebarMode.Explorer);
        _findModeBtn = CreateModePillButton("\uE721", "Find", SidebarMode.Find);
        _diskModeBtn = CreateModePillButton("\uE9D2", "Disk", SidebarMode.Disk);

        SetColumn(_explorerModeBtn, 0);
        SetColumn(_findModeBtn, 1);
        SetColumn(_diskModeBtn, 2);
        modeGrid.Children.Add(_explorerModeBtn);
        modeGrid.Children.Add(_findModeBtn);
        modeGrid.Children.Add(_diskModeBtn);

        SetRow(modeGrid, 0);
        Children.Add(modeGrid);

        _modeDivider = new Border
        {
            Height = 1,
            Background = UiThemeHelper.GetDividerBrush(this)
        };
        SetRow(_modeDivider, 1);
        Children.Add(_modeDivider);

        // ============================================================
        // ROW 2: Stacked Mode Panels
        // ============================================================
        var panelHost = new Grid();

        // --- PANEL 1: EXPLORER ---
        _explorerPanel = new Grid();
        _explorerPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Action bar
        _explorerPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Pinned folders
        _explorerPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Root selector
        _explorerPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Filter box
        _explorerPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // TreeView

        var actionGrid = new Grid
        {
            Padding = new Thickness(10, 6, 8, 4),
            ColumnSpacing = 4
        };
        actionGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        actionGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var openTabBtn = UiThemeHelper.CreateActionButton("\uE8A7", "Full Explorer");
        openTabBtn.Padding = new Thickness(8, 3, 8, 3);
        openTabBtn.HorizontalAlignment = HorizontalAlignment.Left;
        ToolTipService.SetToolTip(openTabBtn, "Open Full File Explorer Tab");
        openTabBtn.Click += (_, _) => _extension.OpenExplorerTab(GetTargetDirectoryForCreation());
        SetColumn(openTabBtn, 0);
        actionGrid.Children.Add(openTabBtn);

        var toolbar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center
        };

        _pinRootBtn = UiThemeHelper.CreateIconButton("\uE718", "Pin Current Folder");
        _pinRootBtn.Click += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(_currentRootPath))
            {
                _extension.TogglePinFolder(_currentRootPath);
                UpdatePinButtonVisual();
            }
        };

        var openFolderBtn = UiThemeHelper.CreateIconButton("\uED25", "Open Folder...");
        openFolderBtn.Click += async (_, _) => await _extension.PickAndOpenFolderAsync();

        var newFolderBtn = UiThemeHelper.CreateIconButton("\uE8F4", "New Folder");
        newFolderBtn.Click += async (_, _) => await PromptCreateFolderAsync(GetTargetDirectoryForCreation());

        var refreshBtn = UiThemeHelper.CreateIconButton("\uE72C", "Refresh Tree");
        refreshBtn.Click += (_, _) => Refresh();

        toolbar.Children.Add(_pinRootBtn);
        toolbar.Children.Add(openFolderBtn);
        toolbar.Children.Add(newFolderBtn);
        toolbar.Children.Add(refreshBtn);

        SetColumn(toolbar, 1);
        actionGrid.Children.Add(toolbar);
        SetRow(actionGrid, 0);
        _explorerPanel.Children.Add(actionGrid);

        // Pinned Bookmarks Section (auto-hides when empty)
        _pinnedListPanel = new StackPanel { Spacing = 2 };
        _pinnedSectionBorder = new Border
        {
            Margin = new Thickness(10, 2, 10, 4),
            Padding = new Thickness(8, 6, 8, 6),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Background = UiThemeHelper.GetSubtleBackground(this),
            BorderBrush = UiThemeHelper.GetBorderBrush(this),
            Visibility = Visibility.Collapsed,
            Child = _pinnedListPanel
        };
        SetRow(_pinnedSectionBorder, 1);
        _explorerPanel.Children.Add(_pinnedSectionBorder);

        // Root Selector + Browse
        var rootGrid = new Grid
        {
            Padding = new Thickness(10, 4, 10, 4),
            ColumnSpacing = 6
        };
        rootGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        rootGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _rootComboBox = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            PlaceholderText = "Select root location..."
        };
        _rootComboBox.SelectionChanged += OnRootComboSelectionChanged;
        ToolTipService.SetToolTip(_rootComboBox, "Quick Access & Logical Drives");
        SetColumn(_rootComboBox, 0);
        rootGrid.Children.Add(_rootComboBox);

        var browseBtn = new Button
        {
            Content = UiThemeHelper.CreateIcon("\uE8DA", 13),
            Padding = new Thickness(8, 6, 8, 6),
            VerticalAlignment = VerticalAlignment.Stretch
        };
        ToolTipService.SetToolTip(browseBtn, "Browse for Folder...");
        browseBtn.Click += async (_, _) => await _extension.PickAndOpenFolderAsync();
        SetColumn(browseBtn, 1);
        rootGrid.Children.Add(browseBtn);

        SetRow(rootGrid, 2);
        _explorerPanel.Children.Add(rootGrid);

        // Filter Box
        var filterContainer = new Grid { Padding = new Thickness(10, 4, 10, 6) };
        _filterBox = new TextBox
        {
            PlaceholderText = "Filter files & folders (e.g. *.json)...",
            FontSize = 12
        };
        _filterBox.TextChanged += (_, _) => PopulateRootNodes();
        filterContainer.Children.Add(_filterBox);
        SetRow(filterContainer, 3);
        _explorerPanel.Children.Add(filterContainer);

        // Lazy-loading TreeView
        var treeContainer = new Grid();
        _treeView = new TreeView
        {
            SelectionMode = TreeViewSelectionMode.Single,
            CanDragItems = false,
            CanReorderItems = false,
            AllowDrop = false,
            Padding = new Thickness(2, 0, 2, 8),
            ItemTemplate = CreateTreeNodeTemplate()
        };
        _treeView.Expanding += OnTreeNodeExpanding;
        _treeView.ItemInvoked += OnTreeItemInvoked;

        _emptyStateText = new TextBlock
        {
            Text = "No items to display.",
            Visibility = Visibility.Collapsed,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(16, 24, 16, 16),
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Foreground = UiThemeHelper.GetSecondaryTextBrush(this)
        };

        treeContainer.Children.Add(_treeView);
        treeContainer.Children.Add(_emptyStateText);
        SetRow(treeContainer, 4);
        _explorerPanel.Children.Add(treeContainer);

        // --- PANEL 2: FIND IN FILES ---
        _findPanel = new Grid
        {
            Padding = new Thickness(10, 8, 10, 6),
            RowSpacing = 6,
            Visibility = Visibility.Collapsed
        };
        _findPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Scope
        _findPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Query + Search btn
        _findPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Globs
        _findPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Options toggles
        _findPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Progress + Summary
        _findPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Results list

        _findScopeText = new TextBlock
        {
            FontSize = 11,
            FontFamily = UiThemeHelper.MonospaceFont,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = UiThemeHelper.GetSecondaryTextBrush(this)
        };
        SetRow(_findScopeText, 0);
        _findPanel.Children.Add(_findScopeText);

        var queryRow = new Grid { ColumnSpacing = 4 };
        queryRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        queryRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _findQueryBox = new TextBox
        {
            PlaceholderText = "Search text or filename...",
            FontSize = 12
        };
        _findQueryBox.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                _ = RunFindInFilesAsync();
            }
        };
        SetColumn(_findQueryBox, 0);
        queryRow.Children.Add(_findQueryBox);

        _findRunBtn = UiThemeHelper.CreateActionButton("\uE721", "Find", accent: true);
        _findRunBtn.Padding = new Thickness(9, 5, 9, 5);
        _findRunBtn.Click += async (_, _) =>
        {
            if (_findCts is not null)
            {
                CancelFind();
            }
            else
            {
                await RunFindInFilesAsync();
            }
        };
        SetColumn(_findRunBtn, 1);
        queryRow.Children.Add(_findRunBtn);

        SetRow(queryRow, 1);
        _findPanel.Children.Add(queryRow);

        _findGlobsBox = new TextBox
        {
            PlaceholderText = "Files to include (e.g. *.cs;*.json)",
            FontSize = 11.5
        };
        _findGlobsBox.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                _ = RunFindInFilesAsync();
            }
        };
        SetRow(_findGlobsBox, 2);
        _findPanel.Children.Add(_findGlobsBox);

        var togglesPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4
        };
        _findContentToggle = CreateCompactToggle("Content", "Search inside file contents", isChecked: true);
        _findNamesToggle = CreateCompactToggle("Names", "Match file and folder names", isChecked: true);
        _findCaseToggle = CreateCompactToggle("Aa", "Match case", isChecked: false);
        _findRegexToggle = CreateCompactToggle(".*", "Use Regular Expression", isChecked: false);

        togglesPanel.Children.Add(_findContentToggle);
        togglesPanel.Children.Add(_findNamesToggle);
        togglesPanel.Children.Add(_findCaseToggle);
        togglesPanel.Children.Add(_findRegexToggle);
        SetRow(togglesPanel, 3);
        _findPanel.Children.Add(togglesPanel);

        var findStatusStack = new StackPanel { Spacing = 4 };
        _findProgress = new ProgressBar
        {
            IsIndeterminate = true,
            Visibility = Visibility.Collapsed
        };
        _findSummaryText = new TextBlock
        {
            Text = "Enter a query and press Enter to grep the current folder.",
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Foreground = UiThemeHelper.GetSecondaryTextBrush(this)
        };
        findStatusStack.Children.Add(_findProgress);
        findStatusStack.Children.Add(_findSummaryText);
        SetRow(findStatusStack, 4);
        _findPanel.Children.Add(findStatusStack);

        _findResultsList = new ListView
        {
            SelectionMode = ListViewSelectionMode.Single,
            IsItemClickEnabled = true,
            Padding = new Thickness(0, 2, 0, 8)
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(_findResultsList, ScrollBarVisibility.Disabled);
        _findResultsList.ItemClick += OnFindResultClicked;
        SetRow(_findResultsList, 5);
        _findPanel.Children.Add(_findResultsList);

        // --- PANEL 3: DISK USAGE ANALYZER ---
        _diskPanel = new Grid
        {
            Padding = new Thickness(10, 8, 10, 6),
            RowSpacing = 8,
            Visibility = Visibility.Collapsed
        };
        _diskPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Scope + Analyze button
        _diskPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Progress + Summary
        _diskPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Visual bars scroll

        var diskHeader = new Grid { ColumnSpacing = 6 };
        diskHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        diskHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _diskScopeText = new TextBlock
        {
            FontSize = 11,
            FontFamily = UiThemeHelper.MonospaceFont,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = UiThemeHelper.GetSecondaryTextBrush(this)
        };
        SetColumn(_diskScopeText, 0);
        diskHeader.Children.Add(_diskScopeText);

        _diskRunBtn = UiThemeHelper.CreateActionButton("\uE9D2", "Analyze", accent: true);
        _diskRunBtn.Padding = new Thickness(9, 4, 9, 4);
        _diskRunBtn.Click += async (_, _) =>
        {
            if (_diskCts is not null)
            {
                CancelDiskAnalysis();
            }
            else
            {
                await RunDiskAnalysisAsync();
            }
        };
        SetColumn(_diskRunBtn, 1);
        diskHeader.Children.Add(_diskRunBtn);

        SetRow(diskHeader, 0);
        _diskPanel.Children.Add(diskHeader);

        var diskStatusStack = new StackPanel { Spacing = 4 };
        _diskProgress = new ProgressBar
        {
            IsIndeterminate = true,
            Visibility = Visibility.Collapsed
        };
        _diskSummaryText = new TextBlock
        {
            Text = "Click Analyze to scan folder sizes & file-type breakdown.",
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Foreground = UiThemeHelper.GetSecondaryTextBrush(this)
        };
        diskStatusStack.Children.Add(_diskProgress);
        diskStatusStack.Children.Add(_diskSummaryText);
        SetRow(diskStatusStack, 1);
        _diskPanel.Children.Add(diskStatusStack);

        _diskResultsStack = new StackPanel { Spacing = 10 };
        var diskScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _diskResultsStack
        };
        SetRow(diskScroll, 2);
        _diskPanel.Children.Add(diskScroll);

        panelHost.Children.Add(_explorerPanel);
        panelHost.Children.Add(_findPanel);
        panelHost.Children.Add(_diskPanel);

        SetRow(panelHost, 2);
        Children.Add(panelHost);

        // ============================================================
        // ROW 3: Compact Footer
        // ============================================================
        _statusFooterText = new TextBlock
        {
            FontSize = 11,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = UiThemeHelper.GetSecondaryTextBrush(this)
        };

        _footerBorder = new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0),
            BorderBrush = UiThemeHelper.GetDividerBrush(this),
            Padding = new Thickness(10, 6, 10, 6),
            Child = _statusFooterText
        };
        SetRow(_footerBorder, 3);
        Children.Add(_footerBorder);

        Loaded += (_, _) =>
        {
            if (ActualTheme != _lastAppliedTheme)
            {
                ApplyTheme();
            }
        };
        ActualThemeChanged += (_, _) => ApplyTheme();
        Unloaded += (_, _) => CancelBackgroundTasks();
        _extension.PinnedFoldersChanged += OnPinnedFoldersChanged;

        SetMode(SidebarMode.Explorer);
        PopulateRootComboBox(initialDirectory);
        LoadRootDirectory(initialDirectory, updateStatusBar: false);
        RenderPinnedFolders();
    }

    public string CurrentRootPath => _currentRootPath;

    public void SetRootDirectory(string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            return;
        }

        var normalized = FileSystemService.NormalizePath(directoryPath);
        if (!Directory.Exists(normalized))
        {
            return;
        }

        EnsureRootLocationPresent(normalized);
        LoadRootDirectory(normalized, updateStatusBar: true);
    }

    public void Refresh()
    {
        if (string.IsNullOrWhiteSpace(_currentRootPath))
        {
            return;
        }

        LoadRootDirectory(_currentRootPath, updateStatusBar: true);
        RenderPinnedFolders();
    }

    public void SwitchToFindMode(string? rootPath = null)
    {
        if (!string.IsNullOrWhiteSpace(rootPath) && Directory.Exists(rootPath))
        {
            SetRootDirectory(rootPath);
        }

        SetMode(SidebarMode.Find);
        _findQueryBox.Focus(FocusState.Programmatic);
        _findQueryBox.SelectAll();
    }

    public void SwitchToDiskMode(string? rootPath = null, bool autoRun = true)
    {
        if (!string.IsNullOrWhiteSpace(rootPath) && Directory.Exists(rootPath))
        {
            SetRootDirectory(rootPath);
        }

        SetMode(SidebarMode.Disk);
        if (autoRun)
        {
            _ = RunDiskAnalysisAsync();
        }
    }

    public void CancelBackgroundTasks()
    {
        CancelFind();
        CancelDiskAnalysis();
    }

    public void DetachFromExtension()
    {
        CancelBackgroundTasks();
        _extension.PinnedFoldersChanged -= OnPinnedFoldersChanged;
    }

    // ============================================================
    // MODE SWITCHING & THEME
    // ============================================================

    private Button CreateModePillButton(string glyph, string label, SidebarMode targetMode)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        panel.Children.Add(UiThemeHelper.CreateIcon(glyph, 12));
        panel.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center
        });

        var btn = new Button
        {
            Content = panel,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(6, 4, 6, 4)
        };
        btn.Click += (_, _) => SetMode(targetMode);
        return btn;
    }

    private static ToggleButton CreateCompactToggle(string label, string tooltip, bool isChecked)
    {
        var btn = new ToggleButton
        {
            Content = label,
            IsChecked = isChecked,
            FontSize = 11,
            Padding = new Thickness(7, 3, 7, 3),
            MinHeight = 24
        };
        ToolTipService.SetToolTip(btn, tooltip);
        return btn;
    }

    private void SetMode(SidebarMode mode)
    {
        _mode = mode;

        _explorerPanel.Visibility = mode == SidebarMode.Explorer ? Visibility.Visible : Visibility.Collapsed;
        _findPanel.Visibility = mode == SidebarMode.Find ? Visibility.Visible : Visibility.Collapsed;
        _diskPanel.Visibility = mode == SidebarMode.Disk ? Visibility.Visible : Visibility.Collapsed;

        StyleModePill(_explorerModeBtn, mode == SidebarMode.Explorer);
        StyleModePill(_findModeBtn, mode == SidebarMode.Find);
        StyleModePill(_diskModeBtn, mode == SidebarMode.Disk);

        UpdateScopeLabels();
    }

    private static void StyleModePill(Button btn, bool active)
    {
        if (active)
        {
            UiThemeHelper.ApplyAccentButtonStyle(btn);
        }
        else
        {
            UiThemeHelper.ClearButtonStyle(btn);
        }
    }

    private void UpdateScopeLabels()
    {
        _findScopeText.Text = $"Scope: {_currentRootPath}";
        ToolTipService.SetToolTip(_findScopeText, _currentRootPath);
        _diskScopeText.Text = _currentRootPath;
        ToolTipService.SetToolTip(_diskScopeText, _currentRootPath);
    }

    private void ApplyTheme()
    {
        _lastAppliedTheme = ActualTheme;
        _modeDivider.Background = UiThemeHelper.GetDividerBrush(this);
        _footerBorder.BorderBrush = UiThemeHelper.GetDividerBrush(this);
        _pinnedSectionBorder.Background = UiThemeHelper.GetSubtleBackground(this);
        _pinnedSectionBorder.BorderBrush = UiThemeHelper.GetBorderBrush(this);
        _statusFooterText.Foreground = UiThemeHelper.GetSecondaryTextBrush(this);
        _emptyStateText.Foreground = UiThemeHelper.GetSecondaryTextBrush(this);
        _findScopeText.Foreground = UiThemeHelper.GetSecondaryTextBrush(this);
        _findSummaryText.Foreground = UiThemeHelper.GetSecondaryTextBrush(this);
        _diskScopeText.Foreground = UiThemeHelper.GetSecondaryTextBrush(this);
        _diskSummaryText.Foreground = UiThemeHelper.GetSecondaryTextBrush(this);

        RenderPinnedFolders();
        PopulateRootNodes();
        if (_lastDiskResult is not null)
        {
            RenderDiskResults(_lastDiskResult);
        }
    }

    // ============================================================
    // PINNED FOLDERS (BOOKMARKS)
    // ============================================================

    private void OnPinnedFoldersChanged()
    {
        _context.Workbench.DispatchOnUIThread(() =>
        {
            RenderPinnedFolders();
            UpdatePinButtonVisual();
        });
    }

    private void UpdatePinButtonVisual()
    {
        var pinned = _extension.IsFolderPinned(_currentRootPath);
        _pinRootBtn.Content = UiThemeHelper.CreateIcon(
            pinned ? "\uE77A" : "\uE718",
            14,
            pinned ? UiThemeHelper.GetAccentBrush(this) : null);
        ToolTipService.SetToolTip(_pinRootBtn, pinned ? "Unpin Current Folder" : "Pin Current Folder");
    }

    private void RenderPinnedFolders()
    {
        _pinnedListPanel.Children.Clear();
        var bookmarks = _extension.GetPinnedBookmarks();
        if (bookmarks.Count == 0)
        {
            _pinnedSectionBorder.Visibility = Visibility.Collapsed;
            return;
        }

        _pinnedSectionBorder.Visibility = Visibility.Visible;
        _pinnedListPanel.Children.Add(new TextBlock
        {
            Text = "PINNED FOLDERS",
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
            CharacterSpacing = 60,
            Foreground = UiThemeHelper.GetSecondaryTextBrush(this),
            Margin = new Thickness(2, 0, 0, 2)
        });

        foreach (var bm in bookmarks)
        {
            var row = new Grid { ColumnSpacing = 4 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var navContent = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6
            };
            navContent.Children.Add(UiThemeHelper.CreateIcon("\uE718", 11, UiThemeHelper.GetAccentBrush(this)));
            navContent.Children.Add(new TextBlock
            {
                Text = bm.Name,
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            });

            var navBtn = new Button
            {
                Content = navContent,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(4, 2, 4, 2),
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0)
            };
            ToolTipService.SetToolTip(navBtn, bm.FullPath);
            var targetPath = bm.FullPath;
            navBtn.Click += (_, _) =>
            {
                SetRootDirectory(targetPath);
                _extension.OpenExplorerTab(targetPath);
            };
            SetColumn(navBtn, 0);
            row.Children.Add(navBtn);

            var unpinBtn = UiThemeHelper.CreateIconButton("\uE711", "Unpin Folder", 10);
            unpinBtn.MinWidth = 22;
            unpinBtn.MinHeight = 22;
            unpinBtn.Padding = new Thickness(4, 2, 4, 2);
            unpinBtn.Click += (_, _) => _extension.UnpinFolder(targetPath);
            SetColumn(unpinBtn, 1);
            row.Children.Add(unpinBtn);

            _pinnedListPanel.Children.Add(row);
        }
    }

    // ============================================================
    // EXPLORER ROOT SELECTOR & LAZY TREEVIEW
    // ============================================================

    private void PopulateRootComboBox(string initialDirectory)
    {
        _suppressRootSelectionChanged = true;
        try
        {
            _rootLocations.Clear();
            _rootComboBox.Items.Clear();

            var locations = _fs.GetAllRootLocations();
            foreach (var loc in locations)
            {
                _rootLocations.Add(loc);
                _rootComboBox.Items.Add(CreateRootComboItem(loc));
            }

            SelectOrAddRootItem(initialDirectory);
        }
        finally
        {
            _suppressRootSelectionChanged = false;
        }
    }

    private void EnsureRootLocationPresent(string directoryPath)
    {
        _suppressRootSelectionChanged = true;
        try
        {
            SelectOrAddRootItem(directoryPath);
        }
        finally
        {
            _suppressRootSelectionChanged = false;
        }
    }

    private void SelectOrAddRootItem(string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            return;
        }

        var normalized = FileSystemService.NormalizePath(directoryPath);
        var existingIndex = _rootLocations.FindIndex(l =>
            string.Equals(l.FullPath, normalized, StringComparison.OrdinalIgnoreCase));

        if (existingIndex >= 0)
        {
            _rootComboBox.SelectedIndex = existingIndex;
            return;
        }

        var folderName = Path.GetFileName(normalized.TrimEnd('\\'));
        if (string.IsNullOrWhiteSpace(folderName))
        {
            folderName = normalized;
        }

        var custom = new QuickAccessLocation(
            Name: $"{folderName} (Custom)",
            FullPath: normalized,
            IconGlyph: "\uE8B7",
            Category: "Opened",
            Subtitle: normalized);

        _rootLocations.Insert(0, custom);
        _rootComboBox.Items.Insert(0, CreateRootComboItem(custom));
        _rootComboBox.SelectedIndex = 0;
    }

    private ComboBoxItem CreateRootComboItem(QuickAccessLocation location)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8
        };

        row.Children.Add(UiThemeHelper.CreateIcon(
            location.IconGlyph,
            13,
            location.Category == "Drives"
                ? UiThemeHelper.GetAccentBrush(this)
                : UiThemeHelper.GetFolderIconBrush(this)));

        row.Children.Add(new TextBlock
        {
            Text = location.Name,
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        });

        var item = new ComboBoxItem
        {
            Content = row,
            Tag = location.FullPath
        };
        ToolTipService.SetToolTip(item, location.Subtitle ?? location.FullPath);
        return item;
    }

    private void OnRootComboSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressRootSelectionChanged)
        {
            return;
        }

        if (_rootComboBox.SelectedItem is ComboBoxItem { Tag: string path } && Directory.Exists(path))
        {
            LoadRootDirectory(path, updateStatusBar: true);
        }
    }

    private void LoadRootDirectory(string directoryPath, bool updateStatusBar)
    {
        _currentRootPath = FileSystemService.NormalizePath(directoryPath);
        _selectedEntry = null;
        UpdateScopeLabels();
        UpdatePinButtonVisual();
        PopulateRootNodes(updateStatusBar);
    }

    private void PopulateRootNodes(bool updateStatusBar = false)
    {
        _treeView.RootNodes.Clear();
        _nodeMap.Clear();

        if (string.IsNullOrWhiteSpace(_currentRootPath))
        {
            _emptyStateText.Text = "Select a folder to browse.";
            _emptyStateText.Visibility = Visibility.Visible;
            _statusFooterText.Text = "No folder selected";
            return;
        }

        var listing = _fs.ListDirectory(_currentRootPath);
        if (listing.HasError)
        {
            _emptyStateText.Text = listing.AccessDenied
                ? $"Access denied:\n{_currentRootPath}"
                : listing.ErrorMessage ?? "Unable to read folder.";
            _emptyStateText.Visibility = Visibility.Visible;
            _statusFooterText.Text = listing.AccessDenied ? "Access denied" : "Error";
            return;
        }

        var filtered = _fs.FilterEntries(listing.Entries, _filterBox.Text);
        if (filtered.Count == 0)
        {
            _emptyStateText.Text = string.IsNullOrWhiteSpace(_filterBox.Text)
                ? "This folder is empty."
                : $"No items match \"{_filterBox.Text.Trim()}\".";
            _emptyStateText.Visibility = Visibility.Visible;
        }
        else
        {
            _emptyStateText.Visibility = Visibility.Collapsed;
            var limit = Math.Min(filtered.Count, MaxTreeChildrenPerFolder);
            for (var i = 0; i < limit; i++)
            {
                _treeView.RootNodes.Add(CreateTreeNode(filtered[i]));
            }

            if (filtered.Count > MaxTreeChildrenPerFolder)
            {
                _treeView.RootNodes.Add(CreatePlaceholderNode(
                    $"... {filtered.Count - MaxTreeChildrenPerFolder} more items (open Explorer Tab for full list)"));
            }
        }

        _statusFooterText.Text = $"{listing.FolderCount} folders · {listing.FileCount} files — {_currentRootPath}";
        ToolTipService.SetToolTip(_statusFooterText, _currentRootPath);

        if (updateStatusBar)
        {
            _extension.UpdateCurrentLocation(_currentRootPath, listing.Entries.Count);
        }
    }

    private static DataTemplate CreateTreeNodeTemplate()
    {
        const string templateXaml =
            "<DataTemplate xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\">" +
            "<ContentPresenter Content=\"{Binding Content}\" HorizontalAlignment=\"Stretch\" VerticalAlignment=\"Center\" />" +
            "</DataTemplate>";

        return (DataTemplate)XamlReader.Load(templateXaml);
    }

    private TreeViewNode CreateTreeNode(FileEntryItem entry)
    {
        var contentGrid = new Grid
        {
            ColumnSpacing = 6,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(Colors.Transparent),
            Padding = new Thickness(0, 2, 4, 2),
            Tag = entry
        };
        contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var icon = UiThemeHelper.CreateIcon(
            entry.IconGlyph,
            13,
            UiThemeHelper.GetEntryIconBrush(this, entry.IsDirectory, entry.IsJsonFile, entry.IsImageFile));
        icon.VerticalAlignment = VerticalAlignment.Center;
        SetColumn(icon, 0);
        contentGrid.Children.Add(icon);

        var nameText = new TextBlock
        {
            Text = entry.Name,
            FontSize = 12.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        SetColumn(nameText, 1);
        contentGrid.Children.Add(nameText);

        ToolTipService.SetToolTip(
            contentGrid,
            entry.IsDirectory
                ? entry.FullPath
                : $"{entry.Name} ({entry.FormattedSize})\n{entry.FullPath}");

        contentGrid.ContextFlyout = BuildDynamicContextFlyout(entry);
        contentGrid.DoubleTapped += (_, e) =>
        {
            e.Handled = true;
            if (entry.IsDirectory)
            {
                _extension.OpenExplorerTab(entry.FullPath);
            }
            else
            {
                _extension.OpenExplorerTab(Path.GetDirectoryName(entry.FullPath) ?? _currentRootPath, entry.FullPath);
            }
        };

        var node = new TreeViewNode
        {
            Content = contentGrid,
            HasUnrealizedChildren = entry.IsDirectory && _fs.HasAnyEntries(entry.FullPath)
        };

        _nodeMap[node] = entry;
        return node;
    }

    private TreeViewNode CreatePlaceholderNode(string message)
    {
        var text = new TextBlock
        {
            Text = message,
            FontSize = 11.5,
            FontStyle = Windows.UI.Text.FontStyle.Italic,
            Foreground = UiThemeHelper.GetSecondaryTextBrush(this),
            Padding = new Thickness(0, 2, 4, 2)
        };

        return new TreeViewNode
        {
            Content = text,
            HasUnrealizedChildren = false
        };
    }

    private void OnTreeNodeExpanding(TreeView sender, TreeViewExpandingEventArgs args)
    {
        if (!args.Node.HasUnrealizedChildren)
        {
            return;
        }

        if (!_nodeMap.TryGetValue(args.Node, out var entry) || !entry.IsDirectory)
        {
            args.Node.HasUnrealizedChildren = false;
            return;
        }

        args.Node.Children.Clear();
        var listing = _fs.ListDirectory(entry.FullPath);

        if (listing.HasError)
        {
            args.Node.Children.Add(CreatePlaceholderNode(
                listing.AccessDenied ? "(Access denied)" : "(Unable to read folder)"));
            args.Node.HasUnrealizedChildren = false;
            return;
        }

        var entries = listing.Entries;
        var limit = Math.Min(entries.Count, MaxTreeChildrenPerFolder);
        for (var i = 0; i < limit; i++)
        {
            args.Node.Children.Add(CreateTreeNode(entries[i]));
        }

        if (entries.Count > MaxTreeChildrenPerFolder)
        {
            args.Node.Children.Add(CreatePlaceholderNode(
                $"... {entries.Count - MaxTreeChildrenPerFolder} more items"));
        }

        args.Node.HasUnrealizedChildren = false;
    }

    private void OnTreeItemInvoked(TreeView sender, TreeViewItemInvokedEventArgs args)
    {
        if (args.InvokedItem is not TreeViewNode node || !_nodeMap.TryGetValue(node, out var entry))
        {
            return;
        }

        _selectedEntry = entry;

        if (entry.IsDirectory)
        {
            var listing = _fs.ListDirectory(entry.FullPath);
            _extension.UpdateCurrentLocation(entry.FullPath, listing.Entries.Count);
        }
        else
        {
            var parent = Path.GetDirectoryName(entry.FullPath) ?? _currentRootPath;
            _extension.OpenExplorerTab(parent, entry.FullPath);
        }
    }

    private MenuFlyout BuildDynamicContextFlyout(FileEntryItem entry)
    {
        var flyout = new MenuFlyout();
        flyout.Opening += (_, _) => PopulateDynamicContextFlyout(flyout, entry);
        return flyout;
    }

    private void PopulateDynamicContextFlyout(MenuFlyout flyout, FileEntryItem entry)
    {
        flyout.Items.Clear();

        flyout.Items.Add(UiThemeHelper.CreateMenuItem(
            "Open in Explorer Tab",
            "\uE8A7",
            () =>
            {
                if (entry.IsDirectory)
                {
                    _extension.OpenExplorerTab(entry.FullPath);
                }
                else
                {
                    _extension.OpenExplorerTab(Path.GetDirectoryName(entry.FullPath) ?? _currentRootPath, entry.FullPath);
                }
            }));

        flyout.Items.Add(UiThemeHelper.CreateMenuItem(
            "Open in Split Pane",
            "\uE8A0",
            () =>
            {
                if (entry.IsDirectory)
                {
                    _extension.OpenExplorerTabInSplit(entry.FullPath);
                }
                else
                {
                    _extension.OpenExplorerTabInSplit(Path.GetDirectoryName(entry.FullPath) ?? _currentRootPath, entry.FullPath);
                }
            }));

        // Dynamic cross-extension actions from IFileActionRegistry
        var dynamicActions = _extension.GetDynamicFileActions(entry.FullPath, entry.IsDirectory);
        if (dynamicActions.Count > 0)
        {
            flyout.Items.Add(new MenuFlyoutSeparator());
            foreach (var action in dynamicActions)
            {
                var captured = action;
                flyout.Items.Add(UiThemeHelper.CreateMenuItem(
                    captured.Title,
                    captured.IconGlyph ?? "\uE74C",
                    () => _ = _extension.ExecuteFileActionAsync(captured, entry.FullPath)));
            }
        }

        flyout.Items.Add(new MenuFlyoutSeparator());

        if (entry.IsDirectory)
        {
            var isPinned = _extension.IsFolderPinned(entry.FullPath);
            flyout.Items.Add(UiThemeHelper.CreateMenuItem(
                isPinned ? "Unpin Folder" : "Pin to Bookmarks",
                isPinned ? "\uE77A" : "\uE718",
                () => _extension.TogglePinFolder(entry.FullPath)));

            flyout.Items.Add(UiThemeHelper.CreateMenuItem(
                "Find in This Folder...",
                "\uE721",
                () => SwitchToFindMode(entry.FullPath)));

            flyout.Items.Add(UiThemeHelper.CreateMenuItem(
                "Analyze Disk Usage",
                "\uE9D2",
                () => SwitchToDiskMode(entry.FullPath, autoRun: true)));

            flyout.Items.Add(new MenuFlyoutSeparator());

            flyout.Items.Add(UiThemeHelper.CreateMenuItem(
                "New Folder...",
                "\uE8F4",
                () => _ = PromptCreateFolderAsync(entry.FullPath)));

            flyout.Items.Add(UiThemeHelper.CreateMenuItem(
                "New File...",
                "\uE8A5",
                () => _ = PromptCreateFileAsync(entry.FullPath)));
        }
        else
        {
            flyout.Items.Add(UiThemeHelper.CreateMenuItem(
                "Inspect Checksums (MD5 / SHA-256)",
                "\uE72E",
                () => _ = _extension.ShowHashInspectorAsync(this, entry.FullPath)));
        }

        flyout.Items.Add(new MenuFlyoutSeparator());

        flyout.Items.Add(UiThemeHelper.CreateMenuItem(
            "Copy",
            "\uE8C8",
            () => _extension.SetFileClipboard(FileClipboardMode.Copy, [entry.FullPath])));

        flyout.Items.Add(UiThemeHelper.CreateMenuItem(
            "Cut",
            "\uE8C6",
            () => _extension.SetFileClipboard(FileClipboardMode.Cut, [entry.FullPath])));

        if (entry.IsDirectory && _extension.ClipboardState.HasItems)
        {
            flyout.Items.Add(UiThemeHelper.CreateMenuItem(
                $"Paste ({_extension.ClipboardState.Paths.Count})",
                "\uE77F",
                () => _extension.PasteClipboardInto(entry.FullPath)));
        }

        flyout.Items.Add(UiThemeHelper.CreateMenuItem(
            "Compress to .zip",
            "\uF012",
            () => CompressEntry(entry)));

        if (!entry.IsDirectory && entry.Extension.Equals(".zip", StringComparison.OrdinalIgnoreCase))
        {
            flyout.Items.Add(UiThemeHelper.CreateMenuItem(
                "Extract Archive Here",
                "\uE8B7",
                () => ExtractArchive(entry)));
        }

        flyout.Items.Add(new MenuFlyoutSeparator());

        flyout.Items.Add(UiThemeHelper.CreateMenuItem(
            "Copy Path",
            "\uE8C8",
            () => _extension.CopyPathToClipboard(entry.FullPath)));

        flyout.Items.Add(UiThemeHelper.CreateMenuItem(
            "Reveal in Windows Explorer",
            "\uEC50",
            () => _extension.RevealInExplorer(entry.FullPath)));

        flyout.Items.Add(new MenuFlyoutSeparator());

        flyout.Items.Add(UiThemeHelper.CreateMenuItem(
            "Rename...",
            "\uE8AC",
            () => _ = PromptRenameAsync(entry)));

        flyout.Items.Add(UiThemeHelper.CreateMenuItem(
            "Delete",
            "\uE74D",
            () => _ = PromptDeleteAsync(entry)));
    }

    // ============================================================
    // FIND IN FILES MODE
    // ============================================================

    private async Task RunFindInFilesAsync()
    {
        var query = _findQueryBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(query))
        {
            _findSummaryText.Text = "Enter a search term to search filenames & file contents.";
            return;
        }

        CancelFind();
        _findCts = new CancellationTokenSource();
        var token = _findCts.Token;

        _findResultsList.Items.Clear();
        _findProgress.Visibility = Visibility.Visible;
        SetButtonLabel(_findRunBtn, "\uE71A", "Stop");
        _findSummaryText.Text = $"Searching in {_currentRootPath}...";

        try
        {
            var options = new FileSearchOptions
            {
                RootDirectory = _currentRootPath,
                Query = query,
                SearchFileContents = _findContentToggle.IsChecked == true,
                SearchFileNames = _findNamesToggle.IsChecked == true,
                CaseSensitive = _findCaseToggle.IsChecked == true,
                UseRegex = _findRegexToggle.IsChecked == true,
                IncludeGlobs = _findGlobsBox.Text,
                MaxMatches = 250
            };

            var result = await _extension.SearchService.SearchAsync(options, progress: null, cancellationToken: token);

            if (result.HasError)
            {
                _findSummaryText.Text = result.ErrorMessage!;
                return;
            }

            foreach (var match in result.Matches)
            {
                _findResultsList.Items.Add(CreateFindResultItem(match));
            }

            var truncText = result.WasTruncated ? " (capped at 250)" : string.Empty;
            var cancelText = result.WasCancelled ? " (cancelled)" : string.Empty;
            _findSummaryText.Text = $"{result.Matches.Count} matches across {result.FilesScanned:N0} files{truncText}{cancelText}";
        }
        catch (OperationCanceledException)
        {
            _findSummaryText.Text = "Search cancelled.";
        }
        catch (Exception ex)
        {
            _findSummaryText.Text = $"Search failed: {ex.Message}";
        }
        finally
        {
            _findProgress.Visibility = Visibility.Collapsed;
            SetButtonLabel(_findRunBtn, "\uE721", "Find");
            _findCts?.Dispose();
            _findCts = null;
        }
    }

    private ListViewItem CreateFindResultItem(FileSearchMatch match)
    {
        var stack = new StackPanel
        {
            Spacing = 2,
            Tag = match
        };

        var topRow = new Grid { ColumnSpacing = 6 };
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var ext = match.IsDirectory ? string.Empty : Path.GetExtension(match.FileName);
        var (glyph, _) = FileEntryItem.GetTypeMetadata(ext, match.IsDirectory);
        var icon = UiThemeHelper.CreateIcon(
            glyph,
            12,
            UiThemeHelper.GetEntryIconBrush(
                this,
                match.IsDirectory,
                ext.Equals(".json", StringComparison.OrdinalIgnoreCase),
                FileSystemService.IsImageExtension(ext)));
        icon.VerticalAlignment = VerticalAlignment.Center;
        SetColumn(icon, 0);
        topRow.Children.Add(icon);

        var nameText = new TextBlock
        {
            Text = match.FileName,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        SetColumn(nameText, 1);
        topRow.Children.Add(nameText);

        var badgeText = new TextBlock
        {
            Text = match.IsContentMatch ? $":{match.LineNumber}" : "name",
            FontSize = 11,
            FontFamily = UiThemeHelper.MonospaceFont,
            Foreground = UiThemeHelper.GetAccentBrush(this)
        };
        SetColumn(badgeText, 2);
        topRow.Children.Add(badgeText);

        stack.Children.Add(topRow);

        stack.Children.Add(new TextBlock
        {
            Text = match.RelativePath,
            FontSize = 10.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = UiThemeHelper.GetSecondaryTextBrush(this)
        });

        if (match.IsContentMatch && !string.IsNullOrEmpty(match.LineSnippet))
        {
            stack.Children.Add(new TextBlock
            {
                Text = match.LineSnippet,
                FontSize = 11,
                FontFamily = UiThemeHelper.MonospaceFont,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 2,
                TextWrapping = TextWrapping.Wrap
            });
        }

        var item = new ListViewItem
        {
            Content = stack,
            Tag = match,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(6, 5, 6, 5)
        };
        ToolTipService.SetToolTip(item, $"{match.FilePath}{(match.IsContentMatch ? $" (Line {match.LineNumber})" : "")}");
        return item;
    }

    private void OnFindResultClicked(object sender, ItemClickEventArgs e)
    {
        var match = e.ClickedItem switch
        {
            FileSearchMatch direct => direct,
            FrameworkElement { Tag: FileSearchMatch tagged } => tagged,
            _ => null
        };

        if (match is null)
        {
            return;
        }

        if (match.IsDirectory)
        {
            _extension.OpenExplorerTab(match.FilePath);
        }
        else
        {
            var parent = Path.GetDirectoryName(match.FilePath) ?? _currentRootPath;
            _extension.OpenExplorerTab(
                parent,
                match.FilePath,
                match.IsContentMatch ? match.LineNumber : null);
        }
    }

    private void CancelFind()
    {
        if (_findCts is not null)
        {
            try
            {
                _findCts.Cancel();
            }
            catch
            {
                // Ignore cancellation race.
            }
        }
    }

    // ============================================================
    // DISK USAGE ANALYZER MODE
    // ============================================================

    private async Task RunDiskAnalysisAsync()
    {
        if (string.IsNullOrWhiteSpace(_currentRootPath) || !Directory.Exists(_currentRootPath))
        {
            _diskSummaryText.Text = "Select a valid directory first.";
            return;
        }

        CancelDiskAnalysis();
        _diskCts = new CancellationTokenSource();
        var token = _diskCts.Token;

        _diskResultsStack.Children.Clear();
        _diskProgress.Visibility = Visibility.Visible;
        SetButtonLabel(_diskRunBtn, "\uE71A", "Stop");
        _diskSummaryText.Text = $"Scanning {_currentRootPath}...";

        try
        {
            var result = await _extension.DiskAnalyzer.AnalyzeAsync(_currentRootPath, includeHidden: true, cancellationToken: token);
            if (token.IsCancellationRequested)
            {
                return;
            }

            _lastDiskResult = result;
            if (result.HasError)
            {
                _diskSummaryText.Text = result.ErrorMessage!;
                return;
            }

            RenderDiskResults(result);
        }
        catch (OperationCanceledException)
        {
            _diskSummaryText.Text = "Disk analysis cancelled.";
        }
        catch (Exception ex)
        {
            _diskSummaryText.Text = $"Analysis failed: {ex.Message}";
        }
        finally
        {
            _diskProgress.Visibility = Visibility.Collapsed;
            SetButtonLabel(_diskRunBtn, "\uE9D2", "Analyze");
            _diskCts?.Dispose();
            _diskCts = null;
        }
    }

    private void RenderDiskResults(DiskAnalysisResult result)
    {
        _diskResultsStack.Children.Clear();
        _diskSummaryText.Text =
            $"{result.FormattedTotalSize} · {result.TotalFiles:N0} files · {result.TotalFolders:N0} folders ({result.Elapsed.TotalMilliseconds:0} ms)";

        // Largest Subfolders Section
        if (result.LargestSubfolders.Count > 0)
        {
            _diskResultsStack.Children.Add(CreateDiskSectionTitle("LARGEST SUBFOLDERS"));
            foreach (var folder in result.LargestSubfolders.Take(12))
            {
                var captured = folder;
                var row = CreateDiskBarRow(
                    title: captured.Name,
                    detail: $"{captured.FormattedSize} ({captured.Percentage:0.#}%)",
                    percentage: captured.Percentage,
                    barBrush: UiThemeHelper.GetAccentFillBrush(this),
                    tooltip: $"{captured.FullPath}\n{captured.FormattedSize} · {captured.FileCount:N0} files · {captured.SubfolderCount:N0} subfolders",
                    onClick: () =>
                    {
                        SetRootDirectory(captured.FullPath);
                        _extension.OpenExplorerTab(captured.FullPath);
                    });
                _diskResultsStack.Children.Add(row);
            }
        }

        // File Extensions Breakdown
        if (result.ExtensionBreakdown.Count > 0)
        {
            _diskResultsStack.Children.Add(CreateDiskSectionTitle("BY FILE EXTENSION"));
            foreach (var ext in result.ExtensionBreakdown.Take(10))
            {
                var row = CreateDiskBarRow(
                    title: $"{ext.Extension} ({ext.FileCount:N0})",
                    detail: $"{ext.FormattedSize} ({ext.Percentage:0.#}%)",
                    percentage: ext.Percentage,
                    barBrush: UiThemeHelper.GetSuccessBrush(this),
                    tooltip: $"{ext.Extension}: {ext.FormattedSize} across {ext.FileCount:N0} files",
                    onClick: null);
                _diskResultsStack.Children.Add(row);
            }
        }

        // Largest Files
        if (result.LargestFiles.Count > 0)
        {
            _diskResultsStack.Children.Add(CreateDiskSectionTitle("LARGEST FILES"));
            foreach (var file in result.LargestFiles.Take(8))
            {
                var captured = file;
                var pct = result.TotalSizeBytes > 0
                    ? (double)captured.SizeBytes / result.TotalSizeBytes * 100.0
                    : 0.0;
                var row = CreateDiskBarRow(
                    title: captured.Name,
                    detail: captured.FormattedSize,
                    percentage: pct,
                    barBrush: UiThemeHelper.GetFolderIconBrush(this),
                    tooltip: $"{captured.FullPath}\n{captured.FormattedSize}",
                    onClick: () =>
                    {
                        var parent = Path.GetDirectoryName(captured.FullPath) ?? _currentRootPath;
                        _extension.OpenExplorerTab(parent, captured.FullPath);
                    });
                _diskResultsStack.Children.Add(row);
            }
        }
    }

    private TextBlock CreateDiskSectionTitle(string title) =>
        new()
        {
            Text = title,
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            CharacterSpacing = 60,
            Foreground = UiThemeHelper.GetSecondaryTextBrush(this),
            Margin = new Thickness(0, 4, 0, 0)
        };

    private UIElement CreateDiskBarRow(
        string title,
        string detail,
        double percentage,
        Brush barBrush,
        string tooltip,
        Action? onClick)
    {
        var stack = new StackPanel { Spacing = 3 };

        var labelRow = new Grid { ColumnSpacing = 6 };
        labelRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        labelRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var nameText = new TextBlock
        {
            Text = title,
            FontSize = 11.5,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        SetColumn(nameText, 0);
        labelRow.Children.Add(nameText);

        var sizeText = new TextBlock
        {
            Text = detail,
            FontSize = 11,
            FontFamily = UiThemeHelper.MonospaceFont,
            Foreground = UiThemeHelper.GetSecondaryTextBrush(this)
        };
        SetColumn(sizeText, 1);
        labelRow.Children.Add(sizeText);

        stack.Children.Add(labelRow);

        var clamped = Math.Clamp(percentage, 0.0, 100.0);
        var bar = new ProgressBar
        {
            Minimum = 0,
            Maximum = 100,
            Value = Math.Max(clamped, percentage > 0 ? 1.5 : 0),
            Foreground = barBrush,
            MinHeight = 5,
            Height = 5
        };
        stack.Children.Add(bar);

        if (onClick is null)
        {
            var container = new Border
            {
                Padding = new Thickness(4, 3, 4, 3),
                Child = stack
            };
            ToolTipService.SetToolTip(container, tooltip);
            return container;
        }

        var btn = new Button
        {
            Content = stack,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(4, 3, 4, 3),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0)
        };
        ToolTipService.SetToolTip(btn, tooltip);
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private void CancelDiskAnalysis()
    {
        if (_diskCts is not null)
        {
            try
            {
                _diskCts.Cancel();
            }
            catch
            {
                // Ignore cancellation race.
            }
        }
    }

    // ============================================================
    // FILE OPERATIONS HELPERS
    // ============================================================

    private static void SetButtonLabel(Button btn, string glyph, string label)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5
        };
        panel.Children.Add(UiThemeHelper.CreateIcon(glyph, 12));
        panel.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        });
        btn.Content = panel;
    }

    private string GetTargetDirectoryForCreation()
    {
        if (_selectedEntry is not null)
        {
            if (_selectedEntry.IsDirectory && Directory.Exists(_selectedEntry.FullPath))
            {
                return _selectedEntry.FullPath;
            }

            var parent = Path.GetDirectoryName(_selectedEntry.FullPath);
            if (!string.IsNullOrWhiteSpace(parent) && Directory.Exists(parent))
            {
                return parent;
            }
        }

        return _currentRootPath;
    }

    private void CompressEntry(FileEntryItem entry)
    {
        try
        {
            var parent = Path.GetDirectoryName(entry.FullPath) ?? _currentRootPath;
            var stem = entry.IsDirectory ? entry.Name : Path.GetFileNameWithoutExtension(entry.Name);
            var zipPath = Path.Combine(parent, $"{stem}.zip");
            var res = _extension.Operations.CreateZipArchive([entry.FullPath], zipPath);
            _context.Workbench.ShowNotification(
                "Archive Created",
                $"{Path.GetFileName(res.ArchivePath)} ({res.EntryCount} entries, {FileEntryItem.FormatSize(res.OutputSizeBytes)})",
                NotificationLevel.Success);
            _extension.RefreshAllViews();
        }
        catch (Exception ex)
        {
            _context.Logger.Error("FileExplorer", $"Failed to zip '{entry.FullPath}'.", ex);
            _context.Workbench.ShowNotification("Compress Failed", ex.Message, NotificationLevel.Error);
        }
    }

    private void ExtractArchive(FileEntryItem entry)
    {
        try
        {
            var parent = Path.GetDirectoryName(entry.FullPath) ?? _currentRootPath;
            var extractFolder = Path.Combine(parent, Path.GetFileNameWithoutExtension(entry.Name));
            var res = _extension.Operations.ExtractZipArchive(entry.FullPath, extractFolder, overwrite: true);
            _context.Workbench.ShowNotification(
                "Archive Extracted",
                $"Extracted {res.EntryCount} file(s) to {res.DestinationPath}",
                NotificationLevel.Success);
            _extension.RefreshAllViews();
        }
        catch (Exception ex)
        {
            _context.Logger.Error("FileExplorer", $"Failed to extract '{entry.FullPath}'.", ex);
            _context.Workbench.ShowNotification("Extract Failed", ex.Message, NotificationLevel.Error);
        }
    }

    private async Task PromptCreateFolderAsync(string parentDirectory)
    {
        if (string.IsNullOrWhiteSpace(parentDirectory) || !Directory.Exists(parentDirectory))
        {
            return;
        }

        var name = await FileExplorerDialogs.PromptNameAsync(
            this,
            "New Folder",
            $"Create a new folder inside:\n{parentDirectory}",
            "New Folder",
            "Create");

        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        try
        {
            var created = _fs.CreateFolder(parentDirectory, name);
            _context.Workbench.ShowNotification("Folder Created", created.FullPath, NotificationLevel.Success);
            _extension.RefreshAllViews();
        }
        catch (Exception ex)
        {
            _context.Logger.Error("FileExplorer", $"Failed to create folder '{name}'.", ex);
            _context.Workbench.ShowNotification("Create Folder Failed", ex.Message, NotificationLevel.Error);
        }
    }

    private async Task PromptCreateFileAsync(string parentDirectory)
    {
        if (string.IsNullOrWhiteSpace(parentDirectory) || !Directory.Exists(parentDirectory))
        {
            return;
        }

        var name = await FileExplorerDialogs.PromptNameAsync(
            this,
            "New File",
            $"Create a new file inside:\n{parentDirectory}",
            "new-file.txt",
            "Create",
            selectNameWithoutExtension: true);

        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        try
        {
            var created = _fs.CreateTextFile(parentDirectory, name);
            _context.Workbench.ShowNotification("File Created", created.FullPath, NotificationLevel.Success);
            _extension.RefreshAllViews();
        }
        catch (Exception ex)
        {
            _context.Logger.Error("FileExplorer", $"Failed to create file '{name}'.", ex);
            _context.Workbench.ShowNotification("Create File Failed", ex.Message, NotificationLevel.Error);
        }
    }

    private async Task PromptRenameAsync(FileEntryItem entry)
    {
        var newName = await FileExplorerDialogs.PromptNameAsync(
            this,
            entry.IsDirectory ? "Rename Folder" : "Rename File",
            $"Enter a new name for \"{entry.Name}\":",
            entry.Name,
            "Rename",
            selectNameWithoutExtension: !entry.IsDirectory);

        if (string.IsNullOrWhiteSpace(newName) || string.Equals(newName, entry.Name, StringComparison.Ordinal))
        {
            return;
        }

        try
        {
            var renamed = _fs.Rename(entry.FullPath, newName);
            _context.Workbench.ShowNotification("Renamed", $"{entry.Name} → {renamed.Name}", NotificationLevel.Success);
            _extension.RefreshAllViews();
        }
        catch (Exception ex)
        {
            _context.Logger.Error("FileExplorer", $"Failed to rename '{entry.FullPath}'.", ex);
            _context.Workbench.ShowNotification("Rename Failed", ex.Message, NotificationLevel.Error);
        }
    }

    private async Task PromptDeleteAsync(FileEntryItem entry)
    {
        var confirmed = await FileExplorerDialogs.ConfirmDeleteAsync(this, entry);
        if (!confirmed)
        {
            return;
        }

        try
        {
            _fs.Delete(entry.FullPath, recursive: true);
            _context.Workbench.ShowNotification("Deleted", entry.Name, NotificationLevel.Success);
            _extension.RefreshAllViews();
        }
        catch (Exception ex)
        {
            _context.Logger.Error("FileExplorer", $"Failed to delete '{entry.FullPath}'.", ex);
            _context.Workbench.ShowNotification("Delete Failed", ex.Message, NotificationLevel.Error);
        }
    }
}
