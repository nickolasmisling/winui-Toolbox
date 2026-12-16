using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Toolbox.Extension.DevTools.Core;

/// <summary>
/// Validity classification for a decoded JWT based on its <c>nbf</c> and <c>exp</c> claims.
/// </summary>
public enum JwtValidityStatus
{
    Invalid,
    Valid,
    Expired,
    NotYetValid,
    NoExpiration
}

/// <summary>
/// A decoded claim from a JWT header or payload with optional human-readable formatting.
/// </summary>
public sealed record JwtClaimInfo(
    string Section,
    string Name,
    string FriendlyName,
    string RawValue,
    string FormattedValue);

/// <summary>
/// Structured result returned by <see cref="JwtInspectorService.Inspect"/>.
/// </summary>
public sealed record JwtInspectionResult
{
    public required bool IsValid { get; init; }
    public string? ErrorMessage { get; init; }
    public string RawHeader { get; init; } = string.Empty;
    public string HeaderJson { get; init; } = string.Empty;
    public string RawPayload { get; init; } = string.Empty;
    public string PayloadJson { get; init; } = string.Empty;
    public string Signature { get; init; } = string.Empty;
    public int SignatureByteLength { get; init; }

    public string? Algorithm { get; init; }
    public string? TokenType { get; init; }
    public string? KeyId { get; init; }
    public string? Subject { get; init; }
    public string? Issuer { get; init; }
    public IReadOnlyList<string> Audience { get; init; } = Array.Empty<string>();
    public string? JwtId { get; init; }

    public DateTimeOffset? IssuedAt { get; init; }
    public DateTimeOffset? NotBefore { get; init; }
    public DateTimeOffset? ExpiresAt { get; init; }

    public JwtValidityStatus Status { get; init; } = JwtValidityStatus.Invalid;
    public string StatusSummary { get; init; } = string.Empty;
    public IReadOnlyList<JwtClaimInfo> Claims { get; init; } = Array.Empty<JwtClaimInfo>();
}

/// <summary>
/// Decodes and inspects standard 3-part Base64Url JSON Web Tokens (JWT) without
/// transmitting secrets over the network.
/// </summary>
public static class JwtInspectorService
{
    private static readonly JsonSerializerOptions PrettyJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly Dictionary<string, string> KnownClaimNames = new(StringComparer.Ordinal)
    {
        ["alg"] = "Algorithm",
        ["typ"] = "Token Type",
        ["kid"] = "Key ID",
        ["cty"] = "Content Type",
        ["iss"] = "Issuer",
        ["sub"] = "Subject",
        ["aud"] = "Audience",
        ["exp"] = "Expires At",
        ["nbf"] = "Not Before",
        ["iat"] = "Issued At",
        ["jti"] = "JWT ID",
        ["scope"] = "Scope",
        ["scp"] = "Scopes",
        ["roles"] = "Roles",
        ["name"] = "Display Name",
        ["email"] = "Email",
        ["preferred_username"] = "Username",
        ["azp"] = "Authorized Party",
        ["tid"] = "Tenant ID",
        ["oid"] = "Object ID"
    };

    /// <summary>
    /// Decodes a JWT string (optionally prefixed with <c>Bearer </c>) and analyzes standard claims.
    /// </summary>
    public static JwtInspectionResult Inspect(string? token, DateTimeOffset? now = null)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return new JwtInspectionResult
            {
                IsValid = false,
                ErrorMessage = "Paste a JWT token (header.payload.signature) to inspect.",
                Status = JwtValidityStatus.Invalid,
                StatusSummary = "No token"
            };
        }

        string trimmed = token.Trim();
        if (trimmed.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed["Bearer ".Length..].Trim();
        }

        // Strip accidental surrounding quotes if pasted from JSON.
        if (trimmed.Length >= 2 &&
            ((trimmed[0] == '"' && trimmed[^1] == '"') || (trimmed[0] == '\'' && trimmed[^1] == '\'')))
        {
            trimmed = trimmed[1..^1].Trim();
        }

        string[] parts = trimmed.Split('.');
        if (parts.Length != 3)
        {
            return new JwtInspectionResult
            {
                IsValid = false,
                ErrorMessage = $"Expected 3 dot-separated Base64Url segments (header.payload.signature), but found {parts.Length}.",
                Status = JwtValidityStatus.Invalid,
                StatusSummary = "Malformed JWT"
            };
        }

        if (!TryDecodeBase64UrlToUtf8(parts[0], out string rawHeader, out string? headerDecodeError))
        {
            return new JwtInspectionResult
            {
                IsValid = false,
                ErrorMessage = $"Invalid Base64Url header: {headerDecodeError}",
                Status = JwtValidityStatus.Invalid,
                StatusSummary = "Invalid Header"
            };
        }

        if (!TryDecodeBase64UrlToUtf8(parts[1], out string rawPayload, out string? payloadDecodeError))
        {
            return new JwtInspectionResult
            {
                IsValid = false,
                ErrorMessage = $"Invalid Base64Url payload: {payloadDecodeError}",
                Status = JwtValidityStatus.Invalid,
                StatusSummary = "Invalid Payload"
            };
        }

        int signatureBytes = 0;
        if (!string.IsNullOrEmpty(parts[2]))
        {
            if (TryDecodeBase64UrlBytes(parts[2], out byte[] sigBytes, out _))
            {
                signatureBytes = sigBytes.Length;
            }
        }

        JsonDocument headerDoc;
        try
        {
            headerDoc = JsonDocument.Parse(rawHeader);
        }
        catch (JsonException ex)
        {
            return new JwtInspectionResult
            {
                IsValid = false,
                RawHeader = rawHeader,
                RawPayload = rawPayload,
                Signature = parts[2],
                ErrorMessage = $"Header is not valid JSON: {ex.Message}",
                Status = JwtValidityStatus.Invalid,
                StatusSummary = "Invalid Header JSON"
            };
        }

        JsonDocument payloadDoc;
        try
        {
            payloadDoc = JsonDocument.Parse(rawPayload);
        }
        catch (JsonException ex)
        {
            headerDoc.Dispose();
            return new JwtInspectionResult
            {
                IsValid = false,
                RawHeader = rawHeader,
                RawPayload = rawPayload,
                Signature = parts[2],
                ErrorMessage = $"Payload is not valid JSON: {ex.Message}",
                Status = JwtValidityStatus.Invalid,
                StatusSummary = "Invalid Payload JSON"
            };
        }

        using (headerDoc)
        using (payloadDoc)
        {
            if (headerDoc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return new JwtInspectionResult
                {
                    IsValid = false,
                    RawHeader = rawHeader,
                    RawPayload = rawPayload,
                    Signature = parts[2],
                    ErrorMessage = "JWT header must be a JSON object.",
                    Status = JwtValidityStatus.Invalid,
                    StatusSummary = "Invalid Header"
                };
            }

            if (payloadDoc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return new JwtInspectionResult
                {
                    IsValid = false,
                    RawHeader = rawHeader,
                    RawPayload = rawPayload,
                    Signature = parts[2],
                    ErrorMessage = "JWT payload must be a JSON object.",
                    Status = JwtValidityStatus.Invalid,
                    StatusSummary = "Invalid Payload"
                };
            }

            string headerJson = JsonSerializer.Serialize(headerDoc.RootElement, PrettyJsonOptions);
            string payloadJson = JsonSerializer.Serialize(payloadDoc.RootElement, PrettyJsonOptions);

            JsonElement headerRoot = headerDoc.RootElement;
            JsonElement payloadRoot = payloadDoc.RootElement;

            string? alg = TryGetString(headerRoot, "alg");
            string? typ = TryGetString(headerRoot, "typ");
            string? kid = TryGetString(headerRoot, "kid");

            string? sub = TryGetString(payloadRoot, "sub");
            string? iss = TryGetString(payloadRoot, "iss");
            string? jti = TryGetString(payloadRoot, "jti");
            IReadOnlyList<string> aud = ExtractAudience(payloadRoot);

            DateTimeOffset? iat = TryGetUnixDateTime(payloadRoot, "iat");
            DateTimeOffset? nbf = TryGetUnixDateTime(payloadRoot, "nbf");
            DateTimeOffset? exp = TryGetUnixDateTime(payloadRoot, "exp");

            DateTimeOffset referenceNow = now ?? DateTimeOffset.UtcNow;
            (JwtValidityStatus status, string summary) = EvaluateValidity(nbf, exp, referenceNow);

            var claims = new List<JwtClaimInfo>();
            CollectClaims(headerRoot, "Header", claims);
            CollectClaims(payloadRoot, "Payload", claims);

            return new JwtInspectionResult
            {
                IsValid = true,
                RawHeader = rawHeader,
                HeaderJson = headerJson,
                RawPayload = rawPayload,
                PayloadJson = payloadJson,
                Signature = parts[2],
                SignatureByteLength = signatureBytes,
                Algorithm = alg,
                TokenType = typ,
                KeyId = kid,
                Subject = sub,
                Issuer = iss,
                Audience = aud,
                JwtId = jti,
                IssuedAt = iat,
                NotBefore = nbf,
                ExpiresAt = exp,
                Status = status,
                StatusSummary = summary,
                Claims = claims
            };
        }
    }

    /// <summary>
    /// Creates a realistic sample unsigned/demo JWT for quick interactive testing.
    /// </summary>
    public static string CreateSampleJwt(bool expired = false, DateTimeOffset? now = null)
    {
        DateTimeOffset utcNow = (now ?? DateTimeOffset.UtcNow).ToUniversalTime();
        long iat = expired ? utcNow.AddHours(-5).ToUnixTimeSeconds() : utcNow.AddMinutes(-10).ToUnixTimeSeconds();
        long nbf = iat;
        long exp = expired ? utcNow.AddHours(-1).ToUnixTimeSeconds() : utcNow.AddHours(6).ToUnixTimeSeconds();

        string header = """{"alg":"HS256","typ":"JWT","kid":"toolbox-demo-key-1"}""";
        string payload =
            $$"""{"sub":"usr_98421","name":"Ada Lovelace","email":"ada@winuitoolbox.dev","iss":"https://auth.winuitoolbox.dev","aud":["toolbox-api","devtools-ui"],"roles":["developer","admin"],"iat":{{iat}},"nbf":{{nbf}},"exp":{{exp}},"jti":"b7c5d3a1-4f22-4a8e-9b12-8a7f12e301ab"}""";

        string encodedHeader = EncodeBase64Url(Encoding.UTF8.GetBytes(header));
        string encodedPayload = EncodeBase64Url(Encoding.UTF8.GetBytes(payload));
        byte[] sampleSig = System.Security.Cryptography.SHA256.HashData(
            Encoding.UTF8.GetBytes($"{encodedHeader}.{encodedPayload}.demo-secret"));
        string encodedSig = EncodeBase64Url(sampleSig);

        return $"{encodedHeader}.{encodedPayload}.{encodedSig}";
    }

    internal static string EncodeBase64Url(ReadOnlySpan<byte> bytes)
    {
        return Convert.ToBase64String(bytes)
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
    }

    internal static bool TryDecodeBase64UrlBytes(string input, out byte[] bytes, out string? error)
    {
        if (string.IsNullOrEmpty(input))
        {
            bytes = Array.Empty<byte>();
            error = "Segment is empty.";
            return false;
        }

        string base64 = input.Replace('-', '+').Replace('_', '/');
        int mod = base64.Length % 4;
        if (mod == 1)
        {
            bytes = Array.Empty<byte>();
            error = "Invalid Base64Url length.";
            return false;
        }

        if (mod > 0)
        {
            base64 = base64.PadRight(base64.Length + (4 - mod), '=');
        }

        try
        {
            bytes = Convert.FromBase64String(base64);
            error = null;
            return true;
        }
        catch (FormatException ex)
        {
            bytes = Array.Empty<byte>();
            error = ex.Message;
            return false;
        }
    }

    private static bool TryDecodeBase64UrlToUtf8(string input, out string text, out string? error)
    {
        if (!TryDecodeBase64UrlBytes(input, out byte[] bytes, out error))
        {
            text = string.Empty;
            return false;
        }

        text = Encoding.UTF8.GetString(bytes);
        return true;
    }

    private static string? TryGetString(JsonElement obj, string propertyName)
    {
        if (!obj.TryGetProperty(propertyName, out JsonElement prop))
        {
            return null;
        }

        return prop.ValueKind switch
        {
            JsonValueKind.String => prop.GetString(),
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => prop.GetRawText(),
            _ => null
        };
    }

    private static IReadOnlyList<string> ExtractAudience(JsonElement obj)
    {
        if (!obj.TryGetProperty("aud", out JsonElement prop))
        {
            return Array.Empty<string>();
        }

        if (prop.ValueKind == JsonValueKind.String)
        {
            string? value = prop.GetString();
            return string.IsNullOrEmpty(value) ? Array.Empty<string>() : [value];
        }

        if (prop.ValueKind == JsonValueKind.Array)
        {
            var list = new List<string>();
            foreach (JsonElement item in prop.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } str)
                {
                    list.Add(str);
                }
                else
                {
                    list.Add(item.GetRawText());
                }
            }
            return list;
        }

        return Array.Empty<string>();
    }

    private static DateTimeOffset? TryGetUnixDateTime(JsonElement obj, string propertyName)
    {
        if (!obj.TryGetProperty(propertyName, out JsonElement prop))
        {
            return null;
        }

        long seconds;
        if (prop.ValueKind == JsonValueKind.Number)
        {
            if (prop.TryGetInt64(out long intVal))
            {
                seconds = intVal;
            }
            else if (prop.TryGetDouble(out double dblVal) && !double.IsNaN(dblVal) && !double.IsInfinity(dblVal))
            {
                seconds = (long)Math.Floor(dblVal);
            }
            else
            {
                return null;
            }
        }
        else if (prop.ValueKind == JsonValueKind.String &&
                 long.TryParse(prop.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed))
        {
            seconds = parsed;
        }
        else
        {
            return null;
        }

        // Guard DateTimeOffset supported range (-62135596800 .. 253402300799).
        if (seconds < -62135596800L || seconds > 253402300799L)
        {
            return null;
        }

        return DateTimeOffset.FromUnixTimeSeconds(seconds);
    }

    private static (JwtValidityStatus Status, string Summary) EvaluateValidity(
        DateTimeOffset? nbf,
        DateTimeOffset? exp,
        DateTimeOffset now)
    {
        if (nbf.HasValue && now < nbf.Value)
        {
            TimeSpan until = nbf.Value - now;
            return (JwtValidityStatus.NotYetValid, $"Not yet valid (starts in {FormatDuration(until)})");
        }

        if (exp.HasValue)
        {
            if (now >= exp.Value)
            {
                TimeSpan ago = now - exp.Value;
                return (JwtValidityStatus.Expired, $"Expired ({FormatDuration(ago)} ago)");
            }

            TimeSpan remaining = exp.Value - now;
            return (JwtValidityStatus.Valid, $"Valid (expires in {FormatDuration(remaining)})");
        }

        return (JwtValidityStatus.NoExpiration, "Valid structure (no exp claim)");
    }

    private static void CollectClaims(JsonElement root, string section, List<JwtClaimInfo> target)
    {
        foreach (JsonProperty prop in root.EnumerateObject())
        {
            string friendly = KnownClaimNames.TryGetValue(prop.Name, out string? mapped)
                ? mapped
                : prop.Name;

            string raw = prop.Value.ValueKind == JsonValueKind.String
                ? prop.Value.GetString() ?? string.Empty
                : prop.Value.GetRawText();

            string formatted = raw;
            if (section == "Payload" && (prop.Name is "iat" or "nbf" or "exp"))
            {
                DateTimeOffset? dt = TryGetUnixDateTime(root, prop.Name);
                if (dt.HasValue)
                {
                    formatted = $"{dt.Value:yyyy-MM-dd HH:mm:ss} UTC (Local: {dt.Value.ToLocalTime():yyyy-MM-dd HH:mm:ss zzz})";
                }
            }
            else if (prop.Value.ValueKind == JsonValueKind.Array)
            {
                var items = new List<string>();
                foreach (JsonElement item in prop.Value.EnumerateArray())
                {
                    items.Add(item.ValueKind == JsonValueKind.String
                        ? item.GetString() ?? string.Empty
                        : item.GetRawText());
                }
                formatted = string.Join(", ", items);
            }

            target.Add(new JwtClaimInfo(section, prop.Name, friendly, raw, formatted));
        }
    }

    internal static string FormatDuration(TimeSpan span)
    {
        if (span < TimeSpan.Zero)
        {
            span = span.Duration();
        }

        if (span.TotalDays >= 1)
        {
            return $"{(int)span.TotalDays}d {span.Hours}h {span.Minutes}m";
        }

        if (span.TotalHours >= 1)
        {
            return $"{span.Hours}h {span.Minutes}m {span.Seconds}s";
        }

        if (span.TotalMinutes >= 1)
        {
            return $"{span.Minutes}m {span.Seconds}s";
        }

        return $"{Math.Max(0, (int)Math.Round(span.TotalSeconds))}s";
    }
}
