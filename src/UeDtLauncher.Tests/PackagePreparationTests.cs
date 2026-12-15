using System.IO.Compression;
using System.Net.Http;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text.Json;
using Xunit;

namespace UeDtLauncher.Tests;

[Collection("CLI output review")]
public sealed class PackagePreparationTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("uedt-pack-test-").FullName;

    [Fact]
    public async Task IdenticalZipFilesIncludingUnrealBinaryAreWrittenOnce()
    {
        var binary = "Windows/Demo/Binaries/Win64/Demo-Win64-Shipping.exe";
        var source = Archive(("Windows/Demo.exe", "launcher"), (binary, "fixture"),
            (binary.Replace('/', '\\'), "fixture"), ("Windows/한글 폴더/data.txt", "data"),
            ("Windows/한글 폴더/data.txt", "data"));
        var result = Path.Combine(root, "normalized.zip");
        var release = new ReleaseSidecar { ProjectId = "demo", Version = "1.2.3" };
        var plan = await PublishPackageArchive.PrepareAsync(source, release, result,
            new PublishPackageArchive.Detection(null, null, null, null, false));
        Assert.Equal(3, plan.Files);
        Assert.Contains(plan.DuplicateFiles, entry => entry.Path == binary && entry.Count == 2);
        using var archive = ZipFile.OpenRead(result);
        Assert.Single(archive.Entries, entry => entry.FullName == binary);
        Assert.Single(archive.Entries, entry => entry.FullName == "Windows/한글 폴더/data.txt");
    }

    [Theory]
    [InlineData("Windows/Data.txt", "different")]
    [InlineData("Windows/data.txt", "same")]
    [InlineData("Windows/Data.txt/other", "same")]
    public async Task ConflictingPathsFailBeforeAnOutputExists(string second, string contents)
    {
        var source = Archive(("Windows/Demo.exe", "fixture"), ("Windows/Data.txt", "same"), (second, contents));
        var result = Path.Combine(root, "normalized.zip");
        var release = new ReleaseSidecar { ProjectId = "demo", Version = "1.2.3", EntryPoint = "Demo.exe" };
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => PublishPackageArchive.PrepareAsync(source, release, result));
        Assert.Contains("Windows/Data.txt", error.Message);
        Assert.Contains(second, error.Message);
        Assert.False(File.Exists(result));
    }

    [Fact]
    public async Task EqualLengthAndCrcCannotHideDifferentContent()
    {
        var source = Archive(("Windows/Demo.exe", "fixture"), ("Windows/file", "ad69f488b992c7369cc3f389"),
            ("Windows/file", "fce55202f11f5d143933c0b4"));
        using (var zip = ZipFile.OpenRead(source))
        {
            Assert.Equal(zip.Entries[1].Length, zip.Entries[2].Length);
            Assert.Equal(zip.Entries[1].Crc32, zip.Entries[2].Crc32);
        }
        var release = new ReleaseSidecar { ProjectId = "demo", Version = "1.2.3", EntryPoint = "Demo.exe" };
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => PublishPackageArchive.PrepareAsync(source, release, null));
        Assert.Contains("압축을 푼 내용이 다릅니다.", error.Message);
    }

    [Fact]
    public async Task LinuxKeepsFilesThatDifferInCase()
    {
        var source = Archive(("Linux/demo.sh", "entry"), ("Linux/Data.txt", "one"), ("Linux/data.txt", "two"));
        var result = Path.Combine(root, "normalized.zip");
        var release = new ReleaseSidecar { ProjectId = "demo", Version = "1.2.3", EntryPoint = "demo.sh", Platform = "linux-x64" };
        var plan = await PublishPackageArchive.PrepareAsync(source, release, result);
        Assert.Equal(3, plan.Files);
        Assert.Empty(plan.DuplicateFiles);
    }

    [Fact]
    public async Task ZipLinkCannotReplaceAnIdenticallyNamedFile()
    {
        var source = Archive(("Windows/Demo.exe", "entry"), ("Windows/item", "data"));
        using (var zip = ZipFile.Open(source, ZipArchiveMode.Update))
            zip.CreateEntry("Windows/item").ExternalAttributes = unchecked((int)0xA0000000);
        var release = new ReleaseSidecar { ProjectId = "demo", Version = "1.2.3", EntryPoint = "Demo.exe" };
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => PublishPackageArchive.PrepareAsync(source, release, null));
        Assert.Contains("Windows/item", error.Message);
    }

    [Fact]
    public void PackNamesCheckTheLongerSidecarName()
    {
        var release = new ReleaseSidecar { ProjectId = new string('a', 128), Version = new string('0', 101) };
        Assert.Equal(255, (Program.PackStem(release) + ".release.json").Length);
        release.Version += "0";
        Assert.Throws<InvalidDataException>(() => Program.PackStem(release));
    }

    [Theory]
    [InlineData(217, false)]
    [InlineData(218, true)]
    [InlineData(255, false)]
    [InlineData(255, true)]
    public async Task PackPublishesBothFilesAtTheNameBoundary(int sidecarLength, bool useZip)
    {
        var parent = Directory.CreateDirectory(Path.Combine(root, "DT 시험", "임시")).FullName;
        const string binary = "Demo/Binaries/Win64/Demo-Win64-Shipping.exe";
        var source = Path.Combine(parent, useZip ? "Windows_1207_2.zip" : "Windows 1207");
        if (useZip)
        {
            using var zip = ZipFile.Open(source, ZipArchiveMode.Create);
            foreach (var name in new[] { "Demo.exe", binary, binary })
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write("fixture");
            }
        }
        else
        {
            var binaryPath = Path.Combine(source, binary);
            Directory.CreateDirectory(Path.GetDirectoryName(binaryPath)!);
            await File.WriteAllTextAsync(binaryPath, "fixture");
            await File.WriteAllTextAsync(Path.Combine(source, "Demo.exe"), "fixture");
        }

        var project = new string('a', 128);
        var version = new string('0', sidecarLength - 154);
        var profile = Path.Combine(root, "project.json");
        await JsonFiles.WriteAsync(profile, new UploadProjectProfile { ProjectId = project, DisplayName = "DT 시험" });
        var preferences = Path.Combine(root, "preferences");
        var originalPreferences = Environment.GetEnvironmentVariable("UE_DT_UI_PREFERENCES_DIR");
        var oldError = Console.Error;
        var oldOutput = Console.Out;
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var input = new Queue<string>([version, ""]);
        try
        {
            Environment.SetEnvironmentVariable("UE_DT_UI_PREFERENCES_DIR", preferences);
            Console.SetError(stderr);
            Console.SetOut(stdout);
            Assert.Equal(0, await Program.PackInteractiveAsync(source, profile, null,
                _ => Task.FromResult(input.Dequeue()), default));
        }
        finally
        {
            Console.SetOut(oldOutput);
            Console.SetError(oldError);
            Environment.SetEnvironmentVariable("UE_DT_UI_PREFERENCES_DIR", originalPreferences);
        }

        using var receipt = JsonDocument.Parse(stdout.ToString());
        var destination = receipt.RootElement.GetProperty("outputDirectory").GetString()!;
        var sidecar = Path.Combine(destination, receipt.RootElement.GetProperty("sidecarFile").GetString()!);
        var release = await SidecarPackageValidator.ReadAsync(sidecar);
        var package = Path.Combine(destination, release.PackageFile);
        Assert.Equal(sidecarLength, Path.GetFileName(sidecar).Length);
        Assert.Equal(release.PackageSize, new FileInfo(package).Length);
        Assert.Equal(release.PackageSha256, await Hashing.Sha256FileAsync(package));
        Assert.Equal(2, Directory.GetFiles(destination).Length);
        Assert.Contains(source, stderr.ToString());
        using var produced = ZipFile.OpenRead(package);
        Assert.Single(produced.Entries, entry => entry.FullName == "Windows/" + binary);
        if (useZip) Assert.Contains("2개 → 1개", stderr.ToString());
    }

    [Fact]
    public void WindowsEntryKeepsAnExistingUserFileAndUsesAsciiCrLf()
    {
        File.WriteAllText(Path.Combine(root, "UeDtLauncher.exe"), "");
        WindowsPackEntry.TryInstall(root);
        var target = Path.Combine(root, WindowsPackEntry.FileName);
        var bytes = File.ReadAllBytes(target);
        Assert.All(bytes, value => Assert.InRange(value, (byte)1, (byte)127));
        var ascii = System.Text.Encoding.ASCII.GetString(bytes);
        Assert.DoesNotContain('\n', ascii.Replace("\r\n", ""));
        Assert.Contains("DisableDelayedExpansion", ascii);
        File.WriteAllText(target, "user file");
        WindowsPackEntry.TryInstall(root);
        Assert.Equal("user file", File.ReadAllText(target));
    }

    [Theory]
    [InlineData("prepare-package", 1)]
    [InlineData("release-metadata", 1)]
    [InlineData("publish-package", 1)]
    [InlineData("upload", 2)]
    public async Task CommandsExplainInvalidZipAsPackagingInput(string command, int expectedExit)
    {
        var input = Path.Combine(root, "bad.zip");
        await File.WriteAllTextAsync(input, "invalid archive");
        using var output = new StringWriter();
        var previous = Console.Error;
        try
        {
            Console.SetError(output);
            string[] options = command switch
            {
                "release-metadata" => ["--zip", input, "--entry-point", "Demo.exe", "--platform", "windows-x64"],
                "upload" => ["--zip", input, "--entry-point", "Demo.exe", "--platform", "windows-x64",
                    "--server", "synthetic@server.invalid", "--remote-incoming", "/incoming", "--dry-run"],
                _ => ["--source", input, "--dry-run"]
            };
            Assert.Equal(expectedExit, await Program.MainAsync([command, "--project-id", "demo", "--version", "1.2.3", .. options]));
        }
        finally { Console.SetError(previous); }
        Assert.Contains("[package-input-invalid]", output.ToString());
        Assert.Contains("bad.zip", output.ToString());
    }

    [Fact]
    public void SecurityGuidanceStillUsesIntegrityFailure()
    {
        foreach (var error in new Exception[] { new InvalidDataException(), new CryptographicException(),
                     new HttpRequestException("TLS", new AuthenticationException()) })
        {
            using var output = new StringWriter();
            CliErrors.Write(output, error);
            Assert.Contains("[integrity-failed] 업데이트 보안 검증에 실패했습니다.", output.ToString());
            Assert.Contains("공개키와 배포 파일 확인", output.ToString());
        }
    }

    private string Archive(params (string Name, string Contents)[] files)
    {
        var source = Path.Combine(root, "UE 원본.zip");
        using var archive = ZipFile.Open(source, ZipArchiveMode.Create);
        foreach (var (name, contents) in files)
        {
            using var writer = new StreamWriter(archive.CreateEntry(name).Open());
            writer.Write(contents);
        }
        return source;
    }

    public void Dispose() => Directory.Delete(root, recursive: true);
}
