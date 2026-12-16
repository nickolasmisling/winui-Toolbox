using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Toolbox.Contracts;
using Toolbox.Extension.SqliteStudio.Core;
using Toolbox.Extension.SqliteStudio.UI;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Toolbox.Extension.SqliteStudio;

/// <summary>
/// Dynamically loaded WinUI Toolbox extension providing a native SQLite &amp; Data Studio:
/// schema explorer, SQL query studio, instant demo playground database, RFC-4180 CSV importer,
/// JSON/CSV/Markdown exporter, and one-click cross-extension JSON Schema generation.
/// Built with 100% pure-C# WinUI 3 controls (zero XAML/XBF files).
/// </summary>
public sealed class SqliteStudioExtension : IToolboxExtension
{
    public const string ExtensionId = "toolbox.sqlite-studio";
    public const string ActivityId = "toolbox.sqlite-studio.activity";
    public const string StatusBarItemId = "toolbox.sqlite-studio.status";

    public const string CmdOpenWorkspace = "sqliteStudio.openWorkspace";
    public const string CmdOpenFile = "sqliteStudio.openFile";
    public const string CmdCreateDemoDb = "sqliteStudio.createDemoDb";
    public const string CmdImportCsv = "sqliteStudio.importCsv";

    public const string FileActionOpenDb = "toolbox.sqlite-studio.fileAction.openDb";
    public const string FileActionImportCsv = "toolbox.sqlite-studio.fileAction.importCsv";

    private const string DefaultDemoQuery =
        "SELECT\n" +
        "    t.id,\n" +
        "    p.code AS project,\n" +
        "    t.title,\n" +
        "    u.full_name AS assignee,\n" +
        "    t.priority,\n" +
        "    t.status,\n" +
        "    t.estimate_hours,\n" +
        "    t.completed_at\n" +
        "FROM tasks t\n" +
        "INNER JOIN projects p ON p.id = t.project_id\n" +
        "LEFT JOIN users u ON u.id = t.assignee_id\n" +
        "ORDER BY t.id\n" +
        "LIMIT 100;";

    private IExtensionContext? _context;
    private SqliteStudioService? _service;
    private SqliteStateStore? _store;
    private SqliteSidebarView? _sidebarView;
    private SqliteDatabaseInfo? _activeDbInfo;
    private readonly List<WeakReference<SqliteWorkspaceTabView>> _openTabs = new();
    private int _tabCounter;

    public void Activate(IExtensionContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _service = new SqliteStudioService();
        _store = new SqliteStateStore(
            loadSetting: key => context.Settings.Get<string>(ExtensionId, key, null),
            saveSetting: (key, val) => context.Settings.Set(ExtensionId, key, val));

        // 1. Register Activity Bar Item (Order 60, Database glyph \uEE94)
        context.Workbench.RegisterActivityBarItem(new ActivityBarContribution
        {
            Id = ActivityId,
            Title = "SQLite Studio",
            IconGlyph = "\uEE94",
            Order = 60,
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
                Title = "Open SQLite Query Workspace",
                Category = "SQLite Studio",
                IconGlyph = "\uEE94",
                ExtensionId = ExtensionId
            },
            _ => HandleOpenWorkspaceCommandAsync());

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenFile,
                Title = "Open SQLite Database File...",
                Category = "SQLite Studio",
                IconGlyph = "\uE8E5",
                ExtensionId = ExtensionId
            },
            HandleOpenFileCommandAsync);

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdCreateDemoDb,
                Title = "Create Demo SQLite Database",
                Category = "SQLite Studio",
                IconGlyph = "\uE945",
                ExtensionId = ExtensionId
            },
            HandleCreateDemoDbCommandAsync);

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdImportCsv,
                Title = "Import CSV into SQLite Table...",
                Category = "SQLite Studio",
                IconGlyph = "\uE8B5",
                ExtensionId = ExtensionId
            },
            HandleImportCsvCommandAsync);

        // 3. Register Dynamic File Context Actions
        context.FileActions.RegisterFileAction(new FileActionContribution
        {
            Id = FileActionOpenDb,
            Title = "Open in SQLite Studio",
            IconGlyph = "\uEE94",
            Extensions = new[] { ".db", ".sqlite", ".sqlite3" },
            CommandId = CmdOpenFile,
            Priority = 100,
            Category = "SQLite Studio",
            ExtensionId = ExtensionId
        });

        context.FileActions.RegisterFileAction(new FileActionContribution
        {
            Id = FileActionImportCsv,
            Title = "Query CSV in SQLite Studio",
            IconGlyph = "\uE8B5",
            Extensions = new[] { ".csv" },
            CommandId = CmdImportCsv,
            Priority = 85,
            Category = "SQLite Studio",
            ExtensionId = ExtensionId
        });

        UpdateStatusBar();
        context.Logger.Info("SqliteStudio", "Activated SQLite & Data Studio extension.");
    }

    public void Deactivate()
    {
        foreach (WeakReference<SqliteWorkspaceTabView> weakRef in _openTabs)
        {
            if (weakRef.TryGetTarget(out SqliteWorkspaceTabView? tab))
            {
                tab.CancelRunningQuery();
            }
        }
        _openTabs.Clear();

        if (_context is not null)
        {
            _context.Workbench.RemoveStatusBarItem(StatusBarItemId);
            _context.FileActions.UnregisterByExtension(ExtensionId);
            _context.Logger.Info("SqliteStudio", "Deactivated SQLite & Data Studio extension.");
        }

        _sidebarView = null;
        _activeDbInfo = null;
        _store = null;
        _service = null;
        _context = null;
    }

    private UIElement CreateSidebarView()
    {
        if (_store is null)
        {
            throw new InvalidOperationException("Extension has not been activated.");
        }

        _sidebarView = new SqliteSidebarView(
            store: _store,
            onOpenDatabase: () => _ = _context?.Commands.ExecuteCommandAsync(CmdOpenFile),
            onCreateDemoDb: () => _ = _context?.Commands.ExecuteCommandAsync(CmdCreateDemoDb),
            onImportCsv: () => _ = _context?.Commands.ExecuteCommandAsync(CmdImportCsv),
            onNewQueryTab: () => _ = OpenNewQueryTabAsync(null, autoRun: false),
            onRefreshSchema: () => _ = RefreshActiveDatabaseAsync(notify: true),
            onSelectRecentDatabase: path => _ = OpenDatabasePathAsync(path, openTab: true),
            onRunSqlInWorkspace: (sql, runNow) => _ = RunSqlInActiveOrNewTabAsync(sql, runNow));

        if (_activeDbInfo is not null)
        {
            _sidebarView.UpdateActiveDatabase(_activeDbInfo);
        }

        return _sidebarView;
    }

    private UIElement CreateDefaultMainView()
    {
        EnsureStarterDatabaseLoadedSync();
        string starterSql = BuildStarterSql(_activeDbInfo);
        return CreateWorkspaceTabView(starterSql, autoRunOnLoad: _activeDbInfo is not null);
    }

    private SqliteWorkspaceTabView CreateWorkspaceTabView(string initialSql, bool autoRunOnLoad)
    {
        if (_context is null || _service is null || _store is null)
        {
            throw new InvalidOperationException("Extension has not been activated.");
        }

        var view = new SqliteWorkspaceTabView(
            context: _context,
            service: _service,
            store: _store,
            initialDbInfo: _activeDbInfo,
            initialSql: initialSql,
            autoRunOnLoad: autoRunOnLoad,
            onOpenDatabaseRequested: () => _context.Commands.ExecuteCommandAsync(CmdOpenFile),
            onCreateDemoDbRequested: () => _context.Commands.ExecuteCommandAsync(CmdCreateDemoDb),
            onImportCsvRequested: () => _context.Commands.ExecuteCommandAsync(CmdImportCsv),
            onDatabaseMutated: () => RefreshActiveDatabaseAsync(notify: false));

        PruneDeadTabRefs();
        _openTabs.Add(new WeakReference<SqliteWorkspaceTabView>(view));
        return view;
    }

    private async Task HandleOpenWorkspaceCommandAsync()
    {
        if (_context is null)
        {
            return;
        }

        await EnsureStarterDatabaseLoadedAsync();
        await OpenNewQueryTabAsync(BuildStarterSql(_activeDbInfo), autoRun: _activeDbInfo is not null);
    }

    private async Task HandleOpenFileCommandAsync(object? argument)
    {
        if (_context is null)
        {
            return;
        }

        string? filePath = argument as string;
        if (string.IsNullOrWhiteSpace(filePath))
        {
            filePath = await RunOnUiThreadAsync(async () =>
            {
                try
                {
                    var picker = new FileOpenPicker
                    {
                        SuggestedStartLocation = PickerLocationId.DocumentsLibrary
                    };
                    picker.FileTypeFilter.Add(".db");
                    picker.FileTypeFilter.Add(".sqlite");
                    picker.FileTypeFilter.Add(".sqlite3");
                    picker.FileTypeFilter.Add(".db3");

                    if (_context.MainWindowHandle != IntPtr.Zero)
                    {
                        InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);
                    }

                    StorageFile? file = await picker.PickSingleFileAsync();
                    return file?.Path;
                }
                catch (Exception ex)
                {
                    _context.Logger.Error("SqliteStudio", "Database picker failed.", ex);
                    return null;
                }
            });
        }

        if (string.IsNullOrWhiteSpace(filePath))
        {
            return;
        }

        await OpenDatabasePathAsync(filePath, openTab: true);
    }

    private async Task HandleCreateDemoDbCommandAsync(object? argument)
    {
        if (_context is null || _service is null)
        {
            return;
        }

        string? requestedPath = argument as string;
        try
        {
            string demoPath = await Task.Run(() => _service.CreateDemoDatabase(requestedPath, overwrite: true));
            SqliteDatabaseInfo info = await _service.InspectDatabaseAsync(demoPath);

            await ApplyActiveDatabaseAsync(info);
            await RunOnUiThreadAsync(() =>
            {
                _context.Workbench.OpenSidebar(ActivityId);
                return Task.CompletedTask;
            });

            await OpenOrReuseWorkspaceWithSqlAsync(DefaultDemoQuery, autoRun: true);
            _context.Workbench.ShowNotification(
                "Demo Database Ready",
                $"Created '{info.FileName}' with {info.Tables.Count} tables, {info.Views.Count} view, and {info.Indexes.Count} indexes.",
                NotificationLevel.Success);
        }
        catch (Exception ex)
        {
            _context.Logger.Error("SqliteStudio", "Failed to create demo database.", ex);
            _context.Workbench.ShowNotification("Demo DB Error", ex.Message, NotificationLevel.Error);
        }
    }

    private async Task HandleImportCsvCommandAsync(object? argument)
    {
        if (_context is null || _service is null)
        {
            return;
        }

        string? csvPath = argument as string;
        if (string.IsNullOrWhiteSpace(csvPath))
        {
            csvPath = await RunOnUiThreadAsync(async () =>
            {
                try
                {
                    var picker = new FileOpenPicker
                    {
                        SuggestedStartLocation = PickerLocationId.DocumentsLibrary
                    };
                    picker.FileTypeFilter.Add(".csv");
                    picker.FileTypeFilter.Add(".txt");

                    if (_context.MainWindowHandle != IntPtr.Zero)
                    {
                        InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);
                    }

                    StorageFile? file = await picker.PickSingleFileAsync();
                    return file?.Path;
                }
                catch (Exception ex)
                {
                    _context.Logger.Error("SqliteStudio", "CSV picker failed.", ex);
                    return null;
                }
            });
        }

        if (string.IsNullOrWhiteSpace(csvPath))
        {
            return;
        }

        if (!File.Exists(csvPath))
        {
            _context.Workbench.ShowNotification("CSV Not Found", $"Could not locate '{csvPath}'.", NotificationLevel.Error);
            return;
        }

        try
        {
            // Ensure an active target SQLite DB exists (auto-initializing the demo workspace DB if needed).
            await EnsureStarterDatabaseLoadedAsync();
            string targetDbPath = _activeDbInfo?.FilePath ?? SqliteStudioService.GetDefaultDemoDatabasePath();

            CsvImportResult imported = await _service.ImportCsvToTableAsync(targetDbPath, csvPath);
            SqliteDatabaseInfo refreshed = await _service.InspectDatabaseAsync(targetDbPath);
            await ApplyActiveDatabaseAsync(refreshed);

            await RunOnUiThreadAsync(() =>
            {
                _context.Workbench.OpenSidebar(ActivityId);
                return Task.CompletedTask;
            });

            string query = $"SELECT *\nFROM {SqliteStudioService.QuoteIdentifier(imported.TableName)}\nLIMIT 100;";
            await OpenOrReuseWorkspaceWithSqlAsync(query, autoRun: true);

            _context.Workbench.ShowNotification(
                "CSV Imported to SQLite",
                $"Imported {imported.RowsImported:N0} rows into table '{imported.TableName}' ({imported.ColumnCount} columns) in {imported.ElapsedMs} ms.",
                NotificationLevel.Success);
        }
        catch (Exception ex)
        {
            _context.Logger.Error("SqliteStudio", $"Failed to import CSV '{csvPath}'.", ex);
            _context.Workbench.ShowNotification("CSV Import Failed", ex.Message, NotificationLevel.Error);
        }
    }

    private async Task OpenDatabasePathAsync(string filePath, bool openTab)
    {
        if (_context is null || _service is null)
        {
            return;
        }

        if (!File.Exists(filePath))
        {
            _store?.RemoveRecentDatabase(filePath);
            _context.Workbench.ShowNotification("Database Not Found", $"Could not locate '{filePath}'.", NotificationLevel.Error);
            return;
        }

        try
        {
            SqliteDatabaseInfo info = await _service.InspectDatabaseAsync(filePath);
            await ApplyActiveDatabaseAsync(info);

            await RunOnUiThreadAsync(() =>
            {
                _context.Workbench.OpenSidebar(ActivityId);
                return Task.CompletedTask;
            });

            if (openTab)
            {
                string starterSql = BuildStarterSql(info);
                await OpenOrReuseWorkspaceWithSqlAsync(starterSql, autoRun: info.Tables.Count > 0);
            }

            _context.Workbench.ShowNotification(
                "Database Opened",
                $"Loaded '{info.FileName}' ({info.Tables.Count} tables, {info.Views.Count} views).",
                NotificationLevel.Success);
        }
        catch (Exception ex)
        {
            _context.Logger.Error("SqliteStudio", $"Failed to inspect SQLite database '{filePath}'.", ex);
            _context.Workbench.ShowNotification("Open Database Failed", ex.Message, NotificationLevel.Error);
        }
    }

    private async Task RefreshActiveDatabaseAsync(bool notify)
    {
        if (_context is null || _service is null || _activeDbInfo is null)
        {
            return;
        }

        try
        {
            SqliteDatabaseInfo refreshed = await _service.InspectDatabaseAsync(_activeDbInfo.FilePath);
            await ApplyActiveDatabaseAsync(refreshed);
            if (notify)
            {
                _context.Workbench.ShowNotification(
                    "Schema Refreshed",
                    $"'{refreshed.FileName}': {refreshed.Tables.Count} tables, {refreshed.Views.Count} views, {refreshed.Indexes.Count} indexes.",
                    NotificationLevel.Info);
            }
        }
        catch (Exception ex)
        {
            _context.Logger.Error("SqliteStudio", "Failed to refresh database schema.", ex);
            if (notify)
            {
                _context.Workbench.ShowNotification("Refresh Failed", ex.Message, NotificationLevel.Error);
            }
        }
    }

    private async Task ApplyActiveDatabaseAsync(SqliteDatabaseInfo info)
    {
        _activeDbInfo = info;
        _store?.RecordDatabaseOpened(info.FilePath);

        await RunOnUiThreadAsync(() =>
        {
            _sidebarView?.UpdateActiveDatabase(info);
            PruneDeadTabRefs();
            foreach (WeakReference<SqliteWorkspaceTabView> weakRef in _openTabs)
            {
                if (weakRef.TryGetTarget(out SqliteWorkspaceTabView? tab))
                {
                    tab.SetActiveDatabase(info);
                }
            }
            UpdateStatusBar();
            return Task.CompletedTask;
        });
    }

    private void EnsureStarterDatabaseLoadedSync()
    {
        if (_activeDbInfo is not null || _service is null)
        {
            return;
        }

        try
        {
            // Try most recent existing DB first; otherwise ensure the instant playground Demo DB exists.
            string? candidate = _store?.RecentDatabases.FirstOrDefault(File.Exists);
            if (string.IsNullOrWhiteSpace(candidate))
            {
                string defaultDemo = SqliteStudioService.GetDefaultDemoDatabasePath();
                candidate = File.Exists(defaultDemo)
                    ? defaultDemo
                    : _service.CreateDemoDatabase(defaultDemo, overwrite: false);
            }

            _activeDbInfo = _service.InspectDatabase(candidate);
            _store?.RecordDatabaseOpened(_activeDbInfo.FilePath);
            _sidebarView?.UpdateActiveDatabase(_activeDbInfo);
            UpdateStatusBar();
        }
        catch (Exception ex)
        {
            _context?.Logger.Warning("SqliteStudio", $"Could not auto-load starter database: {ex.Message}");
        }
    }

    private async Task EnsureStarterDatabaseLoadedAsync()
    {
        if (_activeDbInfo is not null || _service is null)
        {
            return;
        }

        try
        {
            string? candidate = _store?.RecentDatabases.FirstOrDefault(File.Exists);
            if (string.IsNullOrWhiteSpace(candidate))
            {
                string defaultDemo = SqliteStudioService.GetDefaultDemoDatabasePath();
                candidate = File.Exists(defaultDemo)
                    ? defaultDemo
                    : await Task.Run(() => _service.CreateDemoDatabase(defaultDemo, overwrite: false));
            }

            SqliteDatabaseInfo info = await _service.InspectDatabaseAsync(candidate);
            await ApplyActiveDatabaseAsync(info);
        }
        catch (Exception ex)
        {
            _context?.Logger.Warning("SqliteStudio", $"Could not initialize starter database: {ex.Message}");
        }
    }

    private async Task OpenNewQueryTabAsync(string? initialSql, bool autoRun)
    {
        if (_context is null)
        {
            return;
        }

        await RunOnUiThreadAsync(() =>
        {
            _tabCounter++;
            string tabId = $"sqliteStudio.query.{_tabCounter}";
            string dbName = _activeDbInfo?.FileName ?? "SQLite";
            string title = _tabCounter == 1 ? $"SQLite: {dbName}" : $"SQLite #{_tabCounter}: {dbName}";
            if (title.Length > 28)
            {
                title = title[..28] + "…";
            }

            string sql = initialSql ?? BuildStarterSql(_activeDbInfo);
            SqliteWorkspaceTabView view = CreateWorkspaceTabView(sql, autoRunOnLoad: autoRun);

            _context.Workbench.OpenTab(new TabDescriptor
            {
                Id = tabId,
                Title = title,
                Tooltip = _activeDbInfo?.FilePath ?? "SQLite & Data Studio Query Tab",
                IconGlyph = "\uEE94",
                ExtensionId = ExtensionId,
                ContentFactory = () => view,
                CanClose = true,
                ReuseExisting = false
            });

            return Task.CompletedTask;
        });
    }

    private async Task OpenOrReuseWorkspaceWithSqlAsync(string sql, bool autoRun)
    {
        SqliteWorkspaceTabView? activeTab = FindLiveWorkspaceTab();
        if (activeTab is not null)
        {
            await RunOnUiThreadAsync(async () =>
            {
                activeTab.SetActiveDatabase(_activeDbInfo);
                await activeTab.LoadSqlAndExecuteAsync(sql, autoRun);
            });
            return;
        }

        await OpenNewQueryTabAsync(sql, autoRun);
    }

    private async Task RunSqlInActiveOrNewTabAsync(string sql, bool runNow)
    {
        await OpenOrReuseWorkspaceWithSqlAsync(sql, runNow);
    }

    private SqliteWorkspaceTabView? FindLiveWorkspaceTab()
    {
        PruneDeadTabRefs();
        for (int i = _openTabs.Count - 1; i >= 0; i--)
        {
            if (_openTabs[i].TryGetTarget(out SqliteWorkspaceTabView? tab) && tab.XamlRoot is not null)
            {
                return tab;
            }
        }
        return null;
    }

    private void UpdateStatusBar()
    {
        if (_context is null)
        {
            return;
        }

        string text;
        string tooltip;

        if (_activeDbInfo is not null)
        {
            string tablesWord = _activeDbInfo.Tables.Count == 1 ? "table" : "tables";
            text = $"SQLite: {_activeDbInfo.FileName} · {_activeDbInfo.Tables.Count} {tablesWord}";
            tooltip = $"Active SQLite DB: {_activeDbInfo.FilePath}\n" +
                      $"{_activeDbInfo.Tables.Count} {tablesWord}, {_activeDbInfo.Views.Count} views, {_activeDbInfo.Indexes.Count} indexes\n" +
                      "Click to open a SQLite Query Workspace.";
        }
        else
        {
            text = "SQLite: Ready";
            tooltip = "Click to open SQLite & Data Studio.";
        }

        _context.Workbench.SetStatusBarItem(new StatusBarItem
        {
            Id = StatusBarItemId,
            Text = text,
            Tooltip = tooltip,
            Alignment = StatusBarAlignment.Right,
            Priority = 60,
            CommandId = CmdOpenWorkspace,
            ExtensionId = ExtensionId
        });
    }

    private static string BuildStarterSql(SqliteDatabaseInfo? info)
    {
        if (info is null || info.Tables.Count == 0)
        {
            return "SELECT sqlite_version() AS sqlite_version;";
        }

        bool hasDemoSchema =
            info.Tables.Any(t => string.Equals(t.Name, "tasks", StringComparison.OrdinalIgnoreCase)) &&
            info.Tables.Any(t => string.Equals(t.Name, "projects", StringComparison.OrdinalIgnoreCase)) &&
            info.Tables.Any(t => string.Equals(t.Name, "users", StringComparison.OrdinalIgnoreCase));

        if (hasDemoSchema)
        {
            return DefaultDemoQuery;
        }

        string firstTable = SqliteStudioService.QuoteIdentifier(info.Tables[0].Name);
        return $"SELECT *\nFROM {firstTable}\nLIMIT 100;";
    }

    private void PruneDeadTabRefs()
    {
        _openTabs.RemoveAll(wr => !wr.TryGetTarget(out _));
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
