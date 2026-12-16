using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Toolbox.Extension.HexCompression.Core;

public sealed record MagicSignatureSpec(
    string FormatName,
    string Category,
    string Extensions,
    string MagicHexDisplay,
    int Offset,
    byte[] Pattern);

/// <summary>
/// Magic-byte file signature detector supporting 30+ binary, archive, media,
/// executable, database, and text-encoding formats from leading header bytes.
/// </summary>
public static class MagicSignatureDetector
{
    public static IReadOnlyList<MagicSignatureSpec> KnownSignatures { get; } = BuildSignatures();

    public static MagicSignatureMatch DetectFromFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return new MagicSignatureMatch();
        }

        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        byte[] buffer = new byte[Math.Min(512, (int)Math.Min(fs.Length, 512))];
        int read = fs.Read(buffer, 0, buffer.Length);
        return Detect(buffer.AsSpan(0, read));
    }

    public static MagicSignatureMatch Detect(ReadOnlySpan<byte> header)
    {
        if (header.IsEmpty)
        {
            return new MagicSignatureMatch { FormatName = "Empty (0 bytes)", Category = "Empty" };
        }

        // 1. PE / MZ Executable (check e_lfanew for PE\0\0 & Machine type)
        if (header.Length >= 2 && header[0] == 0x4D && header[1] == 0x5A)
        {
            string formatName = "DOS / MZ Executable";
            if (header.Length >= 0x40)
            {
                int peOffset = BitConverter.ToInt32(header.Slice(0x3C, 4));
                if (peOffset >= 0 && peOffset + 6 <= header.Length &&
                    header[peOffset] == (byte)'P' && header[peOffset + 1] == (byte)'E' &&
                    header[peOffset + 2] == 0 && header[peOffset + 3] == 0)
                {
                    ushort machine = BitConverter.ToUInt16(header.Slice(peOffset + 4, 2));
                    formatName = machine switch
                    {
                        0x8664 => "PE32+ Executable (x64)",
                        0xAA64 => "PE32+ Executable (ARM64)",
                        0x014C => "PE32 Executable (x86)",
                        _ => "PE Executable"
                    };
                }
            }

            return new MagicSignatureMatch
            {
                FormatName = formatName,
                Category = "Executable",
                Extensions = ".exe, .dll, .sys",
                MagicHex = "4D 5A",
                MatchOffset = 0
            };
        }

        // 2. RIFF containers (WEBP, WAV, AVI)
        if (header.Length >= 12 &&
            header[0] == 0x52 && header[1] == 0x49 && header[2] == 0x46 && header[3] == 0x46)
        {
            ReadOnlySpan<byte> sub = header.Slice(8, 4);
            if (sub.SequenceEqual("WEBP"u8))
            {
                return new MagicSignatureMatch
                {
                    FormatName = "WEBP Image",
                    Category = "Image",
                    Extensions = ".webp",
                    MagicHex = "52 49 46 46 .. WEBP",
                    MatchOffset = 0
                };
            }
            if (sub.SequenceEqual("WAVE"u8))
            {
                return new MagicSignatureMatch
                {
                    FormatName = "WAV Audio",
                    Category = "Audio",
                    Extensions = ".wav",
                    MagicHex = "52 49 46 46 .. WAVE",
                    MatchOffset = 0
                };
            }
            if (sub.SequenceEqual("AVI "u8))
            {
                return new MagicSignatureMatch
                {
                    FormatName = "AVI Video",
                    Category = "Video",
                    Extensions = ".avi",
                    MagicHex = "52 49 46 46 .. AVI",
                    MatchOffset = 0
                };
            }
        }

        // 3. Longer / more specific BOMs before shorter ones
        foreach (MagicSignatureSpec spec in KnownSignatures)
        {
            if (spec.Offset + spec.Pattern.Length <= header.Length &&
                header.Slice(spec.Offset, spec.Pattern.Length).SequenceEqual(spec.Pattern))
            {
                return new MagicSignatureMatch
                {
                    FormatName = spec.FormatName,
                    Category = spec.Category,
                    Extensions = spec.Extensions,
                    MagicHex = spec.MagicHexDisplay,
                    MatchOffset = spec.Offset
                };
            }
        }

        // 4. MP3 raw frame sync (FF FB / FF F3 / FF F2)
        if (header.Length >= 2 && header[0] == 0xFF && (header[1] == 0xFB || header[1] == 0xF3 || header[1] == 0xF2))
        {
            return new MagicSignatureMatch
            {
                FormatName = "MP3 Audio Frame",
                Category = "Audio",
                Extensions = ".mp3",
                MagicHex = $"FF {header[1]:X2}",
                MatchOffset = 0
            };
        }

        // 5. Text heuristics (XML / JSON / Plain UTF-8)
        string headText = Encoding.UTF8.GetString(header.Slice(0, Math.Min(header.Length, 64))).TrimStart();
        if (headText.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase))
        {
            return new MagicSignatureMatch
            {
                FormatName = "XML Document",
                Category = "Text / Data",
                Extensions = ".xml, .svg, .csproj",
                MagicHex = "3C 3F 78 6D 6C",
                MatchOffset = 0
            };
        }

        if (headText.StartsWith('{') || headText.StartsWith('['))
        {
            bool mostlyPrintable = IsMostlyPrintableAscii(header.Slice(0, Math.Min(header.Length, 64)));
            if (mostlyPrintable)
            {
                return new MagicSignatureMatch
                {
                    FormatName = "JSON / Text",
                    Category = "Text / Data",
                    Extensions = ".json",
                    MagicHex = $"{header[0]:X2}",
                    MatchOffset = 0
                };
            }
        }

        return new MagicSignatureMatch();
    }

    private static bool IsMostlyPrintableAscii(ReadOnlySpan<byte> span)
    {
        if (span.IsEmpty) return false;
        int printable = 0;
        foreach (byte b in span)
        {
            if ((b >= 0x20 && b <= 0x7E) || b == '\r' || b == '\n' || b == '\t')
            {
                printable++;
            }
        }
        return printable * 10 >= span.Length * 9;
    }

    private static IReadOnlyList<MagicSignatureSpec> BuildSignatures() =>
    [
        // Executables & Binaries
        new("ELF Binary", "Executable", ".elf, .so, .bin", "7F 45 4C 46", 0, [0x7F, 0x45, 0x4C, 0x46]),
        new("WebAssembly (WASM)", "Executable", ".wasm", "00 61 73 6D", 0, [0x00, 0x61, 0x73, 0x6D]),
        new("Mach-O 64-bit (LE)", "Executable", ".dylib, .o", "CF FA ED FE", 0, [0xCF, 0xFA, 0xED, 0xFE]),
        new("Mach-O 32-bit (LE)", "Executable", ".dylib, .o", "CE FA ED FE", 0, [0xCE, 0xFA, 0xED, 0xFE]),
        new("Mach-O 64-bit (BE)", "Executable", ".dylib, .o", "FE ED FA CF", 0, [0xFE, 0xED, 0xFA, 0xCF]),
        new("Java Class / Fat Mach-O", "Executable", ".class", "CA FE BA BE", 0, [0xCA, 0xFE, 0xBA, 0xBE]),

        // Databases & Documents
        new("SQLite 3 Database", "Database", ".sqlite, .db, .sqlite3", "53 51 4C 69 74 65 20 66 ...", 0,
            Encoding.ASCII.GetBytes("SQLite format 3\0")),
        new("PDF Document", "Document", ".pdf", "25 50 44 46 2D", 0, [0x25, 0x50, 0x44, 0x46, 0x2D]),

        // Images
        new("PNG Image", "Image", ".png", "89 50 4E 47 0D 0A 1A 0A", 0, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]),
        new("JPEG Image", "Image", ".jpg, .jpeg", "FF D8 FF", 0, [0xFF, 0xD8, 0xFF]),
        new("GIF89a Image", "Image", ".gif", "47 49 46 38 39 61", 0, Encoding.ASCII.GetBytes("GIF89a")),
        new("GIF87a Image", "Image", ".gif", "47 49 46 38 37 61", 0, Encoding.ASCII.GetBytes("GIF87a")),
        new("BMP Image", "Image", ".bmp", "42 4D", 0, [0x42, 0x4D]),
        new("ICO Icon", "Image", ".ico", "00 00 01 00", 0, [0x00, 0x00, 0x01, 0x00]),
        new("TIFF Image (LE)", "Image", ".tif, .tiff", "49 49 2A 00", 0, [0x49, 0x49, 0x2A, 0x00]),
        new("TIFF Image (BE)", "Image", ".tif, .tiff", "4D 4D 00 2A", 0, [0x4D, 0x4D, 0x00, 0x2A]),

        // Archives & Compression
        new("ZIP / Office OpenXML", "Archive", ".zip, .docx, .xlsx, .jar", "50 4B 03 04", 0, [0x50, 0x4B, 0x03, 0x04]),
        new("ZIP Empty Archive", "Archive", ".zip", "50 4B 05 06", 0, [0x50, 0x4B, 0x05, 0x06]),
        new("GZIP Archive", "Compression", ".gz, .tgz", "1F 8B", 0, [0x1F, 0x8B]),
        new("BZIP2 Archive", "Compression", ".bz2", "42 5A 68", 0, [0x42, 0x5A, 0x68]),
        new("7-Zip Archive", "Archive", ".7z", "37 7A BC AF 27 1C", 0, [0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C]),
        new("RAR5 Archive", "Archive", ".rar", "52 61 72 21 1A 07 01 00", 0, [0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x01, 0x00]),
        new("RAR Archive", "Archive", ".rar", "52 61 72 21 1A 07 00", 0, [0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x00]),
        new("XZ Archive", "Compression", ".xz", "FD 37 7A 58 5A 00", 0, [0xFD, 0x37, 0x7A, 0x58, 0x5A, 0x00]),
        new("Zstandard (ZSTD)", "Compression", ".zst", "28 B5 2F FD", 0, [0x28, 0xB5, 0x2F, 0xFD]),
        new("LZ4 Frame", "Compression", ".lz4", "04 22 4D 18", 0, [0x04, 0x22, 0x4D, 0x18]),

        // Media
        new("MP3 (ID3v2 Tag)", "Audio", ".mp3", "49 44 33", 0, [0x49, 0x44, 0x33]),
        new("MP4 / ISOBMFF Video", "Video", ".mp4, .m4a, .mov", "66 74 79 70 (@+4)", 4, [0x66, 0x74, 0x79, 0x70]),
        new("OGG Container", "Audio", ".ogg, .opus", "4F 67 67 53", 0, [0x4F, 0x67, 0x67, 0x53]),
        new("FLAC Audio", "Audio", ".flac", "66 4C 61 43", 0, [0x66, 0x4C, 0x61, 0x43]),

        // Text Encodings (BOMs — UTF-32 LE before UTF-16 LE!)
        new("UTF-32 LE BOM", "Text Encoding", ".txt", "FF FE 00 00", 0, [0xFF, 0xFE, 0x00, 0x00]),
        new("UTF-32 BE BOM", "Text Encoding", ".txt", "00 00 FE FF", 0, [0x00, 0x00, 0xFE, 0xFF]),
        new("UTF-8 BOM", "Text Encoding", ".txt, .csv", "EF BB BF", 0, [0xEF, 0xBB, 0xBF]),
        new("UTF-16 LE BOM", "Text Encoding", ".txt", "FF FE", 0, [0xFF, 0xFE]),
        new("UTF-16 BE BOM", "Text Encoding", ".txt", "FE FF", 0, [0xFE, 0xFF])
    ];
}
