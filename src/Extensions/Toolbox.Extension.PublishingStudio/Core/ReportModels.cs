using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Toolbox.Extension.PublishingStudio.Core;

public enum ReportTemplateKind
{
    Blank,
    DesignDoc,
    Adr,
    IncidentPostmortem
}

public sealed class ReportSection
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Heading { get; set; } = "Untitled Section";
    public int Level { get; set; } = 2;
    public string Body { get; set; } = string.Empty;
    public bool IsCollapsed { get; set; }
}

public sealed class ReportReference
{
    public string Id { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public string CitationText { get; set; } = string.Empty;
}

public sealed class ReportDocument
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Title { get; set; } = "Untitled Report";
    public string Author { get; set; } = string.Empty;
    public List<ReportSection> Sections { get; set; } = new();
    public List<ReportReference> References { get; set; } = new();
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
    public string? FilePath { get; set; }
    public string SavedBaselineHash { get; set; } = string.Empty;

    [JsonIgnore]
    public string? LastExportedMarkdownPath { get; set; }

    [JsonIgnore]
    public string? LastExportedMarkdownHash { get; set; }

    [JsonIgnore]
    public string? LastExportedHtmlPath { get; set; }

    [JsonIgnore]
    public string? LastExportedHtmlHash { get; set; }
}

public sealed record TocEntry(int Index, int Level, string Heading, string AnchorId);

public sealed record ReportSummary(string Id, string Title, string Author, int SectionCount, DateTime UpdatedUtc, string FilePath);
