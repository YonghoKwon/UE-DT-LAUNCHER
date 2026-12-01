using System.IO.Compression;
using UeDtLauncher.Distribution;
using Xunit;

namespace UeDtLauncher.Tests;

public sealed class UnrealPackageBuildTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("uedt-build-tests-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, true)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    [InlineData(false, false, false)]
    public async Task DetectsPackageShapeAndNormalizesRoot(bool windows, bool shipping, bool wrapped)
    {
        var platform = windows ? "Windows" : "Linux";
        var entry = windows ? "Demo.exe" : "Demo.sh";
        var binary = "Demo/Binaries/" + (windows
            ? "Win64/" + (shipping ? "Demo-Win64-Shipping.exe" : "Demo.exe")
            : "Linux/" + (shipping ? "Demo-Linux-Shipping" : "Demo"));
        var prefix = wrapped ? "Wrapped/" : "";
        var source = Zip(prefix + entry, prefix + binary);
        var destination = Path.Combine(root, "normalized.zip");
        var metadata = Metadata();
        var plan = await PublishPackageArchive.PrepareAsync(source, metadata, destination,
            new PublishPackageArchive.Detection(null, null, null, null, false));
        Assert.Equal(wrapped ? "Wrapped" : platform, plan.PayloadRoot);
        Assert.Equal(windows ? "windows-x64" : "linux-x64", plan.Platform);
        Assert.Equal(shipping ? "shipping" : "development", plan.Build);
        Assert.Equal(shipping ? ("prod", "stable") : ("dev", "beta"), (plan.Environment, plan.Channel));
        Assert.Equal(entry, plan.EntryPoint);
        Assert.Equal(binary, plan.Binary);
        Assert.Equal(windows ? [] : new[] { entry, binary }, plan.ExecutablePaths);
        using var normalized = ZipFile.OpenRead(destination);
        Assert.Equal(new[] { plan.PayloadRoot + "/" + binary, plan.PayloadRoot + "/" + entry }.Order(StringComparer.Ordinal),
            normalized.Entries.Select(item => item.FullName));
    }

    [Fact]
    public async Task RejectsMissingAndAmbiguousBinariesAndSupportsExplicitBuild()
    {
        var source = Zip("Demo.exe", "Demo/Binaries/Win64/Demo-Win64-Shipping.exe", "Demo/Binaries/Win64/Demo.exe");
        var automatic = new PublishPackageArchive.Detection(null, null, null, null, false);
        var ambiguous = await Assert.ThrowsAsync<CliArgumentException>(() => PublishPackageArchive.PrepareAsync(source, Metadata(), null, automatic));
        Assert.Contains("multiple matching binaries", ambiguous.Message);
        var empty = Zip("Demo.exe", "Demo/Binaries/Win64/Other.exe");
        var missing = await Assert.ThrowsAsync<CliArgumentException>(() => PublishPackageArchive.PrepareAsync(empty, Metadata(), null, automatic));
        Assert.Contains("No matching Unreal", missing.Message);
        var metadata = Metadata();
        var plan = await PublishPackageArchive.PrepareAsync(source, metadata, null,
            automatic with { Build = "development", Environment = "dev", Channel = "dev" });
        Assert.Equal("Demo/Binaries/Win64/Demo.exe", plan.Binary);
        Assert.Equal(("development", "dev", "dev"), (metadata.Build, metadata.Environment, metadata.Channel));
    }

    [Fact]
    public async Task SymbolPreviewMatchesBothOutputs()
    {
        var source = Zip("Demo.sh", "Demo/Binaries/Linux/Demo", "Demo/Binaries/Linux/Demo.debug", "Demo/Binaries/Linux/Demo.sym");
        var options = new PublishPackageArchive.Detection(null, null, null, null, false);
        var excluded = await PublishPackageArchive.PrepareAsync(source, Metadata(), null, options);
        var included = await PublishPackageArchive.PrepareAsync(source, Metadata(), null, options with { IncludeDebugSymbols = true });
        Assert.Equal((2, 2L, false, 2, 2L), (excluded.Files, excluded.ExpandedBytes,
            excluded.IncludesDebugSymbols, excluded.DebugSymbolFiles, excluded.DebugSymbolBytes));
        Assert.Equal((4, 4L, true), (included.Files, included.ExpandedBytes, included.IncludesDebugSymbols));
        foreach (var preview in new[] { excluded, included })
        {
            var destination = Path.Combine(root, preview.Files + ".zip");
            Assert.Equal(preview.Files, (await PublishPackageArchive.PrepareAsync(source, Metadata(), destination,
                options with { IncludeDebugSymbols = preview.IncludesDebugSymbols })).Files);
            using var archive = ZipFile.OpenRead(destination);
            Assert.Equal(preview.Files, archive.Entries.Count);
            Assert.Equal(preview.ExpandedBytes, archive.Entries.Sum(entry => entry.Length));
        }
    }

    private static ReleaseSidecar Metadata() => new() { ProjectId = "demo", DisplayName = "Demo", Version = "1.0.0" };

    private string Zip(params string[] paths)
    {
        var path = Path.Combine(root, Guid.NewGuid().ToString("N") + ".zip");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var name in paths)
        {
            using var entry = archive.CreateEntry(name).Open();
            entry.WriteByte(1);
        }
        return path;
    }
}
