using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace Toolbox.Extension.TerminalRunner.Core;

/// <summary>
/// Collects live Windows system health metrics (Win32 <c>GlobalMemoryStatusEx</c> memory stats,
/// host uptime, running processes with protected-process error resilience, and active listening
/// TCP/UDP endpoints).
/// </summary>
public sealed class SystemMetricsService
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MemoryStatusEx
    {
        public uint DwLength;
        public uint DwMemoryLoad;
        public ulong UllTotalPhys;
        public ulong UllAvailPhys;
        public ulong UllTotalPageFile;
        public ulong UllAvailPageFile;
        public ulong UllTotalVirtual;
        public ulong UllAvailVirtual;
        public ulong UllAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);

    /// <summary>
    /// Captures a live <see cref="SystemSnapshot"/> for the local Windows machine.
    /// </summary>
    public SystemSnapshot GetSystemSnapshot()
    {
        var mem = new MemoryStatusEx
        {
            DwLength = (uint)Marshal.SizeOf<MemoryStatusEx>()
        };

        double totalMb = 0;
        double usedMb = 0;
        double usagePercent = 0;

        if (GlobalMemoryStatusEx(ref mem) && mem.UllTotalPhys > 0)
        {
            totalMb = Math.Round(mem.UllTotalPhys / (1024.0 * 1024.0), 1);
            ulong usedBytes = mem.UllTotalPhys >= mem.UllAvailPhys
                ? mem.UllTotalPhys - mem.UllAvailPhys
                : 0;
            usedMb = Math.Round(usedBytes / (1024.0 * 1024.0), 1);
            usagePercent = Math.Clamp(Math.Round((usedBytes * 100.0) / mem.UllTotalPhys, 1), 0, 100);
        }

        int processCount = 0;
        Process[]? processes = null;
        try
        {
            processes = Process.GetProcesses();
            processCount = processes.Length;
        }
        catch
        {
            processCount = 0;
        }
        finally
        {
            if (processes is not null)
            {
                foreach (Process p in processes)
                {
                    try
                    {
                        p.Dispose();
                    }
                    catch
                    {
                        // Ignore dispose races.
                    }
                }
            }
        }

        return new SystemSnapshot
        {
            MachineName = Environment.MachineName,
            OsDescription = RuntimeInformation.OSDescription,
            ProcessorCount = Environment.ProcessorCount,
            TotalMemoryMb = totalMb,
            UsedMemoryMb = usedMb,
            MemoryUsagePercent = usagePercent,
            ProcessCount = processCount,
            Uptime = TimeSpan.FromMilliseconds(Math.Max(0, Environment.TickCount64))
        };
    }

    /// <summary>
    /// Enumerates currently running Windows processes, safely handling access-denied errors
    /// on protected system processes and exit races.
    /// </summary>
    public IReadOnlyList<ProcessEntry> GetRunningProcesses()
    {
        var results = new List<ProcessEntry>();
        Process[] processes;
        try
        {
            processes = Process.GetProcesses();
        }
        catch
        {
            return results;
        }

        foreach (Process proc in processes)
        {
            try
            {
                int pid = proc.Id;
                string name;
                try
                {
                    name = proc.ProcessName;
                }
                catch
                {
                    name = $"PID {pid}";
                }

                double memoryMb = 0;
                try
                {
                    memoryMb = Math.Round(proc.WorkingSet64 / (1024.0 * 1024.0), 1);
                }
                catch
                {
                    memoryMb = 0;
                }

                int threadCount = 0;
                try
                {
                    threadCount = proc.Threads.Count;
                }
                catch (Win32Exception)
                {
                    threadCount = 0;
                }
                catch (InvalidOperationException)
                {
                    threadCount = 0;
                }
                catch (UnauthorizedAccessException)
                {
                    threadCount = 0;
                }
                catch (NotSupportedException)
                {
                    threadCount = 0;
                }

                DateTime? startTime = null;
                try
                {
                    startTime = proc.StartTime;
                }
                catch (Win32Exception)
                {
                    // Expected for Idle, System, Registry, protected PPL processes.
                    startTime = null;
                }
                catch (InvalidOperationException)
                {
                    startTime = null;
                }
                catch (UnauthorizedAccessException)
                {
                    startTime = null;
                }
                catch (NotSupportedException)
                {
                    startTime = null;
                }

                results.Add(new ProcessEntry
                {
                    Pid = pid,
                    Name = name,
                    MemoryMb = memoryMb,
                    ThreadCount = threadCount,
                    StartTime = startTime
                });
            }
            catch
            {
                // Process may have exited between GetProcesses() and property access.
            }
            finally
            {
                try
                {
                    proc.Dispose();
                }
                catch
                {
                    // Ignore dispose errors.
                }
            }
        }

        return results
            .OrderByDescending(p => p.MemoryMb)
            .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Collects active TCP and UDP listening endpoints via <see cref="IPGlobalProperties"/>.
    /// </summary>
    public IReadOnlyList<PortListeningEntry> GetListeningPorts()
    {
        var results = new List<PortListeningEntry>();

        try
        {
            IPGlobalProperties properties = IPGlobalProperties.GetIPGlobalProperties();

            try
            {
                foreach (IPEndPoint ep in properties.GetActiveTcpListeners())
                {
                    results.Add(new PortListeningEntry
                    {
                        Protocol = "TCP",
                        LocalAddress = ep.Address.ToString(),
                        Port = ep.Port,
                        State = "LISTENING"
                    });
                }
            }
            catch
            {
                // Continue to UDP even if TCP query fails.
            }

            try
            {
                foreach (IPEndPoint ep in properties.GetActiveUdpListeners())
                {
                    results.Add(new PortListeningEntry
                    {
                        Protocol = "UDP",
                        LocalAddress = ep.Address.ToString(),
                        Port = ep.Port,
                        State = "OPEN"
                    });
                }
            }
            catch
            {
                // Return TCP results already collected.
            }
        }
        catch
        {
            return results;
        }

        return results
            .OrderBy(p => p.Port)
            .ThenBy(p => p.Protocol, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.LocalAddress, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Pure helper to filter and sort process snapshots for both UI binding and unit tests.
    /// </summary>
    public static IReadOnlyList<ProcessEntry> FilterAndSortProcesses(
        IEnumerable<ProcessEntry> processes,
        string? searchQuery,
        ProcessSortColumn sortBy = ProcessSortColumn.Memory,
        bool descending = true)
    {
        IEnumerable<ProcessEntry> query = processes ?? Array.Empty<ProcessEntry>();

        if (!string.IsNullOrWhiteSpace(searchQuery))
        {
            string trimmed = searchQuery.Trim();
            query = query.Where(p =>
                p.Name.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                p.Pid.ToString().Contains(trimmed, StringComparison.OrdinalIgnoreCase));
        }

        IOrderedEnumerable<ProcessEntry> ordered = sortBy switch
        {
            ProcessSortColumn.Name => descending
                ? query.OrderByDescending(p => p.Name, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Pid)
                : query.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Pid),
            ProcessSortColumn.Pid => descending
                ? query.OrderByDescending(p => p.Pid)
                : query.OrderBy(p => p.Pid),
            ProcessSortColumn.Threads => descending
                ? query.OrderByDescending(p => p.ThreadCount).ThenByDescending(p => p.MemoryMb)
                : query.OrderBy(p => p.ThreadCount).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase),
            _ => descending
                ? query.OrderByDescending(p => p.MemoryMb).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                : query.OrderBy(p => p.MemoryMb).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
        };

        return ordered.ToList();
    }

    /// <summary>
    /// Pure helper to filter and sort active listening ports for both UI binding and unit tests.
    /// </summary>
    public static IReadOnlyList<PortListeningEntry> FilterAndSortPorts(
        IEnumerable<PortListeningEntry> ports,
        string? searchQuery,
        string? protocolFilter = null,
        PortSortColumn sortBy = PortSortColumn.Port,
        bool descending = false)
    {
        IEnumerable<PortListeningEntry> query = ports ?? Array.Empty<PortListeningEntry>();

        if (!string.IsNullOrWhiteSpace(protocolFilter) &&
            !protocolFilter.Equals("ALL", StringComparison.OrdinalIgnoreCase))
        {
            string proto = protocolFilter.Trim();
            query = query.Where(p => p.Protocol.Equals(proto, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(searchQuery))
        {
            string trimmed = searchQuery.Trim();
            query = query.Where(p =>
                p.Port.ToString().Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                p.LocalAddress.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                p.Protocol.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                p.State.Contains(trimmed, StringComparison.OrdinalIgnoreCase));
        }

        IOrderedEnumerable<PortListeningEntry> ordered = sortBy switch
        {
            PortSortColumn.Protocol => descending
                ? query.OrderByDescending(p => p.Protocol, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Port)
                : query.OrderBy(p => p.Protocol, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Port),
            PortSortColumn.LocalAddress => descending
                ? query.OrderByDescending(p => p.LocalAddress, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Port)
                : query.OrderBy(p => p.LocalAddress, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Port),
            PortSortColumn.State => descending
                ? query.OrderByDescending(p => p.State, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Port)
                : query.OrderBy(p => p.State, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Port),
            _ => descending
                ? query.OrderByDescending(p => p.Port).ThenBy(p => p.Protocol, StringComparer.OrdinalIgnoreCase)
                : query.OrderBy(p => p.Port).ThenBy(p => p.Protocol, StringComparer.OrdinalIgnoreCase)
        };

        return ordered.ToList();
    }

    /// <summary>
    /// Formats a <see cref="TimeSpan"/> uptime into a compact human-readable string (e.g. <c>2d 4h 18m</c>).
    /// </summary>
    public static string FormatUptime(TimeSpan uptime)
    {
        if (uptime.TotalDays >= 1)
        {
            return $"{(int)uptime.TotalDays}d {uptime.Hours}h {uptime.Minutes}m";
        }

        if (uptime.TotalHours >= 1)
        {
            return $"{uptime.Hours}h {uptime.Minutes}m";
        }

        return $"{Math.Max(0, uptime.Minutes)}m {Math.Max(0, uptime.Seconds)}s";
    }

    /// <summary>
    /// Formats megabytes as MB or GB depending on scale.
    /// </summary>
    public static string FormatMemoryMb(double memoryMb)
    {
        if (memoryMb >= 1024.0)
        {
            return $"{memoryMb / 1024.0:F1} GB";
        }

        return $"{memoryMb:F1} MB";
    }
}
