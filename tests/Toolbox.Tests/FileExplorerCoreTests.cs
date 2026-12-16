using System.Text;
using Toolbox.Extension.FileExplorer.Core;
using Xunit;

namespace Toolbox.Tests;

public sealed class FileExplorerCoreTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly FileSystemService _fs = new();

    public FileExplorerCoreTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"WinUIToolbox_FileExplorerTests_{Guid.NewGuid():N}");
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
            // Ignore cleanup lock races in temp folder.
        }
    }

    [Fact]
    public void GetLogicalDrives_AndQuickAccess_ReturnValidLocations()
    {
        var drives = _fs.GetLogicalDrives();
        Assert.NotEmpty(drives);
        Assert.Contains(drives, d => d.FullPath.StartsWith("C:", StringComparison.OrdinalIgnoreCase));
        Assert.All(drives, d => Assert.Equal("Drives", d.Category));

        var quick = _fs.GetQuickAccessLocations();
        Assert.NotEmpty(quick);
        Assert.All(quick, q =>
        {
            Assert.Equal("Quick Access", q.Category);
            Assert.True(Directory.Exists(q.FullPath));
        });

        var all = _fs.GetAllRootLocations();
        Assert.Equal(quick.Count + drives.Count, all.Count);
    }

    [Fact]
    public void ListDirectory_SortsFoldersFirst_AcrossAllSortFieldsAndDirections()
    {
        var dirAlpha = _fs.CreateFolder(_tempRoot, "AlphaDir");
        var dirZeta = _fs.CreateFolder(_tempRoot, "ZetaDir");
        var fileSmall = _fs.CreateTextFile(_tempRoot, "b_notes.txt", "hi");
        var fileLarge = _fs.CreateTextFile(_tempRoot, "a_data.json", new string('x', 500));

        // Adjust modified timestamps explicitly for deterministic date sort.
        Directory.SetLastWriteTimeUtc(dirAlpha.FullPath, new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        Directory.SetLastWriteTimeUtc(dirZeta.FullPath, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(fileSmall.FullPath, new DateTime(2025, 6, 1, 0, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(fileLarge.FullPath, new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc));

        // Name ascending: folders first (AlphaDir, ZetaDir), then files (a_data.json, b_notes.txt)
        var byNameAsc = _fs.ListDirectory(_tempRoot, FileSortField.Name, ascending: true);
        Assert.False(byNameAsc.HasError);
        Assert.Equal(2, byNameAsc.FolderCount);
        Assert.Equal(2, byNameAsc.FileCount);
        Assert.Equal(["AlphaDir", "ZetaDir", "a_data.json", "b_notes.txt"], byNameAsc.Entries.Select(e => e.Name));

        // Name descending: folders STILL first (ZetaDir, AlphaDir), then files (b_notes.txt, a_data.json)
        var byNameDesc = _fs.ListDirectory(_tempRoot, FileSortField.Name, ascending: false);
        Assert.Equal(["ZetaDir", "AlphaDir", "b_notes.txt", "a_data.json"], byNameDesc.Entries.Select(e => e.Name));

        // Size descending: folders still first, then largest file first
        var bySizeDesc = _fs.ListDirectory(_tempRoot, FileSortField.Size, ascending: false);
        Assert.True(bySizeDesc.Entries[0].IsDirectory);
        Assert.True(bySizeDesc.Entries[1].IsDirectory);
        Assert.Equal("a_data.json", bySizeDesc.Entries[2].Name);
        Assert.Equal("b_notes.txt", bySizeDesc.Entries[3].Name);

        // DateModified descending: ZetaDir before AlphaDir, a_data.json before b_notes.txt
        var byDateDesc = _fs.ListDirectory(_tempRoot, FileSortField.DateModified, ascending: false);
        Assert.Equal(["ZetaDir", "AlphaDir", "a_data.json", "b_notes.txt"], byDateDesc.Entries.Select(e => e.Name));

        // Type ascending: JSON File before Text Document
        var byTypeAsc = _fs.ListDirectory(_tempRoot, FileSortField.Type, ascending: true);
        Assert.Equal(["AlphaDir", "ZetaDir", "a_data.json", "b_notes.txt"], byTypeAsc.Entries.Select(e => e.Name));
    }

    [Fact]
    public void ListDirectory_RespectsHiddenFlag_AndHandlesMissingDirectory()
    {
        var visible = _fs.CreateTextFile(_tempRoot, "visible.txt", "hello");
        var hidden = _fs.CreateTextFile(_tempRoot, "secret.txt", "hidden");
        File.SetAttributes(hidden.FullPath, File.GetAttributes(hidden.FullPath) | FileAttributes.Hidden);

        var withoutHidden = _fs.ListDirectory(_tempRoot, includeHidden: false);
        Assert.Single(withoutHidden.Entries);
        Assert.Equal(visible.Name, withoutHidden.Entries[0].Name);

        var withHidden = _fs.ListDirectory(_tempRoot, includeHidden: true);
        Assert.Equal(2, withHidden.Entries.Count);
        Assert.Contains(withHidden.Entries, e => e.Name == "secret.txt" && e.IsHidden);

        var missing = _fs.ListDirectory(Path.Combine(_tempRoot, "does-not-exist"));
        Assert.True(missing.HasError);
        Assert.Empty(missing.Entries);

        var empty = _fs.ListDirectory("   ");
        Assert.True(empty.HasError);
    }

    [Fact]
    public void FilterEntries_AndSearchDirectory_SupportSubstringTypeAndWildcards()
    {
        _fs.CreateFolder(_tempRoot, "SubFolder");
        _fs.CreateTextFile(_tempRoot, "schema.json", "{}");
        _fs.CreateTextFile(_tempRoot, "readme.md", "# Hi");
        _fs.CreateTextFile(Path.Combine(_tempRoot, "SubFolder"), "nested.json", "{}");

        var listing = _fs.ListDirectory(_tempRoot);

        // Substring
        var sub = _fs.FilterEntries(listing.Entries, "read");
        Assert.Single(sub);
        Assert.Equal("readme.md", sub[0].Name);

        // Type description match
        var byType = _fs.FilterEntries(listing.Entries, "Markdown");
        Assert.Single(byType);
        Assert.Equal("readme.md", byType[0].Name);

        // Wildcard match
        var wild = _fs.FilterEntries(listing.Entries, "*.json");
        Assert.Single(wild);
        Assert.Equal("schema.json", wild[0].Name);

        // Recursive search finds both top-level and nested JSON files
        var searchResults = _fs.SearchDirectory(_tempRoot, "*.json");
        Assert.Equal(2, searchResults.Count);
        Assert.Contains(searchResults, e => e.Name == "schema.json");
        Assert.Contains(searchResults, e => e.Name == "nested.json");

        // Search maxResults limit
        var limited = _fs.SearchDirectory(_tempRoot, "*.json", maxResults: 1);
        Assert.Single(limited);
    }

    [Fact]
    public async Task ReadTextPreview_HandlesTextBomTruncationUtf8BoundaryAndBinary()
    {
        // 1. Empty file
        var emptyFile = _fs.CreateTextFile(_tempRoot, "empty.txt", string.Empty);
        var emptyPreview = _fs.ReadTextPreview(emptyFile.FullPath);
        Assert.True(emptyPreview.Success);
        Assert.False(emptyPreview.IsBinary);
        Assert.False(emptyPreview.IsTruncated);
        Assert.Equal(string.Empty, emptyPreview.Content);

        // 2. UTF-8 with BOM
        var bomPath = Path.Combine(_tempRoot, "utf8bom.txt");
        File.WriteAllText(bomPath, "Hello BOM!", new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        var bomPreview = _fs.ReadTextPreview(bomPath);
        Assert.True(bomPreview.Success);
        Assert.False(bomPreview.IsBinary);
        Assert.Equal("Hello BOM!", bomPreview.Content);

        // 3. UTF-16 LE with BOM
        var utf16Path = Path.Combine(_tempRoot, "utf16.txt");
        File.WriteAllText(utf16Path, "Wide text preview", Encoding.Unicode);
        var utf16Preview = _fs.ReadTextPreview(utf16Path);
        Assert.True(utf16Preview.Success);
        Assert.False(utf16Preview.IsBinary);
        Assert.Equal("Wide text preview", utf16Preview.Content);

        // 4. Large text file truncation at default 256 KB
        var bigText = new string('A', 300 * 1024);
        var bigFile = _fs.CreateTextFile(_tempRoot, "large.log", bigText);
        var bigPreview = await _fs.ReadTextPreviewAsync(bigFile.FullPath);
        Assert.True(bigPreview.Success);
        Assert.False(bigPreview.IsBinary);
        Assert.True(bigPreview.IsTruncated);
        Assert.Equal(300 * 1024, bigPreview.TotalBytes);
        Assert.Equal(FileSystemService.DefaultPreviewMaxBytes, bigPreview.BytesRead);
        Assert.Equal(FileSystemService.DefaultPreviewMaxBytes, bigPreview.Content.Length);

        // 5. Truncation right in the middle of a 4-byte UTF-8 character (should trim cleanly, no U+FFFD)
        var emojiPath = Path.Combine(_tempRoot, "emoji.txt");
        File.WriteAllText(emojiPath, "abc😀def", new UTF8Encoding(false)); // 3 ASCII + 4-byte emoji + 3 ASCII = 10 bytes
        var truncatedEmoji = _fs.ReadTextPreview(emojiPath, maxBytes: 5); // cuts inside the 4-byte emoji
        Assert.True(truncatedEmoji.Success);
        Assert.True(truncatedEmoji.IsTruncated);
        Assert.Equal("abc", truncatedEmoji.Content);
        Assert.DoesNotContain('\uFFFD', truncatedEmoji.Content);

        // 6. Binary file with NUL bytes
        var binPath = Path.Combine(_tempRoot, "payload.bin");
        File.WriteAllBytes(binPath, [0x89, 0x50, 0x4E, 0x47, 0x00, 0x00, 0x01, 0x02]);
        var binPreview = _fs.ReadTextPreview(binPath);
        Assert.True(binPreview.Success);
        Assert.True(binPreview.IsBinary);
        Assert.Equal(string.Empty, binPreview.Content);

        // 7. Missing file
        var missingPreview = _fs.ReadTextPreview(Path.Combine(_tempRoot, "missing.txt"));
        Assert.False(missingPreview.Success);
        Assert.False(string.IsNullOrWhiteSpace(missingPreview.ErrorMessage));
    }

    [Fact]
    public void CreateRenameDelete_AndRootGuard_WorkCorrectly()
    {
        // Create folder & file
        var folder = _fs.CreateFolder(_tempRoot, "Work");
        Assert.True(folder.IsDirectory);
        Assert.True(Directory.Exists(folder.FullPath));

        var file = _fs.CreateTextFile(folder.FullPath, "config.json", "{\"ok\":true}");
        Assert.False(file.IsDirectory);
        Assert.True(file.IsJsonFile);
        Assert.True(File.Exists(file.FullPath));

        // Duplicate creation throws IOException
        Assert.Throws<IOException>(() => _fs.CreateFolder(_tempRoot, "Work"));
        Assert.Throws<IOException>(() => _fs.CreateTextFile(folder.FullPath, "config.json"));

        // Invalid names rejected
        Assert.Throws<ArgumentException>(() => _fs.CreateFolder(_tempRoot, ".."));
        Assert.Throws<ArgumentException>(() => _fs.CreateTextFile(_tempRoot, "bad/name.txt"));
        Assert.Throws<ArgumentException>(() => _fs.CreateTextFile(_tempRoot, "   "));

        // Case-only rename on Windows
        var caseRenamed = _fs.Rename(file.FullPath, "Config.JSON");
        Assert.Equal("Config.JSON", caseRenamed.Name);
        Assert.True(File.Exists(caseRenamed.FullPath));

        // Regular rename
        var renamed = _fs.Rename(caseRenamed.FullPath, "settings.json");
        Assert.Equal("settings.json", renamed.Name);
        Assert.True(File.Exists(renamed.FullPath));

        // Root drive guard on Rename and Delete
        Assert.Throws<InvalidOperationException>(() => _fs.Rename(@"C:\", "NewC"));
        Assert.Throws<InvalidOperationException>(() => _fs.Delete(@"C:\"));
        Assert.Throws<InvalidOperationException>(() => _fs.Delete("C:"));

        // Delete file and recursive folder
        _fs.Delete(renamed.FullPath);
        Assert.False(File.Exists(renamed.FullPath));

        _fs.CreateTextFile(folder.FullPath, "nested.txt", "bye");
        _fs.Delete(folder.FullPath, recursive: true);
        Assert.False(Directory.Exists(folder.FullPath));

        // Deleting nonexistent path throws FileNotFoundException
        Assert.Throws<FileNotFoundException>(() => _fs.Delete(folder.FullPath));
    }

    [Fact]
    public void Breadcrumbs_ParentDirectory_ImageDetection_AndFormatting_WorkCorrectly()
    {
        // Breadcrumbs
        var crumbs = _fs.BuildBreadcrumbs(@"C:/projects/WinUIToolbox/src\");
        Assert.Equal(4, crumbs.Count);
        Assert.Equal(@"C:\", crumbs[0].Name);
        Assert.Equal(@"C:\", crumbs[0].FullPath);
        Assert.Equal("projects", crumbs[1].Name);
        Assert.Equal(@"C:\projects", crumbs[1].FullPath);
        Assert.Equal("WinUIToolbox", crumbs[2].Name);
        Assert.Equal(@"C:\projects\WinUIToolbox", crumbs[2].FullPath);
        Assert.Equal("src", crumbs[3].Name);
        Assert.Equal(@"C:\projects\WinUIToolbox\src", crumbs[3].FullPath);

        var rootCrumbs = _fs.BuildBreadcrumbs(@"C:\");
        Assert.Single(rootCrumbs);
        Assert.Equal(@"C:\", rootCrumbs[0].FullPath);

        Assert.Empty(_fs.BuildBreadcrumbs(" "));

        // Parent directory
        Assert.Null(_fs.GetParentDirectory(@"C:\"));
        Assert.Equal(@"C:\", _fs.GetParentDirectory(@"C:\projects"));

        // Image extension detection
        foreach (var ext in new[] { ".png", ".JPG", "jpeg", ".bmp", ".gif", ".webp" })
        {
            Assert.True(FileSystemService.IsImageExtension(ext), $"Expected {ext} to be detected as image.");
        }
        Assert.True(FileSystemService.IsImageFile(@"C:\photos\pic.WEBP"));
        Assert.False(FileSystemService.IsImageExtension(".json"));
        Assert.False(FileSystemService.IsImageFile(@"C:\docs\readme.md"));

        // Size formatting
        Assert.Equal("0 B", FileEntryItem.FormatSize(0));
        Assert.Equal("512 B", FileEntryItem.FormatSize(512));
        Assert.Equal("1 KB", FileEntryItem.FormatSize(1024));
        Assert.Equal("1.5 MB", FileEntryItem.FormatSize(1536 * 1024));
    }

    [Fact]
    public void NavigationHistory_TracksBackForwardDeduplicationAndTruncation()
    {
        var history = new NavigationHistory();
        Assert.Null(history.CurrentPath);
        Assert.False(history.CanGoBack);
        Assert.False(history.CanGoForward);
        Assert.Null(history.GoBack());
        Assert.Null(history.GoForward());

        history.Navigate(@"C:\projects");
        history.Navigate(@"c:\PROJECTS\"); // case-insensitive & trailing-slash deduplication
        Assert.Equal(1, history.Count);
        Assert.False(history.CanGoBack);

        history.Navigate(@"C:\projects\WinUIToolbox");
        history.Navigate(@"C:\projects\WinUIToolbox\src");
        Assert.Equal(3, history.Count);
        Assert.True(history.CanGoBack);
        Assert.False(history.CanGoForward);

        Assert.Equal(@"C:\projects\WinUIToolbox", history.GoBack());
        Assert.True(history.CanGoBack);
        Assert.True(history.CanGoForward);

        // Navigating to a new branch truncates forward history
        history.Navigate(@"C:\projects\WinUIToolbox\tests");
        Assert.Equal(3, history.Count);
        Assert.False(history.CanGoForward);
        Assert.Equal(@"C:\projects\WinUIToolbox\tests", history.CurrentPath);

        Assert.Equal(@"C:\projects\WinUIToolbox", history.GoBack());
        Assert.Equal(@"C:\projects\WinUIToolbox\tests", history.GoForward());

        history.Clear();
        Assert.Equal(0, history.Count);
        Assert.Null(history.CurrentPath);

        Assert.Throws<ArgumentException>(() => history.Navigate("  "));
    }
}
