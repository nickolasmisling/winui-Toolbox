using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Toolbox.Contracts;
using Toolbox.Extension.DataStudio.Core;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using WinRT.Interop;

namespace Toolbox.Extension.DataStudio.UI;

internal enum DataStudioMode
{
    Converter = 0,
    JsonPath = 1,
    TableExport = 2
}

internal enum TableExportFormat
{
    SqlInsert = 0,
    Markdown = 1,
    Csv = 2,
    Json = 3
}

/// <summary>
/// Pure-C# WinUI 3 main workspace tab for Data Studio with 3 integrated modes:
/// 1. Format Converter (JSON ↔ YAML ↔ XML ↔ TOML ↔ CSV, Sort Keys, Minify, Schema &amp; Diff handoff)
/// 2. JSONPath &amp; Interactive JSON Tree Explorer (live filter predicates &amp; click-to-copy JSONPath)
/// 3. Table &amp; SQL Export (filterable grid, column profiling strip, SQL INSERT / Markdown / CSV / JSON)
/// </summary>
internal sealed class DataStudioTabView : UserControl
{
    private const string JsonSchemaFromTextCommand = "jsonSchema.generateFromJsonText";
    private const string DevToolsDiffFilesCommand = "devTools.diffFiles";
    private const string DevToolsDiffCommand = "devTools.diff";
    private const int DefaultTableRowCap = 300;
    private const int DefaultTreeNodeCap = 800;

    private readonly IExtensionContext _context;
    private readonly Action<string>? _onStatusChanged;

    private DataStudioMode _activeMode = DataStudioMode.Converter;
    private TableExportFormat _exportFormat = TableExportFormat.SqlInsert;
    private string _documentTitle = "E-Commerce Orders JSON";
    private string? _sourceFilePath;
    private bool _suppressUpdates;
    private bool _showAllTableRows;

    private ConversionResult? _lastConversion;
    private JsonPathResult? _lastQueryResult;
    private TabularDataset? _baseTable;
    private TabularDataset? _filteredTable;
    private IReadOnlyList<string> _exampleQueries = Array.Empty<string>();
    private readonly HashSet<string> _collapsedTreePaths = new(StringComparer.Ordinal);
    private string _selectedTreePath = "$";

    // Top bar & mode tabs
    private readonly Border _topBarBorder;
    private readonly TextBlock _titleText;
    private readonly StackPanel _headerBadgeHost;
    private readonly Dictionary<DataStudioMode, (Button Button, Border Indicator, Grid Panel)> _modeTabs = new();

    // Mode 1: Format Converter controls
    private readonly ComboBox _sourceFormatCombo;
    private readonly ComboBox _targetFormatCombo;
    private readonly CheckBox _sortKeysCheck;
    private readonly CheckBox _minifyCheck;
    private readonly StackPanel _converterStatsBar;
    private readonly Border _converterErrorBanner;
    private readonly TextBlock _converterErrorText;
    private readonly TextBlock _sourceEditorLabel;
    private readonly TextBlock _outputEditorLabel;
    private readonly TextBox _sourceEditor;
    private readonly TextBox _outputEditor;

    // Mode 2: JSONPath & Tree Explorer controls
    private readonly TextBox _queryBox;
    private readonly StackPanel _matchBadgeHost;
    private readonly StackPanel _exampleChipsPanel;
    private readonly Border _queryErrorBanner;
    private readonly TextBlock _queryErrorText;
    private readonly Border _treeCard;
    private readonly Border _treeHeaderBar;
    private readonly TextBlock _treeHeaderLabel;
    private readonly Border _selectedPathBar;
    private readonly TextBlock _selectedPathText;
    private readonly StackPanel _treeRowsPanel;
    private readonly TextBlock _matchesHeaderLabel;
    private readonly StackPanel _matchedPathsStrip;
    private readonly TextBox _matchesOutputBox;

    // Mode 3: Table & SQL Export controls
    private readonly TextBox _tableNameBox;
    private readonly TextBox _tableFilterBox;
    private readonly StackPanel _tableStatsBadgeHost;
    private readonly CheckBox _includeCreateTableCheck;
    private readonly Dictionary<TableExportFormat, Button> _exportFormatButtons = new();
    private readonly StackPanel _columnStatsPanel;
    private readonly Border _tableCard;
    private readonly Border _tableHeaderBar;
    private readonly StackPanel _tableRowsPanel;
    private readonly TextBlock _exportPreviewLabel;
    private readonly TextBox _exportPreviewBox;

    public DataStudioTabView(IExtensionContext context, Action<string>? onStatusChanged = null)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _onStatusChanged = onStatusChanged;

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Mode tab bar
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Mode content

        // ==================== TOP MODE BAR ====================
        var topBarGrid = new Grid { ColumnSpacing = 10 };
        topBarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topBarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var tabStrip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        Grid converterPanel = BuildConverterModePanel(
            out _sourceFormatCombo,
            out _targetFormatCombo,
            out _sortKeysCheck,
            out _minifyCheck,
            out _converterStatsBar,
            out _converterErrorBanner,
            out _converterErrorText,
            out _sourceEditorLabel,
            out _outputEditorLabel,
            out _sourceEditor,
            out _outputEditor);

        Grid jsonPathPanel = BuildJsonPathModePanel(
            out _queryBox,
            out _matchBadgeHost,
            out _exampleChipsPanel,
            out _queryErrorBanner,
            out _queryErrorText,
            out _treeCard,
            out _treeHeaderBar,
            out _treeHeaderLabel,
            out _selectedPathBar,
            out _selectedPathText,
            out _treeRowsPanel,
            out _matchesHeaderLabel,
            out _matchedPathsStrip,
            out _matchesOutputBox);

        Grid tablePanel = BuildTableModePanel(
            out _tableNameBox,
            out _tableFilterBox,
            out _tableStatsBadgeHost,
            out _includeCreateTableCheck,
            out _columnStatsPanel,
            out _tableCard,
            out _tableHeaderBar,
            out _tableRowsPanel,
            out _exportPreviewLabel,
            out _exportPreviewBox);

        RegisterModeTab(tabStrip, DataStudioMode.Converter, "\uE8AB", "Format Converter", converterPanel);
        RegisterModeTab(tabStrip, DataStudioMode.JsonPath, "\uE721", "JSONPath & Tree Explorer", jsonPathPanel);
        RegisterModeTab(tabStrip, DataStudioMode.TableExport, "\uE8EC", "Table & SQL Export", tablePanel);

        var tabStripScroll = new ScrollViewer
        {
            Content = tabStrip,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetColumn(tabStripScroll, 0);
        topBarGrid.Children.Add(tabStripScroll);

        var rightHeader = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        _titleText = new TextBlock
        {
            Text = _documentTitle,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 240
        };
        _headerBadgeHost = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        rightHeader.Children.Add(_titleText);
        rightHeader.Children.Add(_headerBadgeHost);
        Grid.SetColumn(rightHeader, 1);
        topBarGrid.Children.Add(rightHeader);

        _topBarBorder = new Border
        {
            Padding = new Thickness(12, 6, 12, 0),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = topBarGrid
        };
        Grid.SetRow(_topBarBorder, 0);
        root.Children.Add(_topBarBorder);

        // Mode content container
        var contentHost = new Grid();
        contentHost.Children.Add(converterPanel);
        contentHost.Children.Add(jsonPathPanel);
        contentHost.Children.Add(tablePanel);
        Grid.SetRow(contentHost, 1);
        root.Children.Add(contentHost);

        Content = root;

        ActualThemeChanged += (_, _) => ApplyTheme();
        Loaded += (_, _) =>
        {
            ApplyTheme();
            NotifyStatusBar();
        };

        // Load realistic starter preset immediately (explicitly invoking conversion, tree, query & table)
        LoadPreset(DataStudioPresets.FindById("ecommerce-orders"), DataStudioMode.Converter);
    }

    public void SwitchMode(DataStudioMode mode)
    {
        _activeMode = mode;
        foreach (KeyValuePair<DataStudioMode, (Button Button, Border Indicator, Grid Panel)> entry in _modeTabs)
        {
            bool active = entry.Key == mode;
            entry.Value.Panel.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            entry.Value.Indicator.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            entry.Value.Button.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }

        if (mode == DataStudioMode.JsonPath)
        {
            RefreshJsonPathAndTree();
        }
        else if (mode == DataStudioMode.TableExport)
        {
            RefreshTableAndExport();
        }

        ApplyTheme();
        NotifyStatusBar();
    }

    public void LoadPreset(
        DataStudioPreset preset,
        DataStudioMode? targetMode = null,
        DataFormat? overrideTargetFormat = null)
    {
        _documentTitle = preset.Name;
        _sourceFilePath = null;
        _exampleQueries = preset.ExampleQueries;
        _collapsedTreePaths.Clear();
        _selectedTreePath = "$";
        _showAllTableRows = false;

        _suppressUpdates = true;
        try
        {
            _titleText.Text = _documentTitle;
            SelectSourceFormat(null); // Auto-detect
            SelectTargetFormat(overrideTargetFormat ?? preset.DefaultTargetFormat);
            _sourceEditor.Text = preset.SampleContent;
            _queryBox.Text = preset.ExampleQueries.Count > 0 ? preset.ExampleQueries[0] : "$";
            _tableNameBox.Text = preset.DefaultTableName;
            _tableFilterBox.Text = string.Empty;
        }
        finally
        {
            _suppressUpdates = false;
        }

        RunConversion();
        RebuildExampleQueryChips();
        RefreshJsonPathAndTree();
        RefreshTableAndExport();

        if (targetMode.HasValue)
        {
            SwitchMode(targetMode.Value);
        }
        else
        {
            ApplyTheme();
            NotifyStatusBar();
        }
    }

    public void LoadFileContent(string filePath, string content, DataStudioMode? targetMode = null)
    {
        string fileName = Path.GetFileName(filePath);
        DataFormat detected = DataFormatDetector.Detect(content, fileName);
        DataFormat defaultTarget = detected == DataFormat.Json ? DataFormat.Yaml : DataFormat.Json;

        _documentTitle = fileName;
        _sourceFilePath = filePath;
        _collapsedTreePaths.Clear();
        _selectedTreePath = "$";
        _showAllTableRows = false;

        _suppressUpdates = true;
        try
        {
            _titleText.Text = _documentTitle;
            SelectSourceFormat(null); // Auto
            SelectTargetFormat(defaultTarget);
            _sourceEditor.Text = content ?? string.Empty;
            _queryBox.Text = "$";
            _tableNameBox.Text = TabularDataService.SanitizeSqlIdentifier(Path.GetFileNameWithoutExtension(fileName), "records");
            _tableFilterBox.Text = string.Empty;
        }
        finally
        {
            _suppressUpdates = false;
        }

        RunConversion();
        _exampleQueries = BuildDynamicExampleQueries(_lastConversion?.CanonicalNode);
        if (_exampleQueries.Count > 1)
        {
            _suppressUpdates = true;
            _queryBox.Text = _exampleQueries[0];
            _suppressUpdates = false;
        }

        RebuildExampleQueryChips();
        RefreshJsonPathAndTree();
        RefreshTableAndExport();

        if (targetMode.HasValue)
        {
            SwitchMode(targetMode.Value);
        }
        else
        {
            ApplyTheme();
            NotifyStatusBar();
        }
    }

    // ==================== MODE 1: FORMAT CONVERTER UI ====================

    private Grid BuildConverterModePanel(
        out ComboBox sourceFormatCombo,
        out ComboBox targetFormatCombo,
        out CheckBox sortKeysCheck,
        out CheckBox minifyCheck,
        out StackPanel converterStatsBar,
        out Border errorBanner,
        out TextBlock errorText,
        out TextBlock sourceLabel,
        out TextBlock outputLabel,
        out TextBox sourceEditor,
        out TextBox outputEditor)
    {
        var panel = new Grid
        {
            Padding = new Thickness(12),
            RowSpacing = 8
        };
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Format bar
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Actions & stats bar
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Error banner
        panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Split editors

        // Row 0: Source -> Target format controls
        var fmtBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };

        fmtBar.Children.Add(new TextBlock
        {
            Text = "Source:",
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        });

        sourceFormatCombo = new ComboBox { MinWidth = 112 };
        sourceFormatCombo.Items.Add(new ComboBoxItem { Content = "Auto", Tag = null });
        foreach (DataFormat f in Enum.GetValues<DataFormat>())
        {
            sourceFormatCombo.Items.Add(new ComboBoxItem { Content = f.GetDisplayName(), Tag = f });
        }
        sourceFormatCombo.SelectedIndex = 0;
        sourceFormatCombo.SelectionChanged += (_, _) =>
        {
            if (!_suppressUpdates) OnConverterInputChanged();
        };
        fmtBar.Children.Add(sourceFormatCombo);

        Button btnSwap = DataStudioTheme.MakeIconTextButton("\uE8AB", "⇄ Swap", tooltip: "Move converted output to input and swap formats");
        btnSwap.Click += (_, _) => SwapConverterPanes();
        fmtBar.Children.Add(btnSwap);

        fmtBar.Children.Add(new TextBlock
        {
            Text = "Target:",
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        });

        targetFormatCombo = new ComboBox { MinWidth = 104 };
        foreach (DataFormat f in Enum.GetValues<DataFormat>())
        {
            targetFormatCombo.Items.Add(new ComboBoxItem { Content = f.GetDisplayName(), Tag = f });
        }
        targetFormatCombo.SelectedIndex = 1; // YAML
        targetFormatCombo.SelectionChanged += (_, _) =>
        {
            if (!_suppressUpdates) RunConversion();
        };
        fmtBar.Children.Add(targetFormatCombo);

        sortKeysCheck = new CheckBox { Content = "Sort Keys", MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
        sortKeysCheck.Checked += (_, _) => { if (!_suppressUpdates) RunConversion(); };
        sortKeysCheck.Unchecked += (_, _) => { if (!_suppressUpdates) RunConversion(); };
        fmtBar.Children.Add(sortKeysCheck);

        minifyCheck = new CheckBox { Content = "Minify", MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
        minifyCheck.Checked += (_, _) => { if (!_suppressUpdates) RunConversion(); };
        minifyCheck.Unchecked += (_, _) => { if (!_suppressUpdates) RunConversion(); };
        fmtBar.Children.Add(minifyCheck);

        Button btnConvert = DataStudioTheme.MakeIconTextButton("\uE768", "Convert", accent: true, tooltip: "Run conversion now (also updates live)");
        btnConvert.Click += (_, _) => OnConverterInputChanged();
        fmtBar.Children.Add(btnConvert);

        var fmtBarScroll = new ScrollViewer
        {
            Content = fmtBar,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(fmtBarScroll, 0);
        panel.Children.Add(fmtBarScroll);

        // Row 1: Action buttons + Cross-Extension Integrations + Stats pills
        var actionsBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };

        Button btnCopyOut = DataStudioTheme.MakeIconTextButton("\uE8C8", "Copy Output", tooltip: "Copy converted output to clipboard");
        btnCopyOut.Click += (_, _) => CopyText(_outputEditor.Text, "Converted output");
        actionsBar.Children.Add(btnCopyOut);

        Button btnSaveOut = DataStudioTheme.MakeIconTextButton("\uE74E", "Save File…", tooltip: "Save converted output to a file");
        btnSaveOut.Click += async (_, _) => await SaveConverterOutputAsync();
        actionsBar.Children.Add(btnSaveOut);

        Button btnGenSchema = DataStudioTheme.MakeIconTextButton(
            "\uE943",
            "Generate JSON Schema",
            tooltip: "Cross-extension action: infer a JSON Schema from the canonical JSON");
        btnGenSchema.Click += async (_, _) => await SendToJsonSchemaBuilderAsync();
        actionsBar.Children.Add(btnGenSchema);

        Button btnSendDiff = DataStudioTheme.MakeIconTextButton(
            "\uE8AB",
            "Send to Diff Viewer",
            tooltip: "Cross-extension action: compare Source vs Converted Output side-by-side in DevTools Diff Viewer");
        btnSendDiff.Click += async (_, _) => await SendToDiffViewerAsync();
        actionsBar.Children.Add(btnSendDiff);

        converterStatsBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0)
        };
        actionsBar.Children.Add(converterStatsBar);

        var actionsScroll = new ScrollViewer
        {
            Content = actionsBar,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(actionsScroll, 1);
        panel.Children.Add(actionsScroll);

        // Row 2: Error banner
        errorText = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap
        };
        errorBanner = new Border
        {
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(10, 6, 10, 6),
            BorderThickness = new Thickness(1),
            Visibility = Visibility.Collapsed,
            Child = errorText
        };
        Grid.SetRow(errorBanner, 2);
        panel.Children.Add(errorBanner);

        // Row 3: Split Input / Output editors
        var editorsGrid = new Grid { ColumnSpacing = 10 };
        editorsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        editorsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var leftCol = new Grid { RowSpacing = 4 };
        leftCol.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        leftCol.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        sourceLabel = DataStudioTheme.MakeSectionLabel("Source Input", this);
        sourceEditor = DataStudioTheme.MakeMonospaceEditor("Paste JSON, YAML, XML, TOML, or CSV here…", acceptsReturn: true, isReadOnly: false, minHeight: 160);
        sourceEditor.TextChanged += (_, _) =>
        {
            if (!_suppressUpdates) OnConverterInputChanged();
        };
        Grid.SetRow(sourceLabel, 0);
        Grid.SetRow(sourceEditor, 1);
        leftCol.Children.Add(sourceLabel);
        leftCol.Children.Add(sourceEditor);
        Grid.SetColumn(leftCol, 0);
        editorsGrid.Children.Add(leftCol);

        var rightCol = new Grid { RowSpacing = 4 };
        rightCol.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rightCol.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        outputLabel = DataStudioTheme.MakeSectionLabel("Converted Output", this);
        outputEditor = DataStudioTheme.MakeMonospaceEditor("Converted output will appear here…", acceptsReturn: true, isReadOnly: true, minHeight: 160);
        Grid.SetRow(outputLabel, 0);
        Grid.SetRow(outputEditor, 1);
        rightCol.Children.Add(outputLabel);
        rightCol.Children.Add(outputEditor);
        Grid.SetColumn(rightCol, 1);
        editorsGrid.Children.Add(rightCol);

        Grid.SetRow(editorsGrid, 3);
        panel.Children.Add(editorsGrid);

        return panel;
    }

    // ==================== MODE 2: JSONPATH & TREE EXPLORER UI ====================

    private Grid BuildJsonPathModePanel(
        out TextBox queryBox,
        out StackPanel matchBadgeHost,
        out StackPanel exampleChipsPanel,
        out Border queryErrorBanner,
        out TextBlock queryErrorText,
        out Border treeCard,
        out Border treeHeaderBar,
        out TextBlock treeHeaderLabel,
        out Border selectedPathBar,
        out TextBlock selectedPathText,
        out StackPanel treeRowsPanel,
        out TextBlock matchesHeaderLabel,
        out StackPanel matchedPathsStrip,
        out TextBox matchesOutputBox)
    {
        var panel = new Grid
        {
            Padding = new Thickness(12),
            RowSpacing = 8,
            Visibility = Visibility.Collapsed
        };
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Query bar
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Example query chips
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Error banner
        panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Tree + Matches split

        // Row 0: Query bar
        var queryBar = new Grid { ColumnSpacing = 8 };
        queryBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        queryBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        queryBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        queryBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        queryBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var queryPrefix = new TextBlock
        {
            Text = "JSONPath:",
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(queryPrefix, 0);
        queryBar.Children.Add(queryPrefix);

        queryBox = new TextBox
        {
            PlaceholderText = "$.items[*].name  or  $[?(@.total > 100)]  or  $..id",
            FontFamily = DataStudioTheme.MonospaceFont,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center
        };
        queryBox.TextChanged += (_, _) =>
        {
            if (!_suppressUpdates) RunJsonPathQuery();
        };
        queryBox.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter)
            {
                RunJsonPathQuery();
            }
        };
        Grid.SetColumn(queryBox, 1);
        queryBar.Children.Add(queryBox);

        Button btnRunQuery = DataStudioTheme.MakeIconTextButton("\uE768", "Run", accent: true, tooltip: "Evaluate JSONPath expression");
        btnRunQuery.Click += (_, _) => RunJsonPathQuery();
        Grid.SetColumn(btnRunQuery, 2);
        queryBar.Children.Add(btnRunQuery);

        matchBadgeHost = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(matchBadgeHost, 3);
        queryBar.Children.Add(matchBadgeHost);

        Button btnCopyMatches = DataStudioTheme.MakeIconTextButton("\uE8C8", "Copy Matches", tooltip: "Copy matched results JSON array");
        btnCopyMatches.Click += (_, _) => CopyText(_matchesOutputBox.Text, "JSONPath matches");
        Grid.SetColumn(btnCopyMatches, 4);
        queryBar.Children.Add(btnCopyMatches);

        Grid.SetRow(queryBar, 0);
        panel.Children.Add(queryBar);

        // Row 1: Example Query Chips
        exampleChipsPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6
        };
        var chipsScroll = new ScrollViewer
        {
            Content = exampleChipsPanel,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(chipsScroll, 1);
        panel.Children.Add(chipsScroll);

        // Row 2: Error banner
        queryErrorText = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };
        queryErrorBanner = new Border
        {
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(10, 6, 10, 6),
            BorderThickness = new Thickness(1),
            Visibility = Visibility.Collapsed,
            Child = queryErrorText
        };
        Grid.SetRow(queryErrorBanner, 2);
        panel.Children.Add(queryErrorBanner);

        // Row 3: Split Tree (Left) + Matched Results JSON (Right)
        var splitGrid = new Grid { ColumnSpacing = 10 };
        splitGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.05, GridUnitType.Star) });
        splitGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // Left: Interactive JSON Tree
        var treeContainer = new Grid();
        treeContainer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Tree header
        treeContainer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Selected path bar
        treeContainer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Tree scroll

        var treeHeaderGrid = new Grid { ColumnSpacing = 6 };
        treeHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        treeHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        treeHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        treeHeaderLabel = new TextBlock
        {
            Text = "INTERACTIVE JSON TREE · CLICK NODE TO COPY PATH",
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Grid.SetColumn(treeHeaderLabel, 0);
        treeHeaderGrid.Children.Add(treeHeaderLabel);

        Button btnExpandAll = DataStudioTheme.MakeCompactIconButton("\uE70D", "Expand All Nodes");
        btnExpandAll.Click += (_, _) =>
        {
            _collapsedTreePaths.Clear();
            RebuildJsonTree();
        };
        Grid.SetColumn(btnExpandAll, 1);
        treeHeaderGrid.Children.Add(btnExpandAll);

        Button btnCollapseAll = DataStudioTheme.MakeCompactIconButton("\uE70E", "Collapse Child Nodes");
        btnCollapseAll.Click += (_, _) =>
        {
            CollapseAllNonRootNodes(_lastConversion?.CanonicalNode, "$");
            RebuildJsonTree();
        };
        Grid.SetColumn(btnCollapseAll, 2);
        treeHeaderGrid.Children.Add(btnCollapseAll);

        treeHeaderBar = new Border
        {
            Padding = new Thickness(10, 6, 8, 6),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = treeHeaderGrid
        };
        Grid.SetRow(treeHeaderBar, 0);
        treeContainer.Children.Add(treeHeaderBar);

        var pathBarGrid = new Grid { ColumnSpacing = 6 };
        pathBarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pathBarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pathBarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        selectedPathText = new TextBlock
        {
            Text = "$",
            FontFamily = DataStudioTheme.MonospaceFont,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            IsTextSelectionEnabled = true,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Grid.SetColumn(selectedPathText, 0);
        pathBarGrid.Children.Add(selectedPathText);

        Button btnCopySelPath = DataStudioTheme.MakeCompactIconButton("\uE8C8", "Copy selected JSONPath");
        btnCopySelPath.Click += (_, _) => CopyText(_selectedTreePath, "JSONPath");
        Grid.SetColumn(btnCopySelPath, 1);
        pathBarGrid.Children.Add(btnCopySelPath);

        Button btnQuerySelPath = DataStudioTheme.MakeChipButton("Query Path", "Run this exact path in the JSONPath bar");
        btnQuerySelPath.Click += (_, _) =>
        {
            _queryBox.Text = _selectedTreePath;
            RunJsonPathQuery();
        };
        Grid.SetColumn(btnQuerySelPath, 2);
        pathBarGrid.Children.Add(btnQuerySelPath);

        selectedPathBar = new Border
        {
            Padding = new Thickness(10, 5, 8, 5),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = pathBarGrid
        };
        Grid.SetRow(selectedPathBar, 1);
        treeContainer.Children.Add(selectedPathBar);

        treeRowsPanel = new StackPanel { Spacing = 1, Padding = new Thickness(4) };
        var treeScroll = new ScrollViewer
        {
            Content = treeRowsPanel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        Grid.SetRow(treeScroll, 2);
        treeContainer.Children.Add(treeScroll);

        treeCard = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Child = treeContainer
        };
        Grid.SetColumn(treeCard, 0);
        splitGrid.Children.Add(treeCard);

        // Right: Matched Results JSON + Matched Paths strip
        var matchesCol = new Grid { RowSpacing = 6 };
        matchesCol.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        matchesCol.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        matchesCol.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        matchesHeaderLabel = DataStudioTheme.MakeSectionLabel("Matched Results JSON", this);
        Grid.SetRow(matchesHeaderLabel, 0);
        matchesCol.Children.Add(matchesHeaderLabel);

        matchedPathsStrip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        var matchedPathsScroll = new ScrollViewer
        {
            Content = matchedPathsStrip,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(matchedPathsScroll, 1);
        matchesCol.Children.Add(matchedPathsScroll);

        matchesOutputBox = DataStudioTheme.MakeMonospaceEditor("Matched JSON results…", acceptsReturn: true, isReadOnly: true, minHeight: 160);
        Grid.SetRow(matchesOutputBox, 2);
        matchesCol.Children.Add(matchesOutputBox);

        Grid.SetColumn(matchesCol, 1);
        splitGrid.Children.Add(matchesCol);

        Grid.SetRow(splitGrid, 3);
        panel.Children.Add(splitGrid);

        return panel;
    }

    // ==================== MODE 3: TABLE & SQL EXPORT UI ====================

    private Grid BuildTableModePanel(
        out TextBox tableNameBox,
        out TextBox tableFilterBox,
        out StackPanel tableStatsBadgeHost,
        out CheckBox includeCreateTableCheck,
        out StackPanel columnStatsPanel,
        out Border tableCard,
        out Border tableHeaderBar,
        out StackPanel tableRowsPanel,
        out TextBlock exportPreviewLabel,
        out TextBox exportPreviewBox)
    {
        var panel = new Grid
        {
            Padding = new Thickness(12),
            RowSpacing = 8,
            Visibility = Visibility.Collapsed
        };
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Filter & table name bar
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Export buttons bar
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Column Stats Strip
        panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.1, GridUnitType.Star) }); // Data Grid
        panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(0.95, GridUnitType.Star) }); // Export Preview

        // Row 0: Table Name + Live Row Filter + Badges
        var filterBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };

        filterBar.Children.Add(new TextBlock
        {
            Text = "SQL Table:",
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        });

        tableNameBox = new TextBox
        {
            PlaceholderText = "records",
            FontFamily = DataStudioTheme.MonospaceFont,
            FontSize = 12,
            MinWidth = 135,
            MaxWidth = 200
        };
        tableNameBox.TextChanged += (_, _) =>
        {
            if (!_suppressUpdates) RefreshExportPreview();
        };
        filterBar.Children.Add(tableNameBox);

        filterBar.Children.Add(new TextBlock
        {
            Text = "Filter:",
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        });

        tableFilterBox = new TextBox
        {
            PlaceholderText = "Filter rows (e.g. gold or status:shipped)…",
            FontSize = 12,
            MinWidth = 220,
            MaxWidth = 340
        };
        tableFilterBox.TextChanged += (_, _) =>
        {
            if (!_suppressUpdates)
            {
                _showAllTableRows = false;
                ApplyTableFilterAndRender();
            }
        };
        filterBar.Children.Add(tableFilterBox);

        tableStatsBadgeHost = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        filterBar.Children.Add(tableStatsBadgeHost);

        var filterScroll = new ScrollViewer
        {
            Content = filterBar,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(filterScroll, 0);
        panel.Children.Add(filterScroll);

        // Row 1: One-click Export toolbar
        var exportBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };

        RegisterExportButton(exportBar, TableExportFormat.SqlInsert, "\uE943", "SQL INSERT");
        RegisterExportButton(exportBar, TableExportFormat.Markdown, "\uE8A5", "Markdown Table");
        RegisterExportButton(exportBar, TableExportFormat.Csv, "\uE8EC", "CSV");
        RegisterExportButton(exportBar, TableExportFormat.Json, "\uE943", "JSON");

        includeCreateTableCheck = new CheckBox
        {
            Content = "Include CREATE TABLE",
            IsChecked = true,
            MinWidth = 0,
            Margin = new Thickness(4, 0, 4, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        includeCreateTableCheck.Checked += (_, _) => { if (!_suppressUpdates) RefreshExportPreview(); };
        includeCreateTableCheck.Unchecked += (_, _) => { if (!_suppressUpdates) RefreshExportPreview(); };
        exportBar.Children.Add(includeCreateTableCheck);

        Button btnCopyExport = DataStudioTheme.MakeIconTextButton("\uE8C8", "Copy Export", tooltip: "Copy generated export text to clipboard");
        btnCopyExport.Click += (_, _) => CopyText(_exportPreviewBox.Text, $"{GetExportFormatLabel(_exportFormat)} export");
        exportBar.Children.Add(btnCopyExport);

        Button btnSaveExport = DataStudioTheme.MakeIconTextButton("\uE74E", "Save Export…", tooltip: "Save generated export to a file");
        btnSaveExport.Click += async (_, _) => await SaveTableExportAsync();
        exportBar.Children.Add(btnSaveExport);

        var exportScroll = new ScrollViewer
        {
            Content = exportBar,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(exportScroll, 1);
        panel.Children.Add(exportScroll);

        // Row 2: Column Stats Strip
        columnStatsPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8
        };
        var colStatsScroll = new ScrollViewer
        {
            Content = columnStatsPanel,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(colStatsScroll, 2);
        panel.Children.Add(colStatsScroll);

        // Row 3: Tabular Data Grid
        var gridContainer = new Grid();
        gridContainer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        gridContainer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        tableHeaderBar = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1)
        };
        tableRowsPanel = new StackPanel { Spacing = 0 };

        var tableInnerStack = new StackPanel { Spacing = 0 };
        tableInnerStack.Children.Add(tableHeaderBar);
        tableInnerStack.Children.Add(tableRowsPanel);

        var tableScroll = new ScrollViewer
        {
            Content = tableInnerStack,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        Grid.SetRowSpan(tableScroll, 2);
        gridContainer.Children.Add(tableScroll);

        tableCard = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Child = gridContainer
        };
        Grid.SetRow(tableCard, 3);
        panel.Children.Add(tableCard);

        // Row 4: Live Export Output Preview
        var previewCol = new Grid { RowSpacing = 4 };
        previewCol.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        previewCol.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        exportPreviewLabel = DataStudioTheme.MakeSectionLabel("Export Preview (SQL INSERT)", this);
        exportPreviewBox = DataStudioTheme.MakeMonospaceEditor("Generated SQL / Markdown / CSV / JSON export…", acceptsReturn: true, isReadOnly: true, minHeight: 110);
        Grid.SetRow(exportPreviewLabel, 0);
        Grid.SetRow(exportPreviewBox, 1);
        previewCol.Children.Add(exportPreviewLabel);
        previewCol.Children.Add(exportPreviewBox);

        Grid.SetRow(previewCol, 4);
        panel.Children.Add(previewCol);

        return panel;
    }

    private void RegisterModeTab(StackPanel tabStrip, DataStudioMode mode, string glyph, string title, Grid panel)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        content.Children.Add(DataStudioTheme.MakeIcon(glyph, 13));
        content.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center
        });

        var btn = new Button
        {
            Content = content,
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(10, 6, 10, 7),
            CornerRadius = new CornerRadius(4, 4, 0, 0)
        };

        var indicator = new Border
        {
            Height = 2.5,
            CornerRadius = new CornerRadius(1.5),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Visibility = mode == _activeMode ? Visibility.Visible : Visibility.Collapsed
        };

        var wrapper = new StackPanel { Spacing = 0 };
        wrapper.Children.Add(btn);
        wrapper.Children.Add(indicator);

        btn.Click += (_, _) => SwitchMode(mode);
        tabStrip.Children.Add(wrapper);
        _modeTabs[mode] = (btn, indicator, panel);
    }

    private void RegisterExportButton(StackPanel bar, TableExportFormat fmt, string glyph, string label)
    {
        Button btn = DataStudioTheme.MakeIconTextButton(glyph, label, accent: fmt == _exportFormat);
        btn.Click += (_, _) =>
        {
            _exportFormat = fmt;
            UpdateExportFormatButtonStyles();
            RefreshExportPreview();
        };
        bar.Children.Add(btn);
        _exportFormatButtons[fmt] = btn;
    }

    private void UpdateExportFormatButtonStyles()
    {
        Style? accentStyle = DataStudioTheme.TryGetStyle("AccentButtonStyle");
        foreach (KeyValuePair<TableExportFormat, Button> kv in _exportFormatButtons)
        {
            kv.Value.Style = kv.Key == _exportFormat ? accentStyle : null;
        }

        _includeCreateTableCheck.Visibility = _exportFormat == TableExportFormat.SqlInsert
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    // ==================== CORE LOGIC & RENDERING ====================

    private void OnConverterInputChanged()
    {
        RunConversion();
        if (_activeMode == DataStudioMode.JsonPath)
        {
            RefreshJsonPathAndTree();
        }
        else if (_activeMode == DataStudioMode.TableExport)
        {
            RefreshTableAndExport();
        }
    }

    private void RunConversion()
    {
        DataFormat? selectedSource = GetSelectedSourceFormat();
        DataFormat targetFormat = GetSelectedTargetFormat();
        var options = new ConversionOptions
        {
            SortKeys = _sortKeysCheck.IsChecked == true,
            Minify = _minifyCheck.IsChecked == true
        };

        _lastConversion = UniversalDataConverter.Convert(
            _sourceEditor.Text,
            selectedSource,
            targetFormat,
            options,
            _sourceFilePath);

        RenderConversionResult();
        NotifyStatusBar();
    }

    private void RenderConversionResult()
    {
        _converterStatsBar.Children.Clear();
        _headerBadgeHost.Children.Clear();

        if (_lastConversion is null)
        {
            return;
        }

        string autoTag = GetSelectedSourceFormat() is null ? " (Auto)" : string.Empty;
        _sourceEditorLabel.Text = $"SOURCE INPUT · {_lastConversion.SourceFormat.GetDisplayName()}{autoTag}";
        _outputEditorLabel.Text = $"CONVERTED OUTPUT · {_lastConversion.TargetFormat.GetDisplayName()}";

        _headerBadgeHost.Children.Add(DataStudioTheme.MakePillBadge(
            _lastConversion.SourceFormat.GetDisplayName(),
            this,
            DataStudioTheme.FormatAccent(this, _lastConversion.SourceFormat)));

        if (!_lastConversion.Success)
        {
            _converterErrorBanner.Visibility = Visibility.Visible;
            _converterErrorBanner.Background = DataStudioTheme.ErrorBackground(this);
            _converterErrorBanner.BorderBrush = DataStudioTheme.ErrorForeground(this);
            _converterErrorText.Foreground = DataStudioTheme.ErrorForeground(this);
            _converterErrorText.Text = _lastConversion.ErrorMessage ?? "Conversion failed.";
            _outputEditor.Text = string.Empty;
            return;
        }

        _converterErrorBanner.Visibility = Visibility.Collapsed;
        _outputEditor.Text = _lastConversion.Output;

        _converterStatsBar.Children.Add(DataStudioTheme.MakePillBadge(
            $"{_lastConversion.SourceFormat.GetDisplayName()} → {_lastConversion.TargetFormat.GetDisplayName()}",
            this,
            DataStudioTheme.FormatAccent(this, _lastConversion.TargetFormat)));

        _converterStatsBar.Children.Add(DataStudioTheme.MakePillBadge(
            $"{_lastConversion.SourceLines} → {_lastConversion.OutputLines} lines",
            this));

        _converterStatsBar.Children.Add(DataStudioTheme.MakePillBadge(
            $"{_lastConversion.NodeCount} nodes",
            this,
            DataStudioTheme.InfoForeground(this),
            DataStudioTheme.InfoBackground(this)));
    }

    private void SwapConverterPanes()
    {
        if (_lastConversion is null || !_lastConversion.Success || string.IsNullOrWhiteSpace(_outputEditor.Text))
        {
            return;
        }

        DataFormat oldSource = _lastConversion.SourceFormat;
        DataFormat oldTarget = _lastConversion.TargetFormat;
        string newInput = _outputEditor.Text;

        _suppressUpdates = true;
        try
        {
            SelectSourceFormat(oldTarget);
            SelectTargetFormat(oldSource);
            _sourceEditor.Text = newInput;
        }
        finally
        {
            _suppressUpdates = false;
        }

        OnConverterInputChanged();
    }

    private void RefreshJsonPathAndTree()
    {
        RebuildJsonTree();
        RunJsonPathQuery();
    }

    private void RebuildExampleQueryChips()
    {
        _exampleChipsPanel.Children.Clear();
        _exampleChipsPanel.Children.Add(new TextBlock
        {
            Text = "Examples:",
            FontSize = 11.5,
            Foreground = DataStudioTheme.SecondaryText(this),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 2, 0)
        });

        var chips = new List<string>();
        foreach (string q in _exampleQueries)
        {
            if (!chips.Contains(q)) chips.Add(q);
        }
        if (!chips.Contains("$")) chips.Add("$");

        foreach (string chipQuery in chips)
        {
            Button chip = DataStudioTheme.MakeChipButton(chipQuery, $"Run JSONPath: {chipQuery}");
            string captured = chipQuery;
            chip.Click += (_, _) =>
            {
                _queryBox.Text = captured;
                RunJsonPathQuery();
            };
            _exampleChipsPanel.Children.Add(chip);
        }
    }

    private void RunJsonPathQuery()
    {
        _matchBadgeHost.Children.Clear();
        _matchedPathsStrip.Children.Clear();

        JsonNode? canonical = _lastConversion?.CanonicalNode;
        if (canonical is null)
        {
            _lastQueryResult = null;
            _matchesOutputBox.Text = "[]";
            _queryErrorBanner.Visibility = Visibility.Visible;
            _queryErrorBanner.Background = DataStudioTheme.WarningBackground(this);
            _queryErrorBanner.BorderBrush = DataStudioTheme.WarningForeground(this);
            _queryErrorText.Foreground = DataStudioTheme.WarningForeground(this);
            _queryErrorText.Text = _lastConversion?.ErrorMessage ?? "Enter valid JSON, YAML, XML, TOML, or CSV in Format Converter first.";
            return;
        }

        _lastQueryResult = JsonPathEvaluator.Evaluate(canonical, _queryBox.Text);
        if (!_lastQueryResult.Success)
        {
            _queryErrorBanner.Visibility = Visibility.Visible;
            _queryErrorBanner.Background = DataStudioTheme.ErrorBackground(this);
            _queryErrorBanner.BorderBrush = DataStudioTheme.ErrorForeground(this);
            _queryErrorText.Foreground = DataStudioTheme.ErrorForeground(this);
            _queryErrorText.Text = _lastQueryResult.ErrorMessage ?? "Invalid JSONPath expression.";
            _matchesOutputBox.Text = "[]";
            _matchBadgeHost.Children.Add(DataStudioTheme.MakePillBadge(
                "Syntax Error",
                this,
                DataStudioTheme.ErrorForeground(this),
                DataStudioTheme.ErrorBackground(this)));
            NotifyStatusBar();
            return;
        }

        _queryErrorBanner.Visibility = Visibility.Collapsed;
        _matchesOutputBox.Text = _lastQueryResult.FormattedMatchesJson;

        int count = _lastQueryResult.MatchCount;
        _matchBadgeHost.Children.Add(DataStudioTheme.MakePillBadge(
            $"{count} {(count == 1 ? "match" : "matches")}",
            this,
            count > 0 ? DataStudioTheme.SuccessForeground(this) : DataStudioTheme.WarningForeground(this),
            count > 0 ? DataStudioTheme.SuccessBackground(this) : DataStudioTheme.WarningBackground(this)));

        // Show up to 24 matched path pills so users can inspect/copy individual match paths
        int shown = Math.Min(count, 24);
        for (int i = 0; i < shown; i++)
        {
            JsonPathMatch match = _lastQueryResult.Matches[i];
            Button pathChip = DataStudioTheme.MakeChipButton(match.Path, $"Click to copy path ({match.ValueKind}: {match.ValuePreview})");
            string capturedPath = match.Path;
            pathChip.Click += (_, _) =>
            {
                _selectedTreePath = capturedPath;
                _selectedPathText.Text = capturedPath;
                CopyText(capturedPath, "Matched JSONPath");
            };
            _matchedPathsStrip.Children.Add(pathChip);
        }

        if (count > shown)
        {
            _matchedPathsStrip.Children.Add(DataStudioTheme.MakePillBadge($"+{count - shown} more", this));
        }

        NotifyStatusBar();
    }

    private void RebuildJsonTree()
    {
        _treeRowsPanel.Children.Clear();
        JsonNode? root = _lastConversion?.CanonicalNode;
        if (root is null)
        {
            _treeRowsPanel.Children.Add(new TextBlock
            {
                Text = "No parsed data tree available.",
                FontSize = 12,
                Foreground = DataStudioTheme.SecondaryText(this),
                Margin = new Thickness(10, 12, 10, 12)
            });
            return;
        }

        IReadOnlyList<JsonTreeEntry> entries = JsonPathEvaluator.BuildTreeEntries(root, _collapsedTreePaths, DefaultTreeNodeCap);
        Brush primaryFg = DataStudioTheme.PrimaryText(this);
        Brush secondaryFg = DataStudioTheme.SecondaryText(this);
        Brush selectedBg = DataStudioTheme.SelectedRowBackground(this);
        Brush transparent = new SolidColorBrush(Colors.Transparent);

        foreach (JsonTreeEntry entry in entries)
        {
            bool isSelected = string.Equals(entry.Path, _selectedTreePath, StringComparison.Ordinal);
            bool isCollapsed = _collapsedTreePaths.Contains(entry.Path);
            Brush typeBrush = DataStudioTheme.TypeAccent(this, entry.TypeLabel);

            var rowPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Padding = new Thickness(6 + entry.Depth * 16, 3, 8, 3)
            };

            if (entry.HasChildren)
            {
                var chevronBtn = new Button
                {
                    Content = new TextBlock
                    {
                        Text = isCollapsed ? "▸" : "▾",
                        FontSize = 11,
                        Foreground = secondaryFg
                    },
                    Background = transparent,
                    BorderThickness = new Thickness(0),
                    Padding = new Thickness(3, 0, 3, 0),
                    MinWidth = 18,
                    MinHeight = 20,
                    VerticalAlignment = VerticalAlignment.Center
                };
                string togglePath = entry.Path;
                chevronBtn.Click += (_, _) =>
                {
                    if (!_collapsedTreePaths.Add(togglePath))
                    {
                        _collapsedTreePaths.Remove(togglePath);
                    }
                    RebuildJsonTree();
                };
                rowPanel.Children.Add(chevronBtn);
            }
            else
            {
                rowPanel.Children.Add(new Border { Width = 18, Height = 1 });
            }

            rowPanel.Children.Add(new TextBlock
            {
                Text = entry.KeyLabel,
                FontFamily = DataStudioTheme.MonospaceFont,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = primaryFg,
                VerticalAlignment = VerticalAlignment.Center
            });

            rowPanel.Children.Add(new TextBlock
            {
                Text = ":",
                FontFamily = DataStudioTheme.MonospaceFont,
                FontSize = 12,
                Foreground = secondaryFg,
                VerticalAlignment = VerticalAlignment.Center
            });

            rowPanel.Children.Add(new TextBlock
            {
                Text = entry.ValuePreview,
                FontFamily = DataStudioTheme.MonospaceFont,
                FontSize = 12,
                Foreground = typeBrush,
                VerticalAlignment = VerticalAlignment.Center
            });

            rowPanel.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(5, 1, 5, 1),
                Background = DataStudioTheme.SubtleSurface(this),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = entry.TypeLabel,
                    FontSize = 10,
                    Foreground = typeBrush
                }
            });

            var rowBorder = new Border
            {
                CornerRadius = new CornerRadius(4),
                Background = isSelected ? selectedBg : transparent,
                Child = rowPanel
            };
            ToolTipService.SetToolTip(rowBorder, $"Click to copy JSONPath: {entry.Path}");

            string capturedPath = entry.Path;
            rowBorder.PointerEntered += (_, _) =>
            {
                if (!string.Equals(capturedPath, _selectedTreePath, StringComparison.Ordinal))
                {
                    rowBorder.Background = DataStudioTheme.SubtleSurface(this);
                }
            };
            rowBorder.PointerExited += (_, _) =>
            {
                rowBorder.Background = string.Equals(capturedPath, _selectedTreePath, StringComparison.Ordinal)
                    ? DataStudioTheme.SelectedRowBackground(this)
                    : transparent;
            };
            rowBorder.Tapped += (_, e) =>
            {
                // Don't hijack clicks on the collapse chevron button
                if (e.OriginalSource is DependencyObject src && HasButtonAncestor(src, rowBorder))
                {
                    return;
                }

                _selectedTreePath = capturedPath;
                _selectedPathText.Text = capturedPath;
                CopyText(capturedPath, "JSONPath");
                RebuildJsonTree();
            };

            _treeRowsPanel.Children.Add(rowBorder);
        }

        if (entries.Count >= DefaultTreeNodeCap)
        {
            _treeRowsPanel.Children.Add(new TextBlock
            {
                Text = $"Displayed first {DefaultTreeNodeCap} nodes. Collapse branches or use JSONPath to drill down.",
                FontSize = 11.5,
                Foreground = DataStudioTheme.SecondaryText(this),
                Margin = new Thickness(10, 6, 10, 6)
            });
        }
    }

    private void CollapseAllNonRootNodes(JsonNode? node, string path)
    {
        if (node is JsonObject obj)
        {
            if (path != "$") _collapsedTreePaths.Add(path);
            foreach (KeyValuePair<string, JsonNode?> kv in obj)
            {
                CollapseAllNonRootNodes(kv.Value, JsonPathEvaluator.FormatChildPropertyPath(path, kv.Key));
            }
        }
        else if (node is JsonArray arr)
        {
            if (path != "$") _collapsedTreePaths.Add(path);
            for (int i = 0; i < arr.Count; i++)
            {
                CollapseAllNonRootNodes(arr[i], JsonPathEvaluator.FormatArrayIndexPath(path, i));
            }
        }
    }

    // ==================== TABLE & SQL EXPORT RENDERING ====================

    private void RefreshTableAndExport()
    {
        string hint = string.IsNullOrWhiteSpace(_tableNameBox.Text) ? _documentTitle : _tableNameBox.Text;
        _baseTable = TabularDataService.ExtractTable(_lastConversion?.CanonicalNode, hint);
        if (string.IsNullOrWhiteSpace(_tableNameBox.Text))
        {
            _suppressUpdates = true;
            _tableNameBox.Text = _baseTable.SuggestedTableName;
            _suppressUpdates = false;
        }

        ApplyTableFilterAndRender();
    }

    private void ApplyTableFilterAndRender()
    {
        if (_baseTable is null)
        {
            return;
        }

        _filteredTable = TabularDataService.FilterRows(_baseTable, _tableFilterBox.Text);
        RenderTableBadges();
        RenderColumnStatsStrip();
        RenderTableGrid();
        RefreshExportPreview();
        NotifyStatusBar();
    }

    private void RenderTableBadges()
    {
        _tableStatsBadgeHost.Children.Clear();
        if (_baseTable is null || _filteredTable is null)
        {
            return;
        }

        string rowText = _filteredTable.Rows.Count == _baseTable.Rows.Count
            ? $"{_baseTable.Rows.Count} rows · {_baseTable.Columns.Count} cols"
            : $"{_filteredTable.Rows.Count} / {_baseTable.Rows.Count} rows · {_baseTable.Columns.Count} cols";

        _tableStatsBadgeHost.Children.Add(DataStudioTheme.MakePillBadge(
            rowText,
            this,
            DataStudioTheme.InfoForeground(this),
            DataStudioTheme.InfoBackground(this)));

        if (!string.IsNullOrEmpty(_baseTable.Notice))
        {
            _tableStatsBadgeHost.Children.Add(DataStudioTheme.MakePillBadge(
                _baseTable.Notice,
                this));
        }
    }

    private void RenderColumnStatsStrip()
    {
        _columnStatsPanel.Children.Clear();
        if (_filteredTable is null || _filteredTable.Profiles.Count == 0)
        {
            return;
        }

        foreach (ColumnProfile prof in _filteredTable.Profiles)
        {
            Brush typeAccent = DataStudioTheme.TypeAccent(this, prof.InferredType);
            var stack = new StackPanel { Spacing = 3, MinWidth = 148, MaxWidth = 220 };

            var topRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            topRow.Children.Add(new TextBlock
            {
                Text = prof.Name,
                FontFamily = DataStudioTheme.MonospaceFont,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = DataStudioTheme.PrimaryText(this),
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 135
            });
            topRow.Children.Add(DataStudioTheme.MakePillBadge(prof.InferredType, this, typeAccent));
            stack.Children.Add(topRow);

            string statsLine = $"{prof.NonNullCount}/{prof.TotalRows} non-null · {prof.DistinctCount} distinct";
            if (prof.NullCount > 0)
            {
                statsLine += $" · {prof.NullCount} null";
            }
            stack.Children.Add(new TextBlock
            {
                Text = statsLine,
                FontSize = 11,
                Foreground = DataStudioTheme.SecondaryText(this)
            });

            if (prof.MinValue is not null && prof.MaxValue is not null)
            {
                stack.Children.Add(new TextBlock
                {
                    Text = $"{prof.MinValue} → {prof.MaxValue}",
                    FontFamily = DataStudioTheme.MonospaceFont,
                    FontSize = 10.5,
                    Foreground = DataStudioTheme.SecondaryText(this),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
            }

            var card = new Border
            {
                Background = DataStudioTheme.CardBackground(this),
                BorderBrush = DataStudioTheme.CardBorder(this),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(8, 5, 8, 5),
                Child = stack
            };
            _columnStatsPanel.Children.Add(card);
        }
    }

    private void RenderTableGrid()
    {
        _tableRowsPanel.Children.Clear();
        if (_filteredTable is null || _filteredTable.Columns.Count == 0)
        {
            _tableHeaderBar.Child = null;
            _tableRowsPanel.Children.Add(new TextBlock
            {
                Text = "No tabular columns available for the current input.",
                FontSize = 12,
                Foreground = DataStudioTheme.SecondaryText(this),
                Margin = new Thickness(12, 16, 12, 16)
            });
            return;
        }

        IReadOnlyList<string> cols = _filteredTable.Columns;
        int[] colWidths = ComputeColumnWidths(cols, _filteredTable.Rows);

        // Header row
        var headerRow = new StackPanel { Orientation = Orientation.Horizontal };
        headerRow.Children.Add(BuildTableCell("#", 44, isHeader: true, isNumeric: true));
        for (int c = 0; c < cols.Count; c++)
        {
            bool isNum = c < _filteredTable.Profiles.Count &&
                         _filteredTable.Profiles[c].InferredType is "integer" or "number";
            headerRow.Children.Add(BuildTableCell(cols[c], colWidths[c], isHeader: true, isNumeric: isNum));
        }
        _tableHeaderBar.Child = headerRow;

        if (_filteredTable.Rows.Count == 0)
        {
            _tableRowsPanel.Children.Add(new TextBlock
            {
                Text = "No rows match the current filter.",
                FontSize = 12,
                Foreground = DataStudioTheme.SecondaryText(this),
                Margin = new Thickness(12, 14, 12, 14)
            });
            return;
        }

        int limit = _showAllTableRows ? _filteredTable.Rows.Count : Math.Min(_filteredTable.Rows.Count, DefaultTableRowCap);
        Brush zebra = DataStudioTheme.ZebraRowBackground(this);
        Brush transparent = new SolidColorBrush(Colors.Transparent);
        Brush divider = DataStudioTheme.DividerBrush(this);

        for (int r = 0; r < limit; r++)
        {
            TabularRow row = _filteredTable.Rows[r];
            var rowPanel = new StackPanel { Orientation = Orientation.Horizontal };
            rowPanel.Children.Add(BuildTableCell(row.RowIndex.ToString(), 44, isHeader: false, isNumeric: true, isGutter: true));

            for (int c = 0; c < cols.Count; c++)
            {
                row.DisplayValues.TryGetValue(cols[c], out string? text);
                bool isNull = !row.Values.TryGetValue(cols[c], out JsonNode? rawNode) || rawNode is null;
                bool isNum = c < _filteredTable.Profiles.Count &&
                             _filteredTable.Profiles[c].InferredType is "integer" or "number";
                rowPanel.Children.Add(BuildTableCell(isNull ? "NULL" : (text ?? string.Empty), colWidths[c], isHeader: false, isNumeric: isNum, isNull: isNull));
            }

            var rowBorder = new Border
            {
                Background = r % 2 == 1 ? zebra : transparent,
                BorderBrush = divider,
                BorderThickness = new Thickness(0, 0, 0, 0.5),
                Child = rowPanel
            };
            _tableRowsPanel.Children.Add(rowBorder);
        }

        if (!_showAllTableRows && _filteredTable.Rows.Count > DefaultTableRowCap)
        {
            Button btnAll = DataStudioTheme.MakeIconTextButton(
                "\uE70D",
                $"Showing first {DefaultTableRowCap} of {_filteredTable.Rows.Count} rows — Show All");
            btnAll.Margin = new Thickness(8);
            btnAll.Click += (_, _) =>
            {
                _showAllTableRows = true;
                RenderTableGrid();
            };
            _tableRowsPanel.Children.Add(btnAll);
        }
    }

    private Border BuildTableCell(
        string text,
        int width,
        bool isHeader,
        bool isNumeric,
        bool isGutter = false,
        bool isNull = false)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontFamily = isHeader ? FontFamily : DataStudioTheme.MonospaceFont,
            FontSize = isHeader ? 11.5 : 12,
            FontWeight = isHeader ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = isHeader || isGutter || isNull
                ? DataStudioTheme.SecondaryText(this)
                : DataStudioTheme.PrimaryText(this),
            FontStyle = isNull ? Windows.UI.Text.FontStyle.Italic : Windows.UI.Text.FontStyle.Normal,
            HorizontalAlignment = isNumeric ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        var cell = new Border
        {
            Width = width,
            Padding = new Thickness(8, isHeader ? 6 : 4, 8, isHeader ? 6 : 4),
            BorderBrush = DataStudioTheme.DividerBrush(this),
            BorderThickness = new Thickness(0, 0, 1, 0),
            Child = tb
        };

        if (!isHeader && !isGutter && !isNull)
        {
            ToolTipService.SetToolTip(cell, $"{text}\n(Click to copy)");
            string captured = text;
            cell.Tapped += (_, _) => CopyText(captured, "Cell value");
        }

        return cell;
    }

    private static int[] ComputeColumnWidths(IReadOnlyList<string> cols, IReadOnlyList<TabularRow> rows)
    {
        int[] widths = new int[cols.Count];
        int sampleCount = Math.Min(rows.Count, 50);

        for (int c = 0; c < cols.Count; c++)
        {
            int maxChars = cols[c].Length;
            for (int r = 0; r < sampleCount; r++)
            {
                if (rows[r].DisplayValues.TryGetValue(cols[c], out string? v) && v.Length > maxChars)
                {
                    maxChars = v.Length;
                }
            }
            widths[c] = Math.Clamp(maxChars * 8 + 24, 92, 260);
        }

        return widths;
    }

    private void RefreshExportPreview()
    {
        _exportPreviewLabel.Text = $"EXPORT PREVIEW ({GetExportFormatLabel(_exportFormat).ToUpperInvariant()})";
        if (_filteredTable is null)
        {
            _exportPreviewBox.Text = string.Empty;
            return;
        }

        string tableName = string.IsNullOrWhiteSpace(_tableNameBox.Text)
            ? _filteredTable.SuggestedTableName
            : _tableNameBox.Text;

        _exportPreviewBox.Text = _exportFormat switch
        {
            TableExportFormat.SqlInsert => TabularDataService.ExportSqlInsert(
                _filteredTable,
                tableName,
                includeCreateTable: _includeCreateTableCheck.IsChecked == true),
            TableExportFormat.Markdown => TabularDataService.ExportMarkdownTable(_filteredTable),
            TableExportFormat.Csv => TabularDataService.ExportCsv(_filteredTable),
            TableExportFormat.Json => TabularDataService.ExportJson(_filteredTable),
            _ => string.Empty
        };
    }

    // ==================== CROSS-EXTENSION & FILE ACTIONS ====================

    private async Task SendToJsonSchemaBuilderAsync()
    {
        if (_lastConversion is null || !_lastConversion.Success || string.IsNullOrWhiteSpace(_lastConversion.CanonicalJson))
        {
            _context.Workbench.ShowNotification(
                "No Valid Data",
                "Fix input errors before generating a JSON Schema.",
                NotificationLevel.Warning);
            return;
        }

        if (!_context.Commands.HasCommand(JsonSchemaFromTextCommand))
        {
            _context.Workbench.ShowNotification(
                "JSON Schema Builder Not Loaded",
                $"Command '{JsonSchemaFromTextCommand}' is not currently available. Enable the JSON Schema Builder extension.",
                NotificationLevel.Warning);
            return;
        }

        try
        {
            var payload = new Dictionary<string, object>
            {
                ["Title"] = _documentTitle,
                ["Json"] = _lastConversion.CanonicalJson,
                ["OpenInSplit"] = false
            };
            await _context.Commands.ExecuteCommandAsync(JsonSchemaFromTextCommand, payload);
        }
        catch (Exception ex)
        {
            _context.Logger.Error("DataStudio", "Failed to send JSON to JSON Schema Builder.", ex);
            _context.Workbench.ShowNotification("Schema Generation Error", ex.Message, NotificationLevel.Error);
        }
    }

    private async Task SendToDiffViewerAsync()
    {
        if (_lastConversion is null || !_lastConversion.Success)
        {
            _context.Workbench.ShowNotification(
                "No Valid Conversion",
                "Convert valid data first to compare Source vs Output in Diff Viewer.",
                NotificationLevel.Warning);
            return;
        }

        if (_context.Commands.HasCommand(DevToolsDiffFilesCommand))
        {
            try
            {
                string tempDir = Path.Combine(Path.GetTempPath(), "WinUIToolbox-DataStudio");
                Directory.CreateDirectory(tempDir);

                string safeBase = TabularDataService.SanitizeSqlIdentifier(_documentTitle, "data");
                string srcPath = Path.Combine(tempDir, $"{safeBase}_source{_lastConversion.SourceFormat.GetFileExtension()}");
                string outPath = Path.Combine(tempDir, $"{safeBase}_converted{_lastConversion.TargetFormat.GetFileExtension()}");

                await File.WriteAllTextAsync(srcPath, _sourceEditor.Text ?? string.Empty);
                await File.WriteAllTextAsync(outPath, _outputEditor.Text ?? string.Empty);

                await _context.Commands.ExecuteCommandAsync(DevToolsDiffFilesCommand, new[] { srcPath, outPath });
                _context.Workbench.ShowNotification(
                    "Sent to Diff Viewer",
                    $"Comparing {_lastConversion.SourceFormat.GetDisplayName()} source vs {_lastConversion.TargetFormat.GetDisplayName()} output.",
                    NotificationLevel.Success);
                return;
            }
            catch (Exception ex)
            {
                _context.Logger.Error("DataStudio", "Failed to send files to DevTools Diff Viewer.", ex);
                _context.Workbench.ShowNotification("Diff Viewer Error", ex.Message, NotificationLevel.Error);
                return;
            }
        }

        if (_context.Commands.HasCommand(DevToolsDiffCommand))
        {
            await _context.Commands.ExecuteCommandAsync(DevToolsDiffCommand);
            return;
        }

        _context.Workbench.ShowNotification(
            "DevTools Suite Not Loaded",
            "Enable the DevTools Suite extension to compare outputs in the Diff Viewer.",
            NotificationLevel.Warning);
    }

    private async Task SaveConverterOutputAsync()
    {
        if (string.IsNullOrEmpty(_outputEditor.Text))
        {
            _context.Workbench.ShowNotification("Nothing to Save", "Converted output is empty.", NotificationLevel.Warning);
            return;
        }

        DataFormat target = GetSelectedTargetFormat();
        await SaveTextWithPickerAsync(
            content: _outputEditor.Text,
            suggestedFileName: TabularDataService.SanitizeSqlIdentifier(_documentTitle, "converted"),
            fileTypeLabel: target.GetFileTypeLabel(),
            singleDotExtension: target.GetFileExtension());
    }

    private async Task SaveTableExportAsync()
    {
        if (string.IsNullOrEmpty(_exportPreviewBox.Text))
        {
            _context.Workbench.ShowNotification("Nothing to Save", "Export output is empty.", NotificationLevel.Warning);
            return;
        }

        (string label, string ext) = _exportFormat switch
        {
            TableExportFormat.SqlInsert => ("SQL Script", ".sql"),
            TableExportFormat.Markdown => ("Markdown Document", ".md"),
            TableExportFormat.Csv => ("CSV Spreadsheet", ".csv"),
            TableExportFormat.Json => ("JSON Document", ".json"),
            _ => ("Text File", ".txt")
        };

        string suggested = string.IsNullOrWhiteSpace(_tableNameBox.Text) ? "export" : _tableNameBox.Text.Trim();
        await SaveTextWithPickerAsync(_exportPreviewBox.Text, suggested, label, ext);
    }

    private async Task SaveTextWithPickerAsync(
        string content,
        string suggestedFileName,
        string fileTypeLabel,
        string singleDotExtension)
    {
        try
        {
            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = suggestedFileName
            };
            // Critical WinUI 3 rule: single-dot extensions ONLY in FileSavePicker!
            picker.FileTypeChoices.Add(fileTypeLabel, [singleDotExtension]);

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
            _context.Workbench.ShowNotification("Saved", $"Saved '{file.Name}'.", NotificationLevel.Success);
        }
        catch (Exception ex)
        {
            _context.Logger.Error("DataStudio", "Failed to save file.", ex);
            _context.Workbench.ShowNotification("Save Failed", ex.Message, NotificationLevel.Error);
        }
    }

    // ==================== THEMING & HELPERS ====================

    private void ApplyTheme()
    {
        _topBarBorder.Background = DataStudioTheme.CardBackground(this);
        _topBarBorder.BorderBrush = DataStudioTheme.DividerBrush(this);
        _titleText.Foreground = DataStudioTheme.PrimaryText(this);

        Brush accent = DataStudioTheme.AccentBrush(this);
        Brush primaryFg = DataStudioTheme.PrimaryText(this);
        Brush secondaryFg = DataStudioTheme.SecondaryText(this);

        foreach (KeyValuePair<DataStudioMode, (Button Button, Border Indicator, Grid Panel)> entry in _modeTabs)
        {
            bool active = entry.Key == _activeMode;
            entry.Value.Indicator.Background = accent;
            entry.Value.Button.Foreground = active ? primaryFg : secondaryFg;
        }

        _treeCard.Background = DataStudioTheme.CodeSurface(this);
        _treeCard.BorderBrush = DataStudioTheme.CardBorder(this);
        _treeHeaderBar.Background = DataStudioTheme.SubtleSurface(this);
        _treeHeaderBar.BorderBrush = DataStudioTheme.DividerBrush(this);
        _treeHeaderLabel.Foreground = secondaryFg;
        _selectedPathBar.Background = DataStudioTheme.CardBackground(this);
        _selectedPathBar.BorderBrush = DataStudioTheme.DividerBrush(this);
        _selectedPathText.Foreground = DataStudioTheme.AccentText(this);

        _tableCard.Background = DataStudioTheme.CodeSurface(this);
        _tableCard.BorderBrush = DataStudioTheme.CardBorder(this);
        _tableHeaderBar.Background = DataStudioTheme.SubtleSurface(this);
        _tableHeaderBar.BorderBrush = DataStudioTheme.DividerBrush(this);

        UpdateExportFormatButtonStyles();
        RenderConversionResult();
        RebuildExampleQueryChips();

        if (_activeMode == DataStudioMode.JsonPath)
        {
            RebuildJsonTree();
            RunJsonPathQuery();
        }
        else if (_activeMode == DataStudioMode.TableExport)
        {
            RenderTableBadges();
            RenderColumnStatsStrip();
            RenderTableGrid();
        }
    }

    private void NotifyStatusBar()
    {
        if (_onStatusChanged is null)
        {
            return;
        }

        if (_lastConversion is null)
        {
            _onStatusChanged("Data: Ready");
            return;
        }

        string status = _activeMode switch
        {
            DataStudioMode.JsonPath => _lastQueryResult is not null && _lastQueryResult.Success
                ? $"Data: JSONPath · {_lastQueryResult.MatchCount} matches ({_lastConversion.NodeCount} nodes)"
                : $"Data: JSONPath · {_lastConversion.NodeCount} nodes",
            DataStudioMode.TableExport => _filteredTable is not null
                ? $"Data: Table · {_filteredTable.Rows.Count} rows × {_filteredTable.Columns.Count} cols"
                : "Data: Table",
            _ => $"Data: {_lastConversion.SourceFormat.GetDisplayName()} → {_lastConversion.TargetFormat.GetDisplayName()} · {_lastConversion.OutputLines} lines"
        };

        _onStatusChanged(status);
    }

    private DataFormat? GetSelectedSourceFormat()
    {
        if (_sourceFormatCombo.SelectedItem is ComboBoxItem item && item.Tag is DataFormat fmt)
        {
            return fmt;
        }
        return null;
    }

    private DataFormat GetSelectedTargetFormat()
    {
        if (_targetFormatCombo.SelectedItem is ComboBoxItem item && item.Tag is DataFormat fmt)
        {
            return fmt;
        }
        return DataFormat.Json;
    }

    private void SelectSourceFormat(DataFormat? format)
    {
        for (int i = 0; i < _sourceFormatCombo.Items.Count; i++)
        {
            if (_sourceFormatCombo.Items[i] is ComboBoxItem item)
            {
                if (format is null && item.Tag is null)
                {
                    _sourceFormatCombo.SelectedIndex = i;
                    return;
                }
                if (format.HasValue && item.Tag is DataFormat f && f == format.Value)
                {
                    _sourceFormatCombo.SelectedIndex = i;
                    return;
                }
            }
        }
        _sourceFormatCombo.SelectedIndex = 0;
    }

    private void SelectTargetFormat(DataFormat format)
    {
        for (int i = 0; i < _targetFormatCombo.Items.Count; i++)
        {
            if (_targetFormatCombo.Items[i] is ComboBoxItem item && item.Tag is DataFormat f && f == format)
            {
                _targetFormatCombo.SelectedIndex = i;
                return;
            }
        }
        _targetFormatCombo.SelectedIndex = 0;
    }

    private void CopyText(string? text, string label)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        _context.Workbench.CopyToClipboard(text);
        _context.Workbench.ShowNotification("Copied", $"Copied {label} to clipboard.", NotificationLevel.Success);
    }

    private static string GetExportFormatLabel(TableExportFormat format) => format switch
    {
        TableExportFormat.SqlInsert => "SQL INSERT",
        TableExportFormat.Markdown => "Markdown Table",
        TableExportFormat.Csv => "CSV",
        TableExportFormat.Json => "JSON",
        _ => "Export"
    };

    private static IReadOnlyList<string> BuildDynamicExampleQueries(JsonNode? root)
    {
        var queries = new List<string>();
        if (root is JsonArray arr && arr.Count > 0)
        {
            queries.Add("$[*]");
            if (arr[0] is JsonObject firstObj)
            {
                string? firstKey = firstObj.Select(kv => kv.Key).FirstOrDefault();
                if (!string.IsNullOrEmpty(firstKey))
                {
                    queries.Add(JsonPathEvaluator.FormatChildPropertyPath("$[*]", firstKey));
                }
            }
            queries.Add("$[0:3]");
            queries.Add("$[-1]");
        }
        else if (root is JsonObject obj)
        {
            foreach (KeyValuePair<string, JsonNode?> kv in obj.Take(3))
            {
                queries.Add(JsonPathEvaluator.FormatChildPropertyPath("$", kv.Key));
            }
            queries.Add("$..*");
        }
        queries.Add("$");
        return queries;
    }

    private static bool HasButtonAncestor(DependencyObject element, DependencyObject stopAt)
    {
        DependencyObject? cur = element;
        while (cur is not null && !ReferenceEquals(cur, stopAt))
        {
            if (cur is Button)
            {
                return true;
            }
            cur = VisualTreeHelper.GetParent(cur);
        }
        return false;
    }
}
