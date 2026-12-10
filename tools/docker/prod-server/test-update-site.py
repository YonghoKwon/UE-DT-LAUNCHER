#!/usr/bin/env python3
"""Rocky 8.4 non-root systemd rehearsal after test-dt-setup-systemd.sh installs the prior bundle."""

import errno
import hashlib
import json
import os
import shlex
from pathlib import Path
import pty
import pwd
import re
import runpy
import select
import shutil
import stat
import subprocess
import sys
import tarfile
import tempfile
import time
from zipfile import ZipFile


ARCHIVE = "ue-dt-server-rhel84.tar.gz"
BUNDLE = "ue-dt-server-rhel84"
SERVER = "/dt/publish/dt-current/server-linux-x64/UeDtLauncher.DistributionServer"
PREVIOUS = os.environ.get("UE_DT_SITE_PREVIOUS", "1.1.2")
TARGET = os.environ.get("UE_DT_SITE_TARGET", "1.1.3")
TRACK_NAME = "ue-dt-launcher/prod/stable/{}/".format(TARGET)
# Deliberately public synthetic input, never used outside the disposable container.
PASSPHRASE = b"site-fixture-passphrase"
MISMATCH = b"site-fixture-mismatching-backup"
WRONG_VERIFICATION = b"site-fixture-mismatching-verification"
PASSWORD_INPUTS = (PASSPHRASE, MISMATCH, WRONG_VERIFICATION)


def digest(path):
    result = hashlib.sha256()
    with path.open("rb") as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            result.update(block)
    return result.hexdigest()


def terminal_run(argv, replies, success, env=None):
    pid, fd = pty.fork()
    if pid == 0:
        os.execvpe(argv[0], argv, dict(os.environ if env is None else env, PYTHONIOENCODING="utf-8"))
    output = b""
    seen = 0
    offset = 0
    try:
        deadline = time.monotonic() + 180
        while time.monotonic() < deadline:
            if not select.select([fd], [], [], 1)[0]:
                continue
            try:
                data = os.read(fd, 8192)
            except OSError as error:
                if error.errno != errno.EIO:
                    raise
                data = b""
            if not data:
                break
            output += data
            while seen < len(replies):
                prompt, reply = replies[seen]
                match = output.find(prompt.encode("utf-8"), offset)
                if match == -1:
                    break
                os.write(fd, reply + b"\n")
                offset = match + len(prompt.encode("utf-8"))
                seen += 1
        else:
            os.kill(pid, 9)
            raise AssertionError("PTY timed out")
    finally:
        os.close(fd)
        _, wait_status = os.waitpid(pid, 0)
    result = output.decode("utf-8", errors="replace")
    print(result, end="", flush=True)
    assert os.WIFEXITED(wait_status) and (os.WEXITSTATUS(wait_status) == 0) == success, result
    assert seen == len(replies) and not any(password in output for password in PASSWORD_INPUTS), result
    assert result.count("[y/N]") <= 1, result
    return result


def server(*args):
    return subprocess.check_output([SERVER, *args, "--config", "/dt/config/server.json"], encoding="utf-8")


def launcher_pair(upload, platform):
    name = "ue-dt-launcher-{}-{}".format(TARGET, platform)
    entry = "UeDtLauncher.exe" if platform == "windows-x64" else "UeDtLauncher"
    package = upload / (name + ".zip")
    with ZipFile(str(package), "w") as archive:
        archive.writestr(entry, "isolated test package\n")
    metadata = upload / (name + ".release.json")
    metadata.write_text(json.dumps({
        "schemaVersion": 1, "packageFile": package.name, "packageSize": package.stat().st_size,
        "packageSha256": digest(package), "projectId": "ue-dt-launcher", "displayName": "UE-DT Launcher",
        "version": TARGET, "environment": "prod", "channel": "stable", "platform": platform,
        "payloadRoot": ".", "entryPoint": entry
    }) + "\n", encoding="ascii")
    return metadata


def stage_public_guide_launchers(upload, guide_path):
    guide = guide_path.read_text(encoding="utf-8")
    chapter = guide.split("## 1.", 1)[1].split("## 2.", 1)[0]
    blocks = re.findall(r"^\x60\x60\x60bash\n(.*?)\n\x60\x60\x60$", chapter, re.M | re.S)
    if "<!-- contents:begin -->" in guide:
        prepare, values, stage, *_ = blocks
        assert "UEDT_PREPARE" in prepare and 'rollout-guide.py" stage-launchers ' in stage
        expected = ("OK stage=prepare", "OK stage=server-values", "OK stage=stage-launchers")
        commands = (prepare, values, stage)
    else:
        values, stage, *_ = blocks
        expected = ("OK values=",)
        commands = (values, stage)
    results = []
    for platform in ("windows-x64", "linux-x64"):
        package = "ue-dt-launcher-{}-{}".format(TARGET, platform)
        folder = Path("/dt/store/ftp-inbox") / package
        folder.mkdir(mode=0o700)
        for suffix in (".zip", ".release.json"):
            name = package + suffix
            shutil.copyfile(str(guide_path.parent / name), str(folder / name))
        results.append(upload / (package + ".release.json"))

    assert "ftp_inbox=/dt/store/ftp-inbox\n" in values
    env = dict(os.environ, TERM="dumb", PS1="R98-GUIDE> ", PS2="MORE> ")
    paste = ("\n".join(commands) + "\nexit $?").encode("utf-8")
    output = terminal_run(["bash", "--noprofile", "--norc", "-i"],
                          [("R98-GUIDE> ", b"stty -echo"), ("R98-GUIDE> ", paste)], True, env)
    assert all(marker in output for marker in expected), output
    for metadata in results:
        for name in (metadata.name, metadata.name.replace(".release.json", ".zip")):
            assert digest(upload / name) == digest(guide_path.parent / name), name
    print("PASS unedited public chapter 1 paste staged FTP files from the default server directory")
    return results


def inject(site, failure, args):
    sys.argv = [str(site)] + args
    module = runpy.run_path(str(site))
    update = module["SiteUpdate"]
    command = update.command
    stage = update.step
    fail = module["UpdateError"]

    def interrupt_step(self, label, operation, *options, **kwargs):
        if failure == "account" and label == module["STEPS"][0]:
            return stage(self, label, broken, *options, **kwargs)
        return stage(self, label, operation, *options, **kwargs)

    def broken():
        raise fail("fixture failure before account checkpoint")

    def interrupt_command(self, argv, *options, **kwargs):
        argv = [str(arg) for arg in argv]
        if failure == "intake" and argv[1:3] == ["release", "accept"] and "--check-published" not in argv and any(
                arg.endswith("/linux-x64") for arg in argv):
            raise fail("fixture failure after the Linux submission")
        if failure == "grant" and argv[1:4] == ["client", "add-launcher-track", "--confirm"]:
            raise fail("fixture failure before PC grant")
        return command(self, argv, *options, **kwargs)

    update.step = interrupt_step
    update.command = interrupt_command
    if failure == "summary":
        update.summarize = lambda *_: broken()
    raise SystemExit(module["main"]())


def verify_rollback(output, state, previous):
    rollback = output.split("원복 · ", 1)[1].splitlines()[0].strip()
    terminal_run(["bash", "-c", rollback], [], True)
    assert os.readlink("/dt/publish/dt-current") == previous and state()["rolled_back"]
    for platform in ("windows-x64", "linux-x64"):
        promoted = json.loads(server("promotion", "inspect", "--project-id", "ue-dt-launcher",
                                     "--environment", "prod", "--channel", "stable", "--platform", platform))
        assert promoted["recommendedRelease"] == TRACK_NAME + platform
    print("PASS {} → {} → {}, 양 OS 승격·PC 권한·키 증명·원복 일치".format(PREVIOUS, TARGET, PREVIOUS))


def check_overview_guide():
    guide = Path("/tmp/site-overview.sh")
    if not guide.is_file():
        return
    for target, status in ((TARGET, "✅"), ("99.0.0", "❌")):
        start = time.monotonic()
        result = subprocess.run(["bash", str(guide), target], stdout=subprocess.PIPE, stderr=subprocess.PIPE)
        lines = result.stdout.decode("utf-8").splitlines()
        assert (result.returncode == 0) == (status == "✅") and len(lines) == (5 if status == "✅" else 4), lines
        assert lines[-1].startswith(status + " overview ·"), lines
        log = Path(lines[-1].rsplit(" · ", 1)[1])
        detail = log.read_text(encoding="utf-8")
        assert '"projects"' in detail and '"clients"' in detail and '"logicalBytes"' not in detail
        assert all(password not in log.read_bytes() for password in PASSWORD_INPUTS)
        print("PASS guide overview {} {:.3f}s".format(status, time.monotonic() - start))


def check_pinned_permissions(site, work):
    module = runpy.run_path(str(site))
    parent = work / "selected-parent"
    replacement = work / "replacement-parent"
    parked = work / "original-parent"
    for path in (parent, replacement):
        path.mkdir(mode=0o700)
        (path / "target").mkdir(mode=0o700)
        (path / "target").chmod(0o775)
    original_open = os.open

    def swap_after_open(path, flags, *args, **kwargs):
        descriptor = original_open(path, flags, *args, **kwargs)
        if path == "target" and kwargs.get("dir_fd") is not None:
            parent.rename(parked)
            replacement.rename(parent)
        return descriptor

    os.open = swap_after_open
    try:
        module["private_directory"](parent / "target", None)
    except module["UpdateError"] as error:
        assert "경로가 변경" in str(error) and str(parent / "target") in str(error)
    else:
        raise AssertionError("Permission repair accepted a replaced parent")
    finally:
        os.open = original_open
    assert all(stat.S_IMODE((path / "target").stat().st_mode) == 0o775 for path in (parent, parked))
    print("PASS permission repair refused a replaced parent and preserved both modes")


def failed_log(output, label, modern):
    lines = output.splitlines()
    if not modern:
        line = next(line for line in lines if line.startswith("❌ " + label + " ·"))
        return Path(line.rsplit(" · ", 1)[1])
    start = lines.index("===== 오류 (이 부분을 복사해서 전달) =====")
    end = lines.index("===== 끝 =====", start)
    block = lines[start:end + 1]
    assert 5 <= len(block) <= 15 and block[1].startswith("단계: " + label + "   종료 코드: "), output
    assert block[-2].startswith("로그: ") and block[2].startswith("원인: "), output
    path = Path(block[-2][4:])
    assert path.is_absolute() and path.is_file(), output
    return path


def check_quick_capacity(entry, state_file, modern):
    config = Path("/dt/config/server.json")
    original = config.read_bytes()
    recorded = state_file.read_bytes()
    try:
        critical = json.loads(original.decode("utf-8"))
        critical["diskWarning"] = {"warnUsedPercent": 0, "criticalUsedPercent": 1}
        config.write_text(json.dumps(critical), encoding="utf-8")
        output = terminal_run(entry, [], False)
        log = failed_log(output, "반영 후 확인", modern).read_text(encoding="utf-8")
        assert "FAIL Disk /dt" in log and "used-percent-critical" in log
        assert state_file.read_bytes() == recorded
    finally:
        config.write_bytes(original)
    print("PASS quick site verification fails on configured critical disk usage without changing the receipt")


def main(first_bundle, archive):
    assert os.getuid() != 0
    if os.environ.get("UE_DT_SITE_REHEARSAL_NOEXEC") == "1":
        assert os.statvfs("/tmp").f_flag & os.ST_NOEXEC, "/tmp must be mounted noexec"
        print("PASS /tmp noexec 마운트 확인")
    home = Path.home()
    previous = os.readlink("/dt/publish/dt-current")
    helper = Path("/dt/tools/uedt-intake.sh")
    previous_helper = digest(helper) if PREVIOUS == "1.1.6" and TARGET == "1.1.7" else None
    retain_helper = os.environ.get("UE_DT_SITE_FTP_TOOLS_READONLY") == "1"
    untrusted_helper = os.environ.get("UE_DT_SITE_FTP_UNTRUSTED") == "1"
    if previous_helper:
        if untrusted_helper:
            assert helper.stat().st_uid not in (0, os.getuid()) or helper.stat().st_mode & 0o022
        else:
            assert previous_helper == digest(first_bundle / "tools/uedt-intake.sh")
            assert previous_helper == "3537efe513ba37d0147909a01422267500f8e2bdb8dea471320e64060f6d5b32"
        if retain_helper:
            assert not os.access(str(helper.parent), os.W_OK)
    safe_old = home / ("uedt-bundle/release-" + PREVIOUS) / BUNDLE
    safe_old.mkdir(parents=True, mode=0o700)
    shutil.copyfile(str(first_bundle / "SHA256SUMS"), str(safe_old / "SHA256SUMS"))
    shutil.copyfile(str(first_bundle / "dt-setup.conf"), str(safe_old / "company-dt-setup.conf"))
    upload = home / "uedt-upload"
    upload.mkdir(mode=0o700)
    bundle = upload / ARCHIVE
    shutil.copyfile(str(archive), str(bundle))
    sha = digest(bundle)
    sidecar = bundle.with_name(ARCHIVE + ".sha256")
    sidecar.write_text(sha + "  " + ARCHIVE + "\n", encoding="ascii")
    public_guide = os.environ.get("UE_DT_SITE_PUBLIC_GUIDE")
    if public_guide:
        windows, linux = stage_public_guide_launchers(upload, Path(public_guide))
    else:
        windows = launcher_pair(upload, "windows-x64")
        linux = launcher_pair(upload, "linux-x64")
    for item in [upload, *upload.iterdir()]:
        item.chmod(item.stat().st_mode | 0o022)

    server_config = json.loads(Path("/dt/config/server.json").read_text(encoding="utf-8"))
    policy_path = Path(server_config["policyPath"])
    policy = json.loads(policy_path.read_text(encoding="utf-8"))
    policy["clients"].append({"id": "site-fixture-pc", "addresses": ["127.0.0.1/32"], "grants": []})
    policy_path.write_text(json.dumps(policy), encoding="utf-8")
    # The issued synthetic token is deliberately discarded and never enters test logs.
    server("token-issue", "site-fixture-pc")

    with tempfile.TemporaryDirectory(prefix=".site-rehearsal-", dir=str(home)) as temp:
        work = Path(temp)
        device_key = work / "device.pem"
        subprocess.check_call(("openssl", "ecparam", "-name", "prime256v1", "-genkey", "-noout", "-out", str(device_key)))
        public_pem = subprocess.check_output(("openssl", "pkey", "-in", str(device_key), "-pubout")).decode("ascii")
        device_key.unlink()
        device_public = work / "device-public.json"
        device_public.write_text(json.dumps({"schemaVersion": 1, "keyId": "site-fixture-key", "publicKeyPem": public_pem}),
                                 encoding="ascii")
        server("client-key", "add", "--client", "site-fixture-pc", "--public-key", str(device_public))
        approved = work / ARCHIVE
        shutil.copyfile(str(bundle), str(approved))
        site = work / "update-site.py"
        with tarfile.open(str(approved), "r:gz") as packed:
            site.write_bytes(packed.extractfile(BUNDLE + "/update-site.py").read())
            has_cleanup = BUNDLE + "/tools/uedt-clean-logs" in packed.getnames()
            has_values = BUNDLE + "/site_values.py" in packed.getnames()
            modern_errors = BUNDLE + "/operator_error.py" in packed.getnames()
            if has_values:
                (work / "site_values.py").write_bytes(packed.extractfile(BUNDLE + "/site_values.py").read())
            if modern_errors:
                (work / "operator_error.py").write_bytes(packed.extractfile(BUNDLE + "/operator_error.py").read())
        bin_dir = home / "bin"
        if has_cleanup:
            bin_dir.mkdir(exist_ok=True)
            (bin_dir / "uedt-clean-logs").write_text("synthetic user script\n", encoding="ascii")
            for number in range(23):
                (home / "uedt-server-paths.fixture{:02d}.log".format(number)).touch()
        args = ["apply", "--version", TARGET, "--sha256", sha, "--archive", str(approved)]
        state_file = home / ("uedt-update-logs/release-" + TARGET) / "state.json"
        wizard = ["python3", "-B", str(site), *args]
        approve = [("이 계획대로 진행할까요?", b"y")]
        passphrases = [("백업 암호: ", PASSPHRASE), ("백업 암호 다시 입력: ", PASSPHRASE),
                       ("백업 암호: ", PASSPHRASE)]

        if has_values:
            value_file = work / "반영 값.json"
            values = dict(account=pwd.getpwuid(os.getuid()).pw_name, version=TARGET, sha256=sha,
                          archive=str(approved), previousConfig=str(safe_old / "company-dt-setup.conf"),
                          previousVersion=PREVIOUS)
            login_env = {key: os.environ[key] for key in ("HOME", "PATH", "XDG_RUNTIME_DIR",
                         "DBUS_SESSION_BUS_ADDRESS", "LANG") if key in os.environ}
            shadow = work / "untrusted-pythonpath"
            shadow.mkdir()
            (shadow / "site_values.py").write_text("raise RuntimeError('unexpected local import')\n", encoding="ascii")
            (shadow / "argparse.py").write_text("raise RuntimeError('unexpected PYTHONPATH import')\n", encoding="ascii")
            login_env["PYTHONPATH"] = str(shadow)

            def with_values(operation, overrides=None):
                value_file.write_text(json.dumps({"schemaVersion": 1, "server": dict(values, **(overrides or {}))}),
                                      encoding="utf-8")
                return ["python3", "-I", "-B", str(site), operation, "--site-values", str(value_file)]

            def with_guide_values(operation, overrides=None):
                return with_values(operation, overrides) + ["--expect", TARGET, sha]

            missing = terminal_run(with_values("preflight", {"archive": ""}), [], False, login_env)
            assert "server.archive" in missing and not state_file.parent.parent.exists()
            root_home = terminal_run(with_values("preflight"), [], False, dict(login_env, HOME="/root"))
            assert "su - " in root_home and not state_file.parent.parent.exists()
            if os.environ.get("UE_DT_SITE_REHEARSAL_VALUES") == "1":
                contacts = Path("/dt/store/client-contacts")
                contacts.mkdir(mode=0o700, exist_ok=True)
                contact_file = hashlib.sha256(b"site-fixture-pc").hexdigest() + ".json"
                (contacts / contact_file).write_text(
                    '{"atUtc":"2024-01-01T00:00:00+00:00","launcherVersion":"1.1.4"}\n', encoding="ascii")
                bad_sha = terminal_run(with_values("preflight", {"sha256": "0" * 64}), [], False, login_env)
                assert "번들 체크섬이 다릅니다." in bad_sha
                alternate = work / "다른 설정"
                alternate.mkdir()
                shutil.copyfile(values["previousConfig"], str(alternate / "다른 값.conf"))
                (alternate / "SHA256SUMS").write_text("different active manifest\n", encoding="ascii")
                bad_config = terminal_run(with_values("preflight", {"previousConfig": str(alternate / "다른 값.conf")}),
                                          [], False, login_env)
                assert "직전 설정" in bad_config
                previous_config = Path(values.pop("previousConfig"))
                for operation in ("preflight", "apply", "verify", "rollback"):
                    for overrides in ({"version": PREVIOUS}, {"sha256": "0" * 64}):
                        stale = terminal_run(with_guide_values(operation, overrides), [], False, login_env)
                        if modern_errors:
                            failed_log(stale, "values", True)
                            assert "원인: 값 세팅 블록부터 실행" in stale, stale
                        else:
                            assert stale.strip() == "값 세팅 블록부터 실행", stale
                        assert not state_file.exists()
                guide_without_file = with_guide_values("verify")
                value_file.unlink()
                missing = terminal_run(guide_without_file, [], False, login_env)
                if modern_errors:
                    failed_log(missing, "values", True)
                    assert "원인: 값 세팅 블록부터 실행" in missing, missing
                else:
                    assert missing.strip() == "값 세팅 블록부터 실행", missing
                work.chmod(0o702)
                try:
                    shared = terminal_run(with_guide_values("preflight"), [], False, login_env)
                    assert "공유 쓰기 상위 폴더" in shared and "chmod o-w -- " + shlex.quote(str(work)) in shared
                finally:
                    work.chmod(0o700)
                before = terminal_run(with_guide_values("preflight"), [], True, login_env)
                assert "site-fixture-pc | 사용중 |" in before and "1.1.4 · 관리자 검토 대상" in before
                assert before.count("✅") == 1
                assert not state_file.exists() and os.readlink("/dt/publish/dt-current") == previous
                mismatch = approve + [passphrases[0], ("백업 암호 다시 입력: ", MISMATCH)]
                interrupted = terminal_run(with_guide_values("apply"), mismatch, False, login_env)
                assert "키 백업 실패" in interrupted and os.readlink("/dt/publish/dt-current") == previous
                receipt = state_file.read_bytes()
                assert json.loads(receipt)["completed"] == 4
                stage_config = home / ("uedt-bundle/release-" + TARGET) / BUNDLE / "company-dt-setup.conf"
                approved_config = stage_config.read_bytes()
                checks = [line for log in state_file.parent.glob("step-*.log")
                          for line in log.read_text(encoding="utf-8").splitlines()
                          if "dt-setup.sh check --config" in line]
                assert len(checks) == 2 and checks[0] == checks[1], checks
                resumed_preflight = terminal_run(with_guide_values("preflight"), [], True, login_env)
                assert "✅ preflight · 로그 " in resumed_preflight
                assert state_file.read_bytes() == receipt and stage_config.read_bytes() == approved_config
                different = terminal_run(with_values("preflight", {"previousConfig": str(alternate / "다른 값.conf")}),
                                         [], False, login_env)
                assert "진행 기록의 직전 설정과 다릅니다." in different
                original = previous_config.read_bytes()
                previous_config.write_bytes(original + b"\n")
                try:
                    changed = terminal_run(with_values("preflight"), [], False, login_env)
                    assert "진행 기록의 직전 설정이 변경됐습니다." in changed
                    assert state_file.read_bytes() == receipt
                finally:
                    previous_config.write_bytes(original)
                if untrusted_helper:
                    with tarfile.open(str(approved), "r:gz") as packed:
                        assert hashlib.sha256(packed.extractfile(BUNDLE + "/tools/uedt-intake.sh").read()).hexdigest() == previous_helper
                    terminal_run(with_guide_values("apply"), approve + passphrases, False, login_env)
                    logs = state_file.parent.glob("step-*.log")
                    assert any("Unsafe FTP helper owner or permissions" in log.read_text(encoding="utf-8") for log in logs)
                    assert digest(helper) == previous_helper and os.readlink("/dt/publish/dt-current") == previous
                    print("PASS current approved bytes with unsafe owner or permissions rejected")
                    return
                applied = terminal_run(with_guide_values("apply"), approve + passphrases, True, login_env)
                assert "✅ apply · 로그 " in applied and state_file.is_file()
                assert not (work / "__pycache__").exists() and not (shadow / "__pycache__").exists()
                verified = terminal_run(with_guide_values("verify"), [], True, login_env)
                assert len(verified.strip().splitlines()) == 1 and verified.startswith("✅ verify · 로그 ")
                if previous_helper:
                    with tarfile.open(str(approved), "r:gz") as packed:
                        expected_helper = packed.extractfile(BUNDLE + "/tools/uedt-intake.sh").read()
                    assert hashlib.sha256(expected_helper).hexdigest() != previous_helper
                    backups = [path for path in helper.parent.glob(helper.name + ".previous-*")
                               if digest(path) == previous_helper]
                    if retain_helper:
                        assert digest(helper) == previous_helper and not backups
                        assert applied.count("승인된 FTP 도구를 유지했습니다. 관리자에게") == 1
                        print("PASS approved FTP helper retained in a read-only tools directory")
                    else:
                        assert helper.read_bytes() == expected_helper and os.access(str(helper), os.X_OK)
                        assert len(backups) == 1, backups
                        print("PASS approved 1.1.6 FTP helper replaced and preserved through apply/verify")
                for log in state_file.parent.parent.rglob("step-*.log"):
                    assert stat.S_IMODE(log.stat().st_mode) == 0o600
                    assert not any(password in log.read_bytes() for password in PASSWORD_INPUTS)
                rolled_back = terminal_run(with_guide_values("rollback"), [], True, login_env)
                assert rolled_back.startswith("✅ rollback · 로그 "), rolled_back
                assert os.readlink("/dt/publish/dt-current") == previous
                print("PASS fresh login environment + JSON preflight, apply, verify and protected log modes")
                return

        def state():
            return json.loads(state_file.read_text(encoding="utf-8"))

        def put_state(value):
            state_file.write_text(json.dumps(value), encoding="utf-8")

        def job_ids():
            return sorted(row["id"] for row in json.loads(server("list")))

        def check_password_logs(*extra):
            originals = [path.with_name(path.name[:-len(".share.log")]) for path in extra if path.name.endswith(".share.log")]
            for path in [*state_file.parent.glob("step-*.log"), *extra, *originals]:
                content = path.read_bytes()
                assert not any(password in content for password in PASSWORD_INPUTS), path

        bootstrap = Path("/tmp/site-bootstrap.sh")
        entry = wizard
        if bootstrap.is_file():
            shell = "V={}; SHA={}; ".format(TARGET, sha) + bootstrap.read_text(encoding="utf-8")
            entry = ["bash", "-c", shell]
        transition = "서버 {} → {}".format(PREVIOUS, TARGET)

        if os.environ.get("UE_DT_SITE_PERMISSIONS") == "1":
            check_pinned_permissions(site, work)
            root = safe_old.parent.parent
            logs = state_file.parent.parent
            logs.mkdir(mode=0o775)
            root.chmod(0o777)
            safe_old.parent.chmod(0o775)
            safe_old.chmod(0o755)
            root_backup = home / "uedt-key-backup"
            foreign = home / ".site-foreign"
            foreign.rename(root_backup)
            foreign_mode = root_backup.stat().st_mode
            denied = terminal_run(wizard, [], False)
            failed_log(denied, "운영 계정과 로그", modern_errors)
            assert str(root_backup) in denied and "ls -ld --" in denied
            assert root_backup.stat().st_mode == foreign_mode and root_backup.stat().st_uid != os.getuid()
            root_backup.rename(foreign)
            target = work / "linked-backup"
            target.mkdir()
            target.chmod(0o777)
            root_backup.symlink_to(target, target_is_directory=True)
            denied = terminal_run(wizard, [], False)
            failed_log(denied, "운영 계정과 로그", modern_errors)
            assert str(root_backup) in denied and root_backup.is_symlink()
            assert stat.S_IMODE(target.stat().st_mode) == 0o777
            root_backup.unlink()
            root_backup.mkdir()
            root_backup.chmod(0o000)
            package = upload / linux.name
            moved_package = work / linux.name
            package.rename(moved_package)
            package.symlink_to(moved_package)
            denied = terminal_run(entry, [], False)
            failed_log(denied, "업로드 확인과 권한 정리", modern_errors)
            assert str(package) in denied and package.is_symlink()
            package.unlink()
            moved_package.rename(package)
        if os.environ.get("UE_DT_SITE_REHEARSAL_CLEAN") == "1":
            assert bootstrap.is_file()
            output = terminal_run(entry, approve + passphrases, True)
            assert len(job_ids()) == 2 and state()["completed"] == 9
            assert transition in output and "런처 권한 추가 확인" in output
            assert all(not stat.S_IMODE(item.stat().st_mode) & 0o022 for item in [upload, *upload.iterdir()])
            if os.environ.get("UE_DT_SITE_PERMISSIONS") == "1":
                assert all(stat.S_IMODE(path.stat().st_mode) == 0o700 for path in
                           (root, logs, safe_old.parent, safe_old, root_backup))
            check_overview_guide()
            if os.environ.get("UE_DT_SITE_PERMISSIONS") == "1":
                check_quick_capacity(entry, state_file, modern_errors)
            verify_rollback(output, state, previous)
            check_password_logs()
            print("PASS 부트스트랩 한 번 실행으로 9단계 완료")
            return

        def fail_step(number, label, command, input_lines=()):
            output = terminal_run(command, input_lines, False)
            assert (state()["completed"] if state_file.exists() else 0) == (number - 1 if number >= 5 else 0)
            log_path = failed_log(output, label, modern_errors)
            check_password_logs(log_path)
            print("PASS 단계 {} 실패 및 완료 지점 보존".format(number))
            return output

        def injected(stage):
            return ["python3", "-B", __file__, "inject", str(site), stage, *args]

        fail_step(1, "운영 계정과 로그", injected("account"))
        saved_linux = work / linux.name
        linux.rename(saved_linux)
        fail_step(2, "업로드 확인과 권한 정리", wizard)
        saved_linux.rename(linux)
        if os.environ.get("UE_DT_SITE_PERMISSIONS") == "1":
            opaque = safe_old.parent.parent / ".site-opaque"
            opaque_candidate = safe_old.parent.parent / "release-opaque"
            opaque.rename(opaque_candidate)
            rejected = fail_step(3, "현재 서버와 직전 설정", wizard)
            assert str(opaque_candidate) in rejected and "직전 설정 후보를 확인할 수 없습니다." in rejected
            assert opaque_candidate.stat().st_uid != os.getuid() and stat.S_IMODE(opaque_candidate.stat().st_mode) == 0o000
            opaque_candidate.rename(opaque)
            print("PASS unreadable previous bundle stops automatic search with its path")
        duplicate = safe_old.parent.parent / "release-duplicate"
        shutil.copytree(str(safe_old), str(duplicate / BUNDLE))
        assert "후보 2개" in fail_step(3, "현재 서버와 직전 설정", wizard)
        wrong = duplicate / BUNDLE
        (wrong / "SHA256SUMS").write_text("different active manifest\n", encoding="ascii")
        assert "매니페스트가 활성 게시본과 다릅니다." in fail_step(
            3, "현재 서버와 직전 설정", wizard + ["--previous-config", str(wrong / "company-dt-setup.conf")])
        shutil.rmtree(str(duplicate))
        sidecar.write_text("0" * 64 + "  " + ARCHIVE + "\n", encoding="ascii")
        fail_step(4, "번들 검증과 설치 점검", wizard)
        sidecar.write_text(sha + "  " + ARCHIVE + "\n", encoding="ascii")
        upload_paths = [upload, *upload.iterdir()]
        original_modes = [item.stat().st_mode for item in upload_paths]
        durable_stage = home / ("uedt-bundle/release-" + TARGET)
        cancel = terminal_run(entry, [("이 계획대로 진행할까요?", b"n")], False)
        assert "운영 확인을 취소했습니다." in cancel
        assert not state_file.parent.exists() and not durable_stage.exists() and os.readlink(
            "/dt/publish/dt-current") == previous
        assert not list(home.glob(".uedt-site-preview-*")), "Preview folder survived cancellation"
        assert [item.stat().st_mode for item in upload_paths] == original_modes
        if os.environ.get("UE_DT_SITE_PERMISSIONS") == "1":
            assert all(stat.S_IMODE(path.stat().st_mode) == 0o700 for path in
                       (root, logs, safe_old.parent, safe_old, root_backup))
            assert "권한 정리" in cancel and "✅ 반영 전 확인 · " in cancel
            print("PASS 0777/0775/0755/0000 자가 소유 폴더 정리, 링크 및 타인 소유 경로 중단")
        print("PASS 승인 거부 시 업로드 권한·영구 폴더·진행 기록 유지")
        mismatch = approve + [passphrases[0], ("백업 암호 다시 입력: ", MISMATCH)]
        fail_step(5, "이전 경로와 서명 키 백업", wizard, mismatch)
        assert not list(Path(state()["backup_dir"]).glob("*.pem"))
        assert all(not stat.S_IMODE(item.stat().st_mode) & 0o022 for item in upload_paths)
        bad_verify = approve + passphrases[:2] + [("백업 암호: ", WRONG_VERIFICATION)]
        assert "서명 키 확인 실패" in fail_step(5, "이전 경로와 서명 키 백업", wizard, bad_verify)
        assert "key_proof" not in state() and list(Path(state()["backup_dir"]).glob("*.pem"))
        assert os.readlink("/dt/publish/dt-current") == previous

        stable = state()
        for key, value in (("version", "99.0.0"), ("sha256", "0" * 64)):
            put_state(dict(stable, **{key: value}))
            mismatch_result = terminal_run(wizard, [], False)
            assert "진행 기록의 버전·해시" in mismatch_result
        wrong_publish = str(Path(stable["previous"]).parent / ("release-" + "0" * 64))
        for key, value in (("previous", wrong_publish), ("config_sha", "0" * 64)):
            put_state(dict(stable, **{key: value}))
            assert "반영 폴더의 증거" in terminal_run(wizard, [], False)
        put_state(stable)

        # Abort after the real installer selected the candidate, before service start/commit.
        shims = work / "shims"
        shims.mkdir()
        shim = shims / "python3"
        shim.write_text("""#!/bin/bash
if [[ $1 == -B && $2 == */dt-setup.py && $3 == update ]]; then
    exec /usr/bin/python3 -B "$UE_DT_SITE_REHEARSAL_DRIVER" interrupt-setup "$2" "${@:3}"
fi
exec /usr/bin/python3 "$@"
""", encoding="ascii")
        shim.chmod(0o700)
        failure = ["env", "PATH={}:{}".format(shims, os.environ["PATH"]),
                   "UE_DT_SITE_REHEARSAL_DRIVER=" + __file__, *wizard]
        fail_step(6, "서버 갱신과 확인", failure, approve + [passphrases[-1]])
        assert Path("/dt/.dt-setup/pending.json").exists()
        stable = state()
        key = Path(stable["key_proof"]["file"])
        original_key = key.read_bytes()
        key.chmod(0o644)
        assert "백업 파일 권한" in fail_step(6, "서버 갱신과 확인", wizard, approve)
        key.chmod(0o600)
        key.write_bytes(b"-----BEGIN ENCRYPTED PRIVATE KEY-----\nforged\n")
        put_state(dict(stable, key_proof=dict(stable["key_proof"], sha256=digest(key))))
        assert "서명 키 확인 실패" in fail_step(6, "서버 갱신과 확인", wizard, approve + [passphrases[-1]])
        assert Path("/dt/.dt-setup/pending.json").exists(), "Fake proof recovered the installer without verification"
        key.write_bytes(original_key)
        put_state(stable)
        print("PASS 다른 버전·번들·변조 상태와 위조한 키 검증 기록 거부")

        fail_step(7, "두 OS 런처 게시와 승격", injected("intake"), approve + [passphrases[-1]])
        assert not Path("/dt/.dt-setup/pending.json").exists()
        assert os.readlink("/dt/publish/dt-current") == state()["candidate"]
        windows_receipt = state()["launchers"]["windows-x64"]
        assert windows_receipt["submitted"] and state()["launchers"]["linux-x64"]["submitted"]
        status = ["release", "accept", "--no-promote", "--expected-release", TRACK_NAME + "windows-x64",
                  "--source", "/dt/store/ftp-inbox/" + windows_receipt["folder"]]
        assert "게시 완료: " + TRACK_NAME + "windows-x64" in server(
            *status, "--approved-sidecar", digest(windows), "--check-published")
        bad_digest = subprocess.run([SERVER, *status, "--approved-sidecar", "0" * 64, "--check-published",
                                     "--config", "/dt/config/server.json"], stdout=subprocess.PIPE,
                                    stderr=subprocess.PIPE)
        assert bad_digest.returncode == 1
        jobs = job_ids()

        fail_step(8, "등록 PC 런처 권한", injected("grant"), approve)
        assert job_ids() == jobs, "Resume duplicated an intake job"
        preview = json.loads(server("client", "add-launcher-track", "--plan-json"))
        bad_plan = subprocess.run([SERVER, "client", "add-launcher-track", "--confirm", "0" * 64,
                                   "--config", "/dt/config/server.json"], stdout=subprocess.PIPE,
                                  stderr=subprocess.PIPE)
        assert bad_plan.returncode == 1 and preview["count"] == 1
        assert json.loads(server("client", "add-launcher-track", "--plan-json")) == preview

        fail_step(9, "반영 결과", injected("summary"), approve)
        second_preview = json.loads(server("client", "add-launcher-track", "--plan-json"))
        assert second_preview["count"] == 0 and state()["pc_result"] == [
            {"clientId": "site-fixture-pc", "status": "이미 있음"}]
        output = terminal_run(entry, approve, True)
        assert transition in output and state()["completed"] == 9
        assert "✅ 반영 후 확인 · " in output and "100%" in output
        if has_cleanup:
            key_path = Path(state()["key_proof"]["file"])
            assert output.strip().splitlines()[-1] == "키 백업 파일 · " + str(key_path)
            assert "서버 밖의 승인된 저장소" in output
            old_cleanup = Path(state()["cleanup_backup"])
            assert str(old_cleanup) in output and old_cleanup.read_text(encoding="ascii") == "synthetic user script\n"
            assert os.access(str(bin_dir / "uedt-clean-logs"), os.X_OK)
            assert len(list(home.glob("uedt-server-paths.fixture*.log"))) == 23
            assert not list((home / "uedt-update-logs/checks").glob("uedt-server-paths.fixture*.log"))
            assert key_path.is_file() and approved.is_file() and state_file.is_file()
            print("PASS 적용 중 로그 도구 설치와 백업, 기존 점검 로그 보존, 키 백업 안내")
        assert job_ids() == jobs, "Completed run duplicated an intake job"
        check_overview_guide()
        saved = state_file.read_bytes()
        refreshed = terminal_run(entry, [], True)
        assert "✅ 반영 결과" in refreshed and state_file.read_bytes() == saved
        if b"--service-check" in site.read_bytes():
            unit = "ue-dt-distribution.service"
            dropin = home / ".config/systemd/user" / (unit + ".d")
            dropin.mkdir(exist_ok=True)
            override = dropin / "99-site-stale-process-fixture.conf"
            systemctl = ["systemctl", "--user"]
            try:
                with override.open("x", encoding="ascii") as stream:
                    stream.write("[Service]\nExecStart=\nExecStart={}/server-linux-x64/UeDtLauncher.DistributionServer"
                                 " serve --config /dt/config/server.json\n".format(previous))
                subprocess.check_call(systemctl + ["daemon-reload"])
                subprocess.check_call(systemctl + ["restart", unit])
                for _ in range(40):
                    try:
                        code = subprocess.check_output(["curl", "--noproxy", "*", "-s", "-o", "/dev/null",
                                                        "-w", "%{http_code}", "http://127.0.0.1:18500/api/v1/catalog"])
                        if code == b"401":
                            break
                    except subprocess.CalledProcessError:
                        pass
                    time.sleep(.25)
                else:
                    raise AssertionError("Previous server never answered Catalog")
                assert os.readlink("/dt/publish/dt-current") == state()["candidate"]
                stale = terminal_run(entry, [], False)
                assert "실행 중인 서비스와 활성 게시본" in stale and "✅ 반영 결과" not in stale
                assert state_file.read_bytes() == saved
            finally:
                override.unlink()
                subprocess.check_call(systemctl + ["daemon-reload"])
                subprocess.check_call(systemctl + ["restart", unit])
            print("PASS 401을 반환하는 이전 서비스와 새 활성 링크가 함께 있을 때 완료 재조회 차단")
        final_policy = policy_path.read_bytes()
        policy["clients"][0]["grants"] = []
        policy_path.write_text(json.dumps(policy), encoding="utf-8")
        assert "현재 런처 권장판 또는 등록 PC 권한이 다릅니다." in terminal_run(entry, [], False)
        assert state_file.read_bytes() == saved
        policy_path.write_bytes(final_policy)
        print("PASS 완료 상태 재조회와 실제 PC 권한 변경 검출")
        verify_rollback(output, state, previous)
        check_password_logs()
        print("PASS 성공·실패를 포함한 단계 로그 전체에서 암호 미검출")


if __name__ == "__main__":
    os.umask(0o077)
    if sys.argv[1] == "inject":
        inject(Path(sys.argv[2]), sys.argv[3], sys.argv[4:])
    elif sys.argv[1] == "interrupt-setup":
        setup = Path(sys.argv[2])
        sys.argv = [str(setup), *sys.argv[3:]]
        sys.path.insert(0, str(setup.parent))
        module = runpy.run_path(str(setup))
        tx = module["Transaction"]
        link = tx.link

        def abandon(self, path, target):
            link(self, path, target)
            if path == module["CURRENT"]:
                os._exit(44)

        tx.link = abandon
        raise SystemExit(module["main"]())
    else:
        main(Path(sys.argv[1]), Path(sys.argv[2]))
