using System;
using System.Collections.Generic;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Toolbox.Contracts;
using Toolbox.Extension.NetworkStudio.Core;

namespace Toolbox.Extension.NetworkStudio.UI;

internal enum NetworkStudioMode
{
    MockServer = 0,
    Probes = 1,
    TlsDns = 2,
    SubnetCalc = 3
}

internal sealed record NetworkQuickPreset(
    string Id,
    string Badge,
    string Title,
    string Subtitle,
    NetworkStudioMode TargetMode,
    string Argument);

/// <summary>
/// Pure-C# WinUI 3 Sidebar for Network &amp; Mock Studio:
/// Live Mock Server Card (ON/OFF pill, Port input, Start/Stop button, Base URL with 1-click Copy, hit counter),
/// Mode Launchers (HTTP Mock Server, Port &amp; Ping Probes, DNS &amp; TLS Inspector, CIDR Subnet Calc),
/// and clickable Quick Presets.
/// </summary>
internal sealed class NetworkSidebarView : UserControl
{
    private readonly IExtensionContext _context;
    private readonly LocalMockServerService _mockServer;
    private readonly Action<NetworkStudioMode> _onOpenMode;
    private readonly Action<int> _onToggleServer;
    private readonly Action<NetworkQuickPreset> _onPresetSelected;
    private readonly Action? _onLoadedChanged;

    private readonly TextBlock _subtitleText;
    private readonly Border _serverCardBorder;
    private readonly Ellipse _statusDot;
    private readonly Border _statusPillBorder;
    private readonly TextBlock _statusPillText;
    private readonly Border _hitsPillBorder;
    private readonly TextBlock _hitsPillText;
    private readonly TextBox _portBox;
    private readonly Button _toggleServerBtn;
    private readonly FontIcon _toggleServerIcon;
    private readonly TextBlock _toggleServerLabel;
    private readonly Border _urlBoxBorder;
    private readonly TextBlock _urlText;
    private readonly Button _copyUrlBtn;
    private readonly StackPanel _presetsPanel;
    private readonly List<TextBlock> _sectionHeaders = new();

    private bool _subscribed;
    private bool _isLoaded;

    public static IReadOnlyList<NetworkQuickPreset> QuickPresets { get; } =
    [
        new(
            "local-dev-ports",
            "TCP",
            "127.0.0.1 Common Dev Ports",
            "Scan 80, 443, 3000, 5000, 5099, 5432, 8080",
            NetworkStudioMode.Probes,
            "127.0.0.1|80,443,3000,5000,5099,5432,8080"),
        new(
            "cidr-lan-24",
            "CIDR",
            "192.168.1.42/24",
            "Standard Class C RFC 1918 LAN subnet",
            NetworkStudioMode.SubnetCalc,
            "192.168.1.42/24"),
        new(
            "cidr-vpc-16",
            "CIDR",
            "10.0.0.0/16",
            "Cloud VPC / private network block (65,534 hosts)",
            NetworkStudioMode.SubnetCalc,
            "10.0.0.0/16"),
        new(
            "tls-example",
            "TLS",
            "example.com TLS",
            "Resolve DNS A/AAAA & inspect port 443 cert",
            NetworkStudioMode.TlsDns,
            "example.com:443"),
        new(
            "cidr-p2p-31",
            "RFC",
            "198.51.100.2/31",
            "RFC 3021 point-to-point link edge case",
            NetworkStudioMode.SubnetCalc,
            "198.51.100.2/31")
    ];

    public NetworkSidebarView(
        IExtensionContext context,
        LocalMockServerService mockServer,
        Action<NetworkStudioMode> onOpenMode,
        Action<int> onToggleServer,
        Action<NetworkQuickPreset> onPresetSelected,
        Action? onLoadedChanged = null)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _mockServer = mockServer ?? throw new ArgumentNullException(nameof(mockServer));
        _onOpenMode = onOpenMode;
        _onToggleServer = onToggleServer;
        _onPresetSelected = onPresetSelected;
        _onLoadedChanged = onLoadedChanged;

        var root = new Grid
        {
            Padding = new Thickness(10, 8, 10, 10),
            RowSpacing = 10
        };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _subtitleText = new TextBlock
        {
            Text = "Local HTTP Mock Server · TCP/Ping Probes · DNS & TLS · CIDR Calc",
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap
        };
        Grid.SetRow(_subtitleText, 0);
        root.Children.Add(_subtitleText);

        var body = new StackPanel { Spacing = 14 };

        // ==================== 1. LIVE MOCK SERVER CARD ====================
        var serverSection = new StackPanel { Spacing = 6 };
        TextBlock serverLabel = NetworkStudioTheme.MakeSectionLabel("Local Mock Server", this);
        _sectionHeaders.Add(serverLabel);
        serverSection.Children.Add(serverLabel);

        var cardStack = new StackPanel { Spacing = 8 };

        // Status & hit counter row
        var statusRow = new Grid { ColumnSpacing = 6 };
        statusRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        statusRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var statusLeft = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        _statusDot = new Ellipse
        {
            Width = 8,
            Height = 8,
            VerticalAlignment = VerticalAlignment.Center
        };
        _statusPillText = new TextBlock
        {
            Text = "OFF",
            FontSize = 11,
            FontWeight = FontWeights.SemiBold
        };
        _statusPillBorder = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(7, 2, 7, 2),
            BorderThickness = new Thickness(1),
            Child = _statusPillText
        };
        statusLeft.Children.Add(_statusDot);
        statusLeft.Children.Add(_statusPillBorder);
        Grid.SetColumn(statusLeft, 0);
        statusRow.Children.Add(statusLeft);

        _hitsPillText = new TextBlock
        {
            Text = "0 hits",
            FontSize = 11,
            FontFamily = NetworkStudioTheme.MonospaceFont
        };
        _hitsPillBorder = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(7, 2, 7, 2),
            BorderThickness = new Thickness(1),
            Child = _hitsPillText
        };
        Grid.SetColumn(_hitsPillBorder, 1);
        statusRow.Children.Add(_hitsPillBorder);
        cardStack.Children.Add(statusRow);

        // Port input + Start/Stop button row
        var controlsRow = new Grid { ColumnSpacing = 6 };
        controlsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(82) });
        controlsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        _portBox = new TextBox
        {
            PlaceholderText = "Port",
            Text = _mockServer.BoundPort.ToString(),
            FontFamily = NetworkStudioTheme.MonospaceFont,
            FontSize = 12,
            MinHeight = 30
        };
        ToolTipService.SetToolTip(_portBox, "Loopback port on 127.0.0.1 (default 5099)");
        Grid.SetColumn(_portBox, 0);
        controlsRow.Children.Add(_portBox);

        _toggleServerIcon = NetworkStudioTheme.MakeIcon("\uE768", 12.5);
        _toggleServerLabel = new TextBlock
        {
            Text = "Start",
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center
        };
        var toggleContent = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        toggleContent.Children.Add(_toggleServerIcon);
        toggleContent.Children.Add(_toggleServerLabel);

        _toggleServerBtn = new Button
        {
            Content = toggleContent,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(10, 5, 10, 5)
        };
        _toggleServerBtn.Click += (_, _) =>
        {
            int port = int.TryParse(_portBox.Text?.Trim(), out int parsed) && parsed is >= 0 and <= 65535
                ? parsed
                : LocalMockServerService.DefaultPort;
            _onToggleServer(port);
        };
        Grid.SetColumn(_toggleServerBtn, 1);
        controlsRow.Children.Add(_toggleServerBtn);
        cardStack.Children.Add(controlsRow);

        // Base URL + Copy button row
        var urlRow = new Grid { ColumnSpacing = 4 };
        urlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        urlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _urlText = new TextBlock
        {
            Text = _mockServer.BaseUrl,
            FontFamily = NetworkStudioTheme.MonospaceFont,
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        _urlBoxBorder = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(7, 4, 7, 4),
            BorderThickness = new Thickness(1),
            Child = _urlText
        };
        Grid.SetColumn(_urlBoxBorder, 0);
        urlRow.Children.Add(_urlBoxBorder);

        _copyUrlBtn = NetworkStudioTheme.MakeCompactIconButton("\uE8C8", "Copy Base URL to Clipboard");
        _copyUrlBtn.Click += (_, _) =>
        {
            string url = _mockServer.BaseUrl;
            _context.Workbench.CopyToClipboard(url);
            _context.Workbench.ShowNotification("Copied Base URL", url, NotificationLevel.Success);
        };
        Grid.SetColumn(_copyUrlBtn, 1);
        urlRow.Children.Add(_copyUrlBtn);
        cardStack.Children.Add(urlRow);

        _serverCardBorder = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 9, 10, 9),
            Child = cardStack
        };
        serverSection.Children.Add(_serverCardBorder);
        body.Children.Add(serverSection);

        // ==================== 2. MODE LAUNCHERS ====================
        var modesSection = new StackPanel { Spacing = 6 };
        TextBlock modesLabel = NetworkStudioTheme.MakeSectionLabel("Tools", this);
        _sectionHeaders.Add(modesLabel);
        modesSection.Children.Add(modesLabel);

        Button btnMock = MakeFullWidthAction("\uE968", "HTTP Mock Server", accent: true, "Manage mock routes and inspect live incoming requests");
        btnMock.Click += (_, _) => _onOpenMode(NetworkStudioMode.MockServer);
        modesSection.Children.Add(btnMock);

        Button btnProbes = MakeFullWidthAction("\uE9D9", "Port & Ping Probes", accent: false, "Scan TCP ports concurrently and measure ICMP ping latency");
        btnProbes.Click += (_, _) => _onOpenMode(NetworkStudioMode.Probes);
        modesSection.Children.Add(btnProbes);

        Button btnTls = MakeFullWidthAction("\uE72E", "DNS & TLS Inspector", accent: false, "Resolve A/AAAA/Aliases and inspect live X.509 TLS certificates");
        btnTls.Click += (_, _) => _onOpenMode(NetworkStudioMode.TlsDns);
        modesSection.Children.Add(btnTls);

        Button btnCidr = MakeFullWidthAction("\uE8EF", "CIDR Subnet Calc", accent: false, "Instant IPv4/CIDR subnet math with visual binary bit-grid");
        btnCidr.Click += (_, _) => _onOpenMode(NetworkStudioMode.SubnetCalc);
        modesSection.Children.Add(btnCidr);

        body.Children.Add(modesSection);

        // ==================== 3. QUICK PRESETS ====================
        var presetsSection = new StackPanel { Spacing = 6 };
        TextBlock presetsLabel = NetworkStudioTheme.MakeSectionLabel("Quick Presets", this);
        _sectionHeaders.Add(presetsLabel);
        presetsSection.Children.Add(presetsLabel);

        _presetsPanel = new StackPanel { Spacing = 6 };
        presetsSection.Children.Add(_presetsPanel);
        body.Children.Add(presetsSection);

        var scroller = new ScrollViewer
        {
            Content = body,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(scroller, 1);
        root.Children.Add(scroller);

        Content = root;

        ActualThemeChanged += (_, _) => ApplyTheme();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;

        SubscribeServerEvents();
        ApplyTheme();
        RefreshServerState();
    }

    public bool IsViewLoaded => _isLoaded;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _isLoaded = true;
        SubscribeServerEvents();
        ApplyTheme();
        RefreshServerState();
        _onLoadedChanged?.Invoke();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _isLoaded = false;
        UnsubscribeServerEvents();
        _onLoadedChanged?.Invoke();
    }

    private void SubscribeServerEvents()
    {
        if (_subscribed)
        {
            return;
        }

        _mockServer.StateChanged += HandleServerStateChanged;
        _subscribed = true;
    }

    private void UnsubscribeServerEvents()
    {
        if (!_subscribed)
        {
            return;
        }

        _mockServer.StateChanged -= HandleServerStateChanged;
        _subscribed = false;
    }

    private void HandleServerStateChanged()
    {
        _context.Workbench.DispatchOnUIThread(RefreshServerState);
    }

    public void RefreshServerState()
    {
        bool running = _mockServer.IsRunning;
        long hits = _mockServer.TotalHits;
        int port = _mockServer.BoundPort;

        _statusPillText.Text = running ? "RUNNING" : "STOPPED";
        _statusPillText.Foreground = running
            ? NetworkStudioTheme.SuccessForeground(this)
            : NetworkStudioTheme.SecondaryText(this);
        _statusPillBorder.Background = running
            ? NetworkStudioTheme.SuccessBackground(this)
            : NetworkStudioTheme.SubtleSurface(this);
        _statusPillBorder.BorderBrush = running
            ? NetworkStudioTheme.SuccessForeground(this)
            : NetworkStudioTheme.CardBorder(this);

        _statusDot.Fill = running
            ? NetworkStudioTheme.SuccessForeground(this)
            : NetworkStudioTheme.SecondaryText(this);

        _hitsPillText.Text = hits == 1 ? "1 hit" : $"{hits} hits";
        _hitsPillText.Foreground = hits > 0
            ? NetworkStudioTheme.InfoForeground(this)
            : NetworkStudioTheme.SecondaryText(this);
        _hitsPillBorder.Background = hits > 0
            ? NetworkStudioTheme.InfoBackground(this)
            : NetworkStudioTheme.SubtleSurface(this);
        _hitsPillBorder.BorderBrush = NetworkStudioTheme.CardBorder(this);

        if (running)
        {
            _portBox.Text = port.ToString();
            _portBox.IsEnabled = false;
            _toggleServerIcon.Glyph = "\uE71A";
            _toggleServerLabel.Text = "Stop";
            _toggleServerBtn.Style = null;
        }
        else
        {
            _portBox.IsEnabled = true;
            _toggleServerIcon.Glyph = "\uE768";
            _toggleServerLabel.Text = "Start";
            if (NetworkStudioTheme.TryGetStyle("AccentButtonStyle") is { } accentStyle)
            {
                _toggleServerBtn.Style = accentStyle;
            }
        }

        _urlText.Text = running ? _mockServer.BaseUrl : $"http://127.0.0.1:{(_portBox.Text?.Trim() is { Length: > 0 } p ? p : port.ToString())}";
    }

    private void ApplyTheme()
    {
        _subtitleText.Foreground = NetworkStudioTheme.SecondaryText(this);
        foreach (TextBlock header in _sectionHeaders)
        {
            header.Foreground = NetworkStudioTheme.SecondaryText(this);
        }

        _serverCardBorder.Background = NetworkStudioTheme.CardBackground(this);
        _serverCardBorder.BorderBrush = NetworkStudioTheme.CardBorder(this);
        _urlBoxBorder.Background = NetworkStudioTheme.CodeSurface(this);
        _urlBoxBorder.BorderBrush = NetworkStudioTheme.CardBorder(this);
        _urlText.Foreground = NetworkStudioTheme.PrimaryText(this);

        RefreshServerState();
        RebuildPresets();
    }

    private void RebuildPresets()
    {
        _presetsPanel.Children.Clear();

        foreach (NetworkQuickPreset preset in QuickPresets)
        {
            (Brush badgeFg, Brush badgeBg) = preset.TargetMode switch
            {
                NetworkStudioMode.Probes => (NetworkStudioTheme.SuccessForeground(this), NetworkStudioTheme.SuccessBackground(this)),
                NetworkStudioMode.TlsDns => (NetworkStudioTheme.PurpleForeground(this), NetworkStudioTheme.PurpleBackground(this)),
                NetworkStudioMode.SubnetCalc => (NetworkStudioTheme.InfoForeground(this), NetworkStudioTheme.InfoBackground(this)),
                _ => (NetworkStudioTheme.TealForeground(this), NetworkStudioTheme.TealBackground(this))
            };

            var stack = new StackPanel { Spacing = 4 };
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            titleRow.Children.Add(NetworkStudioTheme.MakePillBadge(preset.Badge, this, badgeFg, badgeBg, monospace: true));
            titleRow.Children.Add(new TextBlock
            {
                Text = preset.Title,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = NetworkStudioTheme.PrimaryText(this),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            stack.Children.Add(titleRow);

            stack.Children.Add(new TextBlock
            {
                Text = preset.Subtitle,
                FontSize = 11,
                Foreground = NetworkStudioTheme.SecondaryText(this),
                TextWrapping = TextWrapping.Wrap
            });

            var card = new Border
            {
                Background = NetworkStudioTheme.CardBackground(this),
                BorderBrush = NetworkStudioTheme.CardBorder(this),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(9, 7, 9, 7),
                Child = stack
            };

            NetworkQuickPreset captured = preset;
            card.PointerEntered += (_, _) =>
            {
                card.Background = NetworkStudioTheme.SubtleSurface(this);
                card.BorderBrush = badgeFg;
            };
            card.PointerExited += (_, _) =>
            {
                card.Background = NetworkStudioTheme.CardBackground(this);
                card.BorderBrush = NetworkStudioTheme.CardBorder(this);
            };
            card.Tapped += (_, _) => _onPresetSelected(captured);

            _presetsPanel.Children.Add(card);
        }
    }

    private static Button MakeFullWidthAction(string glyph, string text, bool accent, string tooltip)
    {
        Button btn = NetworkStudioTheme.MakeIconTextButton(glyph, text, accent: accent, tooltip: tooltip);
        btn.HorizontalAlignment = HorizontalAlignment.Stretch;
        btn.HorizontalContentAlignment = HorizontalAlignment.Left;
        return btn;
    }
}
