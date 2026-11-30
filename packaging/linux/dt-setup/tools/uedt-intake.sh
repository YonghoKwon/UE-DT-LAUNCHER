#!/usr/bin/env bash
set -euo pipefail

if [[ $# -ne 1 ]]; then
    printf 'Usage: %s <directory containing ZIP and release.json>\n' "$0" >&2
    exit 2
fi

exec python3 - "$1" <<'PY'
import hashlib
import json
import os
from pathlib import Path
import re
import sys
import tempfile
import time


def submit(source):
    incoming = Path("/dt/store/incoming")
    metadata = source / "release.json"
    if metadata.is_symlink() or not metadata.is_file():
        raise ValueError("release.json is missing or is not a regular file.")
    limit = 1024 * 1024
    with metadata.open("rb") as metadata_file:
        document = metadata_file.read(limit + 1)
    if len(document) > limit:
        raise ValueError("release.json exceeds 1 MiB.")
    release = json.loads(document.decode("utf-8-sig"))
    name = release["packageFile"]
    digest = release["packageSha256"]
    if (not isinstance(name, str) or not name.lower().endswith(".zip")
            or any(char in name for char in "/\\:")
            or any(ord(char) < 32 for char in name)):
        raise ValueError("packageFile must name a ZIP in the upload directory.")
    if not isinstance(digest, str) or not re.fullmatch(r"[0-9a-fA-F]{64}", digest):
        raise ValueError("packageSha256 must be a SHA-256 digest.")
    summary = "Release: {projectId}/{environment}/{channel}/{version}/{platform}".format_map(release)

    package = source / name
    if package.is_symlink() or not package.is_file():
        raise ValueError("ZIP is missing or is not a regular file: {}".format(name))

    # The watcher scans only incoming's immediate children. Stage the whole pair beside it.
    prefix = "manual-" + time.strftime("%Y%m%d%H%M%S", time.gmtime()) + "-"
    with tempfile.TemporaryDirectory(dir=str(incoming.parent), prefix="." + prefix) as staging:
        staged = Path(staging) / "pair"
        staged.mkdir(mode=0o700)
        actual = hashlib.sha256()
        print("Checking SHA-256: {}".format(name), flush=True)
        with package.open("rb") as original, (staged / name).open("xb") as copy:
            for block in iter(lambda: original.read(1024 * 1024), b""):
                copy.write(block)
                actual.update(block)
        if actual.hexdigest() != digest.lower():
            raise ValueError("ZIP SHA-256 mismatch.")
        (staged / "release.json").write_bytes(document)

        drop = incoming / Path(staging).name[1:]
        if os.path.lexists(str(drop)):
            raise FileExistsError("Intake directory already exists: {}".format(drop))
        # os.rename fails on a different filesystem instead of falling back to a copy.
        os.rename(str(staged), str(drop))
    print("Submitted: {}".format(drop))
    print(summary)


try:
    os.umask(0o077)
    submit(Path(sys.argv[1]))
except (OSError, ValueError, KeyError, TypeError) as error:
    sys.exit("Intake failed: {}".format(error))
PY
