#!/usr/bin/env python3
"""Exercise the guide publisher's success and fail-closed paths with small assets."""

import base64
from copy import deepcopy
import hashlib
from importlib import import_module
from io import StringIO
import json
import os
from pathlib import Path
import re
import runpy
import stat
import subprocess
import sys
import tarfile
import tempfile
from types import SimpleNamespace
from unittest.mock import patch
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


def check_windows_discovery(base):
    helper = guide.REPO / "packaging/company-rollout-windows-discovery.ps1"
    test = base / "discovery.ps1"
    device = {"launcher": str(base / "UeDtLauncher.exe")}
    recovery = guide.render_windows_recovery(VERSION, {guide.WINDOWS_PORTABLE: (1, "b" * 64)},
                                              {"transfer": {"windowsPc1Zip": str(base / guide.WINDOWS_PORTABLE)}},
                                              [("PC1", device)])
    recovery_values = re.findall(r"```powershell\n(.*?)\n```", recovery, re.S)[0]
    test.write_text(helper.read_text(encoding="utf-8") + r"""
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
Set-Location -LiteralPath $root
function Get-UedtRolloutShortcuts { Get-ChildItem -LiteralPath $root -Filter '*.lnk' -File }
function Get-UedtShortcutConfig($Verifier, $Launcher, $Link) {
    if ([string]::IsNullOrWhiteSpace($Link.Arguments) -or $Link.Arguments -in @('gui', '--gui')) {
        return (Join-Path $root 'launcher.config.json')
    }
    if ($Link.Arguments -match '^(?:gui|shortcut-gui) --config "([^"]+)"$') { return $Matches[1] }
}
function New-TestShortcut($Name, $Config, $Mode = 'gui', $Target = $expectedLauncher) {
    'fixture' | Set-Content -LiteralPath $Config -Encoding utf8
    $owner = [Security.Principal.WindowsIdentity]::GetCurrent().User
    $acl = Get-Acl -LiteralPath $Config
    $acl.SetOwner($owner)
    Set-Acl -LiteralPath $Config -AclObject $acl
    $link = (New-Object -ComObject WScript.Shell).CreateShortcut((Join-Path $root $Name))
    $link.TargetPath = $Target
    if ($Mode -eq 'bare-gui') { $link.Arguments = 'gui' }
    elseif ($Mode -eq 'invalid-shortcut-gui') { $link.Arguments = 'shortcut-gui --config="' + $Config + '"' }
    elseif ($Mode) { $link.Arguments = $Mode + ' --config "' + $Config + '"' }
    $link.Save()
}
function Assert-FailedDiscovery($Count) {
    $failure = @(Resolve-UedtRolloutDevice -Launcher $expectedLauncher *>&1)
    $line = [regex]::Match("$($failure[0])", '^❌ .*로그 (.+)$')
    if ($failure.Count -ne 1 -or !$line.Success) { throw 'Expected one failure.' }
    $log = $line.Groups[1].Value
    if ((Get-Content -LiteralPath $log -Raw -Encoding utf8) -notmatch ('후보 ' + $Count + '개')) {
        throw 'Candidate count did not match the protected log.'
    }
}
$expectedLauncher = Join-Path $root 'UeDtLauncher.exe'
$testExecutable = Join-Path ([Environment]::SystemDirectory) 'where.exe'
Copy-Item -LiteralPath $testExecutable -Destination $expectedLauncher
Assert-FailedDiscovery 0
$one = Join-Path $root '등록 one.json'
$two = Join-Path $root '등록 two.json'
New-TestShortcut 'DT app.lnk' $two 'run'
Assert-FailedDiscovery 0
$otherFolder = Join-Path $root 'other-installation'
[void][IO.Directory]::CreateDirectory($otherFolder)
$other = Join-Path $otherFolder 'UeDtLauncher.exe'
Copy-Item -LiteralPath $testExecutable -Destination $other
New-TestShortcut 'DT Launcher other.lnk' $two 'gui' $other
Assert-FailedDiscovery 0
$default = Join-Path $root 'launcher.config.json'
New-TestShortcut 'DT Launcher invalid.lnk' $two 'invalid-shortcut-gui'
New-TestShortcut 'DT Launcher gui only.lnk' $default 'bare-gui'
if ((Resolve-UedtRolloutDevice -Launcher $expectedLauncher).Config -ne $default) {
    throw 'Bare gui must use the adjacent configuration without counting invalid shortcut-gui.'
}
Remove-Item -LiteralPath (Join-Path $root 'DT Launcher gui only.lnk')
New-TestShortcut 'DT Launcher.lnk' $one 'shortcut-gui'
$diagnostic = @(Resolve-UedtRolloutDevice -Launcher $expectedLauncher *>&1)
$found = $diagnostic[0]
if ($found -is [Management.Automation.InformationRecord]) {
    $detail = [regex]::Match("$found", '로그 (.+)$')
    if ($detail.Success) { Get-Content -LiteralPath $detail.Groups[1].Value -Encoding utf8 }
}
if ($found.Config -ne $one -or $found.Launcher -ne $expectedLauncher) { throw 'One shortcut did not resolve.' }
New-TestShortcut 'DT Launcher duplicate.lnk' $one
if ((Resolve-UedtRolloutDevice -Launcher $expectedLauncher).Config -ne $one) { throw 'Equivalent shortcuts must denote the same registration.' }
$UedtPC1 = [pscustomobject]@{ Account = $found.Account; Launcher = $other; Config = $two }
$UedtRecoveryDevice = $UedtPC1
""" + recovery_values + "\n" + r"""
if ($Launcher -ne $expectedLauncher -or $UedtRecoveryDevice.Config -ne $one) { throw 'Recovery reused stale registration values.' }
New-TestShortcut 'DT Launcher distinct.lnk' $two
Assert-FailedDiscovery 2
if ((Resolve-UedtRolloutDevice -Launcher $expectedLauncher -Config ($two.Replace('\', '/'))).Config -ne $two) {
    throw 'Explicit config must constrain discovery.'
}
New-TestShortcut 'DT Launcher default.lnk' $default ''
Assert-FailedDiscovery 3
if ((Resolve-UedtRolloutDevice -Launcher $expectedLauncher -Config $default).Config -ne $default) {
    throw 'Argument-free launcher must use the adjacent configuration.'
}
""", encoding="utf-8-sig")
    shell = Path(os.environ["SystemRoot"]) / "System32/WindowsPowerShell/v1.0/powershell.exe"
    result = subprocess.run([str(shell), "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", str(test)],
                            capture_output=True, encoding="utf-8")
    assert result.returncode == 0, result.stdout + result.stderr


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
    update.args = SimpleNamespace(previous_config=None, previous_version="1.1.5", site_values=base / "site.json")
    update.json_command = lambda *_: {"version": "1.1.5+fixture"}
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
            assert "후보 {}개".format(count) in str(exc)
        else:
            raise AssertionError("Discovery accepted an ambiguous or missing configuration.")

    update.log = StringIO()
    overrides = {"VERSIONS": versions, "OPERATOR_STATE": state, "PENDING": base / "pending",
                 "active_publish": lambda: active}
    with patch.dict(update.server_before.__func__.__globals__, overrides):
        reject(0)
        first = make_candidate("release-1.1.5")
        update.server_before()
        assert saved["previous_config"] == str(first)
        second = make_candidate("release-other")
        reject(2)
        assert str(first) in update.log.getvalue() and str(second) in update.log.getvalue()
        update.args.previous_config = second
        update.server_before()
        assert saved["previous_config"] == str(second)


def check_prepare_tools(base, site_values):
    home = base / "운영 홈"
    home.mkdir()
    site_values["server"]["archive"] = str(base / "승인 번들.tar.gz")
    archive = Path(site_values["server"]["archive"])
    source = base / "tool-fixture.py"

    def prepare(version):
        records = {guide.SERVER: (archive.stat().st_size, checksums.digest(archive)),
                   guide.WINDOWS_PORTABLE: (1, "b" * 64)}
        values = dict(site_values)
        for section in ("windows", "windowsPc2"):
            values[section] = dict(values[section], version=version, commit=COMMIT)
        rendered = guide.render(version, "`fixture`", COMMIT, records, values)
        commands = re.findall(r"```bash\n(.*?)\n```", rendered, re.S)
        calls = [block for block in commands if block.startswith("python3 ")]
        assert len(calls) == 4 and all(block.startswith("python3 -I -B ") for block in calls)
        command, = [block for block in commands if 'target="$HOME/uedt-tools-' in block]
        result = subprocess.run(["bash", "-c", command], env=dict(os.environ, HOME=str(home)),
                                capture_output=True, encoding="utf-8")
        destination = home / ("uedt-tools-" + version + "-" + records[guide.SERVER][1])
        return result, destination

    def preparation_log():
        return max(home.glob(".uedt-tool-prepare.*.log"), key=lambda path: path.stat().st_mtime_ns).read_text(encoding="utf-8")

    source.write_text("approved fixture\n", encoding="utf-8")
    manifest = base / "SHA256SUMS"
    manifest.write_text("".join("{}  {}\n".format(checksums.digest(source), name)
                                for name in ("update-site.py", "site_values.py")), encoding="ascii")
    with archive.open("wb") as stream, tarfile.TarFile.gzopen(None, mode="w", fileobj=stream) as bundle:
        for name in ("update-site.py", "site_values.py"):
            bundle.add(source, arcname="ue-dt-server-rhel84/" + name)
        bundle.add(manifest, arcname="ue-dt-server-rhel84/SHA256SUMS")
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
        assert rejected.returncode and rejected.stdout.startswith("FAIL stage=prepare rc=")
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
    assert altered.returncode and "기존 도구" in preparation_log()
    assert tool.read_text(encoding="utf-8") == "preserve existing\n"
    later, new_target = prepare("1.1.7")
    assert later.returncode == 0 and new_target != target, later.stderr
    assert (new_target / tool.name).read_bytes() == source.read_bytes()
    assert tool.read_text(encoding="utf-8") == "preserve existing\n" and not list(home.glob(".uedt-tools.*"))
    linked = home / ("uedt-tools-1.1.8-" + checksums.digest(archive))
    linked.symlink_to(new_target, target_is_directory=True)
    rejected, _ = prepare("1.1.8")
    assert rejected.returncode and linked.is_symlink() and (new_target / tool.name).read_bytes() == source.read_bytes()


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


def main():
    with tempfile.TemporaryDirectory() as temporary:
        base = Path(temporary).resolve()
        built = base / "build"
        assets = built / "assets"
        assets.mkdir(parents=True)
        fixture(assets)
        if os.name == "nt":
            check_windows_discovery(base)
        else:
            check_server_discovery(base)
        args = [sys.executable, guide.__file__, str(assets), VERSION, COMMIT,
                "--tag", "fixture-company-rollout-unpublished", "--public-output", str(base / "public")]

        def run(*extra, rc=0, diagnostic=None):
            result = subprocess.run([*args, *map(str, extra)], capture_output=True)
            assert result.returncode == rc, result.stderr
            if diagnostic:
                assert diagnostic in result.stderr.decode("utf-8"), result.stderr
            return result.stdout.decode("utf-8")

        output = assets / "UPDATE-GUIDE-1.1.6.md"
        site = base / "site 값.json"
        private = base / "private"
        staging = base / "private-staging"
        site_values = {"schemaVersion": 1,
            "server": {"account": "serverfixture", "previousVersion": "1.1.5",
                       "archive": "/home/serverfixture/pack age.tar.gz", "previousConfig": "/approved/직전 값.conf"},
            "linux": {"account": "linuxfixture", "launcher": "/home/linuxfixture/UeDtLauncher",
                      "config": "/home/linuxfixture/launcher.config.json"},
            "windows": {"account": "DEMO\\fixture", "launcher": r"C:\DT\UeDtLauncher.exe",
                        "config": "C:\\DT\\구성 '’ & $(example).json"},
            "windowsPc2": {"account": "DEMO\\fixture-pc2", "launcher": r"E:\Shared DT\UeDtLauncher.exe",
                           "config": r"C:\DT-pc2\launcher.config.json"},
            "transfer": {"serverInbox": "/example/inbox/<package>",
                         "windowsPc1Zip": r"D:\private-drop\launcher-win-x64.zip",
                         "windowsPc2Zip": r"E:\private-drop\launcher-win-x64.zip"}}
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
        run("--site-values", site, "--private-output", private, "--private-staging", staging,
            rc=1, diagnostic="transfer.windowsPc1Zip")
        assert not output.exists() and not staging.exists()

        single_pc = deepcopy(site_values)
        del single_pc["windowsPc2"]
        del single_pc["transfer"]["windowsPc2Zip"]
        write_json(site, single_pc)
        single_stage = base / "single-pc-staging"
        run("--site-values", site, "--private-output", private, "--private-staging", single_stage)
        single_guide = (single_stage / guide.guide_name(VERSION, private=True)).read_text(encoding="utf-8")
        assert "**PC1 값**" in single_guide and "**PC2 값**" not in single_guide
        output.unlink()

        discovery_site = deepcopy(site_values)
        discovery_site["server"]["previousConfig"] = ""
        discovery_site["windows"] = dict(account=site_values["windows"]["account"],
                                         launcher=site_values["windows"]["launcher"], config="")
        discovery_site["windowsPc2"] = dict(launcher=site_values["windowsPc2"]["launcher"])
        write_json(site, discovery_site)
        discovery_stage = base / "discovery-staging"
        run("--site-values", site, "--private-output", private, "--private-staging", discovery_stage)
        discovery_guide = (discovery_stage / guide.guide_name(VERSION, private=True)).read_text(encoding="utf-8")
        assert "### Windows 탐색 함수" in discovery_guide and "여기에 입력" not in discovery_guide
        assert "-Account " + guide.ps(discovery_site["windows"]["account"]) in discovery_guide
        assert "-Launcher " + guide.ps(discovery_site["windowsPc2"]["launcher"]) in discovery_guide
        assert "$UedtRecoveryDevice = $UedtPC1" in discovery_guide and "$UedtRecoveryDevice = $UedtPC2" in discovery_guide
        assert "Get-Variable -Name UedtPC" not in discovery_guide
        assert "previousConfig" not in json.loads((discovery_stage / "uedt-server-values.json").read_bytes())["server"]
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
        private_name = "COMPANY-UPDATE-1.1.6.md"
        private_guide = (staging / private_name).read_text(encoding="utf-8")
        assert "serverfixture" not in public and "serverfixture" in private_guide
        assert "/example/inbox/&lt;package&gt;" in private_guide and "private-drop" not in public
        for device in ("server", "linux"):
            assert "transfer" not in json.loads((staging / ("uedt-" + device + "-values.json")).read_bytes())
        assert "여기에 입력" in public and "여기에 입력" not in private_guide and "fixture-pc2" in private_guide
        checksum = checksums.digest(assets / guide.WINDOWS_PORTABLE)
        recovery = private_guide.split("## 자동 업데이트 실패 시 직접 교체", 1)[1]
        assert recovery.count("$ApprovedZipSha256 = '{}'".format(checksum)) == 2
        for json_section, label in (("windows", "PC1"), ("windowsPc2", "PC2")):
            assert ("$Launcher = " + guide.ps(site_values[json_section]["launcher"])) in recovery
            assert ("$Zip = " + guide.ps(site_values["transfer"]["windows{}Zip".format(label.title())])) in recovery
        assert "$ApprovedZipSha256 = '<여기에 입력>'" in public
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
        if os.name != "nt":
            check_prepare_tools(base, site_values)
    print("PASS: public/private guide, quoting, tag gate, asset paths, tampering and missing assets")


if __name__ == "__main__":
    main()
