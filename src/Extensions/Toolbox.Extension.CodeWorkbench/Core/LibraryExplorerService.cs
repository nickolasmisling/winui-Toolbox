using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace Toolbox.Extension.CodeWorkbench.Core;

/// <summary>
/// Discovers installed libraries and project references across .NET (NuGet global cache &amp; .csproj),
/// Python (<c>site-packages\*.dist-info\METADATA</c>), and Node.js (<c>node_modules\*\package.json</c>).
/// </summary>
public sealed class LibraryExplorerService
{
    private static readonly HashSet<string> SkippedScanDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "obj", ".git", ".vs", "artifacts", "__pycache__", "node_modules"
    };

    public Task<IReadOnlyList<LibraryPackageItem>> ScanAllAsync(
        string? workspaceDirectory = null,
        LibraryRuntime? runtimeFilter = null,
        CancellationToken cancellationToken = default)
    {
        return Task.Run<IReadOnlyList<LibraryPackageItem>>(() =>
        {
            var results = new List<LibraryPackageItem>();

            if (runtimeFilter is null or LibraryRuntime.DotNet)
            {
                ScanDotNetPackages(workspaceDirectory, results, cancellationToken);
            }

            if (runtimeFilter is null or LibraryRuntime.Python)
            {
                ScanPythonPackages(workspaceDirectory, results, cancellationToken);
            }

            if (runtimeFilter is null or LibraryRuntime.Node)
            {
                ScanNodePackages(workspaceDirectory, results, cancellationToken);
            }

            return results
                .GroupBy(p => $"{p.Runtime}|{p.Name.ToLowerInvariant()}|{p.Version.ToLowerInvariant()}|{p.Source}", StringComparer.Ordinal)
                .Select(g => g.First())
                .OrderBy(p => p.Runtime)
                .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .ThenByDescending(p => p.Version, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }, cancellationToken);
    }

    public IReadOnlyList<LibraryPackageItem> ScanDotNet(string? workspaceDirectory = null)
    {
        var results = new List<LibraryPackageItem>();
        ScanDotNetPackages(workspaceDirectory, results, CancellationToken.None);
        return results
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public IReadOnlyList<LibraryPackageItem> ScanPython(string? workspaceDirectory = null)
    {
        var results = new List<LibraryPackageItem>();
        ScanPythonPackages(workspaceDirectory, results, CancellationToken.None);
        return results
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public IReadOnlyList<LibraryPackageItem> ScanNode(string? workspaceDirectory = null)
    {
        var results = new List<LibraryPackageItem>();
        ScanNodePackages(workspaceDirectory, results, CancellationToken.None);
        return results
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static void ScanDotNetPackages(
        string? workspaceDirectory,
        List<LibraryPackageItem> output,
        CancellationToken cancellationToken)
    {
        // 1. Scan .csproj <PackageReference> entries under workspaceDirectory
        if (!string.IsNullOrWhiteSpace(workspaceDirectory) && Directory.Exists(workspaceDirectory))
        {
            foreach (string csproj in EnumerateCsprojSafe(workspaceDirectory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    XDocument doc = XDocument.Load(csproj);
                    string projectName = Path.GetFileName(csproj);

                    foreach (XElement pkgRef in doc.Descendants().Where(e => e.Name.LocalName == "PackageReference"))
                    {
                        string name = pkgRef.Attribute("Include")?.Value?.Trim()
                                      ?? pkgRef.Attribute("Update")?.Value?.Trim()
                                      ?? string.Empty;
                        if (string.IsNullOrEmpty(name)) continue;

                        string version = pkgRef.Attribute("Version")?.Value?.Trim()
                                         ?? pkgRef.Elements().FirstOrDefault(e => e.Name.LocalName == "Version")?.Value?.Trim()
                                         ?? "(central/inherited)";

                        output.Add(new LibraryPackageItem(
                            Name: name,
                            Version: version,
                            Runtime: LibraryRuntime.DotNet,
                            Source: $"Project ({projectName})",
                            Summary: $"NuGet PackageReference declared in {projectName}",
                            Location: csproj));
                    }
                }
                catch
                {
                    // Skip unreadable project files.
                }
            }
        }

        // 2. Scan global NuGet cache (%NUGET_PACKAGES% or %UserProfile%\.nuget\packages)
        string nugetCache = Environment.GetEnvironmentVariable("NUGET_PACKAGES") ?? string.Empty;
        if (string.IsNullOrWhiteSpace(nugetCache) || !Directory.Exists(nugetCache))
        {
            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            nugetCache = Path.Combine(userProfile, ".nuget", "packages");
        }

        if (!Directory.Exists(nugetCache))
        {
            return;
        }

        IEnumerable<string> pkgDirs;
        try
        {
            pkgDirs = Directory.EnumerateDirectories(nugetCache);
        }
        catch
        {
            return;
        }

        foreach (string pkgDir in pkgDirs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string pkgFolderName = Path.GetFileName(pkgDir);
            if (string.IsNullOrWhiteSpace(pkgFolderName) || pkgFolderName.StartsWith('.'))
            {
                continue;
            }

            List<string> versionDirs;
            try
            {
                versionDirs = Directory.EnumerateDirectories(pkgDir)
                    .OrderByDescending(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            catch
            {
                continue;
            }

            if (versionDirs.Count == 0)
            {
                continue;
            }

            // Pick latest installed version (and note count if multiple versions cached)
            string latestDir = versionDirs[0];
            string version = Path.GetFileName(latestDir);
            (string displayName, string summary) = TryReadNuspecMetadata(latestDir, pkgFolderName);

            if (versionDirs.Count > 1)
            {
                summary = string.IsNullOrWhiteSpace(summary)
                    ? $"{versionDirs.Count} cached versions in global NuGet store"
                    : $"{summary} ({versionDirs.Count} versions cached)";
            }

            output.Add(new LibraryPackageItem(
                Name: displayName,
                Version: version,
                Runtime: LibraryRuntime.DotNet,
                Source: "NuGet Global Cache",
                Summary: summary,
                Location: latestDir));
        }
    }

    private static (string Name, string Summary) TryReadNuspecMetadata(string versionDir, string fallbackName)
    {
        try
        {
            string? nuspec = Directory.EnumerateFiles(versionDir, "*.nuspec", SearchOption.TopDirectoryOnly).FirstOrDefault();
            if (nuspec is null)
            {
                return (fallbackName, "Cached NuGet package");
            }

            XDocument doc = XDocument.Load(nuspec);
            XElement? metadata = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "metadata");
            if (metadata is null)
            {
                return (fallbackName, "Cached NuGet package");
            }

            string id = metadata.Elements().FirstOrDefault(e => e.Name.LocalName == "id")?.Value?.Trim() ?? fallbackName;
            string desc = metadata.Elements().FirstOrDefault(e => e.Name.LocalName == "description")?.Value?.Trim()
                          ?? metadata.Elements().FirstOrDefault(e => e.Name.LocalName == "summary")?.Value?.Trim()
                          ?? "Cached NuGet package";

            string singleLine = CollapseWhitespace(desc, 160);
            return (string.IsNullOrWhiteSpace(id) ? fallbackName : id, singleLine);
        }
        catch
        {
            return (fallbackName, "Cached NuGet package");
        }
    }

    private static void ScanPythonPackages(
        string? workspaceDirectory,
        List<LibraryPackageItem> output,
        CancellationToken cancellationToken)
    {
        var sitePackagesDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Workspace virtual environments
        if (!string.IsNullOrWhiteSpace(workspaceDirectory) && Directory.Exists(workspaceDirectory))
        {
            TryAddExistingDir(sitePackagesDirs, Path.Combine(workspaceDirectory, ".venv", "Lib", "site-packages"));
            TryAddExistingDir(sitePackagesDirs, Path.Combine(workspaceDirectory, "venv", "Lib", "site-packages"));
            TryAddExistingDir(sitePackagesDirs, Path.Combine(workspaceDirectory, "env", "Lib", "site-packages"));
        }

        // Python installations discovered from PATH
        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (string rawDir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                string dir = rawDir.Trim().Trim('"');
                if (string.IsNullOrEmpty(dir) || dir.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase)) continue;

                if (File.Exists(Path.Combine(dir, "python.exe")))
                {
                    TryAddExistingDir(sitePackagesDirs, Path.Combine(dir, "Lib", "site-packages"));
                }
            }
        }

        // Common Windows Python install locations
        ScanPythonInstallRoots(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Python"), sitePackagesDirs);
        ScanPythonInstallRoots(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), sitePackagesDirs);
        ScanPythonUserSitePackages(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Python"), sitePackagesDirs);

        foreach (string siteDir in sitePackagesDirs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string sourceLabel = siteDir.Contains(".venv", StringComparison.OrdinalIgnoreCase) ||
                                 siteDir.Contains("\\venv\\", StringComparison.OrdinalIgnoreCase)
                ? "Python VirtualEnv"
                : "Python site-packages";

            IEnumerable<string> distInfos;
            try
            {
                distInfos = Directory.EnumerateDirectories(siteDir, "*.dist-info", SearchOption.TopDirectoryOnly);
            }
            catch
            {
                continue;
            }

            foreach (string distInfo in distInfos)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string metadataFile = Path.Combine(distInfo, "METADATA");
                if (!File.Exists(metadataFile))
                {
                    continue;
                }

                LibraryPackageItem? pkg = ParsePythonDistInfoMetadata(metadataFile, distInfo, sourceLabel);
                if (pkg is not null)
                {
                    output.Add(pkg);
                }
            }
        }
    }

    /// <summary>
    /// Parses a Python <c>*.dist-info\METADATA</c> file header block (Name, Version, Summary, License).
    /// </summary>
    public static LibraryPackageItem? ParsePythonDistInfoMetadata(
        string metadataFilePath,
        string location,
        string sourceLabel = "Python site-packages")
    {
        try
        {
            string? name = null;
            string? version = null;
            string? summary = null;
            string? license = null;

            using var reader = new StreamReader(metadataFilePath);
            while (reader.ReadLine() is { } line)
            {
                // RFC 822 header terminates at first empty line
                if (line.Length == 0)
                {
                    break;
                }

                int colon = line.IndexOf(':');
                if (colon <= 0) continue;

                string key = line[..colon].Trim();
                string val = line[(colon + 1)..].Trim();

                if (key.Equals("Name", StringComparison.OrdinalIgnoreCase) && name is null)
                {
                    name = val;
                }
                else if (key.Equals("Version", StringComparison.OrdinalIgnoreCase) && version is null)
                {
                    version = val;
                }
                else if (key.Equals("Summary", StringComparison.OrdinalIgnoreCase) && summary is null)
                {
                    summary = val;
                }
                else if (key.Equals("License", StringComparison.OrdinalIgnoreCase) && license is null && val.Length <= 48 && !string.Equals(val, "UNKNOWN", StringComparison.OrdinalIgnoreCase))
                {
                    license = val;
                }
            }

            if (string.IsNullOrWhiteSpace(name))
            {
                return null;
            }

            string desc = string.IsNullOrWhiteSpace(summary) || summary.Equals("UNKNOWN", StringComparison.OrdinalIgnoreCase)
                ? "Python distribution package"
                : CollapseWhitespace(summary, 150);

            if (!string.IsNullOrWhiteSpace(license))
            {
                desc = $"{desc} [{license}]";
            }

            return new LibraryPackageItem(
                Name: name,
                Version: version ?? "0.0.0",
                Runtime: LibraryRuntime.Python,
                Source: sourceLabel,
                Summary: desc,
                Location: location);
        }
        catch
        {
            return null;
        }
    }

    private static void ScanNodePackages(
        string? workspaceDirectory,
        List<LibraryPackageItem> output,
        CancellationToken cancellationToken)
    {
        var nodeModulesRoots = new List<(string Path, string Source)>();

        if (!string.IsNullOrWhiteSpace(workspaceDirectory) && Directory.Exists(workspaceDirectory))
        {
            string localNodeModules = Path.Combine(workspaceDirectory, "node_modules");
            if (Directory.Exists(localNodeModules))
            {
                nodeModulesRoots.Add((localNodeModules, "Workspace node_modules"));
            }
        }

        string globalNpm = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm", "node_modules");
        if (Directory.Exists(globalNpm))
        {
            nodeModulesRoots.Add((globalNpm, "Global npm"));
        }

        string programFilesNode = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs", "node_modules");
        if (Directory.Exists(programFilesNode))
        {
            nodeModulesRoots.Add((programFilesNode, "Node.js Bundled"));
        }

        foreach ((string root, string source) in nodeModulesRoots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IEnumerable<string> topDirs;
            try
            {
                topDirs = Directory.EnumerateDirectories(root);
            }
            catch
            {
                continue;
            }

            foreach (string dir in topDirs)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string dirName = Path.GetFileName(dir);
                if (dirName.StartsWith('.')) continue;

                if (dirName.StartsWith('@'))
                {
                    // Scoped packages (@scope/pkg)
                    IEnumerable<string> scopedDirs;
                    try { scopedDirs = Directory.EnumerateDirectories(dir); }
                    catch { continue; }

                    foreach (string scoped in scopedDirs)
                    {
                        LibraryPackageItem? pkg = TryReadNodePackageJson(scoped, source);
                        if (pkg is not null) output.Add(pkg);
                    }
                }
                else
                {
                    LibraryPackageItem? pkg = TryReadNodePackageJson(dir, source);
                    if (pkg is not null) output.Add(pkg);
                }
            }
        }
    }

    public static LibraryPackageItem? TryReadNodePackageJson(string packageDir, string sourceLabel = "node_modules")
    {
        string pkgJson = Path.Combine(packageDir, "package.json");
        if (!File.Exists(pkgJson))
        {
            return null;
        }

        try
        {
            using FileStream fs = File.OpenRead(pkgJson);
            using JsonDocument doc = JsonDocument.Parse(fs);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            string? name = root.TryGetProperty("name", out JsonElement nEl) && nEl.ValueKind == JsonValueKind.String
                ? nEl.GetString()
                : Path.GetFileName(packageDir);
            if (string.IsNullOrWhiteSpace(name))
            {
                return null;
            }

            string version = root.TryGetProperty("version", out JsonElement vEl) && vEl.ValueKind == JsonValueKind.String
                ? vEl.GetString() ?? "0.0.0"
                : "0.0.0";

            string description = root.TryGetProperty("description", out JsonElement dEl) && dEl.ValueKind == JsonValueKind.String
                ? CollapseWhitespace(dEl.GetString() ?? string.Empty, 150)
                : "Node.js package";

            if (root.TryGetProperty("license", out JsonElement lEl) && lEl.ValueKind == JsonValueKind.String)
            {
                string? lic = lEl.GetString();
                if (!string.IsNullOrWhiteSpace(lic))
                {
                    description = $"{description} [{lic}]";
                }
            }

            return new LibraryPackageItem(
                Name: name,
                Version: version,
                Runtime: LibraryRuntime.Node,
                Source: sourceLabel,
                Summary: description,
                Location: packageDir);
        }
        catch
        {
            return null;
        }
    }

    private static IEnumerable<string> EnumerateCsprojSafe(string rootDir)
    {
        var stack = new Stack<string>();
        stack.Push(rootDir);

        while (stack.Count > 0)
        {
            string current = stack.Pop();
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(current, "*.csproj", SearchOption.TopDirectoryOnly); }
            catch { continue; }

            foreach (string f in files) yield return f;

            IEnumerable<string> subDirs;
            try { subDirs = Directory.EnumerateDirectories(current); }
            catch { continue; }

            foreach (string sub in subDirs)
            {
                if (!SkippedScanDirs.Contains(Path.GetFileName(sub)))
                {
                    stack.Push(sub);
                }
            }
        }
    }

    private static void ScanPythonInstallRoots(string parentDir, HashSet<string> target)
    {
        if (!Directory.Exists(parentDir)) return;
        try
        {
            foreach (string dir in Directory.EnumerateDirectories(parentDir, "Python*", SearchOption.TopDirectoryOnly))
            {
                TryAddExistingDir(target, Path.Combine(dir, "Lib", "site-packages"));
            }
        }
        catch
        {
            // Ignore permission issues.
        }
    }

    private static void ScanPythonUserSitePackages(string appDataPythonDir, HashSet<string> target)
    {
        if (!Directory.Exists(appDataPythonDir)) return;
        try
        {
            foreach (string dir in Directory.EnumerateDirectories(appDataPythonDir, "Python*", SearchOption.TopDirectoryOnly))
            {
                TryAddExistingDir(target, Path.Combine(dir, "site-packages"));
            }
        }
        catch
        {
            // Ignore permission issues.
        }
    }

    private static void TryAddExistingDir(HashSet<string> target, string path)
    {
        if (Directory.Exists(path))
        {
            target.Add(path);
        }
    }

    private static string CollapseWhitespace(string text, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        string single = string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return single.Length <= maxLength ? single : single[..(maxLength - 1)] + "…";
    }
}
