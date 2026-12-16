using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Toolbox.Extension.ApiClient.Core;

public enum HttpBodyMode
{
    None = 0,
    Json = 1,
    Raw = 2,
    FormUrlEncoded = 3
}

public enum ApiAuthType
{
    None = 0,
    Bearer = 1,
    Basic = 2,
    ApiKey = 3
}

public enum ApiKeyLocation
{
    Header = 0,
    Query = 1
}

public sealed class KeyValueEntry
{
    public string Key { get; set; } = string.Empty;

    public string Value { get; set; } = string.Empty;

    public bool Enabled { get; set; } = true;

    public KeyValueEntry()
    {
    }

    public KeyValueEntry(string key, string value, bool enabled = true)
    {
        Key = key;
        Value = value;
        Enabled = enabled;
    }

    public KeyValueEntry Clone() => new(Key, Value, Enabled);
}

public sealed class AuthConfig
{
    public string BearerToken { get; set; } = string.Empty;

    public string BasicUsername { get; set; } = string.Empty;

    public string BasicPassword { get; set; } = string.Empty;

    public string ApiKeyName { get; set; } = "X-API-Key";

    public string ApiKeyValue { get; set; } = string.Empty;

    public ApiKeyLocation ApiKeyLocation { get; set; } = ApiKeyLocation.Header;

    public AuthConfig Clone() => new()
    {
        BearerToken = BearerToken,
        BasicUsername = BasicUsername,
        BasicPassword = BasicPassword,
        ApiKeyName = ApiKeyName,
        ApiKeyValue = ApiKeyValue,
        ApiKeyLocation = ApiKeyLocation
    };
}

public sealed class HttpRequestDefinition
{
    public static readonly string[] SupportedMethods =
    {
        "GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS"
    };

    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Name { get; set; } = "New Request";

    public string Description { get; set; } = string.Empty;

    public string Method { get; set; } = "GET";

    public string Url { get; set; } = string.Empty;

    public List<KeyValueEntry> QueryParams { get; set; } = new();

    public List<KeyValueEntry> Headers { get; set; } = new();

    public HttpBodyMode BodyMode { get; set; } = HttpBodyMode.None;

    public string BodyText { get; set; } = string.Empty;

    public string RawContentType { get; set; } = "text/plain";

    public List<KeyValueEntry> FormFields { get; set; } = new();

    public ApiAuthType AuthType { get; set; } = ApiAuthType.None;

    public AuthConfig AuthConfig { get; set; } = new();

    public int TimeoutSeconds { get; set; } = 30;

    public HttpRequestDefinition Clone(bool preserveId = true) => new()
    {
        Id = preserveId ? Id : Guid.NewGuid().ToString("N"),
        Name = Name,
        Description = Description,
        Method = Method,
        Url = Url,
        QueryParams = QueryParams.Select(p => p.Clone()).ToList(),
        Headers = Headers.Select(h => h.Clone()).ToList(),
        BodyMode = BodyMode,
        BodyText = BodyText,
        RawContentType = RawContentType,
        FormFields = FormFields.Select(f => f.Clone()).ToList(),
        AuthType = AuthType,
        AuthConfig = AuthConfig.Clone(),
        TimeoutSeconds = TimeoutSeconds
    };
}

public sealed class ApiResponseModel
{
    public int StatusCode { get; set; }

    public string ReasonPhrase { get; set; } = string.Empty;

    public long ElapsedMs { get; set; }

    public long SizeBytes { get; set; }

    public List<KeyValueEntry> Headers { get; set; } = new();

    public string BodyText { get; set; } = string.Empty;

    public string FormattedBodyText { get; set; } = string.Empty;

    public string ContentType { get; set; } = string.Empty;

    public bool IsJson { get; set; }

    public bool IsCancelled { get; set; }

    public string? ErrorMessage { get; set; }

    public string ResolvedUrl { get; set; } = string.Empty;

    public string Method { get; set; } = string.Empty;

    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.UtcNow;

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    public bool IsSuccess => !HasError && StatusCode >= 200 && StatusCode <= 299;

    public string StatusDisplay =>
        HasError
            ? (IsCancelled ? "Cancelled" : "Error")
            : string.IsNullOrWhiteSpace(ReasonPhrase)
                ? StatusCode.ToString(CultureInfo.InvariantCulture)
                : $"{StatusCode} {ReasonPhrase}";

    public static string FormatBytes(long bytes)
    {
        if (bytes < 0)
        {
            return "0 B";
        }

        if (bytes < 1024)
        {
            return $"{bytes} B";
        }

        double kb = bytes / 1024.0;
        if (kb < 1024.0)
        {
            return $"{kb.ToString("0.##", CultureInfo.InvariantCulture)} KB";
        }

        double mb = kb / 1024.0;
        return $"{mb.ToString("0.##", CultureInfo.InvariantCulture)} MB";
    }
}

public sealed class ApiEnvironment
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Name { get; set; } = "Default";

    public Dictionary<string, string> Variables { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public ApiEnvironment Clone()
    {
        var copy = new ApiEnvironment
        {
            Id = Id,
            Name = Name,
            Variables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        };

        foreach (KeyValuePair<string, string> kv in Variables)
        {
            copy.Variables[kv.Key] = kv.Value;
        }

        return copy;
    }
}

public sealed class ApiCollection
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Name { get; set; } = "My Collection";

    public List<HttpRequestDefinition> Requests { get; set; } = new();

    public ApiCollection Clone() => new()
    {
        Id = Id,
        Name = Name,
        Requests = Requests.Select(r => r.Clone()).ToList()
    };
}

public sealed class RequestHistoryEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.UtcNow;

    public string Method { get; set; } = "GET";

    public string Url { get; set; } = string.Empty;

    public string ResolvedUrl { get; set; } = string.Empty;

    public int StatusCode { get; set; }

    public string ReasonPhrase { get; set; } = string.Empty;

    public long ElapsedMs { get; set; }

    public long SizeBytes { get; set; }

    public string? ErrorMessage { get; set; }

    public HttpRequestDefinition RequestSnapshot { get; set; } = new();
}
