using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Toolbox.Extension.RealtimeApi.Core;

/// <summary>
/// Pure .NET BCL GraphQL client supporting query/mutation execution, JSON variable
/// validation/formatting, and standard <c>__schema</c> introspection parsing.
/// </summary>
public sealed class GraphQlClientService : IDisposable
{
    public const string StandardIntrospectionQuery = """
        query IntrospectionQuery {
          __schema {
            queryType { name }
            mutationType { name }
            subscriptionType { name }
            types {
              kind
              name
              description
              fields(includeDeprecated: true) {
                name
                description
                args {
                  name
                  description
                  defaultValue
                  type { ...TypeRef }
                }
                type { ...TypeRef }
              }
            }
          }
        }

        fragment TypeRef on __Type {
          kind
          name
          ofType {
            kind
            name
            ofType {
              kind
              name
              ofType {
                kind
                name
                ofType {
                  kind
                  name
                }
              }
            }
          }
        }
        """;

    private readonly HttpClient _httpClient;
    private bool _disposed;

    public GraphQlClientService()
    {
        _httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(30)
        };
    }

    public static (bool IsValid, string FormattedOrRaw, string? Error) FormatAndValidateVariables(string? rawJson)
    {
        if (string.IsNullOrWhiteSpace(rawJson))
        {
            return (true, "{}", null);
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(rawJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return (false, rawJson, "GraphQL variables must be a JSON object ({ ... }).");
            }

            string formatted = JsonSerializer.Serialize(doc.RootElement, new JsonSerializerOptions
            {
                WriteIndented = true
            });
            return (true, formatted, null);
        }
        catch (JsonException ex)
        {
            return (false, rawJson, $"Invalid JSON variables: {ex.Message}");
        }
    }

    public async Task<GraphQlResponse> ExecuteAsync(
        GraphQlRequest request,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.EndpointUrl))
        {
            throw new ArgumentException("GraphQL endpoint URL is required.", nameof(request));
        }

        if (!Uri.TryCreate(request.EndpointUrl.Trim(), UriKind.Absolute, out Uri? uri) ||
            (!string.Equals(uri.Scheme, "http", StringComparison.OrdinalIgnoreCase) &&
             !string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException("GraphQL endpoint must use http:// or https:// scheme.", nameof(request));
        }

        var (varsValid, _, varsError) = FormatAndValidateVariables(request.VariablesJson);
        if (!varsValid)
        {
            return new GraphQlResponse(false, 0, 0, string.Empty, string.Empty, true, varsError);
        }

        object? variablesObj = null;
        if (!string.IsNullOrWhiteSpace(request.VariablesJson))
        {
            variablesObj = JsonSerializer.Deserialize<JsonElement>(request.VariablesJson);
        }

        var payload = new Dictionary<string, object?>
        {
            ["query"] = request.Query ?? string.Empty
        };

        if (variablesObj is not null)
        {
            payload["variables"] = variablesObj;
        }

        if (!string.IsNullOrWhiteSpace(request.OperationName))
        {
            payload["operationName"] = request.OperationName.Trim();
        }

        string jsonBody = JsonSerializer.Serialize(payload);
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = new StringContent(jsonBody, Encoding.UTF8, "application/json")
        };
        httpRequest.Headers.TryAddWithoutValidation("Accept", "application/json");

        if (request.Headers is not null)
        {
            foreach (KeyValuePair<string, string> kvp in request.Headers)
            {
                if (!string.IsNullOrWhiteSpace(kvp.Key) &&
                    !string.Equals(kvp.Key, "Content-Type", StringComparison.OrdinalIgnoreCase))
                {
                    httpRequest.Headers.TryAddWithoutValidation(kvp.Key.Trim(), kvp.Value ?? string.Empty);
                }
            }
        }

        var sw = Stopwatch.StartNew();
        try
        {
            using HttpResponseMessage httpResponse = await _httpClient.SendAsync(httpRequest, cancellationToken)
                .ConfigureAwait(false);
            string raw = await httpResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            sw.Stop();

            string formatted = TryPrettyPrintJson(raw);
            bool hasErrors = DetectGraphQlErrors(raw);
            bool success = httpResponse.IsSuccessStatusCode && !hasErrors;

            return new GraphQlResponse(
                success,
                (int)httpResponse.StatusCode,
                sw.ElapsedMilliseconds,
                raw,
                formatted,
                hasErrors,
                httpResponse.IsSuccessStatusCode ? null : $"HTTP {(int)httpResponse.StatusCode} {httpResponse.ReasonPhrase}");
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new GraphQlResponse(false, 0, sw.ElapsedMilliseconds, string.Empty, string.Empty, true, ex.Message);
        }
    }

    public async Task<(GraphQlSchemaSummary? Schema, GraphQlResponse Response)> IntrospectAsync(
        string endpointUrl,
        IReadOnlyDictionary<string, string>? headers = null,
        CancellationToken cancellationToken = default)
    {
        GraphQlResponse response = await ExecuteAsync(
            new GraphQlRequest(endpointUrl, StandardIntrospectionQuery, null, "IntrospectionQuery", headers),
            cancellationToken).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(response.RawBody))
        {
            return (null, response);
        }

        try
        {
            GraphQlSchemaSummary? schema = ParseIntrospectionJson(response.RawBody);
            return (schema, response);
        }
        catch (Exception ex)
        {
            var errResponse = response with
            {
                IsSuccess = false,
                ErrorMessage = $"Introspection parse failed: {ex.Message}"
            };
            return (null, errResponse);
        }
    }

    public static GraphQlSchemaSummary ParseIntrospectionJson(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;

        if (!root.TryGetProperty("data", out JsonElement dataEl) ||
            !dataEl.TryGetProperty("__schema", out JsonElement schemaEl))
        {
            throw new InvalidOperationException("Response does not contain data.__schema.");
        }

        string? queryType = TryGetTypeName(schemaEl, "queryType");
        string? mutationType = TryGetTypeName(schemaEl, "mutationType");
        string? subscriptionType = TryGetTypeName(schemaEl, "subscriptionType");

        var types = new List<GraphQlTypeSummary>();
        var queries = new List<GraphQlFieldSummary>();
        var mutations = new List<GraphQlFieldSummary>();
        var subscriptions = new List<GraphQlFieldSummary>();

        if (schemaEl.TryGetProperty("types", out JsonElement typesEl) && typesEl.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement typeEl in typesEl.EnumerateArray())
            {
                string name = GetString(typeEl, "name") ?? string.Empty;
                if (string.IsNullOrEmpty(name) || name.StartsWith("__", StringComparison.Ordinal))
                {
                    continue;
                }

                string kind = GetString(typeEl, "kind") ?? "OBJECT";
                string? desc = GetString(typeEl, "description");
                List<GraphQlFieldSummary> fields = ParseFields(typeEl);

                if (string.Equals(name, queryType, StringComparison.Ordinal))
                {
                    queries.AddRange(fields);
                }
                else if (string.Equals(name, mutationType, StringComparison.Ordinal))
                {
                    mutations.AddRange(fields);
                }
                else if (string.Equals(name, subscriptionType, StringComparison.Ordinal))
                {
                    subscriptions.AddRange(fields);
                }

                types.Add(new GraphQlTypeSummary(name, kind, desc, fields));
            }
        }

        return new GraphQlSchemaSummary(
            queryType,
            mutationType,
            subscriptionType,
            queries,
            mutations,
            subscriptions,
            types.OrderBy(t => t.Name, StringComparer.Ordinal).ToList());
    }

    private static List<GraphQlFieldSummary> ParseFields(JsonElement typeEl)
    {
        var result = new List<GraphQlFieldSummary>();
        if (!typeEl.TryGetProperty("fields", out JsonElement fieldsEl) || fieldsEl.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        foreach (JsonElement fieldEl in fieldsEl.EnumerateArray())
        {
            string name = GetString(fieldEl, "name") ?? string.Empty;
            string? desc = GetString(fieldEl, "description");
            string returnType = fieldEl.TryGetProperty("type", out JsonElement typeRef)
                ? FormatTypeRef(typeRef)
                : "Unknown";

            var args = new List<GraphQlArgSummary>();
            if (fieldEl.TryGetProperty("args", out JsonElement argsEl) && argsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement argEl in argsEl.EnumerateArray())
                {
                    string argName = GetString(argEl, "name") ?? string.Empty;
                    string? argDesc = GetString(argEl, "description");
                    string? defaultVal = GetString(argEl, "defaultValue");
                    string argType = argEl.TryGetProperty("type", out JsonElement argTypeRef)
                        ? FormatTypeRef(argTypeRef)
                        : "Unknown";
                    args.Add(new GraphQlArgSummary(argName, argType, defaultVal, argDesc));
                }
            }

            result.Add(new GraphQlFieldSummary(name, returnType, desc, args));
        }

        return result;
    }

    private static string FormatTypeRef(JsonElement typeRef)
    {
        if (typeRef.ValueKind != JsonValueKind.Object)
        {
            return "Unknown";
        }

        string kind = GetString(typeRef, "kind") ?? string.Empty;
        string? name = GetString(typeRef, "name");

        if (string.Equals(kind, "NON_NULL", StringComparison.Ordinal) &&
            typeRef.TryGetProperty("ofType", out JsonElement innerNonNull))
        {
            return FormatTypeRef(innerNonNull) + "!";
        }

        if (string.Equals(kind, "LIST", StringComparison.Ordinal) &&
            typeRef.TryGetProperty("ofType", out JsonElement innerList))
        {
            return "[" + FormatTypeRef(innerList) + "]";
        }

        return name ?? kind;
    }

    private static string? TryGetTypeName(JsonElement schemaEl, string propName)
    {
        if (schemaEl.TryGetProperty(propName, out JsonElement typeObj) &&
            typeObj.ValueKind == JsonValueKind.Object)
        {
            return GetString(typeObj, "name");
        }

        return null;
    }

    private static string? GetString(JsonElement obj, string propName)
    {
        if (obj.TryGetProperty(propName, out JsonElement val) && val.ValueKind == JsonValueKind.String)
        {
            return val.GetString();
        }

        return null;
    }

    private static bool DetectGraphQlErrors(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(raw);
            return doc.RootElement.ValueKind == JsonValueKind.Object &&
                   doc.RootElement.TryGetProperty("errors", out JsonElement errors) &&
                   errors.ValueKind == JsonValueKind.Array &&
                   errors.GetArrayLength() > 0;
        }
        catch
        {
            return false;
        }
    }

    public static string TryPrettyPrintJson(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(raw);
            return JsonSerializer.Serialize(doc.RootElement, new JsonSerializerOptions
            {
                WriteIndented = true
            });
        }
        catch
        {
            return raw;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _httpClient.Dispose();
    }
}
