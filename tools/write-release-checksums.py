#!/usr/bin/env python3
"""Write an ASCII SHA-256 manifest with sorted paths relative to its directory."""

from ci_text import configure_console
configure_console()

from argparse import ArgumentParser
import hashlib
from pathlib import Path


def digest_stream(stream):
    sha = hashlib.sha256()
    for block in iter(lambda: stream.read(1024 * 1024), b""):
        sha.update(block)
    return sha.hexdigest()


def digest(path):
    with path.open("rb") as stream:
        return digest_stream(stream)


def write_manifest(root):
    manifest = root / "SHA256SUMS.txt"
    paths = sorted(
        path.relative_to(root).as_posix()
        for path in root.rglob("*")
        if path.is_file() and path != manifest
    )
    if not paths or any(not name.isascii() or any(c in name for c in "\r\n\\") for name in paths):
        raise ValueError("Expected nonempty release inventory with portable ASCII paths.")
    manifest.write_bytes("".join(
        "{}  {}\n".format(digest(root / name), name) for name in paths
    ).encode("ascii"))


if __name__ == "__main__":
    parser = ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path)
    write_manifest(parser.parse_args().directory)
