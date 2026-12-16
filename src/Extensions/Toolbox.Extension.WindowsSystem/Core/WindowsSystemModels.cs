using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Toolbox.Extension.WindowsSystem.Core;

public enum RegistryHiveKind
{
    HKCU = 0,
    HKLM = 1,
    HKCR = 2,
    HKU = 3,
    HKCC = 4
}

public static class RegistryHiveKindExtensions
{
    public static string ToShortName(this RegistryHiveKind hive) => hive switch
    {
        RegistryHiveKind.HKCU => "HKCU",
        RegistryHiveKind.HKLM => "HKLM",
        RegistryHiveKind.HKCR => "HKCR",
        RegistryHiveKind.HKU => "HKU",
        RegistryHiveKind.HKCC => "HKCC",
        _ => "HKCU"
    };

    public static string ToFullName(this RegistryHiveKind hive) => hive switch
    {
        RegistryHiveKind.HKCU => "HKEY_CURRENT_USER",
        RegistryHiveKind.HKLM => "HKEY_LOCAL_MACHINE",
        RegistryHiveKind.HKCR => "HKEY_CLASSES_ROOT",
        RegistryHiveKind.HKU => "HKEY_USERS",
        RegistryHiveKind.HKCC => "HKEY_CURRENT_CONFIG",
        _ => "HKEY_CURRENT_USER"
    };

    public static bool IsSafeWritable(this RegistryHiveKind hive) => hive == RegistryHiveKind.HKCU;

    public static bool TryParse(string? text, out RegistryHiveKind hive)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            hive = RegistryHiveKind.HKCU;
            return false;
        }

        switch (text.Trim().ToUpperInvariant())
        {
            case "HKCU":
            case "HKEY_CURRENT_USER":
                hive = RegistryHiveKind.HKCU;
                return true;
            case "HKLM":
            case "HKEY_LOCAL_MACHINE":
                hive = RegistryHiveKind.HKLM;
                return true;
            case "HKCR":
            case "HKEY_CLASSES_ROOT":
                hive = RegistryHiveKind.HKCR;
                return true;
            case "HKU":
            case "HKEY_USERS":
                hive = RegistryHiveKind.HKU;
                return true;
            case "HKCC":
            case "HKEY_CURRENT_CONFIG":
                hive = RegistryHiveKind.HKCC;
                return true;
            default:
                hive = RegistryHiveKind.HKCU;
                return false;
        }
    }
}

public sealed record RegistryNodeInfo(
    RegistryHiveKind Hive,
    string SubKeyPath,
    string Name,
    string FullPath,
    int SubKeyCount,
    int ValueCount,
    bool AccessDenied,
    string? ErrorMessage = null);

public sealed record RegistryValueItem(
    string Name,
    string Kind,
    string DisplayData,
    [property: JsonIgnore] object? RawValue = null)
{
    public string DisplayName => string.IsNullOrEmpty(Name) ? "(Default)" : Name;
}

public sealed record RegistryBrowseResult(
    RegistryHiveKind Hive,
    string SubKeyPath,
    string FullPath,
    IReadOnlyList<RegistryNodeInfo> SubKeys,
    IReadOnlyList<RegistryValueItem> Values,
    bool AccessDenied,
    string? ErrorMessage,
    bool IsWritable);

public sealed record RegistrySearchHit(
    RegistryHiveKind Hive,
    string SubKeyPath,
    string FullPath,
    string? ValueName,
    string? ValueKind,
    string MatchSummary,
    bool IsKeyMatch);

public sealed record RegistryWriteResult(
    bool Succeeded,
    string Message);

public sealed record RegistryBookmark(
    string Title,
    RegistryHiveKind Hive,
    string SubKeyPath,
    string Description)
{
    public string FullPath => string.IsNullOrEmpty(SubKeyPath)
        ? Hive.ToShortName()
        : $"{Hive.ToShortName()}\\{SubKeyPath}";
}

public sealed record DeviceEntry(
    string ClassName,
    string FriendlyName,
    string Manufacturer,
    string Service,
    string InstanceId,
    string Status,
    string? DeviceDesc = null,
    string? HardwareId = null);

public sealed record DeviceClassGroup(
    string ClassName,
    IReadOnlyList<DeviceEntry> Devices);

public sealed record DriveHardwareInfo(
    string Name,
    string VolumeLabel,
    string DriveType,
    string FileSystem,
    long TotalBytes,
    long FreeBytes,
    long UsedBytes,
    double UsedPercent,
    bool IsReady)
{
    public string TotalDisplay => FormatBytes(TotalBytes);
    public string FreeDisplay => FormatBytes(FreeBytes);
    public string UsedDisplay => FormatBytes(UsedBytes);

    public static string FormatBytes(long bytes)
    {
        if (bytes <= 0) return "0 B";
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double val = bytes;
        int idx = 0;
        while (val >= 1024.0 && idx < units.Length - 1)
        {
            val /= 1024.0;
            idx++;
        }
        return idx == 0 ? $"{bytes} B" : $"{val:0.##} {units[idx]}";
    }
}

public sealed record SystemHardwareSummary(
    string MachineName,
    string OsProductName,
    string OsBuild,
    string OsDisplayVersion,
    string Architecture,
    string CpuName,
    int LogicalProcessorCount,
    int CpuMhz,
    string BiosVendor,
    string BiosVersion,
    string SystemManufacturer,
    string SystemProductName,
    long TotalPhysicalMemoryBytes,
    TimeSpan Uptime,
    IReadOnlyList<DriveHardwareInfo> Drives)
{
    public string TotalMemoryDisplay => TotalPhysicalMemoryBytes > 0
        ? DriveHardwareInfo.FormatBytes(TotalPhysicalMemoryBytes)
        : "Unknown";

    public string UptimeDisplay
    {
        get
        {
            if (Uptime.TotalDays >= 1)
            {
                return $"{(int)Uptime.TotalDays}d {Uptime.Hours}h {Uptime.Minutes}m";
            }
            if (Uptime.TotalHours >= 1)
            {
                return $"{Uptime.Hours}h {Uptime.Minutes}m";
            }
            return $"{Uptime.Minutes}m {Uptime.Seconds}s";
        }
    }
}

public enum SoftwareInstallScope
{
    User = 0,
    Machine64 = 1,
    Machine32 = 2
}

public sealed record InstalledSoftwareItem(
    string DisplayName,
    string Version,
    string Publisher,
    string InstallDate,
    long EstimatedSizeKb,
    string InstallLocation,
    SoftwareInstallScope Scope,
    string? UninstallString = null,
    string? RegistryKeyPath = null)
{
    public string ScopeLabel => Scope switch
    {
        SoftwareInstallScope.User => "User",
        SoftwareInstallScope.Machine64 => "Machine (64-bit)",
        SoftwareInstallScope.Machine32 => "Machine (32-bit)",
        _ => "Machine"
    };

    public string SizeDisplay
    {
        get
        {
            if (EstimatedSizeKb <= 0) return "—";
            if (EstimatedSizeKb >= 1024 * 1024)
            {
                return $"{EstimatedSizeKb / (1024.0 * 1024.0):0.##} GB";
            }
            if (EstimatedSizeKb >= 1024)
            {
                return $"{EstimatedSizeKb / 1024.0:0.#} MB";
            }
            return $"{EstimatedSizeKb} KB";
        }
    }
}

public sealed record InstalledToolItem(
    string Name,
    bool Found,
    string ExecutablePath,
    string VersionSummary,
    string Category,
    string DisplayName = "");

public enum EnvVarScope
{
    Process = 0,
    User = 1,
    Machine = 2
}

public sealed record EnvVarEntry(
    string Name,
    string Value,
    EnvVarScope Scope);

public sealed record PathEntryInfo(
    string Directory,
    bool Exists,
    bool IsDuplicate,
    EnvVarScope Scope,
    int Index = 0);

public sealed class StudioEnvProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public Dictionary<string, string> Overrides { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;
}
