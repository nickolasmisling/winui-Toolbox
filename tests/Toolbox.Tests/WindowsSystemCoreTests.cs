using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Toolbox.Extension.WindowsSystem.Core;
using Xunit;

namespace Toolbox.Tests;

public sealed class WindowsSystemCoreTests
{
    [Fact]
    public void RegistryExplorerService_BrowsesExportsRegAndEnforcesHkcuOnlyWrites()
    {
        var service = new RegistryExplorerService();

        var hkcuEnv = service.BrowseKey(RegistryHiveKind.HKCU, "Environment");
        Assert.Equal(RegistryHiveKind.HKCU, hkcuEnv.Hive);
        Assert.Null(hkcuEnv.ErrorMessage);

        var hklmCv = service.BrowseKey(RegistryHiveKind.HKLM, @"SOFTWARE\Microsoft\Windows\CurrentVersion");
        Assert.True(hklmCv.SubKeys.Count > 0);

        string regText = service.ExportKeyToRegFormat(
            RegistryHiveKind.HKLM,
            @"SOFTWARE\Microsoft\Windows\CurrentVersion");
        Assert.StartsWith("Windows Registry Editor Version 5.00", regText);

        // Guarded HKCU-only enforcement
        var blockedSet = service.SetHkcuValue(
            RegistryHiveKind.HKLM,
            @"SOFTWARE\WinUIToolboxShouldNeverWrite",
            "TestVal",
            "REG_SZ",
            "nope");
        Assert.False(blockedSet.Succeeded);
        Assert.Contains("HKCU", blockedSet.Message, StringComparison.OrdinalIgnoreCase);

        var blockedDelete = service.DeleteHkcuValue(RegistryHiveKind.HKCR, @".txt", "Content Type");
        Assert.False(blockedDelete.Succeeded);

        // Safe temporary HKCU round-trip create -> set -> browse -> delete
        string tempKeyName = "WinUIToolboxTests_" + Guid.NewGuid().ToString("N")[..8];
        string tempSubKey = $@"Software\{tempKeyName}";
        try
        {
            var created = service.CreateHkcuSubKey(RegistryHiveKind.HKCU, "Software", tempKeyName);
            Assert.True(created.Succeeded, created.Message);

            var setSz = service.SetHkcuValue(RegistryHiveKind.HKCU, tempSubKey, "Greeting", "REG_SZ", "Hello WinUI");
            Assert.True(setSz.Succeeded, setSz.Message);

            var setDword = service.SetHkcuValue(RegistryHiveKind.HKCU, tempSubKey, "Count", "REG_DWORD", "42");
            Assert.True(setDword.Succeeded, setDword.Message);

            var browsed = service.BrowseKey(RegistryHiveKind.HKCU, tempSubKey);
            Assert.Contains(browsed.Values, v => v.Name == "Greeting" && v.DisplayData.Contains("Hello WinUI"));
            Assert.Contains(browsed.Values, v => v.Name == "Count" && v.DisplayData.Contains("42"));

            var delVal = service.DeleteHkcuValue(RegistryHiveKind.HKCU, tempSubKey, "Greeting");
            Assert.True(delVal.Succeeded, delVal.Message);
        }
        finally
        {
            service.DeleteHkcuSubKey(RegistryHiveKind.HKCU, tempSubKey);
        }
    }

    [Fact]
    public void DeviceInventoryService_And_InstalledSoftwareService_EnumerateAndExportCleanly()
    {
        var deviceService = new DeviceInventoryService();
        SystemHardwareSummary summary = deviceService.GetHardwareSummary();
        Assert.False(string.IsNullOrWhiteSpace(summary.MachineName));
        Assert.False(string.IsNullOrWhiteSpace(summary.CpuName));
        Assert.True(summary.LogicalProcessorCount >= 1);

        IReadOnlyList<DriveHardwareInfo> drives = deviceService.GetDrives();
        Assert.NotEmpty(drives);

        IReadOnlyList<DeviceEntry> devices = deviceService.EnumerateDevices();
        Assert.NotEmpty(devices);
        IReadOnlyList<DeviceClassGroup> grouped = DeviceInventoryService.GroupByClass(devices);
        Assert.NotEmpty(grouped);
        Assert.Contains("Class,FriendlyName", DeviceInventoryService.ExportDevicesToCsv(devices.Take(5).ToList()));

        var softwareService = new InstalledSoftwareService();
        IReadOnlyList<InstalledSoftwareItem> apps = softwareService.GetInstalledSoftware();
        Assert.NotEmpty(apps);

        IReadOnlyList<InstalledSoftwareItem> sorted = InstalledSoftwareService.FilterAndSort(
            apps,
            searchQuery: null,
            SoftwareScopeFilter.All,
            SoftwareSortField.NameAsc);
        Assert.Equal(apps.Count, sorted.Count);
        Assert.Contains("DisplayName", InstalledSoftwareService.ExportToCsv(sorted.Take(5).ToList()));
    }

    [Fact]
    public async Task InstalledToolsDiscoveryService_And_EnvironmentManagerService_ValidatePathAndProfiles()
    {
        var toolsService = new InstalledToolsDiscoveryService();
        IReadOnlyList<InstalledToolItem> fastTools = toolsService.DiscoverFast();
        Assert.NotEmpty(fastTools);
        Assert.Contains(fastTools, t => string.Equals(t.Name, "dotnet", StringComparison.OrdinalIgnoreCase) && t.Found);

        IReadOnlyList<InstalledToolItem> probedTools = await toolsService.DiscoverAsync(probeVersions: false);
        Assert.Equal(fastTools.Count, probedTools.Count);

        var envService = new EnvironmentManagerService();
        IReadOnlyList<EnvVarEntry> processVars = envService.GetVariables(EnvVarScope.Process);
        Assert.NotEmpty(processVars);

        string existingDir = Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar);
        string missingDir = Path.Combine(Path.GetTempPath(), "NonExistent_" + Guid.NewGuid().ToString("N")[..8]);
        string syntheticPath = $"{existingDir};{missingDir};{existingDir}";

        IReadOnlyList<PathEntryInfo> analyzed = EnvironmentManagerService.AnalyzePathValue(syntheticPath, EnvVarScope.Process);
        Assert.Equal(3, analyzed.Count);
        Assert.True(analyzed[0].Exists);
        Assert.True(analyzed[0].IsDuplicate);
        Assert.False(analyzed[1].Exists);
        Assert.False(analyzed[1].IsDuplicate);
        Assert.True(analyzed[2].Exists);
        Assert.True(analyzed[2].IsDuplicate);

        List<StudioEnvProfile> defaults = EnvironmentManagerService.CreateDefaultProfiles();
        Assert.NotEmpty(defaults);
        string profilesJson = EnvironmentManagerService.SerializeProfilesJson(defaults);
        List<StudioEnvProfile> roundTripped = EnvironmentManagerService.DeserializeProfilesJson(profilesJson);
        Assert.Equal(defaults.Count, roundTripped.Count);
        Assert.False(string.IsNullOrWhiteSpace(EnvironmentManagerService.ExportProfileToDotEnv(defaults[0])));
    }
}
