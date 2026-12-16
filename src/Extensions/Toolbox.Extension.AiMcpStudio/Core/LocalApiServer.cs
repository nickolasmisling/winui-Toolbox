using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Toolbox.Extension.AiMcpStudio.Core;

public sealed class InvocationJob
{
    public string JobId { get; }
    public string CommandId { get; }
    public string? ArgJson { get; }
    public DateTimeOffset CreatedUtc { get; }
    public CancellationTokenSource Cts { get; }
    public string Status { get; set; } = "running";
    public long DurationMs { get; set; }
    public string? ResultJson { get; set; }
    public string? ErrorCode { get; set; }
    public string? ErrorMessage { get; set; }

    public InvocationJob(string jobId, string commandId, string? argJson, CancellationTokenSource cts)
    {
        JobId = jobId;
        CommandId = commandId;
        ArgJson = argJson;
        CreatedUtc = DateTimeOffset.UtcNow;
        Cts = cts;
    }
}

/// <summary>
/// Loopback-only authenticated HTTP API + Streamable HTTP MCP server.
/// OFF by default; started only on explicit user action.
/// </summary>
public sealed class LocalApiServer : IDisposable
{
    public const int MaxRequestBodyBytes = 1024 * 1024; // 1 MiB
    public const int DefaultPort = 5199;

    private readonly IActionHost _actionHost;
    private readonly SecurityPolicy _policy;
    private readonly AuditLogService _auditLog;
    private readonly McpServer _mcpServer;
    private readonly ConcurrentDictionary<string, InvocationJob> _jobs = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();

    private HttpListener? _listener;
    private CancellationTokenSource? _serverCts;
    private Task? _acceptLoopTask;
    private Stopwatch? _uptime;
    private string _bearerToken;
    private int _port = DefaultPort;
    private long _callCount;
    private bool _disposed;

    public int SyncWaitThresholdMs { get; set; } = 500;
    public int PerRequestTimeoutSeconds { get; set; } = 30;

    public event Action? StateChanged;

    public LocalApiServer(IActionHost actionHost, SecurityPolicy policy, AuditLogService auditLog)
    {
        _actionHost = actionHost ?? throw new ArgumentNullException(nameof(actionHost));
        _policy = policy ?? throw new ArgumentNullException(nameof(policy));
        _auditLog = auditLog ?? throw new ArgumentNullException(nameof(auditLog));
        _bearerToken = Generate256BitToken();
        _mcpServer = new McpServer(_actionHost, _policy, _auditLog, () => _uptime?.ElapsedMilliseconds ?? 0L);
    }

    public McpServer Mcp => _mcpServer;

    public bool IsRunning
    {
        get { lock (_gate) return _listener is { IsListening: true }; }
    }

    public int Port
    {
        get { lock (_gate) return _port; }
    }

    public string CurrentToken
    {
        get { lock (_gate) return _bearerToken; }
    }

    public long CallCount => Interlocked.Read(ref _callCount);

    public static string Generate256BitToken()
    {
        byte[] bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes)
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
    }

    public string RegenerateToken()
    {
        string next = Generate256BitToken();
        lock (_gate)
        {
            _bearerToken = next;
        }
        StateChanged?.Invoke();
        return next;
    }

    public static int FindAvailableLoopbackPort()
    {
        using var tcp = new TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        int port = ((IPEndPoint)tcp.LocalEndpoint).Port;
        tcp.Stop();
        return port;
    }

    public void Start(int port)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (port == 0)
        {
            port = FindAvailableLoopbackPort();
        }
        if (port < 1 || port > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port), "Port must be between 1 and 65535.");
        }

        lock (_gate)
        {
            if (_listener is { IsListening: true })
            {
                return;
            }

            var listener = new HttpListener();
            // Strictly loopback 127.0.0.1 only — never '+', '*', or '0.0.0.0'.
            listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            listener.Start();

            _port = port;
            _listener = listener;
            _serverCts = new CancellationTokenSource();
            _uptime = Stopwatch.StartNew();
            _acceptLoopTask = Task.Run(() => AcceptLoopAsync(listener, _serverCts.Token));
        }

        StateChanged?.Invoke();
    }

    public void Stop()
    {
        HttpListener? listener;
        CancellationTokenSource? cts;
        lock (_gate)
        {
            listener = _listener;
            cts = _serverCts;
            _listener = null;
            _serverCts = null;
            _uptime?.Stop();
        }

        try { cts?.Cancel(); } catch { /* ignore */ }
        try { listener?.Stop(); } catch { /* ignore */ }
        try { listener?.Close(); } catch { /* ignore */ }

        foreach (InvocationJob job in _jobs.Values)
        {
            try { job.Cts.Cancel(); } catch { /* ignore */ }
        }

        cts?.Dispose();
        StateChanged?.Invoke();
    }

    private async Task AcceptLoopAsync(HttpListener listener, CancellationToken serverCt)
    {
        while (!serverCt.IsCancellationRequested && listener.IsListening)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (HttpListenerException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch
            {
                continue;
            }

            _ = Task.Run(() => HandleRequestSafeAsync(ctx, serverCt), serverCt);
        }
    }

    private async Task HandleRequestSafeAsync(HttpListenerContext ctx, CancellationToken serverCt)
    {
        using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(serverCt);
        reqCts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(PerRequestTimeoutSeconds, 5, 120)));

        try
        {
            await HandleRequestAsync(ctx, reqCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await WriteErrorAsync(ctx.Response, 408, "request_timeout", "Request timed out or server is stopping.").ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await WriteErrorAsync(ctx.Response, 500, "internal_error", ex.Message).ConfigureAwait(false);
        }
        finally
        {
            try { ctx.Response.Close(); } catch { /* ignore */ }
        }
    }

    private async Task HandleRequestAsync(HttpListenerContext ctx, CancellationToken ct)
    {
        HttpListenerRequest req = ctx.Request;
        HttpListenerResponse res = ctx.Response;

        // 1. Origin check: reject any non-loopback Origin header
        string? origin = req.Headers["Origin"];
        if (!IsAllowedOrigin(origin))
        {
            await WriteErrorAsync(res, 403, "forbidden_origin", "Non-loopback Origin header is not allowed.").ConfigureAwait(false);
            return;
        }

        string path = (req.Url?.AbsolutePath ?? "/").TrimEnd('/');
        if (string.IsNullOrEmpty(path)) path = "/";
        string method = req.HttpMethod.ToUpperInvariant();

        // 2. Unauthenticated liveness probe on loopback
        if (method == "GET" && path == "/health")
        {
            var health = new JsonObject
            {
                ["status"] = "ok",
                ["service"] = "toolbox.ai-mcp-studio",
                ["mode"] = _policy.Mode == InvokePermissionMode.ReadOnly ? "read-only" : "allow-invoke",
                ["uptimeMs"] = _uptime?.ElapsedMilliseconds ?? 0L
            };
            await WriteJsonAsync(res, 200, health.ToJsonString()).ConfigureAwait(false);
            return;
        }

        // 3. Bearer / X-Studio-Token authentication (constant-time)
        if (!IsAuthorized(req))
        {
            res.Headers["WWW-Authenticate"] = "Bearer";
            await WriteErrorAsync(res, 401, "unauthorized", "Valid Authorization: Bearer <token> or X-Studio-Token header is required.").ConfigureAwait(false);
            return;
        }

        Interlocked.Increment(ref _callCount);
        StateChanged?.Invoke();

        // 4. Route dispatch
        if (method == "POST" && path == "/mcp")
        {
            (bool okBody, string? body, int errStatus, string? errCode, string? errMsg) =
                await ReadBodyWithCapAsync(req, ct).ConfigureAwait(false);
            if (!okBody)
            {
                await WriteErrorAsync(res, errStatus, errCode!, errMsg!).ConfigureAwait(false);
                return;
            }

            (int status, string? json) = await _mcpServer.HandleJsonRpcAsync(body ?? string.Empty, ct).ConfigureAwait(false);
            if (json is null)
            {
                res.StatusCode = status;
                return;
            }
            await WriteJsonAsync(res, status, json).ConfigureAwait(false);
            return;
        }

        if (method == "GET" && path == "/v1/info")
        {
            var info = new JsonObject
            {
                ["service"] = "toolbox.ai-mcp-studio",
                ["version"] = "1.0.0",
                ["mode"] = _policy.Mode == InvokePermissionMode.ReadOnly ? "read-only" : "allow-invoke",
                ["actionCount"] = _actionHost.ListActions().Count,
                ["auditCount"] = _auditLog.TotalCount,
                ["uptimeMs"] = _uptime?.ElapsedMilliseconds ?? 0L
            };
            await WriteJsonAsync(res, 200, info.ToJsonString()).ConfigureAwait(false);
            return;
        }

        if (method == "GET" && path == "/v1/actions")
        {
            string? filter = req.QueryString["filter"];
            int page = ParsePositiveInt(req.QueryString["page"], 1);
            int size = Math.Clamp(ParsePositiveInt(req.QueryString["size"], 50), 1, 100);

            IEnumerable<ActionDescriptor> query = _actionHost.ListActions();
            if (!string.IsNullOrWhiteSpace(filter))
            {
                query = query.Where(a =>
                    a.Id.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                    a.Title.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                    a.Category.Contains(filter, StringComparison.OrdinalIgnoreCase));
            }

            ActionDescriptor[] all = query.ToArray();
            ActionDescriptor[] items = all.Skip((page - 1) * size).Take(size).ToArray();
            var arr = new JsonArray();
            foreach (ActionDescriptor a in items)
            {
                arr.Add(new JsonObject
                {
                    ["id"] = a.Id,
                    ["title"] = a.Title,
                    ["category"] = a.Category,
                    ["extensionId"] = a.ExtensionId,
                    ["shortcutHint"] = a.ShortcutHint
                });
            }

            var payload = new JsonObject
            {
                ["items"] = arr,
                ["page"] = page,
                ["size"] = size,
                ["total"] = all.Length
            };
            await WriteJsonAsync(res, 200, payload.ToJsonString()).ConfigureAwait(false);
            return;
        }

        if (method == "GET" && path.StartsWith("/v1/actions/", StringComparison.Ordinal))
        {
            string id = Uri.UnescapeDataString(path["/v1/actions/".Length..]);
            ActionDescriptor? desc = _actionHost.DescribeAction(id);
            if (desc is null)
            {
                await WriteErrorAsync(res, 404, "action_not_found", $"Action '{id}' was not found.").ConfigureAwait(false);
                return;
            }

            bool denied = _policy.IsDenied(id, out string? rule);
            var payload = new JsonObject
            {
                ["id"] = desc.Id,
                ["title"] = desc.Title,
                ["category"] = desc.Category,
                ["extensionId"] = desc.ExtensionId,
                ["shortcutHint"] = desc.ShortcutHint,
                ["deniedByPolicy"] = denied,
                ["matchedDenyRule"] = rule
            };
            await WriteJsonAsync(res, 200, payload.ToJsonString()).ConfigureAwait(false);
            return;
        }

        if (method == "POST" && path.StartsWith("/v1/actions/", StringComparison.Ordinal) && path.EndsWith("/invoke", StringComparison.Ordinal))
        {
            string inner = path["/v1/actions/".Length..^"/invoke".Length];
            string id = Uri.UnescapeDataString(inner);

            (bool okBody, string? body, int errStatus, string? errCode, string? errMsg) =
                await ReadBodyWithCapAsync(req, ct).ConfigureAwait(false);
            if (!okBody)
            {
                await WriteErrorAsync(res, errStatus, errCode!, errMsg!).ConfigureAwait(false);
                return;
            }

            string? argJson = null;
            bool forceAsync = false;
            if (!string.IsNullOrWhiteSpace(body))
            {
                try
                {
                    JsonNode? node = JsonNode.Parse(body);
                    if (node is JsonObject obj)
                    {
                        argJson = obj["arg"]?.ToJsonString();
                        if (obj["async"] is JsonValue av && av.TryGetValue<bool>(out bool a))
                        {
                            forceAsync = a;
                        }
                    }
                    else
                    {
                        await WriteErrorAsync(res, 400, "invalid_body", "Expected JSON object with optional 'arg' field.").ConfigureAwait(false);
                        return;
                    }
                }
                catch (JsonException ex)
                {
                    await WriteErrorAsync(res, 400, "invalid_json", $"Invalid JSON body: {ex.Message}").ConfigureAwait(false);
                    return;
                }
            }

            if (!_policy.CanInvoke(id, isRemoteCaller: true, out string? denyReason, out string? policyCode))
            {
                _auditLog.Record("API", id, argJson, "Blocked", 0, denyReason);
                await WriteErrorAsync(res, 403, policyCode!, denyReason!).ConfigureAwait(false);
                return;
            }

            if (_actionHost.DescribeAction(id) is null)
            {
                _auditLog.Record("API", id, argJson, "NotFound", 0, $"Action '{id}' was not found.");
                await WriteErrorAsync(res, 404, "action_not_found", $"Action '{id}' was not found.").ConfigureAwait(false);
                return;
            }

            await HandleInvokeAsync(res, id, argJson, forceAsync, ct).ConfigureAwait(false);
            return;
        }

        if (method == "GET" && path == "/v1/history")
        {
            int page = ParsePositiveInt(req.QueryString["page"], 1);
            int size = Math.Clamp(ParsePositiveInt(req.QueryString["size"], 25), 1, 100);
            (IReadOnlyList<AuditLogEntry> items, int total) = _auditLog.GetPage(page, size);

            var arr = new JsonArray();
            foreach (AuditLogEntry e in items)
            {
                arr.Add(new JsonObject
                {
                    ["id"] = e.Id,
                    ["timestampUtc"] = e.TimestampUtc.ToString("O"),
                    ["caller"] = e.Caller,
                    ["commandId"] = e.CommandId,
                    ["argPreview"] = e.ArgPreview,
                    ["status"] = e.Status,
                    ["durationMs"] = e.DurationMs,
                    ["errorMessage"] = e.ErrorMessage
                });
            }

            var payload = new JsonObject
            {
                ["items"] = arr,
                ["page"] = page,
                ["size"] = size,
                ["total"] = total
            };
            await WriteJsonAsync(res, 200, payload.ToJsonString()).ConfigureAwait(false);
            return;
        }

        if (path.StartsWith("/v1/jobs/", StringComparison.Ordinal))
        {
            string jobId = Uri.UnescapeDataString(path["/v1/jobs/".Length..]);
            if (!_jobs.TryGetValue(jobId, out InvocationJob? job))
            {
                await WriteErrorAsync(res, 404, "job_not_found", $"Job '{jobId}' was not found.").ConfigureAwait(false);
                return;
            }

            if (method == "DELETE")
            {
                try { job.Cts.Cancel(); } catch { /* ignore */ }
                job.Status = "cancelled";
                var cancelObj = new JsonObject
                {
                    ["jobId"] = job.JobId,
                    ["status"] = job.Status
                };
                await WriteJsonAsync(res, 200, cancelObj.ToJsonString()).ConfigureAwait(false);
                return;
            }

            if (method == "GET")
            {
                var jobObj = new JsonObject
                {
                    ["jobId"] = job.JobId,
                    ["commandId"] = job.CommandId,
                    ["status"] = job.Status,
                    ["durationMs"] = job.DurationMs,
                    ["result"] = job.ResultJson is not null ? JsonNode.Parse(job.ResultJson) : null,
                    ["errorCode"] = job.ErrorCode,
                    ["errorMessage"] = job.ErrorMessage
                };
                await WriteJsonAsync(res, 200, jobObj.ToJsonString()).ConfigureAwait(false);
                return;
            }
        }

        await WriteErrorAsync(res, 404, "not_found", $"Route '{method} {path}' not found.").ConfigureAwait(false);
    }

    private async Task HandleInvokeAsync(HttpListenerResponse res, string commandId, string? argJson, bool forceAsync, CancellationToken reqCt)
    {
        string jobId = Guid.NewGuid().ToString("N")[..12];
        var jobCts = new CancellationTokenSource();
        var job = new InvocationJob(jobId, commandId, argJson, jobCts);
        _jobs[jobId] = job;

        var sw = Stopwatch.StartNew();
        Task<ActionInvokeResult> runTask = Task.Run(async () =>
        {
            try
            {
                ActionInvokeResult result = await _actionHost.InvokeAsync(commandId, argJson, jobCts.Token).ConfigureAwait(false);
                sw.Stop();
                long elapsed = result.DurationMs > 0 ? result.DurationMs : sw.ElapsedMilliseconds;
                job.DurationMs = elapsed;
                job.ResultJson = result.ResultJson;
                job.ErrorCode = result.ErrorCode;
                job.ErrorMessage = result.ErrorMessage;
                job.Status = result.Succeeded ? "succeeded" : (jobCts.IsCancellationRequested ? "cancelled" : "failed");
                _auditLog.Record("API", commandId, argJson, job.Status, elapsed, result.ErrorMessage);
                return result;
            }
            catch (OperationCanceledException)
            {
                sw.Stop();
                job.DurationMs = sw.ElapsedMilliseconds;
                job.Status = "cancelled";
                job.ErrorCode = "cancelled";
                job.ErrorMessage = "Job was cancelled.";
                _auditLog.Record("API", commandId, argJson, "Cancelled", sw.ElapsedMilliseconds, job.ErrorMessage);
                return new ActionInvokeResult(false, "Cancelled", sw.ElapsedMilliseconds, null, "cancelled", "Job was cancelled.");
            }
            catch (Exception ex)
            {
                sw.Stop();
                job.DurationMs = sw.ElapsedMilliseconds;
                job.Status = "failed";
                job.ErrorCode = "execution_error";
                job.ErrorMessage = ex.Message;
                _auditLog.Record("API", commandId, argJson, "Failed", sw.ElapsedMilliseconds, ex.Message);
                return new ActionInvokeResult(false, "Failed", sw.ElapsedMilliseconds, null, "execution_error", ex.Message);
            }
        });

        if (!forceAsync)
        {
            Task completed = await Task.WhenAny(runTask, Task.Delay(SyncWaitThresholdMs, reqCt)).ConfigureAwait(false);
            if (completed == runTask)
            {
                ActionInvokeResult r = await runTask.ConfigureAwait(false);
                var syncObj = new JsonObject
                {
                    ["jobId"] = job.JobId,
                    ["commandId"] = commandId,
                    ["succeeded"] = r.Succeeded,
                    ["status"] = job.Status,
                    ["durationMs"] = job.DurationMs,
                    ["result"] = job.ResultJson is not null ? JsonNode.Parse(job.ResultJson) : null,
                    ["errorCode"] = job.ErrorCode,
                    ["errorMessage"] = job.ErrorMessage
                };
                await WriteJsonAsync(res, 200, syncObj.ToJsonString()).ConfigureAwait(false);
                return;
            }
        }

        var acceptedObj = new JsonObject
        {
            ["jobId"] = job.JobId,
            ["commandId"] = commandId,
            ["status"] = job.Status,
            ["pollUrl"] = $"/v1/jobs/{job.JobId}"
        };
        await WriteJsonAsync(res, 202, acceptedObj.ToJsonString()).ConfigureAwait(false);
    }

    private bool IsAuthorized(HttpListenerRequest req)
    {
        string expected;
        lock (_gate) expected = _bearerToken;

        string? provided = null;
        string? authHeader = req.Headers["Authorization"];
        if (!string.IsNullOrWhiteSpace(authHeader) &&
            authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            provided = authHeader["Bearer ".Length..].Trim();
        }
        else
        {
            string? studioHeader = req.Headers["X-Studio-Token"];
            if (!string.IsNullOrWhiteSpace(studioHeader))
            {
                provided = studioHeader.Trim();
            }
        }

        if (string.IsNullOrEmpty(provided))
        {
            return false;
        }

        byte[] expectedBytes = Encoding.UTF8.GetBytes(expected);
        byte[] providedBytes = Encoding.UTF8.GetBytes(provided);
        return expectedBytes.Length == providedBytes.Length &&
               CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes);
    }

    public static bool IsAllowedOrigin(string? origin)
    {
        if (string.IsNullOrWhiteSpace(origin))
        {
            return true;
        }

        if (!Uri.TryCreate(origin.Trim(), UriKind.Absolute, out Uri? uri))
        {
            return false;
        }

        return uri.IsLoopback ||
               uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
               uri.Host.Equals("127.0.0.1", StringComparison.Ordinal) ||
               uri.Host.Equals("::1", StringComparison.Ordinal);
    }

    private static async Task<(bool Ok, string? Body, int ErrStatus, string? ErrCode, string? ErrMsg)> ReadBodyWithCapAsync(
        HttpListenerRequest req,
        CancellationToken ct)
    {
        if (req.ContentLength64 > MaxRequestBodyBytes)
        {
            return (false, null, 413, "payload_too_large", $"Request body exceeds {MaxRequestBodyBytes} bytes.");
        }

        using var ms = new MemoryStream();
        byte[] buffer = new byte[8192];
        int total = 0;
        while (true)
        {
            int read = await req.InputStream.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (read <= 0) break;
            total += read;
            if (total > MaxRequestBodyBytes)
            {
                return (false, null, 413, "payload_too_large", $"Request body exceeds {MaxRequestBodyBytes} bytes.");
            }
            ms.Write(buffer, 0, read);
        }

        return (true, Encoding.UTF8.GetString(ms.ToArray()), 200, null, null);
    }

    private static int ParsePositiveInt(string? raw, int fallback)
    {
        return int.TryParse(raw, out int val) && val > 0 ? val : fallback;
    }

    private static async Task WriteErrorAsync(HttpListenerResponse res, int statusCode, string code, string message)
    {
        var err = new JsonObject
        {
            ["error"] = new JsonObject
            {
                ["code"] = code,
                ["message"] = message
            }
        };
        await WriteJsonAsync(res, statusCode, err.ToJsonString()).ConfigureAwait(false);
    }

    private static async Task WriteJsonAsync(HttpListenerResponse res, int statusCode, string json)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(json);
        res.StatusCode = statusCode;
        res.ContentType = "application/json; charset=utf-8";
        res.ContentEncoding = Encoding.UTF8;
        res.ContentLength64 = bytes.Length;
        await res.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        foreach (InvocationJob job in _jobs.Values)
        {
            job.Cts.Dispose();
        }
        _jobs.Clear();
    }
}
