"""Smoke-test the default online build with no WSL command on the Windows PATH."""
import hashlib
from importlib import import_module
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import re

from ci_text import configure_console
from short_rollout_guide import VALUES

configure_console()
REPO = Path(__file__).resolve().parents[1]


def main():
    if os.name != "nt":
        raise SystemExit("This proof runs on Windows.")
    system = Path(os.environ["SystemRoot"])
    python = Path(sys.executable).parent
    git = Path(shutil.which("git.exe")).parent
    sdk = Path(shutil.which("dotnet.exe")).parent
    path = os.pathsep.join(map(str, (sdk, python, python / "Scripts", git, system)))
    assert shutil.which("wsl.exe", path=path) is None
    with tempfile.TemporaryDirectory(prefix="uedt-ci-synthetic-account-183-", ignore_cleanup_errors=True) as directory:
        root = Path(directory)
        appdata = root / "profile"
        values_file = appdata / "UE-DT-Launcher/CompanyRollout/site-values.json"
        values_file.parent.mkdir(parents=True)
        values_file.write_text(json.dumps({name: field[1] for name, field in VALUES.items()},
                                          ensure_ascii=False), encoding="utf-8")
        env = {**os.environ, "PATH": path, "LOCALAPPDATA": str(appdata), "TEMP": str(root), "TMP": str(root)}
        commit = subprocess.check_output([git / "git.exe", "rev-parse", "HEAD"], cwd=REPO, encoding="ascii").strip()
        result = subprocess.run([system / "System32/cmd.exe", "/d", "/c", "Build-Company.cmd"],
                                cwd=REPO, env=env, input=b"\r\n\r\n\r\n", stdout=subprocess.PIPE,
                                stderr=subprocess.STDOUT, timeout=20 * 60)
        output = result.stdout.decode("utf-8", errors="replace")
        print(output)
        result.check_returncode()
        assert "NuGet · 있음 · 온라인" in output
        releases = sorted((appdata / "UE-DT-Launcher/CompanyBuild").glob("release-*"))
        release, = releases
        version = (REPO / "packaging/company-local-version.txt").read_text(encoding="ascii").strip()
        guide = (release / f"COMPANY-UPDATE-{version}.md").read_text(encoding="utf-8")
        upload = release / "server-upload"
        expected = {"ue-dt-server-rhel84.tar.gz", "ue-dt-server-rhel84.tar.gz.sha256"}
        expected.update(f"ue-dt-launcher-{version}-{platform}.{extension}"
                        for platform in ("linux-x64", "windows-x64") for extension in ("zip", "release.json"))
        assert {file.name for file in upload.iterdir()} == expected
        assert "회사 로컬 빌드" in guide and "github.com" not in guide.lower()
        build = json.loads((release / "install/BUILD-INFO.json").read_bytes())
        assert build["version"] == version and build["sourceCommit"] == commit
        records = {}
        for line in (release / "SHA256SUMS.txt").read_text(encoding="ascii").splitlines():
            digest, name = line.split("  ", 1)
            with (release / name).open("rb") as stream:
                assert hashlib.file_digest(stream, "sha256").hexdigest() == digest
            records[name] = digest
        assert all(f"server-upload/{name}" in records for name in expected)
        assert records["server-upload/ue-dt-server-rhel84.tar.gz"] in guide
        scanner = import_module("release-paths")
        for folder in (upload, release / "install"):
            scanner.verify_assets(folder, (root.name, "uedt-ci-synthetic-account-183-"))
        if os.environ.get("GITHUB_ACTIONS") == "true":
            # The handoff contains only synthetic binaries and the two value-free update commands.
            evidence = Path(os.environ["RUNNER_TEMP"]) / "company-local-proof"
            shutil.copytree(upload, evidence / "server-upload")
            shutil.copyfile(release / "install/BUILD-INFO.json", evidence / "BUILD-INFO.json")
            server, = re.findall(r"^uedt-server update --code [0-9a-f]{16}$", guide, re.M)
            linux, = re.findall(r"^uedt-linux update$", guide, re.M)
            (evidence / "update-blocks.json").write_text(
                json.dumps({"server": server + "\n", "linux": linux + "\n"}), encoding="utf-8")
    print("PASS the default Windows company build produced the six upload files and local rollout guide.")


if __name__ == "__main__":
    main()
