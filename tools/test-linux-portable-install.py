#!/usr/bin/env python3
"""Exercise the installer with a published Linux launcher under a normal account."""

from ci_text import configure_console
configure_console()

import argparse
import base64
from contextlib import contextmanager
import errno
import fcntl
import gzip
import hashlib
import io
import json
from pathlib import Path
import os
import pty
import re
import runpy
import select
import shutil
import shlex
import signal
import socket
import stat
import subprocess
import sys
import tarfile
import tempfile
import time
from unittest.mock import patch

from operator_error_assertions import HEADER, assert_secret_absent, operator_error


REPO = Path(__file__).resolve().parents[1]
NAME = "UeDtLauncher"
INSTALLER = str(REPO / "scripts/install-linux-portable.py")
RUNNER = REPO / "scripts/run-linux-portable.sh"


@contextmanager
def write_tar(path):
    with gzip.GzipFile(filename=str(path), mode="wb") as compressed:
        with tarfile.TarFile(fileobj=compressed, mode="w", format=tarfile.USTAR_FORMAT) as bundle:
            yield bundle


def sha256(path):
    digest = hashlib.sha256()
    with path.open("rb") as data:
        for block in iter(lambda: data.read(1024 * 1024), b""):
            digest.update(block)
    return digest.hexdigest()


def run(command, directory, expected=0, cwd=None, *, stdout_only=False):
    home = directory / "home"
    home.mkdir(mode=0o700, exist_ok=True)
    (home / "data").mkdir(mode=0o700, exist_ok=True)
    env = dict(os.environ, HOME=str(home), DOTNET_BUNDLE_EXTRACT_BASE_DIR=str(home / "bundle"),
               XDG_DATA_HOME=str(home / "data"), PYTHONIOENCODING="ascii:strict")
    proc = subprocess.run(command, cwd=str(cwd or directory), env=env, stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=180)
    stdout = proc.stdout.decode("utf-8")
    stderr = proc.stderr.decode("utf-8")
    assert proc.returncode == expected, (proc.returncode, stdout, stderr)
    return stdout if stdout_only else stdout + stderr


def next_command(output, prefix):
    return shlex.split(next(line[len(prefix):] for line in output.splitlines() if line.startswith(prefix)))


def terminal_failure(command, root, expected=1):
    home = root / "home"
    home.mkdir(mode=0o700, exist_ok=True)
    # Keep .NET's terminfo keypad escape sequences out of the merged JSON transcript.
    env = dict(os.environ, HOME=str(home), DOTNET_BUNDLE_EXTRACT_BASE_DIR=str(home / "bundle"),
               XDG_DATA_HOME=str(home / "data"), PYTHONIOENCODING="ascii:strict", TERM="dumb")
    master, slave = pty.openpty()
    deadline = time.monotonic() + 60
    try:
        with os.fdopen(slave, "rb") as tty, subprocess.Popen(
            ["sh", str(RUNNER), *command], cwd=root, env=env, stdin=tty, stdout=tty, stderr=tty
        ) as child:
            tty.close()
            chunks = []
            try:
                while True:
                    assert select.select([master], [], [], max(0, deadline - time.monotonic()))[0], "PTY timed out"
                    try:
                        chunk = os.read(master, 8192)
                    except OSError as error:
                        if error.errno != errno.EIO:
                            raise
                        break  # Linux PTY EOF after its last slave closes.
                    if not chunk:
                        break
                    chunks.append(chunk)
                assert child.wait(timeout=max(0, deadline - time.monotonic())) == expected
            finally:
                if child.poll() is None:
                    child.kill()
    finally:
        os.close(master)
    visible = b"".join(chunks)
    return visible, operator_error(visible, "run", expected)


def verify_doctor_failure(launcher, root):
    secret = b"r97-DOCTOR-secret-fixture-only"
    config = root / "invalid-doctor.json"
    config.write_bytes(b'{"schemaVersion":{"token":"' + secret + b'"}}')
    for options, field in (([], "healthy"), (["--summary"], "configReadable")):
        visible, share = terminal_failure([str(launcher), "doctor", "--config", str(config), "--format", "json", *options], root)
        report, _, failure = visible.decode("utf-8").partition(HEADER)
        assert json.loads(report)[field] is False, report
        reason = "configuration-invalid: 런처 설정을 읽거나 검증할 수 없습니다."
        assert "원인: " + reason in failure, failure
        assert reason in share.read_text(encoding="utf-8")
        assert_secret_absent(secret, share, visible)
    visible, share = terminal_failure([str(launcher), "doctor", "--verify-install"], root, expected=2)
    reason = "--config에 런처 설정을 지정하세요."
    assert ("원인: " + reason).encode() in visible, visible
    assert reason in share.read_text(encoding="utf-8")


@contextmanager
def enrollment_server(server, root, signing, authority=None):
    if server is None:
        yield "http://127.0.0.1:1", None
        return
    with socket.socket() as reservation:
        reservation.bind(("127.0.0.1", 0))
        port = reservation.getsockname()[1]
    origin = "http://127.0.0.1:{}".format(port)
    store, policy, settings = (root / name for name in ("store", "policy.json", "server.json"))
    if authority is None:
        store.mkdir()
    else:
        store = authority
    policy.write_text('{"clients":[]}', encoding="utf-8")
    settings.write_text(json.dumps({"root": str(store), "listenUrl": origin, "publicUrl": origin,
        "signingKeyPath": str(signing), "signingKeyId": "installer-proof", "policyPath": str(policy),
        "authenticationMode": "request-signature-v1"}), encoding="utf-8")
    with (root / "enrollment-server.log").open("wb") as log:
        owner = subprocess.Popen([str(server), "serve", "--config", str(settings)], stdout=log, stderr=log)
        try:
            deadline = time.monotonic() + 20
            while owner.poll() is None and time.monotonic() < deadline:
                try:
                    with socket.create_connection(("127.0.0.1", port), timeout=1):
                        break
                except OSError:
                    time.sleep(.2)
            else:
                raise AssertionError("The isolated enrollment server did not start.")
            yield origin, settings
        finally:
            if owner.poll() is None:
                owner.terminate()
                try:
                    owner.wait(timeout=10)
                except subprocess.TimeoutExpired:
                    owner.kill()
                    owner.wait()


def verify_enrollment(installed, config, invoke, root, server):
    signing, public = root / "proof-signing.pem", root / "proof-public.pem"
    run([str(installed), "generate-signing-key", "--private-key", str(signing), "--public-key", str(public)], root)
    profile = root / "trusted profile.json"
    pem = public.read_text(encoding="utf-8")
    spki = base64.b64decode("".join(pem.strip().splitlines()[1:-1]))
    with enrollment_server(server, root, signing) as (origin, settings):
        profile.write_text(json.dumps({"schemaVersion": 1, "serverUrl": origin, "projectId": "demo",
            "environment": "prod", "channel": "stable", "role": "general", "signingKeyId": "installer-proof",
            "publicKeyPem": pem, "publicKeySha256": hashlib.sha256(spki).hexdigest()}), encoding="utf-8")
        profile_hash = sha256(profile)
        assert "충돌" in invoke(settings=profile, expected=1, enrollment_profile=profile)
        output = invoke(enrollment_profile=profile)
        prepare = next_command(output, "등록 전 PC: ")
        finish = next_command(output, "등록 승인 뒤: ")
        for command in (prepare, finish):
            assert command[:4] == ["python3", INSTALLER, "--run", str(installed)]
            assert command[command.index("--profile") + 1] == str(profile)
        assert not config.exists() and sha256(profile) == profile_hash

        legacy = root / "old-enrollment"
        run([str(installed), "enroll", "prepare", "--storage", "portable", "--name", "lab-pc01",
             "--key-id", "lab-pc01", "--client", "lab-pc01", "--output", str(legacy)], root)
        old_request = legacy / "lab-pc01.enroll.json"
        old_hash = sha256(old_request)
        key, = (root / "home").rglob("lab-pc01.keycred")
        original_key = sha256(key)
        same_directory = prepare[:-1] + [str(legacy)]
        assert "새 폴더를 --output" in run(same_directory, root, expected=2)
        assert sha256(old_request) == old_hash and sha256(key) == original_key
        run(prepare, root)
        session = Path(finish[finish.index("--session") + 1])
        request, = session.parent.glob("*.enroll.json")
        bundle = json.loads(request.read_text(encoding="utf-8"))
        old_bundle = json.loads(old_request.read_text(encoding="utf-8"))
        assert bundle["keyId"] == "lab-pc01" and bundle["publicKeyPem"] == old_bundle["publicKeyPem"]
        assert json.loads(session.read_text(encoding="utf-8"))["bundle"] == bundle
        original_session = sha256(session)
        run(prepare, root)
        assert sha256(key) == original_key and sha256(old_request) == old_hash and sha256(session) == original_session
        assert not config.exists()
        if settings is not None:
            visible, share = terminal_failure([str(installed), *finish[4:]], root)
            assert "등록을 확인하지 못했습니다.".encode() in visible, visible
            assert "등록을 확인하지 못했습니다." in share.read_text(encoding="utf-8")
            private_pem = json.loads(key.read_bytes())["privateKeyPem"]
            report = config.with_name(config.name + ".doctor.json")
            for line in private_pem.strip().splitlines()[1:-1]:
                assert_secret_absent(line.encode("ascii"), share, visible, report.read_bytes())
            assert not config.exists()
            args = [str(server), "client-enroll", "--request", str(request), "--address", "127.0.0.1",
                    "--grant", "demo:prod:stable", "--config", str(settings)]
            preview = json.loads(run(args + ["--dry-run"], root))
            run(args + ["--confirm", preview["fingerprint"]], root)
            assert "런처 구성을 저장했습니다" in run(finish, root)
            assert json.loads(config.read_text(encoding="utf-8"))["security"]["credentialName"] == "lab-pc01"
            report = json.loads(config.with_name(config.name + ".doctor.json").read_text(encoding="utf-8"))
            assert report["confirmed"] and report["configurationSha256"] == sha256(config)
            assert sha256(key) == original_key and sha256(profile) == profile_hash
            verify_guided_enrollment(installed, profile, root, server, settings)


def verify_guided_enrollment(launcher, profile, root, server, settings):
    home = root / "home"
    assets, upload = root / "guided-assets", home / "uedt-upload"
    assets.mkdir()
    upload.mkdir(mode=0o700)
    shutil.copyfile(profile, upload / "company-enrollment.json")
    archive = assets / "launcher-linux-x64.tar.gz"
    with write_tar(archive) as bundle:
        bundle.add(str(launcher), arcname=NAME)
    (assets / (archive.name + ".sha256")).write_text(
        "{}  {}\n".format(sha256(archive), archive.name), encoding="ascii")
    for name in ("rollout-linux-install.py", "install-linux-portable.py", "operator_error.py"):
        shutil.copyfile(REPO / "scripts" / name, assets / name)
    fake = assets / "failing-launcher"
    fake.write_text("#!/bin/sh\nprintf '%s\\n' 'Authorization: Basic guided-log-fixture' '입력 파일 없음' >&2\nexit 47\n",
                    encoding="utf-8")
    fake.chmod(0o700)
    invoke = "import runpy, sys; sys.exit(runpy.run_path(sys.argv[1])['invoke'](sys.argv[2], sys.argv[3], []))"
    for stage in ("enroll-prepare", "enroll-finish", "enroll-doctor"):
        failure = run([sys.executable, "-I", "-B", "-c", invoke, str(assets / "rollout-linux-install.py"),
                       stage, str(fake)], root, expected=47)
        displayed, _, redacted = failure.partition(HEADER)
        assert "Authorization: Basic guided-log-fixture" in displayed and "입력 파일 없음" in redacted
        share = operator_error(HEADER + redacted, stage, 47)
        raw = share.with_name(share.name.removesuffix(".share.log"))
        assert b"guided-log-fixture" in raw.read_bytes()
        assert b"guided-log-fixture" not in share.read_bytes() + redacted.encode("utf-8")
    install = root / "specified guided install"
    config = install / "launcher.config.json"
    request_dir = home / "guided requests"
    command = [sys.executable, "-I", "-B", str(assets / "rollout-linux-install.py"), str(assets),
               str(upload), str(install), str(config), str(request_dir), "guided-pc"]

    short_environment = root / "short-command"
    short_environment.mkdir(mode=0o700)
    short_root = short_environment / "new installations"
    short_name = "guided-short"
    short_install = short_root / short_name
    wrapper = short_environment / "uedt-linux"
    wrapper.write_bytes(b"existing user command\n")
    install_cli_gate = short_environment / "refuse-install-cli"
    install_cli_fixture = """
import runpy, subprocess, sys
from pathlib import Path
gate, install, wrapper, driver, *args = sys.argv[1:]
run = subprocess.run
def install_cli(command, *rest, **options):
    if command[1:2] != ["install-cli"]:
        return run(command, *rest, **options)
    if command[2:] == ["--help"]:
        return subprocess.CompletedProcess(command, 0, b"install-cli", b"")
    assert command == [install + "/UeDtLauncher", "install-cli", "--launcher", install + "/UeDtLauncher",
                       "--config", install + "/launcher.config.json"], command
    code = 4 if Path(gate).exists() else 0
    if not code:
        Path(wrapper).write_bytes(b"fixture registered command\\n")
    return subprocess.CompletedProcess(command, code, b"", b"existing wrapper preserved" if code else b"")
subprocess.run = install_cli
sys.argv = [driver, *args]
runpy.run_path(driver, run_name="__main__")
"""
    short_command = [sys.executable, "-I", "-B", "-c", install_cli_fixture, str(install_cli_gate),
                     str(short_install), str(wrapper), str(assets / "rollout-linux-install.py"),
                     "--new", str(upload), str(short_root), short_name]
    failure = run(short_command[:-1] + ["../other-pc"], short_environment, expected=1)
    assert "운영자가 배정한 영문·숫자" in failure and not short_root.exists()
    short_request = upload.parent / "uedt-enroll" / short_name
    install_cli_gate.touch()
    refused = run(short_command, short_environment, expected=4)
    assert "같은 uedt-linux-install" in refused and "enroll-finish" not in refused
    assert wrapper.read_bytes() == b"existing user command\n" and not short_request.exists()
    install_cli_gate.unlink()
    result = run(short_command, short_environment, stdout_only=True)
    request_file, = short_request.glob("*.enroll.json")
    assert str(request_file) in result and "Linux 패키징 배포 서버의 ~/uedt-enroll" in result
    assert str(short_request / "enrollment-session.json") in result
    assert result.splitlines()[-1] == "설치 완료 · 승인 후 '~/bin/uedt-linux enroll-finish'를 실행하세요."
    stored = json.loads((short_install / ".linux-enrollment.json").read_bytes())
    assert stored["config"] == str(short_install / "launcher.config.json")
    snapshot = {path: sha256(path) for path in (request_file, short_request / "enrollment-session.json")}
    install_cli_gate.touch()
    wrapper.write_bytes(b"user changed wrapper\n")
    refused = run(short_command, short_environment, expected=4)
    assert "enroll-finish" not in refused and wrapper.read_bytes() == b"user changed wrapper\n"
    assert {path: sha256(path) for path in snapshot} == snapshot
    install_cli_gate.unlink()
    assert str(request_file) in run(short_command, short_environment)
    assert {path: sha256(path) for path in snapshot} == snapshot

    # Each invocation is a new process. Use a different login working directory on resume.
    assert "등록 요청을 운영자에게 전달" in run(command, root)
    session = request_dir / "enrollment-session.json"
    request, = request_dir.glob("*.enroll.json")
    pending, = (home / "data").rglob("enroll-*.keycred")
    source = install / "company-enrollment.json"
    originals = {path: sha256(path) for path in (session, request, pending, source, install / NAME)}
    assert not config.exists()
    assert "처음 사용한 값" in run(command[:-1] + ["different-pc"], root, expected=1)
    for cwd in (root, home):
        assert "승인 대기 또는 등록 권한 확인" in run(command, root, cwd=cwd)
        assert not config.exists() and {path: sha256(path) for path in originals} == originals
    args = [str(server), "client-enroll", "--request", str(request), "--address", "127.0.0.1",
            "--grant", "demo:prod:stable", "--config", str(settings)]
    preview = json.loads(run(args + ["--dry-run"], root))
    run(args + ["--confirm", preview["fingerprint"]], root)
    assert "등록 완료 · 온라인 점검 통과" in run(command, root)
    key, = (home / "data").rglob("guided-pc.keycred")
    snapshot = {path: sha256(path) for path in (config, request, key, source, install / NAME)}
    assert "등록 완료 · 온라인 점검 통과" in run(command, root)
    assert {path: sha256(path) for path in snapshot} == snapshot
    assert not pending.exists()

    for state in (install / ".linux-enrollment.json", config.with_name(config.name + ".doctor.json")):
        valid = state.read_bytes()
        try:
            for damaged in (b"null", b"[]", b'"text"', b"42", b"true"):
                state.write_bytes(damaged)
                failure = run(command, root, expected=1)
                assert "Traceback" not in failure and "설치 폴더를 지우고 다시 설치하세요" in failure
                operator_error(failure, "linux-setup", 1)
                assert state.read_bytes() == damaged
                assert {path: sha256(path) for path in snapshot} == snapshot
        finally:
            state.write_bytes(valid)
    assert "등록 완료 · 온라인 점검 통과" in run(command, root)
    verify_guided_h3_m1_m2(assets, upload, home, root, server, settings, install, config, request_dir, snapshot)


def verify_guided_h3_m1_m2(assets, upload, home, root, server, settings,
                           approved_install, approved_config, approved_request_dir, approved_snapshot):
    driver = [sys.executable, "-I", "-B", str(assets / "rollout-linux-install.py"), str(assets)]

    # H3: Intake permissions are handled by the installer, while existing data folders need approval.
    perm_upload = root / "upload with 'spaces' & chars"
    perm_upload.mkdir(mode=0o700)
    perm_profile = perm_upload / "company-enrollment.json"
    shutil.copyfile(upload / "company-enrollment.json", perm_profile)
    perm_zip = perm_upload / "launcher-linux-x64.zip"
    perm_zip.write_bytes(b"synthetic zip for mode check")
    perm_install = root / "perm install dir"
    perm_config = perm_install / "launcher.config.json"
    perm_request = home / "perm requests"
    perm_data = root / "perm data dir"
    perm_data.mkdir(mode=0o700)
    perm_upload.chmod(0o775)
    perm_data.chmod(0o775)
    perm_profile.chmod(0o664)
    perm_zip.chmod(0o664)
    try:
        perm_cmd = [*driver, str(perm_upload), str(perm_install), str(perm_config), str(perm_request), "perm-pc"]
        env_data = dict(os.environ, HOME=str(home), DOTNET_BUNDLE_EXTRACT_BASE_DIR=str(home / "bundle"),
                        XDG_DATA_HOME=str(perm_data), PYTHONIOENCODING="ascii:strict")
        intake_before = snapshot_tree([perm_upload])
        for overlap in (perm_upload, perm_upload / "inside", perm_upload.parent):
            result = subprocess.run(perm_cmd, cwd=root, env=dict(env_data, XDG_DATA_HOME=str(overlap)),
                                    stdin=subprocess.DEVNULL, capture_output=True)
            assert result.returncode == 1 and "데이터 폴더가 겹칩니다" in result.stderr.decode("utf-8")
            assert snapshot_tree([perm_upload]) == intake_before and not perm_install.exists()
        declined = subprocess.run(perm_cmd, cwd=root, env=env_data, stdin=subprocess.DEVNULL, capture_output=True)
        declined_out = (declined.stdout + declined.stderr).decode("utf-8")
        assert declined.returncode == 1 and "chmod go-w -- " in declined_out and str(perm_data) in declined_out, declined_out
        share = operator_error(declined_out[declined_out.index(HEADER):], "enroll-prepare", 1)
        raw = share.with_name(share.name.removesuffix(".share.log"))
        for log in (raw, share, *perm_install.glob("**/crash-*.json")):
            assert str(perm_data) not in log.read_text(encoding="utf-8-sig"), log
        assert stat.S_IMODE(perm_data.lstat().st_mode) == 0o775
        master, slave = pty.openpty()
        try:
            os.write(master, b"y\n")
            passed = subprocess.run(perm_cmd, cwd=root, env=env_data, stdin=slave, capture_output=True, timeout=90)
            os.set_blocking(master, False)
            assert os.read(master, 8192).decode("utf-8").count("계속하려면 y를 입력하세요") == 1
        finally:
            os.close(master)
            os.close(slave)
        passed_out = passed.stdout.decode("utf-8") + passed.stderr.decode("utf-8")
        assert passed.returncode == 0 and "등록 요청을 운영자에게 전달" in passed_out, (passed.returncode, passed_out)
        assert (stat.S_IMODE(perm_upload.lstat().st_mode) & 0o022) == 0
        assert (stat.S_IMODE(perm_data.lstat().st_mode) & 0o022) == 0
        assert (stat.S_IMODE(perm_profile.lstat().st_mode) & 0o022) == 0
        assert (stat.S_IMODE(perm_zip.lstat().st_mode) & 0o022) == 0
    finally:
        for target, mode in ((perm_upload, 0o700), (perm_data, 0o700), (perm_profile, 0o600), (perm_zip, 0o600)):
            if target.exists():
                target.chmod(mode)

    # H3: Different owner must NOT suggest chmod, and must ask the administrator instead.
    other_owner_script = """
import os, runpy, sys
from pathlib import Path
target = Path(sys.argv[2])
real_lstat = Path.lstat
def fake_lstat(self):
    info = real_lstat(self)
    if self == target:
        values = list(info)
        values[4] = os.geteuid() + 1000
        return os.stat_result(values)
    return info
Path.lstat = fake_lstat
sys.argv = [sys.argv[1], *sys.argv[3:]]
runpy.run_path(sys.argv[0], run_name="__main__")
"""
    other_dir = root / "other-owner-upload"
    other_dir.mkdir(mode=0o775)
    try:
        other_result = subprocess.run(
            [sys.executable, "-I", "-B", "-c", other_owner_script,
             str(assets / "rollout-linux-install.py"), str(other_dir), str(assets),
             str(other_dir), str(root / "other-install"), str(root / "other-install/launcher.config.json"),
             str(home / "other-requests"), "other-pc"],
            cwd=root, env=dict(os.environ, HOME=str(home), DOTNET_BUNDLE_EXTRACT_BASE_DIR=str(home / "bundle"),
                               XDG_DATA_HOME=str(home / "data"), PYTHONIOENCODING="ascii:strict"),
            capture_output=True)
        assert other_result.returncode == 1, other_result
        other_text = other_result.stdout.decode("utf-8") + other_result.stderr.decode("utf-8")
        assert "관리자" in other_text and "chmod" not in other_text, other_text
        assert "--fix-permissions" not in other_text and "--install-dir" not in other_text, other_text
    finally:
        other_dir.chmod(0o700)

    # M1: Placeholder rejected on fresh install; omitted name rejected on fresh install;
    # omitted name uses saved pcName on resume; matching name works; mismatching name fails;
    # 1.2.1 state file (no new fields) resumes cleanly with omitted name (G5).
    m1_install = root / "m1-install"
    m1_config = m1_install / "launcher.config.json"
    m1_request = home / "m1-requests"
    m1_base = [*driver, str(upload), str(m1_install), str(m1_config), str(m1_request)]
    placeholder_err = run(m1_base + ["demo-linux-pc"], root, expected=1)
    assert "자리표시" in placeholder_err and not (m1_install / ".linux-enrollment.json").exists(), placeholder_err
    empty_fresh_err = run(m1_base + [""], root, expected=1)
    assert "PC 이름" in empty_fresh_err and not (m1_install / ".linux-enrollment.json").exists(), empty_fresh_err
    assert "등록 요청을 운영자에게 전달" in run(m1_base + ["m1-pc"], root)
    # Strip any optional fields to simulate an exact 1.2.1 .linux-enrollment.json state file.
    m1_state_path = m1_install / ".linux-enrollment.json"
    m1_state = json.loads(m1_state_path.read_text(encoding="utf-8"))
    assert set(m1_state) >= {"schema", "launcherArchiveSha256", "config", "requests", "dataHome", "pcName", "profile"}
    legacy_121_state = {k: m1_state[k] for k in ("schema", "launcherArchiveSha256", "config", "requests", "dataHome", "pcName", "profile")}
    m1_state_path.write_text(json.dumps(legacy_121_state), encoding="utf-8")
    # Omitted name on resume reads saved pcName and shows awaiting approval + rejection hint.
    waiting = run(m1_base + [""], root)
    assert "승인 대기 또는 등록 권한 확인" in waiting and "거절 통보를 받았다면" in waiting, waiting
    # Matching name on resume also works; mismatching name fails; placeholder fails.
    assert "승인 대기 또는 등록 권한 확인" in run(m1_base + ["m1-pc"], root)
    assert "처음 사용한 값" in run(m1_base + ["wrong-pc"], root, expected=1)
    assert "자리표시" in run(m1_base + ["demo-linux-pc"], root, expected=1)
    m1_enroll, = m1_request.glob("*.enroll.json")
    m1_args = [str(server), "client-enroll", "--request", str(m1_enroll), "--address", "127.0.0.1",
               "--grant", "demo:prod:stable", "--config", str(settings)]
    m1_lock = enrollment_lock(m1_config)
    assert_empty_enrollment_lock(m1_lock)
    verify_mismatched_request_report(m1_base, m1_config, m1_enroll, m1_args, home, root, settings)
    m1_preview = json.loads(run(m1_args + ["--dry-run"], root))
    run(m1_args + ["--confirm", m1_preview["fingerprint"]], root)
    assert "등록 완료 · 온라인 점검 통과" in run(m1_base + [""], root)
    m1_report = json.loads(m1_config.with_name(m1_config.name + ".doctor.json").read_bytes())
    assert m1_report["confirmed"] and m1_report["requestSha256"].lower() == sha256(m1_enroll)
    assert m1_report["configurationSha256"] == sha256(m1_config)
    assert json.loads(m1_config.read_bytes())["security"]["credentialName"] == "m1-pc"
    assert_empty_enrollment_lock(m1_lock)

    # M2: Rejection recovery via guide block wrapper.
    # Use a separate XDG_DATA_HOME (second PC) requesting already-registered name "guided-pc" so
    # it generates a fresh pending key and the server issues a signed canReset=true rejection receipt.
    rej_install = root / "reject-install"
    rej_config = rej_install / "launcher.config.json"
    rej_request = home / "reject-requests"
    rej_data = root / "reject-data"
    rej_data.mkdir(mode=0o700)
    rej_base = [*driver, str(upload), str(rej_install), str(rej_config), str(rej_request)]

    def run_rej(cmd, expected=0):
        env = dict(os.environ, HOME=str(home), DOTNET_BUNDLE_EXTRACT_BASE_DIR=str(home / "bundle"),
                   XDG_DATA_HOME=str(rej_data), PYTHONIOENCODING="ascii:strict")
        proc = subprocess.run(cmd, cwd=str(root), env=env, stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=180)
        out = proc.stdout.decode("utf-8") + proc.stderr.decode("utf-8")
        assert proc.returncode == expected, (proc.returncode, out)
        return out

    assert "등록 요청을 운영자에게 전달" in run_rej(rej_base + ["guided-pc"])
    rej_enroll, = rej_request.glob("*.enroll.json")
    rej_session = rej_request / "enrollment-session.json"
    rej_pending, = rej_data.rglob("enroll-*.keycred")
    rej_state = rej_install / ".linux-enrollment.json"
    rej_before = {p: sha256(p) for p in (rej_enroll, rej_session, rej_pending, rej_state)}
    server_reject = run([str(server), "client-enroll", "--request", str(rej_enroll), "--address", "127.0.0.1",
                         "--grant", "demo:prod:stable", "--config", str(settings), "--dry-run"], root, expected=1)
    receipt_lines = [line.strip() for line in server_reject.splitlines()
                     if line.strip().startswith("UE-DT-ENROLLMENT-REJECTED ")]
    assert len(receipt_lines) == 1, server_reject
    valid_receipt = receipt_lines[0]

    # Empty rejection argument in rejection mode must fail cleanly without changes.
    assert "거절 결과" in run_rej(rej_base + ["recovered-pc", ""], expected=1)
    assert {p: sha256(p) for p in rej_before} == rej_before

    # An invalid signature can create the enrollment lock and crash logs.
    rej_paths = (rej_install, rej_request, rej_data)
    rej_tree_before = snapshot_tree(rej_paths, ignore_crash_logs=True)
    tampered = valid_receipt[:-1] + ("A" if valid_receipt[-1] != "A" else "B")
    tampered_out = run_rej(rej_base + ["recovered-pc", tampered], expected=2)
    assert "거절 결과를 확인할 수 없습니다" in tampered_out, tampered_out
    assert_only_enrollment_lock_added(rej_tree_before, rej_paths, rej_config)
    rej_lock = enrollment_lock(rej_config)
    lock_inode = rej_lock.lstat().st_ino

    # A receipt for another request allows the same lock and crash logs.
    other_rej_install = root / "other-rej-install"
    other_rej_config = other_rej_install / "launcher.config.json"
    other_rej_request = home / "other-rej-requests"
    other_rej_base = [*driver, str(upload), str(other_rej_install), str(other_rej_config), str(other_rej_request)]
    assert "등록 요청을 운영자에게 전달" in run(other_rej_base + ["other-pending-pc"], root)
    other_paths = (other_rej_install, other_rej_request, home / "data")
    other_before = snapshot_tree(other_paths, ignore_crash_logs=True)
    other_rej_out = run(other_rej_base + ["other-new-pc", valid_receipt], root, expected=2)
    assert "거절 결과를 확인할 수 없습니다" in other_rej_out, other_rej_out
    assert_only_enrollment_lock_added(other_before, other_paths, other_rej_config)

    # Already approved registration must NOT be reset even with a valid receipt.
    approved_base = [*driver, str(upload), str(approved_install), str(approved_config), str(approved_request_dir)]
    approved_err = run(approved_base + ["hijack-pc", valid_receipt], root, expected=1)
    assert "이미 승인" in approved_err or "기존 등록" in approved_err, approved_err
    assert {p: sha256(p) for p in approved_snapshot} == approved_snapshot

    # Interrupted reset (.verified-reset left behind) recovers cleanly when re-running the same block.
    verified_reset = rej_request / "enrollment-session.json.verified-reset"
    rej_session.rename(verified_reset)
    recovered_out = run_rej(rej_base + ["recovered-pc", valid_receipt])
    assert "공개 요청 SHA-256:" in recovered_out, recovered_out
    assert not verified_reset.exists() and not rej_pending.exists()
    assert rej_pending.with_name(rej_pending.name + ".abandoned").exists()
    new_enroll, = rej_request.glob("*.enroll.json")
    assert "recovered-pc" in new_enroll.name
    after_reset = {p: sha256(p) for p in (new_enroll, rej_session, rej_state)}

    # Re-running the exact same rejection block after completion (or interruption after prepare) is idempotent.
    repeat_out = run_rej(rej_base + ["recovered-pc", valid_receipt])
    assert "공개 요청 SHA-256:" in repeat_out, repeat_out
    assert {p: sha256(p) for p in after_reset} == after_reset

    # Approve the new request and complete 4단계 with omitted pc_name.
    rec_args = [str(server), "client-enroll", "--request", str(new_enroll), "--address", "127.0.0.1",
                "--grant", "demo:prod:stable", "--config", str(settings)]
    rec_preview = json.loads(run(rec_args + ["--dry-run"], root))
    run(rec_args + ["--confirm", rec_preview["fingerprint"]], root)
    assert "등록 완료 · 온라인 점검 통과" in run_rej(rej_base + [""])
    assert list(rej_data.rglob("recovered-pc.keycred"))
    assert_empty_enrollment_lock(rej_lock)
    assert rej_lock.lstat().st_ino == lock_inode
    verify_fix150_regressions(assets, upload, home, root, server, settings)


def enrollment_lock(config):
    return config.with_name(config.name + ".enrollment.lock")


def assert_empty_enrollment_lock(lock):
    info = lock.lstat()
    assert stat.S_ISREG(info.st_mode) and info.st_size == 0, (lock, info)


def assert_only_enrollment_lock_added(before, paths, config):
    lock = enrollment_lock(config)
    base = next(path for path in paths if lock.is_relative_to(path))
    relative = str(lock.relative_to(base))
    assert relative not in before[str(base)], lock
    assert_empty_enrollment_lock(lock)
    after = snapshot_tree(paths, ignore_crash_logs=True)
    lock_entry = after[str(base)].pop(relative)
    assert lock_entry[0] == "file" and lock_entry[2] == hashlib.sha256(b"").hexdigest(), lock
    assert after == before, (before, after)


def verify_mismatched_request_report(base, config, request, server_args, home, root, settings):
    # The online server must remain able to approve this request. A separate operator store
    # shares the profile's origin and signing key and supplies a genuine, resettable rejection.
    shadow_store = root / "mismatched-report-store"
    shadow_store.mkdir()
    shadow_policy = root / "mismatched-report-policy.json"
    shadow_policy.write_text('{"clients":[]}', encoding="utf-8")
    shadow_settings = root / "mismatched-report-server.json"
    shadow_settings.write_text(json.dumps(dict(json.loads(settings.read_bytes()),
                                               root=str(shadow_store),
                                               policyPath=str(shadow_policy))), encoding="utf-8")
    key = json.loads(request.read_bytes())
    conflicting_key = root / "conflicting-public-key.json"
    conflicting_key.write_text(json.dumps({
        "schemaVersion": 1, "keyId": key["keyId"],
        "publicKeyPem": (root / "proof-public.pem").read_text(encoding="utf-8"),
    }), encoding="utf-8")
    run([server_args[0], "client-key", "add", "--client", key["clientId"], "--public-key",
         str(conflicting_key), "--config", str(shadow_settings)], root)
    rejection = run(server_args[:-1] + [str(shadow_settings), "--dry-run"], root, expected=1)
    receipt = next(line for line in rejection.splitlines() if line.startswith("UE-DT-ENROLLMENT-REJECTED "))

    state = config.parent / ".linux-enrollment.json"
    original = state.read_bytes()
    diagnosis = config.with_name(config.name + ".doctor.json")
    report_bytes = diagnosis.read_bytes()
    report = json.loads(report_bytes)
    assert report["confirmed"] is False and report["requestSha256"].lower() == sha256(request)
    different_hash = hashlib.sha256(b"different request").hexdigest()
    assert different_hash != report["requestSha256"].lower()
    original_hash = report["requestSha256"].encode("ascii")
    assert report_bytes.count(original_hash) == 1
    diagnosis.write_bytes(report_bytes.replace(original_hash, different_hash.encode("ascii"), 1))
    paths = (config.parent, request.parent, home / "data")
    before = snapshot_tree(paths, ignore_crash_logs=True)
    failure = run(base + ["m1-recovered", receipt], root, expected=2)
    assert "표시된 등록 요청이 바뀌었습니다" in failure, failure
    operator_error(failure, "enroll-reset", 2)
    assert state.read_bytes() == original
    assert snapshot_tree(paths, ignore_crash_logs=True) == before
    # Leave the report in place for the standard approval and online check.


def snapshot_tree(paths, ignore_crash_logs=False):
    result = {}
    for base in paths:
        if not base.exists():
            result[str(base)] = None
            continue
        entries = {}
        for item in sorted(base.rglob("*")):
            rel = str(item.relative_to(base))
            mode = item.lstat().st_mode
            if ignore_crash_logs and (
                (rel == "logs" and stat.S_ISDIR(mode))
                or (item.parent == base / "logs" and item.match("crash-*.json") and stat.S_ISREG(mode))
            ):
                continue
            if stat.S_ISLNK(mode):
                entries[rel] = ("symlink", os.readlink(str(item)))
            elif stat.S_ISDIR(mode):
                entries[rel] = ("dir", stat.S_IMODE(mode))
            elif stat.S_ISREG(mode):
                entries[rel] = ("file", stat.S_IMODE(mode), sha256(item))
            else:
                entries[rel] = ("special", mode)
        result[str(base)] = entries
    return result


def verify_fix150_regressions(assets, upload, home, root, server, settings):
    driver = [sys.executable, "-I", "-B", str(assets / "rollout-linux-install.py"), str(assets)]

    def fixture_env(data_dir):
        return dict(os.environ, HOME=str(home), DOTNET_BUNDLE_EXTRACT_BASE_DIR=str(home / "bundle"),
                    XDG_DATA_HOME=str(data_dir), PYTHONIOENCODING="ascii:strict")

    def run_env(cmd, data_dir, expected=0):
        proc = subprocess.run(cmd, cwd=str(root), env=fixture_env(data_dir), stdout=subprocess.PIPE,
                              stderr=subprocess.PIPE, timeout=180)
        out = proc.stdout.decode("utf-8") + proc.stderr.decode("utf-8")
        assert proc.returncode == expected, (proc.returncode, out)
        return out

    # FIX-150 #6: directory_path(create=True) must NOT create child dirs after finding a permission issue.
    bad_parent = root / "fix150-bad-parent"
    bad_parent.mkdir(mode=0o700)
    bad_parent.chmod(0o775)
    try:
        check_create = (
            "import pathlib, runpy, sys\n"
            "m = runpy.run_path(sys.argv[1])\n"
            "try:\n"
            "    m['directory_path'](pathlib.Path(sys.argv[2]), create=True)\n"
            "except m['InstallError']:\n"
            "    sys.exit(0)\n"
            "sys.exit(1)\n"
        )
        run([sys.executable, "-I", "-B", "-c", check_create,
             str(assets / "rollout-linux-install.py"), str(bad_parent / "child" / "grandchild")], root)
        assert not (bad_parent / "child").exists(), "directory_path(create=True) created child despite bad parent"
    finally:
        bad_parent.chmod(0o700)

    # FIX-150 #5: First error must include existing request folder file mode issues,
    # and unwritable owned install dir (0555) must report path, mode, chmod command, and NO --install-dir.
    f5_upload = root / "fix150-f5-upload"
    f5_upload.mkdir(mode=0o700)
    shutil.copyfile(upload / "company-enrollment.json", f5_upload / "company-enrollment.json")
    f5_install = root / "fix150-f5-install"
    f5_install.mkdir(mode=0o700)
    f5_config = f5_install / "launcher.config.json"
    f5_request = home / "fix150-f5-requests"
    f5_request.mkdir(mode=0o700)
    f5_req_file = f5_request / "stale.enroll.json"
    f5_req_file.write_text("{}", encoding="utf-8")
    f5_data = root / "fix150-f5-data"
    f5_data.mkdir(mode=0o700)
    f5_upload.chmod(0o775)
    f5_req_file.chmod(0o664)
    f5_install.chmod(0o555)
    try:
        f5_out = run_env([*driver, str(f5_upload), str(f5_install), str(f5_config), str(f5_request), "f5-pc"],
                         f5_data, expected=1)
        f5_visible = f5_out.split(HEADER, 1)[0]
        assert "--install-dir" not in f5_out and "--fix-permissions" not in f5_out, f5_out
        assert shlex.quote(str(f5_req_file)) in f5_visible and "0664" in f5_visible, f5_visible
        assert shlex.quote(str(f5_install)) in f5_visible and "0555" in f5_visible, f5_visible
        assert "chmod u+w -- " + shlex.quote(str(f5_install)) in f5_visible, f5_visible
        assert f5_req_file.read_text(encoding="utf-8") == "{}"
        assert stat.S_IMODE(f5_req_file.lstat().st_mode) == 0o664

        # With only the stale request mode blocking a fresh install, report the preserved file directly.
        f5_install.chmod(0o700)
        f5_leftover = run_env([*driver, str(f5_upload), str(f5_install), str(f5_config), str(f5_request), "f5-pc"],
                              f5_data, expected=1)
        assert "기존 경로를 보존했습니다" in f5_leftover and str(f5_request) in f5_leftover, f5_leftover
        assert f5_req_file.name in f5_leftover and "chmod" not in f5_leftover, f5_leftover
        assert f5_req_file.read_text(encoding="utf-8") == "{}"
        assert stat.S_IMODE(f5_req_file.lstat().st_mode) == 0o664
        assert not (f5_install / ".linux-enrollment.json").exists() and not f5_config.exists()
    finally:
        f5_install.chmod(0o700)
        f5_upload.chmod(0o700)
        f5_req_file.chmod(0o600)

    # FIX-150 #2: Rejection mode must NOT create or modify any file, folder, or lock file before verification.
    empty_install = root / "fix150-empty-install"
    empty_config = empty_install / "launcher.config.json"
    empty_request = home / "fix150-empty-request"
    empty_data = root / "fix150-empty-data"
    empty_data.mkdir(mode=0o700)
    empty_before = snapshot_tree((empty_install, empty_request, empty_data))
    empty_err = run_env([*driver, str(upload), str(empty_install), str(empty_config), str(empty_request),
                         "new-empty-pc", "UE-DT-ENROLLMENT-REJECTED invalid"], empty_data, expected=1)
    assert "2단계" in empty_err, empty_err
    assert snapshot_tree((empty_install, empty_request, empty_data)) == empty_before
    assert not empty_install.exists()

    # Create a pending enrollment to test #2 (missing profile copy + invalid sig) and #1 (all 5 interruption points).
    f1_install = root / "fix150-f1-install"
    f1_config = f1_install / "launcher.config.json"
    f1_request = home / "fix150-f1-request"
    f1_data = root / "fix150-f1-data"
    f1_data.mkdir(mode=0o700)
    f1_base = [*driver, str(upload), str(f1_install), str(f1_config), str(f1_request)]
    assert "등록 요청을 운영자에게 전달" in run_env(f1_base + ["guided-pc"], f1_data)
    f1_enroll, = f1_request.glob("*.enroll.json")
    f1_session = f1_request / "enrollment-session.json"
    f1_state = f1_install / ".linux-enrollment.json"
    f1_profile_copy = f1_install / "company-enrollment.json"
    f1_pending, = f1_data.rglob("enroll-*.keycred")
    rej_out = run([str(server), "client-enroll", "--request", str(f1_enroll), "--address", "127.0.0.1",
                   "--grant", "demo:prod:stable", "--config", str(settings), "--dry-run"], root, expected=1)
    f1_receipt = next(line.strip() for line in rej_out.splitlines()
                      if line.strip().startswith("UE-DT-ENROLLMENT-REJECTED "))
    f1_tampered = f1_receipt[:-1] + ("A" if f1_receipt[-1] != "A" else "B")

    # #2: Rejection with an invalid signature leaves the missing profile copy absent.
    f1_profile_copy.unlink()
    f1_paths = (f1_install, f1_request, f1_data)
    before_missing_profile = snapshot_tree(f1_paths, ignore_crash_logs=True)
    run_env(f1_base + ["f1-recovered", f1_tampered], f1_data, expected=2)
    assert_only_enrollment_lock_added(before_missing_profile, f1_paths, f1_config)
    assert not f1_profile_copy.exists()

    # #2 (both profile copy and upload profile missing) -> refuses cleanly without modifying anything.
    empty_upload = root / "fix150-no-profile-upload"
    empty_upload.mkdir(mode=0o700)
    before_no_profile = snapshot_tree((f1_install, f1_request, f1_data), ignore_crash_logs=True)
    no_prof_err = run_env([*driver, str(empty_upload), str(f1_install), str(f1_config), str(f1_request),
                           "f1-recovered", f1_receipt], f1_data, expected=1)
    assert "등록 프로필 파일이 없습니다" in no_prof_err, no_prof_err
    assert snapshot_tree((f1_install, f1_request, f1_data), ignore_crash_logs=True) == before_no_profile

    # FIX-150-2 (Astra FIX 2): Unrelated 0664 keycred in data_home must NOT block rejection recovery or be modified!
    unrelated_key = f1_data / "UE-DT Launcher" / "credentials" / "other-registration.keycred"
    unrelated_key.write_text('{"other":"key"}', encoding="utf-8")
    unrelated_key.chmod(0o664)
    unrelated_sha = sha256(unrelated_key)

    # #1 negative: Both session and .verified-reset missing WITHOUT pendingReset -> MUST refuse!
    saved_session = root / "fix150-saved-session.json"
    f1_session.rename(saved_session)
    try:
        no_marker_err = run_env(f1_base + ["f1-recovered", f1_receipt], f1_data, expected=1)
        assert "초기화할 기존 등록 세션이 없습니다" in no_marker_err, no_marker_err
    finally:
        saved_session.rename(f1_session)

    # Kill the rejection block while its launcher is inside enroll reset.
    f1_kill_install = root / "fix150-kill-install"
    f1_kill_config = f1_kill_install / "launcher.config.json"
    f1_kill_request = home / "fix150-kill-request"
    f1_kill_data = root / "fix150-kill-data"
    f1_kill_data.mkdir(mode=0o700)
    f1_kill_base = [*driver, str(upload), str(f1_kill_install), str(f1_kill_config), str(f1_kill_request)]
    assert "등록 요청을 운영자에게 전달" in run_env(f1_kill_base + ["kill-resume-pc"], f1_kill_data)
    kill_state_path = f1_kill_install / ".linux-enrollment.json"
    kill_session = f1_kill_request / "enrollment-session.json"
    session_before = kill_session.read_bytes()
    ready = root / "enroll-reset-ready"
    os.mkfifo(ready, mode=0o600)
    kill_launcher = f1_kill_install / NAME
    original_launcher = root / "kill-fixture-original-launcher"
    base_hash = f1_kill_install / ".linux-enrollment-launcher.sha256"
    original_hash = base_hash.read_bytes()
    marker = ready.open("r+b", buffering=0)
    # Substitute only the reset executable in this fixture, after the real install.
    try:
        kill_launcher.rename(original_launcher)
        kill_launcher.write_text(
            f"#!{sys.executable}\n"
            "import os, signal, sys\n"
            "assert sys.argv[1:3] == ['enroll', 'reset']\n"
            f"with open({str(ready)!r}, 'wb') as marker:\n"
            "    marker.write(str(os.getpid()).encode('ascii'))\n"
            "signal.pause()\n",
            encoding="utf-8",
        )
        kill_launcher.chmod(0o700)
        base_hash.write_bytes(sha256(kill_launcher).encode("ascii"))
        with subprocess.Popen(f1_kill_base + ["aborted-pc", f1_tampered], cwd=root,
                              env=fixture_env(f1_kill_data), start_new_session=True,
                              stdout=subprocess.PIPE, stderr=subprocess.STDOUT) as worker:
            try:
                readable, _, _ = select.select([marker], [], [], 30)
                assert marker in readable, "enroll reset did not start"
                launcher_pid = int(marker.read(32))
                assert launcher_pid != worker.pid and os.getpgid(launcher_pid) == worker.pid
                assert worker.poll() is None
                kill_state = json.loads(kill_state_path.read_bytes())
                assert kill_state["pendingReset"] == {
                    "fromPcName": "kill-resume-pc", "toPcName": "aborted-pc",
                    "rejectionSha256": hashlib.sha256(f1_tampered.encode("utf-8")).hexdigest(),
                }
            finally:
                try:
                    os.killpg(worker.pid, signal.SIGKILL)
                except ProcessLookupError:
                    pass
                output, _ = worker.communicate(timeout=10)
            assert worker.returncode == -signal.SIGKILL, (worker.returncode, output)
    finally:
        marker.close()
        if original_launcher.exists():
            original_launcher.replace(kill_launcher)
            base_hash.write_bytes(original_hash)
    assert kill_session.read_bytes() == session_before and not f1_kill_config.exists()
    assert json.loads(kill_state_path.read_bytes()) == kill_state
    kill_enroll, = f1_kill_request.glob("*.enroll.json")
    kill_args = [str(server), "client-enroll", "--request", str(kill_enroll), "--address", "127.0.0.1",
                 "--grant", "demo:prod:stable", "--config", str(settings)]
    kill_preview = json.loads(run(kill_args + ["--dry-run"], root))
    run(kill_args + ["--confirm", kill_preview["fingerprint"]], root)
    assert "등록 완료 · 온라인 점검 통과" in run_env(f1_kill_base + [""], f1_kill_data)
    assert json.loads(f1_kill_config.read_bytes())["security"]["credentialName"] == "kill-resume-pc"

    # FIX-150-2 (Astra FIX 1, 6th interruption point): key already moved to .abandoned AND .verified-reset still present!
    f1k_install = root / "fix150-f1k-install"
    f1k_config = f1k_install / "launcher.config.json"
    f1k_request = home / "fix150-f1k-request"
    f1k_data = root / "fix150-f1k-data"
    f1k_data.mkdir(mode=0o700)
    f1k_base = [*driver, str(upload), str(f1k_install), str(f1k_config), str(f1k_request)]
    assert "등록 요청을 운영자에게 전달" in run_env(f1k_base + ["guided-pc"], f1k_data)
    f1k_enroll, = f1k_request.glob("*.enroll.json")
    f1k_session = f1k_request / "enrollment-session.json"
    f1k_pending, = f1k_data.rglob("enroll-*.keycred")
    rej_k = run([str(server), "client-enroll", "--request", str(f1k_enroll), "--address", "127.0.0.1",
                 "--grant", "demo:prod:stable", "--config", str(settings), "--dry-run"], root, expected=1)
    f1k_receipt = next(line.strip() for line in rej_k.splitlines()
                       if line.strip().startswith("UE-DT-ENROLLMENT-REJECTED "))
    f1k_session.rename(f1k_request / "enrollment-session.json.verified-reset")
    f1k_pending.rename(f1k_pending.with_name(f1k_pending.name + ".abandoned"))
    assert "공개 요청 SHA-256:" in run_env(f1k_base + ["f1k-recovered", f1k_receipt], f1k_data)
    assert not (f1k_request / "enrollment-session.json.verified-reset").exists()
    assert len(list(f1k_request.glob("*.enroll.json"))) == 1

    # #1 point (a): Interrupted right BEFORE real reset (pendingReset recorded, session still exists).
    f1_digest = hashlib.sha256(f1_receipt.encode("utf-8")).hexdigest()
    state_obj = json.loads(f1_state.read_text(encoding="utf-8"))
    state_obj["pendingReset"] = {"fromPcName": "guided-pc", "toPcName": "f1-recovered", "rejectionSha256": f1_digest}
    f1_state.write_text(json.dumps(state_obj), encoding="utf-8")
    # Also simulate point (c) directly on a separate install first, then test point (a) here!
    f1c_install = root / "fix150-f1c-install"
    f1c_config = f1c_install / "launcher.config.json"
    f1c_request = home / "fix150-f1c-request"
    f1c_data = root / "fix150-f1c-data"
    f1c_data.mkdir(mode=0o700)
    f1c_base = [*driver, str(upload), str(f1c_install), str(f1c_config), str(f1c_request)]
    assert "등록 요청을 운영자에게 전달" in run_env(f1c_base + ["guided-pc"], f1c_data)
    f1c_enroll, = f1c_request.glob("*.enroll.json")
    f1c_session = f1c_request / "enrollment-session.json"
    f1c_state = f1c_install / ".linux-enrollment.json"
    f1c_pending, = f1c_data.rglob("enroll-*.keycred")
    rej_c = run([str(server), "client-enroll", "--request", str(f1c_enroll), "--address", "127.0.0.1",
                 "--grant", "demo:prod:stable", "--config", str(settings), "--dry-run"], root, expected=1)
    f1c_receipt = next(line.strip() for line in rej_c.splitlines()
                       if line.strip().startswith("UE-DT-ENROLLMENT-REJECTED "))
    f1c_digest = hashlib.sha256(f1c_receipt.encode("utf-8")).hexdigest()
    # Simulate interruption right AFTER real enroll reset finished and BEFORE new pcName saved:
    # session, .verified-reset, .enroll.json gone, key moved to .abandoned, pendingReset present with old pcName.
    f1c_state_obj = json.loads(f1c_state.read_text(encoding="utf-8"))
    f1c_state_obj["pendingReset"] = {"fromPcName": "guided-pc", "toPcName": "f1c-recovered", "rejectionSha256": f1c_digest}
    f1c_state.write_text(json.dumps(f1c_state_obj), encoding="utf-8")
    f1c_session.unlink()
    f1c_enroll.unlink()
    f1c_pending.rename(f1c_pending.with_name(f1c_pending.name + ".abandoned"))
    # Normal 4단계 (no rejection) must refuse while pendingReset is unfinished.
    assert "거절 초기화가 중단" in run_env(f1c_base + [""], f1c_data, expected=1)
    # Re-running the same rejection block recovers and creates new request!
    assert "공개 요청 SHA-256:" in run_env(f1c_base + ["f1c-recovered", f1c_receipt], f1c_data)
    f1c_new_enroll, = f1c_request.glob("*.enroll.json")
    assert "f1c-recovered" in f1c_new_enroll.name
    assert "pendingReset" not in json.loads(f1c_state.read_text(encoding="utf-8"))

    # #1 point (d): Interrupted AFTER new pcName saved and BEFORE enroll prepare wrote session/request.
    f1c_session.unlink()
    f1c_new_enroll.unlink()
    assert "공개 요청 SHA-256:" in run_env(f1c_base + ["f1c-recovered", f1c_receipt], f1c_data)
    assert len(list(f1c_request.glob("*.enroll.json"))) == 1 and f1c_session.exists()

    # Resume point (a) on f1_install (pendingReset recorded + session exists + profile copy missing) -> succeeds!
    assert "공개 요청 SHA-256:" in run_env(f1_base + ["f1-recovered", f1_receipt], f1_data)
    assert f1_profile_copy.exists() and not f1_pending.exists()
    assert f1_pending.with_name(f1_pending.name + ".abandoned").exists()
    assert sha256(unrelated_key) == unrelated_sha and stat.S_IMODE(unrelated_key.lstat().st_mode) == 0o664

    # FIX-150 #3 (G5): Cross-version resume when new approved ZIP has a DIFFERENT internal tar.gz SHA-256!
    assets2 = root / "guided-assets-v2"
    assets2.mkdir()
    for name in ("rollout-linux-install.py", "install-linux-portable.py", "operator_error.py"):
        shutil.copyfile(assets / name, assets2 / name)
    archive2 = assets2 / "launcher-linux-x64.tar.gz"
    # Build a valid tar.gz with different mtime/gzip header so its SHA-256 differs from assets/launcher-linux-x64.tar.gz.
    with gzip.GzipFile(filename=str(archive2), mode="wb", mtime=123456789) as gz:
        with tarfile.TarFile(fileobj=gz, mode="w", format=tarfile.USTAR_FORMAT) as bundle:
            bundle.add(str(f1_install / NAME), arcname=NAME)
    sha1 = sha256(assets / "launcher-linux-x64.tar.gz")
    sha2 = sha256(archive2)
    assert sha1 != sha2
    (assets2 / (archive2.name + ".sha256")).write_text("{}  {}\n".format(sha2, archive2.name), encoding="ascii")
    driver2 = [sys.executable, "-I", "-B", str(assets2 / "rollout-linux-install.py"), str(assets2)]

    # Cross-version approval path: installed with assets (v1), approved & resumed with assets2 (v2)!
    f1_new_enroll, = f1_request.glob("*.enroll.json")
    f1_base_bin_before = sha256(f1_install / NAME)
    f1_args = [str(server), "client-enroll", "--request", str(f1_new_enroll), "--address", "127.0.0.1",
               "--grant", "demo:prod:stable", "--config", str(settings)]
    f1_preview = json.loads(run(f1_args + ["--dry-run"], root))
    run(f1_args + ["--confirm", f1_preview["fingerprint"]], root)
    v2_resume_out = run_env([*driver2, str(upload), str(f1_install), str(f1_config), str(f1_request), ""], f1_data)
    assert "등록 완료 · 온라인 점검 통과" in v2_resume_out, v2_resume_out
    assert "기존 설치된 기본 런처" in v2_resume_out and "3장" in v2_resume_out, v2_resume_out
    assert sha256(f1_install / NAME) == f1_base_bin_before

    # Cross-version rejection path: installed with assets (v1) using taken name "guided-pc", rejected & reset with assets2 (v2)!
    v2r_install = root / "fix150-v2r-install"
    v2r_config = v2r_install / "launcher.config.json"
    v2r_request = home / "fix150-v2r-request"
    v2r_data = root / "fix150-v2r-data"
    v2r_data.mkdir(mode=0o700)
    assert "등록 요청을 운영자에게 전달" in run_env(
        [*driver, str(upload), str(v2r_install), str(v2r_config), str(v2r_request), "guided-pc"], v2r_data)
    v2r_enroll, = v2r_request.glob("*.enroll.json")
    v2r_bin_before = sha256(v2r_install / NAME)
    v2r_rej = run([str(server), "client-enroll", "--request", str(v2r_enroll), "--address", "127.0.0.1",
                   "--grant", "demo:prod:stable", "--config", str(settings), "--dry-run"], root, expected=1)
    v2r_receipt = next(line.strip() for line in v2r_rej.splitlines()
                       if line.strip().startswith("UE-DT-ENROLLMENT-REJECTED "))
    v2r_reset_out = run_env(
        [*driver2, str(upload), str(v2r_install), str(v2r_config), str(v2r_request), "v2r-recovered", v2r_receipt],
        v2r_data)
    assert "공개 요청 SHA-256:" in v2r_reset_out and "기존 설치된 기본 런처" in v2r_reset_out, v2r_reset_out
    assert sha256(v2r_install / NAME) == v2r_bin_before
    # Tampered BASE_HASH with assets2 must fail safely.
    v2r_base_hash = v2r_install / ".linux-enrollment-launcher.sha256"
    saved_bh = root / "fix150-saved-base.sha256"
    v2r_base_hash.rename(saved_bh)
    try:
        missing_bh_err = run_env(
            [*driver2, str(upload), str(v2r_install), str(v2r_config), str(v2r_request), ""], v2r_data, expected=1)
        assert "기본 실행 파일 기록" in missing_bh_err, missing_bh_err
    finally:
        saved_bh.rename(v2r_base_hash)


def test(launcher, old_launcher, root, archive=None, server=None):
    if archive is None:
        archive = root / "approved.tar.gz"
        with write_tar(archive) as bundle:
            bundle.add(str(launcher), arcname=NAME)
    else:
        sidecar = Path(str(archive) + ".sha256").read_text(encoding="ascii").split()
        assert sidecar == [sha256(archive), archive.name]
    approved_sha = sha256(archive)
    run([sys.executable, INSTALLER, "--archive", str(archive), "--sha256", approved_sha], root)
    assert sha256(root / "home/uedt-launcher" / NAME) == sha256(launcher)
    install = root / "launcher with spaces"
    pc = root / "test-pc"
    pc.mkdir()
    config = pc / "launcher.config.json"
    installed = install / NAME

    def invoke(bundle=archive, digest=approved_sha, destination=install, expected=0, settings=config, wrapper=None,
               permission=None, enrollment_profile=None):
        prefix = [sys.executable, INSTALLER] if wrapper is None else [sys.executable, "-c", wrapper, INSTALLER]
        args = ["--archive", str(bundle), "--sha256", digest, "--install-dir", str(destination), "--config", str(settings)]
        if permission is not None:
            args.append(permission)
        if enrollment_profile is not None:
            args += ["--enrollment-profile", str(enrollment_profile)]
        return run(prefix + args, root, expected)

    assert "SHA-256" in invoke(digest="0" * 64, expected=1)
    assert not install.exists() and not config.exists()
    first = invoke()
    next_step = next_command(first, "등록 전 PC: ")
    assert next_step[:4] == ["python3", INSTALLER, "--run", str(installed)]
    assert next_step[next_step.index("--profile") + 1] == "./company-enrollment.json"
    assert "승인된 사내 등록 프로필을 받으세요" in first and "4294967296" in first
    assert os.access(str(installed), os.X_OK)
    assert sha256(installed) == sha256(launcher)
    assert not config.exists() and not (install / (NAME + ".previous")).exists()
    assert not (install / "launcher-versions").exists() and not (install / "launcher-update-state").exists()
    build_info = json.loads(run([str(installed), "--build-info"], root))
    assert set(build_info) == {"version", "edition", "platform"}
    assert build_info["platform"] == "linux-x64"
    verify_doctor_failure(installed, root)
    verify_enrollment(installed, config, invoke, root, server)

    if old_launcher:
        shutil.copyfile(str(old_launcher), str(installed))
        assert json.loads(run([str(installed), "--build-info"], root))["platform"] == "linux-x64"
    else:
        installed.write_bytes(b"isolated prior executable")
    old_sha = sha256(installed)
    state = {}
    for name in ("keys/keycred", "apps/installed", "state/resume-cache/file",
                 "launcher/launcher-versions/releases/active", "launcher/launcher-update-state/pending"):
        path = ((install / name.split("/", 1)[1]) if name.startswith("launcher/") else pc / name)
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(name.encode("utf-8"))
        state[path] = sha256(path)
    config.write_bytes(b'{"schemaVersion":3,"deploymentMode":"portable","performance":{"resumeCacheBytes":2147483648}}\n')
    config_sha = sha256(config)
    updated = invoke()
    assert "2147483648" in updated and "기존 설정" in updated and "run --config" in updated
    assert next_command(updated, "등록을 마친 PC: ") == ["python3", INSTALLER, "--run", str(installed), "run", "--config", str(config)]
    assert "enroll prepare" not in updated and "enroll finish" not in updated
    assert sha256(installed) == sha256(launcher)
    assert sha256(install / (NAME + ".previous")) == old_sha
    assert sha256(config) == config_sha and all(sha256(item) == value for item, value in state.items())
    current_inode = installed.stat().st_ino
    assert "이미 설치됨" in invoke()
    assert installed.stat().st_ino == current_inode and sha256(install / (NAME + ".previous")) == old_sha

    alias_parent = root / "config-parent-alias"
    alias_parent.symlink_to(install, target_is_directory=True)
    previous = install / (NAME + ".previous")
    previous.write_bytes(b'{"performance":{"resumeCacheBytes":512}}')
    previous_sha = sha256(previous)
    assert "충돌" in invoke(settings=alias_parent / previous.name, expected=1)
    linked_config = pc / "linked-config.json"
    os.link(str(previous), str(linked_config))
    assert "충돌" in invoke(settings=linked_config, expected=1)
    linked_config.unlink()
    assert sha256(previous) == previous_sha and sha256(installed) == sha256(launcher)
    previous.unlink()
    assert "충돌" in invoke(settings=alias_parent / previous.name, expected=1)
    assert not previous.exists()
    for setting, message in (("0", "명시 0"), ("null", "기본")):
        config.write_text('{"performance":{"resumeCacheBytes":' + setting + '}}', encoding="utf-8")
        digest = sha256(config)
        assert message in invoke()
        assert sha256(config) == digest

    config.write_bytes(b'{"deploymentMode":"managed-agent"}')
    digest = sha256(config)
    assert "portable" in invoke(expected=1)
    assert sha256(config) == digest and sha256(installed) == sha256(launcher)
    config.write_bytes(b'{}')

    for filename in ("../outside", "/outside", NAME):
        bad = root / "bad.tar.gz"
        with write_tar(bad) as bundle:
            member = tarfile.TarInfo(filename)
            member.size = 1
            bundle.addfile(member, io.BytesIO(b"x"))
            if filename == NAME:
                bundle.addfile(member, io.BytesIO(b"x"))
        assert ("추가 엔트리" if filename == NAME else "아카이브") in invoke(bad, sha256(bad), expected=1)
        assert sha256(installed) == sha256(launcher)
    with write_tar(bad) as bundle:
        member = tarfile.TarInfo(NAME)
        member.type = tarfile.SYMTYPE
        member.linkname = "outside"
        bundle.addfile(member)
    assert "일반 파일" in invoke(bad, sha256(bad), expected=1)
    bad.write_bytes(archive.read_bytes()[:-4])
    invoke(bad, sha256(bad), expected=1)
    sample = bytearray(launcher.read_bytes()[:20])
    sample[18:20] = b"\xb7\x00"  # aarch64
    with write_tar(bad) as bundle:
        member = tarfile.TarInfo(NAME)
        member.size = len(sample)
        bundle.addfile(member, io.BytesIO(sample))
    assert "x86-64 ELF" in invoke(bad, sha256(bad), expected=1)
    needs = subprocess.check_output(["readelf", "--wide", "--version-info", str(launcher)]).split(b"Version needs section", 1)[1]
    version = re.search(rb"\bGLIBC_(\d+(?:\.\d+)+)\b", needs)[1]
    payload = launcher.read_bytes().replace(b"GLIBC_" + version, b"GLIBC_" + re.sub(rb"\d", b"9", version), 1)
    with write_tar(bad) as bundle:
        member = tarfile.TarInfo(NAME)
        member.size = len(payload)
        bundle.addfile(member, io.BytesIO(payload))
    assert "glibc" in invoke(bad, sha256(bad), expected=1)
    alias = root / "alias"
    alias.symlink_to(install, target_is_directory=True)
    invoke(destination=alias, expected=1)
    with (install / ".portable-install.lock").open("rb+") as lock:
        fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        assert "다른 설치" in invoke(expected=1)
    closed = root / "read-only"
    closed.mkdir(mode=0o500)
    try:
        assert "전용 경로" in invoke(destination=closed, expected=1)
    finally:
        closed.chmod(0o700)
    assert sha256(installed) == sha256(launcher)
    assert all(sha256(item) == value for item, value in state.items())
    assert not list(install.glob(".portable-install-*"))
    test_interrupted(invoke, install, launcher)
    test_umasks(invoke, root, launcher)


IMPORT_INSTALLER = """
import importlib.util, os, signal, sys
spec = importlib.util.spec_from_file_location("installer", sys.argv.pop(1))
module = importlib.util.module_from_spec(spec)
spec.loader.exec_module(module)
"""


def test_interrupted(invoke, install, launcher):
    for after_rename in (False, True):
        installed = install / NAME
        installed.write_bytes(b"isolated old version before interruption")
        old_sha = sha256(installed)
        interrupt = IMPORT_INSTALLER + """
replace = os.replace
def stop_at_publication(src, dst):
    if os.path.basename(dst) == "UeDtLauncher":
        if AFTER:
            replace(src, dst)
        os.kill(os.getpid(), signal.SIGKILL)
    return replace(src, dst)
os.replace = stop_at_publication
sys.exit(module.main())
""".replace("AFTER", repr(after_rename))
        invoke(wrapper=interrupt, expected=-signal.SIGKILL)
        assert sha256(installed) == (sha256(launcher) if after_rename else old_sha)
        receipt = install / ".portable-install-work.json"
        work = install / json.loads(receipt.read_text(encoding="utf-8"))["name"]
        assert receipt.stat().st_mode & 0o777 == 0o600
        assert work.stat().st_mode & 0o777 == 0o700
        stale = work / "native" / "discard-after-crash"
        stale.parent.mkdir(exist_ok=True)
        stale.write_bytes(b"staged fixture data")
        retry = IMPORT_INSTALLER + """
from collections import namedtuple
usage = namedtuple("usage", "total used free")
module.shutil.disk_usage = lambda path: usage(100, 0, 0 if os.path.exists(STALE) else 100)
sys.exit(module.main())
""".replace("STALE", repr(str(stale)))
        invoke(wrapper=retry)
        assert sha256(installed) == sha256(launcher)
        assert sha256(install / (NAME + ".previous")) == old_sha
        assert not work.exists() and not receipt.exists()

    unrelated = install / (".portable-install-work-" + "a" * 32)
    unrelated.mkdir(mode=0o700)
    (unrelated / "unregistered").write_bytes(b"unrelated")
    invoke()
    assert (unrelated / "unregistered").read_bytes() == b"unrelated"


def test_umasks(invoke, root, launcher):
    for mask in (0o022, 0o002, 0o077):
        parent = root / ("shared-{:o}".format(mask))
        parent.mkdir()
        parent.chmod(0o777)
        install = parent / "launcher"
        install.mkdir()
        install.chmod(0o777)
        installed = install / NAME
        previous = install / (NAME + ".previous")
        receipt = install / ".portable-install-work.json"
        settings = parent / "launcher.config.json"
        settings.write_bytes(b'{"performance":{"resumeCacheBytes":2147483648}}')
        settings.chmod(0o666)
        config_sha = sha256(settings)
        installed.write_bytes(b"original executable in group-writable directory")
        installed.chmod(0o777)
        initial = sha256(installed)
        preamble = IMPORT_INSTALLER + "\nos.umask({})\n".format(mask)
        normal = preamble + "sys.exit(module.main())"
        def call(wrapper=normal, expected=0):
            return invoke(destination=install, settings=settings, wrapper=wrapper, expected=expected,
                          permission="--allow-shared-dir")
        assert "교체 완료" in call()
        assert "이미 설치됨" in call()
        assert sha256(previous) == initial and not receipt.exists()
        assert not list(install.glob(".portable-install-work-*"))

        stop_before_receipt = preamble + """
replace = os.replace
def stop(src, dst):
    if os.path.basename(dst) == module.OWNER_NAME:
        os.kill(os.getpid(), signal.SIGKILL)
    return replace(src, dst)
os.replace = stop
sys.exit(module.main())
"""
        call(stop_before_receipt, -signal.SIGKILL)
        orphan, = install.glob(".portable-install-work-*")
        assert orphan.stat().st_mode & 0o777 == 0o700
        assert (orphan / "owner.tmp").stat().st_mode & 0o777 == 0o600
        assert not receipt.exists()
        assert "이미 설치됨" in call()
        assert (orphan / "owner.tmp").is_file()

        stop_before_receipt_removal = preamble + """
from pathlib import Path
unlink = Path.unlink
def stop(self, *args, **kwargs):
    if self.name == module.OWNER_NAME:
        os.kill(os.getpid(), signal.SIGKILL)
    return unlink(self, *args, **kwargs)
Path.unlink = stop
sys.exit(module.main())
"""
        call(stop_before_receipt_removal, -signal.SIGKILL)
        work = install / json.loads(receipt.read_text(encoding="utf-8"))["name"]
        assert receipt.stat().st_mode & 0o777 == 0o600 and not work.exists()
        assert "이미 설치됨" in call()
        assert not receipt.exists()
        assert sha256(installed) == sha256(launcher) and sha256(previous) == initial
        assert sha256(settings) == config_sha
        assert settings.stat().st_mode & 0o777 == 0o666
        assert install.stat().st_mode & 0o777 == 0o777

    private = root / "sticky-launcher"
    private.mkdir()
    private.chmod(0o1777)
    assert "--fix-permissions" in invoke(destination=private, expected=1)
    assert private.stat().st_mode & 0o7777 == 0o1777
    assert not list(private.iterdir())
    invoke(destination=private, permission="--fix-permissions", digest="0" * 64, expected=1)
    assert private.stat().st_mode & 0o7777 == 0o1777
    assert "권한을 0755로" in invoke(destination=private, permission="--fix-permissions")
    assert private.stat().st_mode & 0o7777 == 0o755
    assert sha256(private / NAME) == sha256(launcher)


def verify_temp_path(root):
    root = root.resolve()
    fallback = str(Path("/tmp").resolve())
    safe = root / "temporary files"
    safe.mkdir()
    safe_link = root / "external-alias"
    safe_link.symlink_to(safe, target_is_directory=True)
    bootstrap = root / "launcher"
    (bootstrap / "launcher-update-state").mkdir(parents=True)
    cases = [(None, fallback), ("", fallback), (str(safe), str(safe)), (str(safe_link), str(safe)),
             (safe.name, str(safe))]
    for index, version in enumerate(("1.0.0", "1.0.1", "1.0.2")):
        slot = bootstrap / "launcher-versions" / (version + "-" + str(index) * 64)
        nested = slot / "nested"
        nested.mkdir(parents=True)
        alias = root / ("slot-alias-" + version)
        alias.symlink_to(nested, target_is_directory=True)
        cases.extend([(str(slot), fallback), (str(nested), fallback), (str(alias), fallback), (str(alias / "missing"), fallback)])
    ordinary = root / "ordinary" / "launcher-versions" / ("1.0.0-" + "a" * 64)
    ordinary.mkdir(parents=True)
    cases.append((str(ordinary), str(ordinary)))
    for requested, expected in cases:
        env = dict(os.environ)
        if requested is None:
            env.pop("TMPDIR", None)
        else:
            env["TMPDIR"] = requested
        result = subprocess.check_output(["sh", str(RUNNER), sys.executable, "-c",
            "import os; print(os.environ['TMPDIR'])"], cwd=root, env=env, encoding="utf-8", timeout=10)
        assert result.rstrip("\n") == expected, (requested, result)
    invalid = subprocess.run(["sh", str(RUNNER), sys.executable, "-c", "raise SystemExit(0)"],
                             cwd=root, env=dict(os.environ, TMPDIR="missing directory"), capture_output=True, timeout=10)
    assert invalid.returncode == 1 and b"TMPDIR" in invalid.stderr

    def replace_link_before_exec(executable, arguments, env):
        safe_link.unlink()
        safe_link.symlink_to(slot, target_is_directory=True)
        assert safe_link.resolve() == slot
        assert env["TMPDIR"] == str(safe.resolve())

    runner = runpy.run_path(INSTALLER)["run_launcher"]
    with patch.dict(os.environ, {"TMPDIR": str(safe_link)}):
        with patch("os.execvpe", side_effect=replace_link_before_exec) as launch:
            runner([str(RUNNER), "--build-info"])
            launch.assert_called_once()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--launcher", type=Path, required=True)
    parser.add_argument("--legacy-launcher", type=Path)
    parser.add_argument("--archive", type=Path)
    parser.add_argument("--distribution-server", type=Path)
    args = parser.parse_args()
    assert os.geteuid() != 0, "Run the proof as a normal Linux account"
    with tempfile.TemporaryDirectory(prefix="uedt-portable-proof-") as root:
        verify_temp_path(Path(root))
        test(args.launcher.resolve(strict=True), args.legacy_launcher.resolve(strict=True) if args.legacy_launcher else None,
             Path(root), args.archive.resolve(strict=True) if args.archive else None,
             args.distribution_server.resolve(strict=True) if args.distribution_server else None)
    print("PASS: published Linux bootstrap, atomic replacement, config/cache preservation, archive and lock refusals")


if __name__ == "__main__":
    main()
