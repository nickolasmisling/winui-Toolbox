using Toolbox.Extension.LogInspector.Core;
using Xunit;

namespace Toolbox.Tests;

public sealed class LogInspectorCoreTests : IDisposable
{
    private readonly string _tempDir;
    private readonly LogParserService _parser = new();
    private readonly LogQueryEngine _engine = new();

    [Fact]
    public void UntimedLog_DrilldownUsesFilteredRowsAndSurvivesCloning()
    {
        var entries = Enumerable.Range(1, 26).Select(i => new LogEntry
        {
            LineNumber = i, Message = i % 2 == 0 ? "keep" : "omit",
            Severity = i % 4 == 0 ? LogSeverity.Warn : LogSeverity.Error
        }).ToList();
        var filter = new LogFilterOptions { Query = "keep" };
        var all = _engine.Execute(entries, filter, 6);
        Assert.Equal(13, all.Entries.Count);
        var seen = new List<LogEntry>();
        foreach (var bucket in all.Histogram)
        {
            filter.SelectBucket(bucket);
            var slice = _engine.Execute(entries, filter.Clone(), 6);
            Assert.Equal(seen.Count, bucket.StartIndex);
            Assert.Equal(bucket.TotalCount, slice.Entries.Count);
            Assert.Equal(bucket.WarnCount, slice.Stats.WarnCount);
            Assert.Equal(bucket.ErrorCount, slice.Stats.ErrorCount);
            Assert.Equal(13, slice.Histogram.Sum(b => b.TotalCount));
            seen.AddRange(slice.Entries);
        }
        Assert.Equal(all.Entries, seen);
        filter.SelectBucket(null);
        Assert.Equal(all.Entries, _engine.Execute(entries, filter, 6).Entries);
        filter.SelectBucket(all.Histogram[0]);
        filter.Reset();
        Assert.False(filter.HasActiveFilters);
        Assert.Equal(entries, _engine.Execute(entries, filter, 6).Entries);
    }

    [Fact]
    public void Timeline_EachBucketReturnsExactlyTheRowsItCounts()
    {
        var start = DateTimeOffset.UnixEpoch;
        // Six buckets with a fractional tick width and rows exactly on the rounded edges.
        var entries = new[] { 0L, 1666667, 3333334, 5000001, 6666668, 8333335, 10000002, 10000003 }
            .Select(t => new LogEntry { Timestamp = start.AddTicks(t) }).ToList();
        var histogram = _engine.BuildHistogram(entries, 6);
        var seen = new List<LogEntry>();
        foreach (var bucket in histogram)
        {
            var result = _engine.Execute(entries, new LogFilterOptions
            {
                BucketStartUtc = bucket.StartUtc, BucketEndUtc = bucket.EndUtc,
                BucketInclusiveEnd = bucket.IsFinalBucket
            }, 6);
            Assert.Equal(bucket.TotalCount, result.Entries.Count);
            seen.AddRange(result.Entries);
        }
        Assert.Equal(entries, seen);
    }

    [Fact]
    public void Timeline_CanPadSingleEventsAtBothDateLimits()
    {
        foreach (var date in new[] { DateTimeOffset.MinValue, DateTimeOffset.MaxValue })
        {
            var result = _engine.Execute([new LogEntry { Timestamp = date }], new());
            Assert.Equal(1, result.Histogram.Sum(b => b.TotalCount));
        }
    }

    [Fact]
    public void QuerySession_RefreshesStatsAfterAppendPinAndReplacement()
    {
        var session = new LogQuerySession();
        var first = new LogEntry { LineNumber = 7, Message = "one", LatencyMs = 12 };
        session.Replace([first]);
        var snapshot = session.Execute(new());
        snapshot.Stats.SeverityCounts.Clear();
        Assert.Equal(1, snapshot.OverallStats.SeverityCounts[LogSeverity.Info]);
        snapshot.OverallStats.SeverityCounts.Clear();
        var missing = session.Execute(new() { Query = "absent" });
        Assert.Empty(missing.Entries);
        Assert.Equal(1, missing.OverallStats.SeverityCounts[LogSeverity.Info]);
        Assert.Equal(8, session.NextLineNumber);

        session.Append([new LogEntry { LineNumber = 8, Message = "two", LatencyMs = 99 }]);
        Assert.Single(snapshot.Entries);
        var filtered = session.Execute(new() { Query = "one" });
        Assert.Equal(12d, filtered.Stats.P95LatencyMs);
        Assert.Equal(99d, filtered.OverallStats.P95LatencyMs);
        session.TogglePin(first);
        var pinned = session.Execute(new() { PinnedOnly = true });
        Assert.Same(first, Assert.Single(pinned.Entries));
        Assert.Equal(1, pinned.OverallStats.PinnedCount);
        session.Replace([new LogEntry { Message = "new" }, new LogEntry { Message = "other" }]);
        var replaced = session.Execute(new());
        Assert.Equal(0, replaced.OverallStats.PinnedCount);
        Assert.Null(replaced.OverallStats.P95LatencyMs);
    }

    public LogInspectorCoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"WinUIToolbox_LogTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Ignore cleanup locks.
        }
    }

    [Fact]
    public void LogParserService_ParsesJsonlPlainTextAccessLogsAndFoldsStackTraces()
    {
        const string mixed = """
            {"timestamp":"2026-11-28T14:20:00Z","level":"ERROR","service":"billing-worker","message":"Charge failed","correlationId":"corr-42","latencyMs":412.5,"customerId":"c_99"}
            2026-11-28 14:20:02.123 [WARN] [auth-service] Token near expiry correlationId=corr-42 latencyMs=18
            2026-11-28 14:20:05.000 [ERROR] [db-pool] Deadlock detected
            System.InvalidOperationException: Pool exhausted
               at DbPool.Acquire() in DbPool.cs:line 42
               at OrderHandler.Run() in OrderHandler.cs:line 18
            127.0.0.1 - - [28/Nov/2026:14:20:09 +0000] "GET /api/orders HTTP/1.1" 500 512
            """;

        var entries = _parser.ParseText(mixed);
        Assert.Equal(4, entries.Count);

        // JSONL entry
        Assert.True(entries[0].IsJson);
        Assert.Equal(LogSeverity.Error, entries[0].Severity);
        Assert.Equal("billing-worker", entries[0].Service);
        Assert.Equal("corr-42", entries[0].CorrelationId);
        Assert.Equal(412.5, entries[0].LatencyMs);
        Assert.Equal("c_99", entries[0].StructuredFields["customerId"]);

        // Plain-text logfmt inline fields
        Assert.Equal(LogSeverity.Warn, entries[1].Severity);
        Assert.Equal("auth-service", entries[1].Service);
        Assert.Equal("corr-42", entries[1].CorrelationId);

        // Multi-line stack trace folded into parent entry
        Assert.Equal(LogSeverity.Error, entries[2].Severity);
        Assert.Contains("Pool exhausted", entries[2].ExceptionText);
        Assert.Contains("DbPool.Acquire", entries[2].ExceptionText);

        // Apache access log 500 -> Error
        Assert.Equal(LogSeverity.Error, entries[3].Severity);
    }

    [Fact]
    public void LogSampleGenerator_AndLogQueryEngine_FilterHistogramStatsCorrelationAndExports()
    {
        var sampleText = LogSampleGenerator.GenerateMicroservicesLog(new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero));
        var entries = _parser.ParseText(sampleText);
        Assert.Equal(120, entries.Count);

        // Unfiltered query produces stats & 24-bin histogram
        var allResult = _engine.Execute(entries, new LogFilterOptions(), histogramBucketCount: 24);
        Assert.Null(allResult.FilterError);
        Assert.Equal(120, allResult.Stats.TotalCount);
        Assert.True(allResult.Stats.TotalErrors > 0);
        Assert.True(allResult.Stats.ErrorRatePercent > 0);
        Assert.True(allResult.Stats.P95LatencyMs > 0);
        Assert.Equal(24, allResult.Histogram.Count);
        Assert.Equal(120, allResult.Histogram.Sum(b => b.TotalCount));

        // Correlation ID trace across services
        var corrId = entries.First(e => !string.IsNullOrWhiteSpace(e.CorrelationId)).CorrelationId!;
        var traceResult = _engine.Execute(entries, new LogFilterOptions { CorrelationIdFilter = corrId });
        Assert.NotEmpty(traceResult.Entries);
        Assert.All(traceResult.Entries, e => Assert.Equal(corrId, e.CorrelationId));

        // Invalid regex returns clean FilterError without throwing
        var badRegex = _engine.Execute(entries, new LogFilterOptions { Query = "[unclosed", UseRegex = true });
        Assert.NotNull(badRegex.FilterError);

        // Exports: JSONL, CSV, Markdown
        var subset = traceResult.Entries.Take(3).ToList();
        var jsonl = LogQueryEngine.ExportJsonl(subset);
        Assert.Equal(subset.Count, jsonl.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
        var csv = LogQueryEngine.ExportCsv(subset);
        Assert.Contains("Severity", csv, StringComparison.OrdinalIgnoreCase);
        var md = LogQueryEngine.ExportMarkdown(subset);
        Assert.Contains("|", md);
    }

    [Fact]
    public void LiveFileTailer_ReadsInitialAppendsAndHandlesTruncation_AndWindowsEventXmlParses()
    {
        var logFile = Path.Combine(_tempDir, "live.jsonl");
        File.WriteAllText(logFile, "{\"timestamp\":\"2026-11-29T10:00:00Z\",\"level\":\"INFO\",\"service\":\"app\",\"message\":\"boot\"}\n");

        using (var tailer = new LiveFileTailer(logFile, _parser))
        {
            var initial = tailer.ReadInitial();
            Assert.Single(initial);
            Assert.Equal("boot", initial[0].Message);

            // Append while tailing
            File.AppendAllText(logFile, "{\"timestamp\":\"2026-11-29T10:00:05Z\",\"level\":\"ERROR\",\"service\":\"app\",\"message\":\"boom\"}\n");
            var appended = tailer.PollNow();
            Assert.Single(appended);
            Assert.Equal("boom", appended[0].Message);
            Assert.Equal(LogSeverity.Error, appended[0].Severity);

            // Simulate log rotation / truncation
            File.WriteAllText(logFile, "{\"timestamp\":\"2026-11-29T10:01:00Z\",\"level\":\"WARN\",\"service\":\"app\",\"message\":\"rotated\"}\n");
            var rotated = tailer.PollNow();
            Assert.Single(rotated);
            Assert.Equal("rotated", rotated[0].Message);
        }

        // Windows Event XML parsing works deterministically without OS privileges
        const string eventXml = """
            <Event xmlns="http://schemas.microsoft.com/win/2004/08/events/event">
              <System>
                <Provider Name="WinUIToolboxTest" />
                <EventID>1001</EventID>
                <Level>2</Level>
                <TimeCreated SystemTime="2026-11-29T10:15:00.000Z" />
              </System>
              <EventData>
                <Data>Sample failure detail</Data>
              </EventData>
            </Event>
            """;
        var parsedEvt = WindowsEventLogReader.ParseEventXml(eventXml, lineNumber: 1);
        Assert.NotNull(parsedEvt);
        Assert.Equal(LogSeverity.Error, parsedEvt!.Severity);
        Assert.Equal("WinUIToolboxTest", parsedEvt.Service);
    }
}
