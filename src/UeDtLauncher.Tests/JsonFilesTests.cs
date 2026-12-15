using System.Runtime.InteropServices;
using System.Text.Json;
using Xunit;

namespace UeDtLauncher.Tests;

public class JsonFilesTests
{
    [Fact]
    public async Task WriteAsync_ReplacesExistingJsonAndLeavesNoTempFile()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "state.json");
        await File.WriteAllTextAsync(path, """{"version":"old"}""");

        await JsonFiles.WriteAsync(path, new InstallState { Version = "new" });

        var state = await JsonFiles.ReadAsync<InstallState>(path);
        Assert.Equal("new", state.Version);
        Assert.Empty(Directory.EnumerateFiles(temp.Path, "*.tmp"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WindowsReplacementHonorsTheReadersDeleteSharing(bool shareDelete)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "state.json");
        await JsonFiles.WriteAsync(path, new InstallState { Version = "old" });
        using (var reader = File.Open(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | (shareDelete ? FileShare.Delete : FileShare.None)))
        {
            if (shareDelete)
                await JsonFiles.WriteAsync(path, new InstallState { Version = "new" });
            else
                await Assert.ThrowsAnyAsync<IOException>(() => JsonFiles.WriteAsync(path, new InstallState { Version = "new" }));
            Assert.Equal("old", (await JsonSerializer.DeserializeAsync<InstallState>(reader, JsonFiles.Options))?.Version);
        }
        Assert.Equal(shareDelete ? "new" : "old", (await JsonFiles.ReadAsync<InstallState>(path)).Version);
        Assert.Empty(Directory.EnumerateFiles(temp.Path, "*.tmp"));
    }

    [Fact]
    public async Task WindowsReplacementPreservesReadOnlyDestination()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "state.json");
        const string original = """{"version":"old"}""";
        await File.WriteAllTextAsync(path, original);
        File.SetAttributes(path, FileAttributes.ReadOnly);
        try
        {
            using var reader = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var error = await Record.ExceptionAsync(() => JsonFiles.WriteAsync(path, new InstallState { Version = "new" }));
            Assert.True(error is IOException or UnauthorizedAccessException, error?.ToString());
            Assert.Equal(original, await File.ReadAllTextAsync(path));
            Assert.True(File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly));
            Assert.Empty(Directory.EnumerateFiles(temp.Path, "*.tmp"));
        }
        finally { File.SetAttributes(path, FileAttributes.Normal); }
    }

    [Fact]
    public async Task WindowsReplacementDoesNotWriteThroughDestinationLink()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var temp = new TempDirectory();
        var target = Path.Combine(temp.Path, "original.json");
        var path = Path.Combine(temp.Path, "alias.json");
        const string original = """{"version":"old"}""";
        await File.WriteAllTextAsync(target, original);
        var symbolic = true;
        try { File.CreateSymbolicLink(path, target); }
        catch (IOException error) when ((error.HResult & 0xffff) == 1314)
        {
            symbolic = false;
            Assert.True(CreateHardLink(path, target, IntPtr.Zero), $"CreateHardLink failed: {Marshal.GetLastPInvokeError()}");
        }

        using var reader = File.Open(target, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        var errorWriting = await Record.ExceptionAsync(() => JsonFiles.WriteAsync(path, new InstallState { Version = "new" }));
        if (!symbolic) Assert.Null(errorWriting);
        if (errorWriting is null)
        {
            Assert.False(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint));
            Assert.Equal("new", (await JsonFiles.ReadAsync<InstallState>(path)).Version);
        }
        else
        {
            Assert.True(errorWriting is IOException or UnauthorizedAccessException, errorWriting.ToString());
            Assert.True(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint));
        }
        Assert.Equal(original, await File.ReadAllTextAsync(target));
        Assert.Empty(Directory.EnumerateFiles(temp.Path, "*.tmp"));
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string path, string target, IntPtr reserved);

    [Fact]
    public async Task WriteAsync_SerializationFailurePreservesExistingJson()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "state.json");
        var original = """{"version":"old"}""";
        await File.WriteAllTextAsync(path, original);
        var cyclic = new CyclicValue();
        cyclic.Self = cyclic;

        await Assert.ThrowsAsync<JsonException>(() => JsonFiles.WriteAsync(path, cyclic));

        Assert.Equal(original, await File.ReadAllTextAsync(path));
        Assert.Empty(Directory.EnumerateFiles(temp.Path, "*.tmp"));
    }

    [Fact]
    public async Task WriteAsync_CancellationPreservesExistingJson()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "state.json");
        var original = """{"version":"old"}""";
        await File.WriteAllTextAsync(path, original);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            JsonFiles.WriteAsync(path, new InstallState { Version = "new" }, cancellation.Token));

        Assert.Equal(original, await File.ReadAllTextAsync(path));
        Assert.Empty(Directory.EnumerateFiles(temp.Path, "*.tmp"));
    }

    private sealed class CyclicValue
    {
        public CyclicValue? Self { get; set; }
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "uedt-json-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true);
        }
    }
}
