using System;
using System.Collections.Generic;

namespace Toolbox.Extension.HostsServices.Core;

public enum HostsServicesMode
{
    HostsEditor,
    WindowsServices,
    ScheduledTasks
}

public enum HostsSaveStatus
{
    Success,
    AccessDeniedRequiresAdmin,
    ValidationError,
    IoError
}

public sealed class HostsEntry
{
    public int LineNumber { get; set; }
    public bool IsBlankOrCommentOnly { get; set; }
    public bool IsEnabled { get; set; }
    public string IpAddress { get; set; } = string.Empty;
    public List<string> Hostnames { get; set; } = [];
    public string Comment { get; set; } = string.Empty;
    public string RawLine { get; set; } = string.Empty;
    public bool IsModified { get; set; }

    public string HostnamesDisplay => string.Join(" ", Hostnames);
}

public sealed class HostsValidationIssue
{
    public int LineNumber { get; init; }
    public string Severity { get; init; } = "Warning"; // Error | Warning
    public string Message { get; init; } = string.Empty;
}

public sealed class HostsParseResult
{
    public List<HostsEntry> Entries { get; init; } = [];
    public List<HostsValidationIssue> Issues { get; init; } = [];
    public int ActiveRuleCount { get; init; }
    public int DisabledRuleCount { get; init; }
    public string RawText { get; init; } = string.Empty;
}

public sealed class HostsSaveResult
{
    public HostsSaveStatus Status { get; init; }
    public string Message { get; init; } = string.Empty;
    public string? BackupPath { get; init; }
}

public sealed class HostsProfile
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public bool IsBuiltIn { get; set; }
    public string Content { get; set; } = string.Empty;
}

public sealed class DnsFlushResult
{
    public bool Success { get; init; }
    public string Output { get; init; } = string.Empty;
}
