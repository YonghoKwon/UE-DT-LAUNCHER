#!/usr/bin/env python3
"""Exercise a published Linux launcher as an unprivileged user with umask 0002."""

import json
import os
import pty
import shutil
import stat
import subprocess
import sys
import tempfile
from pathlib import Path


def run(launcher, cwd, env, *args):
    return subprocess.run([str(launcher), *args], cwd=cwd, env=env,
                          text=True, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                          timeout=30)


def check_mode(path, expected):
    assert path.is_dir(), f"directory missing: {path}"
    actual = stat.S_IMODE(path.stat().st_mode)
    assert actual == expected, f"{path}: {actual:04o}, expected {expected:04o}"


def check_case(launcher, root, case):
    home = root / case
    first = home / "first"
    second = home / "second"
    for directory in (home, first, second):
        directory.mkdir(mode=0o700)
    env = dict(os.environ, HOME=str(home))
    env.pop("XDG_DATA_HOME", None)
    env.pop("UE_DT_AGENT_DATA_ROOT", None)
    data = home / ".local/share"
    if case == "absolute-xdg":
        data = home / "other/data"
        env["XDG_DATA_HOME"] = str(data)
    elif case == "relative-xdg":
        env["XDG_DATA_HOME"] = "relative"
    elif case == "existing-private":
        data.parent.mkdir(mode=0o700)
        data.mkdir(mode=0o700)

    if case == "doctor-first":
        config = home / "config"
        config.mkdir(mode=0o700)
        diagnosis = run(launcher, first, env, "doctor", "--summary",
                        "--config", str(config / "missing.json"))
        reports = list((data / "DT Launcher Diagnostics").glob("launcher-diagnostics-*.txt"))
        assert len(reports) == 1, diagnosis.stdout
        check_mode(data / "DT Launcher Diagnostics", 0o700)

    generated = run(launcher, first, env, "credential", "keygen", "--name", "probe",
                    "--key-id", "probe", "--storage", "portable",
                    "--public-out", str(home / "public.json"))
    assert generated.returncode == 0, generated.stdout
    status = run(launcher, second, env, "credential", "status",
                 "--name", "probe", "--storage", "portable")
    key = data / "UE-DT Launcher/credentials/probe.keycred"
    assert key.is_file(), f"expected {key}; actual key paths: {list(home.rglob('*.keycred'))}; {status.stdout}"
    assert status.returncode == 0, status.stdout
    assert stat.S_IMODE(key.stat().st_mode) == 0o600
    for directory in (data.parent, data, key.parent.parent, key.parent):
        check_mode(directory, 0o700)


def keygen(launcher, home, response=None):
    env = dict(os.environ, HOME=str(home), XDG_DATA_HOME=str(home / ".local/share"))
    env.pop("UE_DT_AGENT_DATA_ROOT", None)
    command = [str(launcher), "credential", "keygen", "--name", "probe",
               "--key-id", "probe", "--storage", "portable",
               "--public-out", str(home / "public.json")]
    if response is None:
        return run(launcher, home, env, *command[1:]), ""
    master, slave = pty.openpty()
    try:
        os.write(master, (response + "\n").encode())
        result = subprocess.run(command, cwd=home, env=env, stdin=slave, text=True,
                                stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=30)
        os.set_blocking(master, False)
        return result, os.read(master, 8192).decode()
    finally:
        os.close(slave)
        os.close(master)


def check_permissions(launcher, root):
    for mode, response, success in (
        (0o775, "y", True), (0o777, "y", True), (0o755, None, True), (0o700, None, True),
        (0o775, "n", False), (0o775, None, False), (0o2775, None, False), (0o1777, None, False),
    ):
        home = root / f"mode-{mode:o}-{response}"
        local = home / ".local"
        data = local / "share"
        data.mkdir(parents=True)
        home.chmod(0o700)
        local.chmod(0o755)
        data.chmod(mode)
        unrelated = data / "unrelated"
        unrelated.touch(mode=0o664)
        process, terminal = keygen(launcher, home, response)
        assert (process.returncode == 0) == success, (mode, response, process.stdout, terminal)
        if response is not None:
            assert terminal.count("계속하려면 y를 입력하세요") == 1, terminal
        if mode == 0o775 and not success:
            assert f"chmod go-w -- '{data}'" in process.stdout, process.stdout
        if mode & 0o7000:
            assert "chmod go-w -- " not in process.stdout, process.stdout
        check_mode(data, mode & ~0o022 if success else mode)
        check_mode(local, 0o755)
        assert stat.S_IMODE(unrelated.stat().st_mode) == 0o664
        print(f"PASS data mode {mode:04o}, response={response}, success={success}", flush=True)

    home = root / "linked-share"
    local = home / ".local"
    local.mkdir(parents=True)
    home.chmod(0o700)
    other = home / "other"
    other.mkdir(mode=0o700)
    (local / "share").symlink_to(other)
    process, _ = keygen(launcher, home)
    assert process.returncode != 0 and "chmod go-w -- " not in process.stdout, process.stdout
    assert list(other.iterdir()) == []
    print("PASS linked data directory refused", flush=True)


def check_legacy_hints(launcher, root):
    home = root / "legacy-hints"
    home.mkdir(mode=0o700)
    generated, _ = keygen(launcher, home)
    assert generated.returncode == 0, generated.stdout
    env = dict(os.environ, HOME=str(home), XDG_DATA_HOME=str(home / ".local/share"))
    env.pop("UE_DT_AGENT_DATA_ROOT", None)
    key = home / ".local/share/UE-DT Launcher/credentials/probe.keycred"
    original = key.read_bytes()
    config_dir, launch_dir, cwd = (home / name for name in ("config", "launcher", "cwd"))
    for directory in (config_dir, launch_dir, cwd):
        directory.mkdir(mode=0o700)
    installed = Path(shutil.copy2(launcher, launch_dir / "UeDtLauncher"))
    public = home / "publication.pem"
    public.write_text(json.loads((home / "public.json").read_text())["publicKeyPem"])
    config = config_dir / "launcher.config.json"
    config.write_text(json.dumps({
        "schemaVersion": 3, "deploymentMode": "portable", "distributionServerUrl": "http://127.0.0.1:1",
        "projectId": "demo-app", "clientProfile": "general", "environment": "prod",
        "channel": "stable", "versionPolicy": "latest", "targetPlatform": "linux-x64",
        "installDir": str(home / "app"), "stateRootDir": str(home / "state"), "logDir": str(home / "logs"),
        "requireSignedManifests": True,
        "security": {"authenticationMode": "request-signature-v1", "requireHttps": False,
                     "credentialName": "probe", "allowedDownloadHosts": ["127.0.0.1"],
                     "trustedSigningKeys": [{"keyId": "demo", "publicKeyPath": str(public)}]},
    }))
    config.chmod(0o600)
    for location in (cwd, launch_dir):
        parent = location / "UE-DT Launcher"
        parent.mkdir(mode=0o700)
        (parent / "credentials").mkdir(mode=0o700)
        legacy = parent / "credentials" / key.name
        key.rename(legacy)
        try:
            result = run(installed, cwd, env, "run", "--no-launch", "--config", str(config))
            assert result.returncode == 1 and "credential-missing" in result.stdout, result.stdout
            assert str(legacy) in result.stdout, result.stdout
            assert not key.exists() and legacy.read_bytes() == original
        finally:
            legacy.rename(key)
        print(f"PASS legacy key hint from {location.name}", flush=True)


def main():
    assert sys.platform == "linux" and os.geteuid() != 0
    launcher = Path(sys.argv[1]).resolve(strict=True)
    os.umask(0o002)
    failures = []
    with tempfile.TemporaryDirectory(prefix="uedt-data-home-") as directory:
        for case in ("absent", "existing-private", "absolute-xdg", "relative-xdg", "doctor-first"):
            try:
                check_case(launcher, Path(directory), case)
                print(f"PASS {case}", flush=True)
            except AssertionError as error:
                print(f"FAIL {case}: {error}", flush=True)
                failures.append(case)
        check_permissions(launcher, Path(directory))
        check_legacy_hints(launcher, Path(directory))
    return bool(failures)


if __name__ == "__main__":
    sys.exit(main())
