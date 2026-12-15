#!/usr/bin/env python3
"""Record a company release candidate and verify local or downloaded assets."""

import argparse
import hashlib
from importlib import import_module
import json
from pathlib import Path
import re
import stat
import sys
import tarfile
from tarfile import open as open_tar
import zipfile

from ci_text import configure_console
from stream_hash import sha256_stream


configure_console()
guide = import_module("render-company-rollout")
COMMIT = re.compile(r"[a-f0-9]{40}")
SHA256 = re.compile(r"[a-f0-9]{64}")


def regular_file(path):
    info = path.lstat()
    if not stat.S_ISREG(info.st_mode) or info.st_nlink != 1 or path.resolve(strict=True) != path:
        raise ValueError("Expected an unlinked regular file: " + path.name)
    return info.st_size


def entry(size, checksum):
    return {"size": size, "sha256": checksum}


def file_record(path):
    size = regular_file(path)
    with path.open("rb") as stream:
        return entry(size, sha256_stream(stream))


def directory_records(path):
    if path.resolve(strict=True) != path or not path.is_dir():
        raise ValueError("Expected an unlinked directory: " + path.name)
    return {p.name: file_record(p) for p in sorted(path.iterdir())}


def zip_record(package, name):
    members = [item for item in package.infolist() if item.filename == name]
    if len(members) != 1 or members[0].is_dir() or members[0].file_size <= 0:
        raise ValueError("Expected one executable ZIP member: " + name)
    with zipfile.Path(package, name).open("rb") as stream:
        return entry(members[0].file_size, sha256_stream(stream))


def tar_records(archive, accept):
    records = {}
    for member in archive:
        if accept(member.name) and not member.isdir():
            if not member.isfile() or member.name in records:
                raise ValueError("Unexpected TAR member: " + member.name)
            with archive.extractfile(member) as stream:
                records[member.name] = entry(member.size, sha256_stream(stream))
    return records


def internal_records(public, version):
    records = {}
    for platform, suffix in (("windows", ".exe"), ("linux", "")):
        name = "ue-dt-launcher-{}-{}-x64.zip".format(version, platform)
        with zipfile.ZipFile(public / name) as update:
            for executable in ("UeDtLauncher" + suffix, "UeDtLauncher.Developer" + suffix):
                records[name + "/" + executable] = zip_record(update, executable)
    windows = "ue-dt-launcher-{}-windows-x64.zip/".format(version)
    require_uninstall_cmd = tuple(int(part) for part in version.split(".")) >= (1, 2, 2)
    require_pack_cmd = tuple(int(part) for part in version.split(".")) >= (1, 2, 4)
    pack_cmd = "패키지 만들기.cmd"
    for name, executable in (("launcher-win-x64.zip", "UeDtLauncher.exe"),
                             ("launcher-win-x64-developer.zip", "UeDtLauncher.Developer.exe")):
        with zipfile.ZipFile(public / name) as install:
            installed = zip_record(install, executable)
            if installed != records[windows + executable]:
                raise ValueError("Install and update EXE differ: " + executable)
            if require_uninstall_cmd:
                records[name + "/uninstall-launcher.cmd"] = zip_record(install, "uninstall-launcher.cmd")
            if require_pack_cmd or pack_cmd in install.namelist():
                records[name + "/" + pack_cmd] = zip_record(install, pack_cmd)
        records[name + "/" + executable] = installed

    name, tar_name = "launcher-linux-x64.zip", "launcher-linux-x64.tar.gz"
    with zipfile.ZipFile(public / name) as install, zipfile.Path(install, tar_name).open("rb") as stream:
        with open_tar(fileobj=stream, mode="r|gz") as archive:
            linux = tar_records(archive, lambda _: True)
    if linux != {"UeDtLauncher": records["ue-dt-launcher-{}-linux-x64.zip/UeDtLauncher".format(version)]}:
        raise ValueError("Install and update Linux ELF differ.")
    records[name + "/" + tar_name + "/UeDtLauncher"] = linux["UeDtLauncher"]

    prefixes = ("ue-dt-server-rhel84/server-linux-x64/", "ue-dt-server-rhel84/linux-x64/")
    with open_tar(public / guide.SERVER, mode="r|gz") as archive:
        server = tar_records(archive, lambda name: name.startswith(prefixes))
    for prefix, executable in zip(prefixes, ("UeDtLauncher.DistributionServer", "UeDtLauncher")):
        if prefix + executable not in server:
            raise ValueError("Missing server bundle executable: " + executable)
    records.update({guide.SERVER + "/" + name: info for name, info in server.items()})
    return records


def entry_exists(path):
    try:
        path.lstat()
    except FileNotFoundError:
        return False
    return True


def record_candidate(root, version, commit, public_only=False):
    if not guide.supported_release_version(version) or not COMMIT.fullmatch(commit):
        raise ValueError("Specify the version and full approved source SHA.")
    manifest = root / "candidate.json"
    if manifest.exists():
        raise ValueError("Use a new candidate directory.")
    public = root / "public"
    inventory = guide.inventory(public, version, commit)
    guide_name = guide.guide_name(version)
    sums = guide.SUMS
    if {path.name for path in public.iterdir()} != {*inventory, guide_name, sums}:
        raise ValueError("Missing release guide or checksums.")
    records = {name: entry(size, sha) for name, (size, sha) in inventory.items()}
    records[guide_name] = file_record(public / guide_name)
    records[sums] = file_record(public / sums)
    expected_sums = "".join("{}  {}\n".format(records[name]["sha256"], name)
                            for name in sorted(records) if name != sums)
    if (public / sums).read_bytes() != expected_sums.encode("ascii"):
        raise ValueError("SHA256SUMS does not match the candidate.")
    guide.check_guide((public / guide_name).read_text(encoding="utf-8"), inventory)
    private_dir = root / "private"
    has_private = entry_exists(private_dir)
    if public_only:
        if has_private:
            raise ValueError("--public-only 후보에는 private 폴더를 둘 수 없습니다.")
        private = {}
    else:
        if not has_private:
            raise ValueError(
                "private 폴더에 회사 가이드가 없습니다. 공개 전용 후보로 기록하려면 "
                "--public-only 옵션을 지정하고, 회사 가이드를 함께 조립했다면 후보 바로 아래 "
                "private 폴더에 두세요."
            )
        private = directory_records(private_dir)
        if private.keys() != {guide.guide_name(version, private=True)}:
            raise ValueError("Expected exactly one company guide in the private directory.")
        guide.check_guide((private_dir / next(iter(private))).read_text(encoding="utf-8"), inventory)
    environment = root / "environment.json"
    environment_record = file_record(environment)
    document = {
        "schemaVersion": 1, "version": version, "sourceCommit": commit,
        "publicOnly": not private,
        "environment": environment_record, "public": records, "private": private,
        "internal": internal_records(public, version),
    }
    with manifest.open("x", encoding="utf-8", newline="\n") as stream:
        json.dump(document, stream, sort_keys=True, indent=2)
        stream.write("\n")
    return file_record(manifest)["sha256"]


def verify(root, approved_sha, downloaded=None):
    manifest = root / "candidate.json"
    regular_file(manifest)
    data = manifest.read_bytes()
    if not SHA256.fullmatch(approved_sha) or hashlib.sha256(data).hexdigest() != approved_sha:
        raise ValueError("Candidate record differs from the approved SHA-256.")
    document = guide.read_json(data)
    if document["schemaVersion"] != 1:
        raise ValueError("Unsupported candidate record schema.")
    actual = directory_records(downloaded if downloaded is not None else root / "public")
    expected = document["public"]
    if actual != expected:
        different = sorted(name for name in actual.keys() | expected.keys() if actual.get(name) != expected.get(name))
        raise ValueError("Public asset names, sizes or SHA-256 differ: " + ", ".join(different))
    expected_private = document["private"]
    if not isinstance(expected_private, dict):
        raise ValueError("Invalid private candidate record.")
    if "publicOnly" in document and document["publicOnly"] is not (not expected_private):
        raise ValueError("Candidate publicOnly flag does not match the private record.")
    if downloaded is None:
        private_dir = root / "private"
        if not expected_private:
            if entry_exists(private_dir):
                raise ValueError("Unexpected private directory in a public-only candidate.")
        elif not entry_exists(private_dir) or directory_records(private_dir) != expected_private:
            raise ValueError("The company guide or build environment record differs.")
        if file_record(root / "environment.json") != document["environment"]:
            raise ValueError("The company guide or build environment record differs.")
    return sorted(expected)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    record = commands.add_parser("record")
    record.add_argument("candidate", type=Path)
    record.add_argument("version")
    record.add_argument("commit")
    record.add_argument("--public-only", action="store_true")
    check = commands.add_parser("verify")
    check.add_argument("candidate", type=Path)
    check.add_argument("approved_sha256")
    check.add_argument("--downloaded", type=Path)
    args = parser.parse_args()
    try:
        root = args.candidate.absolute()
        if args.command == "record":
            print(record_candidate(root, args.version, args.commit, public_only=args.public_only))
        else:
            for name in verify(root, args.approved_sha256, args.downloaded.absolute() if args.downloaded else None):
                print(name)
    except (OSError, ValueError, KeyError, RuntimeError, tarfile.TarError, zipfile.BadZipFile) as error:
        print("Release candidate: " + str(error), file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
