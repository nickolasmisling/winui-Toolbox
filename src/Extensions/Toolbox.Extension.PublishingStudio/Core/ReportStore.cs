using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace Toolbox.Extension.PublishingStudio.Core;

public sealed class ReportStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public string ReportsDirectory { get; }

    public ReportStore(string? directory = null)
    {
        ReportsDirectory = string.IsNullOrWhiteSpace(directory)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WinUIToolbox",
                "reports")
            : Path.GetFullPath(directory);
    }

    public IReadOnlyList<ReportSummary> ListReports()
    {
        if (!Directory.Exists(ReportsDirectory))
        {
            return Array.Empty<ReportSummary>();
        }

        var list = new List<ReportSummary>();
        foreach (string file in Directory.EnumerateFiles(ReportsDirectory, "*.report.json", SearchOption.TopDirectoryOnly))
        {
            try
            {
                string json = File.ReadAllText(file, Encoding.UTF8);
                ReportDocument? doc = JsonSerializer.Deserialize<ReportDocument>(json, JsonOptions);
                if (doc is not null)
                {
                    list.Add(new ReportSummary(
                        doc.Id,
                        doc.Title,
                        doc.Author,
                        doc.Sections.Count,
                        doc.UpdatedUtc,
                        file));
                }
            }
            catch
            {
                // Skip unreadable report files.
            }
        }

        return list.OrderByDescending(r => r.UpdatedUtc).ToList();
    }

    public ReportDocument LoadReport(string idOrPath)
    {
        if (string.IsNullOrWhiteSpace(idOrPath))
        {
            throw new ArgumentException("Report ID or path cannot be empty.", nameof(idOrPath));
        }

        string path = File.Exists(idOrPath)
            ? Path.GetFullPath(idOrPath)
            : GetPathForId(idOrPath);

        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"Report file not found: {path}", path);
        }

        var info = new FileInfo(path);
        if (info.Length > ReportComposerService.MaxDocumentBytes)
        {
            throw new InvalidOperationException(
                $"Report file '{Path.GetFileName(path)}' ({info.Length:N0} bytes) exceeds the 1 MiB limit.");
        }

        string json = File.ReadAllText(path, Encoding.UTF8);
        ReportDocument doc = JsonSerializer.Deserialize<ReportDocument>(json, JsonOptions)
            ?? throw new InvalidDataException("Failed to deserialize report JSON.");

        doc.FilePath = path;
        doc.SavedBaselineHash = ReportComposerService.ComputeContentHash(doc);
        return doc;
    }

    public void SaveReport(ReportDocument doc)
    {
        ArgumentNullException.ThrowIfNull(doc);
        Directory.CreateDirectory(ReportsDirectory);

        if (string.IsNullOrWhiteSpace(doc.Id))
        {
            doc.Id = Guid.NewGuid().ToString("N")[..12];
        }

        doc.UpdatedUtc = DateTime.UtcNow;
        doc.SavedBaselineHash = ReportComposerService.ComputeContentHash(doc);

        string targetPath = !string.IsNullOrWhiteSpace(doc.FilePath)
            ? Path.GetFullPath(doc.FilePath)
            : GetPathForId(doc.Id);

        doc.FilePath = targetPath;
        ReportComposerService.ValidateSizeLimit(doc);

        string json = JsonSerializer.Serialize(doc, JsonOptions);
        if (Encoding.UTF8.GetByteCount(json) > ReportComposerService.MaxDocumentBytes)
        {
            throw new InvalidOperationException("Serialized report exceeds the 1 MiB limit.");
        }

        string tempPath = Path.Combine(
            Path.GetDirectoryName(targetPath)!,
            $".{Path.GetFileName(targetPath)}.{Guid.NewGuid():N}.tmp");

        File.WriteAllText(tempPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(tempPath, targetPath, overwrite: true);
    }

    public bool DeleteReport(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        string path = GetPathForId(id);
        if (!File.Exists(path)) return false;
        File.Delete(path);
        return true;
    }

    public string GetPathForId(string id)
    {
        string safeId = string.Concat(id.Where(c => char.IsLetterOrDigit(c) || c == '-' || c == '_'));
        if (string.IsNullOrEmpty(safeId)) safeId = "report";
        return Path.Combine(ReportsDirectory, $"{safeId}.report.json");
    }
}
