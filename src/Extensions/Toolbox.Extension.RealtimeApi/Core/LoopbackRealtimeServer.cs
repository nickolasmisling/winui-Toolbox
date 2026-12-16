using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Toolbox.Extension.RealtimeApi.Core;

/// <summary>
/// Lightweight self-contained loopback server using <see cref="HttpListener"/> on localhost
/// providing <c>/ws</c> (WebSocket echo), <c>/sse</c> (Server-Sent Events stream), and
/// <c>/graphql</c> (query + introspection) for offline testing and smoke verification.
/// </summary>
public sealed class LoopbackRealtimeServer : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _cts = new();
    private Task? _acceptLoop;
    private bool _disposed;

    public int Port { get; }
    public string WebSocketUrl => $"ws://127.0.0.1:{Port}/ws";
    public string SseUrl => $"http://127.0.0.1:{Port}/sse";
    public string GraphQlUrl => $"http://127.0.0.1:{Port}/graphql";

    public LoopbackRealtimeServer(int port = 0)
    {
        Port = port > 0 ? port : FindFreeTcpPort();
        _listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_listener.IsListening)
        {
            return;
        }

        _listener.Start();
        _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts.Token), CancellationToken.None);
    }

    private static int FindFreeTcpPort()
    {
        using var tcp = new TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        int port = ((IPEndPoint)tcp.LocalEndpoint).Port;
        tcp.Stop();
        return port;
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener.IsListening)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await _listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (HttpListenerException)
            {
                break;
            }

            _ = Task.Run(() => HandleContextAsync(ctx, ct), CancellationToken.None);
        }
    }

    private async Task HandleContextAsync(HttpListenerContext ctx, CancellationToken ct)
    {
        string path = ctx.Request.Url?.AbsolutePath ?? "/";
        try
        {
            if (string.Equals(path, "/ws", StringComparison.OrdinalIgnoreCase) && ctx.Request.IsWebSocketRequest)
            {
                await HandleWebSocketAsync(ctx, ct).ConfigureAwait(false);
                return;
            }

            if (string.Equals(path, "/sse", StringComparison.OrdinalIgnoreCase))
            {
                await HandleSseAsync(ctx, ct).ConfigureAwait(false);
                return;
            }

            if (string.Equals(path, "/graphql", StringComparison.OrdinalIgnoreCase))
            {
                await HandleGraphQlAsync(ctx, ct).ConfigureAwait(false);
                return;
            }

            ctx.Response.StatusCode = 404;
            ctx.Response.Close();
        }
        catch
        {
            try
            {
                ctx.Response.Abort();
            }
            catch
            {
                // Ignore.
            }
        }
    }

    private static async Task HandleWebSocketAsync(HttpListenerContext ctx, CancellationToken ct)
    {
        HttpListenerWebSocketContext wsCtx = await ctx.AcceptWebSocketAsync(null).ConfigureAwait(false);
        using WebSocket ws = wsCtx.WebSocket;
        byte[] buffer = new byte[4096];

        while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
        {
            using var ms = new MemoryStream();
            WebSocketReceiveResult result;
            do
            {
                result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), ct).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "Echo closing", ct).ConfigureAwait(false);
                    return;
                }

                if (result.Count > 0)
                {
                    ms.Write(buffer, 0, result.Count);
                }
            }
            while (!result.EndOfMessage);

            byte[] payload = ms.ToArray();
            if (result.MessageType == WebSocketMessageType.Text)
            {
                string incoming = Encoding.UTF8.GetString(payload);
                string reply = WebSocketSessionService.LooksLikeJson(incoming)
                    ? incoming
                    : $"[echo] {incoming}";
                byte[] replyBytes = Encoding.UTF8.GetBytes(reply);
                await ws.SendAsync(new ArraySegment<byte>(replyBytes), WebSocketMessageType.Text, true, ct)
                    .ConfigureAwait(false);
            }
            else
            {
                await ws.SendAsync(new ArraySegment<byte>(payload), WebSocketMessageType.Binary, true, ct)
                    .ConfigureAwait(false);
            }
        }
    }

    private static async Task HandleSseAsync(HttpListenerContext ctx, CancellationToken ct)
    {
        ctx.Response.StatusCode = 200;
        ctx.Response.ContentType = "text/event-stream; charset=utf-8";
        ctx.Response.Headers["Cache-Control"] = "no-cache";
        ctx.Response.SendChunked = true;

        await using Stream output = ctx.Response.OutputStream;
        await using var writer = new StreamWriter(output, new UTF8Encoding(false), leaveOpen: true)
        {
            AutoFlush = true
        };

        await writer.WriteAsync(": loopback-keepalive\nretry: 2500\n\n").ConfigureAwait(false);

        for (int i = 1; i <= 20 && !ct.IsCancellationRequested; i++)
        {
            string json = JsonSerializer.Serialize(new
            {
                tick = i,
                serverTime = DateTimeOffset.UtcNow.ToString("O"),
                status = "ok"
            });

            await writer.WriteAsync($"id: {i}\nevent: tick\ndata: {json}\n\n").ConfigureAwait(false);
            await Task.Delay(750, ct).ConfigureAwait(false);
        }
    }

    private static async Task HandleGraphQlAsync(HttpListenerContext ctx, CancellationToken ct)
    {
        using var reader = new StreamReader(ctx.Request.InputStream, ctx.Request.ContentEncoding ?? Encoding.UTF8);
        string body = await reader.ReadToEndAsync(ct).ConfigureAwait(false);

        string query = string.Empty;
        string name = "World";
        try
        {
            using JsonDocument doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("query", out JsonElement qEl))
            {
                query = qEl.GetString() ?? string.Empty;
            }

            if (doc.RootElement.TryGetProperty("variables", out JsonElement vEl) &&
                vEl.ValueKind == JsonValueKind.Object &&
                vEl.TryGetProperty("name", out JsonElement nEl) &&
                nEl.ValueKind == JsonValueKind.String)
            {
                name = nEl.GetString() ?? "World";
            }
        }
        catch
        {
            // Ignore malformed body, return error below if needed.
        }

        string responseJson;
        if (query.Contains("__schema", StringComparison.Ordinal))
        {
            responseJson = """
                {
                  "data": {
                    "__schema": {
                      "queryType": { "name": "Query" },
                      "mutationType": { "name": "Mutation" },
                      "subscriptionType": null,
                      "types": [
                        {
                          "kind": "OBJECT",
                          "name": "Query",
                          "description": "Root query operations",
                          "fields": [
                            {
                              "name": "hello",
                              "description": "Returns a greeting",
                              "args": [
                                { "name": "name", "description": "Target name", "defaultValue": "\"World\"", "type": { "kind": "SCALAR", "name": "String", "ofType": null } }
                              ],
                              "type": { "kind": "NON_NULL", "name": null, "ofType": { "kind": "SCALAR", "name": "String", "ofType": null } }
                            },
                            {
                              "name": "serverTime",
                              "description": "Current UTC timestamp",
                              "args": [],
                              "type": { "kind": "NON_NULL", "name": null, "ofType": { "kind": "SCALAR", "name": "String", "ofType": null } }
                            },
                            {
                              "name": "stats",
                              "description": "Loopback server telemetry",
                              "args": [],
                              "type": { "kind": "OBJECT", "name": "ServerStats", "ofType": null }
                            }
                          ]
                        },
                        {
                          "kind": "OBJECT",
                          "name": "Mutation",
                          "description": "Root mutations",
                          "fields": [
                            {
                              "name": "ping",
                              "description": "Echoes a ping payload",
                              "args": [
                                { "name": "payload", "description": null, "defaultValue": null, "type": { "kind": "NON_NULL", "name": null, "ofType": { "kind": "SCALAR", "name": "String", "ofType": null } } }
                              ],
                              "type": { "kind": "SCALAR", "name": "String", "ofType": null }
                            }
                          ]
                        },
                        {
                          "kind": "OBJECT",
                          "name": "ServerStats",
                          "description": "Runtime statistics",
                          "fields": [
                            { "name": "activeConnections", "description": null, "args": [], "type": { "kind": "NON_NULL", "name": null, "ofType": { "kind": "SCALAR", "name": "Int", "ofType": null } } },
                            { "name": "uptimeSeconds", "description": null, "args": [], "type": { "kind": "NON_NULL", "name": null, "ofType": { "kind": "SCALAR", "name": "Int", "ofType": null } } }
                          ]
                        }
                      ]
                    }
                  }
                }
                """;
        }
        else
        {
            responseJson = JsonSerializer.Serialize(new
            {
                data = new
                {
                    hello = $"Hello, {name}!",
                    serverTime = DateTimeOffset.UtcNow.ToString("O"),
                    stats = new
                    {
                        activeConnections = 1,
                        uptimeSeconds = Environment.TickCount64 / 1000
                    }
                }
            });
        }

        byte[] bytes = Encoding.UTF8.GetBytes(responseJson);
        ctx.Response.StatusCode = 200;
        ctx.Response.ContentType = "application/json; charset=utf-8";
        ctx.Response.ContentLength64 = bytes.Length;
        await ctx.Response.OutputStream.WriteAsync(bytes, ct).ConfigureAwait(false);
        ctx.Response.Close();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            _cts.Cancel();
        }
        catch
        {
            // Ignore.
        }

        try
        {
            _listener.Stop();
            _listener.Close();
        }
        catch
        {
            // Ignore.
        }

        _cts.Dispose();
    }
}
