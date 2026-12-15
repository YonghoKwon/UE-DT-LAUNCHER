#!/usr/bin/env python3
"""Exercise app commands with a real server in an isolated, empty /dt Docker fixture."""

import errno
import hashlib
import json
import os
from pathlib import Path
import pty
import runpy
import select
import shutil
import subprocess
import sys
import time
from zipfile import ZipFile


BASE = Path("/dt")
APP = "demo-city"
INBOX = BASE / "store/ftp-inbox"
CONFIG = BASE / "config/server.json"
SERVER = BASE / "publish/dt-current/server-linux-x64/UeDtLauncher.DistributionServer"
WRAPPER = Path.home() / "bin/uedt-server"
REPO = Path(__file__).resolve().parents[3]


def package(version, name=None, platform="linux-x64", destination=None):
    folder = destination or (INBOX / name if name else INBOX)
    folder.mkdir(exist_ok=True)
    stem = "{}-{}-{}".format(APP, version, platform)
    archive = folder / ("package.zip" if name else stem + ".zip")
    sidecar = folder / ("release.json" if name else stem + ".release.json")
    entry = "Demo.sh" if platform == "linux-x64" else "Demo.exe"
    with ZipFile(archive, "w") as zip_file:
        zip_file.writestr(entry, "app delivery {}".format(version))
    sidecar.write_text(json.dumps({
        "schemaVersion": 1, "packageFile": archive.name, "packageSize": archive.stat().st_size,
        "packageSha256": hashlib.sha256(archive.read_bytes()).hexdigest(), "projectId": APP,
        "displayName": "Demo City", "version": version, "environment": "prod", "channel": "stable",
        "platform": platform, "payloadRoot": ".", "entryPoint": entry
    }), encoding="utf-8")
    return archive, sidecar


def run(*args):
    result = subprocess.run([str(SERVER), *args, "--config", str(CONFIG)], stdout=subprocess.PIPE,
                            stderr=subprocess.STDOUT)
    assert result.returncode == 0, (args, result.stdout.decode(errors="replace"))
    return result.stdout


def terminal(args, answers=(), ok=True):
    pid, master = pty.fork()
    if pid == 0:
        os.execv(str(args[0]), list(map(str, args)))
    output = bytearray()
    offset, sent = 0, 0
    deadline = time.monotonic() + 30
    try:
        while time.monotonic() < deadline:
            ready, _, _ = select.select([master], [], [], 0.25)
            if not ready:
                continue
            try:
                chunk = os.read(master, 8192)
                if not chunk:
                    break
            except OSError as error:
                if error.errno == errno.EIO:
                    break
                raise
            output.extend(chunk)
            if sent < len(answers):
                marker, answer = answers[sent]
                index = output.find(marker.encode(), offset)
                if index >= 0:
                    offset = index + len(marker.encode())
                    if callable(answer):
                        answer = answer()
                    os.write(master, answer.encode() + b"\n")
                    sent += 1
        else:
            os.kill(pid, 9)
            raise AssertionError("TTY timed out: " + output.decode(errors="replace"))
    finally:
        os.close(master)
        _, status = os.waitpid(pid, 0)
    text = output.decode("utf-8", errors="replace")
    assert (status == 0) == ok and sent == len(answers), (status, sent, text)
    return text


def app(*args, answers=(), ok=True):
    return terminal([WRAPPER, "app", *args], answers, ok)


def setup():
    assert os.getuid() != 0 and not (BASE / "store/authority").exists()
    os.umask(0o002)
    INBOX.parent.mkdir(mode=0o700)
    CONFIG.parent.mkdir(exist_ok=True)
    signing = CONFIG.with_name("signing.pem")
    policy = CONFIG.with_name("policy.json")
    subprocess.check_call(["openssl", "ecparam", "-name", "prime256v1", "-genkey", "-noout", "-out", str(signing)])
    CONFIG.write_text(json.dumps({"root": str(INBOX.parent), "signingKeyPath": str(signing), "policyPath": str(policy),
                                  "authenticationMode": "request-signature-v1",
                                  "listenUrl": "http://127.0.0.1:18684", "publicUrl": "http://127.0.0.1:18684"}))
    policy.write_text(json.dumps({"clients": [
        {"id": pc, "addresses": ["127.0.0.1/32"], "grants": [
            {"projectId": "other", "environment": "prod", "channel": "stable"}]}
        for pc in ("pc-a", "pc-b")
    ]}))
    run("list")
    INBOX.mkdir(mode=0o755)
    INBOX.chmod(0o1777)
    WRAPPER.parent.mkdir(exist_ok=True)
    WRAPPER.write_bytes((REPO / "packaging/linux/dt-setup/tools/uedt-server").read_bytes().replace(b"\r\n", b"\n"))
    WRAPPER.chmod(0o755)
    bundle = Path.home() / "uedt-bundle/release-1.2.4/ue-dt-server-rhel84"
    bundle.mkdir(parents=True)
    for name in ("rollout-package.py", "rollout-app.py"):
        shutil.copyfile(str(REPO / "scripts" / name), str(bundle / name))
    (bundle / "SHA256SUMS").write_text("".join(
        "{}  {}\n".format(hashlib.sha256(path.read_bytes()).hexdigest(), path.name) for path in sorted(bundle.iterdir())))
    return policy


PICK = ("번호 [Enter", "1")
YES = ("[y/N]", "y")
LINUX = ("플랫폼 [l/w]", "l")


def main():
    policy = setup()
    clients = register_clients(Path(sys.argv[1]) if len(sys.argv) == 2 else None)
    first = package("1.0.0")
    head = BASE / "store/authority/HEAD"
    original = head.read_bytes()
    redirected = subprocess.run([str(WRAPPER), "app", "add"], input=b"1\ny\n", stdout=subprocess.PIPE, stderr=subprocess.PIPE)
    assert redirected.returncode != 0 and head.read_bytes() == original and all(path.exists() for path in first)
    out = app("add", answers=(PICK, YES, ("Enter 건너뜀", "1"), YES))
    assert "새 프로젝트" in out and "100%" in out and "PC 트랙 권한 추가 완료" in out, out
    assert not any(path.exists() for path in first)
    policies = json.loads(policy.read_text())["clients"]
    assert [any(grant["projectId"] == APP for grant in pc["grants"]) for pc in policies] == [True, False]
    if len(sys.argv) == 2:
        launcher_visibility(Path(sys.argv[1]), clients)
    assert "권장 없음" in app("status")
    assert "첫 권장판" in app("promote", answers=(LINUX, PICK, YES))
    assert "이전 권장판이 없습니다" in app("rollback", answers=(LINUX,), ok=False)
    second = package("2.0.0", "ready-two")
    folder = second[0].parent
    assert folder.stat().st_mode & 0o777 == 0o775
    assert all(path.stat().st_mode & 0o777 == 0o664 for path in second)
    assert "게시 확인" in app("add", answers=(PICK, YES))
    assert not any(path.exists() for path in second) and folder.stat().st_mode & 0o777 == 0o755
    assert "되돌리기" in app("promote", answers=(LINUX, PICK, YES))
    assert APP + "/prod/stable/2.0.0" in app("status")
    assert APP + "/prod/stable/1.0.0" in app("rollback", answers=(LINUX, PICK, YES))
    windows = package("1.0.0", platform="windows-x64")
    app("add", answers=(PICK, YES))
    assert not any(path.exists() for path in windows)
    app("promote", answers=(("플랫폼 [l/w]", "w"), PICK, YES))
    assert APP + "/prod/stable/1.0.0/windows-x64" in app("status")
    assert "이전 권장판이 없습니다" in app("rollback", answers=(("플랫폼 [l/w]", "w"),), ok=False)
    duplicate = package("1.0.0")
    original = head.read_bytes()
    assert "이미 게시된" in app("add", answers=(PICK,), ok=False)
    assert head.read_bytes() == original and all(path.exists() for path in duplicate)
    for path in duplicate:
        path.unlink()
    orphan = INBOX / "orphan.zip"
    orphan.write_bytes(b"123")
    (INBOX / "linked.zip").symlink_to(orphan)
    extra = package("3.0.0", "bad-extra")
    (extra[0].parent / "keep.txt").write_text("keep")
    out = app("add", ok=False)
    assert all(message in out for message in ("링크입니다", "릴리스 정보 짝 없음", "남는 파일"))
    assert head.read_bytes() == original
    broken, wrong = package("3.0.0")
    raw = wrong.read_text()
    wrong.write_text(raw.replace(broken.name, "different.zip"))
    assert "파일 이름이 릴리스 정보와 다릅니다" in app("add", ok=False)
    wrong.write_text(raw)
    temp = broken.with_name(broken.name + ".uploading")
    temp.touch()
    assert "임시 파일이 있습니다" in app("add", ok=False)
    temp.unlink()
    assert head.read_bytes() == original

    def replace_after_preview():
        broken.write_bytes(b"changed")
        return "y"

    assert "크기가 다릅니다" in app("add", answers=(PICK, ("[y/N]", replace_after_preview)), ok=False)
    assert head.read_bytes() == original and broken.read_bytes() == b"changed"
    broken.unlink()
    wrong.unlink()
    pending = package("4.0.0", "pending-legacy")
    intake = run("release", "intake-ftp", "--source", str(pending[0].parent))
    result = json.loads(intake[intake.index(b"{"):])
    assert result["state"] == "pending"
    pending = package("4.0.0", "pending-legacy")
    original = head.read_bytes()
    assert "같은 원본이 이미 접수 중" in app("add", answers=(PICK,), ok=False)
    assert head.read_bytes() == original and all(path.exists() for path in pending)
    for path in pending:
        path.unlink()
    pending[0].parent.rmdir()
    foreign = BASE / "foreign-upload"
    if foreign.exists():
        foreign = foreign.rename(INBOX / "foreign-upload")
        uid = foreign.stat().st_uid
        assert uid != os.getuid() and foreign.stat().st_mode & 0o1000
        out = app("add", answers=(PICK, YES))
        assert "원본 보존" in out and (foreign / "release.json").exists() and foreign.stat().st_uid == uid
        assert "9.0.0" in app("status")
        # Keep this unrelated, foreign folder in the fixture; subsequent tests select the first by release.
    print("PASS direct and nested FTP, 0775/0664, TTY, grants, promotion, status, rollback, duplicate and invalid pairs")
    resumes()
    plan = Path.home() / "archive-8.json"
    run("release", "delete", "--project-id", APP, "--environment", "prod", "--channel", "stable",
        "--platform", "linux-x64", "--version", "8.0.0", "--plan", str(plan))
    run("release", "delete", "--apply", "--plan", str(plan), "--confirm")
    archived = package("8.0.0")
    original = head.read_bytes()
    assert "아카이브된 릴리스 ID" in app("add", answers=(PICK,), ok=False)
    assert head.read_bytes() == original and all(path.exists() for path in archived)
    print("PASS archived release ID refused before writes")


def register_clients(launcher):
    clients = {}
    for name in ("pc-a", "pc-b"):
        if launcher is None:
            run("token-issue", name)
            continue
        home = Path.home() / ("catalog-" + name)
        home.mkdir(mode=0o700)
        env = dict(os.environ, UE_DT_AGENT_DATA_ROOT=str(home / "agent-data"))
        registration = home / "device.json"
        subprocess.run([str(launcher), "credential", "keygen", "--name", name, "--key-id", name + "-key",
                        "--storage", "portable", "--public-out", str(registration)],
                       env=env, check=True, stdout=subprocess.DEVNULL)
        run("client-key", "add", "--client", name, "--public-key", str(registration))
        clients[name] = home, env
    return clients


def launcher_visibility(launcher, clients):
    public = CONFIG.with_name("public.pem")
    subprocess.check_call(["openssl", "pkey", "-in", str(CONFIG.with_name("signing.pem")), "-pubout", "-out", str(public)])
    server = subprocess.Popen([str(SERVER), "serve", "--config", str(CONFIG)],
                              stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    try:
        import socket
        for attempt in range(50):
            try:
                with socket.create_connection(("127.0.0.1", 18684), timeout=1):
                    break
            except OSError:
                assert attempt < 49 and server.poll() is None
                time.sleep(0.1)
        for client_id, (client, env) in clients.items():
            config = client / "launcher.json"
            config.write_text(json.dumps({
                "schemaVersion": 3, "deploymentMode": "portable", "distributionServerUrl": "http://127.0.0.1:18684",
                "projectId": APP, "clientProfile": "general", "environment": "prod", "channel": "stable",
                "versionPolicy": "latest", "targetPlatform": "linux-x64", "installDir": str(client / "apps"),
                "stateRootDir": str(client / "state"), "logDir": str(client / "logs"), "requireSignedManifests": True,
                "security": {"authenticationMode": "request-signature-v1", "requireHttps": False, "credentialName": client_id,
                             "allowedDownloadHosts": ["127.0.0.1"],
                             "trustedSigningKeys": [{"keyId": "release-1", "publicKeyPath": str(public)}]}
            }))
            listed = subprocess.check_output([str(launcher), "list", "--config", str(config), "--format", "json"], env=env)
            assert (APP.encode() in listed) == (client_id == "pc-a"), listed
    finally:
        server.terminate()
        server.wait(timeout=10)
    print("PASS launcher list exposes the new track only to pc-a")


def resumes():
    for index, boundary in enumerate(("copy", "intake", "approve", "cleanup"), 5):
        version = "{}.0.0".format(index)
        pair = package(version)
        text = terminal([sys.executable, __file__, "--interrupt", boundary], (PICK, YES), ok=False)
        assert "STOP " + boundary in text, text
        assert "app add 재개" in app("status")
        choices = ("2" if (INBOX / "foreign-upload").exists() else "1")
        out = app("add", answers=(("번호 [Enter", choices), YES))
        assert "app add 완료" in out and not any(path.exists() for path in pair), out
        rows = json.loads(run("operator-app", "status"))["releases"]
        assert sum(row["releaseId"].split("/")[3] == version for row in rows) == 1
    print("PASS resume after interrupted copy, accepted intake, committed publication, and partial cleanup")


def interrupt(boundary):
    module = runpy.run_path(str(REPO / "scripts/rollout-app.py"))
    operator = module["Operator"]

    def stop():
        print("STOP " + boundary, flush=True)
        os.kill(os.getpid(), 9)

    if boundary == "copy":
        original = module["transfer"]

        def transfer(fd, destination=None, notice=None):
            if notice is not None:
                destination.write(os.pread(fd, 8, 0))
                destination.flush()
                stop()
            return original(fd, destination, notice)

        operator.stage.__globals__["transfer"] = transfer
    elif boundary in ("intake", "approve"):
        original = operator.app

        def server_call(self, *args, **kwargs):
            result = original(self, *args, **kwargs)
            if args[0] == boundary:
                stop()
            return result

        operator.app = server_call
    else:
        original = operator.clean_file

        def clean_file(*args):
            original(*args)
            stop()

        operator.clean_file = staticmethod(clean_file)
    log = Path.home() / "interrupted-app.log"
    operator(BASE, Path.home(), log).add()


def prepare_foreign():
    assert os.getuid() == 0
    folder = BASE / "foreign-upload"
    archive, sidecar = package("9.0.0", "foreign", destination=folder)
    for path in (archive, sidecar, folder):
        os.chown(path, 65534, 65534)
        path.chmod(0o1777 if path == folder else 0o644)


if __name__ == "__main__":
    if sys.argv[1:2] == ["--prepare-foreign"]:
        prepare_foreign()
    elif sys.argv[1:2] == ["--interrupt"]:
        interrupt(sys.argv[2])
    else:
        main()
