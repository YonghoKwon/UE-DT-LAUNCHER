"""Scan deployment assets and embedded application files for private build paths."""
import argparse
import io
import re
import struct
import tarfile
import zipfile
import zlib
from pathlib import Path
from ci_text import configure_console

configure_console()

BUNDLE_SIGNATURE = bytes.fromhex("8b1202b96a612038727b930214d7a03213f5b9e6efae3318ee3b2dce24b36aae")
CODEVIEW = re.compile(rb"RSDS.{20}([ -~\x80-\xff]{3,1024}\.pdb)\x00", re.DOTALL | re.IGNORECASE)
ABSOLUTE = re.compile(rb"(?:[a-zA-Z]:[\\/]|\\\\|/(?:home|users|mnt|tmp|var|work|build|root|opt)/)", re.I)


def bundle_members(data):
    if not data.startswith((b"MZ", b"\x7fELF")):
        return
    marker = data.find(BUNDLE_SIGNATURE, 8, min(len(data), 32 * 1024 * 1024))
    if marker < 0:
        return
    offset, = struct.unpack_from("<q", data, marker - 8)
    if offset == 0:
        return  # unbundled apphost
    if not marker + len(BUNDLE_SIGNATURE) <= offset <= len(data) - 12:
        raise ValueError("Invalid single-file manifest location.")
    major, minor, count = struct.unpack_from("<IIi", data, offset)
    if (major, minor) != (6, 0) or not 0 < count <= 4096:
        raise ValueError("Unsupported single-file manifest.")
    cursor = offset + 12

    def read_string():
        nonlocal cursor
        size = 0
        for shift in range(0, 35, 7):
            byte = data[cursor]
            cursor += 1
            size |= (byte & 127) << shift
            if not byte & 128:
                break
        if not 0 < size <= 4096 or cursor + size > len(data):
            raise ValueError("Invalid single-file manifest string.")
        start = cursor
        cursor += size
        return data[start:cursor].decode("utf-8")

    read_string()
    cursor += 40
    for _ in range(count):
        position, size, compressed, _ = struct.unpack_from("<qqqB", data, cursor)
        cursor += 25
        name = read_string()
        stored = compressed or size
        if min(position, size, compressed) < 0 or position + stored > offset:
            raise ValueError("Invalid single-file entry range.")
        content = data[position:position + stored]
        if compressed:
            content = zlib.decompress(content, -zlib.MAX_WBITS)
        if len(content) != size:
            raise ValueError("Invalid single-file entry size.")
        yield name, content


def encoded_paths(value):
    normal = str(value).replace("\\", "/").rstrip("/")
    if not normal:
        return ()
    return tuple({text.lower().encode(encoding)
                  for text in (normal, normal.replace("/", "\\"), normal.replace("/", "\\\\"))
                  for encoding in ("utf-8", "utf-16-le")})


def findings(data, paths, historical=False, depth=0):
    if depth > 5:
        raise ValueError("Release archive nesting is too deep.")
    if paths:
        lower = data.lower()
        if any(path in lower for path in paths):
            yield "build directory or marker"
    if historical:
        debug_paths = {match[1].lower().replace(b"\\", b"/") for match in CODEVIEW.finditer(data)
                       if ABSOLUTE.match(match[1])}
        if debug_paths:
            yield "absolute CodeView debug path"
        if any(path.rsplit(b"/", 1)[-1].startswith(b"uedtlauncher") for path in debug_paths):
            yield "absolute product build path"
        if any(re.search(rb"(?:^|/)(?:users|home)/[^/]+/", path) for path in debug_paths):
            yield "user directory component"
    if data.startswith((b"PK\x03\x04", b"PK\x05\x06")):
        with zipfile.ZipFile(io.BytesIO(data)) as archive:
            for member in archive.infolist():
                if not member.is_dir():
                    yield from findings(archive.read(member), paths, historical, depth + 1)
    elif data.startswith(b"\x1f\x8b"):
        with tarfile.TarFile.gzopen(None, mode="r", fileobj=io.BytesIO(data)) as archive:
            for member in archive:
                if member.isfile():
                    with archive.extractfile(member) as stream:
                        yield from findings(stream.read(), paths, historical, depth + 1)
    else:
        for _, content in bundle_members(data):
            yield from findings(content, paths, historical, depth + 1)


def scan_assets(root, forbidden=(), *, historical=False):
    paths = tuple(token for value in forbidden for token in encoded_paths(value))
    results = {}
    for asset in sorted(root.iterdir()):
        if asset.is_file() and asset.suffix in {".gz", ".zip", ".exe", ".json", ".md", ".ps1", ".txt"}:
            kinds = sorted(set(findings(asset.read_bytes(), paths, historical)))
            if kinds:
                results[asset.name] = kinds
    return results


def verify_assets(root, forbidden):
    failures = scan_assets(root, forbidden)
    if failures:
        raise ValueError("빌드 경로가 포함된 공개 가능 산출물 · " + ", ".join(failures))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path)
    parser.add_argument("--forbid", action="append", default=[])
    parser.add_argument("--historical", action="store_true")
    args = parser.parse_args()
    if args.historical:
        for name, kinds in scan_assets(args.directory, args.forbid, historical=True).items():
            print(f"{name}: {', '.join(kinds)}")
    else:
        verify_assets(args.directory, args.forbid)
        print("PASS release build path scan")


if __name__ == "__main__":
    main()
