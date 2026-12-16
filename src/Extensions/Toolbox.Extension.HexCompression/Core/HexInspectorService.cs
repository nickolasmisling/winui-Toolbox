using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Toolbox.Extension.HexCompression.Core;

/// <summary>
/// Paged hex dumper, Little/Big-Endian Data Inspector, and streaming Hex/ASCII byte searcher.
/// Designed to inspect multi-gigabyte files using bounded 4 KB page reads without loading
/// the entire file into memory.
/// </summary>
public static class HexInspectorService
{
    public const int DefaultPageSize = 4096;
    public const int BytesPerRow = 16;

    public static HexDumpPage ReadPageFromFile(string filePath, int pageIndex, int pageSize = DefaultPageSize)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            throw new FileNotFoundException("Target file does not exist.", filePath);
        }

        pageSize = Math.Clamp(pageSize, 16, 65536);

        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        long totalSize = fs.Length;
        int totalPages = totalSize == 0 ? 1 : (int)Math.Min(int.MaxValue, (totalSize + pageSize - 1) / pageSize);
        int clampedPage = Math.Clamp(pageIndex, 0, totalPages - 1);
        long startOffset = (long)clampedPage * pageSize;

        int toRead = (int)Math.Min(pageSize, Math.Max(0L, totalSize - startOffset));
        byte[] buffer = toRead > 0 ? new byte[toRead] : Array.Empty<byte>();
        if (toRead > 0)
        {
            fs.Seek(startOffset, SeekOrigin.Begin);
            int totalRead = 0;
            while (totalRead < toRead)
            {
                int read = fs.Read(buffer, totalRead, toRead - totalRead);
                if (read == 0) break;
                totalRead += read;
            }
            if (totalRead < toRead)
            {
                Array.Resize(ref buffer, totalRead);
            }
        }

        return BuildPage(buffer, startOffset, totalSize, clampedPage, totalPages, pageSize);
    }

    public static HexDumpPage ReadPageFromBytes(byte[] data, int pageIndex, int pageSize = DefaultPageSize)
    {
        data ??= Array.Empty<byte>();
        pageSize = Math.Clamp(pageSize, 16, 65536);

        long totalSize = data.Length;
        int totalPages = totalSize == 0 ? 1 : (int)((totalSize + pageSize - 1) / pageSize);
        int clampedPage = Math.Clamp(pageIndex, 0, totalPages - 1);
        long startOffset = (long)clampedPage * pageSize;
        int toRead = (int)Math.Min(pageSize, Math.Max(0L, totalSize - startOffset));

        byte[] slice = toRead > 0 ? data.AsSpan((int)startOffset, toRead).ToArray() : Array.Empty<byte>();
        return BuildPage(slice, startOffset, totalSize, clampedPage, totalPages, pageSize);
    }

    private static HexDumpPage BuildPage(
        byte[] pageBytes,
        long startOffset,
        long totalSize,
        int pageIndex,
        int totalPages,
        int pageSize)
    {
        var rows = new List<HexDumpRow>((pageBytes.Length + BytesPerRow - 1) / BytesPerRow);
        var hexSb = new StringBuilder(BytesPerRow * 3 + 2);
        var asciiSb = new StringBuilder(BytesPerRow);

        for (int i = 0; i < pageBytes.Length; i += BytesPerRow)
        {
            int count = Math.Min(BytesPerRow, pageBytes.Length - i);
            hexSb.Clear();
            asciiSb.Clear();

            byte[] rowBytes = new byte[count];
            for (int j = 0; j < BytesPerRow; j++)
            {
                if (j == 8)
                {
                    hexSb.Append(' ');
                }

                if (j < count)
                {
                    byte b = pageBytes[i + j];
                    rowBytes[j] = b;
                    hexSb.Append(b.ToString("X2", CultureInfo.InvariantCulture));
                    if (j < BytesPerRow - 1) hexSb.Append(' ');
                    asciiSb.Append(b >= 0x20 && b <= 0x7E ? (char)b : '.');
                }
                else
                {
                    hexSb.Append("  ");
                    if (j < BytesPerRow - 1) hexSb.Append(' ');
                }
            }

            rows.Add(new HexDumpRow
            {
                Offset = startOffset + i,
                Bytes = rowBytes,
                HexBytes = hexSb.ToString(),
                AsciiText = asciiSb.ToString()
            });
        }

        return new HexDumpPage
        {
            TotalFileSize = totalSize,
            PageIndex = pageIndex,
            TotalPages = totalPages,
            PageSize = pageSize,
            StartOffset = startOffset,
            PageBytes = pageBytes,
            Rows = rows
        };
    }

    public static DataInspectorValues InspectFileOffset(string filePath, long offset, bool bigEndian)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath) || offset < 0)
        {
            return new DataInspectorValues { Offset = offset, IsBigEndian = bigEndian };
        }

        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        if (offset >= fs.Length)
        {
            return new DataInspectorValues { Offset = offset, IsBigEndian = bigEndian };
        }

        fs.Seek(offset, SeekOrigin.Begin);
        byte[] buf = new byte[8];
        int read = fs.Read(buf, 0, 8);
        return InspectBytes(buf.AsSpan(0, read), offset, bigEndian);
    }

    public static DataInspectorValues InspectMemoryOffset(ReadOnlySpan<byte> data, long offset, bool bigEndian)
    {
        if (offset < 0 || offset >= data.Length)
        {
            return new DataInspectorValues { Offset = offset, IsBigEndian = bigEndian };
        }

        int len = Math.Min(8, data.Length - (int)offset);
        return InspectBytes(data.Slice((int)offset, len), offset, bigEndian);
    }

    public static DataInspectorValues InspectBytes(ReadOnlySpan<byte> bytes, long offset, bool bigEndian)
    {
        if (bytes.IsEmpty)
        {
            return new DataInspectorValues { Offset = offset, IsBigEndian = bigEndian, AvailableBytes = 0 };
        }

        byte b0 = bytes[0];
        sbyte sb0 = unchecked((sbyte)b0);
        string bin8 = Convert.ToString(b0, 2).PadLeft(8, '0');
        string utf8 = DecodeUtf8CharPreview(bytes);

        string i16 = "—", u16 = "—";
        if (bytes.Length >= 2)
        {
            short v16 = bigEndian ? BinaryPrimitives.ReadInt16BigEndian(bytes) : BinaryPrimitives.ReadInt16LittleEndian(bytes);
            ushort uv16 = bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(bytes) : BinaryPrimitives.ReadUInt16LittleEndian(bytes);
            i16 = v16.ToString(CultureInfo.InvariantCulture);
            u16 = uv16.ToString(CultureInfo.InvariantCulture);
        }

        string i32 = "—", u32 = "—", f32 = "—";
        if (bytes.Length >= 4)
        {
            int v32 = bigEndian ? BinaryPrimitives.ReadInt32BigEndian(bytes) : BinaryPrimitives.ReadInt32LittleEndian(bytes);
            uint uv32 = bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(bytes) : BinaryPrimitives.ReadUInt32LittleEndian(bytes);
            float vf32 = bigEndian ? BinaryPrimitives.ReadSingleBigEndian(bytes) : BinaryPrimitives.ReadSingleLittleEndian(bytes);
            i32 = v32.ToString(CultureInfo.InvariantCulture);
            u32 = uv32.ToString(CultureInfo.InvariantCulture);
            f32 = float.IsNaN(vf32) || float.IsInfinity(vf32)
                ? vf32.ToString(CultureInfo.InvariantCulture)
                : vf32.ToString("G7", CultureInfo.InvariantCulture);
        }

        string i64 = "—", u64 = "—", f64 = "—";
        if (bytes.Length >= 8)
        {
            long v64 = bigEndian ? BinaryPrimitives.ReadInt64BigEndian(bytes) : BinaryPrimitives.ReadInt64LittleEndian(bytes);
            ulong uv64 = bigEndian ? BinaryPrimitives.ReadUInt64BigEndian(bytes) : BinaryPrimitives.ReadUInt64LittleEndian(bytes);
            double vf64 = bigEndian ? BinaryPrimitives.ReadDoubleBigEndian(bytes) : BinaryPrimitives.ReadDoubleLittleEndian(bytes);
            i64 = v64.ToString(CultureInfo.InvariantCulture);
            u64 = uv64.ToString(CultureInfo.InvariantCulture);
            f64 = double.IsNaN(vf64) || double.IsInfinity(vf64)
                ? vf64.ToString(CultureInfo.InvariantCulture)
                : vf64.ToString("G12", CultureInfo.InvariantCulture);
        }

        return new DataInspectorValues
        {
            Offset = offset,
            IsBigEndian = bigEndian,
            AvailableBytes = bytes.Length,
            Int8 = sb0.ToString(CultureInfo.InvariantCulture),
            UInt8 = b0.ToString(CultureInfo.InvariantCulture),
            Int16 = i16,
            UInt16 = u16,
            Int32 = i32,
            UInt32 = u32,
            Int64 = i64,
            UInt64 = u64,
            Float32 = f32,
            Float64 = f64,
            Binary8 = bin8,
            Utf8Char = utf8
        };
    }

    private static string DecodeUtf8CharPreview(ReadOnlySpan<byte> bytes)
    {
        if (bytes[0] < 0x80)
        {
            char c = (char)bytes[0];
            return c switch
            {
                '\0' => "\\0 (NUL)",
                '\r' => "\\r (CR)",
                '\n' => "\\n (LF)",
                '\t' => "\\t (TAB)",
                < ' ' or (char)0x7F => $"0x{bytes[0]:X2} (ctrl)",
                _ => $"'{c}' (U+{bytes[0]:X4})"
            };
        }

        if (Rune.DecodeFromUtf8(bytes, out Rune rune, out int consumed) == System.Buffers.OperationStatus.Done && consumed > 0)
        {
            return $"'{rune}' (U+{rune.Value:X4})";
        }

        return $"0x{bytes[0]:X2} (invalid UTF-8)";
    }

    public static bool TryParseHexPattern(string input, out byte?[] pattern, out string? error)
    {
        pattern = Array.Empty<byte?>();
        error = null;

        if (string.IsNullOrWhiteSpace(input))
        {
            error = "Enter a hex pattern (e.g. 4D 5A 90 or 89504E47).";
            return false;
        }

        string cleaned = input.Trim()
            .Replace("0x", " ", StringComparison.OrdinalIgnoreCase)
            .Replace(",", " ", StringComparison.Ordinal)
            .Replace("-", " ", StringComparison.Ordinal);

        string[] tokens = cleaned.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var list = new List<byte?>();

        foreach (string token in tokens)
        {
            if (token == "??" || token == "?")
            {
                list.Add(null);
                continue;
            }

            if (token.Length <= 2)
            {
                if (!byte.TryParse(token, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
                {
                    error = $"Invalid hex byte '{token}'.";
                    return false;
                }
                list.Add(b);
            }
            else
            {
                if (token.Length % 2 != 0)
                {
                    error = $"Hex string '{token}' must have an even number of digits.";
                    return false;
                }

                for (int i = 0; i < token.Length; i += 2)
                {
                    string pair = token.Substring(i, 2);
                    if (pair == "??")
                    {
                        list.Add(null);
                    }
                    else if (byte.TryParse(pair, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
                    {
                        list.Add(b);
                    }
                    else
                    {
                        error = $"Invalid hex byte '{pair}'.";
                        return false;
                    }
                }
            }
        }

        if (list.Count == 0)
        {
            error = "Pattern cannot be empty.";
            return false;
        }

        pattern = list.ToArray();
        return true;
    }

    public static ByteSearchResult SearchBytes(
        ReadOnlySpan<byte> data,
        string query,
        ByteSearchMode mode,
        int maxResults = 500)
    {
        if (!TryBuildSearchPattern(query, mode, out byte?[] pattern, out string? error))
        {
            return new ByteSearchResult { IsValidPattern = false, ErrorMessage = error };
        }

        var offsets = new List<long>();
        bool truncated = false;
        int patLen = pattern.Length;
        bool ignoreCase = mode == ByteSearchMode.AsciiIgnoreCase;

        for (int i = 0; i <= data.Length - patLen; i++)
        {
            if (MatchAt(data, i, pattern, ignoreCase))
            {
                offsets.Add(i);
                if (offsets.Count >= maxResults)
                {
                    truncated = true;
                    break;
                }
            }
        }

        return new ByteSearchResult
        {
            IsValidPattern = true,
            Offsets = offsets,
            Truncated = truncated,
            PatternLength = patLen
        };
    }

    public static ByteSearchResult SearchFile(
        string filePath,
        string query,
        ByteSearchMode mode,
        int maxResults = 500)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return new ByteSearchResult { IsValidPattern = false, ErrorMessage = "File not found." };
        }

        if (!TryBuildSearchPattern(query, mode, out byte?[] pattern, out string? error))
        {
            return new ByteSearchResult { IsValidPattern = false, ErrorMessage = error };
        }

        var offsets = new List<long>();
        bool truncated = false;
        int patLen = pattern.Length;
        bool ignoreCase = mode == ByteSearchMode.AsciiIgnoreCase;

        const int chunkSize = 65536;
        int overlap = Math.Max(0, patLen - 1);
        byte[] buffer = new byte[chunkSize + overlap];

        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        long fileOffset = 0;
        int carry = 0;

        while (true)
        {
            int read = fs.Read(buffer, carry, chunkSize);
            int validLen = carry + read;
            if (validLen < patLen)
            {
                break;
            }

            int limit = validLen - patLen;
            ReadOnlySpan<byte> span = buffer.AsSpan(0, validLen);
            for (int i = 0; i <= limit; i++)
            {
                if (MatchAt(span, i, pattern, ignoreCase))
                {
                    offsets.Add(fileOffset + i);
                    if (offsets.Count >= maxResults)
                    {
                        truncated = true;
                        return new ByteSearchResult
                        {
                            IsValidPattern = true,
                            Offsets = offsets,
                            Truncated = true,
                            PatternLength = patLen
                        };
                    }
                }
            }

            if (read == 0)
            {
                break;
            }

            if (overlap > 0)
            {
                Buffer.BlockCopy(buffer, validLen - overlap, buffer, 0, overlap);
                fileOffset += validLen - overlap;
                carry = overlap;
            }
            else
            {
                fileOffset += validLen;
                carry = 0;
            }
        }

        return new ByteSearchResult
        {
            IsValidPattern = true,
            Offsets = offsets,
            Truncated = truncated,
            PatternLength = patLen
        };
    }

    private static bool TryBuildSearchPattern(
        string query,
        ByteSearchMode mode,
        out byte?[] pattern,
        out string? error)
    {
        if (mode == ByteSearchMode.Hex)
        {
            return TryParseHexPattern(query, out pattern, out error);
        }

        if (string.IsNullOrEmpty(query))
        {
            pattern = Array.Empty<byte?>();
            error = "Enter an ASCII string to search.";
            return false;
        }

        byte[] ascii = Encoding.UTF8.GetBytes(query);
        pattern = new byte?[ascii.Length];
        for (int i = 0; i < ascii.Length; i++)
        {
            pattern[i] = ascii[i];
        }
        error = null;
        return true;
    }

    private static bool MatchAt(ReadOnlySpan<byte> data, int index, byte?[] pattern, bool ignoreCase)
    {
        for (int j = 0; j < pattern.Length; j++)
        {
            byte? expected = pattern[j];
            if (!expected.HasValue) continue;

            byte actual = data[index + j];
            if (ignoreCase)
            {
                byte a = actual is >= (byte)'A' and <= (byte)'Z' ? (byte)(actual + 32) : actual;
                byte b = expected.Value is >= (byte)'A' and <= (byte)'Z' ? (byte)(expected.Value + 32) : expected.Value;
                if (a != b) return false;
            }
            else if (actual != expected.Value)
            {
                return false;
            }
        }

        return true;
    }

    public static string FormatHexDumpText(HexDumpPage page)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Offset    00 01 02 03 04 05 06 07  08 09 0A 0B 0C 0D 0E 0F  ASCII");
        sb.AppendLine("--------  -----------------------  -----------------------  ----------------");
        foreach (HexDumpRow row in page.Rows)
        {
            sb.Append(row.OffsetHex);
            sb.Append("  ");
            sb.Append(row.HexBytes);
            sb.Append("  ");
            sb.AppendLine(row.AsciiText);
        }
        return sb.ToString();
    }

    public static string FormatByteSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024.0):F2} MB";
        return $"{bytes / (1024.0 * 1024.0 * 1024.0):F2} GB";
    }
}
