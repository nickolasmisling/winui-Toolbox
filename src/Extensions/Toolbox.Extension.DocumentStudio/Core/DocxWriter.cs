using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace Toolbox.Extension.DocumentStudio.Core;

/// <summary>
/// Minimal valid OOXML WordprocessingML (.docx) writer using <see cref="ZipArchive"/>.
/// Supports headings (Heading1–3), paragraphs, bullet lists, ruled tables, page breaks, and full Unicode.
/// </summary>
public static class DocxWriter
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace Cp = "http://schemas.openxmlformats.org/package/2006/metadata/core-properties";
    private static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";
    private static readonly XNamespace Dcterms = "http://purl.org/dc/terms/";
    private static readonly XNamespace Xsi = "http://www.w3.org/2001/XMLSchema-instance";

    public static byte[] Write(DocumentSpec spec, string? outputPath = null)
    {
        ArgumentNullException.ThrowIfNull(spec);

        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            AddXmlEntry(archive, "[Content_Types].xml", BuildContentTypes());
            AddXmlEntry(archive, "_rels/.rels", BuildRootRels());
            AddXmlEntry(archive, "word/_rels/document.xml.rels", BuildDocumentRels());
            AddXmlEntry(archive, "word/styles.xml", BuildStyles());
            AddXmlEntry(archive, "docProps/core.xml", BuildCoreProps(spec));
            AddXmlEntry(archive, "word/document.xml", BuildDocumentXml(spec));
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

    private static XDocument BuildContentTypes()
    {
        XNamespace ct = "http://schemas.openxmlformats.org/package/2006/content-types";
        return new XDocument(
            new XDeclaration("1.0", "utf-8", "yes"),
            new XElement(ct + "Types",
                new XElement(ct + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
                new XElement(ct + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
                new XElement(ct + "Override", new XAttribute("PartName", "/word/document.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml")),
                new XElement(ct + "Override", new XAttribute("PartName", "/word/styles.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml")),
                new XElement(ct + "Override", new XAttribute("PartName", "/docProps/core.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.core-properties+xml"))));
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
                    new XAttribute("Target", "word/document.xml")),
                new XElement(rel + "Relationship",
                    new XAttribute("Id", "rId2"),
                    new XAttribute("Type", "http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties"),
                    new XAttribute("Target", "docProps/core.xml"))));
    }

    private static XDocument BuildDocumentRels()
    {
        XNamespace rel = "http://schemas.openxmlformats.org/package/2006/relationships";
        return new XDocument(
            new XDeclaration("1.0", "utf-8", "yes"),
            new XElement(rel + "Relationships",
                new XElement(rel + "Relationship",
                    new XAttribute("Id", "rId1"),
                    new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles"),
                    new XAttribute("Target", "styles.xml"))));
    }

    private static XDocument BuildCoreProps(DocumentSpec spec)
    {
        string now = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
        return new XDocument(
            new XDeclaration("1.0", "utf-8", "yes"),
            new XElement(Cp + "coreProperties",
                new XAttribute(XNamespace.Xmlns + "cp", Cp),
                new XAttribute(XNamespace.Xmlns + "dc", Dc),
                new XAttribute(XNamespace.Xmlns + "dcterms", Dcterms),
                new XAttribute(XNamespace.Xmlns + "xsi", Xsi),
                new XElement(Dc + "title", spec.Title),
                new XElement(Dc + "creator", spec.Author),
                new XElement(Dcterms + "created", new XAttribute(Xsi + "type", "dcterms:W3CDTF"), now),
                new XElement(Dcterms + "modified", new XAttribute(Xsi + "type", "dcterms:W3CDTF"), now)));
    }

    private static XDocument BuildStyles()
    {
        static XElement MakeHeadingStyle(string id, string name, string szHalfPts) =>
            new(W + "style",
                new XAttribute(W + "type", "paragraph"),
                new XAttribute(W + "styleId", id),
                new XElement(W + "name", new XAttribute(W + "val", name)),
                new XElement(W + "basedOn", new XAttribute(W + "val", "Normal")),
                new XElement(W + "pPr",
                    new XElement(W + "spacing", new XAttribute(W + "before", "200"), new XAttribute(W + "after", "80"))),
                new XElement(W + "rPr",
                    new XElement(W + "b"),
                    new XElement(W + "sz", new XAttribute(W + "val", szHalfPts))));

        return new XDocument(
            new XDeclaration("1.0", "utf-8", "yes"),
            new XElement(W + "styles",
                new XAttribute(XNamespace.Xmlns + "w", W),
                new XElement(W + "style",
                    new XAttribute(W + "type", "paragraph"),
                    new XAttribute(W + "default", "1"),
                    new XAttribute(W + "styleId", "Normal"),
                    new XElement(W + "name", new XAttribute(W + "val", "Normal")),
                    new XElement(W + "rPr",
                        new XElement(W + "sz", new XAttribute(W + "val", "22")))),
                MakeHeadingStyle("Heading1", "heading 1", "36"),
                MakeHeadingStyle("Heading2", "heading 2", "28"),
                MakeHeadingStyle("Heading3", "heading 3", "24")));
    }

    private static XDocument BuildDocumentXml(DocumentSpec spec)
    {
        var body = new XElement(W + "body");

        foreach (DocumentBlock block in spec.Blocks)
        {
            switch (block)
            {
                case HeadingBlock h:
                {
                    string styleId = h.Level switch { 1 => "Heading1", 2 => "Heading2", _ => "Heading3" };
                    body.Add(new XElement(W + "p",
                        new XElement(W + "pPr",
                            new XElement(W + "pStyle", new XAttribute(W + "val", styleId))),
                        new XElement(W + "r",
                            new XElement(W + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), h.Text))));
                    break;
                }

                case ParagraphBlock p:
                {
                    body.Add(new XElement(W + "p",
                        new XElement(W + "r",
                            new XElement(W + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), p.Text))));
                    break;
                }

                case BulletListBlock b:
                {
                    foreach (string item in b.Items)
                    {
                        body.Add(new XElement(W + "p",
                            new XElement(W + "pPr",
                                new XElement(W + "ind", new XAttribute(W + "left", "360"))),
                            new XElement(W + "r",
                                new XElement(W + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), $"• {item}"))));
                    }
                    break;
                }

                case TableBlock t:
                {
                    body.Add(BuildTable(t));
                    break;
                }

                case PageBreakBlock:
                {
                    body.Add(new XElement(W + "p",
                        new XElement(W + "r",
                            new XElement(W + "br", new XAttribute(W + "type", "page")))));
                    break;
                }
            }
        }

        body.Add(new XElement(W + "sectPr"));

        return new XDocument(
            new XDeclaration("1.0", "utf-8", "yes"),
            new XElement(W + "document",
                new XAttribute(XNamespace.Xmlns + "w", W),
                new XAttribute(XNamespace.Xmlns + "r", R),
                body));
    }

    private static XElement BuildTable(TableBlock t)
    {
        int colCount = Math.Max(1, t.Headers.Count);
        foreach (var r in t.Rows)
        {
            if (r.Count > colCount) colCount = r.Count;
        }

        int colWidthDxa = Math.Max(900, 9000 / colCount);
        var tblGrid = new XElement(W + "tblGrid");
        for (int c = 0; c < colCount; c++)
        {
            tblGrid.Add(new XElement(W + "gridCol", new XAttribute(W + "w", colWidthDxa)));
        }

        var borders = new XElement(W + "tblBorders",
            new XElement(W + "top", new XAttribute(W + "val", "single"), new XAttribute(W + "sz", "4"), new XAttribute(W + "space", "0"), new XAttribute(W + "color", "CCCCCC")),
            new XElement(W + "left", new XAttribute(W + "val", "single"), new XAttribute(W + "sz", "4"), new XAttribute(W + "space", "0"), new XAttribute(W + "color", "CCCCCC")),
            new XElement(W + "bottom", new XAttribute(W + "val", "single"), new XAttribute(W + "sz", "4"), new XAttribute(W + "space", "0"), new XAttribute(W + "color", "CCCCCC")),
            new XElement(W + "right", new XAttribute(W + "val", "single"), new XAttribute(W + "sz", "4"), new XAttribute(W + "space", "0"), new XAttribute(W + "color", "CCCCCC")),
            new XElement(W + "insideH", new XAttribute(W + "val", "single"), new XAttribute(W + "sz", "4"), new XAttribute(W + "space", "0"), new XAttribute(W + "color", "CCCCCC")),
            new XElement(W + "insideV", new XAttribute(W + "val", "single"), new XAttribute(W + "sz", "4"), new XAttribute(W + "space", "0"), new XAttribute(W + "color", "CCCCCC")));

        var tbl = new XElement(W + "tbl",
            new XElement(W + "tblPr",
                new XElement(W + "tblW", new XAttribute(W + "w", "0"), new XAttribute(W + "type", "auto")),
                borders),
            tblGrid);

        XElement BuildRow(IReadOnlyList<string> cells, bool isHeader)
        {
            var tr = new XElement(W + "tr");
            for (int c = 0; c < colCount; c++)
            {
                string val = c < cells.Count ? cells[c] : string.Empty;
                var run = new XElement(W + "r");
                if (isHeader)
                {
                    run.Add(new XElement(W + "rPr", new XElement(W + "b")));
                }
                run.Add(new XElement(W + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), val));

                var tcPr = new XElement(W + "tcPr",
                    new XElement(W + "tcW", new XAttribute(W + "w", colWidthDxa), new XAttribute(W + "type", "dxa")));
                if (isHeader)
                {
                    tcPr.Add(new XElement(W + "shd", new XAttribute(W + "val", "clear"), new XAttribute(W + "color", "auto"), new XAttribute(W + "fill", "EDF2F7")));
                }

                tr.Add(new XElement(W + "tc", tcPr, new XElement(W + "p", run)));
            }
            return tr;
        }

        if (t.Headers.Count > 0)
        {
            tbl.Add(BuildRow(t.Headers, isHeader: true));
        }

        foreach (var row in t.Rows)
        {
            tbl.Add(BuildRow(row, isHeader: false));
        }

        return tbl;
    }

    private static void AddXmlEntry(ZipArchive archive, string path, XDocument doc)
    {
        ZipArchiveEntry entry = archive.CreateEntry(path, CompressionLevel.Optimal);
        using Stream s = entry.Open();
        using var writer = new StreamWriter(s, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        doc.Save(writer, SaveOptions.DisableFormatting);
    }
}
