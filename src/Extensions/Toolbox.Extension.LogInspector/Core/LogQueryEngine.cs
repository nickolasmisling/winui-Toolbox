using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Toolbox.Extension.LogInspector.Core;

/// <summary>
/// High-performance filtering, ReDoS-safe regex search, summary statistics (severity counts,
/// service facets, error rate %, P95 latency), time-series histogram bucketing, and
/// JSONL / CSV / Markdown exporting for parsed log streams.
/// </summary>
public sealed class LogQueryEngine
{
    public static readonly TimeSpan RegexMatchTimeout = TimeSpan.FromSeconds(2);

    public LogQueryResult Execute(
        IReadOnlyList<LogEntry> allEntries,
        LogFilterOptions filter,
        int histogramBucketCount = 24) =>
        Execute(allEntries, filter, histogramBucketCount, null);

    internal LogQueryResult Execute(
        IReadOnlyList<LogEntry> allEntries,
        LogFilterOptions filter,
        int histogramBucketCount,
        LogSummaryStats? cachedStats)
    {
        ArgumentNullException.ThrowIfNull(allEntries);
        ArgumentNullException.ThrowIfNull(filter);

        int bucketCount = Math.Clamp(histogramBucketCount, 6, 60);
        LogSummaryStats overallStats = cachedStats?.Snapshot() ?? ComputeStats(allEntries);

        Regex? compiledRegex = null;
        string? filterError = null;
        string query = filter.Query?.Trim() ?? string.Empty;

        if (!string.IsNullOrEmpty(query) && filter.UseRegex)
        {
            RegexOptions options = RegexOptions.CultureInvariant;
            if (!filter.CaseSensitive)
            {
                options |= RegexOptions.IgnoreCase;
            }

            try
            {
                compiledRegex = new Regex(query, options, RegexMatchTimeout);
            }
            catch (ArgumentException ex)
            {
                filterError = $"Invalid regex: {ex.Message}";
            }
        }

        // First pass: apply all non-time-bucket filters (used as the basis for the histogram
        // so clicking a bar highlights that time slice without collapsing the other bars).
        StringComparison textComparison = filter.CaseSensitive
            ? StringComparison.Ordinal
            : StringComparison.OrdinalIgnoreCase;

        bool hasSeverityFilter = filter.EnabledSeverities.Count < Enum.GetValues<LogSeverity>().Length;
        bool hasServiceFilter = !string.IsNullOrWhiteSpace(filter.ServiceFilter);
        bool hasCorrelationFilter = !string.IsNullOrWhiteSpace(filter.CorrelationIdFilter);

        bool matchAll = !hasSeverityFilter && !hasServiceFilter && !hasCorrelationFilter &&
                        !filter.PinnedOnly && query.Length == 0;
        // Snapshot even the unfiltered rows: a live tail can append before the next render.
        var preTimeMatches = matchAll ? new List<LogEntry>(allEntries) : new List<LogEntry>();
        if (!matchAll && filterError is null)
        {
            foreach (LogEntry entry in allEntries)
            {
                if (hasSeverityFilter && !filter.EnabledSeverities.Contains(entry.Severity))
                {
                    continue;
                }

                if (filter.PinnedOnly && !entry.IsPinned)
                {
                    continue;
                }

                if (hasServiceFilter &&
                    !string.Equals(entry.Service, filter.ServiceFilter, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (hasCorrelationFilter &&
                    !string.Equals(entry.CorrelationId, filter.CorrelationIdFilter, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!string.IsNullOrEmpty(query))
                {
                    try
                    {
                        if (!MatchesQuery(entry, query, compiledRegex, textComparison))
                        {
                            continue;
                        }
                    }
                    catch (RegexMatchTimeoutException)
                    {
                        filterError = "Regex search timed out after 2s (ReDoS protection). Simplify the pattern.";
                        preTimeMatches.Clear();
                        break;
                    }
                }

                preTimeMatches.Add(entry);
            }
        }

        IReadOnlyList<LogHistogramBucket> histogram = BuildHistogram(preTimeMatches, bucketCount);

        // Second pass: apply time-bucket drilldown if active.
        List<LogEntry> finalEntries;
        if (filterError is not null)
        {
            finalEntries = new List<LogEntry>();
        }
        else if (filter.RowBucketIndex is int index && (uint)index < (uint)histogram.Count &&
                 histogram[index].StartIndex is int offset)
        {
            finalEntries = preTimeMatches.GetRange(offset, histogram[index].TotalCount);
        }
        else if (filter.BucketStartUtc.HasValue && filter.BucketEndUtc.HasValue)
        {
            DateTimeOffset start = filter.BucketStartUtc.Value;
            DateTimeOffset end = filter.BucketEndUtc.Value;
            bool inclusiveEnd = filter.BucketInclusiveEnd;

            finalEntries = new List<LogEntry>();
            foreach (LogEntry entry in preTimeMatches)
            {
                if (!entry.Timestamp.HasValue)
                {
                    continue;
                }

                DateTimeOffset ts = entry.Timestamp.Value.ToUniversalTime();
                bool inRange = inclusiveEnd
                    ? ts >= start && ts <= end
                    : ts >= start && ts < end;

                if (inRange)
                {
                    finalEntries.Add(entry);
                }
            }
        }
        else
        {
            finalEntries = preTimeMatches;
        }

        // Filtering can only remove entries, so equal counts imply the same population.
        LogSummaryStats filteredStats = finalEntries.Count == allEntries.Count
            ? overallStats.Snapshot()
            : ComputeStats(finalEntries);

        return new LogQueryResult
        {
            Entries = finalEntries,
            Stats = filteredStats,
            OverallStats = overallStats,
            Histogram = histogram,
            FilterError = filterError
        };
    }

    public LogSummaryStats ComputeStats(IReadOnlyList<LogEntry> entries)
    {
        var severityCounts = new Dictionary<LogSeverity, int>
        {
            [LogSeverity.Trace] = 0,
            [LogSeverity.Debug] = 0,
            [LogSeverity.Info] = 0,
            [LogSeverity.Warn] = 0,
            [LogSeverity.Error] = 0,
            [LogSeverity.Fatal] = 0
        };

        var serviceMap = new Dictionary<string, (int Count, int Errors)>(StringComparer.OrdinalIgnoreCase);
        var latencies = new List<double>();
        var correlations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int pinnedCount = 0;

        foreach (LogEntry entry in entries)
        {
            severityCounts[entry.Severity] = severityCounts.GetValueOrDefault(entry.Severity) + 1;

            string svc = string.IsNullOrWhiteSpace(entry.Service) ? "unknown" : entry.Service;
            (int count, int errs) = serviceMap.GetValueOrDefault(svc);
            serviceMap[svc] = (count + 1, errs + (entry.Severity.IsErrorOrFatal() ? 1 : 0));

            if (entry.LatencyMs.HasValue && !double.IsNaN(entry.LatencyMs.Value) && entry.LatencyMs.Value >= 0)
            {
                latencies.Add(entry.LatencyMs.Value);
            }

            if (!string.IsNullOrWhiteSpace(entry.CorrelationId))
            {
                correlations.Add(entry.CorrelationId);
            }

            if (entry.IsPinned)
            {
                pinnedCount++;
            }
        }

        List<ServiceFacetCount> topServices = serviceMap
            .Select(kvp => new ServiceFacetCount(kvp.Key, kvp.Value.Count, kvp.Value.Errors))
            .OrderByDescending(s => s.Count)
            .ThenBy(s => s.Service, StringComparer.OrdinalIgnoreCase)
            .ToList();

        double? p95 = null;
        double? avg = null;
        if (latencies.Count > 0)
        {
            latencies.Sort();
            avg = latencies.Average();
            int index = (int)Math.Ceiling(0.95 * latencies.Count) - 1;
            index = Math.Clamp(index, 0, latencies.Count - 1);
            p95 = latencies[index];
        }

        int total = entries.Count;
        int errorAndFatal = severityCounts[LogSeverity.Error] + severityCounts[LogSeverity.Fatal];
        double errorRate = total > 0 ? Math.Round(errorAndFatal * 100.0 / total, 2) : 0.0;

        return new LogSummaryStats
        {
            TotalCount = total,
            TraceCount = severityCounts[LogSeverity.Trace],
            DebugCount = severityCounts[LogSeverity.Debug],
            InfoCount = severityCounts[LogSeverity.Info],
            WarnCount = severityCounts[LogSeverity.Warn],
            ErrorCount = severityCounts[LogSeverity.Error],
            FatalCount = severityCounts[LogSeverity.Fatal],
            SeverityCounts = severityCounts,
            TopServices = topServices,
            ErrorRatePercent = errorRate,
            P95LatencyMs = p95.HasValue ? Math.Round(p95.Value, 1) : null,
            AvgLatencyMs = avg.HasValue ? Math.Round(avg.Value, 1) : null,
            UniqueCorrelationCount = correlations.Count,
            PinnedCount = pinnedCount
        };
    }

    public IReadOnlyList<LogHistogramBucket> BuildHistogram(IReadOnlyList<LogEntry> entries, int bucketCount = 24)
    {
        bucketCount = Math.Clamp(bucketCount, 6, 60);
        if (entries.Count == 0)
        {
            return Array.Empty<LogHistogramBucket>();
        }

        DateTimeOffset? minTs = null;
        DateTimeOffset? maxTs = null;
        foreach (LogEntry e in entries)
        {
            if (!e.Timestamp.HasValue)
            {
                continue;
            }
            DateTimeOffset utc = e.Timestamp.Value.ToUniversalTime();
            if (!minTs.HasValue || utc < minTs.Value) minTs = utc;
            if (!maxTs.HasValue || utc > maxTs.Value) maxTs = utc;
        }

        // If no timestamps exist, create synthetic index buckets so the histogram still shows severity spikes.
        if (!minTs.HasValue || !maxTs.HasValue)
        {
            return BuildIndexFallbackHistogram(entries, Math.Min(bucketCount, Math.Max(1, entries.Count)));
        }

        DateTimeOffset start = minTs.Value;
        DateTimeOffset end = maxTs.Value;
        TimeSpan span = end - start;
        if (span.TotalSeconds < 1)
        {
            const long padding = 30 * TimeSpan.TicksPerSecond;
            start = start.AddTicks(-Math.Min(padding, start.Ticks));
            end = end.AddTicks(Math.Min(padding, DateTimeOffset.MaxValue.Ticks - end.Ticks));
            span = end - start;
        }

        // Use the exact same integral width for placement and the clickable boundaries.
        long bucketTicks = (span.Ticks + bucketCount - 1) / bucketCount;
        bool multiDay = span.TotalHours >= 24;
        string labelFormat = multiDay ? "MM-dd HH:mm" : "HH:mm:ss";

        var buckets = new LogHistogramBucket[bucketCount];
        for (int i = 0; i < bucketCount; i++)
        {
            DateTimeOffset bStart = start.AddTicks(i * bucketTicks);
            DateTimeOffset bEnd = i == bucketCount - 1
                ? end
                : bStart.AddTicks(bucketTicks);

            buckets[i] = new LogHistogramBucket
            {
                Index = i,
                StartUtc = bStart,
                EndUtc = bEnd,
                Label = bStart.ToLocalTime().ToString(labelFormat, CultureInfo.InvariantCulture),
                IsFinalBucket = i == bucketCount - 1
            };
        }

        foreach (LogEntry e in entries)
        {
            if (!e.Timestamp.HasValue)
            {
                continue;
            }

            DateTimeOffset utc = e.Timestamp.Value.ToUniversalTime();
            int idx = (int)Math.Min((utc - start).Ticks / bucketTicks, bucketCount - 1);

            LogHistogramBucket b = buckets[idx];
            b.TotalCount++;
            if (e.Severity.IsErrorOrFatal())
            {
                b.ErrorCount++;
            }
            else if (e.Severity == LogSeverity.Warn)
            {
                b.WarnCount++;
            }
            else
            {
                b.InfoCount++;
            }
        }

        return buckets;
    }

    private static IReadOnlyList<LogHistogramBucket> BuildIndexFallbackHistogram(IReadOnlyList<LogEntry> entries, int bucketCount)
    {
        var buckets = new LogHistogramBucket[bucketCount];

        for (int i = 0; i < bucketCount; i++)
        {
            int start = (int)((long)i * entries.Count / bucketCount);
            int end = (int)((long)(i + 1) * entries.Count / bucketCount);
            var bucket = new LogHistogramBucket
            {
                Index = i,
                StartIndex = start,
                TotalCount = end - start,
                Label = $"Row {start + 1}",
                IsFinalBucket = i == bucketCount - 1
            };
            for (int row = start; row < end; row++)
            {
                if (entries[row].Severity.IsErrorOrFatal()) bucket.ErrorCount++;
                else if (entries[row].Severity == LogSeverity.Warn) bucket.WarnCount++;
                else bucket.InfoCount++;
            }
            buckets[i] = bucket;
        }

        return buckets;
    }

    private static bool MatchesQuery(LogEntry entry, string query, Regex? regex, StringComparison comparison)
    {
        if (regex is not null)
        {
            if (regex.IsMatch(entry.Message)) return true;
            if (regex.IsMatch(entry.Service)) return true;
            if (!string.IsNullOrEmpty(entry.CorrelationId) && regex.IsMatch(entry.CorrelationId)) return true;
            if (!string.IsNullOrEmpty(entry.ExceptionText) && regex.IsMatch(entry.ExceptionText)) return true;
            if (regex.IsMatch(entry.RawLine)) return true;
            foreach (KeyValuePair<string, string> kvp in entry.StructuredFields)
            {
                if (regex.IsMatch(kvp.Key) || regex.IsMatch(kvp.Value)) return true;
            }
            return false;
        }

        if (entry.Message.Contains(query, comparison)) return true;
        if (entry.Service.Contains(query, comparison)) return true;
        if (!string.IsNullOrEmpty(entry.CorrelationId) && entry.CorrelationId.Contains(query, comparison)) return true;
        if (!string.IsNullOrEmpty(entry.ExceptionText) && entry.ExceptionText.Contains(query, comparison)) return true;
        if (entry.RawLine.Contains(query, comparison)) return true;
        foreach (KeyValuePair<string, string> kvp in entry.StructuredFields)
        {
            if (kvp.Key.Contains(query, comparison) || kvp.Value.Contains(query, comparison)) return true;
        }
        return false;
    }

    // ==================== EXPORTERS ====================

    public static string ExportJsonl(IEnumerable<LogEntry> entries)
    {
        var sb = new StringBuilder();
        foreach (LogEntry entry in entries)
        {
            sb.AppendLine(entry.ToJsonString(indented: false));
        }
        return sb.ToString();
    }

    public static string ExportCsv(IEnumerable<LogEntry> entries)
    {
        var sb = new StringBuilder();
        sb.AppendLine("LineNumber,TimestampUtc,Severity,Service,CorrelationId,LatencyMs,Message,Exception");

        foreach (LogEntry e in entries)
        {
            sb.Append(e.LineNumber.ToString(CultureInfo.InvariantCulture)).Append(',');
            sb.Append(CsvEscape(e.Timestamp?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) ?? string.Empty)).Append(',');
            sb.Append(CsvEscape(e.Severity.DisplayName())).Append(',');
            sb.Append(CsvEscape(e.Service)).Append(',');
            sb.Append(CsvEscape(e.CorrelationId ?? string.Empty)).Append(',');
            sb.Append(e.LatencyMs.HasValue ? e.LatencyMs.Value.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty).Append(',');
            sb.Append(CsvEscape(e.Message)).Append(',');
            sb.AppendLine(CsvEscape(e.ExceptionText ?? string.Empty));
        }

        return sb.ToString();
    }

    public static string ExportMarkdown(
        IEnumerable<LogEntry> entries,
        string? title = null,
        LogSummaryStats? stats = null)
    {
        List<LogEntry> list = entries as List<LogEntry> ?? entries.ToList();
        LogSummaryStats resolvedStats = stats ?? new LogQueryEngine().ComputeStats(list);

        var sb = new StringBuilder();
        sb.Append("# ").AppendLine(string.IsNullOrWhiteSpace(title) ? "Log Inspector Report" : title);
        sb.AppendLine();
        sb.Append("- **Entries:** ").Append(resolvedStats.TotalCount)
          .Append(" | **Fatal:** ").Append(resolvedStats.FatalCount)
          .Append(" | **Error:** ").Append(resolvedStats.ErrorCount)
          .Append(" | **Warn:** ").Append(resolvedStats.WarnCount)
          .Append(" | **Error Rate:** ").Append(resolvedStats.ErrorRatePercent.ToString("0.##", CultureInfo.InvariantCulture)).Append('%');
        if (resolvedStats.P95LatencyMs.HasValue)
        {
            sb.Append(" | **P95 Latency:** ").Append(resolvedStats.P95LatencyMs.Value.ToString("0.#", CultureInfo.InvariantCulture)).Append(" ms");
        }
        sb.AppendLine();
        sb.AppendLine();
        sb.AppendLine("| # | Timestamp | Level | Service | Correlation ID | Latency | Message |");
        sb.AppendLine("|---:|---|---|---|---|---:|---|");

        foreach (LogEntry e in list)
        {
            string ts = e.Timestamp?.ToUniversalTime().ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) ?? "-";
            string corr = string.IsNullOrWhiteSpace(e.CorrelationId) ? "-" : $"`{MdEscape(e.CorrelationId)}`";
            string lat = e.LatencyMs.HasValue ? $"{e.LatencyMs.Value:0.#}ms" : "-";
            string msg = MdEscape(e.Message);
            if (!string.IsNullOrWhiteSpace(e.ExceptionText))
            {
                string firstExLine = e.ExceptionText.Split('\n')[0].Trim();
                msg += $" *(Ex: {MdEscape(firstExLine)})*";
            }

            sb.Append("| ").Append(e.LineNumber)
              .Append(" | ").Append(ts)
              .Append(" | **").Append(e.Severity.ShortLabel()).Append("**")
              .Append(" | `").Append(MdEscape(e.Service)).Append('`')
              .Append(" | ").Append(corr)
              .Append(" | ").Append(lat)
              .Append(" | ").Append(msg)
              .AppendLine(" |");
        }

        return sb.ToString();
    }

    private static string CsvEscape(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        bool needsQuotes = value.IndexOfAny([',', '"', '\r', '\n']) >= 0;
        if (!needsQuotes)
        {
            return value;
        }

        return "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    private static string MdEscape(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        return value
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("|", "\\|", StringComparison.Ordinal)
            .Replace("\r\n", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal)
            .Replace("\r", " ", StringComparison.Ordinal);
    }
}
