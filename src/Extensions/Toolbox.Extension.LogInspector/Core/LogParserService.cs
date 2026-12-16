using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Toolbox.Extension.LogInspector.Core;

/// <summary>
/// Pure-C# structured and plain-text log parser supporting:
/// - JSONL / NDJSON / Serilog CLEF / Pino / Bunyan structured JSON lines
/// - Standard bracketed and ISO timestamp plain-text logs (Serilog, NLog, log4j, Logback, .NET, Python)
/// - Apache / IIS / NCSA Combined &amp; Common HTTP access logs
/// - Key=value / logfmt lines
/// - Multi-line .NET, Java, JavaScript, and Python stack trace continuations
/// </summary>
public sealed class LogParserService
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

    private static readonly HashSet<string> TimestampKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "timestamp", "@t", "time", "ts", "@timestamp", "datetime", "date", "eventTime", "timeUtc"
    };

    private static readonly HashSet<string> LevelKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "level", "@l", "severity", "lvl", "loglevel", "log_level", "severityText"
    };

    private static readonly HashSet<string> ServiceKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "service", "source", "logger", "app", "sourceContext", "component", "serviceName", "service_name", "category", "provider"
    };

    private static readonly HashSet<string> MessageKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "message", "@m", "msg", "@mt", "text", "summary", "event", "body"
    };

    private static readonly HashSet<string> CorrelationKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "correlationId", "correlation_id", "traceId", "trace_id", "requestId", "request_id", "x-correlation-id", "corrId", "corr", "activityId"
    };

    private static readonly HashSet<string> LatencyKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "latencyMs", "latency_ms", "durationMs", "duration_ms", "elapsedMs", "elapsed_ms", "responseTimeMs", "response_time_ms", "elapsed", "latency", "duration"
    };

    private static readonly HashSet<string> ExceptionKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "exception", "@x", "err", "stackTrace", "stack_trace", "errorStack", "traceback"
    };

    // Standard timestamp + bracketed level + optional bracketed source:
    // e.g. 2026-11-28 14:22:10.123 [ERROR] [OrderService] Failed...
    // or   2026-11-28T14:22:10.123Z [WRN] billing-worker: Retry...
    private static readonly Regex BracketedLogRegex = new(
        @"^(?<ts>\d{4}-\d{2}-\d{2}[T ]\d{2}:\d{2}:\d{2}(?:[.,]\d{1,7})?(?:Z|[+-]\d{2}:?\d{2})?)\s+\[(?<lvl>[A-Za-z]+)\]\s*(?:\[(?<svc>[^\]]+)\]\s*)?(?:[-:|]\s*)?(?<msg>.*)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    // Timestamp + unbracketed level + optional service + message:
    // e.g. 2026-11-28 14:22:10.123 ERROR OrderService - Failed...
    // or   2026-11-28T14:22:10Z WARN [cache-node] Evicted 40 keys
    private static readonly Regex StandardPlainLogRegex = new(
        @"^(?<ts>\d{4}-\d{2}-\d{2}[T ]\d{2}:\d{2}:\d{2}(?:[.,]\d{1,7})?(?:Z|[+-]\d{2}:?\d{2})?)\s+(?<lvl>TRACE|TRC|VERBOSE|VRB|DEBUG|DBG|INFO|INF|INFORMATION|WARN|WRN|WARNING|ERROR|ERR|FATAL|FTL|CRITICAL|CRIT)\b[:\s-]*(?:\[(?<bsvc>[^\]]+)\]\s*)?(?<rest>.*)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        RegexTimeout);

    // Apache / Nginx / NCSA Combined & Common Access Log:
    // 10.0.4.12 - - [28/Nov/2026:14:22:10 +0000] "POST /api/v2/orders HTTP/1.1" 502 1482 "-" "curl/8.4.0" 384ms
    private static readonly Regex AccessLogRegex = new(
        @"^(?<ip>\S+)\s+(?<ident>\S+)\s+(?<user>\S+)\s+\[(?<ts>[^\]]+)\]\s+""(?<method>[A-Z]+)\s+(?<path>\S+)(?:\s+(?<proto>[^""]+))?""\s+(?<status>\d{3})\s+(?<bytes>\d+|-)(?:\s+""(?<ref>[^""]*)""\s+""(?<ua>[^""]*)"")?(?<tail>.*)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    // IIS W3C-style space-delimited log:
    // 2026-11-28 14:22:10 10.0.1.5 GET /api/health - 443 - 10.0.1.99 curl/8.0 200 0 0 18
    private static readonly Regex IisW3cRegex = new(
        @"^(?<ts>\d{4}-\d{2}-\d{2}\s+\d{2}:\d{2}:\d{2})\s+(?<sip>\d{1,3}(?:\.\d{1,3}){3})\s+(?<method>GET|POST|PUT|DELETE|PATCH|HEAD|OPTIONS)\s+(?<path>\S+)\s+(?<query>\S+)\s+(?<port>\d+)\s+(?<user>\S+)\s+(?<cip>\S+)\s+(?<ua>\S+)\s+(?<status>\d{3})\s+(?<substatus>\d+)\s+(?<win32>\d+)\s+(?<timetaken>\d+)(?<tail>.*)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    // Generic level-only line without timestamp: [ERROR] [OrderService] ...
    private static readonly Regex LevelOnlyRegex = new(
        @"^\[?(?<lvl>TRACE|TRC|DEBUG|DBG|INFO|INF|WARN|WRN|WARNING|ERROR|ERR|FATAL|FTL|CRITICAL)\]?\s*(?:\[(?<svc>[^\]]+)\]\s*)?[:|-]?\s*(?<msg>.+)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        RegexTimeout);

    // Inline key=value tokens: correlationId=corr-123, latencyMs=42.5, service="api-gateway"
    private static readonly Regex KeyValueRegex = new(
        @"(?<!\S)(?<k>[A-Za-z_][A-Za-z0-9_.-]{0,36})=(?:""(?<qv>[^""]*)""|(?<v>[^\s,;\]\)]+))",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    // Inline latency suffix e.g. (245ms) or 245.5ms
    private static readonly Regex InlineLatencyRegex = new(
        @"(?:\(|(?:latency|duration|elapsed|took)[:=\s]+)(?<ms>\d+(?:\.\d+)?)\s*(?<unit>ms|s)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        RegexTimeout);

    // Stack trace / exception continuation line detection
    private static readonly Regex StackContinuationRegex = new(
        @"^(?:(?:\s+at\s+)|(?:\t+)|(?:\s+in\s+.*:\s*line\s+\d+)|(?:---\s*End of .*stack trace)|(?:--->\s*)|(?:Caused by:)|(?:Traceback\s*\()|(?:\s+File\s+""[^""]+"",\s*line\s+\d+)|(?:\s+\.\.\.\s+\d+\s+more)|(?:[A-Za-z_][A-Za-z0-9_.]*(?:Exception|Error|Fault)\s*:))",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    // Timestamp prefix quick check (prevents treating a new timestamped line as a continuation)
    private static readonly Regex StartsWithTimestampRegex = new(
        @"^\d{4}-\d{2}-\d{2}[T ]\d{2}:\d{2}:\d{2}",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    private static readonly string[] NcsaTimestampFormats =
    [
        "dd/MMM/yyyy:HH:mm:ss zzz",
        "dd/MMM/yyyy:HH:mm:ss zz",
        "dd/MMM/yyyy:HH:mm:ss"
    ];

    public List<LogEntry> ParseText(string content, int startingLineNumber = 1)
    {
        if (string.IsNullOrEmpty(content))
        {
            return new List<LogEntry>();
        }

        string[] lines = content.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split('\n');

        return ParseLines(lines, startingLineNumber);
    }

    public List<LogEntry> ParseLines(IEnumerable<string> lines, int startingLineNumber = 1)
    {
        var entries = new List<LogEntry>();
        int lineNumber = startingLineNumber;

        foreach (string raw in lines)
        {
            int currentLine = lineNumber++;
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            string trimmedStart = raw.TrimStart();

            // Check if this is a multi-line stack trace continuation of the previous entry.
            if (entries.Count > 0 && IsStackContinuationLine(raw, trimmedStart))
            {
                LogEntry previous = entries[^1];
                previous.RawLine = string.IsNullOrEmpty(previous.RawLine)
                    ? raw
                    : previous.RawLine + "\n" + raw;
                previous.ExceptionText = string.IsNullOrEmpty(previous.ExceptionText)
                    ? raw.TrimEnd()
                    : previous.ExceptionText + "\n" + raw.TrimEnd();

                if (previous.Severity == LogSeverity.Info &&
                    (trimmedStart.Contains("Exception:", StringComparison.Ordinal) ||
                     trimmedStart.StartsWith("at ", StringComparison.Ordinal) ||
                     trimmedStart.StartsWith("Traceback", StringComparison.Ordinal)))
                {
                    previous.Severity = LogSeverity.Error;
                }
                continue;
            }

            LogEntry entry = ParseSingleLine(raw, currentLine);
            entries.Add(entry);
        }

        return entries;
    }

    public LogEntry ParseSingleLine(string rawLine, int lineNumber = 1)
    {
        string trimmed = rawLine.Trim();

        // 1. JSONL / NDJSON / Serilog CLEF
        if (trimmed.StartsWith('{') && trimmed.EndsWith('}'))
        {
            if (TryParseJsonLine(trimmed, rawLine, lineNumber, out LogEntry? jsonEntry) && jsonEntry is not null)
            {
                return jsonEntry;
            }
        }

        // 2. Apache / Nginx / NCSA access logs
        if (TryParseAccessLog(trimmed, rawLine, lineNumber, out LogEntry? accessEntry) && accessEntry is not null)
        {
            return accessEntry;
        }

        // 3. IIS W3C access logs
        if (TryParseIisW3c(trimmed, rawLine, lineNumber, out LogEntry? iisEntry) && iisEntry is not null)
        {
            return iisEntry;
        }

        // 4. Standard bracketed timestamp logs: 2026-11-28 14:22:10.123 [ERROR] [OrderService] ...
        if (TryParseBracketedLog(trimmed, rawLine, lineNumber, out LogEntry? bracketedEntry) && bracketedEntry is not null)
        {
            return bracketedEntry;
        }

        // 5. Standard plain timestamp + level logs: 2026-11-28T14:22:10Z ERROR OrderService - ...
        if (TryParseStandardPlainLog(trimmed, rawLine, lineNumber, out LogEntry? standardEntry) && standardEntry is not null)
        {
            return standardEntry;
        }

        // 6. Logfmt / key=value structured plain lines (at least 2 key=value pairs)
        if (TryParseLogfmtLine(trimmed, rawLine, lineNumber, out LogEntry? logfmtEntry) && logfmtEntry is not null)
        {
            return logfmtEntry;
        }

        // 7. Level-prefixed line without timestamp
        if (TryParseLevelOnly(trimmed, rawLine, lineNumber, out LogEntry? levelEntry) && levelEntry is not null)
        {
            return levelEntry;
        }

        // 8. Raw fallback entry
        var fallback = new LogEntry
        {
            LineNumber = lineNumber,
            Severity = InferSeverityFromText(trimmed),
            Service = "plain-text",
            Message = trimmed,
            RawLine = rawLine,
            IsJson = false
        };
        EnrichFromInlineTokens(fallback, trimmed);
        return fallback;
    }

    private static bool IsStackContinuationLine(string rawLine, string trimmedStart)
    {
        if (trimmedStart.StartsWith('{'))
        {
            return false;
        }

        if (StartsWithTimestampRegex.IsMatch(trimmedStart))
        {
            return false;
        }

        // Leading indentation (2+ spaces or tab) strongly indicates continuation
        if (rawLine.StartsWith('\t') || rawLine.StartsWith("  ", StringComparison.Ordinal))
        {
            return true;
        }

        return StackContinuationRegex.IsMatch(rawLine);
    }

    private static bool TryParseJsonLine(string trimmed, string rawLine, int lineNumber, out LogEntry? entry)
    {
        entry = null;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(trimmed);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            var result = new LogEntry
            {
                LineNumber = lineNumber,
                Severity = LogSeverity.Info,
                Service = "app",
                RawLine = rawLine,
                IsJson = true
            };

            string? templateMessage = null;
            bool levelFound = false;

            foreach (JsonProperty prop in doc.RootElement.EnumerateObject())
            {
                string key = prop.Name;
                JsonElement val = prop.Value;

                if (TimestampKeys.Contains(key) && !result.Timestamp.HasValue)
                {
                    if (TryParseJsonTimestamp(val, out DateTimeOffset ts))
                    {
                        result.Timestamp = ts;
                        continue;
                    }
                }

                if (LevelKeys.Contains(key) && !levelFound)
                {
                    if (TryParseJsonSeverity(val, out LogSeverity sev))
                    {
                        result.Severity = sev;
                        levelFound = true;
                        continue;
                    }
                }

                if (ServiceKeys.Contains(key) && string.Equals(result.Service, "app", StringComparison.Ordinal))
                {
                    string? svc = ElementToScalarString(val);
                    if (!string.IsNullOrWhiteSpace(svc))
                    {
                        result.Service = ShortenLoggerName(svc);
                        continue;
                    }
                }

                if (MessageKeys.Contains(key))
                {
                    string? msg = ElementToScalarString(val);
                    if (string.Equals(key, "@mt", StringComparison.OrdinalIgnoreCase))
                    {
                        templateMessage = msg;
                        continue;
                    }
                    if (!string.IsNullOrWhiteSpace(msg) && string.IsNullOrEmpty(result.Message))
                    {
                        result.Message = msg;
                        continue;
                    }
                }

                if (CorrelationKeys.Contains(key) && string.IsNullOrWhiteSpace(result.CorrelationId))
                {
                    string? corr = ElementToScalarString(val);
                    if (!string.IsNullOrWhiteSpace(corr))
                    {
                        result.CorrelationId = corr;
                        continue;
                    }
                }

                if (LatencyKeys.Contains(key) && !result.LatencyMs.HasValue)
                {
                    if (TryParseJsonLatency(val, out double ms))
                    {
                        result.LatencyMs = ms;
                        continue;
                    }
                }

                if (ExceptionKeys.Contains(key) && string.IsNullOrWhiteSpace(result.ExceptionText))
                {
                    string? exText = ExtractExceptionText(val);
                    if (!string.IsNullOrWhiteSpace(exText))
                    {
                        result.ExceptionText = exText;
                        if (!levelFound)
                        {
                            result.Severity = LogSeverity.Error;
                            levelFound = true;
                        }
                        continue;
                    }
                }

                // Store all remaining structured properties (flattened cleanly)
                FlattenJsonElement(key, val, result.StructuredFields, depth: 0);
            }

            if (string.IsNullOrEmpty(result.Message) && !string.IsNullOrEmpty(templateMessage))
            {
                result.Message = RenderSerilogTemplate(templateMessage, result.StructuredFields);
            }

            // Check nested correlation/latency/exception if stored in flattened fields
            if (string.IsNullOrWhiteSpace(result.CorrelationId))
            {
                foreach (KeyValuePair<string, string> kvp in result.StructuredFields)
                {
                    string leaf = kvp.Key.Contains('.') ? kvp.Key[(kvp.Key.LastIndexOf('.') + 1)..] : kvp.Key;
                    if (CorrelationKeys.Contains(leaf) && !string.IsNullOrWhiteSpace(kvp.Value))
                    {
                        result.CorrelationId = kvp.Value;
                        break;
                    }
                }
            }

            if (!result.LatencyMs.HasValue)
            {
                foreach (KeyValuePair<string, string> kvp in result.StructuredFields)
                {
                    string leaf = kvp.Key.Contains('.') ? kvp.Key[(kvp.Key.LastIndexOf('.') + 1)..] : kvp.Key;
                    if (LatencyKeys.Contains(leaf) && TryParseLatencyString(kvp.Value, out double ms))
                    {
                        result.LatencyMs = ms;
                        break;
                    }
                }
            }

            if (string.IsNullOrEmpty(result.Message))
            {
                if (!string.IsNullOrEmpty(result.ExceptionText))
                {
                    int firstNl = result.ExceptionText.IndexOf('\n');
                    result.Message = firstNl > 0 ? result.ExceptionText[..firstNl] : result.ExceptionText;
                }
                else
                {
                    result.Message = trimmed.Length > 140 ? trimmed[..140] + "…" : trimmed;
                }
            }

            entry = result;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryParseAccessLog(string trimmed, string rawLine, int lineNumber, out LogEntry? entry)
    {
        entry = null;
        Match m = AccessLogRegex.Match(trimmed);
        if (!m.Success)
        {
            return false;
        }

        string ip = m.Groups["ip"].Value;
        string user = m.Groups["user"].Value;
        string tsRaw = m.Groups["ts"].Value;
        string method = m.Groups["method"].Value;
        string path = m.Groups["path"].Value;
        string proto = m.Groups["proto"].Value;
        string statusStr = m.Groups["status"].Value;
        string bytesStr = m.Groups["bytes"].Value;
        string referer = m.Groups["ref"].Value;
        string ua = m.Groups["ua"].Value;
        string tail = m.Groups["tail"].Value;

        int statusCode = int.TryParse(statusStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out int sc) ? sc : 200;
        LogSeverity severity = statusCode >= 500
            ? LogSeverity.Error
            : statusCode >= 400
                ? LogSeverity.Warn
                : LogSeverity.Info;

        DateTimeOffset? timestamp = null;
        if (DateTimeOffset.TryParseExact(tsRaw, NcsaTimestampFormats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset parsedTs))
        {
            timestamp = parsedTs;
        }

        var result = new LogEntry
        {
            LineNumber = lineNumber,
            Timestamp = timestamp,
            Severity = severity,
            Service = "http-access",
            Message = $"{method} {path} -> {statusCode} ({bytesStr} B)",
            RawLine = rawLine,
            IsJson = false
        };

        result.StructuredFields["clientIp"] = ip;
        if (!string.IsNullOrEmpty(user) && user != "-") result.StructuredFields["user"] = user;
        result.StructuredFields["http.method"] = method;
        result.StructuredFields["http.path"] = path;
        if (!string.IsNullOrEmpty(proto)) result.StructuredFields["http.protocol"] = proto;
        result.StructuredFields["http.status"] = statusStr;
        if (bytesStr != "-") result.StructuredFields["http.bytes"] = bytesStr;
        if (!string.IsNullOrEmpty(referer) && referer != "-") result.StructuredFields["http.referer"] = referer;
        if (!string.IsNullOrEmpty(ua) && ua != "-") result.StructuredFields["http.userAgent"] = ua;

        if (!string.IsNullOrWhiteSpace(tail))
        {
            EnrichFromInlineTokens(result, tail);
            if (!result.LatencyMs.HasValue)
            {
                string trimmedTail = tail.Trim();
                if (TryParseLatencyString(trimmedTail, out double ms))
                {
                    result.LatencyMs = ms;
                }
            }
        }

        entry = result;
        return true;
    }

    private static bool TryParseIisW3c(string trimmed, string rawLine, int lineNumber, out LogEntry? entry)
    {
        entry = null;
        Match m = IisW3cRegex.Match(trimmed);
        if (!m.Success)
        {
            return false;
        }

        int statusCode = int.TryParse(m.Groups["status"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int sc) ? sc : 200;
        double.TryParse(m.Groups["timetaken"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double latencyMs);
        DateTimeOffset? ts = TryParseFlexibleTimestamp(m.Groups["ts"].Value);

        string method = m.Groups["method"].Value;
        string path = m.Groups["path"].Value;
        string query = m.Groups["query"].Value;
        string fullPath = query != "-" ? $"{path}?{query}" : path;

        var result = new LogEntry
        {
            LineNumber = lineNumber,
            Timestamp = ts,
            Severity = statusCode >= 500 ? LogSeverity.Error : statusCode >= 400 ? LogSeverity.Warn : LogSeverity.Info,
            Service = "iis-http",
            Message = $"{method} {fullPath} -> {statusCode}",
            LatencyMs = latencyMs,
            RawLine = rawLine,
            IsJson = false
        };

        result.StructuredFields["serverIp"] = m.Groups["sip"].Value;
        result.StructuredFields["clientIp"] = m.Groups["cip"].Value;
        result.StructuredFields["http.method"] = method;
        result.StructuredFields["http.path"] = fullPath;
        result.StructuredFields["http.status"] = m.Groups["status"].Value;
        result.StructuredFields["http.port"] = m.Groups["port"].Value;
        result.StructuredFields["http.userAgent"] = m.Groups["ua"].Value;

        string tail = m.Groups["tail"].Value;
        if (!string.IsNullOrWhiteSpace(tail))
        {
            EnrichFromInlineTokens(result, tail);
        }

        entry = result;
        return true;
    }

    private static bool TryParseBracketedLog(string trimmed, string rawLine, int lineNumber, out LogEntry? entry)
    {
        entry = null;
        Match m = BracketedLogRegex.Match(trimmed);
        if (!m.Success)
        {
            return false;
        }

        string tsStr = m.Groups["ts"].Value;
        string lvlStr = m.Groups["lvl"].Value;
        string svcStr = m.Groups["svc"].Value;
        string msgStr = m.Groups["msg"].Value.Trim();

        LogSeverity severity;
        string service;
        if (TryParseSeverityName(lvlStr, out LogSeverity parsedLvl))
        {
            severity = parsedLvl;
            service = string.IsNullOrWhiteSpace(svcStr) ? ExtractLeadingService(ref msgStr) : ShortenLoggerName(svcStr);
        }
        else if (!string.IsNullOrWhiteSpace(svcStr) && TryParseSeverityName(svcStr, out LogSeverity swappedLvl))
        {
            // Handles reversed order: 2026-11-28 14:22:10 [OrderService] [ERROR] ...
            severity = swappedLvl;
            service = ShortenLoggerName(lvlStr);
        }
        else
        {
            return false;
        }

        var result = new LogEntry
        {
            LineNumber = lineNumber,
            Timestamp = TryParseFlexibleTimestamp(tsStr),
            Severity = severity,
            Service = string.IsNullOrWhiteSpace(service) ? "app" : service,
            Message = msgStr,
            RawLine = rawLine,
            IsJson = false
        };

        EnrichFromInlineTokens(result, msgStr);
        entry = result;
        return true;
    }

    private static bool TryParseStandardPlainLog(string trimmed, string rawLine, int lineNumber, out LogEntry? entry)
    {
        entry = null;
        Match m = StandardPlainLogRegex.Match(trimmed);
        if (!m.Success)
        {
            return false;
        }

        if (!TryParseSeverityName(m.Groups["lvl"].Value, out LogSeverity severity))
        {
            return false;
        }

        string rest = m.Groups["rest"].Value.Trim();
        string service = m.Groups["bsvc"].Success && !string.IsNullOrWhiteSpace(m.Groups["bsvc"].Value)
            ? ShortenLoggerName(m.Groups["bsvc"].Value)
            : ExtractLeadingService(ref rest);

        var result = new LogEntry
        {
            LineNumber = lineNumber,
            Timestamp = TryParseFlexibleTimestamp(m.Groups["ts"].Value),
            Severity = severity,
            Service = string.IsNullOrWhiteSpace(service) ? "app" : service,
            Message = rest,
            RawLine = rawLine,
            IsJson = false
        };

        EnrichFromInlineTokens(result, rest);
        entry = result;
        return true;
    }

    private static bool TryParseLogfmtLine(string trimmed, string rawLine, int lineNumber, out LogEntry? entry)
    {
        entry = null;
        MatchCollection matches = KeyValueRegex.Matches(trimmed);
        if (matches.Count < 2)
        {
            return false;
        }

        // Verify the line starts with key=value
        if (matches[0].Index > 0)
        {
            return false;
        }

        var result = new LogEntry
        {
            LineNumber = lineNumber,
            Severity = LogSeverity.Info,
            Service = "app",
            RawLine = rawLine,
            IsJson = false
        };

        foreach (Match m in matches)
        {
            string k = m.Groups["k"].Value;
            string v = m.Groups["qv"].Success ? m.Groups["qv"].Value : m.Groups["v"].Value;

            if (TimestampKeys.Contains(k) && !result.Timestamp.HasValue)
            {
                result.Timestamp = TryParseFlexibleTimestamp(v);
            }
            else if (LevelKeys.Contains(k) && TryParseSeverityName(v, out LogSeverity sev))
            {
                result.Severity = sev;
            }
            else if (ServiceKeys.Contains(k))
            {
                result.Service = ShortenLoggerName(v);
            }
            else if (MessageKeys.Contains(k) && string.IsNullOrEmpty(result.Message))
            {
                result.Message = v;
            }
            else if (CorrelationKeys.Contains(k) && string.IsNullOrWhiteSpace(result.CorrelationId))
            {
                result.CorrelationId = v;
            }
            else if (LatencyKeys.Contains(k) && !result.LatencyMs.HasValue && TryParseLatencyString(v, out double ms))
            {
                result.LatencyMs = ms;
            }
            else if (ExceptionKeys.Contains(k) && string.IsNullOrWhiteSpace(result.ExceptionText))
            {
                result.ExceptionText = v;
            }
            else
            {
                result.StructuredFields[k] = v;
            }
        }

        if (string.IsNullOrEmpty(result.Message))
        {
            result.Message = trimmed;
        }

        entry = result;
        return true;
    }

    private static bool TryParseLevelOnly(string trimmed, string rawLine, int lineNumber, out LogEntry? entry)
    {
        entry = null;
        Match m = LevelOnlyRegex.Match(trimmed);
        if (!m.Success || !TryParseSeverityName(m.Groups["lvl"].Value, out LogSeverity sev))
        {
            return false;
        }

        string msg = m.Groups["msg"].Value.Trim();
        string svc = m.Groups["svc"].Success && !string.IsNullOrWhiteSpace(m.Groups["svc"].Value)
            ? ShortenLoggerName(m.Groups["svc"].Value)
            : ExtractLeadingService(ref msg);

        var result = new LogEntry
        {
            LineNumber = lineNumber,
            Severity = sev,
            Service = string.IsNullOrWhiteSpace(svc) ? "app" : svc,
            Message = msg,
            RawLine = rawLine,
            IsJson = false
        };

        EnrichFromInlineTokens(result, msg);
        entry = result;
        return true;
    }

    private static string ExtractLeadingService(ref string message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return string.Empty;
        }

        // Pattern: "OrderService - Failed to process" or "auth-service: Token expired"
        int dashIdx = message.IndexOf(" - ", StringComparison.Ordinal);
        if (dashIdx is > 1 and <= 48)
        {
            string candidate = message[..dashIdx].Trim();
            if (IsPlausibleServiceToken(candidate))
            {
                message = message[(dashIdx + 3)..].TrimStart();
                return ShortenLoggerName(candidate);
            }
        }

        int colonIdx = message.IndexOf(": ", StringComparison.Ordinal);
        if (colonIdx is > 1 and <= 48)
        {
            string candidate = message[..colonIdx].Trim();
            if (IsPlausibleServiceToken(candidate) && !candidate.Contains("Exception", StringComparison.Ordinal))
            {
                message = message[(colonIdx + 2)..].TrimStart();
                return ShortenLoggerName(candidate);
            }
        }

        return string.Empty;
    }

    private static bool IsPlausibleServiceToken(string token)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Contains(' '))
        {
            return false;
        }

        foreach (char c in token)
        {
            if (!(char.IsLetterOrDigit(c) || c is '-' or '_' or '.' or '/'))
            {
                return false;
            }
        }

        return char.IsLetter(token[0]);
    }

    private static void EnrichFromInlineTokens(LogEntry entry, string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        foreach (Match m in KeyValueRegex.Matches(text))
        {
            string k = m.Groups["k"].Value;
            string v = m.Groups["qv"].Success ? m.Groups["qv"].Value : m.Groups["v"].Value;

            if (CorrelationKeys.Contains(k) && string.IsNullOrWhiteSpace(entry.CorrelationId))
            {
                entry.CorrelationId = v;
            }
            else if (LatencyKeys.Contains(k) && !entry.LatencyMs.HasValue && TryParseLatencyString(v, out double ms))
            {
                entry.LatencyMs = ms;
            }
            else if (ServiceKeys.Contains(k) && (entry.Service is "app" or "plain-text" or ""))
            {
                entry.Service = ShortenLoggerName(v);
            }
            else if (!entry.StructuredFields.ContainsKey(k))
            {
                entry.StructuredFields[k] = v;
            }
        }

        if (!entry.LatencyMs.HasValue)
        {
            Match lm = InlineLatencyRegex.Match(text);
            if (lm.Success &&
                double.TryParse(lm.Groups["ms"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double val))
            {
                bool isSeconds = string.Equals(lm.Groups["unit"].Value, "s", StringComparison.OrdinalIgnoreCase);
                entry.LatencyMs = isSeconds ? val * 1000.0 : val;
            }
        }
    }

    private static string ShortenLoggerName(string raw)
    {
        string trimmed = raw.Trim();
        int firstDot = trimmed.IndexOf('.');
        int lastDot = trimmed.LastIndexOf('.');
        if ((firstDot >= 0 && lastDot > firstDot) || (lastDot > 0 && trimmed.Length > 28))
        {
            string last = trimmed[(lastDot + 1)..];
            if (!string.IsNullOrWhiteSpace(last))
            {
                return last;
            }
        }
        return trimmed;
    }

    private static string RenderSerilogTemplate(string template, Dictionary<string, string> fields)
    {
        string rendered = template;
        foreach (KeyValuePair<string, string> kvp in fields)
        {
            string token = "{" + kvp.Key + "}";
            if (rendered.Contains(token, StringComparison.Ordinal))
            {
                rendered = rendered.Replace(token, kvp.Value, StringComparison.Ordinal);
            }
        }
        return rendered;
    }

    private static bool TryParseJsonTimestamp(JsonElement val, out DateTimeOffset ts)
    {
        ts = default;
        if (val.ValueKind == JsonValueKind.String)
        {
            DateTimeOffset? parsed = TryParseFlexibleTimestamp(val.GetString());
            if (parsed.HasValue)
            {
                ts = parsed.Value;
                return true;
            }
        }
        else if (val.ValueKind == JsonValueKind.Number && val.TryGetInt64(out long epoch))
        {
            try
            {
                // Epoch ms (>= 10^11) vs epoch seconds
                ts = Math.Abs(epoch) >= 100_000_000_000L
                    ? DateTimeOffset.FromUnixTimeMilliseconds(epoch)
                    : DateTimeOffset.FromUnixTimeSeconds(epoch);
                return true;
            }
            catch
            {
                return false;
            }
        }

        return false;
    }

    public static DateTimeOffset? TryParseFlexibleTimestamp(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        // Normalize comma decimal separator used by log4j / Python logging: 2026-11-28 14:22:10,123
        string normalized = raw.Trim();
        int commaIdx = normalized.LastIndexOf(',');
        if (commaIdx > 15 && commaIdx < normalized.Length - 1)
        {
            normalized = normalized[..commaIdx] + "." + normalized[(commaIdx + 1)..];
        }

        if (DateTimeOffset.TryParse(
                normalized,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AllowWhiteSpaces,
                out DateTimeOffset dto))
        {
            return dto;
        }

        return null;
    }

    private static bool TryParseJsonSeverity(JsonElement val, out LogSeverity severity)
    {
        severity = LogSeverity.Info;
        if (val.ValueKind == JsonValueKind.String)
        {
            return TryParseSeverityName(val.GetString(), out severity);
        }

        if (val.ValueKind == JsonValueKind.Number && val.TryGetInt32(out int num))
        {
            // Pino / Bunyan numeric levels (10..60) or syslog/WinEvent levels (0..5)
            severity = num switch
            {
                <= 10 when num >= 10 => LogSeverity.Trace,
                20 => LogSeverity.Debug,
                30 => LogSeverity.Info,
                40 => LogSeverity.Warn,
                50 => LogSeverity.Error,
                >= 60 => LogSeverity.Fatal,
                0 => LogSeverity.Trace,
                1 => LogSeverity.Debug,
                2 => LogSeverity.Info,
                3 => LogSeverity.Warn,
                4 => LogSeverity.Error,
                5 => LogSeverity.Fatal,
                _ => LogSeverity.Info
            };
            return true;
        }

        return false;
    }

    public static bool TryParseSeverityName(string? text, out LogSeverity severity)
    {
        severity = LogSeverity.Info;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        switch (text.Trim().ToUpperInvariant())
        {
            case "TRACE":
            case "TRC":
            case "VERBOSE":
            case "VRB":
            case "FINEST":
            case "FINER":
                severity = LogSeverity.Trace;
                return true;

            case "DEBUG":
            case "DBG":
            case "FINE":
                severity = LogSeverity.Debug;
                return true;

            case "INFO":
            case "INF":
            case "INFORMATION":
            case "NOTICE":
                severity = LogSeverity.Info;
                return true;

            case "WARN":
            case "WRN":
            case "WARNING":
                severity = LogSeverity.Warn;
                return true;

            case "ERROR":
            case "ERR":
            case "SEVERE":
                severity = LogSeverity.Error;
                return true;

            case "FATAL":
            case "FTL":
            case "CRITICAL":
            case "CRIT":
            case "EMERG":
            case "EMERGENCY":
            case "ALERT":
            case "PANIC":
                severity = LogSeverity.Fatal;
                return true;

            default:
                return false;
        }
    }

    private static LogSeverity InferSeverityFromText(string text)
    {
        if (text.Contains("FATAL", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("CRITICAL", StringComparison.OrdinalIgnoreCase))
        {
            return LogSeverity.Fatal;
        }
        if (text.Contains("ERROR", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Exception", StringComparison.Ordinal))
        {
            return LogSeverity.Error;
        }
        if (text.Contains("WARN", StringComparison.OrdinalIgnoreCase))
        {
            return LogSeverity.Warn;
        }
        if (text.Contains("DEBUG", StringComparison.OrdinalIgnoreCase))
        {
            return LogSeverity.Debug;
        }
        return LogSeverity.Info;
    }

    private static bool TryParseJsonLatency(JsonElement val, out double ms)
    {
        ms = 0;
        if (val.ValueKind == JsonValueKind.Number && val.TryGetDouble(out double d) && !double.IsNaN(d) && !double.IsInfinity(d) && d >= 0)
        {
            ms = d;
            return true;
        }

        if (val.ValueKind == JsonValueKind.String)
        {
            return TryParseLatencyString(val.GetString(), out ms);
        }

        return false;
    }

    private static bool TryParseLatencyString(string? raw, out double ms)
    {
        ms = 0;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        string s = raw.Trim();
        double multiplier = 1.0;
        if (s.EndsWith("ms", StringComparison.OrdinalIgnoreCase))
        {
            s = s[..^2].Trim();
        }
        else if (s.EndsWith("s", StringComparison.OrdinalIgnoreCase) && !s.EndsWith("us", StringComparison.OrdinalIgnoreCase) && !s.EndsWith("ns", StringComparison.OrdinalIgnoreCase))
        {
            s = s[..^1].Trim();
            multiplier = 1000.0;
        }
        else if (s.EndsWith("us", StringComparison.OrdinalIgnoreCase))
        {
            s = s[..^2].Trim();
            multiplier = 0.001;
        }

        if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && !double.IsNaN(d) && !double.IsInfinity(d) && d >= 0)
        {
            ms = d * multiplier;
            return true;
        }

        return false;
    }

    private static string? ExtractExceptionText(JsonElement val)
    {
        if (val.ValueKind == JsonValueKind.String)
        {
            return val.GetString();
        }

        if (val.ValueKind == JsonValueKind.Object)
        {
            var sb = new StringBuilder();
            string? type = val.TryGetProperty("type", out JsonElement tEl) ? ElementToScalarString(tEl) : null;
            string? msg = val.TryGetProperty("message", out JsonElement mEl) ? ElementToScalarString(mEl) : null;
            string? stack = val.TryGetProperty("stack", out JsonElement sEl) ? ElementToScalarString(sEl)
                : val.TryGetProperty("stackTrace", out JsonElement stEl) ? ElementToScalarString(stEl) : null;

            if (!string.IsNullOrWhiteSpace(type) || !string.IsNullOrWhiteSpace(msg))
            {
                sb.Append(type ?? "Error");
                if (!string.IsNullOrWhiteSpace(msg))
                {
                    sb.Append(": ").Append(msg);
                }
            }
            if (!string.IsNullOrWhiteSpace(stack))
            {
                if (sb.Length > 0) sb.Append('\n');
                sb.Append(stack);
            }

            return sb.Length > 0 ? sb.ToString() : val.GetRawText();
        }

        return null;
    }

    private static string? ElementToScalarString(JsonElement val) => val.ValueKind switch
    {
        JsonValueKind.String => val.GetString(),
        JsonValueKind.Number => val.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        _ => val.GetRawText()
    };

    private static void FlattenJsonElement(string prefix, JsonElement val, Dictionary<string, string> target, int depth)
    {
        if (val.ValueKind == JsonValueKind.Null || val.ValueKind == JsonValueKind.Undefined)
        {
            return;
        }

        if (val.ValueKind == JsonValueKind.Object && depth < 3)
        {
            bool any = false;
            foreach (JsonProperty child in val.EnumerateObject())
            {
                any = true;
                FlattenJsonElement($"{prefix}.{child.Name}", child.Value, target, depth + 1);
            }
            if (!any)
            {
                target[prefix] = "{}";
            }
            return;
        }

        if (val.ValueKind == JsonValueKind.Array)
        {
            target[prefix] = val.GetRawText();
            return;
        }

        string? scalar = ElementToScalarString(val);
        if (scalar is not null)
        {
            target[prefix] = scalar;
        }
    }
}
