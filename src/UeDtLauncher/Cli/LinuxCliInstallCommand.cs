using System.Reflection;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;

namespace UeDtLauncher;

public static partial class Program
{
    private const string InstallCliUsage = "install-cli [--launcher <기본 런처>] [--config <등록 설정>]";
    private const string EmbeddedLinuxCliResource = "UeDtLauncher.LinuxCli.uedt-linux";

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
            return InstallLinuxCli(Get(args, "--launcher"), Get(args, "--config"));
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

    [SupportedOSPlatform("linux")]
    private static int InstallLinuxCli(string? launcherArg, string? configArg)
    {
        if (LinuxFileAccess.EffectiveUserId == 0)
        {
            Console.Error.WriteLine("비root 등록 사용자 계정으로 실행하세요.");
            return 1;
        }
        var scriptBytes = ReadEmbeddedLinuxCliScript();
        var home = LinuxFileAccess.AccountHome();
        var binDir = Path.Combine(home, "bin");
        LogFileCleanup.EnsureLinuxReceiptDirectory(home, binDir);

        var target = Path.Combine(binDir, "uedt-linux");
        if (PortableUninstallFiles.Attributes(target) is { } attrs)
        {
            if ((attrs & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new LogFileCleanup.BoundaryException("링크 또는 폴더가 이미 있습니다: " + target);
            var existingInfo = LinuxFileAccess.InspectPathIdentity(target);
            if (existingInfo is { } id && id.Uid != LinuxFileAccess.EffectiveUserId)
                throw new LogFileCleanup.BoundaryException($"현재 계정이 소유하지 않은 파일입니다: {target} (소유자 UID {id.Uid})");
        }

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

        if (!string.IsNullOrWhiteSpace(configArg))
        {
            var running = Environment.ProcessPath ?? throw new IOException("실행 파일 경로를 확인할 수 없습니다.");
            var slot = LauncherSlotPaths.Find(Path.GetDirectoryName(running)!);
            var resolvedLauncher = Path.GetFullPath(launcherArg ??
                (slot is null ? running : Path.Combine(slot.Bootstrap, Path.GetFileName(running))));
            var resolvedConfig = Path.GetFullPath(configArg);
            SaveLinuxCliRegistration(home, resolvedLauncher, resolvedConfig);
        }

        Console.Out.WriteLine($"설치 완료 · {target} ({LauncherBuildInfo.Version})");
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        var pathEntries = pathEnv.Split(':', StringSplitOptions.RemoveEmptyEntries);
        var hasBin = pathEntries.Any(p => string.Equals(Path.GetFullPath(p), Path.GetFullPath(binDir), StringComparison.Ordinal));
        if (!hasBin)
        {
            Console.Out.WriteLine($"안내 · PATH에 {binDir}이 없습니다. 바로 실행하려면 다음을 적용하세요: export PATH=\"$HOME/bin:$PATH\"");
        }
        return 0;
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
    private sealed record LinuxCliState(int Schema, int Active, List<LinuxCliEntry> Installations);

    [SupportedOSPlatform("linux")]
    private static void SaveLinuxCliRegistration(string home, string launcher, string config)
    {
        var configDir = Path.Combine(home, ".uedt-linux");
        LogFileCleanup.EnsureLinuxReceiptDirectory(home, configDir);
        var statePath = Path.Combine(configDir, "install.json");
        var entries = new List<LinuxCliEntry>();
        if (File.Exists(statePath))
        {
            try
            {
                using var input = LinuxFileAccess.OpenRegularRead(statePath);
                var existing = JsonSerializer.Deserialize<LinuxCliState>(input, JsonFiles.Options);
                if (existing is { Schema: 1, Installations: not null })
                    entries.AddRange(existing.Installations);
            }
            catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error)) { }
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
        JsonFiles.WritePrivateAsync(statePath, new LinuxCliState(1, idx, entries), overwrite: true).GetAwaiter().GetResult();
    }
}
