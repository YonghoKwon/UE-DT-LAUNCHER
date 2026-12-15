namespace UeDtLauncher;

internal static class SimpleFolderRollback
{
    private const string PreviousId = "previous";

    internal static IReadOnlyList<BackupListEntry> List(LauncherConfig config, SimpleInstallLayout layout)
    {
        var preview = Preview(config, layout);
        return preview is null ? [] : [new(preview.BackupId, preview.RestoreVersion, preview.CurrentVersion, preview.CreatedAtUtc)];
    }

    internal static RollbackPreview? Preview(LauncherConfig config, SimpleInstallLayout layout)
    {
        if (File.Exists(layout.JournalPath))
            throw new InvalidOperationException("중단된 단순 폴더 교체를 먼저 복구해 주세요.");
        var current = layout.ReadInstallation(layout.Root);
        var previous = layout.ReadInstallation(layout.Previous);
        if (current is null || previous is null) return null;
        RequireProject(current.Release, previous.Release);
        if (config.SelectedRelease is { } selection) RequireProject(selection, current.Release);
        var currentInventory = layout.Inventory(layout.Root, current, config.Security.MaxManifestFiles);
        var previousInventory = layout.Inventory(layout.Previous, previous, config.Security.MaxManifestFiles);
        var fingerprint = ResumeCache.Digest(
            $"{current.Release.ReleaseId}:{current.Stamp}:{currentInventory.Fingerprint}:" +
            $"{previous.Release.ReleaseId}:{previous.Stamp}:{previousInventory.Fingerprint}");
        return new(PreviousId, fingerprint, previous.CreatedAtUtc, current.Release.Version, previous.Release.Version, false, true);
    }

    internal static async Task<bool> RestoreAsync(LauncherConfig config, SimpleInstallLayout layout, string? backupId,
        string? fingerprint, Action<string>? log, CancellationToken token)
    {
        if (backupId is not (null or PreviousId)) return false;
        using var service = RuntimeServiceState.Lock(config);
        InstallPathLength.Check(layout.LockPath, preparation: true, purpose: "설치 잠금 파일");
        using var lease = InstallationMutationLease.AcquireMaintenance(config);
        InstalledAppRemovalState.RequireFinished(config);
        PortableInstallTopology.CheckBound(config, layout);
        _ = SimpleFolderSwap.Recover(layout, log, config);
        var preview = Preview(config, layout);
        if (fingerprint is not null && preview?.MetadataFingerprint != fingerprint)
            throw new RollbackPreviewChangedException();
        if (preview is null) return false;
        var previous = layout.ReadInstallation(layout.Previous)!;
        var current = layout.ReadInstallation(layout.Root)!;
        if (layout.IsTrackScoped)
            SimpleInstallLayout.RequireExactRelease(previous.Release with { Version = current.Release.Version }, current.Release);
        if (RuntimeServiceState.RequireRelocationSource(config, current.Release.Version) is not null)
            throw new InvalidOperationException("무인 서비스 배포는 기존 버전별 위치에서 관리해 주세요.");
        var approved = await layout.ReviewFilesAsync(config, current, token);

        var authority = config.CopyForSimpleWork();
        authority.Environment = previous.Release.Environment;
        authority.Channel = previous.Release.Channel;
        authority.VersionPolicy = "exact";
        authority.RequestedVersion = previous.Release.Version;
        using var http = SecureHttpClientFactory.Create(authority);
        await CatalogResolver.ResolveAsync(authority, http, cancellationToken: token);
        if (!authority.CatalogAuthenticated || authority.SelectedRelease != previous.Release)
            throw new InvalidDataException("이전 버전의 배포 권한을 확인할 수 없습니다.");
        var signed = await ManifestDownloader.DownloadAsync(authority, http, cancellationToken: token);
        var state = await JsonFiles.ReadAsync<InstallState>(
            SafePath.ResolveInsideChecked(layout.Previous, $"{SimpleInstallLayout.Metadata}/install-state.json"), token);
        if (!signed.SignatureVerified || state.Version != previous.Release.Version ||
            state.ManifestSha256 != ResumeCache.Digest(signed.Json) ||
            !await LauncherEngine.VerifySimplePayloadAsync(layout.Previous, signed.Manifest, token))
            throw new InvalidDataException("이전 폴더의 파일과 현재 서명 배포가 일치하지 않습니다.");
        InstallPathLength.CheckWindowsFiles(layout.Root, signed.Manifest.Files.Select(file => file.Path));
        lease.Validate(config);
        if (Preview(config, layout)?.MetadataFingerprint != preview.MetadataFingerprint ||
            layout.Inventory(layout.Root, current, config.Security.MaxManifestFiles).Fingerprint != approved.Fingerprint)
            throw new RollbackPreviewChangedException();
        SimpleFolderSwap.Apply(layout, Guid.NewGuid().ToString("N"), previous.Stamp, rollback: true, token, log, config);
        log?.Invoke($"이전 폴더의 {previous.Release.Version} 버전으로 되돌렸습니다.");
        return true;
    }

    private static void RequireProject(ReleaseSelection first, ReleaseSelection second)
    {
        if (first.ProjectId != second.ProjectId || first.Platform != second.Platform)
            throw new InvalidDataException("단순 폴더의 배포와 이전 폴더가 일치하지 않습니다.");
    }
}
