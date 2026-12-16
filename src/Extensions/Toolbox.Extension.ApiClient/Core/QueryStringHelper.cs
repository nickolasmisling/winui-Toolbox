using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace Toolbox.Extension.ApiClient.Core;

/// <summary>
/// Bidirectional helper synchronizing URL query strings with structured key-value rows
/// while preserving <c>{{variable}}</c> placeholders intact.
/// </summary>
public static partial class QueryStringHelper
{
    [GeneratedRegex(@"\{\{\s*\$?[A-Za-z0-9_.-]+\s*\}\}", RegexOptions.CultureInvariant)]
    private static partial Regex PlaceholderRegex();

    public static string ExtractBaseUrl(string? url)
    {
        if (string.IsNullOrEmpty(url))
        {
            return string.Empty;
        }

        int qIndex = url.IndexOf('?');
        int hashIndex = url.IndexOf('#');

        int cutIndex = -1;
        if (qIndex >= 0 && hashIndex >= 0)
        {
            cutIndex = Math.Min(qIndex, hashIndex);
        }
        else if (qIndex >= 0)
        {
            cutIndex = qIndex;
        }
        else if (hashIndex >= 0)
        {
            cutIndex = hashIndex;
        }

        return cutIndex >= 0 ? url[..cutIndex] : url;
    }

    public static string ExtractFragment(string? url)
    {
        if (string.IsNullOrEmpty(url))
        {
            return string.Empty;
        }

        int hashIndex = url.IndexOf('#');
        return hashIndex >= 0 ? url[hashIndex..] : string.Empty;
    }

    public static List<KeyValueEntry> ParseQueryParams(string? url)
    {
        var list = new List<KeyValueEntry>();
        if (string.IsNullOrWhiteSpace(url))
        {
            return list;
        }

        int hashIndex = url.IndexOf('#');
        string withoutFragment = hashIndex >= 0 ? url[..hashIndex] : url;

        int qIndex = withoutFragment.IndexOf('?');
        if (qIndex < 0 || qIndex == withoutFragment.Length - 1)
        {
            return list;
        }

        string query = withoutFragment[(qIndex + 1)..];
        if (string.IsNullOrEmpty(query))
        {
            return list;
        }

        string[] segments = query.Split('&', StringSplitOptions.RemoveEmptyEntries);
        foreach (string segment in segments)
        {
            int eqIndex = segment.IndexOf('=');
            if (eqIndex < 0)
            {
                string keyOnly = DecodeComponent(segment);
                if (!string.IsNullOrEmpty(keyOnly))
                {
                    list.Add(new KeyValueEntry(keyOnly, string.Empty, enabled: true));
                }
            }
            else
            {
                string rawKey = segment[..eqIndex];
                string rawValue = segment[(eqIndex + 1)..];
                list.Add(new KeyValueEntry(DecodeComponent(rawKey), DecodeComponent(rawValue), enabled: true));
            }
        }

        return list;
    }

    public static string BuildUrl(string? baseOrFullUrl, IEnumerable<KeyValueEntry>? queryParams)
    {
        string baseUrl = ExtractBaseUrl(baseOrFullUrl);
        string fragment = ExtractFragment(baseOrFullUrl);

        if (queryParams is null)
        {
            return baseUrl + fragment;
        }

        var parts = new List<string>();
        foreach (KeyValueEntry entry in queryParams)
        {
            if (!entry.Enabled || string.IsNullOrWhiteSpace(entry.Key))
            {
                continue;
            }

            string encodedKey = EncodePreservingPlaceholders(entry.Key);
            string encodedValue = EncodePreservingPlaceholders(entry.Value ?? string.Empty);
            parts.Add($"{encodedKey}={encodedValue}");
        }

        if (parts.Count == 0)
        {
            return baseUrl + fragment;
        }

        return $"{baseUrl}?{string.Join("&", parts)}{fragment}";
    }

    /// <summary>
    /// Updates <paramref name="existingParams"/> from <paramref name="url"/>,
    /// preserving any disabled parameter rows so users don't lose temporarily toggled-off items.
    /// </summary>
    public static List<KeyValueEntry> SyncUrlToParams(string? url, IEnumerable<KeyValueEntry>? existingParams = null)
    {
        List<KeyValueEntry> parsed = ParseQueryParams(url);

        if (existingParams is not null)
        {
            foreach (KeyValueEntry existing in existingParams)
            {
                if (!existing.Enabled && (!string.IsNullOrWhiteSpace(existing.Key) || !string.IsNullOrWhiteSpace(existing.Value)))
                {
                    parsed.Add(existing.Clone());
                }
            }
        }

        return parsed;
    }

    public static string SyncParamsToUrl(string? currentUrl, IEnumerable<KeyValueEntry>? queryParams) =>
        BuildUrl(currentUrl, queryParams);

    private static string DecodeComponent(string raw)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return string.Empty;
        }

        string plusReplaced = raw.Replace('+', ' ');
        try
        {
            return Uri.UnescapeDataString(plusReplaced);
        }
        catch (UriFormatException)
        {
            return plusReplaced;
        }
    }

    private static string EncodePreservingPlaceholders(string raw)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(raw.Length + 8);
        int lastIndex = 0;

        foreach (Match match in PlaceholderRegex().Matches(raw))
        {
            if (match.Index > lastIndex)
            {
                sb.Append(Uri.EscapeDataString(raw[lastIndex..match.Index]));
            }

            sb.Append(match.Value);
            lastIndex = match.Index + match.Length;
        }

        if (lastIndex < raw.Length)
        {
            sb.Append(Uri.EscapeDataString(raw[lastIndex..]));
        }

        return sb.ToString();
    }
}
