using Toolbox.Extension.TerminalRunner.Core;
using Xunit;

namespace Toolbox.Tests;

public sealed class TerminalRunnerCoreTests
{
    private readonly ShellRunnerService _runner = new();
    private readonly SystemMetricsService _metrics = new();

    [Fact]
    public async Task ShellRunnerService_ExecutesPowerShellAndCmd_StreamsOutput_TracksCd_AndCancelsCleanly()
    {
        var streamed = new List<string>();
        var cmdResult = await _runner.RunCommandAsync(
            "echo hello_from_cmd",
            ShellKind.Cmd,
            workingDirectory: @"C:\projects\WinUIToolbox",
            onStdOut: line => { lock (streamed) streamed.Add(line); });

        Assert.True(cmdResult.Succeeded, cmdResult.StdErr);
        Assert.Equal(0, cmdResult.ExitCode);
        Assert.Contains("hello_from_cmd", cmdResult.StdOut);
        Assert.Contains(streamed, l => l.Contains("hello_from_cmd"));

        // Non-zero exit code propagation in CMD
        var failCmd = await _runner.RunCommandAsync("exit /b 7", ShellKind.Cmd, @"C:\projects\WinUIToolbox");
        Assert.False(failCmd.Succeeded);
        Assert.Equal(7, failCmd.ExitCode);

        // Standalone cd tracking
        var cdResult = await _runner.RunCommandAsync("cd src", ShellKind.PowerShell, @"C:\projects\WinUIToolbox");
        Assert.True(cdResult.Succeeded);
        Assert.Equal(@"C:\projects\WinUIToolbox\src", cdResult.WorkingDirectory);

        // Compound command is NOT intercepted by cd tracker
        Assert.False(ShellRunnerService.TryResolveDirectoryChange("cd src && dir", @"C:\projects\WinUIToolbox", out _, out _));

        // ANSI escape stripping
        Assert.Equal("clean text", ShellRunnerService.StripAnsiCodes("\x1B[32mclean text\x1B[0m"));

        // Cancellation kills child process quickly
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));
        var cancelResult = await _runner.RunCommandAsync("ping -n 10 127.0.0.1", ShellKind.Cmd, @"C:\projects\WinUIToolbox", cancellationToken: cts.Token);
        Assert.True(cancelResult.WasCancelled);
        Assert.False(cancelResult.Succeeded);
    }

    [Fact]
    public void SystemMetricsService_CollectsLiveMemoryProcessesAndListeningPorts()
    {
        var snap = _metrics.GetSystemSnapshot();
        Assert.False(string.IsNullOrWhiteSpace(snap.MachineName));
        Assert.True(snap.ProcessorCount > 0);
        Assert.True(snap.TotalMemoryMb > 0);
        Assert.InRange(snap.MemoryUsagePercent, 0.1, 100.0);
        Assert.True(snap.ProcessCount > 0);
        Assert.True(snap.Uptime > TimeSpan.Zero);

        var procs = _metrics.GetRunningProcesses();
        Assert.NotEmpty(procs);
        Assert.Contains(procs, p => p.Pid == Environment.ProcessId);

        var ports = _metrics.GetListeningPorts();
        Assert.NotEmpty(ports);
        Assert.All(ports, p => Assert.True(p.Protocol is "TCP" or "UDP"));
    }

    [Fact]
    public void CommandHistoryBuffer_AndSavedTaskManager_WorkCorrectly()
    {
        var history = new CommandHistoryBuffer(maxCapacity: 3);
        Assert.Null(history.NavigateUp("draft"));

        history.Add("git status");
        history.Add("dotnet build");
        history.Add("git status"); // deduplicates & moves to end
        Assert.Equal(2, history.Count);

        Assert.Equal("git status", history.NavigateUp("wip"));
        Assert.Equal("dotnet build", history.NavigateUp());
        Assert.Equal("git status", history.NavigateDown());
        Assert.Equal("wip", history.NavigateDown()); // restores draft
        Assert.Null(history.NavigateDown());

        // SavedTaskManager merges presets + validated user tasks
        Assert.True(SavedTaskManager.TryCreateUserTask("My Test", "dotnet test", ShellKind.PowerShell, "", "Dev", "Run tests", out var custom, out var err), err);
        Assert.NotNull(custom);
        Assert.False(SavedTaskManager.IsBuiltInPreset(custom!));
        Assert.True(SavedTaskManager.IsBuiltInPreset(SavedTaskPresets.All[0]));

        var merged = SavedTaskManager.MergeWithPresets([custom!]);
        Assert.Equal(SavedTaskPresets.All.Count + 1, merged.Count);
        Assert.NotNull(SavedTaskManager.FindById(merged, custom!.Id));

        Assert.False(SavedTaskManager.TryCreateUserTask("", "echo hi", ShellKind.Cmd, null, null, null, out _, out _));
        Assert.False(SavedTaskManager.TryCreateUserTask("Empty Cmd", "  ", ShellKind.Cmd, null, null, null, out _, out _));
    }
}
