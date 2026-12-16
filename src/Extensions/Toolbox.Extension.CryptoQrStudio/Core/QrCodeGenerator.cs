using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace Toolbox.Extension.CryptoQrStudio.Core;

public enum QrEccLevel
{
    L = 0, // ~7%
    M = 1, // ~15%
    Q = 2, // ~25%
    H = 3  // ~30%
}

public sealed class QrMatrix
{
    public QrMatrix(int version, QrEccLevel eccLevel, bool[,] modules)
    {
        Version = version;
        EccLevel = eccLevel;
        Modules = modules;
        Size = modules.GetLength(0);
    }

    public int Version { get; }
    public int Size { get; }
    public QrEccLevel EccLevel { get; }
    public bool[,] Modules { get; }
}

/// <summary>
/// Pure-C# ISO/IEC 18004 QR Code encoder (Byte mode, Versions 1-10, ECC L/M/Q/H),
/// SVG 1.1 exporter, pure-C# PNG (ZLibStream + CRC32) exporter, and payload builders.
/// </summary>
public static class QrCodeGenerator
{
    private readonly record struct EccBlockSpec(
        int TotalDataCodewords,
        int EccPerBlock,
        int Group1Blocks,
        int Group1DataCodewords,
        int Group2Blocks,
        int Group2DataCodewords);

    // ISO/IEC 18004 Table 9 for Versions 1..10, indexed by [version - 1, eccIndex (L=0,M=1,Q=2,H=3)]
    private static readonly EccBlockSpec[,] BlockSpecs =
    {
        // V1 (21x21, 26 total codewords)
        {
            new(19, 7, 1, 19, 0, 0),
            new(16, 10, 1, 16, 0, 0),
            new(13, 13, 1, 13, 0, 0),
            new(9, 17, 1, 9, 0, 0)
        },
        // V2 (25x25, 44 total)
        {
            new(34, 10, 1, 34, 0, 0),
            new(28, 16, 1, 28, 0, 0),
            new(22, 22, 1, 22, 0, 0),
            new(16, 28, 1, 16, 0, 0)
        },
        // V3 (29x29, 70 total)
        {
            new(55, 15, 1, 55, 0, 0),
            new(44, 26, 1, 44, 0, 0),
            new(34, 18, 2, 17, 0, 0),
            new(26, 22, 2, 13, 0, 0)
        },
        // V4 (33x33, 100 total)
        {
            new(80, 20, 1, 80, 0, 0),
            new(64, 18, 2, 32, 0, 0),
            new(48, 26, 2, 24, 0, 0),
            new(36, 16, 4, 9, 0, 0)
        },
        // V5 (37x37, 134 total)
        {
            new(108, 26, 1, 108, 0, 0),
            new(86, 24, 2, 43, 0, 0),
            new(62, 18, 2, 15, 2, 16),
            new(46, 22, 2, 11, 2, 12)
        },
        // V6 (41x41, 172 total)
        {
            new(136, 18, 2, 68, 0, 0),
            new(108, 16, 4, 27, 0, 0),
            new(76, 24, 4, 19, 0, 0),
            new(60, 28, 4, 15, 0, 0)
        },
        // V7 (45x45, 196 total)
        {
            new(156, 20, 2, 78, 0, 0),
            new(124, 18, 4, 31, 0, 0),
            new(88, 18, 2, 14, 4, 15),
            new(66, 26, 4, 13, 1, 14)
        },
        // V8 (49x49, 242 total)
        {
            new(194, 24, 2, 97, 0, 0),
            new(154, 22, 2, 38, 2, 39),
            new(110, 22, 4, 18, 2, 19),
            new(86, 26, 4, 14, 2, 15)
        },
        // V9 (53x53, 292 total)
        {
            new(232, 30, 2, 116, 0, 0),
            new(182, 22, 3, 36, 2, 37),
            new(132, 20, 4, 16, 4, 17),
            new(100, 24, 4, 12, 4, 13)
        },
        // V10 (57x57, 346 total)
        {
            new(274, 18, 2, 68, 2, 69),
            new(216, 26, 4, 43, 1, 44),
            new(154, 24, 6, 19, 2, 20),
            new(122, 28, 6, 15, 2, 16)
        }
    };

    private static readonly int[][] AlignmentPositions =
    {
        [],
        [6, 18],
        [6, 22],
        [6, 26],
        [6, 30],
        [6, 34],
        [6, 22, 38],
        [6, 24, 42],
        [6, 26, 46],
        [6, 28, 50]
    };

    private static readonly byte[] GfExp = new byte[512];
    private static readonly byte[] GfLog = new byte[256];

    static QrCodeGenerator()
    {
        int x = 1;
        for (int i = 0; i < 255; i++)
        {
            GfExp[i] = (byte)x;
            GfLog[x] = (byte)i;
            x <<= 1;
            if ((x & 0x100) != 0)
            {
                x ^= 0x11D;
            }
        }
        for (int i = 255; i < 512; i++)
        {
            GfExp[i] = GfExp[i - 255];
        }
    }

    public static string BuildUrlOrTextPayload(string text) => text ?? string.Empty;

    public static string BuildWifiPayload(string ssid, string password, string encryption = "WPA", bool hidden = false)
    {
        string enc = string.IsNullOrWhiteSpace(encryption) ? "WPA" : encryption.Trim().ToUpperInvariant();
        if (enc is not ("WPA" or "WEP" or "NOPASS"))
        {
            enc = "WPA";
        }

        var sb = new StringBuilder();
        sb.Append("WIFI:T:").Append(enc == "NOPASS" ? "nopass" : enc).Append(';');
        sb.Append("S:").Append(EscapeWifiField(ssid)).Append(';');
        if (enc != "NOPASS" && !string.IsNullOrEmpty(password))
        {
            sb.Append("P:").Append(EscapeWifiField(password)).Append(';');
        }
        if (hidden)
        {
            sb.Append("H:true;");
        }
        sb.Append(';');
        return sb.ToString();
    }

    private static string EscapeWifiField(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        return value
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace(";", "\\;", StringComparison.Ordinal)
            .Replace(",", "\\,", StringComparison.Ordinal)
            .Replace(":", "\\:", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal);
    }

    public static string BuildVCardPayload(
        string fullName,
        string? organization = null,
        string? phone = null,
        string? email = null,
        string? url = null,
        string? title = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine("BEGIN:VCARD");
        sb.AppendLine("VERSION:3.0");
        sb.Append("FN:").AppendLine(fullName?.Trim() ?? string.Empty);
        if (!string.IsNullOrWhiteSpace(organization)) sb.Append("ORG:").AppendLine(organization.Trim());
        if (!string.IsNullOrWhiteSpace(title)) sb.Append("TITLE:").AppendLine(title.Trim());
        if (!string.IsNullOrWhiteSpace(phone)) sb.Append("TEL;TYPE=CELL:").AppendLine(phone.Trim());
        if (!string.IsNullOrWhiteSpace(email)) sb.Append("EMAIL:").AppendLine(email.Trim());
        if (!string.IsNullOrWhiteSpace(url)) sb.Append("URL:").AppendLine(url.Trim());
        sb.Append("END:VCARD");
        return sb.ToString();
    }

    public static QrMatrix Encode(string text, QrEccLevel eccLevel = QrEccLevel.M)
    {
        byte[] payload = Encoding.UTF8.GetBytes(text ?? string.Empty);
        int eccIdx = (int)eccLevel;

        int version = -1;
        for (int v = 1; v <= 10; v++)
        {
            int countBits = v <= 9 ? 8 : 16;
            int totalDataBits = BlockSpecs[v - 1, eccIdx].TotalDataCodewords * 8;
            int requiredBits = 4 + countBits + payload.Length * 8;
            if (requiredBits <= totalDataBits)
            {
                version = v;
                break;
            }
        }

        if (version < 0)
        {
            int maxBytes = (BlockSpecs[9, eccIdx].TotalDataCodewords * 8 - 20) / 8;
            throw new ArgumentException($"Payload ({payload.Length} bytes) exceeds QR Version 10 ({eccLevel}) capacity ({maxBytes} bytes).");
        }

        EccBlockSpec spec = BlockSpecs[version - 1, eccIdx];
        byte[] dataCodewords = EncodeDataCodewords(payload, version, spec.TotalDataCodewords);
        byte[] finalCodewords = InterleaveWithEcc(dataCodewords, spec, version);

        int size = 17 + version * 4;
        bool[,] isFunction = new bool[size, size];
        bool[,] baseModules = new bool[size, size];

        DrawFunctionPatterns(version, size, baseModules, isFunction);
        PlaceDataBits(size, baseModules, isFunction, finalCodewords);

        int bestMask = 0;
        int bestPenalty = int.MaxValue;
        bool[,] bestModules = baseModules;

        for (int mask = 0; mask < 8; mask++)
        {
            bool[,] candidate = (bool[,])baseModules.Clone();
            ApplyMask(size, candidate, isFunction, mask);
            DrawFormatInfo(size, candidate, eccLevel, mask);
            int penalty = EvaluatePenalty(size, candidate);
            if (penalty < bestPenalty)
            {
                bestPenalty = penalty;
                bestMask = mask;
                bestModules = candidate;
            }
        }

        _ = bestMask;
        return new QrMatrix(version, eccLevel, bestModules);
    }

    private static byte[] EncodeDataCodewords(byte[] payload, int version, int totalDataCodewords)
    {
        var bits = new List<int>(totalDataCodewords * 8);
        AppendBits(bits, 0b0100, 4); // Byte mode
        AppendBits(bits, payload.Length, version <= 9 ? 8 : 16);
        foreach (byte b in payload)
        {
            AppendBits(bits, b, 8);
        }

        int capacityBits = totalDataCodewords * 8;
        int terminatorLen = Math.Min(4, capacityBits - bits.Count);
        AppendBits(bits, 0, terminatorLen);

        while (bits.Count % 8 != 0)
        {
            bits.Add(0);
        }

        byte[] result = new byte[totalDataCodewords];
        int byteCount = bits.Count / 8;
        for (int i = 0; i < byteCount; i++)
        {
            int val = 0;
            for (int b = 0; b < 8; b++)
            {
                val = (val << 1) | bits[i * 8 + b];
            }
            result[i] = (byte)val;
        }

        bool toggle = true;
        for (int i = byteCount; i < totalDataCodewords; i++)
        {
            result[i] = toggle ? (byte)0xEC : (byte)0x11;
            toggle = !toggle;
        }

        return result;
    }

    private static void AppendBits(List<int> bits, int value, int count)
    {
        for (int i = count - 1; i >= 0; i--)
        {
            bits.Add((value >> i) & 1);
        }
    }

    private static byte[] InterleaveWithEcc(byte[] dataCodewords, EccBlockSpec spec, int version)
    {
        int totalBlocks = spec.Group1Blocks + spec.Group2Blocks;
        byte[][] dataBlocks = new byte[totalBlocks][];
        byte[][] eccBlocks = new byte[totalBlocks][];
        byte[] gen = ComputeRsGenerator(spec.EccPerBlock);

        int offset = 0;
        for (int i = 0; i < totalBlocks; i++)
        {
            int len = i < spec.Group1Blocks ? spec.Group1DataCodewords : spec.Group2DataCodewords;
            byte[] block = new byte[len];
            Array.Copy(dataCodewords, offset, block, 0, len);
            offset += len;
            dataBlocks[i] = block;
            eccBlocks[i] = ComputeRsRemainder(block, gen, spec.EccPerBlock);
        }

        int maxDataLen = Math.Max(spec.Group1DataCodewords, spec.Group2DataCodewords);
        var output = new List<byte>(spec.TotalDataCodewords + totalBlocks * spec.EccPerBlock);

        for (int col = 0; col < maxDataLen; col++)
        {
            for (int b = 0; b < totalBlocks; b++)
            {
                if (col < dataBlocks[b].Length)
                {
                    output.Add(dataBlocks[b][col]);
                }
            }
        }

        for (int col = 0; col < spec.EccPerBlock; col++)
        {
            for (int b = 0; b < totalBlocks; b++)
            {
                output.Add(eccBlocks[b][col]);
            }
        }

        _ = version;
        return output.ToArray();
    }

    private static byte[] ComputeRsGenerator(int degree)
    {
        byte[] gen = new byte[degree];
        gen[degree - 1] = 1;
        int root = 1;
        for (int i = 0; i < degree; i++)
        {
            for (int j = 0; j < degree; j++)
            {
                gen[j] = GfMul(gen[j], (byte)root);
                if (j + 1 < degree)
                {
                    gen[j] ^= gen[j + 1];
                }
            }
            root = GfMul((byte)root, 2);
        }
        return gen;
    }

    private static byte[] ComputeRsRemainder(byte[] data, byte[] gen, int eccLen)
    {
        byte[] rem = new byte[eccLen];
        foreach (byte b in data)
        {
            byte factor = (byte)(b ^ rem[0]);
            Array.Copy(rem, 1, rem, 0, eccLen - 1);
            rem[eccLen - 1] = 0;
            for (int i = 0; i < eccLen; i++)
            {
                rem[i] ^= GfMul(gen[i], factor);
            }
        }
        return rem;
    }

    private static byte GfMul(byte a, byte b)
    {
        if (a == 0 || b == 0) return 0;
        return GfExp[GfLog[a] + GfLog[b]];
    }

    private static void DrawFunctionPatterns(int version, int size, bool[,] modules, bool[,] isFunction)
    {
        // Timing patterns
        for (int i = 0; i < size; i++)
        {
            bool dark = (i & 1) == 0;
            SetFunc(modules, isFunction, 6, i, dark);
            SetFunc(modules, isFunction, i, 6, dark);
        }

        // Finder patterns + separators
        DrawFinderPattern(modules, isFunction, size, 3, 3);
        DrawFinderPattern(modules, isFunction, size, 3, size - 4);
        DrawFinderPattern(modules, isFunction, size, size - 4, 3);

        // Alignment patterns
        int[] alignPos = AlignmentPositions[version - 1];
        for (int i = 0; i < alignPos.Length; i++)
        {
            for (int j = 0; j < alignPos.Length; j++)
            {
                if ((i == 0 && j == 0) ||
                    (i == 0 && j == alignPos.Length - 1) ||
                    (i == alignPos.Length - 1 && j == 0))
                {
                    continue;
                }
                DrawAlignmentPattern(modules, isFunction, alignPos[i], alignPos[j]);
            }
        }

        // Dark module
        SetFunc(modules, isFunction, 4 * version + 9, 8, true);

        // Reserve format info
        for (int i = 0; i <= 8; i++)
        {
            if (i != 6)
            {
                isFunction[8, i] = true;
                isFunction[i, 8] = true;
            }
        }
        for (int i = 0; i < 8; i++)
        {
            isFunction[8, size - 1 - i] = true;
            if (i < 7)
            {
                isFunction[size - 1 - i, 8] = true;
            }
        }

        // Version info (versions 7..10)
        if (version >= 7)
        {
            int rem = version;
            for (int i = 0; i < 12; i++)
            {
                rem = (rem << 1) ^ ((rem >> 11) * 0x1F25);
            }
            int bits = (version << 12) | rem;
            for (int i = 0; i < 18; i++)
            {
                bool bit = ((bits >> i) & 1) != 0;
                int a = size - 11 + (i % 3);
                int b = i / 3;
                SetFunc(modules, isFunction, a, b, bit);
                SetFunc(modules, isFunction, b, a, bit);
            }
        }
    }

    private static void DrawFinderPattern(bool[,] modules, bool[,] isFunction, int size, int cr, int cc)
    {
        for (int dr = -4; dr <= 4; dr++)
        {
            for (int dc = -4; dc <= 4; dc++)
            {
                int r = cr + dr;
                int c = cc + dc;
                if (r < 0 || r >= size || c < 0 || c >= size) continue;
                int dist = Math.Max(Math.Abs(dr), Math.Abs(dc));
                bool dark = dist != 2 && dist != 4;
                SetFunc(modules, isFunction, r, c, dark);
            }
        }
    }

    private static void DrawAlignmentPattern(bool[,] modules, bool[,] isFunction, int cr, int cc)
    {
        for (int dr = -2; dr <= 2; dr++)
        {
            for (int dc = -2; dc <= 2; dc++)
            {
                int dist = Math.Max(Math.Abs(dr), Math.Abs(dc));
                SetFunc(modules, isFunction, cr + dr, cc + dc, dist != 1);
            }
        }
    }

    private static void SetFunc(bool[,] modules, bool[,] isFunction, int r, int c, bool dark)
    {
        modules[r, c] = dark;
        isFunction[r, c] = true;
    }

    private static void PlaceDataBits(int size, bool[,] modules, bool[,] isFunction, byte[] data)
    {
        int bitIndex = 0;
        int totalBits = data.Length * 8;
        bool upward = true;

        for (int right = size - 1; right >= 1; right -= 2)
        {
            if (right == 6) right = 5;
            for (int vert = 0; vert < size; vert++)
            {
                int r = upward ? size - 1 - vert : vert;
                for (int dx = 0; dx < 2; dx++)
                {
                    int c = right - dx;
                    if (!isFunction[r, c])
                    {
                        bool bit = bitIndex < totalBits && ((data[bitIndex >> 3] >> (7 - (bitIndex & 7))) & 1) != 0;
                        modules[r, c] = bit;
                        bitIndex++;
                    }
                }
            }
            upward = !upward;
        }
    }

    private static void ApplyMask(int size, bool[,] modules, bool[,] isFunction, int mask)
    {
        for (int r = 0; r < size; r++)
        {
            for (int c = 0; c < size; c++)
            {
                if (isFunction[r, c]) continue;
                bool invert = mask switch
                {
                    0 => ((r + c) & 1) == 0,
                    1 => (r & 1) == 0,
                    2 => c % 3 == 0,
                    3 => (r + c) % 3 == 0,
                    4 => ((r / 2 + c / 3) & 1) == 0,
                    5 => (r * c) % 2 + (r * c) % 3 == 0,
                    6 => (((r * c) % 2 + (r * c) % 3) & 1) == 0,
                    7 => (((r + c) % 2 + (r * c) % 3) & 1) == 0,
                    _ => false
                };
                if (invert)
                {
                    modules[r, c] = !modules[r, c];
                }
            }
        }
    }

    private static void DrawFormatInfo(int size, bool[,] modules, QrEccLevel ecc, int mask)
    {
        int eccBits = ecc switch
        {
            QrEccLevel.L => 1,
            QrEccLevel.M => 0,
            QrEccLevel.Q => 3,
            QrEccLevel.H => 2,
            _ => 0
        };

        int data = (eccBits << 3) | mask;
        int rem = data;
        for (int i = 0; i < 10; i++)
        {
            rem = (rem << 1) ^ ((rem >> 9) * 0x537);
        }
        int bits = ((data << 10) | rem) ^ 0x5412;

        for (int i = 0; i <= 5; i++) modules[8, i] = ((bits >> i) & 1) != 0;
        modules[8, 7] = ((bits >> 6) & 1) != 0;
        modules[8, 8] = ((bits >> 7) & 1) != 0;
        modules[7, 8] = ((bits >> 8) & 1) != 0;
        for (int i = 9; i < 15; i++) modules[14 - i, 8] = ((bits >> i) & 1) != 0;

        for (int i = 0; i < 8; i++) modules[8, size - 1 - i] = ((bits >> i) & 1) != 0;
        for (int i = 8; i < 15; i++) modules[size - 15 + i, 8] = ((bits >> i) & 1) != 0;
    }

    private static int EvaluatePenalty(int size, bool[,] m)
    {
        int penalty = 0;

        // N1: runs of 5+ same color
        for (int r = 0; r < size; r++)
        {
            int runRow = 1, runCol = 1;
            for (int c = 1; c < size; c++)
            {
                if (m[r, c] == m[r, c - 1]) runRow++;
                else { if (runRow >= 5) penalty += 3 + (runRow - 5); runRow = 1; }

                if (m[c, r] == m[c - 1, r]) runCol++;
                else { if (runCol >= 5) penalty += 3 + (runCol - 5); runCol = 1; }
            }
            if (runRow >= 5) penalty += 3 + (runRow - 5);
            if (runCol >= 5) penalty += 3 + (runCol - 5);
        }

        // N2: 2x2 blocks
        for (int r = 0; r < size - 1; r++)
        {
            for (int c = 0; c < size - 1; c++)
            {
                bool v = m[r, c];
                if (m[r, c + 1] == v && m[r + 1, c] == v && m[r + 1, c + 1] == v)
                {
                    penalty += 3;
                }
            }
        }

        // N3: finder-like 1:1:3:1:1 patterns
        for (int r = 0; r < size; r++)
        {
            for (int c = 0; c <= size - 11; c++)
            {
                if (IsFinderLikeRow(m, r, c) || IsFinderLikeRowAlt(m, r, c)) penalty += 40;
                if (IsFinderLikeCol(m, c, r) || IsFinderLikeColAlt(m, c, r)) penalty += 40;
            }
        }

        // N4: dark ratio
        int darkCount = 0;
        for (int r = 0; r < size; r++)
            for (int c = 0; c < size; c++)
                if (m[r, c]) darkCount++;
        int percent = darkCount * 100 / (size * size);
        int prev5 = percent / 5 * 5;
        int next5 = prev5 + 5;
        penalty += Math.Min(Math.Abs(prev5 - 50) / 5, Math.Abs(next5 - 50) / 5) * 10;

        return penalty;
    }

    private static bool IsFinderLikeRow(bool[,] m, int r, int c) =>
        m[r, c] && !m[r, c + 1] && m[r, c + 2] && m[r, c + 3] && m[r, c + 4] && !m[r, c + 5] && m[r, c + 6] &&
        !m[r, c + 7] && !m[r, c + 8] && !m[r, c + 9] && !m[r, c + 10];

    private static bool IsFinderLikeRowAlt(bool[,] m, int r, int c) =>
        !m[r, c] && !m[r, c + 1] && !m[r, c + 2] && !m[r, c + 3] &&
        m[r, c + 4] && !m[r, c + 5] && m[r, c + 6] && m[r, c + 7] && m[r, c + 8] && !m[r, c + 9] && m[r, c + 10];

    private static bool IsFinderLikeCol(bool[,] m, int r, int c) =>
        m[r, c] && !m[r + 1, c] && m[r + 2, c] && m[r + 3, c] && m[r + 4, c] && !m[r + 5, c] && m[r + 6, c] &&
        !m[r + 7, c] && !m[r + 8, c] && !m[r + 9, c] && !m[r + 10, c];

    private static bool IsFinderLikeColAlt(bool[,] m, int r, int c) =>
        !m[r, c] && !m[r + 1, c] && !m[r + 2, c] && !m[r + 3, c] &&
        m[r + 4, c] && !m[r + 5, c] && m[r + 6, c] && m[r + 7, c] && m[r + 8, c] && !m[r + 9, c] && m[r + 10, c];

    public static string ToSvg(
        QrMatrix matrix,
        string foregroundHex = "#000000",
        string backgroundHex = "#FFFFFF",
        int quietZone = 4,
        int moduleSize = 8)
    {
        int totalModules = matrix.Size + quietZone * 2;
        int dim = totalModules * moduleSize;
        var sb = new StringBuilder(4096);
        sb.Append("<svg xmlns=\"http://www.w3.org/2000/svg\" version=\"1.1\" ");
        sb.Append($"width=\"{dim}\" height=\"{dim}\" viewBox=\"0 0 {totalModules} {totalModules}\" shape-rendering=\"crispEdges\">");
        sb.Append($"<rect width=\"100%\" height=\"100%\" fill=\"{backgroundHex}\"/>");
        sb.Append($"<path fill=\"{foregroundHex}\" d=\"");
        for (int r = 0; r < matrix.Size; r++)
        {
            for (int c = 0; c < matrix.Size; c++)
            {
                if (matrix.Modules[r, c])
                {
                    sb.Append($"M{c + quietZone},{r + quietZone}h1v1h-1z");
                }
            }
        }
        sb.Append("\"/></svg>");
        return sb.ToString();
    }

    public static byte[] ToPng(
        QrMatrix matrix,
        (byte R, byte G, byte B) fgRgb,
        (byte R, byte G, byte B) bgRgb,
        int quietZone = 4,
        int scale = 8)
    {
        int totalModules = matrix.Size + quietZone * 2;
        int width = totalModules * scale;
        int height = totalModules * scale;

        byte[] raw = new byte[height * (1 + width * 3)];
        int idx = 0;
        for (int py = 0; py < height; py++)
        {
            raw[idx++] = 0; // Filter type None
            int mr = py / scale - quietZone;
            bool inRow = mr >= 0 && mr < matrix.Size;
            for (int px = 0; px < width; px++)
            {
                int mc = px / scale - quietZone;
                bool dark = inRow && mc >= 0 && mc < matrix.Size && matrix.Modules[mr, mc];
                if (dark)
                {
                    raw[idx++] = fgRgb.R;
                    raw[idx++] = fgRgb.G;
                    raw[idx++] = fgRgb.B;
                }
                else
                {
                    raw[idx++] = bgRgb.R;
                    raw[idx++] = bgRgb.G;
                    raw[idx++] = bgRgb.B;
                }
            }
        }

        byte[] compressed;
        using (var ms = new MemoryStream())
        {
            using (var zlib = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            {
                zlib.Write(raw, 0, raw.Length);
            }
            compressed = ms.ToArray();
        }

        using var png = new MemoryStream();
        // PNG Signature
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        // IHDR
        byte[] ihdr = new byte[13];
        WriteBigEndianInt32(ihdr, 0, width);
        WriteBigEndianInt32(ihdr, 4, height);
        ihdr[8] = 8; // bit depth
        ihdr[9] = 2; // RGB
        ihdr[10] = 0;
        ihdr[11] = 0;
        ihdr[12] = 0;
        WritePngChunk(png, "IHDR"u8, ihdr);

        // IDAT
        WritePngChunk(png, "IDAT"u8, compressed);

        // IEND
        WritePngChunk(png, "IEND"u8, []);

        return png.ToArray();
    }

    private static void WritePngChunk(Stream stream, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> lenBytes = stackalloc byte[4];
        WriteBigEndianInt32(lenBytes, 0, data.Length);
        stream.Write(lenBytes);
        stream.Write(type);
        stream.Write(data);

        uint crc = 0xFFFFFFFF;
        crc = UpdateCrc32(crc, type);
        crc = UpdateCrc32(crc, data);
        crc ^= 0xFFFFFFFF;

        Span<byte> crcBytes = stackalloc byte[4];
        WriteBigEndianInt32(crcBytes, 0, (int)crc);
        stream.Write(crcBytes);
    }

    private static void WriteBigEndianInt32(Span<byte> dest, int offset, int value)
    {
        dest[offset] = (byte)(value >> 24);
        dest[offset + 1] = (byte)(value >> 16);
        dest[offset + 2] = (byte)(value >> 8);
        dest[offset + 3] = (byte)value;
    }

    private static uint UpdateCrc32(uint crc, ReadOnlySpan<byte> bytes)
    {
        foreach (byte b in bytes)
        {
            crc ^= b;
            for (int k = 0; k < 8; k++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            }
        }
        return crc;
    }
}
