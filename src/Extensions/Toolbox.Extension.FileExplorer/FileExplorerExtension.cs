#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Toolbox.Contracts;
using Toolbox.Extension.FileExplorer.Core;
using Toolbox.Extension.FileExplorer.UI;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Toolbox.Extension.FileExplorer;

public sealed class FileExplorerExtension : IToolboxExtension
{
    public const string ExtensionId = "toolbox.file-explorer";
    public const string ActivityBarId = "toolbox.file-explorer.activity";
    public const string ExplorerTabId = "toolbox.file-explorer.main-tab";
    public const string StatusBarItemId = "toolbox.file-explorer.status";

    public const string CommandOpenTab = "fileExplorer.openTab";
    public const string CommandOpenFolder = "fileExplorer.openFolder";
    public const string CommandRefresh = "fileExplorer.refresh";
    public const string CommandFindInFiles = "fileExplorer.findInFiles";
    public const string CommandDiskAnalyzer = "fileExplorer.diskAnalyzer";
    public const string CommandComputeHash = "fileExplorer.computeHash";
    public const string CommandOpenInSplit = "fileExplorer.openInSplit";

    private const string SettingLastDirectory = "lastDirectory";
    private const string SettingPinnedFolders = "pinnedFolders";

    private readonly FileSystemService _fileSystem = new();
    private readonly FileSearchService _searchService = new();
    private readonly DiskAnalyzerService _diskAnalyzer = new();
    private readonly FileOperationsService _operations = new();

    private readonly List<FileExplorerTabView> _tabViews = new();
    private List<PinnedFolderBookmark> _pinnedFolders = new();

    private IExtensionContext? _context;
    private FileExplorerSidebarView? _sidebarView;
    private FileExplorerTabView? _activeTabView;
    private string _currentDirectory = string.Empty;
    private FileClipboardState _clipboardState = FileClipboardState.Empty;
    private int _splitTabCounter;

    public event Action? ClipboardStateChanged;

    public event Action? PinnedFoldersChanged;

    internal FileSystemService FileSystem => _fileSystem;

    internal FileSearchService SearchService => _searchService;

    internal DiskAnalyzerService DiskAnalyzer => _diskAnalyzer;

    internal FileOperationsService Operations => _operations;

    internal FileClipboardState ClipboardState => _clipboardState;

    public void Activate(IExtensionContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _currentDirectory = ResolveInitialDirectory(context);
        _pinnedFolders = LoadPinnedFolders(context);

        RegisterCommands(context);
        RegisterActivityBar(context);

        var initialListing = _fileSystem.ListDirectory(_currentDirectory);
        UpdateStatusBar(_currentDirectory, initialListing.Entries.Count);

        context.Logger.Info("FileExplorer", $"Activated File Explorer v2 extension (root: {_currentDirectory}, {_pinnedFolders.Count} pinned folders).");
    }

    public void Deactivate()
    {
        _sidebarView?.DetachFromExtension();
        foreach (var tab in _tabViews.ToList())
        {
            tab.DetachFromExtension();
        }

        ClipboardStateChanged = null;
        PinnedFoldersChanged = null;

        if (_context is not null)
        {
            try
            {
                _context.Workbench.RemoveStatusBarItem(StatusBarItemId);
                _context.Logger.Info("FileExplorer", "Deactivated File Explorer extension.");
            }
            catch
            {
                // Ignore cleanup exceptions on shutdown/reload.
            }
        }

        _tabViews.Clear();
        _sidebarView = null;
        _activeTabView = null;
        _context = null;
    }

    internal void OpenExplorerTab(string? directoryPath = null, string? selectFilePath = null, int? highlightLine = null)
    {
        if (_context is null)
        {
            return;
        }

        var targetDir = ResolveValidDirectory(directoryPath) ?? _currentDirectory;
        _currentDirectory = targetDir;
        SaveLastDirectory(targetDir);

        var createdNew = false;

        _context.Workbench.OpenTab(new TabDescriptor
        {
            Id = ExplorerTabId,
            Title = FormatTabTitle(targetDir, isDirty: false),
            Tooltip = targetDir,
            IconGlyph = "\uE8B7",
            CanClose = true,
            ReuseExisting = true,
            ExtensionId = ExtensionId,
            ContentFactory = () =>
            {
                createdNew = true;
                return CreateExplorerTabView(ExplorerTabId, targetDir, selectFilePath, highlightLine);
            }
        });

        // If the tab already existed and was reused, navigate the active instance to the requested location.
        if (!createdNew && _activeTabView is not null)
        {
            var sameDir = string.Equals(_activeTabView.CurrentDirectory, targetDir, StringComparison.OrdinalIgnoreCase);
            if (!sameDir || !string.IsNullOrEmpty(selectFilePath) || highlightLine.HasValue)
            {
                _activeTabView.NavigateTo(targetDir, addToHistory: !sameDir, selectFilePath: selectFilePath, highlightLine: highlightLine);
            }
        }
    }

    internal void OpenExplorerTabInSplit(string? directoryPath = null, string? selectFilePath = null, int? highlightLine = null)
    {
        if (_context is null)
        {
            return;
        }

        var targetDir = ResolveValidDirectory(directoryPath) ?? _currentDirectory;
        var splitTabId = $"{ExplorerTabId}.split.{++_splitTabCounter}";

        _context.Workbench.OpenTabInSplit(new TabDescriptor
        {
            Id = splitTabId,
            Title = FormatTabTitle(targetDir, isDirty: false),
            Tooltip = targetDir,
            IconGlyph = "\uE8B7",
            CanClose = true,
            ReuseExisting = false,
            ExtensionId = ExtensionId,
            ContentFactory = () => CreateExplorerTabView(splitTabId, targetDir, selectFilePath, highlightLine)
        });
    }

    internal void UpdateTabTitleForView(FileExplorerTabView tabView, string directoryPath, bool isDirty)
    {
        if (_context is null || string.IsNullOrWhiteSpace(tabView.TabId))
        {
            return;
        }

        try
        {
            _context.Workbench.UpdateTabTitle(
                tabView.TabId,
                FormatTabTitle(directoryPath, isDirty),
                directoryPath);
        }
        catch
        {
            // Safe fallback if tab was already closed.
        }
    }

    internal async Task PickAndOpenFolderAsync()
    {
        if (_context is null)
        {
            return;
        }

        if (_context.MainWindowHandle == IntPtr.Zero)
        {
            _context.Workbench.ShowNotification(
                "Folder Picker Unavailable",
                "Main window handle is not initialized.",
                NotificationLevel.Warning);
            return;
        }

        try
        {
            var picker = new FolderPicker
            {
                SuggestedStartLocation = PickerLocationId.ComputerFolder
            };
            picker.FileTypeFilter.Add("*");
            InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);

            var folder = await picker.PickSingleFolderAsync();
            if (folder is null || string.IsNullOrWhiteSpace(folder.Path))
            {
                return;
            }

            var pickedPath = FileSystemService.NormalizePath(folder.Path);
            _currentDirectory = pickedPath;
            SaveLastDirectory(pickedPath);

            _sidebarView?.SetRootDirectory(pickedPath);
            OpenExplorerTab(pickedPath);
            _context.Workbench.OpenSidebar(ActivityBarId);
        }
        catch (Exception ex)
        {
            _context.Logger.Error("FileExplorer", "Failed to pick folder.", ex);
            _context.Workbench.ShowNotification("Open Folder Failed", ex.Message, NotificationLevel.Error);
        }
    }

    internal void RefreshAllViews()
    {
        _sidebarView?.Refresh();
        foreach (var tab in _tabViews.ToList())
        {
            tab.Refresh();
        }
    }

    internal void RefreshSidebarOnly()
    {
        _sidebarView?.Refresh();
    }

    internal void UpdateCurrentLocation(string directoryPath, int itemCount)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            return;
        }

        _currentDirectory = FileSystemService.NormalizePath(directoryPath);
        SaveLastDirectory(_currentDirectory);
        UpdateStatusBar(_currentDirectory, itemCount);
    }

    // ============================================================
    // BOOKMARKS / PINNED FOLDERS
    // ============================================================

    internal IReadOnlyList<PinnedFolderBookmark> GetPinnedBookmarks()
    {
        return _pinnedFolders
            .Where(b => Directory.Exists(b.FullPath))
            .ToList();
    }

    internal bool IsFolderPinned(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var normalized = FileSystemService.NormalizePath(path);
        return _pinnedFolders.Any(b => string.Equals(b.FullPath, normalized, StringComparison.OrdinalIgnoreCase));
    }

    internal bool TogglePinFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var normalized = FileSystemService.NormalizePath(path);
        if (!Directory.Exists(normalized))
        {
            return false;
        }

        var existingIdx = _pinnedFolders.FindIndex(b =>
            string.Equals(b.FullPath, normalized, StringComparison.OrdinalIgnoreCase));

        bool pinnedNow;
        if (existingIdx >= 0)
        {
            _pinnedFolders.RemoveAt(existingIdx);
            pinnedNow = false;
            _context?.Workbench.ShowNotification("Folder Unpinned", normalized, NotificationLevel.Info);
        }
        else
        {
            var name = Path.GetFileName(normalized.TrimEnd('\\'));
            if (string.IsNullOrWhiteSpace(name))
            {
                name = normalized;
            }

            _pinnedFolders.Add(new PinnedFolderBookmark(name, normalized));
            pinnedNow = true;
            _context?.Workbench.ShowNotification("Folder Pinned", $"{name} added to Pinned Folders.", NotificationLevel.Success);
        }

        SavePinnedFolders();
        PinnedFoldersChanged?.Invoke();
        return pinnedNow;
    }

    internal void UnpinFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        var normalized = FileSystemService.NormalizePath(path);
        if (_pinnedFolders.RemoveAll(b => string.Equals(b.FullPath, normalized, StringComparison.OrdinalIgnoreCase)) > 0)
        {
            SavePinnedFolders();
            PinnedFoldersChanged?.Invoke();
        }
    }

    // ============================================================
    // FILE CLIPBOARD (COPY / CUT / PASTE)
    // ============================================================

    internal void SetFileClipboard(FileClipboardMode mode, IEnumerable<string> paths)
    {
        var list = paths
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(FileSystemService.NormalizePath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (mode == FileClipboardMode.None || list.Count == 0)
        {
            _clipboardState = FileClipboardState.Empty;
        }
        else
        {
            _clipboardState = new FileClipboardState(mode, list);
            var verb = mode == FileClipboardMode.Cut ? "Cut" : "Copied";
            var summary = list.Count == 1 ? Path.GetFileName(list[0]) : $"{list.Count} items";
            _context?.Workbench.ShowNotification($"File {verb}", $"{summary} ready to paste.", NotificationLevel.Info);
        }

        ClipboardStateChanged?.Invoke();
    }

    internal IReadOnlyList<FileEntryItem> PasteClipboardInto(string destinationDirectory)
    {
        if (!_clipboardState.HasItems || _context is null)
        {
            return Array.Empty<FileEntryItem>();
        }

        try
        {
            var result = _clipboardState.Mode == FileClipboardMode.Cut
                ? _operations.MoveEntries(_clipboardState.Paths, destinationDirectory)
                : _operations.CopyEntries(_clipboardState.Paths, destinationDirectory);

            var actionLabel = _clipboardState.Mode == FileClipboardMode.Cut ? "Moved" : "Copied";
            if (_clipboardState.Mode == FileClipboardMode.Cut)
            {
                _clipboardState = FileClipboardState.Empty;
                ClipboardStateChanged?.Invoke();
            }

            _context.Workbench.ShowNotification(
                $"Paste Complete",
                $"{actionLabel} {result.Count} item(s) into {destinationDirectory}.",
                NotificationLevel.Success);

            RefreshAllViews();
            return result;
        }
        catch (Exception ex)
        {
            _context.Logger.Error("FileExplorer", $"Paste failed into '{destinationDirectory}'.", ex);
            _context.Workbench.ShowNotification("Paste Failed", ex.Message, NotificationLevel.Error);
            return Array.Empty<FileEntryItem>();
        }
    }

    // ============================================================
    // DYNAMIC CROSS-EXTENSION FILE ACTIONS & UTILITIES
    // ============================================================

    internal IReadOnlyList<FileActionContribution> GetDynamicFileActions(string path, bool isDirectory)
    {
        if (_context?.FileActions is null || string.IsNullOrWhiteSpace(path))
        {
            return Array.Empty<FileActionContribution>();
        }

        try
        {
            return _context.FileActions.GetActionsForPath(path, isDirectory);
        }
        catch (Exception ex)
        {
            _context.Logger.Warning("FileExplorer", $"FileActions lookup failed: {ex.Message}");
            return Array.Empty<FileActionContribution>();
        }
    }

    internal IReadOnlyList<FileActionContribution> GetDynamicMultiSelectActions(IReadOnlyList<string> paths)
    {
        if (_context?.FileActions is null || paths.Count < 2)
        {
            return Array.Empty<FileActionContribution>();
        }

        try
        {
            return _context.FileActions.GetMultiSelectActions(paths);
        }
        catch (Exception ex)
        {
            _context.Logger.Warning("FileExplorer", $"Multi-select FileActions lookup failed: {ex.Message}");
            return Array.Empty<FileActionContribution>();
        }
    }

    internal async Task ExecuteFileActionAsync(FileActionContribution action, string targetPath)
    {
        if (_context is null || string.IsNullOrWhiteSpace(action.CommandId))
        {
            return;
        }

        if (!_context.Commands.HasCommand(action.CommandId))
        {
            _context.Workbench.ShowNotification(
                "Action Unavailable",
                $"Command '{action.CommandId}' for \"{action.Title}\" is not registered.",
                NotificationLevel.Warning);
            return;
        }

        try
        {
            _context.Logger.Info("FileExplorer", $"Executing dynamic file action '{action.Id}' ({action.CommandId}) on '{targetPath}'.");
            await _context.Commands.ExecuteCommandAsync(action.CommandId, targetPath);
        }
        catch (Exception ex)
        {
            _context.Logger.Error("FileExplorer", $"Dynamic file action '{action.Title}' failed.", ex);
            _context.Workbench.ShowNotification($"{action.Title} Failed", ex.Message, NotificationLevel.Error);
        }
    }

    internal async Task ExecuteMultiSelectFileActionAsync(FileActionContribution action, IReadOnlyList<string> targetPaths)
    {
        if (_context is null || string.IsNullOrWhiteSpace(action.CommandId))
        {
            return;
        }

        if (!_context.Commands.HasCommand(action.CommandId))
        {
            _context.Workbench.ShowNotification(
                "Action Unavailable",
                $"Command '{action.CommandId}' for \"{action.Title}\" is not registered.",
                NotificationLevel.Warning);
            return;
        }

        try
        {
            _context.Logger.Info("FileExplorer", $"Executing multi-select action '{action.Id}' ({action.CommandId}) on {targetPaths.Count} items.");
            await _context.Commands.ExecuteCommandAsync(action.CommandId, targetPaths.ToArray());
        }
        catch (Exception ex)
        {
            _context.Logger.Error("FileExplorer", $"Multi-select action '{action.Title}' failed.", ex);
            _context.Workbench.ShowNotification($"{action.Title} Failed", ex.Message, NotificationLevel.Error);
        }
    }

    internal void CopyTextToClipboard(string text, string title = "Copied", string? message = null)
    {
        if (_context is null)
        {
            return;
        }

        try
        {
            _context.Workbench.CopyToClipboard(text);
            // Also ensure clipboard is populated if a mock host uses the default no-op method.
            UiThemeHelper.CopyToClipboard(text);
            _context.Workbench.ShowNotification(title, message ?? text, NotificationLevel.Success);
        }
        catch
        {
            if (UiThemeHelper.CopyToClipboard(text))
            {
                _context.Workbench.ShowNotification(title, message ?? text, NotificationLevel.Success);
            }
            else
            {
                _context.Workbench.ShowNotification("Clipboard Error", "Unable to copy text to clipboard.", NotificationLevel.Error);
            }
        }
    }

    internal void CopyPathToClipboard(string path) => CopyTextToClipboard(path, "Path Copied", path);

    internal void RevealInExplorer(string path)
    {
        if (_context is null)
        {
            return;
        }

        try
        {
            if (!_fileSystem.RevealInExplorer(path))
            {
                _context.Workbench.ShowNotification("Reveal Failed", $"Path no longer exists: {path}", NotificationLevel.Warning);
            }
        }
        catch (Exception ex)
        {
            _context.Logger.Error("FileExplorer", $"Failed to reveal '{path}' in Windows Explorer.", ex);
            _context.Workbench.ShowNotification("Reveal Failed", ex.Message, NotificationLevel.Error);
        }
    }

    internal void OpenInDefaultApp(string path)
    {
        if (_context is null)
        {
            return;
        }

        try
        {
            if (!_fileSystem.OpenInDefaultApp(path))
            {
                _context.Workbench.ShowNotification("Open Failed", $"Path no longer exists: {path}", NotificationLevel.Warning);
            }
        }
        catch (Exception ex)
        {
            _context.Logger.Error("FileExplorer", $"Failed to open '{path}' in default application.", ex);
            _context.Workbench.ShowNotification("Open Failed", ex.Message, NotificationLevel.Error);
        }
    }

    internal async Task ShowHashInspectorAsync(FrameworkElement? host, string? filePath)
    {
        if (_context is null)
        {
            return;
        }

        var target = filePath;
        if (string.IsNullOrWhiteSpace(target))
        {
            target = _activeTabView?.PrimarySelectedFilePath;
        }

        if (string.IsNullOrWhiteSpace(target) || !File.Exists(target))
        {
            _context.Workbench.ShowNotification(
                "Select a File",
                "Select a file in File Explorer to inspect its MD5 / SHA-1 / SHA-256 / SHA-512 checksums.",
                NotificationLevel.Info);
            return;
        }

        var dialogHost = host ?? (FrameworkElement?)_activeTabView ?? _sidebarView;
        if (dialogHost?.XamlRoot is null)
        {
            // Fallback when invoked without an active visual host: compute and show SHA-256 notification.
            var result = await _operations.ComputeFileHashesAsync(target);
            if (result.Success)
            {
                CopyTextToClipboard(result.Sha256, "SHA-256 Copied", $"{Path.GetFileName(target)}: {result.Sha256}");
            }
            return;
        }

        await FileExplorerDialogs.ShowHashInspectorDialogAsync(
            dialogHost,
            _operations,
            target,
            (alg, hash) => CopyTextToClipboard(hash, $"{alg} Copied", hash));
    }

    internal void UnregisterTabView(FileExplorerTabView view)
    {
        _tabViews.Remove(view);
        if (ReferenceEquals(_activeTabView, view))
        {
            _activeTabView = _tabViews.LastOrDefault();
        }
    }

    // ============================================================
    // REGISTRATION & PRIVATE HELPERS
    // ============================================================

    private void RegisterCommands(IExtensionContext context)
    {
        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CommandOpenTab,
                Title = "Open Full File Explorer",
                Category = "File Explorer",
                ShortcutHint = "Ctrl+Shift+E",
                IconGlyph = "\uE8B7",
                ExtensionId = ExtensionId
            },
            arg =>
            {
                string? targetDir = null;
                string? selectFile = null;

                if (arg is string pathArg && !string.IsNullOrWhiteSpace(pathArg))
                {
                    if (Directory.Exists(pathArg))
                    {
                        targetDir = pathArg;
                    }
                    else if (File.Exists(pathArg))
                    {
                        selectFile = pathArg;
                        targetDir = Path.GetDirectoryName(pathArg);
                    }
                }

                context.Workbench.DispatchOnUIThread(() => OpenExplorerTab(targetDir, selectFile));
                return Task.CompletedTask;
            });

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CommandOpenInSplit,
                Title = "Open File Explorer in Split Pane",
                Category = "File Explorer",
                IconGlyph = "\uE8A0",
                ExtensionId = ExtensionId
            },
            arg =>
            {
                var targetDir = arg is string pathArg && !string.IsNullOrWhiteSpace(pathArg)
                    ? ResolveValidDirectory(pathArg)
                    : _currentDirectory;

                context.Workbench.DispatchOnUIThread(() => OpenExplorerTabInSplit(targetDir));
                return Task.CompletedTask;
            });

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CommandOpenFolder,
                Title = "Open Folder...",
                Category = "File Explorer",
                ShortcutHint = "Ctrl+K Ctrl+O",
                IconGlyph = "\uED25",
                ExtensionId = ExtensionId
            },
            async _ =>
            {
                var tcs = new TaskCompletionSource();
                context.Workbench.DispatchOnUIThread(async () =>
                {
                    try
                    {
                        await PickAndOpenFolderAsync();
                        tcs.TrySetResult();
                    }
                    catch (Exception ex)
                    {
                        tcs.TrySetException(ex);
                    }
                });
                await tcs.Task;
            });

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CommandRefresh,
                Title = "Refresh File Tree",
                Category = "File Explorer",
                ShortcutHint = "F5",
                IconGlyph = "\uE72C",
                ExtensionId = ExtensionId
            },
            _ =>
            {
                context.Workbench.DispatchOnUIThread(RefreshAllViews);
                return Task.CompletedTask;
            });

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CommandFindInFiles,
                Title = "Find in Files...",
                Category = "File Explorer",
                ShortcutHint = "Ctrl+Shift+F",
                IconGlyph = "\uE721",
                ExtensionId = ExtensionId
            },
            arg =>
            {
                var targetRoot = arg is string pathArg && Directory.Exists(pathArg)
                    ? FileSystemService.NormalizePath(pathArg)
                    : _currentDirectory;

                context.Workbench.DispatchOnUIThread(() =>
                {
                    context.Workbench.OpenSidebar(ActivityBarId);
                    _sidebarView?.SwitchToFindMode(targetRoot);
                });
                return Task.CompletedTask;
            });

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CommandDiskAnalyzer,
                Title = "Analyze Folder Disk Usage",
                Category = "File Explorer",
                IconGlyph = "\uE9D2",
                ExtensionId = ExtensionId
            },
            arg =>
            {
                var targetRoot = arg is string pathArg && Directory.Exists(pathArg)
                    ? FileSystemService.NormalizePath(pathArg)
                    : _currentDirectory;

                context.Workbench.DispatchOnUIThread(() =>
                {
                    context.Workbench.OpenSidebar(ActivityBarId);
                    _sidebarView?.SwitchToDiskMode(targetRoot, autoRun: true);
                });
                return Task.CompletedTask;
            });

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CommandComputeHash,
                Title = "Compute File Checksums (MD5 / SHA-256)",
                Category = "File Explorer",
                IconGlyph = "\uE72E",
                ExtensionId = ExtensionId
            },
            async arg =>
            {
                var filePath = arg as string;
                var tcs = new TaskCompletionSource();
                context.Workbench.DispatchOnUIThread(async () =>
                {
                    try
                    {
                        await ShowHashInspectorAsync(null, filePath);
                        tcs.TrySetResult();
                    }
                    catch (Exception ex)
                    {
                        tcs.TrySetException(ex);
                    }
                });
                await tcs.Task;
            });
    }

    private void RegisterActivityBar(IExtensionContext context)
    {
        context.Workbench.RegisterActivityBarItem(new ActivityBarContribution
        {
            Id = ActivityBarId,
            Title = "File Explorer",
            IconGlyph = "\uE8B7",
            Order = 10,
            ExtensionId = ExtensionId,
            CreateSidebarView = CreateSidebarView,
            CreateDefaultMainView = () => CreateExplorerTabView(ExplorerTabId, _currentDirectory, null, null),
            DefaultCommandId = CommandOpenTab
        });
    }

    private UIElement CreateSidebarView()
    {
        if (_context is null)
        {
            throw new InvalidOperationException("Extension has not been activated.");
        }

        _sidebarView?.DetachFromExtension();
        _sidebarView = new FileExplorerSidebarView(this, _fileSystem, _context, _currentDirectory);
        return _sidebarView;
    }

    private UIElement CreateExplorerTabView(
        string tabId,
        string initialDirectory,
        string? initialSelectedFilePath,
        int? highlightLine)
    {
        if (_context is null)
        {
            throw new InvalidOperationException("Extension has not been activated.");
        }

        // Clean up any stale tab view that previously owned this TabId (e.g., closed and reopened).
        for (var i = _tabViews.Count - 1; i >= 0; i--)
        {
            if (string.Equals(_tabViews[i].TabId, tabId, StringComparison.Ordinal))
            {
                _tabViews[i].DetachFromExtension();
                _tabViews.RemoveAt(i);
            }
        }

        var tabView = new FileExplorerTabView(
            this,
            _fileSystem,
            _context,
            tabId,
            initialDirectory,
            initialSelectedFilePath,
            highlightLine);

        _tabViews.Add(tabView);
        _activeTabView = tabView;
        return tabView;
    }

    private void UpdateStatusBar(string directoryPath, int itemCount)
    {
        if (_context is null)
        {
            return;
        }

        var shortPath = ShortenPathForStatusBar(directoryPath, 48);
        var itemLabel = itemCount == 1 ? "1 item" : $"{itemCount:N0} items";

        _context.Workbench.SetStatusBarItem(new StatusBarItem
        {
            Id = StatusBarItemId,
            Text = $"{shortPath} ({itemLabel})",
            Tooltip = $"File Explorer: {directoryPath} ({itemLabel})",
            Alignment = StatusBarAlignment.Left,
            Priority = 10,
            CommandId = CommandOpenTab,
            ExtensionId = ExtensionId
        });
    }

    private List<PinnedFolderBookmark> LoadPinnedFolders(IExtensionContext context)
    {
        try
        {
            var saved = context.Settings.Get<List<PinnedFolderBookmark>>(ExtensionId, SettingPinnedFolders);
            if (saved is { Count: > 0 })
            {
                return saved
                    .Where(b => !string.IsNullOrWhiteSpace(b.FullPath))
                    .GroupBy(b => FileSystemService.NormalizePath(b.FullPath), StringComparer.OrdinalIgnoreCase)
                    .Select(g => new PinnedFolderBookmark(
                        string.IsNullOrWhiteSpace(g.First().Name) ? g.Key : g.First().Name,
                        g.Key))
                    .ToList();
            }
        }
        catch
        {
            // Ignore malformed persisted bookmarks.
        }

        return new List<PinnedFolderBookmark>();
    }

    private void SavePinnedFolders()
    {
        try
        {
            _context?.Settings.Set(ExtensionId, SettingPinnedFolders, _pinnedFolders);
        }
        catch
        {
            // Non-fatal if settings store cannot persist immediately.
        }
    }

    private string ResolveInitialDirectory(IExtensionContext context)
    {
        try
        {
            var saved = context.Settings.Get<string>(ExtensionId, SettingLastDirectory);
            if (!string.IsNullOrWhiteSpace(saved) && Directory.Exists(saved))
            {
                return FileSystemService.NormalizePath(saved);
            }
        }
        catch
        {
            // Ignore corrupt/missing persisted setting.
        }

        if (Directory.Exists(@"C:\projects"))
        {
            return @"C:\projects";
        }

        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(userProfile) && Directory.Exists(userProfile))
        {
            return FileSystemService.NormalizePath(userProfile);
        }

        return @"C:\";
    }

    private static string? ResolveValidDirectory(string? candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return null;
        }

        try
        {
            var normalized = FileSystemService.NormalizePath(candidate);
            if (Directory.Exists(normalized))
            {
                return normalized;
            }

            if (File.Exists(normalized))
            {
                return Path.GetDirectoryName(normalized);
            }
        }
        catch
        {
            // Ignore malformed path.
        }

        return null;
    }

    private void SaveLastDirectory(string directoryPath)
    {
        try
        {
            _context?.Settings.Set(ExtensionId, SettingLastDirectory, directoryPath);
        }
        catch
        {
            // Non-fatal if settings store cannot persist immediately.
        }
    }

    private static string FormatTabTitle(string directoryPath, bool isDirty)
    {
        var leaf = Path.GetFileName(directoryPath.TrimEnd('\\'));
        var baseTitle = string.IsNullOrWhiteSpace(leaf)
            ? $"Explorer ({directoryPath})"
            : $"Explorer — {leaf}";
        return isDirty ? $"• {baseTitle}" : baseTitle;
    }

    private static string ShortenPathForStatusBar(string path, int maxLength)
    {
        if (string.IsNullOrEmpty(path) || path.Length <= maxLength)
        {
            return path;
        }

        var root = Path.GetPathRoot(path) ?? string.Empty;
        var tail = Path.GetFileName(path.TrimEnd('\\'));
        if (string.IsNullOrEmpty(tail))
        {
            return path[..maxLength];
        }

        var candidate = $"{root}…\\{tail}";
        return candidate.Length <= maxLength ? candidate : $"…\\{tail}";
    }
}
