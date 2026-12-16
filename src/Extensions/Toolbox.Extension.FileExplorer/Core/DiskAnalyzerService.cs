#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security;
using System.Threading;
using System.Threading.Tasks;

namespace Toolbox.Extension.FileExplorer.Core;

public sealed record DiskFolderUsage(
    string Name,
    string FullPath,
    long SizeBytes,
    string FormattedSize,
    int FileCount,
    int SubfolderCount,
    double Percentage);

public sealed record DiskExtensionUsage(
    string Extension,
    long SizeBytes,
    string FormattedSize,
    int FileCount,
    double Percentage);

public sealed record DiskAnalysisResult(
    string RootDirectory,
    long TotalSizeBytes,
    string FormattedTotalSize,
    int TotalFiles,
    int TotalFolders,
    long DirectRootFilesBytes,
    int DirectRootFilesCount,
    int AccessDeniedCount,
    IReadOnlyList<DiskFolderUsage> LargestSubfolders,
    IReadOnlyList<DiskExtensionUsage> ExtensionBreakdown,
    IReadOnlyList<FileEntryItem> LargestFiles,
    TimeSpan Elapsed,
    string? ErrorMessage = null)
{
    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);
}

public sealed class DiskAnalyzerService
{
    public Task<DiskAnalysisResult> AnalyzeAsync(
        string rootDirectory,
        bool includeHidden = true,
        int maxSubfolders = 25,
        int maxExtensions = 20,
        int maxLargestFiles = 15,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(
            () => AnalyzeInternal(rootDirectory, includeHidden, maxSubfolders, maxExtensions, maxLargestFiles, cancellationToken),
            cancellationToken);
    }

    private static DiskAnalysisResult AnalyzeInternal(
        string rootDirectory,
        bool includeHidden,
        int maxSubfolders,
        int maxExtensions,
        int maxLargestFiles,
        CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();

        if (string.IsNullOrWhiteSpace(rootDirectory))
        {
            return CreateError(string.Empty, "Directory path is empty.", sw.Elapsed);
        }

        string normalizedRoot;
        try
        {
            normalizedRoot = FileSystemService.NormalizePath(rootDirectory);
        }
        catch (Exception ex)
        {
            return CreateError(rootDirectory, $"Invalid path: {ex.Message}", sw.Elapsed);
        }

        if (!Directory.Exists(normalizedRoot))
        {
            return CreateError(normalizedRoot, $"Directory not found: {normalizedRoot}", sw.Elapsed);
        }

        var enumOptions = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            ReturnSpecialDirectories = false,
            RecurseSubdirectories = false,
            AttributesToSkip = includeHidden
                ? FileAttributes.None
                : (FileAttributes.Hidden | FileAttributes.System)
        };

        var extensionStats = new Dictionary<string, (long Bytes, int Count)>(StringComparer.OrdinalIgnoreCase);
        var largestFiles = new List<FileEntryItem>();
        var subfolderRaw = new List<(string Name, string FullPath, long Bytes, int Files, int Subfolders)>();

        long totalBytes = 0;
        var totalFiles = 0;
        var totalFolders = 0;
        long directRootBytes = 0;
        var directRootFiles = 0;
        var accessDenied = 0;

        void RecordFile(FileInfo file, ref long bucketBytes, ref int bucketFiles)
        {
            long length;
            try
            {
                length = file.Length;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or SecurityException)
            {
                accessDenied++;
                return;
            }

            bucketBytes += length;
            bucketFiles++;
            totalBytes += length;
            totalFiles++;

            var ext = string.IsNullOrWhiteSpace(file.Extension)
                ? "(no ext)"
                : file.Extension.ToLowerInvariant();

            if (extensionStats.TryGetValue(ext, out var current))
            {
                extensionStats[ext] = (current.Bytes + length, current.Count + 1);
            }
            else
            {
                extensionStats[ext] = (length, 1);
            }

            if (maxLargestFiles > 0)
            {
                TrackLargestFile(largestFiles, file, length, maxLargestFiles);
            }
        }

        try
        {
            var rootInfo = new DirectoryInfo(normalizedRoot);

            // Direct files in root
            try
            {
                foreach (var file in rootInfo.EnumerateFiles("*", enumOptions))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    RecordFile(file, ref directRootBytes, ref directRootFiles);
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or SecurityException)
            {
                accessDenied++;
            }

            // Direct subfolders (each recursively aggregated)
            IEnumerable<DirectoryInfo> topDirs;
            try
            {
                topDirs = rootInfo.EnumerateDirectories("*", enumOptions).ToList();
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or SecurityException)
            {
                accessDenied++;
                topDirs = Array.Empty<DirectoryInfo>();
            }

            foreach (var topDir in topDirs)
            {
                cancellationToken.ThrowIfCancellationRequested();

                try
                {
                    if ((topDir.Attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        continue;
                    }
                }
                catch
                {
                    accessDenied++;
                    continue;
                }

                totalFolders++;
                long folderBytes = 0;
                var folderFiles = 0;
                var nestedSubfolders = 0;

                var stack = new Stack<DirectoryInfo>();
                stack.Push(topDir);

                while (stack.Count > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var current = stack.Pop();

                    try
                    {
                        foreach (var f in current.EnumerateFiles("*", enumOptions))
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            RecordFile(f, ref folderBytes, ref folderFiles);
                        }
                    }
                    catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or SecurityException)
                    {
                        accessDenied++;
                    }

                    try
                    {
                        foreach (var sub in current.EnumerateDirectories("*", enumOptions))
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            try
                            {
                                if ((sub.Attributes & FileAttributes.ReparsePoint) != 0)
                                {
                                    continue;
                                }
                            }
                            catch
                            {
                                accessDenied++;
                                continue;
                            }

                            nestedSubfolders++;
                            totalFolders++;
                            stack.Push(sub);
                        }
                    }
                    catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or SecurityException)
                    {
                        accessDenied++;
                    }
                }

                subfolderRaw.Add((topDir.Name, topDir.FullName, folderBytes, folderFiles, nestedSubfolders));
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return CreateError(normalizedRoot, ex.Message, sw.Elapsed);
        }

        var folders = subfolderRaw
            .OrderByDescending(f => f.Bytes)
            .ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .Take(Math.Max(1, maxSubfolders))
            .Select(f => new DiskFolderUsage(
                Name: f.Name,
                FullPath: f.FullPath,
                SizeBytes: f.Bytes,
                FormattedSize: FileEntryItem.FormatSize(f.Bytes),
                FileCount: f.Files,
                SubfolderCount: f.Subfolders,
                Percentage: ComputePercentage(f.Bytes, totalBytes)))
            .ToList();

        var extensions = extensionStats
            .OrderByDescending(kv => kv.Value.Bytes)
            .ThenByDescending(kv => kv.Value.Count)
            .Take(Math.Max(1, maxExtensions))
            .Select(kv => new DiskExtensionUsage(
                Extension: kv.Key,
                SizeBytes: kv.Value.Bytes,
                FormattedSize: FileEntryItem.FormatSize(kv.Value.Bytes),
                FileCount: kv.Value.Count,
                Percentage: ComputePercentage(kv.Value.Bytes, totalBytes)))
            .ToList();

        largestFiles.Sort((a, b) => b.SizeBytes.CompareTo(a.SizeBytes));

        sw.Stop();
        return new DiskAnalysisResult(
            RootDirectory: normalizedRoot,
            TotalSizeBytes: totalBytes,
            FormattedTotalSize: FileEntryItem.FormatSize(totalBytes),
            TotalFiles: totalFiles,
            TotalFolders: totalFolders,
            DirectRootFilesBytes: directRootBytes,
            DirectRootFilesCount: directRootFiles,
            AccessDeniedCount: accessDenied,
            LargestSubfolders: folders,
            ExtensionBreakdown: extensions,
            LargestFiles: largestFiles,
            Elapsed: sw.Elapsed);
    }

    private static void TrackLargestFile(List<FileEntryItem> list, FileInfo file, long length, int capacity)
    {
        if (list.Count < capacity)
        {
            list.Add(FileEntryItem.FromFileInfo(file));
            return;
        }

        var minIndex = 0;
        var minSize = list[0].SizeBytes;
        for (var i = 1; i < list.Count; i++)
        {
            if (list[i].SizeBytes < minSize)
            {
                minSize = list[i].SizeBytes;
                minIndex = i;
            }
        }

        if (length > minSize)
        {
            list[minIndex] = FileEntryItem.FromFileInfo(file);
        }
    }

    private static double ComputePercentage(long part, long total)
    {
        if (total <= 0 || part <= 0)
        {
            return 0.0;
        }

        return Math.Round((double)part / total * 100.0, 2);
    }

    private static DiskAnalysisResult CreateError(string root, string error, TimeSpan elapsed) =>
        new(
            RootDirectory: root,
            TotalSizeBytes: 0,
            FormattedTotalSize: "0 B",
            TotalFiles: 0,
            TotalFolders: 0,
            DirectRootFilesBytes: 0,
            DirectRootFilesCount: 0,
            AccessDeniedCount: 0,
            LargestSubfolders: Array.Empty<DiskFolderUsage>(),
            ExtensionBreakdown: Array.Empty<DiskExtensionUsage>(),
            LargestFiles: Array.Empty<FileEntryItem>(),
            Elapsed: elapsed,
            ErrorMessage: error);
}
