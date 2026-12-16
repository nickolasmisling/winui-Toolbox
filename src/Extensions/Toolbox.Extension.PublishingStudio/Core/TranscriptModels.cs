using System;
using System.Collections.Generic;

namespace Toolbox.Extension.PublishingStudio.Core;

public enum TranscriptFormat
{
    Auto,
    Srt,
    WebVtt,
    Plain
}

public sealed class TranscriptSegment
{
    public int Index { get; set; }
    public TimeSpan Start { get; set; }
    public TimeSpan End { get; set; }
    public string Speaker { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;
    public int SourceOffset { get; set; }
}

public sealed class TranscriptDocument
{
    public string Title { get; set; } = "Untitled Transcript";
    public string? FilePath { get; set; }
    public string NewLine { get; set; } = "\n";
    public TranscriptFormat SourceFormat { get; set; } = TranscriptFormat.Plain;
    public List<TranscriptSegment> Segments { get; set; } = new();
}

public sealed record SpeakerStats(
    string Speaker,
    int SegmentCount,
    int WordCount,
    TimeSpan Duration,
    double TalkTimePercent,
    double WordsPerMinute);

public sealed record KeywordCount(string Word, int Count);

public sealed record TranscriptAnalyticsResult(
    TimeSpan TotalDuration,
    int TotalWords,
    int TotalSegments,
    double OverallWordsPerMinute,
    IReadOnlyList<SpeakerStats> Speakers,
    IReadOnlyList<KeywordCount> TopKeywords);

public sealed record TranscriptSearchMatch(
    int SegmentIndex,
    int StartOffset,
    int Length,
    string MatchedText);
