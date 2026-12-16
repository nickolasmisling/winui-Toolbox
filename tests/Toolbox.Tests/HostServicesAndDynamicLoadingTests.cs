using System.IO.Compression;
using System.Reflection;
using System.Runtime.Loader;
using Toolbox.App.Services;
using Toolbox.Contracts;
using Xunit;

namespace Toolbox.Tests;

public sealed class HostServicesAndDynamicLoadingTests : IDisposable
{
    private readonly string _tempDir;

    public HostServicesAndDynamicLoadingTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"WinUIToolbox_HostTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Ignore cleanup lock races.
        }
    }

    private static string ArtifactsExtensionsDir
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null)
            {
                var candidate = Path.Combine(dir.FullName, "artifacts", "extensions");
                if (Directory.Exists(candidate))
                {
                    return candidate;
                }
                dir = dir.Parent;
            }
            throw new DirectoryNotFoundException("Could not locate artifacts\\extensions directory.");
        }
    }

    [Fact]
    public async Task CommandPalette_PrefersRecentTiesWithoutPromotingWeakerMatches()
    {
        var registry = new CommandRegistry();
        foreach (var id in new[] { "open.alpha", "open.beta", "reopen" })
        {
            registry.RegisterCommand(new CommandContribution { Id = id, Title = id }, _ => Task.CompletedTask);
        }
        await registry.ExecuteCommandAsync("OPEN.BETA");
        await registry.ExecuteCommandAsync("reopen");

        Assert.Equal(new[] { "open.beta", "open.alpha", "reopen" },
            registry.SearchWithRecents("open").Select(x => x.Command.Id));
        Assert.Equal("open.alpha", registry.Search("open")[0].Id);
        Assert.Equal("reopen", registry.SearchWithRecents("")[0].Command.Id);
    }

    [Fact]
    public async Task CommandRegistry_RegistersExecutesFuzzySearchesRecentsAndUnregistersByExtension()
    {
        var logger = new ExtensionLogger();
        var registry = new CommandRegistry(logger);
        var changedCount = 0;
        registry.CommandsChanged += () => changedCount++;

        object? receivedArg = null;
        registry.RegisterCommand(
            new CommandContribution { Id = "fileExplorer.openTab", Title = "Open Full File Explorer", Category = "File Explorer", ExtensionId = "toolbox.file-explorer" },
            arg => { receivedArg = arg; return Task.CompletedTask; });

        registry.RegisterCommand(
            new CommandContribution { Id = "jsonSchema.newBuilder", Title = "New Schema Workspace", Category = "JSON Schema", ExtensionId = "toolbox.json-schema-builder" },
            _ => Task.CompletedTask);

        Assert.Equal(2, changedCount);
        Assert.True(registry.HasCommand("fileExplorer.openTab"));
        Assert.True(registry.HasCommand("FILEEXPLORER.OPENTAB"));
        Assert.False(registry.HasCommand("nonexistent.cmd"));

        await registry.ExecuteCommandAsync("jsonSchema.newBuilder");
        await registry.ExecuteCommandAsync("fileExplorer.openTab", @"C:\projects");
        Assert.Equal(@"C:\projects", receivedArg);

        var withRecents = registry.SearchWithRecents(null);
        Assert.Equal("fileExplorer.openTab", withRecents[0].Command.Id);
        Assert.True(withRecents[0].IsRecent);
        Assert.Equal("jsonSchema.newBuilder", withRecents[1].Command.Id);
        Assert.True(withRecents[1].IsRecent);

        await registry.ExecuteCommandAsync("missing.cmd");
        Assert.Contains(logger.GetEntries(), e => e.Level == LogLevel.Warning && e.Message.Contains("missing.cmd"));

        var fuzzy = registry.Search("fex");
        Assert.Single(fuzzy);
        Assert.Equal("fileExplorer.openTab", fuzzy[0].Id);

        var byId = registry.Search("newBuilder");
        Assert.Single(byId);
        Assert.Equal("jsonSchema.newBuilder", byId[0].Id);

        var removed = registry.UnregisterByExtension("toolbox.file-explorer");
        Assert.Equal(1, removed);
        Assert.False(registry.HasCommand("fileExplorer.openTab"));
        Assert.True(registry.HasCommand("jsonSchema.newBuilder"));
        Assert.DoesNotContain("fileExplorer.openTab", registry.RecentCommandIds);
    }

    [Fact]
    public void EventBus_DeliversTypedMessages_IsolatesExceptions_AndUnsubscribes()
    {
        var logger = new ExtensionLogger();
        var bus = new EventBus(logger);

        var received = new List<string>();
        var intReceived = new List<int>();

        using var sub1 = bus.Subscribe<string>("file.selected", s => received.Add($"A:{s}"));
        var sub2 = bus.Subscribe<string>("file.selected", _ => throw new InvalidOperationException("boom"));
        using var sub3 = bus.Subscribe<string>("file.selected", s => received.Add($"C:{s}"));
        using var subInt = bus.Subscribe<int>("file.selected", i => intReceived.Add(i));

        bus.Publish("FILE.SELECTED", "test.json");

        Assert.Equal(["A:test.json", "C:test.json"], received);
        Assert.Empty(intReceived);
        Assert.Contains(logger.GetEntries(), e => e.Level == LogLevel.Error && e.Message.Contains("FILE.SELECTED"));

        sub2.Dispose();
        sub2.Dispose();

        bus.Publish("file.selected", 42);
        Assert.Equal([42], intReceived);
    }

    [Fact]
    public void FileActionRegistry_MatchesSingleMultiDotWildcardFolderAndMultiSelect()
    {
        var logger = new ExtensionLogger();
        var registry = new FileActionRegistry(logger);

        registry.RegisterFileAction(new FileActionContribution
        {
            Id = "act.json",
            Title = "Generate Schema",
            CommandId = "jsonSchema.generateFromFile",
            Extensions = [".json"],
            Priority = 100,
            ExtensionId = "toolbox.json-schema-builder"
        });
        registry.RegisterFileAction(new FileActionContribution
        {
            Id = "act.schemaJson",
            Title = "Edit Schema",
            CommandId = "jsonSchema.importSchema",
            Extensions = [".schema.json"],
            Priority = 95,
            ExtensionId = "toolbox.json-schema-builder"
        });
        registry.RegisterFileAction(new FileActionContribution
        {
            Id = "act.hash",
            Title = "Hash File",
            CommandId = "devTools.hashFile",
            Extensions = ["*"],
            Priority = 60,
            ExtensionId = "toolbox.dev-tools"
        });
        registry.RegisterFileAction(new FileActionContribution
        {
            Id = "act.diff",
            Title = "Compare Files",
            CommandId = "devTools.diffFiles",
            Extensions = ["*"],
            Priority = 85,
            SupportsMultiSelect = true,
            ExtensionId = "toolbox.dev-tools"
        });
        registry.RegisterFileAction(new FileActionContribution
        {
            Id = "act.term",
            Title = "Open Terminal Here",
            CommandId = "terminal.openInFolder",
            Extensions = ["folder"],
            Priority = 90,
            ExtensionId = "toolbox.terminal-runner"
        });

        var schemaActions = registry.GetActionsForPath(@"C:\work\user.schema.json", isDirectory: false);
        Assert.Equal(["act.json", "act.schemaJson", "act.hash"], schemaActions.Select(a => a.Id));

        var txtActions = registry.GetActionsForPath(@"C:\work\notes.txt", isDirectory: false);
        Assert.Equal(["act.hash"], txtActions.Select(a => a.Id));

        var dirActions = registry.GetActionsForPath(@"C:\work", isDirectory: true);
        Assert.Equal(["act.term"], dirActions.Select(a => a.Id));

        var fileA = Path.Combine(_tempDir, "a.txt");
        var fileB = Path.Combine(_tempDir, "b.txt");
        File.WriteAllText(fileA, "A");
        File.WriteAllText(fileB, "B");
        var multiActions = registry.GetMultiSelectActions([fileA, fileB]);
        Assert.Single(multiActions);
        Assert.Equal("act.diff", multiActions[0].Id);
        Assert.Empty(registry.GetMultiSelectActions([fileA]));

        registry.UnregisterByExtension("toolbox.dev-tools");
        Assert.Empty(registry.GetMultiSelectActions([fileA, fileB]));
        Assert.DoesNotContain(registry.GetAllActions(), a => a.ExtensionId == "toolbox.dev-tools");
    }

    [Fact]
    public void JsonSettingsStore_PersistsAcrossInstances_AndRecoversFromCorruptJson()
    {
        var settingsPath = Path.Combine(_tempDir, "settings.json");

        var store1 = new JsonSettingsStore(settingsPath);
        Assert.Equal("fallback", store1.Get("ext.a", "missing", "fallback"));

        store1.Set("ext.a", "theme", "Dark");
        store1.Set("ext.a", "disabled", new List<string> { "x.y", "z.w" });
        store1.Set("ext.b", "port", 8080);

        var store2 = new JsonSettingsStore(settingsPath);
        Assert.Equal("Dark", store2.Get<string>("EXT.A", "THEME"));
        Assert.Equal(["x.y", "z.w"], store2.Get<List<string>>("ext.a", "disabled"));
        Assert.Equal(8080, store2.Get<int>("ext.b", "port"));

        File.WriteAllText(settingsPath, "{ not valid json !!!");
        var store3 = new JsonSettingsStore(settingsPath);
        Assert.Equal("safe", store3.Get("ext.a", "theme", "safe"));
    }

    [Fact]
    public void NotificationHistoryService_RecordsCapsAndClears()
    {
        var history = new NotificationHistoryService();
        var observed = new List<NotificationRecord>();
        history.NotificationRecorded += r => observed.Add(r);

        history.Record("Build", "Compiled cleanly", NotificationLevel.Success, "Host");
        history.Record("Schema", "2 errors found", NotificationLevel.Warning, "JSON Schema");

        Assert.Equal(2, history.Count);
        Assert.Equal(2, observed.Count);
        Assert.Equal("Build", history.GetRecords()[0].Title);

        history.Clear();
        Assert.Equal(0, history.Count);
        Assert.Empty(history.GetRecords());
    }

    [Fact]
    public void ExtensionPackageService_ExportsInstallsBlocksZipSlipAndUninstallsUserExtensions()
    {
        var userRoot = Path.Combine(_tempDir, "user-extensions");
        var pkgService = new ExtensionPackageService(userRoot);

        // Export an actual built extension (diagram-studio) as .tbx
        var diagramDir = Path.Combine(ArtifactsExtensionsDir, "diagram-studio");
        var tbxPath = Path.Combine(_tempDir, "diagram-studio.tbx");
        var exportRes = pkgService.ExportExtensionPackage(diagramDir, tbxPath);
        Assert.True(exportRes.Success, exportRes.ErrorMessage);
        Assert.True(File.Exists(tbxPath));
        Assert.True(exportRes.FileCount >= 2);
        Assert.Equal("toolbox.diagram-studio", exportRes.Manifest?.Id);

        // Install the .tbx into userRoot
        var installRes = pkgService.InstallExtensionPackage(tbxPath);
        Assert.True(installRes.Success, installRes.ErrorMessage);
        Assert.Equal("toolbox.diagram-studio", installRes.Manifest?.Id);
        Assert.True(pkgService.IsUserInstalledExtension(installRes.TargetPath));
        Assert.False(pkgService.IsUserInstalledExtension(diagramDir));
        Assert.True(File.Exists(Path.Combine(installRes.TargetPath!, "extension.json")));
        Assert.True(File.Exists(Path.Combine(installRes.TargetPath!, "Toolbox.Extension.DiagramStudio.dll")));

        // Zip-Slip attack archive must be blocked BEFORE any file escapes
        var maliciousZip = Path.Combine(_tempDir, "evil.tbx");
        using (var zip = ZipFile.Open(maliciousZip, ZipArchiveMode.Create))
        {
            var e = zip.CreateEntry("../escaped.txt");
            using var w = new StreamWriter(e.Open());
            w.Write("pwned");
        }
        var blockedRes = pkgService.InstallExtensionPackage(maliciousZip);
        Assert.False(blockedRes.Success);
        Assert.Contains("Zip-Slip", blockedRes.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(Path.Combine(userRoot, "escaped.txt")));

        // Refuses to uninstall built-in artifacts extension; allows uninstalling user-installed copy
        var refuseBuiltIn = pkgService.UninstallUserExtension(diagramDir);
        Assert.False(refuseBuiltIn.Success);

        var uninstallRes = pkgService.UninstallUserExtension(installRes.TargetPath!);
        Assert.True(uninstallRes.Success, uninstallRes.ErrorMessage);
        Assert.False(Directory.Exists(installRes.TargetPath!));
    }

    [Fact]
    public void WorkspaceProfileService_FiltersProfilesPersistsPinsAndReordersActivities()
    {
        var settingsPath = Path.Combine(_tempDir, "profile-settings.json");
        var settings = new JsonSettingsStore(settingsPath);
        var svc = new WorkspaceProfileService(settings);

        var activities = new List<ActivityBarContribution>
        {
            new() { Id = "fe", ExtensionId = "toolbox.file-explorer", Title = "File Explorer", Order = 10 },
            new() { Id = "sql", ExtensionId = "toolbox.sqlite-studio", Title = "SQLite Studio", Order = 60 },
            new() { Id = "diag", ExtensionId = "toolbox.diagram-studio", Title = "Diagram Studio", Order = 120 },
            new() { Id = "snip", ExtensionId = "toolbox.snippet-vault", Title = "Snippets", Order = 130 }
        };

        // Default "All Tools" shows all 4
        Assert.Equal(WorkspaceProfileService.AllToolsProfileId, svc.ActiveProfileId);
        Assert.Equal(4, svc.GetVisibleOrderedActivities(activities).Count);

        // Switch to "Architecture & Notes" profile -> excludes SQLite
        svc.SetActiveProfile(WorkspaceProfileService.ArchitectureNotesProfileId);
        var archVisible = svc.GetVisibleOrderedActivities(activities);
        Assert.DoesNotContain(archVisible, a => a.ExtensionId == "toolbox.sqlite-studio");
        Assert.Contains(archVisible, a => a.ExtensionId == "toolbox.diagram-studio");
        Assert.Contains(archVisible, a => a.ExtensionId == "toolbox.snippet-vault");

        // Unpin Diagram Studio & reorder Snippets up
        svc.SetPinned("toolbox.diagram-studio", pinned: false);
        Assert.DoesNotContain(svc.GetVisibleOrderedActivities(activities), a => a.ExtensionId == "toolbox.diagram-studio");

        svc.SetActiveProfile(WorkspaceProfileService.AllToolsProfileId);
        Assert.True(svc.MoveExtensionOrder("toolbox.snippet-vault", -1, activities));

        // Verify persistence across new service instance
        var reloaded = new WorkspaceProfileService(new JsonSettingsStore(settingsPath));
        Assert.False(reloaded.IsPinned("toolbox.diagram-studio"));
        var ordered = reloaded.GetOrderedActivities(activities);
        Assert.Equal("toolbox.snippet-vault", ordered[2].ExtensionId);

        reloaded.ResetOrderAndPins();
        Assert.True(reloaded.IsPinned("toolbox.diagram-studio"));
        Assert.Equal(4, reloaded.GetVisibleOrderedActivities(activities).Count);
    }

    [Fact]
    public void ActionHistoryService_Enforces500EntryRingBufferAndTracksCompletion()
    {
        var history = new ActionHistoryService();
        for (int i = 0; i < ActionHistoryService.MaxEntries + 25; i++)
        {
            var entry = history.RecordStart($"cmd.{i}", $"Title {i}", "Cat", i);
            history.RecordCompletion(entry.EntryId, ActionExecutionStatus.Succeeded, 1.5);
        }

        Assert.Equal(ActionHistoryService.MaxEntries, history.Count);
        var entries = history.GetEntries();
        Assert.Equal("cmd.25", entries[0].CommandId);
        Assert.Equal($"cmd.{ActionHistoryService.MaxEntries + 24}", entries[^1].CommandId);
        Assert.Equal(ActionExecutionStatus.Succeeded, entries[^1].Status);
    }

    [Fact]
    public void ExtensionManager_DynamicallyLoadsAllTwentyFourExtensions_ResolvesPrivateNativeDeps_WiresActions_AndHotReloads()
    {
        var workbench = new FakeWorkbenchService();
        var logger = new ExtensionLogger();
        var commands = new CommandRegistry(logger);
        var fileActions = new FileActionRegistry(logger);
        var events = new EventBus(logger);
        var settings = new JsonSettingsStore(Path.Combine(_tempDir, "host-settings.json"));

        var cleanedExtensions = new List<string>();
        var manager = new ExtensionManager(
            workbench,
            commands,
            events,
            settings,
            logger,
            mainWindowHandle: IntPtr.Zero,
            fileActions: fileActions,
            onCleanupExtensionWorkbench: extId =>
            {
                cleanedExtensions.Add(extId);
                workbench.ActivityBarItems.RemoveAll(a => string.Equals(a.ExtensionId, extId, StringComparison.OrdinalIgnoreCase));
            });

        manager.DiscoverAndLoadAll(new[] { ArtifactsExtensionsDir });

        // All 24 dynamic extensions discovered & loaded
        Assert.Equal(24, manager.Extensions.Count);
        Assert.All(manager.Extensions, ext =>
            Assert.True(ext.Status == ExtensionLoadStatus.Loaded, $"Extension {ext.Manifest.Id} failed: {ext.ErrorMessage}"));

        // Verify Activity Bar items registered in exact order 10..240
        Assert.Equal(24, workbench.ActivityBarItems.Count);
        var orderedActivities = workbench.ActivityBarItems.OrderBy(a => a.Order).ToList();
        Assert.Equal(
            [10, 20, 30, 40, 50, 60, 70, 80, 90, 100, 110, 120, 130, 140, 150, 160, 170, 180, 190, 200, 210, 220, 230, 240],
            orderedActivities.Select(a => a.Order).ToArray());
        Assert.Equal(
            [
                "toolbox.file-explorer.activity",
                "toolbox.json-schema-builder.activity",
                "toolbox.api-client.activity",
                "toolbox.dev-tools.activity",
                "toolbox.terminal-runner.activity",
                "toolbox.sqlite-studio.activity",
                "toolbox.git-workbench.activity",
                "toolbox.markdown-studio.activity",
                "toolbox.data-studio.activity",
                "toolbox.log-inspector.activity",
                "toolbox.network-studio.activity",
                "toolbox.diagram-studio.activity",
                "toolbox.snippet-vault.activity",
                "toolbox.windows-system.activity",
                "toolbox.code-workbench.activity",
                "toolbox.utilities-hub.activity",
                "toolbox.document-studio.activity",
                "toolbox.publishing-studio.activity",
                "toolbox.ai-mcp-studio.activity",
                "toolbox.power-rename.activity",
                "toolbox.crypto-qr-studio.activity",
                "toolbox.hex-compression.activity",
                "toolbox.realtime-api.activity",
                "toolbox.hosts-services.activity"
            ],
            orderedActivities.Select(a => a.Id).ToArray());
        Assert.All(orderedActivities, a => Assert.NotNull(a.CreateSidebarView));

        // Verify cross-extension command wiring across all 24 plugins
        string[] expectedCommands =
        [
            "fileExplorer.openTab", "fileExplorer.openFolder", "fileExplorer.findInFiles", "fileExplorer.diskAnalyzer",
            "jsonSchema.newBuilder", "jsonSchema.generateFromFile", "jsonSchema.generateFromJsonText", "jsonSchema.importSchema",
            "apiClient.newRequest", "apiClient.openHttpFile",
            "devTools.diff", "devTools.diffFiles", "devTools.regex", "devTools.jwt", "devTools.encoders", "devTools.colorCron", "devTools.hashFile",
            "terminal.newSession", "terminal.openInFolder", "terminal.openSystemInspector", "terminal.runTask",
            "sqliteStudio.openWorkspace", "sqliteStudio.openFile", "sqliteStudio.createDemoDb", "sqliteStudio.importCsv",
            "gitWorkbench.openRepo", "gitWorkbench.refresh", "gitWorkbench.openHistory", "gitWorkbench.openChanges",
            "markdownStudio.openStudio", "markdownStudio.newNote", "markdownStudio.todayScratchpad", "markdownStudio.openFile", "markdownStudio.exportHtml",
            "dataStudio.openConverter", "dataStudio.openJsonPath", "dataStudio.openTable", "dataStudio.openFile",
            "logInspector.openWorkspace", "logInspector.openFile", "logInspector.loadSample", "logInspector.windowsEvents",
            "networkStudio.openMockServer", "networkStudio.openProbes", "networkStudio.openTlsDns", "networkStudio.openSubnetCalc", "networkStudio.toggleMockServer",
            "diagramStudio.openStudio", "diagramStudio.openFile", "diagramStudio.exportSvg", "diagramStudio.openTemplate",
            "snippetVault.openSnippets", "snippetVault.openClipboard", "snippetVault.openPipeline", "snippetVault.newSnippet",
            "windowsSystem.openRegistry", "windowsSystem.openDevices", "windowsSystem.openSoftware", "windowsSystem.openTools", "windowsSystem.openEnvironment",
            "codeWorkbench.openEditor", "codeWorkbench.openFile", "codeWorkbench.openPatchReview", "codeWorkbench.openTests", "codeWorkbench.openLibraries",
            "utilitiesHub.openCalculator", "utilitiesHub.openPasswordGen", "utilitiesHub.openScratchDisk", "utilitiesHub.openWebViewer",
            "documentStudio.open", "documentStudio.generate", "documentStudio.extractFile", "documentStudio.openJobs",
            "publishingStudio.openComposer", "publishingStudio.newDesignDoc", "publishingStudio.openTranscript", "publishingStudio.openReferences",
            "aiStudio.openModelClient", "aiStudio.openServer", "aiStudio.toggleServer", "aiStudio.openWorkflows", "aiStudio.runWorkflow",
            "powerRename.openWorkspace", "powerRename.openFolder",
            "cryptoQr.openQr", "cryptoQr.openKeys", "cryptoQr.openAesHmac",
            "hexLab.openHex", "hexLab.openFile", "hexLab.openCompression",
            "realtimeApi.openWebSocket", "realtimeApi.openSse", "realtimeApi.openGraphQl",
            "hostsServices.openHosts", "hostsServices.openServices", "hostsServices.openTasks"
        ];
        foreach (var cmdId in expectedCommands)
        {
            Assert.True(commands.HasCommand(cmdId), $"Expected command '{cmdId}' to be registered.");
        }

        // Verify dynamic FileActionRegistry entries contributed across all 19 extensions
        Assert.Contains(fileActions.GetActionsForPath(@"C:\work\sample.json", false), a => a.CommandId == "jsonSchema.generateFromFile");
        Assert.Contains(fileActions.GetActionsForPath(@"C:\work\requests.http", false), a => a.CommandId == "apiClient.openHttpFile");
        Assert.Contains(fileActions.GetActionsForPath(@"C:\work\app.sqlite", false), a => a.CommandId == "sqliteStudio.openFile");
        Assert.Contains(fileActions.GetActionsForPath(@"C:\work\README.md", false), a => a.CommandId == "markdownStudio.openFile");
        Assert.Contains(fileActions.GetActionsForPath(@"C:\work\deploy.yaml", false), a => a.CommandId == "dataStudio.openFile");
        Assert.Contains(fileActions.GetActionsForPath(@"C:\work\service.jsonl", false), a => a.CommandId == "logInspector.openFile");
        Assert.Contains(fileActions.GetActionsForPath(@"C:\work\arch.mmd", false), a => a.CommandId == "diagramStudio.openFile");
        Assert.Contains(fileActions.GetActionsForPath(@"C:\work\Program.cs", false), a => a.CommandId == "codeWorkbench.openFile");
        Assert.Contains(fileActions.GetActionsForPath(@"C:\work\fix.patch", false), a => a.CommandId == "codeWorkbench.openPatchReview");
        Assert.Contains(fileActions.GetActionsForPath(@"C:\work\index.html", false), a => a.CommandId == "utilitiesHub.openWebViewer");
        Assert.Contains(fileActions.GetActionsForPath(@"C:\work\report.pdf", false), a => a.CommandId == "documentStudio.extractFile");
        Assert.Contains(fileActions.GetActionsForPath(@"C:\work\meeting.srt", false), a => a.CommandId == "publishingStudio.openTranscript");
        Assert.Contains(fileActions.GetActionsForPath(@"C:\work", true), a => a.CommandId == "terminal.openInFolder");
        Assert.Contains(fileActions.GetActionsForPath(@"C:\work", true), a => a.CommandId == "gitWorkbench.openRepo");

        // Verify ExtensionLoadContext private managed + native DLL resolution for sqlite-studio
        var sqliteDll = Path.Combine(ArtifactsExtensionsDir, "sqlite-studio", "Toolbox.Extension.SqliteStudio.dll");
        var sqliteContext = new ExtensionLoadContext("verify-sqlite-deps", sqliteDll);
        Assert.True(sqliteContext.IsCollectible);
        var resolvedSqliteManaged = sqliteContext.ResolveManagedAssemblyPath(new AssemblyName("Microsoft.Data.Sqlite"));
        Assert.NotNull(resolvedSqliteManaged);
        Assert.True(File.Exists(resolvedSqliteManaged));
        var resolvedNativeSqlite = sqliteContext.ResolveUnmanagedDllPath("e_sqlite3");
        Assert.NotNull(resolvedNativeSqlite);
        Assert.True(File.Exists(resolvedNativeSqlite));
        var loadedSqliteAsm = sqliteContext.LoadAssemblyUnlocked(sqliteDll);
        Assert.Same(sqliteContext, AssemblyLoadContext.GetLoadContext(loadedSqliteAsm));
        Assert.True(typeof(IToolboxExtension).IsAssignableFrom(loadedSqliteAsm.GetType("Toolbox.Extension.SqliteStudio.SqliteStudioExtension")));
        sqliteContext.Unload();

        // Live Disable removes commands, file actions, status bar item, and activity bar item immediately
        Assert.True(manager.SetExtensionEnabledLive("toolbox.log-inspector", enabled: false));
        Assert.False(commands.HasCommand("logInspector.openWorkspace"));
        Assert.DoesNotContain(fileActions.GetAllActions(), a => a.CommandId == "logInspector.openFile");
        Assert.DoesNotContain("toolbox.log-inspector.status", workbench.StatusBarItems.Keys);
        Assert.DoesNotContain(workbench.ActivityBarItems, a => a.Id == "toolbox.log-inspector.activity");
        Assert.Equal(ExtensionLoadStatus.Disabled, manager.Extensions.Single(e => e.Manifest.Id == "toolbox.log-inspector").Status);

        // Live Re-enable brings Log Inspector back immediately without restart
        Assert.True(manager.SetExtensionEnabledLive("toolbox.log-inspector", enabled: true));
        Assert.True(commands.HasCommand("logInspector.openWorkspace"));
        Assert.Contains(fileActions.GetAllActions(), a => a.CommandId == "logInspector.openFile");
        Assert.Equal(ExtensionLoadStatus.Loaded, manager.Extensions.Single(e => e.Manifest.Id == "toolbox.log-inspector").Status);

        // Live ReloadAll cleanly unloads and reloads all 24 extensions
        manager.ReloadAll();
        Assert.Equal(24, manager.Extensions.Count);
        Assert.All(manager.Extensions, ext => Assert.Equal(ExtensionLoadStatus.Loaded, ext.Status));

        // DeactivateAll cleans up all 24 status bar items & file actions
        manager.DeactivateAll();
        Assert.Empty(workbench.StatusBarItems);
        Assert.Empty(fileActions.GetAllActions());
        Assert.Equal(24, cleanedExtensions.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void ExtensionManager_RespectsDisabledSetting_AndHandlesMalformedExtensionsGracefully()
    {
        var settingsPath = Path.Combine(_tempDir, "disabled-test-settings.json");
        var settings = new JsonSettingsStore(settingsPath);
        var workbench = new FakeWorkbenchService();
        var logger = new ExtensionLogger();
        var commands = new CommandRegistry(logger);
        var fileActions = new FileActionRegistry(logger);
        var events = new EventBus(logger);

        var preManager = new ExtensionManager(workbench, commands, events, settings, logger, IntPtr.Zero, fileActions);
        preManager.SetExtensionEnabled("toolbox.file-explorer", enabled: false);
        Assert.True(preManager.IsExtensionDisabled("toolbox.file-explorer"));

        var badRoot = Path.Combine(_tempDir, "custom-exts");
        var badJsonDir = Path.Combine(badRoot, "broken-manifest");
        Directory.CreateDirectory(badJsonDir);
        File.WriteAllText(Path.Combine(badJsonDir, "extension.json"), "{ invalid json");

        var missingDllDir = Path.Combine(badRoot, "missing-dll");
        Directory.CreateDirectory(missingDllDir);
        File.WriteAllText(Path.Combine(missingDllDir, "extension.json"), """
        {
          "id": "test.missing-dll",
          "name": "Missing DLL",
          "version": "1.0.0",
          "entryAssembly": "DoesNotExist.dll",
          "entryType": "No.Type"
        }
        """);

        var manager = new ExtensionManager(workbench, commands, events, settings, logger, IntPtr.Zero, fileActions);
        manager.DiscoverAndLoadAll(new[] { ArtifactsExtensionsDir, badRoot });

        var fe = manager.Extensions.Single(e => e.Manifest.Id == "toolbox.file-explorer");
        var js = manager.Extensions.Single(e => e.Manifest.Id == "toolbox.json-schema-builder");
        var broken = manager.Extensions.Single(e => e.Manifest.Id == "broken-manifest");
        var missing = manager.Extensions.Single(e => e.Manifest.Id == "test.missing-dll");

        Assert.Equal(ExtensionLoadStatus.Disabled, fe.Status);
        Assert.Equal(ExtensionLoadStatus.Loaded, js.Status);
        Assert.Equal(ExtensionLoadStatus.Failed, broken.Status);
        Assert.Equal(ExtensionLoadStatus.Failed, missing.Status);

        Assert.False(commands.HasCommand("fileExplorer.openTab"));
        Assert.True(commands.HasCommand("jsonSchema.newBuilder"));

        manager.SetExtensionEnabled("toolbox.file-explorer", enabled: true);
        Assert.False(manager.IsExtensionDisabled("toolbox.file-explorer"));

        manager.DeactivateAll();
    }

    [Fact]
    public void ExtensionScaffoldService_GeneratesValidPureCSharpExtensionProject()
    {
        var scaffold = new ExtensionScaffoldService();
        var parentDir = Path.Combine(_tempDir, "scaffold-src");
        var deployRoot = Path.Combine(_tempDir, "scaffold-deploy");
        Directory.CreateDirectory(parentDir);

        var result = scaffold.Scaffold(new ExtensionScaffoldRequest(
            Name: "Sample Widget",
            Id: "acme.sample-widget",
            Author: "Verifier",
            Description: "A generated test plugin",
            IconGlyph: @"\uE74C",
            TargetParentFolder: parentDir,
            DeployRootFolder: deployRoot));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.True(File.Exists(result.ProjectFilePath));
        Assert.True(File.Exists(Path.Combine(result.ProjectDirectory, "extension.json")));
        Assert.True(File.Exists(Path.Combine(result.ProjectDirectory, "SampleWidgetExtension.cs")));
        Assert.True(File.Exists(Path.Combine(result.ProjectDirectory, "UI", "SampleWidgetSidebarView.cs")));
        Assert.True(File.Exists(Path.Combine(result.ProjectDirectory, "UI", "SampleWidgetTabView.cs")));
        Assert.Empty(Directory.EnumerateFiles(result.ProjectDirectory, "*.xaml", SearchOption.AllDirectories));

        var manifest = System.Text.Json.JsonSerializer.Deserialize<ExtensionManifest>(
            File.ReadAllText(Path.Combine(result.ProjectDirectory, "extension.json")),
            new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.NotNull(manifest);
        Assert.Equal("acme.sample-widget", manifest!.Id);
        Assert.Equal("Toolbox.Extension.SampleWidget.dll", manifest.EntryAssembly);
        Assert.Equal("Toolbox.Extension.SampleWidget.SampleWidgetExtension", manifest.EntryType);
    }

    private sealed class FakeWorkbenchService : IWorkbenchService
    {
        public List<ActivityBarContribution> ActivityBarItems { get; } = new();
        public List<TabDescriptor> OpenedTabs { get; } = new();
        public List<(string Title, string Message, NotificationLevel Level)> Notifications { get; } = new();
        public Dictionary<string, StatusBarItem> StatusBarItems { get; } = new(StringComparer.OrdinalIgnoreCase);

        public void RegisterActivityBarItem(ActivityBarContribution item) => ActivityBarItems.Add(item);
        public void OpenTab(TabDescriptor tab) => OpenedTabs.Add(tab);
        public void CloseTab(string tabId) => OpenedTabs.RemoveAll(t => t.Id == tabId);
        public void ShowNotification(string title, string message, NotificationLevel level = NotificationLevel.Info) =>
            Notifications.Add((title, message, level));
        public void SetStatusBarItem(StatusBarItem item) => StatusBarItems[item.Id] = item;
        public void RemoveStatusBarItem(string id) => StatusBarItems.Remove(id);
        public void OpenSidebar(string activityId) { }
        public void DispatchOnUIThread(Action action) => action();
    }
}
