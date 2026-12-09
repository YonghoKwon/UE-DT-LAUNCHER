#!/usr/bin/env python3
"""Run from a dt-setup Rocky 8.4 test after installing and verifying nginx."""

import errno
import fcntl
import hashlib
import json
import os
from pathlib import Path
import pty
import pwd
import select
import shutil
import signal
import stat
import subprocess
import sys
import tempfile
import time
import zipfile


KEYS = Path("/dt/keys")
SIGNING = KEYS / "signing.pem"
PUBLIC = KEYS / "release-public.pem"
SETTINGS = Path("/dt/config/server.json")
ACTIVE = Path("/dt/publish/dt-current")
SERVER = ACTIVE / "server-linux-x64/UeDtLauncher.DistributionServer"
LAUNCHER = ACTIVE / "linux-x64/UeDtLauncher"
PASSWORD = os.urandom(24).hex().encode("ascii")
WRONG = os.urandom(24).hex().encode("ascii")
PLAINTEXT = (b"-----BEGIN PRIVATE KEY-----", b"-----BEGIN EC PRIVATE KEY-----")


def run(*args, **kwargs):
    result = subprocess.run([str(arg) for arg in args], stdout=subprocess.PIPE,
                            stderr=subprocess.STDOUT, timeout=90, **kwargs)
    if result.returncode:
        assert not any(secret in result.stdout for secret in (PASSWORD, WRONG) + PLAINTEXT), "Secret in subprocess output"
        raise AssertionError("{} exited {}: {}".format(Path(args[0]).name, result.returncode,
                                                       result.stdout.decode("utf-8", "replace")))
    return result.stdout


def server(*args):
    return run(SERVER, *args, "--config", SETTINGS)


def key_command(setup, *args, prompts=(), expected=None, before_input=None):
    arguments = [str(setup)] + [str(arg) for arg in args]
    pid, terminal = pty.fork()
    if pid == 0:
        os.execv(arguments[0], arguments)
    transcript = bytearray()
    pending = list(prompts)
    offset = 0
    deadline = time.monotonic() + 20
    try:
        while True:
            remaining = deadline - time.monotonic()
            if remaining <= 0 or not select.select([terminal], [], [], remaining)[0]:
                raise RuntimeError("Timed out waiting for {}".format(args[0]))
            try:
                block = os.read(terminal, 4096)
            except OSError as error:
                if error.errno != errno.EIO:
                    raise
                break
            if not block:
                break
            transcript.extend(block)
            if pending:
                prompt, value = pending[0]
                index = transcript.find(prompt, offset)
                if index >= 0:
                    if before_input is not None:
                        before_input()
                        before_input = None
                    os.write(terminal, value + b"\n")
                    offset = index + len(prompt)
                    pending.pop(0)
    except BaseException:
        os.kill(pid, signal.SIGKILL)
        raise
    finally:
        os.close(terminal)
        _, status = os.waitpid(pid, 0)
    assert not pending, "The command did not prompt as expected"
    assert not any(secret in transcript for secret in (PASSWORD, WRONG) + PLAINTEXT), "Secret in TTY output"
    assert os.WIFEXITED(status) and os.WEXITSTATUS(status) == (1 if expected else 0), bytes(transcript)
    if expected:
        assert expected in transcript, bytes(transcript)
        for line in bytes(transcript).splitlines():
            if line.startswith("로그: ".encode("utf-8")) and line.endswith(b".share.log"):
                share = Path(line.decode("utf-8")[4:])
                raw = share.with_name(share.name[:-len(".share.log")])
                for path in (raw, share):
                    content = path.read_bytes()
                    assert not any(secret in content for secret in (PASSWORD, WRONG) + PLAINTEXT), "Secret in key command log"
    return bytes(transcript)


def inventory():
    return {str(path.relative_to(KEYS)): (path.stat().st_mode, path.stat().st_uid, path.read_bytes())
            for path in KEYS.rglob("*") if path.is_file()}


def prepare_client(work, settings):
    config = work / "client.json"
    enrollment = work / "pc-public.json"
    policy_path = Path(settings["policyPath"])
    policy = json.loads(policy_path.read_text())
    assert policy == {"clients": []}, "Expected a fresh fixture policy"
    policy["clients"].append({"id": "key-recovery-pc", "addresses": ["127.0.0.0/8"], "grants": [
        {"projectId": "key-recovery", "environment": "prod", "channel": "stable", "versions": []}]})
    policy_path.write_text(json.dumps(policy))
    run(LAUNCHER, "credential", "keygen", "--name", "key-recovery-pc", "--key-id", "key-recovery-pc",
        "--public-out", enrollment, "--storage", "portable")
    server("client-key", "add", "--client", "key-recovery-pc", "--public-key", enrollment)
    upload = Path(settings["root"]) / "incoming/key-recovery"
    upload.mkdir()
    archive = upload / "Linux.zip"
    with zipfile.ZipFile(str(archive), "w") as package:
        package.writestr("game.sh", "#!/bin/sh\nexit 0\n")
    run(LAUNCHER, "release-metadata", "--zip", archive, "--project-id", "key-recovery", "--version", "1.0.0",
        "--platform", "linux-x64", "--entry-point", "game.sh", "--output", upload / "release.json")
    job = json.loads(server("ingest", upload).decode("utf-8"))
    assert job["state"] == "pending"
    server("approve", job["id"])
    track = ("--project-id", "key-recovery", "--environment", "prod", "--channel", "stable", "--platform", "linux-x64")
    revision = json.loads(server("promotion", "inspect", *track).decode("utf-8"))["revision"]
    server("promote", *track, "--version", "1.0.0", "--expected-revision", revision, "--reason", "Recovery fixture")
    run(LAUNCHER, "sample-config", "--server-url", settings["publicUrl"], "--project-id", "key-recovery",
        "--profile", "developer", "--platform", "linux-x64", "--deployment-mode", "portable",
        "--credential-name", "key-recovery-pc", "--signing-key-id", settings["signingKeyId"], "--public-key", PUBLIC,
        "--output", config)
    return config


def prove_client(config, work, label):
    client = json.loads(config.read_text())
    app = work / (label + "-app")
    client.update(versionPolicy="exact", requestedVersion="1.0.0", installDir=str(app),
                  portableShortInstallRoot=str(app),
                  stateRootDir=str(work / (label + "-state")))
    config.write_text(json.dumps(client))
    run(LAUNCHER, "run", "--config", config, "--no-launch")
    assert len(list(app.rglob("game.sh"))) == 1


def prove_start_is_fenced(executable):
    # Execute the real server entry point during the passphrase prompt, after the
    # restore has acquired the exclusive lock and before any key can be published.
    with Path("/dt/store/.maintenance.lock").open("rb") as lock:
        try:
            fcntl.flock(lock, fcntl.LOCK_SH | fcntl.LOCK_NB)
        except BlockingIOError:
            pass
        else:
            raise AssertionError("Restore did not hold the server maintenance fence")
    process = subprocess.run([str(executable), "serve", "--config", str(SETTINGS)], stdout=subprocess.PIPE,
                             stderr=subprocess.STDOUT, timeout=10)
    assert process.returncode == 1
    assert not run("ss", "-H", "-ltn", "sport = :18500")
    assert not SIGNING.exists()


def main(setup, boot):
    assert pwd.getpwuid(os.getuid()).pw_name == "uedt-fixture"
    assert boot in ("cron", "systemd")
    assert Path("/.dockerenv").exists(), "Fixture only"
    os.umask(0o077)
    print(run("python3", "--version").decode().strip())
    print(run("openssl", "version").decode().strip())
    settings = json.loads(SETTINGS.read_text())
    assert settings["publicUrl"] == "http://updates.test" and settings["root"] == "/dt/store", "Fixture only"
    enter = b"Backup passphrase: "
    repeat = b"Repeat backup passphrase: "
    with tempfile.TemporaryDirectory(prefix="dt-key-recovery-") as temporary:
        work = Path(temporary)
        client_data = work / "client-data"
        client_data.mkdir()
        os.environ["XDG_DATA_HOME"] = str(client_data)
        config = prepare_client(work, settings)
        prove_client(config, work, "before")
        released = {p: (p.stat().st_size, hashlib.sha256(p.read_bytes()).hexdigest())
                    for p in Path(settings["root"]).rglob("manifest.json*") if p.is_file()}
        assert {p.name for p in released} >= {"manifest.json", "manifest.json.sig"}

        no_tty = subprocess.run([str(setup), "key-backup", "--output", str(work / "no-tty.pem")],
                                stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                                start_new_session=True, timeout=20)
        assert no_tty.returncode == 1 and b"interactive terminal" in no_tty.stdout
        key_command(setup, "key-backup", "--output", work / "mismatch.pem",
                    prompts=((enter, PASSWORD), (repeat, WRONG)), expected=b"Passphrases differ")
        assert not list(work.glob("*.pem"))

        report = key_command(setup, "key-backup", "--output", work / "backup.pem",
                             prompts=((enter, PASSWORD), (repeat, PASSWORD)))
        backup, = work.glob("backup-*.pem")
        encrypted = backup.read_bytes()
        der = run("openssl", "pkey", "-pubin", "-in", PUBLIC, "-outform", "DER")
        fingerprint = hashlib.sha256(der).hexdigest()
        assert "-{}-".format(settings["signingKeyId"]) in backup.name and backup.stem.endswith(fingerprint[:12])
        assert hashlib.sha256(encrypted).hexdigest().encode("ascii") in report and fingerprint.encode("ascii") in report
        assert stat.S_IMODE(backup.stat().st_mode) == 0o600
        assert encrypted.startswith(b"-----BEGIN ENCRYPTED PRIVATE KEY-----")
        assert not any(header in encrypted for header in PLAINTEXT)
        timestamp = int(time.time())
        collisions = []
        for second in range(timestamp - 1, timestamp + 21):
            date = time.strftime("%Y%m%dT%H%M%SZ", time.gmtime(second))
            path = work / "collision-{}-{}-{}.pem".format(settings["signingKeyId"], date, fingerprint[:12])
            path.write_bytes(encrypted)
            collisions.append(path)
        key_command(setup, "key-backup", "--output", work / "collision.pem",
                    prompts=((enter, PASSWORD), (repeat, PASSWORD)), expected=b"File exists")
        assert sorted(work.glob("collision-*.pem")) == sorted(collisions)
        assert all(path.read_bytes() == encrypted for path in collisions)
        print("PASS G1 backup mode, format, filename and digests")

        baseline = inventory()
        key_command(setup, "key-verify", "--backup", backup, prompts=((enter, PASSWORD),))
        key_command(setup, "key-restore", "--backup", backup, "--confirm", expected=b"before restoring")
        assert inventory() == baseline
        if boot == "systemd":
            run("systemctl", "--user", "stop", "ue-dt-distribution.service")
        else:
            run(sys.executable, "-B", "/dt/tools/dt-setup-cron.py", "stop")

        other = work / "other.pem"
        other.write_bytes(run("openssl", "genpkey", "-algorithm", "EC", "-pkeyopt", "ec_paramgen_curve:P-256",
                              "-aes-256-cbc", "-pass", "stdin", input=PASSWORD + b"\n"))
        corrupt = work / "corrupt.pem"
        corrupt.write_bytes(b"-----BEGIN ENCRYPTED PRIVATE KEY-----\nYmFk\n-----END ENCRYPTED PRIVATE KEY-----\n")
        for candidate, secret, error in ((backup, WRONG, b"OpenSSL pkcs8 failed"),
                                         (other, PASSWORD, b"differs from"),
                                         (corrupt, PASSWORD, b"OpenSSL pkcs8 failed")):
            key_command(setup, "key-restore", "--backup", candidate, "--confirm",
                        prompts=((enter, secret),), expected=error)
            assert inventory() == baseline
        print("PASS G3 four rejected restores left key inventory hashes unchanged ({})".format(boot))

        original = SIGNING.stat()
        key_command(setup, "key-restore", "--backup", backup, "--confirm", prompts=((enter, PASSWORD),))
        assert inventory() == baseline and SIGNING.stat().st_ino == original.st_ino
        SIGNING.unlink()
        missing = inventory()
        key_command(setup, "key-restore", "--backup", backup, prompts=((enter, PASSWORD),))
        assert inventory() == missing
        foreign = run("openssl", "pkcs8", "-in", other, "-passin", "stdin", input=PASSWORD + b"\n")
        SIGNING.write_bytes(foreign)
        SIGNING.chmod(0o400)
        foreign_inventory = inventory()
        key_command(setup, "key-restore", "--backup", backup, "--confirm", prompts=((enter, PASSWORD),),
                    expected=b"differs from")
        assert inventory() == foreign_inventory
        SIGNING.unlink()
        # A rejected CLI command may write a diagnostic beside its executable.
        # Use an identical disposable copy so the installed publish stays immutable.
        probe = work / "startup-probe"
        shutil.copytree(str(SERVER.parent), str(probe))
        key_command(setup, "key-restore", "--backup", backup, "--confirm", prompts=((enter, PASSWORD),),
                    before_input=lambda: prove_start_is_fenced(probe / SERVER.name))
        print("PASS foreign existing key preserved and concurrent server startup fenced")
        assert stat.S_IMODE(SIGNING.stat().st_mode) == 0o400
        assert run("openssl", "pkey", "-in", SIGNING, "-pubout", "-outform", "DER") == der
        assert {name: value for name, value in inventory().items() if name != SIGNING.name} == missing
        run(setup, "install")
        print(run(setup, "verify").decode("utf-8").strip())
        prove_client(config, work, "after")
        for path, (size, sha) in released.items():
            assert path.stat().st_size == size and hashlib.sha256(path.read_bytes()).hexdigest() == sha
        print("PASS G2 restored key, verified service, existing PC and original signed Manifest ({})".format(boot))

        credential, = client_data.rglob("key-recovery-pc.keycred")
        assert stat.S_IMODE(credential.stat().st_mode) == 0o600
        assert not list(Path(tempfile.gettempdir()).glob("dt-setup-key-proof-*")), "Key proof left temporary files"
        control = Path("/dt/.dt-setup")
        for path in list(work.rglob("*")) + list(KEYS.rglob("*")) + list(control.rglob("*")) + [
                Path.home() / ".bash_history"]:
            probe_payload = path.parent == probe and (SERVER.parent / path.name).is_file()
            if path.is_file() and path not in (SIGNING, credential) and not probe_payload:
                data = path.read_bytes()
                assert not any(secret in data for secret in (PASSWORD, WRONG) + PLAINTEXT), str(path)
        if boot == "systemd":
            log = run("journalctl", "--no-pager", "_SYSTEMD_USER_UNIT=ue-dt-distribution.service")
            assert b"-- No entries --" not in log
            assert not any(secret in log for secret in (PASSWORD, WRONG) + PLAINTEXT)
        print("PASS G4 no signing PEM or passphrase in fixture residue, TTY capture, service log or shell history")


if __name__ == "__main__":
    main(Path(sys.argv[1]), sys.argv[2])
