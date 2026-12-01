using UeDtLauncher.Distribution.Authority;

namespace UeDtLauncher.Distribution;

internal sealed record ProjectInfo(string? DisplayName = null, ProjectImage? Hero = null, ProjectImage? Thumbnail = null);
internal sealed record ProjectInfoHistory(long Revision, ProjectInfo Current, ProjectInfo? Previous)
{
    internal static readonly ProjectInfoHistory Empty = new(0, new(), null);
}

internal sealed partial class CatalogAuthority
{
    internal IReadOnlyDictionary<string, ProjectInfoHistory> ProjectInformation(AuthoritySnapshot snapshot)
        => ReadCatalog(snapshot).ProjectInfo ?? EmptyProjectInformation;

    private static readonly Dictionary<string, ProjectInfoHistory> EmptyProjectInformation = new(StringComparer.Ordinal);

    internal ProjectInfoHistory InspectProject(string project, AuthoritySnapshot snapshot)
    {
        var catalog = ReadCatalog(snapshot);
        RequireProject(catalog, project);
        return catalog.ProjectInfo?.GetValueOrDefault(project) ?? ProjectInfoHistory.Empty;
    }

    internal ProjectInfoHistory ChangeProject(string project, long revision, string action, ProjectInfo candidate,
        IReadOnlyList<ProjectImageInput> inputs)
    {
        var result = ProjectInfoHistory.Empty;
        var commit = store.Commit(snapshot =>
        {
            var catalog = ReadCatalog(snapshot);
            RequireProject(catalog, project);
            var records = catalog.ProjectInfo is { } existing ? new(existing, StringComparer.Ordinal)
                : new Dictionary<string, ProjectInfoHistory>(StringComparer.Ordinal);
            var prior = records.GetValueOrDefault(project) ?? ProjectInfoHistory.Empty;
            if (prior.Revision != revision)
                throw new InvalidOperationException("Project info changed. Review the new preview before applying.");
            result = prior;
            if (candidate == prior.Current) return CommitPlan.Audit();
            result = new(checked(revision + 1), candidate, prior.Current);
            records[project] = result;
            var plan = Change(catalog with { SchemaVersion = AuthorityDocuments.ProjectInfoCatalogSchema, ProjectInfo = records },
                new AuthorityEvent(DateTimeOffset.UtcNow, "project-info-" + action, $"{project}/{result.Revision}"));
            foreach (var input in inputs) WriteProjectImage(input);
            foreach (var image in Images(result).Distinct())
                image.Verify(store.DataPath(image.StoragePath));
            return plan;
        });
        if (commit.MaintenanceError is { } error)
            throw new AuthorityStoreException("Project info state is published. Reopen the authority to reconcile maintenance before retrying.", error);
        return result;
    }

    internal IReadOnlyList<ProjectImage> ReferencedProjectAssets(AuthoritySnapshot snapshot)
        => ProjectInformation(snapshot).Values.SelectMany(Images).Distinct().ToArray();

    internal void VerifyProjectAssets(AuthoritySnapshot snapshot)
    {
        foreach (var image in ReferencedProjectAssets(snapshot))
            image.Verify(snapshot.Store.DataPath(image.StoragePath));
    }

    internal void PruneProjectAssets(DistributionMaintenanceLease maintenance) =>
        maintenance.UseExclusive(Path.GetDirectoryName(store.DirectoryPath)!, () =>
        {
            var snapshot = store.ReadSnapshot();
            var directory = store.DataPath(ProjectImage.Directory);
            var protectedNames = ReferencedProjectAssets(snapshot).Select(image => image.FileName).ToHashSet(StringComparer.Ordinal);
            AuthorityDisk.FlushDirectory(store.DirectoryPath);
            foreach (var file in new DirectoryInfo(directory).EnumerateFiles())
            {
                if (protectedNames.Contains(file.Name) || !ProjectImage.IsFileName(file.Name) ||
                    (file.Attributes & FileAttributes.ReparsePoint) != 0 || file.Length is <= 0 or > ProjectImage.MaxBytes)
                    continue;
                using (var stream = AuthorityDisk.OpenReader(store.DataPath(ProjectImage.Directory + "/" + file.Name)))
                    if (!string.Equals(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream)), file.Name[..64],
                        StringComparison.OrdinalIgnoreCase)) continue;
                file.Delete();
            }
            AuthorityDisk.FlushDirectory(directory);
            return true;
        });

    private void WriteProjectImage(ProjectImageInput input)
    {
        if (input.Bytes.Length != input.Image.Size || AuthorityDocuments.Hash(input.Bytes) != input.Image.Sha256)
            throw new InvalidDataException("Project image no longer matches the preview.");
        var path = store.DataPath(input.Image.StoragePath);
        if (!Directory.Exists(store.DataPath(ProjectImage.Directory)))
        {
            AuthorityDisk.ReserveInitializationDirectory(store.DataPath(ProjectImage.Directory));
            AuthorityDisk.FlushDirectory(store.DirectoryPath);
        }
        if (!File.Exists(path)) AuthorityDisk.Write(path, input.Bytes);
        input.Image.Verify(path);
    }

    private static void RequireProject(CatalogDocument catalog, string project)
    {
        ReleaseSidecar.Segment(project);
        if (!catalog.Releases.Any(release => release.Fields.ProjectId == project))
            throw new InvalidDataException("Project ID does not exist in the distribution authority.");
    }

    private static void ValidateProjectInfo(CatalogDocument catalog)
    {
        if (catalog.SchemaVersion != AuthorityDocuments.ProjectInfoCatalogSchema)
        {
            if (catalog.ProjectInfo is not null) throw new InvalidDataException("Project info requires catalog authority format 3.");
            return;
        }
        if (catalog.ProjectInfo is not { Count: > 0 } entries)
            throw new InvalidDataException("Project info records are missing.");
        var projects = catalog.Releases.Select(release => release.Fields.ProjectId).ToHashSet(StringComparer.Ordinal);
        foreach (var (project, history) in entries)
        {
            if (!projects.Contains(project) || history is not { Revision: > 0, Current: not null, Previous: not null } ||
                !ValidName(history.Current.DisplayName) || !ValidName(history.Previous.DisplayName) ||
                Images(history).Any(image => !image.IsValid()))
                throw new InvalidDataException("Project info authority record is invalid.");
        }
        if (entries.Values.SelectMany(Images).GroupBy(image => image.FileName).Any(group => group.Distinct().Skip(1).Any()))
            throw new InvalidDataException("Project image metadata is inconsistent.");
    }

    internal static bool ValidName(string? name) =>
        name is null || name.Length is > 0 and <= 128 && name.Trim() == name && !name.Any(char.IsControl);

    private static IEnumerable<ProjectImage> Images(ProjectInfoHistory history) =>
        new[] { history.Current.Hero, history.Current.Thumbnail, history.Previous?.Hero, history.Previous?.Thumbnail }.OfType<ProjectImage>();
}
