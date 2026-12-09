#!/usr/bin/env bash
set -euo pipefail

_uedt_error_python="$(dirname -- "${BASH_SOURCE[0]}")/../../../../scripts/operator_error.py"
source "$(dirname -- "${BASH_SOURCE[0]}")/../../../../scripts/operator-error.sh"

intake() {
server=/dt/publish/dt-current/server-linux-x64/UeDtLauncher.DistributionServer
if [[ $# -ge 2 && $2 == --accept ]]; then
    if [[ ( $# -eq 3 && $3 == --no-promote ) || ( $# -eq 4 && $3 == --reason ) ]]; then
        if [[ ! -x $server ]]; then
            printf '%s\n' '활성 배포 서버가 필요합니다.' '다음 할 일: 활성 게시본을 확인하고 같은 FTP 폴더로 다시 실행하세요.' >&2
            return 1
        fi
        source=$1
        shift 2
        "$server" release accept --source "$source" "$@" --config /dt/config/server.json
        return
    fi
fi
if [[ $# -ne 1 ]]; then
    printf '%s <완료 FTP 폴더> [--accept (--reason <사유> | --no-promote)]\n' "$0" >&2
    printf '%s\n' '다음 할 일: 완료 폴더와 승인·승격 옵션을 확인하세요.' >&2
    return 2
fi

if [[ -x $server ]]; then
    "$server" release intake-ftp --source "$1" --config /dt/config/server.json
    return
fi
# Preserve the bundled standalone copy workflow used before the service is installed.
# The managed same-filesystem FTP inbox always needs the active server command.
case $1 in
    /dt/store/ftp-inbox|/dt/store/ftp-inbox/*)
        printf 'The managed FTP inbox requires the active DistributionServer.\n' >&2
        return 1
        ;;
esac

python3 - "$1" <<'PY'
import fcntl
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import stat
import sys
import tempfile
import time


def unique_properties(pairs):
    properties = {}
    for name, value in pairs:
        key = name.casefold()
        if key in properties:
            raise ValueError("release.json contains a duplicate property.")
        properties[key] = value
    return properties


def submit(source):
    metadata = source / "release.json"
    if metadata.is_symlink() or not metadata.is_file():
        raise ValueError("release.json is missing or is not a regular file.")
    limit = 1024 * 1024
    with metadata.open("rb") as metadata_file:
        document = metadata_file.read(limit + 1)
    if len(document) > limit:
        raise ValueError("release.json exceeds 1 MiB.")
    release = json.loads(document.decode("utf-8-sig"), object_pairs_hook=unique_properties)
    name = release["packagefile"]
    digest = release["packagesha256"]
    if (not isinstance(name, str) or not name.lower().endswith(".zip")
            or any(char in name for char in "/\\:")
            or any(ord(char) < 32 for char in name)):
        raise ValueError("packageFile must name a ZIP in the upload directory.")
    if not isinstance(digest, str) or not re.fullmatch(r"[0-9a-fA-F]{64}", digest):
        raise ValueError("packageSha256 must be a SHA-256 digest.")
    track = [release[key] for key in ("projectid", "environment", "channel", "version", "platform")]
    if any(not isinstance(value, str) or not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9._-]{0,127}", value)
           for value in track):
        raise ValueError("Invalid release identifier.")
    summary = "/".join(track)

    package = source / name
    if package.is_symlink() or not package.is_file():
        raise ValueError("ZIP is missing or is not a regular file: {}".format(name))

    store = Path("/dt/store")
    if store.is_symlink() or not store.is_dir():
        raise ValueError("Distribution store must be a real directory.")
    lock = store / ".maintenance.lock"
    flags = os.O_RDONLY | os.O_CREAT | os.O_NOFOLLOW | os.O_NONBLOCK
    with os.fdopen(os.open(str(lock), flags, 0o600), "rb") as lease:
        if not stat.S_ISREG(os.fstat(lease.fileno()).st_mode):
            raise ValueError("Maintenance lock must be a regular file.")
        try:
            fcntl.flock(lease.fileno(), fcntl.LOCK_SH | fcntl.LOCK_NB)
        except BlockingIOError:
            raise ValueError("Offline maintenance owns the distribution store.")
        if os.path.lexists(str(store / "restore-staged.json")):
            raise ValueError("Staged restored root rejects live operations.")
        incoming = store / "incoming"
        if incoming.is_symlink() or not incoming.is_dir():
            raise ValueError("Incoming must be a real directory.")
        drop = publish_pair(incoming, package, document, digest)
    # A closed output pipe cannot undo a completed rename. The pre-rename path can be queried.
    try:
        os.write(1, "Submitted: {}\nRelease: {}\n".format(drop, summary).encode("ascii"))
    except OSError:
        pass


def publish_pair(incoming, package, document, digest):
    # The watcher scans only incoming's immediate children. Stage the whole pair beside it.
    prefix = "manual-" + time.strftime("%Y%m%d%H%M%S", time.gmtime()) + "-"
    staged = Path(tempfile.mkdtemp(dir=str(incoming.parent), prefix="." + prefix))
    try:
        actual = hashlib.sha256()
        print("Checking SHA-256: {}".format(json.dumps(package.name)), flush=True)
        with package.open("rb") as original, (staged / package.name).open("xb") as copy:
            for block in iter(lambda: original.read(1024 * 1024), b""):
                copy.write(block)
                actual.update(block)
        if actual.hexdigest() != digest.lower():
            raise ValueError("ZIP SHA-256 mismatch.")
        (staged / "release.json").write_bytes(document)

        drop = incoming / staged.name[1:]
        if os.path.lexists(str(drop)):
            raise FileExistsError("Intake directory already exists: {}".format(drop))
        print("Intake path: {}".format(drop), flush=True)
        # os.rename fails on a different filesystem instead of falling back to a copy.
        os.rename(str(staged), str(drop))
    except BaseException:
        if staged.exists():
            shutil.rmtree(str(staged))
        raise
    return drop


try:
    os.umask(0o077)
    submit(Path(sys.argv[1]))
except (OSError, ValueError, KeyError, TypeError) as error:
    sys.exit("Intake failed: {}".format(error))
PY
}

uedt_run intake intake "$@"
