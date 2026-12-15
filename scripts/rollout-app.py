"""Interactive app delivery using the distribution server's intake and authority."""

from contextlib import ExitStack, contextmanager
import ctypes
import fcntl
import hashlib
import json
import os
from pathlib import Path
import re
import stat
import subprocess
import sys
import tempfile
import uuid


SEGMENT = r"[A-Za-z0-9][A-Za-z0-9._-]{0,127}"
PLATFORMS = {"l": "linux-x64", "w": "windows-x64"}
SIDECAR_LIMIT = 1024 * 1024
COPY_RESERVE = 64 * 1024 * 1024
FINISHED_PHASES = ("done", "failed")
DIR_FLAGS = os.O_RDONLY | getattr(os, "O_DIRECTORY", 0) | getattr(os, "O_NOFOLLOW", 0)
FILE_FLAGS = os.O_RDONLY | getattr(os, "O_NONBLOCK", 0) | getattr(os, "O_NOFOLLOW", 0)


class DeliveryError(Exception):
    pass


def require(condition, message):
    if not condition:
        raise DeliveryError(message)


def visible(value):
    return "".join(char if char.isprintable() else ascii(char)[1:-1] for char in str(value))


def unique_fields(pairs):
    fields = {}
    for key, value in pairs:
        folded = key.lower()
        require(folded not in fields, "릴리스 정보의 중복 필드를 확인하세요.")
        fields[folded] = value
    return fields


def document(raw):
    return json.loads(raw.decode("utf-8-sig"), object_pairs_hook=unique_fields)


@contextmanager
def opened(name, flags, parent=None, mount=None, mode=0o600):
    fd = os.open(name, flags, mode, dir_fd=parent)
    try:
        if mount is not None:
            require(mount_id(fd) == mount, "다른 마운트입니다. FTP와 같은 저장소로 옮기세요 · " + visible(name))
        yield fd
    finally:
        os.close(fd)


def mount_id(fd):
    info = Path("/proc/self/fdinfo", str(fd)).read_text(encoding="ascii")
    return re.search(r"^mnt_id:\s*(\d+)$", info, re.M)[1]


def identity(info):
    return [info.st_dev, info.st_ino, info.st_uid, info.st_gid, info.st_mode,
            info.st_nlink, info.st_size, info.st_mtime_ns, info.st_ctime_ns]


def custody_identity(info):
    # A rename updates ctime. Compare the remaining identity and the full content in custody.
    return identity(info)[:-1]


def file_info(fd):
    info = os.fstat(fd)
    require(stat.S_ISREG(info.st_mode) and info.st_nlink == 1, "일반 파일 한 개를 사용하세요. 링크는 제거하세요.")
    return info


def read_sidecar(fd):
    info = file_info(fd)
    require(0 < info.st_size <= SIDECAR_LIMIT, "릴리스 정보 파일의 크기를 확인하세요.")
    return os.pread(fd, SIDECAR_LIMIT + 1, 0)


def read_pair(directory, side_name, direct, mount):
    with ExitStack() as stack:
        side = stack.enter_context(opened(side_name, FILE_FLAGS, directory, mount))
        side_before = identity(file_info(side))
        raw = read_sidecar(side)
        require(identity(file_info(side)) == side_before, "전송 중입니다. 업로드가 끝난 뒤 다시 실행하세요.")
        meta = document(raw)
        fields = [meta["projectid"], meta.get("environment", "prod"), meta.get("channel", "stable"),
                  meta["version"], meta.get("platform", "windows-x64")]
        require(all(isinstance(value, str) and re.fullmatch(SEGMENT, value) for value in fields) and
                fields[-1] in PLATFORMS.values(), "릴리스 정보의 프로젝트·트랙·버전·OS를 확인하세요.")
        name = meta["packagefile"]
        require(isinstance(name, str) and re.fullmatch(r"[^/\\:\x00-\x1f]{1,251}\.zip", name, re.I),
                "ZIP 이름이 올바르지 않습니다. 패키지를 다시 만드세요.")
        require(name != "release.json", "ZIP과 릴리스 정보 이름이 같습니다. 패키지를 다시 만드세요.")
        if direct or side_name != "release.json":
            stem = "{}-{}-{}".format(fields[0], fields[3], fields[4])
            require(name == stem + ".zip" and side_name == stem + ".release.json",
                    "파일 이름이 릴리스 정보와 다릅니다. 같은 이름의 ZIP과 .release.json을 올리세요.")
        tree = set(os.listdir(directory))
        require(name in tree, "ZIP 짝이 없습니다. 전송한 파일 이름을 확인하세요.")
        if direct:
            require(not any(item + suffix in tree for item in (name, side_name)
                            for suffix in (".uploading", ".part", ".tmp")),
                    "임시 파일이 있습니다. 전송을 끝내고 다시 실행하세요.")
        else:
            require(not any(item.lower().endswith((".uploading", ".part", ".tmp")) for item in tree),
                    "임시 파일이 있습니다. 전송을 끝내고 다시 실행하세요.")
            require(tree == {name, side_name}, "남는 파일이 있습니다. 완료 폴더에는 두 파일만 두세요.")
        package = stack.enter_context(opened(name, FILE_FLAGS, directory, mount))
        info = file_info(package)
        digest, size = meta["packagesha256"], meta["packagesize"]
        require(isinstance(digest, str) and re.fullmatch(r"[0-9a-fA-F]{64}", digest) and
                type(size) is int and size > 0, "릴리스 정보의 SHA-256과 ZIP 크기를 확인하세요.")
        require(info.st_size == size, "ZIP 전송이 완료되지 않았거나 크기가 다릅니다. 다시 전송하세요.")
        return {"release": "/".join(fields), "display": meta.get("displayname") or fields[0], "size": size, "sha": digest.lower(),
                "metadata": hashlib.sha256(raw).hexdigest(), "names": [side_name, name],
                "identities": [side_before, identity(info)]}


def scan(inbox, mount, report):
    candidates, paired = [], set()
    entries = sorted(os.listdir(inbox))
    for name in entries:
        if name.startswith(".") or re.fullmatch(r"r14-add-[a-f0-9]{32}", name):
            continue
        try:
            mode = os.stat(name, dir_fd=inbox, follow_symlinks=False).st_mode
            if stat.S_ISLNK(mode):
                raise DeliveryError("링크입니다. 일반 파일이나 완료 폴더를 사용하세요.")
            if stat.S_ISDIR(mode):
                with opened(name, DIR_FLAGS, inbox, mount) as folder:
                    children = os.listdir(folder)
                    sides = [item for item in children if item == "release.json" or item.endswith(".release.json")]
                    require(len(sides) == 1, "릴리스 정보 짝을 확인하세요. 완료 폴더에 한 짝만 두세요.")
                    row = read_pair(folder, sides[0], False, mount)
                    row.update(folder=name, directory=identity(os.fstat(folder))[:4])
            elif name.endswith(".release.json"):
                paired.add(name[:-len(".release.json")] + ".zip")
                row = read_pair(inbox, name, True, mount)
                row.update(folder=None, directory=identity(os.fstat(inbox))[:4])
            else:
                continue
            candidates.append(row)
        except (OSError, ValueError, AttributeError, KeyError, IndexError, TypeError, DeliveryError) as error:
            report("제외 · {} · {}".format(visible(name), visible(error)))
    for name in entries:
        if name.lower().endswith((".uploading", ".part", ".tmp")):
            report("전송 중 · " + visible(name))
        elif name.lower().endswith(".zip") and name not in paired:
            report("릴리스 정보 짝 없음 · {} · 같은 stem의 .release.json을 올리세요.".format(visible(name)))
    return candidates


def persist(path, state):
    fd, temp = tempfile.mkstemp(prefix=".app-", dir=path.parent)
    try:
        with os.fdopen(fd, "w", encoding="utf-8") as stream:
            json.dump(state, stream, ensure_ascii=False)
            stream.flush()
            os.fsync(stream.fileno())
        os.replace(temp, path)
        with opened(path.parent, DIR_FLAGS) as directory:
            os.fsync(directory)
    finally:
        if os.path.exists(temp):
            os.unlink(temp)


def rename_new(source, destination, source_fd, destination_fd):
    rename = ctypes.CDLL(None, use_errno=True).renameat2
    rename.argtypes = [ctypes.c_int, ctypes.c_char_p, ctypes.c_int, ctypes.c_char_p, ctypes.c_uint]
    if rename(source_fd, os.fsencode(source), destination_fd, os.fsencode(destination), 1) != 0:
        number = ctypes.get_errno()
        raise OSError(number, os.strerror(number), source)


def private_directory(fd):
    info = os.fstat(fd)
    require(info.st_uid == os.getuid() and stat.S_IMODE(info.st_mode) == 0o700,
            "비공개 작업 폴더의 소유자와 권한을 확인하세요.")


def transfer(fd, destination=None, notice=None):
    size = file_info(fd).st_size
    digest = hashlib.sha256()
    offset, last = 0, None
    while offset < size:
        chunk = os.pread(fd, min(1024 * 1024, size - offset), offset)
        require(chunk, "파일 크기가 바뀌었습니다. 전송을 다시 확인하세요.")
        if destination is not None:
            destination.write(chunk)
        digest.update(chunk)
        offset += len(chunk)
        percent = 100 * offset // size
        if notice is not None and (last is None or percent // 5 != last // 5):
            notice("ZIP 복사·해시 · {}%".format(percent))
        last = percent
    if notice is not None and last != 100:
        notice("ZIP 복사·해시 · 100%")
    return digest.hexdigest()


def same_prefix(partial, original, size):
    for offset in range(0, size, 1024 * 1024):
        count = min(1024 * 1024, size - offset)
        expected = os.pread(original, count, offset)
        if len(expected) != count or os.pread(partial, count, offset) != expected:
            return False
    return True


def check_copy_space(work, size):
    space = os.fstatvfs(work)
    available = space.f_bavail * space.f_frsize
    needed = size + COPY_RESERVE
    require(available >= needed, "복사 공간 부족 · 필요 {:,} B · 남음 {:,} B · 작업 저장소의 여유 공간을 확보하세요."
            .format(needed, available))


def track_of(release):
    return release.rsplit("/", 2)[0] + "/" + release.rsplit("/", 1)[-1]


def read_states(directory):
    if not directory.exists() and not directory.is_symlink():
        return []
    with opened(directory, DIR_FLAGS) as handle:
        private_directory(handle)
        return [(directory / name, json.loads((directory / name).read_text(encoding="utf-8")))
                for name in sorted(os.listdir(handle)) if re.fullmatch(r"[0-9a-f]{32}\.json", name)]


def pending_source(row, snapshot, store):
    if not row["folder"]:
        return False
    folder = row["folder"]
    upload = hashlib.sha256(("ftp-accept:" + folder).encode()).hexdigest()[:32]
    path = store / "incoming" / ("ftp-" + upload)
    return ((store / ".ftp-intake" / (upload + ".json")).exists() or
            any(Path(job["source"]) == path for job in snapshot["jobs"]))


def same_delivery(left, right):
    def stable(row):
        return (row["folder"], row["directory"], row["names"], row["metadata"], row["sha"],
                [item[:4] + item[5:8] for item in row["identities"]])
    return stable(left) == stable(right)


class Operator:
    def __init__(self, base, home, log):
        self.store = base / "store"
        self.inbox = self.store / "ftp-inbox"
        self.server = base / "publish/dt-current/server-linux-x64/UeDtLauncher.DistributionServer"
        self.config = base / "config/server.json"
        self.home = home
        self.records = home / ".uedt-app-add"
        self.log = log
        require(Path(document(self.config.read_bytes())["root"]) == self.store,
                "서버 설정의 저장소와 FTP 경로를 확인하세요.")

    def say(self, message, error=False):
        print(message, file=sys.stderr if error else sys.stdout, flush=True)
        with self.log.open("a", encoding="utf-8") as output:
            print(message, file=output, flush=True)

    def server_json(self, *args, data=None):
        command = [str(self.server), *args, "--config", str(self.config)]
        with tempfile.TemporaryFile() as stdout, tempfile.TemporaryFile() as stdin:
            if data is not None:
                stdin.write(data)
                stdin.seek(0)
            with subprocess.Popen(command, stdin=stdin, stdout=stdout, stderr=subprocess.PIPE,
                                  universal_newlines=True, encoding="utf-8", errors="replace") as child:
                for line in child.stderr:
                    self.say(visible(line.rstrip("\r\n")), error=True)
                result = child.wait()
            stdout.seek(0)
            raw = stdout.read().decode("utf-8", errors="replace").strip()
        if result != 0:
            if raw:
                self.say(visible(raw), error=True)
            raise DeliveryError("서버 작업 실패 (종료 코드 {}). 로그에서 위 단계를 확인하세요.".format(result))
        start = re.search(r"^[{\[]", raw, re.M)
        require(start is not None, "서버 결과를 읽지 못했습니다. 로그를 확인하세요.")
        return json.loads(raw[start.start():])

    def app(self, *args, data=None):
        return self.server_json("operator-app", *args, data=data)

    def answer(self, question):
        require(sys.stdin.isatty() and sys.stdout.isatty(), "SSH 대화형 터미널에서 직접 실행하세요.")
        print(question, end=" ", flush=True)
        answer = sys.stdin.readline()
        require(answer != "", "입력이 끊겼습니다. 같은 명령을 다시 실행하세요.")
        return answer.strip()

    def choose(self, rows, label, prompt="번호 [Enter 취소]"):
        for index, row in enumerate(rows, 1):
            self.say("{} · {}".format(index, label(row)))
        answer = self.answer(prompt)
        require(answer, "선택을 취소했습니다.")
        require(re.fullmatch(r"[0-9]{1,9}", answer) and 1 <= int(answer) <= len(rows),
                "화면에 표시된 번호를 선택하세요.")
        return rows[int(answer) - 1]

    def confirm(self, message):
        require(self.answer(message + " [y/N]").lower() == "y", "작업을 취소했습니다.")

    def preflight(self, row, snapshot):
        release = row["release"]
        require(release not in snapshot["retired"], "아카이브된 릴리스 ID입니다. 새 버전으로 올리세요.")
        require(not any(item["releaseId"] == release for item in snapshot["releases"]),
                "이미 게시된 릴리스 ID입니다. app status를 확인하거나 새 버전으로 올리세요.")
        require(not pending_source(row, snapshot, self.store),
                "같은 원본이 이미 접수 중입니다. 기존 작업 ID를 확인하세요.")

    @contextmanager
    def source(self, inbox, mount, row):
        if row["folder"]:
            with opened(row["folder"], DIR_FLAGS, inbox, mount) as folder:
                require(identity(os.fstat(folder))[:4] == row["directory"], "완료 폴더가 바뀌었습니다.")
                yield folder
        else:
            require(identity(os.fstat(inbox))[:4] == row["directory"], "FTP 경로가 바뀌었습니다.")
            yield inbox

    def summarize(self, row, new):
        project, environment, channel, version, platform = row["release"].split("/")
        if new:
            self.say("=== 새 프로젝트 ===")
        self.say("{} · {}".format(project, visible(row["display"])))
        self.say("{} / {} · {} · {} · {:,} B".format(environment, channel, version, platform, row["size"]))
        self.say("SHA-256 · {}…{}".format(row["sha"][:8], row["sha"][-8:]))

    def add(self):
        require(sys.stdin.isatty() and sys.stdout.isatty(), "SSH 대화형 터미널에서 직접 실행하세요.")
        snapshot = self.app("status")
        with ExitStack() as stack:
            store = stack.enter_context(opened(self.store, DIR_FLAGS))
            mount = mount_id(store)
            inbox = stack.enter_context(opened("ftp-inbox", DIR_FLAGS, store, mount))
            rows = scan(inbox, mount, self.say)
            active = [(path, state) for path, state in read_states(self.records) if state["phase"] not in FINISHED_PHASES]
            for path, state in active:
                # A changed re-upload remains a separate candidate and cannot replace the saved approval.
                rows = [row for row in rows if not same_delivery(row, state["row"])]
                rows.append(dict(state["row"], resume=str(path)))
            require(rows, "완료된 파일 짝이 없습니다. FTP 전송과 위 안내를 확인하세요.")
            row = self.choose(rows, lambda item: item["release"] + " · " + visible(item["folder"] or item["names"][1]) +
                              (" · 작업 재개" if "resume" in item else ""))
            path = Path(row.pop("resume")) if "resume" in row else None
            if path is None:
                self.preflight(row, snapshot)
                require(not any(row["release"] == state["row"]["release"] or
                                (row["folder"], row["names"]) == (state["row"]["folder"], state["row"]["names"])
                                for _, state in active), "같은 원본 또는 릴리스 작업이 진행 중입니다. 재개 항목을 고르세요.")
                project = row["release"].split("/")[0] + "/"
                new = not any(item.startswith(project) for item in snapshot["retired"]) and not any(
                    item["releaseId"].startswith(project) for item in snapshot["releases"])
                self.summarize(row, new)
                self.confirm("이 파일 짝을 접수하고 게시할까요?")
            else:
                state = json.loads(path.read_text(encoding="utf-8"))
                self.summarize(row, state["new"])
                self.confirm("이 작업을 이어서 진행할까요?")
            # Lock the private record directory. The server's FTP and authority locks still guard its own writers.
            self.records.mkdir(mode=0o700, exist_ok=True)
            record_dir = stack.enter_context(opened(self.records, DIR_FLAGS))
            private_directory(record_dir)
            try:
                fcntl.flock(record_dir, fcntl.LOCK_EX | fcntl.LOCK_NB)
            except BlockingIOError:
                raise DeliveryError("다른 app add 작업이 진행 중입니다. 완료 뒤 다시 실행하세요.") from None
            if path is None:
                self.preflight(row, self.app("status"))
                require(not any(other["phase"] not in FINISHED_PHASES and (other["row"]["release"] == row["release"] or
                    (other["row"]["folder"], other["row"]["names"]) == (row["folder"], row["names"]))
                    for _, other in read_states(self.records)), "같은 원본이 진행 중입니다. 재개 항목을 고르세요.")
                path = self.records / (uuid.uuid4().hex + ".json")
                state = {"phase": "copy", "row": row, "new": new}
                persist(path, state)
            else:
                state = json.loads(path.read_text(encoding="utf-8"))
                require(state["phase"] not in FINISHED_PHASES, "이미 끝난 작업입니다. app status를 확인하세요.")
            try:
                os.mkdir(".uedt-app-work", mode=0o700, dir_fd=store)
            except FileExistsError:
                pass
            work = stack.enter_context(opened(".uedt-app-work", DIR_FLAGS, store, mount))
            private_directory(work)
            self.deliver(path, state, work, inbox, mount)

    def deliver(self, path, state, work, inbox, mount):
        row = state["row"]
        tag = "r14-add-" + path.stem
        if state["phase"] in ("copy", "normalize", "stage"):
            self.preflight(row, self.app("status"))
            try:
                self.stage(path, state, tag, work, inbox, mount)
            except (OSError, ValueError, KeyError, DeliveryError) as error:
                if state["phase"] in ("copy", "normalize"):
                    self.discard_copy(state, tag, work, mount)
                    state["phase"] = "failed"
                    persist(path, state)
                raise DeliveryError("{} · {}".format(visible(self.inbox / (row["folder"] or row["names"][1])),
                                                     visible(error))) from None
        if state["phase"] == "intake":
            self.say("접수 · " + row["release"])
            try:
                receipt = self.app("intake", tag, row["release"], row["metadata"])
            except DeliveryError:
                # A lost response or a held server claim must keep the resumable tag.
                job = self.app("intake-job", tag)["job"]
                if job and job["state"] in ("failed", "rejected"):
                    self.record_intake_failure(path, state, job["id"], job["state"], job.get("source"))
                raise
            if receipt["state"] in ("failed", "rejected"):
                self.record_intake_failure(path, state, receipt["jobId"], receipt["state"], receipt["preservedAt"])
            require(receipt["state"] in ("pending", "publishing", "published") and receipt["originalRemoved"] and
                    not receipt["preservedAt"], "접수 실패 · 작업 {} · 원본과 서버 로그를 확인하세요.".format(receipt["jobId"]))
            state.update(phase="approve", job=receipt["jobId"])
            persist(path, state)
        if state["phase"] == "approve":
            self.say("게시 · " + row["release"])
            try:
                receipt = self.app("approve", state["job"], row["release"], row["metadata"])
            except DeliveryError as error:
                try:
                    job = self.app("intake-job", tag)["job"]
                except DeliveryError:
                    raise error from None
                if job and job["id"] == state["job"] and job["state"] in ("failed", "rejected"):
                    self.record_intake_failure(path, state, job["id"], job["state"], job.get("snapshot") or job.get("source"))
                raise
            self.check_receipt(receipt, row, state["job"])
            state["phase"] = "cleanup"
            persist(path, state)
        if state["phase"] == "cleanup":
            self.say("게시 확인 · " + row["release"])
            self.check_receipt(self.app("verify", row["release"]), row, state["job"])
            self.say("원본 정리")
            self.cleanup(state, tag, work, inbox, mount)
            state["phase"] = "grants" if state["new"] else "done"
            persist(path, state)
        if state["phase"] == "grants":
            self.grants(row["release"].rsplit("/", 2)[0].replace("/", ":"))
            state["phase"] = "done"
            persist(path, state)
        self.say("설치·실행 확인 뒤 권장판 지정 · ~/bin/uedt-server app promote --select")

    @staticmethod
    def record_intake_failure(path, state, job, outcome, preserved):
        state.update(phase="failed", job=job, intakeFailure=outcome, preservedAt=preserved)
        persist(path, state)
        message = "접수 실패 · 작업 {} · 파일을 고쳐 같은 버전으로 다시 올리세요.".format(job)
        if preserved:
            message += " · 보존 경로 {} · 작업 로그와 서버 정리 메뉴를 확인하세요.".format(visible(preserved))
        raise DeliveryError(message)

    @staticmethod
    def check_receipt(receipt, row, job):
        require(receipt["releaseId"] == row["release"] and receipt["jobId"] == job and
                receipt["packageSha256"].lower() == row["sha"], "게시 결과가 승인한 패키지와 다릅니다.")

    def stage(self, path, state, tag, work, inbox, mount):
        row = state["row"]
        if state["phase"] == "copy":
            self.say("원본 재검사 · " + row["release"])
            with ExitStack() as stack:
                source = stack.enter_context(self.source(inbox, mount, row))
                require(read_pair(source, row["names"][0], row["folder"] is None, mount) ==
                        {key: value for key, value in row.items() if key not in ("folder", "directory")},
                        "선택한 파일 짝이 바뀌었습니다. 다시 조회하세요.")
                side, archive = [stack.enter_context(opened(name, FILE_FLAGS, source, mount)) for name in row["names"]]
                require([identity(file_info(fd)) for fd in (side, archive)] == row["identities"],
                        "선택한 원본이 바뀌었습니다. 다시 조회하세요.")
                raw = read_sidecar(side)
                require(hashlib.sha256(raw).hexdigest() == row["metadata"], "릴리스 정보가 바뀌었습니다.")
                self.app("check-sidecar", data=raw)
                inputs = {"release.json": side, row["names"][1]: archive}
                require(self.discard_copy(state, tag, work, mount, inputs), "이전 사본을 확인하세요.")
                check_copy_space(work, len(raw) + row["size"])
                os.mkdir(tag, mode=0o700, dir_fd=work)
                target = stack.enter_context(opened(tag, DIR_FLAGS, work, mount))
                private_directory(target)
                os.fsync(work)
                state.update(copyDirectory=identity(os.fstat(target))[:4], copyFiles={})
                persist(path, state)
                for name, fd in zip(("release.json", row["names"][1]), (side, archive)):
                    with opened(name, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, target, mount) as output:
                        stamp = identity(file_info(output))
                        os.fsync(target)
                        state["copyFiles"][name] = {"created": stamp[:6]}
                        persist(path, state)
                        try:
                            with os.fdopen(os.dup(output), "wb") as stream:
                                actual = transfer(fd, stream, self.say if fd == archive else None)
                                stream.flush()
                                os.fsync(stream.fileno())
                        finally:
                            state["copyFiles"][name]["written"] = identity(file_info(output))
                            persist(path, state)
                    require(actual == (row["sha"] if fd == archive else row["metadata"]),
                            "전체 SHA-256이 다릅니다. 전송한 ZIP과 릴리스 정보를 확인하세요.")
                require([identity(file_info(fd)) for fd in (side, archive)] == row["identities"] and
                        [identity(os.stat(name, dir_fd=source, follow_symlinks=False)) for name in row["names"]] ==
                        row["identities"], "복사 중 원본이 바뀌었습니다. 파일을 다시 전송하세요.")
                if row["folder"] is not None:
                    require(set(os.listdir(source)) == set(row["names"]), "완료 폴더에 다른 파일이 생겼습니다.")
                os.fsync(target)
                state.update(phase="normalize", staged=identity(os.fstat(target))[:4])
                persist(path, state)
        if state["phase"] == "normalize":
            with ExitStack() as stack:
                source = stack.enter_context(self.source(inbox, mount, row))
                files = []
                for name, expected, digest in zip(row["names"], row["identities"], (row["metadata"], row["sha"])):
                    fd = stack.enter_context(opened(name, FILE_FLAGS, source, mount))
                    current = identity(file_info(fd))
                    # A prior invocation may have stopped immediately after chmod. Recheck its bytes in that case.
                    adjusted = expected[:-1].copy()
                    adjusted[4] = stat.S_IFREG | 0o644
                    require(current == expected or (current[2] == os.getuid() and current[:-1] == adjusted and
                                                    transfer(fd) == digest and identity(file_info(fd)) == current),
                            "권한 확인 중 원본이 바뀌었습니다 · " + visible(name))
                    files.append((fd, current))
                for fd, before in files:
                    require(identity(file_info(fd)) == before, "권한 확인 중 원본이 바뀌었습니다.")
                    if before[2] == os.getuid() and stat.S_IMODE(before[4]) != 0o644:
                        os.fchmod(fd, 0o644)
                if row["folder"] is not None and os.fstat(source).st_uid == os.getuid():
                    os.fchmod(source, 0o755)
                state.update(phase="stage", cleanupIdentities=[identity(file_info(fd)) for fd, _ in files])
                persist(path, state)
        try:
            info = os.stat(tag, dir_fd=inbox, follow_symlinks=False)
        except FileNotFoundError:
            with opened(tag, DIR_FLAGS, work, mount) as target:
                require(identity(os.fstat(target))[:4] == state["staged"], "비공개 접수 폴더가 바뀌었습니다.")
                rename_new(tag, tag, work, inbox)
            os.fsync(work)
            os.fsync(inbox)
        else:
            require(identity(info)[:4] == state["staged"], "FTP 접수 폴더 이름이 이미 사용 중입니다.")
        state["phase"] = "intake"
        persist(path, state)

    def discard_copy(self, state, tag, work, mount, inputs=None):
        scratch = self.store / ".uedt-app-work" / tag
        try:
            with opened(tag, DIR_FLAGS, work, mount) as target:
                private_directory(target)
                require(identity(os.fstat(target))[:4] == state.get("copyDirectory"), "사본 폴더의 신원이 다릅니다.")
                for name in os.listdir(target):
                    recorded = state.get("copyFiles", {}).get(name)
                    if not recorded:
                        self.say("사본 보존 · " + visible(scratch / name))
                        continue
                    try:
                        with opened(name, FILE_FLAGS, target, mount) as fd:
                            current = identity(file_info(fd))
                            original = (inputs or {}).get(name)
                            require(current[:6] == recorded["created"] and
                                    (current == recorded.get("written") or original is not None and
                                     "written" not in recorded and same_prefix(fd, original, current[6])) and
                                    identity(os.stat(name, dir_fd=target, follow_symlinks=False)) == current,
                                    "이번에 만든 사본인지 확인할 수 없습니다.")
                            os.unlink(name, dir_fd=target)
                            os.fsync(target)
                    except (OSError, DeliveryError) as error:
                        self.say("사본 보존 · {} · {}".format(visible(scratch / name), visible(error)))
                if os.listdir(target):
                    return False
                os.rmdir(tag, dir_fd=work)
                os.fsync(work)
        except FileNotFoundError:
            return True
        except (OSError, DeliveryError) as error:
            self.say("사본 보존 · {} · {}".format(visible(scratch), visible(error)))
            return False
        return True

    def cleanup(self, state, tag, work, inbox, mount):
        row = state["row"]
        custody = tag + ".cleanup"
        folder_slot = tag + ".folder"
        if row["folder"] and folder_slot in os.listdir(work):
            self.finish_folder_cleanup(row, folder_slot, work, inbox, mount)
        try:
            os.mkdir(custody, mode=0o700, dir_fd=work)
        except FileExistsError:
            pass
        with opened(custody, DIR_FLAGS, work, mount) as held:
            private_directory(held)
            try:
                with self.source(inbox, mount, row) as source:
                    require(row["folder"] is None or identity(
                        os.stat(row["folder"], dir_fd=inbox, follow_symlinks=False))[:4] == row["directory"],
                        "완료 폴더가 바뀌었습니다.")
                    for name, expected, digest in zip(row["names"], state["cleanupIdentities"],
                                                      (row["metadata"], row["sha"])):
                        try:
                            self.clean_file(source, held, mount, name, expected, digest)
                        except (OSError, DeliveryError) as error:
                            origin = self.inbox / (row["folder"] or "") / name
                            self.say("원본 보존 · {} · {}".format(visible(origin), visible(error)))
                    if row["folder"]:
                        folder = row["folder"]
                        if os.fstat(source).st_uid == os.getuid() and not os.listdir(source) and not os.listdir(held):
                            rename_new(folder, folder_slot, inbox, work)
                            os.fsync(inbox)
                            os.fsync(work)
                            self.finish_folder_cleanup(row, folder_slot, work, inbox, mount)
                        else:
                            self.folder_preserved(self.inbox / folder)
            except FileNotFoundError:
                pass  # A prior invocation may already have removed the empty folder.
            except (OSError, DeliveryError) as error:
                self.say("원본 보존 · {} · {}".format(visible(self.inbox / (row["folder"] or "")), visible(error)))
            if os.listdir(held):
                self.say("정리 중 보존한 파일 · " + visible(self.store / ".uedt-app-work" / custody))
            else:
                os.rmdir(custody, dir_fd=work)

    def finish_folder_cleanup(self, row, slot, work, inbox, mount):
        try:
            with opened(slot, DIR_FLAGS, work, mount) as directory:
                require(identity(os.fstat(directory))[:4] == row["directory"] and not os.listdir(directory),
                        "완료 폴더가 바뀌었습니다.")
                os.rmdir(slot, dir_fd=work)
                os.fsync(work)
        except (OSError, DeliveryError):
            try:
                rename_new(slot, row["folder"], work, inbox)
                os.fsync(inbox)
                os.fsync(work)
                self.folder_preserved(self.inbox / row["folder"])
            except OSError:
                self.folder_preserved(self.store / ".uedt-app-work" / slot)

    def folder_preserved(self, path):
        self.say("완료 폴더 보존 · {} · FTP에 남은 폴더와 파일을 확인한 뒤 백업·반영 사전 점검을 다시 하세요."
                 .format(visible(path)))

    @staticmethod
    def clean_file(source, held, mount, name, expected, digest):
        if name not in os.listdir(held):
            try:
                with opened(name, FILE_FLAGS, source, mount) as fd:
                    require(identity(file_info(fd)) == expected, "파일이 바뀌었습니다.")
                    rename_new(name, name, source, held)
            except FileNotFoundError:
                return
            os.fsync(source)
            os.fsync(held)
        try:
            with opened(name, FILE_FLAGS, held, mount) as fd:
                before = identity(file_info(fd))
                require(custody_identity(file_info(fd)) == expected[:-1] and transfer(fd) == digest and
                        before == identity(file_info(fd)), "파일의 신원 또는 해시가 바뀌었습니다.")
                os.unlink(name, dir_fd=held)
                os.fsync(held)
        except (OSError, DeliveryError):
            rename_new(name, name, held, source)
            os.fsync(source)
            os.fsync(held)
            raise

    def grants(self, track):
        require(re.fullmatch(":".join([SEGMENT] * 3), track), "--track 프로젝트:환경:채널을 지정하세요.")
        pending = self.app("grant-recovery", "preview")
        if pending["pending"]:
            self.say("중단된 PC 권한 작업 · {} · {}".format(pending["track"], ", ".join(pending["clients"])))
            self.confirm("기존 작업을 먼저 완료할까요?")
            self.app("grant-recovery", pending["fingerprint"])
            self.say("PC 권한 작업 재개 완료")
            if pending["track"] == track:
                return
        self.say("이 트랙을 볼 PC · " + track)
        self.say("나중에 추가 · ~/bin/uedt-server app grants --track " + track)
        self.say("새 PC 등록 프로필 · 운영 콘솔 19에서 이 트랙을 기본값으로 선택하세요.")
        clients = self.app("grant-clients")
        if not clients:
            self.say("등록 PC가 없습니다.")
            return
        for index, client in enumerate(clients, 1):
            self.say("{} · {}".format(index, client))
        answer = self.answer("PC 번호 여러 개 [쉼표 또는 공백] · a 전체 · Enter 건너뜀")
        if not answer:
            return
        numbers = re.split(r"[,\s]+", answer)
        if answer.lower() == "a":
            selected = clients
        else:
            require(all(re.fullmatch(r"[0-9]{1,9}", number) and 1 <= int(number) <= len(clients) for number in numbers),
                    "화면에 표시된 PC 번호를 선택하세요.")
            selected = sorted({clients[int(number) - 1] for number in numbers})
        ids = ",".join(selected)
        preview = self.app("grant", track, ids, "preview")
        for row in preview["rows"]:
            self.say("{} · {}".format(row["clientId"], row["status"]))
        for row in preview.get("preview") or []:
            for label, policy in (("변경 전", row["before"]), ("변경 후", row["after"])):
                grants = ["{}:{}:{} ({})".format(grant["projectId"], grant["environment"], grant["channel"],
                          ", ".join(grant.get("versions") or []) or "전체 버전") for grant in policy["grants"]]
                self.say("{} · {} · IP/CIDR {} · 다운로드·실행 {} · 업로드 {}".format(
                    row["clientId"], label, ", ".join(policy["addresses"]), ", ".join(grants) or "없음",
                    ", ".join(policy["uploadGrants"]) or "없음"))
        if preview["count"] and self.answer("표시된 PC에 다운로드·실행을 허용할까요? [y/N]").lower() == "y":
            self.app("grant", track, ids, preview["fingerprint"])
            self.say("PC 트랙 권한 추가 완료")

    def change(self, action):
        platform = PLATFORMS.get(self.answer("플랫폼 [l/w]").lower())
        require(platform, "Linux는 l, Windows는 w를 입력하세요.")
        snapshot = self.app("status")
        releases = [item["releaseId"] for item in snapshot["releases"] if item["releaseId"].endswith("/" + platform)]
        tracks = sorted({track_of(item) for item in releases})
        require(tracks, "이 OS에 게시된 트랙이 없습니다. app add로 게시하세요.")
        track = self.choose(tracks, str) if len(tracks) > 1 else tracks[0]
        history = [event for event in snapshot["history"] if event["track"] == track]
        current, revision = (history[-1]["releaseId"], history[-1]["revision"]) if history else (None, 0)
        if action == "rollback":
            choices = list(dict.fromkeys(event["releaseId"] for event in reversed(history[:-1])
                                         if event["releaseId"] in releases and event["releaseId"] != current))
            require(choices, "복구할 이전 권장판이 없습니다. 첫 권장판이거나 이전 버전이 아카이브되었습니다.")
        else:
            choices = sorted(item for item in releases if track_of(item) == track and item != current)
            require(choices, "승격할 다른 게시 버전이 없습니다. app add로 게시하세요.")
        selected = self.choose(choices, str)
        self.say("현재 권장판 · {} (revision {})".format(current or "없음", revision))
        self.say("변경할 권장판 · " + selected)
        self.confirm("이 버전을 권장판으로 지정할까요?")
        project, env, channel, _ = track.split("/")
        flags = ("--project-id", project, "--environment", env, "--channel", channel, "--platform", platform)
        self.say("게시 상태 확인 · " + selected)
        self.app("verify", selected)
        reason = "운영자 확인 · 이전 권장판 복구" if action == "rollback" else "운영자 확인 · 게시 버전 권장"
        result = self.server_json("promote", *flags, "--version", selected.split("/")[3],
                                  "--expected-revision", str(revision), "--reason", reason)
        self.say("권장판 확인")
        current_result = self.server_json("promotion", "inspect", *flags, "--site-preview")
        require(result["track"] == track and current_result["track"] == track and
                current_result["revision"] == result["revision"] and current_result["recommendedRelease"] == selected,
                "권장판이 바뀌었습니다. app status를 확인하세요.")
        self.app("verify", selected)
        self.say("권장판 · " + selected)
        if current:
            self.say("되돌리기 · ~/bin/uedt-server app rollback --select")
        else:
            self.say("첫 권장판입니다. 되돌릴 이전 버전이 없습니다.")

    def status(self):
        snapshot = self.app("status")
        tracks = {}
        for row in snapshot["releases"]:
            tracks.setdefault(track_of(row["releaseId"]), []).append(row)
        for track, rows in sorted(tracks.items()):
            history = [event for event in snapshot["history"] if event["track"] == track]
            latest = max(rows, key=lambda row: row.get("publishedAt") or "")["releaseId"]
            self.say("{} · 권장 {} · 최근 게시 {}".format(track, history[-1]["releaseId"] if history else "없음", latest))
        if not tracks:
            self.say("게시된 앱 트랙이 없습니다.")
        for _, state in read_states(self.records):
            if state["phase"] not in FINISHED_PHASES:
                self.say("app add 재개 · {} · {}".format(state["row"]["release"], state["phase"]))
        for job in snapshot["jobs"]:
            self.say("진행 중 · {} · {} · {}".format(job["id"], job["state"], visible(job["source"])))
        legacy = self.home / ".uedt-package/current.json"
        if legacy.is_file():
            self.say("기존 등록 세션 · ~/bin/uedt-server app status --session")


def main():
    action, base, home, log, track = sys.argv[1:]
    try:
        operator = Operator(Path(base), Path(home), Path(log))
        if action == "add":
            operator.add()
        elif action == "grants":
            operator.grants(track)
        elif action == "status":
            operator.status()
        else:
            operator.change(action)
        return 0
    except (DeliveryError, OSError, ValueError, KeyError, TypeError, AttributeError, KeyboardInterrupt) as error:
        message = "중단했습니다. 같은 명령으로 재개 항목을 확인하세요." if isinstance(error, KeyboardInterrupt) else visible(error)
        print(message, file=sys.stderr, flush=True)
        with open(log, "a", encoding="utf-8") as stream:
            print(message, file=stream)
        return 130 if isinstance(error, KeyboardInterrupt) else 1


if __name__ == "__main__":
    sys.exit(main())
