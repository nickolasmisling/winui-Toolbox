using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using Toolbox.Contracts;

namespace Toolbox.App.Services;

public sealed record ExtensionPackageResult(
    bool Success,
    ExtensionManifest? Manifest = null,
    string? TargetPath = null,
    int FileCount = 0,
    string? ErrorMessage = null);

/// <summary>
/// VS Code-style portable <c>.tbx</c> / <c>.zip</c> extension packager, validator,
/// Zip-Slip-safe hot-installer, and user-extension uninstaller.
/// </summary>
public sealed class ExtensionPackageService
{
    private static readonly JsonSerializerOptions ManifestJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private readonly string _userExtensionsRoot;

    public ExtensionPackageService(string? userExtensionsRoot = null)
    {
        _userExtensionsRoot = Path.GetFullPath(
            string.IsNullOrWhiteSpace(userExtensionsRoot)
                ? DefaultUserExtensionsRoot
                : userExtensionsRoot);
    }

    public static string DefaultUserExtensionsRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "WinUIToolbox",
        "extensions");

    public string UserExtensionsRoot => _userExtensionsRoot;

    /// <summary>
    /// Exports an extension directory (<c>extension.json</c>, DLLs, private deps, <c>runtimes/</c>)
    /// into a portable <c>.tbx</c> (ZIP) archive.
    /// </summary>
    public ExtensionPackageResult ExportExtensionPackage(string extensionDirectory, string outputArchivePath)
    {
        if (string.IsNullOrWhiteSpace(extensionDirectory) || !Directory.Exists(extensionDirectory))
        {
            return new ExtensionPackageResult(false, ErrorMessage: "Extension directory does not exist.");
        }

        if (string.IsNullOrWhiteSpace(outputArchivePath))
        {
            return new ExtensionPackageResult(false, ErrorMessage: "Output archive path is required.");
        }

        var manifestPath = Path.Combine(extensionDirectory, "extension.json");
        if (!File.Exists(manifestPath))
        {
            return new ExtensionPackageResult(false, ErrorMessage: "Extension directory does not contain extension.json.");
        }

        ExtensionManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<ExtensionManifest>(File.ReadAllText(manifestPath), ManifestJsonOptions);
            var validationError = ValidateManifest(manifest);
            if (validationError is not null)
            {
                return new ExtensionPackageResult(false, ErrorMessage: validationError);
            }
        }
        catch (Exception ex)
        {
            return new ExtensionPackageResult(false, ErrorMessage: $"Invalid extension.json: {ex.Message}");
        }

        try
        {
            var fullOutput = Path.GetFullPath(outputArchivePath);
            var parentDir = Path.GetDirectoryName(fullOutput);
            if (!string.IsNullOrEmpty(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            var tempArchive = fullOutput + $".{Guid.NewGuid():N}.tmp";
            var fileCount = 0;

            try
            {
                var baseDirFull = Path.GetFullPath(extensionDirectory);
                using (var archive = ZipFile.Open(tempArchive, ZipArchiveMode.Create))
                {
                    foreach (var file in Directory.EnumerateFiles(baseDirFull, "*", SearchOption.AllDirectories))
                    {
                        var relative = Path.GetRelativePath(baseDirFull, file).Replace('\\', '/');
                        archive.CreateEntryFromFile(file, relative, CompressionLevel.Optimal);
                        fileCount++;
                    }
                }

                File.Move(tempArchive, fullOutput, overwrite: true);
            }
            finally
            {
                if (File.Exists(tempArchive))
                {
                    try { File.Delete(tempArchive); } catch { }
                }
            }

            return new ExtensionPackageResult(true, manifest, fullOutput, fileCount);
        }
        catch (Exception ex)
        {
            return new ExtensionPackageResult(false, ErrorMessage: $"Failed to export extension package: {ex.Message}");
        }
    }

    /// <summary>
    /// Validates a <c>.tbx</c> / <c>.zip</c> extension archive and extracts it safely with
    /// Zip-Slip path traversal protection into <c>%LocalAppData%\WinUIToolbox\extensions\&lt;id&gt;\</c>.
    /// </summary>
    public ExtensionPackageResult InstallExtensionPackage(string archivePath, bool overwriteExisting = true)
    {
        if (string.IsNullOrWhiteSpace(archivePath) || !File.Exists(archivePath))
        {
            return new ExtensionPackageResult(false, ErrorMessage: "Package file does not exist.");
        }

        string? stagingDir = null;
        try
        {
            using var archive = ZipFile.OpenRead(archivePath);

            // 1. Validate all raw entry names for path traversal BEFORE extracting anything
            foreach (var entry in archive.Entries)
            {
                if (IsUnsafeZipEntryPath(entry.FullName))
                {
                    return new ExtensionPackageResult(
                        false,
                        ErrorMessage: $"Blocked unsafe path traversal (Zip-Slip) entry in package: '{entry.FullName}'.");
                }
            }

            // 2. Locate extension.json (either at root or inside a single top-level folder)
            var (manifestEntry, rootPrefix) = FindManifestEntry(archive);
            if (manifestEntry is null)
            {
                return new ExtensionPackageResult(
                    false,
                    ErrorMessage: "Package does not contain a valid extension.json at archive root or top-level folder.");
            }

            ExtensionManifest? manifest;
            using (var reader = new StreamReader(manifestEntry.Open()))
            {
                manifest = JsonSerializer.Deserialize<ExtensionManifest>(reader.ReadToEnd(), ManifestJsonOptions);
            }

            var validationError = ValidateManifest(manifest);
            if (validationError is not null)
            {
                return new ExtensionPackageResult(false, ErrorMessage: validationError);
            }

            // Verify entry assembly exists inside the archive
            var expectedAsmEntry = (rootPrefix + manifest!.EntryAssembly).Replace('\\', '/');
            var hasEntryAssembly = archive.Entries.Any(e =>
                string.Equals(e.FullName.Replace('\\', '/'), expectedAsmEntry, StringComparison.OrdinalIgnoreCase));
            if (!hasEntryAssembly)
            {
                return new ExtensionPackageResult(
                    false,
                    ErrorMessage: $"Package manifest references entry assembly '{manifest.EntryAssembly}', which was not found in the archive.");
            }

            var folderName = SanitizeFolderName(manifest.Id);
            Directory.CreateDirectory(_userExtensionsRoot);

            var finalInstallDir = Path.GetFullPath(Path.Combine(_userExtensionsRoot, folderName));
            if (!IsPathInsideDirectory(finalInstallDir, _userExtensionsRoot))
            {
                return new ExtensionPackageResult(false, ErrorMessage: "Resolved install directory escapes user extensions root.");
            }

            if (Directory.Exists(finalInstallDir) && !overwriteExisting)
            {
                return new ExtensionPackageResult(false, ErrorMessage: $"Extension '{manifest.Id}' is already installed at '{finalInstallDir}'.");
            }

            stagingDir = Path.GetFullPath(Path.Combine(_userExtensionsRoot, $".staging_{folderName}_{Guid.NewGuid():N}"));
            Directory.CreateDirectory(stagingDir);

            var extractedCount = 0;
            foreach (var entry in archive.Entries)
            {
                var normalized = entry.FullName.Replace('\\', '/');
                if (!string.IsNullOrEmpty(rootPrefix))
                {
                    if (!normalized.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    normalized = normalized[rootPrefix.Length..];
                }

                if (string.IsNullOrWhiteSpace(normalized) || normalized.EndsWith('/'))
                {
                    continue;
                }

                var relativeOsPath = normalized.Replace('/', Path.DirectorySeparatorChar);
                var destinationPath = Path.GetFullPath(Path.Combine(stagingDir, relativeOsPath));

                if (!IsPathInsideDirectory(destinationPath, stagingDir))
                {
                    return new ExtensionPackageResult(
                        false,
                        ErrorMessage: $"Blocked path traversal (Zip-Slip) entry during extraction: '{entry.FullName}'.");
                }

                var destParent = Path.GetDirectoryName(destinationPath);
                if (!string.IsNullOrEmpty(destParent))
                {
                    Directory.CreateDirectory(destParent);
                }

                entry.ExtractToFile(destinationPath, overwrite: true);
                extractedCount++;
            }

            if (Directory.Exists(finalInstallDir))
            {
                Directory.Delete(finalInstallDir, recursive: true);
            }

            Directory.Move(stagingDir, finalInstallDir);
            stagingDir = null;

            return new ExtensionPackageResult(true, manifest, finalInstallDir, extractedCount);
        }
        catch (InvalidDataException ex)
        {
            return new ExtensionPackageResult(false, ErrorMessage: $"Archive is not a valid .tbx/.zip package: {ex.Message}");
        }
        catch (Exception ex)
        {
            return new ExtensionPackageResult(false, ErrorMessage: $"Failed to install extension package: {ex.Message}");
        }
        finally
        {
            if (stagingDir is not null && Directory.Exists(stagingDir))
            {
                try { Directory.Delete(stagingDir, recursive: true); } catch { }
            }
        }
    }

    public bool IsUserInstalledExtension(string? extensionDirectory)
    {
        if (string.IsNullOrWhiteSpace(extensionDirectory))
        {
            return false;
        }

        try
        {
            return IsPathInsideDirectory(Path.GetFullPath(extensionDirectory), _userExtensionsRoot);
        }
        catch
        {
            return false;
        }
    }

    public ExtensionPackageResult UninstallUserExtension(string extensionDirectory)
    {
        if (!IsUserInstalledExtension(extensionDirectory))
        {
            return new ExtensionPackageResult(
                false,
                ErrorMessage: "Only user-installed extensions inside the LocalAppData extensions folder can be uninstalled.");
        }

        try
        {
            if (Directory.Exists(extensionDirectory))
            {
                Directory.Delete(extensionDirectory, recursive: true);
            }
            return new ExtensionPackageResult(true, TargetPath: extensionDirectory);
        }
        catch (Exception ex)
        {
            return new ExtensionPackageResult(false, ErrorMessage: $"Failed to uninstall extension: {ex.Message}");
        }
    }

    public static string SanitizeFolderName(string extensionId)
    {
        var sanitized = Regex.Replace((extensionId ?? string.Empty).Trim().ToLowerInvariant(), @"[^a-z0-9._-]+", "-")
            .Trim('-', '.');
        return string.IsNullOrEmpty(sanitized) ? "custom-extension" : sanitized;
    }

    public static bool IsUnsafeZipEntryPath(string entryFullName)
    {
        if (string.IsNullOrWhiteSpace(entryFullName))
        {
            return false;
        }

        var normalized = entryFullName.Replace('\\', '/');
        if (normalized.StartsWith('/') || normalized.StartsWith("//") || Path.IsPathRooted(entryFullName))
        {
            return true;
        }

        // Check for Windows drive letter prefixes (e.g. "C:foo")
        if (normalized.Length >= 2 && normalized[1] == ':')
        {
            return true;
        }

        var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        foreach (var seg in segments)
        {
            if (seg == "..")
            {
                return true;
            }
        }

        return false;
    }

    private static (ZipArchiveEntry? Entry, string RootPrefix) FindManifestEntry(ZipArchive archive)
    {
        // 1. Direct root extension.json
        var rootEntry = archive.Entries.FirstOrDefault(e =>
            string.Equals(e.FullName.Replace('\\', '/'), "extension.json", StringComparison.OrdinalIgnoreCase));
        if (rootEntry is not null)
        {
            return (rootEntry, string.Empty);
        }

        // 2. Single top-level directory containing extension.json (e.g. "my-ext/extension.json")
        var nestedMatches = archive.Entries
            .Where(e =>
            {
                var norm = e.FullName.Replace('\\', '/');
                var parts = norm.Split('/', StringSplitOptions.RemoveEmptyEntries);
                return parts.Length == 2 && string.Equals(parts[1], "extension.json", StringComparison.OrdinalIgnoreCase);
            })
            .ToList();

        if (nestedMatches.Count == 1)
        {
            var norm = nestedMatches[0].FullName.Replace('\\', '/');
            var prefix = norm[..(norm.IndexOf('/') + 1)];
            return (nestedMatches[0], prefix);
        }

        return (null, string.Empty);
    }

    private static string? ValidateManifest(ExtensionManifest? manifest)
    {
        if (manifest is null)
        {
            return "extension.json is empty or invalid JSON.";
        }
        if (string.IsNullOrWhiteSpace(manifest.Id))
        {
            return "extension.json is missing a valid 'id'.";
        }
        if (string.IsNullOrWhiteSpace(manifest.EntryAssembly))
        {
            return "extension.json is missing 'entryAssembly'.";
        }
        if (string.IsNullOrWhiteSpace(manifest.EntryType))
        {
            return "extension.json is missing 'entryType'.";
        }
        return null;
    }

    private static bool IsPathInsideDirectory(string fullPath, string baseDirectory)
    {
        var normalizedBase = Path.GetFullPath(baseDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        var normalizedTarget = Path.GetFullPath(fullPath);
        return normalizedTarget.StartsWith(normalizedBase, StringComparison.OrdinalIgnoreCase);
    }
}
