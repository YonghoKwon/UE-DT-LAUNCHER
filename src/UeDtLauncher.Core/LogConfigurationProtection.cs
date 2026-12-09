using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace UeDtLauncher;

internal sealed class LogConfigurationProtection
{
    internal const string Notice = "설정 파일 또는 참조 경로를 확인할 수 없어 로그 정리를 보류했습니다.";
    internal const string RegistrationFileName = "company-enrollment.json";
    private readonly HashSet<WindowsPathLease.FileIdentity> _identities = [];

    internal bool Contains(WindowsPathLease.FileIdentity identity) => _identities.Contains(identity);

    internal static LogConfigurationProtection? Read(string? configPath, string? registrationDirectory,
        IEnumerable<string> effectivePaths, Func<string, string>? resolveRuntimePath = null)
    {
        if (string.IsNullOrWhiteSpace(configPath)) return null;
        try
        {
            var protection = new LogConfigurationProtection();
            var primary = Path.GetFullPath(configPath);
            protection.AddConfiguration(primary, optional: false, resolveRuntimePath);
            var paths = new[] { Path.GetDirectoryName(primary)!, AppContext.BaseDirectory, registrationDirectory }
                .OfType<string>().Select(directory => Path.GetFullPath(Path.Combine(directory, RegistrationFileName)))
                .Where(path => !SafePath.FileSystemComparer.Equals(path, primary)).Distinct(SafePath.FileSystemComparer);
            foreach (var path in paths) protection.AddConfiguration(path, optional: true);
            foreach (var path in effectivePaths) protection.AddPath(path);
            return protection;
        }
        catch (Exception error) when (LogFileCleanup.Inaccessible(error) || error is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private void AddConfiguration(string path, bool optional, Func<string, string>? resolveRuntimePath = null)
    {
        try
        {
            using var input = OperatingSystem.IsLinux() ? LinuxFileAccess.OpenRegularRead(LinuxFileAccess.ResolveRealPath(path)) :
                new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (input.Length > 4 * 1024 * 1024) throw new IOException("Configuration is too large to inspect safely.");
            _identities.Add(ReadIdentity(input.SafeFileHandle));
            using var reader = new StreamReader(input, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            using var document = JsonDocument.Parse(reader.ReadToEnd());
            if (document.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException("Expected a configuration object.");
            Visit(document.RootElement, Path.GetDirectoryName(path)!, resolveRuntimePath);
        }
        catch (Exception error) when (optional && IsMissing(error) && new FileInfo(path).LinkTarget is null) { }
    }

    private static bool IsMissing(Exception error) => error is FileNotFoundException or DirectoryNotFoundException ||
        error.InnerException is System.ComponentModel.Win32Exception { NativeErrorCode: 2 or 20 };

    private void Visit(JsonElement element, string directory, Func<string, string>? resolveRuntimePath)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject()) Visit(property.Value, directory, resolveRuntimePath);
                break;
            case JsonValueKind.Array:
                foreach (var value in element.EnumerateArray()) Visit(value, directory, resolveRuntimePath);
                break;
            case JsonValueKind.String:
                var reference = element.GetString()!;
                if (AsPath(reference, directory) is { } path)
                {
                    AddPath(path);
                    if (resolveRuntimePath is not null && AsPath(reference, directory, resolveRuntimePath) is { } runtimePath &&
                        !SafePath.FileSystemComparer.Equals(path, runtimePath))
                        AddPath(runtimePath);
                }
                break;
        }
    }

    private static string? AsPath(string value, string directory, Func<string, string>? resolver = null)
    {
        if (string.IsNullOrWhiteSpace(value) || value.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return null;
        if (!Path.IsPathFullyQualified(value) &&
            (value.Contains("://", StringComparison.Ordinal) || value.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) &&
            Uri.TryCreate(value, UriKind.Absolute, out var uri))
        {
            if (!uri.IsFile) return null;
            value = uri.LocalPath;
        }
        try { return resolver is null ? Path.GetFullPath(value, directory) : resolver(value); }
        catch (ArgumentException) { return null; }
        catch (NotSupportedException) { return null; }
    }

    private void AddPath(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            // A remote reference cannot be compared locally without contacting its server.
            if (path.StartsWith(@"\\", StringComparison.Ordinal)) throw new IOException("Remote path identity is unavailable.");
            if (WindowsPathLease.InspectPathIdentity(path) is { } identity) _identities.Add(identity);
        }
        else if (OperatingSystem.IsLinux())
        {
            if (LinuxFileAccess.InspectPathIdentity(path) is { } identity)
                _identities.Add(new(identity.Device, identity.Inode, 0));
        }
    }

    private static WindowsPathLease.FileIdentity ReadIdentity(SafeFileHandle file)
    {
        if (OperatingSystem.IsWindows()) return WindowsPathLease.ReadIdentity(file);
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        var identity = LinuxFileAccess.Inspect(file);
        return new(identity.Device, identity.Inode, 0);
    }
}
