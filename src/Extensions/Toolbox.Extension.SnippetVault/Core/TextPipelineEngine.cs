using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Toolbox.Extension.SnippetVault.Core;

/// <summary>
/// Parameter UI metadata for a <see cref="PipelineStepKind"/>.
/// </summary>
public sealed record PipelineStepMetadata(
    PipelineStepKind Kind,
    string DisplayName,
    string Description,
    string? Param1Label = null,
    string Param1Default = "",
    IReadOnlyList<string>? Param1Choices = null,
    string? Param2Label = null,
    string Param2Default = "",
    IReadOnlyList<string>? Param2Choices = null);

/// <summary>
/// CyberChef-lite composable multi-step text transformation engine.
/// Executes enabled <see cref="PipelineStep"/> operations sequentially with a 2-second ReDoS-safe
/// regex timeout and records intermediate outputs &amp; line/char deltas for every stage.
/// </summary>
public static class TextPipelineEngine
{
    public static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(2);

    private static readonly JsonDocumentOptions LenientJsonReadOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip
    };

    private static readonly JsonSerializerOptions PrettyJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly JsonSerializerOptions MinifyJsonOptions = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly Regex EmailExtractRegex = new(
        @"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    private static readonly Regex UrlExtractRegex = new(
        @"https?://[^\s<>""'\)\]\}]+",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        RegexTimeout);

    private static readonly Regex Ipv4ExtractRegex = new(
        @"\b(?:(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)\.){3}(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    private static readonly Regex UuidExtractRegex = new(
        @"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    private static readonly Regex NumberExtractRegex = new(
        @"(?<![A-Za-z0-9_.])-?\d+(?:\.\d+)?(?![A-Za-z0-9_])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    public static readonly IReadOnlyList<PipelineStepMetadata> AllStepMetadata =
    [
        new(PipelineStepKind.TrimLines, "Trim Lines", "Strip leading and trailing whitespace from every line."),
        new(PipelineStepKind.RemoveEmptyLines, "Remove Empty Lines", "Drop blank or whitespace-only lines."),
        new(PipelineStepKind.DeduplicateLines, "Deduplicate Lines", "Keep only the first occurrence of each line.",
            Param1Label: "Matching", Param1Default: "exact", Param1Choices: ["exact", "ignoreCase"]),
        new(PipelineStepKind.SortLinesAsc, "Sort Lines (A → Z)", "Sort lines in ascending order.",
            Param1Label: "Sort Mode", Param1Default: "ignoreCase", Param1Choices: ["ignoreCase", "caseSensitive", "numeric"]),
        new(PipelineStepKind.SortLinesDesc, "Sort Lines (Z → A)", "Sort lines in descending order.",
            Param1Label: "Sort Mode", Param1Default: "ignoreCase", Param1Choices: ["ignoreCase", "caseSensitive", "numeric"]),
        new(PipelineStepKind.ReverseLines, "Reverse Lines", "Invert the order of all lines."),
        new(PipelineStepKind.AddPrefixSuffix, "Add Prefix / Suffix", "Prepend and/or append text to each line.",
            Param1Label: "Prefix", Param1Default: "", Param2Label: "Suffix", Param2Default: ""),
        new(PipelineStepKind.WrapQuoteJoin, "Wrap, Quote & Join", "Wrap each non-empty line with quotes/brackets and join with a delimiter.",
            Param1Label: "Quote / Pair", Param1Default: "'", Param2Label: "Delimiter", Param2Default: ", "),
        new(PipelineStepKind.RegexReplace, "Regex Replace", "Find & replace using .NET regular expressions (2s ReDoS timeout).",
            Param1Label: "Pattern", Param1Default: "", Param2Label: "Replacement", Param2Default: ""),
        new(PipelineStepKind.Base64Encode, "Base64 Encode", "Encode UTF-8 text into Base64 (standard or URL-safe).",
            Param1Label: "Variant", Param1Default: "standard", Param1Choices: ["standard", "urlSafe"]),
        new(PipelineStepKind.Base64Decode, "Base64 Decode", "Decode Base64 or Base64Url text back into UTF-8."),
        new(PipelineStepKind.UrlEncode, "URL Encode", "Percent-encode text for safe URL query usage."),
        new(PipelineStepKind.UrlDecode, "URL Decode", "Decode percent-encoded URL text.",
            Param1Label: "Plus Handling", Param1Default: "literal", Param1Choices: ["literal", "plusAsSpace"]),
        new(PipelineStepKind.JsonPrettify, "JSON Prettify", "Format valid JSON with readable 2-space indentation."),
        new(PipelineStepKind.JsonMinify, "JSON Minify", "Compact valid JSON onto a single line."),
        new(PipelineStepKind.CaseConvert, "Case Convert", "Convert identifiers or lines between casing conventions.",
            Param1Label: "Target Case", Param1Default: "snake_case",
            Param1Choices: ["camelCase", "PascalCase", "snake_case", "kebab-case", "UPPER", "lower"]),
        new(PipelineStepKind.ExtractPattern, "Extract Pattern", "Extract Emails, URLs, IPv4s, UUIDs, or Numbers (one per line).",
            Param1Label: "Pattern", Param1Default: "URLs", Param1Choices: ["Emails", "URLs", "IPv4", "UUIDs", "Numbers"],
            Param2Label: "Deduplicate", Param2Default: "all", Param2Choices: ["all", "unique"]),
        new(PipelineStepKind.Sha256Hash, "SHA-256 Hash", "Compute SHA-256 hex digest of the full input or per line.",
            Param1Label: "Mode", Param1Default: "fullLower", Param1Choices: ["fullLower", "fullUpper", "perLine"]),
        new(PipelineStepKind.NumberLines, "Number Lines", "Prefix each line with a sequential line number.",
            Param1Label: "Start #", Param1Default: "1", Param2Label: "Separator", Param2Default: ". ")
    ];

    private static readonly Dictionary<PipelineStepKind, PipelineStepMetadata> MetadataLookup =
        AllStepMetadata.ToDictionary(m => m.Kind);

    public static PipelineStepMetadata GetMetadata(PipelineStepKind kind) =>
        MetadataLookup.TryGetValue(kind, out PipelineStepMetadata? meta)
            ? meta
            : new PipelineStepMetadata(kind, kind.ToString(), string.Empty);

    public static PipelineStep CreateDefaultStep(PipelineStepKind kind)
    {
        PipelineStepMetadata meta = GetMetadata(kind);
        return new PipelineStep
        {
            Id = Guid.NewGuid().ToString("N")[..10],
            Kind = kind,
            IsEnabled = true,
            Param1 = meta.Param1Default,
            Param2 = meta.Param2Default
        };
    }

    /// <summary>
    /// Executes all steps sequentially on <paramref name="input"/> and captures intermediate outputs
    /// and line/char deltas for every step.
    /// </summary>
    public static PipelineRunResult Run(string? input, IReadOnlyList<PipelineStep>? steps)
    {
        string current = NormalizeLineEndings(input ?? string.Empty);
        var result = new PipelineRunResult
        {
            FinalOutput = current
        };

        if (steps is null || steps.Count == 0)
        {
            return result;
        }

        var totalSw = Stopwatch.StartNew();

        for (int i = 0; i < steps.Count; i++)
        {
            PipelineStep step = steps[i];
            PipelineStepMetadata meta = GetMetadata(step.Kind);
            int inChars = current.Length;
            int inLines = ClipboardContentDetector.CountLines(current);

            if (!step.IsEnabled)
            {
                result.StepOutputs.Add(new PipelineStepOutput
                {
                    StepId = step.Id,
                    StepIndex = i,
                    Kind = step.Kind,
                    DisplayName = meta.DisplayName,
                    WasEnabled = false,
                    Output = current,
                    InputCharCount = inChars,
                    OutputCharCount = inChars,
                    InputLineCount = inLines,
                    OutputLineCount = inLines,
                    ElapsedMs = 0
                });
                continue;
            }

            var stepSw = Stopwatch.StartNew();
            try
            {
                string next = ExecuteSingleStep(current, step);
                stepSw.Stop();

                current = next;
                result.StepOutputs.Add(new PipelineStepOutput
                {
                    StepId = step.Id,
                    StepIndex = i,
                    Kind = step.Kind,
                    DisplayName = meta.DisplayName,
                    WasEnabled = true,
                    Output = current,
                    InputCharCount = inChars,
                    OutputCharCount = current.Length,
                    InputLineCount = inLines,
                    OutputLineCount = ClipboardContentDetector.CountLines(current),
                    ElapsedMs = Math.Round(stepSw.Elapsed.TotalMilliseconds, 3)
                });
            }
            catch (Exception ex)
            {
                stepSw.Stop();
                string message = $"Step #{i + 1} ({meta.DisplayName}): {ex.Message}";
                result.StepOutputs.Add(new PipelineStepOutput
                {
                    StepId = step.Id,
                    StepIndex = i,
                    Kind = step.Kind,
                    DisplayName = meta.DisplayName,
                    WasEnabled = true,
                    Output = current,
                    InputCharCount = inChars,
                    OutputCharCount = current.Length,
                    InputLineCount = inLines,
                    OutputLineCount = ClipboardContentDetector.CountLines(current),
                    ElapsedMs = Math.Round(stepSw.Elapsed.TotalMilliseconds, 3),
                    ErrorMessage = message
                });
                result.ErrorMessage = message;
                result.FinalOutput = current;
                totalSw.Stop();
                result.TotalElapsedMs = Math.Round(totalSw.Elapsed.TotalMilliseconds, 3);
                return result;
            }
        }

        totalSw.Stop();
        result.FinalOutput = current;
        result.TotalElapsedMs = Math.Round(totalSw.Elapsed.TotalMilliseconds, 3);
        return result;
    }

    public static string ExecuteSingleStep(string input, PipelineStep step)
    {
        ArgumentNullException.ThrowIfNull(step);
        string text = NormalizeLineEndings(input ?? string.Empty);

        return step.Kind switch
        {
            PipelineStepKind.TrimLines => RunTrimLines(text),
            PipelineStepKind.RemoveEmptyLines => RunRemoveEmptyLines(text),
            PipelineStepKind.DeduplicateLines => RunDeduplicateLines(text, step.Param1),
            PipelineStepKind.SortLinesAsc => RunSortLines(text, descending: false, step.Param1),
            PipelineStepKind.SortLinesDesc => RunSortLines(text, descending: true, step.Param1),
            PipelineStepKind.ReverseLines => RunReverseLines(text),
            PipelineStepKind.AddPrefixSuffix => RunAddPrefixSuffix(text, step.Param1, step.Param2),
            PipelineStepKind.WrapQuoteJoin => RunWrapQuoteJoin(text, step.Param1, step.Param2),
            PipelineStepKind.RegexReplace => RunRegexReplace(text, step.Param1, step.Param2),
            PipelineStepKind.Base64Encode => RunBase64Encode(text, step.Param1),
            PipelineStepKind.Base64Decode => RunBase64Decode(text),
            PipelineStepKind.UrlEncode => RunUrlEncode(text),
            PipelineStepKind.UrlDecode => RunUrlDecode(text, step.Param1),
            PipelineStepKind.JsonPrettify => RunJsonFormat(text, indented: true),
            PipelineStepKind.JsonMinify => RunJsonFormat(text, indented: false),
            PipelineStepKind.CaseConvert => RunCaseConvert(text, step.Param1),
            PipelineStepKind.ExtractPattern => RunExtractPattern(text, step.Param1, step.Param2),
            PipelineStepKind.Sha256Hash => RunSha256Hash(text, step.Param1),
            PipelineStepKind.NumberLines => RunNumberLines(text, step.Param1, step.Param2),
            _ => throw new NotSupportedException($"Unsupported pipeline step kind: {step.Kind}")
        };
    }

    private static string NormalizeLineEndings(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    private static string[] SplitLines(string text) =>
        text.Length == 0 ? Array.Empty<string>() : text.Split('\n');

    private static string RunTrimLines(string text)
    {
        if (text.Length == 0) return string.Empty;
        return string.Join("\n", SplitLines(text).Select(line => line.Trim()));
    }

    private static string RunRemoveEmptyLines(string text)
    {
        if (text.Length == 0) return string.Empty;
        return string.Join("\n", SplitLines(text).Where(line => !string.IsNullOrWhiteSpace(line)));
    }

    private static string RunDeduplicateLines(string text, string? mode)
    {
        if (text.Length == 0) return string.Empty;
        bool ignoreCase = string.Equals(mode?.Trim(), "ignoreCase", StringComparison.OrdinalIgnoreCase);
        var seen = new HashSet<string>(ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var output = new List<string>();
        foreach (string line in SplitLines(text))
        {
            if (seen.Add(line))
            {
                output.Add(line);
            }
        }
        return string.Join("\n", output);
    }

    private static string RunSortLines(string text, bool descending, string? mode)
    {
        if (text.Length == 0) return string.Empty;
        string[] lines = SplitLines(text);
        string normalizedMode = (mode ?? string.Empty).Trim();

        if (string.Equals(normalizedMode, "numeric", StringComparison.OrdinalIgnoreCase))
        {
            Comparison<string> cmp = (a, b) =>
            {
                bool aNum = double.TryParse(a.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double av);
                bool bNum = double.TryParse(b.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double bv);
                int c = (aNum, bNum) switch
                {
                    (true, true) => av.CompareTo(bv),
                    (true, false) => -1,
                    (false, true) => 1,
                    _ => StringComparer.OrdinalIgnoreCase.Compare(a, b)
                };
                return descending ? -c : c;
            };
            Array.Sort(lines, cmp);
            return string.Join("\n", lines);
        }

        StringComparer comparer = string.Equals(normalizedMode, "caseSensitive", StringComparison.OrdinalIgnoreCase)
            ? StringComparer.Ordinal
            : StringComparer.OrdinalIgnoreCase;

        IEnumerable<string> sorted = descending
            ? lines.OrderByDescending(l => l, comparer)
            : lines.OrderBy(l => l, comparer);
        return string.Join("\n", sorted);
    }

    private static string RunReverseLines(string text)
    {
        if (text.Length == 0) return string.Empty;
        string[] lines = SplitLines(text);
        Array.Reverse(lines);
        return string.Join("\n", lines);
    }

    private static string RunAddPrefixSuffix(string text, string? prefix, string? suffix)
    {
        if (text.Length == 0) return string.Empty;
        string p = prefix ?? string.Empty;
        string s = suffix ?? string.Empty;
        return string.Join("\n", SplitLines(text).Select(line => p + line + s));
    }

    private static string RunWrapQuoteJoin(string text, string? quoteParam, string? delimiterParam)
    {
        if (text.Length == 0) return string.Empty;

        string quote = string.IsNullOrEmpty(quoteParam) ? "'" : quoteParam;
        string open = quote;
        string close = quote;

        if (quote is "()" or "[]" or "{}" or "<>")
        {
            open = quote[0].ToString();
            close = quote[1].ToString();
        }

        string delimiter = string.IsNullOrEmpty(delimiterParam)
            ? ", "
            : UnescapeEscapes(delimiterParam);

        IEnumerable<string> nonEmpty = SplitLines(text).Where(l => !string.IsNullOrWhiteSpace(l));
        return string.Join(delimiter, nonEmpty.Select(line => open + line + close));
    }

    private static string RunRegexReplace(string text, string? pattern, string? replacement)
    {
        if (string.IsNullOrEmpty(pattern))
        {
            return text;
        }

        Regex regex;
        try
        {
            regex = new Regex(pattern, RegexOptions.Multiline | RegexOptions.CultureInvariant, RegexTimeout);
        }
        catch (ArgumentException ex)
        {
            throw new InvalidOperationException($"Invalid regular expression: {ex.Message}", ex);
        }

        try
        {
            string rep = UnescapeEscapes(replacement ?? string.Empty);
            return regex.Replace(text, rep);
        }
        catch (RegexMatchTimeoutException ex)
        {
            throw new InvalidOperationException("Regex timed out after 2 seconds (ReDoS guard triggered).", ex);
        }
    }

    private static string RunBase64Encode(string text, string? variant)
    {
        string encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(text));
        if (string.Equals(variant?.Trim(), "urlSafe", StringComparison.OrdinalIgnoreCase))
        {
            return encoded.Replace('+', '-').Replace('/', '_').TrimEnd('=');
        }
        return encoded;
    }

    private static string RunBase64Decode(string text)
    {
        string compact = Regex.Replace(text, @"\s+", string.Empty, RegexOptions.CultureInvariant, RegexTimeout);
        if (compact.Length == 0)
        {
            return string.Empty;
        }

        string normalized = compact.Replace('-', '+').Replace('_', '/');
        int mod = normalized.Length % 4;
        if (mod == 1)
        {
            throw new InvalidOperationException("Invalid Base64 input length.");
        }
        if (mod > 0)
        {
            normalized = normalized.PadRight(normalized.Length + (4 - mod), '=');
        }

        try
        {
            byte[] bytes = Convert.FromBase64String(normalized);
            return Encoding.UTF8.GetString(bytes);
        }
        catch (FormatException ex)
        {
            throw new InvalidOperationException($"Invalid Base64 payload: {ex.Message}", ex);
        }
    }

    private static string RunUrlEncode(string text)
    {
        if (text.Length == 0) return string.Empty;

        // Chunk strings > 32 KB to stay well under Uri.EscapeDataString's internal limit.
        const int chunkSize = 32000;
        if (text.Length <= chunkSize)
        {
            return Uri.EscapeDataString(text);
        }

        var sb = new StringBuilder(text.Length * 2);
        for (int i = 0; i < text.Length; i += chunkSize)
        {
            int len = Math.Min(chunkSize, text.Length - i);
            sb.Append(Uri.EscapeDataString(text.Substring(i, len)));
        }
        return sb.ToString();
    }

    private static string RunUrlDecode(string text, string? mode)
    {
        if (text.Length == 0) return string.Empty;
        string prepared = string.Equals(mode?.Trim(), "plusAsSpace", StringComparison.OrdinalIgnoreCase)
            ? text.Replace('+', ' ')
            : text;
        try
        {
            return Uri.UnescapeDataString(prepared);
        }
        catch (UriFormatException ex)
        {
            throw new InvalidOperationException($"Malformed URL escape sequence: {ex.Message}", ex);
        }
    }

    private static string RunJsonFormat(string text, bool indented)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(text, LenientJsonReadOptions);
            return JsonSerializer.Serialize(doc.RootElement, indented ? PrettyJsonOptions : MinifyJsonOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException($"Invalid JSON: {ex.Message}", ex);
        }
    }

    private static string RunCaseConvert(string text, string? targetCase)
    {
        if (text.Length == 0) return string.Empty;

        string mode = string.IsNullOrWhiteSpace(targetCase) ? "snake_case" : targetCase.Trim();
        if (string.Equals(mode, "UPPER", StringComparison.OrdinalIgnoreCase))
        {
            return text.ToUpperInvariant();
        }

        if (string.Equals(mode, "lower", StringComparison.OrdinalIgnoreCase))
        {
            return text.ToLowerInvariant();
        }

        string[] lines = SplitLines(text);
        for (int i = 0; i < lines.Length; i++)
        {
            lines[i] = ConvertIdentifierCase(lines[i], mode);
        }
        return string.Join("\n", lines);
    }

    private static string ConvertIdentifierCase(string line, string mode)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return line;
        }

        List<string> words = TokenizeWords(line);
        if (words.Count == 0)
        {
            return line;
        }

        return mode switch
        {
            "camelCase" => words[0].ToLowerInvariant() + string.Concat(words.Skip(1).Select(Capitalize)),
            "PascalCase" => string.Concat(words.Select(Capitalize)),
            "snake_case" => string.Join("_", words.Select(w => w.ToLowerInvariant())),
            "kebab-case" => string.Join("-", words.Select(w => w.ToLowerInvariant())),
            _ => string.Join("_", words.Select(w => w.ToLowerInvariant()))
        };
    }

    private static List<string> TokenizeWords(string input)
    {
        var words = new List<string>();
        var current = new StringBuilder();

        for (int i = 0; i < input.Length; i++)
        {
            char c = input[i];
            if (!char.IsLetterOrDigit(c))
            {
                if (current.Length > 0)
                {
                    words.Add(current.ToString());
                    current.Clear();
                }
                continue;
            }

            if (current.Length > 0)
            {
                char prev = current[^1];
                bool boundary =
                    (char.IsLower(prev) && char.IsUpper(c)) ||
                    (char.IsDigit(prev) && char.IsLetter(c)) ||
                    (char.IsLetter(prev) && char.IsDigit(c)) ||
                    (char.IsUpper(prev) && char.IsUpper(c) && i + 1 < input.Length && char.IsLower(input[i + 1]));

                if (boundary)
                {
                    words.Add(current.ToString());
                    current.Clear();
                }
            }

            current.Append(c);
        }

        if (current.Length > 0)
        {
            words.Add(current.ToString());
        }

        return words;
    }

    private static string Capitalize(string word)
    {
        if (string.IsNullOrEmpty(word)) return string.Empty;
        if (word.Length == 1) return word.ToUpperInvariant();
        return char.ToUpperInvariant(word[0]) + word[1..].ToLowerInvariant();
    }

    private static string RunExtractPattern(string text, string? patternName, string? dedupMode)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        string kind = string.IsNullOrWhiteSpace(patternName) ? "URLs" : patternName.Trim();
        Regex regex = kind.ToLowerInvariant() switch
        {
            "emails" or "email" => EmailExtractRegex,
            "urls" or "url" => UrlExtractRegex,
            "ipv4" or "ip" => Ipv4ExtractRegex,
            "uuids" or "uuid" or "guids" => UuidExtractRegex,
            "numbers" or "number" => NumberExtractRegex,
            _ => throw new InvalidOperationException($"Unknown extraction pattern '{kind}'. Expected Emails, URLs, IPv4, UUIDs, or Numbers.")
        };

        bool uniqueOnly = string.Equals(dedupMode?.Trim(), "unique", StringComparison.OrdinalIgnoreCase);
        bool isUrl = kind.Equals("urls", StringComparison.OrdinalIgnoreCase) || kind.Equals("url", StringComparison.OrdinalIgnoreCase);

        try
        {
            var matches = new List<string>();
            var seen = uniqueOnly ? new HashSet<string>(StringComparer.OrdinalIgnoreCase) : null;

            foreach (Match m in regex.Matches(text))
            {
                if (!m.Success) continue;
                string val = m.Value;
                if (isUrl)
                {
                    val = val.TrimEnd('.', ',', ';', ':', '!', '?');
                }

                if (string.IsNullOrEmpty(val)) continue;
                if (seen is null || seen.Add(val))
                {
                    matches.Add(val);
                }
            }

            return string.Join("\n", matches);
        }
        catch (RegexMatchTimeoutException ex)
        {
            throw new InvalidOperationException("Pattern extraction timed out after 2 seconds.", ex);
        }
    }

    private static string RunSha256Hash(string text, string? mode)
    {
        string normalized = string.IsNullOrWhiteSpace(mode) ? "fullLower" : mode.Trim();
        if (string.Equals(normalized, "perLine", StringComparison.OrdinalIgnoreCase))
        {
            if (text.Length == 0) return string.Empty;
            return string.Join("\n", SplitLines(text).Select(line =>
                string.IsNullOrEmpty(line)
                    ? string.Empty
                    : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(line))).ToLowerInvariant()));
        }

        string hex = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        return string.Equals(normalized, "fullUpper", StringComparison.OrdinalIgnoreCase)
            ? hex
            : hex.ToLowerInvariant();
    }

    private static string RunNumberLines(string text, string? startParam, string? separatorParam)
    {
        if (text.Length == 0) return string.Empty;
        int start = int.TryParse(startParam?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed)
            ? parsed
            : 1;
        string sep = string.IsNullOrEmpty(separatorParam) ? ". " : UnescapeEscapes(separatorParam);

        string[] lines = SplitLines(text);
        for (int i = 0; i < lines.Length; i++)
        {
            lines[i] = $"{start + i}{sep}{lines[i]}";
        }
        return string.Join("\n", lines);
    }

    private static string UnescapeEscapes(string raw) =>
        raw.Replace("\\n", "\n", StringComparison.Ordinal)
           .Replace("\\t", "\t", StringComparison.Ordinal)
           .Replace("\\r", "\r", StringComparison.Ordinal);
}
