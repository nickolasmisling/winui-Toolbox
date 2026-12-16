using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Threading;
using Microsoft.Win32;

namespace Toolbox.Extension.WindowsSystem.Core;

public enum SoftwareSortField
{
    NameAsc = 0,
    NameDesc = 1,
    SizeDesc = 2,
    InstallDateDesc = 3,
    PublisherAsc = 4,
    VersionAsc = 5
}

public enum SoftwareScopeFilter
{
    All = 0,
    Machine = 1,
    User = 2
}

/// <summary>
/// Enumerates installed Windows software from HKLM 64-bit, HKLM WOW6432Node (32-bit),
/// and HKCU Uninstall registry hives, deduplicating cleanly and exporting to JSON or RFC-4180 CSV.
/// </summary>
public sealed class InstalledSoftwareService
{
    private const string UninstallSubKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public IReadOnlyList<InstalledSoftwareItem> GetInstalledSoftware(CancellationToken ct = default)
    {
        var dedupMap = new Dictionary<string, InstalledSoftwareItem>(StringComparer.OrdinalIgnoreCase);

        ReadHive(RegistryHive.LocalMachine, RegistryView.Registry64, SoftwareInstallScope.Machine64, dedupMap, ct);
        ReadHive(RegistryHive.LocalMachine, RegistryView.Registry32, SoftwareInstallScope.Machine32, dedupMap, ct);
        ReadHive(RegistryHive.CurrentUser, RegistryView.Default, SoftwareInstallScope.User, dedupMap, ct);

        return dedupMap.Values
            .OrderBy(i => i.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(i => i.Version, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static void ReadHive(
        RegistryHive hive,
        RegistryView view,
        SoftwareInstallScope scope,
        Dictionary<string, InstalledSoftwareItem> dedupMap,
        CancellationToken ct)
    {
        try
        {
            using RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, view);
            using RegistryKey? uninstallKey = baseKey.OpenSubKey(UninstallSubKey, writable: false);
            if (uninstallKey is null)
            {
                return;
            }

            string hivePrefix = scope switch
            {
                SoftwareInstallScope.Machine64 => $@"HKLM\{UninstallSubKey}",
                SoftwareInstallScope.Machine32 => @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
                _ => $@"HKCU\{UninstallSubKey}"
            };

            string[] subKeyNames;
            try
            {
                subKeyNames = uninstallKey.GetSubKeyNames();
            }
            catch
            {
                return;
            }

            foreach (string subKeyName in subKeyNames)
            {
                ct.ThrowIfCancellationRequested();

                try
                {
                    using RegistryKey? appKey = uninstallKey.OpenSubKey(subKeyName, writable: false);
                    if (appKey is null)
                    {
                        continue;
                    }

                    // Skip Windows internal system components & update sub-entries without display names
                    if (appKey.GetValue("SystemComponent") is int sysComp && sysComp == 1)
                    {
                        continue;
                    }

                    string? displayName = appKey.GetValue("DisplayName")?.ToString()?.Trim();
                    if (string.IsNullOrWhiteSpace(displayName))
                    {
                        continue;
                    }

                    // Skip sub-patches that declare a ParentKeyName
                    string? parentKey = appKey.GetValue("ParentKeyName")?.ToString();
                    if (!string.IsNullOrWhiteSpace(parentKey))
                    {
                        continue;
                    }

                    string version = appKey.GetValue("DisplayVersion")?.ToString()?.Trim() ?? string.Empty;
                    string publisher = appKey.GetValue("Publisher")?.ToString()?.Trim() ?? string.Empty;
                    string installDate = FormatInstallDate(appKey.GetValue("InstallDate")?.ToString());
                    long sizeKb = ParseEstimatedSizeKb(appKey.GetValue("EstimatedSize"));
                    string installLocation = appKey.GetValue("InstallLocation")?.ToString()?.Trim() ?? string.Empty;
                    string? uninstallString = appKey.GetValue("UninstallString")?.ToString()?.Trim();

                    var candidate = new InstalledSoftwareItem(
                        DisplayName: displayName,
                        Version: version,
                        Publisher: publisher,
                        InstallDate: installDate,
                        EstimatedSizeKb: sizeKb,
                        InstallLocation: installLocation,
                        Scope: scope,
                        UninstallString: uninstallString,
                        RegistryKeyPath: $"{hivePrefix}\\{subKeyName}");

                    string dedupKey = $"{displayName}|{version}|{scope}";
                    if (!dedupMap.TryGetValue(dedupKey, out InstalledSoftwareItem? existing) ||
                        ScoreCompleteness(candidate) > ScoreCompleteness(existing))
                    {
                        dedupMap[dedupKey] = candidate;
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    // Skip individual protected or malformed uninstall key.
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Return items collected so far.
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException)
        {
            // Ignore unreadable hive.
        }
    }

    public static IReadOnlyList<InstalledSoftwareItem> FilterAndSort(
        IReadOnlyList<InstalledSoftwareItem> items,
        string? searchQuery,
        SoftwareScopeFilter scopeFilter,
        SoftwareSortField sortField)
    {
        IEnumerable<InstalledSoftwareItem> filtered = items;

        filtered = scopeFilter switch
        {
            SoftwareScopeFilter.Machine => filtered.Where(i => i.Scope is SoftwareInstallScope.Machine64 or SoftwareInstallScope.Machine32),
            SoftwareScopeFilter.User => filtered.Where(i => i.Scope == SoftwareInstallScope.User),
            _ => filtered
        };

        if (!string.IsNullOrWhiteSpace(searchQuery))
        {
            string needle = searchQuery.Trim();
            filtered = filtered.Where(i =>
                i.DisplayName.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                i.Publisher.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                i.Version.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                i.InstallLocation.Contains(needle, StringComparison.OrdinalIgnoreCase));
        }

        IOrderedEnumerable<InstalledSoftwareItem> sorted = sortField switch
        {
            SoftwareSortField.NameDesc => filtered.OrderByDescending(i => i.DisplayName, StringComparer.OrdinalIgnoreCase),
            SoftwareSortField.SizeDesc => filtered.OrderByDescending(i => i.EstimatedSizeKb).ThenBy(i => i.DisplayName, StringComparer.OrdinalIgnoreCase),
            SoftwareSortField.InstallDateDesc => filtered.OrderByDescending(i => i.InstallDate, StringComparer.Ordinal).ThenBy(i => i.DisplayName, StringComparer.OrdinalIgnoreCase),
            SoftwareSortField.PublisherAsc => filtered.OrderBy(i => string.IsNullOrEmpty(i.Publisher) ? "zzz" : i.Publisher, StringComparer.OrdinalIgnoreCase).ThenBy(i => i.DisplayName, StringComparer.OrdinalIgnoreCase),
            SoftwareSortField.VersionAsc => filtered.OrderBy(i => i.Version, StringComparer.OrdinalIgnoreCase).ThenBy(i => i.DisplayName, StringComparer.OrdinalIgnoreCase),
            _ => filtered.OrderBy(i => i.DisplayName, StringComparer.OrdinalIgnoreCase)
        };

        return sorted.ToList();
    }

    public static string ExportToJson(IReadOnlyList<InstalledSoftwareItem> items) =>
        JsonSerializer.Serialize(items, JsonOptions);

    public static string ExportToCsv(IReadOnlyList<InstalledSoftwareItem> items)
    {
        var sb = new StringBuilder();
        sb.AppendLine("DisplayName,Version,Publisher,Scope,InstallDate,EstimatedSizeKB,InstallLocation");
        foreach (InstalledSoftwareItem item in items)
        {
            sb.Append(EscapeCsv(item.DisplayName)).Append(',')
              .Append(EscapeCsv(item.Version)).Append(',')
              .Append(EscapeCsv(item.Publisher)).Append(',')
              .Append(EscapeCsv(item.ScopeLabel)).Append(',')
              .Append(EscapeCsv(item.InstallDate)).Append(',')
              .Append(item.EstimatedSizeKb.ToString(CultureInfo.InvariantCulture)).Append(',')
              .AppendLine(EscapeCsv(item.InstallLocation));
        }
        return sb.ToString();
    }

    public static string FormatInstallDate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        string trimmed = raw.Trim();
        if (trimmed.Length == 8 &&
            DateTime.TryParseExact(trimmed, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime parsed))
        {
            return parsed.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        return trimmed;
    }

    private static long ParseEstimatedSizeKb(object? raw)
    {
        return raw switch
        {
            int i when i > 0 => i,
            uint u => u,
            long l when l > 0 => l,
            string s when long.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long v) && v > 0 => v,
            _ => 0
        };
    }

    private static int ScoreCompleteness(InstalledSoftwareItem item)
    {
        int score = 0;
        if (!string.IsNullOrEmpty(item.Publisher)) score += 2;
        if (!string.IsNullOrEmpty(item.InstallLocation)) score += 2;
        if (!string.IsNullOrEmpty(item.InstallDate)) score += 1;
        if (item.EstimatedSizeKb > 0) score += 2;
        if (!string.IsNullOrEmpty(item.UninstallString)) score += 1;
        return score;
    }

    private static string EscapeCsv(string field)
    {
        if (field.Contains(',') || field.Contains('"') || field.Contains('\n') || field.Contains('\r'))
        {
            return "\"" + field.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
        }
        return field;
    }
}
