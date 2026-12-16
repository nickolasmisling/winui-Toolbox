using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Toolbox.Extension.NetworkStudio.Core;

/// <summary>
/// Result of attempting to start <see cref="LocalMockServerService"/>.
/// </summary>
public sealed record MockServerStartResult(
    bool Success,
    int BoundPort,
    string BaseUrl,
    bool UsedFallbackPort,
    string? Error = null);

/// <summary>
/// Pure .NET 8 BCL local HTTP mock server backed by <see cref="HttpListener"/>
/// listening exclusively on <c>http://127.0.0.1:&lt;port&gt;/</c> (zero admin elevation required on Windows).
/// Supports exact paths, <c>:param</c> route parameters, trailing <c>*</c> wildcards,
/// artificial latency, CORS preflight, custom headers, and live request/response traffic capture.
/// </summary>
public sealed class LocalMockServerService : IDisposable
{
    public const int DefaultPort = 5099;
    public const int MaxTrafficHistory = 250;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly object _sync = new();
    private readonly List<MockRouteDefinition> _routes = new();
    private readonly List<MockTrafficEntry> _traffic = new();

    private HttpListener? _listener;
    private CancellationTokenSource? _loopCts;
    private Task? _acceptLoopTask;
    private int _boundPort = DefaultPort;
    private long _totalHits;
    private bool _isRunning;
    private bool _disposed;

    public LocalMockServerService()
    {
        ResetDefaultRoutes(notify: false);
    }

    public event Action<MockTrafficEntry>? RequestLogged;

    public event Action? StateChanged;

    public bool IsRunning
    {
        get
        {
            lock (_sync)
            {
                return _isRunning;
            }
        }
    }

    public int BoundPort
    {
        get
        {
            lock (_sync)
            {
                return _boundPort;
            }
        }
    }

    public string BaseUrl => $"http://127.0.0.1:{BoundPort}";

    public long TotalHits => Interlocked.Read(ref _totalHits);

    /// <summary>
    /// Creates the 4 realistic starter routes shipped with Network &amp; Mock Studio.
    /// </summary>
    public static List<MockRouteDefinition> CreateDefaultRoutes()
    {
        return new List<MockRouteDefinition>
        {
            new()
            {
                Id = "route-health",
                Name = "Health Check",
                Method = "GET",
                Path = "/api/health",
                StatusCode = 200,
                ContentType = "application/json; charset=utf-8",
                LatencyMs = 0,
                Enabled = true,
                ResponseBody = """
                    {
                      "status": "ok",
                      "service": "winui-toolbox-mock-server",
                      "version": "1.0.0",
                      "checks": {
                        "http": "healthy",
                        "database": "healthy",
                        "cache": "healthy"
                      }
                    }
                    """,
                CustomHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["X-Mock-Service"] = "NetworkStudio"
                }
            },
            new()
            {
                Id = "route-users-list",
                Name = "List Users",
                Method = "GET",
                Path = "/api/users",
                StatusCode = 200,
                ContentType = "application/json; charset=utf-8",
                LatencyMs = 35,
                Enabled = true,
                ResponseBody = """
                    {
                      "count": 3,
                      "items": [
                        {
                          "id": "usr_101",
                          "name": "Ada Lovelace",
                          "email": "ada@example.dev",
                          "role": "admin",
                          "active": true
                        },
                        {
                          "id": "usr_102",
                          "name": "Grace Hopper",
                          "email": "grace@example.dev",
                          "role": "engineer",
                          "active": true
                        },
                        {
                          "id": "usr_103",
                          "name": "Alan Turing",
                          "email": "alan@example.dev",
                          "role": "architect",
                          "active": false
                        }
                      ]
                    }
                    """
            },
            new()
            {
                Id = "route-users-create",
                Name = "Create User",
                Method = "POST",
                Path = "/api/users",
                StatusCode = 201,
                ContentType = "application/json; charset=utf-8",
                LatencyMs = 50,
                Enabled = true,
                ResponseBody = """
                    {
                      "id": "usr_104",
                      "status": "created",
                      "message": "Mock user created successfully",
                      "links": {
                        "self": "/api/users/usr_104"
                      }
                    }
                    """,
                CustomHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["X-Mock-Created"] = "true"
                }
            },
            new()
            {
                Id = "route-error-demo",
                Name = "Simulated 503 Outage",
                Method = "GET",
                Path = "/api/error-demo",
                StatusCode = 503,
                ContentType = "application/problem+json; charset=utf-8",
                LatencyMs = 120,
                Enabled = true,
                ResponseBody = """
                    {
                      "type": "https://httpstatuses.io/503",
                      "title": "Upstream Service Unavailable",
                      "status": 503,
                      "detail": "Simulated dependency timeout for resilient client testing.",
                      "retryAfterSeconds": 15,
                      "traceId": "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01"
                    }
                    """,
                CustomHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Retry-After"] = "15"
                }
            }
        };
    }

    public IReadOnlyList<MockRouteDefinition> GetRoutes()
    {
        lock (_sync)
        {
            return _routes.Select(r => r.Clone()).ToList();
        }
    }

    public IReadOnlyList<MockTrafficEntry> GetTrafficHistory()
    {
        lock (_sync)
        {
            return _traffic.ToList();
        }
    }

    public void AddOrUpdateRoute(MockRouteDefinition route)
    {
        ArgumentNullException.ThrowIfNull(route);

        MockRouteDefinition normalized = NormalizeRoute(route);
        lock (_sync)
        {
            int idx = _routes.FindIndex(r => string.Equals(r.Id, normalized.Id, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
            {
                _routes[idx] = normalized;
            }
            else
            {
                _routes.Add(normalized);
            }
        }

        RaiseStateChanged();
    }

    public bool RemoveRoute(string routeId)
    {
        bool removed;
        lock (_sync)
        {
            removed = _routes.RemoveAll(r => string.Equals(r.Id, routeId, StringComparison.OrdinalIgnoreCase)) > 0;
        }

        if (removed)
        {
            RaiseStateChanged();
        }

        return removed;
    }

    public bool SetRouteEnabled(string routeId, bool enabled)
    {
        bool changed = false;
        lock (_sync)
        {
            MockRouteDefinition? route = _routes.FirstOrDefault(r =>
                string.Equals(r.Id, routeId, StringComparison.OrdinalIgnoreCase));
            if (route is not null && route.Enabled != enabled)
            {
                route.Enabled = enabled;
                changed = true;
            }
        }

        if (changed)
        {
            RaiseStateChanged();
        }

        return changed;
    }

    public void ResetDefaultRoutes(bool notify = true)
    {
        lock (_sync)
        {
            _routes.Clear();
            _routes.AddRange(CreateDefaultRoutes());
        }

        if (notify)
        {
            RaiseStateChanged();
        }
    }

    public void ClearTraffic()
    {
        lock (_sync)
        {
            _traffic.Clear();
        }

        RaiseStateChanged();
    }

    public string ExportRoutesJson()
    {
        IReadOnlyList<MockRouteDefinition> snapshot = GetRoutes();
        return JsonSerializer.Serialize(snapshot, JsonOptions);
    }

    /// <summary>
    /// Starts the local <see cref="HttpListener"/> on <c>http://127.0.0.1:&lt;port&gt;/</c>.
    /// Pass <paramref name="port"/> = <c>0</c> to bind an available ephemeral loopback port.
    /// </summary>
    public MockServerStartResult Start(int port = DefaultPort, bool allowFallback = true)
    {
        if (!HttpListener.IsSupported)
        {
            return new MockServerStartResult(false, 0, string.Empty, false, "HttpListener is not supported on this platform.");
        }

        if (port < 0 || port > 65535)
        {
            return new MockServerStartResult(false, 0, string.Empty, false, "Port must be between 0 (auto) and 65535.");
        }

        lock (_sync)
        {
            if (_disposed)
            {
                return new MockServerStartResult(false, 0, string.Empty, false, "Mock server service has been disposed.");
            }

            if (_isRunning)
            {
                if (port == 0 || port == _boundPort)
                {
                    return new MockServerStartResult(true, _boundPort, $"http://127.0.0.1:{_boundPort}", false);
                }

                StopLocked();
            }

            List<int> candidates = BuildPortCandidates(port, allowFallback);
            Exception? lastError = null;

            foreach (int candidate in candidates)
            {
                HttpListener? listener = null;
                try
                {
                    listener = new HttpListener();
                    listener.Prefixes.Add($"http://127.0.0.1:{candidate}/");
                    listener.Start();

                    _listener = listener;
                    _boundPort = candidate;
                    _isRunning = true;
                    _loopCts = new CancellationTokenSource();
                    CancellationToken loopToken = _loopCts.Token;
                    _acceptLoopTask = Task.Run(() => AcceptLoopAsync(listener, loopToken), CancellationToken.None);

                    bool usedFallback = port > 0 && candidate != port;
                    string baseUrl = $"http://127.0.0.1:{candidate}";

                    // Fire StateChanged outside lock below.
                    Task.Run(RaiseStateChanged);
                    return new MockServerStartResult(true, candidate, baseUrl, usedFallback);
                }
                catch (Exception ex)
                {
                    lastError = ex;
                    SafeCloseListener(listener);
                }
            }

            return new MockServerStartResult(
                false,
                0,
                string.Empty,
                false,
                lastError?.Message ?? $"Unable to bind local mock server on port {port}.");
        }
    }

    /// <summary>
    /// Cleanly stops and releases the <see cref="HttpListener"/> socket immediately.
    /// Idempotent and safe to call from <c>Deactivate()</c> and <c>Unloaded</c>.
    /// </summary>
    public void Stop()
    {
        bool wasRunning;
        lock (_sync)
        {
            wasRunning = _isRunning;
            StopLocked();
        }

        if (wasRunning)
        {
            RaiseStateChanged();
        }
    }

    public void Dispose()
    {
        bool wasRunning;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            wasRunning = _isRunning;
            StopLocked();
        }

        if (wasRunning)
        {
            RaiseStateChanged();
        }
    }

    /// <summary>
    /// Pure route-matching engine usable directly in unit tests without starting a socket.
    /// Exact path matches take precedence over <c>:param</c> matches, which take precedence over <c>*</c> wildcards.
    /// </summary>
    public (MockRouteDefinition? Route, Dictionary<string, string> RouteParams) MatchRoute(string method, string requestPath)
    {
        string normMethod = string.IsNullOrWhiteSpace(method) ? "GET" : method.Trim().ToUpperInvariant();
        string normPath = NormalizePath(requestPath);

        List<MockRouteDefinition> snapshot;
        lock (_sync)
        {
            snapshot = _routes.Where(r => r.Enabled).Select(r => r.Clone()).ToList();
        }

        MockRouteDefinition? bestRoute = null;
        Dictionary<string, string> bestParams = new(StringComparer.OrdinalIgnoreCase);
        int bestScore = -1;

        foreach (MockRouteDefinition route in snapshot)
        {
            string routeMethod = string.IsNullOrWhiteSpace(route.Method) ? "*" : route.Method.Trim().ToUpperInvariant();
            bool exactMethod = string.Equals(routeMethod, normMethod, StringComparison.OrdinalIgnoreCase);
            bool wildcardMethod = routeMethod == "*";
            if (!exactMethod && !wildcardMethod)
            {
                continue;
            }

            if (!TryMatchPathPattern(route.Path, normPath, out int pathScore, out Dictionary<string, string> captured))
            {
                continue;
            }

            int totalScore = (pathScore * 10) + (exactMethod ? 5 : 1);
            if (totalScore > bestScore)
            {
                bestScore = totalScore;
                bestRoute = route;
                bestParams = captured;
            }
        }

        return (bestRoute, bestParams);
    }

    public static bool TryMatchPathPattern(
        string pattern,
        string requestPath,
        out int matchScore,
        out Dictionary<string, string> routeParams)
    {
        routeParams = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        matchScore = 0;

        string normPattern = NormalizePath(pattern);
        string normRequest = NormalizePath(requestPath);

        if (string.Equals(normPattern, normRequest, StringComparison.OrdinalIgnoreCase))
        {
            matchScore = 1000;
            return true;
        }

        if (normPattern == "/*" || normPattern == "*")
        {
            matchScore = 10;
            return true;
        }

        string[] patternSegments = normPattern.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        string[] requestSegments = normRequest.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);

        int score = 0;
        for (int i = 0; i < patternSegments.Length; i++)
        {
            string pSeg = patternSegments[i];

            if (pSeg == "*")
            {
                // Trailing wildcard matches zero or more remaining segments.
                string remainder = i < requestSegments.Length
                    ? string.Join("/", requestSegments.Skip(i))
                    : string.Empty;
                routeParams["wildcard"] = remainder;
                matchScore = score + 5;
                return true;
            }

            if (i >= requestSegments.Length)
            {
                return false;
            }

            string rSeg = requestSegments[i];

            if (pSeg.StartsWith(':') && pSeg.Length > 1)
            {
                routeParams[pSeg[1..]] = Uri.UnescapeDataString(rSeg);
                score += 20;
                continue;
            }

            if (!string.Equals(pSeg, rSeg, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            score += 50;
        }

        if (patternSegments.Length != requestSegments.Length)
        {
            return false;
        }

        matchScore = score;
        return true;
    }

    public static string NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return "/";
        }

        string trimmed = path.Trim();
        int queryIdx = trimmed.IndexOf('?');
        if (queryIdx >= 0)
        {
            trimmed = trimmed[..queryIdx];
        }

        if (!trimmed.StartsWith('/'))
        {
            trimmed = "/" + trimmed;
        }

        if (trimmed.Length > 1 && trimmed.EndsWith('/'))
        {
            trimmed = trimmed.TrimEnd('/');
        }

        return trimmed;
    }

    public static int FindAvailableLoopbackPort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private static List<int> BuildPortCandidates(int requestedPort, bool allowFallback)
    {
        var list = new List<int>();
        if (requestedPort == 0)
        {
            list.Add(FindAvailableLoopbackPort());
            list.Add(FindAvailableLoopbackPort());
            return list;
        }

        list.Add(requestedPort);
        if (allowFallback)
        {
            for (int offset = 1; offset <= 12; offset++)
            {
                int next = requestedPort + offset;
                if (next <= 65535)
                {
                    list.Add(next);
                }
            }

            try
            {
                list.Add(FindAvailableLoopbackPort());
            }
            catch
            {
                // Ignore if ephemeral probe fails; prior candidates already queued.
            }
        }

        return list;
    }

    private async Task AcceptLoopAsync(HttpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && listener.IsListening)
        {
            HttpListenerContext? httpContext;
            try
            {
                httpContext = await listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (HttpListenerException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (InvalidOperationException)
            {
                break;
            }
            catch
            {
                if (ct.IsCancellationRequested)
                {
                    break;
                }
                continue;
            }

            // Handle each request concurrently without blocking the accept loop.
            _ = Task.Run(() => HandleRequestAsync(httpContext, ct), CancellationToken.None);
        }
    }

    private async Task HandleRequestAsync(HttpListenerContext httpContext, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        HttpListenerRequest req = httpContext.Request;
        HttpListenerResponse res = httpContext.Response;

        string method = req.HttpMethod ?? "GET";
        string path = NormalizePath(req.Url?.AbsolutePath);
        string query = req.Url?.Query ?? string.Empty;
        string remote = req.RemoteEndPoint?.ToString() ?? "127.0.0.1";

        var reqHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string? key in req.Headers.AllKeys)
        {
            if (!string.IsNullOrEmpty(key))
            {
                reqHeaders[key] = req.Headers[key] ?? string.Empty;
            }
        }

        string requestBody = string.Empty;
        if (req.HasEntityBody)
        {
            try
            {
                using var reader = new StreamReader(req.InputStream, req.ContentEncoding ?? Encoding.UTF8);
                requestBody = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                requestBody = string.Empty;
            }
        }

        // Always attach permissive CORS headers so browser / API Studio / fetch clients work seamlessly.
        ApplyCorsHeaders(res);

        (MockRouteDefinition? route, Dictionary<string, string> routeParams) = MatchRoute(method, path);

        int statusCode;
        string contentType;
        string responseBody;
        string matchedName;
        bool matched;

        if (route is not null)
        {
            matched = true;
            matchedName = route.DisplayName;
            statusCode = ClampStatusCode(route.StatusCode);
            contentType = string.IsNullOrWhiteSpace(route.ContentType)
                ? "application/json; charset=utf-8"
                : route.ContentType;
            responseBody = ApplyRouteParamSubstitutions(route.ResponseBody ?? string.Empty, routeParams);

            if (route.LatencyMs > 0)
            {
                try
                {
                    await Task.Delay(Math.Clamp(route.LatencyMs, 0, 30000), ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    SafeCloseResponse(res);
                    return;
                }
            }

            foreach (KeyValuePair<string, string> header in route.CustomHeaders)
            {
                TryAddResponseHeader(res, header.Key, header.Value);
            }
        }
        else if (string.Equals(method, "OPTIONS", StringComparison.OrdinalIgnoreCase))
        {
            matched = true;
            matchedName = "(CORS Preflight)";
            statusCode = 204;
            contentType = "text/plain; charset=utf-8";
            responseBody = string.Empty;
        }
        else
        {
            matched = false;
            matchedName = "(404 Unmatched)";
            statusCode = 404;
            contentType = "application/json; charset=utf-8";
            List<string> enabledRoutes;
            lock (_sync)
            {
                enabledRoutes = _routes
                    .Where(r => r.Enabled)
                    .Select(r => $"{r.Method.ToUpperInvariant()} {NormalizePath(r.Path)}")
                    .ToList();
            }

            responseBody = JsonSerializer.Serialize(new
            {
                error = "Not Found",
                message = $"No enabled mock route matched {method.ToUpperInvariant()} {path}",
                availableRoutes = enabledRoutes
            }, JsonOptions);
        }

        try
        {
            res.StatusCode = statusCode;
            res.ContentType = contentType;
            TryAddResponseHeader(res, "X-Powered-By", "WinUI-Toolbox-NetworkStudio");

            if (statusCode != 204 && statusCode != 304 && !string.Equals(method, "HEAD", StringComparison.OrdinalIgnoreCase))
            {
                byte[] bytes = Encoding.UTF8.GetBytes(responseBody);
                res.ContentLength64 = bytes.Length;
                if (bytes.Length > 0)
                {
                    await res.OutputStream.WriteAsync(bytes, 0, bytes.Length, ct).ConfigureAwait(false);
                }
            }
            else
            {
                res.ContentLength64 = 0;
            }
        }
        catch
        {
            // Client disconnected or server shutting down.
        }
        finally
        {
            SafeCloseResponse(res);
        }

        sw.Stop();
        Interlocked.Increment(ref _totalHits);

        var entry = new MockTrafficEntry
        {
            TimestampUtc = DateTimeOffset.UtcNow,
            Method = method.ToUpperInvariant(),
            Path = path,
            Query = query,
            RequestHeaders = reqHeaders,
            RequestBody = requestBody,
            MatchedRouteName = matchedName,
            Matched = matched,
            StatusCode = statusCode,
            ResponseContentType = contentType,
            ResponseBody = responseBody,
            ElapsedMs = sw.ElapsedMilliseconds,
            RemoteEndpoint = remote
        };

        lock (_sync)
        {
            _traffic.Insert(0, entry);
            if (_traffic.Count > MaxTrafficHistory)
            {
                _traffic.RemoveRange(MaxTrafficHistory, _traffic.Count - MaxTrafficHistory);
            }
        }

        try
        {
            RequestLogged?.Invoke(entry);
        }
        catch
        {
            // Never let UI listener errors disrupt HTTP serving.
        }

        RaiseStateChanged();
    }

    private void StopLocked()
    {
        _isRunning = false;

        try
        {
            _loopCts?.Cancel();
        }
        catch
        {
            // Ignore cancel races.
        }

        SafeCloseListener(_listener);
        _listener = null;

        try
        {
            _loopCts?.Dispose();
        }
        catch
        {
            // Ignore dispose races.
        }
        finally
        {
            _loopCts = null;
            _acceptLoopTask = null;
        }
    }

    private static void SafeCloseListener(HttpListener? listener)
    {
        if (listener is null)
        {
            return;
        }

        try
        {
            if (listener.IsListening)
            {
                listener.Stop();
            }
        }
        catch
        {
            // Ignore stop races.
        }

        try
        {
            listener.Close();
        }
        catch
        {
            try
            {
                listener.Abort();
            }
            catch
            {
                // Best effort cleanup.
            }
        }
    }

    private static void SafeCloseResponse(HttpListenerResponse response)
    {
        try
        {
            response.OutputStream.Close();
        }
        catch
        {
            // Ignore stream close errors.
        }

        try
        {
            response.Close();
        }
        catch
        {
            // Ignore response close errors.
        }
    }

    private static void ApplyCorsHeaders(HttpListenerResponse response)
    {
        TryAddResponseHeader(response, "Access-Control-Allow-Origin", "*");
        TryAddResponseHeader(response, "Access-Control-Allow-Methods", "GET, POST, PUT, PATCH, DELETE, OPTIONS, HEAD");
        TryAddResponseHeader(response, "Access-Control-Allow-Headers", "*");
        TryAddResponseHeader(response, "Access-Control-Max-Age", "86400");
    }

    private static void TryAddResponseHeader(HttpListenerResponse response, string name, string value)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        string trimmedName = name.Trim();
        if (string.Equals(trimmedName, "Content-Type", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmedName, "Content-Length", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            response.Headers[trimmedName] = value ?? string.Empty;
        }
        catch
        {
            // Ignore restricted header names.
        }
    }

    private static string ApplyRouteParamSubstitutions(string body, Dictionary<string, string> routeParams)
    {
        if (string.IsNullOrEmpty(body) || routeParams.Count == 0)
        {
            return body;
        }

        return Regex.Replace(body, @"\{\{([A-Za-z0-9_]+)\}\}", match =>
        {
            string key = match.Groups[1].Value;
            return routeParams.TryGetValue(key, out string? val) ? val : match.Value;
        });
    }

    private static int ClampStatusCode(int statusCode)
    {
        return statusCode is >= 100 and <= 599 ? statusCode : 200;
    }

    private static MockRouteDefinition NormalizeRoute(MockRouteDefinition route)
    {
        MockRouteDefinition clone = route.Clone();
        clone.Id = string.IsNullOrWhiteSpace(clone.Id) ? Guid.NewGuid().ToString("N")[..8] : clone.Id.Trim();
        clone.Method = string.IsNullOrWhiteSpace(clone.Method) ? "GET" : clone.Method.Trim().ToUpperInvariant();
        clone.Path = NormalizePath(clone.Path);
        clone.StatusCode = ClampStatusCode(clone.StatusCode);
        clone.LatencyMs = Math.Clamp(clone.LatencyMs, 0, 30000);
        clone.ContentType = string.IsNullOrWhiteSpace(clone.ContentType)
            ? "application/json; charset=utf-8"
            : clone.ContentType.Trim();
        return clone;
    }

    private void RaiseStateChanged()
    {
        try
        {
            StateChanged?.Invoke();
        }
        catch
        {
            // Never propagate subscriber exceptions.
        }
    }
}
