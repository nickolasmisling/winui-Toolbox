using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Toolbox.Extension.ApiClient.Core;

/// <summary>
/// Executes HTTP requests with environment variable interpolation, auth headers/params,
/// accurate latency/size metrics, automatic JSON formatting, cancellation, and safe error reporting.
/// </summary>
public sealed class ApiRequestExecutor : IDisposable
{
    private static readonly JsonSerializerOptions PrettyJsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly HttpClient _httpClient;
    private readonly bool _ownsClient;

    public ApiRequestExecutor(HttpMessageHandler? handler = null, bool disposeHandler = true)
    {
        if (handler is not null)
        {
            _httpClient = new HttpClient(handler, disposeHandler)
            {
                Timeout = Timeout.InfiniteTimeSpan
            };
        }
        else
        {
            var socketsHandler = new SocketsHttpHandler
            {
                AutomaticDecompression = System.Net.DecompressionMethods.All,
                PooledConnectionLifetime = TimeSpan.FromMinutes(2)
            };
            _httpClient = new HttpClient(socketsHandler, disposeHandler: true)
            {
                Timeout = Timeout.InfiniteTimeSpan
            };
        }

        _ownsClient = true;
    }

    public ApiRequestExecutor(HttpClient httpClient)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _ownsClient = false;
    }

    public async Task<ApiResponseModel> SendAsync(
        HttpRequestDefinition request,
        ApiEnvironment? environment = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        HttpRequestDefinition resolved = VariableInterpolator.InterpolateRequest(request, environment);
        string methodName = string.IsNullOrWhiteSpace(resolved.Method)
            ? "GET"
            : resolved.Method.Trim().ToUpperInvariant();

        var effectiveParams = resolved.QueryParams
            .Where(p => p.Enabled && !string.IsNullOrWhiteSpace(p.Key))
            .Select(p => p.Clone())
            .ToList();

        if (resolved.AuthType == ApiAuthType.ApiKey &&
            resolved.AuthConfig.ApiKeyLocation == ApiKeyLocation.Query &&
            !string.IsNullOrWhiteSpace(resolved.AuthConfig.ApiKeyName))
        {
            effectiveParams.Add(new KeyValueEntry(
                resolved.AuthConfig.ApiKeyName.Trim(),
                resolved.AuthConfig.ApiKeyValue ?? string.Empty,
                enabled: true));
        }

        string rawUrl = QueryStringHelper.BuildUrl(resolved.Url?.Trim(), effectiveParams);
        string normalizedUrl = NormalizeUrl(rawUrl);

        if (string.IsNullOrWhiteSpace(normalizedUrl) ||
            !Uri.TryCreate(normalizedUrl, UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return new ApiResponseModel
            {
                Method = methodName,
                ResolvedUrl = normalizedUrl,
                ErrorMessage = string.IsNullOrWhiteSpace(rawUrl)
                    ? "Request URL is empty. Enter a valid http:// or https:// URL."
                    : $"Invalid URL: '{rawUrl}'. Expected an absolute http:// or https:// address."
            };
        }

        using HttpRequestMessage message = BuildHttpRequestMessage(resolved, methodName, uri);

        int timeoutSeconds = Math.Clamp(resolved.TimeoutSeconds <= 0 ? 30 : resolved.TimeoutSeconds, 1, 300);
        using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

        var stopwatch = Stopwatch.StartNew();

        try
        {
            using HttpResponseMessage response = await _httpClient.SendAsync(
                message,
                HttpCompletionOption.ResponseContentRead,
                linkedCts.Token).ConfigureAwait(false);

            byte[] rawBytes = response.Content is not null
                ? await response.Content.ReadAsByteArrayAsync(linkedCts.Token).ConfigureAwait(false)
                : Array.Empty<byte>();

            stopwatch.Stop();

            string contentType = response.Content?.Headers.ContentType?.ToString() ?? string.Empty;
            Encoding encoding = ResolveEncoding(response.Content?.Headers.ContentType?.CharSet);
            string bodyText = rawBytes.Length > 0 ? encoding.GetString(rawBytes) : string.Empty;

            bool isJson = DetectAndFormatJson(bodyText, contentType, out string formattedBody);

            var responseHeaders = new List<KeyValueEntry>();
            foreach (KeyValuePair<string, IEnumerable<string>> header in response.Headers)
            {
                responseHeaders.Add(new KeyValueEntry(header.Key, string.Join(", ", header.Value), enabled: true));
            }

            if (response.Content is not null)
            {
                foreach (KeyValuePair<string, IEnumerable<string>> header in response.Content.Headers)
                {
                    responseHeaders.Add(new KeyValueEntry(header.Key, string.Join(", ", header.Value), enabled: true));
                }
            }

            return new ApiResponseModel
            {
                StatusCode = (int)response.StatusCode,
                ReasonPhrase = response.ReasonPhrase ?? response.StatusCode.ToString(),
                ElapsedMs = stopwatch.ElapsedMilliseconds,
                SizeBytes = rawBytes.Length,
                Headers = responseHeaders,
                BodyText = bodyText,
                FormattedBodyText = formattedBody,
                ContentType = contentType,
                IsJson = isJson,
                ResolvedUrl = uri.AbsoluteUri,
                Method = methodName,
                Timestamp = DateTimeOffset.UtcNow
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            stopwatch.Stop();
            return new ApiResponseModel
            {
                Method = methodName,
                ResolvedUrl = uri.AbsoluteUri,
                ElapsedMs = stopwatch.ElapsedMilliseconds,
                IsCancelled = true,
                ErrorMessage = "Request was cancelled by user."
            };
        }
        catch (OperationCanceledException)
        {
            stopwatch.Stop();
            return new ApiResponseModel
            {
                Method = methodName,
                ResolvedUrl = uri.AbsoluteUri,
                ElapsedMs = stopwatch.ElapsedMilliseconds,
                ErrorMessage = $"Request timed out after {timeoutSeconds}s."
            };
        }
        catch (HttpRequestException ex)
        {
            stopwatch.Stop();
            string detail = ex.InnerException is not null
                ? $"{ex.Message} ({ex.InnerException.Message})"
                : ex.Message;

            return new ApiResponseModel
            {
                Method = methodName,
                ResolvedUrl = uri.AbsoluteUri,
                ElapsedMs = stopwatch.ElapsedMilliseconds,
                ErrorMessage = $"Network error: {detail}"
            };
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            return new ApiResponseModel
            {
                Method = methodName,
                ResolvedUrl = uri.AbsoluteUri,
                ElapsedMs = stopwatch.ElapsedMilliseconds,
                ErrorMessage = $"Request failed: {ex.Message}"
            };
        }
    }

    public static bool TryFormatJson(string? input, out string formatted)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            formatted = input ?? string.Empty;
            return false;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(input);
            formatted = JsonSerializer.Serialize(doc.RootElement, PrettyJsonOptions);
            return true;
        }
        catch (JsonException)
        {
            formatted = input;
            return false;
        }
    }

    private static HttpRequestMessage BuildHttpRequestMessage(
        HttpRequestDefinition resolved,
        string methodName,
        Uri uri)
    {
        var message = new HttpRequestMessage(new HttpMethod(methodName), uri);

        string? explicitContentType = null;
        bool hasExplicitAuthHeader = false;
        var deferredContentHeaders = new List<KeyValueEntry>();

        foreach (KeyValueEntry header in resolved.Headers)
        {
            if (!header.Enabled || string.IsNullOrWhiteSpace(header.Key))
            {
                continue;
            }

            string key = header.Key.Trim();
            string value = header.Value ?? string.Empty;

            if (string.Equals(key, "Content-Type", StringComparison.OrdinalIgnoreCase))
            {
                explicitContentType = value;
                continue;
            }

            if (string.Equals(key, "Authorization", StringComparison.OrdinalIgnoreCase))
            {
                hasExplicitAuthHeader = true;
            }

            if (!message.Headers.TryAddWithoutValidation(key, value))
            {
                deferredContentHeaders.Add(new KeyValueEntry(key, value, enabled: true));
            }
        }

        // Apply structured Auth when user did not explicitly override the Authorization header.
        switch (resolved.AuthType)
        {
            case ApiAuthType.Bearer when !hasExplicitAuthHeader && !string.IsNullOrWhiteSpace(resolved.AuthConfig.BearerToken):
                message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", resolved.AuthConfig.BearerToken.Trim());
                break;

            case ApiAuthType.Basic when !hasExplicitAuthHeader &&
                                        (!string.IsNullOrEmpty(resolved.AuthConfig.BasicUsername) ||
                                         !string.IsNullOrEmpty(resolved.AuthConfig.BasicPassword)):
                string rawCreds = $"{resolved.AuthConfig.BasicUsername}:{resolved.AuthConfig.BasicPassword}";
                string base64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(rawCreds));
                message.Headers.Authorization = new AuthenticationHeaderValue("Basic", base64);
                break;

            case ApiAuthType.ApiKey when resolved.AuthConfig.ApiKeyLocation == ApiKeyLocation.Header &&
                                         !string.IsNullOrWhiteSpace(resolved.AuthConfig.ApiKeyName):
                string keyName = resolved.AuthConfig.ApiKeyName.Trim();
                if (!message.Headers.Contains(keyName))
                {
                    message.Headers.TryAddWithoutValidation(keyName, resolved.AuthConfig.ApiKeyValue ?? string.Empty);
                }
                break;
        }

        // Ensure a helpful default User-Agent so APIs like GitHub do not reject requests.
        if (!message.Headers.Contains("User-Agent"))
        {
            message.Headers.TryAddWithoutValidation("User-Agent", "WinUIToolbox-ApiStudio/1.0");
        }

        HttpContent? content = BuildHttpContent(resolved, explicitContentType);
        if (content is not null)
        {
            foreach (KeyValueEntry ch in deferredContentHeaders)
            {
                content.Headers.TryAddWithoutValidation(ch.Key, ch.Value);
            }

            message.Content = content;
        }

        return message;
    }

    private static HttpContent? BuildHttpContent(HttpRequestDefinition resolved, string? explicitContentType)
    {
        switch (resolved.BodyMode)
        {
            case HttpBodyMode.None:
                return null;

            case HttpBodyMode.Json:
            {
                string mediaType = ExtractMediaType(explicitContentType, "application/json");
                return new StringContent(resolved.BodyText ?? string.Empty, Encoding.UTF8, mediaType);
            }

            case HttpBodyMode.Raw:
            {
                string fallback = string.IsNullOrWhiteSpace(resolved.RawContentType)
                    ? "text/plain"
                    : resolved.RawContentType.Trim();
                string mediaType = ExtractMediaType(explicitContentType, fallback);
                return new StringContent(resolved.BodyText ?? string.Empty, Encoding.UTF8, mediaType);
            }

            case HttpBodyMode.FormUrlEncoded:
            {
                var pairs = resolved.FormFields
                    .Where(f => f.Enabled && !string.IsNullOrWhiteSpace(f.Key))
                    .Select(f => new KeyValuePair<string, string>(f.Key, f.Value ?? string.Empty))
                    .ToList();
                return new FormUrlEncodedContent(pairs);
            }

            default:
                return null;
        }
    }

    private static string ExtractMediaType(string? headerValue, string fallback)
    {
        if (string.IsNullOrWhiteSpace(headerValue))
        {
            return fallback;
        }

        string mediaType = headerValue.Split(';')[0].Trim();
        return MediaTypeHeaderValue.TryParse(mediaType, out _) ? mediaType : fallback;
    }

    private static string NormalizeUrl(string? rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            return string.Empty;
        }

        string trimmed = rawUrl.Trim();
        if (trimmed.Contains("://", StringComparison.Ordinal))
        {
            return trimmed;
        }

        if (trimmed.StartsWith("localhost", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("127.0.0.1", StringComparison.OrdinalIgnoreCase))
        {
            return "http://" + trimmed;
        }

        return trimmed;
    }

    private static Encoding ResolveEncoding(string? charset)
    {
        if (!string.IsNullOrWhiteSpace(charset))
        {
            try
            {
                return Encoding.GetEncoding(charset.Trim('"', '\''));
            }
            catch (ArgumentException)
            {
                // Fall back to UTF-8.
            }
        }

        return Encoding.UTF8;
    }

    private static bool DetectAndFormatJson(string bodyText, string contentType, out string formattedBody)
    {
        if (string.IsNullOrWhiteSpace(bodyText))
        {
            formattedBody = bodyText;
            return false;
        }

        bool contentTypeSaysJson =
            contentType.Contains("json", StringComparison.OrdinalIgnoreCase);

        string trimmed = bodyText.TrimStart();
        bool looksStructuredJson = trimmed.StartsWith('{') || trimmed.StartsWith('[');

        if ((contentTypeSaysJson || looksStructuredJson) && TryFormatJson(bodyText, out string pretty))
        {
            formattedBody = pretty;
            return true;
        }

        formattedBody = bodyText;
        return false;
    }

    public void Dispose()
    {
        if (_ownsClient)
        {
            _httpClient.Dispose();
        }
    }
}
