using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Toolbox.Contracts;
using Toolbox.Extension.GitWorkbench.Core;
using Toolbox.Extension.GitWorkbench.UI;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Toolbox.Extension.GitWorkbench;

/// <summary>
/// Dynamically loaded WinUI Toolbox extension (#7) providing Git Workbench:
/// native Git repository inspector, staging &amp; commit workflow, color-coded unified diff viewer,
/// searchable commit history, branch &amp; stash manager, and contributor insights.
/// </summary>
public sealed class GitWorkbenchExtension : IToolboxExtension, IGitWorkbenchController
{
    public const string ExtensionId = "toolbox.git-workbench";
    public const string ActivityId = "toolbox.git-workbench.activity";
    public const string StatusBarItemId = "toolbox.git-workbench.status";
    public const string MainTabId = "toolbox.git-workbench.main";
    public const string OpenFolderFileActionId = "toolbox.git-workbench.open-repo-folder";

    public const string CmdOpenRepo = "gitWorkbench.openRepo";
    public const string CmdRefresh = "gitWorkbench.refresh";
    public const string CmdOpenHistory = "gitWorkbench.openHistory";
    public const string CmdOpenChanges = "gitWorkbench.openChanges";

    private const string TerminalOpenFolderCmd = "terminal.openInFolder";
    private const string FileExplorerOpenTabCmd = "fileExplorer.openTab";
    private const string DevToolsDiffFilesCmd = "devTools.diffFiles";

    private const string SettingLastRepoPath = "lastRepoPath";
    private const string SettingRecentRepos = "recentRepos";
    private const int MaxRecentRepos = 12;

    private readonly GitCliService _gitService = new();
    private readonly List<string> _recentRepos = new();
    private readonly SemaphoreSlim _refreshLock = new(1, 1);

    private IExtensionContext? _context;
    private GitSidebarView? _sidebarView;
    private GitWorkbenchTabView? _mainTabView;
    private GitWorkspaceSnapshot _snapshot = new();
    private List<string> _discoveredRepos = new();
    private volatile bool _disposed;

    public GitCliService GitService => _gitService;

    GitWorkspaceSnapshot IGitWorkbenchController.CurrentSnapshot => _snapshot;

    public bool CanOpenInTerminal => _context?.Commands.HasCommand(TerminalOpenFolderCmd) == true;

    public bool CanRevealInFileExplorer => _context?.Commands.HasCommand(FileExplorerOpenTabCmd) == true;

    public bool CanOpenSideBySideDiff => _context?.Commands.HasCommand(DevToolsDiffFilesCmd) == true;

    public void Activate(IExtensionContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _disposed = false;

        LoadPersistedRepos();

        // 1. Register Activity Bar item (Order 70, Sync/Source Control glyph \uE895).
        context.Workbench.RegisterActivityBarItem(new ActivityBarContribution
        {
            Id = ActivityId,
            Title = "Git Workbench",
            IconGlyph = "\uE895",
            Order = 70,
            CreateSidebarView = CreateSidebarView,
            CreateDefaultMainView = CreateDefaultMainView,
            DefaultCommandId = CmdOpenChanges,
            ExtensionId = ExtensionId
        });

        // 2. Register Commands.
        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenRepo,
                Title = "Open Repository in Git Workbench",
                Category = "Git",
                IconGlyph = "\uE895",
                ExtensionId = ExtensionId
            },
            HandleOpenRepoCommandAsync);

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdRefresh,
                Title = "Refresh Git Status & History",
                Category = "Git",
                IconGlyph = "\uE72C",
                ExtensionId = ExtensionId
            },
            _ => RefreshAllAsync());

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenHistory,
                Title = "Open Git Commit History",
                Category = "Git",
                IconGlyph = "\uE81C",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                OpenMainWorkbench(GitWorkbenchMode.History);
                return Task.CompletedTask;
            }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenChanges,
                Title = "Open Git Changes & Diff",
                Category = "Git",
                IconGlyph = "\uE8AB",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                OpenMainWorkbench(GitWorkbenchMode.Changes);
                return Task.CompletedTask;
            }));

        // 3. Register Dynamic File Context Action for folders ("Open in Git Workbench", priority 75).
        context.FileActions.RegisterFileAction(new FileActionContribution
        {
            Id = OpenFolderFileActionId,
            Title = "Open in Git Workbench",
            IconGlyph = "\uE895",
            Extensions = new[] { "folder" },
            CommandId = CmdOpenRepo,
            Priority = 75,
            Category = "Git",
            SupportsMultiSelect = false,
            ExtensionId = ExtensionId
        });

        // 4. Initial Status Bar badge (updated asynchronously as soon as startup discovery completes).
        UpdateStatusBar(null);

        // 5. Kick off async auto-discovery + initial status inspection off the UI thread.
        _ = InitializeRepositoriesAsync();

        context.Logger.Info("GitWorkbench", "Activated Git Workbench extension.");
    }

    public void Deactivate()
    {
        _disposed = true;

        try
        {
            _mainTabView?.DisposeCancellations();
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

            _context.Logger.Info("GitWorkbench", "Deactivated Git Workbench extension.");
        }

        _sidebarView = null;
        _mainTabView = null;
        _context = null;
    }

    // =========================================================================
    // View Factories & Tab Opening
    // =========================================================================

    private UIElement CreateSidebarView()
    {
        _sidebarView = new GitSidebarView(this);
        _sidebarView.UpdateSnapshot(_snapshot);
        return _sidebarView;
    }

    private UIElement CreateDefaultMainView()
    {
        _mainTabView?.DisposeCancellations();
        _mainTabView = new GitWorkbenchTabView(this);
        _mainTabView.UpdateSnapshot(_snapshot);
        return _mainTabView;
    }

    void IGitWorkbenchController.OpenMainWorkbench(GitWorkbenchMode mode, GitFileChange? focusFile) =>
        OpenMainWorkbench(mode, focusFile);

    private void OpenMainWorkbench(GitWorkbenchMode mode, GitFileChange? focusFile = null)
    {
        if (_context is null || _disposed)
        {
            return;
        }

        string title = FormatMainTabTitle();
        string tooltip = _snapshot.RepoRoot ?? _snapshot.SelectedFolder ?? "Git Workbench";

        _context.Workbench.OpenTab(new TabDescriptor
        {
            Id = MainTabId,
            Title = title,
            Tooltip = tooltip,
            IconGlyph = "\uE895",
            ContentFactory = () =>
            {
                _mainTabView?.DisposeCancellations();
                _mainTabView = new GitWorkbenchTabView(this);
                _mainTabView.UpdateSnapshot(_snapshot);
                return _mainTabView;
            },
            CanClose = true,
            ReuseExisting = true,
            ExtensionId = ExtensionId
        });

        if (_mainTabView is not null)
        {
            if (focusFile is not null)
            {
                _mainTabView.FocusFileChange(focusFile);
            }
            else
            {
                _mainTabView.SetActiveMode(mode);
            }
        }
    }

    // =========================================================================
    // Command Handlers & Repository Lifecycle
    // =========================================================================

    private async Task HandleOpenRepoCommandAsync(object? argument)
    {
        if (_context is null || _disposed)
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
                    $"Could not open '{trimmed}' in Git Workbench because the path does not exist.",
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

        await SelectFolderAsync(targetFolder);
        await RunOnUiThreadAsync(() =>
        {
            _context?.Workbench.OpenSidebar(ActivityId);
            OpenMainWorkbench(GitWorkbenchMode.Changes);
            return Task.CompletedTask;
        });
    }

    private async Task InitializeRepositoriesAsync()
    {
        try
        {
            bool gitAvailable = await Task.Run(() => _gitService.IsGitAvailableAsync());
            if (_disposed)
            {
                return;
            }

            IReadOnlyList<string> discovered = await Task.Run(() =>
                _gitService.DiscoverRepositories(GitCliService.GetDefaultSearchRoots(), maxDepth: 2));
            if (_disposed)
            {
                return;
            }

            _discoveredRepos = discovered.ToList();

            string? initialFolder = ResolveInitialFolder();
            if (!gitAvailable)
            {
                PublishSnapshot(new GitWorkspaceSnapshot
                {
                    SelectedFolder = initialFolder,
                    RepoRoot = null,
                    IsGitAvailable = false,
                    KnownRepositories = BuildKnownRepositoriesList()
                });
                return;
            }

            if (!string.IsNullOrWhiteSpace(initialFolder))
            {
                await SelectFolderAsync(initialFolder);
            }
            else
            {
                PublishSnapshot(new GitWorkspaceSnapshot
                {
                    SelectedFolder = null,
                    RepoRoot = null,
                    IsGitAvailable = true,
                    KnownRepositories = BuildKnownRepositoriesList()
                });
            }
        }
        catch (Exception ex)
        {
            _context?.Logger.Warning("GitWorkbench", $"Initial repository discovery failed: {ex.Message}");
        }
    }

    public async Task SelectFolderAsync(string folderPath)
    {
        if (_disposed || string.IsNullOrWhiteSpace(folderPath))
        {
            return;
        }

        string normalized;
        try
        {
            normalized = Path.GetFullPath(folderPath.Trim());
        }
        catch
        {
            return;
        }

        if (!Directory.Exists(normalized))
        {
            _context?.Workbench.ShowNotification("Folder Missing", $"Directory does not exist: {normalized}", NotificationLevel.Warning);
            return;
        }

        string? gitRoot = await Task.Run(() => _gitService.FindGitRoot(normalized));
        if (!string.IsNullOrWhiteSpace(gitRoot))
        {
            RememberRecentRepo(gitRoot);
            PersistLastRepo(gitRoot);
        }

        await RefreshFolderInternalAsync(selectedFolder: normalized, resolvedRepoRoot: gitRoot);
    }

    public async Task BrowseForRepoAsync()
    {
        string? picked = await RunOnUiThreadAsync(PickFolderAsync);
        if (!string.IsNullOrWhiteSpace(picked))
        {
            await SelectFolderAsync(picked);
        }
    }

    public Task RefreshAllAsync()
    {
        string? selected = _snapshot.SelectedFolder ?? _snapshot.RepoRoot;
        if (string.IsNullOrWhiteSpace(selected))
        {
            return InitializeRepositoriesAsync();
        }

        return SelectFolderAsync(selected);
    }

    private async Task RefreshFolderInternalAsync(string selectedFolder, string? resolvedRepoRoot)
    {
        await _refreshLock.WaitAsync();
        try
        {
            if (_disposed)
            {
                return;
            }

            bool gitAvailable = await Task.Run(() => _gitService.IsGitAvailableAsync());
            if (!gitAvailable)
            {
                PublishSnapshot(new GitWorkspaceSnapshot
                {
                    SelectedFolder = selectedFolder,
                    RepoRoot = null,
                    IsGitAvailable = false,
                    KnownRepositories = BuildKnownRepositoriesList()
                });
                return;
            }

            if (string.IsNullOrWhiteSpace(resolvedRepoRoot))
            {
                PublishSnapshot(new GitWorkspaceSnapshot
                {
                    SelectedFolder = selectedFolder,
                    RepoRoot = null,
                    IsGitAvailable = true,
                    KnownRepositories = BuildKnownRepositoriesList()
                });
                return;
            }

            GitRepoStatus status = await Task.Run(() => _gitService.GetStatusAsync(resolvedRepoRoot));
            Task<IReadOnlyList<GitBranchInfo>> branchesTask = Task.Run(() => _gitService.GetBranchesAsync(resolvedRepoRoot));
            Task<IReadOnlyList<GitStashEntry>> stashesTask = Task.Run(() => _gitService.GetStashesAsync(resolvedRepoRoot));
            Task<GitRepoStats> statsTask = Task.Run(() => _gitService.GetRepoStatsAsync(resolvedRepoRoot));

            await Task.WhenAll(branchesTask, stashesTask, statsTask);

            if (_disposed)
            {
                return;
            }

            PublishSnapshot(new GitWorkspaceSnapshot
            {
                SelectedFolder = selectedFolder,
                RepoRoot = resolvedRepoRoot,
                IsGitAvailable = true,
                Status = status,
                Branches = branchesTask.Result,
                Stashes = stashesTask.Result,
                Stats = statsTask.Result,
                KnownRepositories = BuildKnownRepositoriesList()
            });
        }
        catch (Exception ex)
        {
            _context?.Logger.Error("GitWorkbench", $"Failed to inspect repository '{selectedFolder}'.", ex);
            PublishSnapshot(new GitWorkspaceSnapshot
            {
                SelectedFolder = selectedFolder,
                RepoRoot = null,
                IsGitAvailable = true,
                ErrorMessage = ex.Message,
                KnownRepositories = BuildKnownRepositoriesList()
            });
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    // =========================================================================
    // Git Mutations
    // =========================================================================

    public async Task InitRepoAsync(string folderPath)
    {
        if (_context is null || string.IsNullOrWhiteSpace(folderPath))
        {
            return;
        }

        GitCommandResult res = await Task.Run(() => _gitService.InitRepoAsync(folderPath));
        if (res.Success)
        {
            _context.Workbench.ShowNotification("Repository Initialized", $"Initialized Git repository in {folderPath}", NotificationLevel.Success);
            await SelectFolderAsync(folderPath);
        }
        else
        {
            _context.Workbench.ShowNotification("git init Failed", res.Message, NotificationLevel.Error);
        }
    }

    public async Task CreateOrOpenDemoRepoAsync()
    {
        if (_context is null || _disposed)
        {
            return;
        }

        string demoDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WinUIToolbox",
            "GitWorkbenchDemo");

        GitCommandResult res = await Task.Run(() => _gitService.CreateDemoRepoAsync(demoDir));
        if (res.Success)
        {
            _context.Workbench.ShowNotification(
                "Demo Repository Ready",
                $"Opened sample Git repository at {demoDir}",
                NotificationLevel.Success);
            await SelectFolderAsync(demoDir);
        }
        else
        {
            _context.Workbench.ShowNotification("Demo Repo Failed", res.Message, NotificationLevel.Error);
        }
    }

    public async Task StageFileAsync(string relativePath)
    {
        if (!TryGetActiveRepoRoot(out string repoRoot))
        {
            return;
        }

        GitCommandResult res = await Task.Run(() => _gitService.StageFileAsync(repoRoot, relativePath));
        if (!res.Success)
        {
            _context?.Workbench.ShowNotification("Stage Failed", res.Message, NotificationLevel.Error);
        }

        await RefreshFolderInternalAsync(repoRoot, repoRoot);
    }

    public async Task UnstageFileAsync(string relativePath)
    {
        if (!TryGetActiveRepoRoot(out string repoRoot))
        {
            return;
        }

        GitCommandResult res = await Task.Run(() => _gitService.UnstageFileAsync(repoRoot, relativePath));
        if (!res.Success)
        {
            _context?.Workbench.ShowNotification("Unstage Failed", res.Message, NotificationLevel.Error);
        }

        await RefreshFolderInternalAsync(repoRoot, repoRoot);
    }

    public async Task StageAllAsync()
    {
        if (!TryGetActiveRepoRoot(out string repoRoot))
        {
            return;
        }

        GitCommandResult res = await Task.Run(() => _gitService.StageAllAsync(repoRoot));
        if (!res.Success)
        {
            _context?.Workbench.ShowNotification("Stage All Failed", res.Message, NotificationLevel.Error);
        }

        await RefreshFolderInternalAsync(repoRoot, repoRoot);
    }

    public async Task UnstageAllAsync()
    {
        if (!TryGetActiveRepoRoot(out string repoRoot))
        {
            return;
        }

        GitCommandResult res = await Task.Run(() => _gitService.UnstageAllAsync(repoRoot));
        if (!res.Success)
        {
            _context?.Workbench.ShowNotification("Unstage All Failed", res.Message, NotificationLevel.Error);
        }

        await RefreshFolderInternalAsync(repoRoot, repoRoot);
    }

    public async Task DiscardFileAsync(FrameworkElement dialogHost, GitFileChange file)
    {
        if (!TryGetActiveRepoRoot(out string repoRoot) || file is null)
        {
            return;
        }

        bool confirmed = await GitDialogs.ShowConfirmDiscardDialogAsync(dialogHost, file);
        if (!confirmed)
        {
            return;
        }

        GitCommandResult res = await Task.Run(() => _gitService.DiscardFileAsync(repoRoot, file.Path, file.IsUntracked));
        if (res.Success)
        {
            _context?.Workbench.ShowNotification(
                file.IsUntracked ? "File Deleted" : "Changes Discarded",
                file.Path,
                NotificationLevel.Info);
        }
        else
        {
            _context?.Workbench.ShowNotification("Discard Failed", res.Message, NotificationLevel.Error);
        }

        await RefreshFolderInternalAsync(repoRoot, repoRoot);
    }

    public async Task<bool> CommitAsync(string message)
    {
        if (!TryGetActiveRepoRoot(out string repoRoot))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(message))
        {
            _context?.Workbench.ShowNotification("Commit Message Required", "Enter a commit subject before committing.", NotificationLevel.Warning);
            return false;
        }

        GitCommandResult res = await Task.Run(() => _gitService.CommitAsync(repoRoot, message));
        if (res.Success)
        {
            string summaryLine = message.Trim().Split('\n')[0];
            _context?.Workbench.ShowNotification("Commit Created", summaryLine, NotificationLevel.Success);
            await RefreshFolderInternalAsync(repoRoot, repoRoot);
            return true;
        }

        _context?.Workbench.ShowNotification("Commit Failed", res.Message, NotificationLevel.Error);
        return false;
    }

    public async Task CheckoutBranchAsync(GitBranchInfo branch)
    {
        if (!TryGetActiveRepoRoot(out string repoRoot) || branch is null)
        {
            return;
        }

        GitCommandResult res = await Task.Run(() => _gitService.CheckoutBranchAsync(repoRoot, branch.Name, branch.IsRemote));
        if (res.Success)
        {
            _context?.Workbench.ShowNotification("Branch Switched", $"Checked out '{branch.Name}'.", NotificationLevel.Success);
        }
        else
        {
            _context?.Workbench.ShowNotification("Checkout Failed", res.Message, NotificationLevel.Error);
        }

        await RefreshFolderInternalAsync(repoRoot, repoRoot);
    }

    public async Task CreateBranchAsync(FrameworkElement dialogHost)
    {
        if (!TryGetActiveRepoRoot(out string repoRoot))
        {
            return;
        }

        string currentBranch = _snapshot.Status?.Branch ?? "HEAD";
        (string BranchName, bool Checkout)? input = await GitDialogs.ShowCreateBranchDialogAsync(dialogHost, currentBranch);
        if (!input.HasValue)
        {
            return;
        }

        GitCommandResult res = await Task.Run(() =>
            _gitService.CreateBranchAsync(repoRoot, input.Value.BranchName, input.Value.Checkout));
        if (res.Success)
        {
            _context?.Workbench.ShowNotification(
                "Branch Created",
                input.Value.Checkout
                    ? $"Created and switched to '{input.Value.BranchName}'."
                    : $"Created branch '{input.Value.BranchName}'.",
                NotificationLevel.Success);
        }
        else
        {
            _context?.Workbench.ShowNotification("Create Branch Failed", res.Message, NotificationLevel.Error);
        }

        await RefreshFolderInternalAsync(repoRoot, repoRoot);
    }

    public async Task StashPushAsync(FrameworkElement dialogHost)
    {
        if (!TryGetActiveRepoRoot(out string repoRoot))
        {
            return;
        }

        (string? Message, bool IncludeUntracked)? input = await GitDialogs.ShowStashPushDialogAsync(dialogHost);
        if (!input.HasValue)
        {
            return;
        }

        GitCommandResult res = await Task.Run(() =>
            _gitService.StashPushAsync(repoRoot, input.Value.Message, input.Value.IncludeUntracked));
        if (res.Success)
        {
            _context?.Workbench.ShowNotification("Changes Stashed", string.IsNullOrWhiteSpace(res.Message) ? "Saved changes to stash." : res.Message, NotificationLevel.Success);
        }
        else
        {
            _context?.Workbench.ShowNotification("Stash Failed", res.Message, NotificationLevel.Error);
        }

        await RefreshFolderInternalAsync(repoRoot, repoRoot);
    }

    public async Task StashPopAsync(string? stashRef = null)
    {
        if (!TryGetActiveRepoRoot(out string repoRoot))
        {
            return;
        }

        GitCommandResult res = await Task.Run(() => _gitService.StashPopAsync(repoRoot, stashRef));
        if (res.Success)
        {
            _context?.Workbench.ShowNotification("Stash Popped", stashRef ?? "Latest stash applied and removed.", NotificationLevel.Success);
        }
        else
        {
            _context?.Workbench.ShowNotification("Stash Pop Failed", res.Message, NotificationLevel.Error);
        }

        await RefreshFolderInternalAsync(repoRoot, repoRoot);
    }

    public async Task StashApplyAsync(string? stashRef = null)
    {
        if (!TryGetActiveRepoRoot(out string repoRoot))
        {
            return;
        }

        GitCommandResult res = await Task.Run(() => _gitService.StashApplyAsync(repoRoot, stashRef));
        if (res.Success)
        {
            _context?.Workbench.ShowNotification("Stash Applied", stashRef ?? "Latest stash applied.", NotificationLevel.Success);
        }
        else
        {
            _context?.Workbench.ShowNotification("Stash Apply Failed", res.Message, NotificationLevel.Error);
        }

        await RefreshFolderInternalAsync(repoRoot, repoRoot);
    }

    public async Task StashDropAsync(FrameworkElement dialogHost, GitStashEntry stash)
    {
        if (!TryGetActiveRepoRoot(out string repoRoot) || stash is null)
        {
            return;
        }

        bool confirmed = await GitDialogs.ShowConfirmDropStashDialogAsync(dialogHost, stash);
        if (!confirmed)
        {
            return;
        }

        GitCommandResult res = await Task.Run(() => _gitService.StashDropAsync(repoRoot, stash.Ref));
        if (res.Success)
        {
            _context?.Workbench.ShowNotification("Stash Dropped", stash.Ref, NotificationLevel.Info);
        }
        else
        {
            _context?.Workbench.ShowNotification("Stash Drop Failed", res.Message, NotificationLevel.Error);
        }

        await RefreshFolderInternalAsync(repoRoot, repoRoot);
    }

    // =========================================================================
    // Cross-Extension Integrations (DevTools Diff, Terminal, File Explorer)
    // =========================================================================

    public async Task OpenSideBySideDiffAsync(GitFileChange file)
    {
        if (_context is null || !TryGetActiveRepoRoot(out string repoRoot) || file is null)
        {
            return;
        }

        if (!_context.Commands.HasCommand(DevToolsDiffFilesCmd))
        {
            _context.Workbench.ShowNotification("DevTools Unavailable", "DevTools Diff Viewer extension is not active.", NotificationLevel.Warning);
            return;
        }

        try
        {
            GitSideBySideContents contents = await Task.Run(() =>
                _gitService.GetFileContentsForSideBySideDiffAsync(repoRoot, file.Path, file.IsStaged));

            string safeFileName = SanitizeFileName(Path.GetFileName(file.Path));
            string tempDir = Path.Combine(Path.GetTempPath(), "WinUIToolboxGitDiff", Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(tempDir);

            string leftPath = Path.Combine(tempDir, $"{(file.IsStaged ? "HEAD" : "INDEX")}_{safeFileName}");
            await File.WriteAllTextAsync(leftPath, contents.LeftContent, new UTF8Encoding(false));

            string rightPath;
            string workTreeFull = Path.Combine(repoRoot, file.Path.Replace('/', Path.DirectorySeparatorChar));
            if (!file.IsStaged && File.Exists(workTreeFull))
            {
                rightPath = workTreeFull;
            }
            else
            {
                rightPath = Path.Combine(tempDir, $"{(file.IsStaged ? "STAGED" : "WORKTREE")}_{safeFileName}");
                await File.WriteAllTextAsync(rightPath, contents.RightContent, new UTF8Encoding(false));
            }

            await _context.Commands.ExecuteCommandAsync(DevToolsDiffFilesCmd, new[] { leftPath, rightPath });
        }
        catch (Exception ex)
        {
            _context.Logger.Error("GitWorkbench", "Failed to open side-by-side diff in DevTools.", ex);
            _context.Workbench.ShowNotification("Side-by-Side Diff Failed", ex.Message, NotificationLevel.Error);
        }
    }

    public async Task OpenInTerminalAsync(string folderPath)
    {
        if (_context is null || string.IsNullOrWhiteSpace(folderPath))
        {
            return;
        }

        if (!_context.Commands.HasCommand(TerminalOpenFolderCmd))
        {
            _context.Workbench.ShowNotification("Terminal Unavailable", "Terminal & System extension is not active.", NotificationLevel.Warning);
            return;
        }

        await _context.Commands.ExecuteCommandAsync(TerminalOpenFolderCmd, folderPath);
    }

    public async Task RevealInFileExplorerAsync(string path)
    {
        if (_context is null || string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        if (!_context.Commands.HasCommand(FileExplorerOpenTabCmd))
        {
            _context.Workbench.ShowNotification("File Explorer Unavailable", "File Explorer extension is not active.", NotificationLevel.Warning);
            return;
        }

        await _context.Commands.ExecuteCommandAsync(FileExplorerOpenTabCmd, path);
    }

    public void CopyToClipboard(string text, string label)
    {
        if (_context is null || string.IsNullOrEmpty(text))
        {
            return;
        }

        try
        {
            _context.Workbench.CopyToClipboard(text);
            _context.Workbench.ShowNotification($"{label} Copied", text, NotificationLevel.Success);
        }
        catch (Exception ex)
        {
            _context.Workbench.ShowNotification("Clipboard Error", ex.Message, NotificationLevel.Error);
        }
    }

    // =========================================================================
    // Internal State, Persistence & Status Bar Helpers
    // =========================================================================

    private void PublishSnapshot(GitWorkspaceSnapshot snapshot)
    {
        _snapshot = snapshot;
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

            UpdateStatusBar(snapshot.Status);
            _sidebarView?.UpdateSnapshot(snapshot);
            _mainTabView?.UpdateSnapshot(snapshot);

            if (_context.Workbench.GetOpenTabIds().Contains(MainTabId, StringComparer.OrdinalIgnoreCase))
            {
                _context.Workbench.UpdateTabTitle(
                    MainTabId,
                    FormatMainTabTitle(),
                    snapshot.RepoRoot ?? snapshot.SelectedFolder ?? "Git Workbench");
            }
        });
    }

    private void UpdateStatusBar(GitRepoStatus? status)
    {
        if (_disposed || _context is null)
        {
            return;
        }

        string text;
        string tooltip;

        if (status is null)
        {
            text = "Git: no repo";
            tooltip = "No Git repository active. Click to open Git Workbench.";
        }
        else
        {
            string changeSummary = status.TotalChangeCount switch
            {
                0 => "clean",
                1 => "1 change",
                _ => $"{status.TotalChangeCount} changes"
            };
            text = $"Git: {status.Branch} · {changeSummary}";
            tooltip = $"{status.RepoRoot}\nBranch: {status.Branch}\nStaged: {status.StagedFiles.Count} · Unstaged: {status.UnstagedFiles.Count} · Untracked: {status.UntrackedFiles.Count}\nClick to open Git Workbench";
        }

        _context.Workbench.SetStatusBarItem(new StatusBarItem
        {
            Id = StatusBarItemId,
            Text = text,
            Tooltip = tooltip,
            Alignment = StatusBarAlignment.Left,
            Priority = 70,
            CommandId = CmdOpenChanges,
            ExtensionId = ExtensionId
        });
    }

    private string FormatMainTabTitle()
    {
        if (!string.IsNullOrWhiteSpace(_snapshot.RepoRoot))
        {
            string folder = Path.GetFileName(_snapshot.RepoRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (!string.IsNullOrWhiteSpace(folder))
            {
                return $"Git · {folder}";
            }
        }

        return "Git Workbench";
    }

    private bool TryGetActiveRepoRoot(out string repoRoot)
    {
        if (!string.IsNullOrWhiteSpace(_snapshot.RepoRoot) && Directory.Exists(_snapshot.RepoRoot))
        {
            repoRoot = _snapshot.RepoRoot;
            return true;
        }

        repoRoot = string.Empty;
        return false;
    }

    private string? ResolveInitialFolder()
    {
        if (_context is not null)
        {
            try
            {
                string? last = _context.Settings.Get<string>(ExtensionId, SettingLastRepoPath, null);
                if (!string.IsNullOrWhiteSpace(last) && Directory.Exists(last))
                {
                    return last;
                }
            }
            catch
            {
                // Ignore settings read errors.
            }
        }

        string? firstRecent = _recentRepos.FirstOrDefault(Directory.Exists);
        if (!string.IsNullOrWhiteSpace(firstRecent))
        {
            return firstRecent;
        }

        if (_discoveredRepos.Count > 0)
        {
            // Prefer WinUIToolbox if discovered, otherwise first discovered repo.
            string? preferred = _discoveredRepos.FirstOrDefault(p =>
                string.Equals(Path.GetFileName(p), "WinUIToolbox", StringComparison.OrdinalIgnoreCase));
            return preferred ?? _discoveredRepos[0];
        }

        // Fall back to current workspace if it's in a git repo, or C:\projects\WinUIToolbox if present.
        string? cwdRoot = _gitService.FindGitRoot(Directory.GetCurrentDirectory());
        if (!string.IsNullOrWhiteSpace(cwdRoot))
        {
            return cwdRoot;
        }

        return Directory.Exists(@"C:\projects\WinUIToolbox") ? @"C:\projects\WinUIToolbox" : null;
    }

    private IReadOnlyList<string> BuildKnownRepositoriesList()
    {
        var merged = new List<string>();
        foreach (string r in _recentRepos)
        {
            if (Directory.Exists(r) && !merged.Contains(r, StringComparer.OrdinalIgnoreCase))
            {
                merged.Add(r);
            }
        }

        foreach (string d in _discoveredRepos)
        {
            if (Directory.Exists(d) && !merged.Contains(d, StringComparer.OrdinalIgnoreCase))
            {
                merged.Add(d);
            }
        }

        return merged;
    }

    private void LoadPersistedRepos()
    {
        _recentRepos.Clear();
        if (_context is null)
        {
            return;
        }

        try
        {
            List<string>? stored = _context.Settings.Get<List<string>>(ExtensionId, SettingRecentRepos, null);
            if (stored is not null)
            {
                foreach (string path in stored)
                {
                    if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path) &&
                        !_recentRepos.Contains(path, StringComparer.OrdinalIgnoreCase))
                    {
                        _recentRepos.Add(path);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _context.Logger.Warning("GitWorkbench", $"Could not restore recent repos from settings: {ex.Message}");
        }
    }

    private void RememberRecentRepo(string repoRoot)
    {
        _recentRepos.RemoveAll(r => string.Equals(r, repoRoot, StringComparison.OrdinalIgnoreCase));
        _recentRepos.Insert(0, repoRoot);
        if (_recentRepos.Count > MaxRecentRepos)
        {
            _recentRepos.RemoveRange(MaxRecentRepos, _recentRepos.Count - MaxRecentRepos);
        }

        try
        {
            _context?.Settings.Set(ExtensionId, SettingRecentRepos, _recentRepos.ToList());
        }
        catch (Exception ex)
        {
            _context?.Logger.Warning("GitWorkbench", $"Failed to persist recent repos: {ex.Message}");
        }
    }

    private void PersistLastRepo(string repoRoot)
    {
        try
        {
            _context?.Settings.Set(ExtensionId, SettingLastRepoPath, repoRoot);
        }
        catch (Exception ex)
        {
            _context?.Logger.Warning("GitWorkbench", $"Failed to persist last repo path: {ex.Message}");
        }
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
            _context.Logger.Error("GitWorkbench", "Folder picker failed.", ex);
            _context.Workbench.ShowNotification("Folder Picker Error", ex.Message, NotificationLevel.Error);
            return null;
        }
    }

    private static string SanitizeFileName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "file.txt";
        }

        char[] invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(name.Length);
        foreach (char c in name)
        {
            sb.Append(invalid.Contains(c) ? '_' : c);
        }

        return sb.ToString();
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
