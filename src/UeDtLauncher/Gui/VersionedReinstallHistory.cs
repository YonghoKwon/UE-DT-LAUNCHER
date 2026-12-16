using System.Text.Json;
using ReinstallIntent = UeDtLauncher.Gui.PortableInstallLocation.ReinstallIntent;

namespace UeDtLauncher;

internal static class VersionedReinstallHistory
{
    internal sealed record Entry(string Path, string? SourceGeneration, ReinstallIntent Intent, string Destination);

    internal static (Entry[] Entries, HashSet<string> Completed) Read(LauncherConfig config, ReleaseSelection release,
        Func<string, Exception, Exception>? explainUnreadableJournal = null)
    {
        var state = SafePath.ResolveInsideChecked(config.StateRootDir, release.ReleaseId);
        var locations = SafePath.ResolveInsideChecked(state, "loc");
        List<Entry> entries = [];
        Add(Path.Combine(state, "reinstall.json"), null);
        if (PortableUninstallFiles.Attributes(locations) is not null)
        {
            foreach (var directory in Directory.EnumerateDirectories(locations))
            {
                var generation = Path.GetFileName(directory);
                if (Guid.TryParseExact(generation, "N", out _)) Add(Path.Combine(directory, "reinstall.json"), generation);
            }
        }

        var active = PortableInstallLocations.Find(config, release.ReleaseId, release.Platform);
        var complete = new Queue<Entry>(entries.Where(entry => entry.Intent.Verified &&
            (entry.Intent.Activated || active is not null && Paths.Equals(active.Generation, entry.Intent.Generation) &&
                Paths.Equals(active.InstallDirectory, entry.Destination))));
        var completed = new HashSet<string>(Paths);
        while (complete.TryDequeue(out var successor))
        {
            if (!completed.Add(successor.Path) || successor.SourceGeneration is not { } generation) continue;
            // The later intent was written under the earlier destination's state generation.
            // Its source ID ties that generation to the same installation path.
            var predecessors = entries.Where(entry => entry.Intent.Verified && Paths.Equals(entry.Intent.Generation, generation) &&
                Paths.Equals(InstallationId(entry.Destination), successor.Intent.SourceId)).Take(2).ToArray();
            if (predecessors.Length == 1) complete.Enqueue(predecessors[0]);
        }
        return (entries.ToArray(), completed);

        void Add(string path, string? generation)
        {
            try
            {
                if (ReadIntent(path) is not { } intent) return;
                entries.Add(new(path, generation, intent, SafePath.ResolveInside(intent.Root, release.ReleaseId)));
            }
            catch (Exception error) when (explainUnreadableJournal is not null && PortableUninstallFiles.IsBoundaryError(error))
            {
                throw explainUnreadableJournal(path, error);
            }
        }
    }

    internal static void RememberActiveGeneration(LauncherConfig config, ReleaseSelection release, CancellationToken token)
    {
        if (PortableInstallLocations.Find(config, release.ReleaseId, release.Platform) is null) return;
        var (entries, completed) = Read(config, release);
        foreach (var entry in entries.Where(entry => !entry.Intent.Activated && completed.Contains(entry.Path)))
        {
            if (ReadIntent(entry.Path) != entry.Intent)
                throw new InvalidDataException("이전 재설치 이력이 바뀌었습니다. 설치 위치를 다시 확인해 주세요.");
            JsonFiles.WriteAsync(entry.Path, entry.Intent with { Activated = true }, token).GetAwaiter().GetResult();
        }
    }

    internal static string InstallationId(string path) => RuntimeStore.InstallationId(new LauncherConfig { InstallDir = path });

    private static StringComparer Paths => SafePath.FileSystemComparer;

    private static ReinstallIntent? ReadIntent(string path)
    {
        if (PortableUninstallFiles.Attributes(path) is null) return null;
        using var input = UninstallRegistrations.Open(path);
        if (input.Length > 8192 || JsonSerializer.Deserialize<ReinstallIntent>(input, JsonFiles.Options) is not { } intent ||
            !Guid.TryParseExact(intent.Generation, "N", out _) || !Path.IsPathFullyQualified(intent.Root) ||
            intent.SourceId is not { Length: 64 } source || !source.All(Uri.IsHexDigit) ||
            intent.ManifestHash is not { Length: 64 } manifest || !manifest.All(Uri.IsHexDigit))
            throw new InvalidDataException("재설치 기록을 확인할 수 없습니다. " + path);
        return intent;
    }
}
