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
import shlex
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
ZIP_ARCHIVE = "launcher-linux-x64.zip"
PLACEHOLDER_NAMES = frozenset({
    "demo-linux-pc",
    "example-linux-pc",
    "your-linux-pc",
    "your-pc-name",
    "pc-name",
})


def owner_issue(path, info, kind):
    quoted = shlex.quote(str(path))
    current = "{:04o}".format(stat.S_IMODE(info.st_mode))
    return "{} (현재 {}, 소유자 UID {}) · 소유자가 다르므로 관리자에게 {} 소유자와 권한 확인을 요청하세요.".format(
        quoted, current, info.st_uid, kind)


def write_mode_issue(path, info, uid, kind, root_sticky_parent=False, require_access=0):
    bits = info.st_mode & 0o022
    if root_sticky_parent and info.st_uid == 0 and info.st_mode & stat.S_ISVTX:
        bits = 0
    quoted = shlex.quote(str(path))
    current = "{:04o}".format(stat.S_IMODE(info.st_mode))
    if info.st_uid != uid:
        if bits:
            return "{} (현재 {}, 소유자 UID {}) · 소유자가 다르므로 관리자에게 그룹·기타 쓰기 권한 제거를 요청하세요.".format(
                quoted, current, info.st_uid)
        if require_access and not os.access(str(path), require_access):
            return "{} (현재 {}, 소유자 UID {}) · 소유자가 다르므로 관리자에게 {} 접근 권한 확인을 요청하세요.".format(
                quoted, current, info.st_uid, kind)
        return None
    specs = []
    missing_u = []
    if require_access & os.R_OK and not (info.st_mode & stat.S_IRUSR):
        missing_u.append("r")
    if require_access & os.W_OK and not (info.st_mode & stat.S_IWUSR):
        missing_u.append("w")
    if require_access & os.X_OK and not (info.st_mode & stat.S_IXUSR):
        missing_u.append("x")
    if missing_u:
        specs.append("u+" + "".join(missing_u))
    if bits:
        specs.append({0o020: "g-w", 0o002: "o-w", 0o022: "go-w"}[bits])
    if not specs:
        return None
    return "{} (현재 {}) · chmod {} -- {}".format(quoted, current, ",".join(specs), quoted)


def raise_permission_issues(issues):
    if not issues:
        return
    summary = "안전하지 않은 권한 또는 소유자가 다른 경로가 있어 중단했습니다. 아래 항목을 해결한 뒤 다시 실행하세요."
    lines = [summary, *("- " + item for item in issues)]
    message("\n".join(lines), sys.stderr)
    raise InstallError("\n".join(lines))


def collect_directory_issues(path, issues, seen_paths, seen_targets, require_writable=True):
    if not path.is_absolute() or ".." in path.parts or portable["inside_launcher_slot"](path):
        raise InstallError("슬롯 밖의 링크 없는 절대 경로를 지정하세요: " + str(path))
    uid = os.geteuid()
    for item in (*reversed(path.parents), path):
        try:
            info = item.lstat()
        except FileNotFoundError:
            break
        if not stat.S_ISDIR(info.st_mode):
            raise InstallError("링크 없는 폴더를 확인하세요: " + str(item))
        is_target = item == path
        needed = ((os.R_OK | os.W_OK | os.X_OK) if require_writable else (os.R_OK | os.X_OK)) if is_target else os.X_OK
        if item not in seen_paths:
            seen_paths.add(item)
            if info.st_uid not in (0, uid):
                issues.append(owner_issue(item, info, "폴더"))
                seen_targets.add(item)
                continue
            issue = write_mode_issue(item, info, uid, "폴더",
                                     root_sticky_parent=(not is_target and info.st_uid == 0),
                                     require_access=needed)
            if issue is not None:
                issues.append(issue)
                seen_targets.add(item)
                continue
        if is_target and item not in seen_targets:
            seen_targets.add(item)
            if info.st_uid != uid:
                issues.append(owner_issue(item, info, "폴더"))
            else:
                issue = write_mode_issue(item, info, uid, "폴더", require_access=needed)
                if issue is not None:
                    issues.append(issue)


def collect_file_issue(path, issues, seen_paths, allow_root=False):
    if path in seen_paths or not os.path.lexists(path):
        return
    seen_paths.add(path)
    info = path.lstat()
    if not stat.S_ISREG(info.st_mode) or info.st_nlink != 1:
        raise InstallError("현재 사용자가 소유한 링크 없는 일반 파일이 필요합니다: " + str(path))
    uid = os.geteuid()
    allowed = (0, uid) if allow_root else (uid,)
    if info.st_uid not in allowed:
        issues.append(owner_issue(path, info, "파일"))
        return
    issue = write_mode_issue(path, info, uid, "파일", require_access=os.R_OK)
    if issue is not None:
        issues.append(issue)


def directory_path(path, create=False):
    issues = []
    collect_directory_issues(path, issues, set(), set(), require_writable=create)
    raise_permission_issues(issues)
    if not create:
        return
    for item in (*reversed(path.parents), path):
        try:
            item.lstat()
        except FileNotFoundError:
            item.mkdir(mode=0o700)
    verify = []
    collect_directory_issues(path, verify, set(), set(), require_writable=True)
    raise_permission_issues(verify)


def read_private(path, limit=1024 * 1024):
    try:
        info = path.lstat()
    except FileNotFoundError:
        raise FileNotFoundError(str(path))
    if not stat.S_ISREG(info.st_mode) or info.st_nlink != 1:
        raise InstallError("현재 사용자가 소유한 링크 없는 일반 파일이 필요합니다: " + str(path))
    uid = os.geteuid()
    if info.st_uid != uid:
        raise_permission_issues([owner_issue(path, info, "파일")])
    issue = write_mode_issue(path, info, uid, "파일")
    if issue is not None:
        raise_permission_issues([issue])
    if info.st_size > limit:
        raise InstallError("등록 파일이 너무 큽니다: " + str(path))
    with portable["open_regular"](path, require_owner=True) as source:
        data = source.read(limit + 1)
    if len(data) > limit:
        raise InstallError("등록 파일이 너무 큽니다: " + str(path))
    return data


def validate_pc_name(name, required_message):
    if not name:
        raise InstallError(required_message)
    if name.lower() in PLACEHOLDER_NAMES:
        raise InstallError("자리표시값({})은 사용할 수 없습니다. 운영자가 배정한 실제 PC 이름을 pc_name에 입력한 뒤 다시 실행하세요.".format(name))
    if not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9._-]{0,59}", name) or name.endswith("."):
        raise InstallError("운영자가 배정한 영문·숫자로 시작하는 PC 이름을 확인하세요.")
    return name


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


def publish(path, data, replace=False):
    # A killed SSH command can leave a private temporary file, but never a partial receipt.
    fd, pending = tempfile.mkstemp(dir=str(path.parent), prefix=".linux-enrollment-tmp-")
    try:
        with os.fdopen(fd, "wb") as copy:
            copy.write(data)
            copy.flush()
            os.fsync(copy.fileno())
        if not replace and os.path.lexists(path):
            raise FileExistsError(str(path))
        os.replace(pending, str(path))
    finally:
        if os.path.exists(pending):
            os.unlink(pending)
    portable["sync_directory"](path.parent)


@contextmanager
def lock_installation(install, create=True):
    path = install / LOCK
    if create:
        directory_path(install, create=True)
        if not os.path.lexists(path) and any(install.iterdir()):
            raise InstallError("기존 경로를 보존했습니다. 새 설치 경로인지 확인하세요.")
        fd = os.open(str(path), os.O_RDWR | os.O_CREAT | os.O_NOFOLLOW | os.O_NONBLOCK, 0o600)
    else:
        if not os.path.lexists(install) or not os.path.lexists(install / STATE) or not os.path.lexists(path):
            raise InstallError("초기화할 기존 등록 설치가 없습니다. 2단계 설치 및 등록 요청부터 진행하세요.")
        directory_path(install, create=False)
        fd = os.open(str(path), os.O_RDWR | os.O_NOFOLLOW | os.O_NONBLOCK)
    with os.fdopen(fd, "rb+") as guard:
        info = owned_file(path)
        if info is None or portable["identity"](info) != portable["identity"](os.fstat(fd)) or info.st_mode & 0o077:
            raise InstallError("등록 잠금 파일을 확인하세요.")
        try:
            fcntl.flock(guard, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError:
            raise InstallError("설치 또는 등록이 진행 중입니다. 완료 후 같은 명령을 실행하세요.")
        yield


def bind_enrollment(install, source, config, request, data_home, name, archive_hash, rejection=None):
    stage = install / STATE
    profile = install / PROFILE
    core_without_archive = dict(schema=1, config=str(config), requests=str(request), dataHome=str(data_home))
    if not os.path.lexists(stage):
        if rejection is not None:
            raise InstallError("초기화할 기존 등록 요청이 없습니다. 2단계 설치 및 등록 요청부터 진행하세요.")
        name = validate_pc_name(name, "운영자가 배정한 PC 이름을 pc_name에 입력한 뒤 다시 실행하세요.")
        existing = [entry for entry in install.iterdir()
                    if entry.name != LOCK and not entry.name.startswith(".linux-enrollment-tmp-")]
        if existing or os.path.lexists(config) or os.path.lexists(request):
            raise InstallError("기존 경로를 보존했습니다. 새 설치 경로인지 확인하세요.")
        data = read_private(source)
        # Store the original bytes in the same durable receipt as the inputs. A disconnect
        # before publishing the profile copy can then resume without republishing a request.
        publish(stage, json.dumps(dict(core_without_archive, launcherArchiveSha256=archive_hash, pcName=name,
                                       profile=base64.b64encode(data).decode("ascii"))).encode("utf-8"))
    binding = read_state_object(stage, install, limit=2 * 1024 * 1024)
    last_rejection = binding.pop("lastRejectionSha256", None)
    pending_reset = binding.pop("pendingReset", None)
    data = base64.b64decode(binding.pop("profile"), validate=True)
    saved_name = binding.get("pcName")
    saved_archive_hash = binding.get("launcherArchiveSha256")
    if (not isinstance(saved_name, str) or not saved_name or
            not isinstance(saved_archive_hash, str) or not re.fullmatch(r"[a-f0-9]{64}", saved_archive_hash)):
        raise InstallError("설치 상태 파일이 손상되었습니다. 필요한 파일을 백업한 뒤 설치 폴더를 지우고 "
                           "다시 설치하세요: {}\n상태 파일: {}\n폴더 밖의 설정과 등록 요청에는 새 경로를 지정하세요."
                           .format(install, stage))
    archive_changed = saved_archive_hash != archive_hash
    core_inputs = dict(core_without_archive, launcherArchiveSha256=saved_archive_hash)
    if rejection is None:
        if pending_reset is not None:
            raise InstallError("이전 등록 요청의 거절 초기화가 중단되었습니다. "
                               "4장 4단계의 '거절 통보를 받았다면' 블록을 다시 실행해 새 이름으로 요청을 완료하세요.")
        effective_name = saved_name if not name else name
        expected = dict(core_inputs, pcName=effective_name)
        if binding != expected or (os.path.lexists(source) and read_private(source) != data):
            raise InstallError("이전 설치와 등록 입력이 다릅니다. 처음 사용한 값과 프로필로 다시 실행하세요.")
        if not os.path.lexists(profile):
            publish(profile, data)
        if read_private(profile) != data:
            raise InstallError("설치 폴더의 등록 프로필이 바뀌었습니다. 운영자에게 확인하세요.")
        return profile, effective_name, dict(archive_changed=archive_changed, saved_archive_hash=saved_archive_hash)
    expected = dict(core_inputs, pcName=saved_name)
    if binding != expected or (os.path.lexists(source) and read_private(source) != data):
        raise InstallError("이전 설치와 등록 입력이 다릅니다. 처음 사용한 경로와 프로필로 다시 실행하세요.")
    # In rejection mode, never recreate a missing profile copy before the launcher verifies the rejection receipt.
    if os.path.lexists(profile) and read_private(profile) != data:
        raise InstallError("설치 폴더의 등록 프로필이 바뀌었습니다. 운영자에게 확인하세요.")
    return profile, name, dict(core_inputs=core_inputs, data=data, saved_name=saved_name,
                               last_rejection=last_rejection, pending_reset=pending_reset,
                               archive_changed=archive_changed, saved_archive_hash=saved_archive_hash)


def invoke(stage, launcher, args, unconfirmed=None, stdin_data=None, extra_env=None, quiet_on_success=False):
    fd, log = tempfile.mkstemp(prefix="uedt-" + stage + "-", suffix=".log", dir="/tmp")
    try:
        env = dict(os.environ, UEDT_OPERATOR_PARENT="1")
        if extra_env:
            env.update(extra_env)
        with os.fdopen(fd, "wb") as stream:
            command = [sys.executable, "-I", "-B", str(INSTALLER), "--run", str(launcher), *args]
            if stdin_data is None:
                result = subprocess.call(command, env=env, stdout=stream, stderr=subprocess.STDOUT)
            else:
                completed = subprocess.run(command, input=stdin_data, env=env,
                                           stdout=stream, stderr=subprocess.STDOUT)
                result = completed.returncode
        rc = portable["exit_code"](result)
        if not (quiet_on_success and rc == 0):
            with open(log, "rb") as stream:
                shutil.copyfileobj(stream, sys.stdout.buffer)
                sys.stdout.buffer.flush()
        if rc == 0 or rc == 1 and unconfirmed is not None and unconfirmed():
            os.unlink(log)
            return 0
        return report(stage, rc, log=log)
    except (OSError, KeyboardInterrupt) as error:
        return report(stage, 130 if isinstance(error, KeyboardInterrupt) else 1, log=log, error=error)


def dry_verify_rejection(launcher, profile_bytes, session, reset_marker, request, diagnosis, data_home, rejection):
    # Verify signature, request binding, profile, diagnosis and key using the existing launcher binary
    # against an isolated /tmp copy so no real install/config/request/data file is created or modified on failure.
    copied_keys = []
    with tempfile.TemporaryDirectory(prefix="uedt-reset-check-", dir="/tmp") as tmp:
        root = Path(tmp)
        os.chmod(str(root), 0o700)
        tmp_profile = root / PROFILE
        tmp_profile.write_bytes(profile_bytes)
        os.chmod(str(tmp_profile), 0o600)
        tmp_req = root / "request"
        tmp_req.mkdir(mode=0o700)
        session_bytes = None
        if os.path.lexists(session):
            session_bytes = read_private(session)
            target_session = tmp_req / SESSION
            target_session.write_bytes(session_bytes)
            os.chmod(str(target_session), 0o600)
        elif os.path.lexists(reset_marker):
            session_bytes = read_private(reset_marker)
            target_marker = tmp_req / (SESSION + ".verified-reset")
            target_marker.write_bytes(session_bytes)
            os.chmod(str(target_marker), 0o600)
        for item in sorted(request.glob("*.enroll.json")):
            dest = tmp_req / item.name
            dest.write_bytes(read_private(item))
            os.chmod(str(dest), 0o600)
        tmp_config = root / "launcher.config.json"
        tmp_data = root / "data"
        tmp_data.mkdir(mode=0o700)
        tmp_session_path = tmp_req / SESSION
        remap_from = remap_to = None
        if session_bytes is not None:
            try:
                parsed = json.loads(session_bytes.decode("utf-8"))
                pid = parsed.get("pendingId") if isinstance(parsed, dict) else None
                if isinstance(pid, str) and pid:
                    pid_hex = pid.replace("-", "").lower()
                    remap_from = "enroll-" + hashlib.sha256((str(session) + "\n" + pid_hex).encode("utf-8")).hexdigest()[:40] + ".keycred"
                    remap_to = "enroll-" + hashlib.sha256((str(tmp_session_path) + "\n" + pid_hex).encode("utf-8")).hexdigest()[:40] + ".keycred"
            except ValueError:
                pass
        if data_home.exists():
            for key_file in data_home.rglob("*.keycred"):
                if not key_file.is_file() or key_file.is_symlink():
                    continue
                rel = key_file.relative_to(data_home)
                if remap_from and key_file.name == remap_from:
                    rel = rel.with_name(remap_to)
                dest = tmp_data / rel
                dest.parent.mkdir(mode=0o700, parents=True, exist_ok=True)
                dest.write_bytes(read_private(key_file))
                os.chmod(str(dest), 0o600)
                copied_keys.append(dest)
        tmp_launcher = root / launcher.name
        shutil.copyfile(str(launcher), str(tmp_launcher))
        os.chmod(str(tmp_launcher), 0o700)
        try:
            return invoke(
                "enroll-reset", tmp_launcher,
                ["enroll", "reset", "--profile", str(tmp_profile),
                 "--session", str(tmp_req / SESSION), "--output", str(tmp_config),
                 "--rejection", rejection],
                stdin_data=b"y\n",
                extra_env={"XDG_DATA_HOME": str(tmp_data)},
                quiet_on_success=True,
            )
        finally:
            for key_copy in copied_keys:
                for candidate in (key_copy, key_copy.with_name(key_copy.name + ".abandoned")):
                    try:
                        if candidate.exists():
                            size = candidate.stat().st_size
                            candidate.write_bytes(b"\x00" * size)
                            candidate.unlink()
                    except OSError:
                        pass


def awaiting_approval(path, previous):
    try:
        diagnosis = json.loads(read_private(path).decode("utf-8"))
        if diagnosis["confirmed"] is False and portable["identity"](path.lstat()) != previous and any(
            check["name"] == "catalog-online" and check.get("code") in ("authentication-failed", "access-denied")
            for check in diagnosis["doctor"]["checks"]
        ):
            message("승인 대기 또는 등록 권한 확인 · 운영자 승인 후 같은 명령을 다시 실행하세요. "
                    "거절 통보를 받았다면 4장 4단계의 '거절 통보를 받았다면' 블록으로 새 이름을 요청하세요.")
            return True
    except (InstallError, OSError, ValueError, KeyError, TypeError):
        pass  # Preserve the command failure when its report cannot confirm this status.
    return False


def setup(archive_dir, upload, install, config, request, name, rejection=None):
    if platform.system() != "Linux" or os.geteuid() == 0:
        raise InstallError("Linux에서 비root 등록 사용자로 실행하세요.")
    if os.environ.get("UE_DT_AGENT_DATA_ROOT", "").strip():
        raise InstallError("관리형 데이터 경로가 지정되어 있습니다. 등록 계정의 portable 환경을 확인하세요.")
    if rejection is not None:
        rejection = rejection.strip()
        if not rejection:
            raise InstallError("운영자에게 받은 거절 결과(UE-DT-ENROLLMENT-REJECTED ...)를 rejection에 입력하세요.")
        name = validate_pc_name(name, "거절 후 다시 요청할 새 PC 이름을 pc_name에 입력하세요.")
    elif name:
        name = validate_pc_name(name, "운영자가 배정한 PC 이름을 pc_name에 입력한 뒤 다시 실행하세요.")
    archive = Path(archive_dir) / "launcher-linux-x64.tar.gz"
    upload, install, config, request = map(Path, (upload, install, config, request))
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
    issues = []
    seen_paths = set()
    seen_targets = set()
    for folder, writable in ((install, True), (config.parent, True), (request, True),
                             (upload, False), (data_home, True)):
        collect_directory_issues(folder, issues, seen_paths, seen_targets, require_writable=writable)
    collect_file_issue(upload / PROFILE, issues, seen_paths)
    collect_file_issue(upload / ZIP_ARCHIVE, issues, seen_paths, allow_root=True)
    if request.exists() and stat.S_ISDIR(request.lstat().st_mode) and os.access(str(request), os.R_OK | os.X_OK):
        for entry in sorted(request.iterdir()):
            collect_file_issue(entry, issues, seen_paths)
    if install.exists() and stat.S_ISDIR(install.lstat().st_mode) and os.access(str(install), os.R_OK | os.X_OK):
        for extra in (install / PROFILE, install / STATE):
            collect_file_issue(extra, issues, seen_paths)
    raise_permission_issues(issues)
    portable["check_destination"](install)
    checksum = (HERE / (archive.name + ".sha256")).read_text(encoding="ascii")
    match = re.fullmatch(r"([a-f0-9]{64})  launcher-linux-x64\.tar\.gz\n", checksum)
    if not match:
        raise InstallError("승인 ZIP의 내부 체크섬을 확인하세요.")
    os.umask(0o077)
    with lock_installation(install, create=(rejection is None)):
        profile, name, meta = bind_enrollment(
            install, upload / PROFILE, config, request, data_home, name, match[1], rejection=rejection)
        if rejection is None:
            for folder in (config.parent, data_home):
                directory_path(folder, create=True)
        launcher = install / portable["LAUNCHER"]
        receipt = install / BASE_HASH
        if os.path.lexists(receipt):
            info = owned_file(launcher)
            if (info is None or stat.S_IMODE(info.st_mode) != 0o700 or
                    portable["file_digest"](launcher, portable["ARCHIVE_LIMIT"]).encode("ascii") != read_private(receipt)):
                raise InstallError("승인한 기본 실행 파일이 바뀌었습니다. 설치 파일을 보존하고 운영자에게 확인하세요.")
            if meta["archive_changed"]:
                message("기존 설치된 기본 런처로 등록을 이어갑니다. 등록 완료 후 새 버전 적용은 3장 갱신 절차를 진행하세요.")
        else:
            if rejection is not None:
                raise InstallError("초기화할 기존 등록 설치가 없습니다. 2단계 설치 및 등록 요청부터 진행하세요.")
            if meta["archive_changed"]:
                raise InstallError("이전 설치의 기본 실행 파일 기록이 없거나 다른 버전의 승인 ZIP입니다. "
                                   "처음 설치한 승인 ZIP으로 다시 실행하거나 설치 폴더를 확인하세요.")
            rc = portable["main"](["--archive", str(archive), "--sha256", match[1], "--install-dir", str(install),
                                   "--config", str(config), "--enrollment-profile", str(profile)], fresh=True)
            if rc:
                return rc
            publish(receipt, portable["file_digest"](launcher, portable["ARCHIVE_LIMIT"]).encode("ascii"))

        directory_path(request)
        if request.exists():
            req_issues = []
            req_seen = set()
            for entry in sorted(request.iterdir()):
                collect_file_issue(entry, req_issues, req_seen)
            raise_permission_issues(req_issues)
        session = request / SESSION
        reset_marker = request / (SESSION + ".verified-reset")
        diagnosis = config.with_name(config.name + ".doctor.json")
        previous = owned_file(diagnosis)
        registered = read_state_object(diagnosis, install) if previous is not None else {}
        if rejection is not None:
            if os.path.lexists(config) or registered.get("confirmed") is True:
                raise InstallError("이미 승인되어 사용 중인 등록입니다. 기존 등록과 키는 유지했습니다.")
            rejection_digest = hashlib.sha256(rejection.encode("utf-8")).hexdigest()
            pending_reset = meta["pending_reset"]
            matching_pending = (isinstance(pending_reset, dict) and
                                pending_reset.get("fromPcName") == meta["saved_name"] and
                                pending_reset.get("toPcName") == name and
                                pending_reset.get("rejectionSha256") == rejection_digest)
            already_reset = (pending_reset is None and meta["saved_name"] == name and
                             meta["last_rejection"] == rejection_digest)
            if already_reset:
                for folder in (config.parent, data_home):
                    directory_path(folder, create=True)
                if not os.path.lexists(profile):
                    publish(profile, meta["data"])
            elif matching_pending and not os.path.lexists(session) and not os.path.lexists(reset_marker):
                # Interrupted right after real enroll reset deleted session and .verified-reset, before new pcName was saved.
                for folder in (config.parent, data_home):
                    directory_path(folder, create=True)
                if not os.path.lexists(profile):
                    publish(profile, meta["data"])
                updated = dict(meta["core_inputs"], pcName=name, lastRejectionSha256=rejection_digest,
                               profile=base64.b64encode(meta["data"]).decode("ascii"))
                publish(install / STATE, json.dumps(updated).encode("utf-8"), replace=True)
            else:
                if not os.path.lexists(session) and not os.path.lexists(reset_marker):
                    raise InstallError("초기화할 기존 등록 세션이 없습니다. 2단계 설치 및 등록 요청 상태를 확인하세요.")
                rc = dry_verify_rejection(launcher, meta["data"], session, reset_marker, request,
                                          diagnosis, data_home, rejection)
                if rc:
                    return rc
                if not matching_pending:
                    in_progress = dict(meta["core_inputs"], pcName=meta["saved_name"],
                                       pendingReset={"fromPcName": meta["saved_name"], "toPcName": name,
                                                     "rejectionSha256": rejection_digest},
                                       profile=base64.b64encode(meta["data"]).decode("ascii"))
                    if meta["last_rejection"] is not None:
                        in_progress["lastRejectionSha256"] = meta["last_rejection"]
                    publish(install / STATE, json.dumps(in_progress).encode("utf-8"), replace=True)
                for folder in (config.parent, data_home):
                    directory_path(folder, create=True)
                if not os.path.lexists(profile):
                    publish(profile, meta["data"])
                rc = invoke("enroll-reset", launcher,
                            ["enroll", "reset", "--profile", str(profile), "--session", str(session),
                             "--output", str(config), "--rejection", rejection],
                            stdin_data=b"y\n")
                if rc:
                    return rc
                updated = dict(meta["core_inputs"], pcName=name, lastRejectionSha256=rejection_digest,
                               profile=base64.b64encode(meta["data"]).decode("ascii"))
                publish(install / STATE, json.dumps(updated).encode("utf-8"), replace=True)
            rc = invoke("enroll-prepare", launcher, ["enroll", "prepare", "--profile", str(profile),
                                                     "--name", name, "--output", str(request)])
            if rc:
                return rc
            requests = list(request.glob("*.enroll.json"))
            if len(requests) != 1:
                return report("enroll-prepare", 1, reason="공개 요청 파일을 하나만 확인할 수 있는 등록 폴더가 필요합니다.")
            message("공개 요청 SHA-256: " + hashlib.sha256(read_private(requests[0])).hexdigest())
            message("이전 요청을 초기화하고 새 등록 요청을 만들었습니다. 표시된 .enroll.json을 운영자에게 전달하고 승인 후 4단계 블록을 실행하세요.")
            return 0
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
        if len(sys.argv) not in (7, 8) or not all(sys.argv[1:6]):
            sys.exit(report("linux-setup", 2, reason="값 세팅 블록의 경로를 확인하세요."))
        sys.exit(setup(*sys.argv[1:]))
    except (OSError, ValueError, InstallError, KeyError, TypeError, KeyboardInterrupt) as error:
        sys.exit(report("linux-setup", 130 if isinstance(error, KeyboardInterrupt) else 1, error=error))
