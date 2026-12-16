using System;
using System.Collections.Generic;
using System.Text;

namespace Toolbox.Extension.RealtimeApi.Core;

public sealed record SseEventRecord(
    long Sequence,
    DateTimeOffset Timestamp,
    string EventType,
    string Id,
    string Data,
    int? RetryMs,
    int RawBytes,
    bool IsJson);

/// <summary>
/// Stateful Server-Sent Events (SSE) parser compliant with the WHATWG EventSource specification.
/// Supports <c>id:</c>, <c>event:</c>, multi-line <c>data:</c>, <c>retry:</c>, and <c>:comment</c> keepalives.
/// </summary>
public sealed class SseParser
{
    private readonly List<string> _dataLines = new();
    private string _currentEventType = "message";
    private string _lastEventId = string.Empty;
    private int? _retryMs;
    private long _sequence;
    private int _rawByteAccum;

    public string LastEventId => _lastEventId;

    /// <summary>
    /// Feeds a single line (without trailing CR/LF) into the parser.
    /// Returns an <see cref="SseEventRecord"/> when a blank line dispatches an event,
    /// or <c>null</c> if the line was buffered or was a comment.
    /// </summary>
    public SseEventRecord? FeedLine(string line, out string? commentText)
    {
        commentText = null;
        if (line is null)
        {
            return null;
        }

        // Strip optional UTF-8 BOM on the very first line if present.
        if (line.Length > 0 && line[0] == '\uFEFF')
        {
            line = line[1..];
        }

        if (line.Length == 0)
        {
            return DispatchIfPending();
        }

        _rawByteAccum += Encoding.UTF8.GetByteCount(line) + 1;

        // Comment / keepalive line starting with ':'
        if (line[0] == ':')
        {
            commentText = line.Length > 1 ? line[1..].TrimStart() : string.Empty;
            return null;
        }

        int colonIdx = line.IndexOf(':');
        string field;
        string value;

        if (colonIdx < 0)
        {
            field = line;
            value = string.Empty;
        }
        else
        {
            field = line[..colonIdx];
            int valueStart = colonIdx + 1;
            if (valueStart < line.Length && line[valueStart] == ' ')
            {
                valueStart++;
            }

            value = line[valueStart..];
        }

        switch (field)
        {
            case "event":
                _currentEventType = string.IsNullOrEmpty(value) ? "message" : value;
                break;

            case "data":
                _dataLines.Add(value);
                break;

            case "id":
                if (!value.Contains('\0', StringComparison.Ordinal))
                {
                    _lastEventId = value;
                }

                break;

            case "retry":
                if (int.TryParse(value, out int retry) && retry >= 0)
                {
                    _retryMs = retry;
                }

                break;
        }

        return null;
    }

    /// <summary>
    /// Flushes any buffered event data when a stream ends without a final trailing blank line.
    /// </summary>
    public SseEventRecord? FlushPending() => DispatchIfPending();

    private SseEventRecord? DispatchIfPending()
    {
        if (_dataLines.Count == 0)
        {
            _currentEventType = "message";
            _rawByteAccum = 0;
            return null;
        }

        string data = string.Join("\n", _dataLines);
        string eventType = string.IsNullOrWhiteSpace(_currentEventType) ? "message" : _currentEventType;
        int bytes = _rawByteAccum > 0 ? _rawByteAccum : Encoding.UTF8.GetByteCount(data);

        _dataLines.Clear();
        _currentEventType = "message";
        _rawByteAccum = 0;

        long seq = ++_sequence;
        bool isJson = WebSocketSessionService.LooksLikeJson(data);
        return new SseEventRecord(
            seq,
            DateTimeOffset.Now,
            eventType,
            _lastEventId,
            data,
            _retryMs,
            bytes,
            isJson);
    }
}
