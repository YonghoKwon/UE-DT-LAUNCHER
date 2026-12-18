#!/usr/bin/env python3
"""Exercise the guide publisher's success and fail-closed paths with small assets."""

import base64
from copy import deepcopy
import gzip
import hashlib
from importlib import import_module
from io import BytesIO, StringIO
import json
import os
from pathlib import Path
import re
import runpy
import shlex
import shutil
import stat
import subprocess
import sys
import tarfile
from tarfile import open as open_tar
import tempfile
from types import SimpleNamespace
from unittest.mock import patch
import zipfile

from ci_text import configure_console
from markdown_anchors import heading_slug
from operator_error_assertions import assert_secret_absent, operator_error

configure_console()
guide = import_module("render-company-rollout")
checksums = import_module("write-release-checksums")
candidate_tool = import_module("company-release-candidate")
VERSION = "1.2.1"
PREVIOUS = "1.2.0"
COMMIT = "a" * 40
LINUX_APPENDIX = "## 9. 부록 · Linux 운영 명령 요약\n\n"


def verify_new_linux_install_hash():
    if not sys.platform.startswith("linux") or os.geteuid() == 0:
        return
    blocks = import_module("rollout-guide-blocks")
    with tempfile.TemporaryDirectory(prefix="uedt-new-linux-guide-") as temporary:
        home = Path(temporary)
        upload = home / "uedt-upload"
        upload.mkdir()
        archive = upload / "launcher-linux-x64.zip"
        marker = home / "executed"
        with zipfile.ZipFile(archive, "w") as zipped:
            zipped.writestr("rollout-linux-install.py", "open({!r}, 'w').close()".format(str(marker)))
        env = dict(os.environ, HOME=str(home))
        bad = blocks.linux_new_install_step("0" * 64)
        for call in (bad, "if " + bad + "; then exit 0; else exit $?; fi",
                     bad + " || exit $?", bad + " && exit 0"):
            result = subprocess.run(["bash", "-c", "set -e\n" + call], env=env,
                                    stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=30)
            assert result.returncode == 1 and b"checksum" in result.stderr, (call, result)
            assert not marker.exists() and not list(home.glob(".uedt-install.*")), call
        approved = hashlib.sha256(archive.read_bytes()).hexdigest()
        good = blocks.linux_new_install_step(approved)
        subprocess.run(["bash", "-c", good], env=env, check=True, timeout=30)
        assert marker.is_file() and not list(home.glob(".uedt-install.*"))
    print("PASS Linux install ZIP hash guards standalone, if, || and && calls")


def write_json(path, value):
    path.write_text(json.dumps(value), encoding="utf-8")


def package_bash_blocks(package):
    blocks = re.findall(r"```bash\n(.*?)\n```", package, re.S)
    def operation(block):
        match = re.search(r'rollout-guide\.py" package-([a-z-]+) ', block)
        if match:
            return match[1]
        if "release-metadata" in block:
            return "metadata"
        assert block.startswith("IFS= read -r -p '") and len(block.splitlines()) == 1
        return "prompt"

    assert list(map(operation, blocks)) == [
        "values", "metadata", "prompt", "intake", "prompt", "approve", "preview",
        "prompt", "promote", "verify", "rollback-preview", "prompt", "rollback", "verify",
    ], "3D package guide block order differs"
    return blocks


def fixture_server_bundle(path, *, short_update=False):
    with tempfile.TemporaryDirectory() as temporary:
        folder = Path(temporary)
        for name in guide.SERVER_TOOLS:
            source = guide.REPO / ("packaging/linux/dt-setup" if name == "update-site.py" else "scripts") / name
            (folder / name).write_bytes(source.read_bytes().replace(b"\r\n", b"\n"))
        tools = guide.SERVER_TOOLS
        if short_update:
            tool = folder / guide.SERVER_UPDATE_TOOL
            tool.parent.mkdir()
            tool.write_bytes((guide.REPO / "packaging/linux/dt-setup" / guide.SERVER_UPDATE_TOOL).read_bytes())
            tools = (*tools, guide.SERVER_UPDATE_TOOL)
        manifest = folder / "SHA256SUMS"
        manifest.write_text("".join("{}  {}\n".format(checksums.digest(folder / name), name)
                                    for name in tools), encoding="ascii", newline="\n")
        with tarfile.TarFile.gzopen(str(path), "w") as bundle:
            for member in folder.iterdir():
                bundle.add(member, arcname="ue-dt-server-rhel84/" + member.name)
            for name in ("server-linux-x64/UeDtLauncher.DistributionServer", "linux-x64/UeDtLauncher",
                         "server-linux-x64/UeDtLauncher.DistributionServer.dll"):
                member = tarfile.TarInfo("ue-dt-server-rhel84/" + name)
                member.size = len(b"fixture")
                bundle.addfile(member, BytesIO(b"fixture"))


def fixture(root, version=VERSION, *, short_update=False):
    files = guide.REPO / "scripts"
    source = (files / "prepare-launcher-folder.ps1").read_text(encoding="utf-8-sig")
    fallback = r"""    & ([ScriptBlock]::Create((Get-Content -LiteralPath (Join-Path $PSScriptRoot 'operator-error.ps1') -Raw -Encoding UTF8))) @args"""
    prepare = source.replace("__UE_DT_ACL_SOURCE__", (files / "WindowsLauncherFolderAcl.cs").read_text(encoding="utf-8-sig"))
    prepare = prepare.replace(fallback, (files / "operator-error.ps1").read_text(encoding="utf-8-sig"))
    (root / "prepare-launcher-folder.ps1").write_text(prepare, encoding="utf-8-sig", newline="\n")
    for name in guide.ARCHIVES:
        if name == guide.SERVER:
            fixture_server_bundle(root / name, short_update=short_update)
        elif name == "launcher-linux-x64.zip":
            with zipfile.ZipFile(root / name, "w") as package:
                tar_bytes = BytesIO()
                with open_tar(fileobj=tar_bytes, mode="w:gz") as archive:
                    member = tarfile.TarInfo("UeDtLauncher")
                    member.size = len(b"fixture")
                    member.mode = 0o755
                    archive.addfile(member, BytesIO(b"fixture"))
                linux_tar = tar_bytes.getvalue()
                package.writestr("launcher-linux-x64.tar.gz", linux_tar)
                package.writestr("launcher-linux-x64.tar.gz.sha256",
                                 hashlib.sha256(linux_tar).hexdigest() + "  launcher-linux-x64.tar.gz\n")
                for script in ("rollout-linux-install.py", "install-linux-portable.py", "operator_error.py", "operator-error.sh"):
                    package.writestr(script, (guide.REPO / "scripts" / script).read_bytes().replace(b"\r\n", b"\n"))
                guide.linux_packaging.write_linux_setup_wrapper(package)
        else:
            with zipfile.ZipFile(root / name, "w") as package:
                if name == guide.WINDOWS_PORTABLE:
                    package.writestr("UeDtLauncher.exe", b"synthetic exe")
                else:
                    package.writestr("UeDtLauncher.Developer.exe", b"synthetic developer exe")
                version_parts = tuple(int(part) for part in version.split("."))
                if version_parts >= (1, 2, 2):
                    package.writestr("uninstall-launcher.cmd", (files / "uninstall-launcher.cmd").read_bytes().replace(b"\r\n", b"\n").replace(b"\n", b"\r\n"))
                if version_parts >= (1, 2, 4):
                    package.writestr("패키지 만들기.cmd", (files / "pack-launcher.cmd").read_bytes().replace(b"\r\n", b"\n").replace(b"\n", b"\r\n"))
        (root / (name + ".sha256")).write_bytes(
            "{}  {}\n".format(checksums.digest(root / name), name).encode("ascii"))
    write_json(root / "BUILD-INFO.json", dict(version=version, sourceCommit=COMMIT))
    write_json(root / ("ue-dt-launcher-" + version + ".spdx.json"), dict(spdxVersion="SPDX-2.2"))
    for platform in ("linux-x64", "windows-x64"):
        prefix = "ue-dt-launcher-{}-{}".format(version, platform)
        package = root / (prefix + ".zip")
        suffix = ".exe" if platform == "windows-x64" else ""
        general, developer = "UeDtLauncher" + suffix, "UeDtLauncher.Developer" + suffix
        with zipfile.ZipFile(package, "w") as archive:
            archive.writestr(general, b"synthetic exe" if suffix else b"fixture")
            archive.writestr(developer, b"synthetic developer exe" if suffix else b"fixture")
            archive.writestr("launcher-build.json", json.dumps(
                dict(commit=COMMIT, version=version, general=version + "+" + COMMIT, developer=version + "+" + COMMIT)))
        write_json(root / (prefix + ".release.json"), dict(schemaVersion=1, packageFile=package.name,
                   packageSize=package.stat().st_size, packageSha256=checksums.digest(package),
                   projectId="ue-dt-launcher", environment="prod", channel="stable", version=version,
                   platform=platform, entryPoint=general, executablePaths=[developer]))


def check_legacy_slot_guide(base):
    assets = base / "legacy slot assets"
    assets.mkdir()
    version = "1.2.0"
    fixture(assets, version)
    records = guide.inventory(assets, version, COMMIT)
    approved = guide.linux_update_hashes(assets, version)
    assert set(approved.values()) == {hashlib.sha256(b"fixture").hexdigest()}
    rendered = guide.render(version, "`fixture`", COMMIT, records, linux_hashes=approved,
                            tool_hashes=guide.server_tool_hashes(assets / guide.SERVER),
                            linux_setup_members=guide.linux_setup_inventory(assets / "launcher-linux-x64.zip"))
    guide.check_guide(rendered, records)
    payload = linux_payload(rendered)
    assert "update-check --expect" in payload and "--slot-only" in payload
    assert all(digest in payload for digest in approved.values())


def linux_payload(document):
    encoded = re.search(r"^linux_guide_payload='([A-Za-z0-9+/=\n]+)'$", document, re.M)[1]
    return gzip.decompress(base64.b64decode(encoded)).decode("utf-8")


def check_navigation(document, server, linux):
    headings = re.findall(r"^## (\d+\. .+)$", document, re.M)
    contents = re.search(r"<!-- contents:begin -->\n(.*?)\n<!-- contents:end -->", document, re.S)[1]
    assert re.findall(r"^\- \[(.*?)\]\(#(.*?)\)$", contents, re.M) == [
        (heading, heading_slug(heading)) for heading in headings
    ]
    assert document.index("## 이전 반영과 달라진 점") < document.index(contents) < document.index("<!-- assets:begin -->")
    chapters = re.split(r"^## \d+\. .+\n\n", document, flags=re.M)[1:]
    expected_logins = [
        [(server,)] * 7, [(server,)] * 5, [(linux,)] * 4,
        [(linux,)] * 3 + [(server,)] + [(linux,)] * 3,
        [()] * 4, [()] * 6, [(server, linux), (server, linux), (), ()],
        [(server,)] * 7, [(server, linux), (server,), (linux,), (server, linux)],
    ]
    assert [[tuple(re.findall(r"^```sh\nsu - (\S+)\n```$", section, re.M))
             for section in re.split(r"^### \d+단계 · .+\n\n", chapter, flags=re.M)]
            for chapter in chapters] == expected_logins
    original = "**1장 2단계 · 블록 1/3**"
    assert original in document
    assert "**출력 예시**\n\n```text\nOK stage=prepare log=" in document
    role = re.search(r"^\*\*\[.+\]\*\*$", document, re.M)[0]
    for altered in (document.replace(original, "**1장 2단계 · 블록 2/3**", 1),
                    document.replace(contents, "\n".join(reversed(contents.splitlines())), 1),
                    document.replace(role, "", 1), document.replace("🟩", "🟦", 1),
                    document.replace("su - " + server, "su - " + server + "\necho unsafe", 1)):
        try:
            guide.check_layout(altered)
        except ValueError:
            pass
        else:
            raise AssertionError("Invalid guide layout passed validation")


def check_block_lengths(document):
    def lengths(chapter, language):
        content = document.split("## {}. ".format(chapter), 1)[1].split("## {}. ".format(chapter + 1), 1)[0]
        return [len(block.splitlines()) for block in re.findall(r"^\x60\x60\x60" + language + r"\n(.*?)\n\x60\x60\x60$", content, re.M | re.S)]

    bootstrap, values, *server_update = lengths(1, "bash")
    assert 35 <= bootstrap <= 60 and 8 <= values <= 15
    assert all(1 <= count <= 5 for count in server_update + lengths(2, "bash"))
    linux_values, linux_update, linux_installed_apps, linux_uninstall = lengths(3, "bash")
    assert 8 <= linux_values <= 15 and 1 <= linux_update <= 5 and 1 <= linux_installed_apps <= 5 and 1 <= linux_uninstall <= 5
    assert len(lengths(4, "bash")) == 10 and all(1 <= count <= 5 for count in lengths(4, "bash"))
    assert lengths(5, "powershell") == []
    *windows_values, windows_prepare, admin, install, launch = lengths(6, "powershell")
    assert 20 <= windows_prepare <= 40
    assert all(1 <= count <= 8 for count in [*windows_values, admin, install, launch])
    assert all(1 <= count <= 8 for count in lengths(7, "bash")) and lengths(7, "powershell") == [1]
    appendix = lengths(9, "bash")
    assert len(appendix) == 2 and all(1 <= count <= 5 for count in appendix)
    assert lengths(9, "powershell") == []


def check_server_discovery(base):
    tool = guide.REPO / "packaging/linux/dt-setup/update-site.py"
    module = runpy.run_path(str(tool))
    update = object.__new__(module["SiteUpdate"])
    update.stages = base / "stages"
    update.stages.mkdir(mode=0o700)
    state = base / "operator-state.json"
    versions = base / "dt-versions"
    manifest = b"fixture release manifest\n"
    active = str(versions / ("release-" + hashlib.sha256(manifest).hexdigest()))
    write_json(state, {"active": active})
    update.args = SimpleNamespace(version="1.2.3", previous_config=None, previous_version="1.1.4",
                                  site_values=base / "site.json")
    active_version = ["1.1.5+fixture"]
    update.json_command = lambda *_: {"version": active_version[0]}
    update.command = lambda *_: None
    saved = {}
    update.save = lambda **fields: saved.update(fields)

    def make_candidate(name):
        release = update.stages / name
        release.mkdir(mode=0o700)
        bundle = release / module["BUNDLE"]
        bundle.mkdir(mode=0o700)
        (bundle / "SHA256SUMS").write_bytes(manifest)
        config = bundle / module["CONFIG"]
        config.write_bytes(b"fixture settings\n")
        return config

    def reject(count):
        try:
            update.server_before()
        except module["UpdateError"] as exc:
            assert "후보 {}개".format(count) in str(exc), str(exc)
        else:
            raise AssertionError("Discovery accepted an ambiguous or missing configuration.")

    update.log = StringIO()
    overrides = {"VERSIONS": versions, "OPERATOR_STATE": state, "PENDING": base / "pending",
                 "active_publish": lambda: active}
    with patch.dict(update.server_before.__func__.__globals__, overrides):
        for bad_ver, expected_msg in (
            ("1.1.5+fixture", "1.2.0 미만 서버(현재 1.1.5)"),
            ("1.2.3+fixture", "이미 같은 버전(1.2.3)"),
            ("1.2.4+fixture", "더 높은 버전"),
        ):
            active_version[0] = bad_ver
            try:
                update.server_before()
            except module["UpdateError"] as exc:
                assert expected_msg in str(exc), str(exc)
                assert not saved
            else:
                raise AssertionError("Preflight accepted unsupported server version: " + bad_ver)
        active_version[0] = "1.2.0+fixture"
        reject(0)
        first = make_candidate("release-1.2.0")
        update.server_before()
        assert saved["previous_config"] == str(first) and saved["previous_version"] == "1.2.0"
        second = make_candidate("release-other")
        reject(2)
        assert str(first) in update.log.getvalue() and str(second) in update.log.getvalue()
        update.args.previous_config = second
        update.server_before()
        assert saved["previous_config"] == str(second)


def check_prepare_tools(base, site_values):
    site_values = deepcopy(site_values)
    home = base / "운영 홈"
    home.mkdir()
    site_values["server"]["archive"] = str(base / "승인 번들.tar.gz")
    archive = Path(site_values["server"]["archive"])
    source = base / "tool-fixture.py"

    def prepare(version):
        records = {guide.SERVER: (archive.stat().st_size, checksums.digest(archive)),
                   "launcher-linux-x64.zip": (1, "c" * 64),
                   guide.WINDOWS_PORTABLE: (1, "b" * 64), "prepare-launcher-folder.ps1": (1, "e" * 64)}
        for platform in ("linux", "windows"):
            package = "ue-dt-launcher-{}-{}-x64".format(version, platform)
            records[package + ".zip"] = (1, "d" * 64)
            records[package + ".release.json"] = (1, "e" * 64)
        values = dict(site_values)
        for section in ("windows", "windowsPc2"):
            values[section] = dict(values[section], version=version, commit=COMMIT)
        rendered = guide.render(version, "`fixture`", COMMIT, records, values, previous_version="1.1.5",
                                tool_hashes=guide.server_tool_hashes(archive),
                                linux_setup_members=dict.fromkeys(guide.LINUX_SETUP_FILES, (1, "c" * 64)))
        commands = re.findall(r"```bash\n(.*?)\n```", rendered, re.S)
        command, = [block for block in commands if "<<'UEDT_PREPARE'" in block]
        assert '"$HOME/uedt-tools-{}-{}"'.format(version, records[guide.SERVER][1]) in command
        result = subprocess.run(["bash", "-c", command], env=dict(os.environ, HOME=str(home)),
                                capture_output=True, encoding="utf-8")
        destination = home / ("uedt-tools-" + version + "-" + records[guide.SERVER][1])
        return result, destination

    def preparation_log():
        logs = (path for path in home.glob(".uedt-tool-prepare.*.log") if not path.name.endswith(".share.log"))
        return max(logs, key=lambda path: path.stat().st_mtime_ns).read_text(encoding="utf-8")

    source.write_text("approved fixture\n", encoding="utf-8")
    manifest = base / "SHA256SUMS"
    manifest.write_text("".join("{}  {}\n".format(checksums.digest(source), name)
                                for name in guide.SERVER_TOOLS), encoding="ascii")
    with archive.open("wb") as stream, tarfile.TarFile.gzopen(None, mode="w", fileobj=stream) as bundle:
        for name in guide.SERVER_TOOLS:
            bundle.add(source, arcname="ue-dt-server-rhel84/" + name)
        bundle.add(manifest, arcname="ue-dt-server-rhel84/SHA256SUMS")
    site_values["server"]["previousVersion"] = "1.1.5"
    first, target = prepare(VERSION)
    assert first.returncode == 0 and first.stdout.startswith("OK stage=prepare log="), first.stderr
    tool = target / "update-site.py"
    initial = tool.stat().st_ino
    repeat, _ = prepare(VERSION)
    assert repeat.returncode == 0 and tool.stat().st_ino == initial, repeat.stderr
    for name in ("argparse.py", ".extra.py", "__pycache__"):
        entry = target / name
        if name == "__pycache__":
            entry.mkdir()
        else:
            entry.write_bytes(b"unapproved fixture")
        rejected, _ = prepare(VERSION)
        assert rejected.returncode and not rejected.stdout
        assert "단계: prepare" in rejected.stderr and "로그: " in rejected.stderr
        assert "파일 목록" in preparation_log() and entry.exists()
        if entry.is_dir():
            entry.rmdir()
        else:
            entry.unlink()
    saved_manifest = target / "SHA256SUMS"
    original = saved_manifest.read_bytes()
    saved_manifest.write_bytes(b"replacement manifest")
    rejected, _ = prepare(VERSION)
    assert rejected.returncode and saved_manifest.read_bytes() == b"replacement manifest"
    saved_manifest.write_bytes(original)
    tool.write_text("preserve existing\n", encoding="utf-8")
    altered, _ = prepare(VERSION)
    assert altered.returncode and "update-site.py: FAILED" in preparation_log()
    assert tool.read_text(encoding="utf-8") == "preserve existing\n"
    later, new_target = prepare("1.1.7")
    assert later.returncode == 0 and new_target != target, later.stderr
    assert (new_target / tool.name).read_bytes() == source.read_bytes()
    assert tool.read_text(encoding="utf-8") == "preserve existing\n" and not list(home.glob(".uedt-tools.*"))
    linked = home / ("uedt-tools-1.1.8-" + checksums.digest(archive))
    linked.symlink_to(new_target, target_is_directory=True)
    rejected, _ = prepare("1.1.8")
    assert rejected.returncode and linked.is_symlink() and (new_target / tool.name).read_bytes() == source.read_bytes()


def check_legacy_slot_confirmation(base):
    home = base / "legacy slot home"
    state_dir = home / "launcher-update-state"
    state_dir.mkdir(parents=True)
    launcher = home / "UeDtLauncher"
    launcher.write_text(
        '#!/bin/sh\nif [ "$1" = run ]; then exit 0; fi\n'
        'printf "Unknown command. Use --help to list supported commands.\\n" >&2\nexit 1\n', encoding="ascii")
    launcher.chmod(0o700)
    config = home / "launcher.config.json"
    write_json(config, {})
    version = "1.2.0"
    slot = dict(version=version, manifestHash="b" * 64, origin="https://example.invalid")
    candidate = home / "launcher-versions" / (version + "-" + slot["manifestHash"]) / launcher.name
    candidate.parent.mkdir(parents=True)
    candidate.write_text('#!/bin/sh\nprintf "%s\\n" "$1" >>"$SLOT_CALLS"\n', encoding="ascii")
    candidate.chmod(0o700)
    sha = checksums.digest(candidate)
    approved = {launcher.name: sha, "UeDtLauncher.Developer": sha}
    attempt = "c" * 32
    proof = state_dir / (attempt + ".confirmed")
    write_json(state_dir / "general.json", dict(schema=1, active=slot, acceptedAttempt=attempt))
    calls = home / "slot-calls"
    guard = guide.blocks.read_values("linux", version, COMMIT, "values")
    env = dict(os.environ, HOME=str(home), SLOT_CALLS=str(calls), UEDT_OPERATOR_PARENT="1")
    for receipt, hashes, diagnostic in (
        (None, approved, "승인 확인 기록이 없습니다"),
        (dict(attempt=attempt, slot=dict(slot, manifestHash="d" * 64), pid=100), approved,
         "활성 슬롯과 승인 확인 기록이 일치하지 않습니다"),
        (dict(attempt=attempt, slot=slot, pid=100), dict(approved, UeDtLauncher="e" * 64),
         "승인된 배포본과 다릅니다"),
    ):
        if receipt is not None:
            write_json(proof, receipt)
        for build_block in (guide.blocks.linux_update, guide.blocks.linux_cleanup):
            block = build_block(version, COMMIT, hashes).replace(
                guard, "values=" + shlex.quote(str(launcher) + "\n" + str(config)))
            result = subprocess.run(["bash", "-c", block], env=env, capture_output=True, encoding="utf-8")
            assert result.returncode == 1 and not result.stdout and diagnostic in result.stderr, result
            assert not calls.exists(), "The legacy block executed an unapproved slot executable"
        query = guide.blocks.linux_installed_apps(version, COMMIT, hashes).replace(
            guard, "values=" + shlex.quote(str(launcher) + "\n" + str(config)))
        result = subprocess.run(["bash", "-ec", query + '\nprintf "ALIVE:%s\\n" "$?"'],
                                env=env, capture_output=True, encoding="utf-8")
        assert result.returncode == 0 and result.stdout == "ALIVE:1\n", result
        assert len(result.stderr.splitlines()) == 1 and "FAIL 활성 런처" in result.stderr, result
        assert not calls.exists(), "The installed-apps block executed an unapproved slot executable"

    write_json(proof, dict(attempt=attempt, slot=slot, pid=100))
    query = guide.blocks.linux_installed_apps(version, COMMIT, approved).replace(
        guard, "values=" + shlex.quote(str(launcher) + "\n" + str(config)))
    subprocess.run(["bash", "-ec", query], env=env, check=True)
    assert calls.read_text(encoding="ascii") == "installed-apps\n"

    launcher.write_text(
        '#!/bin/sh\nif [ "$1" = --active-launcher-path ]; then echo launcher-slot-absent >&2; exit 8; fi\n'
        'printf "%s %s\\n" "$1" "$2"\n', encoding="ascii")
    result = subprocess.run(["bash", "-ec", query], env=env, capture_output=True, encoding="utf-8")
    assert result.returncode == 0 and result.stdout == "installed-apps --config\n" and not result.stderr, result

    extra = home / "operator-notes.txt"
    extra.write_text("preserve", encoding="utf-8")
    bootstrap = """#!/bin/sh
if [ "$1" = run ]; then
    if [ -f "$HOME/operator-notes.txt" ]; then
        printf 'operator-notes.txt\n'
        test -t 0 || exit 19
        printf '계속 설치하려면 y를 입력하세요 [y/N] '
        read -r answer
        test "$answer" = y || exit 20
        mv -- "$HOME/operator-notes.txt" "$HOME/operator-notes.previous"
    fi
    exit 0
fi
printf 'Unknown command. Use --help to list supported commands.\n' >&2
exit 1
"""
    launcher.write_text(bootstrap, encoding="utf-8")
    candidate.write_text('#!/bin/sh\nif [ "$1" = --build-info ]; then printf "%s\\n" "$BUILD_FIXTURE"; '
                         'else printf "OK active=1.2.0 doctor=ok log=fixture\\n"; fi\n', encoding="ascii")
    approved[launcher.name] = checksums.digest(candidate)
    write_json(proof, dict(attempt=attempt, slot=slot, pid=100))
    update = guide.blocks.linux_update(version, COMMIT, approved).replace(
        guard, "values=" + shlex.quote(str(launcher) + "\n" + str(config)))
    build = json.dumps(dict(version=version + "+" + COMMIT, edition="General", platform="linux-x64"))
    output = import_module("test-launcher-self-update").approve_linux_archive(
        ["bash", "-ec", update], dict(env, BUILD_FIXTURE=build), home, extra.name)
    assert "OK active=1.2.0 doctor=ok" in output
    assert (home / "operator-notes.previous").read_text(encoding="utf-8") == "preserve"


def linux_setup_blocks(document):
    chapter = document.split("## 4.", 1)[1].split("## 5.", 1)[0]
    blocks = re.findall(r"```bash\n(.*?)\n```", chapter, re.S)
    assert len(blocks) == 10 and all(len(block.splitlines()) <= 5 for block in blocks)
    return blocks


def check_linux_blocks(base, public, assets):
    home = base / "linux guide home"
    home.mkdir(mode=0o700)
    env = dict(os.environ, HOME=str(home))
    prep_perms, install, _, resume, reject, run, *_ = linux_setup_blocks(public)
    assert "chmod go-w -- " in prep_perms and "! -L" in prep_perms and "-O" in prep_perms
    assert "pc_name=demo-linux-pc" in install
    assert "pc_name=''" in resume and resume == install.replace("pc_name=demo-linux-pc", "pc_name=''", 1)
    assert "pc_name=''" in reject and "rejection=''" in reject and '"${rejection:-}"' in reject
    install_real = install.replace("pc_name=demo-linux-pc", "pc_name=fixture-linux-pc", 1)

    # 4장 1단계 권한 준비 블록: 링크·다른 소유자·없는 파일 검증
    prep_home = base / "prep-perms-home"
    prep_home.mkdir(mode=0o700)
    prep_env = dict(os.environ, HOME=str(prep_home))
    # 없는 반입 폴더·파일 보고
    missing_prep = subprocess.run(["bash", "-c", prep_perms], env=prep_env, capture_output=True, encoding="utf-8")
    assert "폴더 없음" in missing_prep.stderr and "uedt-upload" in missing_prep.stderr, missing_prep
    # 상위 폴더(.local/share, uedt-upload)가 링크이면 링크 대상과 그 하위 파일을 건드리지 않음
    sym_home = base / "prep-perms-sym-home"
    sym_home.mkdir(mode=0o700)
    sym_env = dict(os.environ, HOME=str(sym_home))
    outside_dir = base / "outside-target-dir"
    outside_dir.mkdir(mode=0o700)
    outside_dir.chmod(0o775)
    outside_file = outside_dir / "company-enrollment.json"
    outside_file.write_text("{}", encoding="utf-8")
    outside_file.chmod(0o664)
    outside_zip = outside_dir / "launcher-linux-x64.zip"
    outside_zip.write_bytes(b"zip")
    outside_zip.chmod(0o664)
    (sym_home / "uedt-upload").symlink_to(outside_dir)
    (sym_home / ".local").mkdir(mode=0o700)
    (sym_home / ".local/share").symlink_to(outside_dir)
    sym_dir_res = subprocess.run(["bash", "-c", prep_perms], env=sym_env, capture_output=True, encoding="utf-8")
    assert "링크" in sym_dir_res.stderr, sym_dir_res
    assert stat.S_IMODE(outside_dir.lstat().st_mode) == 0o775
    assert stat.S_IMODE(outside_file.lstat().st_mode) == 0o664
    assert stat.S_IMODE(outside_zip.lstat().st_mode) == 0o664
    (sym_home / "uedt-upload").unlink()
    (sym_home / ".local/share").unlink()
    # 실제 uedt-upload 폴더 안의 파일이 링크이면 대상 파일을 건드리지 않고, 빠진 파일도 보고
    (sym_home / "uedt-upload").mkdir(mode=0o700)
    (sym_home / "uedt-upload/company-enrollment.json").symlink_to(outside_file)
    sym_file_res = subprocess.run(["bash", "-c", prep_perms], env=sym_env, capture_output=True, encoding="utf-8")
    assert "링크" in sym_file_res.stderr and "반입 파일 없음" in sym_file_res.stderr, sym_file_res
    assert "launcher-linux-x64.zip" in sym_file_res.stderr, sym_file_res
    assert stat.S_IMODE(outside_file.lstat().st_mode) == 0o664
    # 하드 링크 파일(링크 수 > 1)은 외부 원본을 chmod하지 않고 경로와 링크 수를 보고
    (sym_home / "uedt-upload/company-enrollment.json").unlink()
    os.link(str(outside_file), str(sym_home / "uedt-upload/company-enrollment.json"))
    os.link(str(outside_zip), str(sym_home / "uedt-upload/launcher-linux-x64.zip"))
    hard_res = subprocess.run(["bash", "-c", prep_perms], env=sym_env, capture_output=True, encoding="utf-8")
    assert "하드 링크" in hard_res.stderr and "company-enrollment.json" in hard_res.stderr, hard_res
    assert "launcher-linux-x64.zip" in hard_res.stderr, hard_res
    assert stat.S_IMODE(outside_file.lstat().st_mode) == 0o664
    assert stat.S_IMODE(outside_zip.lstat().st_mode) == 0o664
    # 다른 소유자(/tmp)를 HOME으로 주면 chmod 없이 관리자 요청 안내
    other_owner_res = subprocess.run(["bash", "-c", prep_perms], env=dict(os.environ, HOME="/tmp"),
                                     capture_output=True, encoding="utf-8")
    assert "소유자 다름" in other_owner_res.stderr, other_owner_res
    missing = subprocess.run(["bash", "-c", install], env=env, capture_output=True, encoding="utf-8")
    assert missing.returncode != 0
    operator_error(missing.stderr, "linux-prepare", missing.returncode)
    assert not any(home.iterdir())
    upload = home / "uedt-upload"
    upload.mkdir()
    copied_zip = upload / "launcher-linux-x64.zip"
    approved = (assets / copied_zip.name).read_bytes()
    copied_zip.write_bytes(approved + b"unapproved")
    damaged = subprocess.run(["bash", "-c", install], env=env, capture_output=True, encoding="utf-8")
    assert damaged.returncode != 0
    share = operator_error(damaged.stderr, "linux-prepare", damaged.returncode)
    assert b"launcher-linux-x64.zip: FAILED" in share.with_name(share.name.removesuffix(".share.log")).read_bytes()
    assert set(home.iterdir()) == {upload}
    copied_zip.write_bytes(approved)
    installed = home / "uedt-launcher"
    installed.mkdir()
    profile = installed / "company-enrollment.json"
    profile.write_text("preserve registration", encoding="utf-8")

    def paste(command, before="", injected=None):
        lines = command.splitlines()
        if injected:
            lines.insert(injected[0], injected[1])
        return subprocess.run(["bash", "-ec", before + "\n" + "\n".join(lines) +
                               '\nprintf "still here: %s\\n" "$?"'],
                              env=env, capture_output=True, encoding="utf-8", check=True)

    def setup_error(result, rc=2, stage="linux-setup"):
        assert result.stdout.splitlines()[-1] == "still here: " + str(rc), result
        operator_error(result.stderr, stage, rc)
        assert "modified wrapper ran" not in result.stdout + result.stderr
        assert "modified helper ran" not in result.stdout + result.stderr
        assert set(home.iterdir()) == {installed, upload}
        assert profile.read_text(encoding="utf-8") == "preserve registration"

    placeholder = paste(install)
    setup_error(placeholder, rc=1)
    assert "자리표시" in placeholder.stderr
    existing = paste(install_real)
    setup_error(existing, rc=1)
    assert "\uae30\uc874 \uacbd\ub85c\ub97c \ubcf4\uc874" in existing.stderr
    for command in (install, run):
        for change in (
            'printf x >> "$linux_tools/rollout-linux-step.sh"',
            'printf x | dd of="$linux_tools/rollout-linux-step.sh" bs=1 count=1 conv=notrunc 2>/dev/null',
        ):
            setup_error(paste(command, injected=(3, change)))

    replace_while_hashing = """sha256sum() {
    if [[ $1 == -- ]]; then
        printf "printf 'modified wrapper ran\\n'\n" > "$linux_tools/rollout-linux-step.sh"
    fi
    command sha256sum "$@"
}"""
    replacement = paste(install_real, before=replace_while_hashing)
    setup_error(replacement, rc=1)
    assert "\uae30\uc874 \uacbd\ub85c\ub97c \ubcf4\uc874" in replacement.stderr

    replace_dependencies = """sha256sum() {
    command sha256sum "$@" || return
    if [[ $1 == --strict && $2 == --check && $3 == --status ]]; then
        printf "printf 'modified helper ran\\n'\n" > "$REVIEW_ORIGINAL/operator-error.sh"
        printf "print('modified helper ran')\n" > "$REVIEW_ORIGINAL/rollout-linux-install.py"
    fi
}
export -f sha256sum"""
    replacement = paste(install_real, before=replace_dependencies,
                        injected=(4, 'export REVIEW_ORIGINAL="$linux_tools"'))
    setup_error(replacement, rc=1)
    assert "\uae30\uc874 \uacbd\ub85c\ub97c \ubcf4\uc874" in replacement.stderr

    setup_error(paste(install, before="python3() { return 127; }"), rc=127, stage="linux-prepare")
    for command in (install, run):
        for name in guide.LINUX_SETUP_FILES:
            if name == guide.LINUX_SETUP_WRAPPER:
                continue  # The approved wrapper snapshot already passed its pin.
            setup_error(paste(command, injected=(4, 'printf x >> "$linux_tools/{}"'.format(name))))
        setup_error(paste(command, injected=(4, 'mv -- "$linux_tools" "$linux_tools.invalid"; linux_tools+=.invalid; scratch="$linux_tools/call"')))

    bootstrap = installed / "UeDtLauncher"
    bootstrap.write_text('#!/bin/sh\ncase "$1" in\n  run) exit 0;;\n'
                         '  --active-launcher-path) printf "%s\\n" "$ACTIVE_FIXTURE";;\nesac\n', encoding="ascii")
    bootstrap.chmod(0o700)
    slot = home / "slot"
    slot.mkdir()
    active = slot / bootstrap.name
    active.write_text('#!/bin/sh\nprintf "%s\\n" "$1" >>"$TRIAL_CALLS"\n'
                      'case "$1" in\n  --build-info) printf "%s\\n" "$BUILD_FIXTURE";;\n'
                      '  update-check) printf "FAIL stage=doctor rc=6 log=fixture\\n"; exit 6;;\nesac\n', encoding="ascii")
    active.chmod(0o700)
    calls = home / "candidate-calls.txt"
    version = "1.1.7"
    launcher_config = bootstrap.with_name("launcher.config.json")
    write_json(launcher_config, {})
    block = guide.blocks.linux_update(version, COMMIT)
    input_guard = guide.blocks.read_values("linux", version, COMMIT, "values")
    block = block.replace(input_guard, "values=" + shlex.quote(str(bootstrap) + "\n" + str(launcher_config)))
    build = {"version": version + "+" + COMMIT, "edition": "General", "platform": "linux-x64"}
    for info, rc, stage, expected in [
        (dict(build, version="1.1.6+" + COMMIT), 1, "build", ["--build-info"]),
        (dict(build, version=version + "+" + "b" * 40), 1, "build", ["--build-info"]),
        (dict(build, edition="Developer"), 1, "build", ["--build-info"]),
        (build, 6, "doctor", ["--build-info", "update-check"]),
    ]:
        calls.write_text("", encoding="ascii")
        result = subprocess.run(["bash", "-c", block], capture_output=True, encoding="utf-8",
                                env=dict(env, ACTIVE_FIXTURE=str(active), TRIAL_CALLS=str(calls),
                                         BUILD_FIXTURE=json.dumps(info)))
        assert result.returncode == rc, result
        operator_error(result.stderr, stage, rc)
        assert calls.read_text(encoding="ascii").splitlines() == expected

    bootstrap.write_text('#!/bin/sh\ncase "$1" in\n  run) printf "run stdout\\n"; printf "run stderr\\n" >&2;;\n'
                         '  --active-launcher-path) printf "%s\\n" "$ACTIVE_FIXTURE";;\nesac\n', encoding="ascii")
    active.write_text('#!/bin/sh\ncase "$1" in\n'
                      '  --build-info) printf "%s\\n" "$BUILD_FIXTURE";;\n'
                      '  update-check) printf "OK active=1.1.7 doctor=ok log=fixture\\n";;\nesac\n', encoding="ascii")
    success = subprocess.run(["bash", "-c", block], capture_output=True,
                             env=dict(env, ACTIVE_FIXTURE=str(active), BUILD_FIXTURE=json.dumps(build)))
    assert success.returncode == 0 and not success.stderr, success
    assert success.stdout == b"run stdout\nrun stderr\nrun stdout\nrun stderr\nOK active=1.1.7 doctor=ok log=fixture\n"
    if sys.platform.startswith("linux"):
        state = bootstrap.parent / "launcher-update-state"
        transfer = bootstrap.parent / "staging" / "launcher" / "transfer-linux-x64-general"
        transfer.mkdir(parents=True)
        state.mkdir()
        directories = [state, transfer.parent.parent, transfer.parent, transfer]
        setup = dict(env, ACTIVE_FIXTURE=str(active), BUILD_FIXTURE=json.dumps(build))
        snapshot_tree = runpy.run_path(str(Path(__file__).with_name("test-linux-portable-install.py")))["snapshot_tree"]
        for content in (json.dumps({"stagingDir": "staging"}), "{"):
            launcher_config.write_text(content, encoding="utf-8")
            before = snapshot_tree([bootstrap.parent])
            bypassed = subprocess.run(["bash", "-c", block], capture_output=True, env=setup)
            assert bypassed.returncode == 0 and bypassed.stdout == success.stdout, bypassed
            assert snapshot_tree([bootstrap.parent]) == before

        unreadable = bootstrap.parent / "launcher-versions"
        unreadable.mkdir(mode=0)
        bypassed = subprocess.run(["bash", "-c", block], capture_output=True, env=setup)
        assert bypassed.returncode == 0 and bypassed.stdout == success.stdout and stat.S_IMODE(unreadable.stat().st_mode) == 0
        unreadable.rmdir()

        for directory in directories:
            directory.chmod(0o775)
        overlap = str(state / "general")
        for content, reason in [
                ("{", str(launcher_config)),
                (json.dumps({"LogDir": "launcher-update-state/general"}), "logDir"),
                (json.dumps({"installDir": "staging"}), "installDir"),
                (json.dumps({"portableInstallLayouts": {"short/track/demo/prod/stable/linux-x64": overlap}}),
                 "portableInstallLayouts"),
                (json.dumps({"portableInstallLocations": {"legacy/demo/linux-x64": {
                    "installDirectory": overlap, "generation": "a" * 32}}}), "portableInstallLocations"),
        ]:
            launcher_config.write_text(content, encoding="utf-8")
            before = snapshot_tree([bootstrap.parent])
            refused = subprocess.run(["bash", "-c", block], capture_output=True, encoding="utf-8", env=setup)
            assert refused.returncode == 1 and reason in refused.stderr and "run stdout" not in refused.stdout, refused
            assert snapshot_tree([bootstrap.parent]) == before, (content, refused)

        write_json(launcher_config, {"installDir": "app", "portableShortInstallRoot": "app", "logDir": "logs",
                                    "stateRootDir": ".state", "stagingDir": "staging", "backupDir": "launcher-versions"})
        corrected = subprocess.run(["bash", "-c", block], capture_output=True, encoding="utf-8", env=setup)
        assert corrected.returncode == 0 and not corrected.stderr, corrected
        assert all(str(directory) in corrected.stdout and directory.stat().st_mode & 0o777 == 0o755
                   for directory in directories)
        repeated = subprocess.run(["bash", "-c", block], capture_output=True, env=setup)
        assert repeated.returncode == 0 and repeated.stdout == success.stdout, repeated
        state.chmod(0o775)
        app = bootstrap.parent / "app"
        write_json(launcher_config, {
            "PortableInstallLayouts": {"short/track/demo/prod/stable/linux-x64": str(app / "demo"),
                                       "short/track/Demo/prod/stable/linux-x64": str(app / "Demo")},
            "PortableInstallLocations": {"legacy/demo/linux-x64": {"installDirectory": str(app / "demo"), "generation": "a" * 32},
                                         "legacy/Demo/linux-x64": {"InstallDirectory": str(app / "Demo"), "generation": "b" * 32}},
        })
        distinct = subprocess.run(["bash", "-c", block], capture_output=True, encoding="utf-8", env=setup)
        assert distinct.returncode == 0 and str(state) in distinct.stdout and stat.S_IMODE(state.stat().st_mode) == 0o755, distinct
        outside = bootstrap.parent / "unrelated-folder"
        outside.mkdir()
        outside.chmod(0o775)
        state.rmdir()
        state.symlink_to(outside, target_is_directory=True)
        rejected = subprocess.run(["bash", "-c", block], capture_output=True, encoding="utf-8", env=setup)
        assert rejected.returncode == 1 and str(state) in rejected.stderr and outside.stat().st_mode & 0o777 == 0o775, rejected
        state.unlink()

    cleanup = guide.blocks.linux_cleanup(version, COMMIT).replace(
        input_guard, "values=" + shlex.quote(str(bootstrap) + "\n" + str(profile)))
    bootstrap.write_text('#!/bin/sh\ncase "$1" in\n'
                         '  --active-launcher-path) printf "%s\\n" "$LOOKUP_REASON" >&2; exit "$LOOKUP_RC";;\n'
                         '  log) printf "OK cleanup %s\\n" "$4";;\nesac\n', encoding="ascii")
    fresh = subprocess.run(["bash", "-c", cleanup], capture_output=True, encoding="utf-8",
                           env=dict(env, LOOKUP_RC="8", LOOKUP_REASON="launcher-slot-absent"))
    assert fresh.returncode == 0 and fresh.stdout == "OK cleanup " + str(profile) + "\n", fresh
    for rc in (1, 8):
        broken = subprocess.run(["bash", "-c", cleanup], capture_output=True, encoding="utf-8",
                                env=dict(env, LOOKUP_RC=str(rc), LOOKUP_REASON="slot checksum mismatch"))
        assert broken.returncode == rc and not broken.stdout and "slot checksum mismatch" in broken.stderr, broken
        operator_error(broken.stderr, "active-path", rc)

    fake = base / "guide-failing-launcher"
    fake.write_text("#!/bin/sh\nprintf '%s\\n' 'Authorization: Basic guide-fixture-secret' '입력 파일 없음' >&2\nexit 47\n",
                    encoding="utf-8")
    fake.chmod(0o700)
    result = paste(run, injected=(4, "launcher=" + shlex.quote(str(fake))))
    assert result.stdout.splitlines()[-1] == "still here: 47", result
    assert result.stderr.startswith("Authorization: Basic guide-fixture-secret\n입력 파일 없음\n")
    assert "guide-fixture-secret" not in result.stderr.split("===== 오류", 1)[1]
    assert "guide-fixture-secret" not in operator_error(result.stderr, "run", 47).read_text(encoding="utf-8")


def check_empty_home_pastes(base, guide_text):
    blocks = re.findall(r"```bash\n(.*?)\n```", guide_text, re.S)
    assert blocks
    for block in blocks:
        result = subprocess.run(["bash", "-ec", block + '\nprintf "PASTE-END:%s\\n" "$?"'],
                                stdin=subprocess.DEVNULL, cwd=base, env=dict(os.environ, HOME=""),
                                capture_output=True, encoding="utf-8", timeout=15)
        assert result.returncode == 0 and "PASTE-END:" in result.stdout, (block[-300:], result)


def fixture_login_env(home, bin_dir):
    bin_dir.mkdir()
    shim = bin_dir / "python3"
    shim.write_text("#!" + sys.executable + "\n" +
                    "import os, pwd, runpy, sys\nfrom types import SimpleNamespace\n"
                    "name = pwd.getpwuid(os.getuid()).pw_name\n"
                    "pwd.getpwuid = lambda uid: SimpleNamespace(pw_dir=os.environ['HOME'], pw_name=name)\n"
                    "sys.argv = sys.argv[3:]\nrunpy.run_path(sys.argv[0], run_name='__main__')\n", encoding="utf-8")
    shim.chmod(0o700)
    return dict(os.environ, HOME=str(home), PATH=str(bin_dir) + os.pathsep + os.environ["PATH"])


def check_staged_uploads(base, document, assets):
    home = base / "stage home"
    home.mkdir(mode=0o700)
    upload = home / "uedt-upload"
    upload.mkdir(mode=0o700)
    inbox = base / "ftp-inbox"
    files = {name: assets / name for name in (guide.SERVER, guide.SERVER + ".sha256")}
    launchers = {path.name: path for path in assets.glob("ue-dt-launcher-{}-*-x64.*".format(VERSION))}
    assert len(launchers) == 4
    for path in [*files.values(), *launchers.values()]:
        shutil.copyfile(path, upload / path.name)

    chapter = document.split("## 1.", 1)[1].split("## 2.", 1)[0]
    prepare, values, stage, *_ = re.findall(r"```bash\n(.*?)\n```", chapter, re.S)
    env = fixture_login_env(home, base / "stage-test-bin")
    commands = "\n".join((prepare, values, "ftp_inbox=" + shlex.quote(str(inbox)), stage))
    paste = import_module("test-operator-errors").interactive_bash
    output, share = paste(commands, env, "stage-launchers", 1)
    assert "SESSION-ALIVE:1" in output and "1장 2단계 사본 준비 블록" in output
    assert "FTP 바이너리" in output and "~/uedt-upload의 파일은 그대로 두세요" in output
    for name, path in launchers.items():
        assert (upload / name).read_bytes() == path.read_bytes()
        assert name in output and name in share.read_text(encoding="utf-8")
        assert str(inbox / name.removesuffix(".release.json").removesuffix(".zip")) + "/" in output
        (upload / name).unlink()
    for name, path in launchers.items():
        folder = inbox / name.removesuffix(".release.json").removesuffix(".zip")
        folder.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(path, folder / name)
    missing_sidecar = next(inbox.glob("*windows-x64/*.release.json"))
    metadata = missing_sidecar.read_bytes()
    missing_sidecar.unlink()
    output, _ = paste(commands, env, "stage-launchers", 1)
    assert str(missing_sidecar.parent) + "/" in output
    assert set(path.name for path in upload.iterdir()) == files.keys()
    missing_sidecar.write_bytes(metadata)
    passed = subprocess.run(["bash", "-ec", commands + '\nprintf "SESSION-ALIVE:%s\\n" "$?"'],
                            env=env, capture_output=True, encoding="utf-8", timeout=20)
    assert passed.returncode == 0 and "OK stage=stage-launchers" in passed.stdout, passed
    assert passed.stdout.endswith("SESSION-ALIVE:0\n")
    assert {path.name for path in upload.iterdir()} == (files.keys() | launchers.keys())
    for name, path in (files | launchers).items():
        assert (upload / name).read_bytes() == path.read_bytes()


def check_package_failures(base, blocks):
    # Substitute only the deployment dependency and login-home lookup. The
    # generated Bash, bundle manifest validation and error handling still run.
    home = base / "package-failure-home"
    home.mkdir(mode=0o700)
    tool = home / "fixture-tools"
    tool.mkdir(mode=0o700)
    for name in ("rollout-guide.py", "operator_error.py"):
        (tool / name).write_bytes((guide.REPO / "scripts" / name).read_bytes())
    (tool / "rollout-package.py").write_text(
        "import sys\nprint('Authorization: Basic fixture-package-secret', file=sys.stderr)\n"
        "print('외부 명령 오류', file=sys.stderr)\nsys.exit(47)\n", encoding="utf-8")
    (tool / "SHA256SUMS").write_text(
        "".join("{}  {}\n".format(checksums.digest(file), file.name) for file in sorted(tool.iterdir())),
        encoding="ascii", newline="\n")
    for file in tool.iterdir():
        file.chmod(0o600)
    env = fixture_login_env(home, base / "package-test-bin")
    stage_blocks = [block for block in blocks if 'rollout-guide.py" package-' in block]
    for command in stage_blocks:
        match = re.search(r'rollout-guide\.py" package-([a-z-]+) ([a-f0-9]{64})', command)
        command = re.sub(r'(?m)^  tool=.*$', '  tool="$HOME/fixture-tools"', command)
        command = command.replace(match[2], checksums.digest(tool / "SHA256SUMS"))
        # The launcher digest is the only single-quoted SHA in a step.
        command = re.sub(r"'[a-f0-9]{64}'", "'" + checksums.digest(tool / "rollout-guide.py") + "'", command)
        run = subprocess.run(["bash", "-ec", command + '\nprintf "still here: %s\\n" "$?"'],
                             env=env, capture_output=True, encoding="utf-8")
        assert run.returncode == 0 and run.stdout == "still here: 47\n", run
        assert "fixture-package-secret" not in run.stderr and "외부 명령 오류" in run.stderr, run
        log = operator_error(run.stderr, match[1], 47)
        assert log.parent == home and "fixture-package-secret" not in log.read_text(encoding="utf-8")
        original = log.with_name(log.name.removesuffix(".share.log"))
        assert "fixture-package-secret" in original.read_text(encoding="utf-8")
        if match[1] == "intake":
            import_module("test-operator-errors").interactive_bash(command, env, "intake", 47)
    eof = subprocess.run(["bash", "-ec", blocks[2] + '\nprintf "%s\\n" "$package_answer"'],
                         env=env, input="", capture_output=True, encoding="utf-8")
    assert eof.returncode == 0 and eof.stdout == "\n", eof


def check_windows_blocks(base, public, assets):
    update = public.split("## 5.", 1)[1].split("## 6.", 1)[0]
    setup = public.split("## 6.", 1)[1].split("## 7.", 1)[0]
    assert "```powershell" not in update and "업데이트 확인" in update
    values, trust, admin, install, start = re.findall(r"```powershell\n(.*?)\n```", setup, re.S)
    assert 20 <= len(trust.splitlines()) <= 40
    assert all(1 <= len(block.splitlines()) <= 8 for block in (values, admin, install, start))
    work = base / "windows-guide-failures"
    work.mkdir()
    upload = work / "incoming"
    upload.mkdir()
    destination = work / "새 폴더"
    for name in (guide.WINDOWS_PORTABLE, "prepare-launcher-folder.ps1"):
        (upload / name).write_bytes((assets / name).read_bytes())
    (upload / "company-enrollment.json").write_bytes(b'{"fixture":true}')
    values = re.sub(r"(?m)^    (Upload|Install) = .+$",
                    lambda match: "    {} = {}".format(match[1], guide.ps(str(upload if match[1] == "Upload" else destination))),
                    values)
    script = work / "paste.ps1"
    def shell(*commands):
        script.write_text("\n".join(commands) + "\nexit $LASTEXITCODE\n", encoding="utf-8-sig")
        return subprocess.run(["powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", str(script)],
                              env=dict(os.environ, TEMP=str(work), TMP=str(work)), capture_output=True)
    missing = shell(trust)
    assert missing.returncode == 1 and not missing.stdout
    operator_error(missing.stderr, "windows-prepare", 1)
    checksum = checksums.digest(assets / guide.WINDOWS_PORTABLE)
    altered = shell(values, trust.replace(checksum, "a" * 64))
    assert altered.returncode == 1 and not destination.exists()
    operator_error(altered.stderr, "windows-prepare", 1)
    ready = shell(values, trust, install)
    assert ready.returncode == 0 and b"OK stage=windows-setup" in ready.stdout, ready
    assert (destination / "UeDtLauncher.exe").read_bytes() == b"synthetic exe"
    assert (destination / "company-enrollment.json").read_bytes() == b'{"fixture":true}'
    approval = json.loads((destination / "launcher-base-approval.json").read_text(encoding="utf-8"))
    version, commit = re.search(r"-ApprovedBuild '([^+]+)\+([a-f0-9]{40})'", install).groups()
    assert approval == {"schemaVersion": 1, "executable": str(destination / "UeDtLauncher.exe"),
                        "build": f"{version}+{commit}", "sha256": checksums.digest(destination / "UeDtLauncher.exe")}
    observe_start = ("function Start-Process { param($FilePath) "
                     "if ($FilePath -ine (Join-Path $UedtSetup.Install 'UeDtLauncher.exe')) { throw 'wrong path' }; "
                     "Write-Output 'STARTED' }")
    launch_values = values.replace(guide.ps(str(destination)), guide.ps(str(work / "fresh launch")))
    started = shell(observe_start, launch_values, trust, install, start)
    assert started.returncode == 0 and b"STARTED" in started.stdout, started
    altered = shell(observe_start, values.replace(guide.ps(str(destination)), guide.ps(str(work / "modified launch"))),
                    trust, install, "Add-Content -LiteralPath $UedtInstalled.Exe -Value 'changed'", start)
    assert altered.returncode == 1 and b"STARTED" not in altered.stdout
    operator_error(altered.stderr, "windows-start", 1)
    existing = shell(values, trust, install)
    assert existing.returncode == 0 and (destination / "UeDtLauncher.exe").read_bytes() == b"synthetic exe", existing
    (destination / "unknown.txt").write_bytes(b"unrelated")
    unknown = shell(values, trust, install)
    assert unknown.returncode == 1 and b"unknown.txt" in unknown.stderr, unknown
    operator_error(unknown.stderr, "windows-setup", 1)
    for stage, block in (("prepare-folder", admin), ("windows-setup", install), ("windows-start", start)):
        result = shell(observe_start, "$global:LASTEXITCODE = 0", block)
        assert result.returncode == 1 and b"STARTED" not in result.stdout, result
        operator_error(result.stderr, stage, 1)
    for prior in ((values, trust), (values, trust, install, trust)):
        result = shell(observe_start, *prior, start)
        assert result.returncode == 1 and b"STARTED" not in result.stdout, result
        # The standalone launch error must survive a re-run of the trust block.
        operator_error(result.stderr[result.stderr.rindex("===== 오류".encode("utf-8")):], "windows-start", 1)

def check_private_permissions(staging):
    if os.name == "nt":
        from fixture_contract import owner, private_windows_acl
        private_windows_acl(staging)
        script = """
        $ErrorActionPreference = 'Stop'
        $trusted = @($env:UEDT_TEST_OWNER, 'S-1-5-18', 'S-1-5-32-544')
        foreach ($file in (Get-ChildItem -LiteralPath $env:UEDT_TEST_STAGE -File -Force)) {
            $acl = Get-Acl -LiteralPath $file.FullName
            $raw = [Security.AccessControl.RawSecurityDescriptor]::new($acl.GetSecurityDescriptorBinaryForm(), 0)
            if (!$acl.AreAccessRulesProtected -or $null -eq $raw.DiscretionaryAcl) { exit 1 }
            foreach ($ace in $raw.DiscretionaryAcl) {
                if ($ace.SecurityIdentifier.Value -notin $trusted) { exit 1 }
            }
        }"""
        subprocess.run(["powershell.exe", "-NoProfile", "-NonInteractive", "-Command", script],
                       env=dict(os.environ, UEDT_TEST_OWNER=owner(), UEDT_TEST_STAGE=str(staging)),
                       capture_output=True, check=True)
    else:
        assert stat.S_IMODE(staging.stat().st_mode) == 0o700
        assert all(stat.S_IMODE(path.stat().st_mode) == 0o600 for path in staging.iterdir())


def check_rollout_changes():
    direct = guide.rollout_changes("/fixture/ftp", "1.2.2", "1.2.1")
    skipped = guide.rollout_changes("/fixture/ftp", "1.2.2", "1.2.0")
    assert direct.startswith("## 지난 반영 뒤 바뀐 점 (1.2.1 → 1.2.2)")
    assert skipped.startswith("## 지난 반영 뒤 바뀐 점 (1.2.0 → 1.2.2)")
    assert all(line in skipped for line in direct.splitlines() if line.startswith("- "))
    assert "| 1.2.1 반영 |" not in direct and "| 1.2.1 반영 |" in skipped
    assert "| 1.1.7부터 |" in skipped and "/fixture/ftp/" in skipped
    assert "| 1.2.2 반영 |" in skipped and "활성 서버가 `1.2.0`" in skipped


def check_next_release_version(base, commit, version="1.3.0"):
    root = base / "next-release"
    public, private = root / "public", root / "private"
    private.mkdir(parents=True)
    public.mkdir()
    fixture(public, version, short_update=True)
    values = base / "next-site.json"
    staging = base / "next-staging"
    write_json(values, {name: definition[1] for name, definition in guide.short_rollout_guide.VALUES.items()})
    args = [sys.executable, guide.__file__, str(public), version, commit,
            "--tag", "fixture-next-release",
            "--public-output", str(public)]
    subprocess.run([*args, "--site-values", str(values), "--private-output", str(base / "next-private"),
                    "--private-staging", str(staging)], check=True)
    name = guide.guide_name(version, private=True)
    for path in (public / guide.guide_name(version), staging / name):
        future = path.read_text(encoding="utf-8")
        start = future.split("## 시작 버전과 바뀐 점\n", 1)[1].split("\n## ", 1)[0]
        if version == "1.3.0":
            assert "1.2.3, 1.2.4, 1.2.5에서 1.3.0으로 바로 올립니다. 중간 버전을 거치지 않아도 됩니다." in start
            assert "각 장비의 값은 설치할 때 입력" in start
            assert "여러 등록 중 이번에 갱신할 대상" in start
            assert "업데이트 실패 화면에서 전달용 지원 ID 하나" in start
        else:
            assert "1.2.3, 1.2.4, 1.2.5, 1.3.0에서 1.3.1로 바로 올립니다." in start
        assert "[7장 Windows 업데이트 복구](#step-7-3)" in future
        button = future.index("#### 복구 단추가 있을 때\n")
        manual = future.index("#### 이전 런처로 돌아왔고 복구 단추가 없을 때\n")
        assert button < manual
        assert "[다시 적용]을 누르면 같은 버전을 한 번 다시 시도합니다. 런처가 한 번 꺼졌다가 켜집니다." in future[button:manual]
        assert "r16-6-first-update-recovery-button" not in future
        recovery = future.split("#### 이전 런처로 돌아왔고 복구 단추가 없을 때\n", 1)[1].split("\n### ", 1)[0]
        assert "개발자판 기본 EXE" in recovery and f"버전이 `{version}`" in recovery
        assert "`active`, `previous`, `pending`, `trial`, `recovery`" in recovery
        assert all(text in recovery for text in (
            "활성 슬롯 · 검증되지 않음", "`general.json`", "`developer.json`", "백업한 원본을 제자리에",
            "`startup-verification-failed`", "`startup-timeout`", "`candidate-exited`", "`interrupted-trial`",
        ))
        assert "```" not in recovery
        assert "인증키 권한 오류" not in future and "chmod -v go-w ~/.local ~/.local/share" not in future
        assert "1.2.3의 첫 `uedt-linux update`" not in future
        assert "[제거] Windows 3D 앱" in future
        assert "\nuedt-server enroll\n" in future and "\n~/bin/uedt-server enroll\n" not in future
        assert "\nuedt-server init verify --version " in future
        assert '[[ $(command -v uedt-linux) == "$HOME/bin/uedt-linux" ]]' in future
        assert future.count('"$HOME/bin/uedt-linux" enroll-finish') == 1
        assert "다시 시작해서 업데이트" in future and "런처 업데이트 완료" in future
        assert future.count("`command not found`") == 1
        for step in ("1-2", "2-4", "3-1", "4-2", "4-6", "6-3"):
            section = future.split(f'<a id="step-{step}"></a>', 1)[1].split("```bash", 1)[0]
            assert "명령을 찾을 수 없다고 나오면 [9장 명령 경로](#step-9-1)" in section, step
        windows = future.split('<a id="step-5-1"></a>', 1)[1].split("\n### ", 2)[1]
        first, later = windows.split("**1.3.1이 이미 실행 중인 PC의 다음 업데이트부터**", 1)
        assert first.index("런처 업데이트 준비됨") < first.index("완전 종료") < first.index("같은 바로가기") < first.index("**업데이트 확인**")
        assert "다시 시작해서 업데이트" not in first
        assert "**다시 시작해서 업데이트**" in later
    shutil.copyfile(staging / name, private / name)
    write_json(root / "environment.json", {})
    checksums.write_manifest(public)
    candidate_tool.verify(root, candidate_tool.record_candidate(root, version, commit))
    for invalid in ("1.0.9", "1.03.0", "1.3", "1.3.0-preview", "1.3.0+build", "1.3.1234567890"):
        rejected = subprocess.run([*args[:3], invalid, *args[4:]], capture_output=True, encoding="utf-8")
        assert rejected.returncode == 1 and "Invalid release version" in rejected.stderr, rejected
        rejected = subprocess.run([sys.executable, candidate_tool.__file__, "record",
                                   str(root), invalid, commit], capture_output=True, encoding="utf-8")
        assert rejected.returncode == 1 and "Specify the version" in rejected.stderr, rejected


def check_candidate(base, assets, private_guide):
    root = base / "candidate"
    public, private = root / "public", root / "private"
    shutil.copytree(assets, public)
    private.mkdir()
    company = private / guide.guide_name(VERSION, private=True)
    company.write_text(private_guide, encoding="utf-8", newline="\n")
    write_json(root / "environment.json", {"sourceCommit": COMMIT, "python": sys.version})
    approved = candidate_tool.record_candidate(root, VERSION, COMMIT)
    names = candidate_tool.verify(root, approved)
    assert names == sorted(path.name for path in assets.iterdir())
    records = guide.read_json((root / "candidate.json").read_bytes())["internal"]
    assert len(records) == 10
    assert "launcher-win-x64.zip/uninstall-launcher.cmd" not in records
    # Verify 1.2.2 candidates require uninstall-launcher.cmd in both Windows ZIPs
    assets_122 = base / "candidate-122-assets"
    assets_122.mkdir()
    fixture(assets_122, "1.2.2")
    records_122 = candidate_tool.internal_records(assets_122, "1.2.2")
    assert len(records_122) == 12
    assert "launcher-win-x64.zip/uninstall-launcher.cmd" in records_122
    assert "launcher-win-x64-developer.zip/uninstall-launcher.cmd" in records_122
    with zipfile.ZipFile(assets_122 / guide.WINDOWS_PORTABLE, "w") as missing_cmd:
        missing_cmd.writestr("UeDtLauncher.exe", b"synthetic exe")
    try:
        candidate_tool.internal_records(assets_122, "1.2.2")
    except ValueError as error:
        assert "uninstall-launcher.cmd" in str(error), error
    else:
        raise AssertionError("1.2.2 candidate accepted Windows ZIP without uninstall-launcher.cmd")
    assets_124 = base / "candidate-124-assets"
    assets_124.mkdir()
    fixture(assets_124, "1.2.4")
    records_124 = candidate_tool.internal_records(assets_124, "1.2.4")
    for archive in ("launcher-win-x64.zip", "launcher-win-x64-developer.zip"):
        assert archive + "/패키지 만들기.cmd" in records_124
    with zipfile.ZipFile(assets_124 / guide.WINDOWS_PORTABLE, "w") as missing_pack:
        missing_pack.writestr("UeDtLauncher.exe", b"synthetic exe")
        missing_pack.writestr("uninstall-launcher.cmd", b"fixture")
    try:
        candidate_tool.internal_records(assets_124, "1.2.4")
    except ValueError as error:
        assert "패키지 만들기.cmd" in str(error), error
    else:
        raise AssertionError("1.2.4 candidate accepted a Windows ZIP without the pack entry.")
    server = guide.SERVER + "/ue-dt-server-rhel84/server-linux-x64/UeDtLauncher.DistributionServer.dll"
    assert records[server] == {"size": 7, "sha256": hashlib.sha256(b"fixture").hexdigest()}

    def reject(message, function, *args):
        try:
            function(*args)
        except ValueError as error:
            assert message in str(error), error
        else:
            raise AssertionError("Candidate verification accepted " + message)

    reject("approved SHA-256", candidate_tool.verify, root, "0" * 64)
    reject("new candidate", candidate_tool.record_candidate, root, VERSION, COMMIT)
    downloaded = base / "downloaded"
    shutil.copytree(public, downloaded)
    assert candidate_tool.verify(root, approved, downloaded) == names
    (downloaded / names[0]).rename(downloaded / "renamed")
    reject("renamed", candidate_tool.verify, root, approved, downloaded)
    (public / guide.SUMS).write_bytes(b"changed")
    reject(guide.SUMS, candidate_tool.verify, root, approved)
    shutil.copyfile(assets / guide.SUMS, public / guide.SUMS)
    company.write_bytes(b"changed")
    reject("company guide", candidate_tool.verify, root, approved)
    shutil.rmtree(private)
    reject("company guide", candidate_tool.verify, root, approved)
    assert candidate_tool.verify(root, approved, assets) == names
    for name, executable in ((guide.WINDOWS_PORTABLE, "UeDtLauncher.exe"),
                             ("launcher-win-x64-developer.zip", "UeDtLauncher.Developer.exe")):
        with zipfile.ZipFile(public / name, "w") as mismatch:
            mismatch.writestr(executable, b"different")
        reject("Install and update EXE differ: " + executable, candidate_tool.internal_records, public, VERSION)
        shutil.copyfile(assets / name, public / name)

    # Public-only candidate (no private directory)
    pub_root = base / "candidate-public-only"
    pub_public = pub_root / "public"
    shutil.copytree(assets, pub_public)
    write_json(pub_root / "environment.json", {"sourceCommit": COMMIT, "python": sys.version})
    # Company guide placed outside candidate (sibling dir) without --public-only must fail with guidance
    outside_private = base / "outside-private"
    outside_private.mkdir()
    (outside_private / guide.guide_name(VERSION, private=True)).write_text(
        private_guide, encoding="utf-8", newline="\n")
    reject("--public-only", candidate_tool.record_candidate, pub_root, VERSION, COMMIT)
    cli_missing_flag = subprocess.run(
        [sys.executable, candidate_tool.__file__, "record", str(pub_root), VERSION, COMMIT],
        capture_output=True, encoding="utf-8")
    assert cli_missing_flag.returncode == 1 and "--public-only" in cli_missing_flag.stderr, cli_missing_flag
    # Empty private dir, regular file, extra file, or link must be rejected on record (with or without --public-only)
    (pub_root / "private").mkdir()
    reject("Expected exactly one company guide", candidate_tool.record_candidate, pub_root, VERSION, COMMIT)
    reject("--public-only", candidate_tool.record_candidate, pub_root, VERSION, COMMIT, True)
    (pub_root / "private" / guide.guide_name(VERSION, private=True)).write_text(
        private_guide, encoding="utf-8", newline="\n")
    reject("--public-only", candidate_tool.record_candidate, pub_root, VERSION, COMMIT, True)
    (pub_root / "private" / guide.guide_name(VERSION, private=True)).unlink()
    (pub_root / "private" / "other.txt").write_text("x", encoding="utf-8")
    reject("Expected exactly one company guide", candidate_tool.record_candidate, pub_root, VERSION, COMMIT)
    shutil.rmtree(pub_root / "private")
    (pub_root / "private").write_text("not a dir", encoding="utf-8")
    reject("unlinked directory", candidate_tool.record_candidate, pub_root, VERSION, COMMIT)
    reject("--public-only", candidate_tool.record_candidate, pub_root, VERSION, COMMIT, True)
    (pub_root / "private").unlink()
    link_target = base / "private-link-target"
    link_target.mkdir()
    if os.name == "nt":
        subprocess.run(["cmd", "/c", "mklink", "/J", str(pub_root / "private"), str(link_target)],
                       capture_output=True, check=True)
    else:
        os.symlink(link_target, pub_root / "private")
    reject("unlinked directory", candidate_tool.record_candidate, pub_root, VERSION, COMMIT)
    reject("--public-only", candidate_tool.record_candidate, pub_root, VERSION, COMMIT, True)
    (pub_root / "private").rmdir() if os.name == "nt" else (pub_root / "private").unlink()
    cli_public = subprocess.run(
        [sys.executable, candidate_tool.__file__, "record", str(pub_root), VERSION, COMMIT, "--public-only"],
        capture_output=True, encoding="utf-8", check=True)
    pub_approved = cli_public.stdout.strip()
    pub_doc = guide.read_json((pub_root / "candidate.json").read_bytes())
    assert pub_doc["private"] == {} and pub_doc["publicOnly"] is True, pub_doc
    assert candidate_tool.verify(pub_root, pub_approved) == names
    assert candidate_tool.verify(pub_root, pub_approved, assets) == names
    # Adding a private directory or file later must fail verification
    (pub_root / "private").mkdir()
    reject("Unexpected private directory", candidate_tool.verify, pub_root, pub_approved)
    (pub_root / "private").rmdir()
    (pub_root / "private").write_text("file", encoding="utf-8")
    reject("Unexpected private directory", candidate_tool.verify, pub_root, pub_approved)
    (pub_root / "private").unlink()
    assert candidate_tool.verify(pub_root, pub_approved) == names
    # Company-included candidate records publicOnly as False
    company_doc = guide.read_json((root / "candidate.json").read_bytes())
    assert company_doc["publicOnly"] is False and company_doc["private"], company_doc


def check_first_server_update():
    with tempfile.TemporaryDirectory() as temporary:
        assets = Path(temporary).resolve()
        version = "1.2.3"
        fixture(assets, version, short_update=True)
        records = guide.inventory(assets, version, COMMIT)
        try:
            guide.server_tool_hashes(assets / guide.SERVER)
        except ValueError as error:
            assert "재조립 번들" in str(error)
        else:
            raise AssertionError("Modern server tool was accepted with the legacy bundle contract")
        details = {}
        tool_hashes = guide.server_tool_hashes(assets / guide.SERVER, short=True, help_details=details)
        details["uedt-linux"] = guide.short_rollout_guide.check_cli_help(
            "uedt-linux", (guide.REPO / "scripts/uedt-linux").read_bytes(), "cmd_help")
        rendered = guide.render(version, "`fixture`", COMMIT, records, tool_hashes=tool_hashes,
                                linux_setup_members=guide.linux_setup_inventory(assets / "launcher-linux-x64.zip"),
                                help_details=details)
        script = next(block for block in re.findall(r"```bash\n(.*?)\n```", rendered, re.S)
                      if block.startswith("(A=ue-dt-server-rhel84.tar.gz;"))
        lines = script.splitlines()
        assert len(lines) == 8 and all(len(line) <= 100 for line in lines[1:])
        assert "S=" + records[guide.SERVER][1] + ";" in lines[0]
        assert "@SERVER_BUNDLE_SHA256@" not in rendered and "UEDT_BUNDLE_SHA256" not in script


def main():
    check_rollout_changes()
    check_first_server_update()
    with tempfile.TemporaryDirectory() as temporary:
        base = Path(temporary).resolve()
        built = base / "build"
        assets = built / "assets"
        assets.mkdir(parents=True)
        fixture(assets)
        check_legacy_slot_guide(base)
        if os.name != "nt":
            check_server_discovery(base)
        args = [sys.executable, guide.__file__, str(assets), VERSION, COMMIT,
                "--tag", "fixture-company-rollout-unpublished", "--public-output", str(base / "public")]

        def run(*extra, rc=0, diagnostic=None, company_version=PREVIOUS):
            if "--site-values" in extra and company_version is not None:
                extra = (*extra, "--company-previous-server-version", company_version)
            result = subprocess.run([*args, *map(str, extra)], capture_output=True)
            assert result.returncode == rc, result.stderr
            if diagnostic:
                assert diagnostic in result.stderr.decode("utf-8"), result.stderr
            return result.stdout.decode("utf-8")

        output = assets / guide.guide_name(VERSION)
        site = base / "site 값.json"
        private = base / "private"
        staging = base / "private-staging"
        site_values = {"schemaVersion": 1,
            "server": {"account": "serverfixture", "previousVersion": PREVIOUS,
                       "archive": "/home/serverfixture/pack age.tar.gz", "previousConfig": "/approved/직전 값.conf"},
            "linux": {"account": "linuxfixture", "launcher": "/home/linuxfixture/UeDtLauncher",
                      "config": "/home/linuxfixture/launcher.config.json"},
            "windows": {"account": "DEMO\\fixture", "launcher": r"C:\DT\UeDtLauncher.exe",
                        "config": "C:\\DT\\구성 '’ & $(example).json"},
            "windowsPc2": {"account": "DEMO\\fixture-pc2", "launcher": r"E:\Shared DT\UeDtLauncher.exe",
                           "config": r"C:\DT-pc2\launcher.config.json"},
            "transfer": {"serverInbox": "/example/inbox/<package>",
                         "windowsPc1Zip": r"D:\private-drop\launcher-win-x64.zip",
                         "windowsPc2Zip": r"E:\private-drop\launcher-win-x64.zip",
                         "linuxStreamingPath": "/srv/fixture-streaming",
                         "linuxStreamingGroup": "fixture-stream"}}
        write_json(site, site_values)
        company_inputs = ("--site-values", site, "--private-output", private, "--private-staging", staging)
        for current in ("9.0.0", VERSION):
            run(*company_inputs, rc=1, diagnostic="--company-previous-server-version", company_version=current)
            assert not output.exists() and not staging.exists()
        stale_site = deepcopy(site_values)
        stale_site["server"]["previousVersion"] = "1.1.7"
        write_json(site, stale_site)
        run(*company_inputs, rc=1, diagnostic="server.previousVersion (1.1.7)을 대상 서버에서 확인한 1.2.0")
        assert not output.exists() and not staging.exists()
        run(*company_inputs, company_version="1.1.7")
        assert "previous_version=1.1.7" in (staging / guide.guide_name(VERSION, private=True)).read_text(encoding="utf-8")
        assert "previous_version=1.2.0" in output.read_text(encoding="utf-8")
        (staging / guide.guide_name(VERSION, private=True)).unlink()
        staging.rmdir()
        output.unlink()
        del stale_site["server"]["previousVersion"]
        write_json(site, stale_site)
        run(*company_inputs, company_version=None)
        (staging / guide.guide_name(VERSION, private=True)).unlink()
        staging.rmdir()
        output.unlink()
        write_json(site, site_values)
        run("--site-values", site, "--private-output", base / "public" / "private", "--private-staging", staging, rc=1)
        assert not output.exists() and not staging.exists()
        public_staging = base / "public" / "empty"
        build_staging = built / "publish" / "empty"
        public_staging.mkdir(parents=True)
        build_staging.mkdir(parents=True)
        with tempfile.TemporaryDirectory(dir=str(guide.REPO)) as repo_stage:
            blocked = [public_staging, build_staging, Path(repo_stage)]
            linked = base / "linked-staging"
            if os.name == "nt":
                blocked.append(Path(str(public_staging).swapcase()))
                subprocess.run(["powershell.exe", "-NoProfile", "-NonInteractive", "-Command",
                                "$null = New-Item -ItemType Junction -Path $env:UEDT_TEST_LINK "
                                "-Target $env:UEDT_TEST_TARGET"],
                               env=dict(os.environ, UEDT_TEST_LINK=str(linked), UEDT_TEST_TARGET=str(build_staging)),
                               capture_output=True, check=True)
            else:
                linked.symlink_to(build_staging, target_is_directory=True)
            blocked.append(linked)
            for path in blocked:
                run("--site-values", site, "--private-output", private, "--private-staging", path,
                    rc=1, diagnostic="privateStagingDirectory")
                assert not output.exists() and not any(path.iterdir())
        # The public root may be absent during a real build. Keep this fixture's output available for checks.
        for path in (built / "private", assets / "private"):
            run("--site-values", site, "--private-output", path, "--private-staging", staging,
                rc=1, diagnostic="privateOutputDirectory")
            assert not output.exists() and not path.exists() and not staging.exists()
        for section, field, value in (("server", "archive", "/home/여기에 입력/bundle.tar.gz"),
                                      ("linux", "config", "/home/{{CONFIG}}.json"),
                                      ("windowsPc2", "config", r"C:\DT\여기에 입력.json"),
                                      ("windows", "config", ""),
                                      ("windowsPc2", "config", ""),
                                      ("windows", "launcher", ""),
                                      ("windowsPc2", "launcher", ""),
                                      ("transfer", "windowsPc1Zip", ""),
                                      ("transfer", "windowsPc2Zip", "")):
            original = site_values[section][field]
            site_values[section][field] = value
            write_json(site, site_values)
            run("--site-values", site, "--private-output", private, "--private-staging", staging,
                rc=1, diagnostic=section + "." + field)
            assert not output.exists() and not staging.exists()
            site_values[section][field] = original
        missing_transfer = deepcopy(site_values)
        del missing_transfer["transfer"]
        write_json(site, missing_transfer)
        no_transfer = base / "no-transfer-staging"
        run("--site-values", site, "--private-output", private, "--private-staging", no_transfer)
        assert [path.name for path in no_transfer.iterdir()] == [guide.guide_name(VERSION, private=True)]
        output.unlink()

        single_pc = deepcopy(site_values)
        del single_pc["windowsPc2"]
        del single_pc["transfer"]["windowsPc2Zip"]
        single_pc["windows"]["config"] = r"C:\DT\existing\launcher.config.json"
        write_json(site, single_pc)
        single_stage = base / "single-pc-staging"
        run("--site-values", site, "--private-output", private, "--private-staging", single_stage)
        single_guide = (single_stage / guide.guide_name(VERSION, private=True)).read_text(encoding="utf-8")
        assert "**PC1 값 세팅**" in single_guide and "**PC2 값 세팅**" not in single_guide
        assert guide.ps(single_pc["windows"]["config"]) not in single_guide
        output.unlink()

        discovery_site = deepcopy(site_values)
        discovery_site["server"]["previousConfig"] = ""
        discovery_site["windows"]["account"] = ""
        del discovery_site["windowsPc2"]["account"]
        write_json(site, discovery_site)
        discovery_stage = base / "discovery-staging"
        run("--site-values", site, "--private-output", private, "--private-staging", discovery_stage)
        discovery_guide = (discovery_stage / guide.guide_name(VERSION, private=True)).read_text(encoding="utf-8")
        assert "Windows 탐색 함수" not in discovery_guide and "여기에 입력" not in discovery_guide
        assert discovery_guide.count("Account = ([Security.Principal.WindowsIdentity]::GetCurrent().Name)") == 2
        assert "Install = " + guide.ps(str(guide.PureWindowsPath(discovery_site["windowsPc2"]["launcher"]).parent)) in discovery_guide
        assert "Get-Variable -Name UedtPC" not in discovery_guide
        assert "previous_config=''" in discovery_guide
        output.unlink()

        write_json(site, site_values)
        unsafe = base / "wide-staging"
        guide.prepare_private_staging(unsafe)
        guide.prepare_private_staging(unsafe)
        if os.name == "nt":
            subprocess.run(["icacls.exe", str(unsafe), "/grant", "*S-1-1-0:(OI)(CI)RX"],
                           capture_output=True, check=True)
        else:
            unsafe.chmod(0o755)
        run("--site-values", site, "--private-output", private, "--private-staging", unsafe,
            rc=1, diagnostic="privateStagingDirectory")
        assert not output.exists() and not any(unsafe.iterdir())
        run("--site-values", site, "--private-output", private, "--private-staging", staging)
        check_private_permissions(staging)
        public = output.read_text(encoding="utf-8")
        server_hash = checksums.digest(assets / guide.SERVER)
        if os.name != "nt" and os.getuid() != 0:
            check_legacy_slot_confirmation(base)
            check_linux_blocks(base, public, assets)
            check_empty_home_pastes(base, public)
            check_staged_uploads(base, public, assets)
        if os.name == "nt":
            check_windows_blocks(base, public, assets)
        private_name = guide.guide_name(VERSION, private=True)
        private_guide = (staging / private_name).read_text(encoding="utf-8")
        public_prep, public_install, _, public_resume, public_reject, *_ = linux_setup_blocks(public)
        company_prep, company_install, _, company_resume, company_reject, *_ = linux_setup_blocks(private_guide)
        assert "chmod go-w -- " in public_prep and "chmod go-w -- " in company_prep
        assert "! -L" in public_prep and "-O" in public_prep and "! -L" in company_prep and "-O" in company_prep
        assert "pc_name=demo-linux-pc" in public_install and "pc_name=demo-linux-pc" in company_install
        assert public_resume == public_install.replace("pc_name=demo-linux-pc", "pc_name=''", 1)
        assert company_resume == company_install.replace("pc_name=demo-linux-pc", "pc_name=''", 1)
        assert "rejection=''" in public_reject and "rejection=''" in company_reject
        assert "거절 통보를 받았다면" in public and "거절 통보를 받았다면" in private_guide
        assert "14 신규 PC 등록" in public.split("## 4.", 1)[1].split("## 5.", 1)[0]
        assert 'install_dir="$HOME/uedt-launcher"' in public_install
        assert 'install_dir=/home/linuxfixture' in company_install and 'config=/home/linuxfixture/launcher.config.json' in company_install
        assert '"${install_dir:-}" "${config:-}"' in company_install
        empty_server_home = base / "empty server home"
        empty_server_home.mkdir()
        for document in (public, private_guide):
            server_blocks = re.findall(r"```bash\n(.*?)\n```", document.split("## 2.", 1)[0], re.S)
            for operation in ("preflight", "apply", "verify", "rollback"):
                command, = [block for block in server_blocks if 'rollout-guide.py" ' + operation + ' ' in block]
                assert 'tool="$HOME/uedt-tools-{}-{}"'.format(VERSION, server_hash) in command
                assert '"$HOME/uedt-server-values.json"' in command
                assert len(command.splitlines()) <= 5
                if os.name != "nt":
                    missing = subprocess.run(["bash", "-ec", command + '\nprintf "still here: %s\\n" "$?"'],
                                             capture_output=True, encoding="utf-8",
                                             env=dict(os.environ, HOME=str(empty_server_home)))
                    assert missing.returncode == 0 and missing.stdout == "still here: 2\n", missing
                    assert "값 세팅 블록부터 실행" in missing.stderr and not any(empty_server_home.iterdir()), missing
                    assert "종료 코드: 2" in missing.stderr
        assert "serverfixture" in private_guide
        private_fields = [value for section, fields in site_values.items() if section != "schemaVersion"
                          for key, value in fields.items() if key != "previousVersion"]
        for value in (*private_fields, "/example/inbox/", "private-drop", r"E:\Shared DT"):
            assert value not in public
            assert base64.b64encode(value.encode("utf-8")).decode("ascii") not in public
        assert [path.name for path in staging.iterdir()] == [private_name]
        assert all("여기에 입력" not in document for document in (public, private_guide)) and "fixture-pc2" in private_guide
        checksum = checksums.digest(assets / guide.WINDOWS_PORTABLE)
        manual = (guide.REPO / "packaging/company-rollout-legacy-commands.md").read_text(encoding="utf-8")
        summary, = re.findall(r"<!-- rollout-linux-commands:start -->\n(.*?)\n<!-- rollout-linux-commands:end -->",
                              manual, re.S)
        manual_url = "https://github.com/YonghoKwon/UE-DT-LAUNCHER/blob/{}/docs/operations/linux-commands.md".format(COMMIT)
        assert 10 <= len(re.findall(r"^\| (?:서버|PC) · ", summary, re.M)) <= 20
        for document, server, linux in ((public, "uedt-operator", "uedt-client"),
                                        (private_guide, "serverfixture", "linuxfixture")):
            assert re.findall(r"^## (\d+)\.", document, re.M) == list("123456789")
            check_navigation(document, server, linux)
            check_block_lengths(document)
            procedure, appendix = document.split(LINUX_APPENDIX)
            labels = re.findall(r"^\*\*9장 \d+단계 · 블록 \d+/\d+\*\*$", appendix, re.M)
            assert labels == ["**9장 1단계 · 블록 1/1**", "**9장 2단계 · 블록 1/1**"]
            bare_appendix = re.sub(r"^\*\*9장 \d+단계 · 블록 \d+/\d+\*\*\n\n", "", appendix, flags=re.M)
            prefix = guide.linux_commands_summary(server, linux)
            assert prefix in bare_appendix and bare_appendix.startswith("> ⬜ ")
            for row in re.findall(r"^\| .+$", summary, re.M):
                assert row in bare_appendix
            assert re.findall(r"\]\(([^)]+)\)", appendix) == [manual_url]
            assert dict(re.findall(r"^\[(linux-slot-[^\]]+)\]: #([^\s]+)$", appendix, re.M)) == {
                "linux-slot-values": heading_slug("2단계 · 값 세팅"),
                "linux-slot-update": heading_slug("3단계 · 업데이트 및 확인"),
                "linux-slot-cleanup": heading_slug("1단계 · 로그 정리"),
            }
            update_row, = [row for row in appendix.splitlines() if row.startswith("| PC · 런처 갱신 확인")]
            cleanup_row, = [row for row in appendix.splitlines() if row.startswith("| PC · 로그 정리")]
            assert re.findall(r"\]\[(linux-slot-[^\]]+)\]", update_row) == ["linux-slot-values", "linux-slot-update"]
            assert re.findall(r"\]\[(linux-slot-[^\]]+)\]", cleanup_row) == ["linux-slot-values", "linux-slot-cleanup"]
            assert "`" not in update_row.split("|")[2] and "`" not in cleanup_row.split("|")[2]
            assert not re.search(r"\brevoke\b", appendix, re.I)
            if os.name != "nt":
                for block in re.findall(r"^\x60\x60\x60bash\n(.*?)\n\x60\x60\x60$", appendix, re.M | re.S):
                    subprocess.run(["bash", "-n", "-c", block], check=True)
            for chapter in re.split(r"^## \d+\. ", procedure, flags=re.M)[1:]:
                assert chapter.count("부터 `===== 끝 =====`까지 복사해서 전달하세요.") == 1
            section = document.split("## 5.", 1)[1].split("## 6.", 1)[0]
            assert "업데이트 확인" in section and "활성 슬롯 검증 통과" in section and "온라인 연결 성공" in section
            assert "```powershell" not in section and "update-check --expect" not in section
            assert "launcher-win-x64.zip" not in section and "launcher-update-state" not in section
            setup = document.split("## 6.", 1)[1].split("## 7.", 1)[0]
            for expected in (checksum, "업데이트 확인", "신규 설치 · 기본 런처 확인", "온라인 연결 · 성공",
                             r"%LOCALAPPDATA%\UE-DT-Launcher\Windows", "압축을 풀 대상 칸", "D:·E:",
                             "거부되면 창에 표시된 경로와 권한 안내"):
                assert expected in setup
            package = procedure.split("## 8. 3D 앱 패키지 올리기와 등록\n", 1)[1]
            bash = package_bash_blocks(package)
            approval = re.search(r"(?s)(```bash\n" + re.escape(bash[4]) + r"\n```)(.*?)(```bash\n" +
                                 re.escape(bash[5]) + r"\n```)", package)
            assert approval
            swapped = package[:approval.start()] + approval[3] + approval[2] + approval[1] + package[approval.end():]
            try:
                package_bash_blocks(swapped)
            except AssertionError as error:
                assert str(error) == "3D package guide block order differs"
            else:
                raise AssertionError("Guide accepted approval before the job ID prompt")
            script = guide.REPO / "scripts/rollout-package.py"
            python = script.read_text(encoding="utf-8")
            compile(python, script.name, "exec")
            assert 'command("release", "intake-ftp", "--source",' in python
            assert 'command("approve", receipt["jobId"])' in python
            assert 'command("promote", *flags, "--version", parts[3], "--expected-revision",' in python
            assert 'command("overview", "--section", "projects", "--format", "json")' in python
            assert len(bash[0].splitlines()) in range(8, 16)
            assert all(1 <= len(block.splitlines()) <= 5 for block in bash[1:])
            assert "chmod go-w" in package and "client revoke" not in package
            if os.name != "nt":
                for block in bash:
                    subprocess.run(["bash", "-n", "-c", block], check=True)
        if os.name != "nt" and os.getuid() != 0:
            package = public.split("## 8.", 1)[1].split(LINUX_APPENDIX, 1)[0]
            check_package_failures(base, package_bash_blocks(package))
        for document, inbox in ((public, "/dt/store/ftp-inbox"), (private_guide, "/example/inbox")):
            server = document.split("## 1.", 1)[1].split("## 2.", 1)[0]
            upload = server.split("### 1단계", 1)[1].split("### 2단계", 1)[0]
            assert upload.count("| 2개 |") == 3 and "총 6개" in upload
            for platform in ("linux", "windows"):
                assert "{}/ue-dt-launcher-{}-{}-x64/".format(inbox, VERSION, platform) in upload
            assert "\nftp_inbox=" + shlex.quote(inbox) + "\n" in server
            assert server.count('-x64.zip:') == 2 and server.count('-x64.release.json:') == 2
            assert 'rollout-guide.py" stage-launchers ' in server
            initial = document.split("## 2.", 1)[1].split("## 3.", 1)[0]
            assert 'server_setup_archive=' in initial and 'rollout-guide.py" extract ' in initial
            assert "previousConfig" not in initial and "uedt-server-values.json" not in initial
            packages = document.split("## 8.", 1)[1].split(LINUX_APPENDIX, 1)[0]
            assert "package_root='/dt'" in packages and 'package_inbox="$package_root/store/ftp-inbox"' in packages
            assert 'directory = ftp / folder' in python and '`package_inbox/package_folder`' in packages
            assert "/srv/uedt-example" not in packages
            cleanup = document.split("## 7.", 1)[1].split("## 8.", 1)[0]
            command, = re.findall(r"`([^`\n]* log clean --config [^`\n]*)`", cleanup)
            assert shlex.split(command)[0].startswith("/")
            assert 'uedt_run log-clean "$active" log clean --config "$config"' in linux_payload(document)
            assert 'uedt-linux-values.json' in linux_payload(document)
            assert re.findall(r"```powershell\n(.*?)\n```", cleanup, re.S) == [
                "& $active --powershell update-check --expect $version --commit $commit --config $config | ForEach-Object { ConvertFrom-Json $_ }"
            ]
        linux_initial = private_guide.split("## 4.", 1)[1].split("## 5.", 1)[0]
        assert "launcher=" + shlex.quote(site_values["linux"]["launcher"]) in linux_initial
        assert "config=" + shlex.quote(site_values["linux"]["config"]) in linux_initial
        build_doc = (guide.REPO / "docs/development/company-release.md").read_text(encoding="utf-8")
        assert len(re.findall(r"(?m)^\s*\$candidate = '", build_doc)) == 1
        assert build_doc.count(".\\scripts\\build-company-release.ps1") == 1
        assert "-OutputDirectory (Join-Path $candidate 'public') -WslDistribution $wslDistribution @company" in build_doc
        stages = re.findall(r"(?m)^Invoke-CompanyReleaseStage (Draft|Publish|Latest)$", build_doc)
        assert stages == ["Draft", "Publish", "Latest"]
        publisher = (guide.REPO / "scripts/publish-company-release.ps1").read_text(encoding="utf-8")
        assert "--public-output $public --list-release-assets" in publisher
        assert (publisher.index("python $verifier verify") < publisher.index("release create") <
                publisher.index("release upload") < publisher.index("--downloaded $Download") <
                publisher.index("release edit"))
        for operation in ("restore", "build", "test"):
            assert re.search(r"dotnet " + operation + r" [^\n]+\n\s*if \(\$LASTEXITCODE -ne 0\)", build_doc)
        setup_chapter = private_guide.split("## 6.", 1)[1].split("## 7.", 1)[0]
        setup_blocks = re.findall(r"^```powershell\n(.*?)\n```$", setup_chapter, re.M | re.S)
        assert len(setup_blocks) == 6 and setup_chapter.count("```") == 12
        assert all("```" not in block for block in setup_blocks)
        assert re.search(r"`if \(\(Get-FileHash .*\{ 'OK' \} else \{ '다름' \}`", setup_chapter)
        for index, json_section in enumerate(("windows", "windowsPc2"), 1):
            install = str(guide.PureWindowsPath(site_values[json_section]["launcher"]).parent)
            assert ("Install = " + guide.ps(install)) in setup_blocks[index - 1]
            path = site_values["transfer"]["windowsPc{}Zip".format(index)]
            assert path in setup_chapter and guide.ps(str(guide.PureWindowsPath(path).parent)) in setup_blocks[index - 1]
        encoded = base64.b64encode(site_values["windows"]["account"].encode("utf-8")).decode("ascii")
        assert encoded in private_guide and encoded not in public and "$(example)" not in private_guide
        checksums.write_manifest(assets)
        check_candidate(base, assets, private_guide)
        check_next_release_version(base, COMMIT)
        newer = base / "next-version"
        newer.mkdir()
        check_next_release_version(newer, COMMIT, "1.3.1")
        run("--verify-only")
        paired_args = ("--verify-only", "--site-values", site, "--private-output", private, "--private-staging", staging)
        run(*paired_args)
        (staging / private_name).write_text(private_guide.replace(server_hash, "0" * 64), encoding="utf-8")
        run(*paired_args, rc=1, diagnostic="Company guide content differs")
        (staging / private_name).write_text(private_guide, encoding="utf-8")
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
                     "ue-dt-launcher-{}-linux-x64.release.json".format(VERSION), guide.SUMS):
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
        if os.name != "nt" and os.getuid() != 0:
            check_prepare_tools(base, site_values)
    subprocess.run([sys.executable, "-B", str(Path(__file__).with_name("test-operator-errors.py"))], check=True)
    print("PASS: public/private guide, quoting, tag gate, asset paths, tampering and missing assets")



def short_guide_tests(base):
    short = guide.short_rollout_guide
    base = base.resolve()
    root = base / "short-assets"
    root.mkdir()
    fixture(root, "1.2.3", short_update=True)
    records = guide.inventory(root, "1.2.3", COMMIT)
    command = [sys.executable, "-B", str(guide.REPO / "tools/render-company-rollout.py"),
               str(root), "1.2.3", COMMIT, "--tag", "fixture-short-guide-123", "--public-output", str(root)]
    subprocess.run(command, check=True)
    public_path = root / guide.guide_name("1.2.3")
    public = public_path.read_text(encoding="utf-8")
    assert "[선택] 인증키 권한 오류" not in public
    assert "[제거] Windows 3D 앱" not in public
    help_sources = {
        "uedt-server": (guide.REPO / "packaging/linux/dt-setup/tools/uedt-server", "print_help"),
        "uedt-linux": (guide.REPO / "scripts/uedt-linux", "cmd_help"),
    }
    details = {name: short.check_cli_help(name, path.read_bytes(), func)
               for name, (path, func) in help_sources.items()}
    short.verify_detailed_help(public, details)
    help_footers = check_command_table_results(public, details)
    test_linux_result_branches(public, details["uedt-linux"][2])
    old_status = public.replace("| `저장한 파일 <경로>` |", "| `로그 폴더 <경로>` |", 1)
    flags, options, results = details["uedt-linux"]
    old_help = {**details, "uedt-linux": (flags, options, {**results, "status": "로그 폴더 <경로> 또는 지원 ID: …"})}
    for document, help_details in ((old_status, details), (public, old_help)):
        try:
            check_command_table_results(document, help_details)
        except AssertionError as error:
            assert error.args[0][:2] == ("uedt-linux", "status"), error
        else:
            raise AssertionError("9장 status 결과 문구가 어긋난 문서를 허용했습니다.")
    if os.name != "nt":
        verify_live_help(help_sources, details, help_footers)
    checksums.write_manifest(root)
    names = subprocess.check_output([*command, "--list-release-assets"], encoding="utf-8").splitlines()
    assert len(names) == 17 and set(names) == {entry.name for entry in root.iterdir()}

    run = "./UeDtLauncher run --no-launch"
    marker = "### 1/1 런처 업데이트"
    normal = "정상 화면 · `OK active=1.2.3 doctor=ok log=...`"
    mutations = [
        (marker, marker + " [선택]", "번호에 제거·복구·선택"),
        ("### 1/4 번들 준비", "### 1/4 [제거] 번들 준비", "번호에 제거·복구·선택"),
        ("### 1/4 번들 준비", "### 1/4 [복구] 번들 준비", "번호에 제거·복구·선택"),
        (run, "~/bin/uedt-linux uninstall", "업데이트에 제거 또는 복구 명령"),
        (run, "~/bin/uedt-server rollback", "업데이트에 제거 또는 복구 명령"),
        ("### 2/5 접수", "### 3/5 접수", "단계 번호"),
        ("### 2/5 접수", "### 2/6 접수", "단계 번호"),
        (short.END, "", "끝 표시"),
        ("[장비 · 계정] FTP에서 패키징 서버", "FTP에서 패키징 서버", "장비 · 계정"),
        ("[장비 · 계정] 패키징 서버 · `demo-server-user`\n", "", "장비 · 계정"),
        (normal, "", "정상 화면"),
        ("~/bin/uedt-server init verify --version 1.2.3\n",
         "\n".join(["true"] * 10) + "\n~/bin/uedt-server init verify --version 1.2.3\n",
         "블록 10줄"),
        ("~/bin/uedt-server init verify", "echo " + "x " * 50, "한 줄 100자"),
        ("~/bin/uedt-server init verify", "echo " + "x" * 101, "한 줄 100자"),
        ("~/bin/uedt-server init verify", "base64 -d input", "금지된 묶음"),
        ("~/bin/uedt-server init verify --version 1.2.3", "base64 < file", "금지된 묶음"),
        ("~/bin/uedt-server init verify --version 1.2.3", "~/bin/uedt-server \\\n  rollback", "10장 전용"),
        ("~/bin/uedt-server init verify --version 1.2.3", "~/bin/uedt-server > file rollback", "10장 전용"),
        ("~/bin/uedt-server init verify", "previous_version=1.2.2", "직전 버전 고정 값"),
        ("~/bin/uedt-server init verify", "uedt-server verify --version 1.2.2", "직전 버전 고정 값"),
        ("~/bin/uedt-server init verify", "jq . input.json", "금지된 묶음"),
        ("(#chapter-1)", "(#없는-제목)", "목차 링크"),
        ('<a id="toc"></a>', '<a id="chapter-1"></a>', "앵커 중복"),
        ('<a id="step-2-1"></a>', '<a id="missing"></a>', "이동 링크에 앵커 없음"),
        (short.chapter_navigation(1), "이동 없음", "목차 이동 링크"),
        ("## 2. 패키징 서버 처음 설치", "## 2. 패키징 서버 신규", "목차 링크"),
        ("| `disk status` |", "| `not-listed` |", "명령 표 불일치"),
        ("--keep", "--keeps", "옵션 표 불일치"),
        ("for p in staging launcher-update-state launcher-versions staging/launcher; do",
         "true\nfor p in staging launcher-update-state launcher-versions staging/launcher; do",
         "블록 15줄"),
        ("printf '런처 폴더: %s\\n설정 파일: %s\\n권한을 바꿀 폴더:\\n' \"$r\" \"$c\"",
         "printf '%s' '" + records[guide.SERVER][1] + " " + "x" * 32 + "'", "한 줄 100자"),
        ("--env <환경>  기본 prod", "--environment <환경>  기본 prod", "실제 도움말 명령·옵션"),
        ("> **하면 안 되는 때** · 운영 책임자가 서버 복구를 승인하지 않았으면 실행하지 마세요.",
         "> **하면 안 되는 때** · 운영 책임자가 앱 복구를 승인하지 않았으면 실행하지 마세요.", "경고 위치·내용"),
        ("### [제거] Linux\n\n> **하면 안 되는 때** · 업데이트 중이거나 이 Linux PC에서 런처를 계속 쓸 때는 실행하지 마세요.",
         "### [제거] Linux", "경고 위치·내용"),
        (short.TOC_LINK + '\n\n<a id="step-1-2"', '누락\n\n<a id="step-1-2"', "단계 목차 이동 링크"),
        ("```bash\n~/bin/uedt-server init verify --version 1.2.3\n```\n\n", "", "필수 단계 실행 블록"),
        ("### [선택] Linux 런처 명령", "### [선택] Linux 명령", "장비별 명령 표"),
    ]
    for before, after, diagnostic in mutations:
        if before.startswith("### "):
            before = before.replace("### ", "### ▸ ", 1)
            after = after.replace("### ", "### ▸ ", 1)
        assert before in public
        damaged = public.replace(before, after, 1)
        if before.startswith("### "):
            _, toc, _ = short.marked(damaged, short.CONTENTS_START, short.CONTENTS_END)
            damaged = damaged.replace(toc, short.contents(damaged), 1)
        try:
            guide.check_guide(damaged, records, details)
        except ValueError as error:
            assert diagnostic in str(error), (before, diagnostic, str(error))
        else:
            raise AssertionError("Invalid guide passed: " + diagnostic)
    _, toc, _ = short.marked(public, short.CONTENTS_START, short.CONTENTS_END)
    unchecked_help = public.replace("### ▸ [선택] Linux 런처 명령", "### ▸ [선택] Linux 명령", 1)
    unchecked_help = unchecked_help.replace("| `disk status` |", "| `missing` |", 1)
    unchecked_help = unchecked_help.replace(toc, short.contents(unchecked_help), 1)
    try:
        guide.check_guide(unchecked_help, records)
    except ValueError as error:
        assert "장비별 명령 표" in str(error), error
    else:
        raise AssertionError("Renamed command table bypassed command validation")
    if os.name != "nt":
        for block in short.FENCE.finditer(public):
            if block[2] == "bash":
                subprocess.run(["bash", "-n", "-c", block[3]], check=True)

    gui = guide.REPO / "src/UeDtLauncher/Gui"
    sources = {
        "MainWindowWindowsFirstLaunch.cs": ("프로필 파일 선택", "등록 계속", "기본 런처 다시 확인", "바로가기 만들기"),
        "MainWindowEnrollment.cs": ("등록 요청 만들기", "공개 요청 파일 만들기", "폴더 열기",
                                    "전달 후 등록 확인", "등록 다시 확인", "서버 거절 결과 입력"),
        "MainWindowLauncherUpdateCheck.cs": ("업데이트 확인", "신규 설치 · 기본 런처 확인", "온라인 연결 · 성공"),
    }
    windows = public.split("## 5.", 1)[1].split("## 7.", 1)[0]
    for filename, labels in sources.items():
        source = (gui / filename).read_text(encoding="utf-8")
        for label in labels:
            assert f'"{label}"' in source and f"**{label}**" in windows, label

    values = {name: item[1] for name, item in short.LEGACY_VALUES.items()}
    values.update({"서버 계정": "rollback", "Linux 계정": "testlinux",
                   "Linux 런처 폴더": "/home/testlinux/긴 경로/런처 폴더/" + "a" * 34,
                   "Linux 설정 파일": "/home/testlinux/긴 별도 설정 경로/" + "b" * 35 + ".json",
                   "서버 주소": "192.0.2.55", "서명 키 이름": "test-key",
                   "공용 PC 계정": r"TEST\테스트 사용자", "공용 PC 폴더": r"E:\런처 폴더"})
    private = base / "short-private"
    staging = base / "short-staging"
    site = base / "short-site.json"
    write_json(site, values)
    args = [*command, "--site-values", str(site), "--private-output", str(private), "--private-staging", str(staging)]
    # Use a fresh output for the same release inputs, excluding the generated guide and checksum.
    other = base / "build" / "short-private-assets"
    shutil.copytree(root, other, ignore=shutil.ignore_patterns(public_path.name, guide.SUMS))
    args[3] = str(other)
    args[9] = str(other)
    subprocess.run(args, check=True)
    company = (staging / guide.guide_name("1.2.3", private=True)).read_bytes()
    expected = short.render_company(public, values).encode("utf-8")
    assert company == expected
    build_doc = (guide.REPO / "docs/development/company-release.md").read_text(encoding="utf-8")
    values_doc = build_doc.split("### 장비 값이 포함된 가이드 만들기\n", 1)[1].split("\n### ", 1)[0]
    document_json, = re.findall(r"(?m)^```json\n(.*?)^```$", values_doc, flags=re.S)
    example = base / "documented-site-values.json"
    example.write_text(document_json, encoding="utf-8")
    documented_values = short.read_saved_values(example, guide.unique_object, fields=short.LEGACY_VALUES)
    documented_company = short.render(guide.REPO, "1.2.3", "fixture-short-guide-123", COMMIT,
                                      records, documented_values, details)
    guide.check_guide(documented_company, records, details)
    assert "회사 내부용, 외부에 올리지 마세요" in documented_company
    assert "su - " + documented_values["서버 계정"] in documented_company
    assert documented_values["공용 PC 폴더"] in documented_company
    assert documented_values["공용 PC 계정"] in documented_company
    assert not {"windows", "windowsPc2", "transfer", "schemaVersion"} & documented_values.keys()
    assert "su - rollback" in expected.decode("utf-8") and "su - rollback" not in public
    for name in ("Linux 계정", "서버 주소", "서명 키 이름", "공용 PC 폴더"):
        assert values[name] not in public
    if os.name == "nt":
        check_windows_converter(base, public, values, expected)
        check_windows_approval_paste(base, root, public)
    evidence = os.environ.get("UEDT_SHORT_GUIDE_SAMPLE")
    if evidence:
        Path(evidence).write_bytes(public.encode("utf-8"))
    print(f"PASS: 1.2.3 guide, {len(mutations) + 1} rejected documents, 17 assets, GUI strings and private rendering")


def check_command_table_results(document, details):
    def normalize(result):
        return " ".join(re.sub(r"<[^>]+>|\.{3}|…", "", result).split())

    footers = {}
    short = guide.short_rollout_guide
    for heading, program in short.HELP_SECTIONS.items():
        section, = (section for label, section in short.split_steps(document) if label == heading)
        _, _, results = details[program]
        covered = set()
        for name, result in re.findall(r"^\| `([a-z-]+(?: [a-z-]+)?)` \|[^\n]*\| ([^|\n]+) \|$", section, re.M):
            fragments = re.findall(r"`([^`]+)`", result)
            assert fragments, (program, name, result)
            if name == "help":
                footers[program], = fragments
                continue
            commands = [key for key in results if key == name or key.startswith(name + " ")]
            if name == "location":
                commands = [name, "location set"]  # The adopt alias uses the adopt row.
            covered.update(commands)
            if name == "app":
                template, = (fragment for fragment in fragments if "<동작>" in fragment)
                for command in commands:
                    expected = template.replace("<동작>", command.split()[1])
                    assert normalize(expected) in normalize(results[command]), (program, command, expected)
                continue
            assert commands, (program, name)
            descriptions = []
            for command in commands:
                value = results[command]
                if program == "uedt-linux" and name == "status" and not isinstance(value, str):
                    value = value[0]  # Compare the primary result, not the save-failure fallback.
                descriptions.append(normalize(value if isinstance(value, str) else " ".join(value)))
            for fragment in fragments:
                expected = normalize(fragment)
                assert expected and any(expected in value for value in descriptions), (program, name, fragment)
            assert all(any(normalize(fragment) in value for fragment in fragments) for value in descriptions), (program, name)
        if program == "uedt-linux":
            assert results["location adopt"] == results["adopt"]
            covered.add("location adopt")
        assert covered == set(results), (program, set(results) - covered)
    return footers


def test_linux_result_branches(document, help_results):
    short = guide.short_rollout_guide
    linux_section, = (section for label, section in short.split_steps(document)
                      if short.HELP_SECTIONS.get(label) == "uedt-linux")
    rows = {}
    for name in ("location", "adopt"):
        row, = (line for line in linux_section.splitlines() if line.startswith(f"| `{name}` |"))
        rows[name] = row.rsplit("|", 2)[1]
    show, change = rows["location"].split("변경은 ")
    summaries = {"location": show, "location set": change, "adopt": rows["adopt"]}
    branches = {
        "location": ("직전 설치 폴더", "트랙", "배포별 설치 경로", "선택한 배포 경로",
                     "설정의 설치 기본 폴더", "선택한 설치 경로", "저장한 파일"),
        "location set": ("설치 구조와 위치를 저장했습니다.", "설치 위치를 저장했습니다.", "선택한 배포 경로",
                         "현재 설정과 같은 폴더입니다.", "새 설치 위치로 전환했습니다."),
        "adopt": ("빈 폴더", "새 폴더", "작업 경로", "mv -T --no-clobber --", "보존한 작업 폴더"),
    }

    def check(name, summary, help_text):
        for branch in branches[name]:
            assert branch in summary and branch in help_text, (name, branch)
        if name == "adopt":
            assert "`OK path=...`" in summary and "미리보기 · OK path=" in help_text, (name, "미리보기 OK")
            assert "표시만" in summary and "표시만" in help_text, (name, "보관 명령 표시")

    for name, summary in summaries.items():
        help_text = "\n".join(help_results[name])
        check(name, summary, help_text)
        mutations = [(branch, branch) for branch in branches[name]]
        if name == "adopt":
            mutations.extend((("`OK path=...`", "미리보기 · OK path="), ("표시만", "표시만")))
        for summary_branch, help_branch in mutations:
            for changed in ((summary.replace(summary_branch, ""), help_text),
                            (summary, help_text.replace(help_branch, ""))):
                try:
                    check(name, *changed)
                except AssertionError:
                    continue
                raise AssertionError((name, summary_branch, "누락된 출력 분기를 허용했습니다."))


def verify_live_help(sources, details, footers):
    for program, (source, _) in sources.items():
        def invoke(*args):
            return subprocess.check_output([sys.executable, "-B", str(source), *args], encoding="utf-8")

        flags, options, results = details[program]
        assert invoke("help").splitlines()[-1] == footers[program]
        for flag in flags:
            assert invoke(flag) == invoke("help")
        for command, success in results.items():
            argv = command.split()
            output = invoke("help", *argv)
            assert output == invoke(*argv, "-help")
            assert output.splitlines()[0] == f"{program} {command}"
            actual_options = output.split("\n옵션\n", 1)[1].split("\n\n예시\n", 1)[0].splitlines()
            expected = [*options.get("등록 공통", []), *options[command]]
            assert [line.strip() for line in actual_options] == (expected or ["없음"]), (program, command)
            expected_result = (success,) if isinstance(success, str) else success
            actual_result = output.split("\n정상 결과 · ", 1)[1].splitlines()
            assert [line.strip() for line in actual_result] == [line.strip() for line in expected_result]


def check_windows_approval_paste(base, assets, public):
    folder = base / "approval-paste"
    folder.mkdir()
    for name in ("prepare-launcher-folder.ps1", "launcher-win-x64.zip"):
        shutil.copyfile(assets / name, folder / name)
    blocks = [match[3] for match in guide.short_rollout_guide.FENCE.finditer(public)
              if match[2] == "powershell"]
    for key, needle in (("zip", "Get-FileHash -LiteralPath .\\launcher-win-x64.zip"), ("tool", "$uedtPrep = $null"),
                        ("admin", "& $uedtPrep -LauncherFolder $folder -RunAsAccount $account\n"),
                        ("start", "-RunAsAccount $account -Start")):
        block, = [body for body in blocks if needle in body]
        (folder / (key + ".ps1")).write_text(block, encoding="utf-8-sig")
    driver = folder / "check.ps1"
    driver.write_text(r"""
$ErrorActionPreference = 'Stop'
function Inspect-Block($name, $statements) {
    if (!$statements) {
        try { . ".\$name.ps1" } catch { 'REJECT: ' + $_.Exception.Message }
    } else {
        $tokens = $null
        $errors = $null
        $content = Get-Content -Raw -LiteralPath "$name.ps1"
        $ast = [System.Management.Automation.Language.Parser]::ParseInput($content, [ref]$tokens, [ref]$errors)
        if ($errors) { throw "Invalid block: $name" }
        foreach ($statement in $ast.EndBlock.Statements) {
            try { . ([scriptblock]::Create($statement.Extent.Text)) } catch { 'REJECT: ' + $_.Exception.Message }
        }
    }
}
foreach ($statements in $false, $true) {
    $out = @(. Inspect-Block tool $statements)
    if ('OK' -cnotin $out -or $uedtPrep -isnot [scriptblock]) { throw 'Expected approved script' }
    if ('OK' -cnotin @(. Inspect-Block zip $statements)) { throw 'Expected approved ZIP' }
}
Move-Item -LiteralPath 'prepare-launcher-folder.ps1' -Destination 'approved.ps1'
Move-Item -LiteralPath 'launcher-win-x64.zip' -Destination 'approved.zip'
foreach ($inputKind in 'missing', 'tampered') {
    if ($inputKind -eq 'tampered') { Set-Content -LiteralPath 'prepare-launcher-folder.ps1' -Value '42' }
    foreach ($statements in $false, $true) {
        $uedtPrep = { 'STALE' }
        $out = @(. Inspect-Block tool $statements)
        if ($uedtPrep -or $out -ccontains 'OK' -or ($out -join "`n") -notmatch 'REJECT:') {
            throw 'Tool failure was not closed'
        }
        if ('OK' -cin @(. Inspect-Block zip $statements)) { throw 'Missing ZIP reported OK' }
        foreach ($name in 'admin','start') {
            $out = @(. Inspect-Block $name $statements)
            if (($out -join "`n") -notmatch '먼저 준비 도구의 SHA-256을 대조하고 OK를 확인하세요.') {
                throw "Missing verification guard: $name"
            }
        }
    }
}
""", encoding="utf-8-sig")
    subprocess.run(["powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", str(driver)],
                   cwd=folder, check=True, timeout=30)
    print("PASS: PowerShell file and statement paste, valid/missing/tampered SHA and guarded execution")


def check_windows_converter(base, public, values, expected):
    folder = base / "converter"
    folder.mkdir()
    source = folder / "UPDATE-GUIDE-1.2.3.md"
    env = dict(os.environ, LOCALAPPDATA=str(folder / "local"))
    store = Path(env["LOCALAPPDATA"]) / "UE-DT-Launcher/CompanyRollout"
    saved = store / "site-values.json"
    result = store / "COMPANY-UPDATE-1.2.3.md"
    converter = guide.REPO / "tools/Convert-CompanyRollout.ps1"

    def convert(document, answer="", success=True, filename=None):
        entry = source if filename is None else source.with_name(filename)
        entry.write_text(document, encoding="utf-8", newline="\n")
        process = subprocess.run(["powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass",
                                  "-File", str(converter), "-Guide", str(entry)],
                                 input=answer.encode("ascii"), env=env, capture_output=True, timeout=30)
        assert (process.returncode == 0) == success, process
        assert entry.read_text(encoding="utf-8") == document

    def filled(candidate):
        _, table, _ = guide.short_rollout_guide.marked(
            public, guide.short_rollout_guide.TABLE_START, guide.short_rollout_guide.TABLE_END)
        short = guide.short_rollout_guide
        filled_table = short.value_table(candidate, fields=short.LEGACY_VALUES)
        _, replacement, _ = short.marked(filled_table, short.TABLE_START, short.TABLE_END)
        return public.replace(table, replacement, 1)

    convert(public, success=False)
    assert not store.exists()
    for key, invalid in (("Linux 런처 폴더", "../bad"), ("서버 주소", "192.0.2.999"),
                         ("서버 포트", "99999"), ("서버 계정", "a;id"),
                         ("공용 PC 폴더", r"D:\경로$(whoami)"), ("공용 PC 계정", "a|b"),
                         ("Linux 새 PC 이름", "pc."), ("Linux 새 PC 이름", "x" * 61),
                         ("Linux 새 PC 이름", "demo-linux-pc")):
        convert(filled(dict(values, **{key: invalid})), success=False)
        assert not store.exists()
    convert(filled(values), success=False, filename="UPDATE-GUIDE-1.2.4.md")
    assert not store.exists()
    convert(filled(values).replace("### ▸ 1/1 런처 업데이트", "### ▸ 1/1 [제거] 런처 업데이트"), success=False)
    assert not store.exists()
    convert(filled(values))
    assert result.read_bytes() == expected
    assert json.loads(saved.read_text(encoding="utf-8")) == values
    replace = dict(values, **{"서버 계정": "new-ops"})
    convert(filled(replace), "n\n")
    assert result.read_bytes() == expected
    assert json.loads(saved.read_text(encoding="utf-8")) == values
    convert(filled(replace), "y\n")
    changed = guide.short_rollout_guide.render_company(public, replace).encode("utf-8")
    assert result.read_bytes() == changed
    convert(public, "y\n")
    assert result.read_bytes() == changed
    assert json.loads(saved.read_text(encoding="utf-8")) == replace
    partial = filled({"Linux 계정": "newlinux"})
    convert(partial, "n\n")
    assert result.read_bytes() == changed and json.loads(saved.read_text(encoding="utf-8")) == replace
    convert(partial, "y\n")
    partial_values = dict(replace, **{"Linux 계정": "newlinux"})
    assert result.read_bytes() == guide.short_rollout_guide.render_company(public, partial_values).encode("utf-8")
    old_result = result.with_suffix(".old")
    result.rename(old_result)
    result.mkdir()
    convert(filled(values), "y\n", success=False)
    assert json.loads(saved.read_text(encoding="utf-8")) == partial_values
    print("PASS: Windows PowerShell 5.1 converter, version/name rejection, long paths, reuse and save failure")


def guide_124_tests(base):
    short = guide.short_rollout_guide
    version = "1.2.4"
    tag = "fixture-short-guide-124"
    root = base.resolve() / "guide-124-assets"
    root.mkdir()
    fixture(root, version, short_update=True)
    records = guide.inventory(root, version, COMMIT)
    command = [sys.executable, "-B", guide.__file__, str(root), version, COMMIT,
               "--tag", tag, "--public-output", str(root)]
    subprocess.run(command, check=True)
    public = (root / guide.guide_name(version)).read_text(encoding="utf-8")
    sha = hashlib.sha256(b"synthetic exe").hexdigest()
    assert f"$h='{sha}'" in public and short.GENERAL_EXE_TOKEN not in public
    assert guide.general_update_exe_sha256(root, version, records) == sha
    assert sha not in {digest for _, digest in records.values()}
    details = {}
    guide.server_tool_hashes(root / guide.SERVER, short=True, help_details=details)
    details["uedt-linux"] = short.check_cli_help("uedt-linux", (guide.REPO / "scripts/uedt-linux").read_bytes(),
                                                "cmd_help")
    local_values = {name: example for name, (_, example, _) in short.LEGACY_VALUES.items()}
    local = short.render(guide.REPO, version, "", COMMIT, records, local_values, details,
                         general_exe_sha256=sha, local=True)
    guide.check_guide(local, records, details, local=True)
    assert "회사 로컬 빌드" in local and "github.com" not in local
    assert "server-upload/" in local and "key-verify" in local and "Convert-CompanyRollout" not in local
    assert f"서버 번들 SHA-256 `{records[guide.SERVER][1]}`" in local
    try:
        guide.check_guide(local, records, details)
    except ValueError as error:
        assert "변환 명령" in str(error)
    else:
        raise AssertionError("Company-local guide passed the public guide contract.")
    for invalid in (None, "x" * 64, sha[:63]):
        try:
            short.render(guide.REPO, version, tag, COMMIT, records, help_details=details,
                         general_exe_sha256=invalid)
        except ValueError as error:
            assert "승인 General EXE SHA-256" in str(error)
        else:
            raise AssertionError("Invalid General EXE hash was accepted.")
    chapters = {number: chapter for number, chapter in
                re.findall(r'^<a id="chapter-(\d+)"></a>\n(.*?)(?=^<a id="chapter-|\Z)', public, re.M | re.S)}
    app_steps = [label for label, _ in short.split_steps(chapters["8"]) if re.match(r"\d+/7 ", label)]
    assert app_steps == ["1/7 패키지 만들기", "2/7 결과 파일 두 개 확인", "3/7 FTP로 전송",
                         "4/7 서버에서 게시", "5/7 검증 PC에서 설치하고 실행",
                         "6/7 권장판 지정", "7/7 권장판 확인"]
    windows_update = dict(short.split_steps(chapters["5"]))["1/1 화면에서 업데이트 확인"]
    windows_extract = dict(short.split_steps(chapters["6"]))["1/4 일반 PC에 압축 풀기"]
    app = dict(short.split_steps(chapters["8"]))
    for step in (windows_update, windows_extract, app["1/7 패키지 만들기"]):
        assert re.findall(r"^(\d)\. ", step, re.M) == list("12345")
    assert "메인 창에서 **새 버전 · 업데이트 확인**" in windows_update
    assert "알림 영역의 **새 버전 확인**에서 다운로드 확인을 다시 시작" in windows_update
    extract_check, = short.FENCE.finditer(windows_extract)
    assert extract_check[2] == "powershell"
    assert windows_extract.index("2. 반입 폴더") < extract_check.start() < windows_extract.index("3. ZIP")
    assert short.RESULT.search(windows_extract, extract_check.end(), windows_extract.index("3. ZIP"))
    assert f"1.2.3에서 {version} 버전으로 올립니다." in public
    assert f"1.2.3보다 이전 버전에서 직접 올리는 경로는 {version} 최종 반영에서 확인하지 않았습니다." in public
    assert len(list(short.FENCE.finditer(chapters["1"]))) == 1
    linux_steps = dict(short.split_steps(chapters["3"]))
    assert list(linux_steps) == ["1/1 런처 업데이트", short.LINUX_REPAIR_STEP, "[선택] 인증키 권한 오류"]
    assert "짧은 명령에서 **런처 업데이트 확인 실패 · 업데이트 폴더의 위치 또는 권한 문제**" in linux_steps[short.LINUX_REPAIR_STEP]
    assert "`staging`이나 `launcher-update-state`" in linux_steps[short.LINUX_REPAIR_STEP]
    credential_step = linux_steps["[선택] 인증키 권한 오류"]
    inspect, repair, retry = [block[3].strip() for block in short.FENCE.finditer(credential_step)]
    assert all("\n" not in command and len(command) <= 100 for command in (inspect, repair, retry))
    assert inspect == "ls -ld ~/.local ~/.local/share ~/.local/share/'UE-DT Launcher'/credentials"
    assert repair == "chmod -v go-w ~/.local ~/.local/share" and retry == "uedt-linux update"
    assert "세 줄이 모두 `d`로 시작하고 소유자가 이 등록 계정이며 `credentials`가 보일 때만" in credential_step
    assert "`XDG_DATA_HOME`을 지정해 등록했거나 경로에 링크·마운트·다른 소유자" in credential_step
    assert all(result in credential_step for result in ("changed from 0775", "retained as 0700", "유지하였습니다"))
    assert "오류가 나오면 멈추고 관리자에게 문의합니다." in credential_step
    assert "credential-access-denied" in credential_step and "1.2.4부터" in credential_step
    assert f"{version} 버전으로" in public and f"{version}으로" not in public
    pair_check = app["2/7 결과 파일 두 개 확인"]
    assert "확장자 앞 이름이 같은 파일 두 개" in pair_check
    assert "4/7에서 서버가 ZIP의 SHA-256을 대조" in pair_check
    assert not any(key in pair_check for key in ("packageFile", "packageSize", "packageSha256"))
    assert "ls -ld -- /dt/store/ftp-inbox" in app["3/7 FTP로 전송"]
    first_recommendation = app["5/7 검증 PC에서 설치하고 실행"]
    verifier_rows = [row.split(" | ") for row in first_recommendation.splitlines() if row.startswith("| ")][1:]
    windows, linux, development = verifier_rows
    assert "일반 Windows 앱" in windows[0] and "prod/stable" in windows[0]
    assert "Windows Developer에서 특정 버전을 승격 전에 확인" in windows[1]
    assert re.search(r"6/7에서 이 앱을 권장판으로 지정.*\(#chapter-6\)에서 한 대를 등록.*"
                     r"일반 Windows PC 한 대에서 .*지정한 버전을 설치·실행하고 7/7로", windows[2])
    assert "Linux 앱" in linux[0] and "같은 프로젝트·트랙을 쓰는 등록 Linux PC" in linux[1]
    assert "특정 버전으로 등록했다면 승격 전에 확인" in linux[1]
    assert "권장판을 쓰는 등록이라면 6/7 직후 확인" in linux[1]
    assert re.search(r"기존 서버에서는 6/7에서 이 앱만 권장판으로 지정.*\(#chapter-4\)에서 PC 한 대를 등록.*"
                     r"지정한 버전의 실행을 확인한 뒤 7/7로", linux[2])
    assert "새 서버의 첫 PC는 위 첫 PC용 배포 순서" in linux[2]
    assert "개발용 앱" in development[0] and "dev/beta" in development[0]
    assert "같은 OS의 개발자 등록 PC" in development[1] and "승격 전에 확인" in development[1]
    assert "권장판 지정 전에 멈추고" in development[2]
    assert all("일반 Windows PC" not in " ".join(row) for row in (linux, development))
    bootstrap = chapters["8"].split('<a id="first-server-apps"></a>', 1)[1].split("\n### ", 1)[0]
    assert "기존 서버의 앱 추가는 아래 1/7" in bootstrap
    assert bootstrap.index("1/7~4/7") < bootstrap.index("6/7") < bootstrap.index("7/7에서")
    assert bootstrap.index("7/7에서") < bootstrap.index("첫 PC를 같은 앱 트랙으로 등록")
    assert "등록 PC가 없습니다." in bootstrap
    for chapter in ("4", "6"):
        assert "새 서버의 첫 PC라면 [8장 첫 PC용 배포 준비](#first-server-apps)" in chapters[chapter]
        assert "6/7에서 해당 앱의 권장판을 지정한 뒤 진행" in chapters[chapter]
        enrollment = dict(short.split_steps(chapters[chapter]))["3/4 서버에서 승인"]
        assert "폴더가 없으면 FTP에서 운영 계정의 홈에 `uedt-enroll`을 만듭니다." in enrollment
    init_steps = dict(short.split_steps(chapters["2"]))
    nginx_prep = chapters["2"].split("### ▸ 1/5 번들 준비", 1)[0]
    assert "**nginx 관리자(root)**" in nginx_prep
    assert re.search(r"nginx -T.*default_server.*nginx.conf.*원본을 백업.*nginx -t.*systemctl reload nginx.*HTTP 응답",
                     nginx_prep, re.S)
    assert "링크가 아닌 기존 일반 파일 `/etc/nginx/conf.d/ue-dt-updates.conf`" in nginx_prep
    assert "다른 사이트가 이미 기본 서버를 쓰면 담당자가 먼저 정리 방법을 정합니다." in nginx_prep
    assert "배포 서버용 18500번 포트는 비워" in chapters["2"]
    setup = init_steps["2/5 설정하고 설치"]
    assert "su - demo-server-user" in setup
    assert "`signingKeyId`는 `demo-signing-id`처럼 새로 만들 서명키의 이름" in setup
    assert "설치 단계가 서명키와 공개키를 만듭니다" in setup and "`Unmanaged destination`" in setup
    assert "`/dt/keys`에 `signing.pem`이나 `release-public.pem`" in setup
    assert "`legacyProbe`에는 `/catalogs/general/catalog.json`처럼 `/`로 시작하는 파일 경로" in setup
    assert "`coexist`는 설치 전에 기존 `/dt/ue-dt-updates`가 있고 점검 경로가 HTTP 200" in setup
    assert "404" not in setup
    verify = init_steps["4/5 연결 확인"]
    assert "nginx 적용 뒤 이 검증의 로그에서 공개·루프백 Catalog는 HTTP 401" in verify
    assert "`legacyProbe`는 `cutover`일 때 404 또는 `coexist`일 때 200" in verify
    assert "연결 확인을 마친 뒤 첫 배포 전에 새 서명키를 암호화해 백업" in verify
    assert "/docs/operations/server.md#배포-서명키" in verify
    assert "(#first-server-apps)의 1~3번을 마칩니다." in init_steps["5/5 첫 PC용 권장판 준비"]
    assert "**현재 권장판 · 없음**" in app["6/7 권장판 지정"]
    pilot = app["[선택] 일반 Windows PC 한 대에서 확인"]
    assert all(label in pilot for label in ("**설치**", "**업데이트**", "**실행**", "(#chapter-10)"))
    assert "이전 권장판이 있으면 운영자가" in pilot
    app_removal = dict(short.split_steps(chapters["10"]))["[제거] Windows 3D 앱"]
    removal_source = (guide.REPO / "src/UeDtLauncher/Gui/MainWindowAppRemoval.cs").read_text(encoding="utf-8")
    for label in ("모두 삭제", "앱이 만든 설정·로그·저장 파일과 직접 넣은 파일도 삭제",
                  "폴더 열기", "남긴 파일과 새 설치 경로가 겹칩니다", "3D 앱 삭제 완료", "3D 앱 삭제 · 일부 남음"):
        assert f'"{label}"' in removal_source and f"**{label}**" in app_removal
    assert "같은 드라이브의 보존 폴더" in app_removal and "**런처 제거...**" in app_removal
    assert not list(short.FENCE.finditer(app_removal))
    server_rollback = dict(short.split_steps(chapters["10"]))["[복구] 서버와 런처 권장판"]
    assert [block[3].strip() for block in short.FENCE.finditer(server_rollback)] == ["uedt-server rollback"]
    assert "명령이 PATH에 없으면 `~/bin/uedt-server rollback`" in server_rollback
    assert "3D 앱 권장판**을 먼저 실행" in server_rollback
    recovery, = [block[3] for block in short.FENCE.finditer(chapters["7"]) if "launcher-update" in block[3]]
    assert [len(line) for line in recovery.splitlines()] == [90, 97, 100]
    mutations = (
        (sha, short.GENERAL_EXE_TOKEN, "자리표시"),
        ("uedt-server update --code ", "uedt-server check --code ", "1장 기본 서버 업데이트 한 줄"),
        ("uedt-linux update\n```", "uedt-linux status\n```", "3장 기본 Linux 업데이트 한 줄"),
        ("PC를 등록하기 전에 [8장 첫 PC용 배포 준비](#first-server-apps)",
         "PC를 등록하기 전에 [8장](#chapter-8)", "2장 최초 권장판 필수 단계"),
        ("uedt-server app add\n```", "uedt-server app intake\n```", "8장 게시·승격·확인 명령 순서"),
        ("uedt-server app promote --select\n```", "uedt-server app add\n```", "8장 게시·승격·확인 명령 순서"),
    )
    for old, new, message in mutations:
        assert old in public
        try:
            guide.check_guide(public.replace(old, new, 1), records)
        except ValueError as error:
            assert message in str(error), error
        else:
            raise AssertionError(f"Invalid 1.2.4 guide passed: {old}")
    zip_path = root / "ue-dt-launcher-1.2.4-windows-x64.zip"
    with zipfile.ZipFile(zip_path, "w") as package:
        package.writestr("UeDtLauncher.Developer.exe", b"synthetic developer exe")
    try:
        guide.general_update_exe_sha256(root, version, records)
    except ValueError as error:
        assert "ZIP SHA-256" in str(error)
    else:
        raise AssertionError("A modified approved Windows ZIP was accepted.")
    records[zip_path.name] = (zip_path.stat().st_size, checksums.digest(zip_path))
    try:
        guide.general_update_exe_sha256(root, version, records)
    except ValueError as error:
        assert "General EXE" in str(error)
    else:
        raise AssertionError("A Developer-only Windows ZIP was accepted.")
    print("PASS: 1.2.4 default commands, FTP app workflow, approved General EXE hash and rejected mutations")



def guide_125_device_tests(base, version="1.2.5"):
    short = guide.short_rollout_guide
    assets = base.resolve() / "guide-125-assets"
    assets.mkdir()
    fixture(assets, version, short_update=True)
    records = guide.inventory(assets, version, COMMIT)
    details = {}
    guide.server_tool_hashes(assets / guide.SERVER, short=True, help_details=details)
    details["uedt-linux"] = short.check_cli_help("uedt-linux", (guide.REPO / "scripts/uedt-linux").read_bytes(),
                                                "cmd_help")
    values = {name: example for name, (_, example, _) in short.VALUES.items()}
    values.update({"서버 계정": "demoops", "Linux 계정": "olderops", "Linux 런처 폴더": "/dt/demo/older-launcher",
                   "Linux 설정 파일": "/dt/demo/older-client/launcher.config.json", "Linux 새 PC 이름": "demo-fresh",
                   "Linux 새 PC 계정": "demoops", "Linux 새 설치 상위 폴더": "/dt/demo-new"})
    public = short.render(guide.REPO, version, "fixture", COMMIT, records, help_details=details)
    local = short.render(guide.REPO, version, "", COMMIT, records, values, details, local=True)
    converted = short.render_company(public, values)
    powershell_blocks = {}
    for kind, document, is_local in (("public", public, False), ("local", local, True), ("converted", converted, False)):
        guide.check_guide(document, records, details, local=is_local)
        chapter = document.split('<a id="chapter-4"></a>', 1)[1].split('<a id="chapter-5"></a>', 1)[0]
        assert "older-client" not in chapter and "older-launcher" not in chapter
        assert chapter.index("location set") < chapter.index("run --no-launch") < chapter.index("location show")
        commands = [short.BLOCK_DEVICE.sub("", block[3], count=1).strip() for block in short.FENCE.finditer(chapter)]
        assert "launcher.config.json" in chapter
        install = next(c for c in commands if "rollout-linux-install.py --new" in c)
        assert 'rollout-linux-install.py --new "$u")' in install
        assert "demo-fresh" not in document and "/dt/demo-new" not in document
        assert document.count("✏️ 이 장비에 맞게 바꿀 값") == 5
        assert document.count("**그대로 실행** · 앞 단계와 같은 창에서 실행") == 2
        assert records["launcher-linux-x64.zip"][1] in install
        assert len(install.splitlines()) <= 8 and max(map(len, install.splitlines())) <= 100
        for broken in (
            document.replace(f"# [{short.SERVER_DEVICE}] ", "# ", 1),
            re.sub(rf"(?m)^\*\*🟦 {short.SERVER_DEVICE}\*\* · [^\n]+$", "**장비**", document, count=1),
            document.replace("**그대로 실행**", "**실행**", 1),
            document.replace("| 설정 파일 |", "| 파일 |", 1),
        ):
            try:
                guide.check_guide(broken, records, details, local=is_local)
            except ValueError as error:
                assert "장비" in str(error)
            else:
                raise AssertionError("A command block without a matching device label passed.")
        blocks = list(short.FENCE.finditer(document))
        powershell_blocks[kind] = [command[3] for command in blocks if command[2] == "powershell"]
        for command in blocks:
            if command[2] == "bash" and os.name != "nt" and shutil.which("bash"):
                subprocess.run(["bash", "-n", "-c", command[3]], check=True)
        missing_config = re.sub(r"(?m)^\$config = .+\n", "", document, count=1)
        sample_in_command = document.replace("pack $package", r"pack 'D:\Builds\Demo Windows.zip'", 1)
        relative_sample = document.replace("pack $package", r"pack '.\Demo Windows.zip'", 1)
        sample_zip = document.replace(r"-LiteralPath .\launcher-win-x64.zip", "-LiteralPath 'Demo Windows.zip'", 1)
        wrong_zip = document.replace(r"-LiteralPath .\launcher-win-x64.zip", r"-LiteralPath .\other.zip", 1)
        wrong_script = document.replace("Join-Path $PWD 'prepare-launcher-folder.ps1'",
                                        "Join-Path $PWD 'different.ps1'", 1)
        for broken, diagnostic in ((missing_config, "$config"), (sample_in_command, "절대 경로"),
                                   (relative_sample, "절대 경로"), (sample_zip, "절대 경로"),
                                   (wrong_zip, "launcher-win-x64.zip"), (wrong_script, "prepare-launcher-folder.ps1")):
            assert broken != document
            try:
                guide.check_guide(broken, records, details, local=is_local)
            except ValueError as error:
                assert diagnostic in str(error), error
            else:
                raise AssertionError("An invalid PowerShell command passed the guide check.")
        print(f"PASS {kind}: {len(blocks)} copy blocks checked, including {len(powershell_blocks[kind])} PowerShell")
    for program, roles in (
        ("~/bin/uedt-server enroll", (short.SERVER_DEVICE, short.LINUX_DEVICE)),
        ("uedt-linux update", (short.LINUX_DEVICE, short.SERVER_DEVICE)),
    ):
        original_role, changed_role = roles
        suspect = next(block for block in short.FENCE.finditer(public) if program in block[3])
        original_banner = short.device_banner(suspect)
        wrong_code = suspect[0].replace(f"[{original_role}]", f"[{changed_role}]", 1)
        wrong_banner = original_banner.replace(
            f"{short.DEVICE_ICONS[original_role]} {original_role}", f"{short.DEVICE_ICONS[changed_role]} {changed_role}")
        old = original_banner + "\n\n**그대로 실행**\n\n" + suspect[0]
        wrong = public.replace(old, wrong_banner + "\n\n**그대로 실행**\n\n" + wrong_code, 1)
        assert wrong != public
        try:
            guide.check_guide(wrong, records, details)
        except ValueError as error:
            assert "명령과 장비 불일치" in str(error)
        else:
            raise AssertionError(f"Wrong device for {program} was accepted.")

    legacy = {name: example for name, (_, example, _) in short.LEGACY_VALUES.items()}
    legacy.update({"Linux 런처 폴더": "/dt/production/streaming/launcher",
                   "Linux 새 PC 이름": "demo-city-streaming-linux-01"})
    assert len(legacy) == 10
    payload = import_module("company_local_payload")
    payload.check_guide_inputs(guide.REPO, "1.2.4", COMMIT, legacy)
    payload.check_guide_inputs(guide.REPO, version, COMMIT, legacy)
    converted_legacy = short.render_company(public, legacy)
    guide.check_guide(converted_legacy, records, details)
    legacy_install = next(block[3] for block in short.FENCE.finditer(converted_legacy)
                          if "rollout-linux-install.py --new" in block[3])
    assert "/dt/production/" not in converted_legacy and "demo-city-streaming-linux-01" not in converted_legacy
    assert 'rollout-linux-install.py --new "$u")' in legacy_install
    assert len(legacy_install.splitlines()[1:]) <= 8 and max(map(len, legacy_install.splitlines())) <= 100
    assert "github.com" not in local.lower()
    assert f"🟦 {short.SERVER_DEVICE}** · demoops" in local
    assert f"🟧 {short.LINUX_DEVICE}** · 실제 등록 계정" in local
    if os.name == "nt":
        block_file = base / "powershell-blocks.json"
        block_file.write_text(json.dumps(powershell_blocks), encoding="utf-8")
        parser = base / "parse-guide-blocks.ps1"
        parser.write_text("""
param([string]$Blocks)
$ErrorActionPreference = 'Stop'
$documents = ConvertFrom-Json -InputObject ([IO.File]::ReadAllText($Blocks))
foreach ($document in $documents.PSObject.Properties) {
    foreach ($source in $document.Value) {
        $tokens = $errors = $null
        [void][System.Management.Automation.Language.Parser]::ParseInput($source, [ref]$tokens, [ref]$errors)
        if ($errors.Count) { throw ("{0}: {1}" -f $document.Name, ($errors -join ' | ')) }
    }
}
""", encoding="utf-8-sig")
        subprocess.run(["powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File",
                        str(parser), str(block_file)], check=True, timeout=30)
        before, _, after = short.marked(public, short.TABLE_START, short.TABLE_END)
        source = base / guide.guide_name(version)
        source.write_text(before + short.value_table(values) + after, encoding="utf-8")
        env = dict(os.environ, LOCALAPPDATA=str(base / "converter-125"))
        converter = guide.REPO / "tools/Convert-CompanyRollout.ps1"
        subprocess.run(["powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass",
                        "-File", str(converter), "-Guide", str(source)], env=env, check=True, timeout=30)
        path = Path(env["LOCALAPPDATA"]) / "UE-DT-Launcher/CompanyRollout" / guide.guide_name(version, private=True)
        assert path.read_text(encoding="utf-8") == converted
        env["LOCALAPPDATA"] = str(base / "converter-125-legacy")
        store = Path(env["LOCALAPPDATA"]) / "UE-DT-Launcher/CompanyRollout"
        store.mkdir(parents=True)
        write_json(store / "site-values.json", legacy)
        source.write_text(public, encoding="utf-8")
        subprocess.run(["powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass",
                        "-File", str(converter), "-Guide", str(source)], env=env, check=True, timeout=30)
        stored = (store / guide.guide_name(version, private=True)).read_text(encoding="utf-8")
        assert stored == converted_legacy
        assert json.loads((store / "site-values.json").read_text(encoding="utf-8")) == legacy
        windows = converted_legacy.split('<a id="chapter-6"></a>', 1)[1].split('<a id="chapter-7"></a>', 1)[0]
        prep_block, = [short.BLOCK_DEVICE.sub("", block[3], count=1) for block in short.FENCE.finditer(windows)
                       if "& $uedtPrep -PromptForDevice\n" in block[3]]
        driver = base / "test-device-preview.ps1"
        driver.write_text(r"""
param([string]$Prepare, [string]$Folder, [string]$Account, [string]$Answer)
$ErrorActionPreference = 'Stop'
$answers = [Collections.Generic.Queue[string]]::new()
foreach ($entry in @($Folder, $Account, $Answer)) { $answers.Enqueue($entry) }
function Read-Host { $answers.Dequeue() }
$uedtPrep = [scriptblock]::Create([IO.File]::ReadAllText($Prepare))
""" + prep_block + "\nif (Test-Path -LiteralPath $Folder) { exit 2 }\nexit $LASTEXITCODE\n",
                          encoding="utf-8-sig")
        for leaf, account in (("north", r"NORTH\operator"), ("south", r"SOUTH\kiosk")):
            folder = base / f"windows-{leaf}"
            run = subprocess.run(["powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File",
                                  str(driver), str(guide.REPO / "scripts/prepare-launcher-folder.ps1"),
                                  str(folder), account, "n"], capture_output=True, timeout=30)
            assert run.returncode == 1 and not folder.exists(), run
            assert str(folder).encode() in run.stdout and account.encode() in run.stdout, run
        rejected = subprocess.run(["powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File",
                                   str(driver), str(guide.REPO / "scripts/prepare-launcher-folder.ps1"),
                                   str(base / "Demo Launcher"), r"DEMO\DemoUser", "y"],
                                  capture_output=True, timeout=30)
        assert rejected.returncode == 1 and not (base / "Demo Launcher").exists(), rejected

    print(f"PASS: {version} public, local and converted guide blocks, tamper rejection and per-device inputs")


def check_windows_placement_resume(base, prepare=None):
    if os.name != "nt":
        return
    prepare = prepare or guide.REPO / "scripts/prepare-launcher-folder.ps1"
    work = base.resolve() / "placement-resume"
    work.mkdir()
    archive = work / "approved.zip"
    profile = work / "company-enrollment.json"
    launch_files = {"UeDtLauncher.exe": b"approved EXE", "uninstall-launcher.cmd": b"approved uninstall"}
    with zipfile.ZipFile(archive, "w") as packed:
        for name, data in launch_files.items():
            packed.writestr(name, data)
    profile.write_bytes(b'{"fixture":true}')
    version = f"1.3.0+{COMMIT}"
    exe_sha = hashlib.sha256(launch_files["UeDtLauncher.exe"]).hexdigest()

    def approved(folder):
        receipt = {"schemaVersion": 1, "executable": str(folder / "UeDtLauncher.exe"),
                   "build": version, "sha256": exe_sha}
        return {**launch_files, profile.name: profile.read_bytes(),
                "launcher-base-approval.json": json.dumps(receipt).encode("utf-8")}

    def setup(folder):
        return subprocess.run(
            ["powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", str(prepare),
             "-LauncherFolder", str(folder), "-InstallZip", str(archive), "-InstallZipSha256",
             checksums.digest(archive), "-EnrollmentProfile", str(profile), "-ApprovedBuild", version],
            env=dict(os.environ, TEMP=str(work), TMP=str(work)), capture_output=True, timeout=30)

    def snapshot(folder):
        return {file.name: (file.read_bytes(), file.stat().st_mtime_ns) for file in folder.iterdir()}

    for count in range(5):
        folder = work / f"중단 후 재개 {count}"
        folder.mkdir()
        expected = approved(folder)
        for name in list(expected)[:count]:
            file = folder / name
            file.write_bytes(expected[name])
            os.utime(file, (1234567890, 1234567890))
        before = snapshot(folder)
        result = setup(folder)
        assert result.returncode == 0 and b"OK stage=windows-setup" in result.stdout, result
        after = snapshot(folder)
        assert before == {name: after[name] for name in before}
        assert after.keys() == expected.keys()
        for name, data in expected.items():
            actual = after[name][0]
            if name == "launcher-base-approval.json":
                assert json.loads(actual) == json.loads(data)
            else:
                assert actual == data

    names = [*approved(work), "unknown.txt"]
    for index, name in enumerate(names):
        folder = work / f"재개 거부 {index}"
        folder.mkdir()
        data = approved(folder).get(name, b"unrelated")
        (folder / name).write_bytes(b"X" + data[1:])
        before = snapshot(folder)
        result = setup(folder)
        assert result.returncode == 1 and name.encode() in result.stderr, result
        operator_error(result.stderr, "windows-setup", 1)
        assert snapshot(folder) == before
    origin = work / "hard-link-source"
    target = work / "hard-link-target"
    origin.mkdir()
    target.mkdir()
    expected = approved(target)
    for name, data in expected.items():
        original = origin / name
        original.write_bytes(data)
        linked = target / name
        os.link(original, linked)
        before = snapshot(target)
        result = setup(target)
        assert result.returncode == 1 and name.encode() in result.stderr, result
        operator_error(result.stderr, "windows-setup", 1)
        assert "하드 링크".encode() in result.stderr, result
        assert snapshot(target) == before and os.path.samefile(original, linked)
        linked.unlink()
    assert {path.name: path.read_bytes() for path in origin.iterdir()} == expected
    assert not tuple(target.iterdir())
    print("PASS: Windows placement replay after each file, with changed and unknown files preserved")


if __name__ == "__main__":
    verify_new_linux_install_hash()
    main()
    with tempfile.TemporaryDirectory() as temporary:
        short_guide_tests(Path(temporary))
        guide_124_tests(Path(temporary))
        guide_125_device_tests(Path(temporary))
        check_windows_placement_resume(Path(temporary))
