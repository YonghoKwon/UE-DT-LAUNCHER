using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using UeDtLauncher.Distribution.Authority;

namespace UeDtLauncher.Distribution;

// Observations are advisory and stay outside the credential authority and backups.
internal sealed record ClientContact(DateTimeOffset AtUtc, string? LauncherVersion);

internal sealed class ClientContacts(string root)
{
    private const string DirectoryName = "client-contacts";
    private const string LauncherAgent = "UE-DT-Launcher/";
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(10);
    private readonly ConcurrentDictionary<string, ClientContact> observed = new(StringComparer.Ordinal);

    internal void Record(string id, string userAgent)
    {
        var version = ParseVersion(userAgent);
        var now = DateTimeOffset.UtcNow;
        var next = new ClientContact(now, version);
        if (observed.TryGetValue(id, out var previous))
        {
            if (previous.AtUtc >= now || now - previous.AtUtc < Interval ||
                !observed.TryUpdate(id, next, previous)) return;
        }
        else if (!observed.TryAdd(id, next)) return;

        try
        {
            var path = SafePath.ResolveInsideChecked(root, DirectoryName);
            if (OperatingSystem.IsLinux()) Directory.CreateDirectory(path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            else Directory.CreateDirectory(path);
            using var folder = EnrollmentDirectory.Open(path);
            RequireOwnerDirectory(folder);
            var target = folder.Entry(FileName(id));
            var temporary = folder.Entry(Guid.NewGuid().ToString("N") + ".tmp");
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (OperatingSystem.IsLinux()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            var created = false;
            try
            {
                using (var stream = new FileStream(temporary, options))
                {
                    created = true;
                    JsonSerializer.Serialize(stream, next, JsonFiles.Options);
                }
                File.Move(temporary, target, overwrite: true);
                created = false;
            }
            finally { if (created) File.Delete(temporary); }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        { /* A missing diagnostic must never change the catalog response. */ }
    }

    internal static ClientContact? Read(string root, string id)
    {
        var path = Path.Combine(root, DirectoryName);
        var name = FileName(id);
        if (!File.Exists(Path.Combine(path, name))) return null;
        try
        {
            using var folder = EnrollmentDirectory.Open(path);
            RequireOwnerDirectory(folder);
            using var stream = folder.OpenFile(name);
            if (stream.Length is <= 0 or > 512) return null;
            var bytes = new byte[(int)stream.Length];
            stream.ReadExactly(bytes);
            var value = JsonSerializer.Deserialize<ClientContact>(bytes, JsonFiles.Options);
            return value is { AtUtc: var time } && time != default
                ? value with { LauncherVersion = ParseVersion(LauncherAgent + value.LauncherVersion) } : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        { return null; }
    }

    private static string FileName(string id) => AuthorityDocuments.Hash(Encoding.UTF8.GetBytes(id)) + ".json";

    private static void RequireOwnerDirectory(EnrollmentDirectory directory)
    {
        if (!OperatingSystem.IsLinux()) return;
        var info = LinuxFileAccess.Inspect(directory.Handle);
        if (info.Uid != AuthorityDisk.EffectiveUserId() || (info.Mode & 0x12) != 0)
            throw new IOException("Client contacts require an operator-owned directory.");
    }

    private static string? ParseVersion(string userAgent)
    {
        if (userAgent.Length > 80 || !userAgent.StartsWith(LauncherAgent, StringComparison.Ordinal)) return null;
        return Version.TryParse(userAgent.AsSpan(LauncherAgent.Length), out var version) && version.Build >= 0
            ? version.ToString() : null;
    }
}
