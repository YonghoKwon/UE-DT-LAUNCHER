using System.Net;
using System.Net.Sockets;
using Xunit;

namespace UeDtLauncher.Tests;

public class LauncherEngineValidationTests
{
    private static LauncherManifest Manifest(params ManifestFile[] files)
    {
        return new LauncherManifest
        {
            EntryPoint = "game.exe",
            Files = files.ToList()
        };
    }

    private static ManifestFile FileEntry(string path, string? sha256 = null, long size = 1)
    {
        return new ManifestFile { Path = path, Sha256 = sha256 ?? new string('a', 64), Size = size };
    }

    [Fact]
    public void ValidateManifest_AcceptsWellFormedManifest()
    {
        LauncherEngine.ValidateManifest(Manifest(FileEntry("game.exe"), FileEntry("data/content.pak")));
    }

    [Fact]
    public void ValidateManifest_AppliesCombinedDownloadBudgetToConfiguredPackages()
    {
        var manifest = Manifest(FileEntry("game.exe", size: 3));
        var config = new LauncherConfig
        {
            SchemaVersion = 2,
            Security = new() { MaxSingleFileBytes = 5, MaxTotalDownloadBytes = 8 },
            Packages = { new() { Id = "assets", Size = 5, Sha256 = new string('a', 64), Url = "https://updates.example.com/assets.zip" } }
        };

        LauncherEngine.ValidateManifest(manifest, config);
        config.Security.MaxTotalDownloadBytes = 7;
        Assert.Throws<InvalidDataException>(() => LauncherEngine.ValidateManifest(manifest, config));
        config.Security.MaxTotalDownloadBytes = 8;
        config.Security.MaxSingleFileBytes = 4;
        Assert.Throws<InvalidDataException>(() => LauncherEngine.ValidateManifest(manifest, config));
    }

    [Theory]
    [InlineData("http://updates.example.com/assets.zip")]
    [InlineData("https://downloads.example.com/assets.zip")]
    [InlineData("assets.zip")]
    public void ValidateManifest_RejectsPackageUrlsOutsideClientPolicy(string url)
    {
        var config = new LauncherConfig
        {
            SchemaVersion = 2,
            Security = new() { AllowedDownloadHosts = { "updates.example.com" } },
            Packages = { new() { Id = "assets", Size = 1, Sha256 = new string('a', 64), Url = url } }
        };
        Assert.Throws<InvalidOperationException>(() => LauncherEngine.ValidateManifest(Manifest(FileEntry("game.exe")), config));
    }

    [Fact]
    public void ValidateManifest_RejectsDuplicatePaths()
    {
        var manifest = Manifest(FileEntry("game.exe"), FileEntry("game.exe"));
        Assert.Throws<InvalidOperationException>(() => LauncherEngine.ValidateManifest(manifest));
    }

    [Fact]
    public void ValidateManifest_RejectsCanonicalDuplicatePaths()
    {
        var manifest = Manifest(FileEntry("game.exe"), FileEntry("data/../game.exe"));
        Assert.Throws<InvalidOperationException>(() => LauncherEngine.ValidateManifest(manifest));
    }

    [Fact]
    public void ValidateManifest_CaseDistinctPathsFollowFileSystemSemantics()
    {
        var manifest = Manifest(FileEntry("game.exe"), FileEntry("GAME.EXE"));

        if (OperatingSystem.IsWindows())
        {
            Assert.Throws<InvalidOperationException>(() => LauncherEngine.ValidateManifest(manifest));
        }
        else
        {
            LauncherEngine.ValidateManifest(manifest);
        }
    }

    [Fact]
    public void ValidateManifest_EntryPointCaseFollowsFileSystemSemantics()
    {
        var manifest = new LauncherManifest
        {
            EntryPoint = "GAME.EXE",
            Files = { FileEntry("game.exe") }
        };

        if (OperatingSystem.IsWindows())
        {
            LauncherEngine.ValidateManifest(manifest);
        }
        else
        {
            Assert.Throws<InvalidOperationException>(() => LauncherEngine.ValidateManifest(manifest));
        }
    }

    [Fact]
    public void ValidateManifest_RejectsEntryPointMissingFromFiles()
    {
        var manifest = Manifest(FileEntry("other.exe"));
        Assert.Throws<InvalidOperationException>(() => LauncherEngine.ValidateManifest(manifest));
    }

    [Theory]
    [InlineData("zz")]
    [InlineData("not-a-hash")]
    [InlineData("abc123")]
    public void ValidateManifest_RejectsMalformedSha256(string sha)
    {
        var manifest = Manifest(FileEntry("game.exe", sha256: sha));
        Assert.Throws<InvalidOperationException>(() => LauncherEngine.ValidateManifest(manifest));
    }

    [Fact]
    public void ValidateManifest_RejectsNegativeSize()
    {
        var manifest = Manifest(FileEntry("game.exe", size: -1));
        Assert.Throws<InvalidOperationException>(() => LauncherEngine.ValidateManifest(manifest));
    }

    [Fact]
    public void ValidateManifest_RejectsTraversalPath()
    {
        var manifest = Manifest(FileEntry("game.exe"), FileEntry("../evil.dll"));
        Assert.Throws<InvalidOperationException>(() => LauncherEngine.ValidateManifest(manifest));
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, true)]
    [InlineData(HttpStatusCode.BadGateway, true)]
    [InlineData(HttpStatusCode.RequestTimeout, true)]
    [InlineData(HttpStatusCode.TooManyRequests, true)]
    [InlineData(HttpStatusCode.NotFound, false)]
    [InlineData(HttpStatusCode.Forbidden, false)]
    [InlineData(HttpStatusCode.Unauthorized, false)]
    public void IsTransientDownloadError_ClassifiesHttpStatusCodes(HttpStatusCode statusCode, bool expected)
    {
        var ex = new HttpRequestException("boom", inner: null, statusCode: statusCode);
        Assert.Equal(expected, LauncherEngine.IsTransientDownloadError(ex));
    }

    [Fact]
    public void IsTransientDownloadError_TreatsNetworkLevelErrorsAsTransient()
    {
        Assert.True(LauncherEngine.IsTransientDownloadError(new HttpRequestException("connection reset")));
        Assert.True(LauncherEngine.IsTransientDownloadError(new IOException("disk hiccup")));
        Assert.True(LauncherEngine.IsTransientDownloadError(new SocketException()));
        Assert.True(LauncherEngine.IsTransientDownloadError(new TaskCanceledException()));
    }

    [Fact]
    public void IsTransientDownloadError_TreatsValidationErrorsAsFatal()
    {
        Assert.False(LauncherEngine.IsTransientDownloadError(new InvalidOperationException("bad manifest")));
        Assert.False(LauncherEngine.IsTransientDownloadError(new UnauthorizedAccessException()));
    }

    [Fact]
    public void ValidateResumeResponse_RequiresExactRangeStartAndTotal()
    {
        using var valid = new HttpResponseMessage(HttpStatusCode.PartialContent)
        {
            Content = new ByteArrayContent([1, 2, 3])
        };
        valid.Content.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(5, 9, 10);
        Assert.Null(LauncherEngine.ValidateResumeResponse(valid, existingLength: 5, expectedSize: 10));

        using var wrongStart = new HttpResponseMessage(HttpStatusCode.PartialContent)
        {
            Content = new ByteArrayContent([1, 2, 3])
        };
        wrongStart.Content.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(4, 9, 10);
        Assert.NotNull(LauncherEngine.ValidateResumeResponse(wrongStart, 5, 10));

        using var wrongTotal = new HttpResponseMessage(HttpStatusCode.PartialContent)
        {
            Content = new ByteArrayContent([1, 2, 3])
        };
        wrongTotal.Content.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(5, 10, 11);
        Assert.NotNull(LauncherEngine.ValidateResumeResponse(wrongTotal, 5, 10));
    }
}
