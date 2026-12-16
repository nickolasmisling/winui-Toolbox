using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Toolbox.Contracts;
using Toolbox.Extension.TerminalRunner.Core;

namespace Toolbox.Extension.TerminalRunner.UI;

/// <summary>
/// Live Windows Processes &amp; Active Listening Ports Inspector built 100% in pure C# WinUI 3 (zero XAML/XBF).
/// Provides live system overview, searchable/sortable process table, searchable/sortable TCP/UDP ports table,
/// optional auto-refresh timer (cleanly disposed on unload/deactivation), and one-click Copy Row actions.
/// </summary>
internal sealed class SystemInspectorTabView : UserControl
{
    private const int DefaultRenderCap = 150;

    private enum InspectorLayoutMode
    {
        Both,
        ProcessesOnly,
        PortsOnly
    }

    private readonly IExtensionContext _context;
    private readonly SystemMetricsService _metrics;
    private readonly Action<SystemSnapshot>? _onSnapshotRefreshed;
    private readonly Action? _onOpenNewTerminal;

    private IReadOnlyList<ProcessEntry> _allProcesses = Array.Empty<ProcessEntry>();
    private IReadOnlyList<PortListeningEntry> _allPorts = Array.Empty<PortListeningEntry>();
    private SystemSnapshot? _lastSnapshot;

    private ProcessSortColumn _processSortBy = ProcessSortColumn.Memory;
    private bool _processSortDesc = true;
    private PortSortColumn _portSortBy = PortSortColumn.Port;
    private bool _portSortDesc = false;
    private InspectorLayoutMode _layoutMode = InspectorLayoutMode.Both;
    private bool _showAllProcesses;
    private bool _showAllPorts;

    private DispatcherTimer? _autoRefreshTimer;
    private DispatcherTimer? _procSearchDebounceTimer;
    private DispatcherTimer? _portSearchDebounceTimer;
    private bool _isRefreshing;
    private bool _disposed;

    // Theme-sensitive containers
    private readonly Grid _rootGrid;
    private readonly Border _overviewHeaderBorder;
    private readonly Border _processesCard;
    private readonly Border _portsCard;
    private readonly Border _processesHeaderRow;
    private readonly Border _portsHeaderRow;
    private readonly Border _osBadge;
    private readonly Border _cpuBadge;
    private readonly Border _uptimeBadge;
    private readonly Border _procCountBadge;
    private readonly Border _portCountBadge;
    private readonly Grid _tablesGrid;
    private readonly RowDefinition _processesRowDef;
    private readonly RowDefinition _portsRowDef;

    // Header summary controls
    private readonly TextBlock _machineNameText;
    private readonly TextBlock _osBadgeText;
    private readonly TextBlock _cpuBadgeText;
    private readonly TextBlock _uptimeBadgeText;
    private readonly ProgressBar _ramProgressBar;
    private readonly TextBlock _ramSummaryText;
    private readonly TextBlock _lastUpdatedText;
    private readonly ToggleButton _autoRefreshToggle;
    private readonly Button _refreshButton;

    // Mode buttons
    private readonly ToggleButton _modeBothBtn;
    private readonly ToggleButton _modeProcBtn;
    private readonly ToggleButton _modePortsBtn;

    // Processes controls
    private readonly TextBlock _procSectionLabel;
    private readonly TextBlock _procCountText;
    private readonly TextBox _procSearchBox;
    private readonly Button _procSortNameBtn;
    private readonly Button _procSortPidBtn;
    private readonly Button _procSortMemBtn;
    private readonly Button _procSortThreadsBtn;
    private readonly TextBlock _procStartHeaderLabel;
    private readonly ListView _processesListView;
    private readonly Border _procFooterBanner;
    private readonly TextBlock _procFooterText;

    // Ports controls
    private readonly TextBlock _portSectionLabel;
    private readonly TextBlock _portCountText;
    private readonly ComboBox _portProtocolCombo;
    private readonly TextBox _portSearchBox;
    private readonly Button _portSortProtoBtn;
    private readonly Button _portSortAddrBtn;
    private readonly Button _portSortPortBtn;
    private readonly Button _portSortStateBtn;
    private readonly ListView _portsListView;
    private readonly Border _portFooterBanner;
    private readonly TextBlock _portFooterText;

    public SystemInspectorTabView(
        IExtensionContext context,
        SystemMetricsService metrics,
        Action<SystemSnapshot>? onSnapshotRefreshed = null,
        Action? onOpenNewTerminal = null)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _metrics = metrics ?? throw new ArgumentNullException(nameof(metrics));
        _onSnapshotRefreshed = onSnapshotRefreshed;
        _onOpenNewTerminal = onOpenNewTerminal;

        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;

        _rootGrid = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        _rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Overview banner
        _rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Mode switcher bar
        _rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Tables

        // --- Row 0: Host Overview Header Banner ---
        var headerGrid = new Grid { ColumnSpacing = 12 };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var headerLeft = new StackPanel { Spacing = 6 };
        var titleRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };
        titleRow.Children.Add(TerminalThemeHelper.MakeIcon("\uE9D9", 16));
        _machineNameText = new TextBlock
        {
            Text = Environment.MachineName,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        titleRow.Children.Add(_machineNameText);

        _osBadge = TerminalThemeHelper.MakePillBadge("Windows", this, out _osBadgeText);
        titleRow.Children.Add(_osBadge);

        _cpuBadge = TerminalThemeHelper.MakePillBadge($"{Environment.ProcessorCount} cores", this, out _cpuBadgeText);
        titleRow.Children.Add(_cpuBadge);

        _uptimeBadge = TerminalThemeHelper.MakePillBadge("Uptime --", this, out _uptimeBadgeText);
        titleRow.Children.Add(_uptimeBadge);
        headerLeft.Children.Add(titleRow);

        var ramRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center
        };
        _ramProgressBar = new ProgressBar
        {
            Minimum = 0,
            Maximum = 100,
            Value = 0,
            Width = 190,
            Height = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        ramRow.Children.Add(_ramProgressBar);

        _ramSummaryText = new TextBlock
        {
            Text = "Collecting system metrics...",
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        };
        ramRow.Children.Add(_ramSummaryText);
        headerLeft.Children.Add(ramRow);

        Grid.SetColumn(headerLeft, 0);
        headerGrid.Children.Add(headerLeft);

        var headerRight = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        _refreshButton = TerminalThemeHelper.MakeIconTextButton("\uE72C", "Refresh", accent: true, tooltip: "Refresh processes, ports, and memory stats");
        _refreshButton.Click += async (_, _) => await RefreshAsync();
        headerRight.Children.Add(_refreshButton);

        _autoRefreshToggle = new ToggleButton
        {
            Content = "Auto (5s)",
            FontSize = 12,
            Padding = new Thickness(9, 5, 9, 5)
        };
        ToolTipService.SetToolTip(_autoRefreshToggle, "Automatically refresh metrics every 5 seconds");
        _autoRefreshToggle.Checked += (_, _) => StartAutoRefreshTimer();
        _autoRefreshToggle.Unchecked += (_, _) => StopAutoRefreshTimer();
        headerRight.Children.Add(_autoRefreshToggle);

        if (_onOpenNewTerminal is not null)
        {
            Button termBtn = TerminalThemeHelper.MakeIconTextButton("\uE756", "Terminal", tooltip: "Open a new Terminal tab");
            termBtn.Click += (_, _) => _onOpenNewTerminal();
            headerRight.Children.Add(termBtn);
        }

        Grid.SetColumn(headerRight, 1);
        headerGrid.Children.Add(headerRight);

        _overviewHeaderBorder = new Border
        {
            Padding = new Thickness(12, 10, 12, 10),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = headerGrid
        };
        Grid.SetRow(_overviewHeaderBorder, 0);
        _rootGrid.Children.Add(_overviewHeaderBorder);

        // --- Row 1: View Mode Switcher ---
        var modeBar = new Grid
        {
            Margin = new Thickness(12, 6, 12, 6),
            ColumnSpacing = 8
        };
        modeBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        modeBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var modeButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6
        };
        _modeBothBtn = MakeModeToggle("Processes & Ports", isChecked: true);
        _modeProcBtn = MakeModeToggle("Processes Only", isChecked: false);
        _modePortsBtn = MakeModeToggle("Listening Ports Only", isChecked: false);

        _modeBothBtn.Click += (_, _) => SetLayoutMode(InspectorLayoutMode.Both);
        _modeProcBtn.Click += (_, _) => SetLayoutMode(InspectorLayoutMode.ProcessesOnly);
        _modePortsBtn.Click += (_, _) => SetLayoutMode(InspectorLayoutMode.PortsOnly);

        modeButtons.Children.Add(_modeBothBtn);
        modeButtons.Children.Add(_modeProcBtn);
        modeButtons.Children.Add(_modePortsBtn);
        Grid.SetColumn(modeButtons, 0);
        modeBar.Children.Add(modeButtons);

        _lastUpdatedText = new TextBlock
        {
            Text = "Updated --:--:--",
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(_lastUpdatedText, 1);
        modeBar.Children.Add(_lastUpdatedText);

        Grid.SetRow(modeBar, 1);
        _rootGrid.Children.Add(modeBar);

        // --- Row 2: Processes & Ports Tables ---
        _tablesGrid = new Grid
        {
            Margin = new Thickness(12, 0, 12, 10),
            RowSpacing = 10,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        _processesRowDef = new RowDefinition { Height = new GridLength(55, GridUnitType.Star) };
        _portsRowDef = new RowDefinition { Height = new GridLength(45, GridUnitType.Star) };
        _tablesGrid.RowDefinitions.Add(_processesRowDef);
        _tablesGrid.RowDefinitions.Add(_portsRowDef);

        // === Processes Card ===
        var procCardGrid = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        procCardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        procCardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        procCardGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        procCardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var procToolbar = new Grid
        {
            Padding = new Thickness(10, 8, 10, 8),
            ColumnSpacing = 8
        };
        procToolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        procToolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        procToolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        procToolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        procToolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _procSectionLabel = TerminalThemeHelper.MakeSectionLabel("Running Processes", this);
        Grid.SetColumn(_procSectionLabel, 0);
        procToolbar.Children.Add(_procSectionLabel);

        _procCountBadge = TerminalThemeHelper.MakePillBadge("0", this, out _procCountText);
        Grid.SetColumn(_procCountBadge, 1);
        procToolbar.Children.Add(_procCountBadge);

        _procSearchBox = new TextBox
        {
            PlaceholderText = "Search process name or PID...",
            Width = 230,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        _procSearchBox.TextChanged += (_, _) => ScheduleProcessSearchRender();
        Grid.SetColumn(_procSearchBox, 3);
        procToolbar.Children.Add(_procSearchBox);

        Button copySelectedProcBtn = TerminalThemeHelper.MakeIconTextButton("\uE8C8", "Copy Row", tooltip: "Copy selected process details");
        copySelectedProcBtn.Click += (_, _) => CopySelectedProcessRow();
        Grid.SetColumn(copySelectedProcBtn, 4);
        procToolbar.Children.Add(copySelectedProcBtn);

        Grid.SetRow(procToolbar, 0);
        procCardGrid.Children.Add(procToolbar);

        // Processes Sortable Column Header
        var procColGrid = CreateProcessColumnGrid();
        procColGrid.Padding = new Thickness(12, 4, 12, 4);

        _procSortNameBtn = MakeColumnSortButton("Process Name", HorizontalAlignment.Left);
        _procSortNameBtn.Click += (_, _) => ToggleProcessSort(ProcessSortColumn.Name);
        Grid.SetColumn(_procSortNameBtn, 0);
        procColGrid.Children.Add(_procSortNameBtn);

        _procSortPidBtn = MakeColumnSortButton("PID", HorizontalAlignment.Right);
        _procSortPidBtn.Click += (_, _) => ToggleProcessSort(ProcessSortColumn.Pid);
        Grid.SetColumn(_procSortPidBtn, 1);
        procColGrid.Children.Add(_procSortPidBtn);

        _procSortMemBtn = MakeColumnSortButton("Memory", HorizontalAlignment.Right);
        _procSortMemBtn.Click += (_, _) => ToggleProcessSort(ProcessSortColumn.Memory);
        Grid.SetColumn(_procSortMemBtn, 2);
        procColGrid.Children.Add(_procSortMemBtn);

        _procSortThreadsBtn = MakeColumnSortButton("Threads", HorizontalAlignment.Right);
        _procSortThreadsBtn.Click += (_, _) => ToggleProcessSort(ProcessSortColumn.Threads);
        Grid.SetColumn(_procSortThreadsBtn, 3);
        procColGrid.Children.Add(_procSortThreadsBtn);

        _procStartHeaderLabel = new TextBlock
        {
            Text = "Started",
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        Grid.SetColumn(_procStartHeaderLabel, 4);
        procColGrid.Children.Add(_procStartHeaderLabel);

        _processesHeaderRow = new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 1),
            Child = procColGrid
        };
        Grid.SetRow(_processesHeaderRow, 1);
        procCardGrid.Children.Add(_processesHeaderRow);

        _processesListView = new ListView
        {
            SelectionMode = ListViewSelectionMode.Single,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Padding = new Thickness(0, 2, 0, 2)
        };
        Grid.SetRow(_processesListView, 2);
        procCardGrid.Children.Add(_processesListView);

        _procFooterBanner = BuildCapFooterBanner(out _procFooterText, () =>
        {
            _showAllProcesses = true;
            RenderProcessesList();
        });
        Grid.SetRow(_procFooterBanner, 3);
        procCardGrid.Children.Add(_procFooterBanner);

        _processesCard = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Child = procCardGrid
        };
        Grid.SetRow(_processesCard, 0);
        _tablesGrid.Children.Add(_processesCard);

        // === Listening Ports Card ===
        var portCardGrid = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        portCardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        portCardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        portCardGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        portCardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var portToolbar = new Grid
        {
            Padding = new Thickness(10, 8, 10, 8),
            ColumnSpacing = 8
        };
        portToolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        portToolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        portToolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        portToolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        portToolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        portToolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _portSectionLabel = TerminalThemeHelper.MakeSectionLabel("Active Listening Ports", this);
        Grid.SetColumn(_portSectionLabel, 0);
        portToolbar.Children.Add(_portSectionLabel);

        _portCountBadge = TerminalThemeHelper.MakePillBadge("0", this, out _portCountText);
        Grid.SetColumn(_portCountBadge, 1);
        portToolbar.Children.Add(_portCountBadge);

        _portProtocolCombo = new ComboBox
        {
            Width = 90,
            VerticalAlignment = VerticalAlignment.Center
        };
        _portProtocolCombo.Items.Add("All");
        _portProtocolCombo.Items.Add("TCP");
        _portProtocolCombo.Items.Add("UDP");
        _portProtocolCombo.SelectedIndex = 0;
        _portProtocolCombo.SelectionChanged += (_, _) => RenderPortsList();
        Grid.SetColumn(_portProtocolCombo, 3);
        portToolbar.Children.Add(_portProtocolCombo);

        _portSearchBox = new TextBox
        {
            PlaceholderText = "Filter port, address, state...",
            Width = 210,
            VerticalAlignment = VerticalAlignment.Center
        };
        _portSearchBox.TextChanged += (_, _) => SchedulePortSearchRender();
        Grid.SetColumn(_portSearchBox, 4);
        portToolbar.Children.Add(_portSearchBox);

        Button copySelectedPortBtn = TerminalThemeHelper.MakeIconTextButton("\uE8C8", "Copy Row", tooltip: "Copy selected listening port details");
        copySelectedPortBtn.Click += (_, _) => CopySelectedPortRow();
        Grid.SetColumn(copySelectedPortBtn, 5);
        portToolbar.Children.Add(copySelectedPortBtn);

        Grid.SetRow(portToolbar, 0);
        portCardGrid.Children.Add(portToolbar);

        // Ports Sortable Column Header
        var portColGrid = CreatePortColumnGrid();
        portColGrid.Padding = new Thickness(12, 4, 12, 4);

        _portSortProtoBtn = MakeColumnSortButton("Protocol", HorizontalAlignment.Left);
        _portSortProtoBtn.Click += (_, _) => TogglePortSort(PortSortColumn.Protocol);
        Grid.SetColumn(_portSortProtoBtn, 0);
        portColGrid.Children.Add(_portSortProtoBtn);

        _portSortAddrBtn = MakeColumnSortButton("Local Address", HorizontalAlignment.Left);
        _portSortAddrBtn.Click += (_, _) => TogglePortSort(PortSortColumn.LocalAddress);
        Grid.SetColumn(_portSortAddrBtn, 1);
        portColGrid.Children.Add(_portSortAddrBtn);

        _portSortPortBtn = MakeColumnSortButton("Port", HorizontalAlignment.Right);
        _portSortPortBtn.Click += (_, _) => TogglePortSort(PortSortColumn.Port);
        Grid.SetColumn(_portSortPortBtn, 2);
        portColGrid.Children.Add(_portSortPortBtn);

        _portSortStateBtn = MakeColumnSortButton("State", HorizontalAlignment.Left);
        _portSortStateBtn.Click += (_, _) => TogglePortSort(PortSortColumn.State);
        Grid.SetColumn(_portSortStateBtn, 3);
        portColGrid.Children.Add(_portSortStateBtn);

        _portsHeaderRow = new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 1),
            Child = portColGrid
        };
        Grid.SetRow(_portsHeaderRow, 1);
        portCardGrid.Children.Add(_portsHeaderRow);

        _portsListView = new ListView
        {
            SelectionMode = ListViewSelectionMode.Single,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Padding = new Thickness(0, 2, 0, 2)
        };
        Grid.SetRow(_portsListView, 2);
        portCardGrid.Children.Add(_portsListView);

        _portFooterBanner = BuildCapFooterBanner(out _portFooterText, () =>
        {
            _showAllPorts = true;
            RenderPortsList();
        });
        Grid.SetRow(_portFooterBanner, 3);
        portCardGrid.Children.Add(_portFooterBanner);

        _portsCard = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Child = portCardGrid
        };
        Grid.SetRow(_portsCard, 1);
        _tablesGrid.Children.Add(_portsCard);

        Grid.SetRow(_tablesGrid, 2);
        _rootGrid.Children.Add(_tablesGrid);

        Content = _rootGrid;

        ActualThemeChanged += (_, _) => ApplyTheme();
        Loaded += async (_, _) =>
        {
            ApplyTheme();
            UpdateSortHeaderLabels();
            await RefreshAsync();
        };
        Unloaded += (_, _) => StopAutoRefreshTimer();

        ApplyTheme();
        UpdateSortHeaderLabels();
    }

    public async Task RefreshAsync()
    {
        if (_disposed || _isRefreshing)
        {
            return;
        }

        _isRefreshing = true;
        _refreshButton.IsEnabled = false;

        try
        {
            (SystemSnapshot snapshot, IReadOnlyList<ProcessEntry> processes, IReadOnlyList<PortListeningEntry> ports) =
                await Task.Run(() => (
                    _metrics.GetSystemSnapshot(),
                    _metrics.GetRunningProcesses(),
                    _metrics.GetListeningPorts()));

            if (_disposed)
            {
                return;
            }

            _lastSnapshot = snapshot;
            _allProcesses = processes;
            _allPorts = ports;

            ApplySnapshotHeader(snapshot, ports.Count);
            RenderProcessesList();
            RenderPortsList();

            _lastUpdatedText.Text = $"Updated {DateTime.Now:HH:mm:ss}";
            _onSnapshotRefreshed?.Invoke(snapshot);
        }
        catch (Exception ex)
        {
            _context.Logger.Error("TerminalRunner", "Failed to refresh system inspector.", ex);
            _context.Workbench.ShowNotification("Refresh Failed", ex.Message, NotificationLevel.Error);
        }
        finally
        {
            _isRefreshing = false;
            if (!_disposed)
            {
                _refreshButton.IsEnabled = true;
            }
        }
    }

    public void DisposeTimers()
    {
        _disposed = true;
        if (DispatcherQueue is { HasThreadAccess: false } dq)
        {
            dq.TryEnqueue(StopAutoRefreshTimer);
            return;
        }

        StopAutoRefreshTimer();
    }

    private void StartAutoRefreshTimer()
    {
        if (_disposed)
        {
            return;
        }

        StopAutoRefreshTimer();
        _autoRefreshTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(5)
        };
        _autoRefreshTimer.Tick += async (_, _) => await RefreshAsync();
        _autoRefreshTimer.Start();
    }

    private void StopAutoRefreshTimer()
    {
        if (_autoRefreshTimer is not null)
        {
            _autoRefreshTimer.Stop();
            _autoRefreshTimer = null;
        }

        if (_procSearchDebounceTimer is not null)
        {
            _procSearchDebounceTimer.Stop();
            _procSearchDebounceTimer = null;
        }

        if (_portSearchDebounceTimer is not null)
        {
            _portSearchDebounceTimer.Stop();
            _portSearchDebounceTimer = null;
        }
    }

    private void ScheduleProcessSearchRender()
    {
        if (_disposed)
        {
            return;
        }

        _showAllProcesses = false;
        _procSearchDebounceTimer ??= CreateDebounceTimer(RenderProcessesList);
        _procSearchDebounceTimer.Stop();
        _procSearchDebounceTimer.Start();
    }

    private void SchedulePortSearchRender()
    {
        if (_disposed)
        {
            return;
        }

        _showAllPorts = false;
        _portSearchDebounceTimer ??= CreateDebounceTimer(RenderPortsList);
        _portSearchDebounceTimer.Stop();
        _portSearchDebounceTimer.Start();
    }

    private DispatcherTimer CreateDebounceTimer(Action callback)
    {
        var timer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(120)
        };
        timer.Tick += (s, _) =>
        {
            if (s is DispatcherTimer dt)
            {
                dt.Stop();
            }

            if (!_disposed)
            {
                callback();
            }
        };
        return timer;
    }

    private Border BuildCapFooterBanner(out TextBlock label, Action onShowAll)
    {
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        label = new TextBlock
        {
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Grid.SetColumn(label, 0);
        grid.Children.Add(label);

        var showAllBtn = new Button
        {
            Content = "Show All",
            FontSize = 11.5,
            Padding = new Thickness(8, 2, 8, 2),
            MinHeight = 22
        };
        showAllBtn.Click += (_, _) => onShowAll();
        Grid.SetColumn(showAllBtn, 1);
        grid.Children.Add(showAllBtn);

        return new Border
        {
            Padding = new Thickness(10, 5, 10, 5),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Visibility = Visibility.Collapsed,
            Child = grid
        };
    }

    private void ApplySnapshotHeader(SystemSnapshot snapshot, int portCount)
    {
        _machineNameText.Text = snapshot.MachineName;
        _osBadgeText.Text = ShortenOsDescription(snapshot.OsDescription);
        _cpuBadgeText.Text = $"{snapshot.ProcessorCount} logical cores";
        _uptimeBadgeText.Text = $"Uptime {SystemMetricsService.FormatUptime(snapshot.Uptime)}";

        _ramProgressBar.Value = snapshot.MemoryUsagePercent;
        _ramProgressBar.Foreground = TerminalThemeHelper.MemoryUsageBrush(this, snapshot.MemoryUsagePercent);
        _ramSummaryText.Text =
            $"RAM {SystemMetricsService.FormatMemoryMb(snapshot.UsedMemoryMb)} / {SystemMetricsService.FormatMemoryMb(snapshot.TotalMemoryMb)} ({snapshot.MemoryUsagePercent:F0}%)  ·  {snapshot.ProcessCount} processes  ·  {portCount} listening ports";
    }

    private void RenderProcessesList()
    {
        IReadOnlyList<ProcessEntry> filtered = SystemMetricsService.FilterAndSortProcesses(
            _allProcesses,
            _procSearchBox.Text,
            _processSortBy,
            _processSortDesc);

        _procCountText.Text = filtered.Count == _allProcesses.Count
            ? $"{_allProcesses.Count}"
            : $"{filtered.Count} / {_allProcesses.Count}";

        bool capped = !_showAllProcesses && filtered.Count > DefaultRenderCap;
        IEnumerable<ProcessEntry> visible = capped ? filtered.Take(DefaultRenderCap) : filtered;
        if (capped)
        {
            _procFooterText.Text = $"Showing top {DefaultRenderCap} of {filtered.Count:N0} matching processes — search above to narrow.";
            _procFooterBanner.Visibility = Visibility.Visible;
        }
        else
        {
            _procFooterBanner.Visibility = Visibility.Collapsed;
        }

        _processesListView.Items.Clear();

        Brush primary = TerminalThemeHelper.PrimaryText(this);
        Brush secondary = TerminalThemeHelper.SecondaryText(this);
        Brush warning = TerminalThemeHelper.WarningBrush(this);

        foreach (ProcessEntry entry in visible)
        {
            ProcessEntry captured = entry;
            var row = CreateProcessColumnGrid();
            row.Padding = new Thickness(4, 2, 4, 2);
            row.Tag = captured;

            var nameBlock = new TextBlock
            {
                Text = captured.Name,
                FontSize = 12.5,
                Foreground = primary,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTipService.SetToolTip(nameBlock, $"{captured.Name} (PID {captured.Pid})");
            Grid.SetColumn(nameBlock, 0);
            row.Children.Add(nameBlock);

            var pidBlock = new TextBlock
            {
                Text = captured.Pid.ToString(),
                FontFamily = TerminalThemeHelper.MonospaceFont,
                FontSize = 12,
                Foreground = secondary,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(pidBlock, 1);
            row.Children.Add(pidBlock);

            var memBlock = new TextBlock
            {
                Text = $"{captured.MemoryMb:F1} MB",
                FontFamily = TerminalThemeHelper.MonospaceFont,
                FontSize = 12,
                Foreground = captured.MemoryMb >= 500 ? warning : primary,
                FontWeight = captured.MemoryMb >= 500 ? FontWeights.SemiBold : FontWeights.Normal,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(memBlock, 2);
            row.Children.Add(memBlock);

            var threadsBlock = new TextBlock
            {
                Text = captured.ThreadCount > 0 ? captured.ThreadCount.ToString() : "—",
                FontFamily = TerminalThemeHelper.MonospaceFont,
                FontSize = 12,
                Foreground = secondary,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(threadsBlock, 3);
            row.Children.Add(threadsBlock);

            var startBlock = new TextBlock
            {
                Text = captured.StartTime.HasValue ? captured.StartTime.Value.ToString("HH:mm:ss") : "Protected",
                FontFamily = TerminalThemeHelper.MonospaceFont,
                FontSize = 11.5,
                Foreground = secondary,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(startBlock, 4);
            row.Children.Add(startBlock);

            var copyBtn = new Button
            {
                Content = TerminalThemeHelper.MakeIcon("\uE8C8", 12),
                Padding = new Thickness(5, 3, 5, 3),
                MinWidth = 26,
                MinHeight = 24,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTipService.SetToolTip(copyBtn, "Copy process row");
            copyBtn.Click += (_, _) => CopyProcessRow(captured);
            Grid.SetColumn(copyBtn, 5);
            row.Children.Add(copyBtn);

            _processesListView.Items.Add(new ListViewItem
            {
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(8, 1, 8, 1),
                MinHeight = 28,
                Tag = captured,
                Content = row
            });
        }
    }

    private void RenderPortsList()
    {
        string? protocolFilter = _portProtocolCombo.SelectedItem as string;
        IReadOnlyList<PortListeningEntry> filtered = SystemMetricsService.FilterAndSortPorts(
            _allPorts,
            _portSearchBox.Text,
            protocolFilter,
            _portSortBy,
            _portSortDesc);

        _portCountText.Text = filtered.Count == _allPorts.Count
            ? $"{_allPorts.Count}"
            : $"{filtered.Count} / {_allPorts.Count}";

        bool capped = !_showAllPorts && filtered.Count > DefaultRenderCap;
        IEnumerable<PortListeningEntry> visible = capped ? filtered.Take(DefaultRenderCap) : filtered;
        if (capped)
        {
            _portFooterText.Text = $"Showing top {DefaultRenderCap} of {filtered.Count:N0} listening ports — filter above to narrow.";
            _portFooterBanner.Visibility = Visibility.Visible;
        }
        else
        {
            _portFooterBanner.Visibility = Visibility.Collapsed;
        }

        _portsListView.Items.Clear();

        Brush primary = TerminalThemeHelper.PrimaryText(this);
        Brush secondary = TerminalThemeHelper.SecondaryText(this);
        Brush accent = TerminalThemeHelper.AccentText(this);
        Brush success = TerminalThemeHelper.SuccessBrush(this);

        foreach (PortListeningEntry entry in visible)
        {
            PortListeningEntry captured = entry;
            var row = CreatePortColumnGrid();
            row.Padding = new Thickness(4, 2, 4, 2);
            row.Tag = captured;

            bool isTcp = captured.Protocol.Equals("TCP", StringComparison.OrdinalIgnoreCase);
            Border protoBadge = TerminalThemeHelper.MakePillBadge(
                captured.Protocol,
                this,
                out _,
                isTcp ? accent : TerminalThemeHelper.WarningBrush(this));
            protoBadge.HorizontalAlignment = HorizontalAlignment.Left;
            Grid.SetColumn(protoBadge, 0);
            row.Children.Add(protoBadge);

            var addrBlock = new TextBlock
            {
                Text = captured.LocalAddress,
                FontFamily = TerminalThemeHelper.MonospaceFont,
                FontSize = 12,
                Foreground = primary,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(addrBlock, 1);
            row.Children.Add(addrBlock);

            var portBlock = new TextBlock
            {
                Text = captured.Port.ToString(),
                FontFamily = TerminalThemeHelper.MonospaceFont,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = primary,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(portBlock, 2);
            row.Children.Add(portBlock);

            var stateBlock = new TextBlock
            {
                Text = captured.State,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = isTcp ? success : secondary,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(stateBlock, 3);
            row.Children.Add(stateBlock);

            var copyBtn = new Button
            {
                Content = TerminalThemeHelper.MakeIcon("\uE8C8", 12),
                Padding = new Thickness(5, 3, 5, 3),
                MinWidth = 26,
                MinHeight = 24,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTipService.SetToolTip(copyBtn, "Copy port row");
            copyBtn.Click += (_, _) => CopyPortRow(captured);
            Grid.SetColumn(copyBtn, 4);
            row.Children.Add(copyBtn);

            _portsListView.Items.Add(new ListViewItem
            {
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(8, 1, 8, 1),
                MinHeight = 28,
                Tag = captured,
                Content = row
            });
        }
    }

    private void ToggleProcessSort(ProcessSortColumn column)
    {
        if (_processSortBy == column)
        {
            _processSortDesc = !_processSortDesc;
        }
        else
        {
            _processSortBy = column;
            _processSortDesc = column is ProcessSortColumn.Memory or ProcessSortColumn.Threads;
        }

        UpdateSortHeaderLabels();
        RenderProcessesList();
    }

    private void TogglePortSort(PortSortColumn column)
    {
        if (_portSortBy == column)
        {
            _portSortDesc = !_portSortDesc;
        }
        else
        {
            _portSortBy = column;
            _portSortDesc = false;
        }

        UpdateSortHeaderLabels();
        RenderPortsList();
    }

    private void UpdateSortHeaderLabels()
    {
        string arrow(bool desc) => desc ? " ▼" : " ▲";

        _procSortNameBtn.Content = "Process Name" + (_processSortBy == ProcessSortColumn.Name ? arrow(_processSortDesc) : "");
        _procSortPidBtn.Content = "PID" + (_processSortBy == ProcessSortColumn.Pid ? arrow(_processSortDesc) : "");
        _procSortMemBtn.Content = "Memory" + (_processSortBy == ProcessSortColumn.Memory ? arrow(_processSortDesc) : "");
        _procSortThreadsBtn.Content = "Threads" + (_processSortBy == ProcessSortColumn.Threads ? arrow(_processSortDesc) : "");

        _portSortProtoBtn.Content = "Protocol" + (_portSortBy == PortSortColumn.Protocol ? arrow(_portSortDesc) : "");
        _portSortAddrBtn.Content = "Local Address" + (_portSortBy == PortSortColumn.LocalAddress ? arrow(_portSortDesc) : "");
        _portSortPortBtn.Content = "Port" + (_portSortBy == PortSortColumn.Port ? arrow(_portSortDesc) : "");
        _portSortStateBtn.Content = "State" + (_portSortBy == PortSortColumn.State ? arrow(_portSortDesc) : "");
    }

    private void SetLayoutMode(InspectorLayoutMode mode)
    {
        _layoutMode = mode;
        _modeBothBtn.IsChecked = mode == InspectorLayoutMode.Both;
        _modeProcBtn.IsChecked = mode == InspectorLayoutMode.ProcessesOnly;
        _modePortsBtn.IsChecked = mode == InspectorLayoutMode.PortsOnly;

        switch (mode)
        {
            case InspectorLayoutMode.ProcessesOnly:
                _processesCard.Visibility = Visibility.Visible;
                _portsCard.Visibility = Visibility.Collapsed;
                _processesRowDef.Height = new GridLength(1, GridUnitType.Star);
                _portsRowDef.Height = new GridLength(0);
                _tablesGrid.RowSpacing = 0;
                break;

            case InspectorLayoutMode.PortsOnly:
                _processesCard.Visibility = Visibility.Collapsed;
                _portsCard.Visibility = Visibility.Visible;
                _processesRowDef.Height = new GridLength(0);
                _portsRowDef.Height = new GridLength(1, GridUnitType.Star);
                _tablesGrid.RowSpacing = 0;
                break;

            default:
                _processesCard.Visibility = Visibility.Visible;
                _portsCard.Visibility = Visibility.Visible;
                _processesRowDef.Height = new GridLength(55, GridUnitType.Star);
                _portsRowDef.Height = new GridLength(45, GridUnitType.Star);
                _tablesGrid.RowSpacing = 10;
                break;
        }
    }

    private void CopySelectedProcessRow()
    {
        if (_processesListView.SelectedItem is FrameworkElement fe && fe.Tag is ProcessEntry entry)
        {
            CopyProcessRow(entry);
            return;
        }

        _context.Workbench.ShowNotification("No Process Selected", "Select a process row or click its copy icon.", NotificationLevel.Info);
    }

    private void CopyProcessRow(ProcessEntry entry)
    {
        string started = entry.StartTime.HasValue ? entry.StartTime.Value.ToString("yyyy-MM-dd HH:mm:ss") : "Protected";
        string formatted = $"{entry.Name}\tPID: {entry.Pid}\tMemory: {entry.MemoryMb:F1} MB\tThreads: {entry.ThreadCount}\tStarted: {started}";
        _context.Workbench.CopyToClipboard(formatted);
        _context.Workbench.ShowNotification("Copied Process", $"{entry.Name} (PID {entry.Pid}) copied to clipboard.", NotificationLevel.Success);
    }

    private void CopySelectedPortRow()
    {
        if (_portsListView.SelectedItem is FrameworkElement fe && fe.Tag is PortListeningEntry entry)
        {
            CopyPortRow(entry);
            return;
        }

        _context.Workbench.ShowNotification("No Port Selected", "Select a listening port row or click its copy icon.", NotificationLevel.Info);
    }

    private void CopyPortRow(PortListeningEntry entry)
    {
        string formatted = $"{entry.Protocol}\t{entry.LocalAddress}:{entry.Port}\t{entry.State}";
        _context.Workbench.CopyToClipboard(formatted);
        _context.Workbench.ShowNotification("Copied Endpoint", $"{entry.Protocol} {entry.LocalAddress}:{entry.Port} copied to clipboard.", NotificationLevel.Success);
    }

    private static Grid CreateProcessColumnGrid()
    {
        var grid = new Grid
        {
            ColumnSpacing = 10,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // Name
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) }); // PID
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(98) }); // Memory
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(72) }); // Threads
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(84) }); // Start
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) }); // Copy
        return grid;
    }

    private static Grid CreatePortColumnGrid()
    {
        var grid = new Grid
        {
            ColumnSpacing = 10,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) }); // Protocol
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // Local Address
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(82) }); // Port
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(106) }); // State
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) }); // Copy
        return grid;
    }

    private static ToggleButton MakeModeToggle(string text, bool isChecked) => new()
    {
        Content = text,
        IsChecked = isChecked,
        FontSize = 12,
        Padding = new Thickness(10, 4, 10, 4)
    };

    private static Button MakeColumnSortButton(string text, HorizontalAlignment alignment) => new()
    {
        Content = text,
        FontSize = 11.5,
        FontWeight = FontWeights.SemiBold,
        Padding = new Thickness(4, 2, 4, 2),
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        BorderThickness = new Thickness(0),
        HorizontalAlignment = alignment,
        VerticalAlignment = VerticalAlignment.Center
    };

    private static string ShortenOsDescription(string osDescription)
    {
        if (string.IsNullOrWhiteSpace(osDescription))
        {
            return "Windows";
        }

        string trimmed = osDescription.Trim();
        return trimmed.Length <= 36 ? trimmed : trimmed[..35] + "…";
    }

    private void ApplyTheme()
    {
        Brush layer = TerminalThemeHelper.LayerBackground(this);
        Brush card = TerminalThemeHelper.CardBackground(this);
        Brush subtle = TerminalThemeHelper.SubtleSurface(this);
        Brush border = TerminalThemeHelper.CardBorder(this);
        Brush divider = TerminalThemeHelper.DividerBrush(this);
        Brush primary = TerminalThemeHelper.PrimaryText(this);
        Brush secondary = TerminalThemeHelper.SecondaryText(this);

        _rootGrid.Background = layer;
        _overviewHeaderBorder.Background = card;
        _overviewHeaderBorder.BorderBrush = divider;
        _machineNameText.Foreground = primary;
        _ramSummaryText.Foreground = secondary;
        _lastUpdatedText.Foreground = secondary;

        _osBadge.Background = subtle;
        _osBadge.BorderBrush = border;
        _osBadgeText.Foreground = secondary;
        _cpuBadge.Background = subtle;
        _cpuBadge.BorderBrush = border;
        _cpuBadgeText.Foreground = secondary;
        _uptimeBadge.Background = subtle;
        _uptimeBadge.BorderBrush = border;
        _uptimeBadgeText.Foreground = secondary;

        _processesCard.Background = card;
        _processesCard.BorderBrush = border;
        _processesHeaderRow.Background = subtle;
        _processesHeaderRow.BorderBrush = divider;
        _procSectionLabel.Foreground = secondary;
        _procCountBadge.Background = subtle;
        _procCountBadge.BorderBrush = border;
        _procCountText.Foreground = secondary;
        _procStartHeaderLabel.Foreground = secondary;
        _procFooterBanner.Background = subtle;
        _procFooterBanner.BorderBrush = divider;
        _procFooterText.Foreground = secondary;

        _portsCard.Background = card;
        _portsCard.BorderBrush = border;
        _portsHeaderRow.Background = subtle;
        _portsHeaderRow.BorderBrush = divider;
        _portSectionLabel.Foreground = secondary;
        _portCountBadge.Background = subtle;
        _portCountBadge.BorderBrush = border;
        _portCountText.Foreground = secondary;
        _portFooterBanner.Background = subtle;
        _portFooterBanner.BorderBrush = divider;
        _portFooterText.Foreground = secondary;

        foreach (Button btn in new[]
        {
            _procSortNameBtn, _procSortPidBtn, _procSortMemBtn, _procSortThreadsBtn,
            _portSortProtoBtn, _portSortAddrBtn, _portSortPortBtn, _portSortStateBtn
        })
        {
            btn.Foreground = secondary;
        }

        if (_lastSnapshot is not null)
        {
            _ramProgressBar.Foreground = TerminalThemeHelper.MemoryUsageBrush(this, _lastSnapshot.MemoryUsagePercent);
        }

        if (_allProcesses.Count > 0)
        {
            RenderProcessesList();
        }

        if (_allPorts.Count > 0)
        {
            RenderPortsList();
        }
    }
}
