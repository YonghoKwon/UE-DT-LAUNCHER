#!/usr/bin/env python3
"""Install an independently SHA-256-verified Linux x64 portable launcher."""

import argparse
import gzip
import hashlib
import json
import os
from pathlib import Path
import platform
import re
import shlex
import shutil
import stat
import subprocess
import sys
import tarfile
import tempfile


LAUNCHER = "UeDtLauncher"
ARCHIVE_LIMIT = 512 * 1024 * 1024
TAR_LIMIT = ARCHIVE_LIMIT + 1024 * 1024
BLOCK = 1024 * 1024
MIN_GLIBC = (2, 28)
DEFAULT_DIR = "/dt/uedt/launcher"
PROTECTED_ROOTS = ("/etc", "/usr", "/bin", "/sbin", "/lib", "/lib64",
                   "/opt/ue-dt-launcher", "/var/lib/ue-dt-launcher")


class InstallError(Exception):
    pass


def message(text, stream=None):
    output = sys.stdout if stream is None else stream
    output.buffer.write((text + "\n").encode("utf-8", errors="backslashreplace"))
    output.buffer.flush()


def copy_bounded(source, destination, limit, digest=None):
    total = 0
    while True:
        chunk = source.read(BLOCK)
        if not chunk:
            return total
        total += len(chunk)
        if total > limit:
            raise InstallError("파일이 설치기의 크기 상한을 초과합니다.")
        if digest is not None:
            digest.update(chunk)
        destination.write(chunk)


def verified_launcher(archive, expected, work):
    if not re.fullmatch(r"[0-9a-fA-F]{64}", expected):
        raise InstallError("승인된 SHA-256 값 64자를 --sha256에 입력하세요.")
    digest = hashlib.sha256()
    compressed = work / "verified.tar.gz"
    with open_regular(archive) as original, compressed.open("xb") as snapshot:
        copy_bounded(original, snapshot, ARCHIVE_LIMIT, digest)
    if digest.hexdigest() != expected.lower():
        raise InstallError("아카이브 SHA-256이 일치하지 않습니다. 승인된 사본을 다시 받으세요.")

    tar_path = work / "verified.tar"
    with gzip.open(str(compressed), "rb") as stream, tar_path.open("xb") as raw:
        copy_bounded(stream, raw, TAR_LIMIT)
    payload = work / LAUNCHER
    with tar_path.open("rb") as raw, tarfile.open(fileobj=raw, mode="r:") as bundle:
        member = bundle.next()
        if (member is None or member.name != LAUNCHER or member.type != tarfile.REGTYPE
                or member.offset != 0 or member.offset_data != tarfile.BLOCKSIZE
                or not 0 < member.size <= ARCHIVE_LIMIT):
            raise InstallError("아카이브에는 최상위 UeDtLauncher 일반 파일 하나만 있어야 합니다.")
        with bundle.extractfile(member) as source, payload.open("xb") as target:
            if copy_bounded(source, target, member.size) != member.size:
                raise InstallError("아카이브의 런처 파일 크기가 일치하지 않습니다.")
        end = member.offset_data + ((member.size + 511) // 512) * 512
        raw.seek(end)
        if raw.read(1024) != bytes(1024) or any(any(block) for block in iter(lambda: raw.read(BLOCK), b"")):
            raise InstallError("추가 엔트리 또는 잘못된 tar 종료 데이터가 있습니다.")
    payload.chmod(0o700)
    return payload


def open_regular(path, require_owner=False):
    fd = os.open(str(path), os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
    info = os.fstat(fd)
    if not stat.S_ISREG(info.st_mode) or (require_owner and info.st_uid != os.geteuid()):
        os.close(fd)
        raise InstallError("일반 파일과 현재 사용자 소유권을 확인하세요: " + str(path))
    return os.fdopen(fd, "rb")


def version_tuple(text):
    return tuple(int(piece) for piece in text.split("."))


def check_elf(path, host, env):
    with path.open("rb") as source:
        header = source.read(20)
    if (len(header) != 20 or header[:6] != b"\x7fELF\x02\x01"
            or header[18:20] != b"\x3e\x00"):
        raise InstallError("Linux x86-64 ELF64 실행 파일이 필요합니다.")
    try:
        scan = subprocess.run(["readelf", "--wide", "--version-info", str(path)],
                              stdout=subprocess.PIPE, stderr=subprocess.PIPE, env=env, timeout=30)
    except FileNotFoundError:
        raise InstallError("glibc 검사에 readelf(binutils)가 필요합니다. 환경 담당자에게 확인하세요.")
    if scan.returncode != 0:
        raise InstallError("실행 파일의 ELF 버전 정보를 검사할 수 없습니다.")
    # Definitions are exported symbols. Only the version-needs section constrains the host.
    needs = scan.stdout.split(b"Version needs section", 1)
    required = max([version_tuple(v.decode("ascii")) for v in re.findall(rb"\bGLIBC_(\d+(?:\.\d+)+)\b", needs[1])]
                   if len(needs) > 1 and needs[1] else [MIN_GLIBC], default=MIN_GLIBC)
    if host < required:
        raise InstallError("glibc {} 이상이 필요합니다.".format(".".join(map(str, required))))


def probe_launcher(payload, config, work, host):
    extracted = work / "native"
    env = {"PATH": os.environ.get("PATH", os.defpath), "LC_ALL": "C",
           "HOME": str(work), "DOTNET_BUNDLE_EXTRACT_BASE_DIR": str(extracted)}
    check_elf(payload, host, env)
    args = [str(payload), "--portable-install-info"]
    if config.exists() or config.is_symlink():
        # The probe reads an isolated snapshot. Never place the user's config beside the staged executable.
        snapshot = work / "requested-config.json"
        with open_regular(config) as original, snapshot.open("xb") as copy:
            copy_bounded(original, copy, BLOCK)
        args += ["--config", str(snapshot)]
    result = subprocess.run(args, stdout=subprocess.PIPE, stderr=subprocess.PIPE, cwd=str(work),
                            env=env, timeout=30)
    if result.returncode != 0:
        raise InstallError("게시본 시작 또는 portable 설정 검사에 실패했습니다. 호스트 런타임과 설정을 확인하세요.")
    try:
        info = json.loads(result.stdout.decode("utf-8"))
        valid = (info["schemaVersion"] == 1 and info["platform"] == "linux-x64"
                 and info["edition"] == "General" and isinstance(info["version"], str)
                 and info["version"] and not any(ord(c) < 32 for c in info["version"])
                 and info["defaultResumeCacheBytes"] == 4 * 1024 ** 3
                 and type(info["resumeCacheBytes"]) is int and 0 <= info["resumeCacheBytes"] <= 512 * 1024 ** 3
                 and info["resumeCacheSource"] in ("default", "configured"))
    except (ValueError, TypeError, KeyError):
        valid = False
    if not valid:
        raise InstallError("설치 및 이어받기 정책 확인을 지원하는 Linux 게시본이 필요합니다.")
    if extracted.exists():
        for item in extracted.rglob("*"):
            if item.is_file():
                with item.open("rb") as native:
                    is_elf = native.read(4) == b"\x7fELF"
                if is_elf:
                    check_elf(item, host, env)
    return info, len(args) > 2


def check_destination(directory, create=False):
    if any(directory == Path(root) or Path(root) in directory.parents for root in PROTECTED_ROOTS):
        raise InstallError("운영체제 또는 관리형 설치 경로입니다. 사용자 전용 디렉터리를 선택하세요.")
    if os.environ.get("UE_DT_AGENT_DATA_ROOT"):
        managed = Path(os.path.abspath(os.environ["UE_DT_AGENT_DATA_ROOT"]))
        if directory == managed or managed in directory.parents:
            raise InstallError("관리형 데이터 디렉터리를 portable 설치에 사용할 수 없습니다.")
    for path in tuple(reversed(directory.parents)) + (directory,):
        try:
            info = path.lstat()
        except FileNotFoundError:
            if not create:
                continue
            path.mkdir(mode=0o700)
            info = path.lstat()
        if not stat.S_ISDIR(info.st_mode) or info.st_uid not in (0, os.geteuid()):
            raise InstallError("연결되지 않은 사용자 소유 설치 경로를 선택하세요: " + str(path))
        if info.st_mode & 0o022 and not (path != directory and info.st_uid == 0 and info.st_mode & stat.S_ISVTX):
            raise InstallError("다른 사용자가 변경할 수 있는 설치 경로입니다: " + str(path))
        if path == directory and (info.st_uid != os.geteuid() or not os.access(str(path), os.W_OK | os.X_OK)):
            raise InstallError("현재 사용자가 설치 디렉터리를 소유하고 쓸 수 있어야 합니다: " + str(path))
    if (directory / "UeDtLauncher.Agent").exists() or (directory / "UeDtLauncher.Agent").is_symlink():
        raise InstallError("Agent가 있는 관리형 경로입니다. 별도의 portable 디렉터리를 선택하세요.")


def owned_file(path):
    try:
        info = path.lstat()
    except FileNotFoundError:
        return None
    if not stat.S_ISREG(info.st_mode) or info.st_uid != os.geteuid() or info.st_nlink != 1 or info.st_mode & 0o022:
        raise InstallError("현재 사용자만 쓰는 링크 없는 일반 파일이 필요합니다: " + str(path))
    return info


def atomic_install(directory, payload):
    import fcntl

    check_destination(directory, create=True)
    current = directory / LAUNCHER
    previous = directory / (LAUNCHER + ".previous")
    lock_path = directory / ".portable-install.lock"
    lock = os.open(str(lock_path), os.O_CREAT | os.O_RDWR | os.O_NOFOLLOW | os.O_NONBLOCK, 0o600)
    with os.fdopen(lock, "rb+") as guard:
        owned_file(lock_path)
        try:
            fcntl.flock(guard, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError:
            raise InstallError("다른 설치가 진행 중입니다. 완료된 뒤 같은 명령을 실행하세요.")
        old = owned_file(current)
        owned_file(previous)
        required = payload.stat().st_size + (old.st_size if old else 0)
        free = shutil.disk_usage(str(directory)).free
        if free < required:
            raise InstallError("설치 여유 공간이 부족합니다. 필요 {} bytes, 여유 {} bytes.".format(required, free))
        # Scratch is on the destination filesystem and private. The fixed executable is renamed last.
        with tempfile.TemporaryDirectory(prefix=".portable-install-", dir=str(directory)) as temp:
            work = Path(temp)
            def stage(source, name, mode):
                staged = work / name
                with open_regular(source, require_owner=True) as raw, staged.open("xb") as target:
                    shutil.copyfileobj(raw, target, BLOCK)
                    os.fchmod(target.fileno(), mode)
                    target.flush()
                    os.fsync(target.fileno())
                return staged
            candidate = stage(payload, LAUNCHER, 0o700)
            if old is not None:
                prior = stage(current, "previous", stat.S_IMODE(old.st_mode) & 0o777)
                os.replace(str(prior), str(previous))
            fd = os.open(str(directory), os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
            try:
                os.fsync(fd)
                os.replace(str(candidate), str(current))
                os.fsync(fd)
            finally:
                os.close(fd)
    return old is not None, required, free


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--archive", type=Path, required=True, help="approved Linux launcher tar.gz")
    parser.add_argument("--sha256", required=True, help="expected SHA-256 from an independently trusted source")
    parser.add_argument("--install-dir", default=DEFAULT_DIR, help="user-owned launcher directory")
    parser.add_argument("--config", help="existing or planned portable configuration path")
    args = parser.parse_args()
    try:
        if platform.system() != "Linux" or platform.machine().lower() not in ("x86_64", "amd64") or os.geteuid() == 0:
            raise InstallError("Linux x86-64에서 평소 실행 사용자로 설치하세요. sudo는 필요하지 않습니다.")
        libc = os.confstr("CS_GNU_LIBC_VERSION") or ""
        match = re.fullmatch(r"glibc (\d+(?:\.\d+)+)", libc)
        if not match or version_tuple(match[1]) < MIN_GLIBC:
            raise InstallError("glibc 2.28 이상의 Linux 환경이 필요합니다.")
        directory = Path(os.path.abspath(os.path.expanduser(args.install_dir)))
        config = Path(os.path.abspath(os.path.expanduser(args.config))) if args.config else directory / "launcher.config.json"
        if config in (directory, directory / LAUNCHER, directory / (LAUNCHER + ".previous"),
                      directory / ".portable-install.lock"):
            raise InstallError("설정 경로는 실행 파일이나 설치 잠금 경로와 달라야 합니다.")
        check_destination(directory)
        with tempfile.TemporaryDirectory(prefix="uedt-verified-") as temp:
            payload = verified_launcher(args.archive, args.sha256, Path(temp))
            info, configured = probe_launcher(payload, config, Path(temp), version_tuple(match[1]))
            replaced, required, free = atomic_install(directory, payload)
        executable = shlex.quote(str(directory / LAUNCHER))
        message("{} 완료: {} ({}, glibc {}, 사용자 UID {})".format(
            "교체" if replaced else "설치", directory / LAUNCHER, info["version"], match[1], os.geteuid()))
        message("검증: SHA-256 일치, Linux x86-64 ELF, glibc 및 게시본 시작 확인")
        message("설정 경로: {}".format(config))
        message("설치 필요 {} bytes, 시작 시 여유 {} bytes".format(required, free))
        budget = info["resumeCacheBytes"]
        message("이어받기: {} bytes ({})".format(budget, "기본" if info["resumeCacheSource"] == "default"
                                           else "명시 0, 비활성" if budget == 0 else "기존 설정"))
        message("기본 4 GiB는 portable 설정의 resumeCacheBytes가 누락되거나 null일 때 적용됩니다. 서명 검증된 정확한 릴리스에서 재사용합니다.")
        if replaced:
            message("이전 베이스 실행 파일: {}".format(directory / (LAUNCHER + ".previous")))
        if configured:
            message("다음 실행: {} run --config {}".format(executable, shlex.quote(str(config))))
        else:
            message("다음 등록(등록 프로필 지원판, WO-NEXT-15): {} enroll prepare --profile company-enrollment.json --name lab-pc01 --output ./enrollment".format(executable))
            message("기존 등록 명령: {} enroll prepare --storage portable --name lab-pc01 --key-id lab-pc01 --client lab-pc01 --output ./enrollment".format(executable))
            message("운영자 등록 승인 뒤 enroll finish로 설정 경로에 구성하고 진단하세요.")
        return 0
    except (InstallError, OSError, ValueError, EOFError, tarfile.TarError, subprocess.SubprocessError) as error:
        message("portable 설치 실패: {}".format(error), sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main())
