using System;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace Toolbox.Extension.JsonSchemaBuilder.Core;

/// <summary>
/// Shared string format detection and validation routines for JSON Schema formats.
/// </summary>
public static class SchemaFormatHelper
{
    private static readonly Regex UuidRegex = new(
        @"^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex DateRegex = new(
        @"^\d{4}-\d{2}-\d{2}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex DateTimeRegex = new(
        @"^(?<date>\d{4}-\d{2}-\d{2})[Tt](?<hour>\d{2}):(?<min>\d{2}):(?<sec>\d{2})(\.\d+)?(?<tz>[Zz]|(?<tzSign>[+-])(?<tzHour>\d{2}):(?<tzMin>\d{2}))$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex TimeRegex = new(
        @"^(?<hour>\d{2}):(?<min>\d{2}):(?<sec>\d{2})(\.\d+)?([Zz]|(?<tzSign>[+-])(?<tzHour>\d{2}):(?<tzMin>\d{2}))?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex Ipv4Regex = new(
        @"^((25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)\.){3}(25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex EmailRegex = new(
        @"^[A-Za-z0-9.!#$%&'*+/=?^_`{|}~-]+@[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?(?:\.[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?)+$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex HostnameRegex = new(
        @"^(?=.{1,253}$)(?:[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?\.)*[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex UriSchemeRegex = new(
        @"^[A-Za-z][A-Za-z0-9+.-]*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly string[] InferredUriSchemes =
    {
        "http", "https", "ftp", "ftps", "ws", "wss", "mailto", "urn"
    };

    private static readonly string[] NetworkUriSchemes =
    {
        "http", "https", "ftp", "ftps", "ws", "wss"
    };

    /// <summary>
    /// Detects a well-known JSON Schema string format from a sample string value, or returns null.
    /// </summary>
    public static string? DetectFormat(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (IsValidUuid(value))
        {
            return SchemaFormats.Uuid;
        }

        if (IsValidDateTime(value))
        {
            return SchemaFormats.DateTime;
        }

        if (IsValidDate(value))
        {
            return SchemaFormats.Date;
        }

        if (IsValidEmail(value))
        {
            return SchemaFormats.Email;
        }

        if (IsValidIpv4(value))
        {
            return SchemaFormats.Ipv4;
        }

        if (IsInferredUri(value))
        {
            return SchemaFormats.Uri;
        }

        return null;
    }

    /// <summary>
    /// Validates a string against a named JSON Schema format. Unknown formats are treated as valid per spec.
    /// </summary>
    public static bool IsValidFormat(string value, string format)
    {
        if (string.IsNullOrWhiteSpace(format))
        {
            return true;
        }

        return format.Trim().ToLowerInvariant() switch
        {
            SchemaFormats.Email => IsValidEmail(value),
            SchemaFormats.Uri => IsValidUri(value),
            SchemaFormats.Uuid => IsValidUuid(value),
            SchemaFormats.Date => IsValidDate(value),
            SchemaFormats.DateTime => IsValidDateTime(value),
            SchemaFormats.Time => IsValidTime(value),
            SchemaFormats.Ipv4 => IsValidIpv4(value),
            SchemaFormats.Ipv6 => IsValidIpv6(value),
            SchemaFormats.Hostname => IsValidHostname(value),
            _ => true
        };
    }

    public static bool IsValidUuid(string value) =>
        value.Length == 36 && UuidRegex.IsMatch(value);

    public static bool IsValidDate(string value)
    {
        if (value.Length != 10 || !DateRegex.IsMatch(value))
        {
            return false;
        }

        return DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
    }

    public static bool IsValidDateTime(string value)
    {
        Match match = DateTimeRegex.Match(value);
        if (!match.Success)
        {
            return false;
        }

        if (!DateOnly.TryParseExact(match.Groups["date"].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
        {
            return false;
        }

        int hour = int.Parse(match.Groups["hour"].Value, CultureInfo.InvariantCulture);
        int minute = int.Parse(match.Groups["min"].Value, CultureInfo.InvariantCulture);
        int second = int.Parse(match.Groups["sec"].Value, CultureInfo.InvariantCulture);

        if (hour > 23 || minute > 59 || second > 60)
        {
            return false;
        }

        if (match.Groups["tzHour"].Success)
        {
            int tzHour = int.Parse(match.Groups["tzHour"].Value, CultureInfo.InvariantCulture);
            int tzMin = int.Parse(match.Groups["tzMin"].Value, CultureInfo.InvariantCulture);
            if (tzHour > 23 || tzMin > 59)
            {
                return false;
            }
        }

        return true;
    }

    public static bool IsValidTime(string value)
    {
        Match match = TimeRegex.Match(value);
        if (!match.Success)
        {
            return false;
        }

        int hour = int.Parse(match.Groups["hour"].Value, CultureInfo.InvariantCulture);
        int minute = int.Parse(match.Groups["min"].Value, CultureInfo.InvariantCulture);
        int second = int.Parse(match.Groups["sec"].Value, CultureInfo.InvariantCulture);

        if (hour > 23 || minute > 59 || second > 60)
        {
            return false;
        }

        if (match.Groups["tzHour"].Success)
        {
            int tzHour = int.Parse(match.Groups["tzHour"].Value, CultureInfo.InvariantCulture);
            int tzMin = int.Parse(match.Groups["tzMin"].Value, CultureInfo.InvariantCulture);
            if (tzHour > 23 || tzMin > 59)
            {
                return false;
            }
        }

        return true;
    }

    public static bool IsValidEmail(string value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 254)
        {
            return false;
        }

        int atIndex = value.IndexOf('@');
        if (atIndex <= 0 || atIndex > 64 || atIndex != value.LastIndexOf('@'))
        {
            return false;
        }

        string localPart = value[..atIndex];
        if (localPart.StartsWith('.') || localPart.EndsWith('.') || localPart.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        return EmailRegex.IsMatch(value);
    }

    public static bool IsValidIpv4(string value) =>
        Ipv4Regex.IsMatch(value);

    public static bool IsValidIpv6(string value) =>
        value.Contains(':', StringComparison.Ordinal) &&
        !value.Any(char.IsWhiteSpace) &&
        IPAddress.TryParse(value, out IPAddress? ip) &&
        ip.AddressFamily == AddressFamily.InterNetworkV6;

    public static bool IsValidHostname(string value) =>
        !string.IsNullOrWhiteSpace(value) && HostnameRegex.IsMatch(value);

    public static bool IsValidUri(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Any(char.IsWhiteSpace))
        {
            return false;
        }

        int colonIdx = value.IndexOf(':');
        if (colonIdx <= 0)
        {
            return false;
        }

        string scheme = value[..colonIdx];
        if (!UriSchemeRegex.IsMatch(scheme))
        {
            return false;
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out Uri? uri))
        {
            return false;
        }

        if (NetworkUriSchemes.Contains(uri.Scheme, StringComparer.OrdinalIgnoreCase))
        {
            return !string.IsNullOrWhiteSpace(uri.Host);
        }

        return true;
    }

    private static bool IsInferredUri(string value)
    {
        if (!IsValidUri(value))
        {
            return false;
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out Uri? uri))
        {
            return false;
        }

        return InferredUriSchemes.Contains(uri.Scheme, StringComparer.OrdinalIgnoreCase);
    }
}
