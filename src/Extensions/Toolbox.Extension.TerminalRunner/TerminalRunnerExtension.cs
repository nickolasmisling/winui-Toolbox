using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Toolbox.Contracts;
using Toolbox.Extension.TerminalRunner.Core;
using Toolbox.Extension.TerminalRunner.UI;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Toolbox.Extension.TerminalRunner;

/// <summary>
/// Dynamically loaded WinUI Toolbox extension providing an integrated PowerShell/CMD
/// interactive terminal runner, saved tasks/snippets launcher, live System Pulse monitor,
/// and searchable Windows Processes &amp; Ports Inspector.
/// </summary>
public sealed class TerminalRunnerExtension : IToolboxExtension
{
    public const string ExtensionId = "toolbox.terminal-runner";
    public const string ActivityId = "toolbox.terminal-runner.activity";
    public const string StatusBarItemId = "toolbox.terminal-runner.status";
    public const string SystemInspectorTabId = "terminal.system-inspector";
    public const string OpenFolderFileActionId = "toolbox.terminal-runner.open-in-terminal";

    public const string CmdNewSession = "terminal.newSession";
    public const string CmdOpenInFolder = "terminal.openInFolder";
    public const string CmdOpenSystemInspector = "terminal.openSystemInspector";
    public const string CmdRunTask = "terminal.runTask";

    private const string SettingSavedTasks = "savedTasks";

    private readonly ShellRunnerService _shellRunner = new();
    private readonly SystemMetricsService _systemMetrics = new();
    private readonly List<SavedTaskDefinition> _userTasks = new();
    private readonly Dictionary<string, TerminalTabView> _terminalTabs = new(StringComparer.OrdinalIgnoreCase);

    private IExtensionContext? _context;
    private TerminalSidebarView? _sidebarView;
    private SystemInspectorTabView? _inspectorView;
    private string? _activeTerminalTabId;
    private int _terminalCounter;
    private Timer? _statusBarTimer;
    private int _statusRefreshInFlight;
    private volatile bool _disposed;

    public void Activate(IExtensionContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _disposed = false;

        LoadUserTasks();

        // 1. Register Activity Bar item (Order 50, Command Prompt glyph \uE756).
        context.Workbench.RegisterActivityBarItem(new ActivityBarContribution
        {
            Id = ActivityId,
            Title = "Terminal & System",
            IconGlyph = "\uE756",
            Order = 50,
            CreateSidebarView = CreateSidebarView,
            CreateDefaultMainView = CreateDefaultMainView,
            DefaultCommandId = CmdNewSession,
            ExtensionId = ExtensionId
        });

        // 2. Register Commands.
        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdNewSession,
                Title = "New Terminal Session",
                Category = "Terminal",
                IconGlyph = "\uE756",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                OpenNewTerminalTab(workingDirectory: null);
                return Task.CompletedTask;
            }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenInFolder,
                Title = "Open Folder in Terminal",
                Category = "Terminal",
                IconGlyph = "\uE8B7",
                ExtensionId = ExtensionId
            },
            HandleOpenInFolderAsync);

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenSystemInspector,
                Title = "Open Processes & Ports Inspector",
                Category = "System",
                IconGlyph = "\uE9D9",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                OpenSystemInspectorTab(inSplit: false);
                return Task.CompletedTask;
            }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdRunTask,
                Title = "Run Terminal Task",
                Category = "Terminal",
                IconGlyph = "\uE768",
                ExtensionId = ExtensionId
            },
            HandleRunTaskCommandAsync);

        // 3. Register Dynamic File Context Action for folders ("Open in Terminal").
        context.FileActions.RegisterFileAction(new FileActionContribution
        {
            Id = OpenFolderFileActionId,
            Title = "Open in Terminal",
            IconGlyph = "\uE756",
            Extensions = new[] { "folder" },
            CommandId = CmdOpenInFolder,
            Priority = 90,
            Category = "Terminal",
            SupportsMultiSelect = false,
            ExtensionId = ExtensionId
        });

        // 4. Register initial compact Status Bar badge & start periodic background refresh timer.
        try
        {
            SystemSnapshot initial = _systemMetrics.GetSystemSnapshot();
            UpdateStatusBar(initial);
        }
        catch
        {
            context.Workbench.SetStatusBarItem(new StatusBarItem
            {
                Id = StatusBarItemId,
                Text = "RAM --% · -- procs",
                Tooltip = "Click to open Windows Processes & Ports Inspector",
                Alignment = StatusBarAlignment.Right,
                Priority = 50,
                CommandId = CmdOpenSystemInspector,
                ExtensionId = ExtensionId
            });
        }

        _statusBarTimer = new Timer(OnStatusBarTimerTick, null, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10));

        context.Logger.Info(
            "TerminalRunner",
            $"Activated Terminal & System extension (shell: {_shellRunner.GetShellDisplayName(ShellKind.PowerShell)}, saved tasks: {GetAllTasks().Count}).");
    }

    public void Deactivate()
    {
        _disposed = true;

        try
        {
            _statusBarTimer?.Dispose();
        }
        catch
        {
            // Ignore disposal races.
        }
        finally
        {
            _statusBarTimer = null;
        }

        foreach (TerminalTabView tab in _terminalTabs.Values.ToList())
        {
            try
            {
                tab.CancelAndDispose();
            }
            catch
            {
                // Best-effort cleanup of running child processes.
            }
        }

        _terminalTabs.Clear();

        try
        {
            _sidebarView?.DisposeTimers();
        }
        catch
        {
            // Ignore teardown races.
        }

        try
        {
            _inspectorView?.DisposeTimers();
        }
        catch
        {
            // Ignore teardown races.
        }

        if (_context is not null)
        {
            try
            {
                _context.Workbench.RemoveStatusBarItem(StatusBarItemId);
            }
            catch
            {
                // Ignore if host already tore down status bar.
            }

            _context.Logger.Info("TerminalRunner", "Deactivated Terminal & System extension.");
        }

        _sidebarView = null;
        _inspectorView = null;
        _activeTerminalTabId = null;
        _context = null;
    }

    private UIElement CreateSidebarView()
    {
        _sidebarView?.DisposeTimers();
        _sidebarView = new TerminalSidebarView(
            metrics: _systemMetrics,
            initialTasks: GetAllTasks(),
            onNewTerminal: () => OpenNewTerminalTab(workingDirectory: null),
            onOpenSystemInspector: () => OpenSystemInspectorTab(inSplit: false),
            onOpenSystemInspectorInSplit: () => OpenSystemInspectorTab(inSplit: true),
            onRunTask: task => _ = RunTaskOnUiAsync(task),
            onAddUserTask: HandleAddUserTask,
            onDeleteUserTask: HandleDeleteUserTask,
            onSnapshotRefreshed: UpdateStatusBar);

        return _sidebarView;
    }

    private UIElement CreateDefaultMainView()
    {
        string defaultDir = ShellRunnerService.GetDefaultWorkingDirectory();
        TerminalTabView view = CreateTrackedTerminalView("terminal.default", defaultDir, ShellKind.PowerShell);
        return view;
    }

    private TerminalTabView CreateTrackedTerminalView(string tabId, string workingDirectory, ShellKind shell)
    {
        if (_context is null)
        {
            throw new InvalidOperationException("Extension has not been activated.");
        }

        var view = new TerminalTabView(
            _context,
            _shellRunner,
            workingDirectory,
            shell,
            onWorkingDirectoryChanged: newDir =>
            {
                if (_context is null)
                {
                    return;
                }

                string folderLabel = GetFolderDisplayName(newDir);
                _context.Workbench.UpdateTabTitle(tabId, $"Terminal · {folderLabel}", newDir);
            },
            onActivated: () => _activeTerminalTabId = tabId);

        _terminalTabs[tabId] = view;
        _activeTerminalTabId = tabId;
        return view;
    }

    private TerminalTabView OpenNewTerminalTab(
        string? workingDirectory,
        ShellKind shell = ShellKind.PowerShell,
        string? customTitle = null)
    {
        if (_context is null)
        {
            throw new InvalidOperationException("Extension has not been activated.");
        }

        string resolvedDir = !string.IsNullOrWhiteSpace(workingDirectory) && Directory.Exists(workingDirectory)
            ? Path.GetFullPath(workingDirectory)
            : ShellRunnerService.GetDefaultWorkingDirectory();

        _terminalCounter++;
        string tabId = $"terminal.session.{_terminalCounter}";
        string title = !string.IsNullOrWhiteSpace(customTitle)
            ? customTitle
            : _terminalCounter == 1
                ? $"Terminal · {GetFolderDisplayName(resolvedDir)}"
                : $"Terminal {_terminalCounter} · {GetFolderDisplayName(resolvedDir)}";

        TerminalTabView view = CreateTrackedTerminalView(tabId, resolvedDir, shell);

        _context.Workbench.OpenTab(new TabDescriptor
        {
            Id = tabId,
            Title = title,
            Tooltip = resolvedDir,
            IconGlyph = "\uE756",
            ContentFactory = () => view,
            CanClose = true,
            ReuseExisting = false,
            ExtensionId = ExtensionId
        });

        return view;
    }

    private void OpenSystemInspectorTab(bool inSplit)
    {
        if (_context is null)
        {
            return;
        }

        var descriptor = new TabDescriptor
        {
            Id = SystemInspectorTabId,
            Title = "Processes & Ports",
            Tooltip = "Live Windows Processes & Active Listening TCP/UDP Ports Inspector",
            IconGlyph = "\uE9D9",
            ContentFactory = () =>
            {
                _inspectorView?.DisposeTimers();
                _inspectorView = new SystemInspectorTabView(
                    _context,
                    _systemMetrics,
                    onSnapshotRefreshed: snapshot =>
                    {
                        UpdateStatusBar(snapshot);
                        _sidebarView?.UpdateSnapshot(snapshot);
                    },
                    onOpenNewTerminal: () => OpenNewTerminalTab(workingDirectory: null));
                return _inspectorView;
            },
            CanClose = true,
            ReuseExisting = true,
            ExtensionId = ExtensionId
        };

        if (inSplit)
        {
            _context.Workbench.OpenTabInSplit(descriptor);
        }
        else
        {
            _context.Workbench.OpenTab(descriptor);
        }

        if (_inspectorView is not null)
        {
            _ = _inspectorView.RefreshAsync();
        }
    }

    private async Task HandleOpenInFolderAsync(object? argument)
    {
        if (_context is null)
        {
            return;
        }

        string? targetFolder = null;
        if (argument is string rawPath && !string.IsNullOrWhiteSpace(rawPath))
        {
            string trimmed = rawPath.Trim();
            if (Directory.Exists(trimmed))
            {
                targetFolder = Path.GetFullPath(trimmed);
            }
            else if (File.Exists(trimmed))
            {
                targetFolder = Path.GetDirectoryName(Path.GetFullPath(trimmed));
            }
            else
            {
                _context.Workbench.ShowNotification(
                    "Folder Not Found",
                    $"Could not open terminal in '{trimmed}' because the path does not exist.",
                    NotificationLevel.Warning);
                return;
            }
        }
        else
        {
            targetFolder = await RunOnUiThreadAsync(PickFolderAsync);
            if (string.IsNullOrWhiteSpace(targetFolder))
            {
                return;
            }
        }

        if (string.IsNullOrWhiteSpace(targetFolder))
        {
            return;
        }

        string resolvedFolder = targetFolder;
        await RunOnUiThreadAsync(() =>
        {
            OpenNewTerminalTab(resolvedFolder, ShellKind.PowerShell, $"Terminal · {GetFolderDisplayName(resolvedFolder)}");
            return Task.CompletedTask;
        });
    }

    private async Task<string?> PickFolderAsync()
    {
        if (_context is null)
        {
            return null;
        }

        try
        {
            var picker = new FolderPicker
            {
                SuggestedStartLocation = PickerLocationId.ComputerFolder
            };
            picker.FileTypeFilter.Add("*");

            if (_context.MainWindowHandle != IntPtr.Zero)
            {
                InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);
            }

            StorageFolder? folder = await picker.PickSingleFolderAsync();
            return folder?.Path;
        }
        catch (Exception ex)
        {
            _context.Logger.Error("TerminalRunner", "Folder picker failed.", ex);
            _context.Workbench.ShowNotification("Folder Picker Error", ex.Message, NotificationLevel.Error);
            return null;
        }
    }

    private Task HandleRunTaskCommandAsync(object? argument)
    {
        if (_context is null)
        {
            return Task.CompletedTask;
        }

        SavedTaskDefinition? resolvedTask = null;

        if (argument is SavedTaskDefinition directTask)
        {
            resolvedTask = directTask;
        }
        else if (argument is string textArg && !string.IsNullOrWhiteSpace(textArg))
        {
            resolvedTask = SavedTaskManager.FindById(GetAllTasks(), textArg);
            if (resolvedTask is null)
            {
                resolvedTask = new SavedTaskDefinition
                {
                    Id = "adhoc.command",
                    Name = "Command",
                    Command = textArg.Trim(),
                    Shell = ShellKind.PowerShell
                };
            }
        }
        else
        {
            resolvedTask = SavedTaskPresets.All[0];
        }

        return RunOnUiThreadAsync(() => RunTaskOnUiAsync(resolvedTask));
    }

    private async Task RunTaskOnUiAsync(SavedTaskDefinition task)
    {
        if (_context is null || task is null || string.IsNullOrWhiteSpace(task.Command))
        {
            return;
        }

        TerminalTabView? targetView = TryGetReusableActiveTerminalTab();
        if (targetView is not null && !string.IsNullOrEmpty(_activeTerminalTabId))
        {
            _context.Workbench.FocusTab(_activeTerminalTabId);
        }
        else
        {
            string? initialDir = !string.IsNullOrWhiteSpace(task.WorkingDirectory) && Directory.Exists(task.WorkingDirectory)
                ? task.WorkingDirectory
                : null;
            targetView = OpenNewTerminalTab(initialDir, task.Shell, $"Terminal · {task.Name}");
        }

        await targetView.RunExternalCommandAsync(task.Command, task.Shell, task.WorkingDirectory);
    }

    private TerminalTabView? TryGetReusableActiveTerminalTab()
    {
        if (_context is null)
        {
            return null;
        }

        HashSet<string> openTabIds = new(_context.Workbench.GetOpenTabIds(), StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrEmpty(_activeTerminalTabId) &&
            openTabIds.Contains(_activeTerminalTabId) &&
            _terminalTabs.TryGetValue(_activeTerminalTabId, out TerminalTabView? activeView) &&
            !activeView.IsRunning)
        {
            return activeView;
        }

        foreach (KeyValuePair<string, TerminalTabView> pair in _terminalTabs)
        {
            if (openTabIds.Contains(pair.Key) && !pair.Value.IsRunning)
            {
                _activeTerminalTabId = pair.Key;
                return pair.Value;
            }
        }

        return null;
    }

    private bool HandleAddUserTask(SavedTaskDefinition task)
    {
        if (_context is null || task is null)
        {
            return false;
        }

        _userTasks.Add(task);
        PersistUserTasks();
        _sidebarView?.SetTasks(GetAllTasks());
        _context.Workbench.ShowNotification("Task Saved", $"Saved task '{task.Name}'.", NotificationLevel.Success);
        return true;
    }

    private void HandleDeleteUserTask(string taskId)
    {
        if (_context is null || string.IsNullOrWhiteSpace(taskId))
        {
            return;
        }

        int removed = _userTasks.RemoveAll(t => string.Equals(t.Id, taskId, StringComparison.OrdinalIgnoreCase));
        if (removed > 0)
        {
            PersistUserTasks();
            _sidebarView?.SetTasks(GetAllTasks());
            _context.Workbench.ShowNotification("Task Removed", "Deleted custom saved task.", NotificationLevel.Info);
        }
    }

    private IReadOnlyList<SavedTaskDefinition> GetAllTasks() => SavedTaskManager.MergeWithPresets(_userTasks);

    private void LoadUserTasks()
    {
        _userTasks.Clear();
        if (_context is null)
        {
            return;
        }

        try
        {
            List<SavedTaskDefinition>? stored = _context.Settings.Get<List<SavedTaskDefinition>>(ExtensionId, SettingSavedTasks, null);
            if (stored is not null)
            {
                foreach (SavedTaskDefinition task in stored)
                {
                    if (task is not null && !string.IsNullOrWhiteSpace(task.Name) && !string.IsNullOrWhiteSpace(task.Command))
                    {
                        _userTasks.Add(task);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _context.Logger.Warning("TerminalRunner", $"Could not restore saved tasks from settings: {ex.Message}");
        }
    }

    private void PersistUserTasks()
    {
        if (_context is null)
        {
            return;
        }

        try
        {
            _context.Settings.Set(ExtensionId, SettingSavedTasks, _userTasks.ToList());
        }
        catch (Exception ex)
        {
            _context.Logger.Error("TerminalRunner", "Failed to persist saved tasks.", ex);
        }
    }

    private void OnStatusBarTimerTick(object? state)
    {
        if (_disposed || _context is null)
        {
            return;
        }

        if (Interlocked.Exchange(ref _statusRefreshInFlight, 1) == 1)
        {
            return;
        }

        try
        {
            SystemSnapshot snapshot = _systemMetrics.GetSystemSnapshot();
            if (_disposed || _context is null)
            {
                return;
            }

            _context.Workbench.DispatchOnUIThread(() =>
            {
                if (_disposed || _context is null)
                {
                    return;
                }

                UpdateStatusBar(snapshot);
            });
        }
        catch
        {
            // Ignore transient metric collection failures during background tick.
        }
        finally
        {
            Interlocked.Exchange(ref _statusRefreshInFlight, 0);
        }
    }

    private void UpdateStatusBar(SystemSnapshot snapshot)
    {
        if (_disposed || _context is null || snapshot is null)
        {
            return;
        }

        string usedFormatted = SystemMetricsService.FormatMemoryMb(snapshot.UsedMemoryMb);
        string totalFormatted = SystemMetricsService.FormatMemoryMb(snapshot.TotalMemoryMb);
        string uptimeFormatted = SystemMetricsService.FormatUptime(snapshot.Uptime);

        _context.Workbench.SetStatusBarItem(new StatusBarItem
        {
            Id = StatusBarItemId,
            Text = $"RAM {snapshot.MemoryUsagePercent:F0}% · {snapshot.ProcessCount} procs",
            Tooltip = $"{snapshot.MachineName} ({snapshot.ProcessorCount} cores)\nMemory: {usedFormatted} / {totalFormatted} ({snapshot.MemoryUsagePercent:F1}%)\nProcesses: {snapshot.ProcessCount} · Uptime: {uptimeFormatted}\nClick to open Processes & Ports Inspector",
            Alignment = StatusBarAlignment.Right,
            Priority = 50,
            CommandId = CmdOpenSystemInspector,
            ExtensionId = ExtensionId
        });
    }

    private static string GetFolderDisplayName(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return "Shell";
        }

        string trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string name = Path.GetFileName(trimmed);
        return string.IsNullOrWhiteSpace(name) ? path : name;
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
