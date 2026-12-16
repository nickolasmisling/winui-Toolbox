using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Toolbox.Extension.WindowsSystem.Core;

/// <summary>
/// Discovers installed developer tools across <c>PATH</c> and well-known Windows install directories,
/// with optional asynchronous <c>--version</c> probing under a tight per-tool timeout (default 1.5s).
/// </summary>
public sealed class InstalledToolsDiscoveryService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private sealed record ToolDefinition(
        string Name,
        string DisplayName,
        string Category,
        string[] ExecutableNames,
        string VersionArgs,
        Func<IEnumerable<string>> WellKnownPathsFactory);

    private static readonly IReadOnlyList<ToolDefinition> Catalog = BuildCatalog();

    public IReadOnlyList<string> GetCategories() =>
        Catalog.Select(c => c.Category).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>
    /// Fast path-only discovery (no child process spawning) for instant initial inventory &amp; status bar counts.
    /// </summary>
    public IReadOnlyList<InstalledToolItem> DiscoverFast()
    {
        IReadOnlyList<string> pathDirs = GetSearchPathDirectories();
        var results = new List<InstalledToolItem>(Catalog.Count);

        foreach (ToolDefinition def in Catalog)
        {
            string? resolved = ResolveExecutablePath(def, pathDirs);
            bool found = !string.IsNullOrEmpty(resolved);
            results.Add(new InstalledToolItem(
                Name: def.Name,
                Found: found,
                ExecutablePath: resolved ?? string.Empty,
                VersionSummary: found ? "Not probed yet" : "Not found",
                Category: def.Category,
                DisplayName: def.DisplayName));
        }

        return results;
    }

    /// <summary>
    /// Full discovery across PATH &amp; well-known Windows locations with concurrent, bounded version probing.
    /// </summary>
    public async Task<IReadOnlyList<InstalledToolItem>> DiscoverAsync(
        bool probeVersions = true,
        int probeTimeoutMs = 1500,
        CancellationToken ct = default)
    {
        IReadOnlyList<string> pathDirs = GetSearchPathDirectories();
        int effectiveTimeout = Math.Clamp(probeTimeoutMs, 300, 10000);
        using var gate = new SemaphoreSlim(6, 6);

        Task<InstalledToolItem>[] tasks = Catalog.Select(def => DiscoverSingleAsync(def, pathDirs, probeVersions, effectiveTimeout, gate, ct)).ToArray();
        InstalledToolItem[] results = await Task.WhenAll(tasks).ConfigureAwait(false);
        return results;
    }

    public static string ExportToJson(IReadOnlyList<InstalledToolItem> tools) =>
        JsonSerializer.Serialize(tools, JsonOptions);

    private static async Task<InstalledToolItem> DiscoverSingleAsync(
        ToolDefinition def,
        IReadOnlyList<string> pathDirs,
        bool probeVersions,
        int probeTimeoutMs,
        SemaphoreSlim gate,
        CancellationToken ct)
    {
        string? resolved = ResolveExecutablePath(def, pathDirs);
        if (string.IsNullOrEmpty(resolved))
        {
            return new InstalledToolItem(
                Name: def.Name,
                Found: false,
                ExecutablePath: string.Empty,
                VersionSummary: "Not found",
                Category: def.Category,
                DisplayName: def.DisplayName);
        }

        if (!probeVersions)
        {
            return new InstalledToolItem(
                Name: def.Name,
                Found: true,
                ExecutablePath: resolved,
                VersionSummary: "Installed",
                Category: def.Category,
                DisplayName: def.DisplayName);
        }

        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            string version = await ProbeVersionAsync(resolved, def.VersionArgs, probeTimeoutMs, ct).ConfigureAwait(false);
            return new InstalledToolItem(
                Name: def.Name,
                Found: true,
                ExecutablePath: resolved,
                VersionSummary: string.IsNullOrWhiteSpace(version) ? "Installed" : version,
                Category: def.Category,
                DisplayName: def.DisplayName);
        }
        finally
        {
            gate.Release();
        }
    }

    private static string? ResolveExecutablePath(ToolDefinition def, IReadOnlyList<string> pathDirs)
    {
        // 1. Search PATH directories first
        foreach (string dir in pathDirs)
        {
            foreach (string exeName in def.ExecutableNames)
            {
                string candidate = Path.Combine(dir, exeName);
                if (IsUsableExecutable(candidate, def.Name))
                {
                    return candidate;
                }
            }
        }

        // 2. Fall back to well-known Windows installation directories
        try
        {
            foreach (string wellKnown in def.WellKnownPathsFactory())
            {
                if (!string.IsNullOrWhiteSpace(wellKnown) && IsUsableExecutable(wellKnown, def.Name))
                {
                    return wellKnown;
                }
            }
        }
        catch
        {
            // Ignore directory enumeration failures.
        }

        return null;
    }

    private static bool IsUsableExecutable(string path, string toolName)
    {
        try
        {
            if (!File.Exists(path))
            {
                return false;
            }

            // Skip Microsoft Store 0-byte AppExecutionAlias stub for python.exe so real Python installs aren't shadowed.
            if (toolName.Equals("python", StringComparison.OrdinalIgnoreCase) &&
                path.Contains(@"\Microsoft\WindowsApps\", StringComparison.OrdinalIgnoreCase))
            {
                var info = new FileInfo(path);
                if (info.Length == 0)
                {
                    return false;
                }
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static IReadOnlyList<string> GetSearchPathDirectories()
    {
        var dirs = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddFromRaw(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return;
            foreach (string part in raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string clean = Environment.ExpandEnvironmentVariables(part.Trim('"')).TrimEnd('\\');
                if (!string.IsNullOrWhiteSpace(clean) && seen.Add(clean) && Directory.Exists(clean))
                {
                    dirs.Add(clean);
                }
            }
        }

        AddFromRaw(Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Process));
        try { AddFromRaw(Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User)); } catch { }
        try { AddFromRaw(Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine)); } catch { }

        return dirs;
    }

    private static async Task<string> ProbeVersionAsync(
        string executablePath,
        string versionArgs,
        int timeoutMs,
        CancellationToken ct)
    {
        Process? proc = null;
        try
        {
            bool isBatchScript = executablePath.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) ||
                                 executablePath.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);

            var psi = new ProcessStartInfo
            {
                FileName = isBatchScript ? "cmd.exe" : executablePath,
                Arguments = isBatchScript ? $"/c \"\"{executablePath}\" {versionArgs}\"" : versionArgs,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true
            };

            proc = Process.Start(psi);
            if (proc is null)
            {
                return "Installed";
            }

            try
            {
                proc.StandardInput.Close();
            }
            catch
            {
                // Ignore stdin close issues.
            }

            Task<string> stdOutTask = proc.StandardOutput.ReadToEndAsync();
            Task<string> stdErrTask = proc.StandardError.ReadToEndAsync();

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeoutMs);

            try
            {
                await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                TryKillProcessTree(proc);
                if (ct.IsCancellationRequested)
                {
                    return "Cancelled";
                }
                return "Installed (version probe timed out)";
            }

            string stdout = await SafeAwaitTextAsync(stdOutTask).ConfigureAwait(false);
            string stderr = await SafeAwaitTextAsync(stdErrTask).ConfigureAwait(false);

            string summary = ExtractFirstMeaningfulLine(stdout);
            if (string.IsNullOrWhiteSpace(summary))
            {
                summary = ExtractFirstMeaningfulLine(stderr);
            }

            return string.IsNullOrWhiteSpace(summary) ? "Installed" : summary;
        }
        catch (OperationCanceledException)
        {
            TryKillProcessTree(proc);
            return "Cancelled";
        }
        catch
        {
            TryKillProcessTree(proc);
            return "Installed";
        }
        finally
        {
            proc?.Dispose();
        }
    }

    private static async Task<string> SafeAwaitTextAsync(Task<string> task)
    {
        try
        {
            Task completed = await Task.WhenAny(task, Task.Delay(250)).ConfigureAwait(false);
            return completed == task ? await task.ConfigureAwait(false) : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static void TryKillProcessTree(Process? proc)
    {
        if (proc is null) return;
        try
        {
            if (!proc.HasExited)
            {
                proc.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Ignore race if process already exited.
        }
    }

    public static string ExtractFirstMeaningfulLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        string[] lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        foreach (string rawLine in lines)
        {
            string line = rawLine.Trim();
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            // Skip common copyright banner lines if another meaningful line exists
            if (line.StartsWith("Copyright ", StringComparison.OrdinalIgnoreCase) && lines.Length > 1)
            {
                continue;
            }

            return line.Length > 110 ? line[..110] + "…" : line;
        }

        return string.Empty;
    }

    private static IReadOnlyList<ToolDefinition> BuildCatalog()
    {
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string system32 = Environment.GetFolderPath(Environment.SpecialFolder.System);

        return
        [
            new ToolDefinition(
                "dotnet", ".NET SDK", ".NET & Build",
                ["dotnet.exe"], "--version",
                () => [Path.Combine(programFiles, "dotnet", "dotnet.exe")]),

            new ToolDefinition(
                "msbuild", "MSBuild", ".NET & Build",
                ["MSBuild.exe", "msbuild.exe"], "-version -nologo",
                () => EnumerateVisualStudioMsBuildPaths(programFiles, programFilesX86)),

            new ToolDefinition(
                "cmake", "CMake", ".NET & Build",
                ["cmake.exe"], "--version",
                () => [
                    Path.Combine(programFiles, "CMake", "bin", "cmake.exe"),
                    Path.Combine(programFilesX86, "CMake", "bin", "cmake.exe")
                ]),

            new ToolDefinition(
                "git", "Git", "VCS & Containers",
                ["git.exe"], "--version",
                () => [
                    Path.Combine(programFiles, "Git", "cmd", "git.exe"),
                    Path.Combine(programFiles, "Git", "bin", "git.exe"),
                    Path.Combine(localAppData, "Programs", "Git", "cmd", "git.exe")
                ]),

            new ToolDefinition(
                "docker", "Docker CLI", "VCS & Containers",
                ["docker.exe"], "--version",
                () => [Path.Combine(programFiles, "Docker", "Docker", "resources", "bin", "docker.exe")]),

            new ToolDefinition(
                "python", "Python", "Runtimes",
                ["python.exe", "python3.exe"], "--version",
                () => EnumeratePythonPaths(localAppData, programFiles)),

            new ToolDefinition(
                "node", "Node.js", "Runtimes",
                ["node.exe"], "--version",
                () => [
                    Path.Combine(programFiles, "nodejs", "node.exe"),
                    Path.Combine(localAppData, "Programs", "nodejs", "node.exe")
                ]),

            new ToolDefinition(
                "npm", "npm", "Runtimes",
                ["npm.cmd", "npm.exe"], "--version",
                () => [
                    Path.Combine(programFiles, "nodejs", "npm.cmd"),
                    Path.Combine(localAppData, "Programs", "nodejs", "npm.cmd")
                ]),

            new ToolDefinition(
                "java", "Java (JDK/JRE)", "Runtimes",
                ["java.exe"], "-version",
                () => EnumerateJavaPaths(programFiles)),

            new ToolDefinition(
                "rustc", "Rust Compiler (rustc)", "Runtimes",
                ["rustc.exe"], "--version",
                () => [Path.Combine(userProfile, ".cargo", "bin", "rustc.exe")]),

            new ToolDefinition(
                "cargo", "Cargo", "Runtimes",
                ["cargo.exe"], "--version",
                () => [Path.Combine(userProfile, ".cargo", "bin", "cargo.exe")]),

            new ToolDefinition(
                "go", "Go", "Runtimes",
                ["go.exe"], "version",
                () => [
                    Path.Combine(programFiles, "Go", "bin", "go.exe"),
                    @"C:\Go\bin\go.exe"
                ]),

            new ToolDefinition(
                "pwsh", "PowerShell 7 (pwsh)", "Shells & Editors",
                ["pwsh.exe"], "--version",
                () => [
                    Path.Combine(programFiles, "PowerShell", "7", "pwsh.exe"),
                    Path.Combine(programFiles, "PowerShell", "7-preview", "pwsh.exe")
                ]),

            new ToolDefinition(
                "powershell", "Windows PowerShell", "Shells & Editors",
                ["powershell.exe"], "-NoProfile -Command \"$PSVersionTable.PSVersion.ToString()\"",
                () => [Path.Combine(system32, "WindowsPowerShell", "v1.0", "powershell.exe")]),

            new ToolDefinition(
                "code", "Visual Studio Code", "Shells & Editors",
                ["code.cmd", "code.exe"], "--version",
                () => [
                    Path.Combine(localAppData, "Programs", "Microsoft VS Code", "bin", "code.cmd"),
                    Path.Combine(programFiles, "Microsoft VS Code", "bin", "code.cmd")
                ]),

            new ToolDefinition(
                "winget", "Windows Package Manager (winget)", "CLI Utilities",
                ["winget.exe"], "--version",
                () => [Path.Combine(localAppData, "Microsoft", "WindowsApps", "winget.exe")]),

            new ToolDefinition(
                "sqlite3", "SQLite CLI", "CLI Utilities",
                ["sqlite3.exe"], "--version",
                () => [
                    @"C:\sqlite\sqlite3.exe",
                    Path.Combine(programFiles, "SQLite", "sqlite3.exe")
                ]),

            new ToolDefinition(
                "curl", "cURL", "CLI Utilities",
                ["curl.exe"], "--version",
                () => [Path.Combine(system32, "curl.exe")]),

            new ToolDefinition(
                "ssh", "OpenSSH Client", "CLI Utilities",
                ["ssh.exe"], "-V",
                () => [Path.Combine(system32, "OpenSSH", "ssh.exe")]),

            new ToolDefinition(
                "ffmpeg", "FFmpeg", "CLI Utilities",
                ["ffmpeg.exe"], "-version",
                () => [
                    @"C:\ffmpeg\bin\ffmpeg.exe",
                    Path.Combine(programFiles, "ffmpeg", "bin", "ffmpeg.exe")
                ])
        ];
    }

    private static IEnumerable<string> EnumerateVisualStudioMsBuildPaths(string programFiles, string programFilesX86)
    {
        string[] roots =
        [
            Path.Combine(programFiles, "Microsoft Visual Studio"),
            Path.Combine(programFilesX86, "Microsoft Visual Studio")
        ];
        string[] years = ["2022", "2019", "18"];
        string[] editions = ["Enterprise", "Professional", "Community", "BuildTools", "Preview"];

        foreach (string root in roots)
        {
            foreach (string year in years)
            {
                foreach (string edition in editions)
                {
                    yield return Path.Combine(root, year, edition, "MSBuild", "Current", "Bin", "MSBuild.exe");
                    yield return Path.Combine(root, year, edition, "MSBuild", "Current", "Bin", "amd64", "MSBuild.exe");
                }
            }
        }
    }

    private static IEnumerable<string> EnumeratePythonPaths(string localAppData, string programFiles)
    {
        string[] parents =
        [
            Path.Combine(localAppData, "Programs", "Python"),
            programFiles
        ];

        foreach (string parent in parents)
        {
            if (!Directory.Exists(parent)) continue;
            string[] dirs;
            try
            {
                dirs = Directory.GetDirectories(parent, "Python3*");
                Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);
                Array.Reverse(dirs);
            }
            catch
            {
                continue;
            }

            foreach (string dir in dirs)
            {
                yield return Path.Combine(dir, "python.exe");
            }
        }
    }

    private static IEnumerable<string> EnumerateJavaPaths(string programFiles)
    {
        string? javaHome = Environment.GetEnvironmentVariable("JAVA_HOME");
        if (!string.IsNullOrWhiteSpace(javaHome))
        {
            yield return Path.Combine(javaHome.Trim('"'), "bin", "java.exe");
        }

        string[] vendorRoots =
        [
            Path.Combine(programFiles, "Java"),
            Path.Combine(programFiles, "Eclipse Adoptium"),
            Path.Combine(programFiles, "Microsoft")
        ];

        foreach (string root in vendorRoots)
        {
            if (!Directory.Exists(root)) continue;
            string[] dirs;
            try
            {
                dirs = Directory.GetDirectories(root, "jdk*");
                Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);
                Array.Reverse(dirs);
            }
            catch
            {
                continue;
            }

            foreach (string dir in dirs)
            {
                yield return Path.Combine(dir, "bin", "java.exe");
            }
        }
    }
}
