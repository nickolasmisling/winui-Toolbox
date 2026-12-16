using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;

namespace Toolbox.Extension.DevTools.Core;

/// <summary>
/// Built-in regex recipe with sample test input and replacement pattern.
/// </summary>
public sealed record RegexRecipe(
    string Id,
    string Name,
    string Pattern,
    string Description,
    RegexOptions RecommendedOptions,
    string SampleInput,
    string SampleReplacement);

/// <summary>
/// Capture group detail within a single regex match.
/// </summary>
public sealed record RegexGroupInfo(
    int GroupNumber,
    string Name,
    bool Success,
    int Index,
    int Length,
    string Value);

/// <summary>
/// Single match returned by <see cref="RegexLabService.Evaluate"/>.
/// </summary>
public sealed record RegexMatchInfo(
    int MatchNumber,
    int Index,
    int Length,
    int Line,
    int Column,
    int EndLine,
    int EndColumn,
    string Value,
    IReadOnlyList<RegexGroupInfo> Groups);

/// <summary>
/// Evaluation result for a regex pattern, input, and optional replacement.
/// </summary>
public sealed record RegexEvaluationResult
{
    public required bool IsValid { get; init; }
    public bool TimedOut { get; init; }
    public bool IsTruncated { get; init; }
    public string? ErrorMessage { get; init; }
    public double ElapsedMs { get; init; }
    public IReadOnlyList<RegexMatchInfo> Matches { get; init; } = Array.Empty<RegexMatchInfo>();
    public IReadOnlyList<string> GroupNames { get; init; } = Array.Empty<string>();
    public string? ReplacedOutput { get; init; }
}

/// <summary>
/// Safe, ReDoS-protected .NET regular expression evaluation engine with capture group
/// breakdown, line/column mapping, replacement preview, and common recipes.
/// </summary>
public static class RegexLabService
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(2);
    public const int DefaultMaxMatches = 2000;

    /// <summary>
    /// Built-in common regex recipes.
    /// </summary>
    public static IReadOnlyList<RegexRecipe> Recipes { get; } =
    [
        new RegexRecipe(
            Id: "email",
            Name: "Email",
            Pattern: @"(?<user>[A-Za-z0-9._%+\-]+)@(?<domain>[A-Za-z0-9.\-]+\.[A-Za-z]{2,})",
            Description: "Matches standard email addresses with named user and domain groups.",
            RecommendedOptions: RegexOptions.IgnoreCase,
            SampleInput: "Contact support@winuitoolbox.dev or alice.smith+alerts@example.co.uk (invalid: @nope, foo@bar).",
            SampleReplacement: "${user}[at]${domain}"),

        new RegexRecipe(
            Id: "url",
            Name: "URL",
            Pattern: @"(?<scheme>https?)://(?<host>[A-Za-z0-9.\-]+)(?::(?<port>\d+))?(?<path>/[^\s?#]*)?(?:\?(?<query>[^\s#]*))?(?:#(?<fragment>[^\s]*))?",
            Description: "Matches HTTP/HTTPS URLs and extracts scheme, host, port, path, query, and fragment.",
            RecommendedOptions: RegexOptions.IgnoreCase,
            SampleInput: "Docs: https://learn.microsoft.com:443/en-us/windows/apps/winui/?view=winui3#controls and http://localhost:5000/api/health",
            SampleReplacement: "[${host}${path}]"),

        new RegexRecipe(
            Id: "uuid",
            Name: "UUID",
            Pattern: @"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[1-5][0-9a-fA-F]{3}-[89abAB][0-9a-fA-F]{3}-[0-9a-fA-F]{12}\b",
            Description: "Matches RFC 4122 UUIDs (versions 1-5).",
            RecommendedOptions: RegexOptions.None,
            SampleInput: "Trace IDs: 550e8400-e29b-41d4-a716-446655440000 and 6ba7b810-9dad-11d1-80b4-00c04fd430c8 (bad: 1234-5678).",
            SampleReplacement: "<UUID>"),

        new RegexRecipe(
            Id: "semver",
            Name: "SemVer",
            Pattern: @"\bv?(?<major>0|[1-9]\d*)\.(?<minor>0|[1-9]\d*)\.(?<patch>0|[1-9]\d*)(?:-(?<prerelease>(?:0|[1-9]\d*|\d*[a-zA-Z-][0-9a-zA-Z-]*)(?:\.(?:0|[1-9]\d*|\d*[a-zA-Z-][0-9a-zA-Z-]*))*))?(?:\+(?<build>[0-9a-zA-Z-]+(?:\.[0-9a-zA-Z-]+)*))?\b",
            Description: "Matches Semantic Versioning 2.0.0 strings with major/minor/patch/prerelease/build groups.",
            RecommendedOptions: RegexOptions.None,
            SampleInput: "Releases: 1.0.0, v2.4.15-beta.1+exp.sha.5114f85, 0.12.3-rc.2 (invalid: 01.2.3)",
            SampleReplacement: "v${major}.${minor}.${patch}"),

        new RegexRecipe(
            Id: "ipv4",
            Name: "IPv4",
            Pattern: @"\b(?:(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)\.){3}(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)\b",
            Description: "Matches valid dotted-quad IPv4 addresses (0.0.0.0 to 255.255.255.255).",
            RecommendedOptions: RegexOptions.None,
            SampleInput: "Hosts: 127.0.0.1, 192.168.1.42, 10.0.0.255 (invalid: 999.10.1.1, 256.0.0.1).",
            SampleReplacement: "[IP:$0]"),

        new RegexRecipe(
            Id: "iso8601",
            Name: "ISO-8601 Date",
            Pattern: @"\b(?<year>\d{4})-(?<month>0[1-9]|1[0-2])-(?<day>0[1-9]|[12]\d|3[01])(?:T(?<hour>[01]\d|2[0-3]):(?<minute>[0-5]\d):(?<second>[0-5]\d)(?:\.\d+)?(?<tz>Z|[+-](?:[01]\d|2[0-3]):?[0-5]\d)?)?\b",
            Description: "Matches ISO-8601 calendar dates and full UTC/offset timestamps.",
            RecommendedOptions: RegexOptions.None,
            SampleInput: "Events: 2026-11-29T14:30:00Z, 2025-07-04, 2026-03-15T08:15:45.123+02:00 (bad: 2026-13-40).",
            SampleReplacement: "${year}/${month}/${day}"),

        new RegexRecipe(
            Id: "hexcolor",
            Name: "Hex Color",
            Pattern: @"#(?:[0-9A-Fa-f]{8}|[0-9A-Fa-f]{6}|[0-9A-Fa-f]{3})\b",
            Description: "Matches CSS / XAML hex color codes (#RGB, #RRGGBB, #AARRGGBB).",
            RecommendedOptions: RegexOptions.None,
            SampleInput: "Palette: primary #0078D4, accent #4CC2FF, short #FFF, alpha #801E1E1E (invalid: #12345).",
            SampleReplacement: "color($0)"),

        new RegexRecipe(
            Id: "cron",
            Name: "Cron",
            Pattern: @"(?<min>[\d*/,\-]+)\s+(?<hour>[\d*/,\-]+)\s+(?<dom>[\d*/,\-]+)\s+(?<month>[\d*/,\-A-Za-z]+)\s+(?<dow>[\d*/,\-A-Za-z]+)",
            Description: "Matches standard 5-field cron schedule expressions.",
            RecommendedOptions: RegexOptions.None,
            SampleInput: "Schedules:\n*/15 * * * *\n0 9 * * 1-5\n30 2 1 JAN,JUL *",
            SampleReplacement: "min=${min} hr=${hour} dom=${dom} mon=${month} dow=${dow}")
    ];

    /// <summary>
    /// Evaluates a .NET regular expression safely using a bounded match timeout (default 2 seconds).
    /// </summary>
    public static RegexEvaluationResult Evaluate(
        string? pattern,
        string? input,
        RegexOptions options = RegexOptions.None,
        string? replacement = null,
        TimeSpan? timeout = null,
        int maxMatches = DefaultMaxMatches)
    {
        TimeSpan effectiveTimeout = timeout ?? DefaultTimeout;
        if (effectiveTimeout <= TimeSpan.Zero)
        {
            effectiveTimeout = DefaultTimeout;
        }

        if (maxMatches <= 0)
        {
            maxMatches = DefaultMaxMatches;
        }

        if (string.IsNullOrEmpty(pattern))
        {
            return new RegexEvaluationResult
            {
                IsValid = true,
                ElapsedMs = 0,
                Matches = Array.Empty<RegexMatchInfo>(),
                GroupNames = Array.Empty<string>(),
                ReplacedOutput = replacement is not null ? (input ?? string.Empty) : null
            };
        }

        string safeInput = input ?? string.Empty;
        var sw = Stopwatch.StartNew();

        Regex regex;
        try
        {
            // Never allow RegexOptions.Compiled for untrusted user-edited expressions to avoid dynamic assembly leaks.
            RegexOptions safeOptions = options & ~RegexOptions.Compiled;
            regex = new Regex(pattern, safeOptions, effectiveTimeout);
        }
        catch (ArgumentException ex)
        {
            sw.Stop();
            return new RegexEvaluationResult
            {
                IsValid = false,
                ErrorMessage = ex.Message,
                ElapsedMs = sw.Elapsed.TotalMilliseconds
            };
        }

        int[] lineStarts = BuildLineStartIndex(safeInput);
        string[] groupNames = regex.GetGroupNames();
        int[] groupNumbers = regex.GetGroupNumbers();
        var matches = new List<RegexMatchInfo>();
        bool isTruncated = false;

        try
        {
            int matchNumber = 0;
            Match match = regex.Match(safeInput);
            while (match.Success)
            {
                if (matches.Count >= maxMatches)
                {
                    isTruncated = true;
                    break;
                }

                matchNumber++;
                (int startLine, int startCol) = GetLineAndColumn(lineStarts, match.Index);
                (int endLine, int endCol) = GetLineAndColumn(lineStarts, match.Index + match.Length);

                var groups = new List<RegexGroupInfo>(groupNumbers.Length);
                for (int i = 0; i < groupNumbers.Length; i++)
                {
                    int number = groupNumbers[i];
                    string name = groupNames[i];
                    Group group = match.Groups[number];
                    groups.Add(new RegexGroupInfo(
                        GroupNumber: number,
                        Name: name,
                        Success: group.Success,
                        Index: group.Success ? group.Index : -1,
                        Length: group.Success ? group.Length : 0,
                        Value: group.Success ? group.Value : string.Empty));
                }

                matches.Add(new RegexMatchInfo(
                    MatchNumber: matchNumber,
                    Index: match.Index,
                    Length: match.Length,
                    Line: startLine,
                    Column: startCol,
                    EndLine: endLine,
                    EndColumn: endCol,
                    Value: match.Value,
                    Groups: groups));

                match = match.NextMatch();
            }

            string? replacedOutput = null;
            if (replacement is not null)
            {
                replacedOutput = regex.Replace(safeInput, replacement);
            }

            sw.Stop();
            return new RegexEvaluationResult
            {
                IsValid = true,
                IsTruncated = isTruncated,
                ElapsedMs = sw.Elapsed.TotalMilliseconds,
                Matches = matches,
                GroupNames = groupNames.Where(g => g != "0").ToArray(),
                ReplacedOutput = replacedOutput
            };
        }
        catch (RegexMatchTimeoutException)
        {
            sw.Stop();
            return new RegexEvaluationResult
            {
                IsValid = false,
                TimedOut = true,
                ErrorMessage = $"Regex evaluation timed out after {effectiveTimeout.TotalSeconds:0.#}s (ReDoS protection triggered).",
                ElapsedMs = sw.Elapsed.TotalMilliseconds,
                Matches = matches,
                GroupNames = groupNames.Where(g => g != "0").ToArray()
            };
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new RegexEvaluationResult
            {
                IsValid = false,
                ErrorMessage = ex.Message,
                ElapsedMs = sw.Elapsed.TotalMilliseconds
            };
        }
    }

    private static int[] BuildLineStartIndex(string text)
    {
        var starts = new List<int> { 0 };
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                starts.Add(i + 1);
            }
            else if (text[i] == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n')
                {
                    i++;
                }
                starts.Add(i + 1);
            }
        }

        return starts.ToArray();
    }

    private static (int Line, int Column) GetLineAndColumn(int[] lineStarts, int index)
    {
        int pos = Array.BinarySearch(lineStarts, index);
        int lineIdx = pos >= 0 ? pos : (~pos) - 1;
        if (lineIdx < 0)
        {
            lineIdx = 0;
        }

        int line = lineIdx + 1;
        int col = (index - lineStarts[lineIdx]) + 1;
        return (line, col);
    }
}
