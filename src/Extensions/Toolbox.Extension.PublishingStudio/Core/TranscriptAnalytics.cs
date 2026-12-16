using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Toolbox.Extension.PublishingStudio.Core;

public static partial class TranscriptAnalytics
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(2);

    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "and", "are", "as", "at", "be", "but", "by", "for", "from", "had", "has", "have",
        "he", "her", "hers", "him", "his", "i", "if", "in", "into", "is", "it", "its", "just", "me",
        "my", "no", "not", "of", "on", "or", "our", "ours", "she", "so", "that", "the", "their",
        "them", "then", "there", "these", "they", "this", "to", "too", "up", "us", "was", "we",
        "were", "what", "when", "where", "which", "who", "will", "with", "would", "you", "your",
        "uh", "um", "yeah", "yes", "ok", "okay", "like", "know", "think", "right", "well"
    };

    [GeneratedRegex(@"[\p{L}\p{N}][\p{L}\p{N}'\-]*", RegexOptions.Compiled)]
    private static partial Regex WordTokenRegex();

    public static TranscriptAnalyticsResult Analyze(TranscriptDocument doc, int topKeywordCount = 10)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (doc.Segments.Count == 0)
        {
            return new TranscriptAnalyticsResult(
                TimeSpan.Zero,
                0,
                0,
                0,
                Array.Empty<SpeakerStats>(),
                Array.Empty<KeywordCount>());
        }

        TimeSpan maxEnd = doc.Segments.Max(s => s.End);
        TimeSpan minStart = doc.Segments.Min(s => s.Start);
        TimeSpan totalWallDuration = maxEnd > minStart ? maxEnd - minStart : TimeSpan.Zero;

        var speakerAcc = new Dictionary<string, (int Segments, int Words, TimeSpan Duration)>(StringComparer.OrdinalIgnoreCase);
        var keywordFreq = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int totalWords = 0;
        TimeSpan sumSpeakerDuration = TimeSpan.Zero;

        foreach (TranscriptSegment seg in doc.Segments)
        {
            string speaker = string.IsNullOrWhiteSpace(seg.Speaker) ? "Unattributed" : seg.Speaker.Trim();
            TimeSpan segDur = seg.End > seg.Start ? seg.End - seg.Start : TimeSpan.Zero;

            MatchCollection words = WordTokenRegex().Matches(seg.Text ?? string.Empty);
            int segWords = words.Count;
            totalWords += segWords;
            sumSpeakerDuration += segDur;

            if (speakerAcc.TryGetValue(speaker, out var cur))
            {
                speakerAcc[speaker] = (cur.Segments + 1, cur.Words + segWords, cur.Duration + segDur);
            }
            else
            {
                speakerAcc[speaker] = (1, segWords, segDur);
            }

            foreach (Match m in words)
            {
                string w = m.Value.ToLowerInvariant();
                if (w.Length >= 3 && !StopWords.Contains(w))
                {
                    keywordFreq[w] = keywordFreq.TryGetValue(w, out int c) ? c + 1 : 1;
                }
            }
        }

        double denomSeconds = sumSpeakerDuration.TotalSeconds > 0
            ? sumSpeakerDuration.TotalSeconds
            : Math.Max(1.0, totalWallDuration.TotalSeconds);

        var speakers = speakerAcc
            .Select(kvp =>
            {
                double pct = sumSpeakerDuration.TotalSeconds > 0
                    ? Math.Round(kvp.Value.Duration.TotalSeconds / denomSeconds * 100.0, 1)
                    : Math.Round(kvp.Value.Words / Math.Max(1.0, totalWords) * 100.0, 1);
                double wpm = kvp.Value.Duration.TotalMinutes > 0.01
                    ? Math.Round(kvp.Value.Words / kvp.Value.Duration.TotalMinutes, 1)
                    : 0.0;
                return new SpeakerStats(
                    kvp.Key,
                    kvp.Value.Segments,
                    kvp.Value.Words,
                    kvp.Value.Duration,
                    pct,
                    wpm);
            })
            .OrderByDescending(s => s.Duration)
            .ThenByDescending(s => s.WordCount)
            .ToList();

        double overallWpm = totalWallDuration.TotalMinutes > 0.01
            ? Math.Round(totalWords / totalWallDuration.TotalMinutes, 1)
            : 0.0;

        var topKeywords = keywordFreq
            .OrderByDescending(kvp => kvp.Value)
            .ThenBy(kvp => kvp.Key, StringComparer.OrdinalIgnoreCase)
            .Take(Math.Max(1, topKeywordCount))
            .Select(kvp => new KeywordCount(kvp.Key, kvp.Value))
            .ToList();

        return new TranscriptAnalyticsResult(
            totalWallDuration,
            totalWords,
            doc.Segments.Count,
            overallWpm,
            speakers,
            topKeywords);
    }

    public static IReadOnlyList<TranscriptSearchMatch> Search(
        TranscriptDocument doc,
        string query,
        bool useRegex,
        bool caseSensitive = false)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (string.IsNullOrEmpty(query)) return Array.Empty<TranscriptSearchMatch>();

        var matches = new List<TranscriptSearchMatch>();
        if (useRegex)
        {
            RegexOptions options = caseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase;
            var regex = new Regex(query, options, RegexTimeout);
            for (int i = 0; i < doc.Segments.Count; i++)
            {
                string text = doc.Segments[i].Text ?? string.Empty;
                foreach (Match m in regex.Matches(text))
                {
                    if (m.Length > 0)
                    {
                        matches.Add(new TranscriptSearchMatch(i, m.Index, m.Length, m.Value));
                    }
                }
            }
        }
        else
        {
            StringComparison comp = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            for (int i = 0; i < doc.Segments.Count; i++)
            {
                string text = doc.Segments[i].Text ?? string.Empty;
                int start = 0;
                while (start < text.Length)
                {
                    int idx = text.IndexOf(query, start, comp);
                    if (idx < 0) break;
                    matches.Add(new TranscriptSearchMatch(i, idx, query.Length, text.Substring(idx, query.Length)));
                    start = idx + query.Length;
                }
            }
        }

        return matches;
    }

    public static int RenameSpeaker(TranscriptDocument doc, string oldSpeaker, string newSpeaker)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (string.IsNullOrWhiteSpace(newSpeaker)) return 0;

        string target = newSpeaker.Trim();
        int updated = 0;
        foreach (TranscriptSegment seg in doc.Segments)
        {
            string current = string.IsNullOrWhiteSpace(seg.Speaker) ? "Unattributed" : seg.Speaker.Trim();
            if (string.Equals(current, oldSpeaker.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                seg.Speaker = target;
                updated++;
            }
        }
        return updated;
    }

    public static string BuildMeetingSummaryMarkdown(TranscriptDocument doc, int maxKeySegments = 8)
    {
        ArgumentNullException.ThrowIfNull(doc);
        TranscriptAnalyticsResult stats = Analyze(doc);
        var sb = new StringBuilder();

        sb.AppendLine($"**Source Transcript:** {doc.Title}  ");
        sb.AppendLine($"**Duration:** {stats.TotalDuration:hh\\:mm\\:ss} · **Segments:** {stats.TotalSegments} · **Words:** {stats.TotalWords} ({stats.OverallWordsPerMinute:F0} WPM)");
        sb.AppendLine();

        if (stats.Speakers.Count > 0)
        {
            sb.AppendLine("### Speaker Breakdown");
            foreach (SpeakerStats sp in stats.Speakers)
            {
                sb.AppendLine($"- **{sp.Speaker}**: {sp.TalkTimePercent:F1}% talk time ({sp.Duration:mm\\:ss}, {sp.WordCount} words, {sp.WordsPerMinute:F0} WPM)");
            }
            sb.AppendLine();
        }

        if (stats.TopKeywords.Count > 0)
        {
            sb.AppendLine("### Top Topics");
            sb.AppendLine(string.Join(", ", stats.TopKeywords.Select(k => $"`{k.Word}` ({k.Count})")));
            sb.AppendLine();
        }

        if (doc.Segments.Count > 0)
        {
            sb.AppendLine("### Key Segments");
            int step = Math.Max(1, doc.Segments.Count / Math.Max(1, maxKeySegments));
            int added = 0;
            for (int i = 0; i < doc.Segments.Count && added < maxKeySegments; i += step)
            {
                TranscriptSegment seg = doc.Segments[i];
                string speaker = string.IsNullOrWhiteSpace(seg.Speaker) ? "Speaker" : seg.Speaker;
                sb.AppendLine($"- `[{seg.Start:hh\\:mm\\:ss}]` **{speaker}**: {seg.Text}");
                added++;
            }
        }

        return sb.ToString().TrimEnd();
    }
}
