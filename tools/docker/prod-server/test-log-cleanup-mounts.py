#!/usr/bin/env python3
"""Run in an isolated Rocky container with mount capability and a published launcher."""

import os
import pwd
from pathlib import Path
import subprocess
import sys
import tempfile
import time


def mount_case(root, source, proof, launcher):
    alias = root / "alias"
    alias.mkdir()
    alias.chmod(0o755)
    source.mkdir(mode=0o755)
    logs = source / "config" / "logs"
    logs.mkdir(mode=0o700, parents=True)
    for directory in (source, source / "config", logs):
        os.chown(str(directory), proof.pw_uid, proof.pw_gid)
    (source / "config" / "launcher.json").write_text("{}", encoding="utf8")
    paths = [logs / ("launcher-2000010{}.log".format(index)) for index in (1, 2)]
    for index, path in enumerate(paths):
        path.write_text("protected", encoding="utf8")
        os.chown(str(path), proof.pw_uid, proof.pw_gid)
        stamp = time.time() - (5 + index) * 86400
        os.utime(str(path), (stamp, stamp))
    subprocess.check_call(["mount", "--bind", str(source), str(alias)])
    try:
        subprocess.check_call(["runuser", "-u", proof.pw_name, "--", "test", "-r",
                               str(alias / "config" / "logs" / paths[0].name)])
        result = subprocess.run(["runuser", "-u", proof.pw_name, "--", launcher, "log", "clean",
                                 "--config", str(alias / "config" / "launcher.json"), "--keep", "1", "--yes"],
                                stdout=subprocess.PIPE, stderr=subprocess.PIPE, universal_newlines=True, timeout=30)
        assert result.returncode == 0 and "removed=0" in result.stdout, (result.stdout, result.stderr)
        assert "바인드 마운트" in result.stderr, result.stderr
        assert all(path.read_text(encoding="utf8") == "protected" for path in paths)
        print("PASS ancestor bind mount preserved logs (same device: {})".format(alias.stat().st_dev == root.stat().st_dev))
    finally:
        subprocess.check_call(["umount", str(alias)])
        alias.rmdir()


def main():
    assert os.geteuid() == 0
    user = pwd.getpwnam(sys.argv[1])
    with tempfile.TemporaryDirectory(prefix="uedt-mount-test-") as root_name:
        root = Path(root_name)
        root.chmod(0o755)
        mount_case(root, root / "same-device", user, sys.argv[2])
        with tempfile.TemporaryDirectory(prefix="uedt-mount-test-", dir="/dev/shm") as other_device:
            other = Path(other_device)
            other.chmod(0o755)
            assert root.stat().st_dev != other.stat().st_dev
            mount_case(root, other / "other-device", user, sys.argv[2])


if __name__ == "__main__":
    main()
