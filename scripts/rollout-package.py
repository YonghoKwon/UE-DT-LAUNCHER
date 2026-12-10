"""Check an operator-approved FTP delivery and its publication and promotion receipts."""

import fcntl
import hashlib
import json
import os
from pathlib import Path
import pwd
import re
import stat
import subprocess
import sys
import tempfile

stage, answer, run, shell, account, root, project, env, channel, version, platform, folder, inbox = sys.argv[1:]
fields = ("projectId", "environment", "channel", "version", "platform")
target = [project, env, channel, version, platform]
release = "/".join(target)
track = "/".join([project, env, channel, platform])
flags = ["--project-id", project, "--environment", env, "--channel", channel, "--platform", platform]
base = Path(root)
store = base / "store"
ftp = Path(inbox)
server = base / "publish/dt-current/server-linux-x64/UeDtLauncher.DistributionServer"
config = base / "config/server.json"
inputs = [shell, account, root, folder, target, inbox]
state_file = Path(run) / "state.json"

def require(condition, message):
    if not condition:
        sys.exit(message)

def unique_fields(pairs):
    result, keys = {}, set()
    for key, value in pairs:
        folded = key.casefold()
        require(folded not in keys, "JSON의 중복 필드를 확인하세요. " + key)
        keys.add(folded)
        result[key] = value
    return result

def document(path):
    return json.loads(path.read_text(encoding="utf-8-sig"), object_pairs_hook=unique_fields)

def protected(path, kind):
    info = path.lstat()
    require(kind(info.st_mode) and info.st_uid == os.getuid() and not info.st_mode & 0o022,
            "파일 종류·소유자·그룹/기타 쓰기 권한을 확인하세요. " + str(path))
    return info

def command(*args):
    sys.stdout.flush()
    result = subprocess.run([str(server), *args, "--config", str(config)], stdout=subprocess.PIPE)
    sys.stdout.buffer.write(result.stdout)
    sys.stdout.buffer.flush()
    if result.returncode:
        sys.exit(result.returncode if result.returncode > 0 else 128 - result.returncode)
    output = result.stdout.decode("utf-8")
    start = re.search(r"^{", output, re.M)
    require(start is not None, "서버 로그에서 JSON 결과를 확인하세요.")
    return json.loads(output[start.start():])

def package_metadata(directory, digest, verify_zip):
    protected(directory, stat.S_ISDIR)
    sidecar = directory / "release.json"
    protected(sidecar, stat.S_ISREG)
    with sidecar.open("rb") as stream:
        raw = stream.read(1024 * 1024 + 1)
    require(0 < len(raw) <= 1024 * 1024, "release.json 크기를 확인하세요.")
    meta = json.loads(raw.decode("utf-8-sig"), object_pairs_hook=unique_fields)
    require([meta[key] for key in fields] == target, "release.json의 대상이 값 블록과 다릅니다.")
    require(meta["packageSha256"].lower() == digest, "release.json의 SHA-256이 승인한 ZIP과 다릅니다.")
    name = meta["packageFile"]
    require(name == Path(name).name and re.fullmatch(r"[^/\\:]+\.zip", name, re.I), "ZIP 이름을 확인하세요.")
    archive = directory / name
    require(protected(archive, stat.S_ISREG).st_size == meta["packageSize"], "ZIP 크기가 다릅니다.")
    if verify_zip:
        actual = hashlib.sha256()
        with archive.open("rb") as stream:
            for chunk in iter(lambda: stream.read(1024 * 1024), b""):
                actual.update(chunk)
        require(actual.hexdigest() == digest, "ZIP 파일의 SHA-256이 다릅니다.")
    return hashlib.sha256(raw).hexdigest()

def inspect_job(receipt):
    job = command("inspect", receipt["jobId"])
    require(job["id"] == receipt["jobId"] and
            Path(job["source"]) == store / "incoming" / ("ftp-" + receipt["uploadId"]),
            "서버 작업이 이번 FTP 접수와 다릅니다.")
    return job

def check_publication(receipt, job):
    require(job["state"] == "published", "이번 FTP 작업의 게시 상태를 확인하세요.")
    published = document(store / "releases" / release / "publication.json")
    require(published["jobId"] == receipt["jobId"] and published["packageSha256"].lower() == receipt["sha256"],
            "게시 기록의 작업 ID 또는 ZIP 해시가 이번 접수와 다릅니다.")

def recommendation():
    result = command("promotion", "inspect", *flags)
    require(result["track"] == track and type(result["revision"]) is int and result["revision"] >= 0,
            "트랙과 revision을 확인하세요.")
    return [result["recommendedRelease"], result["revision"]]

def change_recommendation(selected, revision, reason):
    parts = selected.split("/")
    require(len(parts) == 5 and [parts[0], parts[1], parts[2], parts[4]] == [project, env, channel, platform],
            "권장판 대상이 이번 접수의 트랙과 다릅니다.")
    result = command("promote", *flags, "--version", parts[3], "--expected-revision", str(revision), "--reason", reason)
    require(result["track"] == track and result["recommendedRelease"] == selected,
            "서버 권장판 결과를 확인하세요.")
    return [selected, result["revision"]]

def save(state):
    fd, temporary = tempfile.mkstemp(prefix=".state.", dir=run)
    try:
        with os.fdopen(fd, "w", encoding="utf-8") as stream:
            json.dump(state, stream)
        os.replace(temporary, str(state_file))
    finally:
        if os.path.exists(temporary):
            os.unlink(temporary)

def run_stage():
    if stage == "values":
        require(not state_file.exists(), "값 블록 전체를 다시 붙여넣으세요.")
        require(all(re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9._-]{0,127}", value) for value in target + [folder])
                and platform in ("linux-x64", "windows-x64"), "대상 값과 FTP 폴더 이름을 확인하세요.")
        require(Path(document(config)["root"]) == ftp.parent == store and ftp.name == "ftp-inbox",
                "서버 설정의 저장소가 FTP 경로와 다릅니다.")
        state = {"inputs": inputs, "intakeStarted": False}
        save(state)
        print(release + " " + str(ftp / folder))
        return
    protected(state_file, stat.S_ISREG)
    state = document(state_file)
    require(state["inputs"] == inputs, "값 블록 이후 대상이 바뀌었습니다. 값을 확인하고 처음부터 실행하세요.")
    require(Path(document(config)["root"]) == store, "서버 설정의 저장소가 FTP 경로와 다릅니다.")
    if stage == "intake":
        require(not state["intakeStarted"], "이미 접수를 시도했습니다. 원래 로그와 작업 상태를 확인하세요.")
        match = re.fullmatch(r"접수 " + re.escape(folder) + r" ([0-9A-Fa-f]{64})", answer)
        require(match is not None, "이번 FTP 완료 폴더와 승인한 ZIP의 SHA-256을 새로 입력하세요.")
        digest = match[1].lower()
        directory = ftp / folder
        metadata_digest = package_metadata(directory, digest, verify_zip=True)
        require(len(list(directory.iterdir())) == 2, "완료 폴더에 ZIP과 release.json 두 파일만 두세요.")
        state["intakeStarted"] = True
        save(state)
        result = command("release", "intake-ftp", "--source", str(directory))
        require(result["state"] == "pending" and result["originalRemoved"] and not result["preservedAt"] and
                re.fullmatch("[0-9a-f]{24}", result["jobId"]) and re.fullmatch("[0-9a-f]{32}", result["uploadId"]),
                "접수 결과가 pending 상태인지와 원본 보존 위치를 확인하세요.")
        receipt = {"jobId": result["jobId"], "uploadId": result["uploadId"], "releaseId": release,
                   "sha256": digest, "metadataSha256": metadata_digest}
        job = inspect_job(receipt)
        require(job["state"] == "pending" and job["snapshot"], "접수한 작업의 스냅샷을 확인하세요.")
        require(package_metadata(Path(job["snapshot"]), digest, verify_zip=False) == metadata_digest,
                "접수 스냅샷의 release.json이 승인한 반입물과 다릅니다.")
        state["receipt"] = receipt
        print(json.dumps(receipt))
    else:
        receipt = state.get("receipt")
        require(receipt and receipt["releaseId"] == release, "이번 접수 기록이 없습니다. 접수 로그를 확인하세요.")
        print(json.dumps(receipt))
        if stage == "approve":
            require(answer == receipt["jobId"], "입력한 작업 ID가 이번 접수와 다릅니다.")
            job = inspect_job(receipt)
            if job["state"] != "published":
                require(job["state"] in ("pending", "publishing") and job["snapshot"], "승인할 스냅샷을 확인하세요.")
                require(package_metadata(Path(job["snapshot"]), receipt["sha256"], verify_zip=True) == receipt["metadataSha256"],
                        "작업 스냅샷의 release.json이 이번 접수와 다릅니다.")
                result = command("approve", receipt["jobId"])
                require(result["releaseId"] == release and result["jobId"] == receipt["jobId"] and
                        result["metadata"]["packageSha256"].lower() == receipt["sha256"], "게시 결과가 접수 기록과 다릅니다.")
                job = inspect_job(receipt)
            check_publication(receipt, job)
        else:
            check_publication(receipt, inspect_job(receipt))
            if stage == "preview":
                require("promotion" not in state, "이번 권장판 지정이 이미 끝났습니다. 확인 또는 복구로 진행하세요.")
                state["preview"] = recommendation()
                require(state["preview"][0] != release, "현재 권장판이 이미 이 버전입니다. 기존 승격 기록을 확인하세요.")
            elif stage == "promote":
                prior = state.get("preview")
                require(prior and "promotion" not in state and answer == "승격 " + release,
                        "현재 권장판을 조회하고 이번 릴리스 ID를 확인하세요.")
                require(recommendation() == prior, "조회 뒤 권장판 또는 revision이 바뀌었습니다. 다시 조회하세요.")
                state["promotion"] = change_recommendation(release, prior[1], "정확한 버전 설치·실행 검증 완료")
            elif stage in ("rollback-preview", "rollback"):
                previous = state.get("preview", [None])[0]
                require(previous and "promotion" in state and "restored" not in state,
                        "이전 권장판 또는 이번 승격 기록이 없습니다. 운영 책임자에게 인계하세요.")
                require(recommendation() == state["promotion"], "권장판 또는 revision이 바뀌었습니다. 운영 책임자에게 인계하세요.")
                print("복구 대상: " + previous)
                if stage == "rollback":
                    require(state.get("rollbackPreview") == state["promotion"] and answer == "복구 " + previous,
                            "복구 조회를 실행하고 이전 릴리스 ID를 확인하세요.")
                    state["restored"] = change_recommendation(previous, state["promotion"][1], "승격 후 문제 확인 · 이전 권장판 복구")
                else:
                    state["rollbackPreview"] = state["promotion"]
            elif stage == "verify":
                expected = state.get("restored") or state.get("promotion")
                require(expected and recommendation() == expected, "현재 권장판 또는 revision이 이번 기록과 다릅니다.")
                projects = command("overview", "--section", "projects", "--format", "json")["projects"]["data"] or []
                require(any(row["track"] == track and row["recommendedRelease"] == expected[0]
                            for item in projects for row in item["tracks"]), "overview에서 권장판을 확인할 수 없습니다.")
            else:
                sys.exit("단계 이름을 확인하세요.")
    save(state)

try:
    user = pwd.getpwuid(os.getuid())
    require(os.getuid() != 0 and user.pw_name == account, "지정한 비root 운영 계정의 Bash에서 실행하세요.")
    require(run and Path(run).parent == Path(user.pw_dir) and Path(run).name.startswith(".uedt-package.") and
            base.is_absolute(), "값 블록부터 실행하세요.")
    fd = os.open(run, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
    try:
        info = os.fstat(fd)
        require(info.st_uid == os.getuid() and stat.S_IMODE(info.st_mode) == 0o700, "작업 기록 권한을 확인하세요.")
        fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
        run_stage()
    finally:
        os.close(fd)
except (OSError, ValueError, KeyError, TypeError, AttributeError) as error:
    sys.exit(str(error))
