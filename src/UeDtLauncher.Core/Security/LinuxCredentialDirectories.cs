using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace UeDtLauncher;

internal sealed class CredentialPathAdvice(string code, string message, string nextAction, string? localMessage = null)
    : UnauthorizedAccessException(message)
{
    internal string Code { get; } = code;
    internal string LocalMessage { get; } = localMessage ?? message;
    internal string NextAction { get; } = nextAction;

    internal static CredentialPathAdvice? From(Exception error)
    {
        for (Exception? current = error; current is not null; current = current.InnerException)
            if (current is CredentialPathAdvice advice) return advice;
        return null;
    }
}

[SupportedOSPlatform("linux")]
internal static class LinuxCredentialDirectories
{
    internal static readonly AsyncLocal<Func<IReadOnlyList<string>, bool>?> Confirm = new();
    private const uint SharedWrite = 0x12, OwnerOnly = 0x1c0, Special = 0xe00;
    private sealed record Entry(string Path, SafeFileHandle Handle, LinuxFileAccess.Identity Identity, bool Repair);

    internal static void Prepare(string credential, bool creating = false)
    {
        var confirm = Confirm.Value;
        var directory = Path.GetDirectoryName(credential)!;
        if (confirm is null || LinuxFileAccess.EffectiveUserId == 0 ||
            !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("UE_DT_AGENT_DATA_ROOT")) ||
            directory != Path.Combine(LinuxUserData.LauncherRoot(), "credentials")) return;

        var entries = new List<Entry>();
        try
        {
            Scan(directory, entries);
            var changes = entries.Where(entry => entry.Repair).ToArray();
            if (changes.Length == 0) return;
            ValidateCredential(entries, directory, Path.GetFileName(credential), creating);

            var descriptions = changes.Select(change =>
                $"{change.Path} ({Mode(change.Identity.Mode)} → {Mode(change.Identity.Mode & ~SharedWrite)})").ToArray();
            if (!confirm(descriptions))
                throw Denied(string.Join(", ", descriptions),
                    "폴더 권한을 확인한 뒤 실행하세요. chmod go-w -- " +
                    string.Join(" ", changes.Select(change => ShellQuote(change.Path))));
            foreach (var change in changes)
            {
                var current = new List<Entry>();
                try
                {
                    Scan(directory, current);
                    ValidateCredential(current, directory, Path.GetFileName(credential), creating);
                    var match = current.SingleOrDefault(entry => entry.Path == change.Path);
                    if (match is null || !match.Repair || match.Identity != change.Identity)
                        throw Denied(change.Path, "폴더가 바뀌었습니다. 권한을 확인한 뒤 다시 실행하세요.");
                    LinuxFileAccess.SetMode(match.Handle, match.Identity.Mode & ~SharedWrite);
                    if (LinuxFileAccess.Inspect(match.Handle).Mode != (match.Identity.Mode & ~SharedWrite))
                        throw Denied(change.Path, "폴더 권한을 확인한 뒤 다시 실행하세요.");
                }
                finally { Close(current); }
            }
            ProtectedCredentialFile.CheckAncestors(directory);
        }
        finally { Close(entries); }
    }

    private static void ValidateCredential(List<Entry> entries, string directory, string name, bool creating)
    {
        if (entries.LastOrDefault() is { } leaf && leaf.Path == directory)
        {
            var exists = ProtectedCredentialFile.ValidateExistingLinuxFile(leaf.Handle, name);
            if (exists || creating)
            {
                if ((leaf.Identity.Mode & SharedWrite) != 0 || leaf.Identity.Uid != LinuxFileAccess.EffectiveUserId)
                    throw Denied(directory, "인증키 전용 폴더의 소유자와 쓰기 권한을 확인하세요.");
                return;
            }
        }
        if (!creating) throw new FileNotFoundException();
    }

    private static void Scan(string directory, List<Entry> entries)
    {
        var uid = LinuxFileAccess.EffectiveUserId;
        var path = "/";
        using var root = LinuxFileAccess.OpenDirectory(path);
        var parent = root;
        foreach (var segment in directory.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            path = Path.Combine(path, segment);
            SafeFileHandle handle;
            try { handle = LinuxFileAccess.OpenDirectory(parent, segment); }
            catch (IOException error) when (DeviceAuthenticationDiagnostics.IsMissing(error)) { return; }
            catch (IOException) { throw Denied(path, "링크가 아닌 실제 폴더인지 관리자에게 확인해 달라고 요청하세요."); }
            var entry = new Entry(path, handle, LinuxFileAccess.Inspect(handle), false);
            entries.Add(entry);
            var (owner, mode) = (entry.Identity.Uid, entry.Identity.Mode);
            if (owner != uid && owner != 0)
                throw Denied(path, "폴더 소유자를 관리자에게 확인해 달라고 요청하세요.");
            if ((mode & SharedWrite) != 0 && (mode & 0x200) == 0)
            {
                if (owner != uid || path == directory || path.Any(char.IsControl) ||
                    path == LinuxUserData.Home() || path == LinuxUserData.Normalize(LinuxFileAccess.AccountHome()) ||
                    (mode & Special) != 0 || (mode & OwnerOnly) != OwnerOnly ||
                    LinuxFileAccess.MountId(parent) != LinuxFileAccess.MountId(handle))
                    throw Denied(path, "폴더 소유자·권한·마운트 상태를 관리자에게 확인해 달라고 요청하세요.");
                entries[^1] = entry with { Repair = true };
            }
            else if (owner == uid && (mode & SharedWrite) != 0)
                throw Denied(path, "sticky 폴더 권한을 관리자에게 확인해 달라고 요청하세요.");
            parent = handle;
        }
    }

    private static void Close(List<Entry> entries)
    {
        foreach (var entry in entries) entry.Handle.Dispose();
    }

    private static CredentialPathAdvice Denied(string path, string advice) =>
        new("credential-access-denied", "인증키 경로 권한을 확인할 수 없습니다.", advice,
            $"인증키 경로 권한을 확인할 수 없습니다. {path}");

    private static string Mode(uint mode) => Convert.ToString(mode & 0xfff, 8).PadLeft(4, '0');
    private static string ShellQuote(string path) => "'" + path.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
}
