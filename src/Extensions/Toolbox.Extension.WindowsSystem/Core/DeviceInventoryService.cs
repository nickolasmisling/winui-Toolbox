using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Threading;
using Microsoft.Win32;

namespace Toolbox.Extension.WindowsSystem.Core;

/// <summary>
/// Fast, native hardware &amp; device inventory service backed directly by Windows Registry
/// (<c>HKLM\SYSTEM\CurrentControlSet\Enum</c>, <c>HARDWARE\DESCRIPTION\System</c>) and
/// <see cref="DriveInfo.GetDrives"/> — zero WMI latency or COM hangs.
/// </summary>
public sealed class DeviceInventoryService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private static readonly Dictionary<string, string> ClassGuidFallbacks = new(StringComparer.OrdinalIgnoreCase)
    {
        ["{4d36e968-e325-11ce-bfc1-08002be10318}"] = "Display",
        ["{4d36e967-e325-11ce-bfc1-08002be10318}"] = "DiskDrive",
        ["{4d36e972-e325-11ce-bfc1-08002be10318}"] = "Net",
        ["{36fc9e60-c465-11cf-8056-444553540000}"] = "USB",
        ["{50127dc3-0f36-415e-a6cc-4cb3be910b65}"] = "Processor",
        ["{4d36e978-e325-11ce-bfc1-08002be10318}"] = "Ports",
        ["{4d36e96c-e325-11ce-bfc1-08002be10318}"] = "MEDIA",
        ["{745a17a0-74d3-11d0-b6fe-00a0c90f57da}"] = "HIDClass",
        ["{e0cbf06c-cd8b-4647-bb8a-263b43f0f974}"] = "Bluetooth",
        ["{4d36e96e-e325-11ce-bfc1-08002be10318}"] = "Monitor",
        ["{4d36e96b-e325-11ce-bfc1-08002be10318}"] = "Keyboard",
        ["{4d36e96f-e325-11ce-bfc1-08002be10318}"] = "Mouse",
        ["{4d36e97d-e325-11ce-bfc1-08002be10318}"] = "System",
        ["{c166523c-fe0c-4a94-a586-f1a80cfbbf3e}"] = "AudioEndpoint",
        ["{4d36e965-e325-11ce-bfc1-08002be10318}"] = "CDROM",
        ["{4d36e97b-e325-11ce-bfc1-08002be10318}"] = "SCSIAdapter",
        ["{ca3e7ab9-b4c3-4ae6-8251-579ef933890f}"] = "Camera",
        ["{f2e7dd72-6468-4e36-b6f1-6488f42c1b52}"] = "Firmware",
        ["{72631e54-78a4-11d0-bcf7-00aa00b7b32a}"] = "Battery",
        ["{62f9c741-b25a-46ce-b54c-9bccce08b6f2}"] = "SoftwareDevice"
    };

    public SystemHardwareSummary GetHardwareSummary()
    {
        string osProductName = RuntimeInformation.OSDescription;
        string osBuild = Environment.OSVersion.Version.Build.ToString(CultureInfo.InvariantCulture);
        string osDisplayVersion = string.Empty;

        try
        {
            using RegistryKey? ntKey = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", writable: false);
            if (ntKey is not null)
            {
                string? regProduct = ntKey.GetValue("ProductName")?.ToString();
                string? currentBuild = ntKey.GetValue("CurrentBuild")?.ToString()
                    ?? ntKey.GetValue("CurrentBuildNumber")?.ToString();
                object? ubr = ntKey.GetValue("UBR");
                osDisplayVersion = ntKey.GetValue("DisplayVersion")?.ToString()
                    ?? ntKey.GetValue("ReleaseId")?.ToString()
                    ?? string.Empty;

                if (!string.IsNullOrWhiteSpace(currentBuild))
                {
                    osBuild = ubr is not null ? $"{currentBuild}.{ubr}" : currentBuild;
                }

                if (!string.IsNullOrWhiteSpace(regProduct))
                {
                    // Windows 11 keeps "Windows 10 ..." in registry ProductName for legacy app compat (build >= 22000).
                    if (int.TryParse(currentBuild, NumberStyles.Integer, CultureInfo.InvariantCulture, out int buildNum) &&
                        buildNum >= 22000 &&
                        regProduct.StartsWith("Windows 10", StringComparison.OrdinalIgnoreCase))
                    {
                        regProduct = "Windows 11" + regProduct["Windows 10".Length..];
                    }

                    osProductName = regProduct;
                }
            }
        }
        catch
        {
            // Keep RuntimeInformation fallback.
        }

        string cpuName = "Unknown Processor";
        int cpuMhz = 0;
        try
        {
            using RegistryKey? cpuKey = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", writable: false);
            if (cpuKey is not null)
            {
                string? rawCpu = cpuKey.GetValue("ProcessorNameString")?.ToString();
                if (!string.IsNullOrWhiteSpace(rawCpu))
                {
                    cpuName = CollapseWhitespace(rawCpu);
                }

                if (cpuKey.GetValue("~MHz") is int mhz)
                {
                    cpuMhz = mhz;
                }
            }
        }
        catch
        {
            // Keep fallback.
        }

        string biosVendor = "Unknown";
        string biosVersion = "Unknown";
        string sysManufacturer = "Unknown";
        string sysProduct = "Unknown";
        try
        {
            using RegistryKey? biosKey = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS", writable: false);
            if (biosKey is not null)
            {
                biosVendor = ReadNonEmpty(biosKey, "BIOSVendor", biosVendor);
                biosVersion = ReadNonEmpty(biosKey, "BIOSVersion", biosVersion);
                sysManufacturer = ReadNonEmpty(biosKey, "SystemManufacturer", sysManufacturer);
                sysProduct = ReadNonEmpty(biosKey, "SystemProductName", sysProduct);
            }
        }
        catch
        {
            // Keep fallbacks.
        }

        long totalMemoryBytes = 0;
        try
        {
            totalMemoryBytes = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        }
        catch
        {
            totalMemoryBytes = 0;
        }

        IReadOnlyList<DriveHardwareInfo> drives = GetDrives();

        return new SystemHardwareSummary(
            MachineName: Environment.MachineName,
            OsProductName: osProductName,
            OsBuild: osBuild,
            OsDisplayVersion: osDisplayVersion,
            Architecture: RuntimeInformation.OSArchitecture.ToString(),
            CpuName: cpuName,
            LogicalProcessorCount: Environment.ProcessorCount,
            CpuMhz: cpuMhz,
            BiosVendor: biosVendor,
            BiosVersion: biosVersion,
            SystemManufacturer: sysManufacturer,
            SystemProductName: sysProduct,
            TotalPhysicalMemoryBytes: totalMemoryBytes,
            Uptime: TimeSpan.FromMilliseconds(Math.Max(0, Environment.TickCount64)),
            Drives: drives);
    }

    public IReadOnlyList<DriveHardwareInfo> GetDrives()
    {
        var list = new List<DriveHardwareInfo>();
        try
        {
            foreach (DriveInfo drive in DriveInfo.GetDrives())
            {
                try
                {
                    bool ready = drive.IsReady;
                    long total = ready ? drive.TotalSize : 0;
                    long free = ready ? drive.AvailableFreeSpace : 0;
                    long used = Math.Max(0, total - free);
                    double usedPct = total > 0 ? Math.Clamp((double)used / total * 100.0, 0.0, 100.0) : 0.0;
                    string label = ready ? (drive.VolumeLabel ?? string.Empty) : string.Empty;
                    string fs = ready ? (drive.DriveFormat ?? string.Empty) : string.Empty;

                    list.Add(new DriveHardwareInfo(
                        Name: drive.Name,
                        VolumeLabel: label,
                        DriveType: drive.DriveType.ToString(),
                        FileSystem: fs,
                        TotalBytes: total,
                        FreeBytes: free,
                        UsedBytes: used,
                        UsedPercent: usedPct,
                        IsReady: ready));
                }
                catch
                {
                    list.Add(new DriveHardwareInfo(
                        Name: drive.Name,
                        VolumeLabel: string.Empty,
                        DriveType: drive.DriveType.ToString(),
                        FileSystem: string.Empty,
                        TotalBytes: 0,
                        FreeBytes: 0,
                        UsedBytes: 0,
                        UsedPercent: 0,
                        IsReady: false));
                }
            }
        }
        catch
        {
            // Return whatever drives were collected.
        }

        return list;
    }

    public IReadOnlyList<DeviceEntry> EnumerateDevices(CancellationToken ct = default)
    {
        var devices = new List<DeviceEntry>();

        try
        {
            using RegistryKey? enumKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum", writable: false);
            if (enumKey is null)
            {
                return devices;
            }

            foreach (string enumeratorName in SafeGetSubKeyNames(enumKey))
            {
                ct.ThrowIfCancellationRequested();

                using RegistryKey? busKey = SafeOpenSubKey(enumKey, enumeratorName);
                if (busKey is null)
                {
                    continue;
                }

                foreach (string deviceId in SafeGetSubKeyNames(busKey))
                {
                    ct.ThrowIfCancellationRequested();

                    using RegistryKey? devIdKey = SafeOpenSubKey(busKey, deviceId);
                    if (devIdKey is null)
                    {
                        continue;
                    }

                    foreach (string instance in SafeGetSubKeyNames(devIdKey))
                    {
                        ct.ThrowIfCancellationRequested();

                        using RegistryKey? instKey = SafeOpenSubKey(devIdKey, instance);
                        if (instKey is null)
                        {
                            continue;
                        }

                        string rawClass = instKey.GetValue("Class")?.ToString() ?? string.Empty;
                        if (string.IsNullOrWhiteSpace(rawClass))
                        {
                            string? classGuid = instKey.GetValue("ClassGUID")?.ToString();
                            if (!string.IsNullOrWhiteSpace(classGuid) &&
                                ClassGuidFallbacks.TryGetValue(classGuid.Trim(), out string? mapped))
                            {
                                rawClass = mapped;
                            }
                        }

                        string className = NormalizeDeviceClass(rawClass);
                        string? friendlyRaw = instKey.GetValue("FriendlyName")?.ToString();
                        string? descRaw = instKey.GetValue("DeviceDesc")?.ToString();
                        string? mfgRaw = instKey.GetValue("Mfg")?.ToString();
                        string service = instKey.GetValue("Service")?.ToString() ?? string.Empty;

                        string cleanDesc = CleanInfDisplayString(descRaw);
                        string cleanFriendly = CleanInfDisplayString(friendlyRaw);
                        string displayName = !string.IsNullOrWhiteSpace(cleanFriendly)
                            ? cleanFriendly
                            : (!string.IsNullOrWhiteSpace(cleanDesc) ? cleanDesc : $"{enumeratorName}\\{deviceId}");

                        string manufacturer = CleanInfDisplayString(mfgRaw);
                        if (string.IsNullOrWhiteSpace(manufacturer))
                        {
                            manufacturer = "Unknown";
                        }

                        string instanceId = $"{enumeratorName}\\{deviceId}\\{instance}";
                        string status = DetermineDeviceStatus(instKey, service);
                        string? hardwareId = ExtractFirstHardwareId(instKey.GetValue("HardwareID"));

                        devices.Add(new DeviceEntry(
                            ClassName: className,
                            FriendlyName: displayName,
                            Manufacturer: manufacturer,
                            Service: string.IsNullOrWhiteSpace(service) ? "—" : service,
                            InstanceId: instanceId,
                            Status: status,
                            DeviceDesc: string.IsNullOrWhiteSpace(cleanDesc) ? null : cleanDesc,
                            HardwareId: hardwareId));
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Return partial collection if cancelled.
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException)
        {
            // Gracefully return partial collection.
        }

        devices.Sort((a, b) =>
        {
            int c = StringComparer.OrdinalIgnoreCase.Compare(a.ClassName, b.ClassName);
            return c != 0 ? c : StringComparer.OrdinalIgnoreCase.Compare(a.FriendlyName, b.FriendlyName);
        });

        return devices;
    }

    public static IReadOnlyList<DeviceClassGroup> GroupByClass(IEnumerable<DeviceEntry> devices)
    {
        return devices
            .GroupBy(d => d.ClassName, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => new DeviceClassGroup(g.Key, g.OrderBy(x => x.FriendlyName, StringComparer.OrdinalIgnoreCase).ToList()))
            .ToList();
    }

    public static IReadOnlyList<DeviceEntry> FilterDevices(
        IReadOnlyList<DeviceEntry> devices,
        string? searchQuery,
        string? classFilter)
    {
        IEnumerable<DeviceEntry> query = devices;

        if (!string.IsNullOrWhiteSpace(classFilter) &&
            !string.Equals(classFilter, "All", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(d => string.Equals(d.ClassName, classFilter, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(searchQuery))
        {
            string needle = searchQuery.Trim();
            query = query.Where(d =>
                d.FriendlyName.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                d.ClassName.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                d.Manufacturer.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                d.Service.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                d.InstanceId.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                (d.HardwareId?.Contains(needle, StringComparison.OrdinalIgnoreCase) ?? false));
        }

        return query.ToList();
    }

    public static string ExportDevicesToJson(IReadOnlyList<DeviceEntry> devices) =>
        JsonSerializer.Serialize(devices, JsonOptions);

    public static string ExportDevicesToCsv(IReadOnlyList<DeviceEntry> devices)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Class,FriendlyName,Manufacturer,Service,Status,InstanceId,HardwareId");
        foreach (DeviceEntry d in devices)
        {
            sb.Append(EscapeCsv(d.ClassName)).Append(',')
              .Append(EscapeCsv(d.FriendlyName)).Append(',')
              .Append(EscapeCsv(d.Manufacturer)).Append(',')
              .Append(EscapeCsv(d.Service)).Append(',')
              .Append(EscapeCsv(d.Status)).Append(',')
              .Append(EscapeCsv(d.InstanceId)).Append(',')
              .AppendLine(EscapeCsv(d.HardwareId ?? string.Empty));
        }
        return sb.ToString();
    }

    /// <summary>
    /// Cleans Windows INF resource strings like <c>@oem12.inf,%desc%;NVIDIA GeForce RTX</c>
    /// down to their human-readable suffix.
    /// </summary>
    public static string CleanInfDisplayString(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        string trimmed = raw.Trim();
        if (trimmed.StartsWith('@'))
        {
            int semiIdx = trimmed.LastIndexOf(';');
            if (semiIdx >= 0 && semiIdx + 1 < trimmed.Length)
            {
                return trimmed[(semiIdx + 1)..].Trim();
            }
        }

        return trimmed;
    }

    private static string NormalizeDeviceClass(string rawClass)
    {
        if (string.IsNullOrWhiteSpace(rawClass))
        {
            return "Other";
        }

        return rawClass.Trim() switch
        {
            "MEDIA" => "Media",
            "Ports" => "Ports (COM & LPT)",
            "HIDClass" => "HID",
            "SCSIAdapter" => "Storage Controllers",
            "AudioEndpoint" => "Audio",
            "SoftwareDevice" => "Software Devices",
            var other => other
        };
    }

    private static string DetermineDeviceStatus(RegistryKey instKey, string service)
    {
        try
        {
            object? flagsObj = instKey.GetValue("ConfigFlags");
            if (flagsObj is int flags)
            {
                if ((flags & 0x00000001) != 0) return "Disabled";
                if ((flags & 0x00000040) != 0) return "Failed Install";
                if ((flags & 0x00000020) != 0) return "Reinstall Needed";
            }
        }
        catch
        {
            // Ignore unreadable ConfigFlags.
        }

        return string.IsNullOrWhiteSpace(service) ? "Configured" : "OK";
    }

    private static string? ExtractFirstHardwareId(object? raw)
    {
        return raw switch
        {
            string[] arr when arr.Length > 0 => arr[0],
            string s when !string.IsNullOrWhiteSpace(s) => s,
            _ => null
        };
    }

    private static string ReadNonEmpty(RegistryKey key, string valueName, string fallback)
    {
        string? val = key.GetValue(valueName)?.ToString();
        return string.IsNullOrWhiteSpace(val) ? fallback : val.Trim();
    }

    private static string CollapseWhitespace(string value)
    {
        var sb = new StringBuilder(value.Length);
        bool prevSpace = false;
        foreach (char ch in value.Trim())
        {
            if (char.IsWhiteSpace(ch))
            {
                if (!prevSpace)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }
            }
            else
            {
                sb.Append(ch);
                prevSpace = false;
            }
        }
        return sb.ToString();
    }

    private static string[] SafeGetSubKeyNames(RegistryKey key)
    {
        try
        {
            return key.GetSubKeyNames();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    private static RegistryKey? SafeOpenSubKey(RegistryKey parent, string name)
    {
        try
        {
            return parent.OpenSubKey(name, writable: false);
        }
        catch
        {
            return null;
        }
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
