using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace UeDtLauncher;

internal sealed partial class PortableUninstall
{
    [SupportedOSPlatform("linux")]
    private sealed class LegacyLinuxUpdate(string root)
    {
        internal HashSet<string> Directories { get; } = new(StringComparer.Ordinal);
        internal SortedDictionary<string, (bool Directory, LinuxFileAccess.Snapshot Snapshot)> Repairs { get; } = new(StringComparer.Ordinal);

        internal object ConfirmationEvidence() => Repairs.Select(pair =>
            new { Path = pair.Key, pair.Value.Directory, pair.Value.Snapshot }).ToArray();

        internal void AllowDirectory(string path)
        {
            if (PortableUninstallFiles.Attributes(path) is null) return;
            Directories.Add(path);
            using var handle = Open(path, directory: true);
            Record(path, directory: true, LinuxFileAccess.InspectSnapshot(handle));
        }

        internal string ReadDocument(string path, long limit)
        {
            using var handle = Open(path, directory: false);
            var before = LinuxFileAccess.InspectSnapshot(handle);
            if (before.Size > limit) throw new InvalidDataException("런처 업데이트 기록이 너무 큽니다.");
            using var stream = new FileStream(handle, FileAccess.Read);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var value = reader.ReadToEnd();
            if (LinuxFileAccess.InspectSnapshot(handle) != before) throw new IOException("런처 업데이트 기록이 바뀌었습니다.");
            return value;
        }

        internal void RecordFile(string path, UninstallFile? evidence = null, bool requireEmpty = false)
        {
            using var handle = Open(path, directory: false);
            var stamp = LinuxFileAccess.InspectSnapshot(handle);
            var id = new WindowsPathLease.FileIdentity(stamp.Identity.Device, stamp.Identity.Inode, 0);
            if (requireEmpty && stamp.Size != 0 || evidence is not null && (id != evidence.FileId || stamp.Size != evidence.Bytes))
                throw new IOException("제거할 파일이 바뀌었습니다.");
            Record(path, directory: false, stamp);
        }

        private void Record(string path, bool directory, LinuxFileAccess.Snapshot stamp)
        {
            if ((stamp.Identity.Mode & 0x12) != 0) Repairs[path] = (directory, stamp);
        }

        internal SafeFileHandle Open(string path, bool directory) => LogFileCleanup.OpenLegacyUninstallPath(path, root, directory, Directories);

        internal ModeChanges Apply(UninstallPlan plan, HashSet<string> removableLocks)
        {
            var selected = plan.Entries.Where(entry => entry.Remove).Select(entry => entry.Path).ToHashSet(Paths);
            // Never change permissions on an enclosing directory that contains anything outside the selected removal.
            foreach (var (path, repair) in Repairs.Where(pair => pair.Value.Directory))
                if (!selected.Contains(path) || Directory.EnumerateFileSystemEntries(path).Any(entry => !selected.Contains(entry)))
                    throw new Refused("공유 파일 또는 소유를 확인하지 못한 파일을 포함하는 런처 폴더를 보존합니다. " + path);
            foreach (var path in Repairs.Keys)
                if (!selected.Contains(path) && !removableLocks.Contains(path))
                    throw new Refused("선택한 제거 범위 밖의 파일을 보존합니다. " + path);

            var changes = new ModeChanges(this);
            try
            {
                // Bind every entry before changing the first one, then secure parents before children.
                foreach (var (path, repair) in Repairs.OrderBy(pair => pair.Key.Length))
                    changes.Bind(path, repair.Directory, repair.Snapshot);
                changes.Secure();
                return changes;
            }
            catch { changes.Dispose(); throw; }
        }

        internal sealed class ModeChanges(LegacyLinuxUpdate legacy) : IDisposable
        {
            private readonly List<(string Path, bool Directory, LinuxFileAccess.Snapshot Before, SafeFileHandle Handle)> entries = [];
            private int changed;
            private bool committed;

            internal void Bind(string path, bool directory, LinuxFileAccess.Snapshot before)
            {
                var handle = legacy.Open(path, directory);
                if (LinuxFileAccess.InspectSnapshot(handle) == before)
                {
                    entries.Add((path, directory, before, handle));
                    return;
                }
                handle.Dispose();
                throw new Refused("제거할 경로가 바뀌었습니다. --plan을 다시 실행하세요. " + path);
            }

            internal void Secure()
            {
                foreach (var entry in entries)
                {
                    using var current = legacy.Open(entry.Path, entry.Directory);
                    if (LinuxFileAccess.InspectSnapshot(current) != entry.Before)
                        throw new Refused("제거할 경로가 바뀌었습니다. --plan을 다시 실행하세요. " + entry.Path);
                    LinuxFileAccess.SetMode(entry.Handle, entry.Before.Identity.Mode & ~0x12u);
                    changed++;
                }
                // The normal deletion checks must be able to acquire a kernel lease on these files.
                foreach (var entry in entries) entry.Handle.Dispose();
            }

            internal void Commit() => committed = true;

            public void Dispose()
            {
                try
                {
                    if (!committed)
                        for (var index = changed - 1; index >= 0; index--)
                        {
                            var entry = entries[index];
                            try
                            {
                                using var handle = legacy.Open(entry.Path, entry.Directory);
                                var current = LinuxFileAccess.InspectSnapshot(handle);
                                var expected = entry.Before.Identity with { Mode = entry.Before.Identity.Mode & ~0x12u };
                                if (current.Identity != expected || !entry.Directory &&
                                    (current.Links != entry.Before.Links || current.Size != entry.Before.Size))
                                    throw new IOException("파일이 바뀌었습니다.");
                                LinuxFileAccess.SetMode(handle, entry.Before.Identity.Mode);
                            }
                            catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error))
                            { Console.Error.WriteLine("이전 쓰기 권한을 되돌리지 못했습니다. 경로를 확인하세요. " + entry.Path); }
                        }
                }
                finally { foreach (var entry in entries) entry.Handle.Dispose(); }
            }
        }
    }
}
