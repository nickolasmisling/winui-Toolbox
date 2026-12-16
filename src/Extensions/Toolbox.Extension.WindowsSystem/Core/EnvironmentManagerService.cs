using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using System.Text.Json;

namespace Toolbox.Extension.WindowsSystem.Core;

/// <summary>
/// Manages inspection of Process, User, and Machine Windows environment variables,
/// splits and validates <c>PATH</c> entries (existence &amp; duplicate detection),
/// exports <c>.env</c>/JSON snapshots, and manages non-destructive named Studio Override Profiles.
/// </summary>
public sealed class EnvironmentManagerService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public static EnvironmentVariableTarget ToTarget(EnvVarScope scope) => scope switch
    {
        EnvVarScope.User => EnvironmentVariableTarget.User,
        EnvVarScope.Machine => EnvironmentVariableTarget.Machine,
        _ => EnvironmentVariableTarget.Process
    };

    public IReadOnlyList<EnvVarEntry> GetVariables(EnvVarScope scope)
    {
        var list = new List<EnvVarEntry>();
        try
        {
            IDictionary raw = Environment.GetEnvironmentVariables(ToTarget(scope));
            foreach (DictionaryEntry entry in raw)
            {
                string? name = entry.Key?.ToString();
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                string value = entry.Value?.ToString() ?? string.Empty;
                list.Add(new EnvVarEntry(name, value, scope));
            }
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException)
        {
            // Return empty list gracefully if scope access is restricted.
        }

        list.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
        return list;
    }

    public static IReadOnlyList<EnvVarEntry> FilterVariables(IReadOnlyList<EnvVarEntry> entries, string? searchQuery)
    {
        if (string.IsNullOrWhiteSpace(searchQuery))
        {
            return entries;
        }

        string needle = searchQuery.Trim();
        return entries
            .Where(e =>
                e.Name.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                e.Value.Contains(needle, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    public IReadOnlyList<PathEntryInfo> InspectPath(EnvVarScope scope)
    {
        string? rawPath = null;
        try
        {
            rawPath = Environment.GetEnvironmentVariable("PATH", ToTarget(scope));
        }
        catch
        {
            rawPath = null;
        }

        return AnalyzePathValue(rawPath, scope);
    }

    /// <summary>
    /// Splits a raw semicolon-delimited PATH string into structured entries with existence
    /// and case-insensitive duplicate checks (pure &amp; unit-testable with custom existence predicate).
    /// </summary>
    public static IReadOnlyList<PathEntryInfo> AnalyzePathValue(
        string? rawPath,
        EnvVarScope scope,
        Func<string, bool>? existsChecker = null)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return Array.Empty<PathEntryInfo>();
        }

        Func<string, bool> checkExists = existsChecker ?? (dir =>
        {
            try
            {
                string expanded = Environment.ExpandEnvironmentVariables(dir);
                return Directory.Exists(expanded);
            }
            catch
            {
                return false;
            }
        });

        string[] segments = rawPath.Split(';', StringSplitOptions.RemoveEmptyEntries);
        var normalizedCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var cleaned = new List<string>(segments.Length);

        foreach (string rawSeg in segments)
        {
            string trimmed = rawSeg.Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(trimmed))
            {
                continue;
            }

            cleaned.Add(trimmed);
            string key = NormalizePathComparisonKey(trimmed);
            normalizedCounts[key] = normalizedCounts.TryGetValue(key, out int count) ? count + 1 : 1;
        }

        var result = new List<PathEntryInfo>(cleaned.Count);
        for (int i = 0; i < cleaned.Count; i++)
        {
            string dir = cleaned[i];
            string key = NormalizePathComparisonKey(dir);
            bool isDup = normalizedCounts.TryGetValue(key, out int count) && count > 1;
            bool exists = checkExists(dir);
            result.Add(new PathEntryInfo(
                Directory: dir,
                Exists: exists,
                IsDuplicate: isDup,
                Scope: scope,
                Index: i + 1));
        }

        return result;
    }

    private static string NormalizePathComparisonKey(string path)
    {
        string expanded = Environment.ExpandEnvironmentVariables(path).Trim().Replace('/', '\\');
        if (expanded.Length > 3)
        {
            expanded = expanded.TrimEnd('\\');
        }
        return expanded;
    }

    public static string ExportToDotEnv(IEnumerable<EnvVarEntry> entries)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Exported by WinUI Toolbox - Windows System Suite");
        foreach (EnvVarEntry entry in entries.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
        {
            sb.Append(entry.Name).Append('=').AppendLine(FormatDotEnvValue(entry.Value));
        }
        return sb.ToString();
    }

    public static string ExportToJson(IEnumerable<EnvVarEntry> entries)
    {
        var dict = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (EnvVarEntry entry in entries)
        {
            dict[entry.Name] = entry.Value;
        }
        return JsonSerializer.Serialize(dict, JsonOptions);
    }

    public static string ExportProfileToDotEnv(StudioEnvProfile profile)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# Studio Override Profile: {profile.Name}");
        if (!string.IsNullOrWhiteSpace(profile.Description))
        {
            sb.AppendLine($"# {profile.Description}");
        }
        foreach (KeyValuePair<string, string> kvp in profile.Overrides.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            sb.Append(kvp.Key).Append('=').AppendLine(FormatDotEnvValue(kvp.Value));
        }
        return sb.ToString();
    }

    public static string ExportProfileToPowerShell(StudioEnvProfile profile)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# PowerShell Session Overrides: {profile.Name}");
        foreach (KeyValuePair<string, string> kvp in profile.Overrides.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            string escaped = kvp.Value.Replace("'", "''", StringComparison.Ordinal);
            sb.AppendLine($"$env:{kvp.Key} = '{escaped}'");
        }
        return sb.ToString();
    }

    public static IReadOnlyList<(string Name, string EffectiveValue, string? OriginalValue, bool IsNew, bool IsOverridden)> PreviewProfileEffects(
        IReadOnlyList<EnvVarEntry> baseVariables,
        StudioEnvProfile profile)
    {
        var baseMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (EnvVarEntry entry in baseVariables)
        {
            baseMap[entry.Name] = entry.Value;
        }

        var effects = new List<(string Name, string EffectiveValue, string? OriginalValue, bool IsNew, bool IsOverridden)>();
        foreach (KeyValuePair<string, string> kvp in profile.Overrides.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            bool existed = baseMap.TryGetValue(kvp.Key, out string? existing);
            effects.Add((
                Name: kvp.Key,
                EffectiveValue: kvp.Value,
                OriginalValue: existed ? existing : null,
                IsNew: !existed,
                IsOverridden: existed));
        }

        return effects;
    }

    public static List<StudioEnvProfile> CreateDefaultProfiles()
    {
        return
        [
            new StudioEnvProfile
            {
                Id = "dotnet-dev",
                Name = ".NET Verbose Development",
                Description = "Child-process overrides for ASP.NET Core Development & detailed MSBuild diagnostics (never mutates OS vars).",
                Overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["DOTNET_ENVIRONMENT"] = "Development",
                    ["ASPNETCORE_ENVIRONMENT"] = "Development",
                    ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1",
                    ["DOTNET_NOLOGO"] = "true"
                },
                UpdatedUtc = DateTimeOffset.UtcNow
            },
            new StudioEnvProfile
            {
                Id = "node-debug",
                Name = "Node.js Local Debug",
                Description = "Development runtime flags for local Node / TypeScript tooling and verbose debug output.",
                Overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["NODE_ENV"] = "development",
                    ["DEBUG"] = "app:*",
                    ["FORCE_COLOR"] = "1"
                },
                UpdatedUtc = DateTimeOffset.UtcNow
            },
            new StudioEnvProfile
            {
                Id = "offline-local",
                Name = "Local / No-Proxy Sandbox",
                Description = "Routes local tool traffic cleanly without inheriting corporate proxy variables.",
                Overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["NO_PROXY"] = "localhost,127.0.0.1,::1,.local",
                    ["HTTP_PROXY"] = "",
                    ["HTTPS_PROXY"] = ""
                },
                UpdatedUtc = DateTimeOffset.UtcNow
            }
        ];
    }

    public static string SerializeProfilesJson(IEnumerable<StudioEnvProfile> profiles) =>
        JsonSerializer.Serialize(profiles.ToList(), JsonOptions);

    public static List<StudioEnvProfile> DeserializeProfilesJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return CreateDefaultProfiles();
        }

        try
        {
            List<StudioEnvProfile>? parsed = JsonSerializer.Deserialize<List<StudioEnvProfile>>(json);
            if (parsed is null || parsed.Count == 0)
            {
                return CreateDefaultProfiles();
            }

            foreach (StudioEnvProfile p in parsed)
            {
                p.Overrides = new Dictionary<string, string>(p.Overrides ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase);
                if (string.IsNullOrWhiteSpace(p.Id))
                {
                    p.Id = Guid.NewGuid().ToString("N")[..10];
                }
            }

            return parsed;
        }
        catch
        {
            return CreateDefaultProfiles();
        }
    }

    private static string FormatDotEnvValue(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "\"\"";
        }

        bool needsQuotes = value.IndexOfAny([' ', '\t', '#', '"', '\'', '\r', '\n', ';', '=']) >= 0;
        if (!needsQuotes)
        {
            return value;
        }

        string escaped = value
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal)
            .Replace("\r", "\\r", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal);
        return $"\"{escaped}\"";
    }
}
