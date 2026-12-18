using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace UeDtLauncher;

public static partial class Program
{
    private const string InstallCliUsage = "install-cli [--launcher <기본 런처>] [--config <등록 설정>]";
    private const string EmbeddedLinuxCliResource = "UeDtLauncher.LinuxCli.uedt-linux";
    private const int MaxManagedCliBytes = 256 * 1024;

    internal static int RunInstallCli(string[] args)
    {
        try
        {
            CliArguments.Validate(args, ValueOptions);
            if (Has(args, "--help") || Has(args, "-h"))
            {
                Console.Out.WriteLine("사용법: UeDtLauncher " + InstallCliUsage);
                Console.Out.WriteLine("현재 계정의 ~/bin/uedt-linux 짧은 명령을 설치하거나 최신 버전으로 갱신합니다 (root 불필요, 0700).");
                return 0;
            }
            if (!OperatingSystem.IsLinux())
            {
                Console.Error.WriteLine("install-cli는 Linux에서만 사용할 수 있습니다.");
                return 2;
            }
            for (var i = 0; i < args.Length; i++)
            {
                switch (args[i].ToLowerInvariant())
                {
                    case "--launcher" or "--config":
                        i++;
                        break;
                    default:
                        throw new CliArgumentException("install-cli --help에서 사용할 수 있는 옵션을 확인하세요.");
                }
            }
            return InstallLinuxCli(Get(args, "--launcher"), Get(args, "--config"), homeOverride: null, autoInstall: false);
        }
        catch (CliArgumentException error)
        {
            Console.Error.WriteLine(error.Message);
            return error.ExitCode;
        }
        catch (LogFileCleanup.BoundaryException error)
        {
            Console.Error.WriteLine("uedt-linux를 설치하지 못했습니다. " + error.Message);
            return 4;
        }
        catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error) || error is TimeoutException)
        {
            Console.Error.WriteLine("uedt-linux를 설치하지 못했습니다. " + error.Message);
            return 1;
        }
        finally
        {
            Console.Out.Flush();
            Console.Error.Flush();
        }
    }

    internal static void TryAutoInstallLinuxCliFromRun(string[] args)
    {
        if (!OperatingSystem.IsLinux()) return;
        try
        {
            if (LinuxFileAccess.EffectiveUserId == 0) return;
            var running = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(running)) return;
            var slot = LauncherSlotPaths.Find(Path.GetDirectoryName(running)!);
            if (slot is null || LauncherUpdateStartup.IsManagedRoot(slot.Bootstrap)) return;
            var configPath = Path.GetFullPath(ClientConfigPath(args));
            if (!File.Exists(configPath)) return;
            var configParent = Path.GetDirectoryName(configPath);
            if (string.IsNullOrWhiteSpace(configParent)) return;
            _ = LogFileCleanup.UninstallDirectoryIdentity(configParent);

            LauncherConfig? config;
            using (var stream = LinuxFileAccess.OpenRegular(configPath, write: false, singleLink: true))
            {
                var info = LinuxFileAccess.Inspect(stream.SafeFileHandle);
                if (info.Uid != LinuxFileAccess.EffectiveUserId) return;
                config = JsonSerializer.Deserialize<LauncherConfig>(stream, JsonFiles.Options);
            }
            if (config is null || config.IsManagedDeployment ||
                !string.Equals(config.DeploymentMode, "portable", StringComparison.OrdinalIgnoreCase))
                return;

            var bootstrapLauncher = Path.Combine(slot.Bootstrap, Path.GetFileName(running));
            if (!File.Exists(bootstrapLauncher)) return;
            _ = InstallLinuxCli(bootstrapLauncher, configPath, homeOverride: null, autoInstall: true);
        }
        catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error) || error is InvalidOperationException or TimeoutException)
        {
            Console.Error.WriteLine("안내 · ~/bin/uedt-linux 자동 설치를 건너뛰었습니다: " + error.Message);
        }
    }

    [SupportedOSPlatform("linux")]
    internal static int InstallLinuxCli(string? launcherArg, string? configArg, string? homeOverride = null, bool autoInstall = false)
    {
        if (LinuxFileAccess.EffectiveUserId == 0)
        {
            Console.Error.WriteLine("비root 등록 사용자 계정으로 실행하세요.");
            return 1;
        }
        var scriptBytes = ReadEmbeddedLinuxCliScript();
        var scriptSha256 = Convert.ToHexString(SHA256.HashData(scriptBytes)).ToLowerInvariant();
        var home = homeOverride ?? LinuxFileAccess.AccountHome();
        var binDir = Path.Combine(home, "bin");
        LogFileCleanup.EnsureLinuxBinDirectory(home, binDir);

        var target = Path.Combine(binDir, "uedt-linux");
        var configDir = Path.Combine(home, ".uedt-linux");
        var statePath = Path.Combine(configDir, "install.json");
        var existing = ReadLinuxCliState(configDir, home, statePath);
        var registration = existing is null
            ? new LinuxCliState(1, 0, [], scriptSha256)
            : existing with { WrapperSha256 = scriptSha256 };
        if (!string.IsNullOrWhiteSpace(configArg))
        {
            var running = Environment.ProcessPath ?? throw new IOException("실행 파일 경로를 확인할 수 없습니다.");
            var slot = LauncherSlotPaths.Find(Path.GetDirectoryName(running)!);
            var resolvedLauncher = Path.GetFullPath(launcherArg ??
                (slot is null ? running : Path.Combine(slot.Bootstrap, Path.GetFileName(running))));
            registration = BindLinuxCliRegistration(existing, resolvedLauncher, Path.GetFullPath(configArg),
                scriptSha256, preserveActive: autoInstall);
        }

        var unchanged = false;
        var targetAttributes = PortableUninstallFiles.Attributes(target);
        string? installedDigest = null;
        if (targetAttributes is { } attrs)
        {
            if ((attrs & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new LogFileCleanup.BoundaryException("링크 또는 폴더가 이미 있습니다: " + target);
            installedDigest = ReadLinuxCliDigest(target);
            unchanged = string.Equals(installedDigest, scriptSha256, StringComparison.Ordinal);
            if (!unchanged && (installedDigest is null || !string.Equals(installedDigest, existing?.WrapperSha256, StringComparison.Ordinal)))
            {
                Console.Error.WriteLine($"안내 · {target}의 내용이 설치 기록과 달라 보존했습니다. 파일을 다른 곳으로 옮긴 뒤 UeDtLauncher install-cli를 다시 실행하세요.");
                return autoInstall ? 0 : 4;
            }
        }

        LogFileCleanup.EnsureLinuxReceiptDirectory(home, configDir);
        if (!unchanged)
        {
            var temp = Path.Combine(binDir, ".uedt-linux." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                var options = new FileStreamOptions
                {
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.Write,
                    Share = FileShare.None,
                    UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                };
                using (var output = new FileStream(temp, options))
                {
                    output.Write(scriptBytes);
                    output.Flush(flushToDisk: true);
                }
                if (installedDigest is not null && !string.Equals(ReadLinuxCliDigest(target), installedDigest, StringComparison.Ordinal))
                    throw new LogFileCleanup.BoundaryException("설치 중 짧은 명령이 바뀌어 보존했습니다: " + target);
                File.Move(temp, target, overwrite: installedDigest is not null);
                RuntimeStatePersistence.FlushLinuxDirectory(binDir);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }

        if (!unchanged || registration != existing)
            JsonFiles.WritePrivateAsync(statePath, registration, overwrite: true).GetAwaiter().GetResult();

        if (!autoInstall || !unchanged)
        {
            Console.Out.WriteLine($"설치 완료 · {target} ({LauncherBuildInfo.Version})");
        }
        if (homeOverride is null && (!autoInstall || !unchanged && Console.IsInputRedirected))
            OfferLinuxCliPath(autoInstall);
        return 0;
    }

    private static void OfferLinuxCliPath(bool showOnly)
    {
        try
        {
            using var source = typeof(Program).Assembly.GetManifestResourceStream("UeDtLauncher.LinuxCli.ShortCommandPath");
            if (source is not null)
            {
                using var reader = new StreamReader(source, Encoding.UTF8);
                var start = new ProcessStartInfo("/usr/bin/python3") { UseShellExecute = false };
                start.ArgumentList.Add("-I");
                start.ArgumentList.Add("-B");
                start.ArgumentList.Add("-c");
                start.ArgumentList.Add(reader.ReadToEnd().Replace("\r\n", "\n"));
                start.ArgumentList.Add("uedt-linux");
                if (showOnly) start.ArgumentList.Add("--show-only");
                using var process = Process.Start(start);
                process?.WaitForExit();
                if (process?.ExitCode == 0) return;
            }
        }
        catch (Exception error) when (error is Win32Exception or IOException) { }
        Console.Out.WriteLine("안내 · 로그인 시작 파일에 export PATH=\"$HOME/bin:$PATH\"를 한 번 넣고 같은 계정으로 다시 로그인하세요.");
        Console.Out.WriteLine("열려 있는 셸에서는 ~/bin/uedt-linux로 같은 명령을 실행할 수 있습니다.");
    }

    [SupportedOSPlatform("linux")]
    private static string? ReadLinuxCliDigest(string target)
    {
        using var stream = LinuxFileAccess.OpenRegular(target, write: false, singleLink: true);
        var info = LinuxFileAccess.Inspect(stream.SafeFileHandle);
        if (info.Uid != LinuxFileAccess.EffectiveUserId)
            throw new LogFileCleanup.BoundaryException($"현재 계정이 소유하지 않은 파일입니다: {target} (소유자 UID {info.Uid})");
        var buffer = new byte[MaxManagedCliBytes + 1];
        var read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        return read > MaxManagedCliBytes ? null : Convert.ToHexString(SHA256.HashData(buffer.AsSpan(0, read))).ToLowerInvariant();
    }

    internal static byte[] ReadEmbeddedLinuxCliScript()
    {
        using var stream = typeof(Program).Assembly.GetManifestResourceStream(EmbeddedLinuxCliResource)
            ?? throw new InvalidOperationException("내장 uedt-linux 스크립트를 찾을 수 없습니다.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var normalized = reader.ReadToEnd().Replace("\r\n", "\n");
        return Encoding.UTF8.GetBytes(normalized);
    }

    private sealed record LinuxCliEntry(string Launcher, string Config, string? InstallDir = null)
    {
        [JsonExtensionData]
        public Dictionary<string, JsonElement>? AdditionalFields { get; init; }
    }

    private sealed record LinuxCliState(int Schema, int Active, List<LinuxCliEntry> Installations, string? WrapperSha256 = null)
    {
        [JsonExtensionData]
        public Dictionary<string, JsonElement>? AdditionalFields { get; init; }
    }

    [SupportedOSPlatform("linux")]
    private static LinuxCliState? ReadLinuxCliState(string configDir, string home, string statePath)
    {
        if (PortableUninstallFiles.Attributes(configDir) is null) return null;
        LogFileCleanup.EnsureLinuxReceiptDirectory(home, configDir);
        if (PortableUninstallFiles.Attributes(statePath) is null) return null;
        using var input = LinuxFileAccess.OpenRegular(statePath, write: false, singleLink: true);
        var info = LinuxFileAccess.Inspect(input.SafeFileHandle);
        if (info.Uid != LinuxFileAccess.EffectiveUserId || (info.Mode & 0x12) != 0 || input.Length > 1024 * 1024)
            throw new LogFileCleanup.BoundaryException("기존 uedt-linux 설정 파일의 소유자, 권한 또는 크기를 확인하세요: " + statePath);
        LinuxCliState? existing;
        try
        {
            existing = JsonSerializer.Deserialize<LinuxCliState>(input, JsonFiles.Options);
        }
        catch (JsonException)
        {
            throw new LogFileCleanup.BoundaryException("기존 uedt-linux 설정 파일을 읽을 수 없어 보존했습니다: " + statePath);
        }
        if (existing is not { Schema: 1, Installations: not null } ||
            existing.Installations.Any(entry => entry is not { Launcher: { } launcher, Config: { } config } ||
                !Path.IsPathFullyQualified(launcher) || !Path.IsPathFullyQualified(config) ||
                launcher.Contains('\0') || config.Contains('\0')))
            throw new LogFileCleanup.BoundaryException("기존 uedt-linux 설정 파일 형식을 확인할 수 없어 보존했습니다: " + statePath);
        return existing;
    }

    private static LinuxCliState BindLinuxCliRegistration(LinuxCliState? existing, string launcher, string config,
        string wrapperSha256, bool preserveActive)
    {
        var entries = existing is null ? new List<LinuxCliEntry>() : new List<LinuxCliEntry>(existing.Installations);
        var existingActive = existing is not null && existing.Active >= 0 && existing.Active < entries.Count
            ? existing.Active : (int?)null;
        var installDir = Path.GetDirectoryName(launcher);
        var idx = entries.FindIndex(e =>
            string.Equals(Path.GetFullPath(e.Launcher), launcher, StringComparison.Ordinal) &&
            string.Equals(Path.GetFullPath(e.Config), config, StringComparison.Ordinal));
        if (idx >= 0)
        {
            entries[idx] = entries[idx] with { Launcher = launcher, Config = config, InstallDir = installDir };
        }
        else
        {
            entries.Add(new(launcher, config, installDir));
            idx = entries.Count - 1;
        }
        var finalActive = preserveActive && existingActive.HasValue ? existingActive.Value : idx;
        return new LinuxCliState(1, finalActive, entries, wrapperSha256) { AdditionalFields = existing?.AdditionalFields };
    }
}
