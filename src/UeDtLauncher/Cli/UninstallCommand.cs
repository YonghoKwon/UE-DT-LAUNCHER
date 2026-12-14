using System.Security.Cryptography;
using System.Text.Json;

namespace UeDtLauncher;

public static partial class Program
{
    private const string UninstallUsage =
        "uninstall [--plan] [--config <설정>] [--launcher <설치 EXE/ELF>] [--remove-apps] [--remove-support-logs] [--format text|json] [--confirmation <확인 값>]";
    internal const int UninstallPartial = 3, UninstallRefused = 4, UninstallHandedOff = 5, UninstallCancelled = 130;

    internal static int RunUninstall(string[] args)
    {
        string? configuration = null;
        try
        {
            CliArguments.Validate(args, ValueOptions);
            if (Has(args, "--help") || Has(args, "-h"))
            {
                PrintCommandHelp("uninstall", Console.Out);
                return 0;
            }
            for (var index = 0; index < args.Length; index++)
            {
                switch (args[index].ToLowerInvariant())
                {
                    case "--config" or "--launcher" or "--format" or "--confirmation":
                        index++;
                        break;
                    case "--plan" or "--remove-apps" or "--remove-support-logs":
                        break;
                    default:
                        throw new CliArgumentException("uninstall --help에서 사용할 수 있는 옵션을 확인하세요.");
                }
            }
            var planning = Has(args, "--plan");
            var format = Get(args, "--format") ?? "text";
            var confirmation = Get(args, "--confirmation");
            if (format is not ("text" or "json") || planning && confirmation is not null)
                throw new CliArgumentException("--format 또는 --confirmation을 확인하세요.");
            var running = Environment.ProcessPath ?? throw new IOException();
            var slot = LauncherSlotPaths.Find(Path.GetDirectoryName(running)!);
            var executable = Path.GetFullPath(Get(args, "--launcher") ??
                (slot is null ? running : Path.Combine(slot.Bootstrap, Path.GetFileName(running))));
            if (slot is not null && !SafePath.FileSystemComparer.Equals(executable, Path.Combine(slot.Bootstrap, Path.GetFileName(running))))
                throw new IOException("활성 슬롯의 기본 런처 경로를 확인하세요.");
            configuration = Path.GetFullPath(Get(args, "--config") ?? DefaultUninstallConfig(executable));
            using var cancellation = new ConsoleCancellation();
            var request = new UninstallOptions(Has(args, "--remove-apps"), Has(args, "--remove-support-logs"));
            var initial = new PortableUninstall(configuration, executable, request).Read(cancellation.Token);
            if (slot is not null && !initial.Entries.Any(entry => entry.Remove && entry.File?.VerifiedSlot == true &&
                SafePath.FileSystemComparer.Equals(entry.Path, running)))
                initial = initial with { Blocks = [.. initial.Blocks, running + " · 이 슬롯의 서명 또는 단독 사용을 확인할 수 없습니다."] };
            PrintUninstallPlan(initial, format == "json");
            if (initial.Blocks.Length != 0) return UninstallRefused;
            if (planning) return 0;
            if (confirmation is null)
            {
                if (Console.IsInputRedirected)
                {
                    Console.Error.WriteLine("비대화형 실행에는 --plan에서 받은 확인 값을 --confirmation으로 넘기세요.");
                    return UninstallRefused;
                }
                Console.Error.Write("계획에 표시된 파일을 지우려면 ‘제거’를 입력하세요. ");
                if (Console.ReadLine() != "제거") return UninstallCancelled;
            }
            else if (!string.Equals(confirmation, initial.Confirmation, StringComparison.Ordinal))
            {
                Console.Error.WriteLine("확인 값이 계획과 다릅니다. --plan으로 대상과 경로를 다시 확인하세요.");
                return UninstallRefused;
            }

            return PortableUninstall.Start(initial, cancellation.Token);
        }
        catch (CliArgumentException error)
        {
            Console.Error.WriteLine(error.Message);
            return error.ExitCode;
        }
        catch (OperationCanceledException) { return UninstallCancelled; }
        catch (PortableUninstall.Refused error)
        {
            Console.Error.WriteLine(error.Message);
            return UninstallRefused;
        }
        catch (LogFileCleanup.BoundaryException error)
        {
            Console.Error.WriteLine($"제거를 시작하지 못했습니다. {error.Message}");
            return UninstallRefused;
        }
        catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error) || error is CryptographicException or
            KeyNotFoundException or FormatException)
        {
            Console.Error.WriteLine($"제거를 시작하지 못했습니다. 설치 및 등록 경로와 실행 중인 작업을 확인하세요. {configuration}");
            return UninstallRefused;
        }
        finally { Console.Out.Flush(); Console.Error.Flush(); }
    }

    internal static string DefaultUninstallConfig(string executable)
    {
        var root = Path.GetDirectoryName(executable)!;
        if (OperatingSystem.IsWindows())
        {
            var profile = EnrollmentWizard.WindowsUserConfiguration(root);
            if (File.Exists(profile)) return profile;
        }
        return Path.Combine(root, "launcher.config.json");
    }

    private static void PrintUninstallPlan(UninstallPlan plan, bool json)
    {
        if (json)
        {
            MachineStdout().WriteLine(JsonSerializer.Serialize(new { SchemaVersion = 1, Plan = plan }, JsonFiles.Options));
            return;
        }
        foreach (var entry in plan.Entries)
            Console.Out.WriteLine($"{(entry.Kind == "empty-directory" ? "비면 지움" : entry.Kind == "lock" ? "해제 뒤 지움" : entry.Remove ? "지움" : "남김")} · {entry.Path} · {entry.Reason} · " +
                (entry.Bytes is { } length ? $"{length:N0} B" : "크기 확인 불가"));
        foreach (var block in plan.Blocks) Console.Out.WriteLine("시작 거부 · " + block);
        if (plan.AppNotice is { } notice) Console.Out.WriteLine(notice);
        Console.Out.WriteLine($"{plan.ServerRegistration} PC 이름 · {plan.PcName}");
        Console.Out.WriteLine($"확인 값 · {plan.Confirmation}");
    }
}
