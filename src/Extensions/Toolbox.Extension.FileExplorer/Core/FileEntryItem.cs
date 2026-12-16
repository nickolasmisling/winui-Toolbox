#nullable enable

using System;
using System.Globalization;
using System.IO;

namespace Toolbox.Extension.FileExplorer.Core;

public sealed class FileEntryItem
{
    public FileEntryItem(
        string name,
        string fullPath,
        bool isDirectory,
        long sizeBytes,
        DateTime lastModified,
        string extension,
        string iconGlyph,
        string typeDescription,
        bool isHidden = false)
    {
        Name = name ?? throw new ArgumentNullException(nameof(name));
        FullPath = fullPath ?? throw new ArgumentNullException(nameof(fullPath));
        IsDirectory = isDirectory;
        SizeBytes = isDirectory ? 0 : Math.Max(0, sizeBytes);
        FormattedSize = isDirectory ? string.Empty : FormatSize(SizeBytes);
        LastModified = lastModified;
        Extension = isDirectory ? string.Empty : NormalizeExtension(extension);
        IconGlyph = iconGlyph;
        TypeDescription = typeDescription;
        IsHidden = isHidden;
    }

    public string Name { get; }

    public string FullPath { get; }

    public bool IsDirectory { get; }

    public long SizeBytes { get; }

    public string FormattedSize { get; }

    public DateTime LastModified { get; }

    public string FormattedLastModified =>
        LastModified == DateTime.MinValue
            ? string.Empty
            : LastModified.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    public string Extension { get; }

    public string IconGlyph { get; }

    public string TypeDescription { get; }

    public bool IsHidden { get; }

    public bool IsJsonFile => !IsDirectory && Extension.Equals(".json", StringComparison.OrdinalIgnoreCase);

    public bool IsImageFile => !IsDirectory && FileSystemService.IsImageExtension(Extension);

    public static FileEntryItem FromDirectoryInfo(DirectoryInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);

        var isHidden = false;
        var lastWrite = DateTime.MinValue;
        try
        {
            isHidden = (info.Attributes & FileAttributes.Hidden) != 0;
            lastWrite = info.LastWriteTime;
        }
        catch
        {
            // Ignore metadata access issues on restricted directories.
        }

        var (glyph, typeDesc) = GetTypeMetadata(string.Empty, isDirectory: true);
        return new FileEntryItem(
            name: info.Name,
            fullPath: info.FullName,
            isDirectory: true,
            sizeBytes: 0,
            lastModified: lastWrite,
            extension: string.Empty,
            iconGlyph: glyph,
            typeDescription: typeDesc,
            isHidden: isHidden);
    }

    public static FileEntryItem FromFileInfo(FileInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);

        long size = 0;
        var isHidden = false;
        var lastWrite = DateTime.MinValue;
        try
        {
            size = info.Length;
            isHidden = (info.Attributes & FileAttributes.Hidden) != 0;
            lastWrite = info.LastWriteTime;
        }
        catch
        {
            // Ignore metadata access issues on locked or restricted files.
        }

        var ext = NormalizeExtension(info.Extension);
        var (glyph, typeDesc) = GetTypeMetadata(ext, isDirectory: false);
        return new FileEntryItem(
            name: info.Name,
            fullPath: info.FullName,
            isDirectory: false,
            sizeBytes: size,
            lastModified: lastWrite,
            extension: ext,
            iconGlyph: glyph,
            typeDescription: typeDesc,
            isHidden: isHidden);
    }

    public static string FormatSize(long bytes)
    {
        if (bytes < 0)
        {
            bytes = 0;
        }

        string[] units = ["B", "KB", "MB", "GB", "TB", "PB"];
        double value = bytes;
        var unitIndex = 0;

        while (value >= 1024.0 && unitIndex < units.Length - 1)
        {
            value /= 1024.0;
            unitIndex++;
        }

        return unitIndex == 0
            ? $"{bytes} B"
            : string.Format(CultureInfo.InvariantCulture, "{0:0.##} {1}", value, units[unitIndex]);
    }

    public static string NormalizeExtension(string? extension)
    {
        if (string.IsNullOrWhiteSpace(extension))
        {
            return string.Empty;
        }

        var trimmed = extension.Trim().ToLowerInvariant();
        return trimmed.StartsWith('.') ? trimmed : "." + trimmed;
    }

    public static (string Glyph, string TypeDescription) GetTypeMetadata(string? extension, bool isDirectory)
    {
        if (isDirectory)
        {
            return ("\uE8B7", "Folder");
        }

        var ext = NormalizeExtension(extension);
        return ext switch
        {
            ".json" or ".jsonc" => ("\uE943", "JSON File"),
            ".cs" => ("\uE943", "C# Source File"),
            ".csproj" or ".sln" or ".props" or ".targets" => ("\uE943", "Project File"),
            ".xml" or ".xaml" or ".config" => ("\uE943", "XML File"),
            ".js" or ".mjs" or ".cjs" => ("\uE943", "JavaScript File"),
            ".ts" or ".tsx" or ".jsx" => ("\uE943", "TypeScript File"),
            ".py" => ("\uE943", "Python Script"),
            ".ps1" or ".psm1" or ".bat" or ".cmd" or ".sh" => ("\uE756", "Script File"),
            ".html" or ".htm" => ("\uE774", "HTML Document"),
            ".css" or ".scss" or ".less" => ("\uE943", "Stylesheet"),
            ".yml" or ".yaml" or ".toml" or ".ini" => ("\uE90F", "Configuration File"),
            ".sql" => ("\uE8F1", "SQL Script"),
            ".md" or ".markdown" => ("\uE8A5", "Markdown Document"),
            ".txt" or ".log" or ".csv" => ("\uE8A5", ext == ".csv" ? "CSV File" : ext == ".log" ? "Log File" : "Text Document"),
            ".png" => ("\uEB9F", "PNG Image"),
            ".jpg" or ".jpeg" => ("\uEB9F", "JPEG Image"),
            ".gif" => ("\uEB9F", "GIF Image"),
            ".bmp" => ("\uEB9F", "Bitmap Image"),
            ".webp" => ("\uEB9F", "WebP Image"),
            ".svg" or ".ico" => ("\uEB9F", "Image File"),
            ".pdf" => ("\uEA90", "PDF Document"),
            ".zip" or ".7z" or ".rar" or ".tar" or ".gz" => ("\uF012", "Archive"),
            ".exe" or ".msi" => ("\uE756", "Application"),
            ".dll" or ".pdb" => ("\uE74C", "Library File"),
            ".mp3" or ".wav" or ".flac" or ".ogg" => ("\uE8D6", "Audio File"),
            ".mp4" or ".mkv" or ".avi" or ".mov" or ".webm" => ("\uE714", "Video File"),
            "" => ("\uE7C3", "File"),
            _ => ("\uE7C3", $"{ext.TrimStart('.').ToUpperInvariant()} File")
        };
    }

    public override string ToString() => $"{Name} ({FullPath})";
}
