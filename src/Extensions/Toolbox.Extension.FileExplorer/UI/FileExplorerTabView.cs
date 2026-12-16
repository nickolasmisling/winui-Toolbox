#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Toolbox.Contracts;
using Toolbox.Extension.FileExplorer.Core;
using Windows.System;
using Windows.UI.Core;

namespace Toolbox.Extension.FileExplorer.UI;

internal sealed class FileExplorerTabView : Grid
{
    private const int InitialMaxRenderedRows = 500;
    private const long MaxImagePreviewBytes = 25 * 1024 * 1024; // 25 MB safety limit
    private const double CodeLineHeight = 18.0;

    private readonly FileExplorerExtension _extension;
    private readonly FileSystemService _fs;
    private readonly IExtensionContext _context;
    private readonly NavigationHistory _history = new();

    // Navigation & toolbar controls
    private readonly Button _backBtn;
    private readonly Button _forwardBtn;
    private readonly Button _upBtn;
    private readonly Button _refreshBtn;
    private readonly TextBox _addressBox;
    private readonly TextBox _searchBox;
    private readonly ToggleButton _showHiddenToggle;

    // Secondary File Operations strip
    private readonly Button _copyBtn;
    private readonly Button _cutBtn;
    private readonly Button _pasteBtn;
    private readonly Button _zipBtn;
    private readonly Button _unzipBtn;
    private readonly Button _hashBtn;
    private readonly Button _pinFolderBtn;

    // Breadcrumb & info controls
    private readonly StackPanel _breadcrumbPanel;
    private readonly TextBlock _itemCountText;
    private readonly Border _breadcrumbBarBorder;
    private readonly InfoBar _infoBar;

    // File list controls
    private readonly Button _nameHeaderBtn;
    private readonly Button _typeHeaderBtn;
    private readonly Button _sizeHeaderBtn;
    private readonly Button _dateHeaderBtn;
    private readonly Border _listHeaderDivider;
    private readonly Border _splitDivider;
    private readonly ListView _fileListView;
    private readonly TextBlock _emptyListText;

    // Preview & details pane controls
    private readonly Border _previewPaneBorder;
    private readonly FontIcon _previewHeaderIcon;
    private readonly TextBlock _previewTitleText;
    private readonly TextBlock _previewSubtitleText;
    private readonly TextBlock _previewPathText;
    private readonly StackPanel _previewActionsPanel;
    private readonly Border _metadataCard;
    private readonly Grid _metadataGrid;
    private readonly TextBlock _previewLabel;
    private readonly Button _previewModeBtn;
    private readonly Button _editModeBtn;
    private readonly TextBlock _dirtyBadgeText;
    private readonly Button _saveEditBtn;
    private readonly Button _revertEditBtn;
    private readonly TextBlock _previewBadgeText;
    private readonly Button _copyPreviewContentBtn;
    private readonly Grid _previewContentHost;

    // State
    private string _currentDirectory = string.Empty;
    private IReadOnlyList<FileEntryItem> _allEntries = Array.Empty<FileEntryItem>();
    private List<FileEntryItem> _selectedItems = new();
    private FileSortField _sortField = FileSortField.Name;
    private bool _sortAscending = true;
    private bool _showHidden;
    private bool _showAllUnbounded;
    private ElementTheme _lastAppliedTheme = ElementTheme.Default;
    private CancellationTokenSource? _previewCts;

    // Inline preview / editor state
    private FileEntryItem? _previewedFile;
    private TextPreviewResult? _lastTextPreview;
    private bool _isEditMode;
    private bool _isDirty;
    private string _savedTextContent = string.Empty;
    private string _workingTextContent = string.Empty;
    private TextBox? _inlineEditorBox;
    private int? _pendingHighlightLine;

    public FileExplorerTabView(
        FileExplorerExtension extension,
        FileSystemService fs,
        IExtensionContext context,
        string tabId,
        string initialDirectory,
        string? initialSelectedFilePath = null,
        int? highlightLine = null)
    {
        _extension = extension;
        _fs = fs;
        _context = context;
        TabId = tabId;

        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;
        RowSpacing = 0;

        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Row 0: Navigation & Address Bar
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Row 1: Breadcrumbs + File Ops Bar
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Row 2: InfoBar
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Row 3: Split List + Preview

        // ============================================================
        // ROW 0: Navigation Bar + Address Bar + Search + Action Buttons
        // ============================================================
        var topBar = new Grid
        {
            Padding = new Thickness(12, 8, 12, 6),
            ColumnSpacing = 8
        };
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Nav buttons
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // Address bar
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(180) }); // Filter box
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Create / Hidden / Split

        var navPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center
        };

        _backBtn = UiThemeHelper.CreateIconButton("\uE72B", "Back");
        _backBtn.Click += (_, _) => GoBack();

        _forwardBtn = UiThemeHelper.CreateIconButton("\uE72A", "Forward");
        _forwardBtn.Click += (_, _) => GoForward();

        _upBtn = UiThemeHelper.CreateIconButton("\uE74A", "Up to Parent Folder");
        _upBtn.Click += (_, _) => GoUp();

        _refreshBtn = UiThemeHelper.CreateIconButton("\uE72C", "Refresh (F5)");
        _refreshBtn.Click += (_, _) => Refresh();

        navPanel.Children.Add(_backBtn);
        navPanel.Children.Add(_forwardBtn);
        navPanel.Children.Add(_upBtn);
        navPanel.Children.Add(_refreshBtn);
        SetColumn(navPanel, 0);
        topBar.Children.Add(navPanel);

        // Editable Address Bar + Go button
        var addressGrid = new Grid { ColumnSpacing = 4 };
        addressGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        addressGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _addressBox = new TextBox
        {
            PlaceholderText = "Enter folder or file path and press Enter...",
            FontFamily = UiThemeHelper.MonospaceFont,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        };
        _addressBox.KeyDown += OnAddressBoxKeyDown;
        SetColumn(_addressBox, 0);
        addressGrid.Children.Add(_addressBox);

        var goBtn = UiThemeHelper.CreateIconButton("\uE72A", "Navigate to Path", 13);
        goBtn.Click += (_, _) => NavigateFromAddressBar();
        SetColumn(goBtn, 1);
        addressGrid.Children.Add(goBtn);

        SetColumn(addressGrid, 1);
        topBar.Children.Add(addressGrid);

        // Search / Filter Box
        _searchBox = new TextBox
        {
            PlaceholderText = "Filter (e.g. *.json)...",
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        };
        _searchBox.TextChanged += (_, _) => RenderFileList();
        SetColumn(_searchBox, 2);
        topBar.Children.Add(_searchBox);

        // Primary Toolbar Actions: New Folder, New File, Split, Hidden
        var actionPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center
        };

        var newFolderBtn = UiThemeHelper.CreateActionButton("\uE8F4", "Folder");
        ToolTipService.SetToolTip(newFolderBtn, "New Folder");
        newFolderBtn.Click += async (_, _) => await PromptCreateFolderAsync(_currentDirectory);

        var newFileBtn = UiThemeHelper.CreateActionButton("\uE8A5", "File");
        ToolTipService.SetToolTip(newFileBtn, "New Text File");
        newFileBtn.Click += async (_, _) => await PromptCreateFileAsync(_currentDirectory);

        var splitBtn = UiThemeHelper.CreateIconButton("\uE8A0", "Open Current Folder in Split Pane");
        splitBtn.Click += (_, _) => _extension.OpenExplorerTabInSplit(_currentDirectory);

        _showHiddenToggle = new ToggleButton
        {
            Content = UiThemeHelper.CreateIcon("\uED1A", 13),
            Padding = new Thickness(7, 5, 7, 5)
        };
        ToolTipService.SetToolTip(_showHiddenToggle, "Show Hidden & System Items");
        _showHiddenToggle.Checked += (_, _) => { _showHidden = true; Refresh(); };
        _showHiddenToggle.Unchecked += (_, _) => { _showHidden = false; Refresh(); };

        actionPanel.Children.Add(newFolderBtn);
        actionPanel.Children.Add(newFileBtn);
        actionPanel.Children.Add(splitBtn);
        actionPanel.Children.Add(_showHiddenToggle);
        SetColumn(actionPanel, 3);
        topBar.Children.Add(actionPanel);

        SetRow(topBar, 0);
        Children.Add(topBar);

        // ============================================================
        // ROW 1: Clickable Breadcrumbs + Compact File Ops Strip
        // ============================================================
        var breadcrumbGrid = new Grid { ColumnSpacing = 8 };
        breadcrumbGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        breadcrumbGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        breadcrumbGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _breadcrumbPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center
        };

        var breadcrumbScroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollMode = ScrollMode.Disabled,
            Content = _breadcrumbPanel
        };
        SetColumn(breadcrumbScroll, 0);
        breadcrumbGrid.Children.Add(breadcrumbScroll);

        // File Ops toolbar (Copy / Cut / Paste / Zip / Extract / Hash / Pin)
        var opsPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center
        };

        _copyBtn = UiThemeHelper.CreateIconButton("\uE8C8", "Copy Selected (Ctrl+C)", 13);
        _copyBtn.Click += (_, _) => CopySelectionToClipboard();

        _cutBtn = UiThemeHelper.CreateIconButton("\uE8C6", "Cut Selected (Ctrl+X)", 13);
        _cutBtn.Click += (_, _) => CutSelectionToClipboard();

        _pasteBtn = UiThemeHelper.CreateIconButton("\uE77F", "Paste into Current Folder (Ctrl+V)", 13);
        _pasteBtn.Click += (_, _) => PasteIntoCurrentDirectory();

        _zipBtn = UiThemeHelper.CreateIconButton("\uF012", "Compress Selected to .zip", 13);
        _zipBtn.Click += (_, _) => CompressSelection();

        _unzipBtn = UiThemeHelper.CreateIconButton("\uE8B7", "Extract Selected .zip Archive", 13);
        _unzipBtn.Click += (_, _) => ExtractSelectedArchive();

        _hashBtn = UiThemeHelper.CreateIconButton("\uE72E", "Inspect File Checksums (MD5 / SHA-256)", 13);
        _hashBtn.Click += async (_, _) => await _extension.ShowHashInspectorAsync(this, PrimarySelectedFilePath);

        _pinFolderBtn = UiThemeHelper.CreateIconButton("\uE718", "Pin Current Folder to Bookmarks", 13);
        _pinFolderBtn.Click += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(_currentDirectory))
            {
                _extension.TogglePinFolder(_currentDirectory);
                UpdatePinFolderButton();
            }
        };

        opsPanel.Children.Add(_copyBtn);
        opsPanel.Children.Add(_cutBtn);
        opsPanel.Children.Add(_pasteBtn);
        opsPanel.Children.Add(_zipBtn);
        opsPanel.Children.Add(_unzipBtn);
        opsPanel.Children.Add(_hashBtn);
        opsPanel.Children.Add(_pinFolderBtn);
        SetColumn(opsPanel, 1);
        breadcrumbGrid.Children.Add(opsPanel);

        _itemCountText = new TextBlock
        {
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = UiThemeHelper.GetSecondaryTextBrush(this)
        };
        SetColumn(_itemCountText, 2);
        breadcrumbGrid.Children.Add(_itemCountText);

        _breadcrumbBarBorder = new Border
        {
            Background = UiThemeHelper.GetSubtleBackground(this),
            BorderBrush = UiThemeHelper.GetDividerBrush(this),
            BorderThickness = new Thickness(0, 1, 0, 1),
            Padding = new Thickness(12, 3, 12, 3),
            Child = breadcrumbGrid
        };
        SetRow(_breadcrumbBarBorder, 1);
        Children.Add(_breadcrumbBarBorder);

        // ============================================================
        // ROW 2: InfoBar (collapsed when unused)
        // ============================================================
        _infoBar = new InfoBar
        {
            IsOpen = false,
            IsClosable = true,
            Visibility = Visibility.Collapsed,
            Margin = new Thickness(12, 6, 12, 0)
        };
        _infoBar.Closed += (_, _) => _infoBar.Visibility = Visibility.Collapsed;
        SetRow(_infoBar, 2);
        Children.Add(_infoBar);

        // ============================================================
        // ROW 3: Split Main Area (Sortable ListView | Preview & Editor)
        // ============================================================
        var splitGrid = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        splitGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.25, GridUnitType.Star), MinWidth = 340 });
        splitGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        splitGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 300 });

        // --- LEFT PANE: Column Headers + Multi-Select File ListView ---
        var leftPane = new Grid();
        leftPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        leftPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        leftPane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var headerRow = new Grid
        {
            Padding = new Thickness(12, 4, 12, 4),
            ColumnSpacing = 8
        };
        AddListColumns(headerRow);

        _nameHeaderBtn = CreateSortHeaderButton("Name", FileSortField.Name, HorizontalAlignment.Left);
        _typeHeaderBtn = CreateSortHeaderButton("Type", FileSortField.Type, HorizontalAlignment.Left);
        _sizeHeaderBtn = CreateSortHeaderButton("Size", FileSortField.Size, HorizontalAlignment.Right);
        _dateHeaderBtn = CreateSortHeaderButton("Date Modified", FileSortField.DateModified, HorizontalAlignment.Left);

        SetColumn(_nameHeaderBtn, 0);
        SetColumn(_typeHeaderBtn, 1);
        SetColumn(_sizeHeaderBtn, 2);
        SetColumn(_dateHeaderBtn, 3);
        headerRow.Children.Add(_nameHeaderBtn);
        headerRow.Children.Add(_typeHeaderBtn);
        headerRow.Children.Add(_sizeHeaderBtn);
        headerRow.Children.Add(_dateHeaderBtn);

        SetRow(headerRow, 0);
        leftPane.Children.Add(headerRow);

        _listHeaderDivider = new Border
        {
            Height = 1,
            Background = UiThemeHelper.GetDividerBrush(this)
        };
        SetRow(_listHeaderDivider, 1);
        leftPane.Children.Add(_listHeaderDivider);

        var listHost = new Grid();
        _fileListView = new ListView
        {
            SelectionMode = ListViewSelectionMode.Extended,
            IsItemClickEnabled = false,
            Padding = new Thickness(4, 4, 4, 8)
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(_fileListView, ScrollBarVisibility.Disabled);
        _fileListView.SelectionChanged += OnFileListSelectionChanged;
        _fileListView.KeyDown += OnFileListKeyDown;

        _emptyListText = new TextBlock
        {
            Text = "This folder is empty.",
            Visibility = Visibility.Collapsed,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 13,
            Foreground = UiThemeHelper.GetSecondaryTextBrush(this)
        };

        listHost.Children.Add(_fileListView);
        listHost.Children.Add(_emptyListText);

        SetRow(listHost, 2);
        leftPane.Children.Add(listHost);

        SetColumn(leftPane, 0);
        splitGrid.Children.Add(leftPane);

        // --- CENTER DIVIDER ---
        _splitDivider = new Border
        {
            Width = 1,
            Background = UiThemeHelper.GetDividerBrush(this)
        };
        SetColumn(_splitDivider, 1);
        splitGrid.Children.Add(_splitDivider);

        // --- RIGHT PANE: Preview, Inline Editor & Details ---
        var previewRoot = new Grid
        {
            Padding = new Thickness(14, 12, 14, 12),
            RowSpacing = 8,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        previewRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Header
        previewRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Action buttons (dynamic + built-in)
        previewRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Metadata card
        previewRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Preview/Edit bar
        previewRoot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Preview/Edit content

        // Preview Header
        var previewHeader = new Grid { ColumnSpacing = 10 };
        previewHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        previewHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        _previewHeaderIcon = UiThemeHelper.CreateIcon("\uE8B7", 28, UiThemeHelper.GetFolderIconBrush(this));
        _previewHeaderIcon.VerticalAlignment = VerticalAlignment.Top;
        _previewHeaderIcon.Margin = new Thickness(0, 2, 0, 0);
        SetColumn(_previewHeaderIcon, 0);
        previewHeader.Children.Add(_previewHeaderIcon);

        var titleStack = new StackPanel { Spacing = 2 };
        _previewTitleText = new TextBlock
        {
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            IsTextSelectionEnabled = true
        };
        _previewSubtitleText = new TextBlock
        {
            FontSize = 12,
            Foreground = UiThemeHelper.GetSecondaryTextBrush(this)
        };
        _previewPathText = new TextBlock
        {
            FontSize = 11,
            FontFamily = UiThemeHelper.MonospaceFont,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
            Foreground = UiThemeHelper.GetSecondaryTextBrush(this)
        };
        titleStack.Children.Add(_previewTitleText);
        titleStack.Children.Add(_previewSubtitleText);
        titleStack.Children.Add(_previewPathText);

        SetColumn(titleStack, 1);
        previewHeader.Children.Add(titleStack);

        SetRow(previewHeader, 0);
        previewRoot.Children.Add(previewHeader);

        // Action Buttons Container
        _previewActionsPanel = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 6
        };
        SetRow(_previewActionsPanel, 1);
        previewRoot.Children.Add(_previewActionsPanel);

        // Metadata Card
        _metadataGrid = new Grid
        {
            ColumnSpacing = 12,
            RowSpacing = 4
        };
        _metadataGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(86) });
        _metadataGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        _metadataCard = new Border
        {
            Background = UiThemeHelper.GetCardBackground(this),
            BorderBrush = UiThemeHelper.GetBorderBrush(this),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 7, 10, 7),
            Child = _metadataGrid
        };
        SetRow(_metadataCard, 2);
        previewRoot.Children.Add(_metadataCard);

        // Preview / Edit Section Header Bar
        var previewHeaderStack = new StackPanel { Spacing = 4 };

        var previewModeRow = new Grid { ColumnSpacing = 6 };
        previewModeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Label or Preview/Edit toggle
        previewModeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // Dirty + Stats
        previewModeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Save/Revert/Copy

        var leftToggleCluster = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center
        };

        _previewLabel = new TextBlock
        {
            Text = "PREVIEW",
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            CharacterSpacing = 60,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = UiThemeHelper.GetSecondaryTextBrush(this)
        };

        _previewModeBtn = new Button
        {
            Content = "Preview",
            FontSize = 11.5,
            Padding = new Thickness(8, 3, 8, 3),
            Visibility = Visibility.Collapsed
        };
        _previewModeBtn.Click += (_, _) => SwitchTextViewMode(editMode: false);

        _editModeBtn = new Button
        {
            Content = "Edit",
            FontSize = 11.5,
            Padding = new Thickness(8, 3, 8, 3),
            Visibility = Visibility.Collapsed
        };
        _editModeBtn.Click += (_, _) => SwitchTextViewMode(editMode: true);

        leftToggleCluster.Children.Add(_previewLabel);
        leftToggleCluster.Children.Add(_previewModeBtn);
        leftToggleCluster.Children.Add(_editModeBtn);
        SetColumn(leftToggleCluster, 0);
        previewModeRow.Children.Add(leftToggleCluster);

        var statusCluster = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };

        _dirtyBadgeText = new TextBlock
        {
            Text = "• Unsaved",
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiThemeHelper.GetWarningBrush(this),
            Visibility = Visibility.Collapsed,
            VerticalAlignment = VerticalAlignment.Center
        };

        _previewBadgeText = new TextBlock
        {
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = UiThemeHelper.GetSecondaryTextBrush(this)
        };
        statusCluster.Children.Add(_dirtyBadgeText);
        statusCluster.Children.Add(_previewBadgeText);
        SetColumn(statusCluster, 1);
        previewModeRow.Children.Add(statusCluster);

        var rightEditorCluster = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center
        };

        _saveEditBtn = UiThemeHelper.CreateActionButton("\uE74E", "Save", accent: true);
        _saveEditBtn.Padding = new Thickness(8, 3, 8, 3);
        _saveEditBtn.Visibility = Visibility.Collapsed;
        ToolTipService.SetToolTip(_saveEditBtn, "Save Changes (Ctrl+S)");
        _saveEditBtn.Click += async (_, _) => await SaveInlineEditAsync();

        _revertEditBtn = UiThemeHelper.CreateIconButton("\uE7A7", "Revert Unsaved Changes", 13);
        _revertEditBtn.Visibility = Visibility.Collapsed;
        _revertEditBtn.Click += (_, _) => RevertInlineEdit();

        _copyPreviewContentBtn = UiThemeHelper.CreateIconButton("\uE8C8", "Copy File Content", 13);
        _copyPreviewContentBtn.Visibility = Visibility.Collapsed;
        _copyPreviewContentBtn.Click += (_, _) =>
        {
            var text = _isEditMode && _inlineEditorBox is not null
                ? _inlineEditorBox.Text
                : _lastTextPreview?.Content;
            if (!string.IsNullOrEmpty(text))
            {
                _extension.CopyTextToClipboard(text, "Content Copied", "File text copied to clipboard.");
            }
        };

        rightEditorCluster.Children.Add(_saveEditBtn);
        rightEditorCluster.Children.Add(_revertEditBtn);
        rightEditorCluster.Children.Add(_copyPreviewContentBtn);
        SetColumn(rightEditorCluster, 2);
        previewModeRow.Children.Add(rightEditorCluster);

        previewHeaderStack.Children.Add(previewModeRow);
        SetRow(previewHeaderStack, 3);
        previewRoot.Children.Add(previewHeaderStack);

        // Preview / Editor Content Host
        _previewContentHost = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        SetRow(_previewContentHost, 4);
        previewRoot.Children.Add(_previewContentHost);

        _previewPaneBorder = new Border
        {
            Background = UiThemeHelper.GetLayerBackground(this),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Child = previewRoot
        };
        SetColumn(_previewPaneBorder, 2);
        splitGrid.Children.Add(_previewPaneBorder);

        SetRow(splitGrid, 3);
        Children.Add(splitGrid);

        Loaded += (_, _) =>
        {
            if (ActualTheme != _lastAppliedTheme)
            {
                ApplyTheme();
            }
        };
        ActualThemeChanged += (_, _) => ApplyTheme();
        Unloaded += (_, _) => CancelBackgroundTasks();
        _extension.ClipboardStateChanged += OnClipboardStateChanged;
        _extension.PinnedFoldersChanged += OnPinnedFoldersChanged;

        UpdateSortHeaderLabels();
        UpdateToolbarButtonStates();
        NavigateTo(initialDirectory, addToHistory: true, selectFilePath: initialSelectedFilePath, highlightLine: highlightLine);
    }

    public string TabId { get; }

    public string CurrentDirectory => _currentDirectory;

    public string? PrimarySelectedFilePath =>
        _selectedItems.FirstOrDefault(i => !i.IsDirectory)?.FullPath;

    public void NavigateTo(
        string directoryPath,
        bool addToHistory = true,
        string? selectFilePath = null,
        int? highlightLine = null)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            return;
        }

        string normalized;
        try
        {
            normalized = FileSystemService.NormalizePath(directoryPath);
        }
        catch (Exception ex)
        {
            ShowInfoBar("Invalid Path", ex.Message, InfoBarSeverity.Error);
            return;
        }

        if (File.Exists(normalized) && !Directory.Exists(normalized))
        {
            selectFilePath = normalized;
            normalized = Path.GetDirectoryName(normalized) ?? normalized;
        }

        _currentDirectory = normalized;
        _showAllUnbounded = false;
        _pendingHighlightLine = highlightLine;
        _addressBox.Text = _currentDirectory;

        if (addToHistory)
        {
            _history.Navigate(_currentDirectory);
        }

        UpdateNavigationButtons();
        UpdatePinFolderButton();
        RebuildBreadcrumbs();
        LoadDirectoryEntries(selectFilePath);
        _extension.UpdateTabTitleForView(this, _currentDirectory, isDirty: false);
    }

    public void Refresh()
    {
        if (string.IsNullOrWhiteSpace(_currentDirectory))
        {
            return;
        }

        var selectedPath = _selectedItems.FirstOrDefault()?.FullPath;
        LoadDirectoryEntries(selectedPath);
    }

    public void CancelBackgroundTasks()
    {
        CancelPendingPreview();
    }

    public void DetachFromExtension()
    {
        CancelBackgroundTasks();
        _extension.ClipboardStateChanged -= OnClipboardStateChanged;
        _extension.PinnedFoldersChanged -= OnPinnedFoldersChanged;
    }

    private void OnClipboardStateChanged()
    {
        _context.Workbench.DispatchOnUIThread(UpdateToolbarButtonStates);
    }

    private void OnPinnedFoldersChanged()
    {
        _context.Workbench.DispatchOnUIThread(UpdatePinFolderButton);
    }

    private void UpdatePinFolderButton()
    {
        var pinned = _extension.IsFolderPinned(_currentDirectory);
        _pinFolderBtn.Content = UiThemeHelper.CreateIcon(
            pinned ? "\uE77A" : "\uE718",
            13,
            pinned ? UiThemeHelper.GetAccentBrush(this) : null);
        ToolTipService.SetToolTip(_pinFolderBtn, pinned ? "Unpin Current Folder" : "Pin Current Folder to Bookmarks");
    }

    private void UpdateToolbarButtonStates()
    {
        var hasSelection = _selectedItems.Count > 0;
        var singleFile = _selectedItems.Count == 1 && !_selectedItems[0].IsDirectory ? _selectedItems[0] : null;

        _copyBtn.IsEnabled = hasSelection;
        _cutBtn.IsEnabled = hasSelection;
        _zipBtn.IsEnabled = hasSelection;
        _unzipBtn.IsEnabled = singleFile is not null && singleFile.Extension.Equals(".zip", StringComparison.OrdinalIgnoreCase);
        _hashBtn.IsEnabled = singleFile is not null;

        var clip = _extension.ClipboardState;
        _pasteBtn.IsEnabled = clip.HasItems && Directory.Exists(_currentDirectory);
        ToolTipService.SetToolTip(
            _pasteBtn,
            clip.HasItems
                ? $"Paste {clip.Paths.Count} {(clip.Mode == FileClipboardMode.Cut ? "cut" : "copied")} item(s) (Ctrl+V)"
                : "Paste (Ctrl+V)");
    }

    private void ApplyTheme()
    {
        _lastAppliedTheme = ActualTheme;
        _breadcrumbBarBorder.Background = UiThemeHelper.GetSubtleBackground(this);
        _breadcrumbBarBorder.BorderBrush = UiThemeHelper.GetDividerBrush(this);
        _itemCountText.Foreground = UiThemeHelper.GetSecondaryTextBrush(this);
        _listHeaderDivider.Background = UiThemeHelper.GetDividerBrush(this);
        _splitDivider.Background = UiThemeHelper.GetDividerBrush(this);
        _previewPaneBorder.Background = UiThemeHelper.GetLayerBackground(this);
        _metadataCard.Background = UiThemeHelper.GetCardBackground(this);
        _metadataCard.BorderBrush = UiThemeHelper.GetBorderBrush(this);
        _previewSubtitleText.Foreground = UiThemeHelper.GetSecondaryTextBrush(this);
        _previewPathText.Foreground = UiThemeHelper.GetSecondaryTextBrush(this);
        _previewLabel.Foreground = UiThemeHelper.GetSecondaryTextBrush(this);
        _previewBadgeText.Foreground = UiThemeHelper.GetSecondaryTextBrush(this);
        _dirtyBadgeText.Foreground = UiThemeHelper.GetWarningBrush(this);
        _emptyListText.Foreground = UiThemeHelper.GetSecondaryTextBrush(this);

        UpdatePinFolderButton();
        RenderFileList(_selectedItems.FirstOrDefault()?.FullPath);
        RefreshPreviewForCurrentSelection();
    }

    private void LoadDirectoryEntries(string? selectFilePath = null)
    {
        var listing = _fs.ListDirectory(_currentDirectory, _sortField, _sortAscending, _showHidden);

        if (listing.HasError)
        {
            _allEntries = Array.Empty<FileEntryItem>();
            ShowInfoBar(
                listing.AccessDenied ? "Access Denied" : "Unable to Open Folder",
                listing.ErrorMessage ?? "The folder could not be read.",
                listing.AccessDenied ? InfoBarSeverity.Warning : InfoBarSeverity.Error);
            _itemCountText.Text = "0 items";
            RenderFileList();
            RefreshPreviewForCurrentSelection();
            _extension.UpdateCurrentLocation(_currentDirectory, 0);
            return;
        }

        HideInfoBar();
        _allEntries = listing.Entries;
        _itemCountText.Text = $"{listing.FolderCount} folders · {listing.FileCount} files";
        _extension.UpdateCurrentLocation(_currentDirectory, _allEntries.Count);

        RenderFileList(selectFilePath);

        if (_selectedItems.Count == 0)
        {
            RefreshPreviewForCurrentSelection();
        }
    }

    private void RenderFileList(string? selectPath = null)
    {
        var sorted = FileSystemService.SortEntries(_allEntries, _sortField, _sortAscending);
        var filtered = _fs.FilterEntries(sorted, _searchBox.Text);

        _fileListView.SelectionChanged -= OnFileListSelectionChanged;
        try
        {
            _fileListView.Items.Clear();
            _selectedItems = new List<FileEntryItem>();

            if (filtered.Count == 0)
            {
                _emptyListText.Text = string.IsNullOrWhiteSpace(_searchBox.Text)
                    ? "This folder is empty."
                    : $"No items match \"{_searchBox.Text.Trim()}\".";
                _emptyListText.Visibility = Visibility.Visible;
                UpdateToolbarButtonStates();
                return;
            }

            _emptyListText.Visibility = Visibility.Collapsed;

            var maxToRender = _showAllUnbounded
                ? filtered.Count
                : Math.Min(filtered.Count, InitialMaxRenderedRows);

            ListViewItem? itemToSelect = null;

            for (var i = 0; i < maxToRender; i++)
            {
                var entry = filtered[i];
                var rowItem = CreateFileListItem(entry);
                _fileListView.Items.Add(rowItem);

                if (selectPath is not null &&
                    string.Equals(entry.FullPath, selectPath, StringComparison.OrdinalIgnoreCase))
                {
                    itemToSelect = rowItem;
                    _selectedItems.Add(entry);
                }
            }

            if (filtered.Count > maxToRender)
            {
                var loadAllBtn = new Button
                {
                    Content = $"Showing {maxToRender} of {filtered.Count} items — Load all items",
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 6, 0, 6)
                };
                loadAllBtn.Click += (_, _) =>
                {
                    _showAllUnbounded = true;
                    RenderFileList(_selectedItems.FirstOrDefault()?.FullPath);
                };

                _fileListView.Items.Add(new ListViewItem
                {
                    Content = loadAllBtn,
                    IsHitTestVisible = true,
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    Tag = null
                });
            }

            if (itemToSelect is not null)
            {
                _fileListView.SelectedItem = itemToSelect;
                _fileListView.ScrollIntoView(itemToSelect);
            }
        }
        finally
        {
            _fileListView.SelectionChanged += OnFileListSelectionChanged;
        }

        UpdateToolbarButtonStates();
        if (_selectedItems.Count > 0)
        {
            RefreshPreviewForCurrentSelection();
        }
    }

    private ListViewItem CreateFileListItem(FileEntryItem entry)
    {
        var row = new Grid
        {
            ColumnSpacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };
        AddListColumns(row);

        var nameStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };
        nameStack.Children.Add(UiThemeHelper.CreateIcon(
            entry.IconGlyph,
            14,
            UiThemeHelper.GetEntryIconBrush(this, entry.IsDirectory, entry.IsJsonFile, entry.IsImageFile)));

        var nameText = new TextBlock
        {
            Text = entry.Name,
            FontSize = 13,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = entry.IsHidden ? 0.65 : 1.0
        };
        ToolTipService.SetToolTip(nameText, entry.Name);
        nameStack.Children.Add(nameText);

        var typeText = new TextBlock
        {
            Text = entry.TypeDescription,
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = UiThemeHelper.GetSecondaryTextBrush(this)
        };

        var sizeText = new TextBlock
        {
            Text = entry.FormattedSize,
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = UiThemeHelper.GetSecondaryTextBrush(this)
        };

        var dateText = new TextBlock
        {
            Text = entry.FormattedLastModified,
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = UiThemeHelper.GetSecondaryTextBrush(this)
        };

        SetColumn(nameStack, 0);
        SetColumn(typeText, 1);
        SetColumn(sizeText, 2);
        SetColumn(dateText, 3);
        row.Children.Add(nameStack);
        row.Children.Add(typeText);
        row.Children.Add(sizeText);
        row.Children.Add(dateText);

        var flyout = new MenuFlyout();
        flyout.Opening += (_, _) => PopulateRowContextFlyout(flyout, entry);

        var item = new ListViewItem
        {
            Content = row,
            Tag = entry,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(8, 3, 8, 3),
            MinHeight = 32,
            ContextFlyout = flyout
        };

        item.DoubleTapped += (_, e) =>
        {
            e.Handled = true;
            ActivateEntry(entry);
        };

        return item;
    }

    private void PopulateRowContextFlyout(MenuFlyout flyout, FileEntryItem entry)
    {
        flyout.Items.Clear();

        var isPartOfMultiSelect = _selectedItems.Count >= 2 &&
            _selectedItems.Any(s => string.Equals(s.FullPath, entry.FullPath, StringComparison.OrdinalIgnoreCase));

        if (isPartOfMultiSelect)
        {
            var selectedPaths = _selectedItems.Select(s => s.FullPath).ToList();
            var multiActions = _extension.GetDynamicMultiSelectActions(selectedPaths);

            if (multiActions.Count > 0)
            {
                foreach (var action in multiActions)
                {
                    var captured = action;
                    flyout.Items.Add(UiThemeHelper.CreateMenuItem(
                        captured.Title,
                        captured.IconGlyph ?? "\uE74C",
                        () => _ = _extension.ExecuteMultiSelectFileActionAsync(captured, selectedPaths)));
                }
                flyout.Items.Add(new MenuFlyoutSeparator());
            }

            flyout.Items.Add(UiThemeHelper.CreateMenuItem(
                $"Copy {_selectedItems.Count} Items (Ctrl+C)",
                "\uE8C8",
                CopySelectionToClipboard));

            flyout.Items.Add(UiThemeHelper.CreateMenuItem(
                $"Cut {_selectedItems.Count} Items (Ctrl+X)",
                "\uE8C6",
                CutSelectionToClipboard));

            flyout.Items.Add(UiThemeHelper.CreateMenuItem(
                $"Compress {_selectedItems.Count} Items to .zip",
                "\uF012",
                CompressSelection));

            flyout.Items.Add(new MenuFlyoutSeparator());

            flyout.Items.Add(UiThemeHelper.CreateMenuItem(
                $"Delete {_selectedItems.Count} Items (Del)",
                "\uE74D",
                () => _ = PromptDeleteSelectedAsync()));

            return;
        }

        // Single-item dynamic context menu
        if (entry.IsDirectory)
        {
            flyout.Items.Add(UiThemeHelper.CreateMenuItem(
                "Open Folder",
                "\uE8DA",
                () => NavigateTo(entry.FullPath)));

            flyout.Items.Add(UiThemeHelper.CreateMenuItem(
                "Open in Split Pane",
                "\uE8A0",
                () => _extension.OpenExplorerTabInSplit(entry.FullPath)));

            flyout.Items.Add(UiThemeHelper.CreateMenuItem(
                "New Folder Inside...",
                "\uE8F4",
                () => _ = PromptCreateFolderAsync(entry.FullPath)));
        }
        else
        {
            flyout.Items.Add(UiThemeHelper.CreateMenuItem(
                "Open in Default App",
                "\uE8E5",
                () => _extension.OpenInDefaultApp(entry.FullPath)));
        }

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
        }
        else
        {
            flyout.Items.Add(UiThemeHelper.CreateMenuItem(
                "Inspect Checksums (MD5 / SHA-256)",
                "\uE72E",
                () => _ = _extension.ShowHashInspectorAsync(this, entry.FullPath)));
        }

        flyout.Items.Add(UiThemeHelper.CreateMenuItem(
            "Copy (Ctrl+C)",
            "\uE8C8",
            () => _extension.SetFileClipboard(FileClipboardMode.Copy, [entry.FullPath])));

        flyout.Items.Add(UiThemeHelper.CreateMenuItem(
            "Cut (Ctrl+X)",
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
            () => CompressPaths([entry.FullPath], entry.IsDirectory ? entry.Name : Path.GetFileNameWithoutExtension(entry.Name))));

        if (!entry.IsDirectory && entry.Extension.Equals(".zip", StringComparison.OrdinalIgnoreCase))
        {
            flyout.Items.Add(UiThemeHelper.CreateMenuItem(
                "Extract Archive Here",
                "\uE8B7",
                () => ExtractArchivePath(entry.FullPath)));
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
            "Rename... (F2)",
            "\uE8AC",
            () => _ = PromptRenameAsync(entry)));

        flyout.Items.Add(UiThemeHelper.CreateMenuItem(
            "Delete (Del)",
            "\uE74D",
            () => _ = PromptDeleteAsync(entry)));
    }

    private void OnFileListSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _selectedItems = _fileListView.SelectedItems
            .OfType<ListViewItem>()
            .Select(i => i.Tag as FileEntryItem)
            .Where(entry => entry is not null)
            .Cast<FileEntryItem>()
            .ToList();

        _pendingHighlightLine = null;
        UpdateToolbarButtonStates();
        RefreshPreviewForCurrentSelection();
    }

    private void OnFileListKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var ctrlDown = InputKeyboardSource
            .GetKeyStateForCurrentThread(VirtualKey.Control)
            .HasFlag(CoreVirtualKeyStates.Down);

        if (ctrlDown)
        {
            switch (e.Key)
            {
                case VirtualKey.C when _selectedItems.Count > 0:
                    e.Handled = true;
                    CopySelectionToClipboard();
                    return;

                case VirtualKey.X when _selectedItems.Count > 0:
                    e.Handled = true;
                    CutSelectionToClipboard();
                    return;

                case VirtualKey.V when _extension.ClipboardState.HasItems:
                    e.Handled = true;
                    PasteIntoCurrentDirectory();
                    return;
            }
        }

        switch (e.Key)
        {
            case VirtualKey.Enter when _selectedItems.Count == 1:
                e.Handled = true;
                ActivateEntry(_selectedItems[0]);
                break;

            case VirtualKey.Back:
                e.Handled = true;
                GoUp();
                break;

            case VirtualKey.F2 when _selectedItems.Count == 1:
                e.Handled = true;
                _ = PromptRenameAsync(_selectedItems[0]);
                break;

            case VirtualKey.Delete when _selectedItems.Count > 0:
                e.Handled = true;
                _ = PromptDeleteSelectedAsync();
                break;

            case VirtualKey.F5:
                e.Handled = true;
                Refresh();
                break;
        }
    }

    private void ActivateEntry(FileEntryItem entry)
    {
        if (entry.IsDirectory)
        {
            NavigateTo(entry.FullPath);
        }
        else
        {
            _extension.OpenInDefaultApp(entry.FullPath);
        }
    }

    // ============================================================
    // PREVIEW, MULTI-SELECT & INLINE EDITOR PANE
    // ============================================================

    private void RefreshPreviewForCurrentSelection()
    {
        if (_selectedItems.Count == 0)
        {
            ShowPreviewForSingleItem(null);
        }
        else if (_selectedItems.Count == 1)
        {
            ShowPreviewForSingleItem(_selectedItems[0]);
        }
        else
        {
            ShowMultiSelectDetails(_selectedItems);
        }
    }

    private void ResetPreviewAndEditorChrome()
    {
        CancelPendingPreview();
        _previewedFile = null;
        _lastTextPreview = null;
        _isEditMode = false;
        _isDirty = false;
        _savedTextContent = string.Empty;
        _workingTextContent = string.Empty;
        _inlineEditorBox = null;

        _previewLabel.Visibility = Visibility.Visible;
        _previewModeBtn.Visibility = Visibility.Collapsed;
        _editModeBtn.Visibility = Visibility.Collapsed;
        _dirtyBadgeText.Visibility = Visibility.Collapsed;
        _saveEditBtn.Visibility = Visibility.Collapsed;
        _revertEditBtn.Visibility = Visibility.Collapsed;
        _copyPreviewContentBtn.Visibility = Visibility.Collapsed;

        _previewActionsPanel.Children.Clear();
        _metadataGrid.Children.Clear();
        _metadataGrid.RowDefinitions.Clear();
        _previewContentHost.Children.Clear();

        _extension.UpdateTabTitleForView(this, _currentDirectory, isDirty: false);
    }

    private void ShowMultiSelectDetails(IReadOnlyList<FileEntryItem> items)
    {
        ResetPreviewAndEditorChrome();

        var folderCount = items.Count(i => i.IsDirectory);
        var fileCount = items.Count - folderCount;
        var totalSize = items.Where(i => !i.IsDirectory).Sum(i => i.SizeBytes);
        var paths = items.Select(i => i.FullPath).ToList();

        _previewHeaderIcon.Glyph = "\uE762";
        _previewHeaderIcon.Foreground = UiThemeHelper.GetAccentBrush(this);
        _previewTitleText.Text = $"{items.Count} Items Selected";
        _previewSubtitleText.Text = $"{folderCount} folders · {fileCount} files · {FileEntryItem.FormatSize(totalSize)}";
        _previewPathText.Text = _currentDirectory;

        // Dynamic Multi-Select Cross-Extension Actions (e.g. "Compare in Diff Viewer")
        var multiActions = _extension.GetDynamicMultiSelectActions(paths);
        for (var i = 0; i < multiActions.Count; i++)
        {
            var captured = multiActions[i];
            var btn = UiThemeHelper.CreateActionButton(
                captured.IconGlyph ?? "\uE74C",
                captured.Title,
                accent: i == 0);
            btn.HorizontalAlignment = HorizontalAlignment.Stretch;
            btn.Click += async (_, _) => await _extension.ExecuteMultiSelectFileActionAsync(captured, paths);
            _previewActionsPanel.Children.Add(btn);
        }

        // Built-in bulk action bar
        var bulkRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };

        var copyBtn = UiThemeHelper.CreateActionButton("\uE8C8", "Copy");
        copyBtn.Click += (_, _) => CopySelectionToClipboard();

        var cutBtn = UiThemeHelper.CreateActionButton("\uE8C6", "Cut");
        cutBtn.Click += (_, _) => CutSelectionToClipboard();

        var zipBtn = UiThemeHelper.CreateActionButton("\uF012", "Zip Selection");
        zipBtn.Click += (_, _) => CompressSelection();

        var delBtn = UiThemeHelper.CreateActionButton("\uE74D", "Delete");
        delBtn.Click += async (_, _) => await PromptDeleteSelectedAsync();

        bulkRow.Children.Add(copyBtn);
        bulkRow.Children.Add(cutBtn);
        bulkRow.Children.Add(zipBtn);
        bulkRow.Children.Add(delBtn);

        _previewActionsPanel.Children.Add(new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = bulkRow
        });

        AddMetadataRow("Selected", $"{items.Count} items ({folderCount} folders, {fileCount} files)");
        AddMetadataRow("Total Size", $"{FileEntryItem.FormatSize(totalSize)} ({totalSize:N0} bytes)");

        _previewLabel.Text = "SELECTED ITEMS";
        _previewBadgeText.Text = multiActions.Count > 0
            ? $"{multiActions.Count} extension action(s) available"
            : "Tip: Select 2 files to compare in Diff Viewer";

        var listStack = new StackPanel { Spacing = 4 };
        foreach (var item in items.Take(40))
        {
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var icon = UiThemeHelper.CreateIcon(
                item.IconGlyph,
                13,
                UiThemeHelper.GetEntryIconBrush(this, item.IsDirectory, item.IsJsonFile, item.IsImageFile));
            SetColumn(icon, 0);
            row.Children.Add(icon);

            var name = new TextBlock
            {
                Text = item.Name,
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            SetColumn(name, 1);
            row.Children.Add(name);

            var sz = new TextBlock
            {
                Text = item.FormattedSize,
                FontSize = 11.5,
                Foreground = UiThemeHelper.GetSecondaryTextBrush(this)
            };
            SetColumn(sz, 2);
            row.Children.Add(sz);

            listStack.Children.Add(row);
        }

        if (items.Count > 40)
        {
            listStack.Children.Add(new TextBlock
            {
                Text = $"... and {items.Count - 40} more items",
                FontSize = 11.5,
                Foreground = UiThemeHelper.GetSecondaryTextBrush(this)
            });
        }

        _previewContentHost.Children.Add(new Border
        {
            Background = UiThemeHelper.GetCardBackground(this),
            BorderBrush = UiThemeHelper.GetBorderBrush(this),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10),
            Child = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = listStack
            }
        });
    }

    private void ShowPreviewForSingleItem(FileEntryItem? item)
    {
        ResetPreviewAndEditorChrome();
        _previewLabel.Text = "PREVIEW";

        if (item is null)
        {
            RenderCurrentFolderDetails();
            return;
        }

        _previewedFile = item;
        _previewHeaderIcon.Glyph = item.IconGlyph;
        _previewHeaderIcon.Foreground = UiThemeHelper.GetEntryIconBrush(this, item.IsDirectory, item.IsJsonFile, item.IsImageFile);
        _previewTitleText.Text = item.Name;
        _previewSubtitleText.Text = item.TypeDescription;
        _previewPathText.Text = item.FullPath;

        // Dynamic Cross-Extension Actions from IFileActionRegistry (e.g. JSON Schema, API Studio, Terminal, DevTools)
        var dynamicActions = _extension.GetDynamicFileActions(item.FullPath, item.IsDirectory);
        if (dynamicActions.Count > 0)
        {
            // Highlight highest-priority specific extension action as primary Accent CTA
            var primaryAction = dynamicActions[0];
            var isSpecificMatch = primaryAction.Extensions.Any(e =>
                !string.Equals(e, "*", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(e, "any", StringComparison.OrdinalIgnoreCase));

            if (isSpecificMatch)
            {
                var primaryBtn = UiThemeHelper.CreateActionButton(
                    primaryAction.IconGlyph ?? "\uE74C",
                    primaryAction.Title,
                    accent: true);
                primaryBtn.HorizontalAlignment = HorizontalAlignment.Stretch;
                primaryBtn.Click += async (_, _) => await _extension.ExecuteFileActionAsync(primaryAction, item.FullPath);
                _previewActionsPanel.Children.Add(primaryBtn);
            }

            var remainingDynamic = isSpecificMatch ? dynamicActions.Skip(1).ToList() : dynamicActions.ToList();
            if (remainingDynamic.Count > 0)
            {
                var dynamicGrid = new Grid
                {
                    ColumnSpacing = 6,
                    RowSpacing = 6
                };

                var cols = remainingDynamic.Count == 1 ? 1 : 2;
                for (var c = 0; c < cols; c++)
                {
                    dynamicGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                }

                for (var idx = 0; idx < remainingDynamic.Count; idx++)
                {
                    var rowIdx = idx / cols;
                    var colIdx = idx % cols;
                    if (colIdx == 0)
                    {
                        dynamicGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    }

                    var captured = remainingDynamic[idx];
                    var btnGrid = new Grid { ColumnSpacing = 6 };
                    btnGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    btnGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                    var btnIcon = UiThemeHelper.CreateIcon(captured.IconGlyph ?? "\uE74C", 13);
                    btnIcon.VerticalAlignment = VerticalAlignment.Center;
                    SetColumn(btnIcon, 0);
                    btnGrid.Children.Add(btnIcon);

                    var btnLabel = new TextBlock
                    {
                        Text = captured.Title,
                        FontSize = 12,
                        VerticalAlignment = VerticalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    };
                    SetColumn(btnLabel, 1);
                    btnGrid.Children.Add(btnLabel);

                    var btn = new Button
                    {
                        Content = btnGrid,
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        HorizontalContentAlignment = HorizontalAlignment.Stretch,
                        Padding = new Thickness(8, 4, 8, 4)
                    };
                    ToolTipService.SetToolTip(btn, captured.Title);
                    btn.Click += async (_, _) => await _extension.ExecuteFileActionAsync(captured, item.FullPath);

                    SetRow(btn, rowIdx);
                    SetColumn(btn, colIdx);
                    dynamicGrid.Children.Add(btn);
                }

                _previewActionsPanel.Children.Add(dynamicGrid);
            }
        }

        if (!item.IsDirectory && item.Extension.Equals(".zip", StringComparison.OrdinalIgnoreCase))
        {
            var extractBtn = UiThemeHelper.CreateActionButton("\uE8B7", "Extract Archive Here", accent: true);
            extractBtn.HorizontalAlignment = HorizontalAlignment.Stretch;
            extractBtn.Click += (_, _) => ExtractArchivePath(item.FullPath);
            _previewActionsPanel.Children.Add(extractBtn);
        }

        // Standard Actions Row — compact labels + full tooltips so all 4 buttons fit cleanly without clipping
        var actionsRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6
        };

        var openBtn = UiThemeHelper.CreateActionButton(
            item.IsDirectory ? "\uE8DA" : "\uE8E5",
            "Open");
        openBtn.Padding = new Thickness(8, 4, 8, 4);
        ToolTipService.SetToolTip(openBtn, item.IsDirectory ? "Open Folder" : "Open in Default App");
        openBtn.Click += (_, _) => ActivateEntry(item);
        actionsRow.Children.Add(openBtn);

        if (item.IsDirectory)
        {
            var splitBtn = UiThemeHelper.CreateActionButton("\uE8A0", "Split");
            splitBtn.Padding = new Thickness(8, 4, 8, 4);
            ToolTipService.SetToolTip(splitBtn, "Open Folder in Split Pane");
            splitBtn.Click += (_, _) => _extension.OpenExplorerTabInSplit(item.FullPath);
            actionsRow.Children.Add(splitBtn);
        }
        else
        {
            var hashBtn = UiThemeHelper.CreateActionButton("\uE72E", "Hashes");
            hashBtn.Padding = new Thickness(8, 4, 8, 4);
            ToolTipService.SetToolTip(hashBtn, "Inspect File Checksums (MD5 / SHA-1 / SHA-256 / SHA-512)");
            hashBtn.Click += async (_, _) => await _extension.ShowHashInspectorAsync(this, item.FullPath);
            actionsRow.Children.Add(hashBtn);
        }

        var copyPathBtn = UiThemeHelper.CreateActionButton("\uE8C8", "Copy Path");
        copyPathBtn.Padding = new Thickness(8, 4, 8, 4);
        ToolTipService.SetToolTip(copyPathBtn, "Copy Full Path to Clipboard");
        copyPathBtn.Click += (_, _) => _extension.CopyPathToClipboard(item.FullPath);
        actionsRow.Children.Add(copyPathBtn);

        var revealBtn = UiThemeHelper.CreateActionButton("\uEC50", "Reveal");
        revealBtn.Padding = new Thickness(8, 4, 8, 4);
        ToolTipService.SetToolTip(revealBtn, "Reveal in Windows Explorer");
        revealBtn.Click += (_, _) => _extension.RevealInExplorer(item.FullPath);
        actionsRow.Children.Add(revealBtn);

        _previewActionsPanel.Children.Add(new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = actionsRow
        });

        // Metadata Grid
        AddMetadataRow("Type", item.TypeDescription);
        if (!item.IsDirectory)
        {
            AddMetadataRow("Size", $"{item.FormattedSize} ({item.SizeBytes:N0} bytes)");
            AddMetadataRow("Extension", string.IsNullOrEmpty(item.Extension) ? "(none)" : item.Extension);
        }
        if (item.LastModified != DateTime.MinValue)
        {
            AddMetadataRow("Modified", item.LastModified.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
        }

        // Content Preview
        if (item.IsDirectory)
        {
            RenderDirectoryPreview(item);
        }
        else if (item.IsImageFile)
        {
            _ = LoadImagePreviewAsync(item);
        }
        else
        {
            var targetLine = _pendingHighlightLine;
            _pendingHighlightLine = null;
            _ = LoadTextPreviewAsync(item, targetLine);
        }
    }

    private void RenderCurrentFolderDetails()
    {
        var folderName = Path.GetFileName(_currentDirectory.TrimEnd('\\'));
        if (string.IsNullOrWhiteSpace(folderName))
        {
            folderName = _currentDirectory;
        }

        _previewHeaderIcon.Glyph = "\uE8B7";
        _previewHeaderIcon.Foreground = UiThemeHelper.GetFolderIconBrush(this);
        _previewTitleText.Text = folderName;
        _previewSubtitleText.Text = "Current Folder";
        _previewPathText.Text = _currentDirectory;

        // Dynamic folder actions (e.g. "Open in Terminal")
        var dynamicFolderActions = _extension.GetDynamicFileActions(_currentDirectory, isDirectory: true);

        var actionsRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6
        };

        foreach (var act in dynamicFolderActions)
        {
            var captured = act;
            var btn = UiThemeHelper.CreateActionButton(captured.IconGlyph ?? "\uE756", captured.Title, accent: true);
            btn.Click += async (_, _) => await _extension.ExecuteFileActionAsync(captured, _currentDirectory);
            actionsRow.Children.Add(btn);
        }

        var splitBtn = UiThemeHelper.CreateActionButton("\uE8A0", "Split");
        splitBtn.Click += (_, _) => _extension.OpenExplorerTabInSplit(_currentDirectory);
        actionsRow.Children.Add(splitBtn);

        var copyPathBtn = UiThemeHelper.CreateActionButton("\uE8C8", "Copy Path");
        copyPathBtn.Click += (_, _) => _extension.CopyPathToClipboard(_currentDirectory);
        actionsRow.Children.Add(copyPathBtn);

        var revealBtn = UiThemeHelper.CreateActionButton("\uEC50", "Reveal");
        revealBtn.Click += (_, _) => _extension.RevealInExplorer(_currentDirectory);
        actionsRow.Children.Add(revealBtn);

        _previewActionsPanel.Children.Add(new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = actionsRow
        });

        var folderCount = _allEntries.Count(e => e.IsDirectory);
        var fileCount = _allEntries.Count - folderCount;
        var totalFileBytes = _allEntries.Where(e => !e.IsDirectory).Sum(e => e.SizeBytes);

        AddMetadataRow("Folders", folderCount.ToString(CultureInfo.InvariantCulture));
        AddMetadataRow("Files", fileCount.ToString(CultureInfo.InvariantCulture));
        AddMetadataRow("Files Size", FileEntryItem.FormatSize(totalFileBytes));

        _previewBadgeText.Text = "Select an item to preview or edit";
        _previewContentHost.Children.Add(CreatePreviewPlaceholder(
            "\uE8A5",
            "Select a file to inspect metadata, preview with line numbers, or edit inline.\nCtrl+Click multiple files to compare in Diff Viewer or zip them together."));
    }

    private void RenderDirectoryPreview(FileEntryItem folder)
    {
        var listing = _fs.ListDirectory(folder.FullPath);
        if (listing.HasError)
        {
            _previewBadgeText.Text = listing.AccessDenied ? "Access denied" : "Unavailable";
            _previewContentHost.Children.Add(CreatePreviewPlaceholder(
                "\uE72E",
                listing.AccessDenied ? "Access denied to this folder." : listing.ErrorMessage ?? "Cannot list folder."));
            return;
        }

        _previewBadgeText.Text = $"{listing.FolderCount} folders · {listing.FileCount} files";

        if (listing.Entries.Count == 0)
        {
            _previewContentHost.Children.Add(CreatePreviewPlaceholder("\uE8B7", "Folder is empty."));
            return;
        }

        var stack = new StackPanel { Spacing = 4 };
        var cap = Math.Min(listing.Entries.Count, 30);
        for (var i = 0; i < cap; i++)
        {
            var child = listing.Entries[i];
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(UiThemeHelper.CreateIcon(
                child.IconGlyph,
                13,
                UiThemeHelper.GetEntryIconBrush(this, child.IsDirectory, child.IsJsonFile, child.IsImageFile)));
            row.Children.Add(new TextBlock
            {
                Text = child.Name,
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            stack.Children.Add(row);
        }

        if (listing.Entries.Count > cap)
        {
            stack.Children.Add(new TextBlock
            {
                Text = $"... and {listing.Entries.Count - cap} more items",
                FontSize = 11.5,
                Margin = new Thickness(0, 4, 0, 0),
                Foreground = UiThemeHelper.GetSecondaryTextBrush(this)
            });
        }

        _previewContentHost.Children.Add(new Border
        {
            Background = UiThemeHelper.GetCardBackground(this),
            BorderBrush = UiThemeHelper.GetBorderBrush(this),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10),
            Child = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = stack
            }
        });
    }

    private async Task LoadImagePreviewAsync(FileEntryItem item)
    {
        var cts = StartNewPreviewCts();
        var token = cts.Token;

        _previewBadgeText.Text = "Loading image...";
        _previewContentHost.Children.Add(new ProgressRing
        {
            IsActive = true,
            Width = 28,
            Height = 28,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        });

        try
        {
            if (item.SizeBytes > MaxImagePreviewBytes)
            {
                if (!token.IsCancellationRequested)
                {
                    _previewContentHost.Children.Clear();
                    _previewBadgeText.Text = "Image too large";
                    _previewContentHost.Children.Add(CreatePreviewPlaceholder(
                        "\uEB9F",
                        $"Image is {item.FormattedSize} (exceeds 25 MB preview limit). Use \"Open in Default App\" to view."));
                }
                return;
            }

            var bytes = await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                using var fs = new FileStream(item.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var ms = new MemoryStream((int)Math.Min(fs.Length, MaxImagePreviewBytes));
                fs.CopyTo(ms);
                return ms.ToArray();
            }, token);

            if (token.IsCancellationRequested)
            {
                return;
            }

            using var memoryStream = new MemoryStream(bytes);
            using var randomAccessStream = memoryStream.AsRandomAccessStream();

            var bitmap = new BitmapImage { DecodePixelWidth = 960 };
            var image = new Image
            {
                Source = bitmap,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            bitmap.ImageOpened += (_, _) =>
            {
                if (!token.IsCancellationRequested)
                {
                    _previewBadgeText.Text = $"{item.Extension.TrimStart('.').ToUpperInvariant()} · {bitmap.PixelWidth} × {bitmap.PixelHeight} px";
                }
            };

            bitmap.ImageFailed += (_, _) =>
            {
                if (!token.IsCancellationRequested)
                {
                    _previewBadgeText.Text = "Preview failed";
                    _previewContentHost.Children.Clear();
                    _previewContentHost.Children.Add(CreatePreviewPlaceholder("\uEB9F", "Unable to decode image preview."));
                }
            };

            await bitmap.SetSourceAsync(randomAccessStream);

            if (token.IsCancellationRequested)
            {
                return;
            }

            _previewContentHost.Children.Clear();
            _previewContentHost.Children.Add(new Border
            {
                Background = UiThemeHelper.GetCardBackground(this),
                BorderBrush = UiThemeHelper.GetBorderBrush(this),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10),
                Child = new ScrollViewer
                {
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    Content = image
                }
            });
        }
        catch (OperationCanceledException)
        {
            // Selection changed; ignore.
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
            {
                _previewBadgeText.Text = "Preview error";
                _previewContentHost.Children.Clear();
                _previewContentHost.Children.Add(CreatePreviewPlaceholder("\uEB9F", $"Unable to load image: {ex.Message}"));
            }
        }
    }

    private async Task LoadTextPreviewAsync(FileEntryItem item, int? highlightLine)
    {
        var cts = StartNewPreviewCts();
        var token = cts.Token;

        _previewBadgeText.Text = "Reading...";
        _previewContentHost.Children.Add(new ProgressRing
        {
            IsActive = true,
            Width = 28,
            Height = 28,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        });

        try
        {
            var result = await _fs.ReadTextPreviewAsync(item.FullPath, FileSystemService.DefaultPreviewMaxBytes, token);
            if (token.IsCancellationRequested)
            {
                return;
            }

            _previewContentHost.Children.Clear();

            if (!result.Success)
            {
                _previewBadgeText.Text = "Unavailable";
                _previewContentHost.Children.Add(CreatePreviewPlaceholder(
                    "\uE7BA",
                    result.ErrorMessage ?? "Unable to preview this file."));
                return;
            }

            if (result.IsBinary)
            {
                _previewBadgeText.Text = $"Binary · {FileEntryItem.FormatSize(result.TotalBytes)}";
                _previewContentHost.Children.Add(CreatePreviewPlaceholder(
                    "\uE74C",
                    $"Binary file ({FileEntryItem.FormatSize(result.TotalBytes)}).\nText preview is not available. Use \"Open in Default App\" or \"Checksums\" to inspect it."));
                return;
            }

            _lastTextPreview = result;
            _savedTextContent = result.Content;
            _workingTextContent = result.Content;
            _isDirty = false;

            _previewLabel.Visibility = Visibility.Collapsed;
            _previewModeBtn.Visibility = Visibility.Visible;
            _editModeBtn.Visibility = Visibility.Visible;
            _editModeBtn.IsEnabled = !result.IsTruncated;
            ToolTipService.SetToolTip(
                _editModeBtn,
                result.IsTruncated
                    ? "Files larger than 256 KB cannot be edited inline"
                    : "Switch to Inline Quick Editor (Ctrl+S to save)");

            _copyPreviewContentBtn.Visibility = Visibility.Visible;

            RenderTextPreviewOrEditor(editMode: false, highlightLine: highlightLine);
        }
        catch (OperationCanceledException)
        {
            // Selection changed; ignore.
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
            {
                _previewBadgeText.Text = "Error";
                _previewContentHost.Children.Clear();
                _previewContentHost.Children.Add(CreatePreviewPlaceholder("\uE7BA", ex.Message));
            }
        }
    }

    private void SwitchTextViewMode(bool editMode)
    {
        if (_lastTextPreview is null || _isEditMode == editMode)
        {
            return;
        }

        if (editMode && _lastTextPreview.IsTruncated)
        {
            _context.Workbench.ShowNotification(
                "Inline Edit Disabled",
                "Files larger than 256 KB cannot be edited inline.",
                NotificationLevel.Warning);
            return;
        }

        RenderTextPreviewOrEditor(editMode, highlightLine: null);
    }

    private void RenderTextPreviewOrEditor(bool editMode, int? highlightLine)
    {
        if (_lastTextPreview is null)
        {
            return;
        }

        _isEditMode = editMode;
        _previewContentHost.Children.Clear();

        if (editMode)
        {
            UiThemeHelper.ClearButtonStyle(_previewModeBtn);
            UiThemeHelper.ApplyAccentButtonStyle(_editModeBtn);
            _saveEditBtn.Visibility = Visibility.Visible;
            _revertEditBtn.Visibility = Visibility.Visible;
        }
        else
        {
            UiThemeHelper.ApplyAccentButtonStyle(_previewModeBtn);
            UiThemeHelper.ClearButtonStyle(_editModeBtn);
            _saveEditBtn.Visibility = _isDirty ? Visibility.Visible : Visibility.Collapsed;
            _revertEditBtn.Visibility = _isDirty ? Visibility.Visible : Visibility.Collapsed;
            _dirtyBadgeText.Visibility = _isDirty ? Visibility.Visible : Visibility.Collapsed;
        }

        var currentText = _workingTextContent;
        UpdateTextStatsBadge(currentText, _lastTextPreview.IsTruncated, _lastTextPreview.BytesRead, _lastTextPreview.TotalBytes, highlightLine);

        var previewGrid = new Grid
        {
            RowSpacing = 6,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        previewGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        previewGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        if (_lastTextPreview.IsTruncated)
        {
            var truncNotice = new Border
            {
                Background = UiThemeHelper.GetSubtleBackground(this),
                BorderBrush = UiThemeHelper.GetBorderBrush(this),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8, 4, 8, 4),
                Child = new TextBlock
                {
                    Text = $"Showing first {FileEntryItem.FormatSize(_lastTextPreview.BytesRead)} of {FileEntryItem.FormatSize(_lastTextPreview.TotalBytes)}.",
                    FontSize = 11,
                    Foreground = UiThemeHelper.GetSecondaryTextBrush(this)
                }
            };
            SetRow(truncNotice, 0);
            previewGrid.Children.Add(truncNotice);
        }

        if (editMode)
        {
            // IMPORTANT: Set AcceptsReturn = true BEFORE assigning Text so WinUI 3 TextBox
            // preserves all newlines cleanly.
            var editor = new TextBox
            {
                AcceptsReturn = true,
                IsReadOnly = false,
                IsSpellCheckEnabled = false,
                TextWrapping = TextWrapping.NoWrap,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                MinHeight = 160,
                FontFamily = UiThemeHelper.MonospaceFont,
                FontSize = 12,
                Background = UiThemeHelper.GetCardBackground(this),
                BorderBrush = UiThemeHelper.GetBorderBrush(this),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 8, 10, 8)
            };
            ScrollViewer.SetHorizontalScrollBarVisibility(editor, ScrollBarVisibility.Auto);
            ScrollViewer.SetVerticalScrollBarVisibility(editor, ScrollBarVisibility.Auto);
            editor.Text = currentText;

            editor.TextChanged += (_, _) =>
            {
                var updated = editor.Text ?? string.Empty;
                _workingTextContent = updated;
                var normalizedOriginal = _savedTextContent.Replace("\r\n", "\n").Replace('\r', '\n');
                var normalizedUpdated = updated.Replace("\r\n", "\n").Replace('\r', '\n');
                _isDirty = !string.Equals(normalizedOriginal, normalizedUpdated, StringComparison.Ordinal);

                _dirtyBadgeText.Visibility = _isDirty ? Visibility.Visible : Visibility.Collapsed;
                _saveEditBtn.IsEnabled = _isDirty;
                _revertEditBtn.IsEnabled = _isDirty;
                UpdateTextStatsBadge(updated, isTruncated: false, updated.Length, updated.Length, highlightLine: null);
                _extension.UpdateTabTitleForView(this, _currentDirectory, _isDirty);
            };

            editor.KeyDown += async (_, e) =>
            {
                var ctrlDown = InputKeyboardSource
                    .GetKeyStateForCurrentThread(VirtualKey.Control)
                    .HasFlag(CoreVirtualKeyStates.Down);

                if (ctrlDown && e.Key == VirtualKey.S)
                {
                    e.Handled = true;
                    await SaveInlineEditAsync();
                }
            };

            _inlineEditorBox = editor;
            _saveEditBtn.IsEnabled = _isDirty;
            _revertEditBtn.IsEnabled = _isDirty;
            _dirtyBadgeText.Visibility = _isDirty ? Visibility.Visible : Visibility.Collapsed;

            SetRow(editor, 1);
            previewGrid.Children.Add(editor);
        }
        else
        {
            _inlineEditorBox = null;
            var numberedPreview = BuildNumberedPreviewControl(currentText, highlightLine);
            SetRow(numberedPreview, 1);
            previewGrid.Children.Add(numberedPreview);
        }

        _previewContentHost.Children.Add(previewGrid);
    }

    private Border BuildNumberedPreviewControl(string rawContent, int? highlightLine)
    {
        var displayContent = string.IsNullOrEmpty(rawContent)
            ? "(Empty file)"
            : rawContent.Replace("\r\n", "\n").Replace('\r', '\n');

        var lineCount = string.IsNullOrEmpty(rawContent)
            ? 1
            : displayContent.Count(c => c == '\n') + 1;

        var gutterBuilder = new StringBuilder(lineCount * 5);
        for (var i = 1; i <= lineCount; i++)
        {
            if (i > 1)
            {
                gutterBuilder.Append('\n');
            }

            if (highlightLine.HasValue && highlightLine.Value == i)
            {
                gutterBuilder.Append("▸ ");
            }

            gutterBuilder.Append(i);
        }

        var codeLayout = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Top
        };
        codeLayout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        codeLayout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        codeLayout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var gutterText = new TextBlock
        {
            Text = gutterBuilder.ToString(),
            FontFamily = UiThemeHelper.MonospaceFont,
            FontSize = 12,
            LineHeight = CodeLineHeight,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            TextAlignment = TextAlignment.Right,
            Foreground = UiThemeHelper.GetSecondaryTextBrush(this),
            IsHitTestVisible = false
        };

        var gutterBorder = new Border
        {
            Background = UiThemeHelper.GetSubtleBackground(this),
            Padding = new Thickness(8, 8, 8, 8),
            MinWidth = 38,
            Child = gutterText
        };
        SetColumn(gutterBorder, 0);
        codeLayout.Children.Add(gutterBorder);

        var gutterDivider = new Border
        {
            Width = 1,
            Background = UiThemeHelper.GetDividerBrush(this)
        };
        SetColumn(gutterDivider, 1);
        codeLayout.Children.Add(gutterDivider);

        var contentText = new TextBlock
        {
            Text = displayContent,
            FontFamily = UiThemeHelper.MonospaceFont,
            FontSize = 12,
            LineHeight = CodeLineHeight,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            TextWrapping = TextWrapping.NoWrap,
            IsTextSelectionEnabled = true,
            Margin = new Thickness(10, 8, 12, 8)
        };

        var horizontalScroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollMode = ScrollMode.Disabled,
            Content = contentText
        };
        SetColumn(horizontalScroll, 2);
        codeLayout.Children.Add(horizontalScroll);

        var verticalScroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollMode = ScrollMode.Auto,
            Content = codeLayout
        };

        if (highlightLine is > 1)
        {
            var targetOffset = Math.Max(0, (highlightLine.Value - 3) * CodeLineHeight);
            verticalScroll.Loaded += (_, _) => verticalScroll.ChangeView(null, targetOffset, null, disableAnimation: true);
        }

        return new Border
        {
            Background = UiThemeHelper.GetCardBackground(this),
            BorderBrush = UiThemeHelper.GetBorderBrush(this),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Child = verticalScroll
        };
    }

    private void UpdateTextStatsBadge(string content, bool isTruncated, int bytesRead, long totalBytes, int? highlightLine)
    {
        var lineCount = string.IsNullOrEmpty(content)
            ? 0
            : content.Replace("\r\n", "\n").Count(c => c == '\n') + 1;

        var lineJumpSuffix = highlightLine is > 0 ? $" · Line {highlightLine.Value}" : string.Empty;

        _previewBadgeText.Text = isTruncated
            ? $"Truncated {FileEntryItem.FormatSize(bytesRead)} / {FileEntryItem.FormatSize(totalBytes)} ({lineCount:N0} lines){lineJumpSuffix}"
            : $"{lineCount:N0} lines · {content.Length:N0} chars{lineJumpSuffix}";
    }

    private async Task SaveInlineEditAsync()
    {
        if (_previewedFile is null || !_isDirty)
        {
            return;
        }

        try
        {
            // WinUI 3 TextBox normalizes line endings to '\r' internally; normalize to Windows CRLF cleanly.
            var rawDraft = _isEditMode && _inlineEditorBox is not null
                ? (_inlineEditorBox.Text ?? string.Empty)
                : _workingTextContent;

            var textToSave = rawDraft
                .Replace("\r\n", "\n")
                .Replace('\r', '\n')
                .Replace("\n", Environment.NewLine);

            var updatedEntry = await _extension.Operations.SaveTextFileAsync(_previewedFile.FullPath, textToSave);
            _savedTextContent = textToSave;
            _workingTextContent = textToSave;
            _isDirty = false;
            _lastTextPreview = new TextPreviewResult(
                Success: true,
                IsBinary: false,
                IsTruncated: false,
                Content: textToSave,
                TotalBytes: updatedEntry.SizeBytes,
                BytesRead: (int)Math.Min(updatedEntry.SizeBytes, int.MaxValue));

            _dirtyBadgeText.Visibility = Visibility.Collapsed;
            _saveEditBtn.IsEnabled = false;
            _revertEditBtn.IsEnabled = false;
            if (!_isEditMode)
            {
                _saveEditBtn.Visibility = Visibility.Collapsed;
                _revertEditBtn.Visibility = Visibility.Collapsed;
            }
            _extension.UpdateTabTitleForView(this, _currentDirectory, isDirty: false);

            _context.Workbench.ShowNotification(
                "File Saved",
                $"{updatedEntry.Name} ({updatedEntry.FormattedSize})",
                NotificationLevel.Success);

            // Refresh directory listing sizes in background without losing edit mode.
            _allEntries = _fs.ListDirectory(_currentDirectory, _sortField, _sortAscending, _showHidden).Entries;
            _extension.RefreshSidebarOnly();
        }
        catch (Exception ex)
        {
            _context.Logger.Error("FileExplorer", $"Failed to save inline edits to '{_previewedFile.FullPath}'.", ex);
            _context.Workbench.ShowNotification("Save Failed", ex.Message, NotificationLevel.Error);
        }
    }

    private void RevertInlineEdit()
    {
        _workingTextContent = _savedTextContent;
        _isDirty = false;

        if (_inlineEditorBox is not null)
        {
            _inlineEditorBox.Text = _savedTextContent;
        }
        else if (!_isEditMode && _lastTextPreview is not null)
        {
            RenderTextPreviewOrEditor(editMode: false, highlightLine: null);
        }

        _dirtyBadgeText.Visibility = Visibility.Collapsed;
        _saveEditBtn.IsEnabled = false;
        _revertEditBtn.IsEnabled = false;
        _extension.UpdateTabTitleForView(this, _currentDirectory, isDirty: false);
    }

    private Border CreatePreviewPlaceholder(string glyph, string message)
    {
        return new Border
        {
            Background = UiThemeHelper.GetCardBackground(this),
            BorderBrush = UiThemeHelper.GetBorderBrush(this),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(16),
            Child = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Spacing = 8,
                Children =
                {
                    UiThemeHelper.CreateIcon(glyph, 26, UiThemeHelper.GetSecondaryTextBrush(this)),
                    new TextBlock
                    {
                        Text = message,
                        TextWrapping = TextWrapping.Wrap,
                        TextAlignment = TextAlignment.Center,
                        FontSize = 12,
                        Foreground = UiThemeHelper.GetSecondaryTextBrush(this)
                    }
                }
            }
        };
    }

    private void AddMetadataRow(string label, string value)
    {
        var rowIndex = _metadataGrid.RowDefinitions.Count;
        _metadataGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var keyText = new TextBlock
        {
            Text = label,
            FontSize = 12,
            Foreground = UiThemeHelper.GetSecondaryTextBrush(this)
        };
        var valText = new TextBlock
        {
            Text = value,
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            IsTextSelectionEnabled = true
        };

        SetRow(keyText, rowIndex);
        SetColumn(keyText, 0);
        SetRow(valText, rowIndex);
        SetColumn(valText, 1);

        _metadataGrid.Children.Add(keyText);
        _metadataGrid.Children.Add(valText);
    }

    // ============================================================
    // FILE OPERATIONS (COPY / CUT / PASTE / ZIP / UNZIP / CRUD)
    // ============================================================

    private void CopySelectionToClipboard()
    {
        if (_selectedItems.Count == 0)
        {
            return;
        }

        _extension.SetFileClipboard(FileClipboardMode.Copy, _selectedItems.Select(i => i.FullPath));
    }

    private void CutSelectionToClipboard()
    {
        if (_selectedItems.Count == 0)
        {
            return;
        }

        _extension.SetFileClipboard(FileClipboardMode.Cut, _selectedItems.Select(i => i.FullPath));
    }

    private void PasteIntoCurrentDirectory()
    {
        if (string.IsNullOrWhiteSpace(_currentDirectory) || !_extension.ClipboardState.HasItems)
        {
            return;
        }

        var created = _extension.PasteClipboardInto(_currentDirectory);
        if (created.Count > 0)
        {
            LoadDirectoryEntries(created[0].FullPath);
        }
    }

    private void CompressSelection()
    {
        if (_selectedItems.Count == 0)
        {
            return;
        }

        var defaultStem = _selectedItems.Count == 1
            ? (_selectedItems[0].IsDirectory ? _selectedItems[0].Name : Path.GetFileNameWithoutExtension(_selectedItems[0].Name))
            : $"{Path.GetFileName(_currentDirectory.TrimEnd('\\'))}_selection";

        if (string.IsNullOrWhiteSpace(defaultStem))
        {
            defaultStem = "archive";
        }

        CompressPaths(_selectedItems.Select(i => i.FullPath), defaultStem);
    }

    private void CompressPaths(IEnumerable<string> paths, string zipStem)
    {
        try
        {
            var zipPath = Path.Combine(_currentDirectory, $"{zipStem}.zip");
            var res = _extension.Operations.CreateZipArchive(paths, zipPath);
            _context.Workbench.ShowNotification(
                "Archive Created",
                $"{Path.GetFileName(res.ArchivePath)} ({res.EntryCount} entries, {FileEntryItem.FormatSize(res.OutputSizeBytes)})",
                NotificationLevel.Success);
            LoadDirectoryEntries(res.ArchivePath);
            _extension.RefreshSidebarOnly();
        }
        catch (Exception ex)
        {
            _context.Logger.Error("FileExplorer", "Failed to create zip archive.", ex);
            _context.Workbench.ShowNotification("Compress Failed", ex.Message, NotificationLevel.Error);
        }
    }

    private void ExtractSelectedArchive()
    {
        var zip = _selectedItems.FirstOrDefault(i => !i.IsDirectory && i.Extension.Equals(".zip", StringComparison.OrdinalIgnoreCase));
        if (zip is not null)
        {
            ExtractArchivePath(zip.FullPath);
        }
    }

    private void ExtractArchivePath(string zipPath)
    {
        try
        {
            var parent = Path.GetDirectoryName(zipPath) ?? _currentDirectory;
            var destDir = Path.Combine(parent, Path.GetFileNameWithoutExtension(zipPath));
            var res = _extension.Operations.ExtractZipArchive(zipPath, destDir, overwrite: true);
            _context.Workbench.ShowNotification(
                "Archive Extracted",
                $"Extracted {res.EntryCount} file(s) to {Path.GetFileName(res.DestinationPath)}",
                NotificationLevel.Success);
            LoadDirectoryEntries(res.DestinationPath);
            _extension.RefreshSidebarOnly();
        }
        catch (Exception ex)
        {
            _context.Logger.Error("FileExplorer", $"Failed to extract '{zipPath}'.", ex);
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
            $"Create a new folder in:\n{parentDirectory}",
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
            LoadDirectoryEntries(created.FullPath);
            _extension.RefreshSidebarOnly();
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
            $"Create a new text file in:\n{parentDirectory}",
            "untitled.txt",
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
            LoadDirectoryEntries(created.FullPath);
            _extension.RefreshSidebarOnly();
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
            LoadDirectoryEntries(renamed.FullPath);
            _extension.RefreshSidebarOnly();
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
            _selectedItems.Clear();
            LoadDirectoryEntries();
            _extension.RefreshSidebarOnly();
        }
        catch (Exception ex)
        {
            _context.Logger.Error("FileExplorer", $"Failed to delete '{entry.FullPath}'.", ex);
            _context.Workbench.ShowNotification("Delete Failed", ex.Message, NotificationLevel.Error);
        }
    }

    private async Task PromptDeleteSelectedAsync()
    {
        if (_selectedItems.Count == 0)
        {
            return;
        }

        if (_selectedItems.Count == 1)
        {
            await PromptDeleteAsync(_selectedItems[0]);
            return;
        }

        var snapshot = _selectedItems.ToList();
        var confirmed = await FileExplorerDialogs.ConfirmBulkDeleteAsync(this, snapshot);
        if (!confirmed)
        {
            return;
        }

        var deleted = 0;
        var errors = new List<string>();

        foreach (var item in snapshot)
        {
            try
            {
                _fs.Delete(item.FullPath, recursive: true);
                deleted++;
            }
            catch (Exception ex)
            {
                errors.Add($"{item.Name}: {ex.Message}");
            }
        }

        if (deleted > 0)
        {
            _context.Workbench.ShowNotification("Deleted", $"Deleted {deleted} item(s).", NotificationLevel.Success);
        }

        if (errors.Count > 0)
        {
            _context.Workbench.ShowNotification("Some Deletions Failed", string.Join("\n", errors.Take(3)), NotificationLevel.Warning);
        }

        _selectedItems.Clear();
        LoadDirectoryEntries();
        _extension.RefreshSidebarOnly();
    }

    // ============================================================
    // NAVIGATION, BREADCRUMBS & SORTING HELPERS
    // ============================================================

    private void RebuildBreadcrumbs()
    {
        _breadcrumbPanel.Children.Clear();
        var segments = _fs.BuildBreadcrumbs(_currentDirectory);

        for (var i = 0; i < segments.Count; i++)
        {
            var seg = segments[i];
            if (i > 0)
            {
                var sep = UiThemeHelper.CreateIcon("\uE76C", 9, UiThemeHelper.GetSecondaryTextBrush(this));
                sep.VerticalAlignment = VerticalAlignment.Center;
                sep.Margin = new Thickness(1, 0, 1, 0);
                _breadcrumbPanel.Children.Add(sep);
            }

            var isLast = i == segments.Count - 1;
            var btn = new Button
            {
                Content = seg.Name,
                FontSize = 12,
                FontWeight = isLast ? FontWeights.SemiBold : FontWeights.Normal,
                Padding = new Thickness(6, 2, 6, 2),
                MinWidth = 0,
                MinHeight = 24,
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0)
            };
            ToolTipService.SetToolTip(btn, seg.FullPath);

            var targetPath = seg.FullPath;
            btn.Click += (_, _) => NavigateTo(targetPath);
            _breadcrumbPanel.Children.Add(btn);
        }
    }

    private void GoBack()
    {
        var previous = _history.GoBack();
        if (previous is not null)
        {
            NavigateTo(previous, addToHistory: false);
        }
    }

    private void GoForward()
    {
        var next = _history.GoForward();
        if (next is not null)
        {
            NavigateTo(next, addToHistory: false);
        }
    }

    private void GoUp()
    {
        var parent = _fs.GetParentDirectory(_currentDirectory);
        if (!string.IsNullOrWhiteSpace(parent))
        {
            NavigateTo(parent);
        }
    }

    private void UpdateNavigationButtons()
    {
        _backBtn.IsEnabled = _history.CanGoBack;
        _forwardBtn.IsEnabled = _history.CanGoForward;
        _upBtn.IsEnabled = _fs.GetParentDirectory(_currentDirectory) is not null;
    }

    private void OnAddressBoxKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            NavigateFromAddressBar();
        }
        else if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            _addressBox.Text = _currentDirectory;
        }
    }

    private void NavigateFromAddressBar()
    {
        var raw = _addressBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(raw))
        {
            _addressBox.Text = _currentDirectory;
            return;
        }

        var expanded = Environment.ExpandEnvironmentVariables(raw);
        if (!Directory.Exists(expanded) && !File.Exists(expanded))
        {
            ShowInfoBar("Path Not Found", $"Could not find \"{expanded}\".", InfoBarSeverity.Warning);
            return;
        }

        NavigateTo(expanded);
    }

    private Button CreateSortHeaderButton(string label, FileSortField field, HorizontalAlignment alignment)
    {
        var button = new Button
        {
            Content = label,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = alignment,
            Padding = new Thickness(4, 3, 4, 3),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0)
        };

        button.Click += (_, _) =>
        {
            if (_sortField == field)
            {
                _sortAscending = !_sortAscending;
            }
            else
            {
                _sortField = field;
                _sortAscending = field is FileSortField.Name or FileSortField.Type;
            }

            UpdateSortHeaderLabels();
            RenderFileList(_selectedItems.FirstOrDefault()?.FullPath);
        };

        return button;
    }

    private void UpdateSortHeaderLabels()
    {
        string Suffix(FileSortField field) => _sortField == field ? (_sortAscending ? " ▲" : " ▼") : string.Empty;

        _nameHeaderBtn.Content = "Name" + Suffix(FileSortField.Name);
        _typeHeaderBtn.Content = "Type" + Suffix(FileSortField.Type);
        _sizeHeaderBtn.Content = "Size" + Suffix(FileSortField.Size);
        _dateHeaderBtn.Content = "Date Modified" + Suffix(FileSortField.DateModified);
    }

    private static void AddListColumns(Grid grid)
    {
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2.4, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.8, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
    }

    private void ShowInfoBar(string title, string message, InfoBarSeverity severity)
    {
        _infoBar.Title = title;
        _infoBar.Message = message;
        _infoBar.Severity = severity;
        _infoBar.Visibility = Visibility.Visible;
        _infoBar.IsOpen = true;
    }

    private void HideInfoBar()
    {
        _infoBar.IsOpen = false;
        _infoBar.Visibility = Visibility.Collapsed;
    }

    private CancellationTokenSource StartNewPreviewCts()
    {
        CancelPendingPreview();
        _previewCts = new CancellationTokenSource();
        return _previewCts;
    }

    private void CancelPendingPreview()
    {
        if (_previewCts is not null)
        {
            try
            {
                _previewCts.Cancel();
                _previewCts.Dispose();
            }
            catch
            {
                // Ignore cancellation disposal errors.
            }
            _previewCts = null;
        }
    }
}
