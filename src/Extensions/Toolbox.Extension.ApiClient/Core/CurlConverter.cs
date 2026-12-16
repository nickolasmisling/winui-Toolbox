using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Toolbox.Extension.ApiClient.Core;

/// <summary>
/// Parses <c>curl</c> CLI commands into structured <see cref="HttpRequestDefinition"/> instances
/// and exports <see cref="HttpRequestDefinition"/> instances back into clean <c>curl</c> commands.
/// </summary>
public static partial class CurlConverter
{
    [GeneratedRegex(@"(\\|`|\^)[ \t]*\r?\n", RegexOptions.CultureInvariant)]
    private static partial Regex LineContinuationRegex();

    public static bool TryParse(string? curlCommand, out HttpRequestDefinition? request, out string? error)
    {
        try
        {
            request = Parse(curlCommand ?? string.Empty);
            error = null;
            return true;
        }
        catch (Exception ex)
        {
            request = null;
            error = ex.Message;
            return false;
        }
    }

    public static HttpRequestDefinition Parse(string curlCommand)
    {
        if (string.IsNullOrWhiteSpace(curlCommand))
        {
            throw new ArgumentException("cURL command cannot be empty.", nameof(curlCommand));
        }

        string normalized = LineContinuationRegex().Replace(curlCommand.Trim(), " ");
        List<string> tokens = Tokenize(normalized);
        if (tokens.Count == 0)
        {
            throw new ArgumentException("No tokens found in cURL command.", nameof(curlCommand));
        }

        int index = 0;
        if (string.Equals(tokens[0], "curl", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(tokens[0], "curl.exe", StringComparison.OrdinalIgnoreCase))
        {
            index = 1;
        }

        var def = new HttpRequestDefinition
        {
            Method = "GET",
            BodyMode = HttpBodyMode.None
        };

        bool methodExplicit = false;
        bool forceGet = false;
        var dataParts = new List<(string Value, bool IsUrlEncode)>();
        var formFields = new List<KeyValueEntry>();

        while (index < tokens.Count)
        {
            string token = tokens[index++];

            if (token is "-X" or "--request")
            {
                if (TryTakeValue(tokens, ref index, out string? method) && !string.IsNullOrWhiteSpace(method))
                {
                    def.Method = method.Trim().ToUpperInvariant();
                    methodExplicit = true;
                }
            }
            else if (token.StartsWith("-X", StringComparison.Ordinal) && token.Length > 2)
            {
                def.Method = token[2..].Trim().ToUpperInvariant();
                methodExplicit = true;
            }
            else if (token.StartsWith("--request=", StringComparison.Ordinal))
            {
                string val = token["--request=".Length..].Trim();
                if (!string.IsNullOrEmpty(val))
                {
                    def.Method = val.ToUpperInvariant();
                    methodExplicit = true;
                }
            }
            else if (token is "-I" or "--head")
            {
                def.Method = "HEAD";
                methodExplicit = true;
            }
            else if (token is "-G" or "--get")
            {
                forceGet = true;
            }
            else if (token is "-H" or "--header")
            {
                if (TryTakeValue(tokens, ref index, out string? headerText) && !string.IsNullOrWhiteSpace(headerText))
                {
                    AddHeaderLine(def, headerText);
                }
            }
            else if (token.StartsWith("--header=", StringComparison.Ordinal))
            {
                AddHeaderLine(def, token["--header=".Length..]);
            }
            else if (token is "-d" or "--data" or "--data-raw" or "--data-binary" or "--data-ascii")
            {
                if (TryTakeValue(tokens, ref index, out string? data))
                {
                    dataParts.Add((data ?? string.Empty, false));
                }
            }
            else if (token.StartsWith("--data=", StringComparison.Ordinal))
            {
                dataParts.Add((token["--data=".Length..], false));
            }
            else if (token.StartsWith("--data-raw=", StringComparison.Ordinal))
            {
                dataParts.Add((token["--data-raw=".Length..], false));
            }
            else if (token.StartsWith("--data-binary=", StringComparison.Ordinal))
            {
                dataParts.Add((token["--data-binary=".Length..], false));
            }
            else if (token == "--data-urlencode")
            {
                if (TryTakeValue(tokens, ref index, out string? data))
                {
                    dataParts.Add((data ?? string.Empty, true));
                }
            }
            else if (token.StartsWith("--data-urlencode=", StringComparison.Ordinal))
            {
                dataParts.Add((token["--data-urlencode=".Length..], true));
            }
            else if (token is "-F" or "--form")
            {
                if (TryTakeValue(tokens, ref index, out string? formVal) && !string.IsNullOrEmpty(formVal))
                {
                    ParseKeyValuePair(formVal, formFields);
                }
            }
            else if (token is "-u" or "--user")
            {
                if (TryTakeValue(tokens, ref index, out string? creds) && creds is not null)
                {
                    ApplyBasicAuth(def, creds);
                }
            }
            else if (token.StartsWith("--user=", StringComparison.Ordinal))
            {
                ApplyBasicAuth(def, token["--user=".Length..]);
            }
            else if (token is "-A" or "--user-agent")
            {
                if (TryTakeValue(tokens, ref index, out string? ua) && !string.IsNullOrEmpty(ua))
                {
                    UpsertHeader(def, "User-Agent", ua);
                }
            }
            else if (token.StartsWith("--user-agent=", StringComparison.Ordinal))
            {
                UpsertHeader(def, "User-Agent", token["--user-agent=".Length..]);
            }
            else if (token is "-b" or "--cookie")
            {
                if (TryTakeValue(tokens, ref index, out string? cookie) && !string.IsNullOrEmpty(cookie))
                {
                    UpsertHeader(def, "Cookie", cookie);
                }
            }
            else if (token is "-e" or "--referer")
            {
                if (TryTakeValue(tokens, ref index, out string? referer) && !string.IsNullOrEmpty(referer))
                {
                    UpsertHeader(def, "Referer", referer);
                }
            }
            else if (token is "--url")
            {
                if (TryTakeValue(tokens, ref index, out string? explicitUrl) && !string.IsNullOrWhiteSpace(explicitUrl))
                {
                    def.Url = explicitUrl.Trim();
                }
            }
            else if (token.StartsWith("--url=", StringComparison.Ordinal))
            {
                def.Url = token["--url=".Length..].Trim();
            }
            else if (token is "-m" or "--max-time")
            {
                if (TryTakeValue(tokens, ref index, out string? maxTimeStr) &&
                    double.TryParse(maxTimeStr, out double seconds) &&
                    seconds >= 1)
                {
                    def.TimeoutSeconds = (int)Math.Clamp(Math.Ceiling(seconds), 1, 300);
                }
            }
            else if (IsKnownFlagWithValue(token))
            {
                // Safely skip argument value of unsupported transport flags (e.g. -o, --proxy, --connect-timeout).
                TryTakeValue(tokens, ref index, out _);
            }
            else if (token.StartsWith('-'))
            {
                // Ignore standalone boolean flags (-s, -S, -L, -k, -i, -v, --compressed, --http2, etc.).
            }
            else if (string.IsNullOrWhiteSpace(def.Url))
            {
                def.Url = token.Trim();
            }
        }

        if (string.IsNullOrWhiteSpace(def.Url))
        {
            throw new ArgumentException("Could not locate a URL in the cURL command.", nameof(curlCommand));
        }

        // Sync URL query parameters first.
        def.QueryParams = QueryStringHelper.ParseQueryParams(def.Url);

        // Extract Bearer / Basic Authorization headers into structured AuthConfig for seamless editing.
        ExtractAuthorizationHeader(def);

        // Determine Content-Type header if provided.
        string? contentType = def.Headers
            .FirstOrDefault(h => h.Enabled && string.Equals(h.Key, "Content-Type", StringComparison.OrdinalIgnoreCase))
            ?.Value;

        if (forceGet)
        {
            def.Method = "GET";
            foreach ((string val, bool _) in dataParts)
            {
                foreach (string segment in val.Split('&', StringSplitOptions.RemoveEmptyEntries))
                {
                    ParseKeyValuePair(segment, def.QueryParams);
                }
            }

            if (dataParts.Count > 0)
            {
                def.Url = QueryStringHelper.BuildUrl(def.Url, def.QueryParams);
            }
        }
        else if (formFields.Count > 0)
        {
            if (!methodExplicit)
            {
                def.Method = "POST";
            }

            def.BodyMode = HttpBodyMode.FormUrlEncoded;
            def.FormFields = formFields;
        }
        else if (dataParts.Count > 0)
        {
            if (!methodExplicit)
            {
                def.Method = "POST";
            }

            bool hasUrlEncode = dataParts.Any(p => p.IsUrlEncode);
            bool isFormHeader = contentType is not null &&
                contentType.Contains("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase);

            string combined = string.Join("&", dataParts.Select(p => p.Value));

            if (hasUrlEncode || isFormHeader)
            {
                def.BodyMode = HttpBodyMode.FormUrlEncoded;
                foreach ((string partVal, bool _) in dataParts)
                {
                    foreach (string segment in partVal.Split('&', StringSplitOptions.RemoveEmptyEntries))
                    {
                        ParseKeyValuePair(segment, def.FormFields);
                    }
                }
            }
            else
            {
                string rawBody = dataParts.Count == 1
                    ? dataParts[0].Value
                    : combined;

                bool looksLikeJson =
                    (contentType is not null && contentType.Contains("json", StringComparison.OrdinalIgnoreCase)) ||
                    LooksLikeJson(rawBody);

                if (looksLikeJson)
                {
                    def.BodyMode = HttpBodyMode.Json;
                    def.BodyText = ApiRequestExecutor.TryFormatJson(rawBody, out string formatted)
                        ? formatted
                        : rawBody;
                }
                else
                {
                    def.BodyMode = HttpBodyMode.Raw;
                    def.BodyText = rawBody;
                    if (!string.IsNullOrWhiteSpace(contentType))
                    {
                        def.RawContentType = contentType.Split(';')[0].Trim();
                    }
                }
            }
        }

        def.Name = BuildDefaultName(def.Method, def.Url);
        return def;
    }

    public static string ToCurl(
        HttpRequestDefinition request,
        IReadOnlyDictionary<string, string>? variables = null,
        bool multiLine = true)
    {
        ArgumentNullException.ThrowIfNull(request);

        HttpRequestDefinition effective = variables is not null
            ? VariableInterpolator.InterpolateRequest(request, variables)
            : request.Clone();

        string method = string.IsNullOrWhiteSpace(effective.Method)
            ? "GET"
            : effective.Method.Trim().ToUpperInvariant();

        var queryParams = effective.QueryParams.Where(p => p.Enabled && !string.IsNullOrWhiteSpace(p.Key)).ToList();
        if (effective.AuthType == ApiAuthType.ApiKey &&
            effective.AuthConfig.ApiKeyLocation == ApiKeyLocation.Query &&
            !string.IsNullOrWhiteSpace(effective.AuthConfig.ApiKeyName))
        {
            queryParams.Add(new KeyValueEntry(effective.AuthConfig.ApiKeyName, effective.AuthConfig.ApiKeyValue, true));
        }

        string finalUrl = QueryStringHelper.BuildUrl(effective.Url, queryParams);
        string separator = multiLine ? " \\\n  " : " ";

        var parts = new List<string>
        {
            $"curl -X {method} {QuoteSingle(finalUrl)}"
        };

        bool hasAuthHeader = effective.Headers.Any(h =>
            h.Enabled && string.Equals(h.Key.Trim(), "Authorization", StringComparison.OrdinalIgnoreCase));
        bool hasContentTypeHeader = effective.Headers.Any(h =>
            h.Enabled && string.Equals(h.Key.Trim(), "Content-Type", StringComparison.OrdinalIgnoreCase));

        foreach (KeyValueEntry header in effective.Headers)
        {
            if (!header.Enabled || string.IsNullOrWhiteSpace(header.Key))
            {
                continue;
            }

            parts.Add($"-H {QuoteSingle($"{header.Key.Trim()}: {header.Value}")}");
        }

        switch (effective.AuthType)
        {
            case ApiAuthType.Bearer when !hasAuthHeader && !string.IsNullOrWhiteSpace(effective.AuthConfig.BearerToken):
                parts.Add($"-H {QuoteSingle($"Authorization: Bearer {effective.AuthConfig.BearerToken}")}");
                break;

            case ApiAuthType.Basic when !hasAuthHeader &&
                                        (!string.IsNullOrEmpty(effective.AuthConfig.BasicUsername) ||
                                         !string.IsNullOrEmpty(effective.AuthConfig.BasicPassword)):
                parts.Add($"-u {QuoteSingle($"{effective.AuthConfig.BasicUsername}:{effective.AuthConfig.BasicPassword}")}");
                break;

            case ApiAuthType.ApiKey when effective.AuthConfig.ApiKeyLocation == ApiKeyLocation.Header &&
                                         !string.IsNullOrWhiteSpace(effective.AuthConfig.ApiKeyName):
                bool alreadyPresent = effective.Headers.Any(h =>
                    h.Enabled && string.Equals(h.Key.Trim(), effective.AuthConfig.ApiKeyName.Trim(), StringComparison.OrdinalIgnoreCase));
                if (!alreadyPresent)
                {
                    parts.Add($"-H {QuoteSingle($"{effective.AuthConfig.ApiKeyName.Trim()}: {effective.AuthConfig.ApiKeyValue}")}");
                }
                break;
        }

        switch (effective.BodyMode)
        {
            case HttpBodyMode.Json when !string.IsNullOrWhiteSpace(effective.BodyText):
                if (!hasContentTypeHeader)
                {
                    parts.Add($"-H {QuoteSingle("Content-Type: application/json")}");
                }
                parts.Add($"-d {QuoteSingle(effective.BodyText)}");
                break;

            case HttpBodyMode.Raw when !string.IsNullOrEmpty(effective.BodyText):
                if (!hasContentTypeHeader && !string.IsNullOrWhiteSpace(effective.RawContentType))
                {
                    parts.Add($"-H {QuoteSingle($"Content-Type: {effective.RawContentType.Trim()}")}");
                }
                parts.Add($"-d {QuoteSingle(effective.BodyText)}");
                break;

            case HttpBodyMode.FormUrlEncoded:
                var enabledFields = effective.FormFields
                    .Where(f => f.Enabled && !string.IsNullOrWhiteSpace(f.Key))
                    .ToList();
                if (enabledFields.Count > 0)
                {
                    if (!hasContentTypeHeader)
                    {
                        parts.Add($"-H {QuoteSingle("Content-Type: application/x-www-form-urlencoded")}");
                    }

                    foreach (KeyValueEntry field in enabledFields)
                    {
                        parts.Add($"--data-urlencode {QuoteSingle($"{field.Key}={field.Value}")}");
                    }
                }
                break;
        }

        return string.Join(separator, parts);
    }

    internal static List<string> Tokenize(string input)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        bool inToken = false;
        int i = 0;

        while (i < input.Length)
        {
            char c = input[i];

            if (char.IsWhiteSpace(c))
            {
                if (inToken)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                    inToken = false;
                }
                i++;
                continue;
            }

            // ANSI-C quoting: $'...'
            if (c == '$' && i + 1 < input.Length && input[i + 1] == '\'')
            {
                inToken = true;
                i += 2;
                while (i < input.Length && input[i] != '\'')
                {
                    if (input[i] == '\\' && i + 1 < input.Length)
                    {
                        i++;
                        current.Append(UnescapeChar(input[i]));
                    }
                    else
                    {
                        current.Append(input[i]);
                    }
                    i++;
                }

                if (i < input.Length && input[i] == '\'')
                {
                    i++;
                }
                continue;
            }

            if (c == '\'')
            {
                inToken = true;
                i++;
                while (i < input.Length && input[i] != '\'')
                {
                    current.Append(input[i]);
                    i++;
                }

                if (i < input.Length && input[i] == '\'')
                {
                    i++;
                }
                continue;
            }

            if (c == '"')
            {
                inToken = true;
                i++;
                while (i < input.Length && input[i] != '"')
                {
                    if (input[i] == '\\' && i + 1 < input.Length)
                    {
                        char next = input[i + 1];
                        if (next is '"' or '\\' or '$' or '`')
                        {
                            current.Append(next);
                            i += 2;
                            continue;
                        }
                        if (next is 'n' or 'r' or 't')
                        {
                            current.Append(UnescapeChar(next));
                            i += 2;
                            continue;
                        }
                    }

                    current.Append(input[i]);
                    i++;
                }

                if (i < input.Length && input[i] == '"')
                {
                    i++;
                }
                continue;
            }

            if (c == '\\' && i + 1 < input.Length)
            {
                inToken = true;
                current.Append(input[i + 1]);
                i += 2;
                continue;
            }

            inToken = true;
            current.Append(c);
            i++;
        }

        if (inToken)
        {
            tokens.Add(current.ToString());
        }

        return tokens;
    }

    private static char UnescapeChar(char c) => c switch
    {
        'n' => '\n',
        'r' => '\r',
        't' => '\t',
        _ => c
    };

    private static bool TryTakeValue(List<string> tokens, ref int index, out string? value)
    {
        if (index < tokens.Count)
        {
            value = tokens[index++];
            return true;
        }

        value = null;
        return false;
    }

    private static void AddHeaderLine(HttpRequestDefinition def, string headerLine)
    {
        int colon = headerLine.IndexOf(':');
        if (colon <= 0)
        {
            return;
        }

        string key = headerLine[..colon].Trim();
        string value = headerLine[(colon + 1)..].Trim();
        if (!string.IsNullOrEmpty(key))
        {
            def.Headers.Add(new KeyValueEntry(key, value, enabled: true));
        }
    }

    private static void UpsertHeader(HttpRequestDefinition def, string key, string value)
    {
        KeyValueEntry? existing = def.Headers.FirstOrDefault(h =>
            string.Equals(h.Key, key, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            existing.Value = value;
            existing.Enabled = true;
        }
        else
        {
            def.Headers.Add(new KeyValueEntry(key, value, enabled: true));
        }
    }

    private static void ApplyBasicAuth(HttpRequestDefinition def, string credentials)
    {
        def.AuthType = ApiAuthType.Basic;
        int colon = credentials.IndexOf(':');
        if (colon >= 0)
        {
            def.AuthConfig.BasicUsername = credentials[..colon];
            def.AuthConfig.BasicPassword = credentials[(colon + 1)..];
        }
        else
        {
            def.AuthConfig.BasicUsername = credentials;
            def.AuthConfig.BasicPassword = string.Empty;
        }
    }

    private static void ExtractAuthorizationHeader(HttpRequestDefinition def)
    {
        if (def.AuthType != ApiAuthType.None)
        {
            return;
        }

        KeyValueEntry? authHeader = def.Headers.FirstOrDefault(h =>
            h.Enabled && string.Equals(h.Key, "Authorization", StringComparison.OrdinalIgnoreCase));
        if (authHeader is null)
        {
            return;
        }

        string val = authHeader.Value.Trim();
        if (val.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            def.AuthType = ApiAuthType.Bearer;
            def.AuthConfig.BearerToken = val["Bearer ".Length..].Trim();
            def.Headers.Remove(authHeader);
        }
        else if (val.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
        {
            string b64 = val["Basic ".Length..].Trim();
            try
            {
                string decoded = Encoding.UTF8.GetString(Convert.FromBase64String(b64));
                ApplyBasicAuth(def, decoded);
                def.Headers.Remove(authHeader);
            }
            catch (FormatException)
            {
                // Leave non-base64 / templated Basic header intact as a raw header.
            }
        }
    }

    private static void ParseKeyValuePair(string segment, List<KeyValueEntry> target)
    {
        int eq = segment.IndexOf('=');
        if (eq < 0)
        {
            string key = DecodeQueryPart(segment);
            if (!string.IsNullOrEmpty(key))
            {
                target.Add(new KeyValueEntry(key, string.Empty, enabled: true));
            }
        }
        else
        {
            string key = DecodeQueryPart(segment[..eq]);
            string value = DecodeQueryPart(segment[(eq + 1)..]);
            target.Add(new KeyValueEntry(key, value, enabled: true));
        }
    }

    private static string DecodeQueryPart(string raw)
    {
        string replaced = raw.Replace('+', ' ');
        try
        {
            return Uri.UnescapeDataString(replaced);
        }
        catch (UriFormatException)
        {
            return replaced;
        }
    }

    private static bool LooksLikeJson(string text)
    {
        string trimmed = text.Trim();
        return (trimmed.StartsWith('{') && trimmed.EndsWith('}')) ||
               (trimmed.StartsWith('[') && trimmed.EndsWith(']'));
    }

    private static bool IsKnownFlagWithValue(string token) => token is
        "-o" or "--output" or
        "-x" or "--proxy" or
        "-U" or "--proxy-user" or
        "-c" or "--cookie-jar" or
        "-w" or "--write-out" or
        "-E" or "--cert" or
        "--key" or "--cacert" or
        "--connect-timeout" or
        "--retry" or "--retry-delay" or
        "--resolve" or "--interface" or
        "-T" or "--upload-file" or
        "-D" or "--dump-header";

    private static string QuoteSingle(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "''";
        }

        return "'" + value.Replace("'", "'\\''") + "'";
    }

    private static string BuildDefaultName(string method, string url)
    {
        string baseUrl = QueryStringHelper.ExtractBaseUrl(url);
        if (Uri.TryCreate(baseUrl, UriKind.Absolute, out Uri? uri))
        {
            string path = string.IsNullOrEmpty(uri.AbsolutePath) || uri.AbsolutePath == "/"
                ? uri.Host
                : uri.AbsolutePath;
            return $"{method} {path}";
        }

        string display = baseUrl.Length > 40 ? baseUrl[..40] + "…" : baseUrl;
        return $"{method} {display}";
    }
}
