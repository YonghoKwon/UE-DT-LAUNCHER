#!/usr/bin/env python3
"""Install and resume enrollment for the same approved Linux guide inputs."""

import base64
from contextlib import contextmanager
import fcntl
import hashlib
import json
import os
from pathlib import Path
import platform
import re
import runpy
import shutil
import stat
import subprocess
import sys
import tempfile


HERE = Path(__file__).resolve().parent
INSTALLER = HERE / "install-linux-portable.py"
portable = runpy.run_path(str(INSTALLER))
report = portable["report"]
message = portable["message"]
owned_file = portable["owned_file"]
InstallError = portable["InstallError"]
PROFILE = "company-enrollment.json"
SESSION = "enrollment-session.json"
STATE = ".linux-enrollment.json"
LOCK = ".linux-enrollment.lock"
BASE_HASH = ".linux-enrollment-launcher.sha256"


def directory_path(path, create=False):
    if not path.is_absolute() or ".." in path.parts or portable["inside_launcher_slot"](path):
        raise InstallError("슬롯 밖의 링크 없는 절대 경로를 지정하세요: " + str(path))
    uid = os.geteuid()
    for item in (*reversed(path.parents), path):
        try:
            info = item.lstat()
        except FileNotFoundError:
            if not create:
                break
            item.mkdir(mode=0o700)
            info = item.lstat()
        if not stat.S_ISDIR(info.st_mode) or info.st_uid not in (0, uid):
            raise InstallError("등록 경로의 소유자와 링크를 확인하세요: " + str(item))
        portable["require_private_mode"](info.st_mode, None, item != path and info.st_uid == 0)
        if item == path and info.st_uid != uid:
            raise InstallError("등록 사용자가 소유한 폴더를 지정하세요: " + str(item))


def read_private(path, limit=1024 * 1024):
    info = owned_file(path)
    if info is None:
        raise FileNotFoundError(str(path))
    if info.st_mode & 0o022 or info.st_size > limit:
        raise InstallError("등록 파일의 권한과 크기를 확인하세요: " + str(path))
    with portable["open_regular"](path, require_owner=True) as source:
        data = source.read(limit + 1)
    if len(data) > limit:
        raise InstallError("등록 파일이 너무 큽니다: " + str(path))
    return data


def read_state_object(path, recovery_folder, limit=1024 * 1024):
    try:
        value = json.loads(read_private(path, limit=limit).decode("utf-8"))
    except ValueError:
        value = None
    if not isinstance(value, dict):
        raise InstallError("설치 상태 파일이 손상되었습니다. 필요한 파일을 백업한 뒤 설치 폴더를 지우고 "
                           "다시 설치하세요: {}\n상태 파일: {}\n폴더 밖의 설정과 등록 요청에는 새 경로를 지정하세요."
                           .format(recovery_folder, path))
    return value


def publish(path, data):
    # A killed SSH command can leave a private temporary file, but never a partial receipt.
    fd, pending = tempfile.mkstemp(dir=str(path.parent), prefix=".linux-enrollment-tmp-")
    try:
        with os.fdopen(fd, "wb") as copy:
            copy.write(data)
            copy.flush()
            os.fsync(copy.fileno())
        if os.path.lexists(path):
            raise FileExistsError(str(path))
        os.replace(pending, str(path))
    finally:
        if os.path.exists(pending):
            os.unlink(pending)
    portable["sync_directory"](path.parent)


@contextmanager
def lock_installation(install):
    directory_path(install, create=True)
    path = install / LOCK
    if not os.path.lexists(path) and any(install.iterdir()):
        raise InstallError("기존 경로를 보존했습니다. 새 설치 경로인지 확인하세요.")
    fd = os.open(str(path), os.O_RDWR | os.O_CREAT | os.O_NOFOLLOW | os.O_NONBLOCK, 0o600)
    with os.fdopen(fd, "rb+") as guard:
        info = owned_file(path)
        if info is None or portable["identity"](info) != portable["identity"](os.fstat(fd)) or info.st_mode & 0o077:
            raise InstallError("등록 잠금 파일을 확인하세요.")
        try:
            fcntl.flock(guard, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError:
            raise InstallError("설치 또는 등록이 진행 중입니다. 완료 후 같은 명령을 실행하세요.")
        yield


def bind_enrollment(install, source, config, request, data_home, name, archive_hash):
    stage = install / STATE
    profile = install / PROFILE
    inputs = dict(schema=1, launcherArchiveSha256=archive_hash, config=str(config),
                  requests=str(request), dataHome=str(data_home), pcName=name)
    if not os.path.lexists(stage):
        existing = [entry for entry in install.iterdir()
                    if entry.name != LOCK and not entry.name.startswith(".linux-enrollment-tmp-")]
        if existing or os.path.lexists(config) or os.path.lexists(request):
            raise InstallError("기존 경로를 보존했습니다. 새 설치 경로인지 확인하세요.")
        data = read_private(source)
        # Store the original bytes in the same durable receipt as the inputs. A disconnect
        # before publishing the profile copy can then resume without republishing a request.
        publish(stage, json.dumps(dict(inputs, profile=base64.b64encode(data).decode("ascii"))).encode("utf-8"))
    binding = read_state_object(stage, install, limit=2 * 1024 * 1024)
    data = base64.b64decode(binding.pop("profile"), validate=True)
    if binding != inputs or (os.path.lexists(source) and read_private(source) != data):
        raise InstallError("이전 설치와 등록 입력이 다릅니다. 처음 사용한 값과 프로필로 다시 실행하세요.")
    if not os.path.lexists(profile):
        publish(profile, data)
    if read_private(profile) != data:
        raise InstallError("설치 폴더의 등록 프로필이 바뀌었습니다. 운영자에게 확인하세요.")
    return profile


def invoke(stage, launcher, args, unconfirmed=None):
    fd, log = tempfile.mkstemp(prefix="uedt-" + stage + "-", suffix=".log", dir="/tmp")
    try:
        with os.fdopen(fd, "wb") as stream:
            command = [sys.executable, "-I", "-B", str(INSTALLER), "--run", str(launcher), *args]
            result = subprocess.call(command, env=dict(os.environ, UEDT_OPERATOR_PARENT="1"),
                                     stdout=stream, stderr=subprocess.STDOUT)
        with open(log, "rb") as stream:
            shutil.copyfileobj(stream, sys.stdout.buffer)
            sys.stdout.buffer.flush()
        rc = portable["exit_code"](result)
        if rc == 0 or rc == 1 and unconfirmed is not None and unconfirmed():
            os.unlink(log)
            return 0
        return report(stage, rc, log=log)
    except (OSError, KeyboardInterrupt) as error:
        return report(stage, 130 if isinstance(error, KeyboardInterrupt) else 1, log=log, error=error)


def awaiting_approval(path, previous):
    try:
        diagnosis = json.loads(read_private(path).decode("utf-8"))
        if diagnosis["confirmed"] is False and portable["identity"](path.lstat()) != previous and any(
            check["name"] == "catalog-online" and check.get("code") in ("authentication-failed", "access-denied")
            for check in diagnosis["doctor"]["checks"]
        ):
            message("승인 대기 또는 등록 권한 확인 · 운영자 승인 후 같은 명령을 다시 실행하세요.")
            return True
    except (InstallError, OSError, ValueError, KeyError, TypeError):
        pass  # Preserve the command failure when its report cannot confirm this status.
    return False


def setup(archive_dir, upload, install, config, request, name):
    if platform.system() != "Linux" or os.geteuid() == 0:
        raise InstallError("Linux에서 비root 등록 사용자로 실행하세요.")
    if os.environ.get("UE_DT_AGENT_DATA_ROOT", "").strip():
        raise InstallError("관리형 데이터 경로가 지정되어 있습니다. 등록 계정의 portable 환경을 확인하세요.")
    if not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9._-]{0,59}", name) or name.endswith("."):
        raise InstallError("운영자가 배정한 영문·숫자로 시작하는 PC 이름을 확인하세요.")
    archive = Path(archive_dir) / "launcher-linux-x64.tar.gz"
    upload, install, config, request = map(Path, (upload, install, config, request))
    portable["check_destination"](install)
    data_home = Path(os.environ.get("XDG_DATA_HOME") or str(Path.home() / ".local/share"))
    if (config == install or request == install or request in install.parents or
            request == config or request in config.parents or config in request.parents or
            (install in config.parents and config.parent != install) or
            install in request.parents or data_home == install or install in data_home.parents or
            request == data_home or request in data_home.parents or data_home in request.parents or
            config.suffix != ".json" or
            config.name in (PROFILE, SESSION, STATE, portable["OWNER_NAME"]) or
            config.name.endswith((".doctor.json", ".enroll.json")) or
            upload == install or install in upload.parents or upload in install.parents):
        raise InstallError("반입, 설치, 설정과 등록 요청을 위한 별도 경로를 확인하세요.")
    for folder in (install, config.parent, request, upload, data_home):
        directory_path(folder)
    checksum = (HERE / (archive.name + ".sha256")).read_text(encoding="ascii")
    match = re.fullmatch(r"([a-f0-9]{64})  launcher-linux-x64\.tar\.gz\n", checksum)
    if not match:
        raise InstallError("승인 ZIP의 내부 체크섬을 확인하세요.")
    os.umask(0o077)
    with lock_installation(install):
        profile = bind_enrollment(install, upload / PROFILE, config, request, data_home, name, match[1])
        for folder in (config.parent, data_home):
            directory_path(folder, create=True)
        launcher = install / portable["LAUNCHER"]
        receipt = install / BASE_HASH
        if os.path.lexists(receipt):
            info = owned_file(launcher)
            if (info is None or stat.S_IMODE(info.st_mode) != 0o700 or
                    portable["file_digest"](launcher, portable["ARCHIVE_LIMIT"]).encode("ascii") != read_private(receipt)):
                raise InstallError("승인한 기본 실행 파일이 바뀌었습니다. 설치 파일을 보존하고 운영자에게 확인하세요.")
        else:
            rc = portable["main"](["--archive", str(archive), "--sha256", match[1], "--install-dir", str(install),
                                   "--config", str(config), "--enrollment-profile", str(profile)], fresh=True)
            if rc:
                return rc
            publish(receipt, portable["file_digest"](launcher, portable["ARCHIVE_LIMIT"]).encode("ascii"))

        directory_path(request)
        if request.exists():
            for entry in request.iterdir():
                info = owned_file(entry)
                if info is None or info.st_mode & 0o022:
                    raise InstallError("기존 등록 요청 폴더의 권한을 확인하세요: " + str(entry))
        session = request / SESSION
        diagnosis = config.with_name(config.name + ".doctor.json")
        previous = owned_file(diagnosis)
        registered = read_state_object(diagnosis, install) if previous is not None else {}
        if os.path.lexists(config):
            if (not os.path.lexists(session) or registered.get("confirmed") is not True or
                    registered.get("configurationSha256") != hashlib.sha256(read_private(config)).hexdigest()):
                raise InstallError("기존 설정을 보존했습니다. 등록에 사용한 설정과 진단 보고서를 확인하세요.")
        else:
            continuing = os.path.lexists(session)
            rc = invoke("enroll-prepare", launcher, ["enroll", "prepare", "--profile", str(profile),
                                                    "--name", name, "--output", str(request)])
            if rc:
                return rc
            requests = list(request.glob("*.enroll.json"))
            if len(requests) != 1:
                return report("enroll-prepare", 1, reason="공개 요청 파일을 하나만 확인할 수 있는 등록 폴더가 필요합니다.")
            message("공개 요청 SHA-256: " + hashlib.sha256(read_private(requests[0])).hexdigest())
            if not continuing:
                message("설치 완료 · 등록 요청을 운영자에게 전달하고 승인 후 같은 명령을 다시 실행하세요.")
                return 0
            rc = invoke("enroll-finish", launcher, ["enroll", "finish", "--profile", str(profile),
                                                    "--session", str(session), "--output", str(config)],
                        unconfirmed=lambda: awaiting_approval(diagnosis, portable["identity"](previous) if previous else None))
            if rc or not config.exists():
                return rc
        rc = invoke("enroll-doctor", launcher, ["doctor", "--online", "--config", str(config)])
        if not rc:
            message("등록 완료 · 온라인 점검 통과")
        return rc


if __name__ == "__main__":
    try:
        if len(sys.argv) != 7 or not all(sys.argv[1:]):
            sys.exit(report("linux-setup", 2, reason="값 세팅 블록의 경로와 PC 이름을 확인하세요."))
        sys.exit(setup(*sys.argv[1:]))
    except (OSError, ValueError, InstallError, KeyError, TypeError, KeyboardInterrupt) as error:
        sys.exit(report("linux-setup", 130 if isinstance(error, KeyboardInterrupt) else 1, error=error))
