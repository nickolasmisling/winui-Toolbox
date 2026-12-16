using System;
using System.Collections.Generic;

namespace Toolbox.Extension.HexCompression.Core;

public sealed class HexDumpRow
{
    public long Offset { get; init; }
    public string OffsetHex => Offset.ToString("X8");
    public byte[] Bytes { get; init; } = Array.Empty<byte>();
    public string HexBytes { get; init; } = string.Empty;
    public string AsciiText { get; init; } = string.Empty;
}

public sealed class HexDumpPage
{
    public long TotalFileSize { get; init; }
    public int PageIndex { get; init; }
    public int TotalPages { get; init; }
    public int PageSize { get; init; }
    public long StartOffset { get; init; }
    public byte[] PageBytes { get; init; } = Array.Empty<byte>();
    public IReadOnlyList<HexDumpRow> Rows { get; init; } = Array.Empty<HexDumpRow>();
}

public sealed class MagicSignatureMatch
{
    public string FormatName { get; init; } = "Unknown / Raw Binary";
    public string Category { get; init; } = "Binary";
    public string Extensions { get; init; } = string.Empty;
    public string MagicHex { get; init; } = string.Empty;
    public int MatchOffset { get; init; }
    public bool IsKnown => !string.Equals(FormatName, "Unknown / Raw Binary", StringComparison.Ordinal);
}

public sealed class DataInspectorValues
{
    public long Offset { get; init; }
    public bool IsBigEndian { get; init; }
    public int AvailableBytes { get; init; }
    public string Int8 { get; init; } = "—";
    public string UInt8 { get; init; } = "—";
    public string Int16 { get; init; } = "—";
    public string UInt16 { get; init; } = "—";
    public string Int32 { get; init; } = "—";
    public string UInt32 { get; init; } = "—";
    public string Int64 { get; init; } = "—";
    public string UInt64 { get; init; } = "—";
    public string Float32 { get; init; } = "—";
    public string Float64 { get; init; } = "—";
    public string Binary8 { get; init; } = "—";
    public string Utf8Char { get; init; } = "—";
}

public enum ByteSearchMode
{
    Hex = 0,
    Ascii = 1,
    AsciiIgnoreCase = 2
}

public sealed class ByteSearchResult
{
    public bool IsValidPattern { get; init; }
    public string? ErrorMessage { get; init; }
    public IReadOnlyList<long> Offsets { get; init; } = Array.Empty<long>();
    public bool Truncated { get; init; }
    public int PatternLength { get; init; }
}
