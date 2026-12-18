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
import socket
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
SUPPORTED_MIN_VERSION = (1, 2, 0)
LAUNCHER_CHECKSUMS = "launcher-checksums.json"
ALLOWED_BUNDLE_EXTRAS = frozenset({"SHA256SUMS", CONFIG, "admin-request.txt"})
ALLOWED_STAGE_EXTRAS = frozenset({"site.json", "previous-release.txt", "archive.tar.gz"})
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


def parse_version(value):
    return tuple(int(part) for part in value.split("."))


def format_bytes(size):
    units = ("B", "KB", "MB", "GB", "TB")
    value = float(size)
    for unit in units:
        if value < 1024.0 or unit == units[-1]:
            return "{:.1f} {}".format(value, unit) if unit != "B" else "{} B".format(int(value))
        value /= 1024.0
    return "{} B".format(int(size))


def require_tty():
    try:
        with open("/dev/tty", "r", encoding="utf-8"):
            return
    except OSError:
        raise UpdateError("대화형 터미널이 필요합니다. SSH 터미널에서 직접 실행하세요.") from None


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
        self.prior_rolled_back = False
        self.expected_launchers = None
        self.cleanup_plan = None
        self.cleanup_inventory = {}
        self.rollback_plan = None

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
        if self.state.get("rollback_started") and not self.state.get("rolled_back"):
            raise UpdateError("복구가 끝나지 않은 기록입니다. uedt-server rollback 을 다시 실행해 복구를 완료하세요.")
        if self.state["completed"] == len(STEPS) and not self.state.get("rollback_started") and not exists(PENDING):
            raise UpdateError("이미 반영이 완료된 버전입니다. uedt-server verify 로 결과를 확인하세요.")
        if self.state["completed"] >= 6 or exists(PENDING):
            raise UpdateError("진행 중인 반영 기록이 있습니다(완료 단계 {}/{}). uedt-server update 로 이어서 진행하세요.".format(
                self.state["completed"], len(STEPS)))
        has_stage = exists(self.stage) and not self.prior_rolled_back
        if not has_stage:
            self.upload_permissions(fix=False)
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
        if self.args.archive is not None and exists(self.args.archive):
            self.prepare_bundle()
        else:
            require(exists(self.stage), "완료 기록에 필요한 반영 폴더가 없습니다.")
            self.check_stage()
        self.verify_active(self.state["candidate"])
        self.summarize(completed=True)
        self.command(self.server(Path(self.state["candidate"]) / SERVER, "overview", "--rollout-check",
                                 "--expect", self.args.version, "--active", CURRENT),
                     "서비스, 권장판 또는 등록 PC 권한 확인에 실패했습니다.")

    def archive_rolled_back(self):
        stamp = datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%SZ")
        suffix = ".rolled-back-" + stamp + "-" + uuid.uuid4().hex[:6]
        for folder in (self.logs, self.stage):
            if exists(folder):
                archived = folder.with_name(folder.name + suffix)
                os.rename(str(folder), str(archived))
                sync_directory(folder.parent)
                if self.log is not None:
                    print("이전 복구 기록 보관 · {} → {}".format(folder, archived), file=self.log)
        self.prior_rolled_back = False

    def begin_changes(self):
        if self.prior_rolled_back and self.args.operation == "apply":
            self.archive_rolled_back()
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

    def check_other_incomplete_rollbacks(self):
        if not self.logs_root.is_dir() or self.logs_root.is_symlink():
            return
        for entry in sorted(self.logs_root.iterdir(), key=lambda p: p.name):
            if not re.fullmatch(r"release-" + VERSION, entry.name) or entry.name == "release-" + self.args.version:
                continue
            sp = entry / "state.json"
            if not sp.is_file() or sp.is_symlink():
                continue
            try:
                other = document(sp)
            except (OSError, ValueError):
                continue
            if other.get("rollback_started") and not other.get("rolled_back"):
                other_ver = other.get("version") or entry.name[len("release-"):]
                raise UpdateError("이전 버전({})의 복구가 끝나지 않았습니다. 먼저 uedt-server rollback 을 실행해 복구를 완료하세요.".format(
                    clean(other_ver)))

    def initialize(self):
        is_readonly = self.args.operation in ("preflight", "verify")
        for folder in (self.logs_root, self.logs, self.stages, self.stage, self.stage / BUNDLE,
                       self.home / "uedt-key-backup"):
            if is_readonly:
                info = safe_path(folder, is_directory=True, allow_shared_write=True, missing_ok=True)
                if info is not None and stat.S_IMODE(info.st_mode) != 0o700:
                    msg = "권한 정리 예정({:04o} → 0700) · {}".format(stat.S_IMODE(info.st_mode), clean(str(folder)))
                    if self.log is not None:
                        print(msg, file=self.log)
                    print(msg, flush=True)
            else:
                private_directory(folder, self.log)
        if self.args.operation in ("apply", "preflight"):
            self.check_other_incomplete_rollbacks()
        if exists(self.state_path):
            safe_path(self.state_path)
            self.state = document(self.state_path)
            require(self.state["version"] == self.args.version and self.state["sha256"] == self.args.sha256 and
                    self.state["operator"] == self.user.pw_name and type(self.state["completed"]) is int and
                    1 <= self.state["completed"] <= len(STEPS),
                    "진행 기록의 버전·해시·운영 계정을 확인하세요.")
            if self.state.get("rolled_back") and self.args.operation in ("apply", "preflight"):
                require(active_publish() == self.state["previous"] and not exists(PENDING),
                        "복구 완료 기록과 현재 활성 게시본이 다릅니다.")
                self.prior_rolled_back = True
                message = "이전 복구 완료 기록이 있어 새 반영 시 기존 기록을 보관하고 다시 진행합니다."
                print(message, file=self.log)
                print(message, flush=True)
                self.state = {}
                self.save(version=self.args.version, sha256=self.args.sha256, operator=self.user.pw_name,
                          completed=1, launchers={})
                print("uid={} operator={}".format(self.user.pw_uid, self.user.pw_name), file=self.log)
                return
            if self.state.get("rollback_started") and not self.state.get("rolled_back"):
                require(self.args.operation == "rollback",
                        "복구가 끝나지 않은 기록입니다. uedt-server rollback 을 다시 실행해 복구를 완료하세요.")
            elif self.args.operation == "apply":
                require(not self.state.get("rollback_started"),
                        "원복을 시작한 반영 기록입니다. 원복 명령을 확인하세요.")
            if (self.args.previous_config is not None and self.state["completed"] >= 3 and
                    str(self.args.previous_config) != self.state["previous_config"]):
                require(self.args.site_values is None and self.state["completed"] == 3 and not exists(self.stage),
                        "진행 기록의 직전 설정과 다릅니다.")
                self.save(completed=2)
        else:
            require(self.args.operation in ("apply", "preflight"), "필요한 반영 진행 기록이 없습니다.")
            self.state = {}
            self.save(version=self.args.version, sha256=self.args.sha256, operator=self.user.pw_name,
                      completed=1, launchers={})
        print("uid={} operator={}".format(self.user.pw_uid, self.user.pw_name), file=self.log)

    def inspect_upload_dir(self, fix=False):
        quoted = shlex.quote(str(self.upload))
        with pinned_parent(self.upload, fix) as parent:
            try:
                fd = os.open(self.upload.name, os.O_PATH | os.O_NOFOLLOW, dir_fd=parent)
            except FileNotFoundError:
                raise UpdateError("업로드 폴더가 없습니다 · 먼저 ~/uedt-upload 폴더를 만들고 파일 6개를 올리세요 · " + quoted) from None
            except OSError as error:
                raise UpdateError("업로드 폴더를 열 수 없습니다 · {} · {}".format(quoted, error.strerror)) from None
            try:
                info = os.fstat(fd)
                if not stat.S_ISDIR(info.st_mode):
                    raise UpdateError("링크 또는 특수 파일입니다 · 원본 폴더로 다시 만드세요 · " + quoted)
                if info.st_uid != os.getuid():
                    raise UpdateError("소유자가 다릅니다(현재 UID {}, 필요 {}) · 관리자에게 소유권 변경을 요청하세요 · {}".format(
                        info.st_uid, self.user.pw_name, quoted))
                mode = stat.S_IMODE(info.st_mode)
                if mode & 0o022:
                    required = mode & ~0o022
                    if fix:
                        try:
                            os.chmod("/proc/self/fd/{}".format(fd), required)
                        except OSError:
                            raise UpdateError("업로드 폴더 권한을 정리할 수 없습니다 · chmod go-w -- " + quoted) from None
                        msg = "권한 정리 {:04o} → {:04o} · {}".format(mode, required, clean(quoted))
                    else:
                        msg = "권한 정리 예정({:04o} → {:04o}) · {}".format(mode, required, clean(quoted))
                    if self.log is not None:
                        print(msg, file=self.log)
                    print(msg, flush=True)
                return info
            finally:
                os.close(fd)

    def inspect_regular_upload(self, path, expected_sha=None, fix=False, copy_to=None):
        quoted = shlex.quote(str(path))
        try:
            parent_fd = os.open(str(path.parent), os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
        except FileNotFoundError:
            raise UpdateError("파일이 없습니다 · ~/uedt-upload에 올렸는지 확인하세요 · " + quoted) from None
        except OSError as error:
            raise UpdateError("상위 폴더를 열 수 없습니다 · {} · {}".format(quoted, error.strerror)) from None
        try:
            try:
                fd = os.open(path.name, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK, dir_fd=parent_fd)
            except FileNotFoundError:
                raise UpdateError("파일이 없습니다 · ~/uedt-upload에 올렸는지 확인하세요 · " + quoted) from None
            except OSError as error:
                if error.errno == 40:  # ELOOP
                    raise UpdateError("링크 또는 특수 파일입니다 · 원본 일반 파일로 다시 올리세요 · " + quoted) from None
                raise UpdateError("파일을 열 수 없습니다 · {} · {}".format(quoted, error.strerror)) from None
            try:
                info = os.fstat(fd)
                if not stat.S_ISREG(info.st_mode) or info.st_nlink != 1:
                    raise UpdateError("링크 또는 특수 파일입니다 · 원본 일반 파일로 다시 올리세요 · " + quoted)
                if info.st_uid != os.getuid():
                    raise UpdateError("소유자가 다릅니다(현재 UID {}, 필요 {}) · 관리자에게 소유권 변경을 요청하세요 · {}".format(
                        info.st_uid, self.user.pw_name, quoted))
                if info.st_size <= 0:
                    raise UpdateError("업로드 파일이 비어 있습니다 · " + quoted)
                hasher = hashlib.sha256()
                os.lseek(fd, 0, os.SEEK_SET)
                if copy_to is not None:
                    with copy_to.open("xb") as target:
                        while True:
                            chunk = os.read(fd, 1024 * 1024)
                            if not chunk:
                                break
                            hasher.update(chunk)
                            target.write(chunk)
                else:
                    while True:
                        chunk = os.read(fd, 1024 * 1024)
                        if not chunk:
                            break
                        hasher.update(chunk)
                actual_sha = hasher.hexdigest()
                if expected_sha is not None and actual_sha != expected_sha:
                    raise UpdateError("파일 내용이 승인본과 다릅니다(예상 {}, 실제 {}) · FTP 바이너리 모드로 다시 올리세요 · {}".format(
                        expected_sha[:16], actual_sha[:16], quoted))
                mode = stat.S_IMODE(info.st_mode)
                if mode & 0o022:
                    required = mode & ~0o022
                    if fix:
                        try:
                            os.fchmod(fd, required)
                        except OSError:
                            raise UpdateError("파일 권한을 정리할 수 없습니다 · chmod go-w -- " + quoted) from None
                        msg = "권한 정리 {:04o} → {:04o} · {}".format(mode, required, clean(quoted))
                    else:
                        msg = "권한 정리 예정({:04o} → {:04o}) · {}".format(mode, required, clean(quoted))
                    if self.log is not None:
                        print(msg, file=self.log)
                    print(msg, flush=True)
                return info, actual_sha
            finally:
                os.close(fd)
        finally:
            os.close(parent_fd)

    def resolve_launcher_source(self, platform, name):
        primary = self.upload / name
        if exists(primary):
            return primary, False
        fallback = INBOX / ("ue-dt-launcher-{}-{}".format(self.args.version, platform)) / name
        if exists(fallback):
            return fallback, True
        raise UpdateError("파일이 없습니다 · ~/uedt-upload에 올렸는지 확인하세요 · " + str(primary))

    def stage_fallback_launcher(self, source, name, expected_sha):
        target = self.upload / name
        fd, temp = tempfile.mkstemp(dir=str(self.upload), prefix=".launcher-")
        os.close(fd)
        temp_path = Path(temp)
        temp_path.unlink()
        try:
            _, actual_sha = self.inspect_regular_upload(source, expected_sha=expected_sha, fix=False, copy_to=temp_path)
            os.chmod(str(temp_path), 0o600)
            os.replace(str(temp_path), str(target))
            sync_directory(self.upload)
            msg = "ftp-inbox에서 복사 완료 · {} → {}".format(clean(str(source)), clean(str(target)))
            if self.log is not None:
                print(msg, file=self.log)
            print(msg, flush=True)
            return actual_sha
        finally:
            if exists(temp_path):
                temp_path.unlink()

    def upload_permissions(self, fix=False):
        self.inspect_upload_dir(fix=fix)
        checked = []
        archive_path = self.upload / ARCHIVE
        self.inspect_regular_upload(archive_path, expected_sha=self.args.sha256, fix=fix)
        checked.append(ARCHIVE)
        sidecar_path = self.upload / (ARCHIVE + ".sha256")
        if exists(sidecar_path) or self.args.site_values is not None or getattr(self.args, "strict_bundle", False):
            self.inspect_regular_upload(sidecar_path, fix=fix)
            checked.append(ARCHIVE + ".sha256")
        expected = self.expected_launchers or {}
        for platform in PLATFORMS:
            for name in self.source_names(platform):
                source, from_inbox = self.resolve_launcher_source(platform, name)
                expected_sha = expected.get(name, {}).get("sha256")
                if from_inbox:
                    if fix:
                        self.stage_fallback_launcher(source, name, expected_sha)
                    else:
                        self.inspect_regular_upload(source, expected_sha=expected_sha, fix=False)
                        msg = "ftp-inbox에서 가져올 예정 · {}".format(clean(str(source)))
                        if self.log is not None:
                            print(msg, file=self.log)
                        print(msg, flush=True)
                else:
                    self.inspect_regular_upload(source, expected_sha=expected_sha, fix=fix)
                checked.append(name)
        print("확인한 파일: " + ", ".join(checked), file=self.log)

    def published_version(self, publish):
        build = self.json_command([Path(publish) / LAUNCHER, "--build-info"], "현재 서버 버전을 읽을 수 없습니다.")
        version = build["version"].split("+", 1)[0].split("-unsigned-dev", 1)[0]
        require(re.fullmatch(VERSION, version), "현재 버전 형식을 확인하세요.")
        return version

    def server_before(self):
        previous = active_publish()
        self.command(SERVICE, "현재 사용자 서비스가 active 상태인지 확인하세요.")
        safe_path(OPERATOR_STATE)
        installed = document(OPERATOR_STATE)
        require(installed["active"] == previous and not exists(PENDING), "설치 진행 기록과 활성 게시본을 확인하세요.")
        previous_version = self.published_version(previous)
        prev_tuple = parse_version(previous_version)
        target_tuple = parse_version(self.args.version)
        if prev_tuple < SUPPORTED_MIN_VERSION:
            raise UpdateError("1.2.0 미만 서버(현재 {})는 바로 업데이트할 수 없습니다. 먼저 1.2.0으로 올린 뒤 다시 시도하세요.".format(
                previous_version))
        if prev_tuple == target_tuple:
            raise UpdateError("이미 같은 버전({})이 반영되어 있습니다. 변경 없이 종료합니다.".format(previous_version))
        if prev_tuple > target_tuple:
            raise UpdateError("현재 서버({})가 새 번들({})보다 더 높은 버전입니다. 낮추려면 uedt-server rollback 을 실행하세요.".format(
                previous_version, self.args.version))
        if self.args.previous_config is not None:
            selected = self.args.previous_config
            require(self.matches_previous_config(selected, previous),
                    "지정한 직전 설정과 같은 폴더의 매니페스트가 활성 게시본과 다릅니다.")
            candidates = [selected]
        else:
            candidates = []
            searched = []
            names = []
            if safe_path(self.stages, is_directory=True, allow_shared_write=True, missing_ok=True) is not None:
                with directory(self.stages) as opened_stages:
                    names = sorted(name for name in os.listdir(opened_stages)
                                   if name.startswith("release-") and ".rolled-back-" not in name)
            for name in names:
                folder = self.stages / name
                old_bundle = folder / BUNDLE
                conf = old_bundle / CONFIG
                searched.append(str(conf))
                try:
                    if (safe_path(folder, is_directory=True, allow_shared_write=True, missing_ok=True) is None or
                            safe_path(old_bundle, is_directory=True, allow_shared_write=True, missing_ok=True) is None):
                        continue
                    if self.matches_previous_config(conf, previous, allow_missing=True, allow_shared_write=True):
                        candidates.append(conf)
                except (OSError, UpdateError) as error:
                    print("직전 설정 후보 검사 제외: {!r} · {}".format(str(conf), error), file=self.log)
        for conf in candidates:
            print("설정 후보: " + repr(str(conf)), file=self.log)
        explicit_field = "site-values의 server.previousConfig" if self.args.site_values is not None else "--previous-config"
        if len(candidates) == 0:
            raise UpdateError("직전 설정을 찾지 못했습니다(후보 0개 · 검사: {}). {} 로 company-dt-setup.conf 경로를 지정하세요.".format(
                ", ".join(searched) if searched else str(self.stages / "release-*"), explicit_field))
        if len(candidates) > 1:
            raise UpdateError("직전 설정 후보가 여러 개입니다(후보 {}개: {}). {} 로 하나를 지정하세요.".format(
                len(candidates), ", ".join(str(c) for c in candidates), explicit_field))
        selected = candidates[0]
        require(self.matches_previous_config(selected, previous),
                "직전 설정과 같은 폴더의 매니페스트가 활성 게시본과 다릅니다.")
        self.save(previous=previous, previous_version=previous_version,
                  previous_config=str(selected), previous_config_sha=digest(selected))

    @staticmethod
    def matches_previous_config(config, expected, allow_missing=False, allow_shared_write=False):
        manifest = config.parent / "SHA256SUMS"
        safe_path(config.parent, is_directory=True, allow_shared_write=allow_shared_write)
        return (safe_path(config, missing_ok=allow_missing, allow_shared_write=allow_shared_write) is not None and
                safe_path(manifest, missing_ok=allow_missing, allow_shared_write=allow_shared_write) is not None and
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

    def load_launcher_checksums(self, bundle):
        path = bundle / LAUNCHER_CHECKSUMS
        if not exists(path):
            if getattr(self.args, "strict_bundle", False):
                raise UpdateError("번들에 런처 체크섬 목록(launcher-checksums.json)이 없습니다.")
            return None
        safe_path(path)
        data = document(path)
        require(data.get("schemaVersion") == 1 and data.get("version") == self.args.version and
                isinstance(data.get("files"), dict),
                "번들 내부 런처 체크섬 형식이 잘못됐습니다.")
        files = data["files"]
        expected = {}
        for platform in PLATFORMS:
            for name in self.source_names(platform):
                item = files.get(name)
                require(isinstance(item, dict) and isinstance(item.get("size"), int) and item["size"] > 0 and
                        re.fullmatch(SHA, str(item.get("sha256", ""))),
                        "번들 내부 런처 체크섬 항목이 잘못됐습니다 · " + name)
                expected[name] = item
        return expected

    def launcher_inputs(self, allow_shared_write=False):
        launchers = {}
        expected = self.expected_launchers or {}
        for platform in PLATFORMS:
            zip_name, metadata_name = self.source_names(platform)
            zip_file, _ = self.resolve_launcher_source(platform, zip_name)
            metadata, _ = self.resolve_launcher_source(platform, metadata_name)
            zip_exp = expected.get(zip_name, {}).get("sha256")
            meta_exp = expected.get(metadata_name, {}).get("sha256")
            zip_info, zip_sha = self.inspect_regular_upload(zip_file, expected_sha=zip_exp, fix=False)
            meta_info, meta_sha = self.inspect_regular_upload(metadata, expected_sha=meta_exp, fix=False)
            if not allow_shared_write:
                require(not zip_info.st_mode & 0o022 and not meta_info.st_mode & 0o022,
                        "공유 쓰기 권한이 있는 런처 파일 · " + str(zip_file))
            require(meta_info.st_size <= 1024 * 1024, "런처 메타데이터가 너무 큽니다.")
            sidecar = metadata.read_bytes()
            require(hashlib.sha256(sidecar).hexdigest() == meta_sha,
                    "런처 메타데이터가 확인 중 변경됐습니다 · " + str(metadata))
            value = json.loads(sidecar.decode("utf-8-sig"))
            release = "/".join(value[key] for key in ("projectId", "environment", "channel", "version", "platform"))
            require(release == self.release_id(platform) and value["packageFile"] == zip_name and
                    value["packageSize"] == zip_info.st_size and value["packageSha256"].lower() == zip_sha,
                    "런처 ZIP과 메타데이터를 확인하세요. " + platform)
            launchers[platform] = {"sidecar": meta_sha, "zip_sha": zip_sha, "folder": "site-" + uuid.uuid4().hex}
        return launchers

    def prepare_bundle(self):
        archive = self.args.archive
        snapshot = self.preview_bundle.parent / ARCHIVE
        self.inspect_regular_upload(archive, expected_sha=self.args.sha256, fix=False, copy_to=snapshot)
        require(digest(snapshot) == self.args.sha256, "파일 내용이 승인본과 다릅니다 · " + str(archive))
        extract(snapshot, self.preview_bundle.parent)
        snapshot.unlink()
        candidate = verify_contents(self.preview_bundle)
        require(candidate != self.state["previous"], "현재 게시본과 새 번들이 같습니다.")
        build = self.json_command([self.preview_bundle / LAUNCHER, "--build-info"], "새 번들 버전을 읽을 수 없습니다.")
        require(build["version"].split("+", 1)[0].split("-unsigned-dev", 1)[0] == self.args.version,
                "번들의 버전과 입력한 버전이 다릅니다.")
        self.expected_launchers = self.load_launcher_checksums(self.preview_bundle)
        if exists(self.stage) and not self.prior_rolled_back:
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
        if not exists(path) and self.args.site_values is None and not getattr(self.args, "strict_bundle", False):
            return
        info, _ = self.inspect_regular_upload(path, fix=False)
        if not allow_shared_write:
            require(not info.st_mode & 0o022, "공유 쓰기 권한이 있는 체크섬 파일 · " + str(path))
        require(path.read_text(encoding="ascii").strip().lower() == "{}  {}".format(self.args.sha256, ARCHIVE),
                "파일 내용이 승인본과 다릅니다 · " + str(path))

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
        require_tty()
        host = clean(socket.gethostname())
        print("========================================")
        print("서버 · {}   계정 · {}".format(host, clean(self.user.pw_name)))
        print("버전 · {} → {}".format(self.state["previous_version"], self.args.version))
        print("활성 게시본 · {} → {}".format(self.state["previous"], self.state["candidate"]))
        print("확인 코드 (16자리) · " + self.args.sha256[:16])
        print("번들 SHA-256 · " + self.args.sha256)
        for platform in PLATFORMS:
            print("{} 권장판 {} → {} · ZIP SHA-256 {}".format(
                platform, clean(promotions[platform]["recommendedRelease"] or "없음"), self.release_id(platform),
                self.state["launchers"][platform]["zip_sha"]))
        print("남은 작업 · " + " → ".join(STEPS[self.state["completed"]:]))
        print("등록 PC 권한 추가 대상 {}대".format(plan["count"]))
        for row in plan["rows"]:
            print("  {} · {}".format(clean(row["clientId"]), clean(rollout_pc_status(row["status"]))))
        self.cleanup_inventory = {}
        self.cleanup_plan = self.plan_old_folders()
        removable, skipped = self.cleanup_plan
        if removable:
            total = sum(size for _, size in removable)
            print("확인 성공 뒤 정리할 오래된 폴더 {}개 (총 {})".format(len(removable), format_bytes(total)))
            for folder, size in removable:
                print("  삭제 예정 · {} ({})".format(clean(str(folder)), format_bytes(size)))
        if skipped:
            for folder, reason in skipped:
                print("  보존(정리 제외) · {} · {}".format(clean(str(folder)), clean(reason)))
        print("========================================")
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
            require(recommended == self.state["recommended"],
                    "기록과 현재 런처 권장판이 다릅니다.")
            recorded = {row["clientId"]: row for row in self.state.get("pc_result", [])}
            current = {row["clientId"]: row for row in plan["rows"]}
            for client_id, prev_row in sorted(recorded.items()):
                prev_status = prev_row.get("status", "")
                if prev_status in ("폐기됨 · 제외", "관리자 검토 대상 · 권한 추가 제외"):
                    continue
                cur_row = current.get(client_id)
                if cur_row is None or cur_row.get("status") != "이미 있음":
                    raise UpdateError("반영 때 있던 등록 PC({})의 런처 권한이 없어졌습니다.".format(clean(client_id)))
            require(plan["count"] == 0, "런처 권한이 빠진 등록 PC가 있습니다.")
            added = sorted(cid for cid in current if cid not in recorded)
            if added:
                msg = "반영 뒤 새로 등록된 PC {}대 확인됨 · {}".format(len(added), ", ".join(clean(c) for c in added))
                if self.log is not None:
                    print(msg, file=self.log)
                print(msg, flush=True)
            if not current:
                msg = "주의: 활성 등록 PC가 0대입니다."
                if self.log is not None:
                    print(msg, file=self.log)
                print(msg, flush=True)
            return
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
        print("원복 · uedt-server rollback")
        print("로그 도구 · " + clean(self.home / "bin/uedt-clean-logs"))
        if exists(self.home / "bin/uedt-server"):
            print("서버 명령 · uedt-server")
        if self.state.get("cleanup_backup"):
            print("기존 로그 도구 백업 · " + clean(self.state["cleanup_backup"]))
        print("암호화한 키 백업은 서버 밖의 승인된 저장소에도 보관하세요.")
        print("키 백업 파일 · " + clean(self.state["key_proof"]["file"]))

    def install_bin_tool(self, relative_source, name, backup_key):
        source = self.bundle / relative_source
        if not exists(source):
            return
        safe_path(source)
        destination = self.home / "bin" / name
        safe_path(destination.parent, is_directory=True, create=True)
        original = safe_path(destination, missing_ok=True)
        if original is None or digest(source) != digest(destination) or not original.st_mode & stat.S_IXUSR:
            with pinned_parent(destination, True) as folder:
                path = Path("/proc/self/fd") / str(folder)
                temporary = path / (".{}.".format(name) + uuid.uuid4().hex)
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
                            "설치 도구가 바뀌었습니다. 기존 파일을 확인한 뒤 다시 실행하세요. " + name)
                    if original is not None:
                        backup_name = "{}.backup.{}".format(name, uuid.uuid4().hex)
                        fd = os.open(destination.name, os.O_RDONLY | os.O_NOFOLLOW, dir_fd=folder)
                        with os.fdopen(fd, "rb") as previous, (path / backup_name).open("xb") as backup:
                            require(os.path.samestat(os.fstat(previous.fileno()), original), "기존 도구가 바뀌었습니다.")
                            shutil.copyfileobj(previous, backup)
                            os.fchmod(backup.fileno(), stat.S_IMODE(original.st_mode) & 0o700)
                            backup.flush()
                            os.fsync(backup.fileno())
                        sync_directory(destination.parent)
                        self.save(**{backup_key: str(destination.with_name(backup_name))})
                    if original is None:
                        os.link(str(temporary), str(path / destination.name), follow_symlinks=False)
                    else:
                        latest = os.stat(destination.name, dir_fd=folder, follow_symlinks=False)
                        require(os.path.samestat(latest, original) and latest.st_ctime_ns == original.st_ctime_ns,
                                "설치 도구가 바뀌었습니다. 기존 파일을 확인한 뒤 다시 실행하세요. " + name)
                        os.replace(str(temporary), str(path / destination.name))
                    sync_directory(destination.parent)
                finally:
                    if exists(temporary):
                        temporary.unlink()

    def install_log_cleanup(self):
        self.install_bin_tool("tools/uedt-clean-logs", "uedt-clean-logs", "cleanup_backup")
        self.install_bin_tool("tools/uedt-server", "uedt-server", "server_tool_backup")

    def _verify_cleanable_tree(self, folder, is_release_stage):
        try:
            info = folder.lstat()
        except OSError as error:
            return False, "폴더 상태를 확인할 수 없음({})".format(error.strerror), 0
        if not stat.S_ISDIR(info.st_mode) or info.st_uid != os.getuid():
            return False, "본인 소유의 일반 폴더가 아님", 0
        total_bytes = 0
        site_doc = None
        if is_release_stage:
            bundle_dir = folder / BUNDLE
            try:
                binfo = bundle_dir.lstat()
            except OSError:
                return False, "번들 하위 폴더(ue-dt-server-rhel84)가 없음", 0
            if not stat.S_ISDIR(binfo.st_mode) or binfo.st_uid != os.getuid():
                return False, "번들 하위 폴더(ue-dt-server-rhel84)가 본인 소유 일반 폴더가 아님", 0
            try:
                children = list(folder.iterdir())
            except OSError as error:
                return False, "폴더 내용을 읽을 수 없음({})".format(error.strerror), 0
            for child in children:
                try:
                    cinfo = child.lstat()
                except OSError as error:
                    return False, "항목을 확인할 수 없음({})".format(error.strerror), 0
                if stat.S_ISLNK(cinfo.st_mode) or cinfo.st_uid != os.getuid():
                    return False, "링크 또는 타인 소유 항목 포함({})".format(child.name), 0
                if child.name == BUNDLE:
                    continue
                if child.name not in ALLOWED_STAGE_EXTRAS or not stat.S_ISREG(cinfo.st_mode) or cinfo.st_nlink != 1:
                    return False, "알 수 없는 파일 포함({})".format(child.name), 0
                total_bytes += cinfo.st_size
            site_path = folder / "site.json"
            if not site_path.is_file() or site_path.is_symlink():
                return False, "초기 설정 폴더(site.json 없음)로 출처·설정 변경 여부를 확인할 수 없어 보존", 0
            try:
                site_doc = document(site_path)
            except (OSError, ValueError):
                return False, "site.json을 읽을 수 없음", 0
            if not isinstance(site_doc, dict) or not re.fullmatch(SHA, str(site_doc.get("config_sha", ""))):
                return False, "site.json에 유효한 config_sha가 없음", 0
            # Cross-check against release state.json if present
            rel_state_path = self.logs_root / folder.name / "state.json"
            if rel_state_path.is_file() and not rel_state_path.is_symlink():
                try:
                    rel_state = document(rel_state_path)
                except (OSError, ValueError):
                    return False, "반영 기록(state.json)을 읽을 수 없음", 0
                if (rel_state.get("config_sha") != site_doc.get("config_sha") or
                        rel_state.get("sha256") != site_doc.get("sha256")):
                    return False, "site.json이 반영 기록(state.json)과 다름", 0
            prev_txt = folder / "previous-release.txt"
            if prev_txt.is_file() and not prev_txt.is_symlink():
                try:
                    if prev_txt.read_text(encoding="ascii").strip() != site_doc.get("previous"):
                        return False, "previous-release.txt가 site.json 기록과 다름", 0
                except (OSError, UnicodeDecodeError):
                    return False, "previous-release.txt를 읽을 수 없음", 0
            arc_file = folder / "archive.tar.gz"
            if arc_file.is_file() and not arc_file.is_symlink():
                try:
                    if digest(arc_file) != site_doc.get("sha256"):
                        return False, "archive.tar.gz 해시가 site.json 기록과 다름", 0
                except OSError:
                    return False, "archive.tar.gz를 읽을 수 없음", 0
            target_dir = bundle_dir
            allowed_extras = ALLOWED_BUNDLE_EXTRAS
        else:
            target_dir = folder
            allowed_extras = frozenset({"SHA256SUMS"})
        manifest = target_dir / "SHA256SUMS"
        try:
            minfo = manifest.lstat()
        except OSError:
            return False, "SHA256SUMS 기록이 없음", 0
        if not stat.S_ISREG(minfo.st_mode) or minfo.st_uid != os.getuid() or minfo.st_nlink != 1:
            return False, "SHA256SUMS 소유자 또는 형식이 잘못됨", 0
        total_bytes += minfo.st_size
        expected = {}
        try:
            for line in manifest.read_text(encoding="ascii").splitlines():
                match = re.fullmatch("(" + SHA + ")  ([A-Za-z0-9_.+/-]+)", line)
                if not match:
                    return False, "SHA256SUMS 형식이 잘못됨", 0
                sha, rel = match.groups()
                if rel in expected or any(part in ("", ".", "..") for part in rel.split("/")):
                    return False, "SHA256SUMS 경로가 잘못됨", 0
                expected[rel] = sha
        except (OSError, UnicodeDecodeError):
            return False, "SHA256SUMS를 읽을 수 없음", 0
        if not expected:
            return False, "SHA256SUMS가 비어 있음", 0
        if is_release_stage:
            if not ({"update-site.py", "dt-setup.sh", SERVER, LAUNCHER} <= set(expected)):
                return False, "번들 필수 구성 항목이 SHA256SUMS에 없음", 0
        else:
            if "rollout-guide.py" not in expected:
                return False, "도구 폴더 필수 파일(rollout-guide.py)이 SHA256SUMS에 없음", 0
        actual_files = set()
        walk_errors = []
        for root_str, dirs, files in os.walk(str(target_dir), followlinks=False, onerror=walk_errors.append):
            root_path = Path(root_str)
            for name in dirs:
                p = root_path / name
                try:
                    pinfo = p.lstat()
                except OSError as error:
                    return False, "하위 폴더를 확인할 수 없음({})".format(error.strerror), 0
                if not stat.S_ISDIR(pinfo.st_mode) or pinfo.st_uid != os.getuid():
                    return False, "링크 또는 타인 소유 폴더 포함({})".format(p.relative_to(target_dir)), 0
            for name in files:
                p = root_path / name
                try:
                    pinfo = p.lstat()
                except OSError as error:
                    return False, "파일을 확인할 수 없음({})".format(error.strerror), 0
                rel = str(p.relative_to(target_dir)).replace("\\", "/")
                if not stat.S_ISREG(pinfo.st_mode) or pinfo.st_uid != os.getuid() or pinfo.st_nlink != 1:
                    return False, "링크 또는 타인 소유 파일 포함({})".format(rel), 0
                if rel != "SHA256SUMS":
                    total_bytes += pinfo.st_size
                actual_files.add(rel)
        if walk_errors:
            return False, "폴더 내부를 읽을 수 없음({})".format(walk_errors[0].strerror), 0
        unknown = actual_files - set(expected) - allowed_extras
        if unknown:
            return False, "알 수 없는 파일 포함({})".format(", ".join(sorted(unknown)[:3])), 0
        for rel, sha in expected.items():
            if rel not in actual_files:
                return False, "기록된 파일이 빠짐({})".format(rel), 0
            try:
                if digest(target_dir / rel) != sha:
                    return False, "기록과 내용이 다름({})".format(rel), 0
            except OSError:
                return False, "파일을 읽을 수 없음({})".format(rel), 0
        if is_release_stage and CONFIG in actual_files:
            try:
                if digest(target_dir / CONFIG) != site_doc["config_sha"]:
                    return False, "설정이 반영 기록(config_sha)과 다름", 0
            except OSError:
                return False, "설정 파일을 읽을 수 없음", 0
        return True, "", total_bytes

    @staticmethod
    def cleanup_tree(folder):
        safe_path(folder, is_directory=True)
        entries = {}

        def raise_walk_error(error):
            raise error

        for root, dirs, files in os.walk(str(folder), followlinks=False, onerror=raise_walk_error):
            for name in dirs:
                path = Path(root) / name
                safe_path(path, is_directory=True)
                entries[path.relative_to(folder).as_posix()] = None
            for name in files:
                path = Path(root) / name
                info = safe_path(path)
                entries[path.relative_to(folder).as_posix()] = [digest(path), info.st_size]
        return entries

    def plan_cleanup_folder(self, entry, is_release_stage, removable, skipped):
        try:
            inventory = self.cleanup_tree(entry)
            ok, reason, size = self._verify_cleanable_tree(entry, is_release_stage)
            if ok:
                self.cleanup_inventory[str(entry)] = inventory
                removable.append((entry, size))
            else:
                skipped.append((entry, reason))
        except (OSError, UpdateError) as error:
            skipped.append((entry, "폴더 내용을 확인할 수 없음 · " + str(error)))

    def plan_old_folders(self):
        protected_versions = {self.args.version}
        if self.state.get("previous_version"):
            protected_versions.add(self.state["previous_version"])
        protected_releases = {"release-" + v for v in protected_versions}
        if self.state.get("previous_config"):
            try:
                prev_conf = Path(self.state["previous_config"])
                if prev_conf.parent.parent.parent == self.stages:
                    rel_name = prev_conf.parent.parent.name
                    protected_releases.add(rel_name)
                    if rel_name.startswith("release-"):
                        protected_versions.add(rel_name[len("release-"):])
            except Exception:
                pass
        removable = []
        skipped = []
        # 1. ~/uedt-tools-<ver>-<hash> (protect current and actual rollback target versions)
        try:
            home_entries = sorted(self.home.iterdir(), key=lambda p: p.name) if self.home.is_dir() else []
        except OSError as error:
            home_entries = []
            skipped.append((self.home, "홈 폴더를 읽을 수 없음({})".format(error.strerror)))
        for entry in home_entries:
            m = re.fullmatch(r"uedt-tools-(" + VERSION + r")-[a-f0-9]+", entry.name)
            if m and m.group(1) not in protected_versions:
                self.plan_cleanup_folder(entry, False, removable, skipped)
        # 2. ~/uedt-bundle/release-<ver> (keep current + rollback target; never touch .rolled-back-*)
        try:
            stage_entries = (sorted(self.stages.iterdir(), key=lambda p: p.name)
                             if self.stages.is_dir() and not self.stages.is_symlink() else [])
        except OSError as error:
            stage_entries = []
            skipped.append((self.stages, "번들 상위 폴더를 읽을 수 없음({})".format(error.strerror)))
        for entry in stage_entries:
            if re.fullmatch(r"release-" + VERSION, entry.name) and entry.name not in protected_releases:
                self.plan_cleanup_folder(entry, True, removable, skipped)
        return removable, skipped

    def cleanup_old_folders(self):
        pending = list(self.state.get("cleanup_pending", []))
        inventories = dict(self.state.get("cleanup_inventory", {}))
        in_progress = self.state.get("cleanup_in_progress")
        for raw_path in list(pending):
            folder = Path(raw_path)
            try:
                self.remove_approved_folder(folder, inventories.get(raw_path), in_progress == raw_path)
            except (OSError, UpdateError) as error:
                print("  보존됨(정리 제외) · {} · {}".format(clean(raw_path), clean(str(error))), flush=True)
            pending.remove(raw_path)
            inventories.pop(raw_path, None)
            self.save(cleanup_in_progress=None, cleanup_pending=pending, cleanup_inventory=inventories)
        self.save(cleanup_done=True)

    def remove_approved_folder(self, folder, approved, resume):
        require((folder.parent == self.home and re.fullmatch(r"uedt-tools-" + VERSION + r"-[a-f0-9]+", folder.name)) or
                (folder.parent == self.stages and re.fullmatch(r"release-" + VERSION, folder.name)),
                "정리 대상 경로를 확인할 수 없습니다.")
        if not exists(folder):
            return
        require(isinstance(approved, dict) and approved, "승인 당시 파일 목록이 없습니다.")
        actual = self.cleanup_tree(folder)
        require(all(name in approved and value == approved[name] for name, value in actual.items()) and
                (resume or actual.keys() == approved.keys()), "승인 목록에 없거나 변경된 항목이 있습니다.")
        self.save(cleanup_in_progress=str(folder))
        ordered = sorted(actual, key=lambda name: (name.count("/"), name), reverse=True)
        for name in ordered:
            path = folder / name
            # Never recursively delete an entry added after the inventory check.
            with pinned_parent(path, True) as parent:
                if actual[name] is None:
                    os.rmdir(path.name, dir_fd=parent)
                else:
                    fd = os.open(path.name, os.O_PATH | os.O_NOFOLLOW, dir_fd=parent)
                    try:
                        info = os.fstat(fd)
                        require(stat.S_ISREG(info.st_mode) and info.st_uid == os.getuid() and info.st_nlink == 1 and
                                [digest(Path("/proc/self/fd") / str(fd)), info.st_size] == actual[name] and
                                os.path.samestat(info, os.stat(path.name, dir_fd=parent, follow_symlinks=False)),
                                "삭제 전 파일 내용이 바뀌었습니다.")
                        os.unlink(path.name, dir_fd=parent)
                    finally:
                        os.close(fd)
        with pinned_parent(folder, True) as parent:
            os.rmdir(folder.name, dir_fd=parent)
        size = "남은 용량 미집계" if resume else format_bytes(sum(value[1] for value in actual.values()
                                                              if value is not None))
        print("  삭제됨 · {} ({})".format(clean(str(folder)), size), flush=True)

    def finish_verified_update(self):
        if self.state.get("final_verified") is not True:
            self.step("결과 확인", self.verify, show=True, progress=False)
            if not self.approved:
                self.begin_changes()
            self.save(final_verified=True)
        if getattr(self.args, "cleanup_old_folders", False) and not self.state.get("cleanup_done", True):
            if not self.approved:
                self.begin_changes()
            self.cleanup_old_folders()

    def resume_completed_update(self):
        current = active_publish()
        version = self.step("현재 서버 버전", lambda: self.published_version(current), show=False, progress=False)
        require(parse_version(version) <= parse_version(self.args.version),
                "현재 서버({})가 새 번들({})보다 더 높은 버전입니다. 낮추려면 uedt-server rollback 을 실행하세요.".format(
                    version, self.args.version))
        require(current == self.state["candidate"] and version == self.args.version,
                "현재 활성 게시본 또는 버전이 완료 기록과 다릅니다. uedt-server status 로 확인하세요.")
        if self.state.get("final_verified") is True and (
                self.state.get("cleanup_done", True) or not getattr(self.args, "cleanup_old_folders", False)):
            print("이미 반영됨, 확인은 uedt-server verify", flush=True)
            return
        self.finish_verified_update()

    def apply(self):
        if (self.state["completed"] == len(STEPS) and not self.state.get("rollback_started") and
                not exists(PENDING)):
            self.with_current_publish(self.resume_completed_update)
            return
        require_tty()
        has_stage = exists(self.stage) and not self.prior_rolled_back
        if self.state["completed"] < 4 and not has_stage:
            self.step(STEPS[1], self.upload_permissions, show=False)
            if self.args.site_values is None or self.state["completed"] < 3:
                self.step(STEPS[2], self.server_before, show=False)
        bundle = self.step(STEPS[3], self.prepare_bundle, show=False)
        # A pending update must be recovered by dt-setup before the live service can be checked.
        if not exists(PENDING):
            self.step(BEFORE, lambda: self.verify_active(
                self.selection(self.state.get("update_started", False)), bundle))
        plan, promotions = self.step(PREVIEW, lambda: self.preview(bundle), show=False)
        self.step(APPROVAL, lambda: self.approve(plan, promotions), show=False)
        self.begin_changes()
        if "previous_recommended" not in self.state:
            self.save(previous_recommended={p: promotions[p]["recommendedRelease"] for p in PLATFORMS})
        if getattr(self.args, "cleanup_old_folders", False) and "cleanup_pending" not in self.state:
            removable = (self.cleanup_plan[0] if self.cleanup_plan else [])
            self.save(cleanup_pending=[str(p) for p, _ in removable], cleanup_inventory=self.cleanup_inventory,
                      cleanup_done=False, cleanup_in_progress=None)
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
        self.with_current_publish(self.finish_verified_update)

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

    def build_launcher_rollback_plan(self, binary):
        prev_map = self.state.get("previous_recommended")
        if prev_map is None:
            return {"legacy": True, "platforms": {}}
        platforms = {}
        for platform in PLATFORMS:
            prev_rec = prev_map.get(platform)
            expected_new = self.release_id(platform)
            cur = self.promotion(binary, platform)
            cur_rec = cur.get("recommendedRelease")
            rev = cur.get("revision")
            if prev_rec is None:
                platforms[platform] = {"action": "skip", "current": cur_rec, "target": None,
                                       "reason": "반영 직전 권장판이 없어 그대로 둡니다."}
            elif cur_rec == prev_rec:
                platforms[platform] = {"action": "done", "current": cur_rec, "target": prev_rec,
                                       "reason": "이미 직전 권장판으로 되돌려졌습니다."}
            elif cur_rec != expected_new:
                platforms[platform] = {"action": "skip", "current": cur_rec, "target": prev_rec,
                                       "reason": "반영 뒤 운영자가 권장판을 변경해 그대로 둡니다."}
            else:
                platforms[platform] = {"action": "revert", "current": cur_rec, "target": prev_rec,
                                       "revision": rev, "reason": ""}
        return {"legacy": False, "platforms": platforms}

    def rollback_preflight(self):
        require(self.state.get("update_started"), "서버를 갱신한 진행 기록이 없습니다.")
        self.check_stage()
        self.require_previous_receipt()
        current = active_publish()
        before, candidate = self.state["previous"], self.state["candidate"]
        require(current == candidate or (current == before and self.state.get("rollback_started")),
                "현재 활성 게시본과 원복 기록을 확인하세요.")
        binary = Path(current) / SERVER
        if not exists(binary):
            binary = self.bundle / SERVER
        self.rollback_plan = self.build_launcher_rollback_plan(binary)

    def rollback_confirm(self):
        require_tty()
        prev_ver = self.state["previous_version"]
        host = clean(socket.gethostname())
        print("========================================")
        print("복구 확인 · 서버 {}   계정 {}".format(host, clean(self.user.pw_name)))
        if active_publish() == self.state["previous"]:
            print("서버 {} 복구 완료 · 활성 경로 {}".format(prev_ver, self.state["previous"]))
        else:
            print("서버 게시본 · {} → {}".format(self.args.version, prev_ver))
            print("활성 경로 · {} → {}".format(self.state["candidate"], self.state["previous"]))
        plan = self.rollback_plan or {"legacy": True, "platforms": {}}
        if plan["legacy"]:
            print("런처 권장판 · 이전 권장판 기록이 없어(1.2.2 이하 도구 반영) 서버만 되돌립니다.")
        else:
            for platform in PLATFORMS:
                item = plan["platforms"][platform]
                if item["action"] == "revert":
                    print("{} 권장판 · {} → {}".format(platform, clean(item["current"]), clean(item["target"])))
                elif item["action"] == "done":
                    print("{} 권장판 · {} (이미 복구됨)".format(platform, clean(item["target"])))
                else:
                    print("{} 권장판 · 유지 ({} · {})".format(platform, clean(item["current"] or "없음"), item["reason"]))
            if any(item["action"] == "revert" for item in plan["platforms"].values()):
                print("참고: 이미 새 런처({})를 받은 PC는 자동으로 이전 버전으로 내려가지 않고 현재 버전을 유지합니다.".format(self.args.version))
                print("      아직 받지 않은 PC만 되돌린 권장판을 받습니다.")
        print("========================================")
        expected_phrase = "복구 " + prev_ver
        with open("/dev/tty", "r", encoding="utf-8") as terminal:
            print("복구를 진행하려면 '{}' 를 입력하세요: ".format(expected_phrase), end="", flush=True)
            answer = terminal.readline().strip()
            require(answer == expected_phrase, "복구 확인 문구가 달라 취소했습니다.")

    def rollback_launchers(self, before):
        binary = Path(before) / SERVER
        if not exists(binary):
            binary = self.bundle / SERVER
        plan = self.build_launcher_rollback_plan(binary)
        if plan["legacy"]:
            msg = "이전 런처 권장판 기록이 없어(1.2.2 이하 도구로 반영됨) 서버만 되돌렸습니다. 런처 권장판은 유지됩니다."
            print(msg, file=self.log)
            print(msg, flush=True)
            return
        done_map = dict(self.state.get("rollback_launchers", {}))
        for platform in PLATFORMS:
            item = plan["platforms"][platform]
            if item["action"] == "revert":
                target = item["target"]
                target_version = target.split("/")[3]
                self.command(self.server(binary, "promote", *self.platform_track(platform),
                                         "--version", target_version, "--expected-revision", str(item["revision"]),
                                         "--reason", "서버 복구(" + self.args.version + " → " + self.state["previous_version"] + ")에 따른 런처 권장판 복구"),
                             "런처 권장판 복구에 실패했습니다. " + platform)
                require(self.promotion(binary, platform)["recommendedRelease"] == target,
                        "런처 권장판 복구 결과가 예상과 다릅니다. " + platform)
                done_map[platform] = target
                self.save(rollback_launchers=done_map)
                msg = "{} 권장판 복구 완료 · {}".format(platform, clean(target))
                print(msg, file=self.log)
                print(msg, flush=True)
            else:
                msg = "{} 권장판 유지 · {} ({})".format(platform, clean(item["current"] or "없음"), item["reason"])
                print(msg, file=self.log)
                print(msg, flush=True)

    def rollback(self):
        self.rollback_preflight()
        current = active_publish()
        before, candidate = self.state["previous"], self.state["candidate"]
        self.save(rollback_started=True)
        if current == candidate or exists(PENDING):
            self.setup("rollback", "서버 원복에 실패했습니다.", "--site-previous", before,
                       "--site-candidate", candidate)
        self.verify_active(before)
        self.rollback_launchers(before)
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
    parser.add_argument("--confirm-rollback", action="store_true",
                        help="복구 전 대상 표시 및 확인 문구 입력 요구 (기본 활성화, 호환용)")
    parser.add_argument("--cleanup-old-folders", action="store_true",
                        help="반영과 결과 확인 성공 뒤 오래된 폴더 자동 정리")
    parser.add_argument("--strict-bundle", action="store_true",
                        help="서버 .sha256 및 번들 내부 launcher-checksums.json을 필수로 요구")
    args = parser.parse_args()
    if args.expect is not None and (args.site_values is None or not re.fullmatch(VERSION, args.expect[0]) or
                                   not re.fullmatch(SHA, args.expect[1])):
        parser.error("--expect에는 값 파일과 승인 버전·해시가 필요합니다.")
    if args.site_values is not None or args.version is None:
        if (args.operation == "rollback" and args.expect is None and args.site_values is not None) or any(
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
        args.previous_version = values.get("previousVersion")
        args.account = values["account"]
    if (not re.fullmatch(VERSION, args.version) or len(args.version) > 32 or not re.fullmatch(SHA, args.sha256 or "") or
            args.operation in ("apply", "preflight") and (args.archive is None or not args.archive.is_absolute()) or
            args.archive is not None and not args.archive.is_absolute() or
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
                    update.step("복구 확인", update.rollback_confirm, show=False, progress=False)
                    update.begin_changes()
                    update.step("서버 원복과 확인", update.rollback)
                    print("[{0}/{0}] 100% · {1:.1f}초 · 원복 완료".format(
                        len(ROLLBACK_PROGRESS), time.monotonic() - update.started), flush=True)
                else:
                    # The approved archive and diagnostic logs can stay on a noexec /tmp.
                    # For read-only preflight, prefer /tmp when executable so $HOME mtime is untouched.
                    tmp_noexec = True
                    try:
                        tmp_noexec = bool(os.statvfs("/tmp").f_flag & getattr(os, "ST_NOEXEC", 0x800))
                    except OSError:
                        pass
                    preview_base = "/tmp" if (args.operation == "preflight" and not tmp_noexec) else str(update.home)
                    with tempfile.TemporaryDirectory(prefix=".uedt-site-preview-", dir=preview_base) as preview:
                        preview_path = Path(preview)
                        safe_path(preview_path, is_directory=True)
                        update.preview_bundle = preview_path / BUNDLE
                        if args.operation == "preflight":
                            update.step("사전 점검", update.preflight, show=True, progress=False)
                        elif args.operation == "verify":
                            update.step("결과 확인", update.verify, show=True, progress=False)
                        else:
                            update.apply()
        if args.operation == "apply":
            offer_server_command_path()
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


def offer_server_command_path():
    path_helper = Path(__file__).resolve().with_name("linux-short-command-path.py")
    try:
        if not path_helper.is_file():
            return
        if subprocess.call([sys.executable, "-I", "-B", str(path_helper), "uedt-server"]) == 0:
            return
    except (OSError, KeyboardInterrupt):
        pass
    print('안내 · 로그인 시작 파일에 export PATH="$HOME/bin:$PATH"를 한 번 넣고 같은 계정으로 다시 로그인하세요.')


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
                    update.step("복구 확인", update.rollback_confirm)
                    update.begin_changes()
                    update.step("서버 원복과 확인", update.rollback)
                else:
                    update.step(args.operation, update.preflight if args.operation == "preflight" else update.verify)
        if args.operation == "apply":
            offer_server_command_path()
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
