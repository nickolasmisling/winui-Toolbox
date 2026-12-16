using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Toolbox.Extension.CodeWorkbench.Core;

/// <summary>
/// Safely executes PowerShell, Python, and Node.js scripts using <see cref="ProcessStartInfo.ArgumentList"/>,
/// with timeout, tree cancellation (<c>Kill(entireProcessTree: true)</c>), stdout/stderr separation,
/// and a monotonic run-generation counter that rejects stale callbacks.
/// </summary>
public sealed class CodeRunnerService : IDisposable
{
    private readonly object _gate = new();
    private long _generation;
    private Process? _activeProcess;
    private CancellationTokenSource? _activeCts;
    private bool _disposed;

    public long CurrentGeneration => Interlocked.Read(ref _generation);

    public bool IsCurrentGeneration(long generation) => generation == Interlocked.Read(ref _generation);

    public bool IsRunning
    {
        get
        {
            lock (_gate)
            {
                return _activeProcess is not null;
            }
        }
    }

    public static (string? Executable, string DisplayName) ResolveRuntime(CodeLanguage language)
    {
        return language switch
        {
            CodeLanguage.PowerShell => ResolveFirstOnPath(("pwsh.exe", "PowerShell 7 (pwsh)"), ("powershell.exe", "Windows PowerShell")),
            CodeLanguage.Python => ResolveFirstOnPath(("python.exe", "Python"), ("py.exe", "Python Launcher (py)")),
            CodeLanguage.JavaScript => ResolveFirstOnPath(("node.exe", "Node.js")),
            _ => (null, $"{language.GetDisplayName()} (not directly executable)")
        };
    }

    public void CancelActiveRun()
    {
        Process? proc;
        CancellationTokenSource? cts;
        lock (_gate)
        {
            proc = _activeProcess;
            cts = _activeCts;
        }

        try { cts?.Cancel(); } catch { }
        TryKillProcessTree(proc);
    }

    public async Task<CodeRunResult> RunAsync(
        string code,
        CodeLanguage language,
        string? workingDirectory = null,
        TimeSpan? timeout = null,
        Action<long, string>? onStdOutLine = null,
        Action<long, string>? onStdErrLine = null,
        CancellationToken cancellationToken = default)
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(CodeRunnerService));
        }

        CancelActiveRun();
        long generation = Interlocked.Increment(ref _generation);
        var sw = Stopwatch.StartNew();

        if (!language.IsRunnable())
        {
            return new CodeRunResult(
                generation,
                Success: false,
                Cancelled: false,
                TimedOut: false,
                ExitCode: -1,
                StdOut: string.Empty,
                StdErr: $"Direct script execution supports PowerShell, Python, and JavaScript. Current language is {language.GetDisplayName()}.",
                Executable: string.Empty,
                ElapsedMs: sw.Elapsed.TotalMilliseconds);
        }

        (string? executable, _) = ResolveRuntime(language);
        if (string.IsNullOrEmpty(executable))
        {
            return new CodeRunResult(
                generation,
                Success: false,
                Cancelled: false,
                TimedOut: false,
                ExitCode: -1,
                StdOut: string.Empty,
                StdErr: $"No runtime executable found on PATH for {language.GetDisplayName()}.",
                Executable: string.Empty,
                ElapsedMs: sw.Elapsed.TotalMilliseconds);
        }

        string tempDir = Path.Combine(Path.GetTempPath(), "winuitoolbox-run-" + Guid.NewGuid().ToString("N")[..10]);
        string scriptFile = Path.Combine(tempDir, "script" + language.GetDefaultExtension());

        var stdOutBuilder = new StringBuilder();
        var stdErrBuilder = new StringBuilder();
        bool cancelled = false;
        bool timedOut = false;
        int exitCode = -1;

        CancellationTokenSource? linkedCts = null;
        Process? process = null;

        try
        {
            Directory.CreateDirectory(tempDir);
            Encoding encoding = language == CodeLanguage.PowerShell
                ? new UTF8Encoding(encoderShouldEmitUTF8Identifier: true)
                : new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            await File.WriteAllTextAsync(scriptFile, code ?? string.Empty, encoding, cancellationToken);

            string effectiveWorkDir = !string.IsNullOrWhiteSpace(workingDirectory) && Directory.Exists(workingDirectory)
                ? workingDirectory
                : tempDir;

            var psi = new ProcessStartInfo
            {
                FileName = executable,
                WorkingDirectory = effectiveWorkDir,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                CreateNoWindow = true
            };

            ConfigureArguments(psi, language, executable, scriptFile);

            using var timeoutCts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(30));
            linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

            process = new Process { StartInfo = psi };
            lock (_gate)
            {
                if (_disposed)
                {
                    throw new ObjectDisposedException(nameof(CodeRunnerService));
                }
                _activeProcess = process;
                _activeCts = linkedCts;
            }

            if (!process.Start())
            {
                return new CodeRunResult(
                    generation,
                    Success: false,
                    Cancelled: false,
                    TimedOut: false,
                    ExitCode: -1,
                    StdOut: string.Empty,
                    StdErr: $"Failed to launch '{executable}'.",
                    Executable: executable,
                    ElapsedMs: sw.Elapsed.TotalMilliseconds);
            }

            Task readOut = PumpStreamAsync(process.StandardOutput, stdOutBuilder, generation, onStdOutLine, linkedCts.Token);
            Task readErr = PumpStreamAsync(process.StandardError, stdErrBuilder, generation, onStdErrLine, linkedCts.Token);

            try
            {
                await process.WaitForExitAsync(linkedCts.Token);
                await Task.WhenAll(readOut, readErr);
                exitCode = process.ExitCode;
            }
            catch (OperationCanceledException)
            {
                timedOut = timeoutCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested;
                cancelled = !timedOut;
                TryKillProcessTree(process);
                try
                {
                    await Task.WhenAll(readOut, readErr).WaitAsync(TimeSpan.FromMilliseconds(500));
                }
                catch
                {
                    // Stream readers aborted after kill.
                }

                if (timedOut)
                {
                    stdErrBuilder.AppendLine($"Execution timed out after {(timeout ?? TimeSpan.FromSeconds(30)).TotalSeconds:0.#}s.");
                }
            }
        }
        catch (Exception ex) when (ex is not ObjectDisposedException)
        {
            stdErrBuilder.AppendLine(ex.Message);
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_activeProcess, process)) _activeProcess = null;
                if (ReferenceEquals(_activeCts, linkedCts)) _activeCts = null;
            }

            process?.Dispose();
            linkedCts?.Dispose();

            try
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
            catch
            {
                // Best-effort cleanup of temp directory.
            }
        }

        sw.Stop();
        return new CodeRunResult(
            generation,
            Success: !cancelled && !timedOut && exitCode == 0,
            Cancelled: cancelled,
            TimedOut: timedOut,
            ExitCode: exitCode,
            StdOut: stdOutBuilder.ToString(),
            StdErr: stdErrBuilder.ToString(),
            Executable: executable,
            ElapsedMs: sw.Elapsed.TotalMilliseconds);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Interlocked.Increment(ref _generation);
        CancelActiveRun();
    }

    private async Task PumpStreamAsync(
        StreamReader reader,
        StringBuilder buffer,
        long generation,
        Action<long, string>? onLine,
        CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                string? line = await reader.ReadLineAsync(cancellationToken);
                if (line is null)
                {
                    break;
                }

                buffer.AppendLine(line);
                if (onLine is not null && IsCurrentGeneration(generation))
                {
                    onLine(generation, line);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Expected on cancel/timeout.
        }
        catch (ObjectDisposedException)
        {
            // Process exited and stream disposed.
        }
    }

    private static void ConfigureArguments(ProcessStartInfo psi, CodeLanguage language, string executable, string scriptFile)
    {
        switch (language)
        {
            case CodeLanguage.PowerShell:
                psi.ArgumentList.Add("-NoProfile");
                psi.ArgumentList.Add("-NonInteractive");
                psi.ArgumentList.Add("-ExecutionPolicy");
                psi.ArgumentList.Add("Bypass");
                psi.ArgumentList.Add("-File");
                psi.ArgumentList.Add(scriptFile);
                break;

            case CodeLanguage.Python:
                if (Path.GetFileName(executable).Equals("py.exe", StringComparison.OrdinalIgnoreCase))
                {
                    psi.ArgumentList.Add("-3");
                }
                psi.ArgumentList.Add("-u");
                psi.ArgumentList.Add(scriptFile);
                psi.Environment["PYTHONIOENCODING"] = "utf-8";
                psi.Environment["PYTHONUTF8"] = "1";
                break;

            case CodeLanguage.JavaScript:
                psi.ArgumentList.Add(scriptFile);
                break;
        }
    }

    private static (string? Executable, string DisplayName) ResolveFirstOnPath(params (string FileName, string DisplayName)[] candidates)
    {
        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        string[] dirs = string.IsNullOrWhiteSpace(pathEnv)
            ? Array.Empty<string>()
            : pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);

        foreach ((string fileName, string displayName) in candidates)
        {
            foreach (string rawDir in dirs)
            {
                string dir = rawDir.Trim().Trim('"');
                if (string.IsNullOrEmpty(dir)) continue;

                // Skip Microsoft Store alias stub for python.exe so real Python is preferred
                if (fileName.Equals("python.exe", StringComparison.OrdinalIgnoreCase) &&
                    dir.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string full = Path.Combine(dir, fileName);
                if (File.Exists(full))
                {
                    return (full, displayName);
                }
            }
        }

        return (null, candidates.Length > 0 ? candidates[0].DisplayName : "Unknown");
    }

    private static void TryKillProcessTree(Process? process)
    {
        if (process is null)
        {
            return;
        }

        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Ignore race if process already terminated.
        }
    }
}
