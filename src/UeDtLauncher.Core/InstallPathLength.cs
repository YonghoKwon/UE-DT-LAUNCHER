using System.Text;

namespace UeDtLauncher;

internal sealed class InstallPathLengthException : PathTooLongException
{
    internal InstallPathLengthException(string cause, string nextAction, string fullPath, bool preparation, string? fileName = null)
        : base(Describe(cause, fullPath, preparation, fileName) + " " + nextAction)
    {
        ShortCause = cause;
        Cause = Describe(cause, fullPath, preparation, fileName);
        NextAction = nextAction;
        Data["CorrelationId"] = SupportId;
    }

    internal string Cause { get; }
    internal string ShortCause { get; }
    internal string NextAction { get; }
    internal string SupportId { get; } = Guid.NewGuid().ToString("N");
    internal ManifestDocument? VerifiedManifest { get; set; }

    private static string Describe(string cause, string path, bool preparation, string? fileName) =>
        cause + (fileName is null ? "" : $" 파일 이름: {fileName}.") +
        $" 단계 {(preparation ? "준비" : "설치")}. 전체 경로 {path}";
}

internal static class InstallPathLength
{
    private const int MaxWindowsPath = 259;
    private const int MaxWindowsDirectory = 247;
    // System.IO adds the four-character extended-path prefix. Reserve it and the terminating NUL.
    private const int MaxWindowsPreparationPath = 32762;
    private const int MaxLinuxPath = 4095;
    private const int MaxComponent = 255;

    internal static void CheckWindowsFiles(string root, IEnumerable<string> files)
    {
        if (!OperatingSystem.IsWindows()) return;
        foreach (var file in files)
            Check(SafePath.ResolveInside(root, file), preparation: false, fileName: file);
    }

    internal static void CheckBeforeDownload(LauncherConfig config, ManifestDocument manifest)
    {
        if (!OperatingSystem.IsWindows() || config.IsManagedDeployment) return;
        try
        {
            var layout = config.SimpleLayout;
            var staging = config.StagingDir;
            string? materialization = null;
            if (layout is not null)
            {
                SimpleFolderSwap.ValidatePaths(layout.Root);
                (_, materialization, staging) = layout.DetachedStagePaths(Guid.Empty.ToString("N"));
            }
            var backup = layout?.Previous ?? Path.Combine(config.BackupDir, "00000000000000-00");
            foreach (var file in manifest.Manifest.Files)
            {
                Check(SafePath.ResolveInside(config.InstallDir, file.Path), preparation: false, fileName: file.Path);
                if (materialization is not null)
                    Check(SafePath.ResolveInside(materialization, file.Path), preparation: true, fileName: file.Path);
                Check(SafePath.ResolveInside(backup, file.Path), preparation: true, fileName: file.Path, purpose: "직전 보관 파일");
                Check(SafePath.ResolveInside(staging, file.Path), preparation: true, fileName: file.Path);
            }
            Check(LauncherEngine.DownloadScratchPath(staging, Guid.Empty), preparation: true, purpose: "설치 준비 임시 파일");
        }
        catch (InstallPathLengthException error)
        {
            if (manifest.SignatureVerified) error.VerifiedManifest = manifest;
            throw;
        }
    }

    internal static void Check(string path, bool preparation, string? fileName = null, string? purpose = null)
    {
        var linux = OperatingSystem.IsLinux();
        var length = linux ? Encoding.UTF8.GetByteCount(path) : path.Length;
        var limit = linux ? MaxLinuxPath : preparation ? MaxWindowsPreparationPath : MaxWindowsPath;
        var unit = linux ? "바이트" : "자";
        var label = preparation ? "설치 준비" : "설치";
        var remedy = purpose is not null || !preparation ? "더 짧은 설치 폴더를 선택해 주세요."
            : "관리자에게 배포 파일 이름이나 준비 폴더 경로를 줄여 달라고 요청해 주세요.";
        if (length > limit)
            throw new InstallPathLengthException($"{purpose ?? label + " 파일"} 경로가 {length}{unit}로 한도 {limit}{unit}를 넘습니다.", remedy, path, preparation, fileName);
        if (!linux && !preparation)
        {
            var directoryLength = Path.GetDirectoryName(path)!.Length;
            if (directoryLength > MaxWindowsDirectory)
                throw new InstallPathLengthException($"설치 폴더 경로가 {directoryLength}자로 한도 {MaxWindowsDirectory}자를 넘습니다.", remedy, path, preparation, fileName);
        }
        foreach (var part in path.Split(Path.DirectorySeparatorChar))
        {
            var componentLength = linux ? Encoding.UTF8.GetByteCount(part) : part.Length;
            if (componentLength > MaxComponent)
                throw new InstallPathLengthException($"{purpose ?? label + " 경로의 폴더 또는 파일"} 이름이 {componentLength}{unit}로 한도 {MaxComponent}{unit}를 넘습니다.",
                    purpose is null ? "관리자에게 이름을 줄여 달라고 요청해 주세요." : remedy, path, preparation, fileName);
        }
    }
}
