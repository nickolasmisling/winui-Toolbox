using System.Linq;
using System.Text;
using Toolbox.Extension.HexCompression.Core;
using Xunit;

namespace Toolbox.Tests;

public sealed class HexCompressionCoreTests
{
    [Fact]
    public void HexInspector_And_MagicSignatureDetector_DumpInspectSearchAndIdentifyFormats()
    {
        byte[] peHeader = new byte[] { 0x4D, 0x5A, 0x90, 0x00, 0x01, 0x02, 0x03, 0x04 };
        Assert.Contains("MZ", MagicSignatureDetector.Detect(peHeader).FormatName);

        byte[] pngHeader = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        Assert.Contains("PNG", MagicSignatureDetector.Detect(pngHeader).FormatName);

        byte[] pdfHeader = Encoding.ASCII.GetBytes("%PDF-1.7");
        Assert.Contains("PDF", MagicSignatureDetector.Detect(pdfHeader).FormatName);

        byte[] zipHeader = new byte[] { 0x50, 0x4B, 0x03, 0x04 };
        Assert.Contains("ZIP", MagicSignatureDetector.Detect(zipHeader).FormatName);

        HexDumpPage page = HexInspectorService.ReadPageFromBytes(peHeader, pageIndex: 0, pageSize: 4096);
        Assert.Single(page.Rows);
        Assert.Contains("4D 5A 90 00", page.Rows[0].HexBytes);

        DataInspectorValues le = HexInspectorService.InspectMemoryOffset(peHeader, 0, bigEndian: false);
        DataInspectorValues be = HexInspectorService.InspectMemoryOffset(peHeader, 0, bigEndian: true);
        Assert.NotEqual(le.Int32, be.Int32);

        ByteSearchResult search = HexInspectorService.SearchBytes(peHeader, "5A 90", ByteSearchMode.Hex);
        Assert.True(search.IsValidPattern);
        Assert.Equal(new long[] { 1 }, search.Offsets.ToArray());
    }

    [Fact]
    public void CompressionLabService_RoundTripsAllFourAlgorithmsAndBenchmarks()
    {
        string sample = string.Join('\n', Enumerable.Repeat(HexCompressionPresets.SampleCompressionJson, 4));
        var results = CompressionLabService.BenchmarkAll(Encoding.UTF8.GetBytes(sample));
        Assert.Equal(4, results.Count);
        Assert.All(results, r => Assert.True(r.Succeeded, r.ErrorMessage));

        foreach (CompressionAlgorithm algo in new[] { CompressionAlgorithm.GZip, CompressionAlgorithm.Deflate, CompressionAlgorithm.ZLib, CompressionAlgorithm.Brotli })
        {
            CompressionResult compressed = CompressionLabService.CompressText(sample, algo);
            Assert.True(compressed.Succeeded, compressed.ErrorMessage);
            Assert.True(compressed.OutputBytes < compressed.InputBytes);

            CompressionResult decompressed = CompressionLabService.DecompressBase64(compressed.Base64Output, algo);
            Assert.True(decompressed.Succeeded, decompressed.ErrorMessage);
            Assert.Equal(sample, decompressed.TextOutput);
        }
    }
}
