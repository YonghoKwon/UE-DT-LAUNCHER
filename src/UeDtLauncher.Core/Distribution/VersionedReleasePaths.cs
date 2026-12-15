namespace UeDtLauncher;
public static class VersionedReleasePaths
{
    public static void Bind(LauncherConfig config, ReleaseSelection selection) => Bind(config, selection, forLocationEdit: false);

    internal static void Bind(LauncherConfig config, ReleaseSelection selection, bool forLocationEdit)
    {
        selection.Validate();
        if (config.VersionedInstallRoot is null) throw new InvalidOperationException("Versioned install root must be resolved first.");
        config.SelectedRelease = selection;
        config.SimpleLayout = SimpleLayoutFor(config, selection);
        if (config.SimpleLayout is { } simple)
        {
            simple.Bind(config, forLocationEdit);
            return;
        }
        config.InstallDir = InstallDirectory(config, selection);
        if (!forLocationEdit) PortableInstallTopology.CheckBinding(config, null);
        var state = StateDirectory(config, selection);
        config.StagingDir = Path.Combine(state, "staging"); config.BackupDir = Path.Combine(state, "backups");
        config.InstalledManifestPath = Path.Combine(state, "installed-manifest.json");
        config.InstallStatePath = Path.Combine(state, "install-state.json"); config.AppPidPath = Path.Combine(state, "app.pid");
    }

    internal static SimpleInstallLayout? SimpleLayoutFor(LauncherConfig config, ReleaseSelection selection) =>
        PortableInstallLocations.Find(config, selection.ReleaseId, selection.Platform) is { NewInstallOnly: true }
            ? null
            : SimpleInstallLayout.Find(config, selection.ProjectId, selection.Platform, selection.Environment, selection.Channel);

    internal static string InstallDirectory(LauncherConfig config, ReleaseSelection selection) =>
        PortableInstallLocations.Find(config, selection.ReleaseId, selection.Platform)?.InstallDirectory ??
        SafePath.ResolveInside(TrackRoot(config, selection) ?? config.VersionedInstallRoot!, selection.ReleaseId);

    internal static string? TrackRoot(LauncherConfig config, ReleaseSelection selection) =>
        config.IsManagedDeployment ? null : PortableInstallLocations.VersionedTrackRoot(config,
            PortableInstallLocations.ShortKey(selection.ProjectId, selection.Environment, selection.Channel, selection.Platform));

    internal static string StateDirectory(LauncherConfig config, ReleaseSelection selection)
    {
        var state = PortableInstallLocations.StateDirectory(config, selection.ReleaseId, selection.Platform);
        var root = TrackRoot(config, selection);
        return root is null || SafePath.FileSystemComparer.Equals(root, config.VersionedInstallRoot) ||
            PortableInstallLocations.Find(config, selection.ReleaseId, selection.Platform) is not null
            ? state : SafePath.ResolveInside(state, "loc/" + PortableInstallLocations.PathIdentity(root));
    }
}
