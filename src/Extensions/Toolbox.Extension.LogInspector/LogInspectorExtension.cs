using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Toolbox.Contracts;
using Toolbox.Extension.LogInspector.Core;
using Toolbox.Extension.LogInspector.UI;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Toolbox.Extension.LogInspector;

/// <summary>
/// Dynamically loaded WinUI Toolbox Extension #10: Log &amp; Event Stream Analyzer.
/// Supports structured JSONL/NDJSON &amp; plain-text logs, visual stacked error-spike histogram,
/// Live Tail file watcher, Windows Event Log viewer, correlation-ID tracing, JSONL/CSV/Markdown
/// export, and one-click JSON Schema generation.
/// </summary>
public sealed class LogInspectorExtension : IToolboxExtension
{
    public const string ExtensionId = "toolbox.log-inspector";
    public const string ActivityId = "toolbox.log-inspector.activity";
    public const string StatusBarItemId = "toolbox.log-inspector.status";

    public const string CmdOpenWorkspace = "logInspector.openWorkspace";
    public const string CmdOpenFile = "logInspector.openFile";
    public const string CmdLoadSample = "logInspector.loadSample";
    public const string CmdWindowsEvents = "logInspector.windowsEvents";

    public const string FileActionAnalyzeLog = "toolbox.log-inspector.action.analyzeLog";

    private const string SettingRecentFiles = "recentLogFiles";
    private const int MaxRecentFiles = 10;

    private IExtensionContext? _context;
    private LogSidebarView? _sidebarView;
    private LogInspectorTabView? _activeTab;
    private string? _activeTabId;
    private int _tabCounter;
    private readonly List<LogInspectorTabView> _trackedTabs = new();
    private readonly Dictionary<string, LogInspectorTabView> _fileTabs = new(StringComparer.OrdinalIgnoreCase);
    private List<string> _recentFiles = new();

    public void Activate(IExtensionContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));

        // Restore persisted recent log files
        List<string>? savedRecent = context.Settings.Get<List<string>>(ExtensionId, SettingRecentFiles);
        _recentFiles = savedRecent is not null
            ? savedRecent.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxRecentFiles).ToList()
            : new List<string>();

        // 1. Register Activity Bar item (Order 100, Diagnostic pulse icon \uE9D9)
        context.Workbench.RegisterActivityBarItem(new ActivityBarContribution
        {
            Id = ActivityId,
            Title = "Log Inspector",
            IconGlyph = "\uE9D9",
            Order = 100,
            ExtensionId = ExtensionId,
            CreateSidebarView = CreateSidebarView,
            CreateDefaultMainView = CreateDefaultMainView,
            DefaultCommandId = CmdOpenWorkspace
        });

        // 2. Register Commands
        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenWorkspace,
                Title = "New Log Inspector Tab",
                Category = "Log Inspector",
                IconGlyph = "\uE9D9",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                OpenNewWorkspaceTab(loadSample: true);
                return Task.CompletedTask;
            }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenFile,
                Title = "Open Log File in Log Inspector",
                Category = "Log Inspector",
                IconGlyph = "\uE8E5",
                ExtensionId = ExtensionId
            },
            HandleOpenFileCommandAsync);

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdLoadSample,
                Title = "Load Sample Microservices Log",
                Category = "Log Inspector",
                IconGlyph = "\uE9D9",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                LoadSampleInActiveOrNewTab();
                return Task.CompletedTask;
            }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdWindowsEvents,
                Title = "Open Windows Event Log",
                Category = "Log Inspector",
                IconGlyph = "\uE7BA",
                ExtensionId = ExtensionId
            },
            arg => RunOnUiThreadAsync(() =>
            {
                string channel = arg as string ?? "Application";
                OpenWindowsEventsTab(channel);
                return Task.CompletedTask;
            }));

        // 3. Register Dynamic File Context Action for .log, .jsonl, .ndjson
        context.FileActions.RegisterFileAction(new FileActionContribution
        {
            Id = FileActionAnalyzeLog,
            Title = "Analyze in Log Inspector",
            IconGlyph = "\uE9D9",
            Extensions = [".log", ".jsonl", ".ndjson"],
            CommandId = CmdOpenFile,
            Priority = 100,
            Category = "Log Inspector",
            SupportsMultiSelect = false,
            ExtensionId = ExtensionId
        });

        // 4. Initial Status Bar indicator
        UpdateStatusBar(lines: 0, errors: 0, isLive: false);

        context.Logger.Info("LogInspector", "Activated Log & Event Stream Analyzer extension (JSONL/plain-text, histogram, Live Tail, Windows Event Log, correlation tracing).");
    }

    public void Deactivate()
    {
        // Stop all live-tail watchers and timers cleanly across every tracked tab!
        foreach (LogInspectorTabView tab in _trackedTabs)
        {
            try
            {
                tab.Dispose();
            }
            catch
            {
                // Ignore tab disposal issues during shutdown.
            }
        }
        _trackedTabs.Clear();
        _fileTabs.Clear();

        if (_context is not null)
        {
            _context.Workbench.RemoveStatusBarItem(StatusBarItemId);
            _context.FileActions.UnregisterByExtension(ExtensionId);
            _context.Logger.Info("LogInspector", "Deactivated Log & Event Stream Analyzer extension (all tailers stopped and status bar removed).");
        }

        _sidebarView = null;
        _activeTab = null;
        _activeTabId = null;
        _context = null;
    }

    private UIElement CreateSidebarView()
    {
        var sidebar = new LogSidebarView(
            onOpenFile: () => _ = _context?.Commands.ExecuteCommandAsync(CmdOpenFile),
            onLoadSample: LoadSampleInActiveOrNewTab,
            onOpenWindowsEvents: OpenWindowsEventsTab,
            onNewTab: () => OpenNewWorkspaceTab(loadSample: true),
            onToggleSeverity: sev => EnsureActiveTab()?.ToggleSeverityFacet(sev),
            onResetSeverities: () => EnsureActiveTab()?.ResetSeverityFacets(),
            onSelectService: svc => EnsureActiveTab()?.SetServiceFilter(svc),
            onOpenRecentFile: path => _ = _context?.Commands.ExecuteCommandAsync(CmdOpenFile, path),
            onClearRecentFiles: ClearRecentFiles);

        _sidebarView = sidebar;
        sidebar.UpdateRecentFiles(_recentFiles);

        if (_activeTab is not null)
        {
            LogTabStateSnapshot snap = _activeTab.GetStateSnapshot();
            sidebar.UpdateFacets(snap.OverallStats, snap.Filter.EnabledSeverities, snap.Filter.ServiceFilter);
        }

        return sidebar;
    }

    private UIElement CreateDefaultMainView()
    {
        if (_context is null)
        {
            throw new InvalidOperationException("Extension has not been activated.");
        }

        LogInspectorTabView view = CreateTrackedTabView();
        _activeTab = view;
        return view;
    }

    private LogInspectorTabView CreateTrackedTabView()
    {
        if (_context is null)
        {
            throw new InvalidOperationException("Extension has not been activated.");
        }

        var view = new LogInspectorTabView(_context, OnTabStateChanged);
        _trackedTabs.Add(view);
        return view;
    }

    private LogInspectorTabView? EnsureActiveTab()
    {
        if (_context is null)
        {
            return null;
        }

        if (_activeTab is not null && !string.IsNullOrEmpty(_activeTabId))
        {
            IReadOnlyList<string> openTabs = _context.Workbench.GetOpenTabIds();
            if (openTabs.Contains(_activeTabId, StringComparer.Ordinal))
            {
                return _activeTab;
            }
        }

        return OpenNewWorkspaceTab(loadSample: true);
    }

    private LogInspectorTabView OpenNewWorkspaceTab(bool loadSample)
    {
        if (_context is null)
        {
            throw new InvalidOperationException("Extension has not been activated.");
        }

        _tabCounter++;
        string tabId = $"logInspector.tab.{_tabCounter}";
        string title = _tabCounter == 1 ? "Log Inspector" : $"Log Inspector {_tabCounter}";

        LogInspectorTabView view = CreateTrackedTabView();
        if (loadSample)
        {
            view.LoadSampleMicroservicesLog();
        }

        _activeTab = view;
        _activeTabId = tabId;

        _context.Workbench.OpenTab(new TabDescriptor
        {
            Id = tabId,
            Title = title,
            Tooltip = "Log & Event Stream Analyzer",
            IconGlyph = "\uE9D9",
            ExtensionId = ExtensionId,
            ContentFactory = () => view,
            CanClose = true,
            ReuseExisting = false
        });

        return view;
    }

    private void LoadSampleInActiveOrNewTab()
    {
        if (_context is null)
        {
            return;
        }

        if (_activeTab is not null && !string.IsNullOrEmpty(_activeTabId) &&
            _context.Workbench.GetOpenTabIds().Contains(_activeTabId, StringComparer.Ordinal))
        {
            _context.Workbench.FocusTab(_activeTabId);
            _activeTab.LoadSampleMicroservicesLog();
            _context.Workbench.UpdateTabTitle(_activeTabId, "Log: Microservices Sample", "120-entry multi-service sample log stream");
            return;
        }

        _tabCounter++;
        string tabId = $"logInspector.sample.{_tabCounter}";
        LogInspectorTabView view = CreateTrackedTabView();
        view.LoadSampleMicroservicesLog();
        _activeTab = view;
        _activeTabId = tabId;

        _context.Workbench.OpenTab(new TabDescriptor
        {
            Id = tabId,
            Title = "Log: Microservices Sample",
            Tooltip = "120-entry multi-service sample log stream",
            IconGlyph = "\uE9D9",
            ExtensionId = ExtensionId,
            ContentFactory = () => view,
            CanClose = true,
            ReuseExisting = false
        });
    }

    private void OpenWindowsEventsTab(string channelName)
    {
        if (_context is null)
        {
            return;
        }

        string channel = string.IsNullOrWhiteSpace(channelName) ? "Application" : channelName.Trim();
        string tabId = $"logInspector.winevent.{channel.ToLowerInvariant()}";

        bool createdNew = false;
        LogInspectorTabView? createdView = null;

        _context.Workbench.OpenTab(new TabDescriptor
        {
            Id = tabId,
            Title = $"WinEvent: {channel}",
            Tooltip = $"Windows Event Log — {channel}",
            IconGlyph = "\uE7BA",
            ExtensionId = ExtensionId,
            ContentFactory = () =>
            {
                createdNew = true;
                createdView = CreateTrackedTabView();
                createdView.LoadWindowsEventLog(channel);
                _activeTab = createdView;
                _activeTabId = tabId;
                return createdView;
            },
            CanClose = true,
            ReuseExisting = true
        });

        if (!createdNew && _activeTab is not null)
        {
            _context.Workbench.FocusTab(tabId);
            _activeTab.LoadWindowsEventLog(channel);
            _activeTabId = tabId;
        }
    }

    private async Task HandleOpenFileCommandAsync(object? argument)
    {
        if (_context is null)
        {
            return;
        }

        string? filePath = argument as string;
        if (string.IsNullOrWhiteSpace(filePath) && argument is IEnumerable<string> many)
        {
            filePath = many.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s));
        }

        if (string.IsNullOrWhiteSpace(filePath))
        {
            filePath = await RunOnUiThreadAsync(async () =>
            {
                var picker = new FileOpenPicker
                {
                    SuggestedStartLocation = PickerLocationId.DocumentsLibrary
                };
                picker.FileTypeFilter.Add(".log");
                picker.FileTypeFilter.Add(".jsonl");
                picker.FileTypeFilter.Add(".ndjson");
                picker.FileTypeFilter.Add(".txt");
                picker.FileTypeFilter.Add("*");

                if (_context.MainWindowHandle != IntPtr.Zero)
                {
                    InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);
                }

                StorageFile? file = await picker.PickSingleFileAsync();
                return file?.Path;
            });
        }

        if (string.IsNullOrWhiteSpace(filePath))
        {
            return;
        }

        if (!File.Exists(filePath))
        {
            _context.Workbench.ShowNotification("File Not Found", $"Could not locate '{filePath}'.", NotificationLevel.Error);
            return;
        }

        string content;
        try
        {
            // Open with FileShare.ReadWrite | FileShare.Delete so actively written log files can always be opened!
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var sr = new StreamReader(fs);
            content = await sr.ReadToEndAsync();
        }
        catch (Exception ex)
        {
            _context.Logger.Error("LogInspector", $"Failed to read log file '{filePath}'.", ex);
            _context.Workbench.ShowNotification("Read Failed", ex.Message, NotificationLevel.Error);
            return;
        }

        string fileName = Path.GetFileName(filePath);
        string tabId = $"logInspector.file.{filePath.ToLowerInvariant()}";
        RecordRecentFile(filePath);

        await RunOnUiThreadAsync(() =>
        {
            bool createdNew = false;

            LogInspectorTabView CreateFileView()
            {
                createdNew = true;
                LogInspectorTabView view = CreateTrackedTabView();
                view.LoadLogFile(filePath, content, enableLiveTail: false);
                _fileTabs[filePath] = view;
                _activeTab = view;
                _activeTabId = tabId;
                return view;
            }

            _context.Workbench.OpenTab(new TabDescriptor
            {
                Id = tabId,
                Title = $"Log: {fileName}",
                Tooltip = filePath,
                IconGlyph = "\uE9D9",
                ExtensionId = ExtensionId,
                ContentFactory = CreateFileView,
                CanClose = true,
                ReuseExisting = true
            });

            if (!createdNew && _fileTabs.TryGetValue(filePath, out LogInspectorTabView? existing))
            {
                existing.LoadLogFile(filePath, content, enableLiveTail: existing.IsLiveTailing);
                _activeTab = existing;
                _activeTabId = tabId;
            }

            _context.Workbench.ShowNotification(
                "Log File Loaded",
                $"Analyzed '{fileName}'. Toggle Live Tail to stream incoming lines.",
                NotificationLevel.Success);

            return Task.CompletedTask;
        });
    }

    private void OnTabStateChanged(LogInspectorTabView sender, LogTabStateSnapshot snapshot)
    {
        if (_context is null)
        {
            return;
        }

        _activeTab = sender;

        int lineCount = snapshot.OverallStats.TotalCount;
        int errorCount = snapshot.OverallStats.TotalErrors;
        UpdateStatusBar(lineCount, errorCount, snapshot.IsLiveTailing);

        _sidebarView?.UpdateFacets(
            snapshot.OverallStats,
            snapshot.Filter.EnabledSeverities,
            snapshot.Filter.ServiceFilter);
    }

    private void UpdateStatusBar(int lines, int errors, bool isLive)
    {
        if (_context is null)
        {
            return;
        }

        string prefix = isLive ? "● LIVE · " : string.Empty;
        string text = lines == 0
            ? "Logs: Ready"
            : $"{prefix}Logs: {lines} lines · {errors} errors";

        _context.Workbench.SetStatusBarItem(new StatusBarItem
        {
            Id = StatusBarItemId,
            Text = text,
            Tooltip = "Log & Event Stream Analyzer — click to open Log Inspector",
            Alignment = StatusBarAlignment.Right,
            Priority = 100,
            CommandId = CmdOpenWorkspace,
            ExtensionId = ExtensionId
        });
    }

    private void RecordRecentFile(string filePath)
    {
        _recentFiles.RemoveAll(p => string.Equals(p, filePath, StringComparison.OrdinalIgnoreCase));
        _recentFiles.Insert(0, filePath);
        if (_recentFiles.Count > MaxRecentFiles)
        {
            _recentFiles.RemoveRange(MaxRecentFiles, _recentFiles.Count - MaxRecentFiles);
        }

        _context?.Settings.Set(ExtensionId, SettingRecentFiles, _recentFiles);
        _context?.Workbench.DispatchOnUIThread(() => _sidebarView?.UpdateRecentFiles(_recentFiles));
    }

    private void ClearRecentFiles()
    {
        _recentFiles.Clear();
        _context?.Settings.Set(ExtensionId, SettingRecentFiles, _recentFiles);
        _sidebarView?.UpdateRecentFiles(_recentFiles);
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

    private Task<T> RunOnUiThreadAsync<T>(Func<Task<T>> action)
    {
        if (_context is null)
        {
            return Task.FromResult(default(T)!);
        }

        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _context.Workbench.DispatchOnUIThread(async () =>
        {
            try
            {
                T result = await action();
                tcs.TrySetResult(result);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });
        return tcs.Task;
    }
}
