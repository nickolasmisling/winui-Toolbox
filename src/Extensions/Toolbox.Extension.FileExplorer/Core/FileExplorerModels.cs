#nullable enable

using System;
using System.Collections.Generic;

namespace Toolbox.Extension.FileExplorer.Core;

public enum FileSortField
{
    Name = 0,
    Type = 1,
    Size = 2,
    DateModified = 3
}

public sealed record QuickAccessLocation(
    string Name,
    string FullPath,
    string IconGlyph,
    string Category,
    string? Subtitle = null);

public sealed record BreadcrumbSegment(
    string Name,
    string FullPath);

public sealed record DirectoryListingResult(
    string DirectoryPath,
    IReadOnlyList<FileEntryItem> Entries,
    bool AccessDenied = false,
    string? ErrorMessage = null)
{
    public bool HasError => AccessDenied || !string.IsNullOrEmpty(ErrorMessage);

    public int FolderCount
    {
        get
        {
            var count = 0;
            for (var i = 0; i < Entries.Count; i++)
            {
                if (Entries[i].IsDirectory)
                {
                    count++;
                }
            }
            return count;
        }
    }

    public int FileCount => Entries.Count - FolderCount;
}

public sealed record TextPreviewResult(
    bool Success,
    bool IsBinary,
    bool IsTruncated,
    string Content,
    long TotalBytes,
    int BytesRead,
    string? ErrorMessage = null)
{
    public static TextPreviewResult Binary(long totalBytes, int bytesRead) =>
        new(
            Success: true,
            IsBinary: true,
            IsTruncated: false,
            Content: string.Empty,
            TotalBytes: totalBytes,
            BytesRead: bytesRead,
            ErrorMessage: null);

    public static TextPreviewResult Failure(string errorMessage) =>
        new(
            Success: false,
            IsBinary: false,
            IsTruncated: false,
            Content: string.Empty,
            TotalBytes: 0,
            BytesRead: 0,
            ErrorMessage: errorMessage);
}
