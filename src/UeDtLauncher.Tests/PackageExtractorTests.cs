using System.IO.Compression;
using Xunit;

namespace UeDtLauncher.Tests;

public class PackageExtractorTests : IDisposable
{
    private readonly string _workDir;

    public PackageExtractorTests()
    {
        _workDir = Path.Combine(Path.GetTempPath(), "uedt-extract-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_workDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_workDir)) Directory.Delete(_workDir, recursive: true);
    }

    [Fact]
    public async Task ExtractAsync_Zip_ExtractsNestedEntries()
    {
        var archivePath = Path.Combine(_workDir, "good.zip");
        using (var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("sub/dir/file.txt");
            await using var stream = entry.Open();
            await using var writer = new StreamWriter(stream);
            await writer.WriteAsync("hello");
        }

        var destination = Path.Combine(_workDir, "out");
        await PackageExtractor.ExtractAsync(archivePath, destination, "zip");

        Assert.Equal("hello", await File.ReadAllTextAsync(Path.Combine(destination, "sub", "dir", "file.txt")));
    }

    [Fact]
    public async Task ExtractAsync_Zip_FollowsHostPathCasing()
    {
        var archivePath = Path.Combine(_workDir, "case.zip");
        using (var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create))
        {
            archive.CreateEntry("Data/file.txt");
            archive.CreateEntry("data/file.txt");
        }

        var destination = Path.Combine(_workDir, "out");
        if (OperatingSystem.IsWindows())
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => PackageExtractor.ExtractAsync(archivePath, destination, "zip"));
            Assert.False(Directory.Exists(destination));
        }
        else
        {
            await PackageExtractor.ExtractAsync(archivePath, destination, "zip");
            Assert.Equal(2, Directory.GetFiles(destination, "file.txt", SearchOption.AllDirectories).Length);
        }
    }

    [Fact]
    public async Task ExtractAsync_Zip_RejectsTraversalEntries()
    {
        var archivePath = Path.Combine(_workDir, "evil.zip");
        using (var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("../evil.txt");
            await using var stream = entry.Open();
            await using var writer = new StreamWriter(stream);
            await writer.WriteAsync("escape");
        }

        var destination = Path.Combine(_workDir, "out");
        await Assert.ThrowsAsync<InvalidOperationException>(() => PackageExtractor.ExtractAsync(archivePath, destination, "zip"));
        Assert.False(File.Exists(Path.Combine(_workDir, "evil.txt")));
    }

    [Fact]
    public async Task ExtractAsync_UnknownFormat_Throws()
    {
        var archivePath = Path.Combine(_workDir, "file.rar");
        await File.WriteAllTextAsync(archivePath, "not an archive");
        await Assert.ThrowsAsync<NotSupportedException>(() => PackageExtractor.ExtractAsync(archivePath, Path.Combine(_workDir, "out"), null));
    }

    [Theory]
    [InlineData(1, 100)]
    [InlineData(2, 8)]
    public async Task ExtractAsync_Zip_ValidatesLimitsBeforeCreatingOutput(int maxEntries, long maxBytes)
    {
        var archivePath = Path.Combine(_workDir, "assets.zip");
        using (var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create))
        {
            foreach (var name in new[] { "first.txt", "second.txt" })
            {
                await using var stream = archive.CreateEntry(name).Open();
                await stream.WriteAsync("data!"u8.ToArray());
            }
        }

        var destination = Path.Combine(_workDir, "out");
        await Assert.ThrowsAsync<InvalidDataException>(() => PackageExtractor.ExtractAsync(archivePath, destination,
            "zip", null, new ZipIntakeLimits(MaxExpandedBytes: maxBytes, MaxFiles: maxEntries), null, default));
        Assert.False(Directory.Exists(destination));
    }

    [Fact]
    public async Task ExtractAsync_SevenZip_RequiresExplicitConfiguration()
    {
        var archivePath = Path.Combine(_workDir, "archive.7z");
        await File.WriteAllBytesAsync(archivePath, []);
        var destination = Path.Combine(_workDir, "out");
        await Assert.ThrowsAsync<NotSupportedException>(() => PackageExtractor.ExtractAsync(archivePath, destination, null));
        Assert.Throws<InvalidOperationException>(() => PackageExtractor.Find7ZipTool("7z"));
        Assert.False(Directory.Exists(destination));
    }

    [Theory]
    [InlineData("Path = data.txt\nSize = 11\n")]
    [InlineData("Path = first.txt\nSize = 1\n\nPath = second.txt\nSize = 1\n")]
    [InlineData("Path = alias\nSize = 0\nAttributes = L\n")]
    public async Task Read7ZipListingAsync_RejectsEntriesOutsideIntakePolicy(string listing)
    {
        using var input = new StringReader(listing);
        await Assert.ThrowsAsync<InvalidDataException>(() => PackageExtractor.Read7ZipListingAsync(input,
            new PackagePathTree(SafePath.FileSystemComparer, rejectDirectoryAliases: true), [],
            new ZipIntakeLimits(MaxExpandedBytes: 10, MaxFiles: 1), default));
    }
}
