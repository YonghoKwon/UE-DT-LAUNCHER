#!/usr/bin/env python3
"""Verify the server bundle and package the Linux portable payload."""

from argparse import ArgumentParser
import hashlib
import json
from pathlib import Path
import re
import stat
import subprocess
import tarfile
import tempfile
import zipfile

from importlib import import_module

checksums = import_module("write-release-checksums")
REPO = Path(__file__).resolve().parents[1]
SERVER_ARCHIVE = "ue-dt-server-rhel84.tar.gz"
LINUX_ARCHIVE = "launcher-linux-x64.tar.gz"
LINUX_ZIP = "launcher-linux-x64.zip"
LINUX_SETUP_WRAPPER = "rollout-linux-step.sh"
LINUX_SETUP_FILES = ("operator-error.sh", "operator_error.py", "rollout-linux-install.py",
                     "install-linux-portable.py", LINUX_ARCHIVE + ".sha256")


def write_linux_setup_wrapper(package):
    manifest = "\n".join("{}  {}".format(hashlib.sha256(package.read(name)).hexdigest(), name)
                         for name in LINUX_SETUP_FILES).encode("ascii")
    script = (REPO / "scripts" / LINUX_SETUP_WRAPPER).read_bytes().replace(b"\r\n", b"\n")
    marker = b"__UEDT_LINUX_SETUP_CHECKSUMS__"
    if script.count(marker) != 1:
        raise ValueError("Expected one checksum manifest in the Linux setup wrapper.")
    package.writestr(LINUX_SETUP_WRAPPER, script.replace(marker, manifest))


def write_sidecar(path):
    (path.parent / (path.name + ".sha256")).write_bytes(
        "{}  {}\n".format(checksums.digest(path), path.name).encode("ascii"))


def audit_server(archive, directory):
    # The bundle builder produced this archive in the same private staging run.
    subprocess.run(["tar", "-xzf", str(archive), "-C", str(directory)], check=True)
    root = directory / "ue-dt-server-rhel84"
    subprocess.run(["sha256sum", "--strict", "--check", "--quiet", "SHA256SUMS"], cwd=root, check=True)
    abi = (root / "ABI.txt").read_text(encoding="ascii").strip()
    match = re.fullmatch(r"linux-x64 ELF=[1-9][0-9]* maxGLIBC=2\.([0-9]+)", abi)
    if not match or int(match[1]) > 28:
        raise ValueError("Expected linux-x64 ELF audit with GLIBC at most 2.28.")
    return abi


def pack_linux(stage, temporary, output):
    executable = stage / "publish/linux/UeDtLauncher"
    with executable.open("rb") as stream:
        if stream.read(4) != b"\x7fELF":
            raise ValueError("Expected a Linux portable ELF.")
    archive = temporary / LINUX_ARCHIVE
    with tarfile.TarFile.gzopen(str(archive), "w", format=tarfile.USTAR_FORMAT) as tar:
        member = tar.gettarinfo(executable, arcname=executable.name)
        member.uid = member.gid = 0
        member.uname = member.gname = "root"
        member.mode = 0o755
        with executable.open("rb") as stream:
            tar.addfile(member, stream)
    write_sidecar(archive)
    with zipfile.ZipFile(output, "x", compression=zipfile.ZIP_DEFLATED) as package:
        package.write(archive, archive.name)
        package.write(temporary / (archive.name + ".sha256"), archive.name + ".sha256")
        for name in ("install-linux-portable.py", "run-linux-portable.sh", "site_values.py",
                     "operator_error.py", "operator-error.sh", "uedt-update", "uedt-clean-logs",
                     "rollout-linux-install.py"):
            script = REPO / "scripts" / name
            info = zipfile.ZipInfo(name)
            info.create_system = 3
            info.external_attr = (stat.S_IFREG | (0o755 if name in ("uedt-update", "uedt-clean-logs") else 0o644)) << 16
            package.writestr(info, script.read_bytes().replace(b"\r\n", b"\n"))
        write_linux_setup_wrapper(package)
    with zipfile.ZipFile(output) as package:
        if package.testzip() is not None:
            raise ValueError("Linux portable ZIP failed CRC validation.")


def package_release(stage, version, commit, sdk, *, bundle_audit=audit_server):
    assets = stage / "assets"
    with tempfile.TemporaryDirectory(prefix="uedt-company-release-") as temp:
        audit = bundle_audit(assets / SERVER_ARCHIVE, Path(temp))
        pack_linux(stage, Path(temp), assets / LINUX_ZIP)
    for name in (SERVER_ARCHIVE, LINUX_ZIP):
        write_sidecar(assets / name)
    metadata = dict(version=version, sourceCommit=commit, dotnetSdk=sdk,
                    signing="unsigned", classification="UNSIGNED-DEVELOPMENT", serverAbi=audit)
    (assets / "BUILD-INFO.json").write_text(json.dumps(metadata, indent=2) + "\n", encoding="ascii")
    checksums.write_manifest(assets)


def main():
    parser = ArgumentParser(description=__doc__)
    parser.add_argument("staging_directory", type=Path)
    parser.add_argument("version")
    parser.add_argument("commit")
    parser.add_argument("sdk")
    args = parser.parse_args()
    package_release(args.staging_directory, args.version, args.commit, args.sdk)


if __name__ == "__main__":
    main()
