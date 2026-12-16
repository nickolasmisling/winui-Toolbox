using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Toolbox.Contracts;
using Toolbox.Extension.NetworkStudio.Core;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using WinRT.Interop;

namespace Toolbox.Extension.NetworkStudio.UI;

/// <summary>
/// Pure-C# WinUI 3 main workspace for Network &amp; Mock Studio with 4 integrated modes:
/// 1. HTTP Mock Server (Routes Editor + Live Traffic Inspector + Self-Test + Schema handoff)
/// 2. Port &amp; Ping Probes (Concurrent TCP Port Scanner + ICMP Ping Latency Card)
/// 3. DNS &amp; TLS Inspector (A/AAAA/Aliases + Live X.509 Certificate Inspector)
/// 4. CIDR Subnet Calculator (Instant IPv4/CIDR math + 32-bit Visual Binary Bit-Grid)
/// </summary>
internal sealed class NetworkStudioTabView : UserControl
{
    private const string JsonSchemaFromTextCommand = "jsonSchema.generateFromJsonText";

    private static readonly HttpClient SelfTestHttpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(10)
    };

    private static readonly string[] HttpMethods = ["GET", "POST", "PUT", "PATCH", "DELETE", "OPTIONS", "*"];

    private readonly IExtensionContext _context;
    private readonly LocalMockServerService _mockServer;
    private readonly NetworkProbeService _probeService;
    private readonly Func<int, MockServerStartResult> _onStartServer;
    private readonly Action _onStopServer;
    private readonly Action<NetworkStudioTabView>? _onUnloadedCallback;

    private NetworkStudioMode _activeMode = NetworkStudioMode.MockServer;
    private bool _subscribedToServer;
    private bool _suppressSubnetSync;

    private CancellationTokenSource? _probeCts;
    private CancellationTokenSource? _tlsDnsCts;

    // Top bar & mode switcher
    private readonly Border _topBarBorder;
    private readonly Border _headerServerPill;
    private readonly TextBlock _headerServerPillText;
    private readonly Dictionary<NetworkStudioMode, (Button Button, Border Indicator, Grid Panel)> _modeTabs = new();

    // ==================== MODE 1: HTTP MOCK SERVER ====================
    private string? _selectedRouteId;
    private string? _selectedTrafficId;

    private readonly TextBox _mockPortBox;
    private readonly Button _mockStartStopBtn;
    private readonly FontIcon _mockStartStopIcon;
    private readonly TextBlock _mockStartStopLabel;
    private readonly Border _mockUrlBorder;
    private readonly TextBlock _mockUrlText;
    private readonly TextBlock _routesHeaderLabel;
    private readonly StackPanel _routesListPanel;
    private readonly ComboBox _routeMethodCombo;
    private readonly TextBox _routePathBox;
    private readonly TextBox _routeNameBox;
    private readonly TextBox _routeStatusBox;
    private readonly TextBox _routeLatencyBox;
    private readonly TextBox _routeContentTypeBox;
    private readonly TextBox _routeHeadersBox;
    private readonly TextBox _routeBodyBox;
    private readonly TextBlock _trafficHeaderLabel;
    private readonly TextBox _trafficFilterBox;
    private readonly StackPanel _trafficListPanel;
    private readonly StackPanel _trafficDetailBadges;
    private readonly TextBox _trafficDetailBox;

    // ==================== MODE 2: PORT & PING PROBES ====================
    private readonly TextBox _probeHostBox;
    private readonly TextBox _probePortsBox;
    private readonly TextBox _probeTimeoutBox;
    private readonly Button _probeCancelBtn;
    private readonly ProgressBar _probeProgressBar;
    private readonly TextBlock _probeStatusText;
    private readonly Border _pingCardBorder;
    private readonly StackPanel _pingCardContent;
    private readonly StackPanel _portSummaryBadges;
    private readonly Border _portTableHeaderBorder;
    private readonly StackPanel _portResultsPanel;

    private IReadOnlyList<PortProbeResult> _lastPortResults = Array.Empty<PortProbeResult>();
    private PingProbeResult? _lastPingResult;

    // ==================== MODE 3: DNS & TLS INSPECTOR ====================
    private readonly TextBox _tlsHostBox;
    private readonly TextBox _tlsPortBox;
    private readonly Button _tlsCancelBtn;
    private readonly ProgressBar _tlsProgressBar;
    private readonly TextBlock _tlsStatusText;
    private readonly Border _dnsCardBorder;
    private readonly StackPanel _dnsCardContent;
    private readonly Border _tlsCardBorder;
    private readonly StackPanel _tlsCardContent;

    private DnsLookupResult? _lastDnsResult;
    private TlsCertInspectionResult? _lastTlsResult;

    // ==================== MODE 4: CIDR SUBNET CALCULATOR ====================
    private readonly TextBox _cidrInputBox;
    private readonly Slider _cidrPrefixSlider;
    private readonly TextBlock _cidrPrefixLabel;
    private readonly Border _cidrErrorBanner;
    private readonly TextBlock _cidrErrorText;
    private readonly StackPanel _cidrBadgesPanel;
    private readonly Grid _cidrMetricsGrid;
    private readonly Border _cidrBitGridCard;
    private readonly StackPanel _cidrBitGridContent;

    private SubnetCalculationResult? _lastSubnetResult;

    public NetworkStudioTabView(
        IExtensionContext context,
        LocalMockServerService mockServer,
        NetworkProbeService probeService,
        Func<int, MockServerStartResult> onStartServer,
        Action onStopServer,
        Action<NetworkStudioTabView>? onUnloadedCallback = null)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _mockServer = mockServer ?? throw new ArgumentNullException(nameof(mockServer));
        _probeService = probeService ?? throw new ArgumentNullException(nameof(probeService));
        _onStartServer = onStartServer;
        _onStopServer = onStopServer;
        _onUnloadedCallback = onUnloadedCallback;

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // ==================== TOP MODE BAR ====================
        var topBarGrid = new Grid { ColumnSpacing = 10 };
        topBarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topBarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var tabStrip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };

        Grid mockPanel = BuildMockServerModePanel(
            out _mockPortBox,
            out _mockStartStopBtn,
            out _mockStartStopIcon,
            out _mockStartStopLabel,
            out _mockUrlBorder,
            out _mockUrlText,
            out _routesHeaderLabel,
            out _routesListPanel,
            out _routeMethodCombo,
            out _routePathBox,
            out _routeNameBox,
            out _routeStatusBox,
            out _routeLatencyBox,
            out _routeContentTypeBox,
            out _routeHeadersBox,
            out _routeBodyBox,
            out _trafficHeaderLabel,
            out _trafficFilterBox,
            out _trafficListPanel,
            out _trafficDetailBadges,
            out _trafficDetailBox);

        Grid probesPanel = BuildProbesModePanel(
            out _probeHostBox,
            out _probePortsBox,
            out _probeTimeoutBox,
            out _probeCancelBtn,
            out _probeProgressBar,
            out _probeStatusText,
            out _pingCardBorder,
            out _pingCardContent,
            out _portSummaryBadges,
            out _portTableHeaderBorder,
            out _portResultsPanel);

        Grid tlsDnsPanel = BuildTlsDnsModePanel(
            out _tlsHostBox,
            out _tlsPortBox,
            out _tlsCancelBtn,
            out _tlsProgressBar,
            out _tlsStatusText,
            out _dnsCardBorder,
            out _dnsCardContent,
            out _tlsCardBorder,
            out _tlsCardContent);

        Grid subnetPanel = BuildSubnetModePanel(
            out _cidrInputBox,
            out _cidrPrefixSlider,
            out _cidrPrefixLabel,
            out _cidrErrorBanner,
            out _cidrErrorText,
            out _cidrBadgesPanel,
            out _cidrMetricsGrid,
            out _cidrBitGridCard,
            out _cidrBitGridContent);

        RegisterModeTab(tabStrip, NetworkStudioMode.MockServer, "\uE968", "HTTP Mock Server", mockPanel);
        RegisterModeTab(tabStrip, NetworkStudioMode.Probes, "\uE9D9", "Port & Ping Probes", probesPanel);
        RegisterModeTab(tabStrip, NetworkStudioMode.TlsDns, "\uE72E", "DNS & TLS Inspector", tlsDnsPanel);
        RegisterModeTab(tabStrip, NetworkStudioMode.SubnetCalc, "\uE8EF", "CIDR Subnet Calc", subnetPanel);

        var tabStripScroll = new ScrollViewer
        {
            Content = tabStrip,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetColumn(tabStripScroll, 0);
        topBarGrid.Children.Add(tabStripScroll);

        _headerServerPillText = new TextBlock
        {
            Text = "Mock :5099 · OFF",
            FontFamily = NetworkStudioTheme.MonospaceFont,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold
        };
        _headerServerPill = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(9, 3, 9, 3),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 4),
            Child = _headerServerPillText
        };
        Grid.SetColumn(_headerServerPill, 1);
        topBarGrid.Children.Add(_headerServerPill);

        _topBarBorder = new Border
        {
            Padding = new Thickness(12, 6, 12, 0),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = topBarGrid
        };
        Grid.SetRow(_topBarBorder, 0);
        root.Children.Add(_topBarBorder);

        var contentHost = new Grid();
        contentHost.Children.Add(mockPanel);
        contentHost.Children.Add(probesPanel);
        contentHost.Children.Add(tlsDnsPanel);
        contentHost.Children.Add(subnetPanel);
        Grid.SetRow(contentHost, 1);
        root.Children.Add(contentHost);

        Content = root;

        ActualThemeChanged += (_, _) => ApplyTheme();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;

        SubscribeServerEvents();

        // Explicitly initialize all 4 panels in constructor (never rely on pre-Loaded TextChanged!)
        IReadOnlyList<MockRouteDefinition> starterRoutes = _mockServer.GetRoutes();
        if (starterRoutes.Count > 0)
        {
            LoadRouteIntoEditor(starterRoutes[0]);
        }

        SwitchMode(NetworkStudioMode.MockServer);
        RenderMockServerState();
        RenderPingCard();
        RenderPortResults();
        RenderDnsCard();
        RenderTlsCard();
        RecalculateSubnet("192.168.1.42/24", syncInputBox: true);
    }

    public void SwitchMode(NetworkStudioMode mode)
    {
        _activeMode = mode;
        foreach (KeyValuePair<NetworkStudioMode, (Button Button, Border Indicator, Grid Panel)> entry in _modeTabs)
        {
            bool active = entry.Key == mode;
            entry.Value.Panel.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            entry.Value.Indicator.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            entry.Value.Button.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }

        ApplyTheme();
    }

    public void ApplyQuickPreset(NetworkQuickPreset preset)
    {
        SwitchMode(preset.TargetMode);
        switch (preset.TargetMode)
        {
            case NetworkStudioMode.Probes:
                string[] parts = preset.Argument.Split('|');
                _probeHostBox.Text = parts.Length > 0 ? parts[0] : "127.0.0.1";
                string ports = parts.Length > 1 ? parts[1] : "80,443,3000,5000,5099,5432,8080";
                if (_mockServer.IsRunning && !ports.Contains(_mockServer.BoundPort.ToString(), StringComparison.Ordinal))
                {
                    ports = $"{ports},{_mockServer.BoundPort}";
                }
                _probePortsBox.Text = ports;
                _ = RunPortScanAndPingAsync(runPorts: true, runPing: true);
                break;

            case NetworkStudioMode.TlsDns:
                string host = preset.Argument;
                int port = 443;
                int colon = preset.Argument.LastIndexOf(':');
                if (colon > 0 && int.TryParse(preset.Argument[(colon + 1)..], out int parsedPort))
                {
                    host = preset.Argument[..colon];
                    port = parsedPort;
                }
                _tlsHostBox.Text = host;
                _tlsPortBox.Text = port.ToString(CultureInfo.InvariantCulture);
                _ = RunDnsAndTlsAsync(runDns: true, runTls: true);
                break;

            case NetworkStudioMode.SubnetCalc:
                RecalculateSubnet(preset.Argument, syncInputBox: true);
                break;

            case NetworkStudioMode.MockServer:
                RenderMockServerState();
                break;
        }
    }

    public void CancelActiveOperations()
    {
        CancelCts(ref _probeCts);
        CancelCts(ref _tlsDnsCts);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        SubscribeServerEvents();
        ApplyTheme();
        RenderMockServerState();
        RecalculateSubnet(_cidrInputBox.Text, syncInputBox: false);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        CancelActiveOperations();
        UnsubscribeServerEvents();
        _onUnloadedCallback?.Invoke(this);
    }

    private void SubscribeServerEvents()
    {
        if (_subscribedToServer)
        {
            return;
        }

        _mockServer.StateChanged += HandleServerStateChanged;
        _mockServer.RequestLogged += HandleRequestLogged;
        _subscribedToServer = true;
    }

    private void UnsubscribeServerEvents()
    {
        if (!_subscribedToServer)
        {
            return;
        }

        _mockServer.StateChanged -= HandleServerStateChanged;
        _mockServer.RequestLogged -= HandleRequestLogged;
        _subscribedToServer = false;
    }

    private void HandleServerStateChanged()
    {
        _context.Workbench.DispatchOnUIThread(RenderMockServerState);
    }

    private void HandleRequestLogged(MockTrafficEntry entry)
    {
        _context.Workbench.DispatchOnUIThread(() =>
        {
            if (string.IsNullOrEmpty(_selectedTrafficId))
            {
                _selectedTrafficId = entry.Id;
            }
            RenderMockServerState();
        });
    }

    // ==================== MODE TAB BAR HELPER ====================

    private void RegisterModeTab(StackPanel strip, NetworkStudioMode mode, string glyph, string title, Grid panel)
    {
        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        content.Children.Add(NetworkStudioTheme.MakeIcon(glyph, 13.5));
        content.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center
        });

        var button = new Button
        {
            Content = content,
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(10, 6, 10, 6),
            CornerRadius = new CornerRadius(4)
        };
        button.Click += (_, _) => SwitchMode(mode);

        var indicator = new Border
        {
            Height = 2.5,
            CornerRadius = new CornerRadius(1.5),
            Margin = new Thickness(6, 2, 6, 0),
            Visibility = Visibility.Collapsed
        };

        var tabCell = new StackPanel { Spacing = 0 };
        tabCell.Children.Add(button);
        tabCell.Children.Add(indicator);
        strip.Children.Add(tabCell);

        _modeTabs[mode] = (button, indicator, panel);
    }

    // ==================== BUILD MODE 1: HTTP MOCK SERVER ====================

    private Grid BuildMockServerModePanel(
        out TextBox mockPortBox,
        out Button mockStartStopBtn,
        out FontIcon mockStartStopIcon,
        out TextBlock mockStartStopLabel,
        out Border mockUrlBorder,
        out TextBlock mockUrlText,
        out TextBlock routesHeaderLabel,
        out StackPanel routesListPanel,
        out ComboBox routeMethodCombo,
        out TextBox routePathBox,
        out TextBox routeNameBox,
        out TextBox routeStatusBox,
        out TextBox routeLatencyBox,
        out TextBox routeContentTypeBox,
        out TextBox routeHeadersBox,
        out TextBox routeBodyBox,
        out TextBlock trafficHeaderLabel,
        out TextBox trafficFilterBox,
        out StackPanel trafficListPanel,
        out StackPanel trafficDetailBadges,
        out TextBox trafficDetailBox)
    {
        var grid = new Grid
        {
            Padding = new Thickness(12),
            RowSpacing = 10
        };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Top server control bar
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Split panes

        // Top server control bar
        var toolbar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };

        toolbar.Children.Add(new TextBlock
        {
            Text = "Port:",
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        });

        mockPortBox = new TextBox
        {
            Text = _mockServer.BoundPort.ToString(CultureInfo.InvariantCulture),
            Width = 76,
            FontFamily = NetworkStudioTheme.MonospaceFont,
            FontSize = 12,
            PlaceholderText = "5099"
        };
        toolbar.Children.Add(mockPortBox);

        mockStartStopIcon = NetworkStudioTheme.MakeIcon("\uE768", 13);
        mockStartStopLabel = new TextBlock
        {
            Text = "Start Server",
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center
        };
        var ssContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        ssContent.Children.Add(mockStartStopIcon);
        ssContent.Children.Add(mockStartStopLabel);

        mockStartStopBtn = new Button
        {
            Content = ssContent,
            Padding = new Thickness(11, 5, 11, 5)
        };
        TextBox capturedPortBox = mockPortBox;
        mockStartStopBtn.Click += (_, _) =>
        {
            if (_mockServer.IsRunning)
            {
                _onStopServer();
            }
            else
            {
                int port = int.TryParse(capturedPortBox.Text?.Trim(), out int p) && p is >= 0 and <= 65535
                    ? p
                    : LocalMockServerService.DefaultPort;
                _onStartServer(port);
            }
        };
        toolbar.Children.Add(mockStartStopBtn);

        mockUrlText = new TextBlock
        {
            Text = _mockServer.BaseUrl,
            FontFamily = NetworkStudioTheme.MonospaceFont,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        };
        mockUrlBorder = new Border
        {
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(9, 4, 9, 4),
            VerticalAlignment = VerticalAlignment.Center,
            Child = mockUrlText
        };
        toolbar.Children.Add(mockUrlBorder);

        Button copyUrlBtn = NetworkStudioTheme.MakeIconTextButton("\uE8C8", "Copy URL", false, "Copy mock server URL (including selected route path)");
        copyUrlBtn.Click += (_, _) =>
        {
            string url = BuildSelectedRouteUrl();
            _context.Workbench.CopyToClipboard(url);
            _context.Workbench.ShowNotification("Copied Endpoint URL", url, NotificationLevel.Success);
        };
        toolbar.Children.Add(copyUrlBtn);

        Button selfTestBtn = NetworkStudioTheme.MakeIconTextButton("\uE724", "Self-Test Route", accent: true, "Fire a real HTTP request to 127.0.0.1:<port> for the selected route (auto-starts server if stopped)");
        selfTestBtn.Click += (_, _) => _ = SelfTestSelectedRouteAsync();
        toolbar.Children.Add(selfTestBtn);

        Button schemaBtn = NetworkStudioTheme.MakeIconTextButton("\uE943", "Generate JSON Schema", false, "Send selected response/request JSON to JSON Schema Builder");
        schemaBtn.Click += (_, _) => _ = SendMockJsonToSchemaBuilderAsync(preferTraffic: true);
        toolbar.Children.Add(schemaBtn);

        Button exportRoutesBtn = NetworkStudioTheme.MakeIconTextButton("\uE74E", "Export Routes", false, "Save mock routes as .json");
        exportRoutesBtn.Click += (_, _) => _ = ExportRoutesAsync();
        toolbar.Children.Add(exportRoutesBtn);

        var toolbarScroll = new ScrollViewer
        {
            Content = toolbar,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Border toolbarCard = NetworkStudioTheme.MakeCard(this, toolbarScroll, new Thickness(10, 8, 10, 8));
        Grid.SetRow(toolbarCard, 0);
        grid.Children.Add(toolbarCard);

        // Split 2-column content: Left = Routes Editor, Right = Live Traffic Inspector
        var split = new Grid { ColumnSpacing = 12 };
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 340 });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.12, GridUnitType.Star), MinWidth = 360 });

        // -------- LEFT: ROUTES EDITOR --------
        var leftGrid = new Grid { RowSpacing = 10 };
        leftGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(0.45, GridUnitType.Star), MinHeight = 175 });
        leftGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(0.55, GridUnitType.Star), MinHeight = 250 });

        // Routes list card
        var routesListContainer = new Grid { RowSpacing = 6 };
        routesListContainer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        routesListContainer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var routesHeaderRow = new Grid { ColumnSpacing = 6 };
        routesHeaderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        routesHeaderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        routesHeaderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        routesHeaderLabel = NetworkStudioTheme.MakeSectionLabel("Mock Routes (4)", this);
        routesHeaderLabel.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(routesHeaderLabel, 0);
        routesHeaderRow.Children.Add(routesHeaderLabel);

        Button addRouteBtn = NetworkStudioTheme.MakeIconTextButton("\uE710", "Add Route", false, "Create a new mock endpoint route");
        addRouteBtn.Click += (_, _) => CreateNewRouteDraft();
        Grid.SetColumn(addRouteBtn, 1);
        routesHeaderRow.Children.Add(addRouteBtn);

        Button resetRoutesBtn = NetworkStudioTheme.MakeCompactIconButton("\uE72C", "Reset to 4 starter routes");
        resetRoutesBtn.Click += (_, _) =>
        {
            _mockServer.ResetDefaultRoutes();
            IReadOnlyList<MockRouteDefinition> defaults = _mockServer.GetRoutes();
            if (defaults.Count > 0)
            {
                LoadRouteIntoEditor(defaults[0]);
            }
            _context.Workbench.ShowNotification("Routes Reset", "Restored 4 default starter mock routes.", NotificationLevel.Info);
        };
        Grid.SetColumn(resetRoutesBtn, 2);
        routesHeaderRow.Children.Add(resetRoutesBtn);

        Grid.SetRow(routesHeaderRow, 0);
        routesListContainer.Children.Add(routesHeaderRow);

        routesListPanel = new StackPanel { Spacing = 5 };
        var routesScroller = new ScrollViewer
        {
            Content = routesListPanel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(routesScroller, 1);
        routesListContainer.Children.Add(routesScroller);

        Border routesListCard = NetworkStudioTheme.MakeCard(this, routesListContainer, new Thickness(10));
        Grid.SetRow(routesListCard, 0);
        leftGrid.Children.Add(routesListCard);

        // Route edit form card
        var formStack = new StackPanel { Spacing = 8 };
        formStack.Children.Add(NetworkStudioTheme.MakeSectionLabel("Route Definition Editor", this));

        var row1 = new Grid { ColumnSpacing = 6 };
        row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
        row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.3, GridUnitType.Star) });
        row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.9, GridUnitType.Star) });

        routeMethodCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (string m in HttpMethods)
        {
            routeMethodCombo.Items.Add(m);
        }
        routeMethodCombo.SelectedIndex = 0;
        Grid.SetColumn(routeMethodCombo, 0);
        row1.Children.Add(routeMethodCombo);

        routePathBox = new TextBox
        {
            PlaceholderText = "/api/users/:id",
            FontFamily = NetworkStudioTheme.MonospaceFont,
            FontSize = 12
        };
        Grid.SetColumn(routePathBox, 1);
        row1.Children.Add(routePathBox);

        routeNameBox = new TextBox
        {
            PlaceholderText = "Route label (optional)",
            FontSize = 12
        };
        Grid.SetColumn(routeNameBox, 2);
        row1.Children.Add(routeNameBox);
        formStack.Children.Add(row1);

        var row2 = new Grid { ColumnSpacing = 6 };
        row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(82) });
        row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(86) });
        row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        routeStatusBox = new TextBox
        {
            Header = "Status",
            PlaceholderText = "200",
            FontFamily = NetworkStudioTheme.MonospaceFont,
            FontSize = 12
        };
        Grid.SetColumn(routeStatusBox, 0);
        row2.Children.Add(routeStatusBox);

        routeLatencyBox = new TextBox
        {
            Header = "Delay (ms)",
            PlaceholderText = "0",
            FontFamily = NetworkStudioTheme.MonospaceFont,
            FontSize = 12
        };
        Grid.SetColumn(routeLatencyBox, 1);
        row2.Children.Add(routeLatencyBox);

        routeContentTypeBox = new TextBox
        {
            Header = "Content-Type",
            PlaceholderText = "application/json; charset=utf-8",
            FontFamily = NetworkStudioTheme.MonospaceFont,
            FontSize = 12
        };
        Grid.SetColumn(routeContentTypeBox, 2);
        row2.Children.Add(routeContentTypeBox);
        formStack.Children.Add(row2);

        // Quick status chips
        var statusChips = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        TextBox capturedStatusBox = routeStatusBox;
        foreach (int code in new[] { 200, 201, 204, 400, 401, 404, 429, 500, 503 })
        {
            Button chip = NetworkStudioTheme.MakeChipButton(code.ToString(CultureInfo.InvariantCulture), $"Set HTTP {code}");
            int capturedCode = code;
            chip.Click += (_, _) => capturedStatusBox.Text = capturedCode.ToString(CultureInfo.InvariantCulture);
            statusChips.Children.Add(chip);
        }
        formStack.Children.Add(new ScrollViewer
        {
            Content = statusChips,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        });

        // Custom headers (AcceptsReturn set BEFORE .Text via MakeMonospaceEditor!)
        routeHeadersBox = NetworkStudioTheme.MakeMonospaceEditor(
            placeholder: "Optional response headers (one per line, e.g. X-Request-Id: demo-1)",
            acceptsReturn: true,
            isReadOnly: false,
            minHeight: 50);
        routeHeadersBox.Header = "Custom Headers (Name: Value)";
        routeHeadersBox.MaxHeight = 76;
        formStack.Children.Add(routeHeadersBox);

        // Response body (AcceptsReturn set BEFORE .Text via MakeMonospaceEditor!)
        routeBodyBox = NetworkStudioTheme.MakeMonospaceEditor(
            placeholder: "{ \"ok\": true }",
            acceptsReturn: true,
            isReadOnly: false,
            minHeight: 110);
        routeBodyBox.Header = "Response Body (supports {{param}} from :param routes)";
        routeBodyBox.MaxHeight = 200;
        formStack.Children.Add(routeBodyBox);

        var formActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        Button saveRouteBtn = NetworkStudioTheme.MakeIconTextButton("\uE74E", "Save Route", accent: true, "Save changes to this mock route");
        saveRouteBtn.Click += (_, _) => SaveRouteFromEditor();
        formActions.Children.Add(saveRouteBtn);

        Button schemaFromRouteBtn = NetworkStudioTheme.MakeIconTextButton("\uE943", "Schema from Body", false, "Generate JSON Schema from this route's response body");
        schemaFromRouteBtn.Click += (_, _) => _ = SendMockJsonToSchemaBuilderAsync(preferTraffic: false);
        formActions.Children.Add(schemaFromRouteBtn);
        formStack.Children.Add(formActions);

        var formScroller = new ScrollViewer
        {
            Content = formStack,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Border formCard = NetworkStudioTheme.MakeCard(this, formScroller, new Thickness(10));
        Grid.SetRow(formCard, 1);
        leftGrid.Children.Add(formCard);

        Grid.SetColumn(leftGrid, 0);
        split.Children.Add(leftGrid);

        // -------- RIGHT: LIVE TRAFFIC INSPECTOR --------
        var rightGrid = new Grid { RowSpacing = 10 };
        rightGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(0.50, GridUnitType.Star), MinHeight = 190 });
        rightGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(0.50, GridUnitType.Star), MinHeight = 220 });

        // Traffic log card
        var trafficContainer = new Grid { RowSpacing = 6 };
        trafficContainer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        trafficContainer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var trafficHeaderRow = new Grid { ColumnSpacing = 6 };
        trafficHeaderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        trafficHeaderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        trafficHeaderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        trafficHeaderLabel = NetworkStudioTheme.MakeSectionLabel("Live Traffic (0 hits)", this);
        trafficHeaderLabel.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(trafficHeaderLabel, 0);
        trafficHeaderRow.Children.Add(trafficHeaderLabel);

        trafficFilterBox = new TextBox
        {
            PlaceholderText = "Filter path / method / status…",
            FontSize = 12,
            MinHeight = 28
        };
        trafficFilterBox.TextChanged += (_, _) => RenderTrafficList();
        Grid.SetColumn(trafficFilterBox, 1);
        trafficHeaderRow.Children.Add(trafficFilterBox);

        Button clearTrafficBtn = NetworkStudioTheme.MakeCompactIconButton("\uE74D", "Clear traffic log");
        clearTrafficBtn.Click += (_, _) =>
        {
            _selectedTrafficId = null;
            _mockServer.ClearTraffic();
        };
        Grid.SetColumn(clearTrafficBtn, 2);
        trafficHeaderRow.Children.Add(clearTrafficBtn);

        Grid.SetRow(trafficHeaderRow, 0);
        trafficContainer.Children.Add(trafficHeaderRow);

        trafficListPanel = new StackPanel { Spacing = 4 };
        var trafficScroller = new ScrollViewer
        {
            Content = trafficListPanel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(trafficScroller, 1);
        trafficContainer.Children.Add(trafficScroller);

        Border trafficLogCard = NetworkStudioTheme.MakeCard(this, trafficContainer, new Thickness(10));
        Grid.SetRow(trafficLogCard, 0);
        rightGrid.Children.Add(trafficLogCard);

        // Selected traffic inspector card
        var detailContainer = new Grid { RowSpacing = 8 };
        detailContainer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        detailContainer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        detailContainer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var detailTop = new Grid { ColumnSpacing = 6 };
        detailTop.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        detailTop.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        TextBlock detailLabel = NetworkStudioTheme.MakeSectionLabel("Request & Response Inspector", this);
        detailLabel.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(detailLabel, 0);
        detailTop.Children.Add(detailLabel);

        var detailActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        Button copyReqBtn = NetworkStudioTheme.MakeChipButton("Copy Req", "Copy request body to clipboard");
        copyReqBtn.Click += (_, _) => CopySelectedTrafficBody(response: false);
        Button copyRespBtn = NetworkStudioTheme.MakeChipButton("Copy Resp", "Copy response body to clipboard");
        copyRespBtn.Click += (_, _) => CopySelectedTrafficBody(response: true);
        Button genSchemaTrafficBtn = NetworkStudioTheme.MakeChipButton("JSON Schema", "Generate JSON Schema from this traffic entry");
        genSchemaTrafficBtn.Click += (_, _) => _ = SendMockJsonToSchemaBuilderAsync(preferTraffic: true);
        detailActions.Children.Add(copyReqBtn);
        detailActions.Children.Add(copyRespBtn);
        detailActions.Children.Add(genSchemaTrafficBtn);
        Grid.SetColumn(detailActions, 1);
        detailTop.Children.Add(detailActions);

        Grid.SetRow(detailTop, 0);
        detailContainer.Children.Add(detailTop);

        trafficDetailBadges = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        Grid.SetRow(trafficDetailBadges, 1);
        detailContainer.Children.Add(trafficDetailBadges);

        trafficDetailBox = NetworkStudioTheme.MakeMonospaceEditor(
            placeholder: "Click any captured request above (or click 'Self-Test Route') to inspect full headers and bodies.",
            acceptsReturn: true,
            isReadOnly: true,
            minHeight: 120);
        Grid.SetRow(trafficDetailBox, 2);
        detailContainer.Children.Add(trafficDetailBox);

        Border detailCard = NetworkStudioTheme.MakeCard(this, detailContainer, new Thickness(10));
        Grid.SetRow(detailCard, 1);
        rightGrid.Children.Add(detailCard);

        Grid.SetColumn(rightGrid, 1);
        split.Children.Add(rightGrid);

        Grid.SetRow(split, 1);
        grid.Children.Add(split);

        return grid;
    }

    // ==================== BUILD MODE 2: PORT & PING PROBES ====================

    private Grid BuildProbesModePanel(
        out TextBox hostBox,
        out TextBox portsBox,
        out TextBox timeoutBox,
        out Button cancelBtn,
        out ProgressBar progressBar,
        out TextBlock statusText,
        out Border pingCardBorder,
        out StackPanel pingCardContent,
        out StackPanel portSummaryBadges,
        out Border portTableHeaderBorder,
        out StackPanel portResultsPanel)
    {
        var grid = new Grid
        {
            Padding = new Thickness(12),
            RowSpacing = 10
        };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Input card
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Progress + status
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Ping card
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Port table

        var inputStack = new StackPanel { Spacing = 8 };

        var inputRow = new Grid { ColumnSpacing = 8 };
        inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
        inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(95) });
        inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        hostBox = new TextBox
        {
            Header = "Target Host / IP",
            Text = "127.0.0.1",
            PlaceholderText = "127.0.0.1 or example.com",
            FontFamily = NetworkStudioTheme.MonospaceFont,
            FontSize = 12
        };
        hostBox.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter)
            {
                _ = RunPortScanAndPingAsync(runPorts: true, runPing: true);
            }
        };
        Grid.SetColumn(hostBox, 0);
        inputRow.Children.Add(hostBox);

        portsBox = new TextBox
        {
            Header = "TCP Ports (comma-separated or ranges e.g. 8000-8005)",
            Text = "80,443,3000,5000,5099,5432,8080",
            PlaceholderText = "80,443,3000,5000,5099,5432,8080",
            FontFamily = NetworkStudioTheme.MonospaceFont,
            FontSize = 12
        };
        portsBox.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter)
            {
                _ = RunPortScanAndPingAsync(runPorts: true, runPing: false);
            }
        };
        Grid.SetColumn(portsBox, 1);
        inputRow.Children.Add(portsBox);

        timeoutBox = new TextBox
        {
            Header = "Timeout ms",
            Text = "2500",
            FontFamily = NetworkStudioTheme.MonospaceFont,
            FontSize = 12
        };
        Grid.SetColumn(timeoutBox, 2);
        inputRow.Children.Add(timeoutBox);

        var actionButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Bottom
        };

        Button scanPortsBtn = NetworkStudioTheme.MakeIconTextButton("\uE9D9", "Scan Ports", accent: true, "Run concurrent async TCP port probes");
        scanPortsBtn.Click += (_, _) => _ = RunPortScanAndPingAsync(runPorts: true, runPing: false);
        actionButtons.Children.Add(scanPortsBtn);

        Button pingBtn = NetworkStudioTheme.MakeIconTextButton("\uE701", "Ping", false, "Run 4 ICMP echo requests");
        pingBtn.Click += (_, _) => _ = RunPortScanAndPingAsync(runPorts: false, runPing: true);
        actionButtons.Children.Add(pingBtn);

        Button bothBtn = NetworkStudioTheme.MakeIconTextButton("\uE768", "Both", false, "Run TCP port scan and ICMP ping together");
        bothBtn.Click += (_, _) => _ = RunPortScanAndPingAsync(runPorts: true, runPing: true);
        actionButtons.Children.Add(bothBtn);

        cancelBtn = NetworkStudioTheme.MakeCompactIconButton("\uE711", "Cancel running probe");
        cancelBtn.IsEnabled = false;
        cancelBtn.Click += (_, _) => CancelCts(ref _probeCts);
        actionButtons.Children.Add(cancelBtn);

        Grid.SetColumn(actionButtons, 3);
        inputRow.Children.Add(actionButtons);
        inputStack.Children.Add(inputRow);

        // Quick port preset chips
        var chipRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        TextBox capturedPorts = portsBox;
        (string Label, string Ports)[] portPresets =
        [
            ("Dev Local", "3000,4200,5000,5001,5099,5173,8000,8080"),
            ("Common Web", "22,53,80,443,3000,5000,5099,5432,8080,8443"),
            ("Databases", "1433,1521,3306,5432,5672,6379,9200,27017"),
            ("Windows & Infra", "22,53,80,135,443,445,3389,5099,8080")
        ];
        foreach ((string label, string pList) in portPresets)
        {
            Button chip = NetworkStudioTheme.MakeChipButton(label, pList);
            string capturedList = pList;
            chip.Click += (_, _) => capturedPorts.Text = capturedList;
            chipRow.Children.Add(chip);
        }
        inputStack.Children.Add(new ScrollViewer
        {
            Content = chipRow,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        });

        Border inputCard = NetworkStudioTheme.MakeCard(this, inputStack, new Thickness(12, 10, 12, 10));
        Grid.SetRow(inputCard, 0);
        grid.Children.Add(inputCard);

        // Progress + status strip
        var progressRow = new StackPanel { Spacing = 4 };
        progressBar = new ProgressBar
        {
            IsIndeterminate = true,
            Visibility = Visibility.Collapsed
        };
        statusText = new TextBlock
        {
            Text = "Ready — enter a host and comma-separated ports to probe.",
            FontSize = 12
        };
        progressRow.Children.Add(progressBar);
        progressRow.Children.Add(statusText);
        Grid.SetRow(progressRow, 1);
        grid.Children.Add(progressRow);

        // Ping Latency Card
        pingCardContent = new StackPanel { Spacing = 8 };
        pingCardBorder = NetworkStudioTheme.MakeCard(this, pingCardContent, new Thickness(12, 10, 12, 10));
        Grid.SetRow(pingCardBorder, 2);
        grid.Children.Add(pingCardBorder);

        // TCP Port Scan Results Table Card
        var tableContainer = new Grid { RowSpacing = 6 };
        tableContainer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        tableContainer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        tableContainer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var tableTopRow = new Grid { ColumnSpacing = 8 };
        tableTopRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        tableTopRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        TextBlock tableTitle = NetworkStudioTheme.MakeSectionLabel("TCP Port Probe Results", this);
        tableTitle.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(tableTitle, 0);
        tableTopRow.Children.Add(tableTitle);

        portSummaryBadges = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        Grid.SetColumn(portSummaryBadges, 1);
        tableTopRow.Children.Add(portSummaryBadges);
        Grid.SetRow(tableTopRow, 0);
        tableContainer.Children.Add(tableTopRow);

        var headerGrid = BuildPortRowLayout();
        AddPortHeaderCell(headerGrid, 0, "Port");
        AddPortHeaderCell(headerGrid, 1, "Status");
        AddPortHeaderCell(headerGrid, 2, "Latency");
        AddPortHeaderCell(headerGrid, 3, "Service Hint");
        AddPortHeaderCell(headerGrid, 4, "Details");
        AddPortHeaderCell(headerGrid, 5, "");

        portTableHeaderBorder = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(10, 6, 10, 6),
            BorderThickness = new Thickness(1),
            Child = headerGrid
        };
        Grid.SetRow(portTableHeaderBorder, 1);
        tableContainer.Children.Add(portTableHeaderBorder);

        portResultsPanel = new StackPanel { Spacing = 3 };
        var portScroller = new ScrollViewer
        {
            Content = portResultsPanel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(portScroller, 2);
        tableContainer.Children.Add(portScroller);

        Border tableCard = NetworkStudioTheme.MakeCard(this, tableContainer, new Thickness(12, 10, 12, 10));
        Grid.SetRow(tableCard, 3);
        grid.Children.Add(tableCard);

        return grid;
    }

    // ==================== BUILD MODE 3: DNS & TLS INSPECTOR ====================

    private Grid BuildTlsDnsModePanel(
        out TextBox hostBox,
        out TextBox portBox,
        out Button cancelBtn,
        out ProgressBar progressBar,
        out TextBlock statusText,
        out Border dnsCardBorder,
        out StackPanel dnsCardContent,
        out Border tlsCardBorder,
        out StackPanel tlsCardContent)
    {
        var grid = new Grid
        {
            Padding = new Thickness(12),
            RowSpacing = 10
        };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var inputStack = new StackPanel { Spacing = 8 };
        var inputRow = new Grid { ColumnSpacing = 8 };
        inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
        inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        hostBox = new TextBox
        {
            Header = "Hostname or URL",
            Text = "example.com",
            PlaceholderText = "example.com",
            FontFamily = NetworkStudioTheme.MonospaceFont,
            FontSize = 12
        };
        hostBox.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter)
            {
                _ = RunDnsAndTlsAsync(runDns: true, runTls: true);
            }
        };
        Grid.SetColumn(hostBox, 0);
        inputRow.Children.Add(hostBox);

        portBox = new TextBox
        {
            Header = "TLS Port",
            Text = "443",
            FontFamily = NetworkStudioTheme.MonospaceFont,
            FontSize = 12
        };
        Grid.SetColumn(portBox, 1);
        inputRow.Children.Add(portBox);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Bottom
        };

        Button inspectBothBtn = NetworkStudioTheme.MakeIconTextButton("\uE72E", "Inspect DNS & TLS", accent: true, "Resolve DNS A/AAAA records and inspect live TLS certificate");
        inspectBothBtn.Click += (_, _) => _ = RunDnsAndTlsAsync(runDns: true, runTls: true);
        actions.Children.Add(inspectBothBtn);

        Button dnsOnlyBtn = NetworkStudioTheme.MakeIconTextButton("\uE774", "DNS Only", false, "Resolve A, AAAA, and CNAME aliases");
        dnsOnlyBtn.Click += (_, _) => _ = RunDnsAndTlsAsync(runDns: true, runTls: false);
        actions.Children.Add(dnsOnlyBtn);

        Button tlsOnlyBtn = NetworkStudioTheme.MakeIconTextButton("\uEB95", "TLS Only", false, "Connect via SslStream and inspect X.509 certificate");
        tlsOnlyBtn.Click += (_, _) => _ = RunDnsAndTlsAsync(runDns: false, runTls: true);
        actions.Children.Add(tlsOnlyBtn);

        cancelBtn = NetworkStudioTheme.MakeCompactIconButton("\uE711", "Cancel active lookup");
        cancelBtn.IsEnabled = false;
        cancelBtn.Click += (_, _) => CancelCts(ref _tlsDnsCts);
        actions.Children.Add(cancelBtn);

        Grid.SetColumn(actions, 2);
        inputRow.Children.Add(actions);
        inputStack.Children.Add(inputRow);

        var hostChips = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        TextBox capturedHost = hostBox;
        TextBox capturedPort = portBox;
        foreach (string sampleHost in new[] { "example.com", "github.com", "microsoft.com", "cloudflare.com", "localhost" })
        {
            Button chip = NetworkStudioTheme.MakeChipButton(sampleHost, $"Inspect {sampleHost}:443");
            string h = sampleHost;
            chip.Click += (_, _) =>
            {
                capturedHost.Text = h;
                capturedPort.Text = "443";
                _ = RunDnsAndTlsAsync(runDns: true, runTls: h != "localhost");
            };
            hostChips.Children.Add(chip);
        }
        inputStack.Children.Add(new ScrollViewer
        {
            Content = hostChips,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        });

        Border inputCard = NetworkStudioTheme.MakeCard(this, inputStack, new Thickness(12, 10, 12, 10));
        Grid.SetRow(inputCard, 0);
        grid.Children.Add(inputCard);

        var progressRow = new StackPanel { Spacing = 4 };
        progressBar = new ProgressBar { IsIndeterminate = true, Visibility = Visibility.Collapsed };
        statusText = new TextBlock
        {
            Text = "Ready — enter a hostname and click Inspect DNS & TLS.",
            FontSize = 12
        };
        progressRow.Children.Add(progressBar);
        progressRow.Children.Add(statusText);
        Grid.SetRow(progressRow, 1);
        grid.Children.Add(progressRow);

        var resultsStack = new StackPanel { Spacing = 12 };

        dnsCardContent = new StackPanel { Spacing = 8 };
        dnsCardBorder = NetworkStudioTheme.MakeCard(this, dnsCardContent, new Thickness(12));
        resultsStack.Children.Add(dnsCardBorder);

        tlsCardContent = new StackPanel { Spacing = 10 };
        tlsCardBorder = NetworkStudioTheme.MakeCard(this, tlsCardContent, new Thickness(12));
        resultsStack.Children.Add(tlsCardBorder);

        var resultsScroll = new ScrollViewer
        {
            Content = resultsStack,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(resultsScroll, 2);
        grid.Children.Add(resultsScroll);

        return grid;
    }

    // ==================== BUILD MODE 4: CIDR SUBNET CALCULATOR ====================

    private Grid BuildSubnetModePanel(
        out TextBox cidrInputBox,
        out Slider cidrPrefixSlider,
        out TextBlock cidrPrefixLabel,
        out Border cidrErrorBanner,
        out TextBlock cidrErrorText,
        out StackPanel cidrBadgesPanel,
        out Grid cidrMetricsGrid,
        out Border cidrBitGridCard,
        out StackPanel cidrBitGridContent)
    {
        var grid = new Grid
        {
            Padding = new Thickness(12),
            RowSpacing = 10
        };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Top Input + Slider + Presets Card
        var topStack = new StackPanel { Spacing = 8 };

        var inputRow = new Grid { ColumnSpacing = 10 };
        inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });
        inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        cidrInputBox = new TextBox
        {
            Header = "IPv4 / CIDR or IP + Mask",
            Text = "192.168.1.42/24",
            PlaceholderText = "192.168.1.42/24",
            FontFamily = NetworkStudioTheme.MonospaceFont,
            FontSize = 13
        };
        cidrInputBox.TextChanged += (_, _) =>
        {
            if (!_suppressSubnetSync)
            {
                RecalculateSubnet(_cidrInputBox.Text, syncInputBox: false);
            }
        };
        Grid.SetColumn(cidrInputBox, 0);
        inputRow.Children.Add(cidrInputBox);

        var sliderStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Bottom };
        cidrPrefixLabel = new TextBlock
        {
            Text = "Prefix Length: /24 (255.255.255.0)",
            FontSize = 12,
            FontFamily = NetworkStudioTheme.MonospaceFont
        };
        cidrPrefixSlider = new Slider
        {
            Minimum = 0,
            Maximum = 32,
            Value = 24,
            StepFrequency = 1,
            TickFrequency = 8,
            IsThumbToolTipEnabled = true
        };
        cidrPrefixSlider.ValueChanged += (_, args) =>
        {
            if (_suppressSubnetSync)
            {
                return;
            }

            int newPrefix = (int)Math.Round(args.NewValue);
            string baseIp = _lastSubnetResult?.IpAddress ?? "192.168.1.42";
            RecalculateSubnet($"{baseIp}/{newPrefix}", syncInputBox: true);
        };
        sliderStack.Children.Add(cidrPrefixLabel);
        sliderStack.Children.Add(cidrPrefixSlider);
        Grid.SetColumn(sliderStack, 1);
        inputRow.Children.Add(sliderStack);

        Button copySummaryBtn = NetworkStudioTheme.MakeIconTextButton("\uE8C8", "Copy Summary", false, "Copy complete CIDR subnet report to clipboard");
        copySummaryBtn.VerticalAlignment = VerticalAlignment.Bottom;
        copySummaryBtn.Click += (_, _) =>
        {
            if (_lastSubnetResult is null)
            {
                return;
            }
            string summary = SubnetCalculator.BuildSummaryText(_lastSubnetResult);
            _context.Workbench.CopyToClipboard(summary);
            _context.Workbench.ShowNotification("Copied Subnet Summary", _lastSubnetResult.InputCidr, NotificationLevel.Success);
        };
        Grid.SetColumn(copySummaryBtn, 2);
        inputRow.Children.Add(copySummaryBtn);
        topStack.Children.Add(inputRow);

        var presetChips = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach ((string cidr, string label) in SubnetCalculator.CommonPresets)
        {
            Button chip = NetworkStudioTheme.MakeChipButton(cidr, label);
            string capturedCidr = cidr;
            chip.Click += (_, _) => RecalculateSubnet(capturedCidr, syncInputBox: true);
            presetChips.Children.Add(chip);
        }
        topStack.Children.Add(new ScrollViewer
        {
            Content = presetChips,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        });

        Border topCard = NetworkStudioTheme.MakeCard(this, topStack, new Thickness(12, 10, 12, 10));
        Grid.SetRow(topCard, 0);
        grid.Children.Add(topCard);

        // Scrollable output body
        var bodyStack = new StackPanel { Spacing = 10 };

        cidrErrorText = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap
        };
        cidrErrorBanner = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 7, 10, 7),
            Visibility = Visibility.Collapsed,
            Child = cidrErrorText
        };
        bodyStack.Children.Add(cidrErrorBanner);

        cidrBadgesPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        bodyStack.Children.Add(cidrBadgesPanel);

        // 4x2 visual metrics grid
        cidrMetricsGrid = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        for (int c = 0; c < 4; c++)
        {
            cidrMetricsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }
        cidrMetricsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        cidrMetricsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        bodyStack.Children.Add(cidrMetricsGrid);

        // Visual Binary Bit-Grid Card
        cidrBitGridContent = new StackPanel { Spacing = 8 };
        cidrBitGridCard = NetworkStudioTheme.MakeCard(this, cidrBitGridContent, new Thickness(12));
        bodyStack.Children.Add(cidrBitGridCard);

        var bodyScroller = new ScrollViewer
        {
            Content = bodyStack,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(bodyScroller, 1);
        grid.Children.Add(bodyScroller);

        return grid;
    }

    // ==================== MODE 1 LOGIC: MOCK SERVER ====================

    private void RenderMockServerState()
    {
        bool running = _mockServer.IsRunning;
        int port = _mockServer.BoundPort;
        long hits = _mockServer.TotalHits;

        // Top bar status badge
        _headerServerPillText.Text = running
            ? $"Mock :{port} · ON ({hits} {(hits == 1 ? "hit" : "hits")})"
            : $"Mock :{port} · OFF";
        _headerServerPillText.Foreground = running
            ? NetworkStudioTheme.SuccessForeground(this)
            : NetworkStudioTheme.SecondaryText(this);
        _headerServerPill.Background = running
            ? NetworkStudioTheme.SuccessBackground(this)
            : NetworkStudioTheme.SubtleSurface(this);
        _headerServerPill.BorderBrush = running
            ? NetworkStudioTheme.SuccessForeground(this)
            : NetworkStudioTheme.CardBorder(this);

        // Mode 1 toolbar controls
        if (running)
        {
            _mockPortBox.Text = port.ToString(CultureInfo.InvariantCulture);
            _mockPortBox.IsEnabled = false;
            _mockStartStopIcon.Glyph = "\uE71A";
            _mockStartStopLabel.Text = "Stop Server";
            _mockStartStopBtn.Style = null;
        }
        else
        {
            _mockPortBox.IsEnabled = true;
            _mockStartStopIcon.Glyph = "\uE768";
            _mockStartStopLabel.Text = "Start Server";
            if (NetworkStudioTheme.TryGetStyle("AccentButtonStyle") is { } accentStyle)
            {
                _mockStartStopBtn.Style = accentStyle;
            }
        }

        _mockUrlText.Text = running ? _mockServer.BaseUrl : $"http://127.0.0.1:{(_mockPortBox.Text?.Trim() is { Length: > 0 } p ? p : port.ToString(CultureInfo.InvariantCulture))}";

        RenderRoutesList();
        RenderTrafficList();
    }

    private void RenderRoutesList()
    {
        IReadOnlyList<MockRouteDefinition> routes = _mockServer.GetRoutes();
        _routesHeaderLabel.Text = $"MOCK ROUTES ({routes.Count})";
        _routesListPanel.Children.Clear();

        foreach (MockRouteDefinition route in routes)
        {
            bool selected = string.Equals(route.Id, _selectedRouteId, StringComparison.OrdinalIgnoreCase);
            (Brush methodFg, Brush methodBg) = NetworkStudioTheme.MethodPalette(this, route.Method);
            (Brush statusFg, Brush statusBg) = NetworkStudioTheme.StatusCodePalette(this, route.StatusCode);

            var row = new Grid { ColumnSpacing = 6 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // CheckBox
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Method pill
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // Path
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Status
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Latency
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Test
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Delete

            string capturedId = route.Id;
            MockRouteDefinition capturedRoute = route;

            var enabledCheck = new CheckBox
            {
                IsChecked = route.Enabled,
                MinWidth = 0,
                Padding = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTipService.SetToolTip(enabledCheck, "Enable / disable this mock route");
            enabledCheck.Checked += (_, _) => _mockServer.SetRouteEnabled(capturedId, true);
            enabledCheck.Unchecked += (_, _) => _mockServer.SetRouteEnabled(capturedId, false);
            Grid.SetColumn(enabledCheck, 0);
            row.Children.Add(enabledCheck);

            Border methodPill = NetworkStudioTheme.MakePillBadge(route.Method.ToUpperInvariant(), this, methodFg, methodBg, monospace: true);
            Grid.SetColumn(methodPill, 1);
            row.Children.Add(methodPill);

            var pathStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1 };
            pathStack.Children.Add(new TextBlock
            {
                Text = route.Path,
                FontFamily = NetworkStudioTheme.MonospaceFont,
                FontSize = 12,
                FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = route.Enabled ? NetworkStudioTheme.PrimaryText(this) : NetworkStudioTheme.SecondaryText(this),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            if (!string.IsNullOrWhiteSpace(route.Name))
            {
                pathStack.Children.Add(new TextBlock
                {
                    Text = route.Name,
                    FontSize = 10.5,
                    Foreground = NetworkStudioTheme.SecondaryText(this),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
            }
            Grid.SetColumn(pathStack, 2);
            row.Children.Add(pathStack);

            Border statusPill = NetworkStudioTheme.MakePillBadge(route.StatusCode.ToString(CultureInfo.InvariantCulture), this, statusFg, statusBg, monospace: true);
            Grid.SetColumn(statusPill, 3);
            row.Children.Add(statusPill);

            Border latencyPill = NetworkStudioTheme.MakePillBadge($"{route.LatencyMs}ms", this, monospace: true);
            Grid.SetColumn(latencyPill, 4);
            row.Children.Add(latencyPill);

            Button quickTestBtn = NetworkStudioTheme.MakeCompactIconButton("\uE768", $"Self-test {route.Method} {route.Path}");
            quickTestBtn.Click += (_, _) =>
            {
                LoadRouteIntoEditor(capturedRoute);
                _ = SelfTestSelectedRouteAsync();
            };
            Grid.SetColumn(quickTestBtn, 5);
            row.Children.Add(quickTestBtn);

            Button deleteBtn = NetworkStudioTheme.MakeCompactIconButton("\uE74D", $"Delete {route.Path}");
            deleteBtn.Click += (_, _) =>
            {
                _mockServer.RemoveRoute(capturedId);
                if (string.Equals(_selectedRouteId, capturedId, StringComparison.OrdinalIgnoreCase))
                {
                    _selectedRouteId = null;
                    IReadOnlyList<MockRouteDefinition> remaining = _mockServer.GetRoutes();
                    if (remaining.Count > 0)
                    {
                        LoadRouteIntoEditor(remaining[0]);
                    }
                }
            };
            Grid.SetColumn(deleteBtn, 6);
            row.Children.Add(deleteBtn);

            var card = new Border
            {
                Background = selected ? NetworkStudioTheme.SelectedRowBackground(this) : NetworkStudioTheme.CardBackground(this),
                BorderBrush = selected ? NetworkStudioTheme.AccentBrush(this) : NetworkStudioTheme.CardBorder(this),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(8, 5, 8, 5),
                Child = row
            };

            card.Tapped += (_, e) =>
            {
                if (e.OriginalSource is DependencyObject src &&
                    (IsDescendantOf(src, enabledCheck) || IsDescendantOf(src, quickTestBtn) || IsDescendantOf(src, deleteBtn)))
                {
                    return;
                }
                LoadRouteIntoEditor(capturedRoute);
                RenderRoutesList();
            };

            _routesListPanel.Children.Add(card);
        }
    }

    private void LoadRouteIntoEditor(MockRouteDefinition route)
    {
        _selectedRouteId = route.Id;

        int methodIndex = Array.FindIndex(HttpMethods, m => string.Equals(m, route.Method, StringComparison.OrdinalIgnoreCase));
        _routeMethodCombo.SelectedIndex = methodIndex >= 0 ? methodIndex : 0;
        _routePathBox.Text = route.Path;
        _routeNameBox.Text = route.Name;
        _routeStatusBox.Text = route.StatusCode.ToString(CultureInfo.InvariantCulture);
        _routeLatencyBox.Text = route.LatencyMs.ToString(CultureInfo.InvariantCulture);
        _routeContentTypeBox.Text = route.ContentType;

        string headersText = route.CustomHeaders.Count == 0
            ? string.Empty
            : string.Join(Environment.NewLine, route.CustomHeaders.Select(kv => $"{kv.Key}: {kv.Value}"));
        _routeHeadersBox.Text = headersText;
        _routeBodyBox.Text = route.ResponseBody ?? string.Empty;
    }

    private void CreateNewRouteDraft()
    {
        var fresh = new MockRouteDefinition
        {
            Id = Guid.NewGuid().ToString("N")[..8],
            Name = "Custom Endpoint",
            Method = "GET",
            Path = "/api/items/:id",
            StatusCode = 200,
            ContentType = "application/json; charset=utf-8",
            LatencyMs = 20,
            Enabled = true,
            ResponseBody = """
                {
                  "id": "{{id}}",
                  "message": "Dynamic parameter route response",
                  "ok": true
                }
                """
        };
        _mockServer.AddOrUpdateRoute(fresh);
        LoadRouteIntoEditor(fresh);
        RenderRoutesList();
    }

    private void SaveRouteFromEditor()
    {
        string method = _routeMethodCombo.SelectedItem as string ?? "GET";
        string path = LocalMockServerService.NormalizePath(_routePathBox.Text);
        int status = int.TryParse(_routeStatusBox.Text?.Trim(), out int s) && s is >= 100 and <= 599 ? s : 200;
        int latency = int.TryParse(_routeLatencyBox.Text?.Trim(), out int l) && l >= 0 ? Math.Min(l, 30000) : 0;
        string contentType = string.IsNullOrWhiteSpace(_routeContentTypeBox.Text)
            ? "application/json; charset=utf-8"
            : _routeContentTypeBox.Text.Trim();

        var customHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string rawHeaders = _routeHeadersBox.Text ?? string.Empty;
        foreach (string line in rawHeaders.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            int idx = line.IndexOf(':');
            if (idx > 0)
            {
                string key = line[..idx].Trim();
                string val = line[(idx + 1)..].Trim();
                if (!string.IsNullOrWhiteSpace(key))
                {
                    customHeaders[key] = val;
                }
            }
        }

        IReadOnlyList<MockRouteDefinition> existingRoutes = _mockServer.GetRoutes();
        MockRouteDefinition? existing = existingRoutes.FirstOrDefault(r =>
            string.Equals(r.Id, _selectedRouteId, StringComparison.OrdinalIgnoreCase));

        var updated = new MockRouteDefinition
        {
            Id = string.IsNullOrWhiteSpace(_selectedRouteId) ? Guid.NewGuid().ToString("N")[..8] : _selectedRouteId,
            Name = _routeNameBox.Text?.Trim() ?? string.Empty,
            Method = method,
            Path = path,
            StatusCode = status,
            LatencyMs = latency,
            ContentType = contentType,
            ResponseBody = _routeBodyBox.Text ?? string.Empty,
            Enabled = existing?.Enabled ?? true,
            CustomHeaders = customHeaders
        };

        _mockServer.AddOrUpdateRoute(updated);
        _selectedRouteId = updated.Id;
        _context.Workbench.ShowNotification("Mock Route Saved", $"{updated.Method} {updated.Path} → HTTP {updated.StatusCode}", NotificationLevel.Success);
    }

    private void RenderTrafficList()
    {
        IReadOnlyList<MockTrafficEntry> all = _mockServer.GetTrafficHistory();
        string filter = _trafficFilterBox.Text?.Trim() ?? string.Empty;

        List<MockTrafficEntry> filtered = string.IsNullOrEmpty(filter)
            ? all.ToList()
            : all.Where(t =>
                    t.Path.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                    t.Method.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                    t.StatusCode.ToString(CultureInfo.InvariantCulture).Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                    t.MatchedRouteName.Contains(filter, StringComparison.OrdinalIgnoreCase))
                .ToList();

        long totalHits = _mockServer.TotalHits;
        _trafficHeaderLabel.Text = $"LIVE TRAFFIC ({totalHits} {(totalHits == 1 ? "HIT" : "HITS")})";
        _trafficListPanel.Children.Clear();

        if (filtered.Count == 0)
        {
            _trafficListPanel.Children.Add(new TextBlock
            {
                Text = all.Count == 0
                    ? "No requests captured yet. Click 'Self-Test Route' or call http://127.0.0.1:<port>/api/health from API Studio, curl, or your browser."
                    : $"No requests match filter '{filter}'.",
                FontSize = 12,
                Foreground = NetworkStudioTheme.SecondaryText(this),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(4, 12, 4, 4)
            });

            if (all.Count == 0)
            {
                RenderSelectedTrafficDetail(null);
            }
            return;
        }

        MockTrafficEntry? selectedEntry = filtered.FirstOrDefault(e => string.Equals(e.Id, _selectedTrafficId, StringComparison.Ordinal))
            ?? filtered[0];
        _selectedTrafficId = selectedEntry.Id;

        foreach (MockTrafficEntry entry in filtered)
        {
            bool isSelected = string.Equals(entry.Id, _selectedTrafficId, StringComparison.Ordinal);
            (Brush mFg, Brush mBg) = NetworkStudioTheme.MethodPalette(this, entry.Method);
            (Brush sFg, Brush sBg) = NetworkStudioTheme.StatusCodePalette(this, entry.StatusCode);

            var row = new Grid { ColumnSpacing = 6 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Time
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Method
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // Path
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Status
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Elapsed

            var timeText = new TextBlock
            {
                Text = entry.TimestampUtc.ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture),
                FontFamily = NetworkStudioTheme.MonospaceFont,
                FontSize = 11,
                Foreground = NetworkStudioTheme.SecondaryText(this),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(timeText, 0);
            row.Children.Add(timeText);

            Border methodPill = NetworkStudioTheme.MakePillBadge(entry.Method, this, mFg, mBg, monospace: true);
            Grid.SetColumn(methodPill, 1);
            row.Children.Add(methodPill);

            var pathText = new TextBlock
            {
                Text = $"{entry.Path}{entry.Query}",
                FontFamily = NetworkStudioTheme.MonospaceFont,
                FontSize = 12,
                Foreground = NetworkStudioTheme.PrimaryText(this),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(pathText, 2);
            row.Children.Add(pathText);

            Border statusPill = NetworkStudioTheme.MakePillBadge(entry.StatusCode.ToString(CultureInfo.InvariantCulture), this, sFg, sBg, monospace: true);
            Grid.SetColumn(statusPill, 3);
            row.Children.Add(statusPill);

            var elapsedText = new TextBlock
            {
                Text = $"{entry.ElapsedMs} ms",
                FontFamily = NetworkStudioTheme.MonospaceFont,
                FontSize = 11,
                Foreground = NetworkStudioTheme.SecondaryText(this),
                VerticalAlignment = VerticalAlignment.Center,
                MinWidth = 48,
                TextAlignment = TextAlignment.Right
            };
            Grid.SetColumn(elapsedText, 4);
            row.Children.Add(elapsedText);

            var card = new Border
            {
                Background = isSelected ? NetworkStudioTheme.SelectedRowBackground(this) : NetworkStudioTheme.CardBackground(this),
                BorderBrush = isSelected ? NetworkStudioTheme.AccentBrush(this) : NetworkStudioTheme.CardBorder(this),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(8, 5, 8, 5),
                Child = row
            };

            MockTrafficEntry captured = entry;
            card.Tapped += (_, _) =>
            {
                _selectedTrafficId = captured.Id;
                RenderTrafficList();
            };

            _trafficListPanel.Children.Add(card);
        }

        RenderSelectedTrafficDetail(selectedEntry);
    }

    private void RenderSelectedTrafficDetail(MockTrafficEntry? entry)
    {
        _trafficDetailBadges.Children.Clear();

        if (entry is null)
        {
            _trafficDetailBox.Text = string.Empty;
            return;
        }

        (Brush mFg, Brush mBg) = NetworkStudioTheme.MethodPalette(this, entry.Method);
        (Brush sFg, Brush sBg) = NetworkStudioTheme.StatusCodePalette(this, entry.StatusCode);

        _trafficDetailBadges.Children.Add(NetworkStudioTheme.MakePillBadge(entry.Method, this, mFg, mBg, monospace: true));
        _trafficDetailBadges.Children.Add(NetworkStudioTheme.MakePillBadge($"HTTP {entry.StatusCode}", this, sFg, sBg, monospace: true));
        _trafficDetailBadges.Children.Add(NetworkStudioTheme.MakePillBadge($"{entry.ElapsedMs} ms", this, monospace: true));
        _trafficDetailBadges.Children.Add(NetworkStudioTheme.MakePillBadge(entry.MatchedRouteName, this));

        var sb = new StringBuilder();
        sb.AppendLine($"# {entry.Method} {entry.Path}{entry.Query}  (from {entry.RemoteEndpoint} at {entry.TimestampUtc.ToLocalTime():HH:mm:ss.fff})");
        sb.AppendLine($"# Matched Route: {entry.MatchedRouteName} | Status: {entry.StatusCode} | Content-Type: {entry.ResponseContentType}");
        sb.AppendLine();
        sb.AppendLine("=== REQUEST HEADERS ===");
        if (entry.RequestHeaders.Count == 0)
        {
            sb.AppendLine("(none)");
        }
        else
        {
            foreach (KeyValuePair<string, string> h in entry.RequestHeaders)
            {
                sb.AppendLine($"{h.Key}: {h.Value}");
            }
        }

        if (!string.IsNullOrWhiteSpace(entry.RequestBody))
        {
            sb.AppendLine();
            sb.AppendLine("=== REQUEST BODY ===");
            sb.AppendLine(entry.RequestBody);
        }

        sb.AppendLine();
        sb.AppendLine("=== RESPONSE BODY ===");
        sb.AppendLine(string.IsNullOrEmpty(entry.ResponseBody) ? "(empty)" : entry.ResponseBody);

        _trafficDetailBox.Text = sb.ToString().TrimEnd();
    }

    private string BuildSelectedRouteUrl()
    {
        string rawPath = LocalMockServerService.NormalizePath(_routePathBox.Text);
        // Replace :param segments and * wildcards with concrete test values so URL is directly callable.
        string[] segs = rawPath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < segs.Length; i++)
        {
            if (segs[i].StartsWith(':'))
            {
                segs[i] = "42";
            }
            else if (segs[i] == "*")
            {
                segs[i] = "sample";
            }
        }

        string callablePath = segs.Length == 0 ? "/" : "/" + string.Join("/", segs);
        return $"{_mockServer.BaseUrl}{callablePath}";
    }

    private async Task SelfTestSelectedRouteAsync()
    {
        if (!_mockServer.IsRunning)
        {
            int desiredPort = int.TryParse(_mockPortBox.Text?.Trim(), out int p) && p is >= 0 and <= 65535
                ? p
                : LocalMockServerService.DefaultPort;
            MockServerStartResult start = _onStartServer(desiredPort);
            if (!start.Success)
            {
                return;
            }
        }

        string methodStr = _routeMethodCombo.SelectedItem as string ?? "GET";
        if (methodStr == "*")
        {
            methodStr = "GET";
        }

        string url = BuildSelectedRouteUrl();
        try
        {
            using var req = new HttpRequestMessage(new HttpMethod(methodStr), url);
            req.Headers.TryAddWithoutValidation("X-Toolbox-SelfTest", "true");

            if (methodStr is "POST" or "PUT" or "PATCH")
            {
                const string samplePayload = """{"name":"Test Developer","email":"dev@winuitoolbox.local","source":"self-test"}""";
                req.Content = new StringContent(samplePayload, Encoding.UTF8, "application/json");
            }

            using HttpResponseMessage resp = await SelfTestHttpClient.SendAsync(req);
            _ = await resp.Content.ReadAsStringAsync();

            _context.Workbench.ShowNotification(
                $"Self-Test {(int)resp.StatusCode} {resp.ReasonPhrase}",
                $"{methodStr} {url}",
                resp.IsSuccessStatusCode ? NotificationLevel.Success : NotificationLevel.Warning);
        }
        catch (Exception ex)
        {
            _context.Logger.Error("NetworkStudio", $"Self-Test failed for {methodStr} {url}.", ex);
            _context.Workbench.ShowNotification("Self-Test Failed", ex.Message, NotificationLevel.Error);
        }
    }

    private void CopySelectedTrafficBody(bool response)
    {
        MockTrafficEntry? entry = _mockServer.GetTrafficHistory()
            .FirstOrDefault(e => string.Equals(e.Id, _selectedTrafficId, StringComparison.Ordinal));
        if (entry is null)
        {
            _context.Workbench.ShowNotification("No Traffic Selected", "Select a captured request first.", NotificationLevel.Info);
            return;
        }

        string body = response ? entry.ResponseBody : entry.RequestBody;
        if (string.IsNullOrWhiteSpace(body))
        {
            _context.Workbench.ShowNotification("Empty Body", response ? "Response body is empty." : "Request body is empty.", NotificationLevel.Info);
            return;
        }

        _context.Workbench.CopyToClipboard(body);
        _context.Workbench.ShowNotification("Copied", response ? "Response body copied to clipboard." : "Request body copied to clipboard.", NotificationLevel.Success);
    }

    private async Task SendMockJsonToSchemaBuilderAsync(bool preferTraffic)
    {
        if (!_context.Commands.HasCommand(JsonSchemaFromTextCommand))
        {
            _context.Workbench.ShowNotification(
                "JSON Schema Builder Not Loaded",
                $"Command '{JsonSchemaFromTextCommand}' is not currently available. Enable the JSON Schema Builder extension.",
                NotificationLevel.Warning);
            return;
        }

        string? jsonText = null;
        string title = "Mock Endpoint Payload";

        if (preferTraffic)
        {
            MockTrafficEntry? selected = _mockServer.GetTrafficHistory()
                .FirstOrDefault(e => string.Equals(e.Id, _selectedTrafficId, StringComparison.Ordinal));
            if (selected is not null)
            {
                if (IsValidJson(selected.ResponseBody))
                {
                    jsonText = selected.ResponseBody;
                    title = $"Mock {selected.Method} {selected.Path} Response";
                }
                else if (IsValidJson(selected.RequestBody))
                {
                    jsonText = selected.RequestBody;
                    title = $"Mock {selected.Method} {selected.Path} Request";
                }
            }
        }

        if (string.IsNullOrWhiteSpace(jsonText))
        {
            string editorBody = _routeBodyBox.Text ?? string.Empty;
            if (IsValidJson(editorBody))
            {
                jsonText = editorBody;
                title = $"Mock Route {_routePathBox.Text?.Trim()}";
            }
        }

        if (string.IsNullOrWhiteSpace(jsonText))
        {
            _context.Workbench.ShowNotification(
                "No Valid JSON Found",
                "Select a JSON traffic response/request or enter valid JSON in the Route Response Body first.",
                NotificationLevel.Warning);
            return;
        }

        try
        {
            var payload = new Dictionary<string, object>
            {
                ["Title"] = title,
                ["Json"] = jsonText,
                ["OpenInSplit"] = false
            };
            await _context.Commands.ExecuteCommandAsync(JsonSchemaFromTextCommand, payload);
        }
        catch (Exception ex)
        {
            _context.Logger.Error("NetworkStudio", "Failed to generate JSON Schema from mock body.", ex);
            _context.Workbench.ShowNotification("Schema Generation Failed", ex.Message, NotificationLevel.Error);
        }
    }

    private async Task ExportRoutesAsync()
    {
        try
        {
            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = "mock-routes"
            };
            picker.FileTypeChoices.Add("JSON Files", new List<string> { ".json" });

            if (_context.MainWindowHandle != IntPtr.Zero)
            {
                InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);
            }

            StorageFile? file = await picker.PickSaveFileAsync();
            if (file is null)
            {
                return;
            }

            string json = _mockServer.ExportRoutesJson();
            await File.WriteAllTextAsync(file.Path, json, Encoding.UTF8);
            _context.Workbench.ShowNotification("Routes Exported", $"Saved to {Path.GetFileName(file.Path)}", NotificationLevel.Success);
        }
        catch (Exception ex)
        {
            _context.Logger.Error("NetworkStudio", "Failed to export mock routes.", ex);
            _context.Workbench.ShowNotification("Export Failed", ex.Message, NotificationLevel.Error);
        }
    }

    // ==================== MODE 2 LOGIC: PORT & PING PROBES ====================

    private async Task RunPortScanAndPingAsync(bool runPorts, bool runPing)
    {
        CancelCts(ref _probeCts);
        _probeCts = new CancellationTokenSource();
        CancellationToken ct = _probeCts.Token;

        string host = NetworkProbeService.CleanHostName(_probeHostBox.Text);
        if (string.IsNullOrWhiteSpace(host))
        {
            _probeStatusText.Text = "Please enter a target host or IP address.";
            return;
        }

        int timeoutMs = int.TryParse(_probeTimeoutBox.Text?.Trim(), out int t) && t is >= 100 and <= 15000 ? t : 2500;
        IReadOnlyList<int> ports = runPorts ? NetworkProbeService.ParsePorts(_probePortsBox.Text) : Array.Empty<int>();
        if (runPorts && ports.Count == 0)
        {
            _probeStatusText.Text = "No valid TCP ports specified (use 1–65535, comma-separated or ranges like 8000-8005).";
            return;
        }

        _probeProgressBar.Visibility = Visibility.Visible;
        _probeCancelBtn.IsEnabled = true;
        _probeStatusText.Text = runPorts && runPing
            ? $"Probing {ports.Count} TCP ports and pinging {host}…"
            : runPorts
                ? $"Scanning {ports.Count} TCP ports on {host} (timeout {timeoutMs} ms)…"
                : $"Pinging {host} (4 ICMP echoes)…";

        try
        {
            Task<IReadOnlyList<PortProbeResult>>? portTask = runPorts
                ? _probeService.ProbePortsAsync(host, ports, timeoutMs, maxConcurrency: 16, progress: null, ct)
                : null;
            Task<PingProbeResult>? pingTask = runPing
                ? _probeService.PingAsync(host, count: 4, timeoutMs: Math.Max(timeoutMs, 1500), ct)
                : null;

            if (portTask is not null && pingTask is not null)
            {
                await Task.WhenAll(portTask, pingTask);
                _lastPortResults = await portTask;
                _lastPingResult = await pingTask;
            }
            else if (portTask is not null)
            {
                _lastPortResults = await portTask;
            }
            else if (pingTask is not null)
            {
                _lastPingResult = await pingTask;
            }

            RenderPingCard();
            RenderPortResults();

            int openCount = _lastPortResults.Count(r => r.IsOpen);
            _probeStatusText.Text = runPorts && runPing
                ? $"Completed probes for {host}: {openCount}/{_lastPortResults.Count} open · Ping {(_lastPingResult?.Success == true ? $"{_lastPingResult.AvgMs} ms avg" : _lastPingResult?.Status)}."
                : runPorts
                    ? $"Scanned {_lastPortResults.Count} ports on {host}: {openCount} OPEN."
                    : _lastPingResult?.Success == true
                        ? $"Ping {host}: {_lastPingResult.ReceivedCount}/{_lastPingResult.SentCount} replies · Avg {_lastPingResult.AvgMs} ms."
                        : $"Ping {host} failed: {_lastPingResult?.Error ?? _lastPingResult?.Status}";
        }
        catch (OperationCanceledException)
        {
            _probeStatusText.Text = "Probe cancelled.";
        }
        catch (Exception ex)
        {
            _probeStatusText.Text = $"Probe error: {ex.Message}";
            _context.Logger.Error("NetworkStudio", $"Probe failed for {host}.", ex);
        }
        finally
        {
            _probeProgressBar.Visibility = Visibility.Collapsed;
            _probeCancelBtn.IsEnabled = false;
        }
    }

    private void RenderPingCard()
    {
        _pingCardContent.Children.Clear();

        var topRow = new Grid { ColumnSpacing = 8 };
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        TextBlock title = NetworkStudioTheme.MakeSectionLabel("ICMP Ping Latency", this);
        title.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(title, 0);
        topRow.Children.Add(title);

        if (_lastPingResult is null)
        {
            Border readyPill = NetworkStudioTheme.MakePillBadge("READY", this);
            Grid.SetColumn(readyPill, 2);
            topRow.Children.Add(readyPill);
            _pingCardContent.Children.Add(topRow);

            _pingCardContent.Children.Add(new TextBlock
            {
                Text = "Click 'Ping' or 'Both' to measure ICMP round-trip latency, min/avg/max RTT, TTL, and packet loss.",
                FontSize = 12,
                Foreground = NetworkStudioTheme.SecondaryText(this)
            });
            return;
        }

        PingProbeResult p = _lastPingResult;
        Border statusPill = p.Success
            ? NetworkStudioTheme.MakePillBadge($"REACHABLE ({p.ReceivedCount}/{p.SentCount})", this, NetworkStudioTheme.SuccessForeground(this), NetworkStudioTheme.SuccessBackground(this))
            : NetworkStudioTheme.MakePillBadge($"UNREACHABLE ({p.Status})", this, NetworkStudioTheme.ErrorForeground(this), NetworkStudioTheme.ErrorBackground(this));
        Grid.SetColumn(statusPill, 2);
        topRow.Children.Add(statusPill);
        _pingCardContent.Children.Add(topRow);

        if (!p.Success)
        {
            _pingCardContent.Children.Add(new TextBlock
            {
                Text = $"{p.Host}{(string.IsNullOrEmpty(p.ResolvedAddress) ? "" : $" ({p.ResolvedAddress})")} — {p.Error ?? p.Status}",
                FontSize = 12,
                Foreground = NetworkStudioTheme.ErrorForeground(this),
                TextWrapping = TextWrapping.Wrap
            });
            return;
        }

        var metricsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14 };
        metricsRow.Children.Add(MakeInlineMetric("Target", string.IsNullOrEmpty(p.ResolvedAddress) ? p.Host : $"{p.Host} ({p.ResolvedAddress})"));
        metricsRow.Children.Add(MakeInlineMetric("Min", $"{p.MinMs} ms"));
        metricsRow.Children.Add(MakeInlineMetric("Avg", $"{p.AvgMs} ms"));
        metricsRow.Children.Add(MakeInlineMetric("Max", $"{p.MaxMs} ms"));
        if (p.Ttl.HasValue)
        {
            metricsRow.Children.Add(MakeInlineMetric("TTL", p.Ttl.Value.ToString(CultureInfo.InvariantCulture)));
        }

        var samplesPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        for (int i = 0; i < p.SamplesMs.Count; i++)
        {
            samplesPanel.Children.Add(NetworkStudioTheme.MakePillBadge(
                $"#{i + 1}: {p.SamplesMs[i]}ms",
                this,
                NetworkStudioTheme.InfoForeground(this),
                NetworkStudioTheme.InfoBackground(this),
                monospace: true));
        }
        metricsRow.Children.Add(samplesPanel);

        _pingCardContent.Children.Add(new ScrollViewer
        {
            Content = metricsRow,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        });
    }

    private void RenderPortResults()
    {
        _portSummaryBadges.Children.Clear();
        _portResultsPanel.Children.Clear();

        if (_lastPortResults.Count == 0)
        {
            _portSummaryBadges.Children.Add(NetworkStudioTheme.MakePillBadge("0 ports scanned", this));
            _portResultsPanel.Children.Add(new TextBlock
            {
                Text = "No TCP port scan results yet. Start the local Mock Server on :5099 and scan 127.0.0.1 to watch :5099 light up green!",
                FontSize = 12,
                Foreground = NetworkStudioTheme.SecondaryText(this),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(6, 14, 6, 4)
            });
            return;
        }

        int openCount = _lastPortResults.Count(r => r.Status == PortProbeStatus.Open);
        int closedCount = _lastPortResults.Count(r => r.Status == PortProbeStatus.Closed);
        int timeoutCount = _lastPortResults.Count(r => r.Status == PortProbeStatus.Timeout);

        _portSummaryBadges.Children.Add(NetworkStudioTheme.MakePillBadge(
            $"OPEN: {openCount}",
            this,
            NetworkStudioTheme.SuccessForeground(this),
            NetworkStudioTheme.SuccessBackground(this),
            monospace: true));
        _portSummaryBadges.Children.Add(NetworkStudioTheme.MakePillBadge($"CLOSED: {closedCount}", this, monospace: true));
        if (timeoutCount > 0)
        {
            _portSummaryBadges.Children.Add(NetworkStudioTheme.MakePillBadge(
                $"TIMEOUT: {timeoutCount}",
                this,
                NetworkStudioTheme.WarningForeground(this),
                NetworkStudioTheme.WarningBackground(this),
                monospace: true));
        }

        for (int i = 0; i < _lastPortResults.Count; i++)
        {
            PortProbeResult r = _lastPortResults[i];
            (Brush fg, Brush bg) = NetworkStudioTheme.ProbeStatusPalette(this, r.Status);
            string statusText = r.Status.ToString().ToUpperInvariant();

            Grid rowGrid = BuildPortRowLayout();

            var portTb = new TextBlock
            {
                Text = r.Port.ToString(CultureInfo.InvariantCulture),
                FontFamily = NetworkStudioTheme.MonospaceFont,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = NetworkStudioTheme.PrimaryText(this),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(portTb, 0);
            rowGrid.Children.Add(portTb);

            Border badge = NetworkStudioTheme.MakePillBadge(statusText, this, fg, bg, monospace: true);
            badge.HorizontalAlignment = HorizontalAlignment.Left;
            Grid.SetColumn(badge, 1);
            rowGrid.Children.Add(badge);

            var msTb = new TextBlock
            {
                Text = $"{r.ElapsedMs} ms",
                FontFamily = NetworkStudioTheme.MonospaceFont,
                FontSize = 12,
                Foreground = NetworkStudioTheme.SecondaryText(this),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(msTb, 2);
            rowGrid.Children.Add(msTb);

            var hintTb = new TextBlock
            {
                Text = r.ServiceHint,
                FontSize = 12,
                Foreground = r.IsOpen ? NetworkStudioTheme.PrimaryText(this) : NetworkStudioTheme.SecondaryText(this),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(hintTb, 3);
            rowGrid.Children.Add(hintTb);

            var detailTb = new TextBlock
            {
                Text = r.IsOpen ? $"TCP handshake succeeded ({r.Host}:{r.Port})" : (r.Error ?? "Closed"),
                FontSize = 11.5,
                Foreground = NetworkStudioTheme.SecondaryText(this),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(detailTb, 4);
            rowGrid.Children.Add(detailTb);

            string endpoint = $"{r.Host}:{r.Port}";
            Button copyBtn = NetworkStudioTheme.MakeCompactIconButton("\uE8C8", $"Copy {endpoint}");
            copyBtn.Click += (_, _) =>
            {
                _context.Workbench.CopyToClipboard(endpoint);
                _context.Workbench.ShowNotification("Copied Endpoint", endpoint, NotificationLevel.Success);
            };
            Grid.SetColumn(copyBtn, 5);
            rowGrid.Children.Add(copyBtn);

            var rowBorder = new Border
            {
                Background = i % 2 == 1 ? NetworkStudioTheme.ZebraRowBackground(this) : new SolidColorBrush(Colors.Transparent),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(10, 5, 10, 5),
                Child = rowGrid
            };
            _portResultsPanel.Children.Add(rowBorder);
        }
    }

    private static Grid BuildPortRowLayout()
    {
        var g = new Grid { ColumnSpacing = 10 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(145) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        return g;
    }

    private void AddPortHeaderCell(Grid headerGrid, int col, string text)
    {
        var tb = new TextBlock
        {
            Text = text.ToUpperInvariant(),
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = NetworkStudioTheme.SecondaryText(this)
        };
        Grid.SetColumn(tb, col);
        headerGrid.Children.Add(tb);
    }

    // ==================== MODE 3 LOGIC: DNS & TLS INSPECTOR ====================

    private async Task RunDnsAndTlsAsync(bool runDns, bool runTls)
    {
        CancelCts(ref _tlsDnsCts);
        _tlsDnsCts = new CancellationTokenSource();
        CancellationToken ct = _tlsDnsCts.Token;

        string host = NetworkProbeService.CleanHostName(_tlsHostBox.Text);
        if (string.IsNullOrWhiteSpace(host))
        {
            _tlsStatusText.Text = "Please enter a hostname to inspect.";
            return;
        }

        int port = int.TryParse(_tlsPortBox.Text?.Trim(), out int p) && p is >= 1 and <= 65535 ? p : 443;

        _tlsProgressBar.Visibility = Visibility.Visible;
        _tlsCancelBtn.IsEnabled = true;
        _tlsStatusText.Text = runDns && runTls
            ? $"Resolving DNS and inspecting TLS certificate for {host}:{port}…"
            : runDns
                ? $"Resolving DNS records for {host}…"
                : $"Connecting to {host}:{port} over TLS…";

        try
        {
            Task<DnsLookupResult>? dnsTask = runDns ? _probeService.ResolveDnsAsync(host, ct) : null;
            Task<TlsCertInspectionResult>? tlsTask = runTls ? _probeService.InspectTlsCertificateAsync(host, port, 6000, ct) : null;

            if (dnsTask is not null && tlsTask is not null)
            {
                await Task.WhenAll(dnsTask, tlsTask);
                _lastDnsResult = await dnsTask;
                _lastTlsResult = await tlsTask;
            }
            else if (dnsTask is not null)
            {
                _lastDnsResult = await dnsTask;
            }
            else if (tlsTask is not null)
            {
                _lastTlsResult = await tlsTask;
            }

            RenderDnsCard();
            RenderTlsCard();

            _tlsStatusText.Text = $"Inspection complete for {host}:{port}.";
        }
        catch (OperationCanceledException)
        {
            _tlsStatusText.Text = "Inspection cancelled.";
        }
        catch (Exception ex)
        {
            _tlsStatusText.Text = $"Inspection error: {ex.Message}";
            _context.Logger.Error("NetworkStudio", $"DNS/TLS inspection failed for {host}:{port}.", ex);
        }
        finally
        {
            _tlsProgressBar.Visibility = Visibility.Collapsed;
            _tlsCancelBtn.IsEnabled = false;
        }
    }

    private void RenderDnsCard()
    {
        _dnsCardContent.Children.Clear();

        var topRow = new Grid { ColumnSpacing = 8 };
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        TextBlock title = NetworkStudioTheme.MakeSectionLabel("DNS Records (A / AAAA / Aliases)", this);
        title.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(title, 0);
        topRow.Children.Add(title);

        if (_lastDnsResult is null)
        {
            Border readyPill = NetworkStudioTheme.MakePillBadge("READY", this);
            Grid.SetColumn(readyPill, 2);
            topRow.Children.Add(readyPill);
            _dnsCardContent.Children.Add(topRow);
            _dnsCardContent.Children.Add(new TextBlock
            {
                Text = "Enter a domain (e.g. example.com or github.com) and click 'Inspect DNS & TLS' to resolve IPv4, IPv6, and canonical aliases.",
                FontSize = 12,
                Foreground = NetworkStudioTheme.SecondaryText(this),
                TextWrapping = TextWrapping.Wrap
            });
            return;
        }

        DnsLookupResult dns = _lastDnsResult;
        var badges = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        badges.Children.Add(dns.Success
            ? NetworkStudioTheme.MakePillBadge("RESOLVED", this, NetworkStudioTheme.SuccessForeground(this), NetworkStudioTheme.SuccessBackground(this))
            : NetworkStudioTheme.MakePillBadge("FAILED", this, NetworkStudioTheme.ErrorForeground(this), NetworkStudioTheme.ErrorBackground(this)));
        badges.Children.Add(NetworkStudioTheme.MakePillBadge($"{dns.ElapsedMs} ms", this, monospace: true));
        Grid.SetColumn(badges, 2);
        topRow.Children.Add(badges);
        _dnsCardContent.Children.Add(topRow);

        if (!dns.Success)
        {
            _dnsCardContent.Children.Add(new TextBlock
            {
                Text = dns.Error ?? $"DNS resolution failed for {dns.Host}.",
                FontSize = 12,
                Foreground = NetworkStudioTheme.ErrorForeground(this),
                TextWrapping = TextWrapping.Wrap
            });
            return;
        }

        if (!string.IsNullOrWhiteSpace(dns.CanonicalHostName))
        {
            _dnsCardContent.Children.Add(MakeKeyValueRow("Canonical Name", dns.CanonicalHostName, allowCopy: true));
        }

        _dnsCardContent.Children.Add(MakeChipListSection("IPv4 (A Records)", dns.IPv4Addresses, NetworkStudioTheme.InfoForeground(this), NetworkStudioTheme.InfoBackground(this)));
        _dnsCardContent.Children.Add(MakeChipListSection("IPv6 (AAAA Records)", dns.IPv6Addresses, NetworkStudioTheme.PurpleForeground(this), NetworkStudioTheme.PurpleBackground(this)));
        if (dns.Aliases.Count > 0)
        {
            _dnsCardContent.Children.Add(MakeChipListSection("Aliases (CNAME)", dns.Aliases, NetworkStudioTheme.TealForeground(this), NetworkStudioTheme.TealBackground(this)));
        }
    }

    private void RenderTlsCard()
    {
        _tlsCardContent.Children.Clear();

        var topRow = new Grid { ColumnSpacing = 8 };
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        TextBlock title = NetworkStudioTheme.MakeSectionLabel("TLS / SSL Certificate Inspector", this);
        title.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(title, 0);
        topRow.Children.Add(title);

        if (_lastTlsResult is null)
        {
            Border readyPill = NetworkStudioTheme.MakePillBadge("READY", this);
            Grid.SetColumn(readyPill, 2);
            topRow.Children.Add(readyPill);
            _tlsCardContent.Children.Add(topRow);

            _tlsCardContent.Children.Add(new TextBlock
            {
                Text = "Performs a real SslStream handshake to inspect negotiated TLS protocol, certificate validity countdown, Subject, Issuer, SAN DNS names, Public Key, and SHA-256 thumbprint.",
                FontSize = 12,
                Foreground = NetworkStudioTheme.SecondaryText(this),
                TextWrapping = TextWrapping.Wrap
            });
            return;
        }

        TlsCertInspectionResult tls = _lastTlsResult;
        var badgeRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        if (!tls.Success)
        {
            badgeRow.Children.Add(NetworkStudioTheme.MakePillBadge("ERROR", this, NetworkStudioTheme.ErrorForeground(this), NetworkStudioTheme.ErrorBackground(this)));
        }
        else
        {
            if (tls.IsExpired)
            {
                badgeRow.Children.Add(NetworkStudioTheme.MakePillBadge($"EXPIRED ({Math.Abs(tls.DaysRemaining)}d ago)", this, NetworkStudioTheme.ErrorForeground(this), NetworkStudioTheme.ErrorBackground(this)));
            }
            else if (tls.IsNotYetValid)
            {
                badgeRow.Children.Add(NetworkStudioTheme.MakePillBadge("NOT YET VALID", this, NetworkStudioTheme.WarningForeground(this), NetworkStudioTheme.WarningBackground(this)));
            }
            else if (tls.IsExpiringSoon)
            {
                badgeRow.Children.Add(NetworkStudioTheme.MakePillBadge($"EXPIRING SOON · {tls.DaysRemaining}d left", this, NetworkStudioTheme.WarningForeground(this), NetworkStudioTheme.WarningBackground(this)));
            }
            else
            {
                badgeRow.Children.Add(NetworkStudioTheme.MakePillBadge($"VALID · {tls.DaysRemaining} days left", this, NetworkStudioTheme.SuccessForeground(this), NetworkStudioTheme.SuccessBackground(this)));
            }

            if (!string.IsNullOrWhiteSpace(tls.Protocol))
            {
                badgeRow.Children.Add(NetworkStudioTheme.MakePillBadge(tls.Protocol, this, NetworkStudioTheme.InfoForeground(this), NetworkStudioTheme.InfoBackground(this), monospace: true));
            }
        }

        badgeRow.Children.Add(NetworkStudioTheme.MakePillBadge($"{tls.ElapsedMs} ms", this, monospace: true));
        Grid.SetColumn(badgeRow, 2);
        topRow.Children.Add(badgeRow);
        _tlsCardContent.Children.Add(topRow);

        if (!tls.Success)
        {
            _tlsCardContent.Children.Add(new TextBlock
            {
                Text = tls.Error ?? $"TLS handshake failed for {tls.Host}:{tls.Port}.",
                FontSize = 12,
                Foreground = NetworkStudioTheme.ErrorForeground(this),
                TextWrapping = TextWrapping.Wrap
            });
            return;
        }

        _tlsCardContent.Children.Add(MakeKeyValueRow("Subject", tls.Subject, allowCopy: true));
        _tlsCardContent.Children.Add(MakeKeyValueRow("Issuer", tls.Issuer, allowCopy: true));
        _tlsCardContent.Children.Add(MakeKeyValueRow("Validity Window", $"{tls.NotBefore:yyyy-MM-dd HH:mm} UTC  →  {tls.NotAfter:yyyy-MM-dd HH:mm} UTC  ({tls.DaysRemaining} days remaining)", allowCopy: false));
        _tlsCardContent.Children.Add(MakeKeyValueRow("Protocol / Cipher", $"{tls.Protocol} · {tls.CipherSuite}", allowCopy: false));
        _tlsCardContent.Children.Add(MakeKeyValueRow("Public Key", tls.PublicKeyAlgorithm, allowCopy: false));
        _tlsCardContent.Children.Add(MakeKeyValueRow("Policy Validation", tls.PolicyErrors, allowCopy: false));
        _tlsCardContent.Children.Add(MakeKeyValueRow("Serial Number", tls.SerialNumber, allowCopy: true));
        _tlsCardContent.Children.Add(MakeKeyValueRow("SHA-256 Thumbprint", tls.ThumbprintSha256, allowCopy: true));

        _tlsCardContent.Children.Add(MakeChipListSection(
            $"Subject Alternative Names ({tls.SanDnsNames.Count})",
            tls.SanDnsNames,
            NetworkStudioTheme.TealForeground(this),
            NetworkStudioTheme.TealBackground(this)));

        if (tls.ChainSubjects.Count > 0)
        {
            var chainStack = new StackPanel { Spacing = 3 };
            chainStack.Children.Add(new TextBlock
            {
                Text = "Certificate Chain",
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = NetworkStudioTheme.SecondaryText(this)
            });
            for (int i = 0; i < tls.ChainSubjects.Count; i++)
            {
                string indent = new string(' ', i * 2);
                chainStack.Children.Add(new TextBlock
                {
                    Text = $"{indent}{(i == 0 ? "●" : "↳")} {tls.ChainSubjects[i]}",
                    FontFamily = NetworkStudioTheme.MonospaceFont,
                    FontSize = 11.5,
                    Foreground = NetworkStudioTheme.PrimaryText(this),
                    TextWrapping = TextWrapping.Wrap
                });
            }
            _tlsCardContent.Children.Add(chainStack);
        }
    }

    // ==================== MODE 4 LOGIC: CIDR SUBNET CALCULATOR ====================

    private void RecalculateSubnet(string? input, bool syncInputBox)
    {
        if (!SubnetCalculator.TryCalculate(input, out SubnetCalculationResult? calc, out string? error) || calc is null)
        {
            _cidrErrorBanner.Visibility = Visibility.Visible;
            _cidrErrorBanner.Background = NetworkStudioTheme.ErrorBackground(this);
            _cidrErrorBanner.BorderBrush = NetworkStudioTheme.ErrorForeground(this);
            _cidrErrorText.Foreground = NetworkStudioTheme.ErrorForeground(this);
            _cidrErrorText.Text = error ?? "Invalid IPv4/CIDR expression.";
            return;
        }

        _lastSubnetResult = calc;
        _cidrErrorBanner.Visibility = Visibility.Collapsed;

        _suppressSubnetSync = true;
        try
        {
            if (syncInputBox)
            {
                _cidrInputBox.Text = calc.InputCidr;
            }
            _cidrPrefixSlider.Value = calc.PrefixLength;
            _cidrPrefixLabel.Text = $"Prefix Length: /{calc.PrefixLength} ({calc.SubnetMask})";
        }
        finally
        {
            _suppressSubnetSync = false;
        }

        RenderSubnetResult(calc);
    }

    private void RenderSubnetResult(SubnetCalculationResult r)
    {
        // Badges strip
        _cidrBadgesPanel.Children.Clear();
        _cidrBadgesPanel.Children.Add(NetworkStudioTheme.MakePillBadge(
            r.IpClass,
            this,
            NetworkStudioTheme.InfoForeground(this),
            NetworkStudioTheme.InfoBackground(this)));

        (Brush scopeFg, Brush scopeBg) = r.IsPrivateRfc1918
            ? (NetworkStudioTheme.SuccessForeground(this), NetworkStudioTheme.SuccessBackground(this))
            : r.AddressScope.StartsWith("Public", StringComparison.OrdinalIgnoreCase)
                ? (NetworkStudioTheme.InfoForeground(this), NetworkStudioTheme.InfoBackground(this))
                : (NetworkStudioTheme.PurpleForeground(this), NetworkStudioTheme.PurpleBackground(this));

        _cidrBadgesPanel.Children.Add(NetworkStudioTheme.MakePillBadge(r.AddressScope, this, scopeFg, scopeBg));

        if (!string.IsNullOrWhiteSpace(r.SpecialNote))
        {
            _cidrBadgesPanel.Children.Add(NetworkStudioTheme.MakePillBadge(
                r.SpecialNote,
                this,
                NetworkStudioTheme.WarningForeground(this),
                NetworkStudioTheme.WarningBackground(this)));
        }

        // 8 Metric Cards (4 columns x 2 rows)
        _cidrMetricsGrid.Children.Clear();
        (string Label, string Value, Brush Accent)[] cards =
        [
            ("Network Address", $"{r.NetworkAddress}/{r.PrefixLength}", NetworkStudioTheme.InfoForeground(this)),
            ("Broadcast Address", r.BroadcastAddress, NetworkStudioTheme.WarningForeground(this)),
            ("First Usable Host", r.FirstUsableHost, NetworkStudioTheme.SuccessForeground(this)),
            ("Last Usable Host", r.LastUsableHost, NetworkStudioTheme.SuccessForeground(this)),
            ("Subnet Mask", r.SubnetMask, NetworkStudioTheme.PrimaryText(this)),
            ("Wildcard Mask", r.WildcardMask, NetworkStudioTheme.SecondaryText(this)),
            ("Usable Hosts", r.UsableHosts.ToString("N0", CultureInfo.InvariantCulture), NetworkStudioTheme.TealForeground(this)),
            ("Total Addresses", r.TotalAddresses.ToString("N0", CultureInfo.InvariantCulture), NetworkStudioTheme.PurpleForeground(this))
        ];

        for (int i = 0; i < cards.Length; i++)
        {
            (string label, string value, Brush accent) = cards[i];
            var stack = new StackPanel { Spacing = 4 };
            var header = new Grid();
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            header.Children.Add(new TextBlock
            {
                Text = label.ToUpperInvariant(),
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = NetworkStudioTheme.SecondaryText(this),
                VerticalAlignment = VerticalAlignment.Center
            });

            string capturedVal = value;
            Button copyBtn = NetworkStudioTheme.MakeCompactIconButton("\uE8C8", $"Copy {label}: {value}");
            copyBtn.Click += (_, _) =>
            {
                _context.Workbench.CopyToClipboard(capturedVal);
                _context.Workbench.ShowNotification("Copied", $"{label}: {capturedVal}", NotificationLevel.Success);
            };
            Grid.SetColumn(copyBtn, 1);
            header.Children.Add(copyBtn);
            stack.Children.Add(header);

            stack.Children.Add(new TextBlock
            {
                Text = value,
                FontFamily = NetworkStudioTheme.MonospaceFont,
                FontSize = 14.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = accent,
                IsTextSelectionEnabled = true
            });

            Border card = NetworkStudioTheme.MakeCard(this, stack, new Thickness(10, 8, 10, 8));
            Grid.SetColumn(card, i % 4);
            Grid.SetRow(card, i / 4);
            _cidrMetricsGrid.Children.Add(card);
        }

        // Visual 32-bit Binary Bit-Grid highlighting Network vs Host bits
        RenderBinaryBitGrid(r);
    }

    private void RenderBinaryBitGrid(SubnetCalculationResult r)
    {
        _cidrBitGridContent.Children.Clear();

        var topHeader = new Grid { ColumnSpacing = 8 };
        topHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        TextBlock title = NetworkStudioTheme.MakeSectionLabel("Binary 32-Bit Network / Host Grid", this);
        title.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(title, 0);
        topHeader.Children.Add(title);

        var legend = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        legend.Children.Add(NetworkStudioTheme.MakePillBadge(
            $"Network Bits: {r.PrefixLength}",
            this,
            NetworkStudioTheme.InfoForeground(this),
            NetworkStudioTheme.InfoBackground(this),
            monospace: true));
        legend.Children.Add(NetworkStudioTheme.MakePillBadge(
            $"Host Bits: {32 - r.PrefixLength}",
            this,
            NetworkStudioTheme.SuccessForeground(this),
            NetworkStudioTheme.SuccessBackground(this),
            monospace: true));
        Grid.SetColumn(legend, 2);
        topHeader.Children.Add(legend);
        _cidrBitGridContent.Children.Add(topHeader);

        var rowsStack = new StackPanel { Spacing = 6 };
        rowsStack.Children.Add(BuildBitGridRow("IP Address", r.BinaryIp, r.IpAddress, r.PrefixLength));
        rowsStack.Children.Add(BuildBitGridRow("Subnet Mask", r.BinaryMask, r.SubnetMask, r.PrefixLength));
        rowsStack.Children.Add(BuildBitGridRow("Network", r.BinaryNetwork, r.NetworkAddress, r.PrefixLength));
        rowsStack.Children.Add(BuildBitGridRow("Broadcast", r.BinaryBroadcast, r.BroadcastAddress, r.PrefixLength));

        _cidrBitGridContent.Children.Add(new ScrollViewer
        {
            Content = rowsStack,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        });
    }

    private Grid BuildBitGridRow(string label, string dottedBinary, string decimalValue, int prefixLength)
    {
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });

        var lbl = new TextBlock
        {
            Text = label,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = NetworkStudioTheme.SecondaryText(this),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(lbl, 0);
        row.Children.Add(lbl);

        var octetsPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        string[] octets = dottedBinary.Split('.');
        int bitIndex = 0;

        for (int o = 0; o < octets.Length; o++)
        {
            var octetGroup = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
            string bits = octets[o];
            for (int b = 0; b < bits.Length; b++)
            {
                bool isNetworkBit = bitIndex < prefixLength;
                bool isOne = bits[b] == '1';

                Brush cellBg = isNetworkBit
                    ? NetworkStudioTheme.NetworkBitBackground(this, isOne)
                    : NetworkStudioTheme.HostBitBackground(this, isOne);
                Brush cellFg = isNetworkBit
                    ? NetworkStudioTheme.InfoForeground(this)
                    : NetworkStudioTheme.SuccessForeground(this);

                var bitCell = new Border
                {
                    Width = 18,
                    Height = 22,
                    CornerRadius = new CornerRadius(3),
                    Background = cellBg,
                    BorderBrush = NetworkStudioTheme.CardBorder(this),
                    BorderThickness = new Thickness(0.5),
                    Child = new TextBlock
                    {
                        Text = bits[b].ToString(),
                        FontFamily = NetworkStudioTheme.MonospaceFont,
                        FontSize = 11.5,
                        FontWeight = isOne ? FontWeights.SemiBold : FontWeights.Normal,
                        Foreground = cellFg,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };
                octetGroup.Children.Add(bitCell);
                bitIndex++;
            }

            octetsPanel.Children.Add(octetGroup);
            if (o < octets.Length - 1)
            {
                octetsPanel.Children.Add(new TextBlock
                {
                    Text = ".",
                    FontFamily = NetworkStudioTheme.MonospaceFont,
                    FontSize = 14,
                    FontWeight = FontWeights.Bold,
                    Foreground = NetworkStudioTheme.SecondaryText(this),
                    VerticalAlignment = VerticalAlignment.Bottom
                });
            }
        }

        Grid.SetColumn(octetsPanel, 1);
        row.Children.Add(octetsPanel);

        var decTb = new TextBlock
        {
            Text = decimalValue,
            FontFamily = NetworkStudioTheme.MonospaceFont,
            FontSize = 11.5,
            Foreground = NetworkStudioTheme.PrimaryText(this),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(decTb, 2);
        row.Children.Add(decTb);

        return row;
    }

    // ==================== SHARED UI HELPERS & THEMING ====================

    private UIElement MakeInlineMetric(string label, string value)
    {
        var stack = new StackPanel { Spacing = 1 };
        stack.Children.Add(new TextBlock
        {
            Text = label.ToUpperInvariant(),
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
            Foreground = NetworkStudioTheme.SecondaryText(this)
        });
        stack.Children.Add(new TextBlock
        {
            Text = value,
            FontFamily = NetworkStudioTheme.MonospaceFont,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = NetworkStudioTheme.PrimaryText(this)
        });
        return stack;
    }

    private UIElement MakeKeyValueRow(string key, string value, bool allowCopy)
    {
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(145) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var keyTb = new TextBlock
        {
            Text = key,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = NetworkStudioTheme.SecondaryText(this),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(keyTb, 0);
        grid.Children.Add(keyTb);

        var valTb = new TextBlock
        {
            Text = value,
            FontFamily = NetworkStudioTheme.MonospaceFont,
            FontSize = 12,
            Foreground = NetworkStudioTheme.PrimaryText(this),
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(valTb, 1);
        grid.Children.Add(valTb);

        if (allowCopy && !string.IsNullOrWhiteSpace(value))
        {
            Button copyBtn = NetworkStudioTheme.MakeCompactIconButton("\uE8C8", $"Copy {key}");
            string captured = value;
            copyBtn.Click += (_, _) =>
            {
                _context.Workbench.CopyToClipboard(captured);
                _context.Workbench.ShowNotification("Copied", $"{key} copied to clipboard.", NotificationLevel.Success);
            };
            Grid.SetColumn(copyBtn, 2);
            grid.Children.Add(copyBtn);
        }

        return grid;
    }

    private UIElement MakeChipListSection(string title, IReadOnlyList<string> items, Brush fg, Brush bg)
    {
        var stack = new StackPanel { Spacing = 4 };
        stack.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = NetworkStudioTheme.SecondaryText(this)
        });

        if (items.Count == 0)
        {
            stack.Children.Add(new TextBlock
            {
                Text = "(none)",
                FontSize = 11.5,
                Foreground = NetworkStudioTheme.SecondaryText(this)
            });
            return stack;
        }

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (string item in items.Take(24))
        {
            Border pill = NetworkStudioTheme.MakePillBadge(item, this, fg, bg, monospace: true);
            string captured = item;
            ToolTipService.SetToolTip(pill, $"Click to copy {item}");
            pill.Tapped += (_, _) =>
            {
                _context.Workbench.CopyToClipboard(captured);
                _context.Workbench.ShowNotification("Copied", captured, NotificationLevel.Success);
            };
            row.Children.Add(pill);
        }

        if (items.Count > 24)
        {
            row.Children.Add(NetworkStudioTheme.MakePillBadge($"+{items.Count - 24} more", this));
        }

        stack.Children.Add(new ScrollViewer
        {
            Content = row,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        });
        return stack;
    }

    private void ApplyTheme()
    {
        _topBarBorder.Background = NetworkStudioTheme.CardBackground(this);
        _topBarBorder.BorderBrush = NetworkStudioTheme.DividerBrush(this);

        foreach (KeyValuePair<NetworkStudioMode, (Button Button, Border Indicator, Grid Panel)> entry in _modeTabs)
        {
            bool active = entry.Key == _activeMode;
            entry.Value.Button.Foreground = active
                ? NetworkStudioTheme.PrimaryText(this)
                : NetworkStudioTheme.SecondaryText(this);
            entry.Value.Indicator.Background = NetworkStudioTheme.AccentBrush(this);
        }

        _mockUrlBorder.Background = NetworkStudioTheme.CodeSurface(this);
        _mockUrlBorder.BorderBrush = NetworkStudioTheme.CardBorder(this);
        _mockUrlText.Foreground = NetworkStudioTheme.PrimaryText(this);

        _probeStatusText.Foreground = NetworkStudioTheme.SecondaryText(this);
        _portTableHeaderBorder.Background = NetworkStudioTheme.SubtleSurface(this);
        _portTableHeaderBorder.BorderBrush = NetworkStudioTheme.CardBorder(this);

        _tlsStatusText.Foreground = NetworkStudioTheme.SecondaryText(this);
        _cidrPrefixLabel.Foreground = NetworkStudioTheme.SecondaryText(this);

        RenderMockServerState();
        RenderPingCard();
        RenderPortResults();
        RenderDnsCard();
        RenderTlsCard();

        if (_lastSubnetResult is not null)
        {
            RenderSubnetResult(_lastSubnetResult);
        }
    }

    private static bool IsValidJson(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        try
        {
            using JsonDocument _ = JsonDocument.Parse(text);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void CancelCts(ref CancellationTokenSource? cts)
    {
        CancellationTokenSource? current = Interlocked.Exchange(ref cts, null);
        if (current is null)
        {
            return;
        }

        try
        {
            current.Cancel();
        }
        catch
        {
            // Ignore cancel races.
        }

        try
        {
            current.Dispose();
        }
        catch
        {
            // Ignore dispose races.
        }
    }

    private static bool IsDescendantOf(DependencyObject element, DependencyObject ancestor)
    {
        DependencyObject? current = element;
        while (current is not null)
        {
            if (ReferenceEquals(current, ancestor))
            {
                return true;
            }
            current = VisualTreeHelper.GetParent(current);
        }
        return false;
    }
}
