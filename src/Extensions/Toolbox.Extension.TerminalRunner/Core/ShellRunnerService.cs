using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Toolbox.Extension.TerminalRunner.Core;

/// <summary>
/// Built-in developer &amp; diagnostics command presets displayed in the sidebar and quick-task bar.
/// </summary>
public static class SavedTaskPresets
{
    public static IReadOnlyList<SavedTaskDefinition> All { get; } = new[]
    {
        new SavedTaskDefinition
        {
            Id = "preset.dotnet-sdks",
            Name = "Dotnet SDKs",
            Command = "dotnet --list-sdks",
            Shell = ShellKind.PowerShell,
            WorkingDirectory = string.Empty,
            Category = "Development",
            Description = "List all installed .NET SDK versions on this machine."
        },
        new SavedTaskDefinition
        {
            Id = "preset.git-status",
            Name = "Git Status",
            Command = "git status -sb",
            Shell = ShellKind.PowerShell,
            WorkingDirectory = string.Empty,
            Category = "Git",
            Description = "Show short Git branch and working tree status in the active folder."
        },
        new SavedTaskDefinition
        {
            Id = "preset.ip-config",
            Name = "IP Config",
            Command = "ipconfig /all",
            Shell = ShellKind.Cmd,
            WorkingDirectory = string.Empty,
            Category = "Network",
            Description = "Display full Windows TCP/IP network adapter configuration."
        },
        new SavedTaskDefinition
        {
            Id = "preset.disk-drives",
            Name = "Disk Drives",
            Command = "Get-PSDrive -PSProvider FileSystem | Format-Table Name, @{n='Used(GB)';e={[math]::Round($_.Used/1GB,2)}}, @{n='Free(GB)';e={[math]::Round($_.Free/1GB,2)}}, Root -AutoSize",
            Shell = ShellKind.PowerShell,
            WorkingDirectory = string.Empty,
            Category = "System",
            Description = "Display local filesystem drives with used and free capacity in GB."
        },
        new SavedTaskDefinition
        {
            Id = "preset.env-vars",
            Name = "Environment Variables",
            Command = "Get-ChildItem Env: | Sort-Object Name | Format-Table Name, Value -AutoSize",
            Shell = ShellKind.PowerShell,
            WorkingDirectory = string.Empty,
            Category = "System",
            Description = "List all process environment variables sorted alphabetically."
        },
        new SavedTaskDefinition
        {
            Id = "preset.winget-list",
            Name = "Winget List",
            Command = "winget list --count 25",
            Shell = ShellKind.PowerShell,
            WorkingDirectory = string.Empty,
            Category = "Packages",
            Description = "List the top 25 installed Windows packages via Winget."
        }
    };
}

/// <summary>
/// Pure-C# shell command execution service supporting PowerShell (<c>pwsh</c> with fallback to
/// <c>powershell.exe</c>) and <c>cmd.exe</c>, streaming stdout/stderr callbacks, cancellation with
/// full process-tree termination, and <c>cd</c>/<c>Set-Location</c> working-directory tracking.
/// </summary>
public sealed class ShellRunnerService
{
    private static readonly Regex AnsiEscapeRegex = new(
        @"\x1B(?:[@-Z\\-_]|\[[0-?]*[ -/]*[@-~]|\][^\x07\x1B]*(?:\x07|\x1B\\))",
        RegexOptions.Compiled);

    private static readonly Lazy<string?> CachedPwshPath = new(LocatePwshExecutable);

    /// <summary>
    /// Returns <c>true</c> if PowerShell 7+ (<c>pwsh.exe</c>) was discovered on the machine.
    /// </summary>
    public bool IsPowerShellCoreAvailable => !string.IsNullOrEmpty(CachedPwshPath.Value);

    /// <summary>
    /// Returns the human-readable shell label (e.g., <c>PowerShell (pwsh)</c> or <c>CMD</c>).
    /// </summary>
    public string GetShellDisplayName(ShellKind shell) => shell switch
    {
        ShellKind.PowerShell => IsPowerShellCoreAvailable ? "PowerShell (pwsh)" : "Windows PowerShell",
        ShellKind.Cmd => "CMD",
        _ => shell.ToString()
    };

    /// <summary>
    /// Resolves the executable path or name for the requested <see cref="ShellKind"/>.
    /// Prefers <c>pwsh</c> when available and falls back to <c>powershell.exe</c>.
    /// </summary>
    public string ResolveShellExecutable(ShellKind shell) => shell switch
    {
        ShellKind.PowerShell => CachedPwshPath.Value ?? "powershell.exe",
        ShellKind.Cmd => "cmd.exe",
        _ => throw new ArgumentOutOfRangeException(nameof(shell), shell, "Unsupported shell kind.")
    };

    /// <summary>
    /// Returns a guaranteed-existing default working directory (preferring user profile).
    /// </summary>
    public static string GetDefaultWorkingDirectory()
    {
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(profile) && Directory.Exists(profile))
        {
            return profile;
        }

        return Directory.Exists(Environment.CurrentDirectory)
            ? Environment.CurrentDirectory
            : Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
    }

    /// <summary>
    /// Strips VT100/ANSI color &amp; cursor escape codes from streamed console lines.
    /// </summary>
    public static string StripAnsiCodes(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        return AnsiEscapeRegex.Replace(text, string.Empty);
    }

    /// <summary>
    /// Detects standalone directory-change commands (<c>cd</c>, <c>chdir</c>, <c>Set-Location</c>,
    /// <c>sl</c>, or a bare drive switch like <c>D:</c>) so interactive sessions can track the
    /// active working directory cleanly across per-command executions.
    /// Compound commands containing <c>&amp;&amp;</c>, <c>||</c>, <c>;</c>, <c>|</c>, or <c>&gt;</c>
    /// are NOT intercepted and execute directly in the shell.
    /// </summary>
    public static bool TryResolveDirectoryChange(
        string command,
        string currentWorkingDirectory,
        out string? newDirectory,
        out string? errorMessage)
    {
        newDirectory = null;
        errorMessage = null;

        if (string.IsNullOrWhiteSpace(command))
        {
            return false;
        }

        string trimmed = command.Trim();

        // Do not intercept chained or piped commands; let the shell execute them completely.
        if (ContainsShellOperatorsOutsideQuotes(trimmed))
        {
            return false;
        }

        // Handle bare drive switch, e.g. "C:" or "D:".
        if (trimmed.Length == 2 && char.IsLetter(trimmed[0]) && trimmed[1] == ':')
        {
            string driveRoot = char.ToUpperInvariant(trimmed[0]) + @":\";
            if (Directory.Exists(driveRoot))
            {
                newDirectory = driveRoot;
                return true;
            }

            errorMessage = $"The system cannot find the drive specified: '{trimmed}'.";
            return true;
        }

        // Match: cd <arg>, cd /d <arg>, chdir <arg>, Set-Location <arg>, sl <arg>
        string? rawTarget = ExtractCdTarget(trimmed);
        if (rawTarget is null)
        {
            return false;
        }

        string expanded = ExpandTargetPath(rawTarget);
        if (string.IsNullOrWhiteSpace(expanded))
        {
            return false;
        }

        try
        {
            string baseDir = !string.IsNullOrWhiteSpace(currentWorkingDirectory) && Directory.Exists(currentWorkingDirectory)
                ? currentWorkingDirectory
                : GetDefaultWorkingDirectory();

            string candidate = Path.IsPathRooted(expanded)
                ? Path.GetFullPath(expanded)
                : Path.GetFullPath(Path.Combine(baseDir, expanded));

            if (Directory.Exists(candidate))
            {
                newDirectory = candidate;
                return true;
            }

            errorMessage = $"The system cannot find the path specified: '{candidate}'.";
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = $"Invalid directory path '{rawTarget}': {ex.Message}";
            return true;
        }
    }

    /// <summary>
    /// Executes a command in the specified shell and working directory, streaming stdout and stderr
    /// lines as they arrive, and supporting immediate cancellation with full process-tree termination.
    /// </summary>
    public async Task<CommandRunResult> RunCommandAsync(
        string command,
        ShellKind shell,
        string? workingDirectory = null,
        Action<string>? onStdOut = null,
        Action<string>? onStdErr = null,
        CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();

        string resolvedWorkDir = string.IsNullOrWhiteSpace(workingDirectory)
            ? GetDefaultWorkingDirectory()
            : workingDirectory.Trim();

        if (string.IsNullOrWhiteSpace(command))
        {
            stopwatch.Stop();
            return new CommandRunResult
            {
                ExitCode = 0,
                ElapsedMs = stopwatch.ElapsedMilliseconds,
                StdOut = string.Empty,
                StdErr = string.Empty,
                WasCancelled = false,
                WorkingDirectory = resolvedWorkDir
            };
        }

        if (!Directory.Exists(resolvedWorkDir))
        {
            string missingDirError = $"Working directory does not exist: '{resolvedWorkDir}'.";
            SafeInvoke(onStdErr, missingDirError);
            stopwatch.Stop();
            return new CommandRunResult
            {
                ExitCode = 1,
                ElapsedMs = stopwatch.ElapsedMilliseconds,
                StdOut = string.Empty,
                StdErr = missingDirError,
                WasCancelled = false,
                WorkingDirectory = resolvedWorkDir
            };
        }

        if (cancellationToken.IsCancellationRequested)
        {
            stopwatch.Stop();
            return new CommandRunResult
            {
                ExitCode = -1,
                ElapsedMs = stopwatch.ElapsedMilliseconds,
                StdOut = string.Empty,
                StdErr = string.Empty,
                WasCancelled = true,
                WorkingDirectory = resolvedWorkDir
            };
        }

        // Fast-path standalone directory changes so the active session tracks working directory.
        if (TryResolveDirectoryChange(command, resolvedWorkDir, out string? changedDir, out string? cdError))
        {
            stopwatch.Stop();
            if (!string.IsNullOrEmpty(cdError))
            {
                SafeInvoke(onStdErr, cdError);
                return new CommandRunResult
                {
                    ExitCode = 1,
                    ElapsedMs = stopwatch.ElapsedMilliseconds,
                    StdOut = string.Empty,
                    StdErr = cdError,
                    WasCancelled = false,
                    WorkingDirectory = resolvedWorkDir
                };
            }

            string targetDir = changedDir ?? resolvedWorkDir;
            return new CommandRunResult
            {
                ExitCode = 0,
                ElapsedMs = stopwatch.ElapsedMilliseconds,
                StdOut = string.Empty,
                StdErr = string.Empty,
                WasCancelled = false,
                WorkingDirectory = targetDir
            };
        }

        ProcessStartInfo psi = BuildProcessStartInfo(command, shell, resolvedWorkDir);
        var stdOutBuilder = new StringBuilder();
        var stdErrBuilder = new StringBuilder();

        using var process = new Process { StartInfo = psi };
        try
        {
            if (!process.Start())
            {
                const string failMsg = "Failed to start shell process.";
                SafeInvoke(onStdErr, failMsg);
                stopwatch.Stop();
                return new CommandRunResult
                {
                    ExitCode = -1,
                    ElapsedMs = stopwatch.ElapsedMilliseconds,
                    StdOut = string.Empty,
                    StdErr = failMsg,
                    WasCancelled = false,
                    WorkingDirectory = resolvedWorkDir
                };
            }
        }
        catch (Exception ex)
        {
            string startErr = $"Unable to launch '{psi.FileName}': {ex.Message}";
            SafeInvoke(onStdErr, startErr);
            stopwatch.Stop();
            return new CommandRunResult
            {
                ExitCode = -1,
                ElapsedMs = stopwatch.ElapsedMilliseconds,
                StdOut = string.Empty,
                StdErr = startErr,
                WasCancelled = false,
                WorkingDirectory = resolvedWorkDir
            };
        }

        // Close stdin immediately so non-interactive tools never block waiting for console input.
        try
        {
            process.StandardInput.Close();
        }
        catch
        {
            // Ignore if the process already closed stdin.
        }

        Task stdOutTask = ReadStreamLinesAsync(process.StandardOutput, stdOutBuilder, onStdOut);
        Task stdErrTask = ReadStreamLinesAsync(process.StandardError, stdErrBuilder, onStdErr);

        bool wasCancelled = false;
        using CancellationTokenRegistration cancelReg = cancellationToken.Register(() =>
        {
            wasCancelled = true;
            TryKillProcessTree(process);
        });

        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            wasCancelled = true;
            TryKillProcessTree(process);
        }

        if (wasCancelled)
        {
            // Bound pipe draining on cancellation in case a detached grandchild held the pipe open.
            await Task.WhenAny(Task.WhenAll(stdOutTask, stdErrTask), Task.Delay(500)).ConfigureAwait(false);
        }
        else
        {
            await Task.WhenAll(stdOutTask, stdErrTask).ConfigureAwait(false);
        }

        int exitCode = -1;
        try
        {
            if (process.HasExited)
            {
                exitCode = process.ExitCode;
            }
        }
        catch
        {
            exitCode = -1;
        }

        stopwatch.Stop();
        return new CommandRunResult
        {
            ExitCode = wasCancelled ? -1 : exitCode,
            ElapsedMs = stopwatch.ElapsedMilliseconds,
            StdOut = stdOutBuilder.ToString(),
            StdErr = stdErrBuilder.ToString(),
            WasCancelled = wasCancelled,
            WorkingDirectory = resolvedWorkDir
        };
    }

    internal ProcessStartInfo BuildProcessStartInfo(string command, ShellKind shell, string workingDirectory)
    {
        string executable = ResolveShellExecutable(shell);

        var psi = new ProcessStartInfo
        {
            FileName = executable,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        // Request plain output without ANSI control sequences from modern CLIs.
        psi.Environment["NO_COLOR"] = "1";
        psi.Environment["TERM"] = "dumb";

        if (shell == ShellKind.PowerShell)
        {
            // Wrap command in UTF-8 + PlainText rendering preamble and preserve native & PowerShell exit codes.
            string script = BuildPowerShellWrapperScript(command);
            string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));

            psi.ArgumentList.Add("-NoLogo");
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-NonInteractive");
            psi.ArgumentList.Add("-ExecutionPolicy");
            psi.ArgumentList.Add("Bypass");
            psi.ArgumentList.Add("-EncodedCommand");
            psi.ArgumentList.Add(encoded);
        }
        else
        {
            // Run via cmd.exe /d /s /c with UTF-8 codepage so redirected UTF-8 output stays crisp.
            // Using Arguments directly preserves cmd.exe's exact /s quoting semantics.
            psi.Arguments = $"/d /s /c \"chcp 65001 >nul & {command}\"";
        }

        return psi;
    }

    private static string BuildPowerShellWrapperScript(string userCommand)
    {
        var sb = new StringBuilder();
        sb.AppendLine("[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)");
        sb.AppendLine("$OutputEncoding = [Console]::OutputEncoding");
        sb.AppendLine("if (Get-Variable -Name PSStyle -ErrorAction SilentlyContinue) { $PSStyle.OutputRendering = 'PlainText' }");
        sb.AppendLine("$global:LASTEXITCODE = $null");
        sb.AppendLine(userCommand);
        sb.AppendLine("$__toolbox_ok = $?");
        sb.AppendLine("if (-not $__toolbox_ok) { if ($null -ne $LASTEXITCODE -and $LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; exit 1 }");
        sb.AppendLine("if ($null -ne $LASTEXITCODE -and $LASTEXITCODE -ne 0) { exit $LASTEXITCODE }");
        return sb.ToString();
    }

    private static async Task ReadStreamLinesAsync(
        StreamReader reader,
        StringBuilder accumulator,
        Action<string>? callback)
    {
        try
        {
            while (true)
            {
                string? line = await reader.ReadLineAsync().ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                string cleaned = StripAnsiCodes(line);
                if (accumulator.Length > 0)
                {
                    accumulator.AppendLine();
                }

                accumulator.Append(cleaned);
                SafeInvoke(callback, cleaned);
            }
        }
        catch (ObjectDisposedException)
        {
            // Stream closed during cancellation.
        }
        catch (IOException)
        {
            // Pipe broken on process termination.
        }
    }

    private static void TryKillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Process may already have exited or deny access; ignore cleanly.
        }
    }

    private static void SafeInvoke(Action<string>? callback, string line)
    {
        if (callback is null)
        {
            return;
        }

        try
        {
            callback(line);
        }
        catch
        {
            // Never let UI callback failures crash the runner loop.
        }
    }

    private static string? LocatePwshExecutable()
    {
        // 1. Search PATH entries for pwsh.exe
        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (string segment in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                try
                {
                    string candidate = Path.Combine(segment.Trim('"'), "pwsh.exe");
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
                catch
                {
                    // Skip malformed PATH segments.
                }
            }
        }

        // 2. Check standard PowerShell 7 installation directories.
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string standardPath = Path.Combine(programFiles, "PowerShell", "7", "pwsh.exe");
        if (File.Exists(standardPath))
        {
            return standardPath;
        }

        return null;
    }

    private static bool ContainsShellOperatorsOutsideQuotes(string text)
    {
        bool inDoubleQuotes = false;
        bool inSingleQuotes = false;

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '"' && !inSingleQuotes)
            {
                inDoubleQuotes = !inDoubleQuotes;
                continue;
            }

            if (c == '\'' && !inDoubleQuotes)
            {
                inSingleQuotes = !inSingleQuotes;
                continue;
            }

            if (!inDoubleQuotes && !inSingleQuotes)
            {
                if (c is '&' or '|' or ';' or '>' or '<' or '\r' or '\n')
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static string? ExtractCdTarget(string trimmed)
    {
        // Support "cd..", "cd\", "cd /d path", "cd path", "chdir path", "Set-Location path", "sl path".
        if (trimmed.Equals("cd..", StringComparison.OrdinalIgnoreCase))
        {
            return "..";
        }

        if (trimmed.Equals(@"cd\", StringComparison.OrdinalIgnoreCase) || trimmed.Equals("cd/", StringComparison.OrdinalIgnoreCase))
        {
            return @"\";
        }

        int firstSpace = trimmed.IndexOfAny(new[] { ' ', '\t' });
        if (firstSpace <= 0)
        {
            return null;
        }

        string verb = trimmed[..firstSpace];
        bool isCdVerb =
            verb.Equals("cd", StringComparison.OrdinalIgnoreCase) ||
            verb.Equals("chdir", StringComparison.OrdinalIgnoreCase) ||
            verb.Equals("Set-Location", StringComparison.OrdinalIgnoreCase) ||
            verb.Equals("sl", StringComparison.OrdinalIgnoreCase);

        if (!isCdVerb)
        {
            return null;
        }

        string rest = trimmed[(firstSpace + 1)..].Trim();
        if (string.IsNullOrWhiteSpace(rest))
        {
            return null;
        }

        // Strip cmd.exe "/d" switch or PowerShell "-Path" / "-LiteralPath" parameter name.
        if (rest.StartsWith("/d", StringComparison.OrdinalIgnoreCase) &&
            (rest.Length == 2 || char.IsWhiteSpace(rest[2])))
        {
            rest = rest[2..].Trim();
        }
        else if (rest.StartsWith("-Path", StringComparison.OrdinalIgnoreCase) &&
                 rest.Length > 5 && char.IsWhiteSpace(rest[5]))
        {
            rest = rest[5..].Trim();
        }
        else if (rest.StartsWith("-LiteralPath", StringComparison.OrdinalIgnoreCase) &&
                 rest.Length > 12 && char.IsWhiteSpace(rest[12]))
        {
            rest = rest[12..].Trim();
        }

        if (string.IsNullOrWhiteSpace(rest))
        {
            return null;
        }

        // Unwrap matching outer quotes.
        if (rest.Length >= 2 &&
            ((rest[0] == '"' && rest[^1] == '"') || (rest[0] == '\'' && rest[^1] == '\'')))
        {
            rest = rest[1..^1];
        }

        return rest;
    }

    private static string ExpandTargetPath(string rawTarget)
    {
        string target = rawTarget.Trim();
        if (target == "~" || target.StartsWith(@"~\", StringComparison.Ordinal) || target.StartsWith("~/", StringComparison.Ordinal))
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            target = target.Length == 1
                ? home
                : Path.Combine(home, target[2..]);
        }
        else if (target.Equals("$HOME", StringComparison.OrdinalIgnoreCase))
        {
            target = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }

        return Environment.ExpandEnvironmentVariables(target);
    }
}
