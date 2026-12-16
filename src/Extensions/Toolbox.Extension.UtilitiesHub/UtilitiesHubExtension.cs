using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Toolbox.Contracts;
using Toolbox.Extension.UtilitiesHub.Core;
using Toolbox.Extension.UtilitiesHub.UI;

namespace Toolbox.Extension.UtilitiesHub;

/// <summary>
/// Dynamically loaded WinUI Toolbox Extension #16: Utilities Hub.
/// Provides an exact-decimal Scientific &amp; Programmer Calculator, Cryptographic Password &amp;
/// Diceware Passphrase Generator, Persisted Scratch Disk Manager, and Safe No-JS Web Reader.
/// </summary>
public sealed class UtilitiesHubExtension : IToolboxExtension
{
    public const string ExtensionId = "toolbox.utilities-hub";
    public const string ActivityId = "toolbox.utilities-hub.activity";
    public const string StatusBarItemId = "toolbox.utilities-hub.status";

    public const string CmdOpenCalculator = "utilitiesHub.openCalculator";
    public const string CmdOpenPasswordGen = "utilitiesHub.openPasswordGen";
    public const string CmdOpenScratchDisk = "utilitiesHub.openScratchDisk";
    public const string CmdOpenWebViewer = "utilitiesHub.openWebViewer";

    public const string FileActionOpenHtml = "toolbox.utilities-hub.action.openHtml";

    private IExtensionContext? _context;
    private DecimalCalculatorService? _calcService;
    private ScratchDiskService? _scratchDisk;
    private LightweightWebViewerService? _webService;

    private UtilitiesHubTabView? _activeTab;
    private string? _activeTabId;
    private int _tabCounter;
    private string _calcStatusSuffix = "Calc Ready";

    public void Activate(IExtensionContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _calcService = new DecimalCalculatorService();
        _scratchDisk = new ScratchDiskService();
        _webService = new LightweightWebViewerService();

        _scratchDisk.DiskChanged += HandleScratchDiskChanged;

        // 1. Activity Bar Item (Order 160, Calculator/Utilities grid glyph \uE8EF)
        context.Workbench.RegisterActivityBarItem(new ActivityBarContribution
        {
            Id = ActivityId,
            Title = "Utilities Hub",
            IconGlyph = "\uE8EF",
            Order = 160,
            ExtensionId = ExtensionId,
            CreateSidebarView = CreateSidebarView,
            CreateDefaultMainView = CreateDefaultMainView,
            DefaultCommandId = CmdOpenCalculator
        });

        // 2. Commands
        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenCalculator,
                Title = "Open Calculator & Programmer Converter",
                Category = "Utilities Hub",
                IconGlyph = "\uE8EF",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                OpenOrSwitchTab(UtilitiesMode.Calculator);
                return Task.CompletedTask;
            }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenPasswordGen,
                Title = "Open Password & Passphrase Generator",
                Category = "Utilities Hub",
                IconGlyph = "\uE72E",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                OpenOrSwitchTab(UtilitiesMode.PasswordGenerator);
                return Task.CompletedTask;
            }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenScratchDisk,
                Title = "Open Scratch Disk Manager",
                Category = "Utilities Hub",
                IconGlyph = "\uEDA2",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                OpenOrSwitchTab(UtilitiesMode.ScratchDisk);
                return Task.CompletedTask;
            }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenWebViewer,
                Title = "Open in Lightweight Web Viewer",
                Category = "Utilities Hub",
                IconGlyph = "\uE774",
                ExtensionId = ExtensionId
            },
            HandleOpenWebViewerCommandAsync);

        // 3. Dynamic File Context Action (.html, .htm)
        context.FileActions.RegisterFileAction(new FileActionContribution
        {
            Id = FileActionOpenHtml,
            Title = "Open in Lightweight Web Viewer",
            IconGlyph = "\uE774",
            Extensions = [".html", ".htm"],
            CommandId = CmdOpenWebViewer,
            Priority = 90,
            Category = "Utilities Hub",
            SupportsMultiSelect = false,
            ExtensionId = ExtensionId
        });

        // 4. Status Bar
        UpdateStatusBar();

        context.Logger.Info("UtilitiesHub", "Activated Utilities Hub extension (Calculator, Password Generator, Scratch Disk, Safe Web Viewer).");
    }

    public void Deactivate()
    {
        if (_activeTab is not null)
        {
            _activeTab.CancelPendingOperations();
        }

        if (_scratchDisk is not null)
        {
            _scratchDisk.DiskChanged -= HandleScratchDiskChanged;
        }

        _webService?.Dispose();
        _webService = null;
        _scratchDisk = null;
        _calcService = null;

        if (_context is not null)
        {
            _context.Workbench.RemoveStatusBarItem(StatusBarItemId);
            _context.FileActions.UnregisterByExtension(ExtensionId);
            _context.Logger.Info("UtilitiesHub", "Deactivated Utilities Hub extension.");
        }

        _activeTab = null;
        _activeTabId = null;
        _context = null;
    }

    private UIElement CreateSidebarView()
    {
        if (_context is null || _scratchDisk is null)
        {
            throw new InvalidOperationException("Extension has not been activated.");
        }

        return new UtilitiesSidebarView(
            workbench: _context.Workbench,
            scratchDisk: _scratchDisk,
            onOpenMode: mode => OpenOrSwitchTab(mode),
            onActivity: UpdateStatusBar);
    }

    private UIElement CreateDefaultMainView()
    {
        if (_context is null || _calcService is null || _scratchDisk is null || _webService is null)
        {
            throw new InvalidOperationException("Extension has not been activated.");
        }

        var view = new UtilitiesHubTabView(_context, _calcService, _scratchDisk, _webService, HandleTabActivity);
        _activeTab = view;
        return view;
    }

    private UtilitiesHubTabView OpenOrSwitchTab(UtilitiesMode mode)
    {
        if (_context is null || _calcService is null || _scratchDisk is null || _webService is null)
        {
            throw new InvalidOperationException("Extension has not been activated.");
        }

        if (_activeTab is not null && !string.IsNullOrEmpty(_activeTabId))
        {
            IReadOnlyList<string> openTabs = _context.Workbench.GetOpenTabIds();
            if (openTabs.Contains(_activeTabId, StringComparer.Ordinal))
            {
                _context.Workbench.FocusTab(_activeTabId);
                _activeTab.SwitchMode(mode);
                return _activeTab;
            }
        }

        _tabCounter++;
        string tabId = $"utilitiesHub.tab.{_tabCounter}";
        string title = _tabCounter == 1 ? "Utilities Hub" : $"Utilities Hub {_tabCounter}";

        var view = new UtilitiesHubTabView(_context, _calcService, _scratchDisk, _webService, HandleTabActivity);
        view.SwitchMode(mode);
        _activeTab = view;
        _activeTabId = tabId;

        _context.Workbench.OpenTab(new TabDescriptor
        {
            Id = tabId,
            Title = title,
            Tooltip = "Utilities Hub — Calculator, Passwords, Scratch Disk, Safe Web Viewer",
            IconGlyph = "\uE8EF",
            ExtensionId = ExtensionId,
            ContentFactory = () => view,
            CanClose = true,
            ReuseExisting = false
        });

        return view;
    }

    private Task HandleOpenWebViewerCommandAsync(object? argument)
    {
        string? urlOrPath = argument as string;
        if (string.IsNullOrWhiteSpace(urlOrPath) && argument is IEnumerable<string> many)
        {
            urlOrPath = many.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s));
        }

        return RunOnUiThreadAsync(async () =>
        {
            UtilitiesHubTabView tab = OpenOrSwitchTab(UtilitiesMode.WebViewer);
            await tab.OpenWebTargetAsync(urlOrPath);
        });
    }

    private void HandleScratchDiskChanged()
    {
        UpdateStatusBar();
    }

    private void HandleTabActivity(string summary)
    {
        if (!string.IsNullOrWhiteSpace(summary))
        {
            _calcStatusSuffix = summary;
        }
        UpdateStatusBar();
    }

    private void UpdateStatusBar()
    {
        if (_context is null || _scratchDisk is null)
        {
            return;
        }

        ScratchQuotaStatus quota = _scratchDisk.GetQuotaStatus();
        string slotText = quota.SlotCount == 1 ? "1 slot" : $"{quota.SlotCount} slots";
        string text = $"Utils: Scratch {slotText} · {_calcStatusSuffix}";

        _context.Workbench.SetStatusBarItem(new StatusBarItem
        {
            Id = StatusBarItemId,
            Text = text,
            Tooltip = $"Utilities Hub — Scratch Disk: {quota.UsageSummary} ({slotText}). Click to open.",
            Alignment = StatusBarAlignment.Right,
            Priority = 160,
            CommandId = CmdOpenCalculator,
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
