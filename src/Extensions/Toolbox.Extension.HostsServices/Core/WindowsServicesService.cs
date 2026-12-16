using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Toolbox.Extension.HostsServices.Core;

/// <summary>
/// Pure-.NET Windows Services &amp; Scheduled Tasks enumerator using <c>sc.exe</c> and <c>schtasks.exe</c>
/// with zero extra NuGet dependencies.
/// </summary>
public static class WindowsServicesService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public static async Task<List<WindowsServiceItem>> QueryServicesAsync(CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo("sc.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8
        };
        psi.ArgumentList.Add("query");
        psi.ArgumentList.Add("state=");
        psi.ArgumentList.Add("all");

        using var process = Process.Start(psi);
        if (process is null)
        {
            return [];
        }

        string output = await process.StandardOutput.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);

        return ParseScQueryOutput(output);
    }

    public static List<WindowsServiceItem> ParseScQueryOutput(string output)
    {
        var items = new List<WindowsServiceItem>();
        if (string.IsNullOrWhiteSpace(output))
        {
            return items;
        }

        WindowsServiceItem? current = null;
        string[] lines = output.Replace("\r\n", "\n").Split('\n');

        foreach (string rawLine in lines)
        {
            string line = rawLine.Trim();
            if (line.StartsWith("SERVICE_NAME:", StringComparison.OrdinalIgnoreCase))
            {
                if (current is not null && !string.IsNullOrWhiteSpace(current.ServiceName))
                {
                    items.Add(current);
                }

                current = new WindowsServiceItem
                {
                    ServiceName = line["SERVICE_NAME:".Length..].Trim()
                };
            }
            else if (current is not null && line.StartsWith("DISPLAY_NAME:", StringComparison.OrdinalIgnoreCase))
            {
                current.DisplayName = line["DISPLAY_NAME:".Length..].Trim();
            }
            else if (current is not null && line.StartsWith("STATE", StringComparison.OrdinalIgnoreCase))
            {
                // Format: STATE              : 4  RUNNING
                int colonIdx = line.IndexOf(':');
                if (colonIdx >= 0)
                {
                    string val = line[(colonIdx + 1)..].Trim();
                    string[] parts = val.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    string rawState = parts.Length >= 2 ? parts[1] : val;
                    current.Status = NormalizeServiceStatus(rawState);
                }
            }
        }

        if (current is not null && !string.IsNullOrWhiteSpace(current.ServiceName))
        {
            items.Add(current);
        }

        return items;
    }

    public static async Task<(string StartType, string BinaryPath)> QueryServiceConfigAsync(
        string serviceName,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(serviceName))
        {
            return (string.Empty, string.Empty);
        }

        try
        {
            var psi = new ProcessStartInfo("sc.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8
            };
            psi.ArgumentList.Add("qc");
            psi.ArgumentList.Add(serviceName);

            using var process = Process.Start(psi);
            if (process is null)
            {
                return (string.Empty, string.Empty);
            }

            string output = await process.StandardOutput.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct);

            string startType = string.Empty;
            string binaryPath = string.Empty;

            foreach (string raw in output.Replace("\r\n", "\n").Split('\n'))
            {
                string line = raw.Trim();
                if (line.StartsWith("START_TYPE", StringComparison.OrdinalIgnoreCase))
                {
                    int colon = line.IndexOf(':');
                    if (colon >= 0)
                    {
                        startType = line[(colon + 1)..].Trim();
                    }
                }
                else if (line.StartsWith("BINARY_PATH_NAME", StringComparison.OrdinalIgnoreCase))
                {
                    int colon = line.IndexOf(':');
                    if (colon >= 0)
                    {
                        binaryPath = line[(colon + 1)..].Trim();
                    }
                }
            }

            return (startType, binaryPath);
        }
        catch
        {
            return (string.Empty, string.Empty);
        }
    }

    private static string NormalizeServiceStatus(string rawState)
    {
        if (rawState.Contains("RUNNING", StringComparison.OrdinalIgnoreCase))
        {
            return "Running";
        }

        if (rawState.Contains("STOPPED", StringComparison.OrdinalIgnoreCase))
        {
            return "Stopped";
        }

        if (rawState.Contains("PAUSED", StringComparison.OrdinalIgnoreCase))
        {
            return "Paused";
        }

        return rawState.Trim();
    }

    public static async Task<List<ScheduledTaskItem>> QueryScheduledTasksAsync(CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo("schtasks.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8
        };
        psi.ArgumentList.Add("/Query");
        psi.ArgumentList.Add("/FO");
        psi.ArgumentList.Add("CSV");
        psi.ArgumentList.Add("/V");

        using var process = Process.Start(psi);
        if (process is null)
        {
            return [];
        }

        string output = await process.StandardOutput.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);

        return ParseSchtasksCsvOutput(output);
    }

    public static List<ScheduledTaskItem> ParseSchtasksCsvOutput(string csvOutput)
    {
        var items = new List<ScheduledTaskItem>();
        if (string.IsNullOrWhiteSpace(csvOutput))
        {
            return items;
        }

        string[] lines = csvOutput.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0)
        {
            return items;
        }

        List<string> headers = ParseCsvRow(lines[0]);
        int idxTaskName = FindHeaderIndex(headers, "TaskName");
        int idxNextRun = FindHeaderIndex(headers, "Next Run Time");
        int idxStatus = FindHeaderIndex(headers, "Status");
        int idxLastRun = FindHeaderIndex(headers, "Last Run Time");
        int idxAuthor = FindHeaderIndex(headers, "Author");
        int idxRunAs = FindHeaderIndex(headers, "Run As User");

        if (idxTaskName < 0)
        {
            idxTaskName = 1;
            idxNextRun = 2;
            idxStatus = 3;
            idxLastRun = 5;
            idxAuthor = 7;
            idxRunAs = 14;
        }

        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int i = 1; i < lines.Length; i++)
        {
            List<string> row = ParseCsvRow(lines[i]);
            if (row.Count <= Math.Max(idxTaskName, idxStatus))
            {
                continue;
            }

            string taskPath = GetCell(row, idxTaskName);
            if (string.IsNullOrWhiteSpace(taskPath) ||
                string.Equals(taskPath, "TaskName", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(taskPath, "HostName", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!seenPaths.Add(taskPath))
            {
                continue;
            }

            string shortName = taskPath.Contains('\\')
                ? taskPath[(taskPath.LastIndexOf('\\') + 1)..]
                : taskPath;

            items.Add(new ScheduledTaskItem
            {
                TaskName = shortName,
                TaskPath = taskPath,
                Status = GetCell(row, idxStatus),
                NextRunTime = GetCell(row, idxNextRun),
                LastRunTime = GetCell(row, idxLastRun),
                Author = GetCell(row, idxAuthor),
                RunAsUser = GetCell(row, idxRunAs)
            });
        }

        return items;
    }

    private static int FindHeaderIndex(List<string> headers, string name)
    {
        for (int i = 0; i < headers.Count; i++)
        {
            if (string.Equals(headers[i].Trim(), name, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    private static string GetCell(List<string> row, int index)
        => index >= 0 && index < row.Count ? row[index].Trim() : string.Empty;

    private static List<string> ParseCsvRow(string line)
    {
        var cells = new List<string>();
        var current = new StringBuilder();
        bool inQuotes = false;

        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '"')
            {
                if (inQuotes && i + 1 < line.Length && line[i + 1] == '"')
                {
                    current.Append('"');
                    i++;
                }
                else
                {
                    inQuotes = !inQuotes;
                }
            }
            else if (c == ',' && !inQuotes)
            {
                cells.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }

        cells.Add(current.ToString());
        return cells;
    }

    public static string ExportServicesCsv(IEnumerable<WindowsServiceItem> items)
    {
        var sb = new StringBuilder();
        sb.AppendLine("ServiceName,DisplayName,Status,StartType,BinaryPath");
        foreach (WindowsServiceItem item in items)
        {
            sb.AppendLine(string.Join(",",
                CsvEscape(item.ServiceName),
                CsvEscape(item.DisplayName),
                CsvEscape(item.Status),
                CsvEscape(item.StartType),
                CsvEscape(item.BinaryPath)));
        }

        return sb.ToString();
    }

    public static string ExportServicesJson(IEnumerable<WindowsServiceItem> items)
        => JsonSerializer.Serialize(items.ToList(), JsonOptions);

    public static string ExportTasksCsv(IEnumerable<ScheduledTaskItem> items)
    {
        var sb = new StringBuilder();
        sb.AppendLine("TaskName,TaskPath,Status,NextRunTime,LastRunTime,Author,RunAsUser");
        foreach (ScheduledTaskItem item in items)
        {
            sb.AppendLine(string.Join(",",
                CsvEscape(item.TaskName),
                CsvEscape(item.TaskPath),
                CsvEscape(item.Status),
                CsvEscape(item.NextRunTime),
                CsvEscape(item.LastRunTime),
                CsvEscape(item.Author),
                CsvEscape(item.RunAsUser)));
        }

        return sb.ToString();
    }

    public static string ExportTasksJson(IEnumerable<ScheduledTaskItem> items)
        => JsonSerializer.Serialize(items.ToList(), JsonOptions);

    private static string CsvEscape(string? value)
    {
        string v = value ?? string.Empty;
        if (v.Contains(',') || v.Contains('"') || v.Contains('\n') || v.Contains('\r'))
        {
            return $"\"{v.Replace("\"", "\"\"")}\"";
        }

        return v;
    }
}
