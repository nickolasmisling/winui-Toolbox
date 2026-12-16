using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Toolbox.Extension.DocumentStudio.Core;

public sealed class PdfWriteResult
{
    public byte[] Bytes { get; init; } = Array.Empty<byte>();
    public int PageCount { get; init; }
    public List<string> Warnings { get; init; } = new();
}

/// <summary>
/// Hand-written minimal valid PDF 1.4 writer using standard Type1 fonts
/// (Helvetica, Helvetica-Bold, Courier) with WinAnsiEncoding.
/// Non-WinAnsi characters are replaced with '?' and reported as warnings.
/// </summary>
public static class PdfWriter
{
    private const double PageWidth = 612.0;   // US Letter 8.5 in
    private const double PageHeight = 792.0;  // US Letter 11 in
    private const double MarginLeft = 54.0;
    private const double MarginRight = 54.0;
    private const double MarginTop = 54.0;
    private const double MarginBottom = 54.0;
    private const double ContentWidth = PageWidth - MarginLeft - MarginRight;

    // Approximate Helvetica glyph widths (1/1000 em) for ASCII 32..126
    private static readonly int[] HelveticaWidths =
    [
        278, 278, 355, 556, 556, 889, 667, 191, 333, 333, 389, 584, 278, 333, 278, 278, // 32..47
        556, 556, 556, 556, 556, 556, 556, 556, 556, 556, 278, 278, 584, 584, 584, 556, // 48..63
        1015, 667, 667, 722, 722, 667, 611, 778, 722, 278, 500, 667, 556, 833, 722, 778, // 64..79
        667, 778, 722, 667, 611, 722, 667, 944, 667, 667, 611, 278, 278, 278, 469, 556, // 80..95
        333, 556, 556, 500, 556, 556, 278, 556, 556, 222, 222, 500, 222, 833, 556, 556, // 96..111
        556, 556, 333, 500, 278, 556, 500, 722, 500, 500, 500, 334, 260, 334, 584       // 112..126
    ];

    private static readonly Dictionary<char, byte> WinAnsiExtra = new()
    {
        ['\u20AC'] = 0x80, // €
        ['\u201A'] = 0x82,
        ['\u0192'] = 0x83,
        ['\u201E'] = 0x84,
        ['\u2026'] = 0x85, // …
        ['\u2020'] = 0x86,
        ['\u2021'] = 0x87,
        ['\u02C6'] = 0x88,
        ['\u2030'] = 0x89,
        ['\u0160'] = 0x8A,
        ['\u2039'] = 0x8B,
        ['\u0152'] = 0x8C,
        ['\u017D'] = 0x8E,
        ['\u2018'] = 0x91, // ‘
        ['\u2019'] = 0x92, // ’
        ['\u201C'] = 0x93, // “
        ['\u201D'] = 0x94, // ”
        ['\u2022'] = 0x95, // •
        ['\u2013'] = 0x96, // –
        ['\u2014'] = 0x97, // —
        ['\u02DC'] = 0x98,
        ['\u2122'] = 0x99, // ™
        ['\u0161'] = 0x9A,
        ['\u203A'] = 0x9B,
        ['\u0153'] = 0x9C,
        ['\u017E'] = 0x9E,
        ['\u0178'] = 0x9F
    };

    public static PdfWriteResult Write(DocumentSpec spec, string? outputPath = null)
    {
        ArgumentNullException.ThrowIfNull(spec);

        var warnings = new List<string>();
        var unmappedChars = new HashSet<char>();
        var pages = new List<StringBuilder>();
        StringBuilder current = NewPage(pages);
        double cursorY = PageHeight - MarginTop;

        void EnsureSpace(double neededHeight)
        {
            if (cursorY - neededHeight < MarginBottom)
            {
                current = NewPage(pages);
                cursorY = PageHeight - MarginTop;
            }
        }

        // Render document blocks
        foreach (DocumentBlock block in spec.Blocks)
        {
            switch (block)
            {
                case PageBreakBlock:
                    current = NewPage(pages);
                    cursorY = PageHeight - MarginTop;
                    break;

                case HeadingBlock h:
                {
                    double fontSize = h.Level switch { 1 => 18, 2 => 14, _ => 12 };
                    double lineHeight = fontSize * 1.35;
                    double spaceBefore = h.Level == 1 ? 10 : 8;
                    double spaceAfter = 5;

                    List<string> lines = WrapText(h.Text, ContentWidth, fontSize, bold: true);
                    EnsureSpace(spaceBefore + lines.Count * lineHeight + spaceAfter);
                    cursorY -= spaceBefore;

                    foreach (string line in lines)
                    {
                        cursorY -= lineHeight;
                        AppendText(current, "/F2", fontSize, MarginLeft, cursorY, line, unmappedChars);
                    }

                    if (h.Level == 1)
                    {
                        cursorY -= 2;
                        current.Append(CultureInfo.InvariantCulture,
                            $"q 0.6 w 0.75 0.75 0.78 RG {MarginLeft:F1} {cursorY:F1} m {PageWidth - MarginRight:F1} {cursorY:F1} l S Q\n");
                    }

                    cursorY -= spaceAfter;
                    break;
                }

                case ParagraphBlock p:
                {
                    const double fontSize = 10.5;
                    const double lineHeight = 14.5;
                    List<string> lines = WrapText(p.Text, ContentWidth, fontSize, bold: false);
                    foreach (string line in lines)
                    {
                        EnsureSpace(lineHeight);
                        cursorY -= lineHeight;
                        AppendText(current, "/F1", fontSize, MarginLeft, cursorY, line, unmappedChars);
                    }
                    cursorY -= 6;
                    break;
                }

                case BulletListBlock b:
                {
                    const double fontSize = 10.5;
                    const double lineHeight = 14.5;
                    const double indent = 16.0;
                    foreach (string item in b.Items)
                    {
                        List<string> lines = WrapText(item, ContentWidth - indent, fontSize, bold: false);
                        for (int i = 0; i < lines.Count; i++)
                        {
                            EnsureSpace(lineHeight);
                            cursorY -= lineHeight;
                            if (i == 0)
                            {
                                AppendText(current, "/F1", fontSize, MarginLeft + 4, cursorY, "-", unmappedChars);
                            }
                            AppendText(current, "/F1", fontSize, MarginLeft + indent, cursorY, lines[i], unmappedChars);
                        }
                    }
                    cursorY -= 6;
                    break;
                }

                case TableBlock t:
                {
                    int colCount = Math.Max(1, t.Headers.Count);
                    foreach (var r in t.Rows)
                    {
                        if (r.Count > colCount) colCount = r.Count;
                    }

                    double colWidth = ContentWidth / colCount;
                    const double fontSize = 9.5;
                    const double rowHeight = 18.0;

                    void DrawRow(IReadOnlyList<string> cells, bool isHeader)
                    {
                        EnsureSpace(rowHeight);
                        double rowTop = cursorY;
                        double rowBottom = cursorY - rowHeight;

                        if (isHeader)
                        {
                            current.Append(CultureInfo.InvariantCulture,
                                $"q 0.92 0.94 0.97 rg {MarginLeft:F1} {rowBottom:F1} {ContentWidth:F1} {rowHeight:F1} re f Q\n");
                        }

                        current.Append(CultureInfo.InvariantCulture,
                            $"q 0.5 w 0.65 0.68 0.72 RG {MarginLeft:F1} {rowBottom:F1} {ContentWidth:F1} {rowHeight:F1} re S Q\n");

                        for (int c = 0; c < colCount; c++)
                        {
                            double cellX = MarginLeft + c * colWidth;
                            if (c > 0)
                            {
                                current.Append(CultureInfo.InvariantCulture,
                                    $"q 0.5 w 0.65 0.68 0.72 RG {cellX:F1} {rowBottom:F1} m {cellX:F1} {rowTop:F1} l S Q\n");
                            }

                            string cellText = c < cells.Count ? cells[c] : string.Empty;
                            string clipped = ClipToWidth(cellText, colWidth - 8, fontSize, isHeader);
                            AppendText(current, isHeader ? "/F2" : "/F1", fontSize, cellX + 4, rowBottom + 5, clipped, unmappedChars);
                        }

                        cursorY = rowBottom;
                    }

                    cursorY -= 4;
                    if (t.Headers.Count > 0)
                    {
                        DrawRow(t.Headers, isHeader: true);
                    }

                    foreach (IReadOnlyList<string> row in t.Rows)
                    {
                        DrawRow(row, isHeader: false);
                    }

                    cursorY -= 8;
                    break;
                }
            }
        }

        // Add subtle footer with page number on each page
        for (int i = 0; i < pages.Count; i++)
        {
            string footer = $"Page {i + 1} of {pages.Count}";
            AppendText(pages[i], "/F1", 8.5, PageWidth - MarginRight - 65, 28, footer, unmappedChars);
        }

        if (unmappedChars.Count > 0)
        {
            string sample = new string(new List<char>(unmappedChars).GetRange(0, Math.Min(8, unmappedChars.Count)).ToArray());
            warnings.Add($"PdfWriter: {unmappedChars.Count} non-WinAnsi character(s) (e.g. '{sample}') were mapped to '?'.");
        }

        byte[] pdfBytes = AssemblePdf(pages, spec.Title, spec.Author, unmappedChars);

        if (!string.IsNullOrWhiteSpace(outputPath))
        {
            string? dir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllBytes(outputPath, pdfBytes);
        }

        return new PdfWriteResult
        {
            Bytes = pdfBytes,
            PageCount = pages.Count,
            Warnings = warnings
        };
    }

    private static StringBuilder NewPage(List<StringBuilder> pages)
    {
        var sb = new StringBuilder();
        pages.Add(sb);
        return sb;
    }

    private static byte[] AssemblePdf(List<StringBuilder> pageStreams, string title, string author, HashSet<char> unmapped)
    {
        using var ms = new MemoryStream();
        var offsets = new List<long> { 0 }; // object 0 is always free

        void WriteAscii(string s)
        {
            byte[] b = Encoding.Latin1.GetBytes(s);
            ms.Write(b, 0, b.Length);
        }

        void BeginObj(int id)
        {
            offsets.Add(ms.Position);
            WriteAscii($"{id} 0 obj\n");
        }

        WriteAscii("%PDF-1.4\n");

        // Object layout:
        // 1: Catalog
        // 2: Pages
        // 3: Font F1 (Helvetica)
        // 4: Font F2 (Helvetica-Bold)
        // 5: Font F3 (Courier)
        // 6: Info dict
        // 7..: For each page i: Page obj (7 + 2*i), Content stream obj (8 + 2*i)
        int firstPageObj = 7;
        var kids = new StringBuilder();
        for (int i = 0; i < pageStreams.Count; i++)
        {
            if (i > 0) kids.Append(' ');
            kids.Append($"{firstPageObj + i * 2} 0 R");
        }

        BeginObj(1);
        WriteAscii("<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");

        BeginObj(2);
        WriteAscii($"<< /Type /Pages /Kids [ {kids} ] /Count {pageStreams.Count} >>\nendobj\n");

        BeginObj(3);
        WriteAscii("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>\nendobj\n");

        BeginObj(4);
        WriteAscii("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>\nendobj\n");

        BeginObj(5);
        WriteAscii("<< /Type /Font /Subtype /Type1 /BaseFont /Courier /Encoding /WinAnsiEncoding >>\nendobj\n");

        BeginObj(6);
        WriteAscii("<< /Title (");
        WriteEscapedWinAnsi(ms, title, unmapped);
        WriteAscii(") /Author (");
        WriteEscapedWinAnsi(ms, author, unmapped);
        WriteAscii(") /Producer (WinUI Toolbox Document Studio) >>\nendobj\n");

        for (int i = 0; i < pageStreams.Count; i++)
        {
            int pageObjId = firstPageObj + i * 2;
            int contentObjId = pageObjId + 1;

            BeginObj(pageObjId);
            WriteAscii(string.Format(CultureInfo.InvariantCulture,
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {0:F0} {1:F0}] /Resources << /Font << /F1 3 0 R /F2 4 0 R /F3 5 0 R >> >> /Contents {2} 0 R >>\nendobj\n",
                PageWidth, PageHeight, contentObjId));

            byte[] streamBytes = Encoding.Latin1.GetBytes(pageStreams[i].ToString());
            BeginObj(contentObjId);
            WriteAscii($"<< /Length {streamBytes.Length} >>\nstream\n");
            ms.Write(streamBytes, 0, streamBytes.Length);
            WriteAscii("\nendstream\nendobj\n");
        }

        long xrefOffset = ms.Position;
        WriteAscii($"xref\n0 {offsets.Count}\n");
        WriteAscii("0000000000 65535 f \n");
        for (int i = 1; i < offsets.Count; i++)
        {
            WriteAscii(string.Format(CultureInfo.InvariantCulture, "{0:D10} 00000 n \n", offsets[i]));
        }

        WriteAscii($"trailer\n<< /Size {offsets.Count} /Root 1 0 R /Info 6 0 R >>\nstartxref\n{xrefOffset}\n%%EOF\n");
        return ms.ToArray();
    }

    private static void AppendText(
        StringBuilder sb,
        string fontKey,
        double fontSize,
        double x,
        double y,
        string text,
        HashSet<char> unmapped)
    {
        sb.Append(CultureInfo.InvariantCulture, $"BT {fontKey} {fontSize:F1} Tf {x:F2} {y:F2} Td (");
        foreach (char ch in text)
        {
            byte b = MapToWinAnsi(ch, unmapped);
            if (b == (byte)'(' || b == (byte)')' || b == (byte)'\\')
            {
                sb.Append('\\');
                sb.Append((char)b);
            }
            else if (b >= 32)
            {
                sb.Append((char)b);
            }
        }
        sb.Append(") Tj ET\n");
    }

    private static void WriteEscapedWinAnsi(MemoryStream ms, string text, HashSet<char> unmapped)
    {
        foreach (char ch in text)
        {
            byte b = MapToWinAnsi(ch, unmapped);
            if (b == (byte)'(' || b == (byte)')' || b == (byte)'\\')
            {
                ms.WriteByte((byte)'\\');
                ms.WriteByte(b);
            }
            else if (b >= 32)
            {
                ms.WriteByte(b);
            }
        }
    }

    private static byte MapToWinAnsi(char ch, HashSet<char> unmapped)
    {
        if (ch is '\r' or '\n' or '\t') return (byte)' ';
        if (ch >= 32 && ch <= 126) return (byte)ch;
        if (ch >= 160 && ch <= 255) return (byte)ch;
        if (WinAnsiExtra.TryGetValue(ch, out byte extra)) return extra;
        unmapped.Add(ch);
        return (byte)'?';
    }

    private static double MeasureWidth(string text, double fontSize, bool bold)
    {
        double sum = 0;
        double scale = (bold ? 1.05 : 1.0) * fontSize / 1000.0;
        foreach (char ch in text)
        {
            int w = (ch >= 32 && ch <= 126) ? HelveticaWidths[ch - 32] : 556;
            sum += w * scale;
        }
        return sum;
    }

    private static List<string> WrapText(string text, double maxWidth, double fontSize, bool bold)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return result;
        }

        string[] words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var current = new StringBuilder();
        foreach (string word in words)
        {
            if (current.Length == 0)
            {
                current.Append(word);
                continue;
            }

            string candidate = current + " " + word;
            if (MeasureWidth(candidate, fontSize, bold) <= maxWidth)
            {
                current.Append(' ').Append(word);
            }
            else
            {
                result.Add(current.ToString());
                current.Clear();
                current.Append(word);
            }
        }

        if (current.Length > 0)
        {
            result.Add(current.ToString());
        }

        return result;
    }

    private static string ClipToWidth(string text, double maxWidth, double fontSize, bool bold)
    {
        if (MeasureWidth(text, fontSize, bold) <= maxWidth)
        {
            return text;
        }

        for (int len = text.Length - 1; len > 0; len--)
        {
            string candidate = text[..len] + "...";
            if (MeasureWidth(candidate, fontSize, bold) <= maxWidth)
            {
                return candidate;
            }
        }

        return string.Empty;
    }
}
