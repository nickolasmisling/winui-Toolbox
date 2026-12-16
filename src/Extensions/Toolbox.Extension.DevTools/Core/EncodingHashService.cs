using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Toolbox.Extension.DevTools.Core;

/// <summary>
/// Cryptographic hash digests computed in a single pass.
/// </summary>
public sealed record HashBundle(
    string Md5,
    string Sha1,
    string Sha256,
    string Sha512,
    long ByteCount,
    string? SourceName = null);

/// <summary>
/// Result of converting a Unix epoch timestamp or ISO-8601 date string.
/// </summary>
public sealed record TimestampConversionResult
{
    public required bool IsValid { get; init; }
    public string? ErrorMessage { get; init; }
    public DateTimeOffset UtcDateTime { get; init; }
    public DateTimeOffset LocalDateTime { get; init; }
    public long UnixSeconds { get; init; }
    public long UnixMilliseconds { get; init; }
    public string Iso8601Utc { get; init; } = string.Empty;
    public string Iso8601Local { get; init; } = string.Empty;
    public string Rfc1123 { get; init; } = string.Empty;
    public string RelativeDescription { get; init; } = string.Empty;
}

/// <summary>
/// Encoders/decoders (Base64, Base64Url, URL, HTML, Hex), streaming cryptographic hash calculator
/// (MD5, SHA-1, SHA-256, SHA-512), UUID v4 &amp; ULID generators, and Unix epoch / ISO-8601 converter.
/// </summary>
public static class EncodingHashService
{
    private const string CrockfordBase32Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
    private const int StreamBufferSize = 81920;

    // -------------------------------------------------------------------------
    // Encoders & Decoders
    // -------------------------------------------------------------------------

    public static string Base64Encode(string input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(input));
    }

    public static string Base64Decode(string base64)
    {
        if (!TryBase64Decode(base64, out string decoded, out string? error))
        {
            throw new FormatException(error ?? "Invalid Base64 input.");
        }

        return decoded;
    }

    public static bool TryBase64Decode(string? base64, out string decoded, out string? error)
    {
        if (base64 is null)
        {
            decoded = string.Empty;
            error = "Input is null.";
            return false;
        }

        string cleaned = StripWhitespace(base64);
        if (cleaned.Length == 0)
        {
            decoded = string.Empty;
            error = null;
            return true;
        }

        // Auto-pad missing '=' padding for convenience if length mod 4 is 2 or 3.
        int mod = cleaned.Length % 4;
        if (mod == 1)
        {
            decoded = string.Empty;
            error = "Invalid Base64 length.";
            return false;
        }
        if (mod > 0)
        {
            cleaned = cleaned.PadRight(cleaned.Length + (4 - mod), '=');
        }

        try
        {
            byte[] bytes = Convert.FromBase64String(cleaned);
            decoded = Encoding.UTF8.GetString(bytes);
            error = null;
            return true;
        }
        catch (FormatException ex)
        {
            decoded = string.Empty;
            error = ex.Message;
            return false;
        }
    }

    public static string Base64UrlEncode(string input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return JwtInspectorService.EncodeBase64Url(Encoding.UTF8.GetBytes(input));
    }

    public static string Base64UrlDecode(string base64Url)
    {
        if (!TryBase64UrlDecode(base64Url, out string decoded, out string? error))
        {
            throw new FormatException(error ?? "Invalid Base64Url input.");
        }

        return decoded;
    }

    public static bool TryBase64UrlDecode(string? base64Url, out string decoded, out string? error)
    {
        if (base64Url is null)
        {
            decoded = string.Empty;
            error = "Input is null.";
            return false;
        }

        string cleaned = StripWhitespace(base64Url);
        if (cleaned.Length == 0)
        {
            decoded = string.Empty;
            error = null;
            return true;
        }

        if (!JwtInspectorService.TryDecodeBase64UrlBytes(cleaned, out byte[] bytes, out error))
        {
            decoded = string.Empty;
            return false;
        }

        decoded = Encoding.UTF8.GetString(bytes);
        return true;
    }

    public static string UrlEncode(string input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return Uri.EscapeDataString(input);
    }

    public static string UrlDecode(string input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return Uri.UnescapeDataString(input);
    }

    public static string HtmlEncode(string input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return WebUtility.HtmlEncode(input);
    }

    public static string HtmlDecode(string input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return WebUtility.HtmlDecode(input);
    }

    public static string HexEncode(string input, bool uppercase = false)
    {
        ArgumentNullException.ThrowIfNull(input);
        byte[] bytes = Encoding.UTF8.GetBytes(input);
        string hex = Convert.ToHexString(bytes);
        return uppercase ? hex : hex.ToLowerInvariant();
    }

    public static string HexDecode(string hex)
    {
        if (!TryHexDecode(hex, out string decoded, out string? error))
        {
            throw new FormatException(error ?? "Invalid hexadecimal input.");
        }

        return decoded;
    }

    public static bool TryHexDecode(string? hex, out string decoded, out string? error)
    {
        if (hex is null)
        {
            decoded = string.Empty;
            error = "Input is null.";
            return false;
        }

        var sb = new StringBuilder(hex.Length);
        ReadOnlySpan<char> span = hex.AsSpan();
        for (int i = 0; i < span.Length; i++)
        {
            char c = span[i];
            if (char.IsWhiteSpace(c) || c == ':' || c == '-')
            {
                continue;
            }

            if (c == '0' && i + 1 < span.Length && (span[i + 1] == 'x' || span[i + 1] == 'X'))
            {
                i++;
                continue;
            }

            sb.Append(c);
        }

        if (sb.Length == 0)
        {
            decoded = string.Empty;
            error = null;
            return true;
        }

        if (sb.Length % 2 != 0)
        {
            decoded = string.Empty;
            error = "Hex string must contain an even number of hex digits.";
            return false;
        }

        try
        {
            byte[] bytes = Convert.FromHexString(sb.ToString());
            decoded = Encoding.UTF8.GetString(bytes);
            error = null;
            return true;
        }
        catch (FormatException ex)
        {
            decoded = string.Empty;
            error = ex.Message;
            return false;
        }
    }

    // -------------------------------------------------------------------------
    // Cryptographic Hashes (MD5, SHA-1, SHA-256, SHA-512)
    // -------------------------------------------------------------------------

    public static HashBundle ComputeTextHashes(string text, bool uppercase = false)
    {
        ArgumentNullException.ThrowIfNull(text);
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        return ComputeBytesHashes(bytes, uppercase, sourceName: "Text");
    }

    public static HashBundle ComputeBytesHashes(ReadOnlySpan<byte> data, bool uppercase = false, string? sourceName = null)
    {
        string Format(byte[] hash)
        {
            string h = Convert.ToHexString(hash);
            return uppercase ? h : h.ToLowerInvariant();
        }

        return new HashBundle(
            Md5: Format(MD5.HashData(data)),
            Sha1: Format(SHA1.HashData(data)),
            Sha256: Format(SHA256.HashData(data)),
            Sha512: Format(SHA512.HashData(data)),
            ByteCount: data.Length,
            SourceName: sourceName);
    }

    public static async Task<HashBundle> ComputeStreamHashesAsync(
        Stream stream,
        bool uppercase = false,
        string? sourceName = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);

        using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        using var sha1 = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        using var sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var sha512 = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);

        byte[] buffer = new byte[StreamBufferSize];
        long totalBytes = 0;

        int bytesRead;
        while ((bytesRead = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken).ConfigureAwait(false)) > 0)
        {
            ReadOnlySpan<byte> slice = buffer.AsSpan(0, bytesRead);
            md5.AppendData(slice);
            sha1.AppendData(slice);
            sha256.AppendData(slice);
            sha512.AppendData(slice);
            totalBytes += bytesRead;
        }

        string Format(byte[] hash)
        {
            string h = Convert.ToHexString(hash);
            return uppercase ? h : h.ToLowerInvariant();
        }

        return new HashBundle(
            Md5: Format(md5.GetHashAndReset()),
            Sha1: Format(sha1.GetHashAndReset()),
            Sha256: Format(sha256.GetHashAndReset()),
            Sha512: Format(sha512.GetHashAndReset()),
            ByteCount: totalBytes,
            SourceName: sourceName);
    }

    public static async Task<HashBundle> ComputeFileHashesAsync(
        string filePath,
        bool uppercase = false,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("File path must not be empty.", nameof(filePath));
        }

        await using var stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            StreamBufferSize,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

        return await ComputeStreamHashesAsync(stream, uppercase, Path.GetFileName(filePath), cancellationToken)
            .ConfigureAwait(false);
    }

    // -------------------------------------------------------------------------
    // UUID v4 & ULID Generators
    // -------------------------------------------------------------------------

    public static string GenerateUuidV4(bool uppercase = false, bool hyphens = true)
    {
        string formatted = Guid.NewGuid().ToString(hyphens ? "D" : "N");
        return uppercase ? formatted.ToUpperInvariant() : formatted;
    }

    public static IReadOnlyList<string> GenerateUuidV4Batch(int count, bool uppercase = false, bool hyphens = true)
    {
        int safeCount = Math.Clamp(count, 1, 1000);
        var list = new List<string>(safeCount);
        for (int i = 0; i < safeCount; i++)
        {
            list.Add(GenerateUuidV4(uppercase, hyphens));
        }
        return list;
    }

    /// <summary>
    /// Generates a spec-compliant 26-character Crockford Base32 ULID
    /// (48-bit millisecond Unix timestamp + 80-bit cryptographic randomness).
    /// </summary>
    public static string GenerateUlid(DateTimeOffset? timestamp = null)
    {
        long unixMs = (timestamp ?? DateTimeOffset.UtcNow).ToUnixTimeMilliseconds();
        if (unixMs < 0 || unixMs > 0xFFFF_FFFF_FFFFL)
        {
            throw new ArgumentOutOfRangeException(nameof(timestamp), "ULID timestamp must fit in 48 unsigned bits.");
        }

        Span<byte> randomBytes = stackalloc byte[10];
        RandomNumberGenerator.Fill(randomBytes);

        Span<char> chars = stackalloc char[26];

        // Encode 48-bit big-endian timestamp into first 10 Base32 characters (5 bits each, top 2 bits zero).
        long ts = unixMs;
        for (int i = 9; i >= 0; i--)
        {
            chars[i] = CrockfordBase32Alphabet[(int)(ts & 0x1F)];
            ts >>= 5;
        }

        // Encode 80-bit randomness (10 bytes = 16 * 5 bits) into last 16 Base32 characters.
        chars[10] = CrockfordBase32Alphabet[(randomBytes[0] & 0xF8) >> 3];
        chars[11] = CrockfordBase32Alphabet[((randomBytes[0] & 0x07) << 2) | ((randomBytes[1] & 0xC0) >> 6)];
        chars[12] = CrockfordBase32Alphabet[(randomBytes[1] & 0x3E) >> 1];
        chars[13] = CrockfordBase32Alphabet[((randomBytes[1] & 0x01) << 4) | ((randomBytes[2] & 0xF0) >> 4)];
        chars[14] = CrockfordBase32Alphabet[((randomBytes[2] & 0x0F) << 1) | ((randomBytes[3] & 0x80) >> 7)];
        chars[15] = CrockfordBase32Alphabet[(randomBytes[3] & 0x7C) >> 2];
        chars[16] = CrockfordBase32Alphabet[((randomBytes[3] & 0x03) << 3) | ((randomBytes[4] & 0xE0) >> 5)];
        chars[17] = CrockfordBase32Alphabet[randomBytes[4] & 0x1F];

        chars[18] = CrockfordBase32Alphabet[(randomBytes[5] & 0xF8) >> 3];
        chars[19] = CrockfordBase32Alphabet[((randomBytes[5] & 0x07) << 2) | ((randomBytes[6] & 0xC0) >> 6)];
        chars[20] = CrockfordBase32Alphabet[(randomBytes[6] & 0x3E) >> 1];
        chars[21] = CrockfordBase32Alphabet[((randomBytes[6] & 0x01) << 4) | ((randomBytes[7] & 0xF0) >> 4)];
        chars[22] = CrockfordBase32Alphabet[((randomBytes[7] & 0x0F) << 1) | ((randomBytes[8] & 0x80) >> 7)];
        chars[23] = CrockfordBase32Alphabet[(randomBytes[8] & 0x7C) >> 2];
        chars[24] = CrockfordBase32Alphabet[((randomBytes[8] & 0x03) << 3) | ((randomBytes[9] & 0xE0) >> 5)];
        chars[25] = CrockfordBase32Alphabet[randomBytes[9] & 0x1F];

        return new string(chars);
    }

    public static IReadOnlyList<string> GenerateUlidBatch(int count, DateTimeOffset? timestamp = null)
    {
        int safeCount = Math.Clamp(count, 1, 1000);
        var list = new List<string>(safeCount);
        for (int i = 0; i < safeCount; i++)
        {
            list.Add(GenerateUlid(timestamp));
        }
        return list;
    }

    public static bool TryExtractUlidTimestamp(string? ulid, out DateTimeOffset timestamp)
    {
        timestamp = default;
        if (string.IsNullOrWhiteSpace(ulid))
        {
            return false;
        }

        string trimmed = ulid.Trim().ToUpperInvariant();
        if (trimmed.Length != 26)
        {
            return false;
        }

        // First character of a valid 48-bit ULID cannot exceed '7' (2^48 - 1).
        if (CrockfordBase32Alphabet.IndexOf(trimmed[0]) is < 0 or > 7)
        {
            return false;
        }

        long ms = 0;
        for (int i = 0; i < 10; i++)
        {
            int val = CrockfordBase32Alphabet.IndexOf(trimmed[i]);
            if (val < 0)
            {
                return false;
            }

            ms = (ms << 5) | (uint)val;
        }

        try
        {
            timestamp = DateTimeOffset.FromUnixTimeMilliseconds(ms);
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    // -------------------------------------------------------------------------
    // Unix Epoch <-> ISO-8601 / UTC / Local Timestamp Converter
    // -------------------------------------------------------------------------

    public static TimestampConversionResult FromUnixSeconds(long seconds, DateTimeOffset? now = null)
    {
        if (seconds < -62135596800L || seconds > 253402300799L)
        {
            return InvalidTimestamp("Unix timestamp (seconds) is outside the valid DateTimeOffset range.");
        }

        return BuildTimestampResult(DateTimeOffset.FromUnixTimeSeconds(seconds), now);
    }

    public static TimestampConversionResult FromUnixMilliseconds(long milliseconds, DateTimeOffset? now = null)
    {
        if (milliseconds < -62135596800000L || milliseconds > 253402300799999L)
        {
            return InvalidTimestamp("Unix timestamp (milliseconds) is outside the valid DateTimeOffset range.");
        }

        return BuildTimestampResult(DateTimeOffset.FromUnixTimeMilliseconds(milliseconds), now);
    }

    public static TimestampConversionResult FromDateTimeOffset(DateTimeOffset dateTime, DateTimeOffset? now = null)
    {
        return BuildTimestampResult(dateTime, now);
    }

    /// <summary>
    /// Parses a Unix epoch timestamp (auto-detecting seconds vs milliseconds) or an ISO-8601 / RFC date string.
    /// </summary>
    public static TimestampConversionResult ParseTimestamp(string? input, DateTimeOffset? now = null)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return InvalidTimestamp("Enter a Unix epoch (seconds or ms) or ISO-8601 timestamp.");
        }

        string trimmed = input.Trim();

        if (long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out long numeric))
        {
            // Threshold: >= 100,000,000,000 (~year 5138 in sec, ~1973 in ms) treated as milliseconds.
            return Math.Abs(numeric) >= 100_000_000_000L
                ? FromUnixMilliseconds(numeric, now)
                : FromUnixSeconds(numeric, now);
        }

        if (DateTimeOffset.TryParse(
                trimmed,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out DateTimeOffset parsed))
        {
            return BuildTimestampResult(parsed, now);
        }

        return InvalidTimestamp($"Could not parse '{trimmed}' as a Unix timestamp or ISO-8601 date.");
    }

    private static TimestampConversionResult BuildTimestampResult(DateTimeOffset dt, DateTimeOffset? now)
    {
        DateTimeOffset utc = dt.ToUniversalTime();
        DateTimeOffset local = dt.ToLocalTime();
        DateTimeOffset reference = (now ?? DateTimeOffset.UtcNow).ToUniversalTime();
        TimeSpan diff = utc - reference;

        string relative;
        if (Math.Abs(diff.TotalSeconds) < 1)
        {
            relative = "Just now";
        }
        else if (diff > TimeSpan.Zero)
        {
            relative = $"In {JwtInspectorService.FormatDuration(diff)}";
        }
        else
        {
            relative = $"{JwtInspectorService.FormatDuration(diff.Duration())} ago";
        }

        return new TimestampConversionResult
        {
            IsValid = true,
            UtcDateTime = utc,
            LocalDateTime = local,
            UnixSeconds = utc.ToUnixTimeSeconds(),
            UnixMilliseconds = utc.ToUnixTimeMilliseconds(),
            Iso8601Utc = utc.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture),
            Iso8601Local = local.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture),
            Rfc1123 = utc.ToString("R", CultureInfo.InvariantCulture),
            RelativeDescription = relative
        };
    }

    private static TimestampConversionResult InvalidTimestamp(string message) => new()
    {
        IsValid = false,
        ErrorMessage = message
    };

    private static string StripWhitespace(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (char c in value)
        {
            if (!char.IsWhiteSpace(c))
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }
}
