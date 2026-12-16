using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Text;

namespace Toolbox.Extension.UtilitiesHub.Core;

public enum AngleUnit
{
    Radians = 0,
    Degrees = 1
}

public enum ProgrammerBase
{
    Dec = 0,
    Hex = 1,
    Bin = 2,
    Oct = 3
}

public enum ProgrammerBitwiseOp
{
    And = 0,
    Or = 1,
    Xor = 2,
    Not = 3,
    ShiftLeft = 4,
    ShiftRight = 5
}

public enum UnitCategory
{
    Storage = 0,
    Temperature = 1,
    Time = 2
}

public sealed record CalcEvalResult(
    bool Success,
    decimal Value,
    string FormattedValue,
    string Expression,
    string? ErrorMessage = null);

public sealed record CalcTapeEntry(
    string Id,
    string Expression,
    decimal Result,
    string FormattedResult,
    DateTimeOffset TimestampUtc);

public sealed record ProgrammerNumberResult(
    bool Success,
    long SignedValue,
    ulong UnsignedValue,
    bool IsUnsigned,
    string Decimal,
    string DecimalSigned,
    string DecimalUnsigned,
    string Hex,
    string HexGrouped,
    string Binary,
    string BinaryGrouped,
    string Octal,
    int PopCount,
    int ActiveBitWidth,
    string HexBytesBigEndian,
    string? ErrorMessage = null);

public sealed record UnitDefinition(
    string Code,
    string Label,
    UnitCategory Category,
    string Description);

public sealed record UnitConversionEntry(
    UnitDefinition Unit,
    decimal Value,
    string FormattedValue);

public sealed record UnitConversionResult(
    bool Success,
    UnitCategory Category,
    decimal InputValue,
    string FromUnitCode,
    IReadOnlyList<UnitConversionEntry> Conversions,
    string? ErrorMessage = null);

/// <summary>
/// Pure-C# exact decimal scientific calculator, 64-bit programmer base/bitwise converter,
/// and exact decimal storage/temperature/time unit converter (zero WinUI dependencies).
/// </summary>
public sealed class DecimalCalculatorService
{
    public const decimal Pi = 3.1415926535897932384626433833m;
    public const decimal E = 2.7182818284590452353602874714m;
    public const decimal Tau = 6.2831853071795864769252867666m;

    private static readonly IReadOnlyList<UnitDefinition> AllUnits =
    [
        // Storage (SI decimal + IEC binary)
        new("B", "Bytes (B)", UnitCategory.Storage, "Base byte unit"),
        new("KB", "Kilobytes (KB)", UnitCategory.Storage, "1,000 bytes (SI)"),
        new("MB", "Megabytes (MB)", UnitCategory.Storage, "1,000² bytes (SI)"),
        new("GB", "Gigabytes (GB)", UnitCategory.Storage, "1,000³ bytes (SI)"),
        new("TB", "Terabytes (TB)", UnitCategory.Storage, "1,000⁴ bytes (SI)"),
        new("KiB", "Kibibytes (KiB)", UnitCategory.Storage, "1,024 bytes (IEC)"),
        new("MiB", "Mebibytes (MiB)", UnitCategory.Storage, "1,024² bytes (IEC)"),
        new("GiB", "Gibibytes (GiB)", UnitCategory.Storage, "1,024³ bytes (IEC)"),
        new("TiB", "Tebibytes (TiB)", UnitCategory.Storage, "1,024⁴ bytes (IEC)"),

        // Temperature
        new("C", "Celsius (°C)", UnitCategory.Temperature, "Metric temperature scale"),
        new("F", "Fahrenheit (°F)", UnitCategory.Temperature, "Imperial temperature scale"),
        new("K", "Kelvin (K)", UnitCategory.Temperature, "Absolute thermodynamic scale"),

        // Time
        new("ms", "Milliseconds (ms)", UnitCategory.Time, "1/1,000 second"),
        new("s", "Seconds (s)", UnitCategory.Time, "Base SI time unit"),
        new("min", "Minutes (min)", UnitCategory.Time, "60 seconds"),
        new("hr", "Hours (hr)", UnitCategory.Time, "3,600 seconds"),
        new("day", "Days (day)", UnitCategory.Time, "86,400 seconds")
    ];

    private static readonly Dictionary<string, decimal> StorageBytesFactor = new(StringComparer.OrdinalIgnoreCase)
    {
        ["B"] = 1m,
        ["Bytes"] = 1m,
        ["KB"] = 1_000m,
        ["MB"] = 1_000_000m,
        ["GB"] = 1_000_000_000m,
        ["TB"] = 1_000_000_000_000m,
        ["KiB"] = 1_024m,
        ["MiB"] = 1_048_576m,
        ["GiB"] = 1_073_741_824m,
        ["TiB"] = 1_099_511_627_776m
    };

    private static readonly Dictionary<string, decimal> TimeMsFactor = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ms"] = 1m,
        ["s"] = 1_000m,
        ["min"] = 60_000m,
        ["hr"] = 3_600_000m,
        ["day"] = 86_400_000m
    };

    private readonly List<CalcTapeEntry> _tape = new();

    public IReadOnlyList<CalcTapeEntry> Tape => _tape;

    public decimal LastAnswer { get; private set; }

    public void ClearTape()
    {
        _tape.Clear();
    }

    public CalcEvalResult EvaluateAndRecord(string expression, AngleUnit angleUnit = AngleUnit.Radians)
    {
        CalcEvalResult result = Evaluate(expression, angleUnit, LastAnswer);
        if (result.Success)
        {
            LastAnswer = result.Value;
            _tape.Insert(0, new CalcTapeEntry(
                Id: Guid.NewGuid().ToString("N")[..8],
                Expression: result.Expression,
                Result: result.Value,
                FormattedResult: result.FormattedValue,
                TimestampUtc: DateTimeOffset.UtcNow));

            if (_tape.Count > 100)
            {
                _tape.RemoveRange(100, _tape.Count - 100);
            }
        }

        return result;
    }

    /// <summary>
    /// Evaluates a mathematical expression using exact <see cref="decimal"/> arithmetic wherever possible.
    /// </summary>
    public static CalcEvalResult Evaluate(string? expression, AngleUnit angleUnit = AngleUnit.Radians, decimal lastAnswer = 0m)
    {
        string trimmed = (expression ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return new CalcEvalResult(false, 0m, string.Empty, trimmed, "Enter an expression to evaluate.");
        }

        try
        {
            List<Token> tokens = Tokenize(trimmed);
            if (tokens.Count == 0)
            {
                return new CalcEvalResult(false, 0m, string.Empty, trimmed, "Enter an expression to evaluate.");
            }

            var parser = new RecursiveDescentParser(tokens, angleUnit, lastAnswer);
            decimal rawValue = parser.ParseExpression();
            parser.EnsureAtEnd();

            decimal normalized = NormalizeDecimal(rawValue);
            string formatted = FormatDecimal(normalized);
            return new CalcEvalResult(true, normalized, formatted, trimmed);
        }
        catch (DivideByZeroException)
        {
            return new CalcEvalResult(false, 0m, string.Empty, trimmed, "Division by zero.");
        }
        catch (OverflowException)
        {
            return new CalcEvalResult(false, 0m, string.Empty, trimmed, "Result exceeded exact decimal precision range (±7.9×10²⁸).");
        }
        catch (FormatException ex)
        {
            return new CalcEvalResult(false, 0m, string.Empty, trimmed, ex.Message);
        }
        catch (ArgumentException ex)
        {
            return new CalcEvalResult(false, 0m, string.Empty, trimmed, ex.Message);
        }
    }

    public static decimal NormalizeDecimal(decimal value)
    {
        if (value == 0m)
        {
            return 0m;
        }

        // Remove trailing fractional zeros while keeping exact decimal value intact.
        int[] bits = decimal.GetBits(value);
        int flags = bits[3];
        int scale = (flags >> 16) & 0x7F;
        if (scale == 0)
        {
            return value;
        }

        bool isNegative = (flags & unchecked((int)0x80000000)) != 0;
        var mantissa = new BigInteger(new byte[]
        {
            (byte)(bits[0] & 0xFF), (byte)((bits[0] >> 8) & 0xFF), (byte)((bits[0] >> 16) & 0xFF), (byte)((bits[0] >> 24) & 0xFF),
            (byte)(bits[1] & 0xFF), (byte)((bits[1] >> 8) & 0xFF), (byte)((bits[1] >> 16) & 0xFF), (byte)((bits[1] >> 24) & 0xFF),
            (byte)(bits[2] & 0xFF), (byte)((bits[2] >> 8) & 0xFF), (byte)((bits[2] >> 16) & 0xFF), (byte)((bits[2] >> 24) & 0xFF),
            0 // unsigned positive sign byte
        });

        while (scale > 0 && mantissa % 10 == 0)
        {
            mantissa /= 10;
            scale--;
        }

        byte[] raw = mantissa.ToByteArray(isUnsigned: true, isBigEndian: false);
        Span<byte> buf = stackalloc byte[12];
        raw.AsSpan(0, Math.Min(raw.Length, 12)).CopyTo(buf);

        int lo = BitConverter.ToInt32(buf[0..4]);
        int mid = BitConverter.ToInt32(buf[4..8]);
        int hi = BitConverter.ToInt32(buf[8..12]);
        return new decimal(lo, mid, hi, isNegative, (byte)scale);
    }

    public static string FormatDecimal(decimal value)
    {
        decimal normalized = NormalizeDecimal(value);
        return normalized.ToString("G29", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// High-precision exact decimal square root using Newton-Raphson iteration.
    /// </summary>
    public static decimal DecimalSqrt(decimal x)
    {
        if (x < 0m)
        {
            throw new ArgumentException("Cannot take square root of a negative number.");
        }

        if (x == 0m)
        {
            return 0m;
        }

        decimal current = (decimal)Math.Sqrt((double)x);
        if (current == 0m)
        {
            current = x;
        }

        for (int i = 0; i < 32; i++)
        {
            decimal next = (current + (x / current)) / 2m;
            if (next == current)
            {
                break;
            }
            current = next;
        }

        return NormalizeDecimal(current);
    }

    // ==================== PROGRAMMER CONVERTER & BITWISE ====================

    public static ProgrammerNumberResult ParseProgrammerNumber(string? input, ProgrammerBase inputBase, bool isUnsigned)
    {
        string raw = (input ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(raw))
        {
            return FormatProgrammerNumber(0L, 0UL, isUnsigned);
        }

        // Remove common visual separators (spaces and underscores).
        string cleaned = raw.Replace(" ", string.Empty, StringComparison.Ordinal)
            .Replace("_", string.Empty, StringComparison.Ordinal)
            .Replace(",", string.Empty, StringComparison.Ordinal);

        try
        {
            if (inputBase == ProgrammerBase.Dec)
            {
                if (isUnsigned)
                {
                    if (!ulong.TryParse(cleaned, NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong uval))
                    {
                        return ProgrammerError($"'{raw}' is not a valid 64-bit unsigned decimal integer.", isUnsigned);
                    }

                    return FormatProgrammerNumber(unchecked((long)uval), uval, isUnsigned: true);
                }
                else
                {
                    if (!long.TryParse(cleaned, NumberStyles.Integer, CultureInfo.InvariantCulture, out long sval))
                    {
                        return ProgrammerError($"'{raw}' is not a valid 64-bit signed decimal integer.", isUnsigned);
                    }

                    return FormatProgrammerNumber(sval, unchecked((ulong)sval), isUnsigned: false);
                }
            }

            bool isNegative = false;
            if (cleaned.StartsWith('-'))
            {
                if (isUnsigned)
                {
                    return ProgrammerError("Negative values are not valid in Unsigned (UInt64) mode.", isUnsigned);
                }

                isNegative = true;
                cleaned = cleaned[1..];
            }
            else if (cleaned.StartsWith('+'))
            {
                cleaned = cleaned[1..];
            }

            if (inputBase == ProgrammerBase.Hex &&
                (cleaned.StartsWith("0x", StringComparison.OrdinalIgnoreCase)))
            {
                cleaned = cleaned[2..];
            }
            else if (inputBase == ProgrammerBase.Bin &&
                (cleaned.StartsWith("0b", StringComparison.OrdinalIgnoreCase)))
            {
                cleaned = cleaned[2..];
            }
            else if (inputBase == ProgrammerBase.Oct &&
                (cleaned.StartsWith("0o", StringComparison.OrdinalIgnoreCase)))
            {
                cleaned = cleaned[2..];
            }

            if (string.IsNullOrEmpty(cleaned))
            {
                return ProgrammerError($"Enter digits for {inputBase} input.", isUnsigned);
            }

            int radix = inputBase switch
            {
                ProgrammerBase.Hex => 16,
                ProgrammerBase.Bin => 2,
                ProgrammerBase.Oct => 8,
                _ => 10
            };

            ulong parsed = ParseUnsignedRadix64(cleaned, radix);
            if (isNegative)
            {
                long negated = unchecked(-(long)parsed);
                return FormatProgrammerNumber(negated, unchecked((ulong)negated), isUnsigned: false);
            }

            return FormatProgrammerNumber(unchecked((long)parsed), parsed, isUnsigned);
        }
        catch (OverflowException)
        {
            return ProgrammerError($"Value '{raw}' overflows 64 bits.", isUnsigned);
        }
        catch (FormatException ex)
        {
            return ProgrammerError(ex.Message, isUnsigned);
        }
    }

    public static ProgrammerNumberResult ApplyBitwise(
        long leftSigned,
        ulong leftUnsigned,
        ProgrammerBitwiseOp op,
        ulong rightUnsigned,
        bool isUnsigned)
    {
        if (op is ProgrammerBitwiseOp.ShiftLeft or ProgrammerBitwiseOp.ShiftRight)
        {
            if (rightUnsigned > 63UL)
            {
                return ProgrammerError("Shift count must be between 0 and 63.", isUnsigned);
            }

            int shift = (int)rightUnsigned;
            if (op == ProgrammerBitwiseOp.ShiftLeft)
            {
                ulong shiftedU = leftUnsigned << shift;
                return FormatProgrammerNumber(unchecked((long)shiftedU), shiftedU, isUnsigned);
            }

            if (isUnsigned)
            {
                ulong shiftedU = leftUnsigned >> shift;
                return FormatProgrammerNumber(unchecked((long)shiftedU), shiftedU, isUnsigned: true);
            }
            else
            {
                long shiftedS = leftSigned >> shift; // arithmetic sign-extending right shift
                return FormatProgrammerNumber(shiftedS, unchecked((ulong)shiftedS), isUnsigned: false);
            }
        }

        ulong resultU = op switch
        {
            ProgrammerBitwiseOp.And => leftUnsigned & rightUnsigned,
            ProgrammerBitwiseOp.Or => leftUnsigned | rightUnsigned,
            ProgrammerBitwiseOp.Xor => leftUnsigned ^ rightUnsigned,
            ProgrammerBitwiseOp.Not => ~leftUnsigned,
            _ => leftUnsigned
        };

        return FormatProgrammerNumber(unchecked((long)resultU), resultU, isUnsigned);
    }

    public static ProgrammerNumberResult FormatProgrammerNumber(long signedVal, ulong unsignedVal, bool isUnsigned)
    {
        string decSigned = signedVal.ToString(CultureInfo.InvariantCulture);
        string decUnsigned = unsignedVal.ToString(CultureInfo.InvariantCulture);
        string hex = unsignedVal.ToString("X", CultureInfo.InvariantCulture);
        string hexGrouped = GroupFromRight(hex, 4);

        string binRaw = Convert.ToString(unchecked((long)unsignedVal), 2);
        int paddedLen = Math.Max(4, ((binRaw.Length + 3) / 4) * 4);
        string binPadded = binRaw.PadLeft(paddedLen, '0');
        string binGrouped = GroupFromRight(binPadded, 4);

        string oct = Convert.ToString(unchecked((long)unsignedVal), 8);
        int popCount = BitOperations.PopCount(unsignedVal);

        int bitWidth = unsignedVal <= 0xFFUL ? 8
            : unsignedVal <= 0xFFFFUL ? 16
            : unsignedVal <= 0xFFFF_FFFFUL ? 32
            : 64;

        Span<byte> bytes = stackalloc byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64BigEndian(bytes, unsignedVal);
        var byteSb = new StringBuilder(23);
        for (int i = 0; i < 8; i++)
        {
            if (i > 0) byteSb.Append(' ');
            byteSb.Append(bytes[i].ToString("X2", CultureInfo.InvariantCulture));
        }

        return new ProgrammerNumberResult(
            Success: true,
            SignedValue: signedVal,
            UnsignedValue: unsignedVal,
            IsUnsigned: isUnsigned,
            Decimal: isUnsigned ? decUnsigned : decSigned,
            DecimalSigned: decSigned,
            DecimalUnsigned: decUnsigned,
            Hex: hex,
            HexGrouped: hexGrouped,
            Binary: binRaw,
            BinaryGrouped: binGrouped,
            Octal: oct,
            PopCount: popCount,
            ActiveBitWidth: bitWidth,
            HexBytesBigEndian: byteSb.ToString());
    }

    private static ProgrammerNumberResult ProgrammerError(string message, bool isUnsigned) =>
        new(false, 0L, 0UL, isUnsigned, "0", "0", "0", "0", "0", "0", "0000", "0", 0, 8, "00 00 00 00 00 00 00 00", message);

    private static ulong ParseUnsignedRadix64(string digits, int radix)
    {
        ulong result = 0;
        foreach (char ch in digits)
        {
            int digit = ch switch
            {
                >= '0' and <= '9' => ch - '0',
                >= 'a' and <= 'f' => 10 + (ch - 'a'),
                >= 'A' and <= 'F' => 10 + (ch - 'A'),
                _ => -1
            };

            if (digit < 0 || digit >= radix)
            {
                throw new FormatException($"Invalid digit '{ch}' for base-{radix} integer.");
            }

            checked
            {
                result = (result * (ulong)radix) + (ulong)digit;
            }
        }

        return result;
    }

    private static string GroupFromRight(string text, int groupSize)
    {
        if (text.Length <= groupSize)
        {
            return text;
        }

        var sb = new StringBuilder(text.Length + (text.Length / groupSize));
        int firstGroup = text.Length % groupSize;
        if (firstGroup == 0)
        {
            firstGroup = groupSize;
        }

        sb.Append(text, 0, firstGroup);
        for (int i = firstGroup; i < text.Length; i += groupSize)
        {
            sb.Append(' ');
            sb.Append(text, i, groupSize);
        }

        return sb.ToString();
    }

    // ==================== UNIT & STORAGE CONVERTER ====================

    public static IReadOnlyList<UnitDefinition> GetUnits(UnitCategory category)
    {
        var list = new List<UnitDefinition>();
        foreach (UnitDefinition u in AllUnits)
        {
            if (u.Category == category)
            {
                list.Add(u);
            }
        }

        return list;
    }

    public static decimal ConvertUnit(UnitCategory category, decimal value, string fromUnitCode, string toUnitCode)
    {
        if (string.Equals(fromUnitCode, toUnitCode, StringComparison.OrdinalIgnoreCase))
        {
            return NormalizeDecimal(value);
        }

        decimal result = category switch
        {
            UnitCategory.Storage => ConvertStorage(value, fromUnitCode, toUnitCode),
            UnitCategory.Temperature => ConvertTemperature(value, fromUnitCode, toUnitCode),
            UnitCategory.Time => ConvertTime(value, fromUnitCode, toUnitCode),
            _ => throw new ArgumentOutOfRangeException(nameof(category))
        };

        return NormalizeDecimal(result);
    }

    public static UnitConversionResult ConvertAllUnits(UnitCategory category, decimal value, string fromUnitCode)
    {
        try
        {
            IReadOnlyList<UnitDefinition> units = GetUnits(category);
            var entries = new List<UnitConversionEntry>(units.Count);
            foreach (UnitDefinition target in units)
            {
                decimal converted = ConvertUnit(category, value, fromUnitCode, target.Code);
                entries.Add(new UnitConversionEntry(target, converted, FormatDecimal(converted)));
            }

            return new UnitConversionResult(true, category, value, fromUnitCode, entries);
        }
        catch (OverflowException)
        {
            return new UnitConversionResult(false, category, value, fromUnitCode, Array.Empty<UnitConversionEntry>(), "Value overflowed exact decimal range.");
        }
        catch (Exception ex)
        {
            return new UnitConversionResult(false, category, value, fromUnitCode, Array.Empty<UnitConversionEntry>(), ex.Message);
        }
    }

    private static decimal ConvertStorage(decimal value, string fromCode, string toCode)
    {
        if (!StorageBytesFactor.TryGetValue(fromCode, out decimal fromFactor))
        {
            throw new ArgumentException($"Unknown storage unit '{fromCode}'.", nameof(fromCode));
        }

        if (!StorageBytesFactor.TryGetValue(toCode, out decimal toFactor))
        {
            throw new ArgumentException($"Unknown storage unit '{toCode}'.", nameof(toCode));
        }

        decimal bytes = value * fromFactor;
        return bytes / toFactor;
    }

    private static decimal ConvertTemperature(decimal value, string fromCode, string toCode)
    {
        string f = fromCode.Trim().TrimStart('°').ToUpperInvariant();
        string t = toCode.Trim().TrimStart('°').ToUpperInvariant();

        decimal celsius = f switch
        {
            "C" => value,
            "F" => (value - 32m) * 5m / 9m,
            "K" => value - 273.15m,
            _ => throw new ArgumentException($"Unknown temperature unit '{fromCode}'.", nameof(fromCode))
        };

        return t switch
        {
            "C" => celsius,
            "F" => (celsius * 9m / 5m) + 32m,
            "K" => celsius + 273.15m,
            _ => throw new ArgumentException($"Unknown temperature unit '{toCode}'.", nameof(toCode))
        };
    }

    private static decimal ConvertTime(decimal value, string fromCode, string toCode)
    {
        if (!TimeMsFactor.TryGetValue(fromCode, out decimal fromFactor))
        {
            throw new ArgumentException($"Unknown time unit '{fromCode}'.", nameof(fromCode));
        }

        if (!TimeMsFactor.TryGetValue(toCode, out decimal toFactor))
        {
            throw new ArgumentException($"Unknown time unit '{toCode}'.", nameof(toCode));
        }

        decimal ms = value * fromFactor;
        return ms / toFactor;
    }

    // ==================== EXPRESSION TOKENIZER & PARSER ====================

    private enum TokenKind
    {
        Number,
        Identifier,
        Plus,
        Minus,
        Star,
        Slash,
        Percent,
        Caret,
        LeftParen,
        RightParen,
        Comma
    }

    private readonly record struct Token(TokenKind Kind, string Text, decimal NumericValue = 0m);

    private static List<Token> Tokenize(string input)
    {
        var tokens = new List<Token>();
        int i = 0;

        while (i < input.Length)
        {
            char ch = input[i];
            if (char.IsWhiteSpace(ch))
            {
                i++;
                continue;
            }

            // Hex (0x...) or Binary (0b...) integer literals
            if (ch == '0' && i + 2 < input.Length && (input[i + 1] is 'x' or 'X' or 'b' or 'B'))
            {
                bool isHex = input[i + 1] is 'x' or 'X';
                int start = i;
                i += 2;
                var digits = new StringBuilder();
                while (i < input.Length && (IsRadixDigit(input[i], isHex ? 16 : 2) || input[i] == '_'))
                {
                    if (input[i] != '_')
                    {
                        digits.Append(input[i]);
                    }
                    i++;
                }

                if (digits.Length == 0)
                {
                    throw new FormatException($"Incomplete {(isHex ? "hex" : "binary")} literal at position {start + 1}.");
                }

                ulong val = ParseUnsignedRadix64(digits.ToString(), isHex ? 16 : 2);
                tokens.Add(new Token(TokenKind.Number, input[start..i], val));
                continue;
            }

            if (char.IsDigit(ch) || (ch == '.' && i + 1 < input.Length && char.IsDigit(input[i + 1])))
            {
                int start = i;
                bool hasDot = false;
                while (i < input.Length && (char.IsDigit(input[i]) || input[i] == '.' || input[i] == '_'))
                {
                    if (input[i] == '.')
                    {
                        if (hasDot)
                        {
                            throw new FormatException($"Unexpected decimal point at position {i + 1}.");
                        }
                        hasDot = true;
                    }
                    i++;
                }

                // Optional scientific notation: e.g., 1.5e-3 or 2E+6
                if (i < input.Length && (input[i] is 'e' or 'E'))
                {
                    int expStart = i;
                    int scan = i + 1;
                    if (scan < input.Length && (input[scan] is '+' or '-'))
                    {
                        scan++;
                    }

                    int digitsStart = scan;
                    while (scan < input.Length && char.IsDigit(input[scan]))
                    {
                        scan++;
                    }

                    if (scan > digitsStart)
                    {
                        i = scan;
                    }
                    else
                    {
                        i = expStart; // Leave 'e' as Euler's constant for implicit multiply like `2e`.
                    }
                }

                string rawNum = input[start..i].Replace("_", string.Empty, StringComparison.Ordinal);
                if (!decimal.TryParse(
                    rawNum,
                    NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent | NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture,
                    out decimal num))
                {
                    throw new FormatException($"Invalid number '{rawNum}' at position {start + 1}.");
                }

                tokens.Add(new Token(TokenKind.Number, rawNum, num));
                continue;
            }

            if (char.IsLetter(ch) || ch == '_')
            {
                int start = i;
                while (i < input.Length && (char.IsLetterOrDigit(input[i]) || input[i] == '_'))
                {
                    i++;
                }

                tokens.Add(new Token(TokenKind.Identifier, input[start..i]));
                continue;
            }

            TokenKind? single = ch switch
            {
                '+' => TokenKind.Plus,
                '-' or '−' => TokenKind.Minus,
                '*' or '×' => TokenKind.Star,
                '/' or '÷' => TokenKind.Slash,
                '%' => TokenKind.Percent,
                '^' => TokenKind.Caret,
                '(' => TokenKind.LeftParen,
                ')' => TokenKind.RightParen,
                ',' => TokenKind.Comma,
                'π' => null,
                _ => null
            };

            if (ch == 'π')
            {
                tokens.Add(new Token(TokenKind.Identifier, "pi"));
                i++;
                continue;
            }

            if (single is null)
            {
                throw new FormatException($"Unexpected character '{ch}' at position {i + 1}.");
            }

            tokens.Add(new Token(single.Value, ch.ToString()));
            i++;
        }

        return tokens;
    }

    private static bool IsRadixDigit(char ch, int radix) =>
        radix == 16
            ? char.IsAsciiHexDigit(ch)
            : ch is '0' or '1';

    private sealed class RecursiveDescentParser
    {
        private readonly List<Token> _tokens;
        private readonly AngleUnit _angleUnit;
        private readonly decimal _lastAnswer;
        private int _pos;

        public RecursiveDescentParser(List<Token> tokens, AngleUnit angleUnit, decimal lastAnswer)
        {
            _tokens = tokens;
            _angleUnit = angleUnit;
            _lastAnswer = lastAnswer;
        }

        private bool IsAtEnd => _pos >= _tokens.Count;

        private Token Current => _tokens[_pos];

        public void EnsureAtEnd()
        {
            if (!IsAtEnd)
            {
                throw new FormatException($"Unexpected token '{Current.Text}'.");
            }
        }

        // Expression -> Term (('+' | '-') Term)*
        public decimal ParseExpression()
        {
            decimal left = ParseTerm();
            while (!IsAtEnd && Current.Kind is TokenKind.Plus or TokenKind.Minus)
            {
                TokenKind op = Current.Kind;
                _pos++;
                decimal right = ParseTerm();
                left = op == TokenKind.Plus ? left + right : left - right;
            }

            return left;
        }

        // Term -> Unary (('*' | '/' | '%' | implicit '*') Unary)*
        private decimal ParseTerm()
        {
            decimal left = ParseUnary();
            while (!IsAtEnd)
            {
                if (Current.Kind is TokenKind.Star or TokenKind.Slash or TokenKind.Percent)
                {
                    TokenKind op = Current.Kind;
                    _pos++;
                    decimal right = ParseUnary();
                    left = op switch
                    {
                        TokenKind.Star => left * right,
                        TokenKind.Slash => right == 0m ? throw new DivideByZeroException() : left / right,
                        TokenKind.Percent => right == 0m ? throw new DivideByZeroException() : left % right,
                        _ => left
                    };
                }
                else if (Current.Kind is TokenKind.LeftParen or TokenKind.Identifier)
                {
                    // Implicit multiplication: e.g., 2(3+4), 2pi, (1+2)(3+4)
                    decimal right = ParseUnary();
                    left *= right;
                }
                else
                {
                    break;
                }
            }

            return left;
        }

        // Unary -> ('+' | '-') Unary | Power
        private decimal ParseUnary()
        {
            if (!IsAtEnd && Current.Kind == TokenKind.Plus)
            {
                _pos++;
                return ParseUnary();
            }

            if (!IsAtEnd && Current.Kind == TokenKind.Minus)
            {
                _pos++;
                return -ParseUnary();
            }

            return ParsePower();
        }

        // Power -> Primary ('^' Unary)?   (right-associative; -2^2 == -(2^2) == -4; 2^-3 == 0.125)
        private decimal ParsePower()
        {
            decimal baseVal = ParsePrimary();
            if (!IsAtEnd && Current.Kind == TokenKind.Caret)
            {
                _pos++;
                decimal exponent = ParseUnary();
                return DecimalPow(baseVal, exponent);
            }

            return baseVal;
        }

        private decimal ParsePrimary()
        {
            if (IsAtEnd)
            {
                throw new FormatException("Unexpected end of expression.");
            }

            Token token = Current;
            if (token.Kind == TokenKind.Number)
            {
                _pos++;
                return token.NumericValue;
            }

            if (token.Kind == TokenKind.LeftParen)
            {
                _pos++;
                decimal inner = ParseExpression();
                if (IsAtEnd || Current.Kind != TokenKind.RightParen)
                {
                    throw new FormatException("Missing closing parenthesis ')'.");
                }
                _pos++;
                return inner;
            }

            if (token.Kind == TokenKind.Identifier)
            {
                string name = token.Text.ToLowerInvariant();
                _pos++;

                // Function call
                if (!IsAtEnd && Current.Kind == TokenKind.LeftParen)
                {
                    _pos++;
                    var args = new List<decimal>();
                    if (!IsAtEnd && Current.Kind != TokenKind.RightParen)
                    {
                        args.Add(ParseExpression());
                        while (!IsAtEnd && Current.Kind == TokenKind.Comma)
                        {
                            _pos++;
                            args.Add(ParseExpression());
                        }
                    }

                    if (IsAtEnd || Current.Kind != TokenKind.RightParen)
                    {
                        throw new FormatException($"Missing closing parenthesis ')' for function '{name}'.");
                    }
                    _pos++;

                    return EvaluateFunction(name, args);
                }

                // Constants
                return name switch
                {
                    "pi" => Pi,
                    "e" => E,
                    "tau" => Tau,
                    "ans" => _lastAnswer,
                    _ => throw new FormatException($"Unknown identifier '{token.Text}'.")
                };
            }

            throw new FormatException($"Unexpected token '{token.Text}'.");
        }

        private decimal EvaluateFunction(string name, List<decimal> args)
        {
            switch (name)
            {
                case "sqrt":
                    RequireArgCount(name, args, 1);
                    return DecimalSqrt(args[0]);

                case "abs":
                    RequireArgCount(name, args, 1);
                    return Math.Abs(args[0]);

                case "floor":
                    RequireArgCount(name, args, 1);
                    return Math.Floor(args[0]);

                case "ceil":
                case "ceiling":
                    RequireArgCount(name, args, 1);
                    return Math.Ceiling(args[0]);

                case "round":
                    if (args.Count == 1)
                    {
                        return Math.Round(args[0], 0, MidpointRounding.AwayFromZero);
                    }
                    if (args.Count == 2)
                    {
                        int digits = (int)Math.Clamp(Math.Truncate(args[1]), 0m, 28m);
                        return Math.Round(args[0], digits, MidpointRounding.AwayFromZero);
                    }
                    throw new ArgumentException("Function 'round' expects 1 or 2 arguments.");

                case "sin":
                    RequireArgCount(name, args, 1);
                    return EvalTrig(args[0], TrigKind.Sin);

                case "cos":
                    RequireArgCount(name, args, 1);
                    return EvalTrig(args[0], TrigKind.Cos);

                case "tan":
                    RequireArgCount(name, args, 1);
                    return EvalTrig(args[0], TrigKind.Tan);

                case "ln":
                    RequireArgCount(name, args, 1);
                    if (args[0] <= 0m)
                    {
                        throw new ArgumentException("Natural logarithm 'ln' requires a positive argument.");
                    }
                    return FromDoubleChecked(Math.Log((double)args[0]));

                case "log":
                    if (args.Count == 1)
                    {
                        if (args[0] <= 0m)
                        {
                            throw new ArgumentException("Logarithm 'log' requires a positive argument.");
                        }
                        return FromDoubleChecked(Math.Log10((double)args[0]));
                    }
                    if (args.Count == 2)
                    {
                        if (args[0] <= 0m || args[1] <= 0m || args[1] == 1m)
                        {
                            throw new ArgumentException("Logarithm 'log(x, base)' requires x > 0, base > 0, base != 1.");
                        }
                        return FromDoubleChecked(Math.Log((double)args[0], (double)args[1]));
                    }
                    throw new ArgumentException("Function 'log' expects 1 or 2 arguments.");

                case "log10":
                    RequireArgCount(name, args, 1);
                    if (args[0] <= 0m)
                    {
                        throw new ArgumentException("Function 'log10' requires a positive argument.");
                    }
                    return FromDoubleChecked(Math.Log10((double)args[0]));

                case "log2":
                    RequireArgCount(name, args, 1);
                    if (args[0] <= 0m)
                    {
                        throw new ArgumentException("Function 'log2' requires a positive argument.");
                    }
                    return FromDoubleChecked(Math.Log2((double)args[0]));

                case "min":
                    if (args.Count < 2)
                    {
                        throw new ArgumentException("Function 'min' requires at least 2 arguments.");
                    }
                    decimal minVal = args[0];
                    for (int i = 1; i < args.Count; i++)
                    {
                        if (args[i] < minVal) minVal = args[i];
                    }
                    return minVal;

                case "max":
                    if (args.Count < 2)
                    {
                        throw new ArgumentException("Function 'max' requires at least 2 arguments.");
                    }
                    decimal maxVal = args[0];
                    for (int i = 1; i < args.Count; i++)
                    {
                        if (args[i] > maxVal) maxVal = args[i];
                    }
                    return maxVal;

                case "pow":
                    RequireArgCount(name, args, 2);
                    return DecimalPow(args[0], args[1]);

                default:
                    throw new FormatException($"Unknown function '{name}'.");
            }
        }

        private enum TrigKind { Sin, Cos, Tan }

        private decimal EvalTrig(decimal value, TrigKind kind)
        {
            if (_angleUnit == AngleUnit.Degrees)
            {
                decimal reduced = value % 360m;
                if (reduced < 0m) reduced += 360m;

                if (kind == TrigKind.Sin)
                {
                    if (reduced is 0m or 180m) return 0m;
                    if (reduced == 90m) return 1m;
                    if (reduced == 270m) return -1m;
                    if (reduced is 30m or 150m) return 0.5m;
                    if (reduced is 210m or 330m) return -0.5m;
                }
                else if (kind == TrigKind.Cos)
                {
                    if (reduced is 90m or 270m) return 0m;
                    if (reduced == 0m) return 1m;
                    if (reduced == 180m) return -1m;
                    if (reduced is 60m or 300m) return 0.5m;
                    if (reduced is 120m or 240m) return -0.5m;
                }
                else if (kind == TrigKind.Tan)
                {
                    if (reduced is 90m or 270m)
                    {
                        throw new ArgumentException("Tangent is undefined at odd multiples of 90°.");
                    }
                    if (reduced is 0m or 180m) return 0m;
                    if (reduced is 45m or 225m) return 1m;
                    if (reduced is 135m or 315m) return -1m;
                }

                double radFromDeg = (double)reduced * Math.PI / 180.0;
                return FromDoubleChecked(kind switch
                {
                    TrigKind.Sin => Math.Sin(radFromDeg),
                    TrigKind.Cos => Math.Cos(radFromDeg),
                    _ => Math.Tan(radFromDeg)
                });
            }

            double rad = (double)value;
            double computed = kind switch
            {
                TrigKind.Sin => Math.Sin(rad),
                TrigKind.Cos => Math.Cos(rad),
                _ => Math.Tan(rad)
            };

            return FromDoubleChecked(computed);
        }

        private static decimal DecimalPow(decimal baseVal, decimal exponent)
        {
            if (exponent == 0m)
            {
                return 1m;
            }

            // Exact decimal integer exponentiation by squaring
            if (decimal.Truncate(exponent) == exponent && Math.Abs(exponent) <= 1024m)
            {
                int exp = (int)exponent;
                bool negExp = exp < 0;
                int absExp = Math.Abs(exp);

                if (negExp && baseVal == 0m)
                {
                    throw new DivideByZeroException();
                }

                decimal acc = 1m;
                decimal factor = baseVal;
                while (absExp > 0)
                {
                    if ((absExp & 1) == 1)
                    {
                        acc *= factor;
                    }

                    absExp >>= 1;
                    if (absExp > 0)
                    {
                        factor *= factor;
                    }
                }

                return negExp ? 1m / acc : acc;
            }

            if (baseVal < 0m)
            {
                throw new ArgumentException("Negative base raised to a non-integer exponent is not a real number.");
            }

            double result = Math.Pow((double)baseVal, (double)exponent);
            return FromDoubleChecked(result);
        }

        private static decimal FromDoubleChecked(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                throw new ArgumentException("Calculation produced a non-finite result.");
            }

            if (Math.Abs(value) > (double)decimal.MaxValue)
            {
                throw new OverflowException();
            }

            return NormalizeDecimal((decimal)value);
        }

        private static void RequireArgCount(string name, List<decimal> args, int expected)
        {
            if (args.Count != expected)
            {
                throw new ArgumentException($"Function '{name}' expects {expected} argument{(expected == 1 ? string.Empty : "s")}.");
            }
        }
    }
}
