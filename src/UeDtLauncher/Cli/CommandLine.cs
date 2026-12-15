using System.Text.Json;

namespace UeDtLauncher;

public static partial class Program
{
    private static readonly string[] ValueOptions =
    [
        "--server", "--remote-incoming", "--remote-status", "--port", "--identity-file", "--upload-id", "--timeout",
        "--allowed-profiles",
        "--allowlist",
        "--app-id",
        "--auth",
        "--backup",
        "--build",
        "--base-url",
        "--base-url-root",
        "--cache",
        "--catalog",
        "--catalog-profile",
        "--channel",
        "--client",
        "--config",
        "--confirmation",
        "--launcher",
        "--credential-name",
        "--deployment-mode",
        "--destination-root",
        "--display-name",
        "--endpoint",
        "--entry-point",
        "--environment",
        "--executable-paths",
        "--format",
        "--hero-path",
        "--id",
        "--interval",
        "--key-id",
        "--kind",
        "--layout",
        "--manifest",
        "--manifest-signature-url",
        "--manifest-url",
        "--mode",
        "--name",
        "--notes",
        "--notes-file",
        "--operation-id",
        "--output",
        "--output-dir",
        "--package-dir",
        "--payload-root",
        "--platform",
        "--private-key",
        "--profile",
        "--project",
        "--project-id",
        "--project-profile",
        "--public-key",
        "--public-out",
        "--resume-id",
        "--resume",
        "--source",
        "--server-root",
        "--server-url",
        "--signing-key-id",
        "--storage",
        "--thumbnail-path",
        "--version",
        "--version-policy",
        "--zip",
    ];

    private static int UnknownCommand()
    {
        Console.Error.WriteLine("Unknown command. Use --help to list supported commands.");
        if (!OperatingSystem.IsLinux()) PrintHelp();
        return 1;
    }

    private static string Required(string[] args, string name)
    {
        var value = Get(args, name);
        if (string.IsNullOrWhiteSpace(value))
        {
            if (OperatingSystem.IsLinux())
                throw new CliArgumentException($"필수 옵션 {name}을 지정하세요.") { ExitCode = 1 };
            throw new ArgumentException($"Missing required argument: {name}");
        }
        return value;
    }

    private static string? Get(string[] args, string name)
        => CliArguments.Get(args, name);

    private static bool Has(string[] args, string name) => args.Any(arg => string.Equals(arg, name, StringComparison.OrdinalIgnoreCase));

    private const string RunUsage = "run [--config launcher.config.json] [--repair] [--no-launch] [--operation-id <32-hex-id>]";
    private const string DoctorUsage = "doctor [--config launcher.config.json] [--online | --summary] [--format json|text] [--output <파일>]";
    private const string QueryOptions = " [--config launcher.config.json] [--format text|json] [--output <파일>]";
    private const string InstallLocationShowUsage = "install-location show [--config launcher.config.json] [--output <파일>]";
    private const string InstallLocationSetUsage = "install-location set <폴더> [--config launcher.config.json] [--move-installed|--new-install] [--layout short|versioned|simple]";
    private const string InstallLocationAdoptUsage = "install-location adopt <절대 경로> --config <설정> [--layout simple|versioned] [--confirm-stopped] [--apply]";
    private const string VerifyInstallUsage = "doctor --verify-install --config <설정>";

    private static bool PrintCommandHelp(string command, TextWriter output)
    {
        switch (command)
        {
            case "pack":
                output.WriteLine("사용법: UeDtLauncher pack <ZIP|폴더> [--project-profile project.json] [--config <설정>]");
                output.WriteLine("프로젝트와 버전을 확인하고 원본 옆에 FTP용 파일 두 개를 만듭니다.");
                if (OperatingSystem.IsWindows()) output.WriteLine("PowerShell에서 직접 실행: .\\UeDtLauncher.exe pack \"UE 빌드.zip\" | Out-Host");
                return true;
            case "run":
                output.WriteLine("사용법: UeDtLauncher " + RunUsage);
                output.WriteLine("선택한 프로그램을 설치하거나 업데이트하고 실행합니다.");
                output.WriteLine("--no-launch를 붙이면 설치·업데이트까지만 진행합니다. --repair는 설치 파일을 검증·복구합니다.");
                output.WriteLine("Portable 다운로드 이어받기 캐시는 기본 4 GiB입니다. 설정을 0으로 지정하면 끕니다.");
                output.WriteLine("예: UeDtLauncher run --config ./launcher.config.json --no-launch");
                return true;
            case "doctor":
                output.WriteLine("사용법: UeDtLauncher " + DoctorUsage);
                if (OperatingSystem.IsLinux()) output.WriteLine("        UeDtLauncher " + VerifyInstallUsage);
                output.WriteLine("설정과 준비 상태를 점검합니다. --online을 붙이면 서버 연결도 점검합니다.");
                output.WriteLine("--summary는 이 PC의 버전, 업데이트 결과, 설치 위치, 미완료 작업을 보여 줍니다.");
                output.WriteLine("기본 출력은 JSON이며 --summary는 기본으로 텍스트를 표시합니다.");
                output.WriteLine("예: UeDtLauncher doctor --config ./launcher.config.json --format text");
                return true;
            case "list":
            case "status":
                output.WriteLine("사용법: UeDtLauncher " + command + QueryOptions);
                output.WriteLine(command == "list" ? "이 PC에 허용된 프로젝트, 트랙, 권장 버전과 받을 수 있는 버전을 조회합니다." :
                    "설정에서 선택한 트랙의 권장 버전, 설치 상태와 다음 명령을 조회합니다.");
                output.WriteLine("기본 출력은 text입니다. 파일 다운로드·설치·프로그램 실행은 하지 않습니다.");
                return true;
            case "installed-apps":
                output.WriteLine("사용법: UeDtLauncher " + InstalledAppsUsage);
                output.WriteLine("선택한 설정의 설치 폴더와 용량을 조회합니다. 폴더와 기록이 모두 사라진 앱은 나오지 않습니다.");
                output.WriteLine("종료 코드 0 조회 완료(설치 없음 포함), 3 일부 확인 불가, 4 관리형 미지원.");
                return true;
            case "uninstall":
                output.WriteLine(UninstallUsage);
                output.WriteLine("3D 앱과 확인·지원 로그는 기본으로 남깁니다. --plan에서 지울 경로와 확인 값을 확인하세요.");
                output.WriteLine("종료 코드 · 완료 0 / 일부 남음 3 / 시작 거부 4 / 취소 130");
                output.WriteLine("Windows 설치 EXE로 실행하면 인계 코드 5와 기록 경로를 반환합니다. 최종 코드는 외부 제거 프로세스가 반환합니다.");
                return true;
            case "install-location":
                output.WriteLine("사용법: UeDtLauncher " + InstallLocationShowUsage);
                output.WriteLine("        UeDtLauncher " + InstallLocationSetUsage);
                if (OperatingSystem.IsLinux()) output.WriteLine("        UeDtLauncher " + InstallLocationAdoptUsage);
                output.WriteLine("portable 설치 위치를 조회하거나 바꿉니다. 기존 설치는 --move-installed로 새 위치에 다시 설치한 뒤 전환합니다.");
                return true;
            default:
                return false;
        }
    }

    internal static void PrintHelp(TextWriter? output = null)
    {
        output ??= Console.Out;
        output.WriteLine("UE-DT-LAUNCHER");
        if (OperatingSystem.IsLinux()) output.WriteLine("명령별 안내: run --help · list --help · status --help · doctor --help");
        output.WriteLine();
        output.WriteLine("Current commands (distribution server mode):");
        output.WriteLine("설치·실행");
        output.WriteLine("  " + RunUsage);
        output.WriteLine("  " + InstallLocationShowUsage);
        output.WriteLine("  " + InstalledAppsUsage);
        output.WriteLine("  " + InstallLocationSetUsage);
        output.WriteLine("  gui [--config <display-config.json>] (also: --gui [--config <display-config.json>])");
        output.WriteLine("  shortcuts create --config <display-config.json> (Windows)");
        output.WriteLine("  --cli는 명령이 없으면 run을 사용합니다.");
        output.WriteLine();
        output.WriteLine("점검·복구");
        output.WriteLine("  list" + QueryOptions);
        output.WriteLine("  status" + QueryOptions);
        output.WriteLine("  " + DoctorUsage);
        output.WriteLine("  " + LogCleanupCommand.Help);
        output.WriteLine("  " + UninstallUsage);
        output.WriteLine("  doctor --update-folder (Windows)");
        output.WriteLine("  --version · --build-info · --active-launcher-path [--config <설정>]");
        output.WriteLine("  launcher-update status|undo [--config <설정>] (Windows 1.2.4 슬롯에서 첫 시작 실패 복구)");
        output.WriteLine("  update-check --expect <버전> --commit <커밋> --config <설정>");
        output.WriteLine("  diagnostics export --config launcher.config.json [--output <diagnostics.zip>]");
        output.WriteLine("  scheduled-check --config <config.json> (one query/status cycle; default disabled, explicit interval required; never installs/starts apps)");
        output.WriteLine("  runtime inspect --config <file> [--version <exact version>]");
        output.WriteLine("  runtime recover --config <file> --dry-run|--confirm-stopped [--version <exact version>] [--service-selection]");
        output.WriteLine("  rollback --config launcher.config.json [--list] [--backup <timestamp>]");
        output.WriteLine("  operation status --id <작업-ID> [--config portable.json] [--endpoint pipe-or-socket] [--output <파일>]");
        output.WriteLine("  operation cancel|resume|discard --id <작업-ID> [--config portable.json] [--endpoint pipe-or-socket]");
        output.WriteLine("  agent [status] [--endpoint <pipe-or-socket>] [--project <id>]");
        output.WriteLine("  agent <check|update|repair> [--endpoint <pipe-or-socket>] [--project <id>]");
        output.WriteLine("    For an exact release, specify --project <id> --version <version> [--environment prod] [--channel stable] [--platform windows-x64|linux-x64].");
        output.WriteLine("  import-install --config <legacy-config.json> --destination-root <app-root> [--apply]");
        output.WriteLine("    Preview by default. --apply copies the installation without deleting the source.");
        output.WriteLine();
        output.WriteLine("패키지·배포");
        output.WriteLine("  upload init --output upload.profile.json [--force]");
        output.WriteLine("  upload project-init --output demo.project.json [--force]");
        output.WriteLine("  upload check [--profile upload.profile.json] [--server user@host --remote-incoming /dt/store/incoming] [--port 22] [--identity-file path] [--format text|json]");
        output.WriteLine("    접속 프로필 또는 서버와 incoming 경로를 지정하세요. 명령줄 접속 옵션은 프로필 값보다 우선합니다.");
        output.WriteLine("    키 인증 전용(BatchMode): 비밀번호를 묻지 않습니다. 최초 호스트 키 등록은 터미널 ssh로 확인하세요.");
        output.WriteLine("  upload status --upload-id <ID> [--profile upload.profile.json] [--remote-status /dt/store/upload-status] [--wait] [--timeout <초>] [--interval <초>] [--format text|json]");
        output.WriteLine("    읽기 전용 SSH 조회. --wait 기본 제한 1800초, 간격 5초. 종료 0 성공, 1 조회 실패, 2 입력 오류, 3 검사 실패·거절, 4 제한시간 초과.");
        output.WriteLine("  upload --zip package.zip --project-id id --version version --platform windows-x64|linux-x64 --entry-point app [--profile upload.profile.json] [--server user@host --remote-incoming /dt/store/incoming] [--port 22] [--identity-file path] [--upload-id id] [--dry-run]");
        output.WriteLine("  upload --profile upload.profile.json --project-profile demo.project.json --zip Windows.zip --version 1.4.0 --notes-file notes.md --dry-run");
        output.WriteLine("  publish-package --project-id id --entry-point app --version version --source folder-or-zip [--platform windows-x64|linux-x64] [--config launcher.config.json] [--dry-run]");
        output.WriteLine("  publish-package --project-profile project.json --version version --source folder-or-zip [--build shipping|development] [--include-debug-symbols] --dry-run|--confirm");
        output.WriteLine("  publish-package --resume <saved-work-folder> [--config launcher.config.json]");
        output.WriteLine("    실제 접속 정보를 준비한 뒤 --dry-run을 빼면 전송합니다.");
        output.WriteLine("    명령줄 > 프로젝트 프로필 > 기본값. --project-profile만 주는 dry-run은 예시 접속 정보를 사용합니다.");
        output.WriteLine("    공통 메타데이터: --payload-root --display-name --environment --channel --executable-paths --hero-path --thumbnail-path");
        output.WriteLine("    --notes 또는 --notes-file <UTF-8 파일, 최대 64 KiB> 중 하나를 사용합니다.");
        output.WriteLine("    기본 출력: 한국어 요약. --format json으로 기존 JSON 출력. 진행 안내는 stderr에 표시합니다.");
        output.WriteLine("    성공 시 이번 실행의 작업 사본을 정리합니다. --keep-work로 보존할 수 있으며 실패 시에는 항상 보존합니다.");
        output.WriteLine("  prepare-package --project-profile project.json --version version --source folder-or-zip [--output-dir <new-folder>] [--build shipping|development] [--include-debug-symbols] [--dry-run]");
        output.WriteLine("    이 PC 에 파일만 만듭니다(업로드하지 않음). --dry-run은 미리보기만 출력합니다. 기존 --confirm도 사용할 수 있습니다.");
        output.WriteLine("  pack <ZIP|폴더> [--project-profile project.json] · FTP용 패키지 만들기");
        output.WriteLine("  release-metadata --zip <zip> --project-id <id> --version <version> --platform <platform> --entry-point <path> [--payload-root <path>] [--output <release.json>]");
        output.WriteLine("  release-metadata --project-profile demo.project.json --zip Windows.zip --version 1.4.0 [--notes-file notes.md] [--output release.json]");
        output.WriteLine("  release-metadata --project-profile project.json --zip package.zip --version version [--build shipping|development] [--include-debug-symbols] --dry-run|--confirm --output-dir <new-folder>");
        output.WriteLine("    Optional metadata: --display-name --environment --channel --executable-paths --hero-path --thumbnail-path");
        output.WriteLine("    Use either --notes <text> or --notes-file <UTF-8 file, up to 64 KiB>.");
        output.WriteLine();
        output.WriteLine("고급 명령");
        output.WriteLine("    Windows PowerShell 텍스트: --powershell <명령> | ForEach-Object { ConvertFrom-Json $_ }");
        output.WriteLine("    Windows PowerShell 5.1의 텍스트 파이프는 콘솔 코드 페이지를 따릅니다. 한글을 지원하지 않는 코드 페이지에서는 --powershell을 사용하세요.");
        output.WriteLine("    Windows PowerShell JSON 문서는 출력 전체를 ConvertFrom-Json으로 읽습니다.");
        output.WriteLine("    --error-details: 메시지와 스택을 제외한 예외 유형을 표시합니다.");
        output.WriteLine("  sample-config --output launcher.config.json [--mode distribution|managed-client|legacy-catalog] [--force]");
        output.WriteLine("    managed-client: --project-id id [--platform windows-x64|linux-x64] [--environment prod|dev] [--channel stable|beta|dev] [--version-policy latest|exact] [--version exact-version]");
        output.WriteLine("    [--server-url http://updates.example.com] [--project-id id] [--platform windows-x64|linux-x64] [--profile general|developer]");
        output.WriteLine("    [--deployment-mode managed-agent|portable] [--auth request-signature-v1|bearer] [--credential-name name] [--signing-key-id id] [--public-key path]");
        output.WriteLine("  credential keygen --name name --key-id pc-key --public-out device-public.json [--storage managed|portable]");
        output.WriteLine("  enroll prepare --name name --key-id id --client pc-id --output folder [--address IPv4] [--storage managed|portable] [--force]");
        output.WriteLine("  enroll finish --server-url origin --project-id id --platform windows-x64|linux-x64 --credential-name name --signing-key-id id --public-key pem --output config.json [--storage managed|portable] [--force]");
        output.WriteLine("  enroll prepare --profile company-enrollment.json --name pc-id --output folder");
        output.WriteLine("  enroll finish --profile company-enrollment.json --session folder/enrollment-session.json --output config.json");
        output.WriteLine("  enroll reset --profile company-enrollment.json --session folder/enrollment-session.json --output config.json [--rejection <서버 거절 결과>]");
        output.WriteLine("    Managed: protected release-public.pem in Agent config. Finish saves <output>.doctor.json.");
        output.WriteLine("  credential repair-permissions --name name --dry-run|--apply [--storage managed|portable]");
        output.WriteLine("  credential <set|status|delete> --name <credential-name>");
        output.WriteLine("  generate-signing-key --private-key <private.pem> --public-key <public.pem>");
        output.WriteLine();
        output.WriteLine("Compatibility commands (static Manifest/Catalog mode):");
        output.WriteLine("  generate-manifest --package-dir <dir> --base-url <url> --entry-point <relative path> --version <version> [--app-id <id>] --output <manifest.json>");
        output.WriteLine("  update-catalog --catalog <catalog.json> --project-id <id> --version <version> --environment <prod|dev> --channel <stable|beta|dev> --platform <windows-x64|linux-x64> --manifest-url <url> [--display-name <name>] [--allowed-profiles general,developer] [--notes <text>] [--set-latest] [--remove] [--remove-project-if-empty]");
        output.WriteLine("  list-releases --catalog <catalog.json> [--project <id>]");
        output.WriteLine("  generate-nginx-acl --allowlist <project-ip-allowlist.json> [--output <acl.conf>]");
        output.WriteLine("  sign-manifest --manifest <manifest.json> --private-key <private.pem> [--key-id <id>] --output <manifest.json.sig>");
        output.WriteLine("  service --config launcher.config.json [--interval <seconds>] [--once]");
        output.WriteLine("  publish-release --package-dir <dir> --server-root <dir> --base-url-root <url> --project-id <id> --version <version> --platform <platform> --entry-point <path> --private-key <pem> --key-id <id> [--dry-run] [--replace] [--set-latest]");
    }
}
