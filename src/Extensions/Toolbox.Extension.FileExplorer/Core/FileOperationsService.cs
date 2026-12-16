#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Toolbox.Extension.FileExplorer.Core;

public enum FileClipboardMode
{
    None = 0,
    Copy = 1,
    Cut = 2
}

public sealed record FileClipboardState(
    FileClipboardMode Mode,
    IReadOnlyList<string> Paths)
{
    public static readonly FileClipboardState Empty = new(FileClipboardMode.None, Array.Empty<string>());

    public bool HasItems => Mode != FileClipboardMode.None && Paths.Count > 0;
}

public sealed record PinnedFolderBookmark(
    string Name,
    string FullPath);

public sealed record FileHashResult(
    string FilePath,
    long SizeBytes,
    string FormattedSize,
    string Md5,
    string Sha1,
    string Sha256,
    string Sha512,
    TimeSpan Elapsed,
    string? ErrorMessage = null)
{
    public bool Success => string.IsNullOrEmpty(ErrorMessage);
}

public sealed record ArchiveOperationResult(
    string ArchivePath,
    string DestinationPath,
    int EntryCount,
    long OutputSizeBytes);

public sealed class FileOperationsService
{
    public IReadOnlyList<FileEntryItem> CopyEntries(
        IEnumerable<string> sourcePaths,
        string destinationDirectory,
        bool overwrite = false)
    {
        ArgumentNullException.ThrowIfNull(sourcePaths);
        var fullDest = ValidateDestinationDirectory(destinationDirectory);
        var created = new List<FileEntryItem>();

        foreach (var rawSource in sourcePaths)
        {
            if (string.IsNullOrWhiteSpace(rawSource))
            {
                continue;
            }

            var fullSource = FileSystemService.NormalizePath(rawSource);
            if (Directory.Exists(fullSource))
            {
                if (IsSameOrDescendantDirectory(fullSource, fullDest))
                {
                    throw new InvalidOperationException($"Cannot copy folder '{Path.GetFileName(fullSource)}' into itself.");
                }

                var targetDir = ResolveTargetPath(fullDest, Path.GetFileName(fullSource), isDirectory: true, overwrite);
                CopyDirectoryRecursive(fullSource, targetDir, overwrite);
                created.Add(FileEntryItem.FromDirectoryInfo(new DirectoryInfo(targetDir)));
            }
            else if (File.Exists(fullSource))
            {
                var targetFile = ResolveTargetPath(fullDest, Path.GetFileName(fullSource), isDirectory: false, overwrite);
                File.Copy(fullSource, targetFile, overwrite);
                created.Add(FileEntryItem.FromFileInfo(new FileInfo(targetFile)));
            }
            else
            {
                throw new FileNotFoundException($"Source path not found: {fullSource}", fullSource);
            }
        }

        return created;
    }

    public IReadOnlyList<FileEntryItem> MoveEntries(
        IEnumerable<string> sourcePaths,
        string destinationDirectory,
        bool overwrite = false)
    {
        ArgumentNullException.ThrowIfNull(sourcePaths);
        var fullDest = ValidateDestinationDirectory(destinationDirectory);
        var moved = new List<FileEntryItem>();

        foreach (var rawSource in sourcePaths)
        {
            if (string.IsNullOrWhiteSpace(rawSource))
            {
                continue;
            }

            var fullSource = FileSystemService.NormalizePath(rawSource);
            var sourceParent = Path.GetDirectoryName(fullSource);

            if (sourceParent is not null &&
                string.Equals(FileSystemService.NormalizePath(sourceParent), fullDest, StringComparison.OrdinalIgnoreCase))
            {
                // Already in destination directory; treat as no-op.
                if (Directory.Exists(fullSource))
                {
                    moved.Add(FileEntryItem.FromDirectoryInfo(new DirectoryInfo(fullSource)));
                }
                else if (File.Exists(fullSource))
                {
                    moved.Add(FileEntryItem.FromFileInfo(new FileInfo(fullSource)));
                }
                continue;
            }

            if (Directory.Exists(fullSource))
            {
                if (IsSameOrDescendantDirectory(fullSource, fullDest))
                {
                    throw new InvalidOperationException($"Cannot move folder '{Path.GetFileName(fullSource)}' into itself.");
                }

                var targetDir = ResolveTargetPath(fullDest, Path.GetFileName(fullSource), isDirectory: true, overwrite);
                MoveDirectorySafe(fullSource, targetDir, overwrite);
                moved.Add(FileEntryItem.FromDirectoryInfo(new DirectoryInfo(targetDir)));
            }
            else if (File.Exists(fullSource))
            {
                var targetFile = ResolveTargetPath(fullDest, Path.GetFileName(fullSource), isDirectory: false, overwrite);
                File.Move(fullSource, targetFile, overwrite);
                moved.Add(FileEntryItem.FromFileInfo(new FileInfo(targetFile)));
            }
            else
            {
                throw new FileNotFoundException($"Source path not found: {fullSource}", fullSource);
            }
        }

        return moved;
    }

    public ArchiveOperationResult CreateZipArchive(
        IEnumerable<string> sourcePaths,
        string destinationZipPath,
        bool overwrite = false)
    {
        ArgumentNullException.ThrowIfNull(sourcePaths);
        if (string.IsNullOrWhiteSpace(destinationZipPath))
        {
            throw new ArgumentException("Destination zip path cannot be empty.", nameof(destinationZipPath));
        }

        var fullZipPath = FileSystemService.NormalizePath(destinationZipPath);
        if (!fullZipPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            fullZipPath += ".zip";
        }

        var sources = sourcePaths
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(FileSystemService.NormalizePath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (sources.Count == 0)
        {
            throw new ArgumentException("At least one source file or folder is required.", nameof(sourcePaths));
        }

        var parentDir = Path.GetDirectoryName(fullZipPath);
        if (!string.IsNullOrWhiteSpace(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        if (File.Exists(fullZipPath))
        {
            if (!overwrite)
            {
                fullZipPath = GenerateUniquePath(fullZipPath, isDirectory: false);
            }
            else
            {
                File.Delete(fullZipPath);
            }
        }

        var entryCount = 0;

        using (var archive = ZipFile.Open(fullZipPath, ZipArchiveMode.Create))
        {
            foreach (var source in sources)
            {
                if (string.Equals(source, fullZipPath, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (File.Exists(source))
                {
                    var entryName = Path.GetFileName(source);
                    archive.CreateEntryFromFile(source, entryName, CompressionLevel.Optimal);
                    entryCount++;
                }
                else if (Directory.Exists(source))
                {
                    var rootFolderName = Path.GetFileName(source.TrimEnd('\\'));
                    if (string.IsNullOrEmpty(rootFolderName))
                    {
                        rootFolderName = "root";
                    }

                    var files = Directory.EnumerateFiles(source, "*", new EnumerationOptions
                    {
                        IgnoreInaccessible = true,
                        RecurseSubdirectories = true
                    });

                    var addedAny = false;
                    foreach (var file in files)
                    {
                        var fullFile = FileSystemService.NormalizePath(file);
                        if (string.Equals(fullFile, fullZipPath, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        var relPath = Path.GetRelativePath(source, fullFile).Replace('\\', '/');
                        var entryPath = $"{rootFolderName}/{relPath}";
                        archive.CreateEntryFromFile(fullFile, entryPath, CompressionLevel.Optimal);
                        entryCount++;
                        addedAny = true;
                    }

                    if (!addedAny)
                    {
                        archive.CreateEntry($"{rootFolderName}/");
                        entryCount++;
                    }
                }
                else
                {
                    throw new FileNotFoundException($"Source path not found: {source}", source);
                }
            }
        }

        var zipInfo = new FileInfo(fullZipPath);
        return new ArchiveOperationResult(
            ArchivePath: fullZipPath,
            DestinationPath: Path.GetDirectoryName(fullZipPath) ?? string.Empty,
            EntryCount: entryCount,
            OutputSizeBytes: zipInfo.Exists ? zipInfo.Length : 0);
    }

    public ArchiveOperationResult ExtractZipArchive(
        string zipFilePath,
        string destinationDirectory,
        bool overwrite = false)
    {
        if (string.IsNullOrWhiteSpace(zipFilePath))
        {
            throw new ArgumentException("Zip file path cannot be empty.", nameof(zipFilePath));
        }

        var fullZip = FileSystemService.NormalizePath(zipFilePath);
        if (!File.Exists(fullZip))
        {
            throw new FileNotFoundException($"Archive not found: {fullZip}", fullZip);
        }

        if (string.IsNullOrWhiteSpace(destinationDirectory))
        {
            throw new ArgumentException("Destination directory cannot be empty.", nameof(destinationDirectory));
        }

        var fullDest = FileSystemService.NormalizePath(destinationDirectory);
        Directory.CreateDirectory(fullDest);
        var destRootWithSep = fullDest.EndsWith('\\') ? fullDest : fullDest + "\\";

        var extractedCount = 0;
        long totalExtractedBytes = 0;

        using var archive = ZipFile.OpenRead(fullZip);
        foreach (var entry in archive.Entries)
        {
            var combined = Path.GetFullPath(Path.Combine(fullDest, entry.FullName));
            if (!combined.StartsWith(destRootWithSep, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"Archive entry '{entry.FullName}' attempts path traversal outside destination directory.");
            }

            if (string.IsNullOrEmpty(entry.Name))
            {
                Directory.CreateDirectory(combined);
                continue;
            }

            var entryDir = Path.GetDirectoryName(combined);
            if (!string.IsNullOrWhiteSpace(entryDir))
            {
                Directory.CreateDirectory(entryDir);
            }

            entry.ExtractToFile(combined, overwrite);
            extractedCount++;
            totalExtractedBytes += entry.Length;
        }

        return new ArchiveOperationResult(
            ArchivePath: fullZip,
            DestinationPath: fullDest,
            EntryCount: extractedCount,
            OutputSizeBytes: totalExtractedBytes);
    }

    public FileHashResult ComputeFileHashes(string filePath, CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();

        if (string.IsNullOrWhiteSpace(filePath))
        {
            return CreateHashError(string.Empty, "File path is empty.", sw.Elapsed);
        }

        string fullPath;
        try
        {
            fullPath = FileSystemService.NormalizePath(filePath);
        }
        catch (Exception ex)
        {
            return CreateHashError(filePath, $"Invalid path: {ex.Message}", sw.Elapsed);
        }

        if (!File.Exists(fullPath))
        {
            return CreateHashError(fullPath, $"File not found: {fullPath}", sw.Elapsed);
        }

        try
        {
            using var stream = new FileStream(
                fullPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                bufferSize: 81920);

            using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
            using var sha1 = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
            using var sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using var sha512 = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);

            var buffer = new byte[81920];
            long totalRead = 0;
            int read;

            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                md5.AppendData(buffer, 0, read);
                sha1.AppendData(buffer, 0, read);
                sha256.AppendData(buffer, 0, read);
                sha512.AppendData(buffer, 0, read);
                totalRead += read;
            }

            sw.Stop();
            return new FileHashResult(
                FilePath: fullPath,
                SizeBytes: totalRead,
                FormattedSize: FileEntryItem.FormatSize(totalRead),
                Md5: Convert.ToHexString(md5.GetHashAndReset()).ToLowerInvariant(),
                Sha1: Convert.ToHexString(sha1.GetHashAndReset()).ToLowerInvariant(),
                Sha256: Convert.ToHexString(sha256.GetHashAndReset()).ToLowerInvariant(),
                Sha512: Convert.ToHexString(sha512.GetHashAndReset()).ToLowerInvariant(),
                Elapsed: sw.Elapsed);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return CreateHashError(fullPath, ex.Message, sw.Elapsed);
        }
    }

    public Task<FileHashResult> ComputeFileHashesAsync(string filePath, CancellationToken cancellationToken = default)
    {
        return Task.Run(() => ComputeFileHashes(filePath, cancellationToken), cancellationToken);
    }

    public FileEntryItem SaveTextFile(string filePath, string content)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("File path cannot be empty.", nameof(filePath));
        }

        var fullPath = FileSystemService.NormalizePath(filePath);
        var hasUtf8Bom = false;

        if (File.Exists(fullPath))
        {
            try
            {
                using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                if (fs.Length >= 3)
                {
                    var bom = new byte[3];
                    if (fs.Read(bom, 0, 3) == 3 && bom[0] == 0xEF && bom[1] == 0xBB && bom[2] == 0xBF)
                    {
                        hasUtf8Bom = true;
                    }
                }
            }
            catch
            {
                // Default to UTF-8 without BOM.
            }
        }

        File.WriteAllText(fullPath, content ?? string.Empty, new UTF8Encoding(encoderShouldEmitUTF8Identifier: hasUtf8Bom));
        return FileEntryItem.FromFileInfo(new FileInfo(fullPath));
    }

    public Task<FileEntryItem> SaveTextFileAsync(string filePath, string content, CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return SaveTextFile(filePath, content);
        }, cancellationToken);
    }

    private static string ValidateDestinationDirectory(string destinationDirectory)
    {
        if (string.IsNullOrWhiteSpace(destinationDirectory))
        {
            throw new ArgumentException("Destination directory cannot be empty.", nameof(destinationDirectory));
        }

        var fullDest = FileSystemService.NormalizePath(destinationDirectory);
        if (!Directory.Exists(fullDest))
        {
            throw new DirectoryNotFoundException($"Destination directory not found: {fullDest}");
        }

        return fullDest;
    }

    private static bool IsSameOrDescendantDirectory(string sourceDir, string candidateDest)
    {
        var src = sourceDir.TrimEnd('\\');
        var dst = candidateDest.TrimEnd('\\');

        return string.Equals(src, dst, StringComparison.OrdinalIgnoreCase) ||
               dst.StartsWith(src + "\\", StringComparison.OrdinalIgnoreCase);
    }

    private static string ResolveTargetPath(string destinationDirectory, string itemName, bool isDirectory, bool overwrite)
    {
        var candidate = Path.Combine(destinationDirectory, itemName);
        if (overwrite || (!File.Exists(candidate) && !Directory.Exists(candidate)))
        {
            return candidate;
        }

        return GenerateUniquePath(candidate, isDirectory);
    }

    private static string GenerateUniquePath(string basePath, bool isDirectory)
    {
        var dir = Path.GetDirectoryName(basePath) ?? string.Empty;
        var stem = isDirectory ? Path.GetFileName(basePath) : Path.GetFileNameWithoutExtension(basePath);
        var ext = isDirectory ? string.Empty : Path.GetExtension(basePath);

        var copyCandidate = Path.Combine(dir, $"{stem} - Copy{ext}");
        if (!File.Exists(copyCandidate) && !Directory.Exists(copyCandidate))
        {
            return copyCandidate;
        }

        for (var i = 2; i < 10_000; i++)
        {
            var numbered = Path.Combine(dir, $"{stem} - Copy ({i}){ext}");
            if (!File.Exists(numbered) && !Directory.Exists(numbered))
            {
                return numbered;
            }
        }

        return Path.Combine(dir, $"{stem}_{Guid.NewGuid():N}{ext}");
    }

    private static void CopyDirectoryRecursive(string sourceDir, string targetDir, bool overwrite)
    {
        Directory.CreateDirectory(targetDir);

        foreach (var file in Directory.EnumerateFiles(sourceDir))
        {
            var destFile = Path.Combine(targetDir, Path.GetFileName(file));
            File.Copy(file, destFile, overwrite);
        }

        foreach (var subDir in Directory.EnumerateDirectories(sourceDir))
        {
            var destSub = Path.Combine(targetDir, Path.GetFileName(subDir));
            CopyDirectoryRecursive(subDir, destSub, overwrite);
        }
    }

    private static void MoveDirectorySafe(string sourceDir, string targetDir, bool overwrite)
    {
        if (overwrite && Directory.Exists(targetDir))
        {
            Directory.Delete(targetDir, recursive: true);
        }

        try
        {
            Directory.Move(sourceDir, targetDir);
        }
        catch (IOException)
        {
            // Cross-volume move fallback: copy then delete.
            CopyDirectoryRecursive(sourceDir, targetDir, overwrite: true);
            Directory.Delete(sourceDir, recursive: true);
        }
    }

    private static FileHashResult CreateHashError(string path, string error, TimeSpan elapsed) =>
        new(
            FilePath: path,
            SizeBytes: 0,
            FormattedSize: "0 B",
            Md5: string.Empty,
            Sha1: string.Empty,
            Sha256: string.Empty,
            Sha512: string.Empty,
            Elapsed: elapsed,
            ErrorMessage: error);
}
