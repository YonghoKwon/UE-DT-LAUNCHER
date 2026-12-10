#!/usr/bin/env python3
"""Prepare a fresh, operator-owned launcher location using a verified ZIP."""

import os
from pathlib import Path
import re
import shutil
import subprocess
import sys


def main():
    archive_dir, upload, install_dir, config, request_dir, pc_name = sys.argv[1:]
    if not all((upload, install_dir, config, request_dir, pc_name)):
        print("값 세팅 블록부터 실행", file=sys.stderr)
        return 2
    upload, install, config, request = map(Path, (upload, install_dir, config, request_dir))
    profile = install / "company-enrollment.json"
    for path in (install, config, profile, request):
        if not path.is_absolute() or path.resolve() != path:
            raise ValueError("링크 없는 절대 경로를 확인하세요 · " + str(path))
        if os.path.lexists(path):
            raise ValueError("기존 경로를 보존하세요 · " + str(path))
    source = upload / profile.name
    if not source.is_file() or source.resolve() != source:
        raise ValueError("실제 등록 프로필 경로를 확인하세요 · " + str(source))
    here = Path(__file__).resolve().parent
    archive = Path(archive_dir) / "launcher-linux-x64.tar.gz"
    checksum = (here / (archive.name + ".sha256")).read_text(encoding="ascii")
    match = re.fullmatch(r"([a-f0-9]{64})  launcher-linux-x64\.tar\.gz\n", checksum)
    if not match:
        raise ValueError("승인 ZIP의 내부 체크섬을 확인하세요.")
    data_home = Path(os.environ.get("XDG_DATA_HOME") or str(Path.home() / ".local/share"))
    if not data_home.is_absolute():
        raise ValueError("XDG_DATA_HOME에는 절대 경로를 지정하세요.")
    os.umask(0o077)
    # The SDK only resolves LocalApplicationData after its directory exists.
    # Enrollment and subsequent launches must resolve the same credential root.
    data_home.mkdir(parents=True, exist_ok=True)
    install.parent.mkdir(parents=True, exist_ok=True)
    install.mkdir()
    config.parent.mkdir(parents=True, exist_ok=True)
    with source.open("rb") as incoming, profile.open("xb") as outgoing:
        shutil.copyfileobj(incoming, outgoing)
    return subprocess.call([sys.executable, "-I", "-B", str(here / "install-linux-portable.py"),
                            "--archive", str(archive), "--sha256", match[1], "--install-dir", str(install),
                            "--config", str(config), "--enrollment-profile", str(profile)])


if __name__ == "__main__":
    try:
        sys.exit(main())
    except (OSError, ValueError) as error:
        print(str(error), file=sys.stderr)
        sys.exit(1)
