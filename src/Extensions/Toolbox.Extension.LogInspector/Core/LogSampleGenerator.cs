using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Toolbox.Extension.LogInspector.Core;

/// <summary>
/// Generates a realistic 120-entry multi-service microservices log stream across a 30-minute window
/// featuring JSONL, bracketed plain-text logs, multi-line .NET stack traces, Apache access logs,
/// two distinct error bursts (Redis cache failover &amp; DB connection-pool exhaustion), realistic
/// latencies, and shared correlation IDs across <c>api-gateway</c>, <c>auth-service</c>,
/// <c>billing-worker</c>, <c>db-pool</c>, and <c>cache-node</c>.
/// </summary>
public static class LogSampleGenerator
{
    public const int SampleEntryCount = 120;

    private static readonly string[] Services =
    [
        "api-gateway",
        "auth-service",
        "billing-worker",
        "db-pool",
        "cache-node"
    ];

    private static readonly string[] CorrelationIds =
    [
        "corr-ord-8472",
        "corr-pay-9104",
        "corr-auth-3319",
        "corr-chk-5521",
        "corr-sub-7048",
        "corr-inv-2190",
        "corr-ref-6612",
        "corr-usr-4480"
    ];

    /// <summary>
    /// Builds the 120-entry sample microservices log stream ending at <paramref name="endTimeUtc"/>
    /// (defaults to current UTC time rounded to the second).
    /// </summary>
    public static string GenerateMicroservicesLog(DateTimeOffset? endTimeUtc = null)
    {
        DateTimeOffset end = (endTimeUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();
        end = new DateTimeOffset(end.Year, end.Month, end.Day, end.Hour, end.Minute, end.Second, TimeSpan.Zero);
        DateTimeOffset start = end.AddMinutes(-30);

        var rng = new Random(20261128);
        var sb = new StringBuilder(32_768);

        for (int i = 0; i < SampleEntryCount; i++)
        {
            // Spread 120 entries cleanly across the 30-minute window (every ~15s with small jitter)
            double progress = i / (double)(SampleEntryCount - 1);
            double secondsOffset = progress * 1800.0 + (rng.NextDouble() * 4.0 - 2.0);
            secondsOffset = Math.Clamp(secondsOffset, 0, 1800);
            DateTimeOffset ts = start.AddSeconds(secondsOffset);

            // Inject two realistic incident bursts + correlated end-to-end request traces:
            // Burst 1 (entries 38..49, ~min 10-12): cache-node Redis primary failover -> auth latency spike
            // Burst 2 (entries 82..97, ~min 21-24): db-pool exhaustion cascade across billing-worker & api-gateway
            if (TryEmitIncidentEntry(sb, i, ts))
            {
                continue;
            }

            if (TryEmitCorrelatedTraceEntry(sb, i, ts))
            {
                continue;
            }

            // Mix of JSONL (~75%), plain-text bracketed logs (~15%), and NCSA access logs (~10%)
            if (i % 11 == 5)
            {
                EmitAccessLogLine(sb, i, ts, rng);
            }
            else if (i % 8 == 3)
            {
                EmitPlainTextNormalLine(sb, i, ts, rng);
            }
            else
            {
                EmitJsonNormalLine(sb, i, ts, rng);
            }
        }

        return sb.ToString();
    }

    private static bool TryEmitIncidentEntry(StringBuilder sb, int index, DateTimeOffset ts)
    {
        // --- Burst 1: Redis cache-node failover (min 10..12) ---
        switch (index)
        {
            case 38:
                AppendJson(sb, ts, "WARN", "cache-node", "Redis primary heartbeat delayed 1200ms on shard-02", "corr-auth-3319", 1204.2,
                    new() { ["shard"] = "shard-02", ["node"] = "redis-eu-02", ["missesPerSec"] = 418 });
                return true;
            case 39:
                AppendJson(sb, ts, "ERROR", "cache-node", "Connection reset by Redis primary redis-eu-02:6379 — initiating sentinel failover", "corr-auth-3319", 2501.8,
                    new() { ["shard"] = "shard-02", ["sentinelQuorum"] = "3/3" },
                    exception: "StackExchange.Redis.RedisConnectionException: SocketFailure on redis-eu-02:6379/Interactive\n   at StackExchange.Redis.ConnectionMultiplexer.ExecuteSyncImpl[T](Message message)\n   at CacheNode.Cluster.ShardClient.GetSessionAsync(String key)");
                return true;
            case 40:
                AppendPlain(sb, ts, "WARN", "auth-service", "Session cache miss fallback to primary DB correlationId=corr-auth-3319 latencyMs=342.5 userId=usr_9412");
                return true;
            case 41:
                AppendJson(sb, ts, "ERROR", "auth-service", "JWT keyset lookup timed out against cache-node during failover", "corr-auth-3319", 1845.0,
                    new() { ["jwksKid"] = "key-2026-q4", ["retryAttempt"] = 2 },
                    exception: "System.TimeoutException: Cache read exceeded 1500ms budget\n   at AuthService.Tokens.JwksCache.FetchSigningKeyAsync(String kid)\n   at AuthService.Middleware.JwtValidator.ValidateAsync(String token)");
                return true;
            case 42:
                AppendAccess(sb, ts, "10.0.4.18", "POST", "/api/v2/auth/refresh", 503, 214, 1890.4, "corr-auth-3319");
                return true;
            case 43:
                AppendJson(sb, ts, "WARN", "api-gateway", "Upstream auth-service degraded (p95=1845ms); opening soft circuit breaker", "corr-auth-3319", 1892.1,
                    new() { ["upstream"] = "auth-service", ["circuitState"] = "half-open", ["errorBurst"] = 4 });
                return true;
            case 44:
                AppendJson(sb, ts, "ERROR", "cache-node", "Replica promotion lag detected while syncing 18,420 keys", "corr-usr-4480", 980.6,
                    new() { ["shard"] = "shard-02", ["promotedNode"] = "redis-eu-03", ["lagBytes"] = 4194304 });
                return true;
            case 45:
                AppendJson(sb, ts, "INFO", "cache-node", "Sentinel failover completed: redis-eu-03 promoted to primary for shard-02", "corr-auth-3319", 64.3,
                    new() { ["shard"] = "shard-02", ["newPrimary"] = "redis-eu-03", ["downtimeMs"] = 14200 });
                return true;
            case 46:
                AppendJson(sb, ts, "INFO", "auth-service", "Cache connectivity restored; session hit ratio recovering (94.2%)", "corr-usr-4480", 29.8,
                    new() { ["hitRatio"] = 0.942, ["activeSessions"] = 12840 });
                return true;

            // --- Burst 2: DB Connection Pool Exhaustion Cascade (min 21..24) ---
            case 82:
                AppendJson(sb, ts, "WARN", "db-pool", "PostgreSQL pool utilization at 92% (46/50 active connections)", "corr-pay-9104", 285.4,
                    new() { ["poolActive"] = 46, ["poolMax"] = 50, ["waitingQueries"] = 7, ["database"] = "billing_prod" });
                return true;
            case 83:
                AppendJson(sb, ts, "WARN", "billing-worker", "Invoice settlement query slow on ledger_entries table", "corr-pay-9104", 948.7,
                    new() { ["invoiceId"] = "INV-2026-88412", ["amountUsd"] = 499.00, ["rowsScanned"] = 482100 });
                return true;
            case 84:
                AppendJson(sb, ts, "ERROR", "db-pool", "Connection pool exhausted: timeout acquiring connection after 3000ms (50/50 active)", "corr-pay-9104", 3004.1,
                    new() { ["poolActive"] = 50, ["poolMax"] = 50, ["waitingQueries"] = 29, ["database"] = "billing_prod" },
                    exception: "Npgsql.NpgsqlException: The connection pool has been exhausted, either raise 'Max Pool Size' or close leaked connections.\n   at Npgsql.PoolingDataSource.Get(NpgsqlConnection conn, NpgsqlTimeout timeout)\n   at Billing.Storage.LedgerRepository.CommitChargeAsync(Guid chargeId)");
                return true;
            case 85:
                // Plain-text error with REAL multi-line .NET stack trace continuation lines!
                AppendPlainWithStackTrace(
                    sb,
                    ts,
                    "ERROR",
                    "billing-worker",
                    "Payment capture failed for invoice INV-2026-88412 correlationId=corr-pay-9104 latencyMs=3042.8 attempt=3",
                    [
                        "System.InvalidOperationException: Ledger transaction aborted due to db-pool saturation",
                        "   at BillingWorker.Payments.CaptureProcessor.ExecuteAsync(CaptureCommand cmd) in /src/BillingWorker/CaptureProcessor.cs:line 142",
                        "   at BillingWorker.Queue.MessageDispatcher.HandleAsync(Envelope env) in /src/BillingWorker/MessageDispatcher.cs:line 89",
                        "--- End of stack trace from previous location ---",
                        "   at BillingWorker.Host.WorkerLoop.RunBatchAsync(CancellationToken ct) in /src/BillingWorker/WorkerLoop.cs:line 64"
                    ]);
                return true;
            case 86:
                AppendJson(sb, ts, "ERROR", "db-pool", "Deadlock detected on table invoice_locks while rolling back tx_77419", "corr-ord-8472", 2640.5,
                    new() { ["txId"] = "tx_77419", ["table"] = "invoice_locks", ["poolActive"] = 50 },
                    exception: "Npgsql.PostgresException (0x80004005): 40P01: deadlock detected\n   at Npgsql.Internal.NpgsqlConnector.ReadMessageLong()\n   at Billing.Storage.LockManager.AcquireAsync(String resourceKey)");
                return true;
            case 87:
                AppendAccess(sb, ts, "10.0.4.51", "POST", "/api/v2/billing/capture", 502, 412, 3118.0, "corr-pay-9104");
                return true;
            case 88:
                AppendJson(sb, ts, "FATAL", "billing-worker", "Circuit breaker TRIPPED after 5 consecutive DB pool failures — pausing queue consumer for 30s", "corr-pay-9104", 3125.9,
                    new() { ["circuitState"] = "open", ["consecutiveFailures"] = 5, ["deadLetterCount"] = 14, ["pod"] = "billing-worker-7c9d" },
                    exception: "Polly.CircuitBreaker.BrokenCircuitException: The circuit is now open and is not allowing calls.\n   at BillingWorker.Resilience.DbCircuitPolicy.ExecuteAsync(Func`1 action)\n   at BillingWorker.Host.WorkerLoop.ConsumeAsync(CancellationToken ct)");
                return true;
            case 89:
                AppendJson(sb, ts, "ERROR", "api-gateway", "Upstream billing-worker returned 502 Bad Gateway on /api/v2/billing/capture", "corr-pay-9104", 3134.2,
                    new() { ["route"] = "/api/v2/billing/capture", ["httpStatus"] = 502, ["region"] = "us-east-1" });
                return true;
            case 90:
                AppendPlainWithStackTrace(
                    sb,
                    ts,
                    "ERROR",
                    "api-gateway",
                    "Request pipeline aborted on /api/v2/orders/checkout correlationId=corr-ord-8472 latencyMs=2780.4",
                    [
                        "System.Net.Http.HttpRequestException: Upstream billing-worker returned 503 Service Unavailable",
                        "   at ApiGateway.Proxy.UpstreamForwarder.ForwardAsync(HttpContext ctx) in /src/Gateway/UpstreamForwarder.cs:line 211",
                        "   at ApiGateway.Middleware.TelemetryMiddleware.InvokeAsync(HttpContext ctx) in /src/Gateway/TelemetryMiddleware.cs:line 54"
                    ]);
                return true;
            case 91:
                AppendJson(sb, ts, "ERROR", "db-pool", "Terminated 6 idle-in-transaction connections older than 45s to relieve pool pressure", "corr-ord-8472", 412.6,
                    new() { ["terminatedCount"] = 6, ["poolActive"] = 44, ["poolMax"] = 50 });
                return true;
            case 92:
                AppendAccess(sb, ts, "10.0.4.51", "POST", "/api/v2/orders/checkout", 503, 289, 2795.2, "corr-ord-8472");
                return true;
            case 93:
                AppendJson(sb, ts, "WARN", "billing-worker", "Re-enqueued 14 messages from retry buffer; probing DB pool health", "corr-pay-9104", 198.4,
                    new() { ["circuitState"] = "half-open", ["requeued"] = 14 });
                return true;
            case 94:
                AppendJson(sb, ts, "INFO", "db-pool", "Pool utilization dropped to 42% (21/50 active); average query time 18.4ms", "corr-pay-9104", 18.4,
                    new() { ["poolActive"] = 21, ["poolMax"] = 50, ["waitingQueries"] = 0 });
                return true;
            case 95:
                AppendJson(sb, ts, "INFO", "billing-worker", "Circuit breaker CLOSED; settled retried invoice INV-2026-88412 successfully", "corr-pay-9104", 62.1,
                    new() { ["invoiceId"] = "INV-2026-88412", ["circuitState"] = "closed", ["retrySuccess"] = true });
                return true;
            case 96:
                AppendJson(sb, ts, "INFO", "api-gateway", "Recovered upstream billing-worker healthy across all 3 availability zones", "corr-ord-8472", 24.7,
                    new() { ["upstream"] = "billing-worker", ["healthyInstances"] = 3 });
                return true;
        }

        return false;
    }

    private static bool TryEmitCorrelatedTraceEntry(StringBuilder sb, int index, DateTimeOffset ts)
    {
        // End-to-end clean checkout trace: corr-chk-5521 across all 5 services (entries 14..18)
        switch (index)
        {
            case 14:
                AppendJson(sb, ts, "INFO", "api-gateway", "Incoming POST /api/v2/checkout from web-spa", "corr-chk-5521", 8.2,
                    new() { ["http.method"] = "POST", ["http.path"] = "/api/v2/checkout", ["clientIp"] = "198.51.100.42" });
                return true;
            case 15:
                AppendJson(sb, ts, "DEBUG", "auth-service", "Validated bearer JWT for tenant acme-corp (scopes: checkout:write)", "corr-chk-5521", 11.4,
                    new() { ["tenant"] = "acme-corp", ["userId"] = "usr_4421" });
                return true;
            case 16:
                AppendJson(sb, ts, "TRACE", "cache-node", "Cache HIT for pricing-rules:acme-corp (ttl=284s)", "corr-chk-5521", 2.1,
                    new() { ["cacheKey"] = "pricing-rules:acme-corp", ["hit"] = true });
                return true;
            case 17:
                AppendJson(sb, ts, "INFO", "billing-worker", "Authorized card charge $149.00 via stripe-gateway", "corr-chk-5521", 142.8,
                    new() { ["amountUsd"] = 149.00, ["provider"] = "stripe", ["cardBrand"] = "visa" });
                return true;
            case 18:
                AppendJson(sb, ts, "INFO", "db-pool", "Committed order #ORD-55211 to orders_prod (1 row affected)", "corr-chk-5521", 14.6,
                    new() { ["orderId"] = "ORD-55211", ["poolActive"] = 14 });
                return true;

            // Subscription renewal trace: corr-sub-7048 (entries 60..63)
            case 60:
                AppendJson(sb, ts, "INFO", "api-gateway", "Webhook POST /api/v2/subscriptions/renew received", "corr-sub-7048", 6.5,
                    new() { ["webhookId"] = "wh_90812", ["plan"] = "enterprise-annual" });
                return true;
            case 61:
                AppendJson(sb, ts, "WARN", "cache-node", "Evicted stale entitlement cache key ent:sub_7048 after schema version bump", "corr-sub-7048", 19.3,
                    new() { ["cacheKey"] = "ent:sub_7048", ["evictionReason"] = "version-mismatch" });
                return true;
            case 62:
                AppendJson(sb, ts, "INFO", "billing-worker", "Generated renewal invoice INV-2026-70480 ($2,400.00)", "corr-sub-7048", 88.4,
                    new() { ["invoiceId"] = "INV-2026-70480", ["amountUsd"] = 2400.00 });
                return true;
            case 63:
                AppendJson(sb, ts, "INFO", "db-pool", "Updated subscription_period_end for tenant globex-inc", "corr-sub-7048", 16.9,
                    new() { ["tenant"] = "globex-inc", ["poolActive"] = 19 });
                return true;
        }

        return false;
    }

    private static void EmitJsonNormalLine(StringBuilder sb, int index, DateTimeOffset ts, Random rng)
    {
        string service = Services[index % Services.Length];
        string corr = CorrelationIds[index % CorrelationIds.Length];

        (string level, string msg, double latency, Dictionary<string, object?> extra) = service switch
        {
            "api-gateway" => index % 17 == 0
                ? ("WARN", "Rate limit approaching 85% threshold for client key pk_live_881a", 34.0 + rng.Next(5, 40),
                    new Dictionary<string, object?> { ["clientKey"] = "pk_live_881a", ["rpm"] = 852, ["limit"] = 1000 })
                : ("INFO", $"Handled GET /api/v2/catalog/items?page={(index % 5) + 1} with 200 OK", Math.Round(12.0 + rng.NextDouble() * 48.0, 1),
                    new Dictionary<string, object?> { ["http.method"] = "GET", ["http.status"] = 200, ["region"] = index % 2 == 0 ? "us-east-1" : "eu-west-1" }),

            "auth-service" => index % 19 == 0
                ? ("WARN", "Rejected expired refresh token for session sess_3912; prompting re-auth", Math.Round(18.0 + rng.NextDouble() * 25.0, 1),
                    new Dictionary<string, object?> { ["reason"] = "token_expired", ["ip"] = "203.0.113.19" })
                : index % 7 == 0
                    ? ("DEBUG", "Verified OIDC token signature from in-memory JWKS ring", Math.Round(3.5 + rng.NextDouble() * 9.0, 1),
                        new Dictionary<string, object?> { ["alg"] = "RS256", ["cacheHit"] = true })
                    : ("INFO", "Issued short-lived access token (ttl=900s)", Math.Round(14.0 + rng.NextDouble() * 30.0, 1),
                        new Dictionary<string, object?> { ["grantType"] = "refresh_token", ["mfa"] = true }),

            "billing-worker" => index % 13 == 0
                ? ("DEBUG", $"Processed settlement batch #{4100 + index} (25 ledger entries)", Math.Round(55.0 + rng.NextDouble() * 95.0, 1),
                    new Dictionary<string, object?> { ["batchSize"] = 25, ["currency"] = "USD" })
                : ("INFO", $"Reconciled payment event evt_{70000 + index} cleanly", Math.Round(42.0 + rng.NextDouble() * 110.0, 1),
                    new Dictionary<string, object?> { ["queue"] = "billing.events", ["pod"] = "billing-worker-4a1f" }),

            "db-pool" => index % 15 == 0
                ? ("TRACE", "Health ping SELECT 1 succeeded on primary replica", Math.Round(1.2 + rng.NextDouble() * 3.5, 1),
                    new Dictionary<string, object?> { ["poolActive"] = 12 + (index % 14), ["poolMax"] = 50 })
                : ("INFO", $"Executed prepared statement sp_fetch_account_summary ({10 + (index % 18)}/50 pool active)", Math.Round(8.0 + rng.NextDouble() * 38.0, 1),
                    new Dictionary<string, object?> { ["poolActive"] = 10 + (index % 18), ["poolMax"] = 50, ["database"] = "billing_prod" }),

            _ => index % 9 == 0
                ? ("TRACE", $"Background LRU sweep inspected 2,048 keys on shard-0{(index % 3) + 1}", Math.Round(0.9 + rng.NextDouble() * 2.8, 1),
                    new Dictionary<string, object?> { ["shard"] = $"shard-0{(index % 3) + 1}", ["memoryPct"] = 61 + (index % 12) })
                : ("INFO", $"Cache pipeline GET/SET batch completed (hitRatio=0.97)", Math.Round(1.8 + rng.NextDouble() * 6.5, 1),
                    new Dictionary<string, object?> { ["shard"] = $"shard-0{(index % 3) + 1}", ["hitRatio"] = 0.97 })
        };

        AppendJson(sb, ts, level, service, msg, corr, latency, extra);
    }

    private static void EmitPlainTextNormalLine(StringBuilder sb, int index, DateTimeOffset ts, Random rng)
    {
        string service = Services[(index + 1) % Services.Length];
        string corr = CorrelationIds[(index + 2) % CorrelationIds.Length];
        double latency = Math.Round(15.0 + rng.NextDouble() * 85.0, 1);

        string level = index % 24 == 3 ? "WARN" : index % 16 == 3 ? "DEBUG" : "INFO";
        string msg = level switch
        {
            "WARN" => $"Slow downstream response detected on worker thread #{(index % 8) + 1} correlationId={corr} latencyMs={latency.ToString("0.0", CultureInfo.InvariantCulture)}",
            "DEBUG" => $"Telemetry flush pushed 128 spans to OTLP collector correlationId={corr} latencyMs={latency.ToString("0.0", CultureInfo.InvariantCulture)}",
            _ => $"Heartbeat OK — active workers={(index % 6) + 4} correlationId={corr} latencyMs={latency.ToString("0.0", CultureInfo.InvariantCulture)}"
        };

        AppendPlain(sb, ts, level, service, msg);
    }

    private static void EmitAccessLogLine(StringBuilder sb, int index, DateTimeOffset ts, Random rng)
    {
        string corr = CorrelationIds[index % CorrelationIds.Length];
        int status = index % 33 == 5 ? 429 : index % 22 == 5 ? 404 : 200;
        string method = index % 2 == 0 ? "GET" : "POST";
        string path = status switch
        {
            429 => "/api/v2/search?q=invoices",
            404 => "/api/v2/orders/ORD-missing",
            _ => method == "GET" ? "/api/v2/health/ready" : "/api/v2/events/ingest"
        };
        int bytes = status == 200 ? rng.Next(420, 4800) : rng.Next(120, 320);
        double ms = Math.Round(status == 200 ? 9.0 + rng.NextDouble() * 45.0 : 28.0 + rng.NextDouble() * 90.0, 1);

        AppendAccess(sb, ts, $"10.0.4.{10 + (index % 40)}", method, path, status, bytes, ms, corr);
    }

    private static void AppendJson(
        StringBuilder sb,
        DateTimeOffset ts,
        string level,
        string service,
        string message,
        string correlationId,
        double latencyMs,
        Dictionary<string, object?>? extra = null,
        string? exception = null)
    {
        var payload = new Dictionary<string, object?>
        {
            ["timestamp"] = ts.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
            ["level"] = level,
            ["service"] = service,
            ["message"] = message,
            ["correlationId"] = correlationId,
            ["latencyMs"] = Math.Round(latencyMs, 1)
        };

        if (extra is not null)
        {
            foreach (KeyValuePair<string, object?> kvp in extra)
            {
                payload[kvp.Key] = kvp.Value;
            }
        }

        if (!string.IsNullOrEmpty(exception))
        {
            payload["exception"] = exception;
        }

        sb.AppendLine(JsonSerializer.Serialize(payload));
    }

    private static void AppendPlain(StringBuilder sb, DateTimeOffset ts, string level, string service, string message)
    {
        sb.Append(ts.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture))
          .Append(" [").Append(level).Append("] [").Append(service).Append("] ")
          .AppendLine(message);
    }

    private static void AppendPlainWithStackTrace(
        StringBuilder sb,
        DateTimeOffset ts,
        string level,
        string service,
        string message,
        string[] stackLines)
    {
        AppendPlain(sb, ts, level, service, message);
        foreach (string line in stackLines)
        {
            sb.AppendLine(line);
        }
    }

    private static void AppendAccess(
        StringBuilder sb,
        DateTimeOffset ts,
        string ip,
        string method,
        string path,
        int status,
        int bytes,
        double latencyMs,
        string correlationId)
    {
        string ncsaTs = ts.ToString("dd/MMM/yyyy:HH:mm:ss +0000", CultureInfo.InvariantCulture);
        sb.Append(ip)
          .Append(" - - [").Append(ncsaTs).Append("] \"")
          .Append(method).Append(' ').Append(path).Append(" HTTP/1.1\" ")
          .Append(status).Append(' ').Append(bytes)
          .Append(" \"-\" \"WinUIToolbox-Probe/2.0\" ")
          .Append(latencyMs.ToString("0.0", CultureInfo.InvariantCulture)).Append("ms correlationId=")
          .AppendLine(correlationId);
    }
}
