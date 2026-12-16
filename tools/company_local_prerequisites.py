"""Prepare and check the Windows tools and NuGet sources for a company-local release."""
from dataclasses import dataclass
import errno
import hashlib
from importlib import import_module
import json
import os
from pathlib import Path, PureWindowsPath
import re
import shutil
import subprocess
import urllib.error
import urllib.request
import zipfile
from ci_text import configure_console

configure_console()

SDK_HASH = "cce1dc5cfb2c5b73ddd9d3658f6009deb85be3a58dbec44a6dfe3910bb32b044ad2fc6bb28c77aded70c73270a204d207fe790dcb82ffca6c7b42c1335b51c21"
WHEEL = "pyelftools-0.32-py3-none-any.whl"
WHEEL_HASH = "013df952a006db5e138b1edf6d8a68ecc50630adbd0d83a2d41e7f846163d738"
WHEEL_PATH = Path("tools/vendor") / WHEEL
BOOTSTRAP_FILES = (
    ("python-3.12.10-amd64.exe", "https://www.python.org/ftp/python/3.12.10/",
     "67b5635e80ea51072b87941312d00ec8927c4db9ba18938f7ad2d27b328b95fb"),
    ("PortableGit-2.56.1.2-64-bit.7z.exe",
     "https://github.com/git-for-windows/git/releases/download/v2.56.1.windows.2/",
     "61c3b2828a05e801c8b0f70abfd6df3d8af8c25dfd117d96aadb28f6f326f391"),
)
ELF_NOTICE = "PYELFTOOLS-NOTICE.txt"
SBOM_PACKAGE = "Microsoft.Sbom.DotNetTool"
SBOM_VERSION = "4.1.5"
OFFLINE_CONFIG = "<configuration><packageSources><clear/><add key=\"bundle\" value=\"feed\"/></packageSources></configuration>\n"
AUTH_ERROR = re.compile(
    r"\b(?:401|403|407|NU30\d\d|NU31\d\d)\b|"
    r"\b(?:SSL|TLS|certificate|authentication|forbidden|unauthorized|signature)\b|"
    r"인증|서명|접근\s*거부|권한", re.I)
UNAVAILABLE = re.compile(
    r"connection (?:was )?refused|actively refused|no such host|name or service not known|"
    r"(?:temporary failure in |failed to resolve |failure in )name resolution|"
    r"(?:connection|request) (?:has )?timed out|network is unreachable|"
    r"연결(?:이|을)?\s*거부|호스트(?:를| 이름을)?\s*찾을 수 없|"
    r"이름\s*확인\s*실패|연결\s*시간(?:이)?\s*초과|네트워크(?:에)?\s*연결할 수 없", re.I)
SOURCE_ERROR = re.compile(r"(?m)(?=^[^\r\n]*\bNU1301\b(?![ \t]*:[ \t]{2}))")
VERSION = re.compile(r"(?:0|[1-9]\d{0,8})\.(?:0|[1-9]\d{0,8})\.(?:0|[1-9]\d{0,8})", re.ASCII)


@dataclass(frozen=True)
class PublishTarget:
    name: str
    project: str
    rid: str
    single_file: bool = False
    edition: str = "General"

    def properties(self):
        return ["-p:Configuration=Release", "-p:SelfContained=true",
                f"-p:PublishSingleFile={str(self.single_file).lower()}", f"-p:LauncherEdition={self.edition}"]

    def project_path(self):
        return Path("src") / self.project / (self.project + ".csproj")


TARGETS = (
    PublishTarget("server", "UeDtLauncher.DistributionServer", "linux-x64"),
    PublishTarget("cli", "UeDtLauncher", "linux-x64"),
    PublishTarget("linux", "UeDtLauncher", "linux-x64", True),
    PublishTarget("linux-developer", "UeDtLauncher", "linux-x64", True, "Developer"),
    PublishTarget("windows", "UeDtLauncher", "win-x64", True),
    PublishTarget("windows-developer", "UeDtLauncher", "win-x64", True, "Developer"),
)
READER_PROJECT = Path("tools/CompanyReleaseMetadata/CompanyReleaseMetadata.csproj")


def digest(path, algorithm="sha256"):
    value = hashlib.new(algorithm)
    with path.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            value.update(chunk)
    return value.hexdigest()


def sdk_zip(sdk_version):
    return f"dotnet-sdk-{sdk_version}-win-x64.zip"


def fetch(url, path, expected, algorithm="sha256"):
    with urllib.request.urlopen(url, timeout=30) as response, path.open("xb") as output:
        shutil.copyfileobj(response, output)
    if digest(path, algorithm) != expected:
        raise ValueError(f"SHA 해시 불일치 · {path.name}")


def check_wheel(path):
    if not path.is_file() or digest(path) != WHEEL_HASH:
        raise ValueError(f"{WHEEL} 파일과 SHA-256을 확인하세요.")
    return path


def dotnet_environment(work, dotnet, *, isolated=True):
    env = {**os.environ, "DOTNET_ROOT": str(dotnet.parent), "DOTNET_CLI_HOME": str(work / "dotnet-home"),
           "DOTNET_GENERATE_ASPNET_CERTIFICATE": "false", "DOTNET_CLI_TELEMETRY_OPTOUT": "1", "DOTNET_NOLOGO": "1"}
    if isolated:
        env.update(NUGET_PACKAGES=str(work / "packages"), NUGET_HTTP_CACHE_PATH=str(work / "http-cache"))
    else:
        # DOTNET_CLI_HOME is temporary. Keep the customary package cache outside it.
        env.setdefault("NUGET_PACKAGES", str(Path.home() / ".nuget/packages"))
    return env


def unpack_sdk(archive, destination):
    if digest(archive, "sha512") != SDK_HASH:
        raise ValueError(".NET SDK ZIP의 SHA-512가 다릅니다.")
    with zipfile.ZipFile(archive) as package:
        package.extractall(destination)
    return destination / "dotnet.exe"


def find_dotnet(root, work, offline, sdk_version):
    candidate = shutil.which("dotnet.exe")
    if candidate:
        result = subprocess.run([candidate, "--version"], cwd=root, capture_output=True,
                                encoding="utf-8", errors="replace", timeout=20,
                                env=dotnet_environment(work, Path(candidate)))
        if result.returncode == 0 and result.stdout.strip() == sdk_version:
            return Path(candidate), "설치된 SDK"
    archive = offline / sdk_zip(sdk_version)
    if archive.is_file():
        return unpack_sdk(archive, work / "sdk"), "반입 SDK"
    raise ValueError(f".NET SDK {sdk_version} x64 ZIP을 반입 폴더에 두거나 Microsoft SDK를 준비하세요.")


def snapshot_source(repo, git, work):
    prior = subprocess.check_output([git, "status", "--porcelain", "--untracked-files=all"], cwd=repo)
    if prior:
        raise ValueError("저장되지 않은 소스 변경이 있습니다. 깨끗한 회사 Git checkout에서 실행하세요.")
    commit = subprocess.check_output([git, "rev-parse", "--verify", "HEAD"], cwd=repo, encoding="ascii").strip()
    if not re.fullmatch(r"[a-f0-9]{40}", commit):
        raise ValueError("소스 커밋을 확인하세요.")
    source = work / "source"
    source.mkdir()
    archive = work / "source.zip"
    subprocess.run([git, "archive", "--format=zip", f"--output={archive}", commit], cwd=repo, check=True)
    with zipfile.ZipFile(archive) as tracked:
        tracked.extractall(source)
    return source, commit


class RestoreError(Exception):
    def __init__(self, step, result, *, offline=False):
        self.step = step
        self.trust = bool(AUTH_ERROR.search(result))
        source_errors = [part for part in SOURCE_ERROR.split(result) if re.search(r"\bNU1301\b", part)]
        self.unavailable = not self.trust and all(UNAVAILABLE.search(part) for part in (source_errors or [result]))
        codes = diagnostic_codes(result)
        hint = " · " + ", ".join(codes) if codes else ""
        if self.trust:
            reason = "인증·인증서·서명 오류. 승인된 원본의 권한과 신뢰 CA를 확인하세요."
        elif self.unavailable and not offline:
            reason = "공급원에 연결할 수 없습니다. 인터넷 또는 오프라인 묶음을 확인하세요."
        elif not offline:
            reason = "패키지 복원 원인을 확인하세요. 승인된 NuGet 원본의 연결·인증 및 필요한 패키지를 확인하세요."
        else:
            reason = "오프라인 복원에 실패했습니다. 반입 폴더와 디스크 상태를 확인하세요."
        super().__init__(f"{step} · {reason}{hint}")


def diagnostic_codes(output):
    return sorted(set(re.findall(r"\b(?:NU|CS|MSB|NETSDK)\d{4}\b", output)))


BUILD_FAILURES = (
    (r"not enough (?:free )?(?:disk )?space|disk (?:is )?full|no space left on device|disk quota exceeded|"
     r"디스크\s*(?:공간|용량)(?:이|가)?\s*부족|디스크가\s*가득",
     {39, 112}, {errno.ENOSPC, getattr(errno, "EDQUOT", errno.ENOSPC)}, "disk"),
    (r"being used by another process|used by another program|sharing violation|lock violation|"
     r"(?:다른|또 다른)\s*(?:프로세스|프로그램)[^\r\n]*사용 중|공유 위반|잠금 위반",
     {32, 33}, {errno.EBUSY}, "locked"),
    (r"access (?:is )?denied|access to the path [^\r\n]+? is denied|"
     r"permission denied|unauthorizedaccessexception|"
     r"(?:액세스|접근)(?:가|이)?\s*(?:[^\r\n]+?\s+)?거부|권한이?\s*(?:없|부족)",
     {5, 1314}, {errno.EACCES, errno.EPERM}, "permission"),
)
COMPILER_LOCATION = re.compile(
    r"(?im)^[ \t]*(?:\d+>[ \t]*)?([^\r\n]+?\.cs)\((\d{1,8})(?:,\d{1,8}){0,3}\)"
    r"[ \t]*:[ \t]*(?:error|오류)[ \t]+(CS\d{4})\b")


def compiler_location(output, source):
    root = source.resolve()
    for filename, line, code in COMPILER_LOCATION.findall(output):
        try:
            path = (root / filename).resolve()
            relative = path.relative_to(root).as_posix()
            if path.is_file() and re.fullmatch(r"[\w./ -]+\.cs", relative):
                return f"{relative}:{int(line)} · {code}"
        except (OSError, RuntimeError, ValueError):
            continue
    return None


def build_failure(step, status, output, source, env, error=None):
    codes = diagnostic_codes(output)
    hint = f" · {', '.join(codes[:5])}" if codes else ""
    summary = f"{step} · 종료 코드 {status}{hint}"
    winerrors = {int(code) for code in re.findall(r"(?i)\bWinError\s+(\d+)\b", output)}
    winerrors.update(int(code, 16) for code in re.findall(r"(?i)\b0x8007([0-9a-f]{4})\b", output))
    errnos = {int(code) for code in re.findall(r"(?i)\bErrno\s+(\d+)\b", output)}
    if error is not None:
        winerrors.add(getattr(error, "winerror", None))
        errnos.add(error.errno)
    for pattern, windows_codes, native_codes, kind in BUILD_FAILURES:
        if not (winerrors & windows_codes or errnos & native_codes or re.search(pattern, output, re.I)):
            continue
        if kind == "disk":
            paths = (getattr(error, "filename", None), source, env.get("TEMP"), env.get("NUGET_PACKAGES"))
            drives = sorted({PureWindowsPath(path).drive.upper() for path in paths
                             if path and re.fullmatch(r"[a-zA-Z]:", PureWindowsPath(path).drive)})
            where = ", ".join(drives) if drives else "빌드·임시 파일 저장소"
            return f"{summary}\n디스크 공간 부족 · {where}의 여유 공간을 확보한 뒤 다시 실행하세요."
        if kind == "locked":
            return f"{summary}\n파일 사용 중 · 백신 검사가 끝나면 편집기와 다른 빌드를 닫고 다시 실행하세요."
        return f"{summary}\n권한 부족 · 빌드·출력 폴더의 읽기 및 쓰기 권한을 확인하세요."
    location = compiler_location(output, source)
    if location or any(code.startswith("CS") for code in codes):
        detail = f" · {location}" if location else ""
        return f"{summary}\nC# 컴파일 오류{detail}\n표시된 소스 위치와 오류 코드를 확인하세요."
    return f"{summary}\n해당 단계의 SDK·NuGet 원본과 입력 상태를 확인하세요."


def run_build_step(argv, source, env, step):
    try:
        result = subprocess.run(argv, cwd=source, env=env, capture_output=True,
                                encoding="utf-8", errors="replace")
    except OSError as error:
        raise ValueError(build_failure(
            step, getattr(error, "winerror", None) or error.errno or 1, "", source, env, error)) from None
    output = result.stdout + "\n" + result.stderr
    if result.returncode:
        raise ValueError(build_failure(step, result.returncode, output, source, env))
    codes = diagnostic_codes(output)
    if codes:
        print(f"{step} · " + ", ".join(codes))


def restore_step(dotnet, args, source, env, step, config, *, offline=False):
    if config:
        args = [*args, "--configfile", config]
    try:
        result = subprocess.run([dotnet, *args], cwd=source, env=env, capture_output=True,
                                encoding="utf-8", errors="replace", timeout=None if offline else 150)
    except subprocess.TimeoutExpired as error:
        partial = b"\n".join(data for data in (error.stdout, error.stderr) if data)
        raise RestoreError(step, partial.decode("utf-8", errors="replace") + "\ntimed out", offline=offline) from error
    if result.returncode:
        raise RestoreError(step, result.stdout + result.stderr, offline=offline)


def restore_target(dotnet, target, source, env, config, offline):
    restore_step(dotnet, ["restore", target.project_path(), "--disable-build-servers",
                          "--runtime", target.rid, *target.properties(),
                          *(["-p:NuGetAudit=false"] if offline else [])],
                 source, env, target.name, config, offline=offline)


def restore(dotnet, source, env, work, config=None, *, offline=False):
    for target in TARGETS:
        restore_target(dotnet, target, source, env, config, offline)
    restore_step(dotnet, ["restore", READER_PROJECT, "--disable-build-servers",
                          *(["-p:NuGetAudit=false"] if offline else [])],
                 source, env, "빌드 정보 확인 도구", config, offline=offline)
    tool_path = work / "sbom-tools"
    restore_step(dotnet, ["tool", "install", "--tool-path", tool_path, SBOM_PACKAGE, "--version", SBOM_VERSION],
                 source, env, "SBOM 도구", config, offline=offline)
    return tool_path / "sbom-tool.exe"


def verify_offline(root, sdk_version):
    sums = root / "SHA256SUMS.txt"
    files = {}
    for line in sums.read_text(encoding="ascii").splitlines():
        match = re.fullmatch(r"([a-f0-9]{64})  (feed/[a-z0-9_.-]+\.nupkg|[A-Za-z0-9_.-]+)", line)
        if not match or match[2] in files:
            raise ValueError("오프라인 묶음의 SHA256SUMS.txt 형식을 확인하세요.")
        files[match[2]] = match[1]
    required = {sdk_zip(sdk_version), WHEEL, "NuGet.Config", ELF_NOTICE,
                f"feed/{SBOM_PACKAGE.lower()}.{SBOM_VERSION}.nupkg"}
    required.update(name for name, _, _ in BOOTSTRAP_FILES)
    actual = {path.relative_to(root).as_posix() for path in root.rglob("*") if path.is_file()}
    if not required <= files.keys() or actual != set(files) | {sums.name}:
        raise ValueError("오프라인 묶음의 파일이 빠졌거나 추가되었습니다. 원본 폴더를 다시 복사하세요.")
    for name, expected in files.items():
        path = root / name
        if path.resolve(strict=True) != path or digest(path) != expected:
            raise ValueError(f"오프라인 묶음 파일 해시를 확인하세요 · {name}")
    if (root / "NuGet.Config").read_bytes() != OFFLINE_CONFIG.encode("ascii"):
        raise ValueError("오프라인 NuGet 설정에서 폴더 피드만 사용해야 합니다.")
    return root / "NuGet.Config"


def prepare_offline(output, source, work, sdk_version, config):
    if sdk_version != "8.0.428":
        raise ValueError("global.json과 오프라인 묶음의 SDK SHA-512를 함께 업데이트하세요.")
    sdk_name = sdk_zip(sdk_version)
    sdk_archive = work / sdk_name
    fetch(f"https://builds.dotnet.microsoft.com/dotnet/Sdk/{sdk_version}/{sdk_name}", sdk_archive, SDK_HASH, "sha512")
    wheel = check_wheel(source / WHEEL_PATH)
    dotnet = unpack_sdk(sdk_archive, work / "sdk")
    env = dotnet_environment(work, dotnet)
    restore(dotnet, source, env, work, config)
    prepared = work / "offline-bundle"
    feed = prepared / "feed"
    feed.mkdir(parents=True)
    for name, base_url, expected in BOOTSTRAP_FILES:
        fetch(base_url + name, prepared / name, expected)
    shutil.copyfile(source / "tools/licenses" / ELF_NOTICE, prepared / ELF_NOTICE)
    for folder in (Path(env["NUGET_PACKAGES"]), work / "sbom-tools"):
        for package in folder.rglob("*.nupkg"):
            target = feed / package.name.lower()
            if not target.exists():
                shutil.copyfile(package, target)
            elif digest(target) != digest(package):
                raise ValueError(f"패키지 원본이 두 개입니다 · {package.name}")
    sdk_archive.rename(prepared / sdk_archive.name)
    shutil.copyfile(wheel, prepared / wheel.name)
    (prepared / "NuGet.Config").write_bytes(OFFLINE_CONFIG.encode("ascii"))
    checksum = import_module("write-release-checksums")
    checksum.write_manifest(prepared)
    verify_offline(prepared, sdk_version)
    prepared.rename(output)
    print(f"오프라인 묶음 · {output}")
    print(f"오프라인 묶음 SHA256SUMS.txt · {digest(output / 'SHA256SUMS.txt')}")
