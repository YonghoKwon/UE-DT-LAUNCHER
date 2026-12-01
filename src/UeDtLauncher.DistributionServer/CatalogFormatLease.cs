namespace UeDtLauncher.Distribution;

internal static class CatalogFormatLease
{
    // Linux FileShare.None takes an exclusive flock, matching dt-setup's selection guard.
    internal static FileStream Acquire(string root)
    {
        var path = SafePath.ResolveInsideChecked(root, ".catalog-format.lock");
        return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    internal static void RequireActivePublish(string root)
    {
        // Only the dt-setup-managed store has an installed publish selection.
        if (!OperatingSystem.IsLinux() || root != "/dt/store" || !Directory.Exists("/dt/.dt-setup"))
            return;
        if (Path.Exists("/dt/.dt-setup/pending.json"))
            throw new InvalidOperationException("Recover the pending dt-setup transaction before changing project info.");
        var active = new DirectoryInfo("/dt/publish/dt-current").ResolveLinkTarget(returnFinalTarget: true);
        if (active is null || Environment.ProcessPath != Path.Combine(active.FullName,
                "server-linux-x64", "UeDtLauncher.DistributionServer"))
            throw new InvalidOperationException("Use the active dt-setup server publish to change project info.");
    }
}
