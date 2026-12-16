using System;
using System.Collections.Generic;
using System.Linq;

namespace Toolbox.Extension.RealtimeApi.Core;

public enum RealtimeMode
{
    WebSocket,
    Sse,
    GraphQl
}

public sealed record RealtimePreset(
    string Id,
    string Name,
    string Description,
    RealtimeMode Mode,
    string EndpointUrl,
    string HeadersText,
    string PayloadOrQuery,
    string VariablesJson = "{}");

public sealed record SavedEndpointItem(
    string Id,
    string Name,
    RealtimeMode Mode,
    string EndpointUrl,
    string HeadersText,
    DateTimeOffset LastUsedUtc);

public static class RealtimePresets
{
    public static IReadOnlyList<RealtimePreset> GetBuiltInPresets() =>
    [
        new RealtimePreset(
            Id: "ws-loopback",
            Name: "Loopback WS Echo",
            Description: "Local offline WebSocket echo server (auto-started on demand)",
            Mode: RealtimeMode.WebSocket,
            EndpointUrl: "ws://127.0.0.1:0/ws",
            HeadersText: "X-Client: WinUI-Toolbox",
            PayloadOrQuery: "{\n  \"type\": \"ping\",\n  \"message\": \"Hello from WinUI Toolbox!\",\n  \"timestamp\": 1700000000\n}"),

        new RealtimePreset(
            Id: "ws-postman-echo",
            Name: "Postman WS Echo",
            Description: "Public wss://ws.postman-echo.com/raw echo endpoint",
            Mode: RealtimeMode.WebSocket,
            EndpointUrl: "wss://ws.postman-echo.com/raw",
            HeadersText: "",
            PayloadOrQuery: "{\n  \"event\": \"telemetry\",\n  \"service\": \"realtime-studio\",\n  \"ok\": true\n}"),

        new RealtimePreset(
            Id: "sse-loopback",
            Name: "Loopback SSE Stream",
            Description: "Local offline text/event-stream with multi-line data & keepalives",
            Mode: RealtimeMode.Sse,
            EndpointUrl: "http://127.0.0.1:0/sse",
            HeadersText: "Accept: text/event-stream",
            PayloadOrQuery: ""),

        new RealtimePreset(
            Id: "gql-loopback",
            Name: "Loopback GraphQL",
            Description: "Local offline GraphQL endpoint with schema introspection",
            Mode: RealtimeMode.GraphQl,
            EndpointUrl: "http://127.0.0.1:0/graphql",
            HeadersText: "",
            PayloadOrQuery: "query HelloWorld($name: String) {\n  hello(name: $name)\n  serverTime\n  stats {\n    activeConnections\n    uptimeSeconds\n  }\n}",
            VariablesJson: "{\n  \"name\": \"WinUI Toolbox\"\n}"),

        new RealtimePreset(
            Id: "gql-countries",
            Name: "Countries GraphQL API",
            Description: "Public TrevorBlades Countries GraphQL endpoint",
            Mode: RealtimeMode.GraphQl,
            EndpointUrl: "https://countries.trevorblades.com/graphql",
            HeadersText: "",
            PayloadOrQuery: "query GetCountry($code: ID!) {\n  country(code: $code) {\n    code\n    name\n    capital\n    currency\n    emoji\n    languages {\n      code\n      name\n    }\n  }\n}",
            VariablesJson: "{\n  \"code\": \"US\"\n}")
    ];

    public static RealtimePreset? FindById(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        return GetBuiltInPresets().FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    public static Dictionary<string, string> ParseHeadersText(string? headersText)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(headersText))
        {
            return result;
        }

        string[] lines = headersText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        foreach (string rawLine in lines)
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith("//", StringComparison.Ordinal))
            {
                continue;
            }

            int colon = line.IndexOf(':');
            if (colon <= 0)
            {
                continue;
            }

            string key = line[..colon].Trim();
            string val = line[(colon + 1)..].Trim();
            if (key.Length > 0)
            {
                result[key] = val;
            }
        }

        return result;
    }
}
