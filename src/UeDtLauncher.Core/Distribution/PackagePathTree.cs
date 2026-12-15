using System.IO.Compression;

namespace UeDtLauncher;

internal sealed class PackagePathTree
{
    private readonly Dictionary<string, Entry> paths;
    private readonly Dictionary<string, string> preferred;
    private const int MaxPreferredCharacters = 2 * 1024 * 1024;
    private const int MaxRetainedCharacters = 64 * 1024 * 1024;
    private int retainedCharacters;
    private int preferredCharacters;
    internal sealed record Entry(string Path, bool Directory);

    internal PackagePathTree(string platform)
        : this(platform == "windows-x64" ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal, false) { }

    internal PackagePathTree(StringComparer comparer, bool rejectDirectoryAliases)
    {
        paths = new(comparer);
        preferred = new(comparer);
        this.rejectDirectoryAliases = rejectDirectoryAliases;
    }

    private readonly bool rejectDirectoryAliases;

    internal void Prefer(string relative)
    {
        var current = "";
        foreach (var part in ReleaseSidecar.Relative(relative).Split('/'))
        {
            var path = current.Length == 0 ? part : current + "/" + part;
            if (preferred.TryGetValue(path, out var old) && old != path)
                throw new InvalidDataException("Required package paths use conflicting directory or file casing.");
            if (!preferred.ContainsKey(path))
            {
                preferredCharacters += path.Length;
                if (preferredCharacters > MaxPreferredCharacters)
                    throw new InvalidDataException("Required package paths exceed the canonicalization limit.");
                preferred.Add(path, path);
            }
            current = path;
        }
    }

    internal Entry Add(string relative, bool directory, bool showCollisionPaths = false)
    {
        var parts = ReleaseSidecar.Relative(relative).Split('/');
        var current = "";
        Entry? result = null;
        for (var index = 0; index < parts.Length; index++)
        {
            var name = current.Length == 0 ? parts[index] : current + "/" + parts[index];
            name = preferred.GetValueOrDefault(name, name);
            var isDirectory = directory || index != parts.Length - 1;
            if (paths.TryGetValue(name, out var existing))
            {
                if (rejectDirectoryAliases && name != existing.Path)
                    throw new InvalidDataException("Package paths use conflicting casing.");
                if (!existing.Directory || !isDirectory)
                {
                    var reason = existing.Directory == isDirectory ? "Duplicate ZIP path." : "ZIP file/directory collision.";
                    throw new InvalidDataException(showCollisionPaths
                        ? $"ZIP 경로가 겹칩니다. '{existing.Path}' / '{relative}'"
                        : reason);
                }
                result = existing;
            }
            else
            {
                retainedCharacters += name.Length;
                if (retainedCharacters > MaxRetainedCharacters)
                    throw new InvalidDataException("Package paths exceed the canonicalization limit.");
                result = new(name, isDirectory);
                paths.Add(name, result);
            }
            current = result.Path;
        }
        return result!;
    }

    internal Entry? Find(string path) => paths.GetValueOrDefault(ReleaseSidecar.Relative(path));

    internal static (string Path, bool Directory) Inspect(ZipArchiveEntry entry) => Inspect(entry, rejectReparsePoints: false);

    internal static (string Path, bool Directory) Inspect(ZipArchiveEntry entry, bool rejectReparsePoints)
    {
        var directory = entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\');
        var type = (entry.ExternalAttributes >> 16) & 0xF000;
        if (type != 0 && type != (directory ? 0x4000 : 0x8000) || directory && entry.Length != 0 ||
            rejectReparsePoints && (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Links, special entries and nonempty directory records are not allowed.");
        return (ReleaseSidecar.Relative(entry.FullName.TrimEnd('/', '\\')), directory);
    }
}
