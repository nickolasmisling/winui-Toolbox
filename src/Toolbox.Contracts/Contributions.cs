using Microsoft.UI.Xaml;

namespace Toolbox.Contracts;

public sealed class ActivityBarContribution
{
    public string Id { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public string IconGlyph { get; set; } = "\uE74C";

    public int Order { get; set; } = 100;

    public Func<UIElement>? CreateSidebarView { get; set; }

    public Func<UIElement>? CreateDefaultMainView { get; set; }

    public string? DefaultCommandId { get; set; }

    public string? ExtensionId { get; set; }
}

public sealed class CommandContribution
{
    public string Id { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public string Category { get; set; } = string.Empty;

    public string? ShortcutHint { get; set; }

    public string? IconGlyph { get; set; }

    public string? ExtensionId { get; set; }
}

public sealed class TabDescriptor
{
    public string Id { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public string? Tooltip { get; set; }

    public string? IconGlyph { get; set; }

    public Func<UIElement> ContentFactory { get; set; } = default!;

    public bool CanClose { get; set; } = true;

    public bool ReuseExisting { get; set; } = true;

    public string? ExtensionId { get; set; }
}

/// <summary>
/// Declarative context menu / preview bar action contributed by an extension for files or folders
/// (VS Code <c>contributes.menus</c> equivalent).
/// </summary>
public sealed class FileActionContribution
{
    public string Id { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public string? IconGlyph { get; set; }

    /// <summary>
    /// Target file extensions or special selectors (case-insensitive):
    /// e.g. <c>[".json"]</c>, <c>[".schema.json"]</c>, <c>["*"]</c> (any file),
    /// <c>["folder"]</c> (directories), or <c>["any"]</c> (files and directories).
    /// </summary>
    public IReadOnlyList<string> Extensions { get; set; } = Array.Empty<string>();

    public string CommandId { get; set; } = string.Empty;

    public int Priority { get; set; } = 0;

    public string? Category { get; set; }

    /// <summary>
    /// When <c>true</c>, this action is returned by <see cref="IFileActionRegistry.GetMultiSelectActions"/>
    /// (e.g. comparing two selected files in a diff viewer).
    /// </summary>
    public bool SupportsMultiSelect { get; set; } = false;

    public string? ExtensionId { get; set; }
}

public enum StatusBarAlignment
{
    Left = 0,
    Right = 1
}

public sealed class StatusBarItem
{
    public string Id { get; set; } = string.Empty;

    public string Text { get; set; } = string.Empty;

    public string? Tooltip { get; set; }

    public StatusBarAlignment Alignment { get; set; } = StatusBarAlignment.Left;

    public int Priority { get; set; } = 0;

    public string? CommandId { get; set; }

    public string? ExtensionId { get; set; }
}

public enum NotificationLevel
{
    Info = 0,
    Success = 1,
    Warning = 2,
    Error = 3
}

public enum ExtensionLoadStatus
{
    Loaded = 0,
    Disabled = 1,
    Failed = 2
}

public sealed class ExtensionDescriptor
{
    public ExtensionManifest Manifest { get; set; } = new();

    public ExtensionLoadStatus Status { get; set; } = ExtensionLoadStatus.Loaded;

    public string? ErrorMessage { get; set; }

    public string Directory { get; set; } = string.Empty;

    public IReadOnlyList<string> ContributedCommandIds { get; set; } = Array.Empty<string>();
}
