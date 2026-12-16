using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Toolbox.Extension.DevTools.Core;

/// <summary>
/// Human-readable breakdown of a single cron field.
/// </summary>
public sealed record CronFieldBreakdown(
    string FieldName,
    string RawExpression,
    string Description,
    IReadOnlyList<int> Values);

/// <summary>
/// Built-in common cron expression preset.
/// </summary>
public sealed record CronPreset(string Name, string Expression, string Summary);

/// <summary>
/// Structured result returned by <see cref="CronInspectorService.Inspect"/>.
/// </summary>
public sealed record CronInspectionResult
{
    public required bool IsValid { get; init; }
    public string? ErrorMessage { get; init; }
    public string NormalizedExpression { get; init; } = string.Empty;
    public string HumanDescription { get; init; } = string.Empty;
    public IReadOnlyList<CronFieldBreakdown> Fields { get; init; } = Array.Empty<CronFieldBreakdown>();
    public IReadOnlyList<DateTimeOffset> NextRuns { get; init; } = Array.Empty<DateTimeOffset>();
}

/// <summary>
/// Parses standard 5-field cron expressions (<c>min hour dom month dow</c>), generates a
/// human-readable English description, and computes upcoming matching timestamps.
/// </summary>
public static class CronInspectorService
{
    private const int MaxSearchYears = 8;

    private static readonly string[] MonthNames =
    [
        "", "January", "February", "March", "April", "May", "June",
        "July", "August", "September", "October", "November", "December"
    ];

    private static readonly string[] DayOfWeekNames =
    [
        "Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"
    ];

    private static readonly Dictionary<string, int> MonthAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["JAN"] = 1, ["FEB"] = 2, ["MAR"] = 3, ["APR"] = 4, ["MAY"] = 5, ["JUN"] = 6,
        ["JUL"] = 7, ["AUG"] = 8, ["SEP"] = 9, ["OCT"] = 10, ["NOV"] = 11, ["DEC"] = 12
    };

    private static readonly Dictionary<string, int> DowAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SUN"] = 0, ["MON"] = 1, ["TUE"] = 2, ["WED"] = 3, ["THU"] = 4, ["FRI"] = 5, ["SAT"] = 6
    };

    public static IReadOnlyList<CronPreset> Presets { get; } =
    [
        new CronPreset("Every 5 min", "*/5 * * * *", "Runs every 5 minutes"),
        new CronPreset("Hourly", "0 * * * *", "Runs at minute 0 of every hour"),
        new CronPreset("Daily 9:00", "0 9 * * *", "Runs every day at 09:00"),
        new CronPreset("Weekdays 9:00", "0 9 * * 1-5", "Runs Monday through Friday at 09:00"),
        new CronPreset("Weekly Sun 00:00", "0 0 * * 0", "Runs every Sunday at midnight"),
        new CronPreset("Monthly 1st", "0 0 1 * *", "Runs at 00:00 on day 1 of every month"),
        new CronPreset("Quarterly", "0 8 1 1,4,7,10 *", "Runs at 08:00 on the 1st of Jan, Apr, Jul, Oct")
    ];

    /// <summary>
    /// Parses a 5-field cron expression (or standard <c>@hourly</c>/<c>@daily</c>/<c>@weekly</c>/<c>@monthly</c>/<c>@yearly</c> macro),
    /// describes it in English, and computes the next <paramref name="nextRunCount"/> matching runs after <paramref name="from"/>.
    /// </summary>
    public static CronInspectionResult Inspect(
        string? expression,
        DateTimeOffset? from = null,
        int nextRunCount = 5)
    {
        if (string.IsNullOrWhiteSpace(expression))
        {
            return Invalid("Enter a 5-field cron expression (minute hour day-of-month month day-of-week).");
        }

        string trimmed = expression.Trim();
        string expanded = ExpandShorthand(trimmed);
        string[] parts = expanded.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

        if (parts.Length != 5)
        {
            return Invalid($"Expected 5 whitespace-separated fields (min hour dom month dow), but found {parts.Length}.");
        }

        if (!TryParseField(parts[0], 0, 59, null, allowSevenAsZero: false, out bool[] minMask, out string? err))
        {
            return Invalid($"Minute field '{parts[0]}': {err}");
        }

        if (!TryParseField(parts[1], 0, 23, null, allowSevenAsZero: false, out bool[] hourMask, out err))
        {
            return Invalid($"Hour field '{parts[1]}': {err}");
        }

        if (!TryParseField(parts[2], 1, 31, null, allowSevenAsZero: false, out bool[] domMask, out err))
        {
            return Invalid($"Day-of-month field '{parts[2]}': {err}");
        }

        if (!TryParseField(parts[3], 1, 12, MonthAliases, allowSevenAsZero: false, out bool[] monthMask, out err))
        {
            return Invalid($"Month field '{parts[3]}': {err}");
        }

        if (!TryParseField(parts[4], 0, 6, DowAliases, allowSevenAsZero: true, out bool[] dowMask, out err))
        {
            return Invalid($"Day-of-week field '{parts[4]}': {err}");
        }

        int[] minVals = MaskToValues(minMask, 0, 59);
        int[] hourVals = MaskToValues(hourMask, 0, 23);
        int[] domVals = MaskToValues(domMask, 1, 31);
        int[] monthVals = MaskToValues(monthMask, 1, 12);
        int[] dowVals = MaskToValues(dowMask, 0, 6);

        bool domWildcard = parts[2] == "*";
        bool dowWildcard = parts[4] == "*";

        IReadOnlyList<CronFieldBreakdown> fields =
        [
            new CronFieldBreakdown("Minute", parts[0], DescribeNumericField(parts[0], minVals, 0, 59, "minute", "minutes"), minVals),
            new CronFieldBreakdown("Hour", parts[1], DescribeNumericField(parts[1], hourVals, 0, 23, "hour", "hours"), hourVals),
            new CronFieldBreakdown("Day of Month", parts[2], DescribeNumericField(parts[2], domVals, 1, 31, "day", "days"), domVals),
            new CronFieldBreakdown("Month", parts[3], DescribeNamedField(parts[3], monthVals, 1, 12, MonthNames, "every month"), monthVals),
            new CronFieldBreakdown("Day of Week", parts[4], DescribeNamedField(parts[4], dowVals, 0, 6, DayOfWeekNames, "every day of the week"), dowVals)
        ];

        string human = BuildHumanDescription(parts, minVals, hourVals, domVals, monthVals, dowVals, domWildcard, dowWildcard);

        DateTimeOffset reference = from ?? DateTimeOffset.Now;
        int safeCount = Math.Clamp(nextRunCount, 0, 50);
        IReadOnlyList<DateTimeOffset> nextRuns = ComputeNextRuns(
            reference,
            safeCount,
            minMask,
            hourMask,
            domMask,
            monthMask,
            dowMask,
            domWildcard,
            dowWildcard);

        if (safeCount > 0 && nextRuns.Count == 0)
        {
            return new CronInspectionResult
            {
                IsValid = false,
                NormalizedExpression = string.Join(' ', parts),
                HumanDescription = human,
                Fields = fields,
                NextRuns = Array.Empty<DateTimeOffset>(),
                ErrorMessage = "No matching calendar dates exist within the next 8 years (e.g. February 31)."
            };
        }

        return new CronInspectionResult
        {
            IsValid = true,
            NormalizedExpression = string.Join(' ', parts),
            HumanDescription = human,
            Fields = fields,
            NextRuns = nextRuns
        };
    }

    private static string ExpandShorthand(string expr) => expr.ToLowerInvariant() switch
    {
        "@yearly" or "@annually" => "0 0 1 1 *",
        "@monthly" => "0 0 1 * *",
        "@weekly" => "0 0 * * 0",
        "@daily" or "@midnight" => "0 0 * * *",
        "@hourly" => "0 * * * *",
        _ => expr
    };

    private static bool TryParseField(
        string raw,
        int min,
        int max,
        Dictionary<string, int>? aliases,
        bool allowSevenAsZero,
        out bool[] mask,
        out string? error)
    {
        mask = new bool[max + 1];
        error = null;

        string[] segments = raw.Split(',');
        foreach (string rawSegment in segments)
        {
            if (string.IsNullOrWhiteSpace(rawSegment))
            {
                error = "Empty list item.";
                return false;
            }

            string segment = rawSegment.Trim();
            int step = 1;

            int slashIdx = segment.IndexOf('/');
            if (slashIdx >= 0)
            {
                if (segment.IndexOf('/', slashIdx + 1) >= 0)
                {
                    error = $"Multiple '/' characters in '{segment}'.";
                    return false;
                }

                string stepPart = segment[(slashIdx + 1)..];
                if (!int.TryParse(stepPart, NumberStyles.Integer, CultureInfo.InvariantCulture, out step) || step <= 0)
                {
                    error = $"Step value '{stepPart}' must be a positive integer.";
                    return false;
                }

                segment = segment[..slashIdx];
                if (string.IsNullOrEmpty(segment))
                {
                    error = $"Missing range before '/{stepPart}'.";
                    return false;
                }
            }

            int start;
            int end;

            if (segment == "*")
            {
                start = min;
                end = max;
            }
            else if (segment.Contains('-'))
            {
                string[] rangeParts = segment.Split('-');
                if (rangeParts.Length != 2 ||
                    !TryParseAtom(rangeParts[0], min, max, aliases, allowSevenAsZero, out start) ||
                    !TryParseAtom(rangeParts[1], min, max, aliases, allowSevenAsZero, out end))
                {
                    error = $"Invalid range '{segment}' (valid: {min}-{max}).";
                    return false;
                }

                if (start > end)
                {
                    // Allow wrap-around only if Sunday was specified as 7 in e.g. 5-7 -> 5..6 + 0.
                    if (allowSevenAsZero && rangeParts[1].Trim() == "7")
                    {
                        for (int v = start; v <= max; v += step)
                        {
                            mask[v] = true;
                        }
                        if (((max + 1 - start) % step) == 0)
                        {
                            mask[0] = true;
                        }
                        continue;
                    }

                    error = $"Range start ({start}) is greater than range end ({end}) in '{segment}'.";
                    return false;
                }
            }
            else
            {
                if (!TryParseAtom(segment, min, max, aliases, allowSevenAsZero, out start))
                {
                    error = $"Value '{segment}' is out of range ({min}-{max}).";
                    return false;
                }

                // Standard cron: "a/n" starts at 'a' and steps up to max; plain "a" matches only 'a'.
                end = slashIdx >= 0 ? max : start;
            }

            for (int v = start; v <= end; v += step)
            {
                mask[v] = true;
            }
        }

        for (int v = min; v <= max; v++)
        {
            if (mask[v])
            {
                return true;
            }
        }

        error = "Field matched no valid values.";
        return false;
    }

    private static bool TryParseAtom(
        string token,
        int min,
        int max,
        Dictionary<string, int>? aliases,
        bool allowSevenAsZero,
        out int value)
    {
        string trimmed = token.Trim();
        if (aliases is not null && aliases.TryGetValue(trimmed, out value))
        {
            return true;
        }

        if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
        {
            if (allowSevenAsZero && parsed == 7)
            {
                value = 0;
                return true;
            }

            if (parsed >= min && parsed <= max)
            {
                value = parsed;
                return true;
            }
        }

        value = 0;
        return false;
    }

    private static int[] MaskToValues(bool[] mask, int min, int max)
    {
        var values = new List<int>();
        for (int i = min; i <= max; i++)
        {
            if (mask[i])
            {
                values.Add(i);
            }
        }
        return values.ToArray();
    }

    private static IReadOnlyList<DateTimeOffset> ComputeNextRuns(
        DateTimeOffset from,
        int count,
        bool[] minMask,
        bool[] hourMask,
        bool[] domMask,
        bool[] monthMask,
        bool[] dowMask,
        bool domWildcard,
        bool dowWildcard)
    {
        if (count <= 0)
        {
            return Array.Empty<DateTimeOffset>();
        }

        // Start strictly after 'from', aligned to minute boundary (:00 seconds).
        DateTime baseLocal = new(from.Year, from.Month, from.Day, from.Hour, from.Minute, 0, DateTimeKind.Unspecified);
        DateTime candidate = baseLocal.AddMinutes(1);
        DateTime limit = baseLocal.AddYears(MaxSearchYears);
        TimeSpan offset = from.Offset;

        var runs = new List<DateTimeOffset>(count);

        while (runs.Count < count && candidate <= limit)
        {
            if (!monthMask[candidate.Month])
            {
                // Jump to the 1st of the next month at 00:00.
                int nextYear = candidate.Month == 12 ? candidate.Year + 1 : candidate.Year;
                int nextMonth = candidate.Month == 12 ? 1 : candidate.Month + 1;
                candidate = new DateTime(nextYear, nextMonth, 1, 0, 0, 0, DateTimeKind.Unspecified);
                continue;
            }

            if (!DayMatches(candidate, domMask, dowMask, domWildcard, dowWildcard))
            {
                // Jump to start of next day.
                candidate = candidate.Date.AddDays(1);
                continue;
            }

            if (!hourMask[candidate.Hour])
            {
                // Jump to next hour at :00.
                candidate = new DateTime(candidate.Year, candidate.Month, candidate.Day, candidate.Hour, 0, 0, DateTimeKind.Unspecified)
                    .AddHours(1);
                continue;
            }

            if (!minMask[candidate.Minute])
            {
                candidate = candidate.AddMinutes(1);
                continue;
            }

            runs.Add(new DateTimeOffset(candidate, offset));
            candidate = candidate.AddMinutes(1);
        }

        return runs;
    }

    private static bool DayMatches(
        DateTime date,
        bool[] domMask,
        bool[] dowMask,
        bool domWildcard,
        bool dowWildcard)
    {
        bool domHit = domMask[date.Day];
        bool dowHit = dowMask[(int)date.DayOfWeek];

        if (domWildcard && dowWildcard)
        {
            return true;
        }

        if (domWildcard)
        {
            return dowHit;
        }

        if (dowWildcard)
        {
            return domHit;
        }

        // Standard Vixie cron semantics: when both dom and dow are restricted, match if EITHER matches.
        return domHit || dowHit;
    }

    private static string BuildHumanDescription(
        string[] parts,
        int[] mins,
        int[] hours,
        int[] doms,
        int[] months,
        int[] dows,
        bool domWildcard,
        bool dowWildcard)
    {
        var clauses = new List<string>();

        // Time portion (minute + hour)
        if (parts[0] == "*" && parts[1] == "*")
        {
            clauses.Add("Every minute");
        }
        else if (parts[0].StartsWith("*/", StringComparison.Ordinal) && parts[1] == "*")
        {
            clauses.Add($"Every {parts[0][2..]} minutes");
        }
        else if (mins.Length == 1 && hours.Length == 1)
        {
            clauses.Add($"At {hours[0]:D2}:{mins[0]:D2}");
        }
        else if (mins.Length == 1 && parts[1] == "*")
        {
            clauses.Add(mins[0] == 0 ? "Every hour, on the hour" : $"Every hour, at minute {mins[0]}");
        }
        else if (mins.Length == 1 && parts[1].StartsWith("*/", StringComparison.Ordinal))
        {
            clauses.Add($"Every {parts[1][2..]} hours, at minute {mins[0]:D2}");
        }
        else if (parts[0] == "*" && hours.Length == 1)
        {
            clauses.Add($"Every minute during hour {hours[0]:D2}:00");
        }
        else
        {
            string minDesc = DescribeNumericField(parts[0], mins, 0, 59, "minute", "minutes");
            string hrDesc = DescribeNumericField(parts[1], hours, 0, 23, "hour", "hours");
            clauses.Add($"{Capitalize(minDesc)}, {hrDesc}");
        }

        // Day portion (dom + dow)
        if (!domWildcard && !dowWildcard)
        {
            string domPart = DescribeDayOfMonthClause(parts[2], doms);
            string dowPart = DescribeDayOfWeekClause(parts[4], dows);
            clauses.Add($"{domPart}, and also {dowPart}");
        }
        else if (!domWildcard)
        {
            clauses.Add(DescribeDayOfMonthClause(parts[2], doms));
        }
        else if (!dowWildcard)
        {
            clauses.Add(DescribeDayOfWeekClause(parts[4], dows));
        }

        // Month portion
        if (parts[3] != "*")
        {
            string monthPart = DescribeNamedList(months, MonthNames);
            clauses.Add($"in {monthPart}");
        }

        return string.Join(", ", clauses);
    }

    private static string DescribeDayOfMonthClause(string raw, int[] doms)
    {
        if (raw.StartsWith("*/", StringComparison.Ordinal))
        {
            return $"every {raw[2..]} days";
        }

        if (doms.Length == 1)
        {
            return $"on day {doms[0]} of the month";
        }

        return $"on days {FormatIntegerList(doms)} of the month";
    }

    private static string DescribeDayOfWeekClause(string raw, int[] dows)
    {
        if (dows.SequenceEqual([1, 2, 3, 4, 5]))
        {
            return "Monday through Friday";
        }

        if (dows.SequenceEqual([0, 6]))
        {
            return "on weekends (Saturday and Sunday)";
        }

        if (dows.Length == 1)
        {
            return $"only on {DayOfWeekNames[dows[0]]}";
        }

        if (IsContiguous(dows))
        {
            return $"{DayOfWeekNames[dows[0]]} through {DayOfWeekNames[dows[^1]]}";
        }

        return $"on {DescribeNamedList(dows, DayOfWeekNames)}";
    }

    private static string DescribeNumericField(string raw, int[] values, int min, int max, string singular, string plural)
    {
        if (raw == "*" || values.Length == (max - min + 1))
        {
            return $"every {singular}";
        }

        if (raw.StartsWith("*/", StringComparison.Ordinal))
        {
            return $"every {raw[2..]} {plural}";
        }

        if (values.Length == 1)
        {
            return $"at {singular} {values[0]}";
        }

        if (IsContiguous(values))
        {
            return $"{plural} {values[0]} through {values[^1]}";
        }

        return $"at {plural} {FormatIntegerList(values)}";
    }

    private static string DescribeNamedField(string raw, int[] values, int min, int max, string[] names, string allText)
    {
        if (raw == "*" || values.Length == (max - min + 1))
        {
            return allText;
        }

        if (IsContiguous(values) && values.Length >= 3)
        {
            return $"{names[values[0]]} through {names[values[^1]]}";
        }

        return DescribeNamedList(values, names);
    }

    private static string DescribeNamedList(int[] values, string[] names)
    {
        string[] labels = values.Select(v => names[v]).ToArray();
        return labels.Length switch
        {
            0 => string.Empty,
            1 => labels[0],
            2 => $"{labels[0]} and {labels[1]}",
            _ => $"{string.Join(", ", labels[..^1])}, and {labels[^1]}"
        };
    }

    private static string FormatIntegerList(int[] values)
    {
        if (values.Length <= 8)
        {
            return string.Join(", ", values);
        }

        return $"{string.Join(", ", values.Take(6))}, … ({values.Length} values)";
    }

    private static bool IsContiguous(int[] values)
    {
        if (values.Length < 2)
        {
            return false;
        }

        for (int i = 1; i < values.Length; i++)
        {
            if (values[i] != values[i - 1] + 1)
            {
                return false;
            }
        }

        return true;
    }

    private static string Capitalize(string text) =>
        string.IsNullOrEmpty(text) ? text : char.ToUpperInvariant(text[0]) + text[1..];

    private static CronInspectionResult Invalid(string message) => new()
    {
        IsValid = false,
        ErrorMessage = message
    };
}
