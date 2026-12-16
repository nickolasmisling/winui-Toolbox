using System;
using System.Collections.Generic;
using System.Text;

namespace Toolbox.Extension.DocumentStudio.Core;

/// <summary>
/// Parses Markdown-like block text (# headings, - bullets, | tables |, --- page breaks, paragraphs)
/// into a <see cref="DocumentSpec"/>, and CSV/TSV text into a <see cref="SheetSpec"/>.
/// </summary>
public static class MarkdownBlockParser
{
    public static DocumentSpec ParseDocument(string title, string author, string text)
    {
        var spec = new DocumentSpec
        {
            Title = string.IsNullOrWhiteSpace(title) ? "Untitled Document" : title.Trim(),
            Author = string.IsNullOrWhiteSpace(author) ? "Document Studio" : author.Trim()
        };

        if (string.IsNullOrWhiteSpace(text))
        {
            return spec;
        }

        string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var paragraphBuffer = new List<string>();
        var bulletBuffer = new List<string>();
        var tableLines = new List<string>();

        void FlushParagraph()
        {
            if (paragraphBuffer.Count == 0) return;
            spec.Blocks.Add(new ParagraphBlock(string.Join(" ", paragraphBuffer)));
            paragraphBuffer.Clear();
        }

        void FlushBullets()
        {
            if (bulletBuffer.Count == 0) return;
            spec.Blocks.Add(new BulletListBlock(bulletBuffer.ToArray()));
            bulletBuffer.Clear();
        }

        void FlushTable()
        {
            if (tableLines.Count == 0) return;
            var parsedRows = new List<List<string>>();
            foreach (string raw in tableLines)
            {
                List<string> cells = SplitPipeRow(raw);
                if (IsSeparatorRow(cells))
                {
                    continue;
                }
                parsedRows.Add(cells);
            }

            if (parsedRows.Count > 0)
            {
                int colCount = 0;
                foreach (var r in parsedRows)
                {
                    if (r.Count > colCount) colCount = r.Count;
                }

                static string[] Normalize(List<string> row, int cols)
                {
                    var arr = new string[cols];
                    for (int i = 0; i < cols; i++)
                    {
                        arr[i] = i < row.Count ? row[i] : string.Empty;
                    }
                    return arr;
                }

                string[] headers = Normalize(parsedRows[0], colCount);
                var body = new List<IReadOnlyList<string>>();
                for (int i = 1; i < parsedRows.Count; i++)
                {
                    body.Add(Normalize(parsedRows[i], colCount));
                }

                spec.Blocks.Add(new TableBlock(headers, body));
            }

            tableLines.Clear();
        }

        foreach (string rawLine in lines)
        {
            string line = rawLine.TrimEnd();
            string trimmed = line.Trim();

            if (string.IsNullOrWhiteSpace(trimmed))
            {
                FlushParagraph();
                FlushBullets();
                FlushTable();
                continue;
            }

            if (trimmed is "---" or "***" or "===pagebreak===")
            {
                FlushParagraph();
                FlushBullets();
                FlushTable();
                spec.Blocks.Add(new PageBreakBlock());
                continue;
            }

            if (trimmed.StartsWith('|') && trimmed.EndsWith('|') && trimmed.Length >= 2)
            {
                FlushParagraph();
                FlushBullets();
                tableLines.Add(trimmed);
                continue;
            }

            FlushTable();

            if (trimmed.StartsWith("### ", StringComparison.Ordinal))
            {
                FlushParagraph();
                FlushBullets();
                spec.Blocks.Add(new HeadingBlock(3, trimmed[4..].Trim()));
                continue;
            }

            if (trimmed.StartsWith("## ", StringComparison.Ordinal))
            {
                FlushParagraph();
                FlushBullets();
                spec.Blocks.Add(new HeadingBlock(2, trimmed[3..].Trim()));
                continue;
            }

            if (trimmed.StartsWith("# ", StringComparison.Ordinal))
            {
                FlushParagraph();
                FlushBullets();
                spec.Blocks.Add(new HeadingBlock(1, trimmed[2..].Trim()));
                continue;
            }

            if (trimmed.StartsWith("- ", StringComparison.Ordinal) ||
                trimmed.StartsWith("* ", StringComparison.Ordinal))
            {
                FlushParagraph();
                bulletBuffer.Add(trimmed[2..].Trim());
                continue;
            }

            FlushBullets();
            paragraphBuffer.Add(trimmed);
        }

        FlushParagraph();
        FlushBullets();
        FlushTable();
        return spec;
    }

    public static SheetSpec ParseDelimitedSheet(string sheetName, string text, bool hasHeaderRow = true)
    {
        var sheet = new SheetSpec
        {
            Name = string.IsNullOrWhiteSpace(sheetName) ? "Sheet1" : sheetName.Trim(),
            HasHeaderRow = hasHeaderRow
        };

        if (string.IsNullOrWhiteSpace(text))
        {
            return sheet;
        }

        string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        char delimiter = DetectDelimiter(normalized);

        foreach (List<string> rawCells in ParseDelimitedRows(normalized, delimiter))
        {
            if (rawCells.Count == 1 && string.IsNullOrWhiteSpace(rawCells[0]))
            {
                continue;
            }

            var row = new List<SheetCell>(rawCells.Count);
            foreach (string cell in rawCells)
            {
                row.Add(SheetCell.ParseTyped(cell));
            }
            sheet.Rows.Add(row);
        }

        return sheet;
    }

    public static string FormatSheetAsCsv(SheetSpec sheet)
    {
        var sb = new StringBuilder();
        foreach (List<SheetCell> row in sheet.Rows)
        {
            for (int c = 0; c < row.Count; c++)
            {
                if (c > 0) sb.Append(',');
                string val = row[c].DisplayText;
                if (val.Contains(',') || val.Contains('"') || val.Contains('\n'))
                {
                    sb.Append('"').Append(val.Replace("\"", "\"\"")).Append('"');
                }
                else
                {
                    sb.Append(val);
                }
            }
            sb.AppendLine();
        }
        return sb.ToString();
    }

    private static char DetectDelimiter(string text)
    {
        int firstNewline = text.IndexOf('\n');
        string firstLine = firstNewline >= 0 ? text[..firstNewline] : text;
        int tabs = 0;
        int commas = 0;
        foreach (char ch in firstLine)
        {
            if (ch == '\t') tabs++;
            else if (ch == ',') commas++;
        }
        return tabs > commas ? '\t' : ',';
    }

    private static List<List<string>> ParseDelimitedRows(string input, char delimiter)
    {
        var rows = new List<List<string>>();
        var currentRow = new List<string>();
        var cell = new StringBuilder();
        bool inQuotes = false;

        for (int i = 0; i < input.Length; i++)
        {
            char ch = input[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < input.Length && input[i + 1] == '"')
                    {
                        cell.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    cell.Append(ch);
                }
            }
            else
            {
                if (ch == '"')
                {
                    inQuotes = true;
                }
                else if (ch == delimiter)
                {
                    currentRow.Add(cell.ToString());
                    cell.Clear();
                }
                else if (ch == '\n')
                {
                    currentRow.Add(cell.ToString());
                    cell.Clear();
                    rows.Add(currentRow);
                    currentRow = new List<string>();
                }
                else
                {
                    cell.Append(ch);
                }
            }
        }

        if (cell.Length > 0 || currentRow.Count > 0)
        {
            currentRow.Add(cell.ToString());
            rows.Add(currentRow);
        }

        return rows;
    }

    private static List<string> SplitPipeRow(string line)
    {
        string inner = line.Trim();
        if (inner.StartsWith('|')) inner = inner[1..];
        if (inner.EndsWith('|')) inner = inner[..^1];

        string[] parts = inner.Split('|');
        var cells = new List<string>(parts.Length);
        foreach (string part in parts)
        {
            cells.Add(part.Trim());
        }
        return cells;
    }

    private static bool IsSeparatorRow(List<string> cells)
    {
        if (cells.Count == 0) return false;
        foreach (string cell in cells)
        {
            string t = cell.Trim();
            if (t.Length == 0) return false;
            foreach (char c in t)
            {
                if (c != '-' && c != ':') return false;
            }
        }
        return true;
    }
}
