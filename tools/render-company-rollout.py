#!/usr/bin/env python3
"""Generate and verify the company release guide in the release staging area."""

import argparse
import base64
import hashlib
from html import escape
from importlib import import_module
import json
import os
from os import open as open_fd
from pathlib import Path, PurePosixPath, PureWindowsPath
import re
import shlex
import stat
import subprocess
import sys
import tarfile
import zipfile

from ci_text import configure_console
from markdown_anchors import anchors
from markdown_shell_blocks import shell_block_errors
from rollout_guide_layout import check_layout, format_guide
import short_rollout_guide

configure_console()
REPO = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(REPO / "scripts"))
from site_values import OPTIONAL_FIELDS, VERSION as NUMERIC_VERSION, invalid, load_site_values, unique_object


checksums = import_module("write-release-checksums")
digest = checksums.digest
blocks = import_module("rollout-guide-blocks")
linux_packaging = import_module("package-company-release")
SUMS = "SHA256SUMS.txt"
SERVER = "ue-dt-server-rhel84.tar.gz"
WINDOWS_PORTABLE = "launcher-win-x64.zip"
ARCHIVES = (SERVER, "launcher-linux-x64.zip", WINDOWS_PORTABLE, "launcher-win-x64-developer.zip")
TABLE = re.compile(r"<!-- assets:begin -->\n(.*?)\n<!-- assets:end -->", re.S)
ROW = re.compile(r"\| ([A-Za-z0-9._-]+) \| ([1-9][0-9]*) \| ([a-f0-9]{64}) \|")
HEADER = ["| 파일 | 바이트 | SHA-256 |", "|---|---:|---|"]
PLACEHOLDER = "여기에 입력"
TEMPLATE_FIELD = re.compile(r"\{\{([A-Z_]+)\}\}")
SERVER_TOOLS = ("operator-error.sh", "operator_error.py", "rollout-guide.py", "rollout-package.py",
                "site_values.py", "update-site.py")
SERVER_UPDATE_TOOL = "tools/uedt-server"
PACKAGE_STAGES = ("values", "intake", "approve", "preview", "promote", "verify", "rollback-preview", "rollback")
PUBLIC_PREVIOUS_SERVER = {"1.2.0": "1.1.7", "1.2.1": "1.2.0"}


def guide_name(version, private=False):
    prefix = "COMPANY-UPDATE" if private else "UPDATE-GUIDE"
    return "{}-{}.md".format(prefix, version)


def require(condition, message):
    if not condition:
        raise ValueError(message)


def read_json(value):
    return json.loads(value, object_pairs_hook=unique_object)


def linux_commands_summary(server, linux):
    manual = (REPO / "packaging/company-rollout-legacy-commands.md").read_text(encoding="utf-8")
    start = "<!-- rollout-linux-commands:start -->\n"
    end = "\n<!-- rollout-linux-commands:end -->"
    require(manual.count(start) == manual.count(end) == 1, "Linux command summary markers are missing or duplicated.")
    summary, separator, _ = manual.partition(start)[2].partition(end)
    require(separator and summary.strip(), "Linux command summary is empty or markers are out of order.")
    roles = {
        "server": ("패키징 서버 · `{}`".format(server), linux_login("", server)),
        "linux": ("Linux PC · `{}`".format(linux), linux_login("", linux)),
        "both": ("패키징 서버 · `{}` / Linux PC · `{}`".format(server, linux),
                 linux_login("패키징 서버", server) + "\n\n" + linux_login("Linux PC", linux)),
    }
    for role, (label, login) in roles.items():
        marker = "<!-- guide-role:{} -->".format(role)
        require(summary.count(marker) == 1, "Linux command summary needs one role marker for " + role + ".")
        summary = summary.replace(marker, "**[{}]**\n\n{}".format(label, login), 1)
    return summary.strip()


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


def general_update_exe_sha256(root, version, records):
    name = "ue-dt-launcher-{}-windows-x64.zip".format(version)
    with (root / name).open("rb") as stream:
        require(checksums.digest_stream(stream) == records[name][1], "승인 Windows 업데이트 ZIP SHA-256이 다릅니다.")
        stream.seek(0)
        with zipfile.ZipFile(stream) as archive:
            members = [member for member in archive.infolist() if member.filename == "UeDtLauncher.exe"]
            require(len(members) == 1 and members[0].file_size > 0 and
                    stat.S_IFMT(members[0].external_attr >> 16) in (0, stat.S_IFREG),
                    "승인 Windows 업데이트 ZIP의 General EXE를 확인하세요.")
            with archive.open(members[0]) as executable:
                return checksums.digest_stream(executable)


def server_tool_hashes(path, short=False, help_details=None):
    prefix = SERVER.removesuffix(".tar.gz") + "/"
    names = (*SERVER_TOOLS, SERVER_UPDATE_TOOL) if short else SERVER_TOOLS
    with tarfile.TarFile.gzopen(str(path), "r") as bundle:
        members = {}
        for member in bundle:
            require(short or member.name != prefix + SERVER_UPDATE_TOOL,
                    "1.2.2 이하 가이드에는 새 uedt-server 도구가 든 재조립 번들을 사용할 수 없습니다.")
            if member.name in {prefix + name for name in (*names, "SHA256SUMS")}:
                require(member.name not in members and member.isfile() and 0 < member.size <= 1024 * 1024,
                        "Invalid server guide tool member: " + member.name)
                members[member.name] = bundle.extractfile(member).read()
        manifest_bytes = members.get(prefix + "SHA256SUMS", b"")
        manifest = manifest_bytes.decode("ascii").splitlines()
        pinned = {"SHA256SUMS": hashlib.sha256(manifest_bytes).hexdigest()}
        for name in names:
            sha = hashlib.sha256(members.get(prefix + name, b"")).hexdigest()
            require(prefix + name in members and manifest.count(sha + "  " + name) == 1,
                    "Missing or mismatched approved server guide tool: " + name)
            pinned[name] = sha
        if short:
            details = short_rollout_guide.check_cli_help("uedt-server", members[prefix + SERVER_UPDATE_TOOL], "print_help")
            if help_details is not None:
                help_details["uedt-server"] = details
    return pinned



def check_guide(guide, records, help_details=None, *, local=False):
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
    if short_rollout_guide.TABLE_START in guide:
        short_rollout_guide.check_short_guide(guide, {sha for _, sha in records.values()}, local=local)
        if help_details is not None:
            short_rollout_guide.verify_detailed_help(guide, help_details)
        require(set(re.findall(r"\]\(#([^\s)]+)\)", guide)) <= anchors(guide),
                "Guide contains an unresolved chapter link.")
        return
    require(not re.search(r"<\s*여기에 입력\s*>", guide), "Guide contains an unresolved operator input.")
    require(re.findall(r"^## (\d+)\.", guide, re.M) == list("123456789"), "Guide chapter order differs.")
    check_layout(guide)
    targets = set(re.findall(r"\]\(#([^\s)]+)\)", guide))
    targets.update(re.findall(r"^\[[^\]\n]+\]:[ \t]+#([^\s]+)", guide, re.M))
    require(targets <= anchors(guide), "Guide contains an unresolved chapter link.")
    issues = list(shell_block_errors(guide))
    require(not issues, "Guide commands are unsafe to paste: " + repr(issues))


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


def windows_account(values):
    account = values.get("account")
    return ps(account) if account else "([Security.Principal.WindowsIdentity]::GetCurrent().Name)"


def linux_update_hashes(root, version):
    assets = {}
    with zipfile.ZipFile(root / ("ue-dt-launcher-{}-linux-x64.zip".format(version))) as archive:
        for name in ("UeDtLauncher", "UeDtLauncher.Developer"):
            digest = hashlib.sha256()
            with archive.open(name) as member:
                for chunk in iter(lambda: member.read(1024 * 1024), b""):
                    digest.update(chunk)
            assets[name] = digest.hexdigest()
    return assets


LINUX_SETUP_WRAPPER = linux_packaging.LINUX_SETUP_WRAPPER
LINUX_SETUP_FILES = (*linux_packaging.LINUX_SETUP_FILES, LINUX_SETUP_WRAPPER)


def linux_setup_inventory(path):
    with zipfile.ZipFile(path) as archive:
        result = {}
        for name in LINUX_SETUP_FILES:
            entries = [entry for entry in archive.infolist() if entry.filename == name]
            require(len(entries) == 1 and 0 < entries[0].file_size <= 1024 * 1024,
                    "Invalid Linux setup tool: " + name)
            result[name] = (entries[0].file_size, hashlib.sha256(archive.read(entries[0])).hexdigest())
        return result


def supported_release_version(value):
    return re.fullmatch(NUMERIC_VERSION, value) is not None and tuple(map(int, value.split("."))) >= (1, 1, 0)


def previous_server_version(value, version, field):
    require(isinstance(value, str) and re.fullmatch(NUMERIC_VERSION, value)
            and tuple(map(int, value.split("."))) < tuple(map(int, version.split("."))),
            "Specify a confirmed server version older than the target using " + field + ".")
    return value


def linux_login(device, account):
    return ("{}`{}` 계정으로 직접 SSH 접속했거나 `id -un`이 이 계정이면 그 세션을 유지하세요. "
            "다른 계정에서 전환할 때는 다음 한 줄만 실행합니다.\n\n"
            "```sh\nsu - {}\n```").format(device + " · " if device else "", account, account)


def rollout_changes(transfer_root, version, previous):
    rows = [
        ("1.1.7부터", "서버 번들과 해시 2개는 홈의 `uedt-upload/`에 올립니다. "
         "런처 업데이트 4개는 <code>{}/&lt;패키지&gt;/</code>에 OS별 2개씩 올립니다. "
         "홈의 런처 사본은 1장 2단계 도구가 만듭니다.".format(transfer_root)),
        (version + " 반영", "회사본 조립에서 확인한 활성 서버 버전과 값 파일을 대조합니다. "
         "서버 업데이트는 현재 활성 서버가 `{}`일 때 진행합니다. "
         "새 서버는 2장의 초기 세팅을 사용합니다.".format(previous)),
    ]
    title = "## 이전 반영과 달라진 점"
    changes = []
    if version == "1.2.2":
        title = f"## 지난 반영 뒤 바뀐 점 ({previous} → {version})"
        changes = [
            "- Windows에서 기본 런처 확인까지 마쳤다면 메인 화면의 **업데이트 확인**으로 처음 설정을 끝낼 수 있습니다.",
            "- 다른 등록의 같은 이름 바로가기가 있으면 기존 링크를 보존하고 폴더 이름을 붙인 새 바로가기를 만듭니다.",
            "- Linux 새 PC는 4장에서 폴더 권한을 점검합니다. 등록을 이어갈 때 저장된 PC 이름을 쓰고, 거절 통보를 받으면 새 이름으로 다시 요청할 수 있습니다.",
            "- 설치된 3D 앱의 위치와 용량을 볼 수 있습니다. Windows는 **설정 → 설치된 3D 앱**, Linux는 `installed-apps`를 사용합니다.",
            "- 휴대용 런처를 한 번에 제거할 수 있습니다. Windows는 **설정 → 런처 제거** 또는 런처 폴더의 `uninstall-launcher.cmd`, Linux는 3장의 제거 블록을 사용합니다. 설치된 3D 앱과 확인·지원 로그는 기본으로 남기며, 서버 등록 정리는 결과에 표시된 PC 이름을 관리자에게 전달합니다.",
        ]
        if previous == "1.2.1":
            return "\n".join([title, "", *changes])
        rows.insert(1, ("1.2.1 반영", "Windows는 6장의 처음 설정에서 위치 확인부터 업데이트 확인까지 진행합니다. "
                       "Linux는 4장에서 설치와 등록을 같은 명령으로 이어갑니다."))
        changes.append("")
    return "\n".join([title, "", *changes, "| 적용 시점 | 달라진 작업 |", "|---|---|",
                      *("| {} | {} |".format(*row) for row in rows)])


def render(version, tag, commit, records, site=None, *, tool_hashes, linux_setup_members, linux_hashes=None,
           previous_version=None, help_details=None, general_exe_sha256=None):
    if uses_short_guide(version):
        require(previous_version is None, "1.2.3 이상은 직전 서버 버전을 입력하지 않습니다.")
        guide = short_rollout_guide.render(REPO, version, tag, commit, records, site, help_details,
                                           general_exe_sha256=general_exe_sha256)
        check_guide(guide, records, help_details)
        return guide
    default_previous = PUBLIC_PREVIOUS_SERVER.get(version, "1.2.0")
    if site is None:
        previous_version = previous_server_version(
            default_previous if previous_version is None else previous_version,
            version, "--previous-server-version")
    else:
        configured_previous = site["server"].get("previousVersion")
        if previous_version is None:
            previous_version = previous_server_version(
                configured_previous or default_previous,
                version, "--company-previous-server-version")
        else:
            previous_version = previous_server_version(
                previous_version, version, "--company-previous-server-version")
            if configured_previous is not None:
                if not re.fullmatch(NUMERIC_VERSION, configured_previous):
                    raise invalid("server.previousVersion")
                require(configured_previous == previous_version,
                        "site-values의 server.previousVersion ({})을 대상 서버에서 확인한 {}와 대조하세요.".format(
                            configured_previous, previous_version))
        for section, values in site.items():
            if section == "schemaVersion":
                continue
            for field, value in values.items():
                if value == "" and field in OPTIONAL_FIELDS.get(section, ()):
                    continue
                if not value.strip() or PLACEHOLDER in value or TEMPLATE_FIELD.search(value):
                    raise invalid(section + "." + field)
    server = site["server"]["account"] if site else "uedt-operator"
    linux = site["linux"]["account"] if site else "uedt-client"
    devices = [("PC1", site["windows"] if site else None)]
    if site and "windowsPc2" in site:
        devices.append(("PC2", site["windowsPc2"]))
    transfer = site.get("transfer", {}) if site else {}
    windows_setup = []
    windows_ftp = []
    for label, values in devices:
        account = windows_account(values or {})
        zip_path = transfer.get("windowsPc{}Zip".format(label[-1]))
        upload = (ps(str(PureWindowsPath(zip_path).parent)) if zip_path else
                  "(Join-Path $env:USERPROFILE 'uedt-upload')")
        install = (ps(str(PureWindowsPath(values["launcher"]).parent)) if values else
                   "(Join-Path $env:LOCALAPPDATA 'UE-DT Launcher\\portable')")
        windows_ftp.append("- {} · `{}`".format(label, escape(zip_path or r"%USERPROFILE%\uedt-upload\launcher-win-x64.zip")))
        setup_block = """```powershell
$UedtPrepare = $UedtInstalled = $null
$UedtSetup = @{{
    Upload = {}
    Install = {}
    Account = {}
}}
```""".format(upload, install, account)
        windows_setup.append("**{} 값 세팅**\n\n{}".format(label, setup_block) if site else setup_block)
    server_sha = records[SERVER][1]
    linux_tools_prefix = ".uedt-linux-setup-{}-{}.".format(version, records["launcher-linux-x64.zip"][1])
    tools_dir = '"$HOME/uedt-tools-{}-{}"'.format(version, server_sha)
    manifest = "".join("{}  {}\n".format(tool_hashes[name], name) for name in SERVER_TOOLS)
    manifest_hash = hashlib.sha256(manifest.encode("ascii")).hexdigest()

    def server_step(operation, args=""):
        return blocks.server_step(operation, args, tools_dir, tool_hashes["rollout-guide.py"],
                                  manifest_hash, version, server_sha)

    def package_step(operation):
        fields = ' '.join('"${{{}:-}}"'.format(key) for key in (
            "package_account", "package_root", "project", "environment",
            "channel", "app_version", "platform", "package_folder", "package_inbox"))
        call = server_step("package-" + operation, '"${answer:-}" "${package_run:-}" "$$" ' + fields)
        if operation in {"intake", "approve", "promote", "rollback"}:
            # Consume the answer in the caller before entering the paste-safe subshell.
            return 'answer=${package_answer:-} package_answer=; ' + call
        return call

    inbox = "$HOME/uedt-upload"
    approved_archive = site["server"]["archive"] if site else inbox + "/" + SERVER
    transfer_inbox = transfer.get("serverInbox", "/dt/store/ftp-inbox/<package>")
    if transfer_inbox.count("<package>") != 1 or not transfer_inbox.endswith("/<package>"):
        raise invalid("transfer.serverInbox")
    transfer_root = transfer_inbox.rsplit("/", 1)[0]
    transfer_display = escape(transfer_root).replace("|", "&#124;")
    update_files = []
    for platform in ("linux", "windows"):
        package = "ue-dt-launcher-{}-{}-x64".format(version, platform)
        for extension in (".zip", ".release.json"):
            name = package + extension
            update_files.append('{}:{}:{}'.format(package, name, records[name][1]))
    streaming_path = transfer.get("linuxStreamingPath", "/srv/uedt-streaming")
    streaming_group = transfer.get("linuxStreamingGroup")
    streaming_owner = ("공유 스트리밍 폴더 `{}`는 `{}`(그룹 `{}`)와 root만 사용합니다. "
                       "상위 폴더의 소유자와 권한은 관리자가 준비합니다.".format(
                           escape(streaming_path), linux, streaming_group) if streaming_group else "")
    windows_devices = " → ".join(label for label, _ in devices)
    linux_values, linux_update, linux_cleanup, linux_installed_apps, linux_uninstall = blocks.linux_guide_steps(
        version, commit, linux_hashes, site["linux"] if site else None)
    windows_accounts = (" / ".join("{} `{}`".format(label, values.get("account") or "등록 사용자")
                                   for label, values in devices) if site else "등록 사용자")
    substitutions = {
        "TITLE": ("회사 업데이트 가이드 · {} 반영" if site else "UE-DT Launcher {} 반영 가이드").format(version),
        "VERSION": version, "TAG": tag, "COMMIT": commit,
        "ROLLOUT_CHANGES": rollout_changes(transfer_display, version, previous_version),
        "LINUX_COMMANDS_SUMMARY": linux_commands_summary(server, linux),
        "ASSETS": "\n".join("| {} | {} | {} |".format(name, size, sha) for name, (size, sha) in records.items()),
        "SERVER_ACCOUNT": server, "LINUX_ACCOUNT": linux, "WINDOWS_ACCOUNTS": windows_accounts,
        "SERVER_LOGIN": linux_login("", server), "LINUX_LOGIN": linux_login("", linux),
        "BOTH_LINUX_LOGINS": linux_login("패키징 서버", server) + "\n\n" + linux_login("Linux PC", linux),
        "EXAMPLE_NOTE": ("등록에 사용한 계정으로 해당 장비의 블록을 실행하세요." if site else
                         "계정·경로는 공개 예시입니다. 값 블록에서 실제 장비의 절대 경로를 지정하세요."),
        "SERVER_INBOX": inbox, "APPROVED_ARCHIVE": escape(approved_archive), "SERVER_SHA": server_sha,
        "SERVER_FTP_HOME": escape("/home/" + server + "/uedt-upload") if site else "~/uedt-upload",
        "TRANSFER_ROOT": transfer_display, "FTP_INBOX_VALUE": shlex.quote(transfer_root),
        "STAGE_LAUNCHERS": server_step("stage-launchers", '"${ftp_inbox:-}" ' + " ".join(update_files)),
        "WINDOWS_FTP": "\n".join(windows_ftp), "STREAMING_OWNER": streaming_owner,
        "STREAMING_DESTINATION": shlex.quote(streaming_path.rstrip("/") + "/app"),
        "WINDOWS_SHA": records[WINDOWS_PORTABLE][1],
        "TOOLS_DIR": tools_dir,
        "ARCHIVE_VALUE": shlex.quote(approved_archive) if site else '"' + approved_archive + '"',
        "PREVIOUS_SERVER_VERSION": previous_version,
        "SERVER_VALUES": server_step("server-values", '"$previous_version" "$account" "$archive" "$previous_config"'),
        "ACCOUNT_VALUE": shlex.quote(server) if site else '"$(id -un)"',
        "PREVIOUS_VALUE": shlex.quote(site["server"].get("previousConfig", "") if site else ""),
        "TOOLS_MEMBERS": " ".join(SERVER_TOOLS), "MANIFEST_HASH": manifest_hash,
        "EXTRACT": server_step("extract", tool_hashes["SHA256SUMS"] + ' "${server_setup_archive:-}"'),
        "SERVER_SETUP": server_step("server-setup", tool_hashes["SHA256SUMS"]),
        "SERVER_VERIFY": server_step("server-verify", tool_hashes["SHA256SUMS"]),
        "ENROLL_CONSOLE": server_step("enroll-console"),
        "LINUX_VALUES": linux_values, "LINUX_UPDATE": linux_update, "LINUX_CLEANUP": linux_cleanup,
        "LINUX_INSTALLED_APPS": linux_installed_apps, "LINUX_UNINSTALL": linux_uninstall,
        "PREFLIGHT": server_step("preflight"), "APPLY": server_step("apply"), "VERIFY": server_step("verify"),
        "ROLLBACK": server_step("rollback"),
        "WINDOWS_DEVICES": windows_devices, "WINDOWS_SETUP_VALUES": "\n\n".join(windows_setup),
        "WINDOWS_PREPARE_SHA": records["prepare-launcher-folder.ps1"][1],
        "WINDOWS_PREPARE_SIZE": str(records["prepare-launcher-folder.ps1"][0]),
        "LINUX_INSTALL_DIR": shlex.quote(str(PurePosixPath(site["linux"]["launcher"]).parent)) if site else '"$HOME/uedt-launcher"',
        "LINUX_NEW_INSTALL_COMMAND": blocks.linux_new_install_step(
            shlex.quote(str(PurePosixPath(site["linux"]["launcher"]).parent.parent)) if site else '"$HOME/uedt-launchers"',
            records["launcher-linux-x64.zip"][1]),
        "LINUX_CONFIG": shlex.quote(site["linux"]["config"]) if site else '"$install_dir/launcher.config.json"',
        "LINUX_LAUNCHER": shlex.quote(site["linux"]["launcher"]) if site else '"$install_dir/UeDtLauncher"',
        "PACKAGE_ACCOUNT": shlex.quote(server) if site else '"$(id -un)"',
    }
    for operation in PACKAGE_STAGES:
        substitutions["PACKAGE_" + operation.upper().replace("-", "_")] = package_step(operation)
    linux_setup = {
        "install": ('python3 -I -B "$scratch/rollout-linux-install.py" "$linux_tools" "${upload:-}" "${install_dir:-}" '
                    '"${config:-}" "${request_dir:-}" "${pc_name:-}"'),
        "resume": ('python3 -I -B "$scratch/rollout-linux-install.py" "$linux_tools" "${upload:-}" "${install_dir:-}" '
                   '"${config:-}" "${request_dir:-}" "${pc_name:-}"'),
        "reject": ('python3 -I -B "$scratch/rollout-linux-install.py" "$linux_tools" "${upload:-}" "${install_dir:-}" '
                   '"${config:-}" "${request_dir:-}" "${pc_name:-}" "${rejection:-}"'),
        "run": '"${launcher:-}" run --config "${config:-}"',
        "adopt-preview": '"${launcher:-}" install-location adopt "${destination:-}" --config "${config:-}" --layout "${layout:-}" --confirm-stopped',
        "adopt-apply": '"${launcher:-}" install-location adopt "${destination:-}" --config "${config:-}" --layout "${layout:-}" --confirm-stopped --apply',
        "adopt-verify": '"${launcher:-}" doctor --verify-install --config "${config:-}"',
    }
    for operation, command in linux_setup.items():
        stage = "linux-setup" if operation in ("install", "resume", "reject") else operation
        values = dict(upload='"$HOME/uedt-upload"', install_dir=substitutions["LINUX_INSTALL_DIR"],
                      config=substitutions["LINUX_CONFIG"])
        if operation == "install":
            values.update(request_dir='"$HOME/uedt-enrollment"', pc_name="demo-linux-pc")
        elif operation == "resume":
            values.update(request_dir='"$HOME/uedt-enrollment"', pc_name="''")
        elif operation == "reject":
            values.update(request_dir='"$HOME/uedt-enrollment"', pc_name="''", rejection="''")
        else:
            values["launcher"] = substitutions["LINUX_LAUNCHER"]
        substitutions["LINUX_" + operation.upper().replace("-", "_")] = blocks.pinned_linux_setup_step(
            stage, command, linux_tools_prefix, LINUX_SETUP_WRAPPER, *linux_setup_members[LINUX_SETUP_WRAPPER],
            records["launcher-linux-x64.zip"][1], values)
    windows_sha = records[WINDOWS_PORTABLE][1]
    guarded_setup = (
        "if (!$UedtPrepare -or !$UedtSetup.Install -or !$UedtSetup.Upload -or !$UedtSetup.Account) "
        "{ throw '2단계 승인 도구를 먼저 확인하세요.' }"
    )
    substitutions["WINDOWS_ADMIN_STEP"] = blocks.windows_setup_step(
        "prepare-folder", "2단계 승인 도구와 공용 폴더 값을 확인하세요.", (
            guarded_setup,
            "& $UedtPrepare -LauncherFolder $UedtSetup.Install -RunAsAccount $UedtSetup.Account",
        ))
    substitutions["WINDOWS_INSTALL_STEP"] = blocks.windows_setup_step(
        "windows-setup", "2단계 승인 도구와 승인 ZIP의 배치 결과를 확인하세요.", (
            "$UedtInstalled = $null",
            guarded_setup,
            ("$UedtInstalled = & $UedtPrepare -LauncherFolder $UedtSetup.Install -RunAsAccount $UedtSetup.Account "
             "-InstallZip (Join-Path $UedtSetup.Upload 'launcher-win-x64.zip') -InstallZipSha256 '{}' -ApprovedBuild '{}+{}' "
             "-EnrollmentProfile (Join-Path $UedtSetup.Upload 'company-enrollment.json') -PassThru").format(windows_sha, version, commit),
        ))
    substitutions["WINDOWS_START_STEP"] = blocks.windows_setup_step(
        "windows-start", "같은 PC의 승인 ZIP 배치 성공과 실행 파일을 확인하세요.", (
            ("if (!$UedtInstalled -or $UedtInstalled.ZipSha256 -ine '{}' -or "
             "[IO.Path]::GetFullPath($UedtSetup.Install) -ine $UedtInstalled.Folder) "
             "{{ throw '이 PC의 승인 ZIP 배치 기록이 없습니다.' }}").format(windows_sha),
            "$exe = Join-Path $UedtInstalled.Folder 'UeDtLauncher.exe'; if ($exe -ine $UedtInstalled.Exe -or "
            "((Get-Item -LiteralPath $exe -Force -ErrorAction Stop).Attributes -band [IO.FileAttributes]::ReparsePoint)) "
            "{ throw '배치된 실행 파일 경로가 다릅니다.' }",
            "$file = [IO.File]::Open($exe, 'Open', 'Read', 'Read'); try { "
            "if ((Get-FileHash -InputStream $file -Algorithm SHA256 -ErrorAction Stop).Hash -ine $UedtInstalled.Sha256) "
            "{ throw '배치된 실행 파일 해시가 다릅니다.' }; Start-Process -FilePath $exe -ErrorAction Stop; "
            "$global:LASTEXITCODE = 0 } finally { $file.Dispose() }",
        ))
    template = (REPO / "packaging/company-rollout-legacy.md").read_text(encoding="utf-8")
    guide = format_guide(TEMPLATE_FIELD.sub(lambda m: substitutions[m[1]], template))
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


def uses_short_guide(version):
    return tuple(map(int, version.split("."))) >= (1, 2, 3)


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
    if uses_short_guide(generated["server"]["version"]):
        return short_rollout_guide.read_saved_values(input_file, unique_object), staging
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
if (!$item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { exit 1 }
$acl = $item.GetAccessControl()
if (!$acl.AreAccessRulesProtected -or $acl.GetOwner([Security.Principal.SecurityIdentifier]).Value -notin $trusted) {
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
    parser.add_argument("--previous-server-version", help="approved upgrade starting version for the public guide")
    parser.add_argument("--company-previous-server-version",
                        help="active server version independently confirmed for the company deployment")
    parser.add_argument("--private-output", type=Path)
    parser.add_argument("--private-staging", type=Path)
    parser.add_argument("--verify-only", action="store_true")
    parser.add_argument("--require-tag", action="store_true")
    parser.add_argument("--list-release-assets", action="store_true")
    args = parser.parse_args()
    try:
        root = args.assets.resolve(strict=True)
        require(supported_release_version(args.version) and re.fullmatch(r"[a-f0-9]{40}", args.commit),
                "Invalid release version or commit.")
        require(args.site_values is not None or args.company_previous_server_version is None,
                "--company-previous-server-version requires --site-values.")
        label = tag_label(args.tag, args.commit, args.require_tag)
        records = inventory(root, args.version, args.commit)
        help_details = {}
        hashes = server_tool_hashes(root / SERVER, short=uses_short_guide(args.version), help_details=help_details)
        if uses_short_guide(args.version):
            help_details["uedt-linux"] = short_rollout_guide.check_cli_help(
                "uedt-linux", (REPO / "scripts/uedt-linux").read_bytes(), "cmd_help")
        linux_setup_members = linux_setup_inventory(root / "launcher-linux-x64.zip")
        linux_hashes = linux_update_hashes(root, args.version) if tuple(map(int, args.version.split("."))) >= (1, 2, 0) else None
        generated = {
            "server": {"version": args.version, "sha256": records[SERVER][1]},
            "linux": {"version": args.version, "commit": args.commit},
            "windows": {"version": args.version, "commit": args.commit},
            "windowsPc2": {"version": args.version, "commit": args.commit},
        }
        site, staging = private_inputs(args.site_values, args.private_output, args.private_staging,
                                       args.public_output.resolve(),
                                       (args.assets.absolute().parent.resolve(), root.parent), generated)
        build_tools = dict(tool_hashes=hashes, linux_hashes=linux_hashes, linux_setup_members=linux_setup_members,
                           help_details=help_details)
        if args.version == "1.2.4":
            build_tools["general_exe_sha256"] = general_update_exe_sha256(root, args.version, records)
        public = render(args.version, label, args.commit, records,
                        previous_version=args.previous_server_version, **build_tools)
        private = render(args.version, label, args.commit, records, site,
                         previous_version=args.company_previous_server_version, **build_tools) if site else None
        public_name = guide_name(args.version)
        private_name = guide_name(args.version, private=True)
        if args.verify_only or args.list_release_assets:
            require(all((root / name).is_file() and (root / name).resolve(strict=True) == root / name
                        for name in (public_name, SUMS)), "Expected regular guide and checksum files.")
            existing = (root / public_name).read_text(encoding="utf-8")
            check_guide(existing, records, help_details)
            # A guide generated before its tag existed keeps the truthful 예정 태그 label.
            allowed = (public, render(args.version, "`{}` (예정 태그)".format(args.tag), args.commit, records,
                                      previous_version=args.previous_server_version, **build_tools))
            require(existing in allowed, "Guide content differs from the release inputs.")
            expected_sums = {name: item[1] for name, item in records.items()}
            expected_sums[public_name] = digest(root / public_name)
            require((root / SUMS).read_bytes() == "".join(
                "{}  {}\n".format(sha, name) for name, sha in sorted(expected_sums.items())).encode("ascii"),
                "SHA256SUMS does not match the guide and release files.")
            if site:
                private_path = staging / private_name
                require(private_path.is_file() and private_path.resolve(strict=True) == private_path and
                        private_path.read_text(encoding="utf-8") == private,
                        "Company guide content differs from the release inputs.")
            if args.list_release_assets:
                for name in sorted([*expected_sums, SUMS]):
                    print(name)
            return 0
        if site:
            prepare_private_staging(staging)
            write_new(staging / private_name, private, private=True)
            check_guide((staging / private_name).read_text(encoding="utf-8"), records)
        write_new(root / public_name, public)
        check_guide((root / public_name).read_text(encoding="utf-8"), inventory(root, args.version, args.commit))
    except (ValueError, OSError, KeyError, TypeError, tarfile.TarError, zipfile.BadZipFile, subprocess.CalledProcessError) as error:
        print("Release guide: " + str(error), file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
