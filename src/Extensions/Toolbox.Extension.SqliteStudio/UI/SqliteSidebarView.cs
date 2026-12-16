using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Toolbox.Extension.SqliteStudio.Core;

namespace Toolbox.Extension.SqliteStudio.UI;

/// <summary>
/// Pure-C# WinUI 3 Sidebar View for SQLite &amp; Data Studio.
/// Provides quick actions (Open DB, Create Demo DB, Import CSV, New Query),
/// active database overview + Refresh, live expandable Schema Explorer (Tables with row count
/// badges, PK/type column pills, quick query button; Views; Indexes), and Recent Databases.
/// </summary>
internal sealed class SqliteSidebarView : Grid
{
    private readonly SqliteStateStore _store;
    private readonly Action _onOpenDatabase;
    private readonly Action _onCreateDemoDb;
    private readonly Action _onImportCsv;
    private readonly Action _onNewQueryTab;
    private readonly Action _onRefreshSchema;
    private readonly Action<string> _onSelectRecentDatabase;
    private readonly Action<string, bool> _onRunSqlInWorkspace;

    private readonly Border _headerBorder;
    private readonly TextBlock _subtitleText;
    private readonly Border _activeDbCard;
    private readonly TextBlock _activeDbNameText;
    private readonly TextBlock _activeDbMetaText;
    private readonly Button _refreshBtn;

    private readonly TextBlock _tablesHeaderLabel;
    private readonly StackPanel _tablesPanel;
    private readonly TextBlock _viewsHeaderLabel;
    private readonly StackPanel _viewsPanel;
    private readonly TextBlock _indexesHeaderLabel;
    private readonly StackPanel _indexesPanel;
    private readonly StackPanel _recentPanel;
    private readonly List<TextBlock> _sectionLabels = new();

    private readonly HashSet<string> _expandedObjects = new(StringComparer.OrdinalIgnoreCase);
    private SqliteDatabaseInfo? _activeDbInfo;

    public SqliteSidebarView(
        SqliteStateStore store,
        Action onOpenDatabase,
        Action onCreateDemoDb,
        Action onImportCsv,
        Action onNewQueryTab,
        Action onRefreshSchema,
        Action<string> onSelectRecentDatabase,
        Action<string, bool> onRunSqlInWorkspace)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _onOpenDatabase = onOpenDatabase;
        _onCreateDemoDb = onCreateDemoDb;
        _onImportCsv = onImportCsv;
        _onNewQueryTab = onNewQueryTab;
        _onRefreshSchema = onRefreshSchema;
        _onSelectRecentDatabase = onSelectRecentDatabase;
        _onRunSqlInWorkspace = onRunSqlInWorkspace;

        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Subtitle banner
        _headerBorder = new Border
        {
            Padding = new Thickness(12, 4, 12, 8),
            BorderThickness = new Thickness(0, 0, 0, 1)
        };
        _subtitleText = new TextBlock
        {
            Text = "Browse SQLite schemas, run SQL queries & import CSV",
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap
        };
        _headerBorder.Child = _subtitleText;
        SetRow(_headerBorder, 0);
        Children.Add(_headerBorder);

        // Scrollable sidebar body
        var body = new StackPanel
        {
            Padding = new Thickness(12, 12, 12, 16),
            Spacing = 14
        };

        // 1. Quick Actions (2x2 clean grid so zero clipping in ~260px pane)
        var actionsSection = new StackPanel { Spacing = 6 };
        TextBlock actionsLabel = SqliteThemeHelper.MakeSectionLabel("Actions", this);
        _sectionLabels.Add(actionsLabel);
        actionsSection.Children.Add(actionsLabel);

        var row1 = new Grid { ColumnSpacing = 6 };
        row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        Button demoDbBtn = MakeCompactSidebarButton("\uE945", "Demo DB", accent: true, "Create & open instant SQLite playground database");
        demoDbBtn.Click += (_, _) => _onCreateDemoDb();
        SetColumn(demoDbBtn, 0);
        row1.Children.Add(demoDbBtn);

        Button openDbBtn = MakeCompactSidebarButton("\uE8E5", "Open DB", accent: false, "Open an existing .db / .sqlite / .sqlite3 database...");
        openDbBtn.Click += (_, _) => _onOpenDatabase();
        SetColumn(openDbBtn, 1);
        row1.Children.Add(openDbBtn);
        actionsSection.Children.Add(row1);

        var row2 = new Grid { ColumnSpacing = 6 };
        row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        Button importCsvBtn = MakeCompactSidebarButton("\uE8B5", "Import CSV", accent: false, "Import a CSV file into a typed SQLite table...");
        importCsvBtn.Click += (_, _) => _onImportCsv();
        SetColumn(importCsvBtn, 0);
        row2.Children.Add(importCsvBtn);

        Button newQueryBtn = MakeCompactSidebarButton("\uE710", "New Query", accent: false, "Open a new SQL query tab");
        newQueryBtn.Click += (_, _) => _onNewQueryTab();
        SetColumn(newQueryBtn, 1);
        row2.Children.Add(newQueryBtn);
        actionsSection.Children.Add(row2);

        body.Children.Add(actionsSection);

        // 2. Active Database Card + Refresh
        var activeSection = new StackPanel { Spacing = 6 };
        var activeHeader = new Grid();
        activeHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        activeHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        TextBlock activeLabel = SqliteThemeHelper.MakeSectionLabel("Active Database", this);
        _sectionLabels.Add(activeLabel);
        activeLabel.VerticalAlignment = VerticalAlignment.Center;
        SetColumn(activeLabel, 0);
        activeHeader.Children.Add(activeLabel);

        _refreshBtn = SqliteThemeHelper.MakeIconButton("\uE72C", "Refresh database schema & row counts", fontSize: 12);
        _refreshBtn.Padding = new Thickness(6, 3, 6, 3);
        _refreshBtn.Click += (_, _) => _onRefreshSchema();
        SetColumn(_refreshBtn, 1);
        activeHeader.Children.Add(_refreshBtn);
        activeSection.Children.Add(activeHeader);

        _activeDbCard = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 8, 10, 8)
        };
        var activeCardStack = new StackPanel { Spacing = 3 };
        var activeNameRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        activeNameRow.Children.Add(SqliteThemeHelper.MakeIcon("\uEE94", 13));
        _activeDbNameText = new TextBlock
        {
            Text = "No database open",
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        activeNameRow.Children.Add(_activeDbNameText);
        activeCardStack.Children.Add(activeNameRow);

        _activeDbMetaText = new TextBlock
        {
            Text = "Click Demo DB or Open DB to begin",
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap
        };
        activeCardStack.Children.Add(_activeDbMetaText);
        _activeDbCard.Child = activeCardStack;
        activeSection.Children.Add(_activeDbCard);
        body.Children.Add(activeSection);

        // 3. Schema Explorer: Tables
        var tablesSection = new StackPanel { Spacing = 6 };
        _tablesHeaderLabel = SqliteThemeHelper.MakeSectionLabel("Tables (0)", this);
        _sectionLabels.Add(_tablesHeaderLabel);
        tablesSection.Children.Add(_tablesHeaderLabel);

        _tablesPanel = new StackPanel { Spacing = 5 };
        tablesSection.Children.Add(_tablesPanel);
        body.Children.Add(tablesSection);

        // 4. Schema Explorer: Views
        var viewsSection = new StackPanel { Spacing = 6 };
        _viewsHeaderLabel = SqliteThemeHelper.MakeSectionLabel("Views (0)", this);
        _sectionLabels.Add(_viewsHeaderLabel);
        viewsSection.Children.Add(_viewsHeaderLabel);

        _viewsPanel = new StackPanel { Spacing = 5 };
        viewsSection.Children.Add(_viewsPanel);
        body.Children.Add(viewsSection);

        // 5. Schema Explorer: Indexes
        var indexesSection = new StackPanel { Spacing = 6 };
        _indexesHeaderLabel = SqliteThemeHelper.MakeSectionLabel("Indexes (0)", this);
        _sectionLabels.Add(_indexesHeaderLabel);
        indexesSection.Children.Add(_indexesHeaderLabel);

        _indexesPanel = new StackPanel { Spacing = 4 };
        indexesSection.Children.Add(_indexesPanel);
        body.Children.Add(indexesSection);

        // 6. Recent Databases
        var recentSection = new StackPanel { Spacing = 6 };
        TextBlock recentLabel = SqliteThemeHelper.MakeSectionLabel("Recent Databases", this);
        _sectionLabels.Add(recentLabel);
        recentSection.Children.Add(recentLabel);

        _recentPanel = new StackPanel { Spacing = 4 };
        recentSection.Children.Add(_recentPanel);
        body.Children.Add(recentSection);

        var scroll = new ScrollViewer
        {
            Content = body,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        SetRow(scroll, 1);
        Children.Add(scroll);

        _store.StateChanged += HandleStoreChanged;
        Loaded += (_, _) =>
        {
            ApplyThemeColors();
            RebuildAllPanels();
        };
        Unloaded += (_, _) => _store.StateChanged -= HandleStoreChanged;
        ActualThemeChanged += (_, _) =>
        {
            ApplyThemeColors();
            RebuildAllPanels();
        };
    }

    public void UpdateActiveDatabase(SqliteDatabaseInfo? dbInfo)
    {
        bool switchedDb = !string.Equals(_activeDbInfo?.FilePath, dbInfo?.FilePath, StringComparison.OrdinalIgnoreCase);
        _activeDbInfo = dbInfo;

        if (switchedDb)
        {
            _expandedObjects.Clear();
            // Expand the first table by default so columns, PK & type pills are visible immediately.
            if (dbInfo?.Tables.Count > 0)
            {
                _expandedObjects.Add("table:" + dbInfo.Tables[0].Name);
            }
        }

        RebuildAllPanels();
    }

    private void HandleStoreChanged()
    {
        DispatcherQueue?.TryEnqueue(RebuildRecentDatabases);
    }

    private void ApplyThemeColors()
    {
        _headerBorder.BorderBrush = SqliteThemeHelper.DividerBrush(this);
        _subtitleText.Foreground = SqliteThemeHelper.SecondaryText(this);
        _activeDbCard.Background = SqliteThemeHelper.CardBackground(this);
        _activeDbCard.BorderBrush = SqliteThemeHelper.CardBorder(this);
        _activeDbNameText.Foreground = SqliteThemeHelper.PrimaryText(this);
        _activeDbMetaText.Foreground = SqliteThemeHelper.SecondaryText(this);

        Brush sectionFg = SqliteThemeHelper.SecondaryText(this);
        foreach (TextBlock label in _sectionLabels)
        {
            label.Foreground = sectionFg;
        }
    }

    private void RebuildAllPanels()
    {
        RebuildActiveDatabaseCard();
        RebuildTablesPanel();
        RebuildViewsPanel();
        RebuildIndexesPanel();
        RebuildRecentDatabases();
    }

    private void RebuildActiveDatabaseCard()
    {
        if (_activeDbInfo is null)
        {
            _activeDbNameText.Text = "No database open";
            _activeDbMetaText.Text = "Click Demo DB or Open DB to explore tables & run SQL.";
            ToolTipService.SetToolTip(_activeDbCard, null);
            _refreshBtn.IsEnabled = false;
            return;
        }

        _refreshBtn.IsEnabled = true;
        _activeDbNameText.Text = _activeDbInfo.FileName;
        string sizeText = SqliteThemeHelper.FormatFileSize(_activeDbInfo.FileSizeBytes);
        string verText = string.IsNullOrWhiteSpace(_activeDbInfo.SqliteVersion)
            ? "SQLite"
            : $"SQLite {_activeDbInfo.SqliteVersion}";
        _activeDbMetaText.Text =
            $"{_activeDbInfo.Tables.Count} tables · {_activeDbInfo.Views.Count} views · {_activeDbInfo.Indexes.Count} idx · {sizeText}";
        ToolTipService.SetToolTip(
            _activeDbCard,
            $"{_activeDbInfo.FilePath}\n{verText} · {sizeText}");
    }

    private void RebuildTablesPanel()
    {
        _tablesPanel.Children.Clear();
        int count = _activeDbInfo?.Tables.Count ?? 0;
        _tablesHeaderLabel.Text = $"TABLES ({count})";

        if (_activeDbInfo is null || count == 0)
        {
            _tablesPanel.Children.Add(MakeMutedHint(_activeDbInfo is null ? "Open a database to browse tables." : "No user tables in this database."));
            return;
        }

        foreach (SqliteTableInfo table in _activeDbInfo.Tables)
        {
            _tablesPanel.Children.Add(BuildTableOrViewCard(table, isView: false));
        }
    }

    private void RebuildViewsPanel()
    {
        _viewsPanel.Children.Clear();
        int count = _activeDbInfo?.Views.Count ?? 0;
        _viewsHeaderLabel.Text = $"VIEWS ({count})";

        if (_activeDbInfo is null || count == 0)
        {
            _viewsPanel.Children.Add(MakeMutedHint("No views."));
            return;
        }

        foreach (SqliteTableInfo view in _activeDbInfo.Views)
        {
            _viewsPanel.Children.Add(BuildTableOrViewCard(view, isView: true));
        }
    }

    private UIElement BuildTableOrViewCard(SqliteTableInfo item, bool isView)
    {
        string expandKey = (isView ? "view:" : "table:") + item.Name;
        bool isExpanded = _expandedObjects.Contains(expandKey);

        var card = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Background = SqliteThemeHelper.CardBackground(this),
            BorderBrush = SqliteThemeHelper.CardBorder(this),
            Padding = new Thickness(6, 5, 6, 5)
        };

        var outer = new StackPanel { Spacing = 4 };

        // Header row: [Expand Button (chevron + icon + name + row badge)] [Play ▶ Query Button]
        var headerGrid = new Grid { ColumnSpacing = 4 };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var toggleContent = new Grid { ColumnSpacing = 5 };
        toggleContent.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toggleContent.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toggleContent.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toggleContent.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        FontIcon chevron = SqliteThemeHelper.MakeIcon(isExpanded ? "\uE70D" : "\uE76C", 9.5);
        chevron.Foreground = SqliteThemeHelper.SecondaryText(this);
        SetColumn(chevron, 0);
        toggleContent.Children.Add(chevron);

        FontIcon objIcon = SqliteThemeHelper.MakeIcon(isView ? "\uE890" : "\uE80A", 12);
        objIcon.Foreground = isView ? SqliteThemeHelper.WarningBrush(this) : SqliteThemeHelper.AccentText(this);
        SetColumn(objIcon, 1);
        toggleContent.Children.Add(objIcon);

        var nameText = new TextBlock
        {
            Text = item.Name,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = SqliteThemeHelper.PrimaryText(this),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        SetColumn(nameText, 2);
        toggleContent.Children.Add(nameText);

        string rowBadgeText = item.RowCount >= 0 ? item.RowCount.ToString("N0") : "?";
        Border countPill = SqliteThemeHelper.MakePillBadge(rowBadgeText, this, monospace: true);
        SetColumn(countPill, 3);
        toggleContent.Children.Add(countPill);

        var toggleBtn = new Button
        {
            Content = toggleContent,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(3, 3, 3, 3)
        };
        ToolTipService.SetToolTip(toggleBtn, $"{item.Name} ({item.Columns.Count} columns, {rowBadgeText} rows)\nClick to expand/collapse columns");
        toggleBtn.Click += (_, _) =>
        {
            if (!_expandedObjects.Add(expandKey))
            {
                _expandedObjects.Remove(expandKey);
            }

            if (isView)
            {
                RebuildViewsPanel();
            }
            else
            {
                RebuildTablesPanel();
            }
        };
        SetColumn(toggleBtn, 0);
        headerGrid.Children.Add(toggleBtn);

        string quoted = SqliteStudioService.QuoteIdentifier(item.Name);
        var playBtn = new Button
        {
            Content = SqliteThemeHelper.MakeIcon("\uE768", 11),
            Padding = new Thickness(6, 4, 6, 4),
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTipService.SetToolTip(playBtn, $"Run: SELECT * FROM {quoted} LIMIT 100;");
        playBtn.Click += (_, _) => _onRunSqlInWorkspace($"SELECT *\nFROM {quoted}\nLIMIT 100;", true);
        SetColumn(playBtn, 1);
        headerGrid.Children.Add(playBtn);

        outer.Children.Add(headerGrid);

        // Expandable column list with PK / NN / type pills
        if (isExpanded && item.Columns.Count > 0)
        {
            var colDivider = new Border
            {
                Height = 1,
                Background = SqliteThemeHelper.DividerBrush(this),
                Margin = new Thickness(2, 1, 2, 2)
            };
            outer.Children.Add(colDivider);

            var colsStack = new StackPanel { Spacing = 3, Margin = new Thickness(4, 0, 2, 2) };
            foreach (SqliteColumnInfo col in item.Columns)
            {
                colsStack.Children.Add(BuildColumnRow(col));
            }
            outer.Children.Add(colsStack);
        }

        card.Child = outer;
        return card;
    }

    private UIElement BuildColumnRow(SqliteColumnInfo col)
    {
        var row = new Grid { ColumnSpacing = 4 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var nameText = new TextBlock
        {
            Text = col.Name,
            FontSize = 11.5,
            FontFamily = SqliteThemeHelper.MonospaceFont,
            Foreground = SqliteThemeHelper.PrimaryText(this),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        SetColumn(nameText, 0);
        row.Children.Add(nameText);

        var pills = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 3,
            VerticalAlignment = VerticalAlignment.Center
        };

        if (col.IsPrimaryKey)
        {
            (Brush pkFg, Brush pkBg, Brush pkBorder) = SqliteThemeHelper.GetPrimaryKeyBrushes(this);
            pills.Children.Add(SqliteThemeHelper.MakePillBadge("PK", this, pkFg, pkBg, pkBorder, monospace: true));
        }

        string shortType = AbbreviateDataType(col.DataType);
        (Brush typeFg, Brush typeBg) = SqliteThemeHelper.GetTypePillBrushes(this, col.DataType);
        pills.Children.Add(SqliteThemeHelper.MakePillBadge(shortType, this, typeFg, typeBg, typeBg, monospace: true));

        SetColumn(pills, 1);
        row.Children.Add(pills);

        string tip = $"{col.Name}  {col.DataType}";
        if (col.IsPrimaryKey) tip += "  PRIMARY KEY";
        if (col.NotNull) tip += "  NOT NULL";
        if (!string.IsNullOrEmpty(col.DefaultValue)) tip += $"  DEFAULT {col.DefaultValue}";
        ToolTipService.SetToolTip(row, tip);

        return row;
    }

    private void RebuildIndexesPanel()
    {
        _indexesPanel.Children.Clear();
        int count = _activeDbInfo?.Indexes.Count ?? 0;
        _indexesHeaderLabel.Text = $"INDEXES ({count})";

        if (_activeDbInfo is null || count == 0)
        {
            _indexesPanel.Children.Add(MakeMutedHint("No custom indexes."));
            return;
        }

        foreach (SqliteIndexInfo idx in _activeDbInfo.Indexes)
        {
            var content = new Grid { ColumnSpacing = 5 };
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            FontIcon icon = SqliteThemeHelper.MakeIcon("\uE721", 11);
            icon.Foreground = SqliteThemeHelper.SecondaryText(this);
            SetColumn(icon, 0);
            content.Children.Add(icon);

            var labelStack = new StackPanel { Spacing = 0 };
            labelStack.Children.Add(new TextBlock
            {
                Text = idx.Name,
                FontSize = 11.5,
                FontFamily = SqliteThemeHelper.MonospaceFont,
                Foreground = SqliteThemeHelper.PrimaryText(this),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            labelStack.Children.Add(new TextBlock
            {
                Text = $"on {idx.TableName}",
                FontSize = 10.5,
                Foreground = SqliteThemeHelper.SecondaryText(this),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            SetColumn(labelStack, 1);
            content.Children.Add(labelStack);

            if (idx.IsUnique)
            {
                (Brush pkFg, Brush pkBg, Brush pkBorder) = SqliteThemeHelper.GetPrimaryKeyBrushes(this);
                Border uniq = SqliteThemeHelper.MakePillBadge("UNIQ", this, pkFg, pkBg, pkBorder, monospace: true);
                SetColumn(uniq, 2);
                content.Children.Add(uniq);
            }

            var btn = new Button
            {
                Content = content,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = SqliteThemeHelper.CardBackground(this),
                BorderBrush = SqliteThemeHelper.CardBorder(this),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 5, 8, 5)
            };
            ToolTipService.SetToolTip(btn, string.IsNullOrWhiteSpace(idx.Sql) ? $"{idx.Name} ON {idx.TableName}" : idx.Sql);
            btn.Click += (_, _) =>
            {
                string ddl = string.IsNullOrWhiteSpace(idx.Sql)
                    ? $"-- Index {idx.Name} on {idx.TableName}\nPRAGMA index_info({SqliteStudioService.QuoteIdentifier(idx.Name)});"
                    : $"-- Index DDL:\n-- {idx.Sql}\nPRAGMA index_info({SqliteStudioService.QuoteIdentifier(idx.Name)});";
                _onRunSqlInWorkspace(ddl, true);
            };

            _indexesPanel.Children.Add(btn);
        }
    }

    private void RebuildRecentDatabases()
    {
        _recentPanel.Children.Clear();
        IReadOnlyList<string> recents = _store.RecentDatabases;
        if (recents.Count == 0)
        {
            _recentPanel.Children.Add(MakeMutedHint("Opened databases will appear here."));
            return;
        }

        foreach (string path in recents)
        {
            bool isActive = string.Equals(_activeDbInfo?.FilePath, path, StringComparison.OrdinalIgnoreCase);
            bool exists = File.Exists(path);
            string fileName = Path.GetFileName(path);

            var content = new Grid { ColumnSpacing = 6 };
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            FontIcon icon = SqliteThemeHelper.MakeIcon("\uEE94", 11.5);
            icon.Foreground = isActive ? SqliteThemeHelper.AccentText(this) : SqliteThemeHelper.SecondaryText(this);
            SetColumn(icon, 0);
            content.Children.Add(icon);

            var textStack = new StackPanel { Spacing = 0 };
            textStack.Children.Add(new TextBlock
            {
                Text = fileName,
                FontSize = 12,
                FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = exists ? SqliteThemeHelper.PrimaryText(this) : SqliteThemeHelper.SecondaryText(this),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            textStack.Children.Add(new TextBlock
            {
                Text = exists ? (Path.GetDirectoryName(path) ?? string.Empty) : "File moved or deleted",
                FontSize = 10.5,
                Foreground = SqliteThemeHelper.SecondaryText(this),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            SetColumn(textStack, 1);
            content.Children.Add(textStack);

            var btn = new Button
            {
                Content = content,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = isActive ? SqliteThemeHelper.SubtleSurface(this) : SqliteThemeHelper.CardBackground(this),
                BorderBrush = isActive ? SqliteThemeHelper.AccentBrush(this) : SqliteThemeHelper.CardBorder(this),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 5, 8, 5)
            };
            ToolTipService.SetToolTip(btn, path);
            string capturedPath = path;
            btn.Click += (_, _) => _onSelectRecentDatabase(capturedPath);
            _recentPanel.Children.Add(btn);
        }
    }

    private TextBlock MakeMutedHint(string message) => new()
    {
        Text = message,
        FontSize = 11.5,
        Foreground = SqliteThemeHelper.SecondaryText(this),
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(2, 0, 2, 0)
    };

    private static Button MakeCompactSidebarButton(string glyph, string label, bool accent, string tooltip)
    {
        Button button = SqliteThemeHelper.MakeIconTextButton(
            glyph,
            label,
            accent: accent,
            tooltip: tooltip,
            padding: new Thickness(8, 5, 8, 5));
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        return button;
    }

    private static string AbbreviateDataType(string? dataType)
    {
        if (string.IsNullOrWhiteSpace(dataType))
        {
            return "ANY";
        }

        string upper = dataType.Trim().ToUpperInvariant();
        if (upper.StartsWith("INTEGER")) return "INT";
        if (upper.StartsWith("VARCHAR") || upper.StartsWith("NVARCHAR") || upper.StartsWith("CHARACTER")) return "TEXT";
        if (upper.StartsWith("DOUBLE") || upper.StartsWith("FLOAT")) return "REAL";
        return upper.Length > 7 ? upper[..7] : upper;
    }
}
