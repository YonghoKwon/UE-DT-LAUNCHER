using System.Text;
using System.Text.Json;

namespace UeDtLauncher;

public static partial class Program
{
    private sealed record QueryOutput(string Path);

    private static QueryOutput? PrepareQueryOutput(string? path, string configPath, LauncherConfig? display,
        bool createDirectory = false, bool missingConfig = false)
    {
        if (path is null) return null;
        if (display is null ? !missingConfig : display.TargetPlatform != LauncherBuildInfo.Platform)
            throw new CliArgumentException("결과를 저장하려면 읽을 수 있는 런처 설정을 지정하세요.") { ExitCode = 1 };

        var fullPath = Path.GetFullPath(path);
        if (OperatingSystem.IsWindows() &&
            (fullPath.StartsWith(@"\\", StringComparison.Ordinal) || fullPath[Path.GetPathRoot(fullPath)!.Length..].Contains(':')))
            throw new CliArgumentException("드라이브의 일반 파일 경로에 결과를 저장하세요.");
        var configDirectory = Path.GetDirectoryName(Path.GetFullPath(configPath))!;
        var protectedPaths = new List<string> { configDirectory, LauncherUpdateStartup.BaseDirectory, RuntimeDataPolicy.DefaultRoot() };
        if (display?.IsManagedDeployment == true) protectedPaths.Add(ManagedClientContext.UserLogRoot(configPath));
        var swapRoots = new List<string>();
        if (OperatingSystem.IsLinux() && !missingConfig)
            protectedPaths.Add(Path.GetDirectoryName(LinuxFileAccess.ResolveRealPath(configPath))!);
        else
            SafePath.EnsureNoReparsePoints(Path.GetPathRoot(configDirectory)!, Path.GetFullPath(configPath));

        foreach (var layout in new[] { ManagedLauncherPathLayout.SystemDefault(), ManagedLauncherPathLayout.Current(),
                     DeviceCredentials.StorageLayout("portable") }.OfType<ManagedLauncherPathLayout>())
            protectedPaths.AddRange([layout.InstallRoot, layout.ConfigRoot, layout.StateRoot, layout.AppsRoot, layout.LogRoot, layout.CredentialRoot]);

        if (display is { IsManagedDeployment: false })
        {
            LauncherPaths.RequirePathConfiguration(display);
            if (display.Projects is null || display.Projects.Any(project => project is null))
                throw new InvalidDataException("Launcher project path configuration is incomplete.");
            var configured = new[] { display.InstallDir, display.PortableShortInstallRoot, display.StateRootDir, display.LogDir, display.StagingDir, display.BackupDir,
                display.InstallStatePath, display.InstalledManifestPath, display.AppPidPath, display.RuntimeData?.RootDirectory,
                display.SelfUpdate?.InstallDir, display.SelfUpdate?.ManifestPublicKeyPath, display.ManifestPublicKeyPath,
                display.CatalogPublicKeyPath, display.Security.CustomCaCertificatePath }
                .Concat(display.Projects.Select(project => project.InstallPath))
                .Concat(display.Security.TrustedSigningKeys.Select(key => key.PublicKeyPath));
            protectedPaths.AddRange(configured.Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p => LauncherPaths.ResolveConfigRelative(configPath, p!)));

            foreach (var (key, _) in display.PortableInstallLayouts ?? [])
                if (PortableInstallLocations.VersionedTrackRoot(display, key) is { } root)
                    protectedPaths.Add(root);

            foreach (var (key, _) in display.PortableInstallLocations ?? [])
            {
                if (PortableInstallLocations.Find(display, key, display.TargetPlatform) is not { } location) continue;
                protectedPaths.Add(PortableInstallLocations.VersionedRoot(key, location.InstallDirectory) ?? location.InstallDirectory);
                if (key.StartsWith("simple/", SafePath.FileSystemComparison) ||
                    key.Split('/') is ["short", "track", _, _, _, _])
                {
                    protectedPaths.AddRange([SimpleInstallLayout.PreviousPath(location.InstallDirectory),
                        SingleInstanceLock.LockPathFor(location.InstallDirectory)]);
                    swapRoots.Add(location.InstallDirectory);
                }
            }
        }

        if (protectedPaths.Any(protectedPath =>
        {
            var fullProtected = Path.TrimEndingDirectorySeparator(Path.GetFullPath(protectedPath));
            var physical = ResolveProtectedQueryPath(fullProtected);
            return new[] { fullProtected, physical }.Any(root =>
                SafePath.IsInside(root, fullPath, SafePath.FileSystemComparison) ||
                SafePath.IsInside(fullPath, root, SafePath.FileSystemComparison));
        }) || swapRoots.Any(root => SimpleFolderSwap.IsWorkPath(root, fullPath) ||
                                  SimpleFolderSwap.IsWorkPath(ResolveProtectedQueryPath(root), fullPath)))
            throw new CliArgumentException("설정, 설치 또는 상태를 보관하는 폴더 밖에 결과를 저장하세요. 예를 들어 사용자 문서 폴더의 doctor.txt를 지정하세요.");
        if (createDirectory)
        {
            SafePath.EnsureNoReparsePoints(Path.GetPathRoot(fullPath)!, fullPath);
            var directory = Path.GetDirectoryName(fullPath)!;
            if (OperatingSystem.IsLinux() && SafePath.IsInside(LinuxUserData.DataHome(), directory, SafePath.FileSystemComparison))
                LinuxFileAccess.CreatePrivateDirectory(directory, exactMode: true);
            else
                Directory.CreateDirectory(directory);
        }
        CheckQueryOutputPath(fullPath);
        return new QueryOutput(fullPath);
    }

    private static string ResolveProtectedQueryPath(string path)
    {
        var root = Path.GetPathRoot(path)!;
        var resolved = root;
        foreach (var segment in path[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            resolved = Path.Combine(resolved, segment);
            if (!SafePath.IsReparsePoint(resolved)) continue;
            var item = Directory.Exists(resolved) ? (FileSystemInfo)new DirectoryInfo(resolved) : new FileInfo(resolved);
            resolved = item.ResolveLinkTarget(returnFinalTarget: true)?.FullName ??
                throw new CliArgumentException("보호 폴더의 실제 위치를 확인할 수 없습니다.");
        }
        return Path.TrimEndingDirectorySeparator(resolved);
    }

    private static void CheckQueryOutputPath(string path)
    {
        if (!Directory.Exists(Path.GetDirectoryName(path)))
            throw new CliArgumentException("결과를 저장할 기존 폴더를 지정하세요.");
        SafePath.EnsureNoReparsePoints(Path.GetPathRoot(path)!, path);
    }

    private static Task WriteQueryJsonAsync<T>(QueryOutput? output, T result) =>
        WriteQueryOutputAsync(output, writer => writer.WriteLine(JsonSerializer.Serialize(result, JsonFiles.Options)), json: true);

    private static async Task WriteQueryOutputAsync(QueryOutput? output, Action<TextWriter> write, bool json = false)
    {
        if (output is null)
        {
            write(json ? MachineStdout() : Console.Out);
            return;
        }

        using var buffer = new StringWriter();
        write(buffer);
        await SaveQueryOutputAsync(output, buffer.ToString());
        Console.WriteLine("저장한 파일 " + output.Path);
    }

    private static async Task SaveQueryOutputAsync(QueryOutput output, string content)
    {
        var fullPath = output.Path;
        using var guard = BindQueryOutputDirectory(fullPath);
        CheckQueryOutputPath(fullPath);
        try
        {
            await JsonFiles.WriteBytesAsync(fullPath, Encoding.UTF8.GetBytes(content), overwrite: false, createDirectory: false);
        }
        catch (IOException) when (File.Exists(fullPath) || Directory.Exists(fullPath))
        {
            throw new CliArgumentException("출력 파일이 이미 있습니다. 새 파일 이름을 지정하세요.");
        }
    }

    private static WindowsPathLease? BindQueryOutputDirectory(string path)
    {
        if (!OperatingSystem.IsWindows()) return null;
        var lease = new WindowsPathLease();
        try
        {
            lease.PinDirectory(Path.GetDirectoryName(path)!);
            return lease;
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }
}
