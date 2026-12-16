using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Toolbox.Contracts;
using Toolbox.Extension.LogInspector.Core;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Toolbox.Extension.LogInspector.UI;

internal enum LogSourceKind
{
    Sample,
    File,
    WindowsEventLog,
    Pasted
}

internal sealed record LogTabStateSnapshot(
    string SourceTitle,
    LogSourceKind SourceKind,
    LogSummaryStats FilteredStats,
    LogSummaryStats OverallStats,
    LogFilterOptions Filter,
    bool IsLiveTailing);

/// <summary>
/// Pure-C# WinUI 3 main tab view for Log &amp; Event Stream Analyzer:
/// - Top toolbar with source badge, pulsing Live Tail watcher, KPI pills, Export (JSONL/CSV/MD), Paste, Clear Filters
/// - Interactive stacked vertical bar Histogram (Error red / Warn amber / Info blue) with click-to-filter time slice
/// - Filter bar with search, ReDoS-safe Regex, Case Sensitive, Pinned-Only, and active facet/correlation pills
/// - Split color-coded Log Table + Entry Detail Drawer (Structured Fields KV grid, JSON/Raw toggle,
///   Exception Stack Trace card, Trace Correlation ID, and Generate JSON Schema handoff)
/// </summary>
internal sealed class LogInspectorTabView : UserControl, IDisposable
{
    private const string JsonSchemaFromTextCommand = "jsonSchema.generateFromJsonText";
    private const int PageSize = 300;

    private readonly IExtensionContext _context;
    private readonly Action<LogInspectorTabView, LogTabStateSnapshot> _onStateChanged;
    private readonly LogParserService _parser = new();
    private readonly LogQueryEngine _queryEngine = new();
    private readonly WindowsEventLogReader _eventLogReader = new();

    private readonly List<LogEntry> _allEntries = new();
    private readonly LogFilterOptions _filter = new();
    private LogQueryResult _lastResult = new();
    private LogEntry? _selectedEntry;
    private int _currentPage;
    private bool _showFormattedJson = true;
    private bool _isDetailExpanded = true;
    private bool _suppressSelectionChanged;
    private bool _suppressSearchChanged;
    private bool _suppressChannelChanged;
    private bool _disposed;

    // Source & Live Tail state
    private LogSourceKind _sourceKind = LogSourceKind.Sample;
    private string _sourceTitle = "Microservices Sample";
    private string? _activeFilePath;
    private string _windowsChannel = "Application";
    private LiveFileTailer? _tailer;
    private DispatcherTimer? _pulseTimer;
    private bool _pulseBright = true;

    // Top bar controls
    private readonly Border _topBarBorder;
    private readonly FontIcon _sourceIcon;
    private readonly TextBlock _sourceTitleText;
    private readonly Border _sourceKindBadge;
    private readonly TextBlock _sourceKindBadgeText;
    private readonly ComboBox _channelCombo;
    private readonly Button _refreshBtn;
    private readonly ToggleButton _liveTailToggle;
    private readonly Border _livePulseDot;
    private readonly TextBlock _liveTailLabel;
    private readonly TextBlock _kpiLinesText;
    private readonly TextBlock _kpiErrorRateText;
    private readonly TextBlock _kpiLatencyText;
    private readonly Button _clearFiltersBtn;

    // Histogram
    private readonly LogHistogramControl _histogramControl;

    // Filter bar controls
    private readonly Border _filterBarBorder;
    private readonly TextBox _searchBox;
    private readonly ToggleButton _regexToggle;
    private readonly ToggleButton _caseToggle;
    private readonly ToggleButton _pinnedToggle;
    private readonly StackPanel _activeChipsPanel;
    private readonly Border _filterErrorBanner;
    private readonly TextBlock _filterErrorText;

    // Table controls
    private readonly Border _tableCardBorder;
    private readonly Border _tableHeaderBorder;
    private readonly List<TextBlock> _tableHeaderTexts = new();
    private readonly ListView _logListView;
    private readonly TextBlock _emptyStateText;
    private readonly Border _pagingBar;
    private readonly TextBlock _pagingInfoText;
    private readonly Button _prevPageBtn;
    private readonly Button _nextPageBtn;
    private readonly List<LogEntry> _displayedPageEntries = new();

    // Detail drawer controls
    private readonly RowDefinition _detailRowDef;
    private readonly Border _detailCardBorder;
    private readonly Border _detailHeaderBorder;
    private readonly Button _toggleDrawerBtn;
    private readonly StackPanel _detailMetaPanel;
    private readonly Button _traceCorrelationBtn;
    private readonly Button _generateSchemaBtn;
    private readonly Button _copyEntryBtn;
    private readonly Button _detailPinBtn;
    private readonly Grid _detailBodyGrid;
    private readonly Border _exceptionCardBorder;
    private readonly TextBlock _exceptionHeaderText;
    private readonly TextBox _exceptionTextBox;
    private readonly TextBlock _fieldsSectionLabel;
    private readonly StackPanel _fieldsContainer;
    private readonly Button _btnJsonMode;
    private readonly Button _btnRawMode;
    private readonly TextBox _rawOrJsonBox;

    public LogInspectorTabView(
        IExtensionContext context,
        Action<LogInspectorTabView, LogTabStateSnapshot> onStateChanged)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _onStateChanged = onStateChanged ?? throw new ArgumentNullException(nameof(onStateChanged));

        var root = new Grid
        {
            RowSpacing = 8,
            Padding = new Thickness(10, 8, 10, 10)
        };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 0: Top Bar
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 1: Histogram
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 2: Filter Bar
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.3, GridUnitType.Star) }); // 3: Log Table
        _detailRowDef = new RowDefinition { Height = new GridLength(1.0, GridUnitType.Star), MinHeight = 190 };
        root.RowDefinitions.Add(_detailRowDef); // 4: Detail Drawer

        // ==================== ROW 0: TOP BAR ====================
        var topGrid = new Grid { ColumnSpacing = 8 };
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var leftTop = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };

        _sourceIcon = LogInspectorTheme.MakeIcon("\uE9D9", 16);
        leftTop.Children.Add(_sourceIcon);

        _sourceTitleText = new TextBlock
        {
            Text = "Microservices Sample",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 280
        };
        leftTop.Children.Add(_sourceTitleText);

        _sourceKindBadgeText = new TextBlock
        {
            Text = "SAMPLE",
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            FontFamily = LogInspectorTheme.MonospaceFont
        };
        _sourceKindBadge = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 2, 6, 2),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = _sourceKindBadgeText
        };
        leftTop.Children.Add(_sourceKindBadge);

        _channelCombo = new ComboBox
        {
            MinWidth = 118,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed
        };
        foreach (string ch in WindowsEventLogReader.SupportedChannels)
        {
            _channelCombo.Items.Add(ch);
        }
        _channelCombo.SelectedIndex = 0;
        _channelCombo.SelectionChanged += (_, _) =>
        {
            if (_suppressChannelChanged || _channelCombo.SelectedItem is not string ch)
            {
                return;
            }
            LoadWindowsEventLog(ch);
        };
        leftTop.Children.Add(_channelCombo);

        _refreshBtn = LogInspectorTheme.MakeCompactIconButton("\uE72C", "Reload active log source");
        _refreshBtn.Click += (_, _) => ReloadCurrentSource();
        leftTop.Children.Add(_refreshBtn);

        // KPI ribbon
        _kpiLinesText = new TextBlock { FontSize = 11.5, FontFamily = LogInspectorTheme.MonospaceFont, VerticalAlignment = VerticalAlignment.Center };
        _kpiErrorRateText = new TextBlock { FontSize = 11.5, FontFamily = LogInspectorTheme.MonospaceFont, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        _kpiLatencyText = new TextBlock { FontSize = 11.5, FontFamily = LogInspectorTheme.MonospaceFont, VerticalAlignment = VerticalAlignment.Center };

        leftTop.Children.Add(_kpiLinesText);
        leftTop.Children.Add(_kpiErrorRateText);
        leftTop.Children.Add(_kpiLatencyText);

        Grid.SetColumn(leftTop, 0);
        topGrid.Children.Add(leftTop);

        // Right toolbar controls
        var rightTop = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };

        // Live Tail toggle with pulsing green dot
        var liveContent = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        _livePulseDot = new Border
        {
            Width = 8,
            Height = 8,
            CornerRadius = new CornerRadius(4),
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0.45
        };
        _liveTailLabel = new TextBlock
        {
            Text = "Live Tail",
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        };
        liveContent.Children.Add(_livePulseDot);
        liveContent.Children.Add(_liveTailLabel);

        _liveTailToggle = new ToggleButton
        {
            Content = liveContent,
            Padding = new Thickness(9, 4, 9, 4)
        };
        ToolTipService.SetToolTip(_liveTailToggle, "Watch active log file for live appended lines");
        _liveTailToggle.Click += (_, _) => OnLiveTailToggled();
        rightTop.Children.Add(_liveTailToggle);

        // Paste raw log button
        Button pasteBtn = LogInspectorTheme.MakeIconTextButton("\uE77F", "Paste", tooltip: "Paste raw JSONL or plain-text log lines to analyze");
        pasteBtn.Click += async (_, _) => await ShowPasteLogDialogAsync();
        rightTop.Children.Add(pasteBtn);

        // Export DropDownButton
        var exportFlyout = new MenuFlyout();
        var itemJsonl = new MenuFlyoutItem { Text = "Export Filtered as JSONL (.jsonl)" };
        itemJsonl.Click += async (_, _) => await ExportAsync("jsonl");
        var itemCsv = new MenuFlyoutItem { Text = "Export Filtered as CSV (.csv)" };
        itemCsv.Click += async (_, _) => await ExportAsync("csv");
        var itemMd = new MenuFlyoutItem { Text = "Export Filtered as Markdown (.md)" };
        itemMd.Click += async (_, _) => await ExportAsync("md");
        var sep = new MenuFlyoutSeparator();
        var itemCopyJsonl = new MenuFlyoutItem { Text = "Copy Filtered as JSONL" };
        itemCopyJsonl.Click += (_, _) => CopyFiltered("jsonl");
        var itemCopyMd = new MenuFlyoutItem { Text = "Copy Filtered as Markdown" };
        itemCopyMd.Click += (_, _) => CopyFiltered("md");

        exportFlyout.Items.Add(itemJsonl);
        exportFlyout.Items.Add(itemCsv);
        exportFlyout.Items.Add(itemMd);
        exportFlyout.Items.Add(sep);
        exportFlyout.Items.Add(itemCopyJsonl);
        exportFlyout.Items.Add(itemCopyMd);

        var exportBtnContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        exportBtnContent.Children.Add(LogInspectorTheme.MakeIcon("\uEDE1", 13));
        exportBtnContent.Children.Add(new TextBlock { Text = "Export", FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center });
        var exportBtn = new DropDownButton
        {
            Content = exportBtnContent,
            Flyout = exportFlyout,
            Padding = new Thickness(9, 4, 9, 4)
        };
        ToolTipService.SetToolTip(exportBtn, "Export filtered log entries to JSONL, CSV, or Markdown");
        rightTop.Children.Add(exportBtn);

        _clearFiltersBtn = LogInspectorTheme.MakeIconTextButton("\uE894", "Clear Filters", tooltip: "Reset search query, severities, service, correlation ID, and time slice");
        _clearFiltersBtn.Click += (_, _) => ClearAllFilters();
        rightTop.Children.Add(_clearFiltersBtn);

        Grid.SetColumn(rightTop, 1);
        topGrid.Children.Add(rightTop);

        _topBarBorder = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 6, 10, 6),
            Child = topGrid
        };
        Grid.SetRow(_topBarBorder, 0);
        root.Children.Add(_topBarBorder);

        // ==================== ROW 1: HISTOGRAM ====================
        _histogramControl = new LogHistogramControl();
        _histogramControl.BucketClicked += OnHistogramBucketClicked;
        Grid.SetRow(_histogramControl, 1);
        root.Children.Add(_histogramControl);

        // ==================== ROW 2: FILTER BAR ====================
        var filterStack = new StackPanel { Spacing = 5 };
        var filterGrid = new Grid { ColumnSpacing = 6 };
        filterGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        filterGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        filterGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        filterGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _searchBox = new TextBox
        {
            PlaceholderText = "Filter by text, field, exception, or regex (ReDoS-safe 2s timeout)…",
            FontFamily = LogInspectorTheme.MonospaceFont,
            FontSize = 12.5
        };
        _searchBox.TextChanged += (_, _) =>
        {
            if (_suppressSearchChanged) return;
            _filter.Query = _searchBox.Text ?? string.Empty;
            _currentPage = 0;
            RequeryAndRender();
        };
        Grid.SetColumn(_searchBox, 0);
        filterGrid.Children.Add(_searchBox);

        _regexToggle = new ToggleButton
        {
            Content = new TextBlock { Text = ".*", FontFamily = LogInspectorTheme.MonospaceFont, FontWeight = FontWeights.SemiBold, FontSize = 12 },
            Padding = new Thickness(9, 4, 9, 4),
            MinWidth = 36
        };
        ToolTipService.SetToolTip(_regexToggle, "Use Regular Expression search (2s ReDoS protection timeout)");
        _regexToggle.Click += (_, _) =>
        {
            _filter.UseRegex = _regexToggle.IsChecked == true;
            _currentPage = 0;
            RequeryAndRender();
        };
        Grid.SetColumn(_regexToggle, 1);
        filterGrid.Children.Add(_regexToggle);

        _caseToggle = new ToggleButton
        {
            Content = new TextBlock { Text = "Aa", FontFamily = LogInspectorTheme.MonospaceFont, FontWeight = FontWeights.SemiBold, FontSize = 12 },
            Padding = new Thickness(9, 4, 9, 4),
            MinWidth = 36
        };
        ToolTipService.SetToolTip(_caseToggle, "Match Case");
        _caseToggle.Click += (_, _) =>
        {
            _filter.CaseSensitive = _caseToggle.IsChecked == true;
            _currentPage = 0;
            RequeryAndRender();
        };
        Grid.SetColumn(_caseToggle, 2);
        filterGrid.Children.Add(_caseToggle);

        _pinnedToggle = new ToggleButton
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                Children =
                {
                    LogInspectorTheme.MakeIcon("\uE734", 12),
                    new TextBlock { Text = "Pinned", FontSize = 12, VerticalAlignment = VerticalAlignment.Center }
                }
            },
            Padding = new Thickness(9, 4, 9, 4)
        };
        ToolTipService.SetToolTip(_pinnedToggle, "Show only pinned log entries");
        _pinnedToggle.Click += (_, _) =>
        {
            _filter.PinnedOnly = _pinnedToggle.IsChecked == true;
            _currentPage = 0;
            RequeryAndRender();
        };
        Grid.SetColumn(_pinnedToggle, 3);
        filterGrid.Children.Add(_pinnedToggle);

        filterStack.Children.Add(filterGrid);

        // Active chips row (correlation trace pill, service pill, time slice pill)
        _activeChipsPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Visibility = Visibility.Collapsed
        };
        filterStack.Children.Add(_activeChipsPanel);

        // Regex error banner
        _filterErrorText = new TextBlock
        {
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap
        };
        _filterErrorBanner = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8, 4, 8, 4),
            BorderThickness = new Thickness(1),
            Visibility = Visibility.Collapsed,
            Child = _filterErrorText
        };
        filterStack.Children.Add(_filterErrorBanner);

        _filterBarBorder = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 6, 8, 6),
            Child = filterStack
        };
        Grid.SetRow(_filterBarBorder, 2);
        root.Children.Add(_filterBarBorder);

        // ==================== ROW 3: LOG TABLE ====================
        var tableLayout = new Grid();
        tableLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Sticky Header
        tableLayout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // ListView
        tableLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Paging bar

        Grid headerCols = BuildTableColumnGrid(padding: new Thickness(10, 5, 10, 5));
        AddHeaderColumnText(headerCols, 0, "#", HorizontalAlignment.Right);
        AddHeaderColumnText(headerCols, 1, "TIME");
        AddHeaderColumnText(headerCols, 2, "LVL");
        AddHeaderColumnText(headerCols, 3, "SERVICE");
        AddHeaderColumnText(headerCols, 4, "MESSAGE");
        AddHeaderColumnText(headerCols, 5, "LATENCY", HorizontalAlignment.Right);
        AddHeaderColumnText(headerCols, 6, "★", HorizontalAlignment.Center);

        _tableHeaderBorder = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = headerCols
        };
        Grid.SetRow(_tableHeaderBorder, 0);
        tableLayout.Children.Add(_tableHeaderBorder);

        var listHost = new Grid();
        _logListView = new ListView
        {
            SelectionMode = ListViewSelectionMode.Single,
            IsItemClickEnabled = false,
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        _logListView.SelectionChanged += OnLogSelectionChanged;
        listHost.Children.Add(_logListView);

        _emptyStateText = new TextBlock
        {
            Text = "No log entries match the active filters.",
            FontSize = 13,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed
        };
        listHost.Children.Add(_emptyStateText);

        Grid.SetRow(listHost, 1);
        tableLayout.Children.Add(listHost);

        // Paging bar (shown when > PageSize filtered entries)
        var pagingGrid = new Grid { ColumnSpacing = 8 };
        pagingGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pagingGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pagingGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _pagingInfoText = new TextBlock
        {
            FontSize = 11.5,
            FontFamily = LogInspectorTheme.MonospaceFont,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(_pagingInfoText, 0);
        pagingGrid.Children.Add(_pagingInfoText);

        _prevPageBtn = new Button { Content = "‹ Prev", Padding = new Thickness(8, 2, 8, 2), FontSize = 11.5 };
        _prevPageBtn.Click += (_, _) =>
        {
            if (_currentPage > 0)
            {
                _currentPage--;
                RebuildLogRows();
            }
        };
        Grid.SetColumn(_prevPageBtn, 1);
        pagingGrid.Children.Add(_prevPageBtn);

        _nextPageBtn = new Button { Content = "Next ›", Padding = new Thickness(8, 2, 8, 2), FontSize = 11.5 };
        _nextPageBtn.Click += (_, _) =>
        {
            int maxPage = Math.Max(0, (_lastResult.Entries.Count - 1) / PageSize);
            if (_currentPage < maxPage)
            {
                _currentPage++;
                RebuildLogRows();
            }
        };
        Grid.SetColumn(_nextPageBtn, 2);
        pagingGrid.Children.Add(_nextPageBtn);

        _pagingBar = new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(10, 4, 10, 4),
            Visibility = Visibility.Collapsed,
            Child = pagingGrid
        };
        Grid.SetRow(_pagingBar, 2);
        tableLayout.Children.Add(_pagingBar);

        _tableCardBorder = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Child = tableLayout
        };
        Grid.SetRow(_tableCardBorder, 3);
        root.Children.Add(_tableCardBorder);

        // ==================== ROW 4: ENTRY DETAIL DRAWER ====================
        var detailRoot = new Grid();
        detailRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        detailRoot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var detailHeaderGrid = new Grid { ColumnSpacing = 8 };
        detailHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        detailHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        detailHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _toggleDrawerBtn = LogInspectorTheme.MakeCompactIconButton("\uE70D", "Collapse / Expand Entry Detail Drawer");
        _toggleDrawerBtn.Click += (_, _) => ToggleDetailDrawer();
        Grid.SetColumn(_toggleDrawerBtn, 0);
        detailHeaderGrid.Children.Add(_toggleDrawerBtn);

        _detailMetaPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(_detailMetaPanel, 1);
        detailHeaderGrid.Children.Add(_detailMetaPanel);

        var detailActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };

        _traceCorrelationBtn = LogInspectorTheme.MakeIconTextButton(
            "\uE71B",
            "Trace Correlation ID",
            accent: true,
            tooltip: "Filter the entire log stream to all entries sharing this request's Correlation ID");
        _traceCorrelationBtn.IsEnabled = false;
        _traceCorrelationBtn.Click += (_, _) => TraceSelectedCorrelationId();
        detailActions.Children.Add(_traceCorrelationBtn);

        _generateSchemaBtn = LogInspectorTheme.MakeIconTextButton(
            "\uE943",
            "Generate JSON Schema",
            accent: false,
            tooltip: "Send this entry's structured JSON to JSON Schema Builder (jsonSchema.generateFromJsonText)");
        _generateSchemaBtn.IsEnabled = false;
        _generateSchemaBtn.Click += async (_, _) => await GenerateJsonSchemaForSelectedAsync();
        detailActions.Children.Add(_generateSchemaBtn);

        _detailPinBtn = LogInspectorTheme.MakeCompactIconButton("\uE734", "Pin / Unpin selected log entry");
        _detailPinBtn.IsEnabled = false;
        _detailPinBtn.Click += (_, _) =>
        {
            if (_selectedEntry is not null)
            {
                TogglePin(_selectedEntry);
            }
        };
        detailActions.Children.Add(_detailPinBtn);

        _copyEntryBtn = LogInspectorTheme.MakeCompactIconButton("\uE8C8", "Copy selected entry (JSON or Raw)");
        _copyEntryBtn.IsEnabled = false;
        _copyEntryBtn.Click += (_, _) =>
        {
            if (_selectedEntry is not null)
            {
                string text = _showFormattedJson ? _selectedEntry.ToJsonString(true) : _selectedEntry.RawLine;
                _context.Workbench.CopyToClipboard(text);
                _context.Workbench.ShowNotification("Copied", "Copied log entry to clipboard.", NotificationLevel.Info);
            }
        };
        detailActions.Children.Add(_copyEntryBtn);

        Grid.SetColumn(detailActions, 2);
        detailHeaderGrid.Children.Add(detailActions);

        _detailHeaderBorder = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(8, 5, 8, 5),
            Child = detailHeaderGrid
        };
        Grid.SetRow(_detailHeaderBorder, 0);
        detailRoot.Children.Add(_detailHeaderBorder);

        // Detail Body (2 columns: Left = Exception Card + Structured Fields KV Grid; Right = JSON/Raw Viewer)
        _detailBodyGrid = new Grid
        {
            ColumnSpacing = 10,
            Padding = new Thickness(10, 8, 10, 8)
        };
        _detailBodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star) });
        _detailBodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });

        // Left scrollable pane: Exception card + Structured fields
        var leftDetailStack = new StackPanel { Spacing = 8 };

        // Exception Stack Trace Card
        var exStack = new StackPanel { Spacing = 4 };
        var exHeaderRow = new Grid();
        exHeaderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        exHeaderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _exceptionHeaderText = new TextBlock
        {
            Text = "EXCEPTION STACK TRACE",
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            CharacterSpacing = 50,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(_exceptionHeaderText, 0);
        exHeaderRow.Children.Add(_exceptionHeaderText);

        Button copyStackBtn = new Button
        {
            Content = new TextBlock { Text = "Copy Stack", FontSize = 11 },
            Padding = new Thickness(7, 2, 7, 2)
        };
        copyStackBtn.Click += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(_selectedEntry?.ExceptionText))
            {
                _context.Workbench.CopyToClipboard(_selectedEntry.ExceptionText);
                _context.Workbench.ShowNotification("Copied", "Copied exception stack trace.", NotificationLevel.Info);
            }
        };
        Grid.SetColumn(copyStackBtn, 1);
        exHeaderRow.Children.Add(copyStackBtn);
        exStack.Children.Add(exHeaderRow);

        _exceptionTextBox = LogInspectorTheme.MakeMonospaceTextBox("No exception trace", isReadOnly: true, minHeight: 72);
        _exceptionTextBox.MaxHeight = 140;
        exStack.Children.Add(_exceptionTextBox);

        _exceptionCardBorder = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(8, 6, 8, 6),
            Visibility = Visibility.Collapsed,
            Child = exStack
        };
        leftDetailStack.Children.Add(_exceptionCardBorder);

        _fieldsSectionLabel = LogInspectorTheme.MakeSectionLabel("Parsed Structured Fields", this);
        leftDetailStack.Children.Add(_fieldsSectionLabel);

        _fieldsContainer = new StackPanel { Spacing = 3 };
        leftDetailStack.Children.Add(_fieldsContainer);

        var leftScroller = new ScrollViewer
        {
            Content = leftDetailStack,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetColumn(leftScroller, 0);
        _detailBodyGrid.Children.Add(leftScroller);

        // Right pane: Formatted JSON / Raw Line toggle + monospace viewer
        var rightDetailGrid = new Grid { RowSpacing = 6 };
        rightDetailGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rightDetailGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var modeRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        _btnJsonMode = new Button { Content = "Formatted JSON", Padding = new Thickness(9, 3, 9, 3), FontSize = 11.5 };
        _btnJsonMode.Click += (_, _) =>
        {
            _showFormattedJson = true;
            UpdateDetailInspector();
        };
        _btnRawMode = new Button { Content = "Raw Line", Padding = new Thickness(9, 3, 9, 3), FontSize = 11.5 };
        _btnRawMode.Click += (_, _) =>
        {
            _showFormattedJson = false;
            UpdateDetailInspector();
        };
        modeRow.Children.Add(_btnJsonMode);
        modeRow.Children.Add(_btnRawMode);

        Grid.SetRow(modeRow, 0);
        rightDetailGrid.Children.Add(modeRow);

        // Critical WinUI 3 rule: AcceptsReturn = true already set inside MakeMonospaceTextBox BEFORE any .Text assignment!
        _rawOrJsonBox = LogInspectorTheme.MakeMonospaceTextBox("Select a log entry to inspect its structured JSON or raw line.", isReadOnly: true, minHeight: 90);
        Grid.SetRow(_rawOrJsonBox, 1);
        rightDetailGrid.Children.Add(_rawOrJsonBox);

        Grid.SetColumn(rightDetailGrid, 1);
        _detailBodyGrid.Children.Add(rightDetailGrid);

        Grid.SetRow(_detailBodyGrid, 1);
        detailRoot.Children.Add(_detailBodyGrid);

        _detailCardBorder = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Child = detailRoot
        };
        Grid.SetRow(_detailCardBorder, 4);
        root.Children.Add(_detailCardBorder);

        Content = root;

        ActualThemeChanged += (_, _) => ApplyTheme();
        Loaded += (_, _) => ApplyTheme();
        Unloaded += (_, _) => StopLiveTail();

        // Explicit initial theme + render (never rely on pre-Loaded TextChanged)
        ApplyTheme();
        LoadSampleMicroservicesLog();
    }

    public string? ActiveFilePath => _activeFilePath;

    public bool IsLiveTailing => _tailer?.IsRunning == true;

    public LogTabStateSnapshot GetStateSnapshot() => new(
        _sourceTitle,
        _sourceKind,
        _lastResult.Stats,
        _lastResult.OverallStats,
        _filter.Clone(),
        IsLiveTailing);

    // ==================== PUBLIC LOADING & SIDEBAR FACET COMMANDS ====================

    public void LoadSampleMicroservicesLog()
    {
        StopLiveTail();
        _sourceKind = LogSourceKind.Sample;
        _sourceTitle = "Microservices Sample (120)";
        _activeFilePath = null;
        _channelCombo.Visibility = Visibility.Collapsed;

        string sampleText = LogSampleGenerator.GenerateMicroservicesLog();
        List<LogEntry> parsed = _parser.ParseText(sampleText);

        _allEntries.Clear();
        _allEntries.AddRange(parsed);
        _filter.Reset();
        SyncFilterControlsFromState();
        _currentPage = 0;

        RequeryAndRender(selectFirstErrorOrRow: true);
    }

    public void LoadLogFile(string filePath, string content, bool enableLiveTail = false)
    {
        StopLiveTail();
        _sourceKind = LogSourceKind.File;
        _activeFilePath = filePath;
        _sourceTitle = Path.GetFileName(filePath);
        _channelCombo.Visibility = Visibility.Collapsed;

        List<LogEntry> parsed = _parser.ParseText(content);
        _allEntries.Clear();
        _allEntries.AddRange(parsed);
        _filter.Reset();
        SyncFilterControlsFromState();
        _currentPage = 0;

        RequeryAndRender(selectFirstErrorOrRow: true);

        if (enableLiveTail)
        {
            StartLiveTail();
        }
    }

    public void LoadPastedLog(string title, string rawContent)
    {
        StopLiveTail();
        _sourceKind = LogSourceKind.Pasted;
        _sourceTitle = title;
        _activeFilePath = null;
        _channelCombo.Visibility = Visibility.Collapsed;

        List<LogEntry> parsed = _parser.ParseText(rawContent);
        _allEntries.Clear();
        _allEntries.AddRange(parsed);
        _filter.Reset();
        SyncFilterControlsFromState();
        _currentPage = 0;

        RequeryAndRender(selectFirstErrorOrRow: true);
    }

    public void LoadWindowsEventLog(string channelName = "Application")
    {
        StopLiveTail();
        _sourceKind = LogSourceKind.WindowsEventLog;
        _windowsChannel = string.IsNullOrWhiteSpace(channelName) ? "Application" : channelName;
        _sourceTitle = $"WinEvent: {_windowsChannel}";
        _activeFilePath = null;

        _suppressChannelChanged = true;
        int idx = -1;
        for (int i = 0; i < WindowsEventLogReader.SupportedChannels.Count; i++)
        {
            if (string.Equals(WindowsEventLogReader.SupportedChannels[i], _windowsChannel, StringComparison.OrdinalIgnoreCase))
            {
                idx = i;
                break;
            }
        }
        _channelCombo.SelectedIndex = idx >= 0 ? idx : 0;
        _channelCombo.Visibility = Visibility.Visible;
        _suppressChannelChanged = false;

        WindowsEventLogResult result = _eventLogReader.ReadChannel(_windowsChannel, maxEntries: 150);

        _allEntries.Clear();
        if (result.Success)
        {
            _allEntries.AddRange(result.Entries);
            _context.Workbench.ShowNotification(
                "Windows Event Log Loaded",
                result.Message ?? $"Loaded {result.Entries.Count} events from {_windowsChannel}.",
                NotificationLevel.Success);
        }
        else
        {
            _context.Workbench.ShowNotification(
                result.IsPermissionRestricted ? "Event Log Permission Restricted" : "Event Log Unavailable",
                result.Message ?? $"Could not read Windows '{_windowsChannel}' Event Log.",
                NotificationLevel.Warning);
        }

        _filter.Reset();
        SyncFilterControlsFromState();
        _currentPage = 0;
        RequeryAndRender(selectFirstErrorOrRow: true);
    }

    public void ToggleSeverityFacet(LogSeverity severity)
    {
        if (_filter.EnabledSeverities.Contains(severity))
        {
            // Keep at least 1 severity enabled unless user explicitly toggles all
            if (_filter.EnabledSeverities.Count == 1)
            {
                _filter.EnabledSeverities = new HashSet<LogSeverity>(Enum.GetValues<LogSeverity>());
            }
            else
            {
                _filter.EnabledSeverities.Remove(severity);
            }
        }
        else
        {
            _filter.EnabledSeverities.Add(severity);
        }

        _currentPage = 0;
        RequeryAndRender();
    }

    public void ResetSeverityFacets()
    {
        _filter.EnabledSeverities = new HashSet<LogSeverity>(Enum.GetValues<LogSeverity>());
        _currentPage = 0;
        RequeryAndRender();
    }

    public void SetServiceFilter(string? service)
    {
        _filter.ServiceFilter = string.IsNullOrWhiteSpace(service) ? null : service;
        _currentPage = 0;
        RequeryAndRender();
    }

    public void ClearAllFilters()
    {
        _filter.Reset();
        SyncFilterControlsFromState();
        _currentPage = 0;
        RequeryAndRender();
    }

    // ==================== LIVE TAIL WATCHER ====================

    private void OnLiveTailToggled()
    {
        bool wantLive = _liveTailToggle.IsChecked == true;
        if (wantLive)
        {
            if (_sourceKind != LogSourceKind.File || string.IsNullOrWhiteSpace(_activeFilePath) || !File.Exists(_activeFilePath))
            {
                _liveTailToggle.IsChecked = false;
                _context.Workbench.ShowNotification(
                    "Live Tail Requires a File",
                    "Open a local .log, .jsonl, or .ndjson file first to enable Live Tail file watching.",
                    NotificationLevel.Info);
                return;
            }
            StartLiveTail();
        }
        else
        {
            StopLiveTail();
        }
    }

    public void StartLiveTail()
    {
        if (_disposed || string.IsNullOrWhiteSpace(_activeFilePath) || !File.Exists(_activeFilePath))
        {
            return;
        }

        StopLiveTail();

        try
        {
            var tailer = new LiveFileTailer(_activeFilePath, _parser);
            int nextLine = _allEntries.Count > 0 ? _allEntries[^1].LineNumber + 1 : 1;
            tailer.SeekToEnd(nextLine);
            tailer.EntriesAppended += OnTailEntriesAppended;
            tailer.FileReset += OnTailFileReset;
            tailer.ErrorOccurred += err =>
            {
                _context.Logger.Warning("LogInspector", $"Live Tail warning: {err}");
            };
            tailer.Start();
            _tailer = tailer;

            _liveTailToggle.IsChecked = true;
            _liveTailLabel.Text = "Live Tail ON";
            StartPulseTimer();
            UpdateLiveTailVisuals();
            NotifyHostStateChanged();

            _context.Workbench.ShowNotification(
                "Live Tail Active",
                $"Watching '{Path.GetFileName(_activeFilePath)}' for new log lines.",
                NotificationLevel.Success);
        }
        catch (Exception ex)
        {
            _liveTailToggle.IsChecked = false;
            _context.Logger.Error("LogInspector", "Failed to start Live Tail.", ex);
            _context.Workbench.ShowNotification("Live Tail Error", ex.Message, NotificationLevel.Error);
        }
    }

    public void StopLiveTail()
    {
        StopPulseTimer();

        if (_tailer is not null)
        {
            try
            {
                _tailer.EntriesAppended -= OnTailEntriesAppended;
                _tailer.FileReset -= OnTailFileReset;
                _tailer.Dispose();
            }
            catch
            {
                // Ignore cleanup issues.
            }
            _tailer = null;
        }

        if (!_disposed)
        {
            _liveTailToggle.IsChecked = false;
            _liveTailLabel.Text = "Live Tail";
            UpdateLiveTailVisuals();
            NotifyHostStateChanged();
        }
    }

    private void StartPulseTimer()
    {
        StopPulseTimer();
        _pulseBright = true;
        _pulseTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(550) };
        _pulseTimer.Tick += (_, _) =>
        {
            if (_disposed || !IsLiveTailing)
            {
                StopPulseTimer();
                return;
            }
            _pulseBright = !_pulseBright;
            _livePulseDot.Opacity = _pulseBright ? 1.0 : 0.28;
        };
        _pulseTimer.Start();
    }

    private void StopPulseTimer()
    {
        if (_pulseTimer is not null)
        {
            _pulseTimer.Stop();
            _pulseTimer = null;
        }
    }

    private void OnTailEntriesAppended(IReadOnlyList<LogEntry> appended)
    {
        if (_disposed || appended.Count == 0)
        {
            return;
        }

        _context.Workbench.DispatchOnUIThread(() =>
        {
            if (_disposed) return;
            _allEntries.AddRange(appended);

            // Jump to the last page when live tailing so newly arrived lines are visible immediately
            RequeryAndRender();
            int lastPage = Math.Max(0, (_lastResult.Entries.Count - 1) / PageSize);
            if (_currentPage != lastPage)
            {
                _currentPage = lastPage;
                RebuildLogRows();
            }

            if (_logListView.Items.Count > 0)
            {
                _logListView.ScrollIntoView(_logListView.Items[^1]);
            }
        });
    }

    private void OnTailFileReset(IReadOnlyList<LogEntry> freshEntries)
    {
        if (_disposed)
        {
            return;
        }

        _context.Workbench.DispatchOnUIThread(() =>
        {
            if (_disposed) return;
            _allEntries.Clear();
            _allEntries.AddRange(freshEntries);
            _currentPage = 0;
            RequeryAndRender();
            _context.Workbench.ShowNotification(
                "Log File Rotated",
                $"'{Path.GetFileName(_activeFilePath)}' was truncated or rotated — reloaded {_allEntries.Count} lines.",
                NotificationLevel.Info);
        });
    }

    private void ReloadCurrentSource()
    {
        switch (_sourceKind)
        {
            case LogSourceKind.Sample:
                LoadSampleMicroservicesLog();
                break;
            case LogSourceKind.WindowsEventLog:
                LoadWindowsEventLog(_windowsChannel);
                break;
            case LogSourceKind.File when !string.IsNullOrWhiteSpace(_activeFilePath) && File.Exists(_activeFilePath):
                try
                {
                    bool wasLive = IsLiveTailing;
                    using var fs = new FileStream(_activeFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var sr = new StreamReader(fs);
                    string text = sr.ReadToEnd();
                    LoadLogFile(_activeFilePath, text, enableLiveTail: wasLive);
                }
                catch (Exception ex)
                {
                    _context.Workbench.ShowNotification("Reload Failed", ex.Message, NotificationLevel.Error);
                }
                break;
            default:
                RequeryAndRender();
                break;
        }
    }

    // ==================== QUERYING & RENDERING ====================

    private void RequeryAndRender(bool selectFirstErrorOrRow = false)
    {
        _lastResult = _queryEngine.Execute(_allEntries, _filter, histogramBucketCount: 24);

        // Update source header
        _sourceTitleText.Text = _sourceTitle;
        (_sourceKindBadgeText.Text, _sourceIcon.Glyph) = _sourceKind switch
        {
            LogSourceKind.Sample => ("SAMPLE", "\uE9D9"),
            LogSourceKind.File => ("FILE", "\uE8A5"),
            LogSourceKind.WindowsEventLog => ("WINEVENT", "\uE7BA"),
            LogSourceKind.Pasted => ("PASTED", "\uE77F"),
            _ => ("LOG", "\uE9D9")
        };

        // Update KPI ribbon
        LogSummaryStats st = _lastResult.Stats;
        LogSummaryStats allSt = _lastResult.OverallStats;
        _kpiLinesText.Text = st.TotalCount == allSt.TotalCount
            ? $"{allSt.TotalCount} lines"
            : $"{st.TotalCount}/{allSt.TotalCount} lines";
        _kpiErrorRateText.Text = $"· {st.TotalErrors} err ({st.ErrorRatePercent:0.#}%)";
        _kpiErrorRateText.Foreground = st.TotalErrors > 0
            ? LogInspectorTheme.SeverityForeground(this, LogSeverity.Error)
            : LogInspectorTheme.SecondaryText(this);
        _kpiLatencyText.Text = st.P95LatencyMs.HasValue
            ? $"· P95 {st.P95LatencyMs.Value:0.#}ms"
            : "";

        _clearFiltersBtn.IsEnabled = _filter.HasActiveFilters;

        // Filter error banner
        if (!string.IsNullOrWhiteSpace(_lastResult.FilterError))
        {
            _filterErrorText.Text = _lastResult.FilterError;
            _filterErrorBanner.Visibility = Visibility.Visible;
        }
        else
        {
            _filterErrorBanner.Visibility = Visibility.Collapsed;
        }

        // Update histogram
        _histogramControl.UpdateData(_lastResult.Histogram, _filter.BucketStartUtc, _filter.BucketEndUtc);

        // Update active filter chips
        RebuildActiveFilterChips();

        // Update table rows
        int maxPage = Math.Max(0, (_lastResult.Entries.Count - 1) / PageSize);
        if (_currentPage > maxPage)
        {
            _currentPage = maxPage;
        }

        if (selectFirstErrorOrRow && _lastResult.Entries.Count > 0)
        {
            _selectedEntry = _lastResult.Entries.FirstOrDefault(e => !string.IsNullOrWhiteSpace(e.ExceptionText))
                             ?? _lastResult.Entries.FirstOrDefault(e => e.Severity.IsErrorOrFatal())
                             ?? _lastResult.Entries[0];
        }
        else if (_selectedEntry is not null && !_lastResult.Entries.Contains(_selectedEntry))
        {
            _selectedEntry = _lastResult.Entries.Count > 0 ? _lastResult.Entries[0] : null;
        }

        RebuildLogRows();
        UpdateDetailInspector();
        NotifyHostStateChanged();
    }

    private void RebuildActiveFilterChips()
    {
        _activeChipsPanel.Children.Clear();

        if (!string.IsNullOrWhiteSpace(_filter.CorrelationIdFilter))
        {
            _activeChipsPanel.Children.Add(MakeRemovableChip(
                $"Trace: {_filter.CorrelationIdFilter}",
                LogInspectorTheme.CorrelationForeground(this),
                LogInspectorTheme.CorrelationBackground(this),
                () =>
                {
                    _filter.CorrelationIdFilter = null;
                    _currentPage = 0;
                    RequeryAndRender();
                }));
        }

        if (!string.IsNullOrWhiteSpace(_filter.ServiceFilter))
        {
            _activeChipsPanel.Children.Add(MakeRemovableChip(
                $"Service: {_filter.ServiceFilter}",
                LogInspectorTheme.AccentText(this),
                LogInspectorTheme.SubtleSurface(this),
                () =>
                {
                    _filter.ServiceFilter = null;
                    _currentPage = 0;
                    RequeryAndRender();
                }));
        }

        if (_filter.BucketStartUtc.HasValue && _filter.BucketEndUtc.HasValue)
        {
            string s = _filter.BucketStartUtc.Value.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            string e = _filter.BucketEndUtc.Value.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            _activeChipsPanel.Children.Add(MakeRemovableChip(
                $"Time: {s}–{e}",
                LogInspectorTheme.AccentText(this),
                LogInspectorTheme.SubtleSurface(this),
                () =>
                {
                    _filter.BucketStartUtc = null;
                    _filter.BucketEndUtc = null;
                    _filter.BucketInclusiveEnd = false;
                    _currentPage = 0;
                    RequeryAndRender();
                }));
        }

        _activeChipsPanel.Visibility = _activeChipsPanel.Children.Count > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private Border MakeRemovableChip(string text, Brush fg, Brush bg, Action onRemove)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        sp.Children.Add(new TextBlock
        {
            Text = text,
            FontFamily = LogInspectorTheme.MonospaceFont,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = fg,
            VerticalAlignment = VerticalAlignment.Center
        });

        var closeBtn = new Button
        {
            Content = new TextBlock { Text = "×", FontSize = 13, FontWeight = FontWeights.Bold, Foreground = fg },
            Padding = new Thickness(4, 0, 4, 0),
            MinWidth = 20,
            MinHeight = 20,
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0)
        };
        ToolTipService.SetToolTip(closeBtn, $"Clear {text}");
        closeBtn.Click += (_, _) => onRemove();
        sp.Children.Add(closeBtn);

        return new Border
        {
            Background = bg,
            BorderBrush = fg,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(8, 2, 4, 2),
            Child = sp
        };
    }

    private void RebuildLogRows()
    {
        _suppressSelectionChanged = true;
        _logListView.Items.Clear();
        _displayedPageEntries.Clear();

        IReadOnlyList<LogEntry> entries = _lastResult.Entries;
        if (entries.Count == 0)
        {
            _emptyStateText.Visibility = Visibility.Visible;
            _pagingBar.Visibility = Visibility.Collapsed;
            _suppressSelectionChanged = false;
            return;
        }

        _emptyStateText.Visibility = Visibility.Collapsed;

        int startIdx = _currentPage * PageSize;
        int endIdx = Math.Min(entries.Count, startIdx + PageSize);
        int selectedVisualIdx = -1;

        for (int i = startIdx; i < endIdx; i++)
        {
            LogEntry entry = entries[i];
            int rowIdx = i - startIdx;
            _displayedPageEntries.Add(entry);
            _logListView.Items.Add(CreateLogRowItem(entry, alternate: rowIdx % 2 == 1));
            if (ReferenceEquals(entry, _selectedEntry))
            {
                selectedVisualIdx = rowIdx;
            }
        }

        if (entries.Count > PageSize)
        {
            int totalPages = (entries.Count + PageSize - 1) / PageSize;
            _pagingInfoText.Text = $"Showing {startIdx + 1}–{endIdx} of {entries.Count} filtered entries (Page {_currentPage + 1}/{totalPages})";
            _prevPageBtn.IsEnabled = _currentPage > 0;
            _nextPageBtn.IsEnabled = _currentPage < totalPages - 1;
            _pagingBar.Visibility = Visibility.Visible;
        }
        else
        {
            _pagingBar.Visibility = Visibility.Collapsed;
        }

        if (selectedVisualIdx >= 0)
        {
            _logListView.SelectedIndex = selectedVisualIdx;
        }

        _suppressSelectionChanged = false;
    }

    private ListViewItem CreateLogRowItem(LogEntry entry, bool alternate)
    {
        Grid rowGrid = BuildTableColumnGrid(padding: new Thickness(10, 4, 10, 4));
        rowGrid.Background = LogInspectorTheme.SeverityRowTint(this, entry.Severity, alternate);

        // Col 0: Line #
        var lineTb = new TextBlock
        {
            Text = entry.LineNumber.ToString(CultureInfo.InvariantCulture),
            FontFamily = LogInspectorTheme.MonospaceFont,
            FontSize = 11.5,
            Foreground = LogInspectorTheme.SecondaryText(this),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(lineTb, 0);
        rowGrid.Children.Add(lineTb);

        // Col 1: Timestamp
        string tsText = entry.Timestamp.HasValue
            ? entry.Timestamp.Value.ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)
            : "—";
        var tsTb = new TextBlock
        {
            Text = tsText,
            FontFamily = LogInspectorTheme.MonospaceFont,
            FontSize = 11.5,
            Foreground = LogInspectorTheme.SecondaryText(this),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(tsTb, 1);
        rowGrid.Children.Add(tsTb);

        // Col 2: Severity pill
        Border sevPill = LogInspectorTheme.MakePillBadge(
            entry.Severity.ShortLabel(),
            this,
            LogInspectorTheme.SeverityForeground(this, entry.Severity),
            LogInspectorTheme.SeverityBackground(this, entry.Severity),
            monospace: true);
        sevPill.HorizontalAlignment = HorizontalAlignment.Left;
        Grid.SetColumn(sevPill, 2);
        rowGrid.Children.Add(sevPill);

        // Col 3: Service
        var svcTb = new TextBlock
        {
            Text = string.IsNullOrEmpty(entry.Service) ? "app" : entry.Service,
            FontFamily = LogInspectorTheme.MonospaceFont,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = LogInspectorTheme.AccentText(this),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(svcTb, 3);
        rowGrid.Children.Add(svcTb);

        // Col 4: Message (+ stack trace / correlation badge hint)
        var msgPanel = new Grid { ColumnSpacing = 6 };
        msgPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        msgPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var msgTb = new TextBlock
        {
            Text = entry.Message,
            FontFamily = LogInspectorTheme.MonospaceFont,
            FontSize = 12,
            Foreground = entry.Severity.IsErrorOrFatal()
                ? LogInspectorTheme.SeverityForeground(this, entry.Severity)
                : LogInspectorTheme.PrimaryText(this),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(msgTb, 0);
        msgPanel.Children.Add(msgTb);

        if (!string.IsNullOrWhiteSpace(entry.ExceptionText) || !string.IsNullOrWhiteSpace(entry.CorrelationId))
        {
            var tagStack = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                VerticalAlignment = VerticalAlignment.Center
            };
            if (!string.IsNullOrWhiteSpace(entry.ExceptionText))
            {
                tagStack.Children.Add(LogInspectorTheme.MakePillBadge(
                    "STACK",
                    this,
                    LogInspectorTheme.SeverityForeground(this, LogSeverity.Error),
                    LogInspectorTheme.SeverityBackground(this, LogSeverity.Error),
                    monospace: true));
            }
            if (!string.IsNullOrWhiteSpace(entry.CorrelationId))
            {
                tagStack.Children.Add(LogInspectorTheme.MakePillBadge(
                    entry.CorrelationId,
                    this,
                    LogInspectorTheme.CorrelationForeground(this),
                    LogInspectorTheme.CorrelationBackground(this),
                    monospace: true));
            }
            Grid.SetColumn(tagStack, 1);
            msgPanel.Children.Add(tagStack);
        }

        Grid.SetColumn(msgPanel, 4);
        rowGrid.Children.Add(msgPanel);

        // Col 5: Latency badge
        if (entry.LatencyMs.HasValue)
        {
            double ms = entry.LatencyMs.Value;
            Brush latFg = ms >= 1000
                ? LogInspectorTheme.SeverityForeground(this, LogSeverity.Error)
                : ms >= 250
                    ? LogInspectorTheme.SeverityForeground(this, LogSeverity.Warn)
                    : LogInspectorTheme.SecondaryText(this);
            Brush latBg = ms >= 1000
                ? LogInspectorTheme.SeverityBackground(this, LogSeverity.Error)
                : ms >= 250
                    ? LogInspectorTheme.SeverityBackground(this, LogSeverity.Warn)
                    : LogInspectorTheme.SubtleSurface(this);

            Border latBadge = LogInspectorTheme.MakePillBadge(
                ms >= 1000 ? $"{ms / 1000.0:0.00}s" : $"{ms:0.#}ms",
                this,
                latFg,
                latBg,
                monospace: true);
            latBadge.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(latBadge, 5);
            rowGrid.Children.Add(latBadge);
        }

        // Col 6: Pin star button
        var pinBtn = new Button
        {
            Content = LogInspectorTheme.MakeIcon(
                entry.IsPinned ? "\uE735" : "\uE734",
                12,
                entry.IsPinned ? LogInspectorTheme.PinGoldBrush(this) : LogInspectorTheme.SecondaryText(this)),
            Padding = new Thickness(4, 2, 4, 2),
            MinWidth = 24,
            MinHeight = 24,
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTipService.SetToolTip(pinBtn, entry.IsPinned ? "Unpin entry" : "Pin entry");
        LogEntry capturedEntry = entry;
        pinBtn.Click += (_, _) => TogglePin(capturedEntry);
        Grid.SetColumn(pinBtn, 6);
        rowGrid.Children.Add(pinBtn);

        return new ListViewItem
        {
            Content = rowGrid,
            Padding = new Thickness(0),
            Margin = new Thickness(0),
            MinHeight = 30,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
    }

    private void OnLogSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelectionChanged)
        {
            return;
        }

        int idx = _logListView.SelectedIndex;
        _selectedEntry = idx >= 0 && idx < _displayedPageEntries.Count
            ? _displayedPageEntries[idx]
            : null;

        UpdateDetailInspector();
    }

    private void UpdateDetailInspector()
    {
        _detailMetaPanel.Children.Clear();
        _fieldsContainer.Children.Clear();

        LogEntry? entry = _selectedEntry;
        bool hasEntry = entry is not null;

        _generateSchemaBtn.IsEnabled = hasEntry;
        _copyEntryBtn.IsEnabled = hasEntry;
        _detailPinBtn.IsEnabled = hasEntry;
        _traceCorrelationBtn.IsEnabled = hasEntry && !string.IsNullOrWhiteSpace(entry?.CorrelationId);

        // Style JSON/Raw toggle buttons
        Style? accentStyle = LogInspectorTheme.TryGetStyle("AccentButtonStyle");
        _btnJsonMode.Style = _showFormattedJson ? accentStyle : null;
        _btnRawMode.Style = !_showFormattedJson ? accentStyle : null;

        if (entry is null)
        {
            _detailMetaPanel.Children.Add(new TextBlock
            {
                Text = "Select a log row above to inspect structured fields, stack traces, and raw JSON.",
                FontSize = 12,
                Foreground = LogInspectorTheme.SecondaryText(this),
                VerticalAlignment = VerticalAlignment.Center
            });
            _exceptionCardBorder.Visibility = Visibility.Collapsed;
            _exceptionTextBox.Text = string.Empty;
            _rawOrJsonBox.Text = string.Empty;
            return;
        }

        // Detail header metadata badges
        _detailMetaPanel.Children.Add(LogInspectorTheme.MakePillBadge(
            entry.Severity.DisplayName().ToUpperInvariant(),
            this,
            LogInspectorTheme.SeverityForeground(this, entry.Severity),
            LogInspectorTheme.SeverityBackground(this, entry.Severity),
            monospace: true));

        _detailMetaPanel.Children.Add(LogInspectorTheme.MakePillBadge(
            $"Line {entry.LineNumber}",
            this,
            monospace: true));

        if (!string.IsNullOrWhiteSpace(entry.Service))
        {
            _detailMetaPanel.Children.Add(LogInspectorTheme.MakePillBadge(
                entry.Service,
                this,
                LogInspectorTheme.AccentText(this),
                LogInspectorTheme.SubtleSurface(this),
                monospace: true));
        }

        if (entry.Timestamp.HasValue)
        {
            _detailMetaPanel.Children.Add(new TextBlock
            {
                Text = entry.Timestamp.Value.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss.fff 'UTC'", CultureInfo.InvariantCulture),
                FontFamily = LogInspectorTheme.MonospaceFont,
                FontSize = 11.5,
                Foreground = LogInspectorTheme.SecondaryText(this),
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        if (!string.IsNullOrWhiteSpace(entry.CorrelationId))
        {
            _detailMetaPanel.Children.Add(LogInspectorTheme.MakePillBadge(
                $"trace: {entry.CorrelationId}",
                this,
                LogInspectorTheme.CorrelationForeground(this),
                LogInspectorTheme.CorrelationBackground(this),
                monospace: true));
        }

        _detailPinBtn.Content = LogInspectorTheme.MakeIcon(
            entry.IsPinned ? "\uE735" : "\uE734",
            13,
            entry.IsPinned ? LogInspectorTheme.PinGoldBrush(this) : LogInspectorTheme.SecondaryText(this));

        // Exception Stack Trace card
        if (!string.IsNullOrWhiteSpace(entry.ExceptionText))
        {
            _exceptionCardBorder.Visibility = Visibility.Visible;
            _exceptionTextBox.Text = entry.ExceptionText;
        }
        else
        {
            _exceptionCardBorder.Visibility = Visibility.Collapsed;
            _exceptionTextBox.Text = string.Empty;
        }

        // Structured fields KV grid (core parsed properties + additional structured fields)
        AddFieldRow("message", entry.Message);
        AddFieldRow("service", string.IsNullOrWhiteSpace(entry.Service) ? "unknown" : entry.Service);
        AddFieldRow("severity", entry.Severity.DisplayName());
        if (entry.Timestamp.HasValue)
        {
            AddFieldRow("timestamp.utc", entry.Timestamp.Value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            AddFieldRow("timestamp.local", entry.Timestamp.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture));
        }
        if (!string.IsNullOrWhiteSpace(entry.CorrelationId))
        {
            AddFieldRow("correlationId", entry.CorrelationId);
        }
        if (entry.LatencyMs.HasValue)
        {
            AddFieldRow("latencyMs", $"{entry.LatencyMs.Value:0.##} ms");
        }
        AddFieldRow("format", entry.IsJson ? "Structured JSONL" : "Plain Text / Parsed");

        foreach (KeyValuePair<string, string> kvp in entry.StructuredFields.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            AddFieldRow(kvp.Key, kvp.Value);
        }

        // Formatted JSON / Raw Line panel
        _rawOrJsonBox.Text = _showFormattedJson
            ? entry.ToJsonString(indented: true)
            : entry.RawLine;
    }

    private void AddFieldRow(string key, string value)
    {
        var rowGrid = new Grid { ColumnSpacing = 8 };
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(136) });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var keyTb = new TextBlock
        {
            Text = key,
            FontFamily = LogInspectorTheme.MonospaceFont,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = LogInspectorTheme.SecondaryText(this),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Top
        };
        Grid.SetColumn(keyTb, 0);
        rowGrid.Children.Add(keyTb);

        var valTb = new TextBlock
        {
            Text = value,
            FontFamily = LogInspectorTheme.MonospaceFont,
            FontSize = 11.5,
            Foreground = LogInspectorTheme.PrimaryText(this),
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
            VerticalAlignment = VerticalAlignment.Top
        };
        Grid.SetColumn(valTb, 1);
        rowGrid.Children.Add(valTb);

        var rowBorder = new Border
        {
            Background = LogInspectorTheme.SubtleSurface(this),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8, 4, 8, 4),
            Child = rowGrid
        };
        ToolTipService.SetToolTip(rowBorder, $"Double-tap to copy '{key}' value");
        string capturedVal = value;
        rowBorder.DoubleTapped += (_, _) =>
        {
            _context.Workbench.CopyToClipboard(capturedVal);
            _context.Workbench.ShowNotification("Field Copied", $"Copied {key} to clipboard.", NotificationLevel.Info);
        };

        _fieldsContainer.Children.Add(rowBorder);
    }

    // ==================== INTERACTIONS & CROSS-EXTENSION HANDOFF ====================

    private void OnHistogramBucketClicked(LogHistogramBucket? bucket)
    {
        if (bucket is null)
        {
            _filter.BucketStartUtc = null;
            _filter.BucketEndUtc = null;
            _filter.BucketInclusiveEnd = false;
        }
        else
        {
            _filter.BucketStartUtc = bucket.StartUtc;
            _filter.BucketEndUtc = bucket.EndUtc;
            _filter.BucketInclusiveEnd = bucket.IsFinalBucket;
        }

        _currentPage = 0;
        RequeryAndRender();
    }

    private void TraceSelectedCorrelationId()
    {
        if (_selectedEntry is null || string.IsNullOrWhiteSpace(_selectedEntry.CorrelationId))
        {
            return;
        }

        string corr = _selectedEntry.CorrelationId;
        _filter.CorrelationIdFilter = corr;
        // Clear service & time filters so the user sees the ENTIRE distributed trace across all services!
        _filter.ServiceFilter = null;
        _filter.BucketStartUtc = null;
        _filter.BucketEndUtc = null;
        _filter.BucketInclusiveEnd = false;
        _currentPage = 0;

        RequeryAndRender();
        _context.Workbench.ShowNotification(
            "Correlation Trace Active",
            $"Showing {_lastResult.Entries.Count} entries for trace '{corr}' across all services.",
            NotificationLevel.Success);
    }

    private async Task GenerateJsonSchemaForSelectedAsync()
    {
        if (_selectedEntry is null)
        {
            return;
        }

        if (!_context.Commands.HasCommand(JsonSchemaFromTextCommand))
        {
            _context.Workbench.ShowNotification(
                "JSON Schema Builder Not Loaded",
                $"Enable the JSON Schema Builder extension to invoke '{JsonSchemaFromTextCommand}'.",
                NotificationLevel.Warning);
            return;
        }

        try
        {
            string entryJson = _selectedEntry.ToJsonString(indented: true);
            string schemaTitle = string.IsNullOrWhiteSpace(_selectedEntry.Service)
                ? $"LogLine{_selectedEntry.LineNumber}"
                : $"{_selectedEntry.Service}-log-entry";

            var payload = new Dictionary<string, object>
            {
                ["Title"] = schemaTitle,
                ["Json"] = entryJson,
                ["OpenInSplit"] = false
            };

            await _context.Commands.ExecuteCommandAsync(JsonSchemaFromTextCommand, payload);
        }
        catch (Exception ex)
        {
            _context.Logger.Error("LogInspector", "Failed to generate JSON Schema from log entry.", ex);
            _context.Workbench.ShowNotification("Schema Generation Error", ex.Message, NotificationLevel.Error);
        }
    }

    private void TogglePin(LogEntry entry)
    {
        entry.IsPinned = !entry.IsPinned;
        RequeryAndRender();
    }

    private void ToggleDetailDrawer()
    {
        _isDetailExpanded = !_isDetailExpanded;
        if (_isDetailExpanded)
        {
            _detailBodyGrid.Visibility = Visibility.Visible;
            _detailRowDef.Height = new GridLength(1.0, GridUnitType.Star);
            _detailRowDef.MinHeight = 190;
            _toggleDrawerBtn.Content = LogInspectorTheme.MakeIcon("\uE70D", 13);
        }
        else
        {
            _detailBodyGrid.Visibility = Visibility.Collapsed;
            _detailRowDef.MinHeight = 0;
            _detailRowDef.Height = GridLength.Auto;
            _toggleDrawerBtn.Content = LogInspectorTheme.MakeIcon("\uE70E", 13);
        }
    }

    private async Task ShowPasteLogDialogAsync()
    {
        if (XamlRoot is null)
        {
            return;
        }

        // Critical WinUI 3 rule: AcceptsReturn = true set BEFORE .Text
        TextBox inputBox = LogInspectorTheme.MakeMonospaceTextBox(
            "Paste JSONL, Serilog, Apache/IIS access logs, or plain-text stack traces here…",
            isReadOnly: false,
            minHeight: 240);
        inputBox.MaxHeight = 360;
        inputBox.MinWidth = 520;

        var dialog = new ContentDialog
        {
            Title = "Paste Log Stream",
            Content = inputBox,
            PrimaryButtonText = "Analyze Log",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot
        };

        ContentDialogResult result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary && !string.IsNullOrWhiteSpace(inputBox.Text))
        {
            LoadPastedLog($"Pasted Log ({DateTime.Now:HH:mm:ss})", inputBox.Text);
        }
    }

    private async Task ExportAsync(string format)
    {
        if (_lastResult.Entries.Count == 0)
        {
            _context.Workbench.ShowNotification("Nothing to Export", "No filtered log entries to export.", NotificationLevel.Warning);
            return;
        }

        (string content, string label, string singleDotExt) = format switch
        {
            "jsonl" => (LogQueryEngine.ExportJsonl(_lastResult.Entries), "JSON Lines Log", ".jsonl"),
            "csv" => (LogQueryEngine.ExportCsv(_lastResult.Entries), "CSV Spreadsheet", ".csv"),
            "md" => (LogQueryEngine.ExportMarkdown(_lastResult.Entries, _sourceTitle, _lastResult.Stats), "Markdown Report", ".md"),
            _ => (LogQueryEngine.ExportJsonl(_lastResult.Entries), "JSON Lines Log", ".jsonl")
        };

        try
        {
            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = $"log-inspector-export-{DateTime.Now:yyyyMMdd-HHmmss}"
            };
            // Critical WinUI 3 rule: single-dot extensions ONLY in FileSavePicker!
            picker.FileTypeChoices.Add(label, [singleDotExt]);

            if (_context.MainWindowHandle != IntPtr.Zero)
            {
                InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);
            }

            StorageFile? file = await picker.PickSaveFileAsync();
            if (file is null)
            {
                return;
            }

            await File.WriteAllTextAsync(file.Path, content);
            _context.Workbench.ShowNotification(
                "Export Complete",
                $"Exported {_lastResult.Entries.Count} log entries to '{file.Name}'.",
                NotificationLevel.Success);
        }
        catch (Exception ex)
        {
            _context.Logger.Error("LogInspector", "Failed to export logs.", ex);
            _context.Workbench.ShowNotification("Export Failed", ex.Message, NotificationLevel.Error);
        }
    }

    private void CopyFiltered(string format)
    {
        if (_lastResult.Entries.Count == 0)
        {
            _context.Workbench.ShowNotification("Nothing to Copy", "No filtered log entries to copy.", NotificationLevel.Warning);
            return;
        }

        string text = format == "md"
            ? LogQueryEngine.ExportMarkdown(_lastResult.Entries, _sourceTitle, _lastResult.Stats)
            : LogQueryEngine.ExportJsonl(_lastResult.Entries);

        _context.Workbench.CopyToClipboard(text);
        _context.Workbench.ShowNotification(
            "Copied Filtered Logs",
            $"Copied {_lastResult.Entries.Count} entries as {format.ToUpperInvariant()}.",
            NotificationLevel.Success);
    }

    // ==================== THEME & LAYOUT HELPERS ====================

    private void SyncFilterControlsFromState()
    {
        _suppressSearchChanged = true;
        _searchBox.Text = _filter.Query;
        _suppressSearchChanged = false;
        _regexToggle.IsChecked = _filter.UseRegex;
        _caseToggle.IsChecked = _filter.CaseSensitive;
        _pinnedToggle.IsChecked = _filter.PinnedOnly;
    }

    private void UpdateLiveTailVisuals()
    {
        bool live = IsLiveTailing;
        _livePulseDot.Background = live
            ? LogInspectorTheme.LiveGreenBrush(this)
            : LogInspectorTheme.SecondaryText(this);
        _livePulseDot.Opacity = live ? 1.0 : 0.45;
        _liveTailLabel.Foreground = live
            ? LogInspectorTheme.LiveGreenBrush(this)
            : LogInspectorTheme.PrimaryText(this);
    }

    private void ApplyTheme()
    {
        _topBarBorder.Background = LogInspectorTheme.CardBackground(this);
        _topBarBorder.BorderBrush = LogInspectorTheme.CardBorder(this);
        _sourceIcon.Foreground = LogInspectorTheme.AccentText(this);
        _sourceTitleText.Foreground = LogInspectorTheme.PrimaryText(this);
        _sourceKindBadge.Background = LogInspectorTheme.SubtleSurface(this);
        _sourceKindBadge.BorderBrush = LogInspectorTheme.CardBorder(this);
        _sourceKindBadgeText.Foreground = LogInspectorTheme.AccentText(this);
        _kpiLinesText.Foreground = LogInspectorTheme.SecondaryText(this);
        _kpiLatencyText.Foreground = LogInspectorTheme.SecondaryText(this);

        _filterBarBorder.Background = LogInspectorTheme.CardBackground(this);
        _filterBarBorder.BorderBrush = LogInspectorTheme.CardBorder(this);
        _filterErrorBanner.Background = LogInspectorTheme.SeverityBackground(this, LogSeverity.Error);
        _filterErrorBanner.BorderBrush = LogInspectorTheme.SeverityForeground(this, LogSeverity.Error);
        _filterErrorText.Foreground = LogInspectorTheme.SeverityForeground(this, LogSeverity.Error);

        _tableCardBorder.Background = LogInspectorTheme.CardBackground(this);
        _tableCardBorder.BorderBrush = LogInspectorTheme.CardBorder(this);
        _tableHeaderBorder.Background = LogInspectorTheme.SubtleSurface(this);
        _tableHeaderBorder.BorderBrush = LogInspectorTheme.DividerBrush(this);
        foreach (TextBlock h in _tableHeaderTexts)
        {
            h.Foreground = LogInspectorTheme.SecondaryText(this);
        }
        _emptyStateText.Foreground = LogInspectorTheme.SecondaryText(this);
        _pagingBar.Background = LogInspectorTheme.SubtleSurface(this);
        _pagingBar.BorderBrush = LogInspectorTheme.DividerBrush(this);
        _pagingInfoText.Foreground = LogInspectorTheme.SecondaryText(this);

        _detailCardBorder.Background = LogInspectorTheme.CardBackground(this);
        _detailCardBorder.BorderBrush = LogInspectorTheme.CardBorder(this);
        _detailHeaderBorder.Background = LogInspectorTheme.SubtleSurface(this);
        _detailHeaderBorder.BorderBrush = LogInspectorTheme.DividerBrush(this);
        _fieldsSectionLabel.Foreground = LogInspectorTheme.SecondaryText(this);

        _exceptionCardBorder.Background = LogInspectorTheme.SeverityBackground(this, LogSeverity.Error);
        _exceptionCardBorder.BorderBrush = LogInspectorTheme.SeverityForeground(this, LogSeverity.Error);
        _exceptionHeaderText.Foreground = LogInspectorTheme.SeverityForeground(this, LogSeverity.Error);

        UpdateLiveTailVisuals();
        RebuildActiveFilterChips();
        RebuildLogRows();
        UpdateDetailInspector();
    }

    private void NotifyHostStateChanged()
    {
        if (!_disposed)
        {
            _onStateChanged(this, GetStateSnapshot());
        }
    }

    private static Grid BuildTableColumnGrid(Thickness padding)
    {
        var grid = new Grid
        {
            ColumnSpacing = 8,
            Padding = padding
        };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });  // 0: #
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(86) });  // 1: Time
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });  // 2: Level
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(122) }); // 3: Service
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // 4: Message
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(68) });  // 5: Latency
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });  // 6: Pin
        return grid;
    }

    private void AddHeaderColumnText(Grid grid, int col, string text, HorizontalAlignment alignment = HorizontalAlignment.Left)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            CharacterSpacing = 50,
            HorizontalAlignment = alignment,
            VerticalAlignment = VerticalAlignment.Center
        };
        _tableHeaderTexts.Add(tb);
        Grid.SetColumn(tb, col);
        grid.Children.Add(tb);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        StopLiveTail();
    }
}
