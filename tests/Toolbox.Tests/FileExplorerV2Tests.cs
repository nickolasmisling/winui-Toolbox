using System.IO.Compression;
using System.Text;
using Toolbox.Extension.FileExplorer.Core;
using Xunit;

namespace Toolbox.Tests;

public sealed class FileExplorerV2Tests : IDisposable
{
    private readonly string _tempRoot;
    private readonly FileSearchService _search = new();
    private readonly DiskAnalyzerService _disk = new();
    private readonly FileOperationsService _ops = new();

    public FileExplorerV2Tests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"WinUIToolbox_FileExplorerV2Tests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // Ignore cleanup lock races.
        }
    }

    [Fact]
    public async Task FileSearchService_FindsContentAndFileNames_RespectsGlobsRegexCaseAndIgnoredDirs()
    {
        var srcDir = Directory.CreateDirectory(Path.Combine(_tempRoot, "src")).FullName;
        var binDir = Directory.CreateDirectory(Path.Combine(_tempRoot, "bin")).FullName;

        File.WriteAllText(Path.Combine(srcDir, "WidgetService.cs"), "public class WidgetService\n{\n    // FindMe_TOKEN_42\n}\n");
        File.WriteAllText(Path.Combine(srcDir, "config.json"), """{"note": "findme_token_42"}""");
        File.WriteAllText(Path.Combine(binDir, "ignored.cs"), "FindMe_TOKEN_42 should be skipped in bin/");
        File.WriteAllBytes(Path.Combine(srcDir, "binary.dat"), [0x00, 0x01, 0x02, (byte)'F', (byte)'i', (byte)'n', (byte)'d']);

        // Case-insensitive search skips bin/ and binary files
        var res = await _search.SearchAsync(new FileSearchOptions
        {
            RootDirectory = _tempRoot,
            Query = "findme_token_42",
            SearchFileNames = true,
            SearchFileContents = true,
            SkipIgnoredDirectories = true
        });

        Assert.False(res.HasError, res.ErrorMessage);
        Assert.Equal(2, res.Matches.Count);
        Assert.Contains(res.Matches, m => m.FileName == "WidgetService.cs" && m.IsContentMatch && m.LineNumber == 3);
        Assert.Contains(res.Matches, m => m.FileName == "config.json" && m.IsContentMatch && m.LineNumber == 1);
        Assert.DoesNotContain(res.Matches, m => m.FileName == "ignored.cs");

        // Case-sensitive + glob filter (*.cs) + Regex
        var regexRes = await _search.SearchAsync(new FileSearchOptions
        {
            RootDirectory = _tempRoot,
            Query = @"FindMe_TOKEN_\d+",
            UseRegex = true,
            CaseSensitive = true,
            IncludeGlobs = "*.cs",
            SearchFileNames = false,
            SearchFileContents = true
        });

        Assert.Single(regexRes.Matches);
        Assert.Equal("WidgetService.cs", regexRes.Matches[0].FileName);

        // Filename match
        var nameRes = await _search.SearchAsync(new FileSearchOptions
        {
            RootDirectory = _tempRoot,
            Query = "Widget",
            SearchFileNames = true,
            SearchFileContents = false
        });
        Assert.Single(nameRes.Matches);
        Assert.False(nameRes.Matches[0].IsContentMatch);
    }

    [Fact]
    public async Task DiskAnalyzerService_ComputesSubfoldersExtensionsAndLargestFilesAccurately()
    {
        var bigDir = Directory.CreateDirectory(Path.Combine(_tempRoot, "BigFolder")).FullName;
        var smallDir = Directory.CreateDirectory(Path.Combine(_tempRoot, "SmallFolder")).FullName;

        File.WriteAllBytes(Path.Combine(bigDir, "a.json"), new byte[4000]);
        File.WriteAllBytes(Path.Combine(bigDir, "b.json"), new byte[2000]);
        File.WriteAllBytes(Path.Combine(smallDir, "c.txt"), new byte[1000]);
        File.WriteAllBytes(Path.Combine(_tempRoot, "root.md"), new byte[500]);

        var result = await _disk.AnalyzeAsync(_tempRoot);
        Assert.False(result.HasError, result.ErrorMessage);
        Assert.Equal(7500, result.TotalSizeBytes);
        Assert.Equal(4, result.TotalFiles);
        Assert.Equal(500, result.DirectRootFilesBytes);
        Assert.Equal(1, result.DirectRootFilesCount);

        Assert.Equal(2, result.LargestSubfolders.Count);
        Assert.Equal("BigFolder", result.LargestSubfolders[0].Name);
        Assert.Equal(6000, result.LargestSubfolders[0].SizeBytes);

        Assert.Equal(".json", result.ExtensionBreakdown[0].Extension);
        Assert.Equal(6000, result.ExtensionBreakdown[0].SizeBytes);
        Assert.Equal(2, result.ExtensionBreakdown[0].FileCount);

        Assert.Equal("a.json", result.LargestFiles[0].Name);
    }

    [Fact]
    public async Task FileOperationsService_HandlesCopyMoveZipUnzipZipSlipGuardHashesAndBomSave()
    {
        var srcDir = Directory.CreateDirectory(Path.Combine(_tempRoot, "source")).FullName;
        var dstDir = Directory.CreateDirectory(Path.Combine(_tempRoot, "dest")).FullName;
        var fileA = Path.Combine(srcDir, "hello.txt");
        File.WriteAllText(fileA, "hello world", new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        // 1. Copy with collision-safe "- Copy" naming
        var copy1 = _ops.CopyEntries([fileA], dstDir);
        Assert.Single(copy1);
        Assert.Equal("hello.txt", copy1[0].Name);

        var copy2 = _ops.CopyEntries([fileA], dstDir, overwrite: false);
        Assert.Single(copy2);
        Assert.Equal("hello - Copy.txt", copy2[0].Name);

        // Copying folder into itself throws InvalidOperationException
        Assert.Throws<InvalidOperationException>(() => _ops.CopyEntries([srcDir], srcDir));

        // 2. Zip and Extract
        var zipPath = Path.Combine(_tempRoot, "bundle.zip");
        var zipRes = _ops.CreateZipArchive([srcDir], zipPath, overwrite: true);
        Assert.True(File.Exists(zipRes.ArchivePath));
        Assert.Equal(1, zipRes.EntryCount);

        var extractDir = Path.Combine(_tempRoot, "extracted");
        var extRes = _ops.ExtractZipArchive(zipRes.ArchivePath, extractDir, overwrite: true);
        Assert.Equal(1, extRes.EntryCount);
        Assert.True(File.Exists(Path.Combine(extractDir, "source", "hello.txt")));

        // Zip-Slip path traversal guard
        var evilZip = Path.Combine(_tempRoot, "evil.zip");
        using (var z = ZipFile.Open(evilZip, ZipArchiveMode.Create))
        {
            var entry = z.CreateEntry("../../escape.txt");
            using var w = new StreamWriter(entry.Open());
            w.Write("pwned");
        }
        Assert.Throws<InvalidDataException>(() => _ops.ExtractZipArchive(evilZip, Path.Combine(_tempRoot, "safe_out")));

        // 3. Streaming Checksums (MD5/SHA-1/SHA-256/SHA-512)
        var plainFile = Path.Combine(_tempRoot, "hashme.txt");
        File.WriteAllText(plainFile, "abc", new UTF8Encoding(false));
        var hash = await _ops.ComputeFileHashesAsync(plainFile);
        Assert.True(hash.Success, hash.ErrorMessage);
        Assert.Equal("900150983cd24fb0d6963f7d28e17f72", hash.Md5);
        Assert.Equal("a9993e364706816aba3e25717850c26c9cd0d89d", hash.Sha1);
        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", hash.Sha256);
        Assert.Equal(128, hash.Sha512.Length);

        // 4. BOM-preserving SaveTextFileAsync
        await _ops.SaveTextFileAsync(fileA, "updated content");
        var rawBytes = File.ReadAllBytes(fileA);
        Assert.True(rawBytes.Length >= 3 && rawBytes[0] == 0xEF && rawBytes[1] == 0xBB && rawBytes[2] == 0xBF);
        Assert.Contains("updated content", File.ReadAllText(fileA));

        // 5. Move
        var moveTarget = Directory.CreateDirectory(Path.Combine(_tempRoot, "moved")).FullName;
        var moved = _ops.MoveEntries([plainFile], moveTarget);
        Assert.Single(moved);
        Assert.False(File.Exists(plainFile));
        Assert.True(File.Exists(Path.Combine(moveTarget, "hashme.txt")));
    }
}
