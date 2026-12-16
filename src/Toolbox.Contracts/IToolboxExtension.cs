namespace Toolbox.Contracts;

/// <summary>
/// Entry-point contract implemented by every dynamically loaded WinUI Toolbox extension.
/// </summary>
public interface IToolboxExtension
{
    /// <summary>
    /// Called once when the host activates the extension. Register activity bar items,
    /// commands, event subscriptions, and status bar items here.
    /// </summary>
    void Activate(IExtensionContext context);

    /// <summary>
    /// Called when the host is shutting down or deactivating the extension.
    /// Release resources and subscriptions here.
    /// </summary>
    void Deactivate();
}
