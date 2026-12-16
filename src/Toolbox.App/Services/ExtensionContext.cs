using Toolbox.Contracts;

namespace Toolbox.App.Services;

/// <summary>
/// Per-extension scoped <see cref="IExtensionContext"/> that automatically tags and tracks
/// every Activity Bar item, Command, File Action, Status Bar item, EventBus subscription,
/// and Tab registered by that extension for clean hot-unload and hot-reload.
/// </summary>
internal sealed class ExtensionContext : IExtensionContext
{
    public ExtensionContext(
        IWorkbenchService workbench,
        ICommandRegistry commands,
        IFileActionRegistry fileActions,
        IEventBus events,
        ISettingsStore settings,
        IExtensionLogger logger,
        string extensionId,
        string extensionDirectory,
        IntPtr mainWindowHandle)
    {
        Workbench = workbench;
        Commands = commands;
        FileActions = fileActions;
        Events = events;
        Settings = settings;
        Logger = logger;
        ExtensionId = extensionId;
        ExtensionDirectory = extensionDirectory;
        MainWindowHandle = mainWindowHandle;
    }

    public IWorkbenchService Workbench { get; }

    public ICommandRegistry Commands { get; }

    public IFileActionRegistry FileActions { get; }

    public IEventBus Events { get; }

    public ISettingsStore Settings { get; }

    public IExtensionLogger Logger { get; }

    public string ExtensionId { get; }

    public string ExtensionDirectory { get; }

    public IntPtr MainWindowHandle { get; }
}

internal sealed class ScopedFileActionRegistry : IFileActionRegistry
{
    private readonly IFileActionRegistry _inner;
    private readonly string _extensionId;

    public ScopedFileActionRegistry(IFileActionRegistry inner, string extensionId)
    {
        _inner = inner;
        _extensionId = extensionId;
    }

    public void RegisterFileAction(FileActionContribution action)
    {
        action.ExtensionId ??= _extensionId;
        _inner.RegisterFileAction(action);
    }

    public void UnregisterByExtension(string extensionId) => _inner.UnregisterByExtension(extensionId);

    public IReadOnlyList<FileActionContribution> GetActionsForPath(string path, bool isDirectory) =>
        _inner.GetActionsForPath(path, isDirectory);

    public IReadOnlyList<FileActionContribution> GetMultiSelectActions(IReadOnlyList<string> paths) =>
        _inner.GetMultiSelectActions(paths);

    public IReadOnlyList<FileActionContribution> GetAllActions() => _inner.GetAllActions();
}

internal sealed class ScopedEventBus : IEventBus
{
    private readonly IEventBus _inner;
    private readonly object _sync = new();
    private readonly List<IDisposable> _subscriptions = new();

    public ScopedEventBus(IEventBus inner)
    {
        _inner = inner;
    }

    public IDisposable Subscribe<T>(string topic, Action<T> handler)
    {
        var token = _inner.Subscribe(topic, handler);
        lock (_sync)
        {
            _subscriptions.Add(token);
        }
        return token;
    }

    public void Publish<T>(string topic, T payload) => _inner.Publish(topic, payload);

    public void DisposeAllSubscriptions()
    {
        List<IDisposable> copy;
        lock (_sync)
        {
            copy = _subscriptions.ToList();
            _subscriptions.Clear();
        }

        foreach (var sub in copy)
        {
            try
            {
                sub.Dispose();
            }
            catch
            {
                // Best-effort cleanup during extension unload.
            }
        }
    }
}

internal sealed class ScopedWorkbenchService : IWorkbenchService
{
    private readonly IWorkbenchService _inner;
    private readonly string _extensionId;
    private readonly object _sync = new();
    private readonly HashSet<string> _activityBarIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _statusBarIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _tabIds = new(StringComparer.OrdinalIgnoreCase);

    public ScopedWorkbenchService(IWorkbenchService inner, string extensionId)
    {
        _inner = inner;
        _extensionId = extensionId;
    }

    public IReadOnlyList<string> RegisteredActivityBarIds
    {
        get { lock (_sync) { return _activityBarIds.ToList(); } }
    }

    public IReadOnlyList<string> RegisteredStatusBarIds
    {
        get { lock (_sync) { return _statusBarIds.ToList(); } }
    }

    public IReadOnlyList<string> OpenedTabIds
    {
        get { lock (_sync) { return _tabIds.ToList(); } }
    }

    public void RegisterActivityBarItem(ActivityBarContribution item)
    {
        item.ExtensionId ??= _extensionId;
        if (!string.IsNullOrWhiteSpace(item.Id))
        {
            lock (_sync) { _activityBarIds.Add(item.Id); }
        }
        _inner.RegisterActivityBarItem(item);
    }

    public void OpenTab(TabDescriptor tab)
    {
        tab.ExtensionId ??= _extensionId;
        if (!string.IsNullOrWhiteSpace(tab.Id))
        {
            lock (_sync) { _tabIds.Add(tab.Id); }
        }
        _inner.OpenTab(tab);
    }

    public void OpenTabInSplit(TabDescriptor tab)
    {
        tab.ExtensionId ??= _extensionId;
        if (!string.IsNullOrWhiteSpace(tab.Id))
        {
            lock (_sync) { _tabIds.Add(tab.Id); }
        }
        _inner.OpenTabInSplit(tab);
    }

    public void CloseTab(string tabId)
    {
        lock (_sync) { _tabIds.Remove(tabId); }
        _inner.CloseTab(tabId);
    }

    public void UpdateTabTitle(string tabId, string title, string? tooltip = null) =>
        _inner.UpdateTabTitle(tabId, title, tooltip);

    public void FocusTab(string tabId) => _inner.FocusTab(tabId);

    public IReadOnlyList<string> GetOpenTabIds() => _inner.GetOpenTabIds();

    public void ShowNotification(string title, string message, NotificationLevel level = NotificationLevel.Info) =>
        _inner.ShowNotification(title, message, level);

    public void SetStatusBarItem(StatusBarItem item)
    {
        item.ExtensionId ??= _extensionId;
        if (!string.IsNullOrWhiteSpace(item.Id))
        {
            lock (_sync) { _statusBarIds.Add(item.Id); }
        }
        _inner.SetStatusBarItem(item);
    }

    public void RemoveStatusBarItem(string id)
    {
        lock (_sync) { _statusBarIds.Remove(id); }
        _inner.RemoveStatusBarItem(id);
    }

    public void OpenSidebar(string activityId) => _inner.OpenSidebar(activityId);

    public void DispatchOnUIThread(Action action) => _inner.DispatchOnUIThread(action);

    public void CopyToClipboard(string text) => _inner.CopyToClipboard(text);

    public string GetActiveThemeName() => _inner.GetActiveThemeName();
}
