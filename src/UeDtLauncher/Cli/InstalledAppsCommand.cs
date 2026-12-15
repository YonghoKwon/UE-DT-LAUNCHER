using System.Text.Json;

namespace UeDtLauncher;

public static partial class Program
{
    private const string InstalledAppsUsage = "installed-apps [--config launcher.config.json] [--format text|json]";

    internal static int RunInstalledApps(string[] args)
    {
        string? path = null;
        try
        {
            CliArguments.Validate(args, ValueOptions);
            if (Has(args, "--help") || Has(args, "-h"))
            {
                PrintCommandHelp("installed-apps", Console.Out);
                return 0;
            }
            for (var index = 0; index < args.Length; index++)
            {
                if (args[index].ToLowerInvariant() is not ("--config" or "--format"))
                    throw new CliArgumentException("installed-apps의 옵션은 --help에서 확인하세요.");
                index++;
            }
            var format = Get(args, "--format") ?? "text";
            if (format is not ("text" or "json"))
                throw new CliArgumentException("--format에 text 또는 json을 지정하세요.");

            path = Path.GetFullPath(ClientConfigPath(args));
            using var cancellation = new ConsoleCancellation();
            var inventory = InstalledAppInventory.Read(path, cancellation.Token);
            if (!inventory.Supported)
            {
                Console.Error.WriteLine(InstalledAppInventory.ManagedMessage);
                return 4;
            }

            if (format == "json")
                MachineStdout().WriteLine(JsonSerializer.Serialize(new { SchemaVersion = 1, Inventory = inventory }, JsonFiles.Options));
            else PrintInstalledApps(Console.Out, inventory);
            return InstalledAppsExitCode(inventory);
        }
        catch (CliArgumentException error)
        {
            Console.Error.WriteLine(error.Message);
            return error.ExitCode;
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("설치 목록 조회를 취소했습니다.");
            return 130;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
            JsonException or ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Console.Error.WriteLine($"설치 목록을 읽을 수 없습니다. 설정 경로와 읽기 권한을 확인해 주세요. {path}");
            return 1;
        }
    }

    internal static int InstalledAppsExitCode(InstalledAppInventory inventory) => inventory.IsIncomplete ? 3 : 0;

    private static void PrintInstalledApps(TextWriter output, InstalledAppInventory inventory)
    {
        if (inventory.SharedFolders) output.WriteLine("다른 설정과 함께 쓰는 폴더입니다.");
        if (inventory.Folders.Count == 0)
            output.WriteLine(inventory.IsIncomplete ? "설치된 3D 앱 목록을 모두 확인할 수 없습니다." : "설치된 3D 앱이 없습니다.");
        foreach (var folder in inventory.Folders)
        {
            output.WriteLine($"{folder.Project} · {folder.Environment ?? "환경 확인 불가"}/{folder.Channel ?? "채널 확인 불가"} · " +
                $"{folder.Version ?? "버전 확인 불가"}{(folder.Previous ? " · 이전 버전 보관" : "")}");
            output.WriteLine($"  {folder.Path}");
            output.WriteLine($"  {InstalledAppText.Status(folder.Status)} · {InstalledAppText.Size(folder)}");
            foreach (var path in folder.BlockedPaths) output.WriteLine($"  읽기 제한 또는 손상된 기록 · {path}");
        }
        foreach (var path in inventory.BlockedPaths) output.WriteLine($"읽기 제한 · {path}");
        if (inventory.IsIncomplete) output.WriteLine("표시된 경로의 폴더와 읽기 권한을 확인해 주세요.");
        output.WriteLine(InstalledAppText.Total(inventory));
        if (inventory.Folders.Any(folder => !folder.RecordConfirmed && folder.Bytes.HasValue))
            output.WriteLine(InstalledAppText.UnverifiedTotal(inventory));
    }
}

internal static class InstalledAppText
{
    internal static string Status(InstalledAppStatus status) => status switch
    {
        InstalledAppStatus.Confirmed => "확인됨",
        InstalledAppStatus.FolderMissing => "폴더 없음",
        InstalledAppStatus.PartiallyRead => "일부 읽지 못함",
        _ => "설치 기록 확인 불가"
    };

    internal static string Size(InstalledAppFolder folder) => folder.Bytes is not { } bytes
        ? "용량 확인 불가"
        : $"{(folder.Status == InstalledAppStatus.PartiallyRead ? "확인된 용량 " : "")}{FormatSize(bytes)}";

    internal static string Total(InstalledAppInventory inventory) =>
        (inventory.IsIncomplete && !inventory.HasConfirmedBytes ? "확인된 용량 합계 없음"
            : $"{(inventory.IsIncomplete ? "확인된 용량 합계" : "합계")} {FormatSize(inventory.ConfirmedBytes)}") +
        (inventory.IncludesPrevious ? " · 이전 버전 보관 포함" : "");

    internal static string UnverifiedTotal(InstalledAppInventory inventory) =>
        $"설치 기록을 확인할 수 없는 폴더의 확인된 용량 {FormatSize(inventory.UnverifiedBytes)}";

    internal static string FormatSize(long bytes) => $"{DiskSpace.FormatBytes(bytes)} ({bytes:N0} B)";
}
