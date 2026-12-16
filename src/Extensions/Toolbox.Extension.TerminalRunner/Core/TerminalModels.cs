using System;

namespace Toolbox.Extension.TerminalRunner.Core;

/// <summary>
/// Supported interactive shell backends on Windows.
/// </summary>
public enum ShellKind
{
    PowerShell = 0,
    Cmd = 1
}

/// <summary>
/// A reusable terminal command snippet or task definition (built-in preset or user-saved).
/// </summary>
public sealed class SavedTaskDefinition
{
    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string Command { get; set; } = string.Empty;

    public ShellKind Shell { get; set; } = ShellKind.PowerShell;

    public string WorkingDirectory { get; set; } = string.Empty;

    public string Category { get; set; } = "General";

    public string Description { get; set; } = string.Empty;

    public SavedTaskDefinition Clone() => new()
    {
        Id = Id,
        Name = Name,
        Command = Command,
        Shell = Shell,
        WorkingDirectory = WorkingDirectory,
        Category = Category,
        Description = Description
    };
}

/// <summary>
/// Outcome of executing a single command through <see cref="ShellRunnerService"/>.
/// </summary>
public sealed class CommandRunResult
{
    public int ExitCode { get; init; }

    public long ElapsedMs { get; init; }

    public string StdOut { get; init; } = string.Empty;

    public string StdErr { get; init; } = string.Empty;

    public bool WasCancelled { get; init; }

    /// <summary>
    /// Working directory after the command completed (updated on <c>cd</c>/<c>Set-Location</c> commands).
    /// </summary>
    public string WorkingDirectory { get; init; } = string.Empty;

    /// <summary>
    /// Whether the command completed normally with exit code 0 and was not cancelled.
    /// </summary>
    public bool Succeeded => !WasCancelled && ExitCode == 0;
}

/// <summary>
/// Point-in-time snapshot of Windows host hardware, memory, process count, and uptime.
/// </summary>
public sealed class SystemSnapshot
{
    public string MachineName { get; init; } = string.Empty;

    public string OsDescription { get; init; } = string.Empty;

    public int ProcessorCount { get; init; }

    public double TotalMemoryMb { get; init; }

    public double UsedMemoryMb { get; init; }

    public double MemoryUsagePercent { get; init; }

    public int ProcessCount { get; init; }

    public TimeSpan Uptime { get; init; }

    public double AvailableMemoryMb => Math.Max(0, Math.Round(TotalMemoryMb - UsedMemoryMb, 1));
}

/// <summary>
/// Snapshot entry describing a single running Windows process.
/// </summary>
public sealed class ProcessEntry
{
    public int Pid { get; init; }

    public string Name { get; init; } = string.Empty;

    public double MemoryMb { get; init; }

    public int ThreadCount { get; init; }

    public DateTime? StartTime { get; init; }
}

/// <summary>
/// Sortable columns for the Processes Inspector view.
/// </summary>
public enum ProcessSortColumn
{
    Memory = 0,
    Name = 1,
    Pid = 2,
    Threads = 3
}

/// <summary>
/// Snapshot entry describing an active TCP or UDP listening endpoint on the host.
/// </summary>
public sealed class PortListeningEntry
{
    public string Protocol { get; init; } = "TCP";

    public string LocalAddress { get; init; } = string.Empty;

    public int Port { get; init; }

    public string State { get; init; } = "LISTENING";
}

/// <summary>
/// Sortable columns for the Listening Ports table.
/// </summary>
public enum PortSortColumn
{
    Port = 0,
    Protocol = 1,
    LocalAddress = 2,
    State = 3
}
