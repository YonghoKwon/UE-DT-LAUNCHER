#!/usr/bin/env python3
"""Exercise the guide publisher's success and fail-closed paths with small assets."""

from importlib import import_module
import base64
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import zipfile

from ci_text import configure_console

configure_console()
guide = import_module("render-company-rollout")
checksums = import_module("write-release-checksums")
VERSION = "1.1.6"
COMMIT = "a" * 40


def write_json(path, value):
    path.write_text(json.dumps(value), encoding="utf-8")


def fixture(root):
    for name in guide.ARCHIVES:
        (root / name).write_bytes(name.encode("ascii"))
        (root / (name + ".sha256")).write_bytes(
            "{}  {}\n".format(checksums.digest(root / name), name).encode("ascii"))
    write_json(root / "BUILD-INFO.json", dict(version=VERSION, sourceCommit=COMMIT))
    write_json(root / ("ue-dt-launcher-" + VERSION + ".spdx.json"), dict(spdxVersion="SPDX-2.2"))
    (root / "prepare-launcher-folder.ps1").write_bytes(b"fixture")
    for platform in ("linux-x64", "windows-x64"):
        prefix = "ue-dt-launcher-{}-{}".format(VERSION, platform)
        package = root / (prefix + ".zip")
        suffix = ".exe" if platform == "windows-x64" else ""
        general, developer = "UeDtLauncher" + suffix, "UeDtLauncher.Developer" + suffix
        with zipfile.ZipFile(package, "w") as archive:
            archive.writestr(general, b"fixture")
            archive.writestr(developer, b"fixture")
            archive.writestr("launcher-build.json", json.dumps(
                dict(commit=COMMIT, version=VERSION, general=VERSION + "+" + COMMIT, developer=VERSION + "+" + COMMIT)))
        write_json(root / (prefix + ".release.json"), dict(schemaVersion=1, packageFile=package.name,
                   packageSize=package.stat().st_size, packageSha256=checksums.digest(package),
                   projectId="ue-dt-launcher", environment="prod", channel="stable", version=VERSION,
                   platform=platform, entryPoint=general, executablePaths=[developer]))


def main():
    with tempfile.TemporaryDirectory() as temporary:
        base = Path(temporary).resolve()
        assets = base / "assets"
        assets.mkdir()
        fixture(assets)
        args = [sys.executable, guide.__file__, str(assets), VERSION, COMMIT,
                "--tag", "fixture-company-rollout-unpublished", "--public-output", str(base / "public")]

        def run(*extra, rc=0):
            result = subprocess.run([*args, *map(str, extra)], capture_output=True)
            assert result.returncode == rc, result.stderr
            return result.stdout.decode("utf-8")

        output = assets / "UPDATE-GUIDE-1.1.6.md"
        site = base / "site 값.json"
        private = base / "private"
        staging = base / "private-staging"
        staging.mkdir()
        site_values = {"schemaVersion": 1,
            "server": {"account": "serverfixture", "previousVersion": "1.1.5",
                       "archive": "/home/serverfixture/pack age.tar.gz", "previousConfig": "/approved/직전 값.conf"},
            "linux": {"account": "linuxfixture", "launcher": "/home/linuxfixture/UeDtLauncher",
                      "config": "/home/linuxfixture/launcher.config.json"},
            "windows": {"account": "DEMO\\fixture", "launcher": r"C:\DT\UeDtLauncher.exe",
                        "config": "C:\\DT\\구성 '’ & $(example).json"},
            "windowsPc2": {"account": "DEMO\\fixture-pc2", "launcher": r"C:\DT\UeDtLauncher.exe",
                           "config": r"C:\DT-pc2\launcher.config.json"}}
        write_json(site, site_values)
        run("--site-values", site, "--private-output", base / "public" / "private", "--private-staging", staging, rc=1)
        assert not output.exists() and not any(staging.iterdir())
        run("--site-values", site, "--private-output", private, "--private-staging", staging)
        public = output.read_text(encoding="utf-8")
        private_name = "COMPANY-UPDATE-1.1.6.md"
        private_guide = (staging / private_name).read_text(encoding="utf-8")
        assert "serverfixture" not in public and "serverfixture" in private_guide
        assert "여기에 입력" in public and "여기에 입력" not in private_guide and "fixture-pc2" in private_guide
        encoded = base64.b64encode(site_values["windows"]["config"].encode("utf-8")).decode("ascii")
        assert encoded in private_guide and encoded not in public and "$(example)" not in private_guide
        checksums.write_manifest(assets)
        run("--verify-only")
        selected = set(run("--list-release-assets").splitlines())
        assert selected == {path.name for path in assets.iterdir()}
        assert output.name in selected and private_name not in selected
        totals = (assets / guide.SUMS).read_text(encoding="ascii")
        assert output.name in totals and private_name not in totals
        (assets / private_name).write_text("private fixture", encoding="utf-8")
        run("--list-release-assets", rc=1)
        (assets / private_name).unlink()
        run("--verify-only", "--require-tag", rc=1)
        output.write_text(public.replace("| BUILD-INFO.json |", "| ../BUILD-INFO.json |"), encoding="utf-8")
        run("--verify-only", rc=1)
        output.write_text(public, encoding="utf-8", newline="\n")
        for name in ("BUILD-INFO.json", "launcher-linux-x64.zip.sha256",
                     "ue-dt-launcher-1.1.6-linux-x64.release.json", guide.SUMS):
            asset = assets / name
            original = asset.read_bytes()
            asset.write_bytes(b"{}")
            run("--verify-only", rc=1)
            asset.write_bytes(original)
        (assets / guide.ARCHIVES[0]).unlink()
        run("--verify-only", rc=1)
        tag_repo = base / "tags"
        tag_repo.mkdir()

        def git(*command):
            return subprocess.check_output(["git", "-c", "user.email=fixture@example.test",
                                            "-c", "user.name=Fixture", *command], cwd=tag_repo, encoding="utf-8")

        git("init", "--quiet")
        git("commit", "--quiet", "--allow-empty", "-m", "Synthetic tag")
        tagged = git("rev-parse", "HEAD").strip()
        git("tag", "-a", "v1.1.6", "-m", "Synthetic annotated tag")
        original_repo = guide.REPO
        try:
            guide.REPO = tag_repo
            assert guide.tag_label("v1.1.6", tagged, True) == "`v1.1.6`"
            try:
                guide.tag_label("v1.1.6", COMMIT, True)
            except ValueError:
                pass
            else:
                raise AssertionError("The wrong peeled commit was accepted.")
        finally:
            guide.REPO = original_repo
    print("PASS: public/private guide, quoting, tag gate, asset paths, tampering and missing assets")


if __name__ == "__main__":
    main()
