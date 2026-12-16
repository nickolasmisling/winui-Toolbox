using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Toolbox.Extension.PublishingStudio.Core;

public static partial class TranscriptParser
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    [GeneratedRegex(@"^(\d{1,2}:)?\d{2}:\d{2}[,\.]\d{3}\s*-->\s*(\d{1,2}:)?\d{2}:\d{2}[,\.]\d{3}", RegexOptions.Compiled)]
    private static partial Regex TimestampRangeRegex();

    [GeneratedRegex(@"^<v\s+([^>]+)>(.*)$", RegexOptions.Compiled)]
    private static partial Regex VttVoiceTagRegex();

    [GeneratedRegex(@"^\[(\d{1,2}:\d{2}(?::\d{2})?(?:[\.,]\d{1,3})?)\]\s*(.+)$", RegexOptions.Compiled)]
    private static partial Regex BracketedTimestampRegex();

    [GeneratedRegex(@"^([^\r\n:]{1,48}):\s+(.+)$", RegexOptions.Compiled)]
    private static partial Regex SpeakerPrefixRegex();

    public static TranscriptDocument Parse(string rawText, string? title = null, string? filePath = null)
    {
        rawText ??= string.Empty;
        string detectedNewLine = rawText.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

        TranscriptFormat format = DetectFormat(rawText);
        var doc = new TranscriptDocument
        {
            Title = string.IsNullOrWhiteSpace(title)
                ? (string.IsNullOrWhiteSpace(filePath) ? "Untitled Transcript" : System.IO.Path.GetFileNameWithoutExtension(filePath))
                : title.Trim(),
            FilePath = filePath,
            NewLine = detectedNewLine,
            SourceFormat = format
        };

        switch (format)
        {
            case TranscriptFormat.WebVtt:
                ParseVttOrSrt(rawText, isVtt: true, doc.Segments);
                break;
            case TranscriptFormat.Srt:
                ParseVttOrSrt(rawText, isVtt: false, doc.Segments);
                break;
            default:
                ParsePlain(rawText, doc.Segments);
                break;
        }

        return doc;
    }

    public static TranscriptFormat DetectFormat(string rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText)) return TranscriptFormat.Plain;

        string trimmed = rawText.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        if (trimmed.StartsWith("WEBVTT", StringComparison.OrdinalIgnoreCase))
        {
            return TranscriptFormat.WebVtt;
        }

        string[] lines = rawText.Split('\n', 20);
        foreach (string line in lines)
        {
            if (TimestampRangeRegex().IsMatch(line.Trim()))
            {
                return line.Contains(',', StringComparison.Ordinal) ? TranscriptFormat.Srt : TranscriptFormat.WebVtt;
            }
        }

        return TranscriptFormat.Plain;
    }

    private static void ParseVttOrSrt(string rawText, bool isVtt, List<TranscriptSegment> segments)
    {
        List<(string Line, int Offset)> lines = SplitLinesWithOffsets(rawText);
        int i = 0;
        if (isVtt && i < lines.Count && lines[i].Line.TrimStart('\uFEFF').StartsWith("WEBVTT", StringComparison.OrdinalIgnoreCase))
        {
            i++;
            while (i < lines.Count && !string.IsNullOrWhiteSpace(lines[i].Line))
            {
                i++;
            }
        }

        int nextIndex = 1;
        while (i < lines.Count)
        {
            while (i < lines.Count && string.IsNullOrWhiteSpace(lines[i].Line))
            {
                i++;
            }
            if (i >= lines.Count) break;

            int blockOffset = lines[i].Offset;
            string current = lines[i].Line.Trim();

            // Skip VTT NOTE / STYLE / REGION blocks
            if (isVtt && (current.StartsWith("NOTE", StringComparison.Ordinal) ||
                          current.StartsWith("STYLE", StringComparison.Ordinal) ||
                          current.StartsWith("REGION", StringComparison.Ordinal)))
            {
                while (i < lines.Count && !string.IsNullOrWhiteSpace(lines[i].Line)) i++;
                continue;
            }

            int parsedIndex = nextIndex;
            if (!TimestampRangeRegex().IsMatch(current))
            {
                if (int.TryParse(current, NumberStyles.Integer, CultureInfo.InvariantCulture, out int cueNum))
                {
                    parsedIndex = cueNum;
                }
                i++;
                if (i >= lines.Count) break;
                current = lines[i].Line.Trim();
            }

            if (!TryParseTimestampRange(current, out TimeSpan start, out TimeSpan end))
            {
                i++;
                continue;
            }

            i++;
            var textLines = new List<string>();
            while (i < lines.Count && !string.IsNullOrWhiteSpace(lines[i].Line))
            {
                textLines.Add(lines[i].Line);
                i++;
            }

            string combined = string.Join("\n", textLines);
            (string speaker, string body) = ExtractSpeakerAndText(combined);

            segments.Add(new TranscriptSegment
            {
                Index = parsedIndex,
                Start = start,
                End = end,
                Speaker = speaker,
                Text = body,
                SourceOffset = blockOffset
            });
            nextIndex = parsedIndex + 1;
        }
    }

    private static void ParsePlain(string rawText, List<TranscriptSegment> segments)
    {
        List<(string Line, int Offset)> lines = SplitLinesWithOffsets(rawText);
        int index = 1;
        TimeSpan syntheticCursor = TimeSpan.Zero;

        foreach ((string line, int offset) in lines)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;

            TimeSpan start = syntheticCursor;
            string remainder = line.Trim();

            Match bracketMatch = BracketedTimestampRegex().Match(remainder);
            if (bracketMatch.Success && TryParseSingleTimestamp(bracketMatch.Groups[1].Value, out TimeSpan ts))
            {
                start = ts;
                remainder = bracketMatch.Groups[2].Value;
            }

            (string speaker, string text) = ExtractSpeakerAndText(remainder);
            int wordCount = Math.Max(1, text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length);
            TimeSpan estimatedDuration = TimeSpan.FromSeconds(Math.Max(2, wordCount * 0.45));

            segments.Add(new TranscriptSegment
            {
                Index = index++,
                Start = start,
                End = start + estimatedDuration,
                Speaker = speaker,
                Text = text,
                SourceOffset = offset
            });

            syntheticCursor = start + estimatedDuration;
        }
    }

    private static (string Speaker, string Text) ExtractSpeakerAndText(string text)
    {
        if (string.IsNullOrEmpty(text)) return (string.Empty, string.Empty);

        Match vttMatch = VttVoiceTagRegex().Match(text);
        if (vttMatch.Success)
        {
            string sp = vttMatch.Groups[1].Value.Trim();
            string body = vttMatch.Groups[2].Value.Replace("</v>", string.Empty, StringComparison.Ordinal).TrimStart();
            return (sp, body);
        }

        Match spMatch = SpeakerPrefixRegex().Match(text);
        if (spMatch.Success)
        {
            string candidate = spMatch.Groups[1].Value.Trim();
            if (!candidate.Contains("http", StringComparison.OrdinalIgnoreCase))
            {
                return (candidate, spMatch.Groups[2].Value);
            }
        }

        return (string.Empty, text);
    }

    private static List<(string Line, int Offset)> SplitLinesWithOffsets(string text)
    {
        var result = new List<(string, int)>();
        int pos = 0;
        while (pos <= text.Length)
        {
            int lf = text.IndexOf('\n', pos);
            if (lf < 0)
            {
                string tail = text[pos..].TrimEnd('\r');
                result.Add((tail, pos));
                break;
            }

            int len = lf - pos;
            if (len > 0 && text[lf - 1] == '\r') len--;
            result.Add((text.Substring(pos, len), pos));
            pos = lf + 1;
            if (pos == text.Length) break;
        }
        return result;
    }

    private static bool TryParseTimestampRange(string line, out TimeSpan start, out TimeSpan end)
    {
        start = TimeSpan.Zero;
        end = TimeSpan.Zero;
        int arrow = line.IndexOf("-->", StringComparison.Ordinal);
        if (arrow < 0) return false;

        string left = line[..arrow].Trim();
        string right = line[(arrow + 3)..].Trim();
        int spaceAfterEnd = right.IndexOfAny([' ', '\t']);
        if (spaceAfterEnd > 0) right = right[..spaceAfterEnd];

        return TryParseSingleTimestamp(left, out start) && TryParseSingleTimestamp(right, out end);
    }

    public static bool TryParseSingleTimestamp(string value, out TimeSpan ts)
    {
        ts = TimeSpan.Zero;
        if (string.IsNullOrWhiteSpace(value)) return false;

        string normalized = value.Trim().Replace(',', '.');
        string[] parts = normalized.Split(':');
        if (parts.Length == 2)
        {
            normalized = "00:" + normalized;
        }
        else if (parts.Length != 3)
        {
            return false;
        }

        string[] hms = normalized.Split(':');
        if (!int.TryParse(hms[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int hours)) return false;
        if (!int.TryParse(hms[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int minutes)) return false;
        if (!double.TryParse(hms[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds)) return false;

        int wholeSeconds = (int)Math.Floor(seconds);
        int millis = (int)Math.Round((seconds - wholeSeconds) * 1000.0);
        ts = new TimeSpan(0, hours, minutes, wholeSeconds, millis);
        return true;
    }

    public static string FormatSrtTimestamp(TimeSpan ts) =>
        $"{(int)ts.TotalHours:D2}:{ts.Minutes:D2}:{ts.Seconds:D2},{ts.Milliseconds:D3}";

    public static string FormatVttTimestamp(TimeSpan ts) =>
        $"{(int)ts.TotalHours:D2}:{ts.Minutes:D2}:{ts.Seconds:D2}.{ts.Milliseconds:D3}";

    public static string ExportSrt(TranscriptDocument doc)
    {
        ArgumentNullException.ThrowIfNull(doc);
        string nl = string.IsNullOrEmpty(doc.NewLine) ? "\n" : doc.NewLine;
        var sb = new StringBuilder();
        for (int i = 0; i < doc.Segments.Count; i++)
        {
            TranscriptSegment seg = doc.Segments[i];
            int idx = seg.Index > 0 ? seg.Index : i + 1;
            sb.Append(idx).Append(nl);
            sb.Append(FormatSrtTimestamp(seg.Start)).Append(" --> ").Append(FormatSrtTimestamp(seg.End)).Append(nl);
            string body = string.IsNullOrWhiteSpace(seg.Speaker) ? seg.Text : $"{seg.Speaker}: {seg.Text}";
            sb.Append(body.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", nl, StringComparison.Ordinal)).Append(nl);
            if (i < doc.Segments.Count - 1) sb.Append(nl);
        }
        return sb.ToString();
    }

    public static string ExportVtt(TranscriptDocument doc)
    {
        ArgumentNullException.ThrowIfNull(doc);
        string nl = string.IsNullOrEmpty(doc.NewLine) ? "\n" : doc.NewLine;
        var sb = new StringBuilder();
        sb.Append("WEBVTT").Append(nl).Append(nl);
        for (int i = 0; i < doc.Segments.Count; i++)
        {
            TranscriptSegment seg = doc.Segments[i];
            sb.Append(FormatVttTimestamp(seg.Start)).Append(" --> ").Append(FormatVttTimestamp(seg.End)).Append(nl);
            string body = string.IsNullOrWhiteSpace(seg.Speaker) ? seg.Text : $"<v {seg.Speaker}>{seg.Text}";
            sb.Append(body.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", nl, StringComparison.Ordinal)).Append(nl);
            if (i < doc.Segments.Count - 1) sb.Append(nl);
        }
        return sb.ToString();
    }

    public static string ExportMarkdown(TranscriptDocument doc)
    {
        ArgumentNullException.ThrowIfNull(doc);
        string nl = string.IsNullOrEmpty(doc.NewLine) ? "\n" : doc.NewLine;
        var sb = new StringBuilder();
        sb.Append("# ").Append(doc.Title).Append(nl).Append(nl);

        string? lastSpeaker = null;
        foreach (TranscriptSegment seg in doc.Segments)
        {
            string speaker = string.IsNullOrWhiteSpace(seg.Speaker) ? "Speaker" : seg.Speaker;
            if (!string.Equals(speaker, lastSpeaker, StringComparison.Ordinal))
            {
                if (lastSpeaker is not null) sb.Append(nl);
                sb.Append("## ").Append(speaker).Append(nl);
                lastSpeaker = speaker;
            }
            sb.Append("- `[").Append(FormatVttTimestamp(seg.Start)[..8]).Append("]` ").Append(seg.Text).Append(nl);
        }
        return sb.ToString();
    }

    public static string ExportPlainText(TranscriptDocument doc)
    {
        ArgumentNullException.ThrowIfNull(doc);
        string nl = string.IsNullOrEmpty(doc.NewLine) ? "\n" : doc.NewLine;
        var sb = new StringBuilder();
        foreach (TranscriptSegment seg in doc.Segments)
        {
            string ts = $"[{seg.Start:hh\\:mm\\:ss}]";
            if (!string.IsNullOrWhiteSpace(seg.Speaker))
            {
                sb.Append(ts).Append(' ').Append(seg.Speaker).Append(": ").Append(seg.Text).Append(nl);
            }
            else
            {
                sb.Append(ts).Append(' ').Append(seg.Text).Append(nl);
            }
        }
        return sb.ToString();
    }

    public static string ExportJson(TranscriptDocument doc)
    {
        ArgumentNullException.ThrowIfNull(doc);
        return JsonSerializer.Serialize(doc, JsonOptions);
    }
}
