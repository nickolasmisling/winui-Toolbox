using System;
using System.Collections.Generic;
using System.Globalization;

namespace Toolbox.Extension.DocumentStudio.Core;

public enum DocumentKind
{
    Pdf,
    Docx,
    Xlsx,
    Image,
    PlainText
}

public abstract record DocumentBlock;

public sealed record HeadingBlock(int Level, string Text) : DocumentBlock;

public sealed record ParagraphBlock(string Text) : DocumentBlock;

public sealed record BulletListBlock(IReadOnlyList<string> Items) : DocumentBlock;

public sealed record TableBlock(
    IReadOnlyList<string> Headers,
    IReadOnlyList<IReadOnlyList<string>> Rows) : DocumentBlock;

public sealed record PageBreakBlock() : DocumentBlock;

public sealed class DocumentSpec
{
    public string Title { get; set; } = "Untitled Document";
    public string Author { get; set; } = "Document Studio";
    public List<DocumentBlock> Blocks { get; set; } = new();
}

public enum SheetCellKind
{
    Empty,
    String,
    Number,
    Bool,
    Date
}

public readonly record struct SheetCell(
    SheetCellKind Kind,
    string? StringValue,
    double? NumberValue,
    bool? BoolValue,
    DateTime? DateValue)
{
    public static SheetCell Empty() => new(SheetCellKind.Empty, null, null, null, null);

    public static SheetCell FromString(string? value) =>
        string.IsNullOrEmpty(value)
            ? Empty()
            : new(SheetCellKind.String, value, null, null, null);

    public static SheetCell FromNumber(double value) =>
        new(SheetCellKind.Number, null, value, null, null);

    public static SheetCell FromBool(bool value) =>
        new(SheetCellKind.Bool, null, null, value, null);

    public static SheetCell FromDate(DateTime value) =>
        new(SheetCellKind.Date, null, null, null, value);

    public string DisplayText => Kind switch
    {
        SheetCellKind.Empty => string.Empty,
        SheetCellKind.String => StringValue ?? string.Empty,
        SheetCellKind.Number => NumberValue?.ToString("G", CultureInfo.InvariantCulture) ?? string.Empty,
        SheetCellKind.Bool => BoolValue == true ? "TRUE" : "FALSE",
        SheetCellKind.Date => DateValue?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty,
        _ => string.Empty
    };

    /// <summary>
    /// Infers a typed cell from raw user text (number, bool, ISO date, or string).
    /// </summary>
    public static SheetCell ParseTyped(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return Empty();
        }

        string trimmed = raw.Trim();
        if (string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase))
        {
            return FromBool(true);
        }

        if (string.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase))
        {
            return FromBool(false);
        }

        if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out double num) &&
            !double.IsNaN(num) && !double.IsInfinity(num))
        {
            return FromNumber(num);
        }

        if (DateTime.TryParseExact(
                trimmed,
                ["yyyy-MM-dd", "yyyy/MM/dd", "yyyy-MM-ddTHH:mm:ss"],
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out DateTime dt))
        {
            return FromDate(dt);
        }

        return FromString(raw);
    }
}

public sealed class SheetSpec
{
    public string Name { get; set; } = "Sheet1";
    public List<List<SheetCell>> Rows { get; set; } = new();
    public bool HasHeaderRow { get; set; } = true;
    public List<double> ColumnWidths { get; set; } = new();
}

public sealed class WorkbookSpec
{
    public string Title { get; set; } = "Workbook";
    public string Author { get; set; } = "Document Studio";
    public List<SheetSpec> Sheets { get; set; } = new();
}

public enum ExtractionMethod
{
    Auto,
    PdfTextLayer,
    DocxOpenXml,
    XlsxOpenXml,
    WindowsOcr,
    PdfOcrFallback
}

public sealed record WordBox(
    string Text,
    double X,
    double Y,
    double Width,
    double Height);

public sealed class ExtractedPage
{
    public int PageNumber { get; set; }
    public string Text { get; set; } = string.Empty;
    public List<WordBox> WordBoxes { get; set; } = new();
}

public sealed class ExtractedTable
{
    public string Name { get; set; } = string.Empty;
    public List<string> Headers { get; set; } = new();
    public List<List<string>> Rows { get; set; } = new();
}

public sealed class ExtractionResult
{
    public string SourcePath { get; set; } = string.Empty;
    public DocumentKind Kind { get; set; }
    public ExtractionMethod Method { get; set; }
    public List<ExtractedPage> Pages { get; set; } = new();
    public List<ExtractedTable> Tables { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
    public long ElapsedMs { get; set; }
    public int CharCount { get; set; }
    public string? DetectedLanguage { get; set; }

    public string FullText
    {
        get
        {
            if (Pages.Count == 0)
            {
                return string.Empty;
            }

            if (Pages.Count == 1)
            {
                return Pages[0].Text;
            }

            return string.Join(Environment.NewLine + Environment.NewLine,
                Pages.ConvertAll(p => $"--- Page {p.PageNumber} ---{Environment.NewLine}{p.Text}"));
        }
    }
}

public enum DocumentJobKind
{
    Generate,
    Extract
}

public enum DocumentJobStatus
{
    Queued,
    Running,
    Succeeded,
    Failed,
    Cancelled
}

public sealed class DocumentJob
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public DocumentJobKind Kind { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? SourcePath { get; set; }
    public DocumentKind TargetKind { get; set; }
    public ExtractionMethod ExtractionMethod { get; set; } = ExtractionMethod.Auto;
    public DocumentJobStatus Status { get; set; } = DocumentJobStatus.Queued;
    public int Progress { get; set; }
    public string StatusMessage { get; set; } = "Queued";
    public string? ResultPath { get; set; }
    public string? Error { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? StartedUtc { get; set; }
    public DateTime? CompletedUtc { get; set; }
    public ExtractionResult? ExtractionResult { get; set; }

    public double DurationMs =>
        StartedUtc.HasValue && CompletedUtc.HasValue
            ? Math.Max(0, (CompletedUtc.Value - StartedUtc.Value).TotalMilliseconds)
            : 0;
}

public sealed class DocumentJobSummary
{
    public string Id { get; set; } = string.Empty;
    public DocumentJobKind Kind { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? SourcePath { get; set; }
    public DocumentKind TargetKind { get; set; }
    public ExtractionMethod ExtractionMethod { get; set; }
    public DocumentJobStatus Status { get; set; }
    public string? ResultPath { get; set; }
    public string? Error { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime? StartedUtc { get; set; }
    public DateTime? CompletedUtc { get; set; }
}
