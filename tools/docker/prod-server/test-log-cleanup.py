#!/usr/bin/env python3
"""Exercise both published log cleaners as a nonroot Rocky operator."""

import errno
import fcntl
import hashlib
import json
import os
import pty
import re
import select
import subprocess
import sys
import time
from pathlib import Path


def old_file(path, body=b"log\n", days=5):
    path.parent.mkdir(mode=0o700, parents=True, exist_ok=True)
    path.write_bytes(body)
    stamp = time.time() - 86400 * days
    os.utime(str(path), (stamp, stamp))
    return path


def confirm(command, answer, before_answer=lambda: None):
    terminal, slave = pty.openpty()
    process = subprocess.Popen(command, stdin=slave, stdout=slave, stderr=slave)
    os.close(slave)
    output = bytearray()
    sent = False
    deadline = time.monotonic() + 20
    try:
        while time.monotonic() < deadline:
            if not select.select([terminal], [], [], 0.5)[0]:
                if process.poll() is not None:
                    break
                continue
            try:
                chunk = os.read(terminal, 16384)
            except OSError as error:
                if error.errno == errno.EIO:
                    break
                raise
            if not chunk:
                break
            output.extend(chunk)
            if not sent and b"[y/N]" in output:
                before_answer()
                os.write(terminal, answer + b"\n")
                sent = True
        text = output.decode("utf8")
        assert process.wait(timeout=3) == 0 and sent and "OK removed=" in text, text
        return text
    finally:
        os.close(terminal)
        if process.poll() is None:
            process.kill()
            process.wait()


def unattended(command, yes):
    result = subprocess.run(command + (["--yes"] if yes else []), stdin=subprocess.DEVNULL,
                            stdout=subprocess.PIPE, stderr=subprocess.PIPE, universal_newlines=True, timeout=20)
    assert len(result.stdout.splitlines()) == 1, result.stdout
    assert result.returncode == (0 if yes else 2), (result.stdout, result.stderr)
    assert result.stdout.startswith("OK removed=" if yes else "FAIL reason=terminal-required "), result.stdout
    return result.stdout


def exercise(command, older, newest, occupied, swapped, link, protected):
    executable = [sys.executable, "-c", "import sys,time; f=open(sys.argv[1],'ab'); print('ready',flush=True); time.sleep(45)"]
    with subprocess.Popen(executable + [str(occupied)], stdout=subprocess.PIPE) as writer:
        try:
            assert writer.stdout.readline() == b"ready\n"
            preserved = {path: path.read_bytes() for path in protected}
            assert link.is_symlink()
            assert "removed=0" in confirm(command, b"n")
            assert older.is_file()
            unattended(command, False)
            assert older.is_file()

            def replace():
                swapped.rename(swapped.with_suffix(".backup"))
                old_file(swapped, b"replacement\n", days=13)

            result = confirm(command, b"y", replace)
            assert not older.exists(), result
            assert swapped.read_bytes() == b"replacement\n" and occupied.is_file() and newest.is_file(), result
            assert link.is_symlink()
            assert all(path.read_bytes() == contents for path, contents in preserved.items())
            result = unattended(command, True)
            assert re.search(r"removed=[1-9][0-9]* ", result), result
            assert not swapped.exists() and occupied.is_file() and newest.is_file(), result
            assert all(path.read_bytes() == contents for path, contents in preserved.items())
        finally:
            writer.terminate()
    print("PASS {}: PTY decline/confirm, non-TTY rejection, --yes, active writer, link, replacement and protected data".format(command[0]))


def check_lock_retry(server, home, directory):
    old = old_file(directory / "uedt-overview.lockretry.log", days=20)
    lock = os.open(str(home), os.O_RDONLY | os.O_DIRECTORY)
    try:
        fcntl.flock(lock, fcntl.LOCK_EX)
        assert "removed=0" in confirm(server, b"n")
        assert old.exists()
        with subprocess.Popen(server + ["--yes"], stdin=subprocess.DEVNULL, stdout=subprocess.PIPE,
                              stderr=subprocess.PIPE, universal_newlines=True) as apply:
            time.sleep(0.5)
            assert apply.poll() is None and old.exists()
            fcntl.flock(lock, fcntl.LOCK_UN)
            output, errors = apply.communicate(timeout=10)
            assert apply.returncode == 0 and "removed=2" in output and not old.exists(), (output, errors)
    finally:
        os.close(lock)
    print("PASS preview ignores the apply lock; approved cleanup waited for and acquired the lock")


def check_service_state(launcher, home):
    root = home / "service-proof"
    legacy = old_file(root / "logs" / "launcher-20000101.log", b"legacy state", days=45)
    expired = old_file(root / "logs" / "launcher-20000102.log", b"expired", days=44)
    normalized = old_file(root / ".state" / "proof" / "linux-x64" / "install-state.json", b"normalized state")
    config = root / "launcher.json"
    config.write_text(json.dumps({"projectId": "proof", "installStatePath": "logs/launcher-20000101.log",
                                  "serviceMode": {"healthCheckUrl": "invalid-before-network"}}), encoding="utf8")
    result = subprocess.run([launcher, "service", "--once", "--config", str(config)],
                            stdout=subprocess.PIPE, stderr=subprocess.PIPE, universal_newlines=True, timeout=20)
    assert result.returncode == 1 and "serviceMode.healthCheckUrl" in result.stdout, result
    assert legacy.read_bytes() == b"legacy state" and normalized.read_bytes() == b"normalized state"
    assert not expired.exists()
    print("PASS resolved service configuration preserves legacy and current install state and prunes ordinary expired logs")


def main():
    assert os.getuid() != 0
    home = Path.home()
    workspace = home / "proof"
    workspace.mkdir(mode=0o700)
    server_config = workspace / "server.json"
    server_config.write_text('{"root":"' + str(workspace / "store") + '"}', encoding="utf8")
    launcher_config = workspace / "launcher.config.json"
    launcher_config.write_text('{"logDir":"logs","targetPlatform":"linux-x64"}', encoding="utf8")

    checks = home / "uedt-update-logs" / "checks"
    pattern = "uedt-overview.fixture{}.log"
    files = [old_file(checks / pattern.format(i), days=i + 2) for i in range(5)]
    files[4].unlink()
    audit = old_file(workspace / "store" / "audit.jsonl", b"audit\n")
    files[4].symlink_to(audit)
    state = old_file(home / "uedt-update-logs" / "release-1.2.3" / "state.json", b'{"completed":4}')
    retained_step = old_file(state.parent / "step-12345678.log")
    key = old_file(home / "uedt-bundle" / "release-1.2.3" / "key.backup", b"key\n")
    orphan = home / ".uedt-site-preview-12345678"
    binary = old_file(orphan / "ue-dt-server-rhel84" / "candidate.bin")
    for directory in (binary.parent, orphan):
        stamp = time.time() - 86400 * 5
        os.utime(str(directory), (stamp, stamp))
    approved = home / ".uedt-site-preview-22345678"
    bundle = approved / "ue-dt-server-rhel84"
    names = ("dt-setup.sh", "update-site.py", "server-linux-x64/UeDtLauncher.DistributionServer", "linux-x64/UeDtLauncher")
    manifest = "".join("{}  {}\n".format(hashlib.sha256(old_file(bundle / name).read_bytes()).hexdigest(), name)
                       for name in names).encode("ascii")
    old_file(bundle / "SHA256SUMS", manifest)
    candidate = hashlib.sha256(manifest).hexdigest()
    approved_state = old_file(home / "uedt-update-logs" / "release-1.2.4" / "state.json",
                              json.dumps({"completed": 9, "version": "1.2.4",
                                          "candidate": "/dt/publish/dt-versions/release-" + candidate,
                                          "previous": "/dt/publish/dt-versions/release-" + "a" * 64}).encode("utf8"))
    extra_root = home / ".uedt-site-preview-32345678"
    extra_bundle = extra_root / bundle.name
    for name in names:
        old_file(extra_bundle / name)
    old_file(extra_bundle / "SHA256SUMS", manifest)
    extra = old_file(extra_bundle / "Saved" / "Logs" / "key.backup", b"operator backup")
    for root in (approved, extra_root):
        for directory in [root] + [path for path in root.rglob("*") if path.is_dir()]:
            stamp = time.time() - 86400 * 5
            os.utime(str(directory), (stamp, stamp))
    server = [sys.argv[1], "log", "clean", "--config", str(server_config), "--keep", "1"]
    exercise(server, files[1], files[0], files[2], files[3], files[4],
             [audit, state, retained_step, key, binary, approved_state, extra, extra_bundle / names[0]])
    check_lock_retry(server, home, checks)
    assert not approved.exists()
    assert orphan.exists() and extra_root.exists()
    print("PASS preview scratch: exact approved bundle deleted, unmatched or extra contents preserved")
    check_history = [old_file(home / ("uedt-server-paths.legacy{:02d}.log".format(index)), days=30 + index)
                     for index in range(21)]
    prepare = [old_file(home / (".uedt-tool-prepare.{:08d}.log".format(index)), days=60 + index)
               for index in range(21)]
    if len(sys.argv) == 4:
        compatibility = [sys.executable, sys.argv[3]]
        unattended(compatibility, True)
        assert sum(path.exists() for path in check_history) + sum(path.is_file() and not path.is_symlink() for path in files) == 20
        assert all(path.exists() for path in prepare)
        print("PASS compatibility entry point retains the newest 20 checks and limits itself to check logs")

    logs = workspace / "logs"
    files = [old_file(logs / ("launcher-2000010{}.log".format(i + 1)), days=i + 2) for i in range(5)]
    files[4].unlink()
    ue = old_file(workspace / "app" / "Saved" / "Logs" / "launcher-20000106.log", b"UE\n")
    files[4].symlink_to(ue)
    current = old_file(logs / ("launcher-" + time.strftime("%Y%m%d") + ".log"))
    unrelated = old_file(logs / "launcher-not-a-rotation.log")
    launcher = [sys.argv[2], "log", "clean", "--config", str(launcher_config), "--keep", "1"]
    exercise(launcher, files[1], files[0], files[2], files[3], files[4], [ue, current, unrelated])
    check_service_state(sys.argv[2], home)


if __name__ == "__main__":
    main()
