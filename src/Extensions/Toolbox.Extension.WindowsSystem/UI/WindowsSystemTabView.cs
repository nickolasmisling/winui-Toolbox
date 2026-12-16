using System;
using System.Collections.Generic;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Toolbox.Contracts;
using Toolbox.Extension.WindowsSystem.Core;

namespace Toolbox.Extension.WindowsSystem.UI;

internal enum WindowsSystemMode
{
    Registry = 0,
    Devices = 1,
    Software = 2,
    DevTools = 3,
    Environment = 4
}

/// <summary>
/// Pure-C# WinUI 3 main workspace tab for Windows System Suite with 5 integrated modes:
/// 1. Registry Explorer
/// 2. Device Manager &amp; System Info
/// 3. Installed Software
/// 4. Installed Dev Tools
/// 5. Environment &amp; PATH
/// </summary>
internal sealed class WindowsSystemTabView : UserControl
{
    private readonly IExtensionContext _context;
    private readonly Action<string>? _onStatusChanged;

    private WindowsSystemMode _activeMode = WindowsSystemMode.Registry;
    private int _knownAppCount;
    private int _knownToolCount;

    private readonly Border _topBarBorder;
    private readonly TextBlock _titleText;
    private readonly StackPanel _headerBadgeHost;
    private readonly Dictionary<WindowsSystemMode, (Button Button, Border Indicator, UIElement Panel)> _modeTabs = new();

    private readonly RegistryExplorerPanel _registryPanel;
    private readonly DeviceManagerPanel _devicePanel;
    private readonly InstalledSoftwarePanel _softwarePanel;
    private readonly DevToolsPanel _devToolsPanel;
    private readonly EnvironmentPanel _envPanel;

    public WindowsSystemTabView(
        IExtensionContext context,
        RegistryExplorerService registryService,
        DeviceInventoryService deviceService,
        InstalledSoftwareService softwareService,
        InstalledToolsDiscoveryService toolsService,
        EnvironmentManagerService envService,
        Action<string>? onStatusChanged = null)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _onStatusChanged = onStatusChanged;

        var root = new Grid { Padding = new Thickness(12, 10, 12, 10), RowSpacing = 10 };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Top bar + mode tabs
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Mode content host

        // Top Bar
        var topBarGrid = new Grid { RowSpacing = 8 };
        topBarGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        topBarGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var titleRow = new Grid { ColumnSpacing = 10 };
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var leftTitle = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        leftTitle.Children.Add(WindowsSystemTheme.MakeIcon("\uE950", 18, WindowsSystemTheme.AccentText(this)));
        _titleText = new TextBlock
        {
            Text = "Windows System Suite",
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        leftTitle.Children.Add(_titleText);
        Grid.SetColumn(leftTitle, 0);
        titleRow.Children.Add(leftTitle);

        _headerBadgeHost = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(_headerBadgeHost, 1);
        titleRow.Children.Add(_headerBadgeHost);

        Grid.SetRow(titleRow, 0);
        topBarGrid.Children.Add(titleRow);

        var modeStrip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        Grid.SetRow(modeStrip, 1);
        topBarGrid.Children.Add(modeStrip);

        _topBarBorder = WindowsSystemTheme.MakeCard(this, topBarGrid, new Thickness(12, 9, 12, 6));
        Grid.SetRow(_topBarBorder, 0);
        root.Children.Add(_topBarBorder);

        // Mode Content Host
        var contentHost = new Grid();
        Grid.SetRow(contentHost, 1);
        root.Children.Add(contentHost);

        _registryPanel = new RegistryExplorerPanel(_context, registryService);
        _devicePanel = new DeviceManagerPanel(_context, deviceService, OpenRegistryKey);
        _softwarePanel = new InstalledSoftwarePanel(_context, softwareService, count =>
        {
            _knownAppCount = count;
            PublishStatusSummary();
        });
        _devToolsPanel = new DevToolsPanel(_context, toolsService, count =>
        {
            _knownToolCount = count;
            PublishStatusSummary();
        });
        _envPanel = new EnvironmentPanel(_context, envService);

        RegisterModeTab(modeStrip, contentHost, WindowsSystemMode.Registry, "\uE8F1", "Registry Explorer", _registryPanel);
        RegisterModeTab(modeStrip, contentHost, WindowsSystemMode.Devices, "\uE950", "Device Manager & System Info", _devicePanel);
        RegisterModeTab(modeStrip, contentHost, WindowsSystemMode.Software, "\uE71D", "Installed Software", _softwarePanel);
        RegisterModeTab(modeStrip, contentHost, WindowsSystemMode.DevTools, "\uEC7A", "Installed Dev Tools", _devToolsPanel);
        RegisterModeTab(modeStrip, contentHost, WindowsSystemMode.Environment, "\uE756", "Environment & PATH", _envPanel);

        Content = root;

        ActualThemeChanged += (_, _) => ApplyTheme();
        Loaded += (_, _) => ApplyTheme();

        // Explicit initial mode selection & theme
        SwitchMode(WindowsSystemMode.Registry);
        ApplyTheme();
    }

    private void RegisterModeTab(
        StackPanel strip,
        Grid contentHost,
        WindowsSystemMode mode,
        string glyph,
        string title,
        UIElement panel)
    {
        var tabStack = new StackPanel { Spacing = 3 };
        var labelRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        labelRow.Children.Add(WindowsSystemTheme.MakeIcon(glyph, 13));
        labelRow.Children.Add(new TextBlock { Text = title, FontSize = 12.5, FontWeight = FontWeights.SemiBold });
        tabStack.Children.Add(labelRow);

        var indicator = new Border
        {
            Height = 2.5,
            CornerRadius = new CornerRadius(1.5),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        tabStack.Children.Add(indicator);

        var btn = new Button
        {
            Content = tabStack,
            Padding = new Thickness(10, 5, 10, 4),
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Colors.Transparent)
        };
        btn.Click += (_, _) => SwitchMode(mode);

        strip.Children.Add(btn);
        panel.Visibility = Visibility.Collapsed;
        contentHost.Children.Add(panel);
        _modeTabs[mode] = (btn, indicator, panel);
    }

    public void SwitchMode(WindowsSystemMode mode)
    {
        _activeMode = mode;

        foreach (KeyValuePair<WindowsSystemMode, (Button Button, Border Indicator, UIElement Panel)> kvp in _modeTabs)
        {
            bool active = kvp.Key == mode;
            kvp.Value.Panel.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            kvp.Value.Indicator.Background = active
                ? WindowsSystemTheme.AccentBrush(this)
                : new SolidColorBrush(Colors.Transparent);
            kvp.Value.Button.Background = active
                ? WindowsSystemTheme.SubtleSurface(this)
                : new SolidColorBrush(Colors.Transparent);
        }

        UpdateHeaderBadges();
    }

    public void OpenRegistryKey(RegistryHiveKind hive, string subKeyPath)
    {
        SwitchMode(WindowsSystemMode.Registry);
        _registryPanel.Navigate(hive, subKeyPath);
    }

    public void OpenRegistryPath(string rawPath)
    {
        SwitchMode(WindowsSystemMode.Registry);
        _registryPanel.NavigateRawPath(rawPath);
    }

    private void UpdateHeaderBadges()
    {
        _headerBadgeHost.Children.Clear();
        _headerBadgeHost.Children.Add(WindowsSystemTheme.MakePillBadge(
            Environment.MachineName,
            this,
            WindowsSystemTheme.InfoForeground(this),
            WindowsSystemTheme.InfoBackground(this)));

        string modeLabel = _activeMode switch
        {
            WindowsSystemMode.Registry => "Registry",
            WindowsSystemMode.Devices => "Devices & Hardware",
            WindowsSystemMode.Software => "Software Catalog",
            WindowsSystemMode.DevTools => "Dev Tools",
            WindowsSystemMode.Environment => "Env & PATH",
            _ => "System"
        };
        _headerBadgeHost.Children.Add(WindowsSystemTheme.MakePillBadge(modeLabel, this));
    }

    private void PublishStatusSummary()
    {
        if (_onStatusChanged is null) return;

        string appsPart = _knownAppCount > 0 ? $"{_knownAppCount} apps" : "apps";
        string toolsPart = _knownToolCount > 0 ? $"{_knownToolCount} tools" : "tools";
        _onStatusChanged($"Win: {appsPart} · {toolsPart}");
    }

    private void ApplyTheme()
    {
        _titleText.Foreground = WindowsSystemTheme.PrimaryText(this);
        SwitchMode(_activeMode);
        _registryPanel.ApplyTheme();
        _devicePanel.ApplyTheme();
        _softwarePanel.ApplyTheme();
        _devToolsPanel.ApplyTheme();
        _envPanel.ApplyTheme();
    }
}
