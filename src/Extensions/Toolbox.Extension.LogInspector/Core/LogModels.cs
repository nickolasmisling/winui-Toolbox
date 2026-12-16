using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace Toolbox.Extension.LogInspector.Core;

public enum LogSeverity
{
    Trace = 0,
    Debug = 1,
    Info = 2,
    Warn = 3,
    Error = 4,
    Fatal = 5
}

public static class LogSeverityExtensions
{
    public static readonly IReadOnlyList<LogSeverity> AllDescending =
    [
        LogSeverity.Fatal,
        LogSeverity.Error,
        LogSeverity.Warn,
        LogSeverity.Info,
        LogSeverity.Debug,
        LogSeverity.Trace
    ];

    public static string ShortLabel(this LogSeverity severity) => severity switch
    {
        LogSeverity.Trace => "TRC",
        LogSeverity.Debug => "DBG",
        LogSeverity.Info => "INF",
        LogSeverity.Warn => "WRN",
        LogSeverity.Error => "ERR",
        LogSeverity.Fatal => "FTL",
        _ => "INF"
    };

    public static string DisplayName(this LogSeverity severity) => severity switch
    {
        LogSeverity.Trace => "Trace",
        LogSeverity.Debug => "Debug",
        LogSeverity.Info => "Info",
        LogSeverity.Warn => "Warn",
        LogSeverity.Error => "Error",
        LogSeverity.Fatal => "Fatal",
        _ => "Info"
    };

    public static bool IsErrorOrFatal(this LogSeverity severity) =>
        severity is LogSeverity.Error or LogSeverity.Fatal;
}

public sealed class LogEntry
{
    private static readonly JsonSerializerOptions IndentedJsonOptions = new()
    {
        WriteIndented = true
    };

    private static readonly JsonSerializerOptions CompactJsonOptions = new()
    {
        WriteIndented = false
    };

    public int LineNumber { get; set; }

    public DateTimeOffset? Timestamp { get; set; }

    public LogSeverity Severity { get; set; } = LogSeverity.Info;

    public string Service { get; set; } = string.Empty;

    public string Message { get; set; } = string.Empty;

    public string? CorrelationId { get; set; }

    public double? LatencyMs { get; set; }

    public string? ExceptionText { get; set; }

    public Dictionary<string, string> StructuredFields { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public string RawLine { get; set; } = string.Empty;

    public bool IsJson { get; set; }

    public bool IsPinned { get; set; }

    /// <summary>
    /// Returns a formatted or compact JSON representation of this log entry.
    /// For JSONL entries, preserves the original JSON structure; for plain-text entries,
    /// synthesizes a structured JSON object suitable for inspection, export, or JSON Schema generation.
    /// </summary>
    public string ToJsonString(bool indented = true)
    {
        JsonSerializerOptions options = indented ? IndentedJsonOptions : CompactJsonOptions;

        if (IsJson && !string.IsNullOrWhiteSpace(RawLine))
        {
            string candidate = RawLine;
            int nl = candidate.IndexOf('\n');
            if (nl > 0)
            {
                candidate = candidate[..nl].Trim();
            }

            try
            {
                using JsonDocument doc = JsonDocument.Parse(candidate);
                return JsonSerializer.Serialize(doc.RootElement, options);
            }
            catch
            {
                // Fall back to synthesized structured JSON object.
            }
        }

        var obj = new Dictionary<string, object?>
        {
            ["lineNumber"] = LineNumber,
            ["timestamp"] = Timestamp?.ToString("O", CultureInfo.InvariantCulture),
            ["level"] = Severity.DisplayName().ToUpperInvariant(),
            ["service"] = string.IsNullOrEmpty(Service) ? "unknown" : Service,
            ["message"] = Message
        };

        if (!string.IsNullOrWhiteSpace(CorrelationId))
        {
            obj["correlationId"] = CorrelationId;
        }

        if (LatencyMs.HasValue)
        {
            obj["latencyMs"] = Math.Round(LatencyMs.Value, 2);
        }

        if (!string.IsNullOrWhiteSpace(ExceptionText))
        {
            obj["exception"] = ExceptionText;
        }

        if (StructuredFields.Count > 0)
        {
            var fieldsObj = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, string> kvp in StructuredFields)
            {
                fieldsObj[kvp.Key] = ParseTypedScalar(kvp.Value);
            }
            obj["fields"] = fieldsObj;
        }

        return JsonSerializer.Serialize(obj, options);
    }

    private static object? ParseTypedScalar(string raw)
    {
        if (string.Equals(raw, "null", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        if (bool.TryParse(raw, out bool b))
        {
            return b;
        }
        if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out long l))
        {
            return l;
        }
        if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) &&
            !double.IsNaN(d) && !double.IsInfinity(d))
        {
            return d;
        }
        return raw;
    }
}

public sealed class LogFilterOptions
{
    public string Query { get; set; } = string.Empty;

    public bool UseRegex { get; set; }

    public bool CaseSensitive { get; set; }

    public HashSet<LogSeverity> EnabledSeverities { get; set; } = new(Enum.GetValues<LogSeverity>());

    public string? ServiceFilter { get; set; }

    public string? CorrelationIdFilter { get; set; }

    public bool PinnedOnly { get; set; }

    public DateTimeOffset? BucketStartUtc { get; set; }

    public DateTimeOffset? BucketEndUtc { get; set; }

    public bool BucketInclusiveEnd { get; set; }

    public int? RowBucketIndex { get; private set; }

    public void SelectBucket(LogHistogramBucket? bucket)
    {
        bool byRow = bucket?.StartIndex is not null;
        RowBucketIndex = byRow ? bucket!.Index : null;
        BucketStartUtc = byRow ? null : bucket?.StartUtc;
        BucketEndUtc = byRow ? null : bucket?.EndUtc;
        BucketInclusiveEnd = !byRow && bucket?.IsFinalBucket == true;
    }

    public bool HasActiveFilters =>
        !string.IsNullOrWhiteSpace(Query) ||
        EnabledSeverities.Count < Enum.GetValues<LogSeverity>().Length ||
        !string.IsNullOrWhiteSpace(ServiceFilter) ||
        !string.IsNullOrWhiteSpace(CorrelationIdFilter) ||
        PinnedOnly ||
        RowBucketIndex.HasValue ||
        BucketStartUtc.HasValue ||
        BucketEndUtc.HasValue;

    public void Reset()
    {
        Query = string.Empty;
        UseRegex = false;
        CaseSensitive = false;
        EnabledSeverities = new HashSet<LogSeverity>(Enum.GetValues<LogSeverity>());
        ServiceFilter = null;
        CorrelationIdFilter = null;
        PinnedOnly = false;
        SelectBucket(null);
    }

    public LogFilterOptions Clone() => new()
    {
        Query = Query,
        UseRegex = UseRegex,
        CaseSensitive = CaseSensitive,
        EnabledSeverities = new HashSet<LogSeverity>(EnabledSeverities),
        ServiceFilter = ServiceFilter,
        CorrelationIdFilter = CorrelationIdFilter,
        PinnedOnly = PinnedOnly,
        RowBucketIndex = RowBucketIndex,
        BucketStartUtc = BucketStartUtc,
        BucketEndUtc = BucketEndUtc,
        BucketInclusiveEnd = BucketInclusiveEnd
    };
}

public sealed class LogHistogramBucket
{
    public int Index { get; set; }

    // Without timestamps, positions refer to the rows remaining after text and facet filters.
    public int? StartIndex { get; init; }

    public string RangeLabel => StartIndex is int first
        ? $"Rows {first + 1}–{first + TotalCount}"
        : $"{StartUtc.ToLocalTime():HH:mm:ss} – {EndUtc.ToLocalTime():HH:mm:ss}";

    public DateTimeOffset StartUtc { get; set; }

    public DateTimeOffset EndUtc { get; set; }

    public string Label { get; set; } = string.Empty;

    public int TotalCount { get; set; }

    public int ErrorCount { get; set; }

    public int WarnCount { get; set; }

    public int InfoCount { get; set; }

    public bool IsFinalBucket { get; set; }
}

public sealed record ServiceFacetCount(string Service, int Count, int ErrorCount);

public sealed class LogSummaryStats
{
    public int TotalCount { get; set; }

    public int TraceCount { get; set; }

    public int DebugCount { get; set; }

    public int InfoCount { get; set; }

    public int WarnCount { get; set; }

    public int ErrorCount { get; set; }

    public int FatalCount { get; set; }

    public int TotalErrors => ErrorCount + FatalCount;

    public Dictionary<LogSeverity, int> SeverityCounts { get; set; } = new();

    public IReadOnlyList<ServiceFacetCount> TopServices { get; set; } = Array.Empty<ServiceFacetCount>();

    public double ErrorRatePercent { get; set; }

    public double? P95LatencyMs { get; set; }

    public double? AvgLatencyMs { get; set; }

    public int UniqueCorrelationCount { get; set; }

    public int PinnedCount { get; set; }

    internal LogSummaryStats Snapshot()
    {
        var copy = (LogSummaryStats)MemberwiseClone();
        copy.SeverityCounts = new(SeverityCounts);
        copy.TopServices = TopServices.ToArray();
        return copy;
    }
}

public sealed class LogQueryResult
{
    public IReadOnlyList<LogEntry> Entries { get; init; } = Array.Empty<LogEntry>();

    public LogSummaryStats Stats { get; init; } = new();

    public LogSummaryStats OverallStats { get; init; } = new();

    public IReadOnlyList<LogHistogramBucket> Histogram { get; init; } = Array.Empty<LogHistogramBucket>();

    public string? FilterError { get; init; }
}
