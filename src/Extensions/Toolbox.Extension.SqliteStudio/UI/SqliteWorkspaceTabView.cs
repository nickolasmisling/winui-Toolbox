using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Toolbox.Contracts;
using Toolbox.Extension.SqliteStudio.Core;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI.Core;
using WinRT.Interop;

namespace Toolbox.Extension.SqliteStudio.UI;

/// <summary>
/// Pure-C# WinUI 3 main tab view for SQLite &amp; Data Studio.
/// Features active DB bar, quick actions (Demo DB, Open DB, Import CSV, Run Query Ctrl+Enter, Snippets, History),
/// monospace SQL editor, results filter + JSON/CSV/Markdown export + prominent cross-extension
/// "Generate JSON Schema" button, and a scrollable multi-column data table with distinct NULL pills
/// and row click-to-copy JSON.
/// </summary>
internal sealed class SqliteWorkspaceTabView : Grid
{
    private const string JsonSchemaGenerateFromTextCommand = "jsonSchema.generateFromJsonText";
    private const int RowsPerPage = 150;

    private readonly IExtensionContext _context;
    private readonly SqliteStudioService _service;
    private readonly SqliteStateStore _store;
    private readonly Func<Task> _onOpenDatabaseRequested;
    private readonly Func<Task> _onCreateDemoDbRequested;
    private readonly Func<Task> _onImportCsvRequested;
    private readonly Func<Task> _onDatabaseMutated;

    // Top bar controls
    private readonly Border _topBarBorder;
    private readonly Border _dbBadgeBorder;
    private readonly TextBlock _dbBadgeNameText;
    private readonly TextBlock _dbBadgeMetaText;
    private readonly Button _runBtn;
    private readonly Button _cancelBtn;
    private readonly DropDownButton _snippetsBtn;
    private readonly DropDownButton _historyBtn;
    private readonly Border _shortcutPill;
    private readonly TextBlock _shortcutPillText;

    // SQL editor controls
    private readonly Border _editorCard;
    private readonly Border _editorHeaderBorder;
    private readonly TextBlock _editorHeaderLabel;
    private readonly TextBlock _editorHintText;
    private readonly TextBox _sqlEditor;

    // Results pane controls
    private readonly Border _resultsCard;
    private readonly Border _resultsToolbarBorder;
    private readonly Border _metricsPill;
    private readonly TextBlock _metricsText;
    private readonly TextBox _filterBox;
    private readonly Button _exportJsonBtn;
    private readonly Button _exportCsvBtn;
    private readonly Button _exportMdBtn;
    private readonly Button _generateSchemaBtn;
    private readonly ScrollViewer _resultsScroll;
    private readonly StackPanel _resultsHostPanel;
    private readonly Border _footerBar;
    private readonly TextBlock _footerInfoText;
    private readonly Button _prevPageBtn;
    private readonly Button _nextPageBtn;
    private readonly TextBlock _pageInfoText;

    private SqliteDatabaseInfo? _activeDbInfo;
    private SqlQueryResult? _lastResult;
    private List<IReadOnlyList<object?>> _filteredRows = new();
    private CancellationTokenSource? _queryCts;
    private int _currentPage;
    private int _selectedRowGlobalIndex = -1;
    private bool _isLoaded;
    private bool _pendingAutoRun;

    public SqliteWorkspaceTabView(
        IExtensionContext context,
        SqliteStudioService service,
        SqliteStateStore store,
        SqliteDatabaseInfo? initialDbInfo,
        string initialSql,
        bool autoRunOnLoad,
        Func<Task> onOpenDatabaseRequested,
        Func<Task> onCreateDemoDbRequested,
        Func<Task> onImportCsvRequested,
        Func<Task> onDatabaseMutated)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _activeDbInfo = initialDbInfo;
        _pendingAutoRun = autoRunOnLoad;
        _onOpenDatabaseRequested = onOpenDatabaseRequested;
        _onCreateDemoDbRequested = onCreateDemoDbRequested;
        _onImportCsvRequested = onImportCsvRequested;
        _onDatabaseMutated = onDatabaseMutated;

        Padding = new Thickness(12, 10, 12, 10);
        RowSpacing = 10;
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(175, GridUnitType.Pixel) });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // ==================== ROW 0: TOP WORKSPACE & QUERY TOOLBAR ====================
        _topBarBorder = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 8, 10, 8)
        };

        var topBarRows = new StackPanel { Spacing = 8 };

        // Row 0a: Active DB badge + DB actions
        var dbRow = new Grid { ColumnSpacing = 8 };
        dbRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        dbRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _dbBadgeBorder = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(9, 4, 9, 4),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center
        };
        var dbBadgeStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, VerticalAlignment = VerticalAlignment.Center };
        dbBadgeStack.Children.Add(SqliteThemeHelper.MakeIcon("\uEE94", 13));
        _dbBadgeNameText = new TextBlock
        {
            Text = "No database selected",
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        dbBadgeStack.Children.Add(_dbBadgeNameText);
        _dbBadgeMetaText = new TextBlock
        {
            Text = string.Empty,
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center
        };
        dbBadgeStack.Children.Add(_dbBadgeMetaText);
        _dbBadgeBorder.Child = dbBadgeStack;
        SetColumn(_dbBadgeBorder, 0);
        dbRow.Children.Add(_dbBadgeBorder);

        var dbActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };

        Button demoBtn = SqliteThemeHelper.MakeIconTextButton("\uE945", "Demo DB", accent: false, "Create & open instant SQLite playground database");
        demoBtn.Click += async (_, _) => await _onCreateDemoDbRequested();
        dbActions.Children.Add(demoBtn);

        Button openBtn = SqliteThemeHelper.MakeIconTextButton("\uE8E5", "Open DB", accent: false, "Open an existing .db / .sqlite / .sqlite3 database...");
        openBtn.Click += async (_, _) => await _onOpenDatabaseRequested();
        dbActions.Children.Add(openBtn);

        Button importCsvBtn = SqliteThemeHelper.MakeIconTextButton("\uE8B5", "Import CSV", accent: false, "Import a CSV file into a typed SQLite table...");
        importCsvBtn.Click += async (_, _) => await _onImportCsvRequested();
        dbActions.Children.Add(importCsvBtn);

        Button saveSqlBtn = SqliteThemeHelper.MakeIconButton("\uE74E", "Save SQL script (.sql)...");
        saveSqlBtn.Click += async (_, _) => await SaveSqlScriptAsync();
        dbActions.Children.Add(saveSqlBtn);

        SetColumn(dbActions, 1);
        dbRow.Children.Add(dbActions);
        topBarRows.Children.Add(dbRow);

        // Row 0b: Query execution actions (Run, Cancel, Snippets, History, Clear)
        var queryRow = new Grid { ColumnSpacing = 8 };
        queryRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        queryRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var queryLeft = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };

        _runBtn = SqliteThemeHelper.MakeIconTextButton("\uE768", "Run Query", accent: true, "Execute SQL query (Ctrl+Enter)");
        _runBtn.Click += async (_, _) => await ExecuteCurrentQueryAsync();
        queryLeft.Children.Add(_runBtn);

        _cancelBtn = SqliteThemeHelper.MakeIconTextButton("\uE711", "Cancel", accent: false, "Cancel running query");
        _cancelBtn.Visibility = Visibility.Collapsed;
        _cancelBtn.Click += (_, _) => CancelRunningQuery();
        queryLeft.Children.Add(_cancelBtn);

        _snippetsBtn = new DropDownButton
        {
            Content = MakeDropDownLabel("\uE943", "Snippets"),
            Padding = new Thickness(9, 5, 9, 5)
        };
        ToolTipService.SetToolTip(_snippetsBtn, "Insert a ready-to-run SQL snippet");
        queryLeft.Children.Add(_snippetsBtn);

        _historyBtn = new DropDownButton
        {
            Content = MakeDropDownLabel("\uE81C", "History"),
            Padding = new Thickness(9, 5, 9, 5)
        };
        ToolTipService.SetToolTip(_historyBtn, "Load a recently executed SQL query");
        queryLeft.Children.Add(_historyBtn);

        Button clearBtn = SqliteThemeHelper.MakeIconTextButton("\uE74D", "Clear", accent: false, "Clear SQL editor");
        queryLeft.Children.Add(clearBtn);

        SetColumn(queryLeft, 0);
        queryRow.Children.Add(queryLeft);

        _shortcutPill = SqliteThemeHelper.MakePillBadge("Ctrl+Enter to Run", this, monospace: true);
        _shortcutPillText = (TextBlock)_shortcutPill.Child;
        SetColumn(_shortcutPill, 1);
        queryRow.Children.Add(_shortcutPill);

        topBarRows.Children.Add(queryRow);
        _topBarBorder.Child = topBarRows;
        SetRow(_topBarBorder, 0);
        Children.Add(_topBarBorder);

        // ==================== ROW 1: MONOSPACE SQL EDITOR ====================
        _editorCard = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1)
        };
        var editorGrid = new Grid();
        editorGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        editorGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _editorHeaderBorder = new Border
        {
            Padding = new Thickness(10, 5, 10, 5),
            BorderThickness = new Thickness(0, 0, 0, 1)
        };
        var editorHeaderGrid = new Grid();
        editorHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        editorHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _editorHeaderLabel = SqliteThemeHelper.MakeSectionLabel("SQL Editor", this);
        SetColumn(_editorHeaderLabel, 0);
        editorHeaderGrid.Children.Add(_editorHeaderLabel);

        _editorHintText = new TextBlock
        {
            Text = "Multi-statement SQL supported · Preview capped at 1,000 rows",
            FontSize = 11
        };
        SetColumn(_editorHintText, 1);
        editorHeaderGrid.Children.Add(_editorHintText);

        _editorHeaderBorder.Child = editorHeaderGrid;
        SetRow(_editorHeaderBorder, 0);
        editorGrid.Children.Add(_editorHeaderBorder);

        // CRITICAL WinUI 3 Rule: Set AcceptsReturn = true BEFORE setting .Text!
        _sqlEditor = new TextBox
        {
            AcceptsReturn = true,
            FontFamily = SqliteThemeHelper.MonospaceFont,
            FontSize = 13,
            TextWrapping = TextWrapping.NoWrap,
            PlaceholderText = "SELECT * FROM tasks LIMIT 100;",
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0, 0, 8, 8),
            Padding = new Thickness(10, 8, 10, 8),
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        ScrollViewer.SetVerticalScrollBarVisibility(_sqlEditor, ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(_sqlEditor, ScrollBarVisibility.Auto);
        _sqlEditor.Text = initialSql ?? string.Empty;
        _sqlEditor.KeyDown += HandleSqlEditorKeyDown;
        clearBtn.Click += (_, _) => _sqlEditor.Text = string.Empty;

        SetRow(_sqlEditor, 1);
        editorGrid.Children.Add(_sqlEditor);
        _editorCard.Child = editorGrid;
        SetRow(_editorCard, 1);
        Children.Add(_editorCard);

        // ==================== ROW 2: RESULTS TOOLBAR & DATA TABLE ====================
        _resultsCard = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1)
        };
        var resultsGrid = new Grid();
        resultsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        resultsGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        resultsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Results Toolbar (2 compact strips so nothing ever clips even at narrow widths)
        _resultsToolbarBorder = new Border
        {
            Padding = new Thickness(10, 7, 10, 7),
            BorderThickness = new Thickness(0, 0, 0, 1)
        };

        var resultsToolbarStack = new StackPanel { Spacing = 6 };

        var resRow1 = new Grid { ColumnSpacing = 8 };
        resRow1.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        resRow1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        resRow1.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _metricsPill = new Border
        {
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(8, 3, 8, 3),
            VerticalAlignment = VerticalAlignment.Center
        };
        _metricsText = new TextBlock
        {
            Text = "Ready · Press Run Query",
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        _metricsPill.Child = _metricsText;
        SetColumn(_metricsPill, 0);
        resRow1.Children.Add(_metricsPill);

        _filterBox = new TextBox
        {
            PlaceholderText = "Filter result rows...",
            MinWidth = 140,
            MaxWidth = 260,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 12,
            Padding = new Thickness(8, 4, 8, 4)
        };
        _filterBox.TextChanged += (_, _) =>
        {
            if (_isLoaded)
            {
                ApplyRowFilter(resetPage: true);
            }
        };
        SetColumn(_filterBox, 1);
        resRow1.Children.Add(_filterBox);

        var exportActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };

        _exportJsonBtn = SqliteThemeHelper.MakeIconTextButton("\uE943", "JSON", accent: false, "Export query results to JSON (.json)...", new Thickness(8, 4, 8, 4));
        _exportJsonBtn.IsEnabled = false;
        _exportJsonBtn.Click += async (_, _) => await ExportResultsToFileAsync(SqlExportFormat.Json);
        exportActions.Children.Add(_exportJsonBtn);

        _exportCsvBtn = SqliteThemeHelper.MakeIconTextButton("\uE80A", "CSV", accent: false, "Export query results to CSV (.csv)...", new Thickness(8, 4, 8, 4));
        _exportCsvBtn.IsEnabled = false;
        _exportCsvBtn.Click += async (_, _) => await ExportResultsToFileAsync(SqlExportFormat.Csv);
        exportActions.Children.Add(_exportCsvBtn);

        _exportMdBtn = SqliteThemeHelper.MakeIconTextButton("\uE8A5", "Markdown", accent: false, "Export query results to Markdown table (.md)...", new Thickness(8, 4, 8, 4));
        _exportMdBtn.IsEnabled = false;
        _exportMdBtn.Click += async (_, _) => await ExportResultsToFileAsync(SqlExportFormat.Markdown);
        exportActions.Children.Add(_exportMdBtn);

        _generateSchemaBtn = SqliteThemeHelper.MakeIconTextButton(
            "\uE945",
            "Generate JSON Schema",
            accent: true,
            "Infer a JSON Schema from these query results in JSON Schema Builder",
            new Thickness(9, 4, 9, 4));
        _generateSchemaBtn.IsEnabled = false;
        _generateSchemaBtn.Click += async (_, _) => await HandleGenerateJsonSchemaAsync();
        exportActions.Children.Add(_generateSchemaBtn);

        SetColumn(exportActions, 2);
        resRow1.Children.Add(exportActions);
        resultsToolbarStack.Children.Add(resRow1);

        _resultsToolbarBorder.Child = resultsToolbarStack;
        SetRow(_resultsToolbarBorder, 0);
        resultsGrid.Children.Add(_resultsToolbarBorder);

        // Scrollable Results Data Table area
        _resultsHostPanel = new StackPanel { Padding = new Thickness(0) };
        _resultsScroll = new ScrollViewer
        {
            Content = _resultsHostPanel,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        SetRow(_resultsScroll, 1);
        resultsGrid.Children.Add(_resultsScroll);

        // Footer Bar (row click-to-copy hint + pagination)
        _footerBar = new Border
        {
            Padding = new Thickness(10, 5, 10, 5),
            BorderThickness = new Thickness(0, 1, 0, 0)
        };
        var footerGrid = new Grid();
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _footerInfoText = new TextBlock
        {
            Text = "Tip: Click any row to copy it as JSON.",
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        SetColumn(_footerInfoText, 0);
        footerGrid.Children.Add(_footerInfoText);

        var pagerStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        _prevPageBtn = SqliteThemeHelper.MakeIconButton("\uE76B", "Previous page", 11);
        _prevPageBtn.Padding = new Thickness(6, 3, 6, 3);
        _prevPageBtn.Visibility = Visibility.Collapsed;
        _prevPageBtn.Click += (_, _) =>
        {
            if (_currentPage > 0)
            {
                _currentPage--;
                RenderResultsTable();
            }
        };
        pagerStack.Children.Add(_prevPageBtn);

        _pageInfoText = new TextBlock
        {
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed
        };
        pagerStack.Children.Add(_pageInfoText);

        _nextPageBtn = SqliteThemeHelper.MakeIconButton("\uE76C", "Next page", 11);
        _nextPageBtn.Padding = new Thickness(6, 3, 6, 3);
        _nextPageBtn.Visibility = Visibility.Collapsed;
        _nextPageBtn.Click += (_, _) =>
        {
            int totalPages = Math.Max(1, (_filteredRows.Count + RowsPerPage - 1) / RowsPerPage);
            if (_currentPage + 1 < totalPages)
            {
                _currentPage++;
                RenderResultsTable();
            }
        };
        pagerStack.Children.Add(_nextPageBtn);

        SetColumn(pagerStack, 1);
        footerGrid.Children.Add(pagerStack);
        _footerBar.Child = footerGrid;
        SetRow(_footerBar, 2);
        resultsGrid.Children.Add(_footerBar);

        _resultsCard.Child = resultsGrid;
        SetRow(_resultsCard, 2);
        Children.Add(_resultsCard);

        _store.StateChanged += HandleStoreStateChanged;
        Loaded += HandleLoaded;
        Unloaded += (_, _) =>
        {
            _store.StateChanged -= HandleStoreStateChanged;
            CancelRunningQuery();
        };
        ActualThemeChanged += (_, _) =>
        {
            ApplyThemeColors();
            RenderResultsView();
        };
    }

    public void SetActiveDatabase(SqliteDatabaseInfo? dbInfo)
    {
        _activeDbInfo = dbInfo;
        UpdateDatabaseBadge();
        RebuildSnippetsFlyout();
    }

    public async Task LoadSqlAndExecuteAsync(string sql, bool executeImmediately)
    {
        _sqlEditor.Text = sql;
        if (executeImmediately)
        {
            await ExecuteCurrentQueryAsync();
        }
    }

    public void CancelRunningQuery()
    {
        try
        {
            _queryCts?.Cancel();
        }
        catch
        {
            // Ignore cancellation races.
        }
    }

    private async void HandleLoaded(object sender, RoutedEventArgs e)
    {
        _isLoaded = true;
        ApplyThemeColors();
        UpdateDatabaseBadge();
        RebuildSnippetsFlyout();
        RebuildHistoryFlyout();

        if (_pendingAutoRun && _activeDbInfo is not null && !string.IsNullOrWhiteSpace(_sqlEditor.Text))
        {
            _pendingAutoRun = false;
            await ExecuteCurrentQueryAsync();
        }
        else if (_lastResult is null)
        {
            RenderEmptyPlaceholder();
        }
    }

    private void HandleStoreStateChanged()
    {
        DispatcherQueue?.TryEnqueue(RebuildHistoryFlyout);
    }

    private async void HandleSqlEditorKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            CoreVirtualKeyStates ctrlState = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control);
            if ((ctrlState & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down)
            {
                e.Handled = true;
                await ExecuteCurrentQueryAsync();
            }
        }
    }

    private void ApplyThemeColors()
    {
        Brush cardBg = SqliteThemeHelper.CardBackground(this);
        Brush cardBorder = SqliteThemeHelper.CardBorder(this);
        Brush divider = SqliteThemeHelper.DividerBrush(this);
        Brush primary = SqliteThemeHelper.PrimaryText(this);
        Brush secondary = SqliteThemeHelper.SecondaryText(this);

        _topBarBorder.Background = cardBg;
        _topBarBorder.BorderBrush = cardBorder;
        _dbBadgeBorder.Background = SqliteThemeHelper.SubtleSurface(this);
        _dbBadgeBorder.BorderBrush = cardBorder;
        _dbBadgeNameText.Foreground = primary;
        _dbBadgeMetaText.Foreground = secondary;
        _shortcutPill.Background = SqliteThemeHelper.SubtleSurface(this);
        _shortcutPill.BorderBrush = cardBorder;
        _shortcutPillText.Foreground = secondary;

        _editorCard.Background = cardBg;
        _editorCard.BorderBrush = cardBorder;
        _editorHeaderBorder.BorderBrush = divider;
        _editorHeaderBorder.Background = SqliteThemeHelper.LayerBackground(this);
        _editorHeaderLabel.Foreground = secondary;
        _editorHintText.Foreground = secondary;

        _resultsCard.Background = cardBg;
        _resultsCard.BorderBrush = cardBorder;
        _resultsToolbarBorder.BorderBrush = divider;
        _resultsToolbarBorder.Background = SqliteThemeHelper.LayerBackground(this);

        _footerBar.BorderBrush = divider;
        _footerBar.Background = SqliteThemeHelper.LayerBackground(this);
        _footerInfoText.Foreground = secondary;
        _pageInfoText.Foreground = secondary;

        UpdateMetricsPillStyle();
    }

    private void UpdateDatabaseBadge()
    {
        if (_activeDbInfo is null)
        {
            _dbBadgeNameText.Text = "No database open";
            _dbBadgeMetaText.Text = "— click Demo DB or Open DB";
            ToolTipService.SetToolTip(_dbBadgeBorder, "No SQLite database selected");
            return;
        }

        _dbBadgeNameText.Text = _activeDbInfo.FileName;
        string tablesLabel = _activeDbInfo.Tables.Count == 1 ? "1 table" : $"{_activeDbInfo.Tables.Count} tables";
        _dbBadgeMetaText.Text = $"· {tablesLabel} · {SqliteThemeHelper.FormatFileSize(_activeDbInfo.FileSizeBytes)}";
        ToolTipService.SetToolTip(
            _dbBadgeBorder,
            $"{_activeDbInfo.FilePath}\nSQLite {_activeDbInfo.SqliteVersion}");
    }

    private void RebuildSnippetsFlyout()
    {
        var flyout = new MenuFlyout();
        foreach (SqlSnippet snippet in SqliteStudioService.GetBuiltInSnippets(_activeDbInfo))
        {
            var item = new MenuFlyoutItem { Text = snippet.Name };
            ToolTipService.SetToolTip(item, snippet.Description);
            SqlSnippet captured = snippet;
            item.Click += async (_, _) =>
            {
                _sqlEditor.Text = captured.Sql;
                if (_activeDbInfo is not null)
                {
                    await ExecuteCurrentQueryAsync();
                }
            };
            flyout.Items.Add(item);
        }
        _snippetsBtn.Flyout = flyout;
    }

    private void RebuildHistoryFlyout()
    {
        var flyout = new MenuFlyout();
        IReadOnlyList<SqliteHistoryEntry> history = _store.QueryHistory;

        if (history.Count == 0)
        {
            flyout.Items.Add(new MenuFlyoutItem
            {
                Text = "No recent queries yet",
                IsEnabled = false
            });
        }
        else
        {
            foreach (SqliteHistoryEntry entry in history.Take(15))
            {
                string oneLine = entry.Sql.Replace("\r\n", " ").Replace("\n", " ").Trim();
                if (oneLine.Length > 58)
                {
                    oneLine = oneLine[..58] + "…";
                }

                string statusMark = entry.Succeeded ? "✓" : "✕";
                var item = new MenuFlyoutItem
                {
                    Text = $"{statusMark} {oneLine}  ({entry.ElapsedMs} ms)"
                };
                ToolTipService.SetToolTip(item, $"{entry.DatabaseName}\n{entry.Sql}");
                string capturedSql = entry.Sql;
                item.Click += (_, _) => _sqlEditor.Text = capturedSql;
                flyout.Items.Add(item);
            }

            flyout.Items.Add(new MenuFlyoutSeparator());
            var clearItem = new MenuFlyoutItem { Text = "Clear Query History" };
            clearItem.Click += (_, _) => _store.ClearQueryHistory();
            flyout.Items.Add(clearItem);
        }

        _historyBtn.Flyout = flyout;
    }

    private async Task ExecuteCurrentQueryAsync()
    {
        if (_activeDbInfo is null)
        {
            _context.Workbench.ShowNotification(
                "No Database Open",
                "Open a SQLite database or click Demo DB first.",
                NotificationLevel.Warning);
            return;
        }

        string sql = _sqlEditor.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(sql))
        {
            _context.Workbench.ShowNotification(
                "Empty Query",
                "Enter a SQL statement to execute.",
                NotificationLevel.Info);
            return;
        }

        CancelRunningQuery();
        _queryCts = new CancellationTokenSource();
        CancellationToken ct = _queryCts.Token;

        _runBtn.IsEnabled = false;
        _cancelBtn.Visibility = Visibility.Visible;
        _metricsText.Text = "Running query...";
        UpdateMetricsPillStyle(isRunning: true);

        string dbPath = _activeDbInfo.FilePath;
        string dbName = _activeDbInfo.FileName;

        SqlQueryResult result;
        try
        {
            result = await Task.Run(
                () => _service.ExecuteQueryAsync(dbPath, sql, SqliteStudioService.DefaultMaxRows, ct),
                ct);
        }
        catch (OperationCanceledException)
        {
            result = new SqlQueryResult
            {
                ExecutedSql = sql,
                ErrorMessage = "Query cancelled."
            };
        }
        finally
        {
            _runBtn.IsEnabled = true;
            _cancelBtn.Visibility = Visibility.Collapsed;
        }

        _lastResult = result;
        _selectedRowGlobalIndex = -1;
        _store.RecordQueryExecution(dbName, result);

        bool canExport = result.IsSuccess && result.IsSelectResult && result.Columns.Count > 0;
        _exportJsonBtn.IsEnabled = canExport;
        _exportCsvBtn.IsEnabled = canExport;
        _exportMdBtn.IsEnabled = canExport;
        _generateSchemaBtn.IsEnabled = canExport && result.Rows.Count > 0;

        _metricsText.Text = result.SummaryText;
        UpdateMetricsPillStyle();

        ApplyRowFilter(resetPage: true);

        // If the query executed DDL/DML successfully, refresh schema & row counts in sidebar + status bar.
        if (result.IsSuccess && LooksLikeSchemaOrDataMutation(sql))
        {
            await _onDatabaseMutated();
        }
    }

    private void UpdateMetricsPillStyle(bool isRunning = false)
    {
        if (isRunning || _lastResult is null)
        {
            _metricsPill.Background = SqliteThemeHelper.SubtleSurface(this);
            _metricsText.Foreground = SqliteThemeHelper.SecondaryText(this);
            return;
        }

        (Brush fg, Brush bg) = SqliteThemeHelper.GetStatusToneBrushes(
            this,
            isSuccess: _lastResult.IsSuccess,
            isWarning: _lastResult.WasTruncated);
        _metricsPill.Background = bg;
        _metricsText.Foreground = fg;
    }

    private void ApplyRowFilter(bool resetPage)
    {
        if (resetPage)
        {
            _currentPage = 0;
        }

        if (_lastResult is null || !_lastResult.IsSuccess || !_lastResult.IsSelectResult)
        {
            _filteredRows = new List<IReadOnlyList<object?>>();
            RenderResultsView();
            return;
        }

        string needle = _filterBox.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(needle))
        {
            _filteredRows = _lastResult.Rows.ToList();
        }
        else
        {
            _filteredRows = _lastResult.Rows
                .Where(row => row.Any(cell =>
                {
                    string display = cell is null || cell is DBNull
                        ? "NULL"
                        : SqliteStudioService.FormatCellValue(cell);
                    return display.Contains(needle, StringComparison.OrdinalIgnoreCase);
                }))
                .ToList();
        }

        RenderResultsView();
    }

    private void RenderResultsView()
    {
        if (_lastResult is null)
        {
            RenderEmptyPlaceholder();
            return;
        }

        if (!_lastResult.IsSuccess)
        {
            RenderErrorCard(_lastResult.ErrorMessage ?? "Query failed.");
            return;
        }

        if (!_lastResult.IsSelectResult)
        {
            RenderNonQueryCard(_lastResult);
            return;
        }

        RenderResultsTable();
    }

    private void RenderEmptyPlaceholder()
    {
        _resultsHostPanel.Children.Clear();
        HidePager();
        _footerInfoText.Text = "Tip: Click any row to copy it as JSON, or press Ctrl+Enter to execute SQL.";

        var panel = new StackPanel
        {
            Padding = new Thickness(24, 32, 24, 32),
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        FontIcon icon = SqliteThemeHelper.MakeIcon("\uEE94", 26);
        icon.Foreground = SqliteThemeHelper.SecondaryText(this);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        panel.Children.Add(icon);

        panel.Children.Add(new TextBlock
        {
            Text = "Run a SQL query to inspect results",
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = SqliteThemeHelper.PrimaryText(this),
            HorizontalAlignment = HorizontalAlignment.Center
        });
        panel.Children.Add(new TextBlock
        {
            Text = "Click ▶ next to any table in the sidebar, choose a snippet, or press Ctrl+Enter.",
            FontSize = 12,
            Foreground = SqliteThemeHelper.SecondaryText(this),
            HorizontalAlignment = HorizontalAlignment.Center
        });

        _resultsHostPanel.Children.Add(panel);
    }

    private void RenderErrorCard(string errorMessage)
    {
        _resultsHostPanel.Children.Clear();
        HidePager();
        _footerInfoText.Text = "SQLite returned an error. Review your SQL syntax or table names and try again.";

        (Brush errFg, Brush errBg) = SqliteThemeHelper.GetStatusToneBrushes(this, isSuccess: false);
        var card = new Border
        {
            Margin = new Thickness(14),
            Padding = new Thickness(14, 12, 14, 12),
            CornerRadius = new CornerRadius(8),
            Background = errBg,
            BorderBrush = errFg,
            BorderThickness = new Thickness(1)
        };

        var stack = new StackPanel { Spacing = 6 };
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        FontIcon icon = SqliteThemeHelper.MakeIcon("\uEA39", 16);
        icon.Foreground = errFg;
        titleRow.Children.Add(icon);
        titleRow.Children.Add(new TextBlock
        {
            Text = "Query Execution Error",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = errFg
        });
        stack.Children.Add(titleRow);

        stack.Children.Add(new TextBlock
        {
            Text = errorMessage,
            FontFamily = SqliteThemeHelper.MonospaceFont,
            FontSize = 12.5,
            Foreground = SqliteThemeHelper.PrimaryText(this),
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true
        });

        card.Child = stack;
        _resultsHostPanel.Children.Add(card);
    }

    private void RenderNonQueryCard(SqlQueryResult result)
    {
        _resultsHostPanel.Children.Clear();
        HidePager();
        _footerInfoText.Text = "Schema explorer refreshed automatically.";

        (Brush okFg, Brush okBg) = SqliteThemeHelper.GetStatusToneBrushes(this, isSuccess: true);
        var card = new Border
        {
            Margin = new Thickness(14),
            Padding = new Thickness(14, 12, 14, 12),
            CornerRadius = new CornerRadius(8),
            Background = okBg,
            BorderBrush = okFg,
            BorderThickness = new Thickness(1)
        };

        var stack = new StackPanel { Spacing = 5 };
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        FontIcon icon = SqliteThemeHelper.MakeIcon("\uE73E", 16);
        icon.Foreground = okFg;
        titleRow.Children.Add(icon);
        titleRow.Children.Add(new TextBlock
        {
            Text = "Statement Executed Successfully",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = okFg
        });
        stack.Children.Add(titleRow);

        stack.Children.Add(new TextBlock
        {
            Text = $"{result.RowsAffected:N0} row(s) affected in {result.ElapsedMs} ms.",
            FontSize = 12.5,
            Foreground = SqliteThemeHelper.PrimaryText(this)
        });

        card.Child = stack;
        _resultsHostPanel.Children.Add(card);
    }

    private void RenderResultsTable()
    {
        _resultsHostPanel.Children.Clear();
        if (_lastResult is null || _lastResult.Columns.Count == 0)
        {
            RenderEmptyPlaceholder();
            return;
        }

        IReadOnlyList<string> columns = _lastResult.Columns;
        int totalOriginal = _lastResult.Rows.Count;
        int totalFiltered = _filteredRows.Count;

        if (totalFiltered == 0)
        {
            HidePager();
            string emptyMsg = totalOriginal == 0
                ? $"Query succeeded with 0 rows returned ({_lastResult.ElapsedMs} ms)."
                : $"No rows match filter \"{_filterBox.Text}\" (out of {totalOriginal:N0} rows).";
            _footerInfoText.Text = emptyMsg;

            _resultsHostPanel.Children.Add(new TextBlock
            {
                Text = emptyMsg,
                Margin = new Thickness(16, 24, 16, 24),
                FontSize = 12.5,
                Foreground = SqliteThemeHelper.SecondaryText(this)
            });
            return;
        }

        int totalPages = Math.Max(1, (totalFiltered + RowsPerPage - 1) / RowsPerPage);
        _currentPage = Math.Clamp(_currentPage, 0, totalPages - 1);
        int startIndex = _currentPage * RowsPerPage;
        int pageCount = Math.Min(RowsPerPage, totalFiltered - startIndex);

        // Compute clean uniform column widths across header + visible sample rows
        double[] colWidths = ComputeColumnWidths(columns, _filteredRows, startIndex, pageCount);
        const double gutterWidth = 46;

        Brush divider = SqliteThemeHelper.DividerBrush(this);
        Brush primaryFg = SqliteThemeHelper.PrimaryText(this);
        Brush secondaryFg = SqliteThemeHelper.SecondaryText(this);

        // Header strip
        var headerRowBorder = new Border
        {
            Background = SqliteThemeHelper.TableHeaderBackground(this),
            BorderBrush = divider,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(4, 6, 4, 6)
        };
        var headerStack = new StackPanel { Orientation = Orientation.Horizontal };

        headerStack.Children.Add(new Border
        {
            Width = gutterWidth,
            Padding = new Thickness(6, 0, 6, 0),
            Child = new TextBlock
            {
                Text = "#",
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                FontFamily = SqliteThemeHelper.MonospaceFont,
                Foreground = secondaryFg,
                HorizontalAlignment = HorizontalAlignment.Right
            }
        });

        for (int c = 0; c < columns.Count; c++)
        {
            var colHeader = new Border
            {
                Width = colWidths[c],
                Padding = new Thickness(8, 0, 8, 0),
                BorderBrush = divider,
                BorderThickness = new Thickness(1, 0, 0, 0),
                Child = new TextBlock
                {
                    Text = columns[c],
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = primaryFg,
                    TextTrimming = TextTrimming.CharacterEllipsis
                }
            };
            ToolTipService.SetToolTip(colHeader, columns[c]);
            headerStack.Children.Add(colHeader);
        }

        headerRowBorder.Child = headerStack;
        _resultsHostPanel.Children.Add(headerRowBorder);

        // Data rows
        for (int i = 0; i < pageCount; i++)
        {
            int globalIdx = startIndex + i;
            IReadOnlyList<object?> rowValues = _filteredRows[globalIdx];
            bool isSelected = globalIdx == _selectedRowGlobalIndex;

            var rowStack = new StackPanel { Orientation = Orientation.Horizontal };

            // Row number gutter
            rowStack.Children.Add(new Border
            {
                Width = gutterWidth,
                Padding = new Thickness(6, 4, 6, 4),
                Child = new TextBlock
                {
                    Text = (globalIdx + 1).ToString(),
                    FontSize = 11,
                    FontFamily = SqliteThemeHelper.MonospaceFont,
                    Foreground = secondaryFg,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center
                }
            });

            for (int c = 0; c < columns.Count; c++)
            {
                object? val = c < rowValues.Count ? rowValues[c] : null;
                UIElement cellContent = BuildCellContent(val, primaryFg);

                var cellBorder = new Border
                {
                    Width = colWidths[c],
                    Padding = new Thickness(8, 4, 8, 4),
                    BorderBrush = divider,
                    BorderThickness = new Thickness(1, 0, 0, 0),
                    Child = cellContent
                };

                if (val is not null && val is not DBNull)
                {
                    string fullText = SqliteStudioService.FormatCellValue(val);
                    if (fullText.Length > 28)
                    {
                        ToolTipService.SetToolTip(cellBorder, fullText.Length > 600 ? fullText[..600] + "…" : fullText);
                    }
                }

                rowStack.Children.Add(cellBorder);
            }

            var rowBorder = new Border
            {
                Background = isSelected
                    ? SqliteThemeHelper.SelectedRowBackground(this)
                    : SqliteThemeHelper.ZebraRowBackground(this, i % 2 == 1),
                BorderBrush = divider,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(4, 1, 4, 1),
                Child = rowStack
            };

            int capturedIdx = globalIdx;
            IReadOnlyList<object?> capturedRow = rowValues;
            ToolTipService.SetToolTip(rowBorder, $"Row #{globalIdx + 1} — click to copy row as JSON");
            rowBorder.Tapped += (_, _) => HandleRowClicked(capturedIdx, columns, capturedRow);

            _resultsHostPanel.Children.Add(rowBorder);
        }

        // Update footer & pager
        string filterSummary = totalFiltered == totalOriginal
            ? $"Showing {startIndex + 1}–{startIndex + pageCount} of {totalOriginal:N0} rows"
            : $"Showing {startIndex + 1}–{startIndex + pageCount} of {totalFiltered:N0} filtered rows ({totalOriginal:N0} total)";
        _footerInfoText.Text = $"{filterSummary} · Click any row to copy as JSON";

        if (totalPages > 1)
        {
            _prevPageBtn.Visibility = Visibility.Visible;
            _nextPageBtn.Visibility = Visibility.Visible;
            _pageInfoText.Visibility = Visibility.Visible;
            _prevPageBtn.IsEnabled = _currentPage > 0;
            _nextPageBtn.IsEnabled = _currentPage + 1 < totalPages;
            _pageInfoText.Text = $"Page {_currentPage + 1} / {totalPages}";
        }
        else
        {
            HidePager();
        }
    }

    private UIElement BuildCellContent(object? value, Brush primaryFg)
    {
        if (value is null || value is DBNull)
        {
            return SqliteThemeHelper.MakeNullPill(this);
        }

        if (value is byte[] bytes)
        {
            (Brush fg, Brush bg) = SqliteThemeHelper.GetTypePillBrushes(this, "BLOB");
            return SqliteThemeHelper.MakePillBadge($"BLOB ({bytes.Length:N0} B)", this, fg, bg, bg, monospace: true);
        }

        bool isNumeric = value is long or int or short or byte or double or float or decimal;
        string display = SqliteStudioService.FormatCellValue(value).Replace("\r\n", " ").Replace("\n", " ");

        return new TextBlock
        {
            Text = display,
            FontSize = 12,
            FontFamily = isNumeric ? SqliteThemeHelper.MonospaceFont : FontFamily.XamlAutoFontFamily,
            Foreground = primaryFg,
            HorizontalAlignment = isNumeric ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1
        };
    }

    private void HandleRowClicked(int globalIdx, IReadOnlyList<string> columns, IReadOnlyList<object?> row)
    {
        _selectedRowGlobalIndex = globalIdx;
        string rowJson = SqliteStudioService.ExportRowToJson(columns, row, indented: true);
        _context.Workbench.CopyToClipboard(rowJson);
        _footerInfoText.Text = $"Copied Row #{globalIdx + 1} as JSON to clipboard.";
        RenderResultsTable();
    }

    private void HidePager()
    {
        _prevPageBtn.Visibility = Visibility.Collapsed;
        _nextPageBtn.Visibility = Visibility.Collapsed;
        _pageInfoText.Visibility = Visibility.Collapsed;
    }

    private async Task ExportResultsToFileAsync(SqlExportFormat format)
    {
        if (_lastResult is null || !_lastResult.IsSuccess || !_lastResult.IsSelectResult)
        {
            return;
        }

        // Export filtered rows if a filter is active, otherwise all result rows
        var exportSource = new SqlQueryResult
        {
            Columns = _lastResult.Columns,
            Rows = _filteredRows.Count > 0 ? _filteredRows : _lastResult.Rows,
            IsSelectResult = true
        };

        string content = SqliteStudioService.ExportResults(exportSource, format);
        string dbStem = _activeDbInfo is not null
            ? Path.GetFileNameWithoutExtension(_activeDbInfo.FileName)
            : "query_results";

        try
        {
            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = $"{dbStem}_results"
            };

            switch (format)
            {
                case SqlExportFormat.Json:
                    picker.FileTypeChoices.Add("JSON File", new List<string> { ".json" });
                    break;
                case SqlExportFormat.Csv:
                    picker.FileTypeChoices.Add("CSV File", new List<string> { ".csv" });
                    break;
                case SqlExportFormat.Markdown:
                    picker.FileTypeChoices.Add("Markdown File", new List<string> { ".md" });
                    break;
            }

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
                $"Exported {format.ToString().ToUpperInvariant()}",
                $"Saved {exportSource.Rows.Count:N0} row(s) to '{file.Name}'.",
                NotificationLevel.Success);
        }
        catch (Exception ex)
        {
            _context.Logger.Error("SqliteStudio", $"Failed to export query results as {format}.", ex);
            _context.Workbench.ShowNotification("Export Failed", ex.Message, NotificationLevel.Error);
        }
    }

    private async Task SaveSqlScriptAsync()
    {
        string sql = _sqlEditor.Text ?? string.Empty;
        if (string.IsNullOrWhiteSpace(sql))
        {
            _context.Workbench.ShowNotification("Nothing to Save", "SQL editor is empty.", NotificationLevel.Info);
            return;
        }

        try
        {
            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = "query"
            };
            picker.FileTypeChoices.Add("SQL Script", new List<string> { ".sql" });

            if (_context.MainWindowHandle != IntPtr.Zero)
            {
                InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);
            }

            StorageFile? file = await picker.PickSaveFileAsync();
            if (file is null)
            {
                return;
            }

            await File.WriteAllTextAsync(file.Path, sql);
            _context.Workbench.ShowNotification("SQL Saved", $"Saved script to '{file.Name}'.", NotificationLevel.Success);
        }
        catch (Exception ex)
        {
            _context.Logger.Error("SqliteStudio", "Failed to save SQL script.", ex);
            _context.Workbench.ShowNotification("Save Failed", ex.Message, NotificationLevel.Error);
        }
    }

    private async Task HandleGenerateJsonSchemaAsync()
    {
        if (_lastResult is null || !_lastResult.IsSuccess || !_lastResult.IsSelectResult || _lastResult.Rows.Count == 0)
        {
            return;
        }

        if (!_context.Commands.HasCommand(JsonSchemaGenerateFromTextCommand))
        {
            _context.Workbench.ShowNotification(
                "JSON Schema Builder Unavailable",
                "Enable the JSON Schema Builder extension to infer schemas directly from SQL query results.",
                NotificationLevel.Warning);
            return;
        }

        var exportSource = new SqlQueryResult
        {
            Columns = _lastResult.Columns,
            Rows = _filteredRows.Count > 0 ? _filteredRows : _lastResult.Rows,
            IsSelectResult = true
        };

        string json = SqliteStudioService.ExportToJson(exportSource, indented: true);
        string title = _activeDbInfo is not null
            ? $"{Path.GetFileNameWithoutExtension(_activeDbInfo.FileName)} query"
            : "SQLite Query Results";

        try
        {
            var payload = new Dictionary<string, object>
            {
                ["json"] = json,
                ["title"] = title,
                ["openInSplit"] = false
            };

            await _context.Commands.ExecuteCommandAsync(JsonSchemaGenerateFromTextCommand, payload);
        }
        catch (Exception ex)
        {
            _context.Logger.Error("SqliteStudio", "Failed to invoke JSON Schema Builder command.", ex);
            _context.Workbench.ShowNotification("Schema Generation Failed", ex.Message, NotificationLevel.Error);
        }
    }

    private static double[] ComputeColumnWidths(
        IReadOnlyList<string> columns,
        IReadOnlyList<IReadOnlyList<object?>> rows,
        int startIndex,
        int pageCount)
    {
        var widths = new double[columns.Count];
        int sampleCount = Math.Min(pageCount, 40);

        for (int c = 0; c < columns.Count; c++)
        {
            int maxChars = Math.Max(columns[c].Length + 2, 6);
            for (int r = 0; r < sampleCount; r++)
            {
                IReadOnlyList<object?> row = rows[startIndex + r];
                object? val = c < row.Count ? row[c] : null;
                int len = val is null || val is DBNull ? 6 : SqliteStudioService.FormatCellValue(val).Length;
                if (len > maxChars)
                {
                    maxChars = len;
                }
            }

            // Approximate ~7.6px per char + 24px cell padding, clamped cleanly.
            widths[c] = Math.Clamp(maxChars * 7.6 + 24, 88, 280);
        }

        return widths;
    }

    private static bool LooksLikeSchemaOrDataMutation(string sql)
    {
        string upper = sql.ToUpperInvariant();
        return upper.Contains("CREATE ") ||
               upper.Contains("DROP ") ||
               upper.Contains("ALTER ") ||
               upper.Contains("INSERT ") ||
               upper.Contains("UPDATE ") ||
               upper.Contains("DELETE ") ||
               upper.Contains("REPLACE ");
    }

    private static StackPanel MakeDropDownLabel(string glyph, string text)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        panel.Children.Add(SqliteThemeHelper.MakeIcon(glyph, 13));
        panel.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        });
        return panel;
    }
}
