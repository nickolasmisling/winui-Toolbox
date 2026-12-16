using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;

namespace Toolbox.Extension.DocumentStudio.Core;

public enum ExportFormat
{
    Txt,
    Json,
    Csv,
    Markdown
}

/// <summary>
/// Exports an <see cref="ExtractionResult"/> to TXT, JSON, CSV, or Markdown.
/// </summary>
public static class ExtractionExporter
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static string Export(ExtractionResult result, ExportFormat format)
    {
        ArgumentNullException.ThrowIfNull(result);

        return format switch
        {
            ExportFormat.Txt => result.FullText,
            ExportFormat.Json => ExportJson(result),
            ExportFormat.Csv => ExportCsv(result),
            ExportFormat.Markdown => ExportMarkdown(result),
            _ => result.FullText
        };
    }

    private static string ExportJson(ExtractionResult result)
    {
        var payload = new
        {
            sourcePath = result.SourcePath,
            kind = result.Kind.ToString(),
            method = result.Method.ToString(),
            charCount = result.CharCount,
            elapsedMs = result.ElapsedMs,
            detectedLanguage = result.DetectedLanguage,
            warnings = result.Warnings,
            pages = result.Pages.ConvertAll(p => new
            {
                pageNumber = p.PageNumber,
                text = p.Text,
                wordBoxCount = p.WordBoxes.Count
            }),
            tables = result.Tables.ConvertAll(t => new
            {
                name = t.Name,
                headers = t.Headers,
                rows = t.Rows
            })
        };
        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    private static string ExportCsv(ExtractionResult result)
    {
        var sb = new StringBuilder();
        if (result.Tables.Count > 0)
        {
            ExtractedTable primary = result.Tables[0];
            if (primary.Headers.Count > 0)
            {
                AppendCsvRow(sb, primary.Headers);
            }
            foreach (List<string> row in primary.Rows)
            {
                AppendCsvRow(sb, row);
            }
            return sb.ToString();
        }

        // Fallback: export page text lines as a 2-column CSV (Page, Text)
        sb.AppendLine("Page,Line");
        foreach (ExtractedPage page in result.Pages)
        {
            string[] lines = page.Text.Replace("\r\n", "\n").Split('\n');
            foreach (string line in lines)
            {
                AppendCsvRow(sb, [page.PageNumber.ToString(), line]);
            }
        }
        return sb.ToString();
    }

    private static string ExportMarkdown(ExtractionResult result)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# Extracted Document: {System.IO.Path.GetFileName(result.SourcePath)}");
        sb.AppendLine();
        sb.AppendLine($"- **Kind:** {result.Kind}");
        sb.AppendLine($"- **Method:** {result.Method}");
        sb.AppendLine($"- **Characters:** {result.CharCount}");
        sb.AppendLine($"- **Elapsed:** {result.ElapsedMs} ms");
        if (!string.IsNullOrEmpty(result.DetectedLanguage))
        {
            sb.AppendLine($"- **OCR Language:** {result.DetectedLanguage}");
        }
        sb.AppendLine();

        foreach (ExtractedPage page in result.Pages)
        {
            sb.AppendLine($"## Page {page.PageNumber}");
            sb.AppendLine();
            sb.AppendLine(page.Text);
            sb.AppendLine();
        }

        foreach (ExtractedTable table in result.Tables)
        {
            sb.AppendLine($"## Table: {table.Name}");
            sb.AppendLine();
            if (table.Headers.Count > 0)
            {
                sb.AppendLine("| " + string.Join(" | ", table.Headers) + " |");
                sb.AppendLine("| " + string.Join(" | ", table.Headers.ConvertAll(_ => "---")) + " |");
            }
            foreach (List<string> row in table.Rows)
            {
                sb.AppendLine("| " + string.Join(" | ", row) + " |");
            }
            sb.AppendLine();
        }

        return sb.ToString();
    }

    private static void AppendCsvRow(StringBuilder sb, IReadOnlyList<string> cells)
    {
        for (int i = 0; i < cells.Count; i++)
        {
            if (i > 0) sb.Append(',');
            string v = cells[i] ?? string.Empty;
            if (v.Contains(',') || v.Contains('"') || v.Contains('\n') || v.Contains('\r'))
            {
                sb.Append('"').Append(v.Replace("\"", "\"\"")).Append('"');
            }
            else
            {
                sb.Append(v);
            }
        }
        sb.AppendLine();
    }
}
