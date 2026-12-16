using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Toolbox.Extension.UtilitiesHub.Core;

public sealed record WebHeading(int Level, string Text);

public sealed record WebLinkItem(
    string Text,
    string RawHref,
    string ResolvedUrl,
    bool IsNavigable,
    bool IsExternal);

public sealed record WebDocumentResult(
    bool Success,
    string RequestedTarget,
    string FinalUrl,
    string EffectiveBaseUrl,
    bool IsLocalFile,
    int? StatusCode,
    string StatusText,
    string ContentType,
    long PayloadBytes,
    bool WasTruncated,
    long ElapsedMs,
    string Title,
    string MetaDescription,
    IReadOnlyList<WebHeading> Headings,
    IReadOnlyList<string> Paragraphs,
    string ReadableText,
    IReadOnlyList<WebLinkItem> Links,
    IReadOnlyList<string> Warnings,
    string RawHtml,
    string? ErrorMessage = null);

/// <summary>
/// Back/Forward navigation history stack for the Lightweight Web Viewer.
/// </summary>
public sealed class WebNavigationHistory
{
    private readonly List<WebDocumentResult> _entries = new();
    private int _currentIndex = -1;

    public WebDocumentResult? Current =>
        _currentIndex >= 0 && _currentIndex < _entries.Count ? _entries[_currentIndex] : null;

    public bool CanGoBack => _currentIndex > 0;

    public bool CanGoForward => _currentIndex >= 0 && _currentIndex < _entries.Count - 1;

    public int Count => _entries.Count;

    public void Push(WebDocumentResult entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (_currentIndex < _entries.Count - 1)
        {
            _entries.RemoveRange(_currentIndex + 1, _entries.Count - _currentIndex - 1);
        }

        _entries.Add(entry);
        _currentIndex = _entries.Count - 1;

        const int maxHistory = 60;
        if (_entries.Count > maxHistory)
        {
            int trim = _entries.Count - maxHistory;
            _entries.RemoveRange(0, trim);
            _currentIndex = Math.Max(0, _currentIndex - trim);
        }
    }

    public void ReplaceCurrent(WebDocumentResult entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (_currentIndex >= 0 && _currentIndex < _entries.Count)
        {
            _entries[_currentIndex] = entry;
        }
        else
        {
            Push(entry);
        }
    }

    public WebDocumentResult? GoBack()
    {
        if (!CanGoBack)
        {
            return null;
        }

        _currentIndex--;
        return _entries[_currentIndex];
    }

    public WebDocumentResult? GoForward()
    {
        if (!CanGoForward)
        {
            return null;
        }

        _currentIndex++;
        return _entries[_currentIndex];
    }

    public void Clear()
    {
        _entries.Clear();
        _currentIndex = -1;
    }
}

/// <summary>
/// Safe, zero-JavaScript pure-C# HTML fetcher and reader with bounded 2 MiB payload cap,
/// redirect handling, local <c>.html</c> reading, accurate <c>&lt;base href&gt;</c> + Unicode/space
/// URL resolution, and clean readable-text extraction.
/// </summary>
public sealed partial class LightweightWebViewerService : IDisposable
{
    public const int DefaultMaxPayloadBytes = 2 * 1024 * 1024; // 2 MiB
    public const string WelcomeTarget = "about:utilities-reader";

    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly int _maxPayloadBytes;
    private bool _disposed;

    public LightweightWebViewerService(
        HttpMessageHandler? messageHandler = null,
        TimeSpan? timeout = null,
        int maxPayloadBytes = DefaultMaxPayloadBytes)
    {
        _maxPayloadBytes = Math.Max(4096, maxPayloadBytes);

        if (messageHandler is not null)
        {
            _httpClient = new HttpClient(messageHandler, disposeHandler: false);
            _ownsHttpClient = true;
        }
        else
        {
            var handler = new SocketsHttpHandler
            {
                AllowAutoRedirect = true,
                MaxAutomaticRedirections = 5,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
                PooledConnectionLifetime = TimeSpan.FromMinutes(2)
            };
            _httpClient = new HttpClient(handler, disposeHandler: true);
            _ownsHttpClient = true;
        }

        _httpClient.Timeout = timeout ?? TimeSpan.FromSeconds(15);
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("WinUIToolbox-LightweightReader/1.0 (+NoJS)");
        _httpClient.DefaultRequestHeaders.Accept.ParseAdd("text/html,application/xhtml+xml,text/plain;q=0.9,*/*;q=0.5");
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }

    public async Task<WebDocumentResult> LoadAsync(string? urlOrPath, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        string target = (urlOrPath ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(target) || string.Equals(target, WelcomeTarget, StringComparison.OrdinalIgnoreCase))
        {
            return CreateWelcomeDocument();
        }

        // Local file path or file:// URI
        if (TryResolveLocalFilePath(target, out string localPath))
        {
            return await LoadLocalFileAsync(target, localPath, cancellationToken).ConfigureAwait(false);
        }

        // HTTP/HTTPS URL
        string normalizedUrl = NormalizeWebUrl(target);
        if (!Uri.TryCreate(normalizedUrl, UriKind.Absolute, out Uri? requestUri) ||
            (requestUri.Scheme != Uri.UriSchemeHttp && requestUri.Scheme != Uri.UriSchemeHttps))
        {
            return ErrorDocument(target, $"Unsupported URL or missing local file: '{target}'. Enter an http(s):// URL or a valid local .html path.");
        }

        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
            using HttpResponseMessage response = await _httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);

            Uri finalUri = response.RequestMessage?.RequestUri ?? requestUri;
            string mediaType = response.Content.Headers.ContentType?.MediaType ?? "application/octet-stream";
            string? charSet = response.Content.Headers.ContentType?.CharSet;

            await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            (byte[] bytes, bool truncated) = await ReadBoundedBytesAsync(stream, _maxPayloadBytes, cancellationToken).ConfigureAwait(false);
            sw.Stop();

            var warnings = new List<string>();
            if (!response.IsSuccessStatusCode)
            {
                warnings.Add($"HTTP {(int)response.StatusCode} {response.ReasonPhrase ?? response.StatusCode.ToString()} returned by server.");
            }

            if (!string.Equals(finalUri.AbsoluteUri, requestUri.AbsoluteUri, StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add($"Redirected to {finalUri.AbsoluteUri}.");
            }

            if (truncated)
            {
                warnings.Add($"Response payload exceeded {ScratchDiskService.FormatBytes(_maxPayloadBytes)} safety cap and was truncated.");
            }

            bool isHtml = mediaType.Contains("html", StringComparison.OrdinalIgnoreCase) ||
                          mediaType.Contains("xhtml", StringComparison.OrdinalIgnoreCase);

            if (!isHtml)
            {
                warnings.Add($"Non-HTML content type '{mediaType}' — rendered as safe plain text.");
            }

            Encoding encoding = ResolveEncoding(charSet, bytes);
            string rawContent = encoding.GetString(bytes);

            if (!isHtml)
            {
                return BuildPlainTextDocument(
                    requestedTarget: target,
                    finalUrl: finalUri.AbsoluteUri,
                    isLocalFile: false,
                    statusCode: (int)response.StatusCode,
                    statusText: $"{(int)response.StatusCode} {response.ReasonPhrase}",
                    contentType: mediaType,
                    payloadBytes: bytes.Length,
                    wasTruncated: truncated,
                    elapsedMs: sw.ElapsedMilliseconds,
                    rawText: rawContent,
                    warnings: warnings);
            }

            return ParseHtml(
                rawHtml: rawContent,
                finalUri: finalUri,
                requestedTarget: target,
                isLocalFile: false,
                statusCode: (int)response.StatusCode,
                statusText: $"{(int)response.StatusCode} {response.ReasonPhrase}",
                contentType: mediaType,
                payloadBytes: bytes.Length,
                wasTruncated: truncated,
                elapsedMs: sw.ElapsedMilliseconds,
                initialWarnings: warnings);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            sw.Stop();
            return ErrorDocument(target, $"Failed to fetch '{normalizedUrl}': {ex.Message}", sw.ElapsedMilliseconds);
        }
    }

    private async Task<WebDocumentResult> LoadLocalFileAsync(string requestedTarget, string localPath, CancellationToken cancellationToken)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            if (!File.Exists(localPath))
            {
                return ErrorDocument(requestedTarget, $"Local file not found: '{localPath}'.");
            }

            await using var fs = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            (byte[] bytes, bool truncated) = await ReadBoundedBytesAsync(fs, _maxPayloadBytes, cancellationToken).ConfigureAwait(false);
            sw.Stop();

            var warnings = new List<string>();
            if (truncated)
            {
                warnings.Add($"Local file exceeded {ScratchDiskService.FormatBytes(_maxPayloadBytes)} safety cap and was truncated.");
            }

            string ext = Path.GetExtension(localPath);
            bool isHtml = ext.Equals(".html", StringComparison.OrdinalIgnoreCase) ||
                          ext.Equals(".htm", StringComparison.OrdinalIgnoreCase) ||
                          ext.Equals(".xhtml", StringComparison.OrdinalIgnoreCase);

            Uri fileUri = new(Path.GetFullPath(localPath));
            Encoding encoding = ResolveEncoding(null, bytes);
            string rawContent = encoding.GetString(bytes);

            if (!isHtml)
            {
                warnings.Add($"Local non-HTML file ({(string.IsNullOrEmpty(ext) ? "no extension" : ext)}) rendered as plain text.");
                return BuildPlainTextDocument(
                    requestedTarget: requestedTarget,
                    finalUrl: localPath,
                    isLocalFile: true,
                    statusCode: 200,
                    statusText: "Local File",
                    contentType: "text/plain",
                    payloadBytes: bytes.Length,
                    wasTruncated: truncated,
                    elapsedMs: sw.ElapsedMilliseconds,
                    rawText: rawContent,
                    warnings: warnings);
            }

            return ParseHtml(
                rawHtml: rawContent,
                finalUri: fileUri,
                requestedTarget: requestedTarget,
                isLocalFile: true,
                statusCode: 200,
                statusText: "Local HTML",
                contentType: "text/html",
                payloadBytes: bytes.Length,
                wasTruncated: truncated,
                elapsedMs: sw.ElapsedMilliseconds,
                initialWarnings: warnings);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            sw.Stop();
            return ErrorDocument(requestedTarget, $"Failed to read local file '{localPath}': {ex.Message}", sw.ElapsedMilliseconds);
        }
    }

    /// <summary>
    /// Pure-C# HTML reader parser (no JS execution, no DOM engine dependency).
    /// Extracts title, meta description, H1-H3 headings, clean decoded readable paragraphs
    /// (with script/style/noscript stripped), and accurately resolved links honoring <c>&lt;base href&gt;</c>.
    /// </summary>
    public static WebDocumentResult ParseHtml(
        string rawHtml,
        Uri? finalUri,
        string? requestedTarget = null,
        bool isLocalFile = false,
        int? statusCode = 200,
        string statusText = "200 OK",
        string contentType = "text/html",
        long? payloadBytes = null,
        bool wasTruncated = false,
        long elapsedMs = 0,
        IEnumerable<string>? initialWarnings = null)
    {
        string html = rawHtml ?? string.Empty;
        var warnings = initialWarnings is not null ? new List<string>(initialWarnings) : new List<string>();

        // 1. Resolve <base href="..."> against finalUri
        Uri? effectiveBaseUri = finalUri;
        Match baseMatch = BaseTagRegex().Match(html);
        if (baseMatch.Success)
        {
            string? rawBaseHref = ExtractAttribute(baseMatch.Groups["attrs"].Value, "href");
            if (!string.IsNullOrWhiteSpace(rawBaseHref))
            {
                string decodedBase = WebUtility.HtmlDecode(rawBaseHref.Trim());
                if (TryResolveUri(finalUri, decodedBase, out Uri? resolvedBase))
                {
                    effectiveBaseUri = resolvedBase;
                }
            }
        }

        // 2. Remove HTML comments, <script>, <style>, <noscript>, <svg>, <template> before text/heading/link extraction
        string sanitized = CommentRegex().Replace(html, " ");
        sanitized = DangerousBlockRegex().Replace(sanitized, " ");

        // 3. Extract <title>
        string title = string.Empty;
        Match titleMatch = TitleRegex().Match(sanitized);
        if (titleMatch.Success)
        {
            title = NormalizeInlineWhitespace(WebUtility.HtmlDecode(StripTags(titleMatch.Groups[1].Value)));
        }

        if (string.IsNullOrWhiteSpace(title))
        {
            title = finalUri is not null
                ? (finalUri.IsFile ? Path.GetFileName(finalUri.LocalPath) : finalUri.Host)
                : "Untitled Document";
        }

        // 4. Extract <meta name="description" ...> or og:description
        string metaDescription = ExtractMetaDescription(sanitized);

        // 5. Extract H1-H3 headings
        var headings = new List<WebHeading>();
        foreach (Match hMatch in HeadingRegex().Matches(sanitized))
        {
            int level = hMatch.Groups[1].Value[0] - '0';
            string text = NormalizeInlineWhitespace(WebUtility.HtmlDecode(StripTags(hMatch.Groups[2].Value)));
            if (!string.IsNullOrWhiteSpace(text))
            {
                headings.Add(new WebHeading(level, text));
            }
        }

        // 6. Extract <a href="..."> links and resolve against effectiveBaseUri
        var links = new List<WebLinkItem>();
        var seenLinks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match aMatch in AnchorRegex().Matches(sanitized))
        {
            string attrs = aMatch.Groups["attrs"].Value;
            string? rawHrefAttr = ExtractAttribute(attrs, "href");
            if (string.IsNullOrWhiteSpace(rawHrefAttr))
            {
                continue;
            }

            string decodedHref = WebUtility.HtmlDecode(rawHrefAttr.Trim());
            if (string.IsNullOrWhiteSpace(decodedHref))
            {
                continue;
            }

            string innerText = NormalizeInlineWhitespace(WebUtility.HtmlDecode(StripTags(aMatch.Groups["inner"].Value)));
            if (string.IsNullOrWhiteSpace(innerText))
            {
                innerText = ExtractAttribute(attrs, "title")
                            ?? ExtractAttribute(attrs, "aria-label")
                            ?? decodedHref;
                innerText = NormalizeInlineWhitespace(WebUtility.HtmlDecode(innerText));
            }

            (string resolvedUrl, bool isNavigable, bool isExternal) = ResolveLink(effectiveBaseUri, finalUri, decodedHref);
            string dedupeKey = $"{innerText}|{resolvedUrl}";
            if (seenLinks.Add(dedupeKey))
            {
                links.Add(new WebLinkItem(innerText, decodedHref, resolvedUrl, isNavigable, isExternal));
            }
        }

        // 7. Extract readable plain-text paragraphs from <body> (or whole sanitized doc)
        string bodySource = sanitized;
        Match bodyMatch = BodyRegex().Match(sanitized);
        if (bodyMatch.Success)
        {
            bodySource = bodyMatch.Groups[1].Value;
        }
        else
        {
            bodySource = HeadRegex().Replace(bodySource, " ");
        }

        List<string> paragraphs = ExtractParagraphs(bodySource);
        string readableText = string.Join(Environment.NewLine + Environment.NewLine, paragraphs);

        string finalUrlDisplay = finalUri is not null
            ? (finalUri.IsFile ? finalUri.LocalPath : finalUri.AbsoluteUri)
            : (requestedTarget ?? string.Empty);

        string baseDisplay = effectiveBaseUri is not null
            ? (effectiveBaseUri.IsFile ? effectiveBaseUri.LocalPath : effectiveBaseUri.AbsoluteUri)
            : finalUrlDisplay;

        long byteLen = payloadBytes ?? Encoding.UTF8.GetByteCount(html);

        return new WebDocumentResult(
            Success: true,
            RequestedTarget: requestedTarget ?? finalUrlDisplay,
            FinalUrl: finalUrlDisplay,
            EffectiveBaseUrl: baseDisplay,
            IsLocalFile: isLocalFile || (finalUri?.IsFile ?? false),
            StatusCode: statusCode,
            StatusText: statusText,
            ContentType: contentType,
            PayloadBytes: byteLen,
            WasTruncated: wasTruncated,
            ElapsedMs: elapsedMs,
            Title: title,
            MetaDescription: metaDescription,
            Headings: headings,
            Paragraphs: paragraphs,
            ReadableText: readableText,
            Links: links,
            Warnings: warnings,
            RawHtml: html);
    }

    public static WebDocumentResult CreateWelcomeDocument()
    {
        string html = CreateWelcomeHtml();
        return ParseHtml(
            rawHtml: html,
            finalUri: new Uri("https://docs.winuitoolbox.local/utilities/reader/index.html"),
            requestedTarget: WelcomeTarget,
            isLocalFile: false,
            statusCode: 200,
            statusText: "Built-In Safe Reader",
            contentType: "text/html",
            elapsedMs: 0);
    }

    public static string CreateWelcomeHtml() =>
        """
        <!DOCTYPE html>
        <html lang="en">
        <head>
          <meta charset="utf-8" />
          <title>Lightweight Safe Web Reader — No-JS Mode</title>
          <meta name="description" content="Pure-C# HTML reader that fetches web pages or local .html files with zero JavaScript execution and a strict 2 MiB payload safety cap." />
          <base href="https://example.com/docs/" />
          <style>body { color: #222; font-family: sans-serif; }</style>
          <script>window.alert('This script is never executed and is completely stripped!');</script>
        </head>
        <body>
          <h1>Lightweight Safe HTML &amp; Web Reader</h1>
          <p>Enter any <strong>https://</strong> URL or open a local <strong>.html</strong> file above to inspect clean readable text, document headings, resolved links, and raw HTML source — with zero JavaScript execution.</p>
          <h2>Built-In Safety Guarantees</h2>
          <ul>
            <li>Zero JavaScript execution — &lt;script&gt;, &lt;style&gt;, and &lt;noscript&gt; blocks are stripped before rendering.</li>
            <li>Bounded 2 MiB payload limit protects memory against oversized responses.</li>
            <li>Accurate relative link resolution honoring &lt;base href&gt;, spaces, and Unicode paths.</li>
            <li>Direct handoff to API Studio to inspect raw headers, status, and response payload.</li>
          </ul>
          <h3>Quick Test Links</h3>
          <p>Click any link in the Links Panel on the right to navigate, or paste a URL into the address bar.</p>
          <a href="https://example.com/">Example Domain (HTTPS)</a>
          <a href="https://www.ietf.org/rfc/rfc9110.txt">RFC 9110 — HTTP Semantics (Plain Text)</a>
          <a href="guide/getting started.html">Relative Space Link (resolves via base href)</a>
          <a href="café/résumé.html">Relative Unicode Link (resolves via base href)</a>
        </body>
        </html>
        """;

    private static WebDocumentResult BuildPlainTextDocument(
        string requestedTarget,
        string finalUrl,
        bool isLocalFile,
        int? statusCode,
        string statusText,
        string contentType,
        long payloadBytes,
        bool wasTruncated,
        long elapsedMs,
        string rawText,
        List<string> warnings)
    {
        var paragraphs = rawText
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split("\n\n", StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Trim())
            .Where(p => p.Length > 0)
            .ToList();

        string title = isLocalFile
            ? Path.GetFileName(finalUrl)
            : (Uri.TryCreate(finalUrl, UriKind.Absolute, out Uri? u) ? $"{u.Host}{u.AbsolutePath}" : finalUrl);

        return new WebDocumentResult(
            Success: true,
            RequestedTarget: requestedTarget,
            FinalUrl: finalUrl,
            EffectiveBaseUrl: finalUrl,
            IsLocalFile: isLocalFile,
            StatusCode: statusCode,
            StatusText: statusText,
            ContentType: contentType,
            PayloadBytes: payloadBytes,
            WasTruncated: wasTruncated,
            ElapsedMs: elapsedMs,
            Title: string.IsNullOrWhiteSpace(title) ? "Plain Text Document" : title,
            MetaDescription: $"Plain text payload ({contentType})",
            Headings: Array.Empty<WebHeading>(),
            Paragraphs: paragraphs,
            ReadableText: rawText,
            Links: Array.Empty<WebLinkItem>(),
            Warnings: warnings,
            RawHtml: rawText);
    }

    private static WebDocumentResult ErrorDocument(string target, string errorMessage, long elapsedMs = 0) =>
        new(
            Success: false,
            RequestedTarget: target,
            FinalUrl: target,
            EffectiveBaseUrl: target,
            IsLocalFile: false,
            StatusCode: null,
            StatusText: "Error",
            ContentType: string.Empty,
            PayloadBytes: 0,
            WasTruncated: false,
            ElapsedMs: elapsedMs,
            Title: "Unable to Load Document",
            MetaDescription: string.Empty,
            Headings: Array.Empty<WebHeading>(),
            Paragraphs: [errorMessage],
            ReadableText: errorMessage,
            Links: Array.Empty<WebLinkItem>(),
            Warnings: [errorMessage],
            RawHtml: string.Empty,
            ErrorMessage: errorMessage);

    private static bool TryResolveLocalFilePath(string target, out string localPath)
    {
        if (target.StartsWith("file://", StringComparison.OrdinalIgnoreCase) &&
            Uri.TryCreate(target, UriKind.Absolute, out Uri? fileUri) &&
            fileUri.IsFile)
        {
            localPath = fileUri.LocalPath;
            return true;
        }

        // Windows drive letter path (C:\...) or UNC path (\\server\...)
        if ((target.Length >= 3 && char.IsLetter(target[0]) && target[1] == ':' && (target[2] is '\\' or '/')) ||
            target.StartsWith(@"\\", StringComparison.Ordinal))
        {
            localPath = target;
            return true;
        }

        if (!target.Contains("://", StringComparison.Ordinal) && File.Exists(target))
        {
            localPath = Path.GetFullPath(target);
            return true;
        }

        localPath = string.Empty;
        return false;
    }

    private static string NormalizeWebUrl(string target)
    {
        if (target.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            target.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return target;
        }

        if (target.StartsWith("//", StringComparison.Ordinal))
        {
            return "https:" + target;
        }

        if (!target.Contains("://", StringComparison.Ordinal) && target.Contains('.', StringComparison.Ordinal))
        {
            return "https://" + target;
        }

        return target;
    }

    private static async Task<(byte[] Bytes, bool Truncated)> ReadBoundedBytesAsync(
        Stream stream,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        using var ms = new MemoryStream(Math.Min(maxBytes, 65536));
        byte[] buffer = new byte[16384];
        int totalRead = 0;
        bool truncated = false;

        while (true)
        {
            int remaining = maxBytes - totalRead;
            if (remaining <= 0)
            {
                // Probe 1 extra byte to see if the stream actually had more data.
                int extra = await stream.ReadAsync(buffer.AsMemory(0, 1), cancellationToken).ConfigureAwait(false);
                if (extra > 0)
                {
                    truncated = true;
                }
                break;
            }

            int toRead = Math.Min(buffer.Length, remaining);
            int bytesRead = await stream.ReadAsync(buffer.AsMemory(0, toRead), cancellationToken).ConfigureAwait(false);
            if (bytesRead == 0)
            {
                break;
            }

            ms.Write(buffer, 0, bytesRead);
            totalRead += bytesRead;
        }

        return (ms.ToArray(), truncated);
    }

    private static Encoding ResolveEncoding(string? headerCharSet, byte[] bytes)
    {
        if (!string.IsNullOrWhiteSpace(headerCharSet))
        {
            string cleaned = headerCharSet.Trim().Trim('"', '\'');
            try
            {
                return Encoding.GetEncoding(cleaned);
            }
            catch
            {
                // Fall back to BOM / meta charset / UTF-8.
            }
        }

        // Check UTF-16 BOMs
        if (bytes.Length >= 2)
        {
            if (bytes[0] == 0xFF && bytes[1] == 0xFE) return Encoding.Unicode;
            if (bytes[0] == 0xFE && bytes[1] == 0xFF) return Encoding.BigEndianUnicode;
        }

        // Peek ASCII head for <meta charset="...">
        int probeLen = Math.Min(bytes.Length, 2048);
        string asciiHead = Encoding.ASCII.GetString(bytes, 0, probeLen);
        Match charsetMatch = MetaCharsetRegex().Match(asciiHead);
        if (charsetMatch.Success)
        {
            string declared = charsetMatch.Groups[1].Value.Trim();
            try
            {
                return Encoding.GetEncoding(declared);
            }
            catch
            {
                // Ignore unrecognized charset names.
            }
        }

        return Encoding.UTF8;
    }

    private static string ExtractMetaDescription(string html)
    {
        string? ogFallback = null;
        foreach (Match m in MetaTagRegex().Matches(html))
        {
            string attrs = m.Groups["attrs"].Value;
            string? name = ExtractAttribute(attrs, "name");
            string? prop = ExtractAttribute(attrs, "property");
            string? content = ExtractAttribute(attrs, "content");
            if (string.IsNullOrWhiteSpace(content))
            {
                continue;
            }

            if (string.Equals(name, "description", StringComparison.OrdinalIgnoreCase))
            {
                return NormalizeInlineWhitespace(WebUtility.HtmlDecode(content));
            }

            if (ogFallback is null && string.Equals(prop, "og:description", StringComparison.OrdinalIgnoreCase))
            {
                ogFallback = NormalizeInlineWhitespace(WebUtility.HtmlDecode(content));
            }
        }

        return ogFallback ?? string.Empty;
    }

    private static (string ResolvedUrl, bool IsNavigable, bool IsExternal) ResolveLink(Uri? effectiveBase, Uri? finalUri, string rawHref)
    {
        string trimmed = rawHref.Trim();
        if (trimmed.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("tel:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return (trimmed, false, false);
        }

        if (TryResolveUri(effectiveBase, trimmed, out Uri? resolved) && resolved is not null)
        {
            bool navigable = resolved.Scheme == Uri.UriSchemeHttp ||
                             resolved.Scheme == Uri.UriSchemeHttps ||
                             resolved.Scheme == Uri.UriSchemeFile;

            bool external = finalUri is not null &&
                            !finalUri.IsFile &&
                            !resolved.IsFile &&
                            !string.Equals(finalUri.Host, resolved.Host, StringComparison.OrdinalIgnoreCase);

            string display = resolved.IsFile ? resolved.LocalPath : resolved.AbsoluteUri;
            return (display, navigable, external);
        }

        return (trimmed, false, false);
    }

    /// <summary>
    /// Resolves absolute or relative URIs (including Unicode characters and unencoded spaces)
    /// against an optional base URI.
    /// </summary>
    public static bool TryResolveUri(Uri? baseUri, string rawReference, out Uri? resolved)
    {
        string reference = (rawReference ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(reference))
        {
            resolved = null;
            return false;
        }

        // Escape literal spaces so Uri resolution never fails on unencoded paths like "my guide.html".
        string safeRef = reference.Replace(" ", "%20", StringComparison.Ordinal);

        if (Uri.TryCreate(safeRef, UriKind.Absolute, out Uri? abs))
        {
            resolved = abs;
            return true;
        }

        if (baseUri is not null && Uri.TryCreate(baseUri, safeRef, out Uri? combined))
        {
            resolved = combined;
            return true;
        }

        // Fallback if reference contains brackets or unusual characters
        if (baseUri is not null)
        {
            string escaped = Uri.EscapeDataString(reference)
                .Replace("%2F", "/", StringComparison.OrdinalIgnoreCase)
                .Replace("%3A", ":", StringComparison.OrdinalIgnoreCase)
                .Replace("%3F", "?", StringComparison.OrdinalIgnoreCase)
                .Replace("%26", "&", StringComparison.OrdinalIgnoreCase)
                .Replace("%3D", "=", StringComparison.OrdinalIgnoreCase)
                .Replace("%23", "#", StringComparison.OrdinalIgnoreCase);

            if (Uri.TryCreate(baseUri, escaped, out Uri? fallback))
            {
                resolved = fallback;
                return true;
            }
        }

        resolved = null;
        return false;
    }

    private static List<string> ExtractParagraphs(string bodyHtml)
    {
        // Insert clear structural breaks around list items, line breaks, and block elements.
        string text = ListItemOpenRegex().Replace(bodyHtml, "\n• ");
        text = BrHrRegex().Replace(text, "\n");
        text = BlockTagRegex().Replace(text, "\n\n");
        text = StripTags(text);
        text = WebUtility.HtmlDecode(text);
        text = text.Replace('\u00A0', ' '); // non-breaking space

        var paragraphs = new List<string>();
        string[] blocks = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        var currentPara = new StringBuilder();

        void FlushCurrent()
        {
            string cleaned = NormalizeInlineWhitespace(currentPara.ToString());
            if (!string.IsNullOrEmpty(cleaned))
            {
                paragraphs.Add(cleaned);
            }
            currentPara.Clear();
        }

        foreach (string rawLine in blocks)
        {
            string line = NormalizeInlineWhitespace(rawLine);
            if (string.IsNullOrEmpty(line))
            {
                FlushCurrent();
                continue;
            }

            if (line.StartsWith("• ", StringComparison.Ordinal))
            {
                FlushCurrent();
                paragraphs.Add(line);
                continue;
            }

            if (currentPara.Length > 0)
            {
                currentPara.Append(' ');
            }
            currentPara.Append(line);
        }

        FlushCurrent();
        return paragraphs;
    }

    private static string? ExtractAttribute(string attrs, string attrName)
    {
        if (string.IsNullOrWhiteSpace(attrs))
        {
            return null;
        }

        foreach (Match m in AttributeRegex().Matches(attrs))
        {
            if (string.Equals(m.Groups["name"].Value, attrName, StringComparison.OrdinalIgnoreCase))
            {
                if (m.Groups["dq"].Success) return m.Groups["dq"].Value;
                if (m.Groups["sq"].Success) return m.Groups["sq"].Value;
                if (m.Groups["uq"].Success) return m.Groups["uq"].Value;
                return string.Empty;
            }
        }

        return null;
    }

    private static string StripTags(string html)
    {
        string noInline = InlineTagRegex().Replace(html, string.Empty);
        return AnyTagRegex().Replace(noInline, " ");
    }

    private static string NormalizeInlineWhitespace(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        return MultiWhitespaceRegex().Replace(text.Trim(), " ");
    }

    [GeneratedRegex(@"<!--[\s\S]*?-->", RegexOptions.CultureInvariant)]
    private static partial Regex CommentRegex();

    [GeneratedRegex(@"<(script|style|noscript|svg|template)\b[^>]*>[\s\S]*?</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DangerousBlockRegex();

    [GeneratedRegex(@"<head\b[^>]*>[\s\S]*?</head\s*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HeadRegex();

    [GeneratedRegex(@"<body\b[^>]*>([\s\S]*?)</body\s*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BodyRegex();

    [GeneratedRegex(@"<title\b[^>]*>([\s\S]*?)</title\s*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TitleRegex();

    [GeneratedRegex(@"<base\b(?<attrs>[^>]*)/?>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BaseTagRegex();

    [GeneratedRegex(@"<meta\b(?<attrs>[^>]*)/?>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MetaTagRegex();

    [GeneratedRegex(@"charset\s*=\s*[""']?([A-Za-z0-9._-]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MetaCharsetRegex();

    [GeneratedRegex(@"<h([1-3])\b[^>]*>([\s\S]*?)</h\1\s*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HeadingRegex();

    [GeneratedRegex(@"<a\b(?<attrs>[^>]*)>(?<inner>[\s\S]*?)</a\s*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AnchorRegex();

    [GeneratedRegex(@"(?<name>[A-Za-z_:][-A-Za-z0-9_:.]*)\s*=\s*(?:""(?<dq>[^""]*)""|'(?<sq>[^']*)'|(?<uq>[^\s""'=<>`]+))", RegexOptions.CultureInvariant)]
    private static partial Regex AttributeRegex();

    [GeneratedRegex(@"<li\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ListItemOpenRegex();

    [GeneratedRegex(@"<(?:br|hr)\b[^>]*/?>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BrHrRegex();

    [GeneratedRegex(@"</?(?:p|div|section|article|main|aside|header|footer|nav|h[1-6]|ul|ol|li|blockquote|pre|table|thead|tbody|tr|td|th|dl|dt|dd|figure|figcaption)\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BlockTagRegex();

    [GeneratedRegex(@"</?(?:span|b|strong|i|em|u|s|a|code|kbd|samp|var|small|sub|sup|mark|abbr|time|label|del|ins|cite|q|font)\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InlineTagRegex();

    [GeneratedRegex(@"<[^>]+>", RegexOptions.CultureInvariant)]
    private static partial Regex AnyTagRegex();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex MultiWhitespaceRegex();
}
