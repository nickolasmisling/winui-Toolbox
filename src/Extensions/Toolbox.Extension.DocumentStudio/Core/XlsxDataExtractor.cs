using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace Toolbox.Extension.DocumentStudio.Core;

/// <summary>
/// Extracts every worksheet from an OOXML (.xlsx) workbook into <see cref="ExtractedTable"/>s
/// and text pages, handling shared strings, inline strings, booleans, numbers, and date styles.
/// </summary>
public static class XlsxDataExtractor
{
    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace Rel = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly DateTime ExcelEpoch = new(1899, 12, 30, 0, 0, 0, DateTimeKind.Unspecified);

    public static ExtractionResult Extract(string filePath)
    {
        var sw = Stopwatch.StartNew();
        var result = new ExtractionResult
        {
            SourcePath = filePath,
            Kind = DocumentKind.Xlsx,
            Method = ExtractionMethod.XlsxOpenXml
        };

        using FileStream fs = File.OpenRead(filePath);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Read);

        List<string> sharedStrings = LoadSharedStrings(archive);
        HashSet<int> dateStyleIndices = LoadDateStyleIndices(archive);
        List<(string Name, string TargetPath)> sheets = LoadSheetList(archive);

        if (sheets.Count == 0)
        {
            result.Warnings.Add("No worksheets found in xl/workbook.xml.");
            sw.Stop();
            result.ElapsedMs = sw.ElapsedMilliseconds;
            return result;
        }

        for (int i = 0; i < sheets.Count; i++)
        {
            (string sheetName, string targetPath) = sheets[i];
            ZipArchiveEntry? sheetEntry = archive.GetEntry(targetPath);
            if (sheetEntry is null)
            {
                result.Warnings.Add($"Worksheet entry '{targetPath}' missing for sheet '{sheetName}'.");
                continue;
            }

            XDocument sheetDoc;
            using (Stream s = sheetEntry.Open())
            {
                sheetDoc = XDocument.Load(s);
            }

            ExtractedTable table = ParseWorksheet(sheetDoc, sheetName, sharedStrings, dateStyleIndices);
            result.Tables.Add(table);

            var sb = new StringBuilder();
            sb.AppendLine($"[{sheetName}]");
            if (table.Headers.Count > 0)
            {
                sb.AppendLine(string.Join("\t", table.Headers));
            }
            foreach (List<string> row in table.Rows)
            {
                sb.AppendLine(string.Join("\t", row));
            }

            string text = sb.ToString().TrimEnd();
            result.Pages.Add(new ExtractedPage
            {
                PageNumber = i + 1,
                Text = text
            });
            result.CharCount += text.Length;
        }

        sw.Stop();
        result.ElapsedMs = sw.ElapsedMilliseconds;
        return result;
    }

    private static List<string> LoadSharedStrings(ZipArchive archive)
    {
        var list = new List<string>();
        ZipArchiveEntry? entry = archive.GetEntry("xl/sharedStrings.xml");
        if (entry is null) return list;

        using Stream s = entry.Open();
        XDocument doc = XDocument.Load(s);
        foreach (XElement si in doc.Root?.Elements(Main + "si") ?? Enumerable.Empty<XElement>())
        {
            string val = string.Concat(si.Descendants(Main + "t").Select(t => t.Value));
            list.Add(val);
        }
        return list;
    }

    private static HashSet<int> LoadDateStyleIndices(ZipArchive archive)
    {
        var dateIndices = new HashSet<int>();
        ZipArchiveEntry? entry = archive.GetEntry("xl/styles.xml");
        if (entry is null) return dateIndices;

        using Stream s = entry.Open();
        XDocument doc = XDocument.Load(s);
        XElement? cellXfs = doc.Root?.Element(Main + "cellXfs");
        if (cellXfs is null) return dateIndices;

        var customDateFmtIds = new HashSet<int>();
        XElement? numFmts = doc.Root?.Element(Main + "numFmts");
        if (numFmts is not null)
        {
            foreach (XElement nf in numFmts.Elements(Main + "numFmt"))
            {
                if (int.TryParse((string?)nf.Attribute("numFmtId"), out int id))
                {
                    string code = ((string?)nf.Attribute("formatCode") ?? string.Empty).ToLowerInvariant();
                    if (code.Contains('y') || code.Contains('d') || (code.Contains('m') && !code.Contains("0.0")))
                    {
                        customDateFmtIds.Add(id);
                    }
                }
            }
        }

        int idx = 0;
        foreach (XElement xf in cellXfs.Elements(Main + "xf"))
        {
            if (int.TryParse((string?)xf.Attribute("numFmtId"), out int fmtId))
            {
                if ((fmtId >= 14 && fmtId <= 22) || (fmtId >= 45 && fmtId <= 47) || customDateFmtIds.Contains(fmtId))
                {
                    dateIndices.Add(idx);
                }
            }
            idx++;
        }

        return dateIndices;
    }

    private static List<(string Name, string TargetPath)> LoadSheetList(ZipArchive archive)
    {
        var sheets = new List<(string, string)>();
        ZipArchiveEntry? wbEntry = archive.GetEntry("xl/workbook.xml");
        if (wbEntry is null) return sheets;

        var relMap = new Dictionary<string, string>(StringComparer.Ordinal);
        ZipArchiveEntry? relEntry = archive.GetEntry("xl/_rels/workbook.xml.rels");
        if (relEntry is not null)
        {
            using Stream rs = relEntry.Open();
            XDocument relDoc = XDocument.Load(rs);
            foreach (XElement r in relDoc.Root?.Elements(Rel + "Relationship") ?? Enumerable.Empty<XElement>())
            {
                string? id = (string?)r.Attribute("Id");
                string? target = (string?)r.Attribute("Target");
                if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(target))
                {
                    string normalized = target.TrimStart('/');
                    if (!normalized.StartsWith("xl/", StringComparison.OrdinalIgnoreCase))
                    {
                        normalized = "xl/" + normalized;
                    }
                    relMap[id] = normalized;
                }
            }
        }

        using Stream ws = wbEntry.Open();
        XDocument wbDoc = XDocument.Load(ws);
        int index = 1;
        foreach (XElement sheet in wbDoc.Root?.Element(Main + "sheets")?.Elements(Main + "sheet") ?? Enumerable.Empty<XElement>())
        {
            string name = (string?)sheet.Attribute("name") ?? $"Sheet{index}";
            string? rId = (string?)sheet.Attribute(R + "id");
            string target = (rId is not null && relMap.TryGetValue(rId, out string? mapped))
                ? mapped
                : $"xl/worksheets/sheet{index}.xml";
            sheets.Add((name, target));
            index++;
        }

        return sheets;
    }

    private static ExtractedTable ParseWorksheet(
        XDocument doc,
        string sheetName,
        List<string> sharedStrings,
        HashSet<int> dateStyleIndices)
    {
        var table = new ExtractedTable { Name = sheetName };
        XElement? sheetData = doc.Root?.Element(Main + "sheetData");
        if (sheetData is null) return table;

        var rawRows = new List<List<string>>();
        int maxCols = 0;

        foreach (XElement rowEl in sheetData.Elements(Main + "row"))
        {
            var rowCells = new List<string>();
            foreach (XElement cEl in rowEl.Elements(Main + "c"))
            {
                string? refStr = (string?)cEl.Attribute("r");
                int colIndex = string.IsNullOrEmpty(refStr) ? rowCells.Count : ParseColumnIndex(refStr);
                while (rowCells.Count <= colIndex)
                {
                    rowCells.Add(string.Empty);
                }

                rowCells[colIndex] = ReadCellValue(cEl, sharedStrings, dateStyleIndices);
            }

            if (rowCells.Count > maxCols) maxCols = rowCells.Count;
            rawRows.Add(rowCells);
        }

        for (int r = 0; r < rawRows.Count; r++)
        {
            while (rawRows[r].Count < maxCols) rawRows[r].Add(string.Empty);
            if (r == 0) table.Headers.AddRange(rawRows[r]);
            else table.Rows.Add(rawRows[r]);
        }

        return table;
    }

    private static string ReadCellValue(XElement cEl, List<string> sharedStrings, HashSet<int> dateStyleIndices)
    {
        string type = (string?)cEl.Attribute("t") ?? string.Empty;
        if (type == "inlineStr")
        {
            return string.Concat(cEl.Descendants(Main + "t").Select(t => t.Value));
        }

        string? v = cEl.Element(Main + "v")?.Value;
        if (v is null) return string.Empty;

        switch (type)
        {
            case "s":
                if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int ssIdx) &&
                    ssIdx >= 0 && ssIdx < sharedStrings.Count)
                {
                    return sharedStrings[ssIdx];
                }
                return v;

            case "b":
                return v == "1" ? "TRUE" : "FALSE";

            case "str":
            case "e":
                return v;

            default:
                if (int.TryParse((string?)cEl.Attribute("s"), out int styleIdx) &&
                    dateStyleIndices.Contains(styleIdx) &&
                    double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double serial))
                {
                    return ExcelEpoch.AddDays(serial).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                }
                return v;
        }
    }

    private static int ParseColumnIndex(string cellRef)
    {
        int col = 0;
        foreach (char ch in cellRef)
        {
            if (char.IsLetter(ch))
            {
                col = (col * 26) + (char.ToUpperInvariant(ch) - 'A' + 1);
            }
            else
            {
                break;
            }
        }
        return Math.Max(0, col - 1);
    }
}
