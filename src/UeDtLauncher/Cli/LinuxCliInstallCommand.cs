using System.Reflection;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace UeDtLauncher;

public static partial class Program
{
    private const string InstallCliUsage = "install-cli [--launcher <기본 런처>] [--config <등록 설정>]";
    private const string EmbeddedLinuxCliResource = "UeDtLauncher.LinuxCli.uedt-linux";
    private const string ManagedLinuxCliMarker = "# UE-DT-LAUNCHER-CLI-MANAGED";
    private const string LegacyManagedLinuxCliDocstring = "\"\"\"UE-DT Linux portable launcher short command (uedt-linux).\"\"\"";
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
        catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error))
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
        catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error) || error is InvalidOperationException)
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
        var unchanged = false;
        if (PortableUninstallFiles.Attributes(target) is { } attrs)
        {
            if ((attrs & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new LogFileCleanup.BoundaryException("링크 또는 폴더가 이미 있습니다: " + target);
            var (managed, sameContent) = InspectExistingLinuxCli(target, scriptBytes);
            if (!managed)
            {
                Console.Error.WriteLine($"안내 · {target}는 다른 도구가 만든 파일이므로 덮지 않았습니다.");
                return autoInstall ? 0 : 4;
            }
            unchanged = sameContent;
        }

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
                File.Move(temp, target, overwrite: true);
                RuntimeStatePersistence.FlushLinuxDirectory(binDir);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }

        if (!string.IsNullOrWhiteSpace(configArg))
        {
            var running = Environment.ProcessPath ?? throw new IOException("실행 파일 경로를 확인할 수 없습니다.");
            var slot = LauncherSlotPaths.Find(Path.GetDirectoryName(running)!);
            var resolvedLauncher = Path.GetFullPath(launcherArg ??
                (slot is null ? running : Path.Combine(slot.Bootstrap, Path.GetFileName(running))));
            var resolvedConfig = Path.GetFullPath(configArg);
            SaveLinuxCliRegistration(home, resolvedLauncher, resolvedConfig, scriptSha256, preserveActive: autoInstall);
        }

        if (!autoInstall || !unchanged)
        {
            Console.Out.WriteLine($"설치 완료 · {target} ({LauncherBuildInfo.Version})");
        }
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        var pathEntries = pathEnv.Split(':', StringSplitOptions.RemoveEmptyEntries);
        var hasBin = pathEntries.Any(p => string.Equals(Path.GetFullPath(p), Path.GetFullPath(binDir), StringComparison.Ordinal));
        if (!hasBin && (!autoInstall || !unchanged))
        {
            Console.Out.WriteLine($"안내 · PATH에 {binDir}이 없습니다. 바로 실행하려면 다음을 적용하세요: export PATH=\"$HOME/bin:$PATH\"");
        }
        return 0;
    }

    [SupportedOSPlatform("linux")]
    private static (bool Managed, bool SameContent) InspectExistingLinuxCli(string target, byte[] expectedBytes)
    {
        using var stream = LinuxFileAccess.OpenRegular(target, write: false, singleLink: true);
        var info = LinuxFileAccess.Inspect(stream.SafeFileHandle);
        if (info.Uid != LinuxFileAccess.EffectiveUserId)
            throw new LogFileCleanup.BoundaryException($"현재 계정이 소유하지 않은 파일입니다: {target} (소유자 UID {info.Uid})");
        if (stream.Length > MaxManagedCliBytes) return (false, false);
        var buffer = new byte[stream.Length];
        var read = 0;
        while (read < buffer.Length)
        {
            var n = stream.Read(buffer, read, buffer.Length - read);
            if (n == 0) break;
            read += n;
        }
        var existing = buffer.AsSpan(0, read);
        var text = Encoding.UTF8.GetString(existing);
        var managed = text.Contains(ManagedLinuxCliMarker, StringComparison.Ordinal) ||
                      text.Contains(LegacyManagedLinuxCliDocstring, StringComparison.Ordinal);
        return (managed, managed && existing.SequenceEqual(expectedBytes));
    }

    internal static byte[] ReadEmbeddedLinuxCliScript()
    {
        using var stream = typeof(Program).Assembly.GetManifestResourceStream(EmbeddedLinuxCliResource)
            ?? throw new InvalidOperationException("내장 uedt-linux 스크립트를 찾을 수 없습니다.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var normalized = reader.ReadToEnd().Replace("\r\n", "\n");
        return Encoding.UTF8.GetBytes(normalized);
    }

    private sealed record LinuxCliEntry(string Launcher, string Config, string? InstallDir = null);
    private sealed record LinuxCliState(int Schema, int Active, List<LinuxCliEntry> Installations, string? WrapperSha256 = null);

    [SupportedOSPlatform("linux")]
    private static void SaveLinuxCliRegistration(string home, string launcher, string config, string wrapperSha256, bool preserveActive)
    {
        var configDir = Path.Combine(home, ".uedt-linux");
        LogFileCleanup.EnsureLinuxReceiptDirectory(home, configDir);
        var statePath = Path.Combine(configDir, "install.json");
        var entries = new List<LinuxCliEntry>();
        int? existingActive = null;
        if (PortableUninstallFiles.Attributes(statePath) is not null)
        {
            using var input = LinuxFileAccess.OpenRegular(statePath, write: false, singleLink: true);
            var info = LinuxFileAccess.Inspect(input.SafeFileHandle);
            if (info.Uid != LinuxFileAccess.EffectiveUserId || (info.Mode & 0x12) != 0)
                throw new LogFileCleanup.BoundaryException("기존 uedt-linux 설정 파일의 소유자 또는 권한을 확인하세요: " + statePath);
            LinuxCliState? existing;
            try
            {
                existing = JsonSerializer.Deserialize<LinuxCliState>(input, JsonFiles.Options);
            }
            catch (JsonException)
            {
                throw new LogFileCleanup.BoundaryException("기존 uedt-linux 설정 파일을 읽을 수 없어 보존했습니다: " + statePath);
            }
            if (existing is not { Schema: 1, Installations: not null })
                throw new LogFileCleanup.BoundaryException("기존 uedt-linux 설정 파일 형식을 확인할 수 없어 보존했습니다: " + statePath);
            entries.AddRange(existing.Installations);
            if (existing.Active >= 0 && existing.Active < entries.Count)
                existingActive = existing.Active;
        }
        var installDir = Path.GetDirectoryName(launcher);
        var idx = entries.FindIndex(e =>
            string.Equals(Path.GetFullPath(e.Launcher), launcher, StringComparison.Ordinal) &&
            string.Equals(Path.GetFullPath(e.Config), config, StringComparison.Ordinal));
        if (idx >= 0)
        {
            entries[idx] = new(launcher, config, installDir);
        }
        else
        {
            entries.Add(new(launcher, config, installDir));
            idx = entries.Count - 1;
        }
        var finalActive = preserveActive && existingActive.HasValue ? existingActive.Value : idx;
        JsonFiles.WritePrivateAsync(statePath, new LinuxCliState(1, finalActive, entries, wrapperSha256), overwrite: true).GetAwaiter().GetResult();
    }
}
