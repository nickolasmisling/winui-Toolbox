namespace Toolbox.Contracts;

public interface IWorkbenchService
{
    void RegisterActivityBarItem(ActivityBarContribution item);

    void OpenTab(TabDescriptor tab);

    void CloseTab(string tabId);

    void ShowNotification(string title, string message, NotificationLevel level = NotificationLevel.Info);

    void SetStatusBarItem(StatusBarItem item);

    void RemoveStatusBarItem(string id);

    void OpenSidebar(string activityId);

    void DispatchOnUIThread(Action action);

    /// <summary>
    /// Opens a tab in the right side-by-side split workbench pane (enabling split view if collapsed).
    /// </summary>
    void OpenTabInSplit(TabDescriptor tab) => OpenTab(tab);

    /// <summary>
    /// Updates the title (and optionally tooltip) of an already-open tab in either the primary or split pane.
    /// </summary>
    void UpdateTabTitle(string tabId, string title, string? tooltip = null) { }

    /// <summary>
    /// Brings an already-open tab into focus across the primary or split pane.
    /// </summary>
    void FocusTab(string tabId) { }

    /// <summary>
    /// Returns the IDs of all currently open tabs across the primary and split workbench panes.
    /// </summary>
    IReadOnlyList<string> GetOpenTabIds() => Array.Empty<string>();

    /// <summary>
    /// Safely copies text to the Windows clipboard on the UI thread.
    /// </summary>
    void CopyToClipboard(string text) { }

    /// <summary>
    /// Returns the name of the active workbench theme (e.g. "Dark Fluent", "Light Fluent", "Midnight Slate", "High Contrast Dark").
    /// </summary>
    string GetActiveThemeName() => "Dark Fluent";
}

public interface ICommandRegistry
{
    void RegisterCommand(CommandContribution command, Func<object?, Task> handler);

    Task ExecuteCommandAsync(string commandId, object? argument = null);

    IReadOnlyList<CommandContribution> GetCommands();

    bool HasCommand(string commandId);
}

public interface IFileActionRegistry
{
    void RegisterFileAction(FileActionContribution action);

    void UnregisterByExtension(string extensionId);

    IReadOnlyList<FileActionContribution> GetActionsForPath(string path, bool isDirectory);

    IReadOnlyList<FileActionContribution> GetMultiSelectActions(IReadOnlyList<string> paths);

    IReadOnlyList<FileActionContribution> GetAllActions();
}

public interface IEventBus
{
    IDisposable Subscribe<T>(string topic, Action<T> handler);

    void Publish<T>(string topic, T payload);
}

public interface ISettingsStore
{
    T? Get<T>(string extensionId, string key, T? defaultValue = default);

    void Set<T>(string extensionId, string key, T value);
}

public interface IExtensionLogger
{
    void Info(string source, string message);

    void Warning(string source, string message);

    void Error(string source, string message, Exception? ex = null);
}
