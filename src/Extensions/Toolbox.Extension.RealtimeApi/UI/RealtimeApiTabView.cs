using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Toolbox.Contracts;
using Toolbox.Extension.RealtimeApi.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.UI;
using WinRT.Interop;

namespace Toolbox.Extension.RealtimeApi.UI;

/// <summary>
/// Pure-C# WinUI 3 main tab view for Realtime &amp; GraphQL Studio.
/// Hosts 3 mode workspaces: WebSocket Client, SSE Event Streamer, and GraphQL Studio.
/// </summary>
public sealed class RealtimeApiTabView : UserControl, IDisposable
{
    private readonly IExtensionContext _context;
    private readonly Action<string> _updateStatusBar;
    private readonly Action<SavedEndpointItem> _onSaveEndpoint;

    private readonly WebSocketSessionService _wsService = new();
    private readonly SseClientService _sseService = new();
    private readonly GraphQlClientService _gqlService = new();
    private LoopbackRealtimeServer? _loopbackServer;
    private CancellationTokenSource? _gqlCts;

    private RealtimeMode _activeMode = RealtimeMode.WebSocket;
    private bool _disposed;

    // Header & mode switchers
    private readonly Grid _rootGrid;
    private readonly Button _tabWsBtn;
    private readonly Button _tabSseBtn;
    private readonly Button _tabGqlBtn;
    private readonly Button _saveEndpointBtn;
    private readonly Grid _modeHostGrid;

    // Mode panels
    private readonly Grid _wsPanel;
    private readonly Grid _ssePanel;
    private readonly Grid _gqlPanel;

    // WebSocket controls
    private readonly TextBox _wsUrlBox;
    private readonly TextBox _wsHeadersBox;
    private readonly Button _wsConnectBtn;
    private readonly Border _wsStatusPill;
    private readonly TextBlock _wsStatusText;
    private readonly TextBlock _wsStatsText;
    private readonly TextBox _wsComposerBox;
    private readonly Button _wsSendBtn;
    private readonly ComboBox _wsFilterCombo;
    private readonly TextBox _wsSearchBox;
    private readonly ListView _wsFrameList;
    private readonly TextBox _wsDetailBox;
    private readonly Button _wsGenSchemaBtn;
    private readonly List<WebSocketFrameRecord> _wsFrames = new();
    private WebSocketFrameRecord? _selectedWsFrame;

    // SSE controls
    private readonly TextBox _sseUrlBox;
    private readonly TextBox _sseHeadersBox;
    private readonly Button _sseConnectBtn;
    private readonly Border _sseStatusPill;
    private readonly TextBlock _sseStatusText;
    private readonly TextBlock _sseStatsText;
    private readonly ListView _sseEventList;
    private readonly TextBox _sseDetailBox;
    private readonly Button _sseGenSchemaBtn;
    private readonly List<SseEventRecord> _sseEvents = new();
    private SseEventRecord? _selectedSseEvent;

    // GraphQL controls
    private readonly TextBox _gqlUrlBox;
    private readonly TextBox _gqlHeadersBox;
    private readonly Button _gqlRunBtn;
    private readonly Button _gqlIntrospectBtn;
    private readonly Border _gqlStatusPill;
    private readonly TextBlock _gqlStatusText;
    private readonly TextBox _gqlQueryBox;
    private readonly TextBox _gqlVarsBox;
    private readonly TextBox _gqlResponseBox;
    private readonly Button _gqlGenSchemaBtn;
    private readonly ListView _gqlSchemaList;
    private readonly TextBlock _gqlSchemaSummaryText;
    private readonly List<SchemaDisplayEntry> _schemaEntries = new();

    private sealed record SchemaDisplayEntry(
        string Category,
        string Name,
        string Signature,
        string? Description,
        string? SampleQuery);

    public RealtimeApiTabView(
        IExtensionContext context,
        Action<string> updateStatusBar,
        Action<SavedEndpointItem> onSaveEndpoint)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _updateStatusBar = updateStatusBar ?? throw new ArgumentNullException(nameof(updateStatusBar));
        _onSaveEndpoint = onSaveEndpoint ?? throw new ArgumentNullException(nameof(onSaveEndpoint));

        _rootGrid = new Grid();
        _rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Top mode bar
        var topBar = new Border
        {
            Padding = new Thickness(12, 8, 12, 8),
            BorderThickness = new Thickness(0, 0, 0, 1)
        };
        var topGrid = new Grid();
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var modeTabs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        _tabWsBtn = RealtimeTheme.CreateIconTextButton("\uEC05", "WebSocket Client");
        _tabSseBtn = RealtimeTheme.CreateIconTextButton("\uE95A", "SSE Event Streamer");
        _tabGqlBtn = RealtimeTheme.CreateIconTextButton("\uE943", "GraphQL Studio");
        _tabWsBtn.Click += (_, _) => SwitchMode(RealtimeMode.WebSocket);
        _tabSseBtn.Click += (_, _) => SwitchMode(RealtimeMode.Sse);
        _tabGqlBtn.Click += (_, _) => SwitchMode(RealtimeMode.GraphQl);
        modeTabs.Children.Add(_tabWsBtn);
        modeTabs.Children.Add(_tabSseBtn);
        modeTabs.Children.Add(_tabGqlBtn);

        _saveEndpointBtn = RealtimeTheme.CreateIconTextButton("\uE74E", "Save Endpoint");
        _saveEndpointBtn.Click += (_, _) => SaveCurrentEndpoint();

        topGrid.Children.Add(modeTabs);
        Grid.SetColumn(_saveEndpointBtn, 1);
        topGrid.Children.Add(_saveEndpointBtn);
        topBar.Child = topGrid;
        _rootGrid.Children.Add(topBar);

        _modeHostGrid = new Grid();
        Grid.SetRow(_modeHostGrid, 1);
        _rootGrid.Children.Add(_modeHostGrid);

        // Build WebSocket panel
        _wsUrlBox = new TextBox { PlaceholderText = "ws://127.0.0.1:0/ws or wss://ws.postman-echo.com/raw" };
        _wsHeadersBox = CreateMultilineBox("X-Header: Value (one per line)", 56);
        _wsConnectBtn = RealtimeTheme.CreateIconTextButton("\uE768", "Connect", accent: true);
        _wsStatusText = new TextBlock { Text = "Disconnected", FontSize = 11.5, FontWeight = FontWeights.SemiBold };
        _wsStatusPill = CreateStatusPill(_wsStatusText);
        _wsStatsText = new TextBlock { Text = "0 sent · 0 recv · 0 B", FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
        _wsComposerBox = CreateMultilineBox("{\n  \"type\": \"ping\"\n}", 92);
        _wsSendBtn = RealtimeTheme.CreateIconTextButton("\uE724", "Send", accent: true);
        _wsFilterCombo = new ComboBox { Width = 120 };
        _wsFilterCombo.Items.Add("All");
        _wsFilterCombo.Items.Add("Sent");
        _wsFilterCombo.Items.Add("Received");
        _wsFilterCombo.Items.Add("System");
        _wsFilterCombo.SelectedIndex = 0;
        _wsSearchBox = new TextBox { PlaceholderText = "Filter frames...", Width = 180 };
        _wsFrameList = new ListView { SelectionMode = ListViewSelectionMode.Single };
        _wsDetailBox = CreateMultilineBox("", 140, isReadOnly: true);
        _wsGenSchemaBtn = RealtimeTheme.CreateIconTextButton("\uE943", "Generate JSON Schema");
        _wsPanel = BuildWebSocketPanel();

        // Build SSE panel
        _sseUrlBox = new TextBox { PlaceholderText = "http://127.0.0.1:0/sse or https://..." };
        _sseHeadersBox = CreateMultilineBox("Accept: text/event-stream", 56);
        _sseConnectBtn = RealtimeTheme.CreateIconTextButton("\uE768", "Start Stream", accent: true);
        _sseStatusText = new TextBlock { Text = "Stopped", FontSize = 11.5, FontWeight = FontWeights.SemiBold };
        _sseStatusPill = CreateStatusPill(_sseStatusText);
        _sseStatsText = new TextBlock { Text = "0 events · 0 keepalives", FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
        _sseEventList = new ListView { SelectionMode = ListViewSelectionMode.Single };
        _sseDetailBox = CreateMultilineBox("", 180, isReadOnly: true);
        _sseGenSchemaBtn = RealtimeTheme.CreateIconTextButton("\uE943", "Generate JSON Schema");
        _ssePanel = BuildSsePanel();

        // Build GraphQL panel
        _gqlUrlBox = new TextBox { PlaceholderText = "http://127.0.0.1:0/graphql or https://countries.trevorblades.com/graphql" };
        _gqlHeadersBox = CreateMultilineBox("Authorization: Bearer ...", 56);
        _gqlRunBtn = RealtimeTheme.CreateIconTextButton("\uE768", "Run Query", accent: true);
        _gqlIntrospectBtn = RealtimeTheme.CreateIconTextButton("\uE82D", "Introspect Schema");
        _gqlStatusText = new TextBlock { Text = "Ready", FontSize = 11.5, FontWeight = FontWeights.SemiBold };
        _gqlStatusPill = CreateStatusPill(_gqlStatusText);
        _gqlQueryBox = CreateMultilineBox("query {\n  hello\n}", 200);
        _gqlVarsBox = CreateMultilineBox("{}", 100);
        _gqlResponseBox = CreateMultilineBox("", 240, isReadOnly: true);
        _gqlGenSchemaBtn = RealtimeTheme.CreateIconTextButton("\uE943", "JSON Schema");
        ToolTipService.SetToolTip(_gqlGenSchemaBtn, "Generate JSON Schema");
        _gqlSchemaList = new ListView { SelectionMode = ListViewSelectionMode.Single };
        _gqlSchemaSummaryText = new TextBlock { Text = "Click 'Introspect Schema' to browse queries, mutations, and types.", FontSize = 11.5, TextWrapping = TextWrapping.Wrap };
        _gqlPanel = BuildGraphQlPanel();

        _modeHostGrid.Children.Add(_wsPanel);
        _modeHostGrid.Children.Add(_ssePanel);
        _modeHostGrid.Children.Add(_gqlPanel);

        // Set default presets
        LoadPreset(RealtimePresets.GetBuiltInPresets()[0]);

        // Wire core events
        _wsService.FrameLogged += record => DispatchUi(() =>
        {
            _wsFrames.Add(record);
            if (_wsFrames.Count > 1000)
            {
                _wsFrames.RemoveAt(0);
            }

            RefreshWsFrameList();
        });
        _wsService.StateChanged += snap => DispatchUi(() =>
        {
            UpdateWsStateUi(snap);
        });

        _sseService.EventReceived += record => DispatchUi(() =>
        {
            _sseEvents.Add(record);
            if (_sseEvents.Count > 1000)
            {
                _sseEvents.RemoveAt(0);
            }

            RefreshSseEventList();
        });
        _sseService.StateChanged += snap => DispatchUi(() =>
        {
            UpdateSseStateUi(snap);
        });
        _sseService.ErrorOccurred += msg => DispatchUi(() =>
        {
            _context.Workbench.ShowNotification("SSE Stream Error", msg, NotificationLevel.Error);
        });

        Content = _rootGrid;

        Loaded += (_, _) => ApplyTheme();
        ActualThemeChanged += (_, _) => ApplyTheme();
        Unloaded += (_, _) => DisposeSession();

        SwitchMode(RealtimeMode.WebSocket);
        ApplyTheme();
    }

    public void SwitchMode(RealtimeMode mode)
    {
        _activeMode = mode;
        _wsPanel.Visibility = mode == RealtimeMode.WebSocket ? Visibility.Visible : Visibility.Collapsed;
        _ssePanel.Visibility = mode == RealtimeMode.Sse ? Visibility.Visible : Visibility.Collapsed;
        _gqlPanel.Visibility = mode == RealtimeMode.GraphQl ? Visibility.Visible : Visibility.Collapsed;
        ApplyTheme();
    }

    public void LoadPreset(RealtimePreset preset)
    {
        SwitchMode(preset.Mode);
        switch (preset.Mode)
        {
            case RealtimeMode.WebSocket:
                _wsUrlBox.Text = preset.EndpointUrl;
                _wsHeadersBox.Text = preset.HeadersText;
                _wsComposerBox.Text = preset.PayloadOrQuery;
                break;
            case RealtimeMode.Sse:
                _sseUrlBox.Text = preset.EndpointUrl;
                _sseHeadersBox.Text = preset.HeadersText;
                break;
            case RealtimeMode.GraphQl:
                _gqlUrlBox.Text = preset.EndpointUrl;
                _gqlHeadersBox.Text = preset.HeadersText;
                _gqlQueryBox.Text = preset.PayloadOrQuery;
                _gqlVarsBox.Text = preset.VariablesJson;
                break;
        }
    }

    public void LoadSavedEndpoint(SavedEndpointItem item)
    {
        SwitchMode(item.Mode);
        switch (item.Mode)
        {
            case RealtimeMode.WebSocket:
                _wsUrlBox.Text = item.EndpointUrl;
                _wsHeadersBox.Text = item.HeadersText;
                break;
            case RealtimeMode.Sse:
                _sseUrlBox.Text = item.EndpointUrl;
                _sseHeadersBox.Text = item.HeadersText;
                break;
            case RealtimeMode.GraphQl:
                _gqlUrlBox.Text = item.EndpointUrl;
                _gqlHeadersBox.Text = item.HeadersText;
                break;
        }
    }

    private Grid BuildWebSocketPanel()
    {
        var panel = new Grid { Padding = new Thickness(12), RowSpacing = 10 };
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Row 0: URL + Connect + Status
        var urlRow = new Grid { ColumnSpacing = 8 };
        urlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        urlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        urlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        urlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        urlRow.Children.Add(_wsUrlBox);
        Grid.SetColumn(_wsConnectBtn, 1);
        urlRow.Children.Add(_wsConnectBtn);
        Grid.SetColumn(_wsStatusPill, 2);
        urlRow.Children.Add(_wsStatusPill);
        Grid.SetColumn(_wsStatsText, 3);
        urlRow.Children.Add(_wsStatsText);

        _wsConnectBtn.Click += async (_, _) => await ToggleWebSocketAsync();
        panel.Children.Add(urlRow);

        // Row 1: Headers expander
        var headersExpander = new Expander
        {
            Header = "Request Headers",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = _wsHeadersBox
        };
        Grid.SetRow(headersExpander, 1);
        panel.Children.Add(headersExpander);

        // Row 2: Composer
        var composerCard = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10)
        };
        var compStack = new StackPanel { Spacing = 6 };
        var compBar = new Grid();
        compBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        compBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        compBar.Children.Add(new TextBlock { Text = "Message Composer", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });

        var compActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var prettyBtn = new Button { Content = "Format JSON", FontSize = 11.5, Padding = new Thickness(8, 4, 8, 4) };
        prettyBtn.Click += (_, _) => _wsComposerBox.Text = GraphQlClientService.TryPrettyPrintJson(_wsComposerBox.Text);
        compActions.Children.Add(prettyBtn);
        compActions.Children.Add(_wsSendBtn);
        _wsSendBtn.Click += async (_, _) => await SendWebSocketMessageAsync();
        Grid.SetColumn(compActions, 1);
        compBar.Children.Add(compActions);

        compStack.Children.Add(compBar);
        compStack.Children.Add(_wsComposerBox);
        composerCard.Child = compStack;
        Grid.SetRow(composerCard, 2);
        panel.Children.Add(composerCard);

        // Row 3: Frame Log + Detail viewer
        var logGrid = new Grid { ColumnSpacing = 10 };
        logGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
        logGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var leftLog = new Grid { RowSpacing = 6 };
        leftLog.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        leftLog.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var filterBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        filterBar.Children.Add(_wsFilterCombo);
        filterBar.Children.Add(_wsSearchBox);
        var clearBtn = new Button { Content = "Clear", Padding = new Thickness(8, 4, 8, 4) };
        clearBtn.Click += (_, _) =>
        {
            _wsFrames.Clear();
            _selectedWsFrame = null;
            _wsDetailBox.Text = string.Empty;
            RefreshWsFrameList();
        };
        filterBar.Children.Add(clearBtn);
        _wsFilterCombo.SelectionChanged += (_, _) => RefreshWsFrameList();
        _wsSearchBox.TextChanged += (_, _) => RefreshWsFrameList();

        leftLog.Children.Add(filterBar);
        Grid.SetRow(_wsFrameList, 1);
        leftLog.Children.Add(_wsFrameList);
        _wsFrameList.SelectionChanged += (_, _) =>
        {
            if (_wsFrameList.SelectedItem is ListViewItem { Tag: WebSocketFrameRecord rec })
            {
                _selectedWsFrame = rec;
                _wsDetailBox.Text = rec.IsJson ? GraphQlClientService.TryPrettyPrintJson(rec.Payload) : rec.Payload;
                _wsGenSchemaBtn.IsEnabled = rec.IsJson;
            }
        };

        var rightDetail = new Grid { RowSpacing = 6 };
        rightDetail.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rightDetail.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var detailBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var copyBtn = RealtimeTheme.CreateIconTextButton("\uE8C8", "Copy");
        copyBtn.Click += (_, _) => CopyToClipboard(_wsDetailBox.Text, "Frame payload copied.");
        _wsGenSchemaBtn.IsEnabled = false;
        _wsGenSchemaBtn.Click += async (_, _) => await GenerateJsonSchemaAsync("WebSocket Frame", _wsDetailBox.Text);
        detailBar.Children.Add(copyBtn);
        detailBar.Children.Add(_wsGenSchemaBtn);
        rightDetail.Children.Add(detailBar);

        Grid.SetRow(_wsDetailBox, 1);
        rightDetail.Children.Add(_wsDetailBox);

        logGrid.Children.Add(leftLog);
        Grid.SetColumn(rightDetail, 1);
        logGrid.Children.Add(rightDetail);
        Grid.SetRow(logGrid, 3);
        panel.Children.Add(logGrid);

        return panel;
    }

    private Grid BuildSsePanel()
    {
        var panel = new Grid { Padding = new Thickness(12), RowSpacing = 10 };
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var urlRow = new Grid { ColumnSpacing = 8 };
        urlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        urlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        urlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        urlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        urlRow.Children.Add(_sseUrlBox);
        Grid.SetColumn(_sseConnectBtn, 1);
        urlRow.Children.Add(_sseConnectBtn);
        Grid.SetColumn(_sseStatusPill, 2);
        urlRow.Children.Add(_sseStatusPill);
        Grid.SetColumn(_sseStatsText, 3);
        urlRow.Children.Add(_sseStatsText);

        _sseConnectBtn.Click += async (_, _) => await ToggleSseAsync();
        panel.Children.Add(urlRow);

        var headersExpander = new Expander
        {
            Header = "Request Headers",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = _sseHeadersBox
        };
        Grid.SetRow(headersExpander, 1);
        panel.Children.Add(headersExpander);

        var splitGrid = new Grid { ColumnSpacing = 10 };
        splitGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
        splitGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var leftPane = new Grid { RowSpacing = 6 };
        leftPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        leftPane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var leftBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        leftBar.Children.Add(new TextBlock { Text = "Event Stream (Time · Event · Id · Data)", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        var clearBtn = new Button { Content = "Clear", Padding = new Thickness(8, 4, 8, 4) };
        clearBtn.Click += (_, _) =>
        {
            _sseEvents.Clear();
            _selectedSseEvent = null;
            _sseDetailBox.Text = string.Empty;
            RefreshSseEventList();
        };
        leftBar.Children.Add(clearBtn);
        leftPane.Children.Add(leftBar);
        Grid.SetRow(_sseEventList, 1);
        leftPane.Children.Add(_sseEventList);

        _sseEventList.SelectionChanged += (_, _) =>
        {
            if (_sseEventList.SelectedItem is ListViewItem { Tag: SseEventRecord rec })
            {
                _selectedSseEvent = rec;
                _sseDetailBox.Text = rec.IsJson ? GraphQlClientService.TryPrettyPrintJson(rec.Data) : rec.Data;
                _sseGenSchemaBtn.IsEnabled = rec.IsJson;
            }
        };

        var rightPane = new Grid { RowSpacing = 6 };
        rightPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rightPane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var rightBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var copyBtn = RealtimeTheme.CreateIconTextButton("\uE8C8", "Copy");
        copyBtn.Click += (_, _) => CopyToClipboard(_sseDetailBox.Text, "SSE event data copied.");
        _sseGenSchemaBtn.IsEnabled = false;
        _sseGenSchemaBtn.Click += async (_, _) => await GenerateJsonSchemaAsync("SSE Event", _sseDetailBox.Text);
        rightBar.Children.Add(copyBtn);
        rightBar.Children.Add(_sseGenSchemaBtn);
        rightPane.Children.Add(rightBar);
        Grid.SetRow(_sseDetailBox, 1);
        rightPane.Children.Add(_sseDetailBox);

        splitGrid.Children.Add(leftPane);
        Grid.SetColumn(rightPane, 1);
        splitGrid.Children.Add(rightPane);
        Grid.SetRow(splitGrid, 2);
        panel.Children.Add(splitGrid);

        return panel;
    }

    private Grid BuildGraphQlPanel()
    {
        var panel = new Grid { Padding = new Thickness(12), RowSpacing = 10 };
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var urlRow = new Grid { ColumnSpacing = 8 };
        urlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        urlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        urlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        urlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        urlRow.Children.Add(_gqlUrlBox);
        Grid.SetColumn(_gqlRunBtn, 1);
        urlRow.Children.Add(_gqlRunBtn);
        Grid.SetColumn(_gqlIntrospectBtn, 2);
        urlRow.Children.Add(_gqlIntrospectBtn);
        Grid.SetColumn(_gqlStatusPill, 3);
        urlRow.Children.Add(_gqlStatusPill);

        _gqlRunBtn.Click += async (_, _) => await RunGraphQlQueryAsync();
        _gqlIntrospectBtn.Click += async (_, _) => await IntrospectGraphQlAsync();
        panel.Children.Add(urlRow);

        var headersExpander = new Expander
        {
            Header = "HTTP Headers",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = _gqlHeadersBox
        };
        Grid.SetRow(headersExpander, 1);
        panel.Children.Add(headersExpander);

        var bodyGrid = new Grid { ColumnSpacing = 10 };
        bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.85, GridUnitType.Star) });

        // Col 0: Query + Variables
        var leftEditor = new Grid { RowSpacing = 6 };
        leftEditor.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        leftEditor.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.5, GridUnitType.Star) });
        leftEditor.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        leftEditor.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        leftEditor.Children.Add(new TextBlock { Text = "Query / Mutation", FontWeight = FontWeights.SemiBold });
        Grid.SetRow(_gqlQueryBox, 1);
        leftEditor.Children.Add(_gqlQueryBox);

        var varsBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        varsBar.Children.Add(new TextBlock { Text = "Variables (JSON)", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        var fmtVarsBtn = new Button { Content = "Format & Validate", FontSize = 11, Padding = new Thickness(8, 3, 8, 3) };
        fmtVarsBtn.Click += (_, _) =>
        {
            var (ok, formatted, err) = GraphQlClientService.FormatAndValidateVariables(_gqlVarsBox.Text);
            if (ok)
            {
                _gqlVarsBox.Text = formatted;
                _context.Workbench.ShowNotification("Variables Valid", "GraphQL variables JSON formatted.", NotificationLevel.Success);
            }
            else
            {
                _context.Workbench.ShowNotification("Invalid Variables", err ?? "Invalid JSON", NotificationLevel.Warning);
            }
        };
        varsBar.Children.Add(fmtVarsBtn);
        Grid.SetRow(varsBar, 2);
        leftEditor.Children.Add(varsBar);
        Grid.SetRow(_gqlVarsBox, 3);
        leftEditor.Children.Add(_gqlVarsBox);

        // Col 1: Response JSON
        var midResponse = new Grid { RowSpacing = 6 };
        midResponse.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        midResponse.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var respBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        respBar.Children.Add(new TextBlock { Text = "Response", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        var copyRespBtn = RealtimeTheme.CreateIconTextButton("\uE8C8", "Copy");
        copyRespBtn.Click += (_, _) => CopyToClipboard(_gqlResponseBox.Text, "GraphQL response copied.");
        var saveRespBtn = RealtimeTheme.CreateIconTextButton("\uE74E", "Save");
        saveRespBtn.Click += async (_, _) => await SaveTextWithPickerAsync("graphql-response.json", ".json", _gqlResponseBox.Text);
        _gqlGenSchemaBtn.IsEnabled = false;
        _gqlGenSchemaBtn.Click += async (_, _) => await GenerateJsonSchemaAsync("GraphQL Response", _gqlResponseBox.Text);
        respBar.Children.Add(copyRespBtn);
        respBar.Children.Add(saveRespBtn);
        respBar.Children.Add(_gqlGenSchemaBtn);
        midResponse.Children.Add(respBar);
        Grid.SetRow(_gqlResponseBox, 1);
        midResponse.Children.Add(_gqlResponseBox);

        // Col 2: Introspected Schema Explorer
        var rightSchema = new Grid { RowSpacing = 6 };
        rightSchema.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rightSchema.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rightSchema.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        rightSchema.Children.Add(new TextBlock { Text = "Schema Explorer", FontWeight = FontWeights.SemiBold });
        Grid.SetRow(_gqlSchemaSummaryText, 1);
        rightSchema.Children.Add(_gqlSchemaSummaryText);
        Grid.SetRow(_gqlSchemaList, 2);
        rightSchema.Children.Add(_gqlSchemaList);

        _gqlSchemaList.SelectionChanged += (_, _) =>
        {
            if (_gqlSchemaList.SelectedItem is ListViewItem { Tag: SchemaDisplayEntry entry } &&
                !string.IsNullOrWhiteSpace(entry.SampleQuery))
            {
                _gqlQueryBox.Text = entry.SampleQuery;
            }
        };

        bodyGrid.Children.Add(leftEditor);
        Grid.SetColumn(midResponse, 1);
        bodyGrid.Children.Add(midResponse);
        Grid.SetColumn(rightSchema, 2);
        bodyGrid.Children.Add(rightSchema);

        Grid.SetRow(bodyGrid, 2);
        panel.Children.Add(bodyGrid);

        return panel;
    }

    private string ResolveLoopbackUrl(string rawUrl, RealtimeMode mode)
    {
        string trimmed = rawUrl.Trim();
        if (!trimmed.Contains(":0/", StringComparison.Ordinal))
        {
            return trimmed;
        }

        if (_loopbackServer is null)
        {
            _loopbackServer = new LoopbackRealtimeServer();
            _loopbackServer.Start();
        }

        return mode switch
        {
            RealtimeMode.WebSocket => _loopbackServer.WebSocketUrl,
            RealtimeMode.Sse => _loopbackServer.SseUrl,
            RealtimeMode.GraphQl => _loopbackServer.GraphQlUrl,
            _ => trimmed
        };
    }

    private async Task ToggleWebSocketAsync()
    {
        if (_wsService.IsConnected)
        {
            await _wsService.DisconnectAsync();
            return;
        }

        string url = ResolveLoopbackUrl(_wsUrlBox.Text, RealtimeMode.WebSocket);
        if (!string.Equals(url, _wsUrlBox.Text.Trim(), StringComparison.Ordinal))
        {
            _wsUrlBox.Text = url;
        }

        Dictionary<string, string> headers = RealtimePresets.ParseHeadersText(_wsHeadersBox.Text);
        try
        {
            _wsConnectBtn.IsEnabled = false;
            await _wsService.ConnectAsync(url, headers);
        }
        catch (Exception ex)
        {
            _context.Workbench.ShowNotification("WebSocket Connect Failed", ex.Message, NotificationLevel.Error);
        }
        finally
        {
            _wsConnectBtn.IsEnabled = true;
        }
    }

    private async Task SendWebSocketMessageAsync()
    {
        if (!_wsService.IsConnected)
        {
            _context.Workbench.ShowNotification("Not Connected", "Connect to a WebSocket endpoint first.", NotificationLevel.Warning);
            return;
        }

        try
        {
            await _wsService.SendTextAsync(_wsComposerBox.Text);
        }
        catch (Exception ex)
        {
            _context.Workbench.ShowNotification("Send Failed", ex.Message, NotificationLevel.Error);
        }
    }

    private async Task ToggleSseAsync()
    {
        if (_sseService.IsStreaming)
        {
            await _sseService.StopAsync();
            return;
        }

        string url = ResolveLoopbackUrl(_sseUrlBox.Text, RealtimeMode.Sse);
        if (!string.Equals(url, _sseUrlBox.Text.Trim(), StringComparison.Ordinal))
        {
            _sseUrlBox.Text = url;
        }

        Dictionary<string, string> headers = RealtimePresets.ParseHeadersText(_sseHeadersBox.Text);
        try
        {
            _sseConnectBtn.IsEnabled = false;
            await _sseService.StartAsync(url, headers);
        }
        catch (Exception ex)
        {
            _context.Workbench.ShowNotification("SSE Connect Failed", ex.Message, NotificationLevel.Error);
        }
        finally
        {
            _sseConnectBtn.IsEnabled = true;
        }
    }

    private async Task RunGraphQlQueryAsync()
    {
        string url = ResolveLoopbackUrl(_gqlUrlBox.Text, RealtimeMode.GraphQl);
        if (!string.Equals(url, _gqlUrlBox.Text.Trim(), StringComparison.Ordinal))
        {
            _gqlUrlBox.Text = url;
        }

        _gqlCts?.Cancel();
        _gqlCts?.Dispose();
        _gqlCts = new CancellationTokenSource();

        _gqlRunBtn.IsEnabled = false;
        _gqlStatusText.Text = "Running...";
        try
        {
            var req = new GraphQlRequest(
                url,
                _gqlQueryBox.Text,
                _gqlVarsBox.Text,
                Headers: RealtimePresets.ParseHeadersText(_gqlHeadersBox.Text));

            GraphQlResponse resp = await _gqlService.ExecuteAsync(req, _gqlCts.Token);
            _gqlResponseBox.Text = string.IsNullOrEmpty(resp.FormattedBody) ? (resp.ErrorMessage ?? string.Empty) : resp.FormattedBody;
            _gqlGenSchemaBtn.IsEnabled = WebSocketSessionService.LooksLikeJson(_gqlResponseBox.Text);

            _gqlStatusText.Text = resp.StatusCode > 0
                ? $"HTTP {resp.StatusCode} · {resp.ElapsedMs} ms"
                : $"Error · {resp.ElapsedMs} ms";
            if (!resp.IsSuccess && !string.IsNullOrWhiteSpace(resp.ErrorMessage))
            {
                _context.Workbench.ShowNotification("GraphQL Error", resp.ErrorMessage, NotificationLevel.Warning);
            }
        }
        catch (Exception ex)
        {
            _gqlStatusText.Text = "Failed";
            _gqlResponseBox.Text = ex.Message;
        }
        finally
        {
            _gqlRunBtn.IsEnabled = true;
        }
    }

    private async Task IntrospectGraphQlAsync()
    {
        string url = ResolveLoopbackUrl(_gqlUrlBox.Text, RealtimeMode.GraphQl);
        if (!string.Equals(url, _gqlUrlBox.Text.Trim(), StringComparison.Ordinal))
        {
            _gqlUrlBox.Text = url;
        }

        _gqlCts?.Cancel();
        _gqlCts?.Dispose();
        _gqlCts = new CancellationTokenSource();

        _gqlIntrospectBtn.IsEnabled = false;
        _gqlStatusText.Text = "Introspecting...";
        try
        {
            var (schema, resp) = await _gqlService.IntrospectAsync(
                url,
                RealtimePresets.ParseHeadersText(_gqlHeadersBox.Text),
                _gqlCts.Token);

            if (schema is null)
            {
                _gqlStatusText.Text = "Introspection failed";
                _gqlResponseBox.Text = string.IsNullOrEmpty(resp.FormattedBody) ? (resp.ErrorMessage ?? "Failed") : resp.FormattedBody;
                return;
            }

            _gqlStatusText.Text = $"Schema loaded · {resp.ElapsedMs} ms";
            PopulateSchemaExplorer(schema);
        }
        catch (Exception ex)
        {
            _gqlStatusText.Text = "Introspection error";
            _context.Workbench.ShowNotification("Introspection Error", ex.Message, NotificationLevel.Error);
        }
        finally
        {
            _gqlIntrospectBtn.IsEnabled = true;
        }
    }

    private void PopulateSchemaExplorer(GraphQlSchemaSummary schema)
    {
        _schemaEntries.Clear();

        foreach (GraphQlFieldSummary q in schema.Queries)
        {
            string argsSig = q.Args.Count > 0
                ? "(" + string.Join(", ", q.Args.Select(a => $"{a.Name}: {a.TypeDisplay}")) + ")"
                : string.Empty;
            _schemaEntries.Add(new SchemaDisplayEntry(
                "Query",
                q.Name,
                $"{q.Name}{argsSig}: {q.ReturnTypeDisplay}",
                q.Description,
                $"query {{\n  {q.Name}\n}}"));
        }

        foreach (GraphQlFieldSummary m in schema.Mutations)
        {
            string argsSig = m.Args.Count > 0
                ? "(" + string.Join(", ", m.Args.Select(a => $"{a.Name}: {a.TypeDisplay}")) + ")"
                : string.Empty;
            _schemaEntries.Add(new SchemaDisplayEntry(
                "Mutation",
                m.Name,
                $"{m.Name}{argsSig}: {m.ReturnTypeDisplay}",
                m.Description,
                $"mutation {{\n  {m.Name}\n}}"));
        }

        foreach (GraphQlTypeSummary t in schema.Types)
        {
            _schemaEntries.Add(new SchemaDisplayEntry(
                t.Kind,
                t.Name,
                $"{t.Kind.ToLowerInvariant()} {t.Name} ({t.Fields.Count} fields)",
                t.Description,
                null));
        }

        _gqlSchemaSummaryText.Text = $"{schema.Queries.Count} queries · {schema.Mutations.Count} mutations · {schema.Types.Count} types";
        RefreshSchemaList();
    }

    private void RefreshSchemaList()
    {
        bool isLight = RealtimeTheme.IsLight(this);
        _gqlSchemaList.Items.Clear();

        foreach (SchemaDisplayEntry entry in _schemaEntries)
        {
            var stack = new StackPanel { Spacing = 2, Padding = new Thickness(2, 3, 2, 3) };
            var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            Color badgeColor = entry.Category switch
            {
                "Query" => isLight ? Color.FromArgb(255, 0, 120, 212) : Color.FromArgb(255, 76, 194, 255),
                "Mutation" => isLight ? Color.FromArgb(255, 177, 45, 126) : Color.FromArgb(255, 232, 114, 186),
                _ => isLight ? Color.FromArgb(255, 90, 90, 100) : Color.FromArgb(255, 160, 160, 175)
            };
            top.Children.Add(RealtimeTheme.CreateBadge(entry.Category, badgeColor, isLight));
            top.Children.Add(new TextBlock
            {
                Text = entry.Signature,
                FontFamily = RealtimeTheme.MonospaceFont,
                FontSize = 11.5,
                Foreground = RealtimeTheme.PrimaryText(this),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            stack.Children.Add(top);

            if (!string.IsNullOrWhiteSpace(entry.Description))
            {
                stack.Children.Add(new TextBlock
                {
                    Text = entry.Description,
                    FontSize = 11,
                    Foreground = RealtimeTheme.SecondaryText(this),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
            }

            _gqlSchemaList.Items.Add(new ListViewItem { Content = stack, Tag = entry });
        }
    }

    private void RefreshWsFrameList()
    {
        string filterMode = (_wsFilterCombo.SelectedItem as string) ?? "All";
        string search = _wsSearchBox.Text?.Trim() ?? string.Empty;
        bool isLight = RealtimeTheme.IsLight(this);

        _wsFrameList.Items.Clear();
        IEnumerable<WebSocketFrameRecord> query = _wsFrames;

        if (!string.Equals(filterMode, "All", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(f => string.Equals(f.Direction.ToString(), filterMode, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrEmpty(search))
        {
            query = query.Where(f => f.Payload.Contains(search, StringComparison.OrdinalIgnoreCase));
        }

        foreach (WebSocketFrameRecord rec in query.TakeLast(250))
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Padding = new Thickness(2) };
            Color dirColor = rec.Direction switch
            {
                WebSocketFrameDirection.Sent => isLight ? Color.FromArgb(255, 0, 120, 212) : Color.FromArgb(255, 76, 194, 255),
                WebSocketFrameDirection.Received => isLight ? Color.FromArgb(255, 16, 124, 16) : Color.FromArgb(255, 108, 203, 95),
                _ => isLight ? Color.FromArgb(255, 120, 120, 130) : Color.FromArgb(255, 170, 170, 180)
            };

            row.Children.Add(new TextBlock
            {
                Text = rec.Timestamp.ToString("HH:mm:ss.fff"),
                FontFamily = RealtimeTheme.MonospaceFont,
                FontSize = 11,
                Foreground = RealtimeTheme.SecondaryText(this),
                VerticalAlignment = VerticalAlignment.Center
            });
            row.Children.Add(RealtimeTheme.CreateBadge(rec.Direction.ToString().ToUpperInvariant(), dirColor, isLight));
            row.Children.Add(new TextBlock
            {
                Text = rec.Payload.Replace('\r', ' ').Replace('\n', ' '),
                FontFamily = RealtimeTheme.MonospaceFont,
                FontSize = 11.5,
                Foreground = RealtimeTheme.PrimaryText(this),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            });

            _wsFrameList.Items.Add(new ListViewItem { Content = row, Tag = rec });
        }
    }

    private void RefreshSseEventList()
    {
        bool isLight = RealtimeTheme.IsLight(this);
        _sseEventList.Items.Clear();

        foreach (SseEventRecord rec in _sseEvents.TakeLast(250))
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Padding = new Thickness(2) };
            row.Children.Add(new TextBlock
            {
                Text = rec.Timestamp.ToString("HH:mm:ss"),
                FontFamily = RealtimeTheme.MonospaceFont,
                FontSize = 11,
                Foreground = RealtimeTheme.SecondaryText(this),
                VerticalAlignment = VerticalAlignment.Center
            });
            row.Children.Add(RealtimeTheme.CreateBadge(
                rec.EventType,
                RealtimeTheme.ModeColor(RealtimeMode.Sse, isLight),
                isLight));
            if (!string.IsNullOrEmpty(rec.Id))
            {
                row.Children.Add(new TextBlock
                {
                    Text = $"#{rec.Id}",
                    FontSize = 11,
                    Foreground = RealtimeTheme.SecondaryText(this),
                    VerticalAlignment = VerticalAlignment.Center
                });
            }

            row.Children.Add(new TextBlock
            {
                Text = rec.Data.Replace('\r', ' ').Replace('\n', ' '),
                FontFamily = RealtimeTheme.MonospaceFont,
                FontSize = 11.5,
                Foreground = RealtimeTheme.PrimaryText(this),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            });

            _sseEventList.Items.Add(new ListViewItem { Content = row, Tag = rec });
        }
    }

    private void UpdateWsStateUi(WebSocketStateSnapshot snap)
    {
        _wsStatusText.Text = snap.StatusText;
        long totalFrames = snap.SentFrames + snap.ReceivedFrames;
        _wsStatsText.Text = $"{snap.SentFrames} sent · {snap.ReceivedFrames} recv · {snap.SentBytes + snap.ReceivedBytes} B";
        _wsConnectBtn.Content = CreateBtnContent(snap.IsConnected ? "\uE71A" : "\uE768", snap.IsConnected ? "Disconnect" : "Connect");

        _wsStatusPill.BorderBrush = snap.IsConnected ? RealtimeTheme.SuccessBrush(this) : RealtimeTheme.CardBorder(this);
        _wsStatusText.Foreground = snap.IsConnected ? RealtimeTheme.SuccessBrush(this) : RealtimeTheme.SecondaryText(this);

        _updateStatusBar(snap.IsConnected
            ? $"WS: Connected ({totalFrames} frames)"
            : "WS: Disconnected");
    }

    private void UpdateSseStateUi(SseStateSnapshot snap)
    {
        _sseStatusText.Text = snap.StatusText;
        _sseStatsText.Text = $"{snap.EventCount} events · {snap.CommentCount} keepalives";
        _sseConnectBtn.Content = CreateBtnContent(snap.IsStreaming ? "\uE71A" : "\uE768", snap.IsStreaming ? "Stop Stream" : "Start Stream");
        _sseStatusPill.BorderBrush = snap.IsStreaming ? RealtimeTheme.SuccessBrush(this) : RealtimeTheme.CardBorder(this);
        _sseStatusText.Foreground = snap.IsStreaming ? RealtimeTheme.SuccessBrush(this) : RealtimeTheme.SecondaryText(this);
    }

    private void SaveCurrentEndpoint()
    {
        string url = _activeMode switch
        {
            RealtimeMode.WebSocket => _wsUrlBox.Text.Trim(),
            RealtimeMode.Sse => _sseUrlBox.Text.Trim(),
            RealtimeMode.GraphQl => _gqlUrlBox.Text.Trim(),
            _ => string.Empty
        };

        if (string.IsNullOrWhiteSpace(url))
        {
            _context.Workbench.ShowNotification("Empty Endpoint", "Enter an endpoint URL before saving.", NotificationLevel.Warning);
            return;
        }

        string headers = _activeMode switch
        {
            RealtimeMode.WebSocket => _wsHeadersBox.Text,
            RealtimeMode.Sse => _sseHeadersBox.Text,
            RealtimeMode.GraphQl => _gqlHeadersBox.Text,
            _ => string.Empty
        };

        string name = Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
            ? $"{uri.Host}{uri.AbsolutePath}"
            : url;

        var item = new SavedEndpointItem(
            Id: $"{_activeMode}:{url}".ToLowerInvariant(),
            Name: name,
            Mode: _activeMode,
            EndpointUrl: url,
            HeadersText: headers,
            LastUsedUtc: DateTimeOffset.UtcNow);

        _onSaveEndpoint(item);
        _context.Workbench.ShowNotification("Endpoint Saved", $"Bookmarked '{name}'.", NotificationLevel.Success);
    }

    private async Task GenerateJsonSchemaAsync(string title, string jsonText)
    {
        if (string.IsNullOrWhiteSpace(jsonText))
        {
            return;
        }

        try
        {
            await _context.Commands.ExecuteCommandAsync("jsonSchema.generateFromJsonText", jsonText);
        }
        catch (Exception ex)
        {
            _context.Workbench.ShowNotification("Schema Generation Failed", $"{title}: {ex.Message}", NotificationLevel.Error);
        }
    }

    private void CopyToClipboard(string text, string toast)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        var pkg = new DataPackage();
        pkg.SetText(text);
        Clipboard.SetContent(pkg);
        _context.Workbench.ShowNotification("Copied", toast, NotificationLevel.Info);
    }

    private async Task SaveTextWithPickerAsync(string suggestedName, string singleDotExtension, string content)
    {
        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = suggestedName
        };
        picker.FileTypeChoices.Add("JSON File", [singleDotExtension]);

        if (_context.MainWindowHandle != IntPtr.Zero)
        {
            InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);
        }

        StorageFile? file = await picker.PickSaveFileAsync();
        if (file is not null)
        {
            await FileIO.WriteTextAsync(file, content);
            _context.Workbench.ShowNotification("Saved", $"Exported to {file.Name}.", NotificationLevel.Success);
        }
    }

    private void ApplyTheme()
    {
        _rootGrid.Background = RealtimeTheme.PageBackground(this);

        StyleModeTab(_tabWsBtn, _activeMode == RealtimeMode.WebSocket);
        StyleModeTab(_tabSseBtn, _activeMode == RealtimeMode.Sse);
        StyleModeTab(_tabGqlBtn, _activeMode == RealtimeMode.GraphQl);

        _wsComposerBox.Background = RealtimeTheme.CodeSurface(this);
        _wsDetailBox.Background = RealtimeTheme.CodeSurface(this);
        _sseDetailBox.Background = RealtimeTheme.CodeSurface(this);
        _gqlQueryBox.Background = RealtimeTheme.CodeSurface(this);
        _gqlVarsBox.Background = RealtimeTheme.CodeSurface(this);
        _gqlResponseBox.Background = RealtimeTheme.CodeSurface(this);

        RefreshWsFrameList();
        RefreshSseEventList();
        RefreshSchemaList();
    }

    private void StyleModeTab(Button btn, bool active)
    {
        btn.Background = active ? RealtimeTheme.SubtleSurface(this) : new SolidColorBrush(Colors.Transparent);
        btn.BorderBrush = active ? RealtimeTheme.AccentBrush(this) : new SolidColorBrush(Colors.Transparent);
        btn.BorderThickness = new Thickness(1);
    }

    private static TextBox CreateMultilineBox(string placeholder, double minHeight, bool isReadOnly = false)
    {
        var tb = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = RealtimeTheme.MonospaceFont,
            FontSize = 12.5,
            MinHeight = minHeight,
            IsReadOnly = isReadOnly,
            PlaceholderText = placeholder
        };
        ScrollViewer.SetVerticalScrollBarVisibility(tb, ScrollBarVisibility.Auto);
        return tb;
    }

    private static Border CreateStatusPill(TextBlock textBlock) =>
        new()
        {
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(10, 4, 10, 4),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = textBlock
        };

    private static StackPanel CreateBtnContent(string glyph, string label)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        p.Children.Add(RealtimeTheme.Icon(glyph, 13));
        p.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        return p;
    }

    private void DispatchUi(Action action)
    {
        if (_disposed)
        {
            return;
        }

        _context.Workbench.DispatchOnUIThread(action);
    }

    public void DisposeSession()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _gqlCts?.Cancel();
        _gqlCts?.Dispose();
        _gqlCts = null;

        _wsService.Dispose();
        _sseService.Dispose();
        _gqlService.Dispose();
        _loopbackServer?.Dispose();
        _loopbackServer = null;
    }

    public void Dispose() => DisposeSession();
}
