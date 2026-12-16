using System;
using System.Collections.Generic;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Toolbox.Extension.RealtimeApi.Core;

public enum WebSocketFrameDirection
{
    Sent,
    Received,
    System
}

public enum WebSocketFrameKind
{
    Text,
    Binary,
    Close,
    System
}

public sealed record WebSocketFrameRecord(
    long Id,
    DateTimeOffset Timestamp,
    WebSocketFrameDirection Direction,
    WebSocketFrameKind Kind,
    string Payload,
    int ByteCount,
    bool IsJson);

public sealed record WebSocketStateSnapshot(
    bool IsConnected,
    string EndpointUrl,
    long SentFrames,
    long ReceivedFrames,
    long SentBytes,
    long ReceivedBytes,
    string StatusText);

/// <summary>
/// Pure .NET BCL WebSocket session manager using <see cref="ClientWebSocket"/>.
/// Supports ws:// and wss:// endpoints, custom request headers, text/binary frame streaming,
/// byte/frame telemetry, and clean shutdown.
/// </summary>
public sealed class WebSocketSessionService : IDisposable
{
    private readonly object _sync = new();
    private ClientWebSocket? _socket;
    private CancellationTokenSource? _receiveCts;
    private Task? _receiveLoopTask;
    private long _frameCounter;
    private long _sentFrames;
    private long _receivedFrames;
    private long _sentBytes;
    private long _receivedBytes;
    private string _endpointUrl = string.Empty;
    private bool _disposed;

    public event Action<WebSocketFrameRecord>? FrameLogged;
    public event Action<WebSocketStateSnapshot>? StateChanged;

    public bool IsConnected
    {
        get
        {
            lock (_sync)
            {
                return _socket is { State: WebSocketState.Open };
            }
        }
    }

    public string EndpointUrl
    {
        get
        {
            lock (_sync)
            {
                return _endpointUrl;
            }
        }
    }

    public WebSocketStateSnapshot GetSnapshot(string? statusOverride = null)
    {
        lock (_sync)
        {
            bool connected = _socket is { State: WebSocketState.Open };
            string status = statusOverride ?? (connected ? "Connected" : "Disconnected");
            return new WebSocketStateSnapshot(
                connected,
                _endpointUrl,
                Interlocked.Read(ref _sentFrames),
                Interlocked.Read(ref _receivedFrames),
                Interlocked.Read(ref _sentBytes),
                Interlocked.Read(ref _receivedBytes),
                status);
        }
    }

    public async Task ConnectAsync(
        string url,
        IReadOnlyDictionary<string, string>? headers = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (string.IsNullOrWhiteSpace(url))
        {
            throw new ArgumentException("WebSocket URL is required.", nameof(url));
        }

        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out Uri? uri) ||
            (!string.Equals(uri.Scheme, "ws", StringComparison.OrdinalIgnoreCase) &&
             !string.Equals(uri.Scheme, "wss", StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException("URL must use ws:// or wss:// scheme.", nameof(url));
        }

        await DisconnectAsync(cancellationToken).ConfigureAwait(false);

        var socket = new ClientWebSocket();
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);

        if (headers is not null)
        {
            foreach (KeyValuePair<string, string> kvp in headers)
            {
                if (!string.IsNullOrWhiteSpace(kvp.Key))
                {
                    socket.Options.SetRequestHeader(kvp.Key.Trim(), kvp.Value ?? string.Empty);
                }
            }
        }

        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        lock (_sync)
        {
            _socket = socket;
            _receiveCts = cts;
            _endpointUrl = uri.ToString();
            Interlocked.Exchange(ref _sentFrames, 0);
            Interlocked.Exchange(ref _receivedFrames, 0);
            Interlocked.Exchange(ref _sentBytes, 0);
            Interlocked.Exchange(ref _receivedBytes, 0);
        }

        EmitState("Connecting...");

        try
        {
            await socket.ConnectAsync(uri, cts.Token).ConfigureAwait(false);
        }
        catch
        {
            await CleanupSocketAsync(socket, cts).ConfigureAwait(false);
            EmitState("Connection failed");
            throw;
        }

        LogFrame(WebSocketFrameDirection.System, WebSocketFrameKind.System, $"Connected to {uri}", 0);
        EmitState("Connected");

        Task receiveTask = Task.Run(() => ReceiveLoopAsync(socket, cts.Token), CancellationToken.None);
        lock (_sync)
        {
            _receiveLoopTask = receiveTask;
        }
    }

    public async Task SendTextAsync(string message, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        ClientWebSocket? socket;
        lock (_sync)
        {
            socket = _socket;
        }

        if (socket is null || socket.State != WebSocketState.Open)
        {
            throw new InvalidOperationException("WebSocket is not connected.");
        }

        string text = message ?? string.Empty;
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        await socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, endOfMessage: true, cancellationToken)
            .ConfigureAwait(false);

        Interlocked.Increment(ref _sentFrames);
        Interlocked.Add(ref _sentBytes, bytes.Length);
        LogFrame(WebSocketFrameDirection.Sent, WebSocketFrameKind.Text, text, bytes.Length);
        EmitState("Connected");
    }

    public async Task SendBinaryAsync(byte[] data, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(data);

        ClientWebSocket? socket;
        lock (_sync)
        {
            socket = _socket;
        }

        if (socket is null || socket.State != WebSocketState.Open)
        {
            throw new InvalidOperationException("WebSocket is not connected.");
        }

        await socket.SendAsync(new ArraySegment<byte>(data), WebSocketMessageType.Binary, endOfMessage: true, cancellationToken)
            .ConfigureAwait(false);

        Interlocked.Increment(ref _sentFrames);
        Interlocked.Add(ref _sentBytes, data.Length);
        string preview = BitConverter.ToString(data, 0, Math.Min(data.Length, 128)).Replace('-', ' ');
        if (data.Length > 128)
        {
            preview += $" ... ({data.Length} bytes total)";
        }

        LogFrame(WebSocketFrameDirection.Sent, WebSocketFrameKind.Binary, preview, data.Length);
        EmitState("Connected");
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        ClientWebSocket? socket;
        CancellationTokenSource? cts;
        Task? receiveTask;

        lock (_sync)
        {
            socket = _socket;
            cts = _receiveCts;
            receiveTask = _receiveLoopTask;
            _socket = null;
            _receiveCts = null;
            _receiveLoopTask = null;
        }

        if (socket is null && cts is null)
        {
            return;
        }

        try
        {
            if (socket is { State: WebSocketState.Open or WebSocketState.CloseReceived })
            {
                using var closeTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                closeTimeout.CancelAfter(TimeSpan.FromSeconds(2));
                try
                {
                    await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Client closed", closeTimeout.Token)
                        .ConfigureAwait(false);
                }
                catch
                {
                    socket.Abort();
                }
            }
        }
        finally
        {
            try
            {
                cts?.Cancel();
            }
            catch
            {
                // Ignore cancellation races.
            }

            if (receiveTask is not null)
            {
                try
                {
                    await Task.WhenAny(receiveTask, Task.Delay(500, CancellationToken.None)).ConfigureAwait(false);
                }
                catch
                {
                    // Ignore.
                }
            }

            cts?.Dispose();
            socket?.Dispose();

            LogFrame(WebSocketFrameDirection.System, WebSocketFrameKind.Close, "Disconnected", 0);
            EmitState("Disconnected");
        }
    }

    private async Task ReceiveLoopAsync(ClientWebSocket socket, CancellationToken ct)
    {
        byte[] buffer = new byte[8192];
        try
        {
            while (!ct.IsCancellationRequested && socket.State == WebSocketState.Open)
            {
                using var ms = new MemoryStream();
                WebSocketReceiveResult result;
                do
                {
                    result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), ct).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        string reason = $"Server closed ({result.CloseStatus?.ToString() ?? "Normal"}): {result.CloseStatusDescription}";
                        LogFrame(WebSocketFrameDirection.System, WebSocketFrameKind.Close, reason.Trim(), 0);
                        await CleanupSocketIfCurrentAsync(socket).ConfigureAwait(false);
                        EmitState("Closed by server");
                        return;
                    }

                    if (result.Count > 0)
                    {
                        ms.Write(buffer, 0, result.Count);
                    }
                }
                while (!result.EndOfMessage);

                byte[] payloadBytes = ms.ToArray();
                Interlocked.Increment(ref _receivedFrames);
                Interlocked.Add(ref _receivedBytes, payloadBytes.Length);

                if (result.MessageType == WebSocketMessageType.Text)
                {
                    string text = Encoding.UTF8.GetString(payloadBytes);
                    LogFrame(WebSocketFrameDirection.Received, WebSocketFrameKind.Text, text, payloadBytes.Length);
                }
                else
                {
                    string hex = BitConverter.ToString(payloadBytes, 0, Math.Min(payloadBytes.Length, 128)).Replace('-', ' ');
                    if (payloadBytes.Length > 128)
                    {
                        hex += $" ... ({payloadBytes.Length} bytes total)";
                    }

                    LogFrame(WebSocketFrameDirection.Received, WebSocketFrameKind.Binary, hex, payloadBytes.Length);
                }

                EmitState("Connected");
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
        catch (WebSocketException ex)
        {
            LogFrame(WebSocketFrameDirection.System, WebSocketFrameKind.System, $"WebSocket error: {ex.Message}", 0);
            await CleanupSocketIfCurrentAsync(socket).ConfigureAwait(false);
            EmitState("Disconnected (error)");
        }
        catch (Exception ex)
        {
            LogFrame(WebSocketFrameDirection.System, WebSocketFrameKind.System, $"Receive error: {ex.Message}", 0);
            await CleanupSocketIfCurrentAsync(socket).ConfigureAwait(false);
            EmitState("Disconnected (error)");
        }
    }

    private Task CleanupSocketIfCurrentAsync(ClientWebSocket socket)
    {
        CancellationTokenSource? cts = null;
        bool isCurrent;
        lock (_sync)
        {
            isCurrent = ReferenceEquals(_socket, socket);
            if (isCurrent)
            {
                _socket = null;
                cts = _receiveCts;
                _receiveCts = null;
                _receiveLoopTask = null;
            }
        }

        if (isCurrent)
        {
            return CleanupSocketAsync(socket, cts);
        }

        return Task.CompletedTask;
    }

    private static Task CleanupSocketAsync(ClientWebSocket socket, CancellationTokenSource? cts)
    {
        try
        {
            cts?.Cancel();
        }
        catch
        {
            // Ignore.
        }

        cts?.Dispose();
        socket.Dispose();
        return Task.CompletedTask;
    }

    private void LogFrame(WebSocketFrameDirection direction, WebSocketFrameKind kind, string payload, int byteCount)
    {
        long id = Interlocked.Increment(ref _frameCounter);
        bool isJson = kind == WebSocketFrameKind.Text && LooksLikeJson(payload);
        var record = new WebSocketFrameRecord(id, DateTimeOffset.Now, direction, kind, payload, byteCount, isJson);
        FrameLogged?.Invoke(record);
    }

    private void EmitState(string statusText)
    {
        StateChanged?.Invoke(GetSnapshot(statusText));
    }

    public static bool LooksLikeJson(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        ReadOnlySpan<char> trimmed = text.AsSpan().Trim();
        if (trimmed.Length < 2)
        {
            return false;
        }

        bool bracketMatch = (trimmed[0] == '{' && trimmed[^1] == '}') ||
                            (trimmed[0] == '[' && trimmed[^1] == ']');
        if (!bracketMatch)
        {
            return false;
        }

        try
        {
            using JsonDocument _ = JsonDocument.Parse(text);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        ClientWebSocket? socket;
        CancellationTokenSource? cts;
        lock (_sync)
        {
            socket = _socket;
            cts = _receiveCts;
            _socket = null;
            _receiveCts = null;
            _receiveLoopTask = null;
        }

        try
        {
            cts?.Cancel();
        }
        catch
        {
            // Ignore.
        }

        try
        {
            socket?.Abort();
        }
        catch
        {
            // Ignore.
        }

        cts?.Dispose();
        socket?.Dispose();
    }
}
