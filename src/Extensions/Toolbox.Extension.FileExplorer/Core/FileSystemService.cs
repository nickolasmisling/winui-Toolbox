#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Enumeration;
using System.Linq;
using System.Security;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Toolbox.Extension.FileExplorer.Core;

public sealed class FileSystemService
{
    public const int DefaultPreviewMaxBytes = 256 * 1024; // 256 KB

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png",
        ".jpg",
        ".jpeg",
        ".bmp",
        ".gif",
        ".webp"
    };

    private static readonly char[] InvalidNameChars = Path.GetInvalidFileNameChars();

    public IReadOnlyList<QuickAccessLocation> GetQuickAccessLocations()
    {
        var results = new List<QuickAccessLocation>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAdd(string name, string? path, string glyph)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            try
            {
                var full = NormalizePath(path);
                if (Directory.Exists(full) && seen.Add(full))
                {
                    results.Add(new QuickAccessLocation(name, full, glyph, "Quick Access", full));
                }
            }
            catch
            {
                // Ignore inaccessible special folder paths.
            }
        }

        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        TryAdd("Desktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "\uE8FC");
        TryAdd("Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "\uE8A5");

        if (!string.IsNullOrWhiteSpace(userProfile))
        {
            TryAdd("Downloads", Path.Combine(userProfile, "Downloads"), "\uE896");
            TryAdd("User Profile", userProfile, "\uE77B");
        }

        TryAdd("Projects (C:\\projects)", @"C:\projects", "\uE8F1");

        return results;
    }

    public IReadOnlyList<QuickAccessLocation> GetLogicalDrives()
    {
        var drives = new List<QuickAccessLocation>();

        DriveInfo[] allDrives;
        try
        {
            allDrives = DriveInfo.GetDrives();
        }
        catch
        {
            return drives;
        }

        foreach (var drive in allDrives)
        {
            try
            {
                var rootPath = drive.RootDirectory.FullName;
                var letter = rootPath.TrimEnd('\\');
                string displayName;
                string? subtitle = null;

                if (drive.IsReady)
                {
                    var label = string.IsNullOrWhiteSpace(drive.VolumeLabel) ? "Local Disk" : drive.VolumeLabel;
                    displayName = $"{label} ({letter})";
                    subtitle = $"{FileEntryItem.FormatSize(drive.AvailableFreeSpace)} free of {FileEntryItem.FormatSize(drive.TotalSize)}";
                }
                else
                {
                    displayName = $"Drive ({letter})";
                    subtitle = "Not ready";
                }

                var glyph = drive.DriveType switch
                {
                    DriveType.Removable => "\uE88E",
                    DriveType.Network => "\uE8CE",
                    DriveType.CDRom => "\uE958",
                    _ => "\uEDA2"
                };

                drives.Add(new QuickAccessLocation(displayName, rootPath, glyph, "Drives", subtitle));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
                // Skip unreadable drives.
            }
        }

        return drives;
    }

    public IReadOnlyList<QuickAccessLocation> GetAllRootLocations()
    {
        var combined = new List<QuickAccessLocation>();
        combined.AddRange(GetQuickAccessLocations());
        combined.AddRange(GetLogicalDrives());
        return combined;
    }

    public DirectoryListingResult ListDirectory(
        string directoryPath,
        FileSortField sortBy = FileSortField.Name,
        bool ascending = true,
        bool includeHidden = false)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            return new DirectoryListingResult(
                string.Empty,
                Array.Empty<FileEntryItem>(),
                AccessDenied: false,
                ErrorMessage: "Directory path is empty.");
        }

        string fullPath;
        try
        {
            fullPath = NormalizePath(directoryPath);
        }
        catch (Exception ex)
        {
            return new DirectoryListingResult(
                directoryPath,
                Array.Empty<FileEntryItem>(),
                AccessDenied: false,
                ErrorMessage: $"Invalid path: {ex.Message}");
        }

        if (!Directory.Exists(fullPath))
        {
            return new DirectoryListingResult(
                fullPath,
                Array.Empty<FileEntryItem>(),
                AccessDenied: false,
                ErrorMessage: $"Directory not found: {fullPath}");
        }

        var entries = new List<FileEntryItem>();
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            ReturnSpecialDirectories = false,
            RecurseSubdirectories = false,
            AttributesToSkip = includeHidden
                ? FileAttributes.None
                : (FileAttributes.Hidden | FileAttributes.System)
        };

        try
        {
            var dirInfo = new DirectoryInfo(fullPath);

            foreach (var subDir in dirInfo.EnumerateDirectories("*", options))
            {
                try
                {
                    entries.Add(FileEntryItem.FromDirectoryInfo(subDir));
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or SecurityException)
                {
                    // Skip individual inaccessible directory entry.
                }
            }

            foreach (var file in dirInfo.EnumerateFiles("*", options))
            {
                try
                {
                    entries.Add(FileEntryItem.FromFileInfo(file));
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or SecurityException)
                {
                    // Skip individual inaccessible file entry.
                }
            }

            var sorted = SortEntries(entries, sortBy, ascending);
            return new DirectoryListingResult(fullPath, sorted);
        }
        catch (UnauthorizedAccessException ex)
        {
            return new DirectoryListingResult(fullPath, Array.Empty<FileEntryItem>(), AccessDenied: true, ErrorMessage: ex.Message);
        }
        catch (SecurityException ex)
        {
            return new DirectoryListingResult(fullPath, Array.Empty<FileEntryItem>(), AccessDenied: true, ErrorMessage: ex.Message);
        }
        catch (IOException ex)
        {
            return new DirectoryListingResult(fullPath, Array.Empty<FileEntryItem>(), AccessDenied: false, ErrorMessage: ex.Message);
        }
    }

    public IReadOnlyList<FileEntryItem> GetSubdirectories(string directoryPath, bool includeHidden = false)
    {
        var listing = ListDirectory(directoryPath, FileSortField.Name, ascending: true, includeHidden: includeHidden);
        if (listing.HasError || listing.Entries.Count == 0)
        {
            return Array.Empty<FileEntryItem>();
        }

        var result = new List<FileEntryItem>();
        foreach (var entry in listing.Entries)
        {
            if (entry.IsDirectory)
            {
                result.Add(entry);
            }
        }

        return result;
    }

    public bool HasSubdirectories(string directoryPath, bool includeHidden = false)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            return false;
        }

        try
        {
            var options = new EnumerationOptions
            {
                IgnoreInaccessible = true,
                ReturnSpecialDirectories = false,
                RecurseSubdirectories = false,
                AttributesToSkip = includeHidden
                    ? FileAttributes.None
                    : (FileAttributes.Hidden | FileAttributes.System)
            };

            return Directory.EnumerateDirectories(directoryPath, "*", options).Any();
        }
        catch
        {
            return false;
        }
    }

    public bool HasAnyEntries(string directoryPath, bool includeHidden = false)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            return false;
        }

        try
        {
            var options = new EnumerationOptions
            {
                IgnoreInaccessible = true,
                ReturnSpecialDirectories = false,
                RecurseSubdirectories = false,
                AttributesToSkip = includeHidden
                    ? FileAttributes.None
                    : (FileAttributes.Hidden | FileAttributes.System)
            };

            return Directory.EnumerateFileSystemEntries(directoryPath, "*", options).Any();
        }
        catch
        {
            return false;
        }
    }

    public static IReadOnlyList<FileEntryItem> SortEntries(
        IEnumerable<FileEntryItem> entries,
        FileSortField sortBy = FileSortField.Name,
        bool ascending = true)
    {
        ArgumentNullException.ThrowIfNull(entries);

        var list = entries.ToList();
        list.Sort((a, b) =>
        {
            // Always keep folders before files.
            if (a.IsDirectory != b.IsDirectory)
            {
                return a.IsDirectory ? -1 : 1;
            }

            var comparison = sortBy switch
            {
                FileSortField.Type => string.Compare(a.TypeDescription, b.TypeDescription, StringComparison.OrdinalIgnoreCase),
                FileSortField.Size => a.SizeBytes.CompareTo(b.SizeBytes),
                FileSortField.DateModified => a.LastModified.CompareTo(b.LastModified),
                _ => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase)
            };

            if (!ascending)
            {
                comparison = -comparison;
            }

            if (comparison == 0)
            {
                comparison = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            }

            return comparison;
        });

        return list;
    }

    public IReadOnlyList<FileEntryItem> FilterEntries(IEnumerable<FileEntryItem> entries, string? query)
    {
        ArgumentNullException.ThrowIfNull(entries);

        if (string.IsNullOrWhiteSpace(query))
        {
            return entries as IReadOnlyList<FileEntryItem> ?? entries.ToList();
        }

        var trimmed = query.Trim();
        var useWildcard = trimmed.Contains('*') || trimmed.Contains('?');
        var filtered = new List<FileEntryItem>();

        foreach (var entry in entries)
        {
            var matches = useWildcard
                ? FileSystemName.MatchesSimpleExpression(trimmed.AsSpan(), entry.Name.AsSpan(), ignoreCase: true)
                : entry.Name.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                  entry.TypeDescription.Contains(trimmed, StringComparison.OrdinalIgnoreCase);

            if (matches)
            {
                filtered.Add(entry);
            }
        }

        return filtered;
    }

    public IReadOnlyList<FileEntryItem> SearchDirectory(
        string rootDirectory,
        string query,
        int maxResults = 200,
        bool includeHidden = false,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(rootDirectory) || string.IsNullOrWhiteSpace(query) || maxResults <= 0)
        {
            return Array.Empty<FileEntryItem>();
        }

        var fullRoot = NormalizePath(rootDirectory);
        if (!Directory.Exists(fullRoot))
        {
            return Array.Empty<FileEntryItem>();
        }

        var trimmed = query.Trim();
        var useWildcard = trimmed.Contains('*') || trimmed.Contains('?');
        var results = new List<FileEntryItem>();
        var queue = new Queue<string>();
        queue.Enqueue(fullRoot);

        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            ReturnSpecialDirectories = false,
            RecurseSubdirectories = false,
            AttributesToSkip = includeHidden
                ? FileAttributes.None
                : (FileAttributes.Hidden | FileAttributes.System)
        };

        while (queue.Count > 0 && results.Count < maxResults)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = queue.Dequeue();

            try
            {
                var dirInfo = new DirectoryInfo(current);

                foreach (var subDir in dirInfo.EnumerateDirectories("*", options))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    queue.Enqueue(subDir.FullName);

                    if (MatchesName(subDir.Name, trimmed, useWildcard))
                    {
                        results.Add(FileEntryItem.FromDirectoryInfo(subDir));
                        if (results.Count >= maxResults)
                        {
                            break;
                        }
                    }
                }

                if (results.Count >= maxResults)
                {
                    break;
                }

                foreach (var file in dirInfo.EnumerateFiles("*", options))
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    if (MatchesName(file.Name, trimmed, useWildcard))
                    {
                        results.Add(FileEntryItem.FromFileInfo(file));
                        if (results.Count >= maxResults)
                        {
                            break;
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or SecurityException)
            {
                // Skip inaccessible folders during search.
            }
        }

        return SortEntries(results);
    }

    public FileEntryItem CreateFolder(string parentDirectory, string folderName)
    {
        ValidateParentDirectory(parentDirectory, out var fullParent);
        ValidateEntryName(folderName, nameof(folderName));

        var targetPath = Path.Combine(fullParent, folderName.Trim());
        if (Directory.Exists(targetPath) || File.Exists(targetPath))
        {
            throw new IOException($"An item named '{folderName.Trim()}' already exists in '{fullParent}'.");
        }

        var created = Directory.CreateDirectory(targetPath);
        return FileEntryItem.FromDirectoryInfo(created);
    }

    public FileEntryItem CreateTextFile(string parentDirectory, string fileName, string initialContent = "")
    {
        ValidateParentDirectory(parentDirectory, out var fullParent);
        ValidateEntryName(fileName, nameof(fileName));

        var targetPath = Path.Combine(fullParent, fileName.Trim());
        if (File.Exists(targetPath) || Directory.Exists(targetPath))
        {
            throw new IOException($"An item named '{fileName.Trim()}' already exists in '{fullParent}'.");
        }

        File.WriteAllText(targetPath, initialContent ?? string.Empty, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return FileEntryItem.FromFileInfo(new FileInfo(targetPath));
    }

    public FileEntryItem Rename(string currentPath, string newName)
    {
        if (string.IsNullOrWhiteSpace(currentPath))
        {
            throw new ArgumentException("Current path cannot be empty.", nameof(currentPath));
        }

        ValidateEntryName(newName, nameof(newName));

        var fullCurrent = NormalizePath(currentPath);
        var isDirectory = Directory.Exists(fullCurrent);
        var isFile = !isDirectory && File.Exists(fullCurrent);

        if (!isDirectory && !isFile)
        {
            throw new FileNotFoundException($"Path not found: {fullCurrent}", fullCurrent);
        }

        var parent = Path.GetDirectoryName(fullCurrent);
        if (string.IsNullOrWhiteSpace(parent))
        {
            throw new InvalidOperationException("Cannot rename a root drive or top-level volume.");
        }

        var trimmedName = newName.Trim();
        var targetPath = Path.Combine(parent, trimmedName);

        if (string.Equals(fullCurrent, targetPath, StringComparison.Ordinal))
        {
            return isDirectory
                ? FileEntryItem.FromDirectoryInfo(new DirectoryInfo(fullCurrent))
                : FileEntryItem.FromFileInfo(new FileInfo(fullCurrent));
        }

        var isCaseOnlyRename = string.Equals(fullCurrent, targetPath, StringComparison.OrdinalIgnoreCase);

        if (!isCaseOnlyRename && (File.Exists(targetPath) || Directory.Exists(targetPath)))
        {
            throw new IOException($"An item named '{trimmedName}' already exists.");
        }

        if (isDirectory)
        {
            if (isCaseOnlyRename)
            {
                var tempPath = Path.Combine(parent, $".rename_tmp_{Guid.NewGuid():N}");
                Directory.Move(fullCurrent, tempPath);
                Directory.Move(tempPath, targetPath);
            }
            else
            {
                Directory.Move(fullCurrent, targetPath);
            }

            return FileEntryItem.FromDirectoryInfo(new DirectoryInfo(targetPath));
        }
        else
        {
            if (isCaseOnlyRename)
            {
                var tempPath = Path.Combine(parent, $".rename_tmp_{Guid.NewGuid():N}");
                File.Move(fullCurrent, tempPath);
                File.Move(tempPath, targetPath);
            }
            else
            {
                File.Move(fullCurrent, targetPath);
            }

            return FileEntryItem.FromFileInfo(new FileInfo(targetPath));
        }
    }

    public void Delete(string path, bool recursive = true)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("Path cannot be empty.", nameof(path));
        }

        var fullPath = NormalizePath(path);
        var root = Path.GetPathRoot(fullPath);
        if (!string.IsNullOrEmpty(root) &&
            string.Equals(fullPath.TrimEnd('\\'), root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Deleting a drive root is not allowed.");
        }

        if (Directory.Exists(fullPath))
        {
            Directory.Delete(fullPath, recursive);
            return;
        }

        if (File.Exists(fullPath))
        {
            File.Delete(fullPath);
            return;
        }

        throw new FileNotFoundException($"Path not found: {fullPath}", fullPath);
    }

    public TextPreviewResult ReadTextPreview(string filePath, int maxBytes = DefaultPreviewMaxBytes)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return TextPreviewResult.Failure("File path is empty.");
        }

        if (maxBytes <= 0)
        {
            maxBytes = DefaultPreviewMaxBytes;
        }

        try
        {
            var fullPath = NormalizePath(filePath);
            if (!File.Exists(fullPath))
            {
                return TextPreviewResult.Failure($"File not found: {fullPath}");
            }

            using var stream = new FileStream(
                fullPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);

            var totalBytes = stream.Length;
            if (totalBytes == 0)
            {
                return new TextPreviewResult(
                    Success: true,
                    IsBinary: false,
                    IsTruncated: false,
                    Content: string.Empty,
                    TotalBytes: 0,
                    BytesRead: 0);
            }

            var bytesToRead = (int)Math.Min(totalBytes, maxBytes);
            var buffer = new byte[bytesToRead];
            var totalRead = 0;

            while (totalRead < bytesToRead)
            {
                var read = stream.Read(buffer, totalRead, bytesToRead - totalRead);
                if (read == 0)
                {
                    break;
                }
                totalRead += read;
            }

            return DecodePreviewBuffer(buffer, totalRead, totalBytes, isTruncated: totalBytes > totalRead);
        }
        catch (UnauthorizedAccessException ex)
        {
            return TextPreviewResult.Failure($"Access denied: {ex.Message}");
        }
        catch (IOException ex)
        {
            return TextPreviewResult.Failure($"Unable to read file: {ex.Message}");
        }
        catch (Exception ex)
        {
            return TextPreviewResult.Failure(ex.Message);
        }
    }

    public Task<TextPreviewResult> ReadTextPreviewAsync(
        string filePath,
        int maxBytes = DefaultPreviewMaxBytes,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ReadTextPreview(filePath, maxBytes);
        }, cancellationToken);
    }

    public static bool IsImageExtension(string? extension)
    {
        if (string.IsNullOrWhiteSpace(extension))
        {
            return false;
        }

        var normalized = FileEntryItem.NormalizeExtension(extension);
        return ImageExtensions.Contains(normalized);
    }

    public static bool IsImageFile(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return false;
        }

        return IsImageExtension(Path.GetExtension(filePath));
    }

    public bool RevealInExplorer(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var fullPath = NormalizePath(path);
        if (!File.Exists(fullPath) && !Directory.Exists(fullPath))
        {
            return false;
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = "explorer.exe",
            Arguments = $"/select,\"{fullPath}\"",
            UseShellExecute = true
        };

        Process.Start(startInfo);
        return true;
    }

    public bool OpenInDefaultApp(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var fullPath = NormalizePath(path);
        if (!File.Exists(fullPath) && !Directory.Exists(fullPath))
        {
            return false;
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = fullPath,
            UseShellExecute = true
        };

        Process.Start(startInfo);
        return true;
    }

    public IReadOnlyList<BreadcrumbSegment> BuildBreadcrumbs(string? path)
    {
        var segments = new List<BreadcrumbSegment>();
        if (string.IsNullOrWhiteSpace(path))
        {
            return segments;
        }

        var normalized = path.Trim().Replace('/', '\\');
        var root = Path.GetPathRoot(normalized);

        if (string.IsNullOrEmpty(root))
        {
            var parts = normalized.Split('\\', StringSplitOptions.RemoveEmptyEntries);
            var running = string.Empty;
            foreach (var part in parts)
            {
                running = string.IsNullOrEmpty(running) ? part : Path.Combine(running, part);
                segments.Add(new BreadcrumbSegment(part, running));
            }
            return segments;
        }

        var rootNormalized = root.EndsWith('\\') ? root : root + "\\";
        var rootLabel = root.StartsWith(@"\\", StringComparison.Ordinal)
            ? root.TrimEnd('\\')
            : rootNormalized;

        segments.Add(new BreadcrumbSegment(rootLabel, rootNormalized));

        var remainder = normalized.Length > root.Length
            ? normalized[root.Length..]
            : string.Empty;

        var remainingParts = remainder.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        var currentPath = rootNormalized;

        foreach (var part in remainingParts)
        {
            currentPath = Path.Combine(currentPath, part);
            segments.Add(new BreadcrumbSegment(part, currentPath));
        }

        return segments;
    }

    public string? GetParentDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            var normalized = NormalizePath(path);
            var parent = Directory.GetParent(normalized);
            return parent?.FullName;
        }
        catch
        {
            return null;
        }
    }

    public static string NormalizePath(string path)
    {
        var trimmed = path.Trim().Replace('/', '\\');

        // Handle bare drive letter like "C:" -> "C:\"
        if (trimmed.Length == 2 && char.IsLetter(trimmed[0]) && trimmed[1] == ':')
        {
            trimmed += "\\";
        }

        var full = Path.GetFullPath(trimmed);
        var root = Path.GetPathRoot(full);

        // Preserve trailing backslash for drive roots ("C:\"), strip it for subfolders ("C:\projects").
        if (!string.IsNullOrEmpty(root) &&
            !string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
        {
            full = full.TrimEnd('\\');
        }

        return full;
    }

    private static bool MatchesName(string name, string query, bool useWildcard)
    {
        return useWildcard
            ? FileSystemName.MatchesSimpleExpression(query.AsSpan(), name.AsSpan(), ignoreCase: true)
            : name.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private static void ValidateParentDirectory(string parentDirectory, out string fullParent)
    {
        if (string.IsNullOrWhiteSpace(parentDirectory))
        {
            throw new ArgumentException("Parent directory cannot be empty.", nameof(parentDirectory));
        }

        fullParent = NormalizePath(parentDirectory);
        if (!Directory.Exists(fullParent))
        {
            throw new DirectoryNotFoundException($"Parent directory not found: {fullParent}");
        }
    }

    private static void ValidateEntryName(string name, string paramName)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Name cannot be empty.", paramName);
        }

        var trimmed = name.Trim();
        if (trimmed is "." or "..")
        {
            throw new ArgumentException("Name cannot be '.' or '..'.", paramName);
        }

        if (trimmed.IndexOfAny(InvalidNameChars) >= 0 || trimmed.Contains('\\') || trimmed.Contains('/'))
        {
            throw new ArgumentException($"Name '{trimmed}' contains invalid file name characters.", paramName);
        }
    }

    private static TextPreviewResult DecodePreviewBuffer(byte[] buffer, int bytesRead, long totalBytes, bool isTruncated)
    {
        var encoding = DetectBomEncoding(buffer, bytesRead, out var preambleLength);

        if (encoding is null)
        {
            if (LooksBinary(buffer, bytesRead))
            {
                return TextPreviewResult.Binary(totalBytes, bytesRead);
            }

            encoding = Encoding.UTF8;
            preambleLength = 0;
        }

        var decodeLength = bytesRead - preambleLength;
        if (isTruncated && ReferenceEquals(encoding, Encoding.UTF8))
        {
            decodeLength = TrimIncompleteUtf8Tail(buffer, preambleLength, decodeLength);
        }
        else if (isTruncated && (ReferenceEquals(encoding, Encoding.Unicode) || ReferenceEquals(encoding, Encoding.BigEndianUnicode)))
        {
            decodeLength -= decodeLength % 2;
        }
        else if (isTruncated && ReferenceEquals(encoding, Encoding.UTF32))
        {
            decodeLength -= decodeLength % 4;
        }

        var content = decodeLength > 0
            ? encoding.GetString(buffer, preambleLength, decodeLength)
            : string.Empty;

        return new TextPreviewResult(
            Success: true,
            IsBinary: false,
            IsTruncated: isTruncated,
            Content: content,
            TotalBytes: totalBytes,
            BytesRead: bytesRead);
    }

    private static Encoding? DetectBomEncoding(byte[] buffer, int length, out int preambleLength)
    {
        if (length >= 4 && buffer[0] == 0xFF && buffer[1] == 0xFE && buffer[2] == 0x00 && buffer[3] == 0x00)
        {
            preambleLength = 4;
            return Encoding.UTF32;
        }

        if (length >= 3 && buffer[0] == 0xEF && buffer[1] == 0xBB && buffer[2] == 0xBF)
        {
            preambleLength = 3;
            return Encoding.UTF8;
        }

        if (length >= 2 && buffer[0] == 0xFF && buffer[1] == 0xFE)
        {
            preambleLength = 2;
            return Encoding.Unicode;
        }

        if (length >= 2 && buffer[0] == 0xFE && buffer[1] == 0xFF)
        {
            preambleLength = 2;
            return Encoding.BigEndianUnicode;
        }

        preambleLength = 0;
        return null;
    }

    private static bool LooksBinary(byte[] buffer, int length)
    {
        var sampleLength = Math.Min(length, 8192);
        if (sampleLength == 0)
        {
            return false;
        }

        var controlBytes = 0;
        for (var i = 0; i < sampleLength; i++)
        {
            var b = buffer[i];
            if (b == 0x00)
            {
                return true;
            }

            // Allow common text control characters: tab, LF, VT, FF, CR, ESC, BS.
            if (b < 0x20 && b is not (0x08 or 0x09 or 0x0A or 0x0B or 0x0C or 0x0D or 0x1B))
            {
                controlBytes++;
            }
        }

        return (double)controlBytes / sampleLength > 0.05;
    }

    private static int TrimIncompleteUtf8Tail(byte[] buffer, int offset, int length)
    {
        if (length <= 0)
        {
            return 0;
        }

        // Inspect at most the last 3 bytes for a truncated multi-byte UTF-8 sequence.
        var maxLookback = Math.Min(length, 4);
        var end = offset + length;

        for (var back = 1; back <= maxLookback; back++)
        {
            var b = buffer[end - back];
            if ((b & 0x80) == 0)
            {
                // ASCII byte — sequence ending here is complete.
                return length;
            }

            if ((b & 0xC0) == 0xC0)
            {
                // Found leading byte of a multi-byte sequence.
                int expectedLen;
                if ((b & 0xE0) == 0xC0) expectedLen = 2;
                else if ((b & 0xF0) == 0xE0) expectedLen = 3;
                else if ((b & 0xF8) == 0xF0) expectedLen = 4;
                else return length;

                return back < expectedLen ? length - back : length;
            }
        }

        return length;
    }
}
