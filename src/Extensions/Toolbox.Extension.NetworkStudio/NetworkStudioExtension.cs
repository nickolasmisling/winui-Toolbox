using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Toolbox.Contracts;
using Toolbox.Extension.NetworkStudio.Core;
using Toolbox.Extension.NetworkStudio.UI;

namespace Toolbox.Extension.NetworkStudio;

/// <summary>
/// Dynamically loaded WinUI Toolbox Extension #11: Network, TLS &amp; Local Mock Server Studio.
/// Provides a real loopback HTTP Mock Server (<c>http://127.0.0.1:&lt;port&gt;/</c>),
/// concurrent TCP Port &amp; ICMP Ping Prober, DNS &amp; live TLS/SSL Certificate Inspector,
/// and exact IPv4/CIDR Subnet Calculator with visual 32-bit binary grid.
/// </summary>
public sealed class NetworkStudioExtension : IToolboxExtension
{
    public const string ExtensionId = "toolbox.network-studio";
    public const string ActivityId = "toolbox.network-studio.activity";
    public const string StatusBarItemId = "toolbox.network-studio.status";
    public const string ActivityIconGlyph = "\uE839";

    public const string CmdOpenMockServer = "networkStudio.openMockServer";
    public const string CmdOpenProbes = "networkStudio.openProbes";
    public const string CmdOpenTlsDns = "networkStudio.openTlsDns";
    public const string CmdOpenSubnetCalc = "networkStudio.openSubnetCalc";
    public const string CmdToggleMockServer = "networkStudio.toggleMockServer";

    private readonly LocalMockServerService _mockServer = new();
    private readonly NetworkProbeService _probeService = new();
    private readonly List<NetworkStudioTabView> _trackedTabs = new();

    private IExtensionContext? _context;
    private NetworkSidebarView? _sidebarView;
    private NetworkStudioTabView? _activeTab;
    private string? _activeTabId;
    private int _tabCounter;
    private volatile bool _deactivating;

    public void Activate(IExtensionContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _deactivating = false;

        _mockServer.StateChanged += HandleMockServerStateChanged;

        // 1. Register Activity Bar item (Order 110, Ethernet/Network icon \uE839)
        context.Workbench.RegisterActivityBarItem(new ActivityBarContribution
        {
            Id = ActivityId,
            Title = "Network & Mock",
            IconGlyph = ActivityIconGlyph,
            Order = 110,
            ExtensionId = ExtensionId,
            CreateSidebarView = CreateSidebarView,
            CreateDefaultMainView = CreateDefaultMainView,
            DefaultCommandId = CmdOpenMockServer
        });

        // 2. Register Commands
        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenMockServer,
                Title = "Open HTTP Mock Server",
                Category = "Network Studio",
                IconGlyph = "\uE968",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                OpenOrSwitchActiveTab(NetworkStudioMode.MockServer);
                return Task.CompletedTask;
            }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenProbes,
                Title = "Open Port & Ping Probes",
                Category = "Network Studio",
                IconGlyph = "\uE9D9",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                OpenOrSwitchActiveTab(NetworkStudioMode.Probes);
                return Task.CompletedTask;
            }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenTlsDns,
                Title = "Open DNS & TLS Inspector",
                Category = "Network Studio",
                IconGlyph = "\uE72E",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                OpenOrSwitchActiveTab(NetworkStudioMode.TlsDns);
                return Task.CompletedTask;
            }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenSubnetCalc,
                Title = "Open CIDR Subnet Calculator",
                Category = "Network Studio",
                IconGlyph = "\uE8EF",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                OpenOrSwitchActiveTab(NetworkStudioMode.SubnetCalc);
                return Task.CompletedTask;
            }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdToggleMockServer,
                Title = "Toggle Local HTTP Mock Server",
                Category = "Network Studio",
                IconGlyph = "\uE768",
                ExtensionId = ExtensionId
            },
            arg => RunOnUiThreadAsync(() =>
            {
                int port = arg is int p && p is >= 0 and <= 65535 ? p : _mockServer.BoundPort;
                ToggleMockServer(port);
                return Task.CompletedTask;
            }));

        // 3. Initial Status Bar indicator
        UpdateStatusBar();

        context.Logger.Info(
            "NetworkStudio",
            $"Activated Network, TLS & Local Mock Server Studio (default mock port: {LocalMockServerService.DefaultPort}, starter routes: {_mockServer.GetRoutes().Count}).");
    }

    public void Deactivate()
    {
        _deactivating = true;
        _mockServer.StateChanged -= HandleMockServerStateChanged;

        foreach (NetworkStudioTabView tab in _trackedTabs.ToList())
        {
            try
            {
                tab.CancelActiveOperations();
            }
            catch
            {
                // Best-effort probe cancellation during shutdown/reload.
            }
        }
        _trackedTabs.Clear();

        // CRITICAL LIFECYCLE: Stop and dispose HttpListener immediately so hot-reload NEVER leaks bound sockets.
        try
        {
            _mockServer.Stop();
            _mockServer.Dispose();
        }
        catch
        {
            // Best-effort socket cleanup.
        }

        if (_context is not null)
        {
            try
            {
                _context.Workbench.RemoveStatusBarItem(StatusBarItemId);
            }
            catch
            {
                // Ignore host teardown races.
            }

            _context.Logger.Info("NetworkStudio", "Deactivated Network & Mock Studio and released local HttpListener resources.");
        }

        _sidebarView = null;
        _activeTab = null;
        _activeTabId = null;
        _context = null;
    }

    private UIElement CreateSidebarView()
    {
        if (_context is null)
        {
            throw new InvalidOperationException("Extension has not been activated.");
        }

        _sidebarView = new NetworkSidebarView(
            _context,
            _mockServer,
            onOpenMode: OpenOrSwitchActiveTab,
            onToggleServer: ToggleMockServer,
            onPresetSelected: OpenQuickPreset,
            onLoadedChanged: CheckIdleCleanupAfterUnload);

        return _sidebarView;
    }

    private UIElement CreateDefaultMainView()
    {
        if (_context is null)
        {
            throw new InvalidOperationException("Extension has not been activated.");
        }

        NetworkStudioTabView view = CreateTabView();
        _activeTab = view;
        return view;
    }

    private NetworkStudioTabView CreateTabView()
    {
        if (_context is null)
        {
            throw new InvalidOperationException("Extension has not been activated.");
        }

        var view = new NetworkStudioTabView(
            _context,
            _mockServer,
            _probeService,
            onStartServer: StartMockServer,
            onStopServer: StopMockServer,
            onUnloadedCallback: HandleTabUnloaded);

        _trackedTabs.Add(view);
        return view;
    }

    private void OpenOrSwitchActiveTab(NetworkStudioMode mode)
    {
        if (_context is null)
        {
            return;
        }

        if (_activeTab is not null && !string.IsNullOrEmpty(_activeTabId))
        {
            IReadOnlyList<string> openTabs = _context.Workbench.GetOpenTabIds();
            if (openTabs.Contains(_activeTabId, StringComparer.Ordinal))
            {
                _context.Workbench.FocusTab(_activeTabId);
                _activeTab.SwitchMode(mode);
                return;
            }
        }

        OpenWorkspaceTab(mode);
    }

    private NetworkStudioTabView? OpenWorkspaceTab(NetworkStudioMode mode)
    {
        if (_context is null)
        {
            return null;
        }

        _tabCounter++;
        string tabId = $"networkStudio.tab.{_tabCounter}";
        string title = _tabCounter == 1 ? "Network & Mock Studio" : $"Network Studio {_tabCounter}";

        NetworkStudioTabView view = CreateTabView();
        view.SwitchMode(mode);
        _activeTab = view;
        _activeTabId = tabId;

        _context.Workbench.OpenTab(new TabDescriptor
        {
            Id = tabId,
            Title = title,
            Tooltip = "Network, TLS & Local Mock Server Studio",
            IconGlyph = ActivityIconGlyph,
            ExtensionId = ExtensionId,
            ContentFactory = () => view,
            CanClose = true,
            ReuseExisting = false
        });

        return view;
    }

    private void OpenQuickPreset(NetworkQuickPreset preset)
    {
        if (_context is null)
        {
            return;
        }

        if (_activeTab is not null && !string.IsNullOrEmpty(_activeTabId))
        {
            IReadOnlyList<string> openTabs = _context.Workbench.GetOpenTabIds();
            if (openTabs.Contains(_activeTabId, StringComparer.Ordinal))
            {
                _context.Workbench.FocusTab(_activeTabId);
                _activeTab.ApplyQuickPreset(preset);
                return;
            }
        }

        NetworkStudioTabView? tab = OpenWorkspaceTab(preset.TargetMode);
        tab?.ApplyQuickPreset(preset);
    }

    private void ToggleMockServer(int port)
    {
        if (_mockServer.IsRunning)
        {
            StopMockServer();
        }
        else
        {
            StartMockServer(port);
        }
    }

    private MockServerStartResult StartMockServer(int port)
    {
        MockServerStartResult result = _mockServer.Start(port, allowFallback: true);
        if (_context is not null)
        {
            if (result.Success)
            {
                string detail = result.UsedFallbackPort
                    ? $"Port {port} was busy; automatically bound to {result.BaseUrl}"
                    : $"Listening on {result.BaseUrl}";
                _context.Logger.Info("NetworkStudio", $"Local HTTP Mock Server started: {detail}");
                _context.Workbench.ShowNotification("Mock Server Started", detail, NotificationLevel.Success);
            }
            else
            {
                _context.Logger.Warning("NetworkStudio", $"Failed to start Mock Server on port {port}: {result.Error}");
                _context.Workbench.ShowNotification("Mock Server Error", result.Error ?? "Could not start HttpListener.", NotificationLevel.Error);
            }
        }

        UpdateStatusBar();
        return result;
    }

    private void StopMockServer()
    {
        bool wasRunning = _mockServer.IsRunning;
        int port = _mockServer.BoundPort;
        _mockServer.Stop();

        if (wasRunning && _context is not null)
        {
            _context.Logger.Info("NetworkStudio", $"Local HTTP Mock Server stopped (port {port} released).");
            _context.Workbench.ShowNotification("Mock Server Stopped", $"Released http://127.0.0.1:{port}", NotificationLevel.Info);
        }

        UpdateStatusBar();
    }

    private void HandleTabUnloaded(NetworkStudioTabView tab)
    {
        if (_deactivating)
        {
            _mockServer.Stop();
            return;
        }

        CheckIdleCleanupAfterUnload();
    }

    private void CheckIdleCleanupAfterUnload()
    {
        if (_deactivating || _context is null || !_mockServer.IsRunning)
        {
            return;
        }

        bool anyNetworkTabOpen = false;
        try
        {
            IReadOnlyList<string> openTabs = _context.Workbench.GetOpenTabIds();
            anyNetworkTabOpen = openTabs.Any(id => id.StartsWith("networkStudio.", StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            anyNetworkTabOpen = false;
        }

        bool sidebarAlive = _sidebarView?.IsViewLoaded == true;
        if (!anyNetworkTabOpen && !sidebarAlive)
        {
            // No Network Studio tabs or sidebar remain attached — cleanly stop HttpListener to prevent orphaned sockets.
            _mockServer.Stop();
            _context.Logger.Info("NetworkStudio", "All Network Studio views unloaded; cleanly stopped Local Mock Server.");
            UpdateStatusBar();
        }
    }

    private void HandleMockServerStateChanged()
    {
        if (_deactivating || _context is null)
        {
            return;
        }

        _context.Workbench.DispatchOnUIThread(UpdateStatusBar);
    }

    private void UpdateStatusBar()
    {
        if (_deactivating || _context is null)
        {
            return;
        }

        string text;
        string tooltip;

        if (_mockServer.IsRunning)
        {
            long hits = _mockServer.TotalHits;
            string hitLabel = hits == 1 ? "1 hit" : $"{hits} hits";
            text = $"Mock :{_mockServer.BoundPort} (ON · {hitLabel})";
            tooltip = $"Local HTTP Mock Server running at {_mockServer.BaseUrl} — click to open Network & Mock Studio";
        }
        else
        {
            text = "Network: Ready";
            tooltip = "Network, TLS & Local Mock Server Studio — click to open";
        }

        _context.Workbench.SetStatusBarItem(new StatusBarItem
        {
            Id = StatusBarItemId,
            Text = text,
            Tooltip = tooltip,
            Alignment = StatusBarAlignment.Right,
            Priority = 110,
            CommandId = CmdOpenMockServer,
            ExtensionId = ExtensionId
        });
    }

    private Task RunOnUiThreadAsync(Func<Task> action)
    {
        if (_context is null)
        {
            return Task.CompletedTask;
        }

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _context.Workbench.DispatchOnUIThread(async () =>
        {
            try
            {
                await action();
                tcs.TrySetResult();
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });
        return tcs.Task;
    }
}
