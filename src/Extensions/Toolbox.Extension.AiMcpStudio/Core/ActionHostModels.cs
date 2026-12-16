using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Toolbox.Extension.AiMcpStudio.Core;

/// <summary>
/// Pure-C# abstraction over the host's command registry and workspace state.
/// Allows Core services (API, MCP, Workflows) to be unit-tested without WinUI or Contracts.
/// </summary>
public interface IActionHost
{
    IReadOnlyList<ActionDescriptor> ListActions();

    ActionDescriptor? DescribeAction(string commandId);

    Task<ActionInvokeResult> InvokeAsync(string commandId, string? argJson, CancellationToken ct);

    WorkspaceSnapshot GetWorkspaceSnapshot();
}

public sealed record ActionDescriptor(
    string Id,
    string Title,
    string Category,
    string? ExtensionId,
    string? ShortcutHint,
    string? IconGlyph);

public sealed record ActionInvokeResult(
    bool Succeeded,
    string Status,
    long DurationMs,
    string? ResultJson = null,
    string? ErrorCode = null,
    string? ErrorMessage = null);

public sealed record WorkspaceSnapshot(
    string ActiveTheme,
    IReadOnlyList<string> OpenTabIds,
    string? ActiveExtensionId,
    IReadOnlyList<string> LoadedExtensions);
