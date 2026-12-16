using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Toolbox.Contracts;
using Toolbox.Extension.WindowsSystem.Core;
using Toolbox.Extension.WindowsSystem.UI;

namespace Toolbox.Extension.WindowsSystem;

/// <summary>
/// Dynamically loaded WinUI Toolbox Extension #14: Windows System Suite.
/// Provides native Windows Registry Explorer, Device Manager &amp; Hardware Inventory,
/// Installed Software Catalog, Installed Developer Tools Discovery, and
/// Environment Variable &amp; PATH Manager with Studio Override Profiles.
/// </summary>
public sealed class WindowsSystemExtension : IToolboxExtension
{
    public const string ExtensionId = "toolbox.windows-system";
    public const string ActivityId = "toolbox.windows-system.activity";
    public const string StatusBarItemId = "toolbox.windows-system.status";

    public const string CmdOpenRegistry = "windowsSystem.openRegistry";
    public const string CmdOpenDevices = "windowsSystem.openDevices";
    public const string CmdOpenSoftware = "windowsSystem.openSoftware";
    public const string CmdOpenTools = "windowsSystem.openTools";
    public const string CmdOpenEnvironment = "windowsSystem.openEnvironment";

    private IExtensionContext? _context;
    private readonly RegistryExplorerService _registryService = new();
    private readonly DeviceInventoryService _deviceService = new();
    private readonly InstalledSoftwareService _softwareService = new();
    private readonly InstalledToolsDiscoveryService _toolsService = new();
    private readonly EnvironmentManagerService _envService = new();

    private WindowsSystemTabView? _activeTab;
    private string? _activeTabId;
    private int _tabCounter;

    public void Activate(IExtensionContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));

        // 1. Register Activity Bar item (Order 140, Hardware/Chip icon \uE950)
        context.Workbench.RegisterActivityBarItem(new ActivityBarContribution
        {
            Id = ActivityId,
            Title = "Windows System",
            IconGlyph = "\uE950",
            Order = 140,
            ExtensionId = ExtensionId,
            CreateSidebarView = CreateSidebarView,
            CreateDefaultMainView = CreateDefaultMainView,
            DefaultCommandId = CmdOpenRegistry
        });

        // 2. Register Commands
        RegisterModeCommand(
            CmdOpenRegistry,
            "Open Registry Explorer",
            "\uE8F1",
            WindowsSystemMode.Registry,
            arg =>
            {
                if (arg is string path && !string.IsNullOrWhiteSpace(path))
                {
                    _activeTab?.OpenRegistryPath(path);
                }
            });

        RegisterModeCommand(
            CmdOpenDevices,
            "Open Device Manager & System Info",
            "\uE950",
            WindowsSystemMode.Devices);

        RegisterModeCommand(
            CmdOpenSoftware,
            "Open Installed Software Catalog",
            "\uE71D",
            WindowsSystemMode.Software);

        RegisterModeCommand(
            CmdOpenTools,
            "Open Installed Developer Tools",
            "\uEC7A",
            WindowsSystemMode.DevTools);

        RegisterModeCommand(
            CmdOpenEnvironment,
            "Open Environment & PATH Manager",
            "\uE756",
            WindowsSystemMode.Environment);

        // 3. Initial Status Bar summary (fast non-blocking tool count)
        int fastToolCount = _toolsService.DiscoverFast().Count(t => t.Found);
        UpdateStatusBar($"Win: {fastToolCount} tools · Ready");

        context.Logger.Info(
            "WindowsSystem",
            "Activated Windows System Suite extension (Registry Explorer, Device Manager, Installed Software, Dev Tools, Env & PATH).");
    }

    public void Deactivate()
    {
        if (_context is not null)
        {
            _context.Workbench.RemoveStatusBarItem(StatusBarItemId);
            _context.FileActions.UnregisterByExtension(ExtensionId);
            _context.Logger.Info("WindowsSystem", "Deactivated Windows System Suite extension.");
        }

        _activeTab = null;
        _activeTabId = null;
        _context = null;
    }

    private void RegisterModeCommand(
        string commandId,
        string title,
        string glyph,
        WindowsSystemMode mode,
        Action<object?>? postOpenAction = null)
    {
        if (_context is null) return;

        _context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = commandId,
                Title = title,
                Category = "Windows System",
                IconGlyph = glyph,
                ExtensionId = ExtensionId
            },
            arg => RunOnUiThreadAsync(() =>
            {
                OpenOrSwitchActiveTab(mode);
                postOpenAction?.Invoke(arg);
                return Task.CompletedTask;
            }));
    }

    private UIElement CreateSidebarView()
    {
        if (_context is null)
        {
            throw new InvalidOperationException("Extension has not been activated.");
        }

        return new WindowsSystemSidebarView(
            _context,
            _deviceService,
            onOpenMode: OpenOrSwitchActiveTab,
            onOpenRegistryBookmark: (hive, subKey) =>
            {
                OpenOrSwitchActiveTab(WindowsSystemMode.Registry);
                _activeTab?.OpenRegistryKey(hive, subKey);
            });
    }

    private UIElement CreateDefaultMainView()
    {
        if (_context is null)
        {
            throw new InvalidOperationException("Extension has not been activated.");
        }

        var view = CreateTabView();
        _activeTab = view;
        return view;
    }

    private WindowsSystemTabView CreateTabView()
    {
        return new WindowsSystemTabView(
            _context!,
            _registryService,
            _deviceService,
            _softwareService,
            _toolsService,
            _envService,
            UpdateStatusBar);
    }

    private void OpenOrSwitchActiveTab(WindowsSystemMode mode)
    {
        if (_context is null) return;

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

        _tabCounter++;
        string tabId = $"windowsSystem.tab.{_tabCounter}";
        string title = _tabCounter == 1 ? "Windows System" : $"Windows System {_tabCounter}";

        var view = CreateTabView();
        view.SwitchMode(mode);
        _activeTab = view;
        _activeTabId = tabId;

        _context.Workbench.OpenTab(new TabDescriptor
        {
            Id = tabId,
            Title = title,
            Tooltip = "Windows System Suite — Registry, Devices, Software, Dev Tools, Env & PATH",
            IconGlyph = "\uE950",
            ExtensionId = ExtensionId,
            ContentFactory = () => view,
            CanClose = true,
            ReuseExisting = true
        });
    }

    private void UpdateStatusBar(string text)
    {
        if (_context is null) return;

        _context.Workbench.SetStatusBarItem(new StatusBarItem
        {
            Id = StatusBarItemId,
            Text = text,
            Tooltip = "Windows System Suite — click to open Installed Software",
            Alignment = StatusBarAlignment.Right,
            Priority = 140,
            CommandId = CmdOpenSoftware,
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
