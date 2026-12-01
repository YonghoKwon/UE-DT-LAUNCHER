#!/usr/bin/env python3
"""Exercise the installer with a published Linux launcher under a normal account."""

from ci_text import configure_console
configure_console()

import argparse
from contextlib import contextmanager
import fcntl
import gzip
import hashlib
import io
import json
from pathlib import Path
import os
import re
import shutil
import shlex
import signal
import subprocess
import sys
import tarfile
import tempfile


REPO = Path(__file__).resolve().parents[1]
NAME = "UeDtLauncher"
INSTALLER = str(REPO / "scripts/install-linux-portable.py")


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


def run(command, directory, expected=0):
    home = directory / "home"
    home.mkdir(exist_ok=True)
    env = dict(os.environ, HOME=str(home), DOTNET_BUNDLE_EXTRACT_BASE_DIR=str(home / "bundle"),
               PYTHONIOENCODING="ascii:strict")
    proc = subprocess.run(command, cwd=str(directory), env=env, stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=180)
    stdout = proc.stdout.decode("utf-8")
    stderr = proc.stderr.decode("utf-8")
    assert proc.returncode == expected, (proc.returncode, stdout, stderr)
    return stdout + stderr


def test(launcher, old_launcher, root, archive=None):
    if archive is None:
        archive = root / "approved.tar.gz"
        with write_tar(archive) as bundle:
            bundle.add(str(launcher), arcname=NAME)
    else:
        sidecar = Path(str(archive) + ".sha256").read_text(encoding="ascii").split()
        assert sidecar == [sha256(archive), archive.name]
    approved_sha = sha256(archive)
    install = root / "launcher with spaces"
    pc = root / "test-pc"
    pc.mkdir()
    config = pc / "launcher.config.json"
    installed = install / NAME

    def invoke(bundle=archive, digest=approved_sha, destination=install, expected=0, settings=config, wrapper=None, permission=None):
        prefix = [sys.executable, INSTALLER] if wrapper is None else [sys.executable, "-c", wrapper, INSTALLER]
        args = ["--archive", str(bundle), "--sha256", digest, "--install-dir", str(destination), "--config", str(settings)]
        if permission is not None:
            args.append(permission)
        return run(prefix + args, root, expected)

    assert "SHA-256" in invoke(digest="0" * 64, expected=1)
    assert not install.exists() and not config.exists()
    first = invoke()
    next_step = next(line.split(": ", 1)[1] for line in first.splitlines() if line.startswith("등록 전 PC: "))
    assert "--profile" not in next_step and "4294967296" in first
    run(shlex.split(next_step), root)
    assert (root / "enrollment/lab-pc01.enroll.json").is_file()
    assert os.access(str(installed), os.X_OK)
    assert sha256(installed) == sha256(launcher)
    assert not config.exists() and not (install / (NAME + ".previous")).exists()
    assert not (install / "launcher-versions").exists() and not (install / "launcher-update-state").exists()
    build_info = json.loads(run([str(installed), "--build-info"], root))
    assert set(build_info) == {"version", "edition", "platform"}
    assert build_info["platform"] == "linux-x64"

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


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--launcher", type=Path, required=True)
    parser.add_argument("--legacy-launcher", type=Path)
    parser.add_argument("--archive", type=Path)
    args = parser.parse_args()
    assert os.geteuid() != 0, "Run the proof as a normal Linux account"
    with tempfile.TemporaryDirectory(prefix="uedt-portable-proof-") as root:
        test(args.launcher.resolve(strict=True), args.legacy_launcher.resolve(strict=True) if args.legacy_launcher else None,
             Path(root), args.archive.resolve(strict=True) if args.archive else None)
    print("PASS: published Linux bootstrap, atomic replacement, config/cache preservation, archive and lock refusals")


if __name__ == "__main__":
    main()
