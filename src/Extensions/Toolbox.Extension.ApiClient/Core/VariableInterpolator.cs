using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Toolbox.Extension.ApiClient.Core;

/// <summary>
/// Resolves <c>{{variableName}}</c> placeholders across URLs, headers, query parameters,
/// authentication settings, and request bodies, and extracts unresolved variables for warnings.
/// </summary>
public static partial class VariableInterpolator
{
    [GeneratedRegex(@"\{\{\s*(\$?[A-Za-z0-9_.-]+)\s*\}\}", RegexOptions.CultureInvariant)]
    private static partial Regex PlaceholderRegex();

    public static string Resolve(string? input, ApiEnvironment? environment) =>
        Resolve(input, environment?.Variables);

    public static string Resolve(string? input, IReadOnlyDictionary<string, string>? variables)
    {
        if (string.IsNullOrEmpty(input))
        {
            return input ?? string.Empty;
        }

        return PlaceholderRegex().Replace(input, match =>
        {
            string name = match.Groups[1].Value;
            if (TryResolveVariable(name, variables, out string? resolvedValue))
            {
                return resolvedValue!;
            }

            return match.Value;
        });
    }

    public static IReadOnlyList<string> FindAllVariables(string? input)
    {
        var results = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        CollectVariables(input, results, seen);
        return results;
    }

    public static IReadOnlyList<string> FindUnresolvedVariables(string? input, ApiEnvironment? environment) =>
        FindUnresolvedVariables(input, environment?.Variables);

    public static IReadOnlyList<string> FindUnresolvedVariables(
        string? input,
        IReadOnlyDictionary<string, string>? variables)
    {
        if (string.IsNullOrEmpty(input))
        {
            return Array.Empty<string>();
        }

        var unresolved = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (Match match in PlaceholderRegex().Matches(input))
        {
            string name = match.Groups[1].Value;
            if (!TryResolveVariable(name, variables, out _) && seen.Add(name))
            {
                unresolved.Add(name);
            }
        }

        return unresolved;
    }

    public static IReadOnlyList<string> FindUnresolvedVariables(
        HttpRequestDefinition request,
        ApiEnvironment? environment) =>
        FindUnresolvedVariables(request, environment?.Variables);

    public static IReadOnlyList<string> FindUnresolvedVariables(
        HttpRequestDefinition request,
        IReadOnlyDictionary<string, string>? variables)
    {
        ArgumentNullException.ThrowIfNull(request);

        var unresolved = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Inspect(string? text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return;
            }

            foreach (Match match in PlaceholderRegex().Matches(text))
            {
                string name = match.Groups[1].Value;
                if (!TryResolveVariable(name, variables, out _) && seen.Add(name))
                {
                    unresolved.Add(name);
                }
            }
        }

        Inspect(request.Url);

        foreach (KeyValueEntry param in request.QueryParams)
        {
            if (param.Enabled)
            {
                Inspect(param.Key);
                Inspect(param.Value);
            }
        }

        foreach (KeyValueEntry header in request.Headers)
        {
            if (header.Enabled)
            {
                Inspect(header.Key);
                Inspect(header.Value);
            }
        }

        switch (request.BodyMode)
        {
            case HttpBodyMode.Json:
            case HttpBodyMode.Raw:
                Inspect(request.BodyText);
                break;
            case HttpBodyMode.FormUrlEncoded:
                foreach (KeyValueEntry field in request.FormFields)
                {
                    if (field.Enabled)
                    {
                        Inspect(field.Key);
                        Inspect(field.Value);
                    }
                }
                break;
        }

        switch (request.AuthType)
        {
            case ApiAuthType.Bearer:
                Inspect(request.AuthConfig.BearerToken);
                break;
            case ApiAuthType.Basic:
                Inspect(request.AuthConfig.BasicUsername);
                Inspect(request.AuthConfig.BasicPassword);
                break;
            case ApiAuthType.ApiKey:
                Inspect(request.AuthConfig.ApiKeyName);
                Inspect(request.AuthConfig.ApiKeyValue);
                break;
        }

        return unresolved;
    }

    public static HttpRequestDefinition InterpolateRequest(
        HttpRequestDefinition request,
        ApiEnvironment? environment) =>
        InterpolateRequest(request, environment?.Variables);

    public static HttpRequestDefinition InterpolateRequest(
        HttpRequestDefinition request,
        IReadOnlyDictionary<string, string>? variables)
    {
        ArgumentNullException.ThrowIfNull(request);

        HttpRequestDefinition resolved = request.Clone();
        resolved.Url = Resolve(resolved.Url, variables);

        foreach (KeyValueEntry param in resolved.QueryParams)
        {
            param.Key = Resolve(param.Key, variables);
            param.Value = Resolve(param.Value, variables);
        }

        foreach (KeyValueEntry header in resolved.Headers)
        {
            header.Key = Resolve(header.Key, variables);
            header.Value = Resolve(header.Value, variables);
        }

        resolved.BodyText = Resolve(resolved.BodyText, variables);
        resolved.RawContentType = Resolve(resolved.RawContentType, variables);

        foreach (KeyValueEntry field in resolved.FormFields)
        {
            field.Key = Resolve(field.Key, variables);
            field.Value = Resolve(field.Value, variables);
        }

        resolved.AuthConfig.BearerToken = Resolve(resolved.AuthConfig.BearerToken, variables);
        resolved.AuthConfig.BasicUsername = Resolve(resolved.AuthConfig.BasicUsername, variables);
        resolved.AuthConfig.BasicPassword = Resolve(resolved.AuthConfig.BasicPassword, variables);
        resolved.AuthConfig.ApiKeyName = Resolve(resolved.AuthConfig.ApiKeyName, variables);
        resolved.AuthConfig.ApiKeyValue = Resolve(resolved.AuthConfig.ApiKeyValue, variables);

        return resolved;
    }

    private static bool TryResolveVariable(
        string name,
        IReadOnlyDictionary<string, string>? variables,
        out string? value)
    {
        if (variables is not null)
        {
            if (variables.TryGetValue(name, out string? exact))
            {
                value = exact;
                return true;
            }

            // Support dictionaries that were deserialized with case-sensitive comparer.
            foreach (KeyValuePair<string, string> kv in variables)
            {
                if (string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = kv.Value;
                    return true;
                }
            }
        }

        if (name.StartsWith('$'))
        {
            if (string.Equals(name, "$guid", StringComparison.OrdinalIgnoreCase))
            {
                value = Guid.NewGuid().ToString("D");
                return true;
            }

            if (string.Equals(name, "$timestamp", StringComparison.OrdinalIgnoreCase))
            {
                value = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
                return true;
            }

            if (string.Equals(name, "$isoTimestamp", StringComparison.OrdinalIgnoreCase))
            {
                value = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
                return true;
            }
        }

        value = null;
        return false;
    }

    private static void CollectVariables(string? input, List<string> target, HashSet<string> seen)
    {
        if (string.IsNullOrEmpty(input))
        {
            return;
        }

        foreach (Match match in PlaceholderRegex().Matches(input))
        {
            string name = match.Groups[1].Value;
            if (seen.Add(name))
            {
                target.Add(name);
            }
        }
    }
}
