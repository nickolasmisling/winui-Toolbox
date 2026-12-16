using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Toolbox.Extension.SnippetVault.Core;

/// <summary>
/// Extracts <c>{{name}}</c> and <c>{{name:defaultValue}}</c> placeholders from snippet templates
/// and expands them cleanly with caller-supplied values or declared defaults.
/// </summary>
public static class SnippetPlaceholderEngine
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(2);

    // Matches {{name}} and {{name:defaultValue}} (defaultValue may include colons, URLs, commas, spaces, etc.).
    private static readonly Regex PlaceholderRegex = new(
        @"\{\{\s*([A-Za-z_][A-Za-z0-9_.\-]*)\s*(?::([^}]*))?\}\}",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    /// <summary>
    /// Extracts unique placeholders in order of first appearance, preserving the first
    /// declared default value and counting total occurrences per placeholder name.
    /// </summary>
    public static IReadOnlyList<SnippetPlaceholder> ExtractPlaceholders(string? template)
    {
        if (string.IsNullOrEmpty(template))
        {
            return Array.Empty<SnippetPlaceholder>();
        }

        var ordered = new List<SnippetPlaceholder>();
        var byName = new Dictionary<string, SnippetPlaceholder>(StringComparer.OrdinalIgnoreCase);

        try
        {
            foreach (Match match in PlaceholderRegex.Matches(template))
            {
                if (!match.Success)
                {
                    continue;
                }

                string name = match.Groups[1].Value;
                bool hasDefault = match.Groups[2].Success;
                string defaultValue = hasDefault ? match.Groups[2].Value : string.Empty;

                if (byName.TryGetValue(name, out SnippetPlaceholder? existing))
                {
                    existing.OccurrenceCount++;
                    if (!existing.HasDefault && hasDefault)
                    {
                        existing.HasDefault = true;
                        existing.DefaultValue = defaultValue;
                    }
                }
                else
                {
                    var created = new SnippetPlaceholder
                    {
                        Name = name,
                        DefaultValue = defaultValue,
                        HasDefault = hasDefault,
                        OccurrenceCount = 1
                    };
                    byName[name] = created;
                    ordered.Add(created);
                }
            }
        }
        catch (RegexMatchTimeoutException)
        {
            // Return whatever placeholders were extracted safely prior to timeout.
        }

        return ordered;
    }

    /// <summary>
    /// Returns a case-insensitive dictionary pre-populated with each placeholder's declared default value.
    /// </summary>
    public static Dictionary<string, string> GetDefaultValues(string? template)
    {
        var defaults = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (SnippetPlaceholder placeholder in ExtractPlaceholders(template))
        {
            defaults[placeholder.Name] = placeholder.HasDefault ? placeholder.DefaultValue : string.Empty;
        }
        return defaults;
    }

    /// <summary>
    /// Expands all <c>{{name}}</c> and <c>{{name:defaultValue}}</c> placeholders in <paramref name="template"/>.
    /// Resolution order for each placeholder:
    /// 1. Non-empty value from <paramref name="values"/> (case-insensitive lookup),
    /// 2. Inline or previously declared default value on that placeholder,
    /// 3. Original token (when <paramref name="keepUnresolvedTokens"/> is <c>true</c>) or empty string.
    /// </summary>
    public static string Expand(
        string? template,
        IReadOnlyDictionary<string, string>? values = null,
        bool keepUnresolvedTokens = true)
    {
        if (string.IsNullOrEmpty(template))
        {
            return string.Empty;
        }

        // Build case-insensitive lookup of supplied values.
        Dictionary<string, string>? lookup = null;
        if (values is not null && values.Count > 0)
        {
            lookup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, string> pair in values)
            {
                if (!string.IsNullOrWhiteSpace(pair.Key))
                {
                    lookup[pair.Key.Trim()] = pair.Value ?? string.Empty;
                }
            }
        }

        // Collect declared defaults across all occurrences so {{host:localhost}} ... {{host}} shares "localhost".
        var knownDefaults = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (SnippetPlaceholder p in ExtractPlaceholders(template))
        {
            if (p.HasDefault)
            {
                knownDefaults[p.Name] = p.DefaultValue;
            }
        }

        try
        {
            return PlaceholderRegex.Replace(template, match =>
            {
                string name = match.Groups[1].Value;
                bool inlineHasDefault = match.Groups[2].Success;
                string inlineDefault = inlineHasDefault ? match.Groups[2].Value : string.Empty;

                if (lookup is not null &&
                    lookup.TryGetValue(name, out string? supplied) &&
                    !string.IsNullOrEmpty(supplied))
                {
                    return supplied;
                }

                if (inlineHasDefault)
                {
                    return inlineDefault;
                }

                if (knownDefaults.TryGetValue(name, out string? sharedDefault))
                {
                    return sharedDefault;
                }

                return keepUnresolvedTokens ? match.Value : string.Empty;
            });
        }
        catch (RegexMatchTimeoutException)
        {
            return template;
        }
    }
}
