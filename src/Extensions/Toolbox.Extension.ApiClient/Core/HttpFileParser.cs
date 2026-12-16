using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Toolbox.Extension.ApiClient.Core;

/// <summary>
/// Parses VS Code REST Client / JetBrains <c>.http</c> files into structured
/// <see cref="HttpRequestDefinition"/> items (including file-level <c>@var = value</c> variables).
/// </summary>
public static class HttpFileParser
{
    public sealed class ParsedHttpFile
    {
        public Dictionary<string, string> Variables { get; } = new(StringComparer.OrdinalIgnoreCase);

        public List<HttpRequestDefinition> Requests { get; } = new();
    }

    public static ParsedHttpFile Parse(string? content)
    {
        var result = new ParsedHttpFile();
        if (string.IsNullOrWhiteSpace(content))
        {
            return result;
        }

        string[] lines = content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var blocks = new List<(string? Title, List<string> Lines)>();

        string? currentTitle = null;
        var currentLines = new List<string>();

        foreach (string rawLine in lines)
        {
            string trimmed = rawLine.Trim();

            if (trimmed.StartsWith("###", StringComparison.Ordinal))
            {
                if (currentLines.Count > 0)
                {
                    blocks.Add((currentTitle, currentLines));
                    currentLines = new List<string>();
                }

                string titleText = trimmed[3..].Trim();
                currentTitle = string.IsNullOrEmpty(titleText) ? null : titleText;
                continue;
            }

            // Capture file-level @var = value declarations appearing before a request line.
            if (trimmed.StartsWith('@') && trimmed.Contains('='))
            {
                int eq = trimmed.IndexOf('=');
                string varName = trimmed[1..eq].Trim();
                string varVal = trimmed[(eq + 1)..].Trim();
                if (!string.IsNullOrEmpty(varName))
                {
                    result.Variables[varName] = varVal;
                    continue;
                }
            }

            currentLines.Add(rawLine);
        }

        if (currentLines.Count > 0)
        {
            blocks.Add((currentTitle, currentLines));
        }

        int requestNumber = 0;
        foreach ((string? title, List<string> blockLines) in blocks)
        {
            HttpRequestDefinition? parsed = ParseBlock(blockLines, title, result.Variables, ++requestNumber);
            if (parsed is not null)
            {
                result.Requests.Add(parsed);
            }
        }

        return result;
    }

    public static string ToHttpFile(HttpRequestDefinition request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(request.Name))
        {
            sb.AppendLine($"### {request.Name}");
        }

        string url = QueryStringHelper.BuildUrl(request.Url, request.QueryParams);
        string method = string.IsNullOrWhiteSpace(request.Method) ? "GET" : request.Method.Trim().ToUpperInvariant();
        sb.AppendLine($"{method} {url}");

        foreach (KeyValueEntry header in request.Headers.Where(h => h.Enabled && !string.IsNullOrWhiteSpace(h.Key)))
        {
            sb.AppendLine($"{header.Key.Trim()}: {header.Value}");
        }

        if (request.AuthType == ApiAuthType.Bearer && !string.IsNullOrWhiteSpace(request.AuthConfig.BearerToken))
        {
            sb.AppendLine($"Authorization: Bearer {request.AuthConfig.BearerToken}");
        }
        else if (request.AuthType == ApiAuthType.ApiKey &&
                 request.AuthConfig.ApiKeyLocation == ApiKeyLocation.Header &&
                 !string.IsNullOrWhiteSpace(request.AuthConfig.ApiKeyName))
        {
            sb.AppendLine($"{request.AuthConfig.ApiKeyName}: {request.AuthConfig.ApiKeyValue}");
        }

        if (request.BodyMode == HttpBodyMode.Json && !string.IsNullOrWhiteSpace(request.BodyText))
        {
            if (!request.Headers.Any(h => h.Enabled && string.Equals(h.Key, "Content-Type", StringComparison.OrdinalIgnoreCase)))
            {
                sb.AppendLine("Content-Type: application/json");
            }

            sb.AppendLine();
            sb.AppendLine(request.BodyText);
        }
        else if (request.BodyMode == HttpBodyMode.Raw && !string.IsNullOrEmpty(request.BodyText))
        {
            if (!request.Headers.Any(h => h.Enabled && string.Equals(h.Key, "Content-Type", StringComparison.OrdinalIgnoreCase)))
            {
                sb.AppendLine($"Content-Type: {request.RawContentType}");
            }

            sb.AppendLine();
            sb.AppendLine(request.BodyText);
        }
        else if (request.BodyMode == HttpBodyMode.FormUrlEncoded && request.FormFields.Any(f => f.Enabled && !string.IsNullOrWhiteSpace(f.Key)))
        {
            if (!request.Headers.Any(h => h.Enabled && string.Equals(h.Key, "Content-Type", StringComparison.OrdinalIgnoreCase)))
            {
                sb.AppendLine("Content-Type: application/x-www-form-urlencoded");
            }

            sb.AppendLine();
            string formBody = string.Join("&", request.FormFields
                .Where(f => f.Enabled && !string.IsNullOrWhiteSpace(f.Key))
                .Select(f => $"{Uri.EscapeDataString(f.Key)}={Uri.EscapeDataString(f.Value)}"));
            sb.AppendLine(formBody);
        }

        return sb.ToString();
    }

    private static HttpRequestDefinition? ParseBlock(
        List<string> lines,
        string? title,
        Dictionary<string, string> fileVariables,
        int index)
    {
        int i = 0;
        // Skip leading blank/comment lines
        while (i < lines.Count)
        {
            string trimmed = lines[i].Trim();
            if (string.IsNullOrEmpty(trimmed) ||
                trimmed.StartsWith('#') ||
                trimmed.StartsWith("//", StringComparison.Ordinal))
            {
                i++;
                continue;
            }

            break;
        }

        if (i >= lines.Count)
        {
            return null;
        }

        string requestLine = lines[i++].Trim();
        string[] tokens = requestLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
        {
            return null;
        }

        string method;
        string url;

        if (tokens.Length == 1)
        {
            method = "GET";
            url = tokens[0];
        }
        else if (HttpRequestDefinition.SupportedMethods.Contains(tokens[0].ToUpperInvariant()))
        {
            method = tokens[0].ToUpperInvariant();
            url = tokens[1];
        }
        else
        {
            method = "GET";
            url = tokens[0];
        }

        // Apply file-level @variables inline if any exist so standalone .http files work out of the box.
        url = VariableInterpolator.Resolve(url, fileVariables);

        var def = new HttpRequestDefinition
        {
            Method = method,
            Url = url,
            QueryParams = QueryStringHelper.ParseQueryParams(url),
            Name = !string.IsNullOrWhiteSpace(title) ? title : $"{method} Request #{index}"
        };

        // Parse headers until first blank line.
        while (i < lines.Count)
        {
            string line = lines[i++];
            string trimmed = line.Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                break;
            }

            if (trimmed.StartsWith('#') || trimmed.StartsWith("//", StringComparison.Ordinal))
            {
                continue;
            }

            int colon = line.IndexOf(':');
            if (colon > 0)
            {
                string key = line[..colon].Trim();
                string value = VariableInterpolator.Resolve(line[(colon + 1)..].Trim(), fileVariables);
                if (!string.IsNullOrEmpty(key))
                {
                    def.Headers.Add(new KeyValueEntry(key, value, enabled: true));
                }
            }
        }

        // Remaining lines are request body.
        if (i < lines.Count)
        {
            string body = string.Join(Environment.NewLine, lines.Skip(i)).Trim();
            if (!string.IsNullOrEmpty(body))
            {
                body = VariableInterpolator.Resolve(body, fileVariables);
                string? contentType = def.Headers
                    .FirstOrDefault(h => string.Equals(h.Key, "Content-Type", StringComparison.OrdinalIgnoreCase))
                    ?.Value;

                if ((contentType is not null && contentType.Contains("json", StringComparison.OrdinalIgnoreCase)) ||
                    (body.StartsWith('{') && body.EndsWith('}')) ||
                    (body.StartsWith('[') && body.EndsWith(']')))
                {
                    def.BodyMode = HttpBodyMode.Json;
                    def.BodyText = ApiRequestExecutor.TryFormatJson(body, out string pretty) ? pretty : body;
                }
                else if (contentType is not null &&
                         contentType.Contains("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase))
                {
                    def.BodyMode = HttpBodyMode.FormUrlEncoded;
                    foreach (string seg in body.Split('&', StringSplitOptions.RemoveEmptyEntries))
                    {
                        int eq = seg.IndexOf('=');
                        if (eq >= 0)
                        {
                            def.FormFields.Add(new KeyValueEntry(
                                Uri.UnescapeDataString(seg[..eq].Replace('+', ' ')),
                                Uri.UnescapeDataString(seg[(eq + 1)..].Replace('+', ' '))));
                        }
                    }
                }
                else
                {
                    def.BodyMode = HttpBodyMode.Raw;
                    def.BodyText = body;
                    if (!string.IsNullOrWhiteSpace(contentType))
                    {
                        def.RawContentType = contentType.Split(';')[0].Trim();
                    }
                }
            }
        }

        return def;
    }
}
