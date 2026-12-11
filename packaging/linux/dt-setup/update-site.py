#!/usr/bin/env python3
"""Apply one approved company update and retain the receipts needed to resume it."""

from contextlib import contextmanager, redirect_stdout
from datetime import datetime, timedelta, timezone
import fcntl
import hashlib
import json
import os
from pathlib import Path
import pwd
import re
import runpy
import shlex
import shutil
import stat
import subprocess
import sys
import tarfile
import tempfile
import time
import traceback
import uuid
from functools import lru_cache


ARCHIVE = "ue-dt-server-rhel84.tar.gz"
BUNDLE = "ue-dt-server-rhel84"
CONFIG = "company-dt-setup.conf"
BASE = Path("/dt")
CURRENT = BASE / "publish/dt-current"
VERSIONS = BASE / "publish/dt-versions"
OPERATOR_STATE = BASE / ".dt-setup/state.json"
PENDING = OPERATOR_STATE.with_name("pending.json")
INBOX = BASE / "store/ftp-inbox"
SERVER = "server-linux-x64/UeDtLauncher.DistributionServer"
LAUNCHER = "linux-x64/UeDtLauncher"
PLATFORMS = ("windows-x64", "linux-x64")
TRACK = ("ue-dt-launcher", "prod", "stable")
VERSION = r"(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)"
SHA = r"[a-f0-9]{64}"
STEPS = ("운영 계정과 로그", "업로드 확인과 권한 정리", "현재 서버와 직전 설정",
         "번들 검증과 설치 점검", "이전 경로와 서명 키 백업", "서버 갱신과 확인",
         "두 OS 런처 게시와 승격", "등록 PC 런처 권한", "반영 결과")
SERVICE = ("systemctl", "--user", "is-active", "ue-dt-distribution.service")
PREVIEW = "반영 미리보기"
APPROVAL = "반영 승인"
BEFORE = "반영 전 확인"
AFTER = "반영 후 확인"
APPLY_PROGRESS = (*STEPS[:4], BEFORE, PREVIEW, APPROVAL, *STEPS[4:8], AFTER, STEPS[8])
ROLLBACK_PROGRESS = (STEPS[0], "서버 원복 사전 점검", "서버 원복과 확인")


class UpdateError(Exception):
    pass


class CommandError(UpdateError):
    def __init__(self, message, code):
        super().__init__(message)
        self.code = 128 - code if code < 0 else code


@lru_cache(maxsize=1)
def error_tools():
    return runpy.run_path(str(Path(__file__).resolve().with_name("operator_error.py")))


def report_error(stage, code, log=None, reason=None, error=None):
    return error_tools()["report"](stage, code, log, reason, error)


def require(condition, message):
    if not condition:
        raise UpdateError(message)


def exists(path):
    return os.path.lexists(str(path))


def sync_directory(path):
    with directory(path) as fd:
        os.fsync(fd)


@contextmanager
def directory(path):
    # A directory descriptor can be synced and locked without a replaceable lock file.
    fd = os.open(str(path), os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
    try:
        yield fd
    finally:
        os.close(fd)


def document(path):
    return json.loads(path.read_text(encoding="utf-8"))


def digest(path):
    result = hashlib.sha256()
    with path.open("rb") as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            result.update(block)
    return result.hexdigest()


@contextmanager
def pinned_parent(path, for_change):
    require(path.is_absolute() and path.anchor == "/" and ".." not in path.parts and path.name,
            "절대 경로를 확인하세요. " + str(path))
    flags = os.O_PATH | os.O_DIRECTORY | os.O_NOFOLLOW
    fd = os.open("/", flags)
    current = Path("/")
    try:
        for part in (*path.parts[1:-1], None):
            if for_change:
                info = os.fstat(fd)
                if info.st_mode & 0o022 and not info.st_mode & stat.S_ISVTX:
                    permission = "go-w" if info.st_mode & 0o022 == 0o022 else (
                        "o-w" if info.st_mode & 0o002 else "g-w")
                    command = "chmod {} -- {}".format(permission, shlex.quote(str(current)))
                    raise UpdateError("공유 쓰기 상위 폴더 {} · {}".format(
                        shlex.quote(str(current)),
                        command if info.st_uid == os.getuid() else "관리자에게 요청: " + command))
                require(info.st_uid in (0, os.getuid()) and
                        (not info.st_mode & 0o022 or info.st_mode & stat.S_ISVTX),
                        "상위 폴더 소유자와 쓰기 권한을 확인하세요. {} · 확인: ls -ld -- {}".format(
                            current, shlex.quote(str(current))))
            if part is not None:
                current /= part
                try:
                    child = os.open(part, flags, dir_fd=fd)
                except OSError as error:
                    raise OSError(error.errno, error.strerror, str(current)) from error
                os.close(fd)
                fd = child
        yield fd
    finally:
        os.close(fd)


def safe_path(path, is_directory=False, fix=False, log=None, allow_shared_write=False,
              private=False, missing_ok=False, create=False):
    kind = stat.S_IFDIR if is_directory else stat.S_IFREG
    quoted = shlex.quote(str(path))
    inspect = " · 확인: ls -ld -- " + quoted
    preserve = " · 보관: mv -i -- {} {}".format(quoted, shlex.quote(str(path) + ".saved"))
    try:
        with pinned_parent(path, fix or create) as parent:
            if create:
                try:
                    os.mkdir(path.name, mode=0o700, dir_fd=parent)
                except FileExistsError:
                    pass
            fd = os.open(path.name, os.O_PATH | os.O_NOFOLLOW, dir_fd=parent)
            try:
                info = os.fstat(fd)
                require(stat.S_IFMT(info.st_mode) == kind and info.st_uid == os.getuid() and
                        (is_directory or info.st_nlink == 1),
                        "운영 계정 소유의 실제 경로가 필요합니다. {}{}{}".format(
                            quoted, inspect, preserve if fix or allow_shared_write else ""))
                mode = stat.S_IMODE(info.st_mode)
                required = 0o700 if private else mode & ~0o022
                if mode == required:
                    return info
                command = "chmod {} -- {}".format("700" if private else "go-w", quoted)
                if not fix:
                    require(allow_shared_write, "공유 쓰기 권한이 있는 경로 · {} · 해결: {}".format(quoted, command))
                    return info
                try:
                    with pinned_parent(path, True) as visible:
                        entry = os.stat(path.name, dir_fd=visible, follow_symlinks=False)
                        require(os.path.samestat(os.fstat(parent), os.fstat(visible)) and os.path.samestat(info, entry),
                                "확인 중 경로가 변경됐습니다. " + quoted + inspect)
                except FileNotFoundError:
                    raise UpdateError("확인 중 경로가 변경됐습니다. " + quoted + inspect)
                try:
                    # O_PATH can pin an owned mode-0000 entry. chmod through this descriptor
                    # changes its inode and never looks up the original pathname again.
                    os.chmod("/proc/self/fd/{}".format(fd), required)
                except OSError:
                    raise UpdateError("권한을 정리할 수 없습니다. " + quoted + " · 해결: " + command)
                message = "권한 정리 {:04o} → {:04o} · {}".format(mode, required, clean(quoted))
                if log is not None:
                    print(message, file=log)
                print(message, flush=True)
                return os.fstat(fd)
            finally:
                os.close(fd)
    except FileNotFoundError:
        if missing_ok:
            return None
        raise UpdateError("경로가 없습니다. " + quoted + inspect)
    except OSError as error:
        raise UpdateError("경로를 열 수 없습니다. {} · {}{}".format(
            shlex.quote(error.filename or str(path)), error.strerror, inspect))


def private_directory(path, log, create=False):
    return safe_path(path, is_directory=True, fix=True, log=log, private=True,
                     missing_ok=not create, create=create)


def atomic_json(path, data):
    atomic_text(path, json.dumps(data, ensure_ascii=False, indent=2) + "\n")


def atomic_text(path, text):
    fd, temp = tempfile.mkstemp(dir=str(path.parent), prefix=".state-")
    try:
        with os.fdopen(fd, "w", encoding="utf-8") as stream:
            stream.write(text)
            stream.flush()
            os.fsync(stream.fileno())
        os.replace(temp, str(path))
        sync_directory(path.parent)
    finally:
        if os.path.exists(temp):
            os.unlink(temp)


def active_publish():
    value = os.readlink(str(CURRENT))
    require(re.fullmatch(re.escape(str(VERSIONS)) + "/release-" + SHA, value) and
            Path(value).is_dir() and Path(value).resolve() == Path(value),
            "활성 게시본 경로를 확인하세요.")
    return value


def clean(value):
    return "".join(char if char.isprintable() else "\\u{:04x}".format(ord(char)) for char in str(value))


def rollout_pc_status(status):
    # Keep the JSON plan and saved receipts compatible with earlier server builds.
    return "관리자 검토 대상 · 권한 추가 제외" if status == "폐기됨 · 제외" else status


def verify_contents(bundle, generated=()):
    safe_path(bundle, is_directory=True)
    safe_path(bundle / "SHA256SUMS")
    entries = set()
    for line in (bundle / "SHA256SUMS").read_text(encoding="ascii").splitlines():
        match = re.fullmatch("(" + SHA + ")  ([A-Za-z0-9_.+/-]+)", line)
        require(match, "번들 내부 체크섬 형식이 잘못됐습니다.")
        sha, relative = match.groups()
        require(relative not in entries and all(part not in ("", ".", "..") for part in relative.split("/")),
                "번들 내부 체크섬 경로가 잘못됐습니다.")
        entries.add(relative)
        path = bundle / relative
        safe_path(path)
        require(digest(path) == sha, "번들 내부 파일의 해시가 다릅니다.")
    require({"update-site.py", "dt-setup.sh", SERVER, LAUNCHER} <= entries, "번들 구성 파일이 없습니다.")
    actual = set()
    for path in bundle.rglob("*"):
        if path.is_dir():
            safe_path(path, is_directory=True)
        else:
            actual.add(str(path.relative_to(bundle)))
    extras = actual & set(generated)
    for relative in extras:
        safe_path(bundle / relative)
    require(actual - {"SHA256SUMS", CONFIG} - extras == entries, "번들에 기록되지 않은 파일이 있습니다.")
    return str(VERSIONS / ("release-" + digest(bundle / "SHA256SUMS")))


def extract(archive, destination):
    with tarfile.open(str(archive), "r:gz") as tar:
        members = tar.getmembers()
        names = set()
        for item in members:
            parts = item.name.split("/")
            require(parts[0] == BUNDLE and item.name not in names and
                    all(part not in (".", "..") and re.fullmatch(r"[A-Za-z0-9_.+-]+", part) for part in parts)
                    and (item.isdir() or (item.isfile() and len(parts) > 1)),
                    "번들에 안전하지 않은 경로가 있습니다.")
            names.add(item.name)
            item.mode = 0o700 if item.isdir() or item.mode & 0o100 else 0o600
        # The inventory above rejects links, traversal and special files and assigns
        # the approved modes. Keep that contract across tarfile's default change.
        if hasattr(tarfile, "fully_trusted_filter"):
            tar.extractall(str(destination), members=members, filter="fully_trusted")
        else:
            tar.extractall(str(destination), members=members)


class SiteUpdate:
    def __init__(self, args, scratch):
        self.args = args
        self.user = pwd.getpwuid(os.getuid())
        self.home = Path(self.user.pw_dir)
        self.logs_root = self.home / "uedt-update-logs"
        self.logs = self.logs_root / ("release-" + args.version)
        self.state_path = self.logs / "state.json"
        self.upload = self.home / "uedt-upload"
        self.stages = self.home / "uedt-bundle"
        self.stage = self.stages / ("release-" + args.version)
        self.bundle = self.stage / BUNDLE
        self.state = None
        self.log = None
        self.log_path = None
        self.log_dir = scratch
        self.preview_bundle = None
        self.approved = False
        self.verified_backup = None
        self.granted_clients = set()
        self.started = time.monotonic()

    def check_account(self):
        require(os.getuid() != 0 and os.getuid() == os.geteuid(), "비root 운영 계정으로 실행하세요.")
        safe_path(self.home, is_directory=True)
        if self.args.site_values is not None:
            require(self.user.pw_name == self.args.account, "지정된 운영 계정으로 로그인하세요.")
            require(os.environ.get("HOME") == str(self.home),
                    "HOME이 계정 홈과 다릅니다. su - {} 로 로그인하세요.".format(self.user.pw_name))
            require(os.access(".", os.R_OK | os.X_OK) and os.getcwd(),
                    "현재 폴더에 접근할 수 없습니다. 계정 홈에서 실행하세요.")

    def preflight(self):
        require(self.state["completed"] < 6 and not exists(PENDING),
                "진행 중인 설치 기록이 있습니다. 반영 재개 또는 결과 확인을 실행하세요.")
        if not exists(self.stage):
            self.upload_permissions()
            if self.state["completed"] < 3:
                self.server_before()
        bundle = self.prepare_bundle()
        current = self.selection(False)
        self.verify_active(current, bundle)
        self.preview(bundle)
        rows = self.json_command(self.server(bundle / SERVER, "client", "list", "--json"),
                                 "등록 PC 목록을 확인할 수 없습니다.")
        now = datetime.now(timezone.utc)
        clients = {}
        for row in rows:
            clients.setdefault(row["clientId"], row)
        print("등록 ID | 상태 | 마지막 접속 UTC | 런처 버전")
        for client_id, row in sorted(clients.items()):
            contact = row.get("lastAccessAtUtc")
            contact_at = datetime.strptime(contact[:19], "%Y-%m-%dT%H:%M:%S").replace(
                tzinfo=timezone.utc) if contact else None
            revoked = row["clientRevoked"]
            review = (not revoked and contact_at is not None and now - contact_at >= timedelta(days=30))
            print("{} | {} | {} | {}{}".format(clean(client_id), "폐기" if revoked else "사용중",
                  clean(contact or "미확인"), clean(row.get("launcherVersion") or "미확인"),
                  " · 관리자 검토 대상" if review else ""))

    def verify(self):
        require(self.state["completed"] == len(STEPS) and not self.state.get("rollback_started") and
                not exists(PENDING), "완료한 반영 기록과 설치 상태를 확인하세요.")
        self.prepare_bundle()
        self.verify_active(self.state["candidate"])
        self.summarize(completed=True)
        self.command(self.server(Path(self.state["candidate"]) / SERVER, "overview", "--rollout-check",
                                 "--expect", self.args.version, "--active", CURRENT),
                     "서비스, 권장판 또는 등록 PC 권한 확인에 실패했습니다.")

    def begin_changes(self):
        private_directory(self.logs_root, self.log, create=True)
        private_directory(self.logs, self.log, create=True)
        if self.log_dir != self.logs:
            for path in self.log_dir.glob("step-*.log"):
                with path.open("rb") as source, (self.logs / path.name).open("xb") as target:
                    shutil.copyfileobj(source, target)
        self.log_dir = self.logs
        self.approved = True
        self.save()

    def save(self, **changes):
        self.state.update(changes)
        if self.approved:
            atomic_json(self.state_path, self.state)

    def command(self, args, reason, capture=False, allowed=(0,), terminal=False):
        print("$ " + " ".join(shlex.quote(str(arg)) for arg in args), file=self.log, flush=True)
        env = None
        if sys.flags.isolated:
            # The verified installer uses sibling modules. Do not pass user Python imports to its interpreter.
            env = {key: value for key, value in os.environ.items() if not key.startswith("PYTHON")}
            env.update(PYTHONNOUSERSITE="1", PYTHONDONTWRITEBYTECODE="1", PYTHONIOENCODING="utf-8")
        result = subprocess.run([str(arg) for arg in args],
                                stdin=None if terminal else subprocess.DEVNULL,
                                stdout=subprocess.PIPE if capture else self.log, stderr=self.log, env=env)
        if capture:
            self.log.buffer.write(result.stdout)
            self.log.buffer.flush()
        print("exit {}".format(result.returncode), file=self.log, flush=True)
        if result.returncode not in allowed:
            raise CommandError(reason, result.returncode)
        return result

    def json_command(self, args, reason):
        return json.loads(self.command(args, reason, capture=True).stdout.decode("utf-8-sig"))

    def setup(self, operation, reason, *args, terminal=False, bundle=None, capture=False):
        bundle = bundle or self.bundle
        config = bundle / CONFIG
        if "config_sha" in self.state:
            safe_path(config)
            require(digest(config) == self.state["config_sha"], "설정 사본이 변경됐습니다.")
        return self.command([bundle / "dt-setup.sh", operation, "--config", config, *args],
                            reason, terminal=terminal, capture=capture)

    def server(self, binary, *args):
        return [binary, *args, "--config", BASE / "config/server.json"]

    def platform_track(self, platform):
        return ["--project-id", TRACK[0], "--environment", TRACK[1], "--channel", TRACK[2], "--platform", platform]

    def release_id(self, platform):
        return "/".join((*TRACK, self.args.version, platform))

    def source_names(self, platform):
        prefix = "ue-dt-launcher-{}-{}".format(self.args.version, platform)
        return prefix + ".zip", prefix + ".release.json"

    def step(self, label, operation, checkpoint=None, show=True, progress=True):
        if self.args.site_values is not None:
            show = progress = False
        render = None
        if progress:
            labels = APPLY_PROGRESS if self.args.operation == "apply" else ROLLBACK_PROGRESS
            step = labels.index(label) + 1
            def render(finished, end):
                print("[{}/{}] {:3d}% · {:.1f}초 · {}".format(
                    step, len(labels), (step - int(not finished)) * 100 // len(labels),
                    time.monotonic() - self.started, label), end=end, flush=True)
        inline = render is not None and sys.stdout.isatty() and label not in (
            STEPS[0], STEPS[1], STEPS[2], APPROVAL, STEPS[4], STEPS[5], STEPS[6])
        if render is not None:
            render(False, "\r" if inline else "\n")
        fd, self.log_path = tempfile.mkstemp(dir=str(self.log_dir), prefix="step-", suffix=".log")
        try:
            with os.fdopen(fd, "w", encoding="utf-8") as self.log:
                print(label, file=self.log)
                try:
                    result = operation()
                    if checkpoint is not None:
                        self.save(completed=checkpoint)
                except (Exception, KeyboardInterrupt) as error:
                    if inline:
                        render(False, "\n")
                    traceback.print_exc(file=self.log)
                    if isinstance(error, UpdateError):
                        reason = error.args[0]
                    elif isinstance(error, KeyboardInterrupt):
                        reason = "작업을 중단했습니다."
                    else:
                        reason = "파일이나 실행 결과를 확인하세요."
                        if isinstance(error, OSError) and error.filename:
                            reason += " · " + str(error.filename)
                    log_path = self.log_path
                    self.log.flush()
                    if Path(log_path).parent != self.logs:
                        if self.args.site_values is None:
                            try:
                                fd, retained = tempfile.mkstemp(prefix="uedt-update-error-", suffix=".log")
                                with os.fdopen(fd, "wb") as failure, open(self.log_path, "rb") as detail:
                                    shutil.copyfileobj(detail, failure)
                                log_path = retained
                            except OSError:
                                pass
                    rc = error.code if isinstance(error, CommandError) else 130 if isinstance(error, KeyboardInterrupt) else 1
                    raise SystemExit(report_error(label, rc, log_path, reason, error))
            if inline:
                render(True, "\n")
            if show:
                suffix = " · " + clean(self.log_path) if label in (BEFORE, AFTER, ROLLBACK_PROGRESS[-1]) else ""
                if suffix and Path(self.log_path).parent != self.logs:
                    fd, retained = tempfile.mkstemp(prefix="uedt-update-check-", suffix=".log")
                    with os.fdopen(fd, "wb") as target, open(self.log_path, "rb") as source:
                        shutil.copyfileobj(source, target)
                    suffix = " · " + clean(retained)
                print("✅ " + label + suffix, flush=True)
            return result
        finally:
            self.log = None

    def initialize(self):
        for folder in (self.logs_root, self.logs, self.stages, self.stage, self.stage / BUNDLE,
                       self.home / "uedt-key-backup"):
            if self.args.site_values is not None and self.args.operation != "apply":
                safe_path(folder, is_directory=True, private=True, missing_ok=True)
            else:
                private_directory(folder, self.log)
        if exists(self.state_path):
            safe_path(self.state_path)
            self.state = document(self.state_path)
            require(self.state["version"] == self.args.version and self.state["sha256"] == self.args.sha256 and
                    self.state["operator"] == self.user.pw_name and type(self.state["completed"]) is int and
                    1 <= self.state["completed"] <= len(STEPS),
                    "진행 기록의 버전·해시·운영 계정을 확인하세요.")
            require(self.args.operation != "apply" or not self.state.get("rollback_started"),
                    "원복을 시작한 반영 기록입니다. 원복 명령을 확인하세요.")
            if (self.args.previous_config is not None and self.state["completed"] >= 3 and
                    str(self.args.previous_config) != self.state["previous_config"]):
                require(self.args.site_values is None and self.state["completed"] == 3 and not exists(self.stage),
                        "진행 기록의 직전 설정과 다릅니다.")
                self.save(completed=2)
            if self.args.site_values is not None and "previous_version" in self.state:
                require(self.state["previous_version"] == self.args.previous_version, "진행 기록의 직전 버전과 다릅니다.")
        else:
            require(self.args.operation in ("apply", "preflight"), "필요한 반영 진행 기록이 없습니다.")
            self.state = {}
            self.save(version=self.args.version, sha256=self.args.sha256, operator=self.user.pw_name,
                      completed=1, launchers={})
        print("uid={} operator={}".format(self.user.pw_uid, self.user.pw_name), file=self.log)

    def upload_permissions(self, fix=False):
        safe_path(self.upload, is_directory=True, fix=fix, log=self.log, allow_shared_write=not fix)
        names = [ARCHIVE, ARCHIVE + ".sha256"]
        for platform in PLATFORMS:
            names.extend(self.source_names(platform))
        for name in names:
            path = self.upload / name
            require(exists(path), "업로드 파일이 없습니다. " + str(path))
            info = safe_path(path, fix=fix, log=self.log, allow_shared_write=not fix)
            require(info.st_size > 0, "업로드 파일이 비어 있습니다. " + str(path))
        print("확인한 파일: " + ", ".join(names), file=self.log)

    def server_before(self):
        previous = active_publish()
        self.command(SERVICE, "현재 사용자 서비스가 active 상태인지 확인하세요.")
        safe_path(OPERATOR_STATE)
        installed = document(OPERATOR_STATE)
        require(installed["active"] == previous and not exists(PENDING), "설치 진행 기록과 활성 게시본을 확인하세요.")
        build = self.json_command([Path(previous) / LAUNCHER, "--build-info"], "직전 버전을 읽을 수 없습니다.")
        previous_version = build["version"].split("+", 1)[0].split("-unsigned-dev", 1)[0]
        require(re.fullmatch(VERSION, previous_version), "현재 버전 형식을 확인하세요.")
        if self.args.site_values is not None:
            require(previous_version == self.args.previous_version,
                    "직전 버전이 다릅니다 (현재 서버 {}, 지정 {}). 대상 서버와 반영 승인을 확인한 뒤 "
                    "1장 2단계 값 세팅 블록의 previous_version을 수정하고 다시 실행하세요.".format(
                        previous_version, self.args.previous_version))
        if self.args.previous_config is not None:
            selected = self.args.previous_config
            require(self.matches_previous_config(selected, previous),
                    "지정한 직전 설정과 같은 폴더의 매니페스트가 활성 게시본과 다릅니다.")
            candidates = [selected]
        else:
            candidates = []
            names = []
            if safe_path(self.stages, is_directory=True, missing_ok=True) is not None:
                with directory(self.stages) as opened_stages:
                    names = sorted(name for name in os.listdir(opened_stages) if name.startswith("release-"))
            for name in names:
                folder = self.stages / name
                old_bundle = folder / BUNDLE
                conf = old_bundle / CONFIG
                try:
                    if private_directory(folder, self.log) is None or private_directory(old_bundle, self.log) is None:
                        continue
                    if self.matches_previous_config(conf, previous, allow_missing=True):
                        candidates.append(conf)
                except (OSError, UpdateError) as error:
                    if self.args.site_values is not None:
                        print("직전 설정 후보 검사 실패: {!r} · {}".format(str(conf), error), file=self.log)
                        raise UpdateError("직전 설정 후보를 확인할 수 없습니다. 로그를 확인하세요.")
                    raise UpdateError("직전 설정 후보를 확인할 수 없습니다. {} · {} · "
                                      "경로를 확인하거나 --previous-config를 지정하세요.".format(conf, error)) from error
        for conf in candidates:
            print("설정 후보: " + repr(str(conf)), file=self.log)
        explicit_field = "site-values의 server.previousConfig" if self.args.site_values is not None else "--previous-config"
        require(len(candidates) == 1,
                "직전 설정 후보 {}개입니다. 로그를 확인하고 {}를 지정하세요.".format(len(candidates), explicit_field))
        selected = candidates[0]
        safe_path(selected)
        self.save(previous=previous, previous_version=previous_version,
                  previous_config=str(selected), previous_config_sha=digest(selected))

    @staticmethod
    def matches_previous_config(config, expected, allow_missing=False):
        manifest = config.parent / "SHA256SUMS"
        safe_path(config.parent, is_directory=True)
        return (safe_path(config, missing_ok=allow_missing) is not None and
                safe_path(manifest, missing_ok=allow_missing) is not None and
                str(VERSIONS / ("release-" + digest(manifest))) == expected)

    def recorded_previous_config(self):
        previous = Path(self.state["previous_config"])
        with pinned_parent(previous, True) as parent:
            parent_info = os.fstat(parent)
            require(parent_info.st_uid == os.getuid() and not parent_info.st_mode & 0o022,
                    "직전 설정 폴더의 소유권과 권한을 확인하세요.")

            def read_file(name):
                fd = os.open(name, os.O_NOFOLLOW | os.O_NONBLOCK | os.O_RDONLY, dir_fd=parent)
                with os.fdopen(fd, "rb") as stream:
                    info = os.fstat(stream.fileno())
                    require(stat.S_ISREG(info.st_mode) and info.st_uid == os.getuid() and
                            info.st_nlink == 1 and not info.st_mode & 0o022,
                            "직전 설정과 매니페스트의 소유권과 권한을 확인하세요.")
                    return stream.read()

            manifest_hash = hashlib.sha256(read_file("SHA256SUMS")).hexdigest()
            require(str(VERSIONS / ("release-" + manifest_hash)) == self.state["previous"],
                    "직전 설정의 매니페스트와 활성 게시본이 다릅니다.")
            original = read_file(previous.name)
        require(hashlib.sha256(original).hexdigest() == self.state["previous_config_sha"],
                "진행 기록의 직전 설정이 변경됐습니다.")
        return original

    def launcher_inputs(self, allow_shared_write=False):
        launchers = {}
        for platform in PLATFORMS:
            zip_name, metadata_name = self.source_names(platform)
            zip_file, metadata = self.upload / zip_name, self.upload / metadata_name
            length = safe_path(zip_file, allow_shared_write=allow_shared_write).st_size
            require(safe_path(metadata, allow_shared_write=allow_shared_write).st_size <= 1024 * 1024,
                    "런처 메타데이터가 너무 큽니다.")
            sidecar = metadata.read_bytes()
            value = json.loads(sidecar.decode("utf-8-sig"))
            release = "/".join(value[key] for key in ("projectId", "environment", "channel", "version", "platform"))
            require(release == self.release_id(platform) and value["packageFile"] == zip_name and
                    value["packageSize"] == length and value["packageSha256"].lower() == digest(zip_file),
                    "런처 ZIP과 메타데이터를 확인하세요. " + platform)
            launchers[platform] = {"sidecar": hashlib.sha256(sidecar).hexdigest(),
                                   "zip_sha": value["packageSha256"].lower(), "folder": "site-" + uuid.uuid4().hex}
        return launchers

    def prepare_bundle(self):
        archive = self.args.archive
        safe_path(archive)
        snapshot = self.preview_bundle.parent / ARCHIVE
        with pinned_parent(archive, self.args.site_values is not None) as parent:
            fd = os.open(archive.name, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK, dir_fd=parent)
            with os.fdopen(fd, "rb") as source, snapshot.open("xb") as target:
                info = os.fstat(source.fileno())
                require(stat.S_ISREG(info.st_mode) and info.st_uid == os.getuid() and info.st_nlink == 1 and
                        not info.st_mode & 0o022, "승인 번들의 소유권과 권한을 확인하세요.")
                shutil.copyfileobj(source, target)
        require(digest(snapshot) == self.args.sha256, "Release와 번들 체크섬이 다릅니다.")
        extract(snapshot, self.preview_bundle.parent)
        snapshot.unlink()
        candidate = verify_contents(self.preview_bundle)
        require(candidate != self.state["previous"], "현재 게시본과 새 번들이 같습니다.")
        build = self.json_command([self.preview_bundle / LAUNCHER, "--build-info"], "새 번들 버전을 읽을 수 없습니다.")
        require(build["version"].split("+", 1)[0].split("-unsigned-dev", 1)[0] == self.args.version,
                "번들의 버전과 입력한 버전이 다릅니다.")
        if exists(self.stage):
            require(candidate == self.state.get("candidate"), "승인 번들과 진행 기록의 후보 게시본이 다릅니다.")
            self.check_stage()
            if self.args.site_values is not None:
                self.recorded_previous_config()
            return self.bundle
        require(self.state["completed"] < 4, "완료 기록에 필요한 반영 폴더가 없습니다.")
        self.check_upload_sidecar(allow_shared_write=True)
        launchers = self.launcher_inputs(allow_shared_write=True)
        original = self.recorded_previous_config()
        config = json.loads("\n".join(line for line in original.decode("utf-8").splitlines()
                                      if not line.lstrip().startswith("#")))
        require(config.get("operatorUser", self.user.pw_name) == self.user.pw_name,
                "직전 설정의 operatorUser와 현재 운영 계정이 다릅니다.")
        if "operatorUser" not in config:
            config["operatorUser"] = self.user.pw_name
            original = (json.dumps(config, indent=2) + "\n").encode("utf-8")
        config_digest = hashlib.sha256(original).hexdigest()
        (self.preview_bundle / CONFIG).write_bytes(original)
        self.save(candidate=candidate, config_sha=config_digest, launchers=launchers)
        self.setup("check", "새 번들의 설치 사전 점검에 실패했습니다.", bundle=self.preview_bundle)
        return self.preview_bundle

    def stage_receipt(self):
        receipts = self.state["launchers"]
        require(set(receipts) == set(PLATFORMS), "런처 진행 기록의 플랫폼이 다릅니다.")
        launchers = {}
        for platform, receipt in receipts.items():
            require(re.fullmatch(r"site-[a-f0-9]{32}", receipt["folder"]) and
                    all(re.fullmatch(SHA, receipt[field]) for field in ("sidecar", "zip_sha")) and
                    all(type(receipt.get(field, False)) is bool for field in ("submitted", "promoted")),
                    "런처 진행 기록의 경로나 해시가 잘못됐습니다.")
            launchers[platform] = {key: receipt[key] for key in ("folder", "sidecar", "zip_sha")}
        return {"version": self.args.version, "sha256": self.args.sha256, "candidate": self.state["candidate"],
                "config_sha": self.state["config_sha"], "previous": self.state["previous"],
                "previous_config": self.state["previous_config"], "previous_config_sha": self.state["previous_config_sha"],
                "previous_version": self.state["previous_version"], "launchers": launchers}

    def publish_bundle(self):
        if exists(self.stage):
            self.check_stage()
            return
        self.check_upload_sidecar()
        for platform, receipt in self.launcher_inputs().items():
            require(all(receipt[key] == self.state["launchers"][platform][key] for key in ("zip_sha", "sidecar")),
                    "확인 후 업로드 런처 자료가 변경됐습니다.")
        self.selection(False)
        require(verify_contents(self.preview_bundle) == self.state["candidate"], "승인한 번들이 변경됐습니다.")
        self.setup("check", "승인한 번들의 설치 사전 점검에 실패했습니다.", bundle=self.preview_bundle)
        private_directory(self.stages, self.log, create=True)
        with tempfile.TemporaryDirectory(dir=str(self.stages), prefix=".site-") as temp:
            stage = Path(temp) / "stage"
            stage.mkdir()
            shutil.copytree(str(self.preview_bundle), str(stage / BUNDLE))
            atomic_json(stage / "site.json", self.stage_receipt())
            require(not exists(self.stage), "확인 후 기존 반영 폴더가 생겼습니다.")
            os.rename(str(stage), str(self.stage))
            sync_directory(self.stages)
        self.check_stage()

    def check_upload_sidecar(self, allow_shared_write=False):
        path = self.upload / (ARCHIVE + ".sha256")
        safe_path(path, allow_shared_write=allow_shared_write)
        require(path.read_text(encoding="ascii").strip().lower() == "{}  {}".format(self.args.sha256, ARCHIVE),
                "Release와 번들 체크섬이 다릅니다.")

    def check_stage(self):
        require(stat.S_IMODE(safe_path(self.stage, is_directory=True).st_mode) == 0o700,
                "반영 폴더 권한을 확인하세요.")
        safe_path(self.stage / "site.json")
        require(document(self.stage / "site.json") == self.stage_receipt(), "진행 기록과 반영 폴더의 증거가 다릅니다.")
        safe_path(self.bundle / CONFIG)
        require(verify_contents(self.bundle) == self.state["candidate"] and
                digest(self.bundle / CONFIG) == self.state["config_sha"],
                "설치 파일이나 설정 사본이 변경됐습니다.")

    def selection(self, approved):
        current = active_publish()
        before, candidate = self.state["previous"], self.state["candidate"]
        allowed = (before, candidate) if approved else (before,)
        require(current in allowed and (self.state["completed"] < 6 or current == candidate),
                "활성 게시본이 반영 계획과 다릅니다.")
        safe_path(OPERATOR_STATE)
        installed = document(OPERATOR_STATE)
        if not exists(PENDING):
            require(installed["active"] == current and
                    (current == before or installed["history"][-1:] == [before]),
                    "설치 기록과 활성·직전 게시본이 다릅니다.")
            self.command(SERVICE, "사용자 서비스가 active 상태인지 확인하세요.")
        else:
            require(approved and self.state.get("update_started") and self.state["completed"] == 5,
                    "다른 설치 작업의 진행 기록을 확인하세요.")
            safe_path(PENDING)
            pending = document(PENDING)
            require(pending.get("operation") == "update" and pending.get("site_selection") == [before, candidate],
                    "설치 transaction의 후보와 직전 게시본이 다릅니다.")
        return current

    def promotion(self, binary, platform):
        return self.json_command(self.server(binary, "promotion", "inspect", "--site-preview",
                                             *self.platform_track(platform)),
                                 "현재 런처 권장판을 확인할 수 없습니다.")

    def pc_plan(self, binary):
        return self.json_command(self.server(binary, "client", "add-launcher-track", "--plan-json"),
                                 "등록 PC 권한을 확인할 수 없습니다.")

    def preview(self, bundle):
        self.selection(self.state.get("update_started", False))
        binary = bundle / SERVER
        plan = self.pc_plan(binary)
        promotions = {platform: self.promotion(binary, platform) for platform in PLATFORMS}
        return plan, promotions

    def approve(self, plan, promotions):
        print("서버 {} → {}".format(self.state["previous_version"], self.args.version))
        print("활성 게시본 {} → {}".format(self.state["previous"], self.state["candidate"]))
        print("번들 SHA-256 " + self.args.sha256)
        for platform in PLATFORMS:
            print("{} 권장판 {} → {} · ZIP SHA-256 {}".format(
                platform, clean(promotions[platform]["recommendedRelease"] or "없음"), self.release_id(platform),
                self.state["launchers"][platform]["zip_sha"]))
        print("남은 작업 · " + " → ".join(STEPS[self.state["completed"]:]))
        print("등록 PC 권한 추가 대상 {}대".format(plan["count"]))
        for row in plan["rows"]:
            print("  {} · {}".format(clean(row["clientId"]), clean(rollout_pc_status(row["status"]))))
        with open("/dev/tty", "r", encoding="utf-8") as terminal:
            print("이 계획대로 진행할까요? [y/N] ", end="", flush=True)
            require(terminal.readline().strip() in ("y", "Y"), "운영 확인을 취소했습니다.")

    def key_backup(self):
        self.selection(False)
        self.check_stage()
        root = self.home / "uedt-key-backup"
        private_directory(root, self.log, create=True)
        if "backup_dir" not in self.state:
            folder = tempfile.mkdtemp(dir=str(root), prefix="release-" + self.args.version + ".")
            self.save(backup_dir=folder)
        folder = self.backup_folder()
        previous_file = self.stage / "previous-release.txt"
        if exists(previous_file):
            safe_path(previous_file)
            require(previous_file.read_text(encoding="ascii").strip() == self.state["previous"],
                    "이전 게시본 기록이 다릅니다.")
        else:
            atomic_text(previous_file, self.state["previous"] + "\n")
        keys = list(folder.glob("signing-*.pem"))
        if not keys:
            print("서명 키 백업 암호를 두 번 입력하세요.", flush=True)
            self.setup("key-backup", "서명 키 백업 실패. 두 암호가 같은지 확인하세요.",
                       "--output", folder / "signing.pem", "--korean-prompts", terminal=True)
        self.verify_backup()

    def backup_folder(self):
        root = self.home / "uedt-key-backup"
        folder = Path(self.state["backup_dir"])
        require(folder.parent == root and re.fullmatch(
                r"release-" + re.escape(self.args.version) + r"\.[a-z0-9_]{8}", folder.name),
                "백업 폴더 경로가 다릅니다.")
        for path in (root, folder):
            safe_path(path, is_directory=True, fix=True, private=True, log=self.log)
        return folder

    def backup_receipt(self):
        keys = list(self.backup_folder().glob("signing-*.pem"))
        require(len(keys) == 1, "이번 작업의 암호화 백업 파일을 확인하세요.")
        key = keys[0]
        require(stat.S_IMODE(safe_path(key).st_mode) in (0o400, 0o600),
                "백업 파일 권한은 0400 또는 0600이어야 합니다.")
        return {"file": str(key), "sha256": digest(key), "config_sha": self.state["config_sha"]}

    def require_previous_receipt(self):
        previous_file = self.stage / "previous-release.txt"
        safe_path(previous_file)
        require(previous_file.read_text(encoding="ascii").strip() == self.state["previous"],
                "이전 게시본 기록이 다릅니다.")

    def verify_backup(self):
        self.require_previous_receipt()
        proof = self.backup_receipt()
        if self.state["completed"] >= 5 or "key_proof" in self.state:
            require(proof == self.state.get("key_proof"), "검증한 키 백업이나 진행 기록이 변경됐습니다.")
        print("서명 키 확인에 백업 암호를 한 번 입력하세요.", flush=True)
        self.setup("key-verify", "서명 키 확인 실패. 백업 암호와 로그를 확인하세요.",
                   "--backup", proof["file"], "--korean-prompts", "--site-previous", self.state["previous"],
                   "--site-candidate", self.state["candidate"], terminal=True)
        require(proof == self.backup_receipt(), "키를 확인하는 동안 백업 파일이 변경됐습니다.")
        self.verified_backup = proof
        self.save(key_proof=proof)

    def update_server(self):
        self.selection(self.state.get("update_started", False))
        if self.verified_backup is None:
            self.verify_backup()
        require(self.verified_backup == self.backup_receipt(),
                "이번 실행에서 확인한 키 백업이 필요합니다.")
        self.save(update_started=True)
        result = self.setup("update", "서버 갱신에 실패했습니다.", "--site-previous", self.state["previous"],
                            "--site-candidate", self.state["candidate"], capture=True)
        for line in result.stdout.decode("utf-8", errors="replace").splitlines():
            if line.startswith("FTP helper admin request: "):
                print(line.split(": ", 1)[1], flush=True)
        self.verify_active(self.state["candidate"])

    def verify_active(self, expected, bundle=None):
        self.setup("verify", "서버 확인에 실패했습니다.", "--quick", bundle=bundle)
        self.verify_running_publish(expected, bundle)

    def verify_running_publish(self, expected, bundle=None):
        require(active_publish() == expected and document(OPERATOR_STATE)["active"] == expected,
                "활성 게시본이 예상 경로와 다릅니다.")
        self.command(self.server((bundle or self.bundle) / SERVER, "overview", "--service-check", "--active", str(CURRENT)),
                     "실행 중인 서비스와 활성 게시본이 일치하는지 확인하세요.")
        require(active_publish() == expected and document(OPERATOR_STATE)["active"] == expected,
                "확인 중 활성 게시본이 바뀌었습니다.")

    def copy_pair(self, destination, platform, receipt):
        safe_path(INBOX, is_directory=True)
        zip_name, metadata_name = self.source_names(platform)
        if not exists(destination):
            safe_path(self.upload, is_directory=True, fix=True, log=self.log)
            with tempfile.TemporaryDirectory(dir=str(INBOX.parent), prefix=".site-intake-") as temp:
                source = Path(temp) / "pair"
                source.mkdir()
                for name, target in ((zip_name, zip_name), (metadata_name, "release.json")):
                    safe_path(self.upload / name, fix=True, log=self.log)
                    with (self.upload / name).open("rb") as original, (source / target).open("xb") as copy:
                        shutil.copyfileobj(original, copy, 1024 * 1024)
                        copy.flush()
                        os.fsync(copy.fileno())
                self.verify_pair(source, zip_name, receipt)
                sync_directory(source)
                require(not exists(destination), "다른 FTP 폴더가 생겼습니다.")
                os.rename(str(source), str(destination))
                sync_directory(INBOX)
                sync_directory(INBOX.parent)
        self.verify_pair(destination, zip_name, receipt)

    def verify_pair(self, folder, zip_name, receipt):
        safe_path(folder, is_directory=True)
        for name, sha in ((zip_name, receipt["zip_sha"]), ("release.json", receipt["sidecar"])):
            path = folder / name
            safe_path(path)
            require(digest(path) == sha, "접수 파일이 승인한 런처 자료와 다릅니다.")

    def install_launchers(self, promotions):
        self.selection(True)
        # Use the verified helper even if an approved administrator-owned copy was retained.
        self.check_stage()
        helper = self.bundle / "tools/uedt-intake.sh"
        safe_path(helper)
        binary = Path(self.state["candidate"]) / SERVER
        for platform, receipt in self.state["launchers"].items():
            folder = INBOX / receipt["folder"]
            args = self.intake_command(binary, platform, receipt)
            published = self.command([*args, "--check-published"], "기존 게시본을 확인할 수 없습니다.", allowed=(0, 3))
            if published.returncode == 0:
                continue
            require(not receipt.get("promoted"), "이미 승격한 런처 게시본을 찾을 수 없습니다.")
            if not receipt.get("submitted"):
                self.copy_pair(folder, platform, receipt)
                receipt["submitted"] = True
                self.save()
                self.command([helper, folder], "FTP 반입에 실패했습니다. " + platform)
            self.command(args, "런처 접수 또는 게시에 실패했습니다. " + platform)
        for platform, receipt in self.state["launchers"].items():
            expected = self.release_id(platform)
            current = self.promotion(binary, platform)
            if current["recommendedRelease"] != expected:
                require(not receipt.get("promoted") and current["revision"] == promotions[platform]["revision"],
                        "권장판이 확인 후 변경됐습니다. " + platform)
                self.command(self.server(binary, "promote", *self.platform_track(platform),
                                         "--version", self.args.version, "--expected-revision", str(current["revision"]),
                                         "--reason", "서버 업데이트에서 승인한 런처 " + self.args.version),
                             "런처 승격에 실패했습니다. " + platform)
            require(self.promotion(binary, platform)["recommendedRelease"] == expected,
                    "런처 권장판이 예상 버전과 다릅니다. " + platform)
            receipt["promoted"] = True
            self.save()

    def intake_command(self, binary, platform, receipt):
        return self.server(binary, "release", "accept", "--source", INBOX / receipt["folder"], "--no-promote",
                           "--expected-release", self.release_id(platform), "--approved-sidecar", receipt["sidecar"])

    def recommended_releases(self, binary):
        recommended = {}
        for platform, receipt in self.state["launchers"].items():
            args = self.intake_command(binary, platform, receipt)
            self.command([*args, "--check-published"], "승인한 런처 게시본을 확인하세요. " + platform)
            value = self.promotion(binary, platform)["recommendedRelease"]
            require(value == self.release_id(platform), "런처 권장판이 이번 버전과 다릅니다. " + platform)
            recommended[platform] = value
        return recommended

    def grant(self, plan):
        self.selection(True)
        binary = Path(self.state["candidate"]) / SERVER
        self.recommended_releases(binary)
        if plan["count"]:
            self.command(self.server(binary, "client", "add-launcher-track", "--confirm", plan["fingerprint"]),
                         "PC 추가 계획이 변경됐거나 적용에 실패했습니다. 다시 미리 보세요.")
            self.granted_clients = {row["clientId"] for row in plan["rows"] if row["status"] in ("추가", "완료 대기")}
        final = self.pc_plan(binary)
        require(final["count"] == 0, "런처 권한이 빠진 PC가 생겼습니다. 다시 미리 보세요.")
        self.save(pc_result=final["rows"])

    def summarize(self, completed=False):
        self.selection(True)
        binary = Path(self.state["candidate"]) / SERVER
        recommended = self.recommended_releases(binary)
        plan = self.pc_plan(binary)
        if completed:
            require(recommended == self.state["recommended"] and plan["count"] == 0 and
                    plan["rows"] == self.state["pc_result"], "기록과 현재 런처 권장판 또는 등록 PC 권한이 다릅니다.")
        if plan["count"]:
            self.save(completed=7)
            raise UpdateError("추가 권한이 필요한 PC가 생겼습니다. 다시 미리 보세요.")
        self.save(recommended=recommended, pc_result=plan["rows"])

    def show_summary(self):
        if self.args.site_values is not None:
            return
        if not sys.stdout.isatty():
            print("[{0}/{0}] 100% · {1:.1f}초 · 반영 완료".format(len(APPLY_PROGRESS), time.monotonic() - self.started))
        print("서버 {} → {}".format(self.state["previous_version"], self.args.version))
        print("활성 게시본 {} → {}".format(self.state["previous"], self.state["candidate"]))
        for platform, value in self.state["recommended"].items():
            print("{} 권장판 · {}".format(platform, clean(value)))
        for row in self.state["pc_result"]:
            status = row["status"]
            if status == "이미 있음" and row["clientId"] in self.granted_clients:
                status = "런처 권한 추가 확인"
            print("등록 PC {} · {}".format(clean(row["clientId"]), clean(rollout_pc_status(status))))
        print("로그 · " + clean(self.logs))
        print("원복 · python3 -I -B {} rollback --version {} --sha256 {}".format(
            shlex.quote(str(self.bundle / "update-site.py")), self.args.version, self.args.sha256))
        print("로그 도구 · " + clean(self.home / "bin/uedt-clean-logs"))
        if self.state.get("cleanup_backup"):
            print("기존 로그 도구 백업 · " + clean(self.state["cleanup_backup"]))
        print("암호화한 키 백업은 서버 밖의 승인된 저장소에도 보관하세요.")
        print("키 백업 파일 · " + clean(self.state["key_proof"]["file"]))

    def install_log_cleanup(self):
        source = self.bundle / "tools/uedt-clean-logs"
        safe_path(source)
        destination = self.home / "bin/uedt-clean-logs"
        safe_path(destination.parent, is_directory=True, create=True)
        original = safe_path(destination, missing_ok=True)
        if original is None or digest(source) != digest(destination) or not original.st_mode & stat.S_IXUSR:
            with pinned_parent(destination, True) as folder:
                path = Path("/proc/self/fd") / str(folder)
                temporary = path / (".uedt-clean-logs." + uuid.uuid4().hex)
                try:
                    with temporary.open("xb") as stream, source.open("rb") as approved:
                        shutil.copyfileobj(approved, stream)
                        os.fchmod(stream.fileno(), 0o700)
                        stream.flush()
                        os.fsync(stream.fileno())
                    current = safe_path(destination, missing_ok=True)
                    require((current is None and original is None) or
                            (current is not None and original is not None and
                             os.path.samestat(current, original) and current.st_ctime_ns == original.st_ctime_ns),
                            "로그 도구가 바뀌었습니다. 기존 파일을 확인한 뒤 다시 실행하세요.")
                    if original is not None:
                        name = "uedt-clean-logs.backup." + uuid.uuid4().hex
                        fd = os.open(destination.name, os.O_RDONLY | os.O_NOFOLLOW, dir_fd=folder)
                        with os.fdopen(fd, "rb") as previous, (path / name).open("xb") as backup:
                            require(os.path.samestat(os.fstat(previous.fileno()), original), "기존 로그 도구가 바뀌었습니다.")
                            shutil.copyfileobj(previous, backup)
                            os.fchmod(backup.fileno(), stat.S_IMODE(original.st_mode) & 0o700)
                            backup.flush()
                            os.fsync(backup.fileno())
                        sync_directory(destination.parent)
                        self.save(cleanup_backup=str(destination.with_name(name)))
                    if original is None:
                        os.link(str(temporary), str(path / destination.name), follow_symlinks=False)
                    else:
                        latest = os.stat(destination.name, dir_fd=folder, follow_symlinks=False)
                        require(os.path.samestat(latest, original) and latest.st_ctime_ns == original.st_ctime_ns,
                                "로그 도구가 바뀌었습니다. 기존 파일을 확인한 뒤 다시 실행하세요.")
                        os.replace(str(temporary), str(path / destination.name))
                    sync_directory(destination.parent)
                finally:
                    if exists(temporary):
                        temporary.unlink()

    def apply(self):
        if self.state["completed"] < 4 and not exists(self.stage):
            self.step(STEPS[1], self.upload_permissions, show=False)
            if self.args.site_values is None or self.state["completed"] < 3:
                self.step(STEPS[2], self.server_before, show=False)
        bundle = self.step(STEPS[3], self.prepare_bundle, show=False)
        if self.state["completed"] == 9:
            self.begin_changes()
            self.step(AFTER, lambda: self.verify_active(self.state["candidate"]))
            self.step(STEPS[8], lambda: self.with_current_publish(lambda: self.finish_apply(completed=True)))
            self.show_summary()
            return
        # A pending update must be recovered by dt-setup before the live service can be checked.
        if not exists(PENDING):
            self.step(BEFORE, lambda: self.verify_active(
                self.selection(self.state.get("update_started", False)), bundle))
        plan, promotions = self.step(PREVIEW, lambda: self.preview(bundle), show=False)
        self.step(APPROVAL, lambda: self.approve(plan, promotions), show=False)
        self.begin_changes()
        if self.state["completed"] < 4:
            self.step(STEPS[1], lambda: self.upload_permissions(fix=True), 2, progress=False)
            self.step(STEPS[2], lambda: self.selection(False), 3, progress=False)
            self.step(STEPS[3], self.publish_bundle, 4, progress=False)
        operations = (self.key_backup, self.update_server, lambda: self.install_launchers(promotions),
                      lambda: self.grant(plan), self.finish_apply)
        for index, operation in enumerate(operations, 5):
            if index == 9:
                self.step(AFTER, lambda: self.verify_active(self.state["candidate"]))
            if self.state["completed"] < index:
                if index < 7:
                    self.step(STEPS[index - 1], operation, index)
                else:
                    self.step(STEPS[index - 1], lambda: self.with_current_publish(operation), index)
        self.show_summary()

    def finish_apply(self, completed=False):
        self.summarize(completed)
        self.install_log_cleanup()
        self.verify_running_publish(self.state["candidate"])

    @staticmethod
    def with_current_publish(operation):
        # dt-setup uses the same directory lock exclusively for selection changes.
        with directory(BASE) as fd:
            fcntl.flock(fd, fcntl.LOCK_SH | fcntl.LOCK_NB)
            operation()

    def rollback_preflight(self):
        require(self.state.get("update_started"), "서버를 갱신한 진행 기록이 없습니다.")
        self.check_stage()
        self.require_previous_receipt()
        current = active_publish()
        before, candidate = self.state["previous"], self.state["candidate"]
        require(current == candidate or (current == before and self.state.get("rollback_started")),
                "현재 활성 게시본과 원복 기록을 확인하세요.")

    def rollback(self):
        self.rollback_preflight()
        current = active_publish()
        before, candidate = self.state["previous"], self.state["candidate"]
        self.save(rollback_started=True)
        if current == candidate or exists(PENDING):
            self.setup("rollback", "서버 원복에 실패했습니다.", "--site-previous", before,
                       "--site-candidate", candidate)
        self.verify_active(before)
        self.save(rolled_back=True)
        print("활성 게시본 · " + before, file=self.log)


def main():
    parser = error_tools()["ArgumentParser"](description="회사 서버 반영과 원복")
    parser.add_argument("operation", choices=("preflight", "apply", "verify", "rollback"))
    parser.add_argument("--site-values", type=Path)
    parser.add_argument("--expect", nargs=2, metavar=("VERSION", "SHA256"),
                        help="가이드가 지정한 버전과 번들 SHA-256")
    parser.add_argument("--version")
    parser.add_argument("--sha256", type=str.lower)
    parser.add_argument("--archive", type=Path, help="승인 SHA-256을 확인한 비공개 번들 사본")
    parser.add_argument("--previous-config", type=Path, help="직전 반영 설정의 절대 경로")
    args = parser.parse_args()
    if args.expect is not None and (args.site_values is None or not re.fullmatch(VERSION, args.expect[0]) or
                                   not re.fullmatch(SHA, args.expect[1])):
        parser.error("--expect에는 값 파일과 승인 버전·해시가 필요합니다.")
    if args.site_values is not None or args.operation in ("preflight", "verify") or args.version is None:
        if (args.operation == "rollback" and args.expect is None) or any(
                x is not None for x in (args.version, args.sha256, args.archive, args.previous_config)):
            parser.error("--site-values와 개별 반영 인수는 함께 지정할 수 없습니다.")
        try:
            module = runpy.run_path(str(Path(__file__).resolve().with_name("site_values.py")))
        except OSError:
            parser.error("승인 번들의 site_values.py를 확인하세요.")
        try:
            values = module["load_site_values"](args.site_values, ("server",), private=args.expect is not None)["server"]
        except module["SiteValuesError"] as error:
            reason = "값 세팅 블록부터 실행" if args.expect is not None else str(error)
            return report_error("values", 2, reason=reason, error=error)
        if args.expect is not None and args.expect != [values["version"], values["sha256"]]:
            return report_error("values", 2, reason="값 세팅 블록부터 실행")
        args.version = values["version"]
        args.sha256 = values["sha256"]
        args.archive = Path(values["archive"])
        args.previous_config = Path(values["previousConfig"]) if "previousConfig" in values else None
        args.previous_version = values["previousVersion"]
        args.account = values["account"]
    if (not re.fullmatch(VERSION, args.version) or len(args.version) > 32 or not re.fullmatch(SHA, args.sha256 or "") or
            args.operation == "apply" and (args.archive is None or not args.archive.is_absolute()) or
            args.previous_config is not None and not args.previous_config.is_absolute()):
        parser.error("버전, 승인 SHA-256 및 절대 경로를 확인하세요.")
    os.umask(0o077)
    if args.site_values is not None:
        return run_site_values(args)
    try:
        with tempfile.TemporaryDirectory(prefix="uedt-site-preview-", dir="/tmp") as scratch:
            update = SiteUpdate(args, Path(scratch))
            update.check_account()
            with directory(update.home) as fd:
                fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
                update.step(STEPS[0], update.initialize, show=not exists(update.state_path))
                if args.operation == "rollback":
                    update.step("서버 원복 사전 점검", update.rollback_preflight, show=False)
                    update.begin_changes()
                    update.step("서버 원복과 확인", update.rollback)
                    print("[{0}/{0}] 100% · {1:.1f}초 · 원복 완료".format(
                        len(ROLLBACK_PROGRESS), time.monotonic() - update.started), flush=True)
                else:
                    # The approved archive and diagnostic logs can stay on a noexec /tmp.
                    # Candidate ELF files and the installer run from the verified operator home.
                    with tempfile.TemporaryDirectory(prefix=".uedt-site-preview-", dir=str(update.home)) as preview:
                        preview_path = Path(preview)
                        safe_path(preview_path, is_directory=True)
                        update.preview_bundle = preview_path / BUNDLE
                        update.apply()
    except (Exception, KeyboardInterrupt) as error:
        path = None
        try:
            fd, path = tempfile.mkstemp(prefix="uedt-update-error-", suffix=".log")
            with os.fdopen(fd, "w", encoding="utf-8") as stream:
                traceback.print_exc(file=stream)
        except OSError:
            pass
        reason = str(error) if isinstance(error, UpdateError) else "로그 폴더, 실행 권한 또는 중복 실행을 확인하세요."
        if isinstance(error, OSError) and error.filename:
            reason += " · " + str(error.filename)
        return report_error(STEPS[0], 130 if isinstance(error, KeyboardInterrupt) else 1, path, reason, error)
    return 0


def run_site_values(args):
    log_dir = None
    try:
        update = SiteUpdate(args, None)
        update.check_account()
        with directory(update.home) as fd:
            fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
            private_directory(update.logs_root, None, create=True)
            log_dir = Path(tempfile.mkdtemp(prefix=args.operation + "-", dir=str(update.logs_root)))
            update.log_dir = log_dir
            update.step(STEPS[0], update.initialize)
            with tempfile.TemporaryDirectory(prefix=".uedt-site-preview-", dir=str(update.home)) as preview:
                update.preview_bundle = Path(preview) / BUNDLE
                if args.operation == "apply":
                    with redirect_stdout(sys.stderr):
                        update.apply()
                elif args.operation == "rollback":
                    update.step("서버 원복 사전 점검", update.rollback_preflight)
                    update.begin_changes()
                    update.step("서버 원복과 확인", update.rollback)
                else:
                    update.step(args.operation, update.preflight if args.operation == "preflight" else update.verify)
            print("✅ {} · 로그 {}".format(args.operation, clean(str(update.log_dir))))
    except (Exception, KeyboardInterrupt) as error:
        message = str(error) if isinstance(error, UpdateError) else "현재 폴더, 권한과 중복 실행을 확인하세요."
        path = None
        if log_dir is not None:
            try:
                path = log_dir / "error.log"
                with path.open("x", encoding="utf-8") as stream:
                    traceback.print_exc(file=stream)
            except OSError:
                pass
        return report_error(args.operation, 130 if isinstance(error, KeyboardInterrupt) else 1, path, message, error)
    return 0


if __name__ == "__main__":
    sys.exit(main())
