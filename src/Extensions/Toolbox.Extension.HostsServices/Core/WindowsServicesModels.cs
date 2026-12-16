using System;

namespace Toolbox.Extension.HostsServices.Core;

public enum ServiceStatusFilter
{
    All,
    Running,
    Stopped,
    Paused
}

public enum ServiceSortColumn
{
    DisplayName,
    ServiceName,
    Status
}

public sealed class WindowsServiceItem
{
    public string ServiceName { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Status { get; set; } = "Unknown";
    public string StartType { get; set; } = string.Empty;
    public string BinaryPath { get; set; } = string.Empty;
}

public enum TaskStatusFilter
{
    All,
    Ready,
    Running,
    Disabled
}

public sealed class ScheduledTaskItem
{
    public string TaskName { get; set; } = string.Empty;
    public string TaskPath { get; set; } = string.Empty;
    public string Status { get; set; } = "Unknown";
    public string NextRunTime { get; set; } = string.Empty;
    public string LastRunTime { get; set; } = string.Empty;
    public string Author { get; set; } = string.Empty;
    public string RunAsUser { get; set; } = string.Empty;
}
