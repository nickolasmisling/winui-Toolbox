namespace Toolbox.Contracts;

/// <summary>
/// Services and host context supplied to an extension during activation.
/// </summary>
public interface IExtensionContext
{
    IWorkbenchService Workbench { get; }

    ICommandRegistry Commands { get; }

    IFileActionRegistry FileActions { get; }

    IEventBus Events { get; }

    ISettingsStore Settings { get; }

    IExtensionLogger Logger { get; }

    /// <summary>
    /// The manifest ID of the extension owning this context.
    /// </summary>
    string ExtensionId { get; }

    /// <summary>
    /// Absolute directory path containing this extension's <c>extension.json</c> and assemblies.
    /// </summary>
    string ExtensionDirectory { get; }

    /// <summary>
    /// Native HWND of the host window, for <c>WinRT.Interop.InitializeWithWindow.Initialize</c>.
    /// </summary>
    IntPtr MainWindowHandle { get; }
}
