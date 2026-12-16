using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace Toolbox.Extension.HexCompression.Core;

public enum CompressionAlgorithm
{
    GZip = 0,
    Deflate = 1,
    ZLib = 2,
    Brotli = 3
}

public sealed class CompressionResult
{
    public CompressionAlgorithm Algorithm { get; init; }
    public CompressionLevel Level { get; init; }
    public bool IsDecompress { get; init; }
    public bool Succeeded { get; init; }
    public string? ErrorMessage { get; init; }
    public int InputBytes { get; init; }
    public int OutputBytes { get; init; }
    public double RatioPercent { get; init; }
    public double SavingsPercent { get; init; }
    public double ElapsedMs { get; init; }
    public byte[] RawOutput { get; init; } = Array.Empty<byte>();
    public string Base64Output { get; init; } = string.Empty;
    public string HexPreview { get; init; } = string.Empty;
    public string TextOutput { get; init; } = string.Empty;
}

/// <summary>
/// Pure .NET 8 BCL compression &amp; decompression lab supporting GZip, Deflate, ZLib, and Brotli
/// with Fastest / Optimal / SmallestSize levels and side-by-side 4-algorithm benchmarking.
/// </summary>
public static class CompressionLabService
{
    public static CompressionResult CompressText(
        string text,
        CompressionAlgorithm algorithm,
        CompressionLevel level = CompressionLevel.Optimal)
    {
        byte[] input = Encoding.UTF8.GetBytes(text ?? string.Empty);
        return CompressBytes(input, algorithm, level);
    }

    public static CompressionResult CompressBase64(
        string base64,
        CompressionAlgorithm algorithm,
        CompressionLevel level = CompressionLevel.Optimal)
    {
        if (!TryDecodeBase64(base64, out byte[] input, out string? error))
        {
            return new CompressionResult
            {
                Algorithm = algorithm,
                Level = level,
                IsDecompress = false,
                Succeeded = false,
                ErrorMessage = error
            };
        }

        return CompressBytes(input, algorithm, level);
    }

    public static CompressionResult CompressBytes(
        byte[] input,
        CompressionAlgorithm algorithm,
        CompressionLevel level = CompressionLevel.Optimal)
    {
        input ??= Array.Empty<byte>();
        var sw = Stopwatch.StartNew();

        try
        {
            using var ms = new MemoryStream();
            using (Stream compressor = CreateCompressStream(ms, algorithm, level))
            {
                compressor.Write(input, 0, input.Length);
            }

            sw.Stop();
            byte[] output = ms.ToArray();
            double ratio = input.Length == 0 ? 0.0 : (double)output.Length / input.Length * 100.0;
            double savings = input.Length == 0 ? 0.0 : (1.0 - (double)output.Length / input.Length) * 100.0;

            return new CompressionResult
            {
                Algorithm = algorithm,
                Level = level,
                IsDecompress = false,
                Succeeded = true,
                InputBytes = input.Length,
                OutputBytes = output.Length,
                RatioPercent = Math.Round(ratio, 2),
                SavingsPercent = Math.Round(savings, 2),
                ElapsedMs = Math.Round(sw.Elapsed.TotalMilliseconds, 3),
                RawOutput = output,
                Base64Output = Convert.ToBase64String(output),
                HexPreview = FormatHexPreview(output, 128)
            };
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new CompressionResult
            {
                Algorithm = algorithm,
                Level = level,
                IsDecompress = false,
                Succeeded = false,
                ErrorMessage = ex.Message,
                InputBytes = input.Length,
                ElapsedMs = Math.Round(sw.Elapsed.TotalMilliseconds, 3)
            };
        }
    }

    public static CompressionResult DecompressBase64(string base64, CompressionAlgorithm algorithm)
    {
        if (!TryDecodeBase64(base64, out byte[] input, out string? error))
        {
            return new CompressionResult
            {
                Algorithm = algorithm,
                IsDecompress = true,
                Succeeded = false,
                ErrorMessage = error
            };
        }

        return DecompressBytes(input, algorithm);
    }

    public static CompressionResult DecompressBytes(byte[] input, CompressionAlgorithm algorithm)
    {
        input ??= Array.Empty<byte>();
        var sw = Stopwatch.StartNew();

        try
        {
            using var src = new MemoryStream(input);
            using var dst = new MemoryStream();
            using (Stream decompressor = CreateDecompressStream(src, algorithm))
            {
                decompressor.CopyTo(dst);
            }

            sw.Stop();
            byte[] output = dst.ToArray();
            double ratio = input.Length == 0 ? 0.0 : (double)output.Length / input.Length * 100.0;

            return new CompressionResult
            {
                Algorithm = algorithm,
                IsDecompress = true,
                Succeeded = true,
                InputBytes = input.Length,
                OutputBytes = output.Length,
                RatioPercent = Math.Round(ratio, 2),
                SavingsPercent = 0,
                ElapsedMs = Math.Round(sw.Elapsed.TotalMilliseconds, 3),
                RawOutput = output,
                Base64Output = Convert.ToBase64String(output),
                HexPreview = FormatHexPreview(output, 128),
                TextOutput = Encoding.UTF8.GetString(output)
            };
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new CompressionResult
            {
                Algorithm = algorithm,
                IsDecompress = true,
                Succeeded = false,
                ErrorMessage = $"Decompression failed ({algorithm}): {ex.Message}",
                InputBytes = input.Length,
                ElapsedMs = Math.Round(sw.Elapsed.TotalMilliseconds, 3)
            };
        }
    }

    public static IReadOnlyList<CompressionResult> BenchmarkAll(
        byte[] input,
        CompressionLevel level = CompressionLevel.Optimal)
    {
        CompressionAlgorithm[] algos =
        [
            CompressionAlgorithm.GZip,
            CompressionAlgorithm.Deflate,
            CompressionAlgorithm.ZLib,
            CompressionAlgorithm.Brotli
        ];

        var results = new List<CompressionResult>(algos.Length);
        foreach (CompressionAlgorithm algo in algos)
        {
            results.Add(CompressBytes(input, algo, level));
        }
        return results;
    }

    private static Stream CreateCompressStream(Stream target, CompressionAlgorithm algorithm, CompressionLevel level) =>
        algorithm switch
        {
            CompressionAlgorithm.GZip => new GZipStream(target, level, leaveOpen: true),
            CompressionAlgorithm.Deflate => new DeflateStream(target, level, leaveOpen: true),
            CompressionAlgorithm.ZLib => new ZLibStream(target, level, leaveOpen: true),
            CompressionAlgorithm.Brotli => new BrotliStream(target, level, leaveOpen: true),
            _ => throw new ArgumentOutOfRangeException(nameof(algorithm), algorithm, null)
        };

    private static Stream CreateDecompressStream(Stream source, CompressionAlgorithm algorithm) =>
        algorithm switch
        {
            CompressionAlgorithm.GZip => new GZipStream(source, CompressionMode.Decompress, leaveOpen: true),
            CompressionAlgorithm.Deflate => new DeflateStream(source, CompressionMode.Decompress, leaveOpen: true),
            CompressionAlgorithm.ZLib => new ZLibStream(source, CompressionMode.Decompress, leaveOpen: true),
            CompressionAlgorithm.Brotli => new BrotliStream(source, CompressionMode.Decompress, leaveOpen: true),
            _ => throw new ArgumentOutOfRangeException(nameof(algorithm), algorithm, null)
        };

    private static bool TryDecodeBase64(string base64, out byte[] bytes, out string? error)
    {
        bytes = Array.Empty<byte>();
        error = null;

        if (string.IsNullOrWhiteSpace(base64))
        {
            error = "Input Base64 payload is empty.";
            return false;
        }

        try
        {
            bytes = Convert.FromBase64String(base64.Trim());
            return true;
        }
        catch (FormatException)
        {
            error = "Input is not valid Base64.";
            return false;
        }
    }

    public static string FormatHexPreview(ReadOnlySpan<byte> bytes, int maxBytes = 128)
    {
        if (bytes.IsEmpty) return string.Empty;

        int take = Math.Min(bytes.Length, maxBytes);
        var sb = new StringBuilder(take * 3 + 8);
        for (int i = 0; i < take; i++)
        {
            if (i > 0) sb.Append(' ');
            sb.Append(bytes[i].ToString("X2"));
        }

        if (bytes.Length > maxBytes)
        {
            sb.Append($" ... (+{bytes.Length - maxBytes} bytes)");
        }

        return sb.ToString();
    }
}
