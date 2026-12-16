using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace Toolbox.Extension.DocumentStudio.Core;

/// <summary>
/// Minimal valid SpreadsheetML (.xlsx) writer using <see cref="ZipArchive"/>.
/// Supports multiple sheets, typed cells (string via sharedStrings, number, bool, date),
/// bold header style, column widths, and frozen header row.
/// </summary>
public static class XlsxWriter
{
    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly DateTime ExcelEpoch = new(1899, 12, 30, 0, 0, 0, DateTimeKind.Unspecified);

    public static byte[] Write(WorkbookSpec workbook, string? outputPath = null)
    {
        ArgumentNullException.ThrowIfNull(workbook);
        if (workbook.Sheets.Count == 0)
        {
            workbook.Sheets.Add(new SheetSpec { Name = "Sheet1" });
        }

        var sharedStrings = new List<string>();
        var sharedStringIndex = new Dictionary<string, int>(StringComparer.Ordinal);

        int InternString(string s)
        {
            if (sharedStringIndex.TryGetValue(s, out int idx))
            {
                return idx;
            }
            idx = sharedStrings.Count;
            sharedStrings.Add(s);
            sharedStringIndex[s] = idx;
            return idx;
        }

        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            AddXmlEntry(archive, "[Content_Types].xml", BuildContentTypes(workbook.Sheets.Count));
            AddXmlEntry(archive, "_rels/.rels", BuildRootRels());
            AddXmlEntry(archive, "xl/_rels/workbook.xml.rels", BuildWorkbookRels(workbook.Sheets.Count));
            AddXmlEntry(archive, "xl/workbook.xml", BuildWorkbookXml(workbook));
            AddXmlEntry(archive, "xl/styles.xml", BuildStylesXml());

            for (int i = 0; i < workbook.Sheets.Count; i++)
            {
                AddXmlEntry(archive, $"xl/worksheets/sheet{i + 1}.xml", BuildSheetXml(workbook.Sheets[i], InternString));
            }

            AddXmlEntry(archive, "xl/sharedStrings.xml", BuildSharedStringsXml(sharedStrings));
        }

        byte[] bytes = ms.ToArray();
        if (!string.IsNullOrWhiteSpace(outputPath))
        {
            string? dir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllBytes(outputPath, bytes);
        }

        return bytes;
    }

    private static XDocument BuildContentTypes(int sheetCount)
    {
        XNamespace ct = "http://schemas.openxmlformats.org/package/2006/content-types";
        var root = new XElement(ct + "Types",
            new XElement(ct + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
            new XElement(ct + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
            new XElement(ct + "Override", new XAttribute("PartName", "/xl/workbook.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml")),
            new XElement(ct + "Override", new XAttribute("PartName", "/xl/styles.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml")),
            new XElement(ct + "Override", new XAttribute("PartName", "/xl/sharedStrings.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.sharedStrings+xml")));

        for (int i = 1; i <= sheetCount; i++)
        {
            root.Add(new XElement(ct + "Override",
                new XAttribute("PartName", $"/xl/worksheets/sheet{i}.xml"),
                new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml")));
        }

        return new XDocument(new XDeclaration("1.0", "utf-8", "yes"), root);
    }

    private static XDocument BuildRootRels()
    {
        XNamespace rel = "http://schemas.openxmlformats.org/package/2006/relationships";
        return new XDocument(
            new XDeclaration("1.0", "utf-8", "yes"),
            new XElement(rel + "Relationships",
                new XElement(rel + "Relationship",
                    new XAttribute("Id", "rId1"),
                    new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument"),
                    new XAttribute("Target", "xl/workbook.xml"))));
    }

    private static XDocument BuildWorkbookRels(int sheetCount)
    {
        XNamespace rel = "http://schemas.openxmlformats.org/package/2006/relationships";
        var root = new XElement(rel + "Relationships");
        for (int i = 1; i <= sheetCount; i++)
        {
            root.Add(new XElement(rel + "Relationship",
                new XAttribute("Id", $"rId{i}"),
                new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet"),
                new XAttribute("Target", $"worksheets/sheet{i}.xml")));
        }
        root.Add(new XElement(rel + "Relationship",
            new XAttribute("Id", $"rId{sheetCount + 1}"),
            new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles"),
            new XAttribute("Target", "styles.xml")));
        root.Add(new XElement(rel + "Relationship",
            new XAttribute("Id", $"rId{sheetCount + 2}"),
            new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/sharedStrings"),
            new XAttribute("Target", "sharedStrings.xml")));

        return new XDocument(new XDeclaration("1.0", "utf-8", "yes"), root);
    }

    private static XDocument BuildWorkbookXml(WorkbookSpec workbook)
    {
        var sheets = new XElement(Main + "sheets");
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < workbook.Sheets.Count; i++)
        {
            string sanitized = SanitizeSheetName(workbook.Sheets[i].Name, i + 1, usedNames);
            sheets.Add(new XElement(Main + "sheet",
                new XAttribute("name", sanitized),
                new XAttribute("sheetId", i + 1),
                new XAttribute(R + "id", $"rId{i + 1}")));
        }

        return new XDocument(
            new XDeclaration("1.0", "utf-8", "yes"),
            new XElement(Main + "workbook",
                new XAttribute(XNamespace.Xmlns + "r", R),
                sheets));
    }

    private static XDocument BuildStylesXml()
    {
        // Style 0: default
        // Style 1: bold header
        // Style 2: date yyyy-mm-dd (numFmtId 14 = short date)
        return new XDocument(
            new XDeclaration("1.0", "utf-8", "yes"),
            new XElement(Main + "styleSheet",
                new XElement(Main + "fonts", new XAttribute("count", "2"),
                    new XElement(Main + "font",
                        new XElement(Main + "sz", new XAttribute("val", "11")),
                        new XElement(Main + "name", new XAttribute("val", "Calibri"))),
                    new XElement(Main + "font",
                        new XElement(Main + "b"),
                        new XElement(Main + "sz", new XAttribute("val", "11")),
                        new XElement(Main + "name", new XAttribute("val", "Calibri")))),
                new XElement(Main + "fills", new XAttribute("count", "3"),
                    new XElement(Main + "fill", new XElement(Main + "patternFill", new XAttribute("patternType", "none"))),
                    new XElement(Main + "fill", new XElement(Main + "patternFill", new XAttribute("patternType", "gray125"))),
                    new XElement(Main + "fill", new XElement(Main + "patternFill",
                        new XAttribute("patternType", "solid"),
                        new XElement(Main + "fgColor", new XAttribute("rgb", "FFEDF2F7"))))),
                new XElement(Main + "borders", new XAttribute("count", "1"),
                    new XElement(Main + "border",
                        new XElement(Main + "left"),
                        new XElement(Main + "right"),
                        new XElement(Main + "top"),
                        new XElement(Main + "bottom"),
                        new XElement(Main + "diagonal"))),
                new XElement(Main + "cellStyleXfs", new XAttribute("count", "1"),
                    new XElement(Main + "xf", new XAttribute("numFmtId", "0"), new XAttribute("fontId", "0"), new XAttribute("fillId", "0"), new XAttribute("borderId", "0"))),
                new XElement(Main + "cellXfs", new XAttribute("count", "3"),
                    new XElement(Main + "xf", new XAttribute("numFmtId", "0"), new XAttribute("fontId", "0"), new XAttribute("fillId", "0"), new XAttribute("borderId", "0"), new XAttribute("xfId", "0")),
                    new XElement(Main + "xf", new XAttribute("numFmtId", "0"), new XAttribute("fontId", "1"), new XAttribute("fillId", "2"), new XAttribute("borderId", "0"), new XAttribute("xfId", "0"), new XAttribute("applyFont", "1"), new XAttribute("applyFill", "1")),
                    new XElement(Main + "xf", new XAttribute("numFmtId", "14"), new XAttribute("fontId", "0"), new XAttribute("fillId", "0"), new XAttribute("borderId", "0"), new XAttribute("xfId", "0"), new XAttribute("applyNumberFormat", "1")))));
    }

    private static XDocument BuildSheetXml(SheetSpec sheet, Func<string, int> internString)
    {
        var root = new XElement(Main + "worksheet");

        if (sheet.HasHeaderRow)
        {
            root.Add(new XElement(Main + "sheetViews",
                new XElement(Main + "sheetView",
                    new XAttribute("workbookViewId", "0"),
                    new XElement(Main + "pane",
                        new XAttribute("ySplit", "1"),
                        new XAttribute("topLeftCell", "A2"),
                        new XAttribute("activePane", "bottomLeft"),
                        new XAttribute("state", "frozen")))));
        }

        int maxCols = 0;
        foreach (var row in sheet.Rows)
        {
            if (row.Count > maxCols) maxCols = row.Count;
        }

        if (maxCols > 0)
        {
            var cols = new XElement(Main + "cols");
            for (int c = 0; c < maxCols; c++)
            {
                double width = c < sheet.ColumnWidths.Count && sheet.ColumnWidths[c] > 0
                    ? sheet.ColumnWidths[c]
                    : EstimateColumnWidth(sheet, c);

                cols.Add(new XElement(Main + "col",
                    new XAttribute("min", c + 1),
                    new XAttribute("max", c + 1),
                    new XAttribute("width", width.ToString("F2", CultureInfo.InvariantCulture)),
                    new XAttribute("customWidth", "1")));
            }
            root.Add(cols);
        }

        var sheetData = new XElement(Main + "sheetData");
        for (int r = 0; r < sheet.Rows.Count; r++)
        {
            var rowElem = new XElement(Main + "row", new XAttribute("r", r + 1));
            bool isHeader = sheet.HasHeaderRow && r == 0;
            List<SheetCell> rowCells = sheet.Rows[r];

            for (int c = 0; c < rowCells.Count; c++)
            {
                SheetCell cell = rowCells[c];
                if (cell.Kind == SheetCellKind.Empty)
                {
                    continue;
                }

                string cellRef = $"{ColumnLetters(c + 1)}{r + 1}";
                var cElem = new XElement(Main + "c", new XAttribute("r", cellRef));

                switch (cell.Kind)
                {
                    case SheetCellKind.String:
                        cElem.Add(new XAttribute("t", "s"));
                        if (isHeader) cElem.Add(new XAttribute("s", "1"));
                        cElem.Add(new XElement(Main + "v", internString(cell.StringValue ?? string.Empty)));
                        break;

                    case SheetCellKind.Number:
                        if (isHeader) cElem.Add(new XAttribute("s", "1"));
                        cElem.Add(new XElement(Main + "v", (cell.NumberValue ?? 0).ToString("G", CultureInfo.InvariantCulture)));
                        break;

                    case SheetCellKind.Bool:
                        cElem.Add(new XAttribute("t", "b"));
                        if (isHeader) cElem.Add(new XAttribute("s", "1"));
                        cElem.Add(new XElement(Main + "v", cell.BoolValue == true ? "1" : "0"));
                        break;

                    case SheetCellKind.Date:
                        double serial = ((cell.DateValue ?? DateTime.Today).Date - ExcelEpoch).TotalDays;
                        cElem.Add(new XAttribute("s", isHeader ? "1" : "2"));
                        cElem.Add(new XElement(Main + "v", serial.ToString("F0", CultureInfo.InvariantCulture)));
                        break;
                }

                rowElem.Add(cElem);
            }

            sheetData.Add(rowElem);
        }

        root.Add(sheetData);
        return new XDocument(new XDeclaration("1.0", "utf-8", "yes"), root);
    }

    private static XDocument BuildSharedStringsXml(List<string> strings)
    {
        var sst = new XElement(Main + "sst",
            new XAttribute("count", strings.Count),
            new XAttribute("uniqueCount", strings.Count));

        foreach (string s in strings)
        {
            sst.Add(new XElement(Main + "si",
                new XElement(Main + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), s)));
        }

        return new XDocument(new XDeclaration("1.0", "utf-8", "yes"), sst);
    }

    private static double EstimateColumnWidth(SheetSpec sheet, int colIndex)
    {
        int maxLen = 8;
        foreach (var row in sheet.Rows)
        {
            if (colIndex < row.Count)
            {
                int len = row[colIndex].DisplayText.Length;
                if (len > maxLen) maxLen = len;
            }
        }
        return Math.Min(48, maxLen + 4);
    }

    private static string SanitizeSheetName(string name, int fallbackIndex, HashSet<string> used)
    {
        string cleaned = string.IsNullOrWhiteSpace(name) ? $"Sheet{fallbackIndex}" : name.Trim();
        foreach (char bad in new[] { '\\', '/', '?', '*', '[', ']', ':' })
        {
            cleaned = cleaned.Replace(bad, '_');
        }
        if (cleaned.Length > 31) cleaned = cleaned[..31];

        string candidate = cleaned;
        int suffix = 2;
        while (!used.Add(candidate))
        {
            string tag = $"_{suffix++}";
            candidate = cleaned.Length + tag.Length > 31
                ? cleaned[..(31 - tag.Length)] + tag
                : cleaned + tag;
        }
        return candidate;
    }

    public static string ColumnLetters(int oneBasedCol)
    {
        var sb = new StringBuilder();
        int n = oneBasedCol;
        while (n > 0)
        {
            int rem = (n - 1) % 26;
            sb.Insert(0, (char)('A' + rem));
            n = (n - 1) / 26;
        }
        return sb.ToString();
    }

    private static void AddXmlEntry(ZipArchive archive, string path, XDocument doc)
    {
        ZipArchiveEntry entry = archive.CreateEntry(path, CompressionLevel.Optimal);
        using Stream s = entry.Open();
        using var writer = new StreamWriter(s, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        doc.Save(writer, SaveOptions.DisableFormatting);
    }
}
