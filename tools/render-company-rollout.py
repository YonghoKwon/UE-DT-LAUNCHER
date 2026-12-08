#!/usr/bin/env python3
"""Generate and verify the company release guide in the release staging area."""

import argparse
import base64
from html import escape
from importlib import import_module
import json
import os
from os import open as open_fd
from pathlib import Path
import re
import shlex
import stat
import subprocess
import sys
import zipfile

from ci_text import configure_console
from markdown_shell_blocks import shell_block_errors

configure_console()
REPO = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(REPO / "scripts"))
from site_values import OPTIONAL_FIELDS, SiteValuesError, invalid, load_site_values, unique_object


digest = import_module("write-release-checksums").digest
SUMS = "SHA256SUMS.txt"
SERVER = "ue-dt-server-rhel84.tar.gz"
WINDOWS_PORTABLE = "launcher-win-x64.zip"
ARCHIVES = (SERVER, "launcher-linux-x64.zip", WINDOWS_PORTABLE, "launcher-win-x64-developer.zip")
TABLE = re.compile(r"<!-- assets:begin -->\n(.*?)\n<!-- assets:end -->", re.S)
ROW = re.compile(r"\| ([A-Za-z0-9._-]+) \| ([1-9][0-9]*) \| ([a-f0-9]{64}) \|")
HEADER = ["| 파일 | 바이트 | SHA-256 |", "|---|---:|---|"]
PLACEHOLDER = "여기에 입력"
TEMPLATE_FIELD = re.compile(r"\{\{([A-Z_]+)\}\}")


def guide_name(version, private=False):
    prefix = "COMPANY-UPDATE" if private else "UPDATE-GUIDE"
    return "{}-{}.md".format(prefix, version)


def require(condition, message):
    if not condition:
        raise ValueError(message)


def read_json(value):
    return json.loads(value, object_pairs_hook=unique_object)


def inventory(root, version, commit):
    expected = {"BUILD-INFO.json", "prepare-launcher-folder.ps1", "ue-dt-launcher-" + version + ".spdx.json"}
    expected.update(ARCHIVES)
    expected.update(name + ".sha256" for name in ARCHIVES)
    prefixes = {platform: "ue-dt-launcher-{}-{}".format(version, platform)
                for platform in ("linux-x64", "windows-x64")}
    expected.update(prefix + ext for prefix in prefixes.values() for ext in (".zip", ".release.json"))
    paths = {p.name: p for p in root.iterdir() if p.name not in (guide_name(version), SUMS)}
    require(paths.keys() == expected, "Release asset inventory differs from the expected names.")
    records = {}
    for name, path in sorted(paths.items()):
        info = path.lstat()
        require(stat.S_ISREG(info.st_mode) and path.resolve(strict=True) == path and info.st_nlink == 1 and info.st_size > 0,
                "Expected a nonempty release file: " + name)
        records[name] = (info.st_size, digest(path))
    build = read_json(paths["BUILD-INFO.json"].read_bytes())
    require(build["sourceCommit"] == commit and build["version"] == version, "BUILD-INFO source or version mismatch.")
    for name in ARCHIVES:
        checksum = "{}  {}\n".format(records[name][1], name).encode("ascii")
        require(paths[name + ".sha256"].read_bytes() == checksum, "Archive sidecar mismatch: " + name)
    for platform, prefix in prefixes.items():
        name = prefix + ".zip"
        size, checksum = records[name]
        sidecar = read_json(paths[prefix + ".release.json"].read_bytes())
        expected_sidecar = dict(schemaVersion=1, packageFile=name, packageSize=size, packageSha256=checksum,
                                version=version, platform=platform, projectId="ue-dt-launcher",
                                environment="prod", channel="stable")
        require(all(sidecar.get(key) == value for key, value in expected_sidecar.items()),
                "Release metadata mismatch: " + name)
        suffix = ".exe" if platform == "windows-x64" else ""
        general, developer = "UeDtLauncher" + suffix, "UeDtLauncher.Developer" + suffix
        require(sidecar.get("entryPoint") == general and sidecar.get("executablePaths") == [developer],
                "Release executable metadata mismatch: " + name)
        with zipfile.ZipFile(paths[name]) as package:
            require(sorted(package.namelist()) == sorted([general, developer, "launcher-build.json"]),
                    "Unexpected update ZIP inventory: " + name)
            require(package.getinfo("launcher-build.json").file_size <= 4096, "Invalid launcher build descriptor.")
            descriptor = read_json(package.read("launcher-build.json"))
        require(descriptor == dict(version=version, commit=commit, general=version + "+" + commit,
                                    developer=version + "+" + commit), "Launcher build descriptor mismatch: " + name)
    return records


def check_guide(guide, records):
    tables = TABLE.findall(guide)
    require(len(tables) == 1 and not re.search(r"\{\{[A-Z_]+\}\}", guide), "Invalid guide table or unresolved field.")
    rows = tables[0].splitlines()
    require(rows[:2] == HEADER, "Invalid guide asset headers.")
    parsed = {}
    for line in rows[2:]:
        match = ROW.fullmatch(line)
        require(match is not None and match[1] not in parsed, "Invalid or duplicate guide asset row.")
        parsed[match[1]] = (int(match[2]), match[3])
    require(parsed == records, "Guide asset table does not match the release files.")
    require(not list(shell_block_errors(guide)), "Guide commands are unsafe to paste.")


def tag_label(tag, commit, require_tag):
    require(re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9._-]{0,79}", tag) is not None and
            subprocess.run(["git", "check-ref-format", "refs/tags/" + tag], cwd=REPO).returncode == 0,
            "Specify a valid release tag.")
    ref = "refs/tags/" + tag
    result = subprocess.run(["git", "show-ref", "--verify", "--quiet", ref], cwd=REPO)
    require(result.returncode in (0, 1), "Unable to check the release tag.")
    if result.returncode == 1:
        require(not require_tag, "Create and verify the approved release tag before publishing.")
        return "`{}` (예정 태그)".format(tag)
    peeled = subprocess.check_output(["git", "rev-parse", "--verify", ref + "^{commit}"], cwd=REPO,
                                     encoding="ascii").strip()
    require(peeled == commit, "The release tag points to a different source commit.")
    return "`{}`".format(tag)


def ps(value):
    # PowerShell also treats smart quotes as delimiters. Only Base64 enters the parser.
    encoded = base64.b64encode(value.encode("utf-8")).decode("ascii")
    return "([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{}')))".format(encoded)


def device_resolution(label, values):
    account, launcher, config = (ps(values.get(key, "")) for key in ("account", "launcher", "config"))
    return ("$Uedt{0} = Resolve-UedtRolloutDevice -Account {1} -Launcher {2} -Config {3}"
            .format(label, account, launcher, config))


def render_windows_recovery(version, records, site, devices):
    heading = "\n## 자동 업데이트 실패 시 직접 교체\n"
    operations_guide = (REPO / "docs/operations/company-update-guide.md").read_text(encoding="utf-8")
    _, separator, recovery = operations_guide.partition(heading)
    before, opening, rest = recovery.partition("\n```powershell\n")
    _, closing, after = rest.partition("\n```\n")
    require(separator and opening and closing, "Windows recovery instructions are missing.")

    def values_block(launcher, zip_path, checksum, setup="$UedtRecoveryDevice = $null"):
        return ("```powershell\n$V = '{}'\n{}\n$Launcher = {}\n$Zip = {}\n$ApprovedZipSha256 = '{}'\n"
                "$CheckLogDir = Split-Path -Parent $Zip\n```").format(version, setup, launcher, zip_path, checksum)

    if site is None:
        missing = "<" + PLACEHOLDER + ">"
        inputs = values_block("'" + missing + "'", "'" + missing + "'", missing)
    else:
        blocks = []
        for label, values in devices:
            zip_field = "windows{}Zip".format(label.title())
            zip_path = site.get("transfer", {}).get(zip_field, "")
            if not zip_path.strip():
                raise invalid("transfer." + zip_field)
            if all(values.get(key) for key in ("account", "launcher", "config")):
                launcher = ps(values["launcher"])
                setup = "$UedtRecoveryDevice = [pscustomobject]@{{ Account = {}; Config = {} }}".format(
                    ps(values["account"]), ps(values["config"]))
                detail = "기본 런처 <code>{}</code>".format(escape(values["launcher"]))
            else:
                context = "$Uedt" + label
                setup = ("$UedtRecoveryDevice = Get-Variable -Name {0} -ValueOnly -ErrorAction SilentlyContinue\n"
                         "if (-not $UedtRecoveryDevice) {{ {1}; $UedtRecoveryDevice = {2} }}".format(
                             context[1:], device_resolution(label, values), context))
                launcher = "$(if ($UedtRecoveryDevice) { $UedtRecoveryDevice.Launcher })"
                detail = "해당 PC의 등록 바로가기 탐색 결과를 사용합니다. 새 콘솔이면 먼저 Windows 탐색 함수 블록을 실행하세요."
            blocks.append("**{} 값** · {}\n\n{}".format(label, detail,
                          values_block(launcher, ps(zip_path), records[WINDOWS_PORTABLE][1], setup)))
        inputs = "\n\n".join(blocks)
    return (separator + before).strip() + "\n\n" + inputs + "\n" + after


def render(version, tag, commit, records, site=None):
    missing = "<" + PLACEHOLDER + ">"
    if site is not None:
        for section, values in site.items():
            if section == "schemaVersion":
                continue
            for field, value in values.items():
                if value == "" and field in OPTIONAL_FIELDS.get(section, ()):
                    continue
                if not value.strip() or PLACEHOLDER in value or TEMPLATE_FIELD.search(value):
                    raise invalid(section + "." + field)
    server = site["server"]["account"] if site else missing
    linux = site["linux"]["account"] if site else missing
    windows_example = dict(account=missing, launcher=missing, config=missing, version=version, commit=commit)
    devices = [("PC1", site["windows"] if site else windows_example)]
    if not site or "windowsPc2" in site:
        devices.append(("PC2", site["windowsPc2"] if site else windows_example))
    windows_commands = []
    if site and any(not all(values.get(key) for key in ("account", "launcher", "config")) for _, values in devices):
        discovery = (REPO / "packaging/company-rollout-windows-discovery.ps1").read_text(encoding="utf-8").rstrip()
        windows_commands.append("### Windows 탐색 함수\n\n계정 또는 등록 경로를 비운 장비는 먼저 이 블록을 붙여넣습니다. "
                                "같은 콘솔에서 해당 PC 블록을 실행하세요. 후보가 하나로 확인되면 판정을 이어가고, "
                                "❌가 나오면 표시된 탐색 로그를 확인합니다.\n\n```powershell\n" + discovery + "\n```")
    for label, values in devices:
        if site and not all(values.get(key) for key in ("account", "launcher", "config")):
            context = "$Uedt" + label
            command = ("{}\nif ({}) {{\n    .\\uedt-update.ps1 -Account {}.Account -Launcher {}.Launcher "
                       "-Config {}.Config -Version '{}' -Commit '{}'\n}}".format(
                           device_resolution(label, values), context, context, context, context, version, commit))
        else:
            arguments = " -Account {account} -Launcher {launcher} -Config {config} -Version {version} -Commit {commit}"
            arguments = arguments.format(**{key: ps(value) if site else "'" + value + "'" for key, value in values.items()})
            command = ".\\uedt-update.ps1" + arguments
        windows_commands.append("### {}\n\n```powershell\n{}\n```".format(label, command))
    device_values = [
        "서버 운영 계정 `{}`과 Linux 계정 `{}`을 확인하세요.".format(server, linux),
        "Windows {} 계정을 확인하세요.".format(", ".join(
            "{} `{}`".format(label, values.get("account") or "현재 등록 계정") for label, values in devices)),
    ]
    if not site:
        device_values.insert(0, "장비별 계정과 절대 경로는 비워 두었습니다. **여기에 입력** 표시를 각 장비 값으로 채우세요.")
    elif "transfer" in site:
        labels = {"serverInbox": "기존 런처 패키지 경로", "windowsPc1Zip": "PC1의 승인 ZIP", "windowsPc2Zip": "PC2의 승인 ZIP"}
        device_values.append("\n".join("- {} · <code>{}</code>".format(label, escape(site["transfer"][key]))
                                       for key, label in labels.items() if key in site["transfer"]))
    substitutions = {
        "TITLE": ("회사 업데이트 가이드 · {} 반영" if site else "UE-DT Launcher {} 반영 가이드").format(version),
        "VERSION": version, "TAG": tag, "COMMIT": commit,
        "ASSETS": "\n".join("| {} | {} | {} |".format(name, size, sha) for name, (size, sha) in records.items()),
        "DEVICE_VALUES": "\n\n".join(device_values),
        "WINDOWS_RECOVERY": render_windows_recovery(version, records, site, devices),
        "SERVER_ACCOUNT": "`" + server + "`", "LINUX_ACCOUNT": "`" + linux + "`",
        "SERVER_LOGIN": "`su - " + shlex.quote(server) + "`",
        "LINUX_LOGIN": "`su - " + shlex.quote(linux) + "`",
        "SERVER_ARCHIVE": shlex.quote(site["server"]["archive"] if site else missing),
        "SERVER_SHA": records[SERVER][1],
        "TOOLS_DIR": '"$HOME/uedt-tools-{}-{}"'.format(version, records[SERVER][1]),
        "SERVER_FILE": '"$HOME/uedt-server-values.json"', "LINUX_FILE": '"$HOME/uedt-linux-values.json"',
        "SERVER_VALUES": ("이 가이드와 함께 생성된 `uedt-server-values.json`을 계정 홈에 놓으세요. "
                          "직전 설정을 비우면 반영 도구가 활성 게시본과 매니페스트가 일치하는 후보 한 개를 찾습니다. "
                          "후보가 없거나 여러 개면 결과 줄에 나온 로그를 확인하세요." if site else
                          "이 장비의 JSON 값 파일을 계정 홈의 `uedt-server-values.json`에 두세요. `schemaVersion`은 1입니다. "
                          "`server`에 `account`, `version`, `sha256`, `archive`, `previousVersion`을 적습니다. "
                          "직전 설정을 지정하려면 `previousConfig`에 절대 경로를 적으세요."),
        "LINUX_VALUES": ("이 가이드와 함께 생성된 `uedt-linux-values.json`을 계정 홈에 놓으세요." if site else
                         "이 장비의 JSON 값 파일을 계정 홈의 `uedt-linux-values.json`에 두세요. `schemaVersion`은 1입니다. "
                         "`linux`에 `account`, `version`, `commit`, `launcher`, `config`를 적습니다. "
                         "절대 경로로 기존 기본 런처와 등록 설정을 지정하세요."),
        "WINDOWS_COMMANDS": "\n\n".join(windows_commands),
    }
    template = (REPO / "packaging/company-rollout.md").read_text(encoding="utf-8")
    guide = TEMPLATE_FIELD.sub(lambda m: substitutions[m[1]], template)
    if site is not None and PLACEHOLDER in guide:
        raise invalid("companyRolloutTemplate")
    check_guide(guide, records)
    return guide


def resolved_private_path(path, field, strict=False):
    if path is None or not path.is_absolute():
        raise invalid(field)
    try:
        return path.resolve(strict=strict)
    except (OSError, RuntimeError, ValueError):
        raise invalid(field) from None


def overlaps(path, boundary):
    return path == boundary or boundary in path.parents or path in boundary.parents


def private_inputs(input_file, output, staging, public, build_roots, generated):
    if input_file is None and output is None and staging is None:
        return None, None
    input_file = resolved_private_path(input_file, "siteValues", strict=True)
    output = resolved_private_path(output, "privateOutputDirectory")
    staging = resolved_private_path(staging, "privateStagingDirectory")
    protected = (REPO.resolve(), public, *build_roots)
    if any(overlaps(input_file, boundary) for boundary in protected):
        raise invalid("siteValues")
    if output.exists() or any(overlaps(output, boundary) for boundary in protected):
        raise invalid("privateOutputDirectory")
    if any(overlaps(staging, boundary) for boundary in (*protected, output)):
        raise invalid("privateStagingDirectory")
    return load_site_values(input_file, ("server", "linux", "windows"), generated), staging


WINDOWS_PRIVATE_ACL = r"""
$ErrorActionPreference = 'Stop'
$path = $env:UEDT_PRIVATE_STAGE
$current = [Security.Principal.WindowsIdentity]::GetCurrent().User
$trusted = @($current.Value, 'S-1-5-18', 'S-1-5-32-544')
function New-PrivateAcl($acl, $inheritance) {
    $acl.SetOwner($current)
    $acl.SetAccessRuleProtection($true, $false)
    foreach ($value in $trusted) {
        $sid = [Security.Principal.SecurityIdentifier]::new($value)
        $rule = [Security.AccessControl.FileSystemAccessRule]::new(
            $sid, 'FullControl', $inheritance, 'None', 'Allow')
        $acl.AddAccessRule($rule)
    }
    $acl
}
"""

WINDOWS_PRIVATE_DIRECTORY = WINDOWS_PRIVATE_ACL + r"""
if (!(Test-Path -LiteralPath $path)) {
    $acl = New-PrivateAcl ([Security.AccessControl.DirectorySecurity]::new()) 'ContainerInherit,ObjectInherit'
    [void][IO.Directory]::CreateDirectory($path, $acl)
}
$item = Get-Item -LiteralPath $path -Force
$acl = Get-Acl -LiteralPath $path
if (!$item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
    !$acl.AreAccessRulesProtected -or $acl.GetOwner([Security.Principal.SecurityIdentifier]).Value -notin $trusted) {
    exit 1
}
$descriptor = [Security.AccessControl.RawSecurityDescriptor]::new($acl.GetSecurityDescriptorBinaryForm(), 0)
if ($null -eq $descriptor.DiscretionaryAcl) { exit 1 }
foreach ($ace in $descriptor.DiscretionaryAcl) {
    if ($ace -isnot [Security.AccessControl.CommonAce] -or $ace.IsCallback -or $ace.IsInherited -or
        $ace.AceQualifier -ne 'AccessAllowed' -or $ace.SecurityIdentifier.Value -notin $trusted) {
        exit 1
    }
}
"""

WINDOWS_PRIVATE_FILE = WINDOWS_PRIVATE_ACL + r"""
$acl = New-PrivateAcl ([Security.AccessControl.FileSecurity]::new()) 'None'
$file = [IO.FileStream]::new($path, 'CreateNew', 'Write', 'None', 4096, 'None', $acl)
try {
    [Console]::OpenStandardInput().CopyTo($file)
} finally {
    $file.Dispose()
}
"""


def run_windows_private(script, path, payload=None):
    shell = Path(os.environ["SystemRoot"]) / "System32/WindowsPowerShell/v1.0/powershell.exe"
    result = subprocess.run([str(shell), "-NoProfile", "-NonInteractive", "-Command", script],
                            env=dict(os.environ, UEDT_PRIVATE_STAGE=str(path)),
                            input=payload, capture_output=True)
    if result.returncode:
        raise invalid("privateStagingDirectory")


def prepare_private_staging(staging):
    field = "privateStagingDirectory"
    if not staging.parent.is_dir():
        raise invalid(field)
    try:
        if os.name == "nt":
            run_windows_private(WINDOWS_PRIVATE_DIRECTORY, staging)
        else:
            staging.mkdir(mode=0o700, exist_ok=True)
            info = staging.lstat()
            if (not stat.S_ISDIR(info.st_mode) or info.st_uid != os.geteuid()
                    or stat.S_IMODE(info.st_mode) != 0o700):
                raise invalid(field)
        if staging.resolve(strict=True) != staging or any(staging.iterdir()):
            raise invalid(field)
    except (OSError, RuntimeError):
        raise invalid(field) from None


def write_new(path, text, private=False):
    if private:
        if os.name == "nt":
            run_windows_private(WINDOWS_PRIVATE_FILE, path, text.encode("utf-8"))
            return
        fd = open_fd(str(path), os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600)
        stream = os.fdopen(fd, "w", encoding="utf-8", newline="\n")
    else:
        stream = path.open("x", encoding="utf-8", newline="\n")
    with stream:
        if private:
            os.fchmod(stream.fileno(), 0o600)
        stream.write(text)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("assets", type=Path)
    parser.add_argument("version")
    parser.add_argument("commit")
    parser.add_argument("--tag", required=True)
    parser.add_argument("--public-output", required=True, type=Path)
    parser.add_argument("--site-values", type=Path)
    parser.add_argument("--private-output", type=Path)
    parser.add_argument("--private-staging", type=Path)
    parser.add_argument("--verify-only", action="store_true")
    parser.add_argument("--require-tag", action="store_true")
    parser.add_argument("--list-release-assets", action="store_true")
    args = parser.parse_args()
    try:
        root = args.assets.resolve(strict=True)
        require(re.fullmatch(r"1\.1\.(0|[1-9][0-9]*)", args.version) and re.fullmatch(r"[a-f0-9]{40}", args.commit),
                "Invalid release version or commit.")
        label = tag_label(args.tag, args.commit, args.require_tag)
        records = inventory(root, args.version, args.commit)
        generated = {
            "server": {"version": args.version, "sha256": records[SERVER][1]},
            "linux": {"version": args.version, "commit": args.commit},
            "windows": {"version": args.version, "commit": args.commit},
            "windowsPc2": {"version": args.version, "commit": args.commit},
        }
        site, staging = private_inputs(args.site_values, args.private_output, args.private_staging,
                                       args.public_output.resolve(),
                                       (args.assets.absolute().parent.resolve(), root.parent), generated)
        public = render(args.version, label, args.commit, records)
        public_name = guide_name(args.version)
        if args.verify_only or args.list_release_assets:
            require(all((root / name).is_file() and (root / name).resolve(strict=True) == root / name
                        for name in (public_name, SUMS)), "Expected regular guide and checksum files.")
            existing = (root / public_name).read_text(encoding="utf-8")
            check_guide(existing, records)
            # A guide generated before its tag existed keeps the truthful 예정 태그 label.
            allowed = (public, render(args.version, "`{}` (예정 태그)".format(args.tag), args.commit, records))
            require(existing in allowed, "Guide content differs from the release inputs.")
            expected_sums = {name: item[1] for name, item in records.items()}
            expected_sums[public_name] = digest(root / public_name)
            require((root / SUMS).read_bytes() == "".join(
                "{}  {}\n".format(sha, name) for name, sha in sorted(expected_sums.items())).encode("ascii"),
                "SHA256SUMS does not match the guide and release files.")
            if args.list_release_assets:
                for name in sorted([*expected_sums, SUMS]):
                    print(name)
            return 0
        if site:
            private = render(args.version, label, args.commit, records, site)
            prepare_private_staging(staging)
            private_name = guide_name(args.version, private=True)
            write_new(staging / private_name, private, private=True)
            check_guide((staging / private_name).read_text(encoding="utf-8"), records)
            for section in ("server", "linux"):
                write_new(staging / ("uedt-" + section + "-values.json"),
                          json.dumps({"schemaVersion": 1, section: site[section]}, ensure_ascii=False, indent=2) + "\n",
                          private=True)
        write_new(root / public_name, public)
        check_guide((root / public_name).read_text(encoding="utf-8"), inventory(root, args.version, args.commit))
    except (ValueError, OSError, KeyError, TypeError, zipfile.BadZipFile, subprocess.CalledProcessError) as error:
        print("Release guide: " + str(error), file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
