namespace UeDtLauncher.Distribution;

internal static class CatalogFormatLease
{
    // Linux FileShare.None takes an exclusive flock, matching dt-setup's selection guard.
    internal static FileStream Acquire(string root)
    {
        var path = SafePath.ResolveInsideChecked(root, ".catalog-format.lock");
        try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException error)
        {
            throw new ReleaseMaintenanceException("catalog-format-lock",
                "Could not reserve the Catalog format. Check the store and retry after the publish selection or project info operation completes.", error);
        }
    }

    internal static void RequireActivePublish(string root)
    {
        // Only the dt-setup-managed store has an installed publish selection.
        if (!OperatingSystem.IsLinux() || root != "/dt/store" || !Directory.Exists("/dt/.dt-setup"))
            return;
        if (Path.Exists("/dt/.dt-setup/pending.json"))
            throw new ReleaseMaintenanceException("catalog-format-setup-pending",
                "Recover the pending dt-setup transaction before changing project info.");
        var current = new DirectoryInfo("/dt/publish/dt-current");
        var active = current.Exists ? current.ResolveLinkTarget(returnFinalTarget: true) : null;
        if (active is null || Environment.ProcessPath != Path.Combine(active.FullName,
                "server-linux-x64", "UeDtLauncher.DistributionServer"))
            throw new ReleaseMaintenanceException("catalog-format-inactive-publish",
                "Use the active dt-setup server publish to change project info.");
    }
}
