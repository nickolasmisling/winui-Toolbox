using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace Toolbox.Extension.DocumentStudio.Core;

/// <summary>
/// Extracts text layers from text-based PDFs: parses objects/streams, inflates FlateDecode
/// streams with <see cref="ZLibStream"/>, parses ToUnicode CMaps (bfchar/bfrange), and
/// interprets BT/ET, Tj, TJ, ', ", Td, TD, T*, Tm operators in reading order.
/// </summary>
public static partial class PdfTextExtractor
{
    private sealed class PdfObject
    {
        public int Id { get; init; }
        public string DictText { get; init; } = string.Empty;
        public byte[]? RawStream { get; init; }
        public byte[]? DecompressedStream { get; set; }
    }

    public static ExtractionResult Extract(string filePath)
    {
        var sw = Stopwatch.StartNew();
        byte[] bytes = File.ReadAllBytes(filePath);
        ExtractionResult result = ExtractFromBytes(bytes, filePath);
        sw.Stop();
        result.ElapsedMs = sw.ElapsedMilliseconds;
        return result;
    }

    public static ExtractionResult ExtractFromBytes(byte[] pdfBytes, string sourcePath = "")
    {
        var sw = Stopwatch.StartNew();
        var result = new ExtractionResult
        {
            SourcePath = sourcePath,
            Kind = DocumentKind.Pdf,
            Method = ExtractionMethod.PdfTextLayer
        };

        string latin = Encoding.Latin1.GetString(pdfBytes);
        Dictionary<int, PdfObject> objects = ParseObjects(pdfBytes, latin);

        if (objects.Count == 0)
        {
            result.Warnings.Add("No PDF objects found. The file may be corrupted or use an unsupported object-stream-only layout.");
            sw.Stop();
            result.ElapsedMs = sw.ElapsedMilliseconds;
            return result;
        }

        List<PdfObject> pageObjects = CollectPageObjects(objects);
        if (pageObjects.Count == 0)
        {
            result.Warnings.Add("No /Page objects found in PDF.");
            sw.Stop();
            result.ElapsedMs = sw.ElapsedMilliseconds;
            return result;
        }

        int emptyPages = 0;
        for (int p = 0; p < pageObjects.Count; p++)
        {
            PdfObject pageObj = pageObjects[p];
            Dictionary<string, Dictionary<int, string>> fontCmaps = LoadPageFontCmaps(pageObj, objects);
            List<byte[]> contentStreams = GetPageContentStreams(pageObj, objects);

            var pageSb = new StringBuilder();
            foreach (byte[] stream in contentStreams)
            {
                string extracted = InterpretContentStream(stream, fontCmaps);
                if (!string.IsNullOrWhiteSpace(extracted))
                {
                    if (pageSb.Length > 0) pageSb.AppendLine();
                    pageSb.Append(extracted.TrimEnd());
                }
            }

            string pageText = pageSb.ToString().Trim();
            if (string.IsNullOrWhiteSpace(pageText))
            {
                emptyPages++;
            }

            result.Pages.Add(new ExtractedPage
            {
                PageNumber = p + 1,
                Text = pageText
            });
            result.CharCount += pageText.Length;
        }

        if (emptyPages > 0)
        {
            result.Warnings.Add(
                emptyPages == pageObjects.Count
                    ? "No text layer detected on any page. This PDF may be scanned/image-only — try converting pages to images and running Windows OCR."
                    : $"{emptyPages} of {pageObjects.Count} page(s) had no extractable text layer (possibly scanned images; consider OCR).");
        }

        sw.Stop();
        result.ElapsedMs = sw.ElapsedMilliseconds;
        return result;
    }

    private static Dictionary<int, PdfObject> ParseObjects(byte[] pdfBytes, string latin)
    {
        var objects = new Dictionary<int, PdfObject>();
        MatchCollection objMatches = ObjHeaderRegex().Matches(latin);

        for (int i = 0; i < objMatches.Count; i++)
        {
            Match m = objMatches[i];
            if (!int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int objId))
            {
                continue;
            }

            int bodyStart = m.Index + m.Length;
            int searchEnd = (i + 1 < objMatches.Count) ? objMatches[i + 1].Index : latin.Length;
            int endObjIdx = latin.IndexOf("endobj", bodyStart, StringComparison.Ordinal);
            if (endObjIdx < 0 || endObjIdx > searchEnd)
            {
                endObjIdx = searchEnd;
            }

            string body = latin[bodyStart..endObjIdx];
            int streamKeywordIdx = body.IndexOf("stream", StringComparison.Ordinal);

            string dictText = body;
            byte[]? rawStream = null;

            if (streamKeywordIdx >= 0)
            {
                dictText = body[..streamKeywordIdx];
                int absStreamStart = bodyStart + streamKeywordIdx + 6; // after "stream"
                if (absStreamStart < pdfBytes.Length && pdfBytes[absStreamStart] == (byte)'\r') absStreamStart++;
                if (absStreamStart < pdfBytes.Length && pdfBytes[absStreamStart] == (byte)'\n') absStreamStart++;

                int endStreamIdx = latin.IndexOf("endstream", absStreamStart, StringComparison.Ordinal);
                if (endStreamIdx > absStreamStart && endStreamIdx <= endObjIdx)
                {
                    int len = endStreamIdx - absStreamStart;
                    if (len > 0 && pdfBytes[absStreamStart + len - 1] == (byte)'\n') len--;
                    if (len > 0 && pdfBytes[absStreamStart + len - 1] == (byte)'\r') len--;
                    if (len > 0)
                    {
                        rawStream = new byte[len];
                        Buffer.BlockCopy(pdfBytes, absStreamStart, rawStream, 0, len);
                    }
                }
            }

            objects[objId] = new PdfObject
            {
                Id = objId,
                DictText = dictText,
                RawStream = rawStream
            };
        }

        return objects;
    }

    private static List<PdfObject> CollectPageObjects(Dictionary<int, PdfObject> objects)
    {
        var pages = new List<PdfObject>();
        var visited = new HashSet<int>();

        // Find Catalog -> Pages root
        int pagesRootId = -1;
        foreach (PdfObject obj in objects.Values)
        {
            if (obj.DictText.Contains("/Type /Catalog", StringComparison.Ordinal) ||
                obj.DictText.Contains("/Type/Catalog", StringComparison.Ordinal))
            {
                Match m = PagesRefRegex().Match(obj.DictText);
                if (m.Success && int.TryParse(m.Groups[1].Value, out int id))
                {
                    pagesRootId = id;
                    break;
                }
            }
        }

        void WalkPagesTree(int nodeId)
        {
            if (!visited.Add(nodeId) || !objects.TryGetValue(nodeId, out PdfObject? node))
            {
                return;
            }

            if (IsPageLeaf(node.DictText))
            {
                pages.Add(node);
                return;
            }

            Match kidsMatch = KidsArrayRegex().Match(node.DictText);
            if (kidsMatch.Success)
            {
                foreach (Match refMatch in ObjRefRegex().Matches(kidsMatch.Groups[1].Value))
                {
                    if (int.TryParse(refMatch.Groups[1].Value, out int childId))
                    {
                        WalkPagesTree(childId);
                    }
                }
            }
        }

        if (pagesRootId > 0)
        {
            WalkPagesTree(pagesRootId);
        }

        if (pages.Count == 0)
        {
            foreach (PdfObject obj in objects.Values)
            {
                if (IsPageLeaf(obj.DictText))
                {
                    pages.Add(obj);
                }
            }
        }

        return pages;
    }

    private static bool IsPageLeaf(string dict)
    {
        return (dict.Contains("/Type /Page", StringComparison.Ordinal) || dict.Contains("/Type/Page", StringComparison.Ordinal)) &&
               !dict.Contains("/Type /Pages", StringComparison.Ordinal) &&
               !dict.Contains("/Type/Pages", StringComparison.Ordinal);
    }

    private static List<byte[]> GetPageContentStreams(PdfObject pageObj, Dictionary<int, PdfObject> objects)
    {
        var streams = new List<byte[]>();

        Match arrMatch = ContentsArrayRegex().Match(pageObj.DictText);
        if (arrMatch.Success)
        {
            foreach (Match refMatch in ObjRefRegex().Matches(arrMatch.Groups[1].Value))
            {
                if (int.TryParse(refMatch.Groups[1].Value, out int id) && objects.TryGetValue(id, out PdfObject? contentObj))
                {
                    byte[]? data = GetDecodedStream(contentObj);
                    if (data is not null) streams.Add(data);
                }
            }
            return streams;
        }

        Match singleMatch = ContentsSingleRegex().Match(pageObj.DictText);
        if (singleMatch.Success && int.TryParse(singleMatch.Groups[1].Value, out int singleId) &&
            objects.TryGetValue(singleId, out PdfObject? singleObj))
        {
            byte[]? data = GetDecodedStream(singleObj);
            if (data is not null) streams.Add(data);
        }

        return streams;
    }

    private static byte[]? GetDecodedStream(PdfObject obj)
    {
        if (obj.DecompressedStream is not null) return obj.DecompressedStream;
        if (obj.RawStream is null || obj.RawStream.Length == 0) return null;

        if (obj.DictText.Contains("FlateDecode", StringComparison.Ordinal))
        {
            try
            {
                using var input = new MemoryStream(obj.RawStream);
                using var zlib = new ZLibStream(input, CompressionMode.Decompress);
                using var output = new MemoryStream();
                zlib.CopyTo(output);
                obj.DecompressedStream = output.ToArray();
                return obj.DecompressedStream;
            }
            catch
            {
                try
                {
                    using var input = new MemoryStream(obj.RawStream);
                    using var deflate = new DeflateStream(input, CompressionMode.Decompress);
                    using var output = new MemoryStream();
                    deflate.CopyTo(output);
                    obj.DecompressedStream = output.ToArray();
                    return obj.DecompressedStream;
                }
                catch
                {
                    return obj.RawStream;
                }
            }
        }

        obj.DecompressedStream = obj.RawStream;
        return obj.DecompressedStream;
    }

    private static Dictionary<string, Dictionary<int, string>> LoadPageFontCmaps(
        PdfObject pageObj,
        Dictionary<int, PdfObject> objects)
    {
        var result = new Dictionary<string, Dictionary<int, string>>(StringComparer.Ordinal);
        string resourceText = pageObj.DictText;

        Match resRef = ResourcesRefRegex().Match(resourceText);
        if (resRef.Success && int.TryParse(resRef.Groups[1].Value, out int resId) &&
            objects.TryGetValue(resId, out PdfObject? resObj))
        {
            resourceText = resObj.DictText;
        }

        foreach (Match fontEntry in FontRefEntryRegex().Matches(resourceText))
        {
            string fontKey = fontEntry.Groups[1].Value;
            if (!int.TryParse(fontEntry.Groups[2].Value, out int fontObjId) ||
                !objects.TryGetValue(fontObjId, out PdfObject? fontObj))
            {
                continue;
            }

            Match toUnicodeMatch = ToUnicodeRefRegex().Match(fontObj.DictText);
            if (toUnicodeMatch.Success &&
                int.TryParse(toUnicodeMatch.Groups[1].Value, out int cmapObjId) &&
                objects.TryGetValue(cmapObjId, out PdfObject? cmapObj))
            {
                byte[]? cmapBytes = GetDecodedStream(cmapObj);
                if (cmapBytes is not null)
                {
                    result[fontKey] = ParseToUnicodeCMap(Encoding.Latin1.GetString(cmapBytes));
                }
            }
        }

        return result;
    }

    private static Dictionary<int, string> ParseToUnicodeCMap(string cmapText)
    {
        var map = new Dictionary<int, string>();

        foreach (Match section in BfCharSectionRegex().Matches(cmapText))
        {
            foreach (Match line in BfCharPairRegex().Matches(section.Groups[1].Value))
            {
                if (int.TryParse(line.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int src))
                {
                    map[src] = DecodeUtf16Hex(line.Groups[2].Value);
                }
            }
        }

        foreach (Match section in BfRangeSectionRegex().Matches(cmapText))
        {
            foreach (Match line in BfRangeEntryRegex().Matches(section.Groups[1].Value))
            {
                if (int.TryParse(line.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int start) &&
                    int.TryParse(line.Groups[2].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int end) &&
                    int.TryParse(line.Groups[3].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int dstStart))
                {
                    for (int code = start; code <= end && (code - start) < 4096; code++)
                    {
                        map[code] = char.ConvertFromUtf32(dstStart + (code - start));
                    }
                }
            }
        }

        return map;
    }

    private static string DecodeUtf16Hex(string hex)
    {
        string clean = hex.Trim();
        if (clean.Length % 2 == 1) clean += "0";
        byte[] bytes = new byte[clean.Length / 2];
        for (int i = 0; i < bytes.Length; i++)
        {
            bytes[i] = byte.Parse(clean.AsSpan(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        }
        return bytes.Length >= 2 ? Encoding.BigEndianUnicode.GetString(bytes) : Encoding.Latin1.GetString(bytes);
    }

    private static string InterpretContentStream(
        byte[] streamBytes,
        Dictionary<string, Dictionary<int, string>> fontCmaps)
    {
        string content = Encoding.Latin1.GetString(streamBytes);
        var output = new StringBuilder();
        var currentLine = new StringBuilder();
        var operands = new List<object>();

        bool inText = false;
        double textX = 0;
        double textY = 0;
        double? lastLineY = null;
        string? currentFont = null;

        void FlushLine()
        {
            if (currentLine.Length > 0)
            {
                if (output.Length > 0) output.AppendLine();
                output.Append(currentLine.ToString().TrimEnd());
                currentLine.Clear();
            }
        }

        void EmitText(string s)
        {
            if (string.IsNullOrEmpty(s)) return;
            if (lastLineY.HasValue && Math.Abs(textY - lastLineY.Value) > 2.0)
            {
                FlushLine();
            }
            else if (currentLine.Length > 0 && !currentLine.ToString().EndsWith(' ') && !s.StartsWith(' '))
            {
                currentLine.Append(' ');
            }

            currentLine.Append(s);
            lastLineY = textY;
        }

        string DecodePdfString(PdfRawString raw)
        {
            Dictionary<int, string>? cmap = currentFont is not null && fontCmaps.TryGetValue(currentFont, out var m) ? m : null;
            if (!raw.IsHex)
            {
                if (cmap is null || cmap.Count == 0) return raw.Text;
                var sb = new StringBuilder(raw.Text.Length);
                foreach (char c in raw.Text)
                {
                    sb.Append(cmap.TryGetValue(c, out string? mapped) ? mapped : c);
                }
                return sb.ToString();
            }

            // Hex string
            byte[] hexBytes = raw.HexBytes;
            if (cmap is not null && cmap.Count > 0)
            {
                bool twoByte = cmap.Keys.Count > 0 && MaxKey(cmap) > 255;
                var sb = new StringBuilder();
                if (twoByte)
                {
                    for (int i = 0; i + 1 < hexBytes.Length; i += 2)
                    {
                        int code = (hexBytes[i] << 8) | hexBytes[i + 1];
                        sb.Append(cmap.TryGetValue(code, out string? mapped) ? mapped : (char)code);
                    }
                }
                else
                {
                    foreach (byte b in hexBytes)
                    {
                        sb.Append(cmap.TryGetValue(b, out string? mapped) ? mapped : (char)b);
                    }
                }
                return sb.ToString();
            }

            return Encoding.Latin1.GetString(hexBytes);
        }

        foreach (object token in TokenizeContentStream(content))
        {
            if (token is string op)
            {
                switch (op)
                {
                    case "BT":
                        inText = true;
                        textX = 0;
                        textY = 0;
                        operands.Clear();
                        break;

                    case "ET":
                        inText = false;
                        operands.Clear();
                        break;

                    case "Tf":
                        if (operands.Count >= 2 && operands[^2] is PdfName fontName)
                        {
                            currentFont = fontName.Name;
                        }
                        operands.Clear();
                        break;

                    case "Td":
                    case "TD":
                        if (inText && operands.Count >= 2 &&
                            TryGetDouble(operands[^2], out double dx) &&
                            TryGetDouble(operands[^1], out double dy))
                        {
                            textX += dx;
                            textY += dy;
                        }
                        operands.Clear();
                        break;

                    case "Tm":
                        if (inText && operands.Count >= 6 &&
                            TryGetDouble(operands[^2], out double mx) &&
                            TryGetDouble(operands[^1], out double my))
                        {
                            textX = mx;
                            textY = my;
                        }
                        operands.Clear();
                        break;

                    case "T*":
                        if (inText)
                        {
                            FlushLine();
                        }
                        operands.Clear();
                        break;

                    case "Tj":
                        if (inText && operands.Count >= 1 && operands[^1] is PdfRawString s1)
                        {
                            EmitText(DecodePdfString(s1));
                        }
                        operands.Clear();
                        break;

                    case "'":
                        if (inText && operands.Count >= 1 && operands[^1] is PdfRawString sPrime)
                        {
                            FlushLine();
                            EmitText(DecodePdfString(sPrime));
                        }
                        operands.Clear();
                        break;

                    case "\"":
                        if (inText && operands.Count >= 1 && operands[^1] is PdfRawString sQuote)
                        {
                            FlushLine();
                            EmitText(DecodePdfString(sQuote));
                        }
                        operands.Clear();
                        break;

                    case "TJ":
                        if (inText && operands.Count >= 1 && operands[^1] is List<object> arr)
                        {
                            var joined = new StringBuilder();
                            foreach (object item in arr)
                            {
                                if (item is PdfRawString part)
                                {
                                    joined.Append(DecodePdfString(part));
                                }
                                else if (TryGetDouble(item, out double kern) && kern < -180)
                                {
                                    joined.Append(' ');
                                }
                            }
                            EmitText(joined.ToString());
                        }
                        operands.Clear();
                        break;

                    default:
                        operands.Clear();
                        break;
                }
            }
            else
            {
                operands.Add(token);
            }
        }

        FlushLine();
        return output.ToString();
    }

    private static int MaxKey(Dictionary<int, string> map)
    {
        int max = 0;
        foreach (int k in map.Keys)
        {
            if (k > max) max = k;
        }
        return max;
    }

    private static bool TryGetDouble(object obj, out double val)
    {
        if (obj is double d)
        {
            val = d;
            return true;
        }
        val = 0;
        return false;
    }

    private sealed record PdfName(string Name);
    private sealed record PdfRawString(bool IsHex, string Text, byte[] HexBytes);

    private static IEnumerable<object> TokenizeContentStream(string s)
    {
        int i = 0;
        int n = s.Length;
        var arrayStack = new Stack<List<object>>();

        void EmitToken(object tok, List<object> topLevelCollector)
        {
            if (arrayStack.Count > 0)
            {
                arrayStack.Peek().Add(tok);
            }
            else
            {
                topLevelCollector.Add(tok);
            }
        }

        var tokens = new List<object>();

        while (i < n)
        {
            char ch = s[i];
            if (char.IsWhiteSpace(ch))
            {
                i++;
                continue;
            }

            if (ch == '%')
            {
                while (i < n && s[i] != '\n' && s[i] != '\r') i++;
                continue;
            }

            if (ch == '(')
            {
                i++;
                var sb = new StringBuilder();
                int depth = 1;
                while (i < n && depth > 0)
                {
                    char c = s[i++];
                    if (c == '\\' && i < n)
                    {
                        char esc = s[i++];
                        switch (esc)
                        {
                            case 'n': sb.Append('\n'); break;
                            case 'r': sb.Append('\r'); break;
                            case 't': sb.Append('\t'); break;
                            case 'b': sb.Append('\b'); break;
                            case 'f': sb.Append('\f'); break;
                            case '(': sb.Append('('); break;
                            case ')': sb.Append(')'); break;
                            case '\\': sb.Append('\\'); break;
                            case '\r':
                                if (i < n && s[i] == '\n') i++;
                                break;
                            case '\n': break;
                            default:
                                if (esc >= '0' && esc <= '7')
                                {
                                    int oct = esc - '0';
                                    for (int k = 0; k < 2 && i < n && s[i] >= '0' && s[i] <= '7'; k++)
                                    {
                                        oct = (oct * 8) + (s[i++] - '0');
                                    }
                                    sb.Append((char)oct);
                                }
                                else
                                {
                                    sb.Append(esc);
                                }
                                break;
                        }
                    }
                    else if (c == '(')
                    {
                        depth++;
                        sb.Append(c);
                    }
                    else if (c == ')')
                    {
                        depth--;
                        if (depth > 0) sb.Append(c);
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }
                EmitToken(new PdfRawString(false, sb.ToString(), Array.Empty<byte>()), tokens);
                continue;
            }

            if (ch == '<')
            {
                if (i + 1 < n && s[i + 1] == '<')
                {
                    i += 2;
                    continue;
                }

                i++;
                var hex = new StringBuilder();
                while (i < n && s[i] != '>')
                {
                    if (!char.IsWhiteSpace(s[i])) hex.Append(s[i]);
                    i++;
                }
                if (i < n && s[i] == '>') i++;

                string h = hex.ToString();
                if (h.Length % 2 == 1) h += "0";
                byte[] bytes = new byte[h.Length / 2];
                for (int b = 0; b < bytes.Length; b++)
                {
                    byte.TryParse(h.AsSpan(b * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out bytes[b]);
                }
                EmitToken(new PdfRawString(true, string.Empty, bytes), tokens);
                continue;
            }

            if (ch == '>' && i + 1 < n && s[i + 1] == '>')
            {
                i += 2;
                continue;
            }

            if (ch == '[')
            {
                i++;
                arrayStack.Push(new List<object>());
                continue;
            }

            if (ch == ']')
            {
                i++;
                if (arrayStack.Count > 0)
                {
                    List<object> completed = arrayStack.Pop();
                    EmitToken(completed, tokens);
                }
                continue;
            }

            if (ch == '/')
            {
                i++;
                int start = i;
                while (i < n && !IsDelimiterOrSpace(s[i])) i++;
                EmitToken(new PdfName(s[start..i]), tokens);
                continue;
            }

            int tokStart = i;
            while (i < n && !IsDelimiterOrSpace(s[i])) i++;
            string word = s[tokStart..i];
            if (double.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out double num))
            {
                EmitToken(num, tokens);
            }
            else
            {
                EmitToken(word, tokens);
            }
        }

        return tokens;
    }

    private static bool IsDelimiterOrSpace(char c) =>
        char.IsWhiteSpace(c) || c is '(' or ')' or '<' or '>' or '[' or ']' or '/' or '%';

    [GeneratedRegex(@"(?m)(?:^|\s)(\d+)\s+\d+\s+obj\b")]
    private static partial Regex ObjHeaderRegex();

    [GeneratedRegex(@"/Pages\s+(\d+)\s+\d+\s+R")]
    private static partial Regex PagesRefRegex();

    [GeneratedRegex(@"/Kids\s*\[([^\]]*)\]")]
    private static partial Regex KidsArrayRegex();

    [GeneratedRegex(@"(\d+)\s+\d+\s+R")]
    private static partial Regex ObjRefRegex();

    [GeneratedRegex(@"/Contents\s*\[([^\]]*)\]")]
    private static partial Regex ContentsArrayRegex();

    [GeneratedRegex(@"/Contents\s+(\d+)\s+\d+\s+R")]
    private static partial Regex ContentsSingleRegex();

    [GeneratedRegex(@"/Resources\s+(\d+)\s+\d+\s+R")]
    private static partial Regex ResourcesRefRegex();

    [GeneratedRegex(@"/([A-Za-z0-9_+.-]+)\s+(\d+)\s+\d+\s+R")]
    private static partial Regex FontRefEntryRegex();

    [GeneratedRegex(@"/ToUnicode\s+(\d+)\s+\d+\s+R")]
    private static partial Regex ToUnicodeRefRegex();

    [GeneratedRegex(@"beginbfchar([\s\S]*?)endbfchar")]
    private static partial Regex BfCharSectionRegex();

    [GeneratedRegex(@"<([0-9A-Fa-f]+)>\s*<([0-9A-Fa-f]+)>")]
    private static partial Regex BfCharPairRegex();

    [GeneratedRegex(@"beginbfrange([\s\S]*?)endbfrange")]
    private static partial Regex BfRangeSectionRegex();

    [GeneratedRegex(@"<([0-9A-Fa-f]+)>\s*<([0-9A-Fa-f]+)>\s*<([0-9A-Fa-f]+)>")]
    private static partial Regex BfRangeEntryRegex();
}
