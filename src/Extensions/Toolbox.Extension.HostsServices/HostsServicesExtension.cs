using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Toolbox.Contracts;
using Toolbox.Extension.HostsServices.Core;
using Toolbox.Extension.HostsServices.UI;

namespace Toolbox.Extension.HostsServices;

/// <summary>
/// Dynamically loaded WinUI Toolbox Extension #24: Hosts File &amp; Windows Services Manager.
/// </summary>
public sealed class HostsServicesExtension : IToolboxExtension
{
    public const string ExtensionId = "toolbox.hosts-services";
    public const string ActivityId = "toolbox.hosts-services.activity";
    public const string StatusBarItemId = "toolbox.hosts-services.status";

    public const string CmdOpenHosts = "hostsServices.openHosts";
    public const string CmdOpenServices = "hostsServices.openServices";
    public const string CmdOpenTasks = "hostsServices.openTasks";

    private IExtensionContext? _context;
    private HostsServicesTabView? _activeTab;
    private HostsServicesSidebarView? _sidebarView;
    private string? _activeTabId;
    private int _tabCounter;

    public void Activate(IExtensionContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));

        // 1. Register Activity Bar item (Order 240, Server/Hosts icon \uE977)
        context.Workbench.RegisterActivityBarItem(new ActivityBarContribution
        {
            Id = ActivityId,
            Title = "Hosts & Services",
            IconGlyph = "\uE977",
            Order = 240,
            ExtensionId = ExtensionId,
            CreateSidebarView = CreateSidebarView,
            CreateDefaultMainView = CreateDefaultMainView,
            DefaultCommandId = CmdOpenHosts
        });

        // 2. Register Commands
        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenHosts,
                Title = "Open Hosts File Editor",
                Category = "Hosts & Services",
                IconGlyph = "\uE977",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                OpenOrSwitchTab(HostsServicesMode.HostsEditor);
                return Task.CompletedTask;
            }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenServices,
                Title = "Open Windows Services",
                Category = "Hosts & Services",
                IconGlyph = "\uE950",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                OpenOrSwitchTab(HostsServicesMode.WindowsServices);
                return Task.CompletedTask;
            }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenTasks,
                Title = "Open Scheduled Tasks",
                Category = "Hosts & Services",
                IconGlyph = "\uE823",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                OpenOrSwitchTab(HostsServicesMode.ScheduledTasks);
                return Task.CompletedTask;
            }));

        // 3. Initial Status Bar item
        HostsParseResult initial = HostsFileService.LoadFromFile();
        UpdateStatusBar($"Hosts: {initial.ActiveRuleCount} rules · ready");

        context.Logger.Info("HostsServices", "Activated Hosts File & Windows Services Manager extension.");
    }

    public void Deactivate()
    {
        if (_context is not null)
        {
            _context.Workbench.RemoveStatusBarItem(StatusBarItemId);
            _context.Logger.Info("HostsServices", "Deactivated Hosts File & Windows Services Manager extension.");
        }

        _activeTab = null;
        _sidebarView = null;
        _activeTabId = null;
        _context = null;
    }

    private UIElement CreateSidebarView()
    {
        if (_context is null)
        {
            throw new InvalidOperationException("Extension has not been activated.");
        }

        _sidebarView = new HostsServicesSidebarView(
            _context,
            onOpenMode: OpenOrSwitchTab,
            onApplyProfile: profile =>
            {
                OpenOrSwitchTab(HostsServicesMode.HostsEditor);
                _activeTab?.LoadProfileIntoEditor(profile);
            },
            getCurrentHostsRaw: () => _activeTab?.GetCurrentHostsRawText());

        return _sidebarView;
    }

    private UIElement CreateDefaultMainView()
    {
        if (_context is null)
        {
            throw new InvalidOperationException("Extension has not been activated.");
        }

        var view = new HostsServicesTabView(_context, UpdateStatusBar, OnHostsStatsChanged);
        _activeTab = view;
        return view;
    }

    private void OpenOrSwitchTab(HostsServicesMode mode)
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

        _tabCounter++;
        string tabId = $"hostsServices.tab.{_tabCounter}";
        string title = _tabCounter == 1 ? "Hosts & Services" : $"Hosts & Services {_tabCounter}";

        var view = new HostsServicesTabView(_context, UpdateStatusBar, OnHostsStatsChanged);
        view.SwitchMode(mode);
        _activeTab = view;
        _activeTabId = tabId;

        _context.Workbench.OpenTab(new TabDescriptor
        {
            Id = tabId,
            Title = title,
            Tooltip = "Hosts File & Windows Services Manager",
            IconGlyph = "\uE977",
            ExtensionId = ExtensionId,
            ContentFactory = () => view,
            CanClose = true,
            ReuseExisting = false
        });
    }

    private void OnHostsStatsChanged(int activeRules, int disabledRules, int issuesCount)
    {
        _sidebarView?.UpdateStats(activeRules, disabledRules, issuesCount);
    }

    private void UpdateStatusBar(string text)
    {
        if (_context is null)
        {
            return;
        }

        _context.Workbench.SetStatusBarItem(new StatusBarItem
        {
            Id = StatusBarItemId,
            Text = text,
            Tooltip = "Hosts File & Windows Services Manager — click to open",
            Alignment = StatusBarAlignment.Right,
            Priority = 240,
            CommandId = CmdOpenHosts,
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
