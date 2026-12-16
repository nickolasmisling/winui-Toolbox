using System;
using System.Collections.Generic;
using System.Text;

namespace Toolbox.Extension.HexCompression.Core;

public sealed record BinarySamplePreset(
    string Id,
    string Name,
    string Description,
    byte[] Data);

public static class HexCompressionPresets
{
    public static IReadOnlyList<BinarySamplePreset> BinarySamples { get; } = BuildBinarySamples();

    public static BinarySamplePreset FindBinarySample(string id)
    {
        foreach (BinarySamplePreset sample in BinarySamples)
        {
            if (string.Equals(sample.Id, id, StringComparison.OrdinalIgnoreCase))
            {
                return sample;
            }
        }
        return BinarySamples[0];
    }

    public const string SampleCompressionJson =
        """
        {
          "service": "winui-toolbox-telemetry",
          "version": "2.4.0",
          "region": "us-west-2",
          "compressionBenchmark": [
            { "algorithm": "GZip", "rfc": "RFC 1952", "header": "1F 8B 08", "streaming": true },
            { "algorithm": "Deflate", "rfc": "RFC 1951", "header": "raw", "streaming": true },
            { "algorithm": "ZLib", "rfc": "RFC 1950", "header": "78 9C", "streaming": true },
            { "algorithm": "Brotli", "rfc": "RFC 7932", "header": "dictionary", "streaming": true }
          ],
          "notes": "Repeated structured JSON keys and values compress dramatically with Brotli and GZip."
        }
        """;

    private static IReadOnlyList<BinarySamplePreset> BuildBinarySamples()
    {
        // 1. Synthetic PE32+ (x64) header
        byte[] pe = new byte[128];
        pe[0] = 0x4D; pe[1] = 0x5A; // MZ
        pe[2] = 0x90; pe[3] = 0x00;
        pe[0x3C] = 0x40; // e_lfanew = 0x40
        pe[0x40] = (byte)'P'; pe[0x41] = (byte)'E'; pe[0x42] = 0x00; pe[0x43] = 0x00;
        pe[0x44] = 0x64; pe[0x45] = 0x86; // Machine = AMD64 (0x8664 LE)
        Encoding.ASCII.GetBytes("WinUI Toolbox Sample PE32+ Header").CopyTo(pe, 0x4E);

        // 2. Synthetic PNG Header (8-byte magic + IHDR chunk)
        byte[] png =
        [
            0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
            0x00, 0x00, 0x00, 0x0D,
            (byte)'I', (byte)'H', (byte)'D', (byte)'R',
            0x00, 0x00, 0x01, 0x00, // Width: 256 (BE)
            0x00, 0x00, 0x01, 0x00, // Height: 256 (BE)
            0x08, 0x06, 0x00, 0x00, 0x00,
            0x5C, 0x72, 0xA8, 0x66
        ];

        // 3. Synthetic SQLite 3 Header
        byte[] sqlite = new byte[64];
        Encoding.ASCII.GetBytes("SQLite format 3\0").CopyTo(sqlite, 0);
        sqlite[16] = 0x10; sqlite[17] = 0x00; // Page size 4096 (BE)
        sqlite[18] = 0x01; sqlite[19] = 0x01;
        sqlite[28] = 0x00; sqlite[29] = 0x00; sqlite[30] = 0x00; sqlite[31] = 0x04;

        // 4. Synthetic ZIP Local File Header
        byte[] zip =
        [
            0x50, 0x4B, 0x03, 0x04,
            0x14, 0x00, 0x00, 0x00,
            0x08, 0x00, 0x00, 0x00,
            0x00, 0x00, 0x00, 0x00,
            0x00, 0x00, 0x00, 0x00,
            0x00, 0x00, 0x00, 0x00,
            0x00, 0x00, 0x09, 0x00,
            0x00, 0x00,
            (byte)'h', (byte)'e', (byte)'l', (byte)'l', (byte)'o', (byte)'.', (byte)'t', (byte)'x', (byte)'t'
        ];

        // 5. Synthetic WebAssembly Module
        byte[] wasm =
        [
            0x00, 0x61, 0x73, 0x6D, // \0asm
            0x01, 0x00, 0x00, 0x00, // version 1
            0x01, 0x04, 0x01, 0x60, 0x00, 0x00,
            0x03, 0x02, 0x01, 0x00,
            0x0A, 0x04, 0x01, 0x02, 0x00, 0x0B
        ];

        return
        [
            new("pe32plus", "PE32+ Header (x64)", "Windows MZ/PE64 executable header (128 bytes)", pe),
            new("png", "PNG IHDR Header", "8-byte PNG signature + 256×256 IHDR chunk (BE)", png),
            new("sqlite", "SQLite 3 Header", "SQLite format 3 database header (4096B page)", sqlite),
            new("zip", "ZIP Local Header", "PK\\x03\\x04 local file header for hello.txt", zip),
            new("wasm", "WASM Module", "WebAssembly v1 binary module header", wasm)
        ];
    }
}
