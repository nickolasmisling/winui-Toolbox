using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Toolbox.Contracts;
using Toolbox.Extension.PowerRename.Core;
using Toolbox.Extension.PowerRename.UI;

namespace Toolbox.Extension.PowerRename;

/// <summary>
/// Dynamically loaded WinUI Toolbox Extension #20: PowerRename &amp; Batch File Toolkit.
/// </summary>
public sealed class PowerRenameExtension : IToolboxExtension
{
    public const string ExtensionId = "toolbox.power-rename";
    public const string ActivityId = "toolbox.power-rename.activity";
    public const string StatusBarItemId = "toolbox.power-rename.status";

    public const string CmdOpenWorkspace = "powerRename.openWorkspace";
    public const string CmdOpenFolder = "powerRename.openFolder";

    public const string FileActionFolder = "toolbox.power-rename.action.folder";
    public const string FileActionMultiSelect = "toolbox.power-rename.action.multi";

    private const string RecentFoldersKey = "recentFolders";
    private const int MaxRecentFolders = 8;

    private readonly PowerRenameEngine _engine = new();
    private IExtensionContext? _context;
    private PowerRenameSidebarView? _sidebar;
    private PowerRenameTabView? _activeTab;
    private string? _activeTabId;
    private int _tabCounter;

    public void Activate(IExtensionContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));

        // 1. Activity Bar (Order 200, Rename/Edit-list icon \uE8AC)
        context.Workbench.RegisterActivityBarItem(new ActivityBarContribution
        {
            Id = ActivityId,
            Title = "PowerRename",
            IconGlyph = "\uE8AC",
            Order = 200,
            ExtensionId = ExtensionId,
            CreateSidebarView = CreateSidebarView,
            CreateDefaultMainView = CreateDefaultMainView,
            DefaultCommandId = CmdOpenWorkspace
        });

        // 2. Commands
        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenWorkspace,
                Title = "Open PowerRename Workspace",
                Category = "PowerRename",
                IconGlyph = "\uE8AC",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                OpenOrFocusWorkspaceTab();
                return Task.CompletedTask;
            }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenFolder,
                Title = "Batch Rename Folder in PowerRename",
                Category = "PowerRename",
                IconGlyph = "\uE8AC",
                ExtensionId = ExtensionId
            },
            HandleOpenFolderCommandAsync);

        // 3. Dynamic File Context Actions
        context.FileActions.RegisterFileAction(new FileActionContribution
        {
            Id = FileActionFolder,
            Title = "Batch Rename in PowerRename",
            IconGlyph = "\uE8AC",
            Extensions = ["folder"],
            CommandId = CmdOpenFolder,
            Priority = 80,
            Category = "PowerRename",
            SupportsMultiSelect = false,
            ExtensionId = ExtensionId
        });

        context.FileActions.RegisterFileAction(new FileActionContribution
        {
            Id = FileActionMultiSelect,
            Title = "Batch Rename Selected",
            IconGlyph = "\uE8AC",
            Extensions = ["*"],
            CommandId = CmdOpenFolder,
            Priority = 65,
            Category = "PowerRename",
            SupportsMultiSelect = true,
            ExtensionId = ExtensionId
        });

        // 4. Initial Status Bar
        UpdateStatusBar("PowerRename: Ready");
        context.Logger.Info("PowerRename", "Activated PowerRename & Batch File Toolkit extension.");
    }

    public void Deactivate()
    {
        if (_context is not null)
        {
            _context.Workbench.RemoveStatusBarItem(StatusBarItemId);
            _context.FileActions.UnregisterByExtension(ExtensionId);
            _context.Logger.Info("PowerRename", "Deactivated PowerRename extension.");
        }

        _sidebar = null;
        _activeTab = null;
        _activeTabId = null;
        _context = null;
    }

    private UIElement CreateSidebarView()
    {
        _sidebar = new PowerRenameSidebarView(
            onOpenWorkspace: () => OpenOrFocusWorkspaceTab(),
            onBrowseFolder: () =>
            {
                PowerRenameTabView tab = OpenOrFocusWorkspaceTab();
                _ = tab.BrowseAndLoadFolderAsync();
            },
            onUndoLastBatch: () =>
            {
                PowerRenameTabView tab = OpenOrFocusWorkspaceTab();
                tab.UndoLastBatch();
            },
            onPresetSelected: preset =>
            {
                PowerRenameTabView tab = OpenOrFocusWorkspaceTab();
                tab.ApplyPreset(preset);
            },
            onRecentFolderSelected: folder =>
            {
                PowerRenameTabView tab = OpenOrFocusWorkspaceTab();
                tab.LoadFolder(folder);
            },
            getRecentFolders: GetRecentFolders,
            getUndoCount: () => _engine.UndoCount);

        return _sidebar;
    }

    private UIElement CreateDefaultMainView()
    {
        if (_context is null)
        {
            throw new InvalidOperationException("Extension has not been activated.");
        }

        var view = new PowerRenameTabView(
            _context,
            _engine,
            UpdateStatusBar,
            RecordRecentFolder,
            () => _sidebar?.RefreshAll());

        _activeTab = view;
        return view;
    }

    private PowerRenameTabView OpenOrFocusWorkspaceTab()
    {
        if (_context is null)
        {
            throw new InvalidOperationException("Extension has not been activated.");
        }

        if (_activeTab is not null && !string.IsNullOrEmpty(_activeTabId))
        {
            IReadOnlyList<string> openTabs = _context.Workbench.GetOpenTabIds();
            if (openTabs.Contains(_activeTabId, StringComparer.Ordinal))
            {
                _context.Workbench.FocusTab(_activeTabId);
                return _activeTab;
            }
        }

        _tabCounter++;
        string tabId = $"powerRename.tab.{_tabCounter}";
        var view = new PowerRenameTabView(
            _context,
            _engine,
            UpdateStatusBar,
            RecordRecentFolder,
            () => _sidebar?.RefreshAll());

        _activeTab = view;
        _activeTabId = tabId;

        _context.Workbench.OpenTab(new TabDescriptor
        {
            Id = tabId,
            Title = _tabCounter == 1 ? "PowerRename" : $"PowerRename {_tabCounter}",
            Tooltip = "PowerRename & Batch File Toolkit",
            IconGlyph = "\uE8AC",
            ExtensionId = ExtensionId,
            ContentFactory = () => view,
            CanClose = true,
            ReuseExisting = false
        });

        return view;
    }

    private async Task HandleOpenFolderCommandAsync(object? argument)
    {
        if (_context is null)
        {
            return;
        }

        string? folderPath = null;
        List<string>? preselectedPaths = null;

        if (argument is string single && !string.IsNullOrWhiteSpace(single))
        {
            if (Directory.Exists(single))
            {
                folderPath = single;
            }
            else if (File.Exists(single))
            {
                folderPath = Path.GetDirectoryName(single);
                preselectedPaths = [single];
            }
        }
        else if (argument is IEnumerable<string> many)
        {
            var list = many.Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
            if (list.Count == 1 && Directory.Exists(list[0]))
            {
                folderPath = list[0];
            }
            else if (list.Count > 0)
            {
                string first = list[0];
                folderPath = Directory.Exists(first) ? Path.GetDirectoryName(first) : Path.GetDirectoryName(first);
                preselectedPaths = list;
            }
        }

        await RunOnUiThreadAsync(async () =>
        {
            PowerRenameTabView tab = OpenOrFocusWorkspaceTab();
            if (!string.IsNullOrWhiteSpace(folderPath))
            {
                tab.LoadFolder(folderPath, preselectedPaths);
            }
            else
            {
                await tab.BrowseAndLoadFolderAsync();
            }
        });
    }

    private IReadOnlyList<string> GetRecentFolders()
    {
        if (_context is null)
        {
            return Array.Empty<string>();
        }

        List<string>? saved = _context.Settings.Get<List<string>>(ExtensionId, RecentFoldersKey);
        return saved is null ? Array.Empty<string>() : saved;
    }

    private void RecordRecentFolder(string folder)
    {
        if (_context is null || string.IsNullOrWhiteSpace(folder))
        {
            return;
        }

        var list = GetRecentFolders().ToList();
        list.RemoveAll(f => string.Equals(f, folder, StringComparison.OrdinalIgnoreCase));
        list.Insert(0, folder);
        if (list.Count > MaxRecentFolders)
        {
            list.RemoveRange(MaxRecentFolders, list.Count - MaxRecentFolders);
        }

        _context.Settings.Set(ExtensionId, RecentFoldersKey, list);
        _sidebar?.RefreshAll();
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
            Tooltip = "PowerRename & Batch File Toolkit",
            Alignment = StatusBarAlignment.Right,
            Priority = 60,
            CommandId = CmdOpenWorkspace,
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
