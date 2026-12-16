#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Enumeration;
using System.Linq;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Toolbox.Extension.FileExplorer.Core;

public sealed record FileSearchOptions
{
    public string RootDirectory { get; init; } = string.Empty;

    public string Query { get; init; } = string.Empty;

    public bool SearchFileNames { get; init; } = true;

    public bool SearchFileContents { get; init; } = true;

    public bool UseRegex { get; init; }

    public bool CaseSensitive { get; init; }

    /// <summary>
    /// Optional semicolon- or comma-separated glob filters (e.g. "*.cs;*.json").
    /// </summary>
    public string? IncludeGlobs { get; init; }

    /// <summary>
    /// When true, skips common build/dependency directories (bin, obj, .git, node_modules, .vs).
    /// </summary>
    public bool SkipIgnoredDirectories { get; init; } = true;

    public bool IncludeHidden { get; init; }

    public int MaxMatches { get; init; } = 250;

    public long MaxFileSizeBytes { get; init; } = 2 * 1024 * 1024; // 2 MB

    public TimeSpan RegexTimeout { get; init; } = TimeSpan.FromSeconds(2);
}

public sealed record FileSearchMatch(
    string FilePath,
    string RelativePath,
    string FileName,
    bool IsDirectory,
    bool IsContentMatch,
    int LineNumber,
    int ColumnNumber,
    string LineSnippet);

public sealed record FileSearchResult(
    string RootDirectory,
    string Query,
    IReadOnlyList<FileSearchMatch> Matches,
    int FilesScanned,
    int DirectoriesScanned,
    bool WasTruncated,
    bool WasCancelled,
    string? ErrorMessage = null)
{
    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);
}

public sealed class FileSearchService
{
    private static readonly HashSet<string> DefaultIgnoredDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin",
        "obj",
        ".git",
        "node_modules",
        ".vs",
        ".idea",
        "TestResults"
    };

    private static readonly HashSet<string> KnownBinaryExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".pdb", ".obj", ".lib", ".so", ".dylib",
        ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".ico", ".tif", ".tiff",
        ".zip", ".7z", ".rar", ".tar", ".gz", ".nupkg", ".msix", ".pri", ".xbf",
        ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx",
        ".mp3", ".wav", ".flac", ".ogg", ".mp4", ".mkv", ".avi", ".mov", ".webm",
        ".ttf", ".otf", ".woff", ".woff2", ".eot", ".sqlite", ".db"
    };

    public Task<FileSearchResult> SearchAsync(
        FileSearchOptions options,
        IProgress<FileSearchMatch>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        return Task.Run(() => SearchInternal(options, progress, cancellationToken), cancellationToken);
    }

    private static FileSearchResult SearchInternal(
        FileSearchOptions options,
        IProgress<FileSearchMatch>? progress,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(options.RootDirectory))
        {
            return new FileSearchResult(
                string.Empty,
                options.Query ?? string.Empty,
                Array.Empty<FileSearchMatch>(),
                0,
                0,
                false,
                false,
                "Root directory is empty.");
        }

        if (string.IsNullOrWhiteSpace(options.Query))
        {
            return new FileSearchResult(
                options.RootDirectory,
                string.Empty,
                Array.Empty<FileSearchMatch>(),
                0,
                0,
                false,
                false,
                "Search query is empty.");
        }

        string normalizedRoot;
        try
        {
            normalizedRoot = FileSystemService.NormalizePath(options.RootDirectory);
        }
        catch (Exception ex)
        {
            return new FileSearchResult(
                options.RootDirectory,
                options.Query,
                Array.Empty<FileSearchMatch>(),
                0,
                0,
                false,
                false,
                $"Invalid root directory: {ex.Message}");
        }

        if (!Directory.Exists(normalizedRoot))
        {
            return new FileSearchResult(
                normalizedRoot,
                options.Query,
                Array.Empty<FileSearchMatch>(),
                0,
                0,
                false,
                false,
                $"Directory not found: {normalizedRoot}");
        }

        Regex? regex = null;
        if (options.UseRegex)
        {
            try
            {
                var regexOptions = RegexOptions.Compiled | (options.CaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase);
                regex = new Regex(options.Query, regexOptions, options.RegexTimeout);
            }
            catch (ArgumentException ex)
            {
                return new FileSearchResult(
                    normalizedRoot,
                    options.Query,
                    Array.Empty<FileSearchMatch>(),
                    0,
                    0,
                    false,
                    false,
                    $"Invalid regular expression: {ex.Message}");
            }
        }

        var comparison = options.CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var globs = ParseGlobs(options.IncludeGlobs);
        var maxMatches = Math.Max(1, options.MaxMatches);
        var maxFileBytes = options.MaxFileSizeBytes > 0 ? options.MaxFileSizeBytes : 2 * 1024 * 1024;

        var matches = new List<FileSearchMatch>();
        var filesScanned = 0;
        var dirsScanned = 0;
        var wasTruncated = false;
        var wasCancelled = false;

        var enumOptions = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            ReturnSpecialDirectories = false,
            RecurseSubdirectories = false,
            AttributesToSkip = options.IncludeHidden
                ? FileAttributes.None
                : (FileAttributes.Hidden | FileAttributes.System)
        };

        var queue = new Queue<string>();
        queue.Enqueue(normalizedRoot);

        try
        {
            while (queue.Count > 0 && matches.Count < maxMatches)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    wasCancelled = true;
                    break;
                }

                var currentDir = queue.Dequeue();
                dirsScanned++;

                DirectoryInfo dirInfo;
                try
                {
                    dirInfo = new DirectoryInfo(currentDir);
                }
                catch
                {
                    continue;
                }

                // Enqueue subdirectories
                try
                {
                    foreach (var subDir in dirInfo.EnumerateDirectories("*", enumOptions))
                    {
                        if (cancellationToken.IsCancellationRequested)
                        {
                            wasCancelled = true;
                            break;
                        }

                        try
                        {
                            if ((subDir.Attributes & FileAttributes.ReparsePoint) != 0)
                            {
                                continue;
                            }
                        }
                        catch
                        {
                            continue;
                        }

                        if (options.SkipIgnoredDirectories && DefaultIgnoredDirectories.Contains(subDir.Name))
                        {
                            continue;
                        }

                        queue.Enqueue(subDir.FullName);

                        if (options.SearchFileNames && globs.Length == 0 && IsTextMatch(subDir.Name, options.Query, regex, comparison, out _))
                        {
                            var rel = Path.GetRelativePath(normalizedRoot, subDir.FullName);
                            var m = new FileSearchMatch(
                                subDir.FullName,
                                rel,
                                subDir.Name,
                                IsDirectory: true,
                                IsContentMatch: false,
                                LineNumber: 0,
                                ColumnNumber: 0,
                                LineSnippet: "Folder name match");
                            matches.Add(m);
                            progress?.Report(m);

                            if (matches.Count >= maxMatches)
                            {
                                wasTruncated = true;
                                break;
                            }
                        }
                    }
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or SecurityException)
                {
                    // Skip unreadable directory.
                }

                if (wasCancelled || matches.Count >= maxMatches)
                {
                    break;
                }

                // Scan files
                try
                {
                    foreach (var file in dirInfo.EnumerateFiles("*", enumOptions))
                    {
                        if (cancellationToken.IsCancellationRequested)
                        {
                            wasCancelled = true;
                            break;
                        }

                        if (globs.Length > 0 && !MatchesAnyGlob(file.Name, globs))
                        {
                            continue;
                        }

                        filesScanned++;
                        var relativePath = Path.GetRelativePath(normalizedRoot, file.FullName);

                        if (options.SearchFileNames && IsTextMatch(file.Name, options.Query, regex, comparison, out _))
                        {
                            var nameMatch = new FileSearchMatch(
                                file.FullName,
                                relativePath,
                                file.Name,
                                IsDirectory: false,
                                IsContentMatch: false,
                                LineNumber: 0,
                                ColumnNumber: 0,
                                LineSnippet: "Filename match");
                            matches.Add(nameMatch);
                            progress?.Report(nameMatch);

                            if (matches.Count >= maxMatches)
                            {
                                wasTruncated = true;
                                break;
                            }
                        }

                        if (!options.SearchFileContents)
                        {
                            continue;
                        }

                        if (ShouldSkipContentScan(file, maxFileBytes))
                        {
                            continue;
                        }

                        ScanFileContents(
                            file,
                            relativePath,
                            options.Query,
                            regex,
                            comparison,
                            matches,
                            maxMatches,
                            progress,
                            cancellationToken,
                            ref wasTruncated,
                            ref wasCancelled);

                        if (wasCancelled || matches.Count >= maxMatches)
                        {
                            break;
                        }
                    }
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or SecurityException)
                {
                    // Skip unreadable directory files.
                }
            }
        }
        catch (OperationCanceledException)
        {
            wasCancelled = true;
        }

        return new FileSearchResult(
            normalizedRoot,
            options.Query,
            matches,
            filesScanned,
            dirsScanned,
            wasTruncated,
            wasCancelled);
    }

    private static void ScanFileContents(
        FileInfo file,
        string relativePath,
        string query,
        Regex? regex,
        StringComparison comparison,
        List<FileSearchMatch> matches,
        int maxMatches,
        IProgress<FileSearchMatch>? progress,
        CancellationToken cancellationToken,
        ref bool wasTruncated,
        ref bool wasCancelled)
    {
        try
        {
            using var stream = new FileStream(
                file.FullName,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);

            if (LooksLikeBinaryStream(stream))
            {
                return;
            }

            stream.Position = 0;
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 8192, leaveOpen: true);

            var lineNumber = 0;
            while (reader.ReadLine() is { } line)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    wasCancelled = true;
                    return;
                }

                lineNumber++;
                if (IsTextMatch(line, query, regex, comparison, out var matchIndex))
                {
                    var snippet = BuildSnippet(line, matchIndex);
                    var contentMatch = new FileSearchMatch(
                        file.FullName,
                        relativePath,
                        file.Name,
                        IsDirectory: false,
                        IsContentMatch: true,
                        LineNumber: lineNumber,
                        ColumnNumber: matchIndex + 1,
                        LineSnippet: snippet);

                    matches.Add(contentMatch);
                    progress?.Report(contentMatch);

                    if (matches.Count >= maxMatches)
                    {
                        wasTruncated = true;
                        return;
                    }
                }
            }
        }
        catch (RegexMatchTimeoutException)
        {
            // Skip pathological line safely.
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or SecurityException)
        {
            // Skip unreadable or locked files.
        }
    }

    private static bool ShouldSkipContentScan(FileInfo file, long maxFileBytes)
    {
        if (KnownBinaryExtensions.Contains(file.Extension))
        {
            return true;
        }

        try
        {
            return file.Length == 0 || file.Length > maxFileBytes;
        }
        catch
        {
            return true;
        }
    }

    private static bool LooksLikeBinaryStream(Stream stream)
    {
        var probe = new byte[Math.Min(4096, (int)Math.Min(stream.Length, 4096))];
        if (probe.Length == 0)
        {
            return false;
        }

        var read = stream.Read(probe, 0, probe.Length);
        if (read == 0)
        {
            return false;
        }

        // Allow UTF-16 / UTF-32 BOM text files.
        if ((read >= 2 && probe[0] == 0xFF && probe[1] == 0xFE) ||
            (read >= 2 && probe[0] == 0xFE && probe[1] == 0xFF))
        {
            return false;
        }

        var controlCount = 0;
        for (var i = 0; i < read; i++)
        {
            var b = probe[i];
            if (b == 0x00)
            {
                return true;
            }

            if (b < 0x20 && b is not (0x08 or 0x09 or 0x0A or 0x0B or 0x0C or 0x0D or 0x1B))
            {
                controlCount++;
            }
        }

        return (double)controlCount / read > 0.05;
    }

    private static bool IsTextMatch(
        string text,
        string query,
        Regex? regex,
        StringComparison comparison,
        out int matchIndex)
    {
        if (regex is not null)
        {
            var m = regex.Match(text);
            if (m.Success)
            {
                matchIndex = m.Index;
                return true;
            }

            matchIndex = -1;
            return false;
        }

        matchIndex = text.IndexOf(query, comparison);
        return matchIndex >= 0;
    }

    private static string BuildSnippet(string line, int matchIndex, int maxLength = 200)
    {
        if (string.IsNullOrEmpty(line))
        {
            return string.Empty;
        }

        var trimmed = line.Trim();
        if (trimmed.Length <= maxLength)
        {
            return trimmed;
        }

        var start = Math.Max(0, matchIndex - 50);
        if (start + maxLength > line.Length)
        {
            start = Math.Max(0, line.Length - maxLength);
        }

        var slice = line.Substring(start, Math.Min(maxLength, line.Length - start)).Trim();
        var prefix = start > 0 ? "…" : string.Empty;
        var suffix = start + maxLength < line.Length ? "…" : string.Empty;
        return $"{prefix}{slice}{suffix}";
    }

    public static string[] ParseGlobs(string? includeGlobs)
    {
        if (string.IsNullOrWhiteSpace(includeGlobs))
        {
            return Array.Empty<string>();
        }

        return includeGlobs
            .Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(g => !string.IsNullOrWhiteSpace(g) && g != "*" && g != "*.*")
            .ToArray();
    }

    private static bool MatchesAnyGlob(string fileName, string[] globs)
    {
        for (var i = 0; i < globs.Length; i++)
        {
            if (FileSystemName.MatchesSimpleExpression(globs[i].AsSpan(), fileName.AsSpan(), ignoreCase: true))
            {
                return true;
            }
        }

        return false;
    }
}
