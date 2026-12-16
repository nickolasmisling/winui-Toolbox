using System.Text.Json;
using Toolbox.Contracts;

namespace Toolbox.App.Services;

/// <summary>
/// Discovers, validates, loads, hot-reloads, and manages the lifecycle of dynamically loaded extensions.
/// </summary>
public sealed class ExtensionManager
{
    public const string HostSettingsId = "toolbox.host";
    public const string DisabledExtensionsKey = "disabledExtensions";

    private static readonly JsonSerializerOptions ManifestJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private readonly IWorkbenchService _workbench;
    private readonly ICommandRegistry _commands;
    private readonly IFileActionRegistry _fileActions;
    private readonly IEventBus _events;
    private readonly ISettingsStore _settings;
    private readonly IExtensionLogger _logger;
    private readonly IntPtr _mainWindowHandle;
    private readonly Action<string>? _onCleanupExtensionWorkbench;

    private readonly List<ExtensionDescriptor> _descriptors = new();
    private readonly List<LoadedExtensionHandle> _activeExtensions = new();
    private IReadOnlyList<string>? _lastCustomSearchDirectories;

    public ExtensionManager(
        IWorkbenchService workbench,
        ICommandRegistry commands,
        IEventBus events,
        ISettingsStore settings,
        IExtensionLogger logger,
        IntPtr mainWindowHandle,
        IFileActionRegistry? fileActions = null,
        Action<string>? onCleanupExtensionWorkbench = null)
    {
        _workbench = workbench;
        _commands = commands;
        _fileActions = fileActions ?? new FileActionRegistry(logger);
        _events = events;
        _settings = settings;
        _logger = logger;
        _mainWindowHandle = mainWindowHandle;
        _onCleanupExtensionWorkbench = onCleanupExtensionWorkbench;
    }

    public event Action? ExtensionsChanged;

    public IReadOnlyList<ExtensionDescriptor> Extensions => _descriptors;

    public IFileActionRegistry FileActions => _fileActions;

    public IReadOnlyList<string> SearchDirectories { get; private set; } = Array.Empty<string>();

    public string PrimaryExtensionsFolder
    {
        get
        {
            var devArtifacts = FindDevArtifactsExtensionsDir();
            if (!string.IsNullOrEmpty(devArtifacts) && Directory.Exists(devArtifacts))
            {
                return devArtifacts;
            }

            var appLocal = Path.Combine(AppContext.BaseDirectory, "extensions");
            Directory.CreateDirectory(appLocal);
            return appLocal;
        }
    }

    public void DiscoverAndLoadAll(IEnumerable<string>? customSearchDirectories = null)
    {
        if (customSearchDirectories is not null)
        {
            _lastCustomSearchDirectories = customSearchDirectories
                .Where(d => !string.IsNullOrWhiteSpace(d))
                .Select(Path.GetFullPath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        var searchDirs = customSearchDirectories is not null
            ? _lastCustomSearchDirectories!.ToList()
            : ResolveSearchDirectories();
        SearchDirectories = searchDirs;

        var disabledIds = GetDisabledExtensionIds();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        _logger.Info("ExtensionHost", $"Scanning {searchDirs.Count} extension search location(s)...");
        foreach (var dir in searchDirs)
        {
            _logger.Info("ExtensionHost", $"  Search path: {dir} (exists: {Directory.Exists(dir)})");
        }

        foreach (var rootDir in searchDirs)
        {
            if (!Directory.Exists(rootDir))
            {
                continue;
            }

            string[] subDirs;
            try
            {
                subDirs = Directory.GetDirectories(rootDir);
            }
            catch (Exception ex)
            {
                _logger.Warning("ExtensionHost", $"Could not enumerate directory '{rootDir}': {ex.Message}");
                continue;
            }

            Array.Sort(subDirs, StringComparer.OrdinalIgnoreCase);

            foreach (var extDir in subDirs)
            {
                var manifestPath = Path.Combine(extDir, "extension.json");
                if (!File.Exists(manifestPath))
                {
                    continue;
                }

                LoadExtensionFromDirectory(extDir, manifestPath, disabledIds, seenIds);
            }
        }

        var loadedCount = _descriptors.Count(d => d.Status == ExtensionLoadStatus.Loaded);
        var disabledCount = _descriptors.Count(d => d.Status == ExtensionLoadStatus.Disabled);
        var failedCount = _descriptors.Count(d => d.Status == ExtensionLoadStatus.Failed);
        _logger.Info("ExtensionHost",
            $"Discovery complete: {loadedCount} loaded, {disabledCount} disabled, {failedCount} failed.");

        ExtensionsChanged?.Invoke();
    }

    /// <summary>
    /// Live hot-reload: cleanly unloads all active extensions (removing all ActivityBar items,
    /// Commands, FileActions, StatusBar items, Tabs, and EventBus subscriptions, and unloading
    /// collectible AssemblyLoadContexts) and re-discovers/loads everything from disk.
    /// </summary>
    public void ReloadAll(IEnumerable<string>? customSearchDirectories = null)
    {
        _logger.Info("ExtensionHost", "Hot-reloading all extensions...");
        DeactivateAll();
        _descriptors.Clear();
        DiscoverAndLoadAll(customSearchDirectories ?? _lastCustomSearchDirectories);
    }

    public bool IsExtensionDisabled(string extensionId)
    {
        var disabled = GetDisabledExtensionIds();
        return disabled.Contains(extensionId);
    }

    public void SetExtensionEnabled(string extensionId, bool enabled)
    {
        var disabled = GetDisabledExtensionIds();
        if (enabled)
        {
            disabled.Remove(extensionId);
        }
        else
        {
            disabled.Add(extensionId);
        }

        _settings.Set(HostSettingsId, DisabledExtensionsKey, disabled.OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ToList());
        _logger.Info("ExtensionHost", $"Extension '{extensionId}' marked {(enabled ? "enabled" : "disabled")} in settings.");
    }

    /// <summary>
    /// Persists enable/disable state AND immediately unloads or hot-loads the target extension
    /// in the live workbench without restarting the application.
    /// </summary>
    public bool SetExtensionEnabledLive(string extensionId, bool enabled)
    {
        SetExtensionEnabled(extensionId, enabled);

        var descriptorIndex = _descriptors.FindIndex(d =>
            string.Equals(d.Manifest.Id, extensionId, StringComparison.OrdinalIgnoreCase));

        if (!enabled)
        {
            var handle = _activeExtensions.FirstOrDefault(h =>
                string.Equals(h.Descriptor.Manifest.Id, extensionId, StringComparison.OrdinalIgnoreCase));

            if (handle is not null)
            {
                UnloadExtensionHandle(handle);
                _activeExtensions.Remove(handle);
            }

            if (descriptorIndex >= 0)
            {
                _descriptors[descriptorIndex].Status = ExtensionLoadStatus.Disabled;
                _descriptors[descriptorIndex].ErrorMessage = null;
                _descriptors[descriptorIndex].ContributedCommandIds = Array.Empty<string>();
            }

            ExtensionsChanged?.Invoke();
            return true;
        }
        else
        {
            if (descriptorIndex < 0)
            {
                ReloadAll();
                return true;
            }

            var existing = _descriptors[descriptorIndex];
            if (existing.Status == ExtensionLoadStatus.Loaded)
            {
                return true;
            }

            var manifestPath = Path.Combine(existing.Directory, "extension.json");
            if (!File.Exists(manifestPath))
            {
                ReloadAll();
                return false;
            }

            _descriptors.RemoveAt(descriptorIndex);
            var seen = new HashSet<string>(
                _descriptors.Select(d => d.Manifest.Id),
                StringComparer.OrdinalIgnoreCase);

            LoadExtensionFromDirectory(existing.Directory, manifestPath, GetDisabledExtensionIds(), seen);
            ExtensionsChanged?.Invoke();

            var reloaded = _descriptors.FirstOrDefault(d =>
                string.Equals(d.Manifest.Id, extensionId, StringComparison.OrdinalIgnoreCase));
            return reloaded?.Status == ExtensionLoadStatus.Loaded;
        }
    }

    public void DeactivateAll()
    {
        var snapshot = _activeExtensions.ToList();
        _activeExtensions.Clear();

        foreach (var handle in snapshot)
        {
            UnloadExtensionHandle(handle);
        }
    }

    private void UnloadExtensionHandle(LoadedExtensionHandle handle)
    {
        var extId = handle.Descriptor.Manifest.Id;
        var extName = handle.Descriptor.Manifest.Name;

        try
        {
            handle.Instance.Deactivate();
            _logger.Info("ExtensionHost", $"Deactivated '{extName}' ({extId}).");
        }
        catch (Exception ex)
        {
            _logger.Error("ExtensionHost", $"Error deactivating '{extId}'.", ex);
        }

        // Clean up every host resource registered through the extension's scoped proxies
        handle.ScopedEventBus.DisposeAllSubscriptions();

        if (_commands is CommandRegistry cmdRegistry)
        {
            cmdRegistry.UnregisterByExtension(extId);
        }

        _fileActions.UnregisterByExtension(extId);

        foreach (var statusId in handle.ScopedWorkbench.RegisteredStatusBarIds)
        {
            _workbench.RemoveStatusBarItem(statusId);
        }

        foreach (var tabId in handle.ScopedWorkbench.OpenedTabIds)
        {
            _workbench.CloseTab(tabId);
        }

        _onCleanupExtensionWorkbench?.Invoke(extId);

        try
        {
            handle.LoadContext.Unload();
        }
        catch (Exception ex)
        {
            _logger.Warning("ExtensionHost", $"Could not unload AssemblyLoadContext for '{extId}': {ex.Message}");
        }
    }

    private void LoadExtensionFromDirectory(
        string extDir,
        string manifestPath,
        HashSet<string> disabledIds,
        HashSet<string> seenIds)
    {
        ExtensionManifest? manifest;
        try
        {
            var json = File.ReadAllText(manifestPath);
            manifest = JsonSerializer.Deserialize<ExtensionManifest>(json, ManifestJsonOptions);
        }
        catch (Exception ex)
        {
            var dirName = Path.GetFileName(extDir);
            _logger.Error("ExtensionHost", $"Failed to parse manifest '{manifestPath}'.", ex);
            _descriptors.Add(new ExtensionDescriptor
            {
                Manifest = new ExtensionManifest { Id = dirName, Name = dirName },
                Status = ExtensionLoadStatus.Failed,
                ErrorMessage = $"Invalid extension.json: {ex.Message}",
                Directory = extDir
            });
            return;
        }

        if (manifest is null || string.IsNullOrWhiteSpace(manifest.Id))
        {
            var dirName = Path.GetFileName(extDir);
            _descriptors.Add(new ExtensionDescriptor
            {
                Manifest = new ExtensionManifest { Id = dirName, Name = dirName },
                Status = ExtensionLoadStatus.Failed,
                ErrorMessage = "extension.json is missing a valid 'id'.",
                Directory = extDir
            });
            return;
        }

        if (!seenIds.Add(manifest.Id))
        {
            _logger.Info("ExtensionHost", $"Skipping duplicate extension '{manifest.Id}' at '{extDir}' (already discovered).");
            return;
        }

        if (string.IsNullOrWhiteSpace(manifest.Name))
        {
            manifest.Name = manifest.Id;
        }

        if (disabledIds.Contains(manifest.Id))
        {
            _descriptors.Add(new ExtensionDescriptor
            {
                Manifest = manifest,
                Status = ExtensionLoadStatus.Disabled,
                Directory = extDir
            });
            _logger.Info("ExtensionHost", $"Skipped disabled extension '{manifest.Name}' ({manifest.Id}).");
            return;
        }

        var descriptor = new ExtensionDescriptor
        {
            Manifest = manifest,
            Directory = extDir
        };

        ExtensionLoadContext? loadContext = null;
        ScopedEventBus? scopedEvents = null;
        ScopedWorkbenchService? scopedWorkbench = null;

        try
        {
            if (string.IsNullOrWhiteSpace(manifest.EntryAssembly) || string.IsNullOrWhiteSpace(manifest.EntryType))
            {
                throw new InvalidOperationException("extension.json must specify both 'entryAssembly' and 'entryType'.");
            }

            var assemblyPath = Path.Combine(extDir, manifest.EntryAssembly);
            if (!File.Exists(assemblyPath))
            {
                throw new FileNotFoundException($"Entry assembly not found: {assemblyPath}", assemblyPath);
            }

            loadContext = new ExtensionLoadContext(manifest.Id, assemblyPath);
            var assembly = loadContext.LoadAssemblyUnlocked(assemblyPath);

            var entryType = assembly.GetType(manifest.EntryType, throwOnError: false, ignoreCase: false)
                ?? throw new TypeLoadException($"Entry type '{manifest.EntryType}' not found in '{manifest.EntryAssembly}'.");

            if (!typeof(IToolboxExtension).IsAssignableFrom(entryType))
            {
                throw new InvalidOperationException(
                    $"Type '{manifest.EntryType}' does not implement {nameof(IToolboxExtension)}.");
            }

            if (Activator.CreateInstance(entryType) is not IToolboxExtension extensionInstance)
            {
                throw new InvalidOperationException($"Could not instantiate '{manifest.EntryType}'.");
            }

            scopedWorkbench = new ScopedWorkbenchService(_workbench, manifest.Id);
            var scopedCommands = new ScopedCommandRegistry(_commands, manifest.Id);
            var scopedFileActions = new ScopedFileActionRegistry(_fileActions, manifest.Id);
            scopedEvents = new ScopedEventBus(_events);

            var context = new ExtensionContext(
                scopedWorkbench,
                scopedCommands,
                scopedFileActions,
                scopedEvents,
                _settings,
                _logger,
                manifest.Id,
                extDir,
                _mainWindowHandle);

            extensionInstance.Activate(context);

            descriptor.Status = ExtensionLoadStatus.Loaded;
            descriptor.ContributedCommandIds = scopedCommands.ContributedCommandIds.ToList();
            _activeExtensions.Add(new LoadedExtensionHandle(
                descriptor,
                extensionInstance,
                loadContext,
                scopedWorkbench,
                scopedEvents));
            _descriptors.Add(descriptor);

            _logger.Info("ExtensionHost",
                $"Loaded '{manifest.Name}' v{manifest.Version} ({manifest.Id}) from '{extDir}' with {descriptor.ContributedCommandIds.Count} command(s).");
        }
        catch (Exception ex)
        {
            // Clean up any partial registrations if Activate() failed midway
            scopedEvents?.DisposeAllSubscriptions();
            if (_commands is CommandRegistry cmdRegistry)
            {
                cmdRegistry.UnregisterByExtension(manifest.Id);
            }
            _fileActions.UnregisterByExtension(manifest.Id);
            if (scopedWorkbench is not null)
            {
                foreach (var statusId in scopedWorkbench.RegisteredStatusBarIds)
                {
                    _workbench.RemoveStatusBarItem(statusId);
                }
            }
            _onCleanupExtensionWorkbench?.Invoke(manifest.Id);
            try { loadContext?.Unload(); } catch { }

            descriptor.Status = ExtensionLoadStatus.Failed;
            descriptor.ErrorMessage = ex.Message;
            _descriptors.Add(descriptor);
            _logger.Error("ExtensionHost", $"Failed to load extension '{manifest.Id}' from '{extDir}'.", ex);
        }
    }

    private HashSet<string> GetDisabledExtensionIds()
    {
        var saved = _settings.Get<List<string>>(HostSettingsId, DisabledExtensionsKey);
        return saved is null
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(saved, StringComparer.OrdinalIgnoreCase);
    }

    private static List<string> ResolveSearchDirectories()
    {
        var dirs = new List<string>();

        void AddUnique(string? candidate)
        {
            if (string.IsNullOrWhiteSpace(candidate))
            {
                return;
            }

            var full = Path.GetFullPath(candidate);
            if (!dirs.Contains(full, StringComparer.OrdinalIgnoreCase))
            {
                dirs.Add(full);
            }
        }

        AddUnique(Environment.GetEnvironmentVariable("TOOLBOX_EXTENSIONS_DIR"));

        var appLocal = Path.Combine(AppContext.BaseDirectory, "extensions");
        try
        {
            Directory.CreateDirectory(appLocal);
        }
        catch
        {
            // Ignore if deployed in read-only folder.
        }
        AddUnique(appLocal);

        AddUnique(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WinUIToolbox",
            "extensions"));

        AddUnique(FindDevArtifactsExtensionsDir());

        return dirs;
    }

    public static string? FindDevArtifactsExtensionsDir()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 8 && current is not null; i++)
        {
            var slnPath = Path.Combine(current.FullName, "WinUIToolbox.sln");
            var artifactsExt = Path.Combine(current.FullName, "artifacts", "extensions");
            if (File.Exists(slnPath) || Directory.Exists(artifactsExt))
            {
                return artifactsExt;
            }

            current = current.Parent;
        }

        return null;
    }

    public static string? FindRepoRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 8 && current is not null; i++)
        {
            if (File.Exists(Path.Combine(current.FullName, "WinUIToolbox.sln")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        return null;
    }

    private sealed record LoadedExtensionHandle(
        ExtensionDescriptor Descriptor,
        IToolboxExtension Instance,
        ExtensionLoadContext LoadContext,
        ScopedWorkbenchService ScopedWorkbench,
        ScopedEventBus ScopedEventBus);
}
