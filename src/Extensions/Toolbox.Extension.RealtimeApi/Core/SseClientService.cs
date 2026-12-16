using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;

namespace Toolbox.Extension.RealtimeApi.Core;

public sealed record SseStateSnapshot(
    bool IsStreaming,
    string EndpointUrl,
    long EventCount,
    long CommentCount,
    string StatusText);

/// <summary>
/// Pure .NET BCL Server-Sent Events (SSE) streaming client using <see cref="HttpClient"/>
/// with <see cref="HttpCompletionOption.ResponseHeadersRead"/> and <see cref="SseParser"/>.
/// </summary>
public sealed class SseClientService : IDisposable
{
    private readonly HttpClient _httpClient;
    private readonly object _sync = new();
    private CancellationTokenSource? _streamCts;
    private Task? _streamTask;
    private string _endpointUrl = string.Empty;
    private long _eventCount;
    private long _commentCount;
    private bool _disposed;

    public event Action<SseEventRecord>? EventReceived;
    public event Action<string>? CommentReceived;
    public event Action<SseStateSnapshot>? StateChanged;
    public event Action<string>? ErrorOccurred;

    public SseClientService()
    {
        _httpClient = new HttpClient
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
    }

    public bool IsStreaming
    {
        get
        {
            lock (_sync)
            {
                return _streamCts is not null && !_streamCts.IsCancellationRequested;
            }
        }
    }

    public SseStateSnapshot GetSnapshot(string? statusOverride = null)
    {
        bool streaming = IsStreaming;
        string status = statusOverride ?? (streaming ? "Streaming" : "Stopped");
        return new SseStateSnapshot(
            streaming,
            _endpointUrl,
            Interlocked.Read(ref _eventCount),
            Interlocked.Read(ref _commentCount),
            status);
    }

    public async Task StartAsync(
        string url,
        IReadOnlyDictionary<string, string>? headers = null,
        string? lastEventId = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (string.IsNullOrWhiteSpace(url))
        {
            throw new ArgumentException("SSE URL is required.", nameof(url));
        }

        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out Uri? uri) ||
            (!string.Equals(uri.Scheme, "http", StringComparison.OrdinalIgnoreCase) &&
             !string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException("SSE URL must use http:// or https:// scheme.", nameof(url));
        }

        await StopAsync().ConfigureAwait(false);

        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        lock (_sync)
        {
            _streamCts = cts;
            _endpointUrl = uri.ToString();
            Interlocked.Exchange(ref _eventCount, 0);
            Interlocked.Exchange(ref _commentCount, 0);
        }

        EmitState("Connecting...");

        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };

        if (!string.IsNullOrWhiteSpace(lastEventId))
        {
            request.Headers.TryAddWithoutValidation("Last-Event-ID", lastEventId.Trim());
        }

        if (headers is not null)
        {
            foreach (KeyValuePair<string, string> kvp in headers)
            {
                if (!string.IsNullOrWhiteSpace(kvp.Key))
                {
                    request.Headers.TryAddWithoutValidation(kvp.Key.Trim(), kvp.Value ?? string.Empty);
                }
            }
        }

        HttpResponseMessage response;
        try
        {
            response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
        }
        catch (Exception ex)
        {
            request.Dispose();
            CleanupCtsIfCurrent(cts);
            EmitState("Connection failed");
            ErrorOccurred?.Invoke(ex.Message);
            throw;
        }

        EmitState("Streaming");

        Task loopTask = Task.Run(() => ReadStreamLoopAsync(request, response, cts), CancellationToken.None);
        lock (_sync)
        {
            _streamTask = loopTask;
        }
    }

    public async Task StopAsync()
    {
        CancellationTokenSource? cts;
        Task? streamTask;

        lock (_sync)
        {
            cts = _streamCts;
            streamTask = _streamTask;
            _streamCts = null;
            _streamTask = null;
        }

        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
        }
        catch
        {
            // Ignore.
        }

        if (streamTask is not null)
        {
            try
            {
                await Task.WhenAny(streamTask, Task.Delay(500, CancellationToken.None)).ConfigureAwait(false);
            }
            catch
            {
                // Ignore.
            }
        }

        cts.Dispose();
        EmitState("Stopped");
    }

    private async Task ReadStreamLoopAsync(
        HttpRequestMessage request,
        HttpResponseMessage response,
        CancellationTokenSource cts)
    {
        var parser = new SseParser();
        try
        {
            await using Stream stream = await response.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
            using var reader = new StreamReader(stream);

            while (!cts.Token.IsCancellationRequested)
            {
                string? line = await reader.ReadLineAsync(cts.Token).ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                SseEventRecord? record = parser.FeedLine(line, out string? comment);
                if (comment is not null)
                {
                    Interlocked.Increment(ref _commentCount);
                    CommentReceived?.Invoke(comment);
                    EmitState("Streaming");
                }

                if (record is not null)
                {
                    Interlocked.Increment(ref _eventCount);
                    EventReceived?.Invoke(record);
                    EmitState("Streaming");
                }
            }

            SseEventRecord? trailing = parser.FlushPending();
            if (trailing is not null)
            {
                Interlocked.Increment(ref _eventCount);
                EventReceived?.Invoke(trailing);
            }

            CleanupCtsIfCurrent(cts);
            EmitState("Stream ended");
        }
        catch (OperationCanceledException)
        {
            CleanupCtsIfCurrent(cts);
            EmitState("Stopped");
        }
        catch (Exception ex)
        {
            CleanupCtsIfCurrent(cts);
            ErrorOccurred?.Invoke(ex.Message);
            EmitState("Stream error");
        }
        finally
        {
            response.Dispose();
            request.Dispose();
        }
    }

    private void CleanupCtsIfCurrent(CancellationTokenSource cts)
    {
        bool isCurrent;
        lock (_sync)
        {
            isCurrent = ReferenceEquals(_streamCts, cts);
            if (isCurrent)
            {
                _streamCts = null;
                _streamTask = null;
            }
        }

        if (isCurrent)
        {
            cts.Dispose();
        }
    }

    private void EmitState(string statusText)
    {
        StateChanged?.Invoke(GetSnapshot(statusText));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CancellationTokenSource? cts;
        lock (_sync)
        {
            cts = _streamCts;
            _streamCts = null;
            _streamTask = null;
        }

        try
        {
            cts?.Cancel();
        }
        catch
        {
            // Ignore.
        }

        cts?.Dispose();
        _httpClient.Dispose();
    }
}
