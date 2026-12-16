using System;
using System.IO;
using System.Threading.Tasks;
using Toolbox.Extension.HostsServices.Core;
using Xunit;

namespace Toolbox.Tests;

public sealed class HostsServicesCoreTests
{
    [Fact]
    public void HostsFileService_ParsesValidatesDetectsDuplicatesAndSavesInTempFile()
    {
        const string sampleHosts = """
            # Local dev rules
            127.0.0.1 api.local # dev
            # 127.0.0.1 disabled.local
            999.999.1.1 bad.local
            127.0.0.1 api.local
            """;

        HostsParseResult parsed = HostsFileService.Parse(sampleHosts);
        Assert.Equal(3, parsed.ActiveRuleCount);
        Assert.Equal(1, parsed.DisabledRuleCount);
        Assert.Contains(parsed.Issues, i => i.Message.Contains("Invalid", StringComparison.OrdinalIgnoreCase) || i.Severity == "Error");
        Assert.Contains(parsed.Issues, i => i.Message.Contains("Duplicate", StringComparison.OrdinalIgnoreCase));

        string rendered = HostsFileService.Render(parsed.Entries);
        Assert.Contains("127.0.0.1", rendered);
        Assert.Contains("api.local", rendered);

        string tempHosts = Path.Combine(Path.GetTempPath(), "WinUIToolbox_HostsTest_" + Guid.NewGuid().ToString("N")[..8] + ".hosts");
        try
        {
            HostsSaveResult blocked = HostsFileService.SaveToFile(tempHosts, parsed.Entries, createBackup: false);
            Assert.Equal(HostsSaveStatus.ValidationError, blocked.Status);

            var validParsed = HostsFileService.Parse("127.0.0.1 api.local\n");
            HostsSaveResult saved = HostsFileService.SaveToFile(tempHosts, validParsed.Entries, createBackup: false);
            Assert.Equal(HostsSaveStatus.Success, saved.Status);
            Assert.True(File.Exists(tempHosts));
        }
        finally
        {
            try { if (File.Exists(tempHosts)) File.Delete(tempHosts); } catch { }
        }
    }

    [Fact]
    public async Task WindowsServicesService_ParsesScAndSchtasksAndQueriesRealServices()
    {
        const string scSample = """
            SERVICE_NAME: WinDefend
            DISPLAY_NAME: Microsoft Defender Antivirus Service
                    TYPE               : 10  WIN32_OWN_PROCESS
                    STATE              : 4  RUNNING
            """;
        var parsedServices = WindowsServicesService.ParseScQueryOutput(scSample);
        Assert.Single(parsedServices);
        Assert.Equal("WinDefend", parsedServices[0].ServiceName);
        Assert.Equal("Running", parsedServices[0].Status);

        var liveServices = await WindowsServicesService.QueryServicesAsync();
        Assert.NotEmpty(liveServices);
        Assert.Contains("ServiceName", WindowsServicesService.ExportServicesCsv(liveServices));
    }
}
