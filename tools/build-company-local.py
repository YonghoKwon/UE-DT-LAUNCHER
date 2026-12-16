"""Build an unsigned company rollout on Windows with local source and site values."""
import argparse
from contextlib import contextmanager
from datetime import datetime
import json
from importlib import import_module
import os
from pathlib import Path
import shutil
import stat
import subprocess
import sys
import tempfile
from uuid import uuid4

from ci_text import configure_console
from company_local_prerequisites import (
    READER_PROJECT, SBOM_VERSION, TARGETS, VERSION, WHEEL, WHEEL_PATH,
    RestoreError, check_wheel, digest, dotnet_environment, find_dotnet,
    prepare_offline, restore, restore_step, restore_target, run_build_step, snapshot_source, verify_offline,
)
import company_local_payload as payload
from company_local_payload import guide

configure_console()
REPO = Path(__file__).resolve().parents[1]
STORE = Path(os.environ.get("LOCALAPPDATA", Path.home() / "AppData/Local")) / "UE-DT-Launcher"
BUILD_HOME = STORE / "CompanyBuild"
SITE_VALUES = STORE / "CompanyRollout/site-values.json"
POWERSHELL = Path(os.environ.get("SystemRoot", "C:/Windows")) / "System32/WindowsPowerShell/v1.0/powershell.exe"
DEFAULT_VERSION = (REPO / "packaging/company-local-version.txt").read_text(encoding="ascii").strip()


def outside_repo(path):
    resolved = path.expanduser().resolve()
    if resolved.is_relative_to(REPO) or REPO.is_relative_to(resolved):
        raise ValueError("저장소 밖의 별도 폴더를 지정하세요.")
    for parent in (resolved, *resolved.parents):
        if os.path.lexists(parent / ".git"):
            raise ValueError("Git 작업 트리 밖의 폴더를 지정하세요.")
    return resolved


def new_output(path):
    resolved = outside_repo(path)
    if resolved.exists():
        raise ValueError(f"이미 있는 폴더입니다. 새 폴더를 지정하세요 · {resolved}")
    return resolved


@contextmanager
def work_directory(parent, prefix):
    directory = tempfile.TemporaryDirectory(prefix=prefix, dir=parent.resolve(strict=True), ignore_cleanup_errors=True)
    try:
        with directory as name:
            work = Path(name)
            if os.name == "nt":
                # Python's OWNER RIGHTS ACE is usable by Windows but SBOM checks for the account SID.
                work /= "work"
                guide.prepare_private_staging(work)
            yield work
    finally:
        if Path(directory.name).exists():
            print(f"정리할 임시 폴더 · {directory.name}", file=sys.stderr)


def read_company_values(values_file, version):
    values = {}
    saved = values_file.exists()
    if saved:
        if values_file.resolve(strict=True) != values_file or not values_file.is_file():
            raise ValueError("저장된 회사 값 파일 경로를 확인하세요.")
        original = values_file.read_bytes()
        if len(original) > 65536:
            raise ValueError("저장된 회사 값 파일이 너무 큽니다.")
        values = json.loads(original.decode("utf-8-sig"), object_pairs_hook=guide.unique_object)
        if not isinstance(values, dict) or not values.keys() <= guide.short_rollout_guide.ALL_VALUES.keys():
            raise ValueError("저장된 회사 값의 항목을 확인하세요.")
    missing = [name for name in guide.short_rollout_guide.VALUES if values.get(name) in (None, "")]
    for name in missing:
        values[name] = read_company_value(name)
    if not saved and version != "1.2.4" and sys.stdin.isatty():
        for name in guide.short_rollout_guide.NEW_LINUX_VALUES:
            if name not in values:
                values[name] = read_company_value(name)
                missing.append(name)
    return guide.short_rollout_guide.validate_values(values), bool(missing)


def read_company_value(name):
    description, example, _ = guide.short_rollout_guide.ALL_VALUES[name]
    label = f"{name} · {description}" if name in guide.short_rollout_guide.NEW_LINUX_VALUES else name
    return input(f"{label} (예: {example}) ").strip()


def validate_company_inputs(source, version, commit, values, changed):
    while True:
        try:
            payload.check_guide_inputs(source, version, commit, values)
            return changed
        except guide.short_rollout_guide.CompanyCommandLength as error:
            print(str(error))
            for name in error.fields:
                values[name] = read_company_value(name)
            guide.short_rollout_guide.validate_values(values)
            changed = True


def save_company_values(file, values):
    directory = outside_repo(file.parent)
    if not directory.exists():
        directory.parent.mkdir(parents=True, exist_ok=True)
        guide.prepare_private_staging(directory)
    temporary = directory / f".site-values-{uuid4().hex}.tmp"
    try:
        guide.write_new(temporary, json.dumps(values, ensure_ascii=False, indent=2) + "\n", private=True)
        os.replace(temporary, file)
    finally:
        temporary.unlink(missing_ok=True)


def run_prerequisites(args, work, sdk_version, offline):
    rows = {}
    rows["PowerShell"] = (POWERSHELL.is_file(), "Windows PowerShell 5.1", "Windows PowerShell 5.1을 확인하세요.")
    python_ok = sys.version_info >= (3, 10) and sys.maxsize > 2**32
    rows["Python"] = (python_ok, f"{sys.version.split()[0]} x64", "Python 3.10 이상 x64를 준비하세요.")
    git = shutil.which("git.exe")
    source = commit = None
    try:
        if not git:
            raise ValueError("Git for Windows 또는 PortableGit을 PATH에 넣으세요.")
        source, commit = snapshot_source(REPO, git, work)
        rows["Git"] = (True, "회사 Git checkout 확인", "")
    except (ValueError, subprocess.CalledProcessError) as error:
        rows["Git"] = (False, "", str(error))
    try:
        dotnet, found = find_dotnet(REPO, work, offline, sdk_version)
        rows[".NET SDK"] = (True, f"{sdk_version} · {found}", "")
    except (ValueError, OSError, subprocess.TimeoutExpired) as error:
        dotnet = None
        rows[".NET SDK"] = (False, "", str(error))
    wheel = None
    offline_message = ""
    mode = "온라인"
    try:
        wheel = check_wheel((offline / WHEEL) if args.offline_only else ((source or REPO) / WHEEL_PATH))
        rows["ELF 검사"] = (True, "pyelftools 0.32 · SHA-256 확인", "")
    except (OSError, ValueError):
        rows["ELF 검사"] = (False, "", "소스 또는 반입 폴더의 pyelftools 0.32 wheel을 확인하세요.")
    env = nuget_config = sbom = None
    if dotnet and source:
        online_work = work / "online"
        if not args.offline_only:
            try:
                env = dotnet_environment(online_work, dotnet, isolated=False)
                nuget_config = args.nuget_config
                sbom = restore(dotnet, source, env, online_work, nuget_config)
            except RestoreError as error:
                offline_message = str(error)
                if error.trust or not error.unavailable:
                    rows["NuGet" if error.step != "SBOM 도구" else "SBOM"] = (False, "", offline_message)
                else:
                    mode = "오프라인"
        else:
            mode = "오프라인"
        if mode == "오프라인":
            offline_work = work / "offline"
            try:
                nuget_config = verify_offline(offline, sdk_version)
                env = dotnet_environment(offline_work, dotnet)
                sbom = restore(dotnet, source, env, offline_work, nuget_config, offline=True)
            except (ValueError, OSError, RestoreError) as error:
                key = "SBOM" if isinstance(error, RestoreError) and error.step == "SBOM 도구" else "NuGet"
                reason = str(error) if isinstance(error, (ValueError, RestoreError)) else "오프라인 묶음 폴더를 확인하세요."
                rows[key] = (False, "", reason)
        if sbom and sbom.is_file():
            if mode == "오프라인":
                wheel = check_wheel(offline / WHEEL)
                rows["ELF 검사"] = (True, "pyelftools 0.32 · 반입 wheel", "")
            rows["NuGet"] = (True, mode + (f" · 온라인 원본 연결 불가" if offline_message and mode == "오프라인" else ""), "")
            rows["SBOM"] = (True, SBOM_VERSION, "")
    if "SBOM" in rows and "NuGet" not in rows:
        rows["NuGet"] = (True, mode, "")
    rows.setdefault("NuGet", (False, "", "SDK·Git·NuGet 원본 또는 오프라인 묶음을 확인하세요."))
    rows.setdefault("SBOM", (False, "", f"NuGet 복원이 되면 {SBOM_VERSION}을 준비합니다."))
    for name in ("PowerShell", ".NET SDK", "Python", "Git", "ELF 검사", "NuGet", "SBOM"):
        ok, found, action = rows[name]
        answer = f"있음 · {found}" if ok else f"없음 · {action}"
        print(f"{name} · {answer}", flush=True)
    missing = sum(not row[0] for row in rows.values())
    print(f"빌드 불가 · 빠진 것 {missing}개" if missing else "빌드 가능", flush=True)
    if missing:
        return None
    if not args.check_only:
        sys.path.insert(0, str(wheel))
    return dotnet, source, commit, env, nuget_config, sbom, mode == "오프라인"


def make_windows_archives(source, publish, assets):
    command = (
        "param() $ErrorActionPreference='Stop'; "
        "Import-Module -Name $env:UEDT_LOCAL_WINDOWS_MODULE -Force; "
        "New-LauncherPortableArchive (Join-Path $env:UEDT_LOCAL_PUBLISH 'windows/UeDtLauncher.exe') "
        "$env:UEDT_LOCAL_ASSETS General; "
        "New-LauncherPortableArchive (Join-Path $env:UEDT_LOCAL_PUBLISH 'windows-developer/UeDtLauncher.Developer.exe') "
        "$env:UEDT_LOCAL_ASSETS Developer"
    )
    env = {**os.environ, "UEDT_LOCAL_WINDOWS_MODULE": str(source / "scripts/WindowsPackaging.psm1"),
           "UEDT_LOCAL_PUBLISH": str(publish), "UEDT_LOCAL_ASSETS": str(assets)}
    run_build_step([POWERSHELL, "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", command],
                   source, env, "Windows 설치 ZIP 조립")


def build_payloads(work, tools, version, sdk_version):
    dotnet, source, commit, env, config, sbom, offline = tools
    publish = work / "publish"
    assets = work / "assets"
    assets.mkdir()
    for target in TARGETS:
        restore_target(dotnet, target, source, env, config, offline)
        run_build_step([dotnet, "publish", target.project_path(), "--no-restore", "--disable-build-servers",
                        "--runtime", target.rid,
                        *target.properties(), f"-p:LauncherVersion={version}", "-p:LauncherOfficialBuild=false",
                        f"-p:LauncherCompanyPortableBuild={str(target.single_file).lower()}",
                        f"-p:SourceRevisionId={commit}", "-p:LauncherReleasePrivacy=true", "-o", publish / target.name],
                       source, env, f"{target.name} 게시")
    reader_output = work / "metadata-reader"
    reader = reader_output / "CompanyReleaseMetadata.dll"
    restore_step(dotnet, ["restore", READER_PROJECT, "--disable-build-servers",
                          *(["-p:NuGetAudit=false"] if offline else [])],
                 source, env, "빌드 정보 확인 도구 복원", config, offline=offline)
    run_build_step([dotnet, "build", READER_PROJECT, "--no-restore", "--disable-build-servers",
                    "-c", "Release", "-o", reader_output],
                   source, env, "빌드 정보 확인 도구 빌드")
    payload.verify_identity(dotnet, reader, publish, version, commit)
    make_windows_archives(source, publish, assets)
    payload.assemble(work, version, commit, sdk_version, dotnet, reader)
    (assets / "SHA256SUMS.txt").unlink()
    run_build_step([sbom, "generate", "-b", assets, "-bc", source, "-pn", "UeDtLauncher", "-pv", version,
                    "-ps", "UE-DT", "-nsb", "https://ue-dt.local/sbom", "-mi", "SPDX:2.2"],
                   source, env, "SBOM 생성")
    validation = work / "sbom-validation.json"
    run_build_step([sbom, "validate", "-b", assets, "-o", validation, "-mi", "SPDX:2.2"],
                   source, env, "SBOM 검증")
    if json.loads(validation.read_bytes()).get("Result") != "Success":
        raise ValueError("SBOM 검증 결과를 확인하세요.")
    (assets / "_manifest/spdx_2.2/manifest.spdx.json").rename(assets / f"ue-dt-launcher-{version}.spdx.json")
    shutil.rmtree(assets / "_manifest")
    return assets, commit


def save_release(work, output, assets, version, commit, values):
    outside_repo(output)
    import_module("release-paths").verify_assets(assets, (work, REPO, Path.home()))
    document, records = payload.render_guide(assets, version, commit, values)
    release = work / "release"
    guide.prepare_private_staging(release)
    upload = release / "server-upload"
    install = release / "install"
    upload.mkdir()
    install.mkdir()
    upload_names = {"ue-dt-server-rhel84.tar.gz", "ue-dt-server-rhel84.tar.gz.sha256"}
    upload_names.update(f"ue-dt-launcher-{version}-{platform}.{ext}" for platform in ("windows-x64", "linux-x64")
                        for ext in ("zip", "release.json"))
    copied = {}
    for name, expected in records.items():
        path = (upload if name in upload_names else install) / name
        (assets / name).rename(path)
        if (path.stat().st_size, digest(path)) != expected:
            raise ValueError(f"출력 파일의 크기 또는 해시가 달라졌습니다 · {name}")
        copied[path.relative_to(release).as_posix()] = expected[1]
    if {path.name for path in upload.iterdir()} != upload_names:
        raise ValueError("서버 업로드 폴더에는 승인 파일 6개가 필요합니다.")
    name = guide.guide_name(version, private=True)
    guide.write_new(release / name, document, private=True)
    guide.write_new(release / "SHA256SUMS.txt", "".join(
        f"{sha}  {file}\n" for file, sha in sorted(copied.items())), private=True)
    release.rename(output)
    print(f"회사 로컬 빌드 · {version} · 서버 코드 {records[guide.SERVER][1][:16]}")
    print(f"서버 번들 SHA-256 · {records[guide.SERVER][1]}")
    print(f"서버 업로드 6개 · {output / 'server-upload'}")
    print(f"회사용 가이드 · {output / name}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--check-only", action="store_true")
    mode.add_argument("--prepare-offline-bundle", type=Path)
    parser.add_argument("--version")
    parser.add_argument("--output", type=Path)
    parser.add_argument("--offline-bundle", type=Path, default=BUILD_HOME / "offline")
    parser.add_argument("--offline-only", action="store_true")
    parser.add_argument("--nuget-config", type=Path)
    args = parser.parse_args()
    if os.name != "nt":
        raise ValueError("Windows x64 PowerShell에서 실행하세요.")
    if args.nuget_config:
        try:
            args.nuget_config = args.nuget_config.resolve(strict=True)
        except OSError:
            raise ValueError("지정한 NuGet 설정 파일을 확인하세요.") from None
    sdk_version = json.loads((REPO / "global.json").read_bytes())["sdk"]["version"]
    if args.prepare_offline_bundle:
        output = new_output(args.prepare_offline_bundle)
        output.parent.mkdir(parents=True, exist_ok=True)
        git = shutil.which("git.exe")
        if not git:
            raise ValueError("Git for Windows 또는 PortableGit을 PATH에 넣으세요.")
        with work_directory(output.parent, ".uedt-prepare-") as work:
            source, _ = snapshot_source(REPO, git, work)
            prepare_offline(output, source, work, sdk_version, args.nuget_config)
        return 0
    offline = outside_repo(args.offline_bundle)
    version = args.version
    if not args.check_only and version is None:
        version = input(f"빌드 버전 [{DEFAULT_VERSION}] ").strip() or DEFAULT_VERSION
    if version is not None and (not VERSION.fullmatch(version) or tuple(map(int, version.split("."))) < (1, 2, 4)):
        raise ValueError("회사 로컬 빌드는 1.2.4 이상 숫자 버전을 지정하세요.")
    default_output = BUILD_HOME / f"release-{version}-{datetime.now():%Y%m%d-%H%M%S}"
    output_arg = args.output
    if not args.check_only and output_arg is None:
        answer = input(f"새 출력 폴더 [{default_output}] ").strip()
        output_arg = Path(answer) if answer else default_output
    output = new_output(output_arg) if output_arg else outside_repo(default_output)
    values_file = outside_repo(SITE_VALUES) if not args.check_only else None
    parent = output.parent
    parent.mkdir(parents=True, exist_ok=True)
    with work_directory(parent, ".uedt-local-") as work:
        tools = run_prerequisites(args, work, sdk_version, offline)
        if tools is None:
            return 1
        if args.check_only:
            return 0
        # An 8.3 Windows path may resolve to its long name without involving a link.
        for entry in (STORE, SITE_VALUES.parent, SITE_VALUES):
            try:
                attributes = entry.lstat().st_file_attributes
            except FileNotFoundError:
                continue
            if attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT:
                raise ValueError("회사 값 폴더의 경로를 확인하세요. 링크는 사용할 수 없습니다.")
        values, changed = read_company_values(values_file, version)
        changed = validate_company_inputs(tools[1], version, tools[2], values, changed)
        assets, commit = build_payloads(work, tools, version, sdk_version)
        save_release(work, output, assets, version, commit, values)
        if changed:
            save_company_values(values_file, values)
    return 0


if __name__ == "__main__":
    try:
        sys.exit(main())
    except (ValueError, OSError, subprocess.SubprocessError, RestoreError) as error:
        print(f"회사 로컬 빌드 중단 · {error}", file=sys.stderr)
        sys.exit(1)
    except (EOFError, KeyboardInterrupt):
        print("회사 로컬 빌드를 중단했습니다.", file=sys.stderr)
        sys.exit(1)
