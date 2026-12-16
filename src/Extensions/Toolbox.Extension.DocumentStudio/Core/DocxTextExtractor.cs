using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace Toolbox.Extension.DocumentStudio.Core;

/// <summary>
/// Extracts headings, paragraphs, and tables from OOXML (.docx) files via <see cref="ZipArchive"/> + <see cref="XDocument"/>.
/// </summary>
public static class DocxTextExtractor
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    public static ExtractionResult Extract(string filePath)
    {
        var sw = Stopwatch.StartNew();
        var result = new ExtractionResult
        {
            SourcePath = filePath,
            Kind = DocumentKind.Docx,
            Method = ExtractionMethod.DocxOpenXml
        };

        using FileStream fs = File.OpenRead(filePath);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Read);

        ZipArchiveEntry? docEntry = archive.GetEntry("word/document.xml");
        if (docEntry is null)
        {
            result.Warnings.Add("word/document.xml was not found in this .docx archive.");
            sw.Stop();
            result.ElapsedMs = sw.ElapsedMilliseconds;
            return result;
        }

        XDocument doc;
        using (Stream s = docEntry.Open())
        {
            doc = XDocument.Load(s);
        }

        XElement? body = doc.Root?.Element(W + "body");
        if (body is null)
        {
            result.Warnings.Add("No <w:body> element found in word/document.xml.");
            sw.Stop();
            result.ElapsedMs = sw.ElapsedMilliseconds;
            return result;
        }

        var pages = new List<StringBuilder> { new() };
        int tableCounter = 0;

        foreach (XElement child in body.Elements())
        {
            if (child.Name == W + "p")
            {
                bool hasPageBreak = child.Descendants(W + "br")
                    .Any(br => string.Equals((string?)br.Attribute(W + "type"), "page", StringComparison.OrdinalIgnoreCase));

                string pText = ExtractParagraphText(child);
                if (!string.IsNullOrEmpty(pText))
                {
                    if (pages[^1].Length > 0) pages[^1].AppendLine();
                    pages[^1].Append(pText);
                }

                if (hasPageBreak)
                {
                    pages.Add(new StringBuilder());
                }
            }
            else if (child.Name == W + "tbl")
            {
                tableCounter++;
                ExtractedTable table = ExtractTable(child, $"Table {tableCounter}");
                result.Tables.Add(table);

                if (pages[^1].Length > 0) pages[^1].AppendLine();
                if (table.Headers.Count > 0)
                {
                    pages[^1].AppendLine(string.Join(" | ", table.Headers));
                }
                foreach (List<string> row in table.Rows)
                {
                    pages[^1].AppendLine(string.Join(" | ", row));
                }
            }
        }

        for (int i = 0; i < pages.Count; i++)
        {
            string text = pages[i].ToString().Trim();
            if (pages.Count > 1 && i == pages.Count - 1 && string.IsNullOrEmpty(text))
            {
                continue;
            }
            result.Pages.Add(new ExtractedPage
            {
                PageNumber = i + 1,
                Text = text
            });
            result.CharCount += text.Length;
        }

        if (result.CharCount == 0 && result.Tables.Count == 0)
        {
            result.Warnings.Add("The DOCX document contains no extractable text or tables.");
        }

        sw.Stop();
        result.ElapsedMs = sw.ElapsedMilliseconds;
        return result;
    }

    private static string ExtractParagraphText(XElement paragraph)
    {
        var sb = new StringBuilder();
        foreach (XNode node in paragraph.DescendantNodes())
        {
            if (node is XElement el)
            {
                if (el.Name == W + "t" || el.Name == W + "delText")
                {
                    sb.Append(el.Value);
                }
                else if (el.Name == W + "tab")
                {
                    sb.Append('\t');
                }
                else if (el.Name == W + "br" && (string?)el.Attribute(W + "type") != "page")
                {
                    sb.Append('\n');
                }
            }
        }
        return sb.ToString();
    }

    private static ExtractedTable ExtractTable(XElement tbl, string name)
    {
        var table = new ExtractedTable { Name = name };
        List<XElement> rows = tbl.Elements(W + "tr").ToList();
        for (int r = 0; r < rows.Count; r++)
        {
            var cells = new List<string>();
            foreach (XElement tc in rows[r].Elements(W + "tc"))
            {
                string cellText = string.Join(" ", tc.Elements(W + "p").Select(ExtractParagraphText)).Trim();
                cells.Add(cellText);
            }

            if (r == 0)
            {
                table.Headers.AddRange(cells);
            }
            else
            {
                table.Rows.Add(cells);
            }
        }
        return table;
    }
}
