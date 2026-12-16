#!/usr/bin/env python3
"""Unprivileged installer for the port-80 request-signature deployment."""

import base64
import contextlib
import ctypes
import errno
import fcntl
import getpass
import hashlib
import json
import os
from pathlib import Path
import platform
import pwd
import re
import resource
import shlex
import shutil
import signal
import stat
import subprocess
import sys
import tempfile
import time
import uuid
import warnings
from operator_error import ArgumentParser, exception_lines, exit_code, report
from dt_setup_guard import (SetupError, UUID, catalog_schemas, identity, need, process_stamp,
                            read_control, recognized_store, version_path)

BASE = Path("/dt")
DEFAULT_OPERATOR = "uedt-distribution"
try:
    OPERATOR = pwd.getpwuid(os.getuid())
except KeyError as error:
    sys.exit(report("account", 1, reason="등록된 비root 운영 계정으로 로그인하세요.", error=error))
CONTROL = BASE / ".dt-setup"
STATE = CONTROL / "state.json"
PENDING = CONTROL / "pending.json"
CURRENT = BASE / "publish/dt-current"
VERSIONS = BASE / "publish/dt-versions"
LEGACY = BASE / ".dt-legacy"
UNIT_NAME = "ue-dt-distribution.service"
USER_CONFIG = Path(OPERATOR.pw_dir) / ".config"
UNIT = USER_CONFIG / "systemd/user" / UNIT_NAME
USER_UNIT_DIRECTORIES = (USER_CONFIG, UNIT.parent.parent, UNIT.parent)
UNIT_WANTS = UNIT.parent / "default.target.wants"
UNIT_ENABLEMENT = UNIT_WANTS / UNIT_NAME
RUNNER = BASE / "tools/dt-setup-cron.py"
GUARD = BASE / "tools/dt_setup_guard.py"
FTP_HELPER = BASE / "tools/uedt-intake.sh"
FTP_INBOX = BASE / "store/ftp-inbox"
FTP_BUNDLE_HELPER = "tools/uedt-intake.sh"
# Approved helper bytes from the published 1.1.6 company-pilot server bundle.
FTP_PREVIOUS_HELPERS = {"3537efe513ba37d0147909a01422267500f8e2bdb8dea471320e64060f6d5b32"}
CRON_JOB = "@reboot /usr/bin/python3 -B " + str(RUNNER) + " boot # uedt-dt-setup"
SERVER = "server-linux-x64/UeDtLauncher.DistributionServer"
LAUNCHER = "linux-x64/UeDtLauncher"
CATALOG = "/api/v1/catalog"
LOOPBACK = "http://127.0.0.1:18500"
BUNDLE = Path(__file__).resolve().parent


def command(*args, **kwargs):
    return subprocess.run([str(arg) for arg in args], check=True, **kwargs)


def output(*args):
    return command(*args, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                   encoding="utf-8").stdout.strip()


def succeeds(*args):
    return subprocess.run(args, stdout=subprocess.DEVNULL,
                          stderr=subprocess.DEVNULL).returncode == 0


def exists(path):
    return os.path.lexists(str(path))


def sync_dir(path):
    fd = os.open(str(path), os.O_RDONLY | os.O_DIRECTORY)
    try:
        os.fsync(fd)
    finally:
        os.close(fd)


def atomic_write(path, contents):
    fd, name = tempfile.mkstemp(prefix=".dt-setup-", dir=str(path.parent))
    try:
        with os.fdopen(fd, "w", encoding="utf-8") as stream:
            stream.write(contents)
            stream.flush()
            os.fsync(stream.fileno())
        os.replace(name, str(path))
        sync_dir(path.parent)
    finally:
        if os.path.exists(name):
            os.unlink(name)


def write_json(path, value):
    atomic_write(path, json.dumps(value, indent=2) + "\n")


def read_json(path, default=None):
    if not exists(path):
        return default
    need(path.is_file() and not path.is_symlink(), "Expected a regular file at {}".format(path))
    return json.loads(path.read_text(encoding="utf-8"))


def config_for(path):
    # Parse JSON data. A comment may appear on its own line in the example.
    raw = "\n".join(line for line in path.read_text(encoding="utf-8").splitlines()
                    if not line.lstrip().startswith("#"))
    config = json.loads(raw)
    required = {"publicUrl", "signingKeyId", "nginxMode", "legacyProbe"}
    need(isinstance(config, dict) and required <= set(config) <= required | {"operatorUser"},
         "Review the fields in dt-setup.conf.example.")
    config.setdefault("operatorUser", DEFAULT_OPERATOR)
    for key, value in config.items():
        need(isinstance(value, str), "{} must be text.".format(key))
    need(re.fullmatch(r"[a-z_][a-z0-9_.-]{0,31}", config["operatorUser"]),
         "Invalid operatorUser.")
    need(re.fullmatch(r"http://[a-zA-Z0-9][a-zA-Z0-9.-]*(?::80)?", config["publicUrl"]),
         "Set publicUrl to the approved HTTP origin on port 80.")
    config["publicUrl"] = re.sub(r":80$", "", config["publicUrl"])
    host = config["publicUrl"][7:].lower().rstrip(".")
    need(host != "localhost" and not host.startswith("127.") and host != "0.0.0.0",
         "Use the approved public host name or address.")
    need(re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_.-]{0,63}", config["signingKeyId"]),
         "Invalid signingKeyId.")
    need(config["nginxMode"] in ("coexist", "cutover"), "Use coexist or cutover.")
    need(re.fullmatch(r"/[A-Za-z0-9_./-]+", config["legacyProbe"]) and
         all(part not in ("", ".", "..") for part in config["legacyProbe"][1:].split("/")),
         "legacyProbe must be a public legacy file path.")
    return config


def server_config(config):
    return {
        "root": str(BASE / "store"), "publicUrl": config["publicUrl"], "listenUrl": LOOPBACK,
        "authenticationMode": "request-signature-v1",
        "signingKeyPath": str(BASE / "keys/signing.pem"), "signingKeyId": config["signingKeyId"],
        "policyPath": str(BASE / "config/access-policy.json"),
        "limits": {"maxZipBytes": 21474836480, "maxExpandedBytes": 22548578304, "maxFiles": 250000},
    }


def validate_installed_server_config(config):
    installed = read_json(BASE / "config/server.json")
    need(isinstance(installed, dict), "Invalid installed server settings.")
    installed.pop("diskWarning", None)  # Operator-owned reporting policy, preserved across setup operations.
    retention = installed.pop("releaseRetention", {})
    maximums = {"maxReleasesPerTrack": 2**31 - 1, "archiveDays": 365000}
    need(isinstance(retention, dict), "Invalid releaseRetention in /dt/config/server.json.")
    fields = {key.lower(): value for key, value in retention.items()}
    need(len(fields) == len(retention), "Duplicate releaseRetention field in /dt/config/server.json.")
    projects = fields.pop("projects", {})
    maximums = {key.lower(): value for key, value in maximums.items()}

    def valid_limits(values):
        return isinstance(values, dict) and len({key.lower() for key in values}) == len(values) and all(
            key.lower() in maximums and type(value) is int and 0 <= value <= maximums[key.lower()]
            for key, value in values.items())

    need(valid_limits(fields) and isinstance(projects, dict) and
         all(re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9._-]{0,127}", project) and valid_limits(values)
             for project, values in projects.items()), "Invalid releaseRetention in /dt/config/server.json.")
    uploads = installed.pop("httpUploads", {})
    upload_bounds = {"maxSessionBytes": 131072 * 768 * 1024, "maxActivePerKey": 128,
                     "maxActiveSessions": 128, "idleHours": 720}
    need(isinstance(uploads, dict) and all(
        type(value) is bool if key == "enabled" else
        key in upload_bounds and type(value) is int and 1 <= value <= upload_bounds[key]
        for key, value in uploads.items()) and
        uploads.get("maxActivePerKey", 2) <= uploads.get("maxActiveSessions", 16),
        "Invalid httpUploads in /dt/config/server.json.")
    need(installed == server_config(config), "The installed origin, signing identity or server settings differ.")


def digest(path):
    sha = hashlib.sha256()
    with path.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            sha.update(chunk)
    return sha.hexdigest()


def payload_files(directory, allow_legacy_crash_logs=False):
    need(directory.is_dir() and not directory.is_symlink(), "Missing publish directory: {}".format(directory))
    for parent, directories, files in os.walk(str(directory), followlinks=False):
        for name in directories + files:
            entry = Path(parent) / name
            mode = entry.lstat().st_mode
            need(not entry.is_symlink() and (stat.S_ISDIR(mode) or stat.S_ISREG(mode)),
                 "Unexpected publish entry: {}".format(entry))
            if (allow_legacy_crash_logs and stat.S_ISDIR(mode) and
                    entry == directory / "server-linux-x64/logs"):
                # Older server CLIs wrote crash reports beside the executable.
                # Inspect this exact directory without treating its reports as payload.
                owned_directory(entry)
                for log in entry.iterdir():
                    info = log.lstat()
                    need(re.fullmatch(r"crash-[0-9]{8}-[0-9]{6}-[0-9]+\.json", log.name) and
                         stat.S_ISREG(info.st_mode) and info.st_uid == os.getuid() and
                         info.st_nlink == 1 and not info.st_mode & 0o022,
                         "Unexpected legacy crash log entry: {}".format(log))
                directories.remove(name)
                continue
            if stat.S_ISREG(mode):
                yield entry


def bundle_info():
    manifest = BUNDLE / "SHA256SUMS"
    entries = {}
    for line in manifest.read_text(encoding="ascii").splitlines():
        match = re.fullmatch(r"([0-9a-f]{64})  ([A-Za-z0-9_.+/-]+)", line)
        need(match, "Malformed SHA256SUMS.")
        sha, relative = match.groups()
        need(all(part not in ("", ".", "..") for part in relative.split("/")) and
             relative not in entries, "Unsafe or duplicate SHA256SUMS path.")
        file = BUNDLE / relative
        need(file.is_file() and file.resolve() == file and digest(file) == sha,
             "Bundle hash mismatch: {}".format(relative))
        entries[relative] = sha
    required = {"dt-setup.sh", "dt-setup.py", "dt-setup-cron.py", "dt_setup_guard.py", "dt-setup.conf.example",
                "prepare-server-store.sh", "server-disk-usage.sh", UNIT_NAME, "ABI.txt", SERVER, LAUNCHER,
                "nginx/uedt-signed-proxy.inc", "nginx/coexist/ue-dt-updates.conf",
                "nginx/cutover/ue-dt-updates.conf"}
    for relative in ("server-linux-x64", "linux-x64"):
        required.update(str(path.relative_to(BUNDLE)) for path in payload_files(BUNDLE / relative))
    need(required <= entries.keys(), "Bundle manifest is missing required entries.")
    need(os.access(str(BUNDLE / SERVER), os.X_OK) and os.access(str(BUNDLE / LAUNCHER), os.X_OK),
         "Bundle executable permissions are missing.")
    abi = (BUNDLE / "ABI.txt").read_text(encoding="ascii")
    need(re.fullmatch(r"linux-x64 ELF=[1-9][0-9]* maxGLIBC=2\.([0-9]+)\n", abi) and
         int(abi.rstrip().rsplit(".", 1)[1]) <= 28, "Bundle has no compatible ABI record.")
    return digest(manifest), entries


def listener(port):
    return output("ss", "-H", "-ltn", "sport = :{}".format(port))


def curl_code(url):
    return output("curl", "--noproxy", "*", "-sS", "--max-time", "4", "-o", "/dev/null",
                  "-w", "%{http_code}", url)


def signed_challenge(endpoint, origin):
    probe = "dt-setup-probe"
    body = output("curl", "--noproxy", "*", "-fsS", "--max-time", "4", "--max-filesize", "4096",
                  endpoint + "/api/v1/auth/challenge?keyId=" + probe)
    document = json.loads(body)
    need(isinstance(document, dict) and set(document) == {"challenge", "expiresInSeconds"} and
         type(document["expiresInSeconds"]) is int and document["expiresInSeconds"] == 60 and
         isinstance(document["challenge"], str) and len(document["challenge"]) <= 2048,
         "Unexpected signed challenge document at {}.".format(endpoint))
    match = re.fullmatch(r"([A-Za-z0-9_-]+)\.([A-Za-z0-9_-]{43})", document["challenge"])
    need(match, "Unexpected signed challenge format at {}.".format(endpoint))
    def decode(token):
        return base64.urlsafe_b64decode(token + "=" * (-len(token) % 4))
    payload = json.loads(decode(match[1]))
    need(isinstance(payload, dict) and set(payload) == {"Origin", "KeyId", "Deadline"} and
         payload["Origin"] == origin.lower() and payload["KeyId"] == probe and
         type(payload["Deadline"]) is int and payload["Deadline"] > 0 and len(decode(match[2])) == 32,
         "Signed challenge is not bound to the expected origin and probe key.")


def nginx80():
    master = Path("/run/nginx.pid")
    need(master.is_file() and master.stat().st_uid == 0, "Missing the system nginx PID file.")
    pid = master.read_text().strip()
    need(pid.isdecimal() and Path("/proc", pid, "comm").read_text().strip() == "nginx",
         "Expected the system nginx master.")
    sockets = output("ss", "-H", "-ltnpe", "sport = :80").splitlines()
    # Unprivileged ss may hide the PID. Use the root-owned master and socket UID
    # available to the operator; public HTTP is checked separately by verify.
    need(sockets and all(not re.search(r"\buid:[1-9][0-9]*\b", row) and
                         ("users:" not in row or '"nginx"' in row) for row in sockets),
         "Expected a system nginx listener on port 80.")


def disk(required=0):
    used, free, percent, warning, stop = map(
        int, output("bash", BUNDLE / "server-disk-usage.sh", BASE).split())
    needed_kib = (required + 1023) // 1024
    need(percent < stop and free >= needed_kib and
         (used + needed_kib) * 100 < (used + free) * stop,
         "Insufficient free space or projected usage at or above {}%.".format(stop))
    return "{}% used{}".format(percent, " (warning)" if percent >= warning else "")


def owned_directory(path, private=False):
    if not exists(path):
        return
    need(path.is_dir() and path.resolve() == path, "Unsafe directory: {}".format(path))
    info = path.stat()
    need(info.st_uid == os.getuid() and os.access(str(path), os.W_OK | os.X_OK) and
         not (info.st_mode & (0o077 if private else 0o022)),
         "Directory ownership or permissions conflict: {}".format(path))


def inode(path):
    info = path.lstat()
    return [info.st_dev, info.st_ino]


def read_state():
    owned_directory(CONTROL, private=True)
    return read_control(STATE) if exists(STATE) else None


def previous_value(path):
    return os.readlink(str(path)) if path.is_symlink() else None


def managed_service_paths(state):
    need(RUNNER.is_file() and not RUNNER.is_symlink() and digest(RUNNER) == state["runner"],
         "Cron supervisor differs from the installed file.")
    need(GUARD.is_file() and not GUARD.is_symlink() and digest(GUARD) == state["guard"],
         "Startup guard differs from the installed file.")
    if state["active"] and state["boot"] == "systemd":
        need(UNIT.is_file() and not UNIT.is_symlink() and digest(UNIT) == state["unit"],
             "User unit differs from the installed file.")


def managed_paths(config, state, bundle=None):
    for path in (BASE / "config", BASE / "keys", BASE / "store", CONTROL):
        owned_directory(path, private=True)
    for path in (BASE / "publish", VERSIONS, LEGACY):
        owned_directory(path)
    tools = FTP_HELPER.parent
    if state and state["active"] and exists(tools) and not os.access(str(tools), os.W_OK):
        info = tools.lstat()
        need(stat.S_ISDIR(info.st_mode) and tools.resolve() == tools and
             info.st_uid in (0, os.getuid()) and not info.st_mode & 0o022 and
             os.access(str(tools), os.X_OK), "Unsafe read-only tools directory: {}".format(tools))
        expected = (bundle or bundle_info())[1].get(FTP_BUNDLE_HELPER)
        need(expected and exists(FTP_HELPER), "Restore an approved FTP helper before updating.")
        installed_ftp_helper(expected)
        for path in (RUNNER, GUARD):
            info = path.lstat()
            need(stat.S_ISREG(info.st_mode) and info.st_uid in (0, os.getuid()) and not info.st_mode & 0o022,
                 "Unsafe installed startup file: {}".format(path))
    else:
        owned_directory(tools)
    need((not exists(CURRENT) and not (state and state["active"])) or
         (state and state["active"] and previous_value(CURRENT) == state["active"]),
         "Unmanaged active publish link.")
    if state:
        need(state.get("store_id") is not None, "Installed authority identity is missing. Review the existing authority.")
        recognized_store(state["store_id"])
        validate_installed_server_config(config)
        for name, mode in (("signing.pem", 0o400), ("release-public.pem", 0o644)):
            path = BASE / "keys" / name
            need(path.is_file() and not path.is_symlink() and path.stat().st_uid == os.getuid() and
                 stat.S_IMODE(path.stat().st_mode) == mode, "Signing key access conflict: {}".format(name))
        need(digest(BASE / "keys/release-public.pem") == state["public_key"],
             "Signing public key differs from the installed identity.")
        generated_public = command("openssl", "pkey", "-in", BASE / "keys/signing.pem", "-passin", "pass:",
                                   "-pubout", "-outform", "DER", stdout=subprocess.PIPE)
        recorded_public = command("openssl", "pkey", "-pubin", "-in", BASE / "keys/release-public.pem",
                                  "-outform", "DER", stdout=subprocess.PIPE)
        need(generated_public.stdout == recorded_public.stdout, "The installed signing key pair no longer matches.")
        managed_service_paths(state)
    else:
        for relative in ("config/server.json", "config/access-policy.json", "keys/signing.pem",
                         "keys/release-public.pem", "tools/dt-setup-cron.py", "tools/dt_setup_guard.py"):
            need(not exists(BASE / relative), "Unmanaged destination: /dt/{}".format(relative))
        store = BASE / "store"
        need(not exists(store) or not any(store.iterdir()), "An existing authority needs separate review.")
    for name in ("ue-dt-updates", "incoming"):
        original, backup = BASE / name, LEGACY / name
        expected = state and state.get("legacy", {}).get(name)
        if expected and state["active"]:
            need(exists(backup) and not backup.is_symlink() and inode(backup) == expected and
                 (previous_value(original) == str(backup) if name == "ue-dt-updates" else not exists(original)),
                 "Legacy backup or original changed: {}".format(name))
        elif expected:
            need(original.is_dir() and not original.is_symlink() and inode(original) == expected and not exists(backup),
                 "Restored legacy path changed: {}".format(name))
        else:
            need(not exists(backup) and (not exists(original) or
                 (original.is_dir() and not original.is_symlink() and original.stat().st_dev == BASE.stat().st_dev)),
                 "Unsafe legacy path or backup collision: {}".format(name))
    if config["nginxMode"] == "coexist":
        need((BASE / "ue-dt-updates").is_dir(), "Coexist requires the original legacy document root.")


def user_unit(*args):
    return command("systemctl", "--user", *args)


def cron_lines():
    result = subprocess.run(["crontab", "-l"], stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                            universal_newlines=True)
    if result.returncode == 0:
        return result.stdout
    need(result.returncode == 1 and result.stderr.strip() == "no crontab for " + OPERATOR.pw_name,
         "Cannot read the operator's crontab.")
    return None


def cron_write(contents):
    if contents is None:
        if cron_lines() is not None:
            command("crontab", "-r")
    else:
        command("crontab", "-", input=contents, universal_newlines=True)


def boot_options():
    linger = succeeds("loginctl", "show-user", OPERATOR.pw_name, "-p", "Linger", "--value") and \
        output("loginctl", "show-user", OPERATOR.pw_name, "-p", "Linger", "--value") == "yes"
    user_bus = succeeds("systemctl", "--user", "show-environment")
    cron = bool(shutil.which("crontab")) and succeeds("pgrep", "-x", "crond")
    return linger, user_bus, cron


def check(config, state, bundle, recovery=False):
    failures = []

    def row(label, operation):
        try:
            result = operation()
            print("PASS {:<16} {}".format(label, result or ""))
        except (SetupError, OSError, ValueError, subprocess.SubprocessError) as error:
            reason = next(exception_lines(error))
            if isinstance(error, SetupError):
                reason = str(error)
            failures.append("{} · {}".format(label, reason))

    def os_check():
        release = dict(line.split("=", 1) for line in Path("/etc/os-release").read_text().splitlines()
                       if "=" in line)
        name, version = (release.get(key, "").strip('"') for key in ("ID", "VERSION_ID"))
        need(name in ("rhel", "rocky") and version == "8.4" and platform.machine() == "x86_64",
             "Expected RHEL/Rocky 8.4 x86_64.")
        return "{} {}".format(name, version)

    def filesystem():
        need(BASE.resolve() == BASE and BASE.is_dir(), "Expected canonical /dt.")
        fs, source, options = output("findmnt", "-nro", "FSTYPE,SOURCE,OPTIONS", "-M", "/dt").split()
        need(fs == "xfs" and source.startswith("/dev/") and
             not {"noexec", "ro"}.intersection(options.split(",")), "Expected writable executable local /dt XFS.")
        mountpoints = output("findmnt", "-nro", "TARGET", "-R", "-M", "/dt").splitlines()
        managed = ("store", "config", "keys", "publish", "tools", "incoming", "ue-dt-updates",
                   ".dt-legacy", ".dt-setup")
        for relative in managed:
            path = "/dt/" + relative
            need(not any(mount == path or mount.startswith(path + "/") for mount in mountpoints),
                 "Nested mount in an installation path: " + path)
        return "{} {}".format(fs, source)

    def tools():
        required = "awk bash curl df findmnt getconf install loginctl openssl pgrep realpath ss systemctl".split()
        missing = [name for name in required if not shutil.which(name)]
        need(not missing, "Missing {}".format(", ".join(missing)))

    def write_access():
        need(os.access(str(BASE), os.W_OK | os.X_OK), "The operator needs write/search access on /dt.")
        if not recovery:
            managed_paths(config, state, bundle)

    def backend():
        if recovery:
            return "pending transaction, rechecked after recovery"
        listeners = listener(18500)
        if state and state["active"]:
            need(all(row.split()[3] == "127.0.0.1:18500" for row in listeners.splitlines()),
                 "Unexpected port-18500 binding.")
            if listeners:
                need(service_active(state["boot"]),
                     "Port 18500 is occupied by an unverified service.")
        else:
            need(not listeners, "Port 18500 is occupied.")

    def boot():
        linger, user_bus, cron = boot_options()
        mode = (state or {}).get("boot") if state and state["active"] else None
        if mode == "systemd" or (mode is None and linger and user_bus):
            need(linger and user_bus, "The installed user service needs linger and a working user bus.")
            return "linger=yes, user bus=ready, crond={}".format(cron)
        need(cron, "Enable linger and the user bus or provide an active crond.")
        cron_lines()
        return "linger={}, user bus={}, crond=ready (@reboot)".format(linger, user_bus)

    row("Tools", tools)
    row("OS", os_check)
    row("glibc", lambda: need(output("getconf", "GNU_LIBC_VERSION") == "glibc 2.28", "Expected glibc 2.28."))
    row("Filesystem", filesystem)
    if recovery:
        row("Disk", lambda: "new publish capacity checked after recovery")
    else:
        saved = VERSIONS / ("release-" + bundle[0])
        needed = 0 if exists(saved) else sum((BUNDLE / name).stat().st_size for name in bundle[1]
                                            if name.startswith(("linux-x64/", "server-linux-x64/")))
        row("Disk", lambda: disk(needed))
    row("/dt access", write_access)
    row("nginx :80", nginx80)
    row("Backend :18500", backend)
    row("Boot", boot)
    row("Bundle", lambda: bundle[0])
    if failures:
        raise SetupError("\n".join(failures))
    return True


def service_active(mode):
    if mode == "systemd":
        return succeeds("systemctl", "--user", "is-active", "--quiet", UNIT_NAME)
    return succeeds(sys.executable, "-B", str(RUNNER), "status")


def start(mode):
    if mode == "systemd":
        user_unit("start", UNIT_NAME)
    else:
        command(sys.executable, "-B", RUNNER, "start")
    deadline = time.monotonic() + 30
    while time.monotonic() < deadline:
        if service_active(mode):
            try:
                if curl_code(LOOPBACK + CATALOG) == "401":
                    return
            except subprocess.CalledProcessError:
                pass
        time.sleep(0.25)
    raise SetupError("Service startup requires an owned listener and loopback Catalog HTTP 401.")


def stop(mode):
    if mode == "systemd":
        user_unit("stop", UNIT_NAME)
    else:
        command(sys.executable, "-B", RUNNER, "stop")
    need(not listener(18500), "Port 18500 did not become free after stopping the service.")


def reload_unit():
    user_unit("daemon-reload")


def configure_boot(tx, mode, enable):
    if mode == "systemd":
        if enable:
            before = control_identity(UNIT_WANTS, stat.S_ISDIR)
            need(not exists(UNIT_ENABLEMENT), "Existing default-target enablement conflicts with the install.")
            action = tx.record("systemd", enable=False, wants_before=before, wants_after=None,
                               link_after=None)
            tx.directory(UNIT.parent)
            tx.file(UNIT, (BUNDLE / UNIT_NAME).read_text(encoding="utf-8"))
            reload_unit()
            user_unit("enable", UNIT_NAME)
            action["wants_after"] = identity(UNIT_WANTS, stat.S_ISDIR)
            action["link_after"] = identity(UNIT_ENABLEMENT, stat.S_ISLNK)
            sync_dir(UNIT_WANTS)
            sync_dir(UNIT_WANTS.parent)
            tx.save()
        else:
            tx.record("systemd", enable=True)
            user_unit("disable", UNIT_NAME)
            tx.file(UNIT, None)
            reload_unit()
    else:
        old = cron_lines()
        lines = (old or "").splitlines(keepends=True)
        need(sum(line.rstrip("\n") == CRON_JOB for line in lines) == int(not enable),
             "Managed cron entry changed.")
        new = ((old or "") + CRON_JOB + "\n" if enable else
               "".join(line for line in lines if line.rstrip("\n") != CRON_JOB))
        tx.record("cron", old=old, new=new or None)
        cron_write(new or None)


def file_content(path):
    if not exists(path):
        return None
    need(path.is_file() and not path.is_symlink(), "Expected a regular control file: {}".format(path))
    return path.read_text(encoding="utf-8")


def set_file(path, contents):
    if contents is None:
        if path.exists():
            path.unlink()
            sync_dir(path.parent)
    else:
        atomic_write(path, contents)


def set_link(path, target, temporary):
    if exists(temporary):
        need(temporary.is_symlink() and previous_value(temporary) == target,
             "Temporary link changed: {}".format(temporary))
    if target is None:
        if path.is_symlink():
            path.unlink()
    else:
        if not exists(temporary):
            temporary.symlink_to(target)
        os.replace(str(temporary), str(path))
    sync_dir(path.parent)


def rename(source, dest):
    need(not exists(dest), "Destination already exists: {}".format(dest))
    os.rename(str(source), str(dest))
    sync_dir(source.parent)
    if source.parent != dest.parent:
        sync_dir(dest.parent)


def exchange_ftp_helper(staged):
    # Linux renameat2(RENAME_EXCHANGE) preserves both inodes and keeps the live name present.
    libc = ctypes.CDLL(None, use_errno=True)
    if libc.renameat2(-100, os.fsencode(str(staged)), -100, os.fsencode(str(FTP_HELPER)), 2):
        code = ctypes.get_errno()
        raise OSError(code, os.strerror(code), str(FTP_HELPER))
    sync_dir(staged.parent)
    sync_dir(FTP_HELPER.parent)


def ftp_backup(transaction_id):
    return FTP_HELPER.with_name(FTP_HELPER.name + ".previous-" + transaction_id)


def ftp_exchange_state(staged, action):
    current = (control_identity(FTP_HELPER, stat.S_ISREG), control_identity(staged, stat.S_ISREG))
    previous, candidate = action["previous"], action["candidate"]
    need(current in ((previous, candidate), (candidate, previous)),
         "FTP helper identity changed during update; preserve the transaction for review.")
    return current[0] == candidate


class Transaction:
    def __init__(self, operation, created, site_selection=None):
        self.data = {"id": uuid.uuid4().hex, "operation": operation, "undo": [],
                     "mode": None, "restart": False, "created_control": created}
        if site_selection is not None:
            self.data["site_selection"] = site_selection
        self.stage = CONTROL / self.data["id"]
        self.stage.mkdir(mode=0o700)
        self.data["stage_id"] = identity(self.stage, stat.S_ISDIR)
        write_json(self.stage / ".owner.json", {"transaction": self.data["id"], "stage": self.data["stage_id"]})
        self.save()

    def save(self):
        write_json(PENDING, self.data)

    def record(self, kind, **action):
        action["kind"] = kind
        self.data["undo"].append(action)
        self.save()
        return action

    def directory(self, path, mode=0o700):
        if not exists(path):
            self.directory(path.parent)
            action = self.record("directory", path=str(path), after=None)
            path.mkdir(mode=mode)
            # umask 077 would prevent nginx from traversing the legacy backup.
            path.chmod(mode)
            action["after"] = identity(path, stat.S_ISDIR)
            sync_dir(path.parent)
            self.save()

    def move(self, source, dest):
        self.record("rename", src=str(source), dest=str(dest), inode=inode(source),
                    uid=source.lstat().st_uid)
        rename(source, dest)

    def file(self, path, contents):
        action = self.record("file", path=str(path), old=file_content(path), new=contents,
                             before=control_identity(path, stat.S_ISREG), after=None)
        set_file(path, contents)
        action["after"] = control_identity(path, stat.S_ISREG)
        self.save()

    def link(self, path, target):
        need(not exists(path) or path.is_symlink(), "Link target is occupied: {}".format(path))
        temporary = path.parent / (".dt-setup-link-" + self.data["id"])
        need(not exists(temporary), "Unexpected temporary link: {}".format(temporary))
        action = self.record("link", path=str(path), old=previous_value(path), new=target,
                             before=control_identity(path, stat.S_ISLNK), after=None)
        set_link(path, target, temporary)
        action["after"] = control_identity(path, stat.S_ISLNK)
        self.save()

    def service(self, mode, restart):
        self.data["mode"] = mode
        self.data["restart"] = restart
        self.save()

    def commit(self, state):
        need(all(action["after"] is not None for action in self.data["undo"]
                 if action["kind"] == "directory"),
             "Cannot commit an unconfirmed directory creation.")
        validate_journal(self.data)
        state["last_tx"] = self.data["id"]
        write_json(STATE, state)
        finish_transaction(self.data)

    def start_service(self, mode, target, store_id):
        start_pending(self.data, mode, target, store_id)


def control_identity(path, kind):
    return identity(path, kind) if exists(path) else None


def inode_record(value):
    return isinstance(value, list) and len(value) == 2 and all(type(n) is int and n >= 0 for n in value)


def validate_journal(data):
    need(isinstance(data, dict) and isinstance(data.get("id"), str) and UUID.fullmatch(data["id"]) and
         inode_record(data.get("stage_id")) and isinstance(data.get("undo"), list) and
         data.get("operation") in ("install", "update", "rollback") and
         data.get("mode") in (None, "cron", "systemd") and type(data.get("restart")) is bool and
         type(data.get("created_control")) is bool,
         "Invalid transaction journal; preserve it for review.")
    operation = data["operation"]
    need(not data["created_control"] or operation == "install", "Invalid journal control creation.")
    stage = CONTROL / data["id"]
    if exists(stage):
        need(stage.resolve() == stage and identity(stage, stat.S_ISDIR) == data["stage_id"],
             "Transaction staging directory identity changed.")
        need(read_control(stage / ".owner.json") ==
             {"transaction": data["id"], "stage": data["stage_id"]},
             "Transaction staging marker changed.")
    else:
        need(data.get("cleaning") is True, "Transaction staging directory is missing.")

    legacy_pairs = {(str(BASE / name), str(LEGACY / name)) for name in ("incoming", "ue-dt-updates")}
    install_pairs = {(str(stage / "store"), str(BASE / "store")),
                     (str(BASE / "store"), str(stage / "empty-store"))} | legacy_pairs
    for folder, names in (("config", ("server.json", "access-policy.json")),
                          ("keys", ("signing.pem", "release-public.pem"))):
        install_pairs.update((str(stage / name), str(BASE / folder / name)) for name in names)
    rollback_pairs = {(dest, src) for src, dest in legacy_pairs}
    update_guard_pairs = {(str(GUARD), str(stage / "previous-guard.py")),
                          (str(stage / "new-guard.py"), str(GUARD))}
    ftp_helper = (str(stage / "ftp-helper.sh"), str(FTP_HELPER))
    ftp_backup_pair = (ftp_helper[0], str(ftp_backup(data["id"])))
    directories = {str(BASE / folder) for folder in ("config", "keys", "publish", "tools")}
    directories.update(str(p) for p in (LEGACY, VERSIONS))
    user_directories = {str(p) for p in USER_UNIT_DIRECTORIES}
    for action in data["undo"]:
        need(isinstance(action, dict), "Invalid journal action.")
        kind = action.get("kind")
        path = action.get("path")
        if kind == "rename":
            source, dest = action.get("src"), action.get("dest")
            need(isinstance(source, str) and isinstance(dest, str), "Invalid journal rename paths.")
            publish = source == str(stage / "publish") and version_path(dest)
            allowed = (operation == "install" and ((source, dest) in install_pairs or publish) or
                       operation == "update" and (publish or (source, dest) in update_guard_pairs or
                                                  (source, dest) == ftp_backup_pair) or
                       operation in ("install", "update") and (source, dest) == ftp_helper or
                       operation == "rollback" and (source, dest) in rollback_pairs)
            need(allowed and inode_record(action.get("inode")) and type(action.get("uid")) is int,
                 "Journal rename is outside the operation's permitted paths.")
        elif kind == "ftp-exchange":
            need(operation == "update" and path == str(FTP_HELPER) and action.get("src") == ftp_helper[0] and
                 inode_record(action.get("previous")) and inode_record(action.get("candidate")) and
                 action["previous"] != action["candidate"], "Invalid FTP helper exchange journal action.")
        elif kind == "directory":
            user_directory = isinstance(path, str) and path in user_directories and data["mode"] == "systemd"
            need((operation == "install" and isinstance(path, str) and (path in directories or user_directory) or
                  operation in ("install", "update") and path == str(FTP_INBOX)) and
                 (action.get("after") is None or inode_record(action["after"])),
                 "Journal directory is outside the operation's permitted paths.")
            if user_directory:
                need("after" in action, "Missing user configuration directory identity.")
                directory = Path(path)
                if exists(directory):
                    current = identity(directory, stat.S_ISDIR)
                    need(action["after"] is None or current == action["after"],
                         "Created directory identity changed: {}.".format(path))
                else:
                    need(action["after"] is None or data.get("undo_started") is True,
                         "Created directory is missing: {}.".format(path))
        elif kind in ("file", "link"):
            old, new = action.get("old"), action.get("new")
            if kind == "file":
                allowed = ((path in (str(RUNNER), str(GUARD)) and operation == "install" and old is None) or
                           (path == str(UNIT) and data["mode"] == "systemd" and
                            (operation == "install" and old is None or operation == "rollback" and new is None)))
                allowed = allowed and (old is None) != (new is None) and isinstance(old or new, str)
            else:
                need(all(value is None or isinstance(value, str) for value in (old, new)),
                     "Invalid journal link value.")
                allowed = (path == str(CURRENT) and all(value is None or version_path(value)
                                                       for value in (old, new)) or
                           path == str(BASE / "ue-dt-updates") and operation in ("install", "rollback") and
                           {old, new} == {None, str(LEGACY / "ue-dt-updates")})
            need(allowed and all(action.get(key) is None or inode_record(action[key])
                                 for key in ("before", "after")), "Unrecognized journal {} target.".format(kind))
        elif kind == "cron":
            old, new = action.get("old"), action.get("new")
            need(data["mode"] == "cron" and operation in ("install", "rollback") and
                 all(value is None or isinstance(value, str) for value in (old, new)),
                 "Invalid journal cron action.")
            without, with_job = (old, new) if operation == "install" else (new, old)
            lines = (with_job or "").splitlines(keepends=True)
            need(lines.count(CRON_JOB + "\n") == 1 and
                 "".join(line for line in lines if line != CRON_JOB + "\n") == (without or ""),
                 "Journal cron action would change unrelated entries.")
        elif kind == "systemd":
            need(data["mode"] == "systemd" and operation in ("install", "rollback") and
                 action.get("enable") is (operation == "rollback"), "Invalid journal systemd action.")
            enablement_keys = ("wants_before", "wants_after", "link_after")
            if any(key in action for key in enablement_keys):
                need(operation == "install" and all(key in action and
                     (action[key] is None or inode_record(action[key]))
                     for key in enablement_keys),
                     "Invalid systemd enablement directory identity.")
        else:
            raise SetupError("Unrecognized journal action.")
        for key in ("path", "src", "dest"):
            if key in action:
                item = Path(action[key])
                need(item.parent.resolve() == item.parent, "Linked journal parent: {}".format(item))
    return stage


def unchanged_rename(path, action):
    if not exists(path):
        return False
    info = path.lstat()
    return (stat.S_ISREG(info.st_mode) or stat.S_ISDIR(info.st_mode)) and \
        [info.st_dev, info.st_ino] == action["inode"] and info.st_uid == action["uid"]


def unconfirmed_user_directory(path, action):
    # An interruption between mkdir and the inode write leaves no proof of creation.
    return path in USER_UNIT_DIRECTORIES and action["after"] is None


def undo_install_enablement(action):
    need(UNIT_WANTS.parent.resolve() == UNIT_WANTS.parent, "Linked user unit directory.")
    if not exists(UNIT_WANTS):
        return
    current = identity(UNIT_WANTS, stat.S_ISDIR)
    expected = action.get("wants_after") or action.get("wants_before")
    need(expected is None or current == expected, "User unit enablement directory changed.")
    if exists(UNIT_ENABLEMENT):
        expected_link = action.get("link_after")
        if expected_link is None:
            # A crash during enablement can leave an unrecorded or replaced link.
            return
        need(identity(UNIT_ENABLEMENT, stat.S_ISLNK) == expected_link and
             previous_value(UNIT_ENABLEMENT) == str(UNIT), "User unit enablement link changed.")
        UNIT_ENABLEMENT.unlink()
        sync_dir(UNIT_WANTS)
    if action.get("wants_before") is None and action.get("wants_after") == current:
        try:
            UNIT_WANTS.rmdir()
        except OSError as error:
            if error.errno != errno.ENOTEMPTY:
                raise
        else:
            sync_dir(UNIT_WANTS.parent)


def validate_undo_identities(data, state):
    # Validate entries visible now before stopping a live service. Reverse replay
    # verifies the intermediate identities as newer actions uncover them.
    affected = set()
    for action in reversed(data["undo"]):
        kind = action["kind"]
        if kind == "rename":
            source, dest = Path(action["src"]), Path(action["dest"])
            if source == GUARD:
                former = dest if unchanged_rename(dest, action) else source
                need(state and unchanged_rename(former, action) and digest(former) == state["guard"],
                     "Former startup guard identity changed in the journal.")
            if not affected.intersection((source, dest)):
                need(unchanged_rename(source, action) or unchanged_rename(dest, action),
                     "Moved entry identity changed: {}".format(dest))
            affected.update((source, dest))
        elif kind == "ftp-exchange":
            staged = Path(action["src"])
            if staged in affected:
                need(control_identity(FTP_HELPER, stat.S_ISREG) == action["candidate"],
                     "Installed FTP helper identity changed.")
            else:
                ftp_exchange_state(staged, action)
            affected.update((FTP_HELPER, staged))
        elif kind in ("link", "file", "directory"):
            path = Path(action["path"])
            if kind == "file" and path == UNIT and action["old"] is not None:
                need(state and hashlib.sha256(action["old"].encode("utf-8")).hexdigest() == state["unit"],
                     "Former user unit identity changed in the journal.")
            if path not in affected:
                if kind == "directory":
                    need(not exists(path) or unconfirmed_user_directory(path, action) or
                         identity(path, stat.S_ISDIR) == action["after"],
                         "Created directory identity changed: {}".format(path))
                else:
                    file_type, read_value = (stat.S_ISLNK, previous_value) if kind == "link" else \
                        (stat.S_ISREG, file_content)
                    current = (control_identity(path, file_type), read_value(path))
                    need(current in ((action["before"], action["old"]), (action["after"], action["new"])),
                         "Managed control identity changed: {}".format(path))
            affected.add(path)
    mode = data["mode"]
    if mode == "cron" and exists(RUNNER):
        expected = state["runner"] if state else digest(BUNDLE / "dt-setup-cron.py")
        need(RUNNER.is_file() and RUNNER.resolve() == RUNNER and digest(RUNNER) == expected,
             "Recovery supervisor identity changed.")
    if mode == "systemd" and exists(UNIT):
        expected = state.get("unit") if state and state["active"] else digest(BUNDLE / UNIT_NAME)
        need(UNIT.is_file() and UNIT.resolve() == UNIT and digest(UNIT) == expected,
             "Recovery user unit identity changed.")


def finish_transaction(data):
    stage = validate_journal(data)
    data["cleaning"] = True
    write_json(PENDING, data)
    if exists(stage):
        allowed = {".owner.json", "publish", "store", "empty-store", "server.json",
                   "access-policy.json", "signing.pem", "release-public.pem"}
        if data["operation"] == "update":
            allowed.update(("previous-guard.py", "new-guard.py"))
        if data["operation"] in ("install", "update"):
            allowed.add("ftp-helper.sh")
        need(all(entry.name in allowed for entry in stage.iterdir()), "Unexpected files in transaction staging.")
        for parent, dirs, files in os.walk(str(stage), followlinks=False):
            for name in dirs + files:
                item = Path(parent) / name
                info = item.lstat()
                need(info.st_uid == os.getuid() and info.st_dev == data["stage_id"][0] and
                     (stat.S_ISREG(info.st_mode) or stat.S_ISDIR(info.st_mode)),
                     "Unexpected ownership, device or type in staging: {}".format(item))
        shutil.rmtree(str(stage))
    PENDING.unlink()
    sync_dir(CONTROL)


def start_pending(data, mode, target, store_id):
    data["start"] = {"owner": process_stamp(os.getpid()), "active": target, "store_id": store_id}
    write_json(PENDING, data)
    try:
        start(mode)
    finally:
        data.pop("start")
        write_json(PENDING, data)


def undo_action(action, transaction_id):
    kind = action["kind"]
    if kind == "rename":
        source, dest = Path(action["src"]), Path(action["dest"])
        if unchanged_rename(dest, action):
            rename(dest, source)
        else:
            need(unchanged_rename(source, action) and not exists(dest),
                 "Moved entry changed: {}".format(dest))
    elif kind == "ftp-exchange":
        staged = Path(action["src"])
        if ftp_exchange_state(staged, action):
            exchange_ftp_helper(staged)
    elif kind == "link":
        path = Path(action["path"])
        temp = path.parent / (".dt-setup-link-" + transaction_id)
        need(not exists(temp), "Unrecognized temporary link: {}".format(temp))
        current = (control_identity(path, stat.S_ISLNK), previous_value(path))
        before = (action["before"], action["old"])
        if current != before:
            need(current == (action["after"], action["new"]), "Active or legacy link changed: {}".format(path))
            set_link(path, action["old"], temp)
    elif kind == "directory":
        path = Path(action["path"])
        if exists(path) and not unconfirmed_user_directory(path, action):
            need(identity(path, stat.S_ISDIR) == action["after"], "Created directory identity changed: {}".format(path))
            try:
                path.rmdir()
            except OSError as error:
                if path not in USER_UNIT_DIRECTORIES or error.errno != errno.ENOTEMPTY:
                    raise
                return
            sync_dir(path.parent)
    elif kind == "file":
        path = Path(action["path"])
        current = (control_identity(path, stat.S_ISREG), file_content(path))
        if current != (action["before"], action["old"]):
            need(current == (action["after"], action["new"]), "Control file changed: {}".format(path))
            set_file(path, action["old"])
    elif kind == "cron":
        need(cron_lines() in (action["old"], action["new"]), "Crontab changed during the operation.")
        if cron_lines() != action["old"]:
            cron_write(action["old"])
    elif kind == "systemd":
        reload_unit()
        if action["enable"]:
            user_unit("enable", UNIT_NAME)


def recover_pending():
    if not exists(PENDING):
        return
    pending = read_control(PENDING)
    validate_journal(pending)
    state = read_state()
    if state and state.get("last_tx") == pending["id"]:
        finish_transaction(pending)
        return
    need(not pending.get("cleaning") or not pending["undo"],
         "Uncommitted journal entered cleanup before undo completed.")
    validate_undo_identities(pending, state)
    print("Restoring interrupted or failed {}.".format(pending["operation"]), flush=True)
    mode = pending["mode"]
    if mode and not pending.get("undo_started"):
        if (mode == "cron" and RUNNER.exists()) or service_active(mode):
            stop(mode)
        if mode == "systemd" and UNIT.exists():
            for action in pending["undo"]:
                if action["kind"] == "systemd" and not action["enable"]:
                    undo_install_enablement(action)
        pending["undo_started"] = True
        write_json(PENDING, pending)
    while pending["undo"]:
        undo_action(pending["undo"][-1], pending["id"])
        pending["undo"].pop()
        write_json(PENDING, pending)
    if pending["restart"]:
        need(state and state.get("store_id"), "Missing installed authority identity for recovery.")
        start_pending(pending, mode, state["active"], state["store_id"])
    if pending["created_control"] and not exists(STATE):
        for name in ("cron.log", "cron.lock", "cron.sock"):
            path = CONTROL / name
            if exists(path):
                identity(path, stat.S_ISSOCK if name == "cron.sock" else stat.S_ISREG)
                path.unlink()
    finish_transaction(pending)
    if pending["created_control"] and not exists(STATE):
        CONTROL.rmdir()
        sync_dir(BASE)


@contextlib.contextmanager
def mutation(operation, site_selection=None):
    created = not CONTROL.exists()
    if created:
        CONTROL.mkdir(mode=0o700)
        sync_dir(BASE)
    try:
        yield Transaction(operation, created, site_selection)
    except BaseException:
        recover_pending()
        if created and CONTROL.exists() and not exists(STATE):
            CONTROL.rmdir()
            sync_dir(BASE)
        raise


def stage_publish(tx, bundle):
    release = "release-" + bundle[0]
    target = VERSIONS / release
    expected = {name: sha for name, sha in bundle[1].items()
                if name.startswith(("linux-x64/", "server-linux-x64/"))}
    if not exists(target):
        stage = tx.stage / "publish"
        stage.mkdir(mode=0o700)
        for folder in ("linux-x64", "server-linux-x64"):
            shutil.copytree(str(BUNDLE / folder), str(stage / folder))
        for path in payload_files(stage):
            relative = str(path.relative_to(stage))
            need(bundle[1].get(relative) == digest(path), "Payload changed while staging: " + relative)
        write_json(stage / "payload.json", expected)
        # Flush the staged publish before making it selectable after a reboot.
        for parent, _, files in os.walk(str(stage), topdown=False):
            for name in files:
                with open(Path(parent) / name, "rb") as stream:
                    os.fsync(stream.fileno())
            sync_dir(Path(parent))
        tx.move(stage, target)
    check_version(str(target), allow_legacy_crash_logs=False)
    need(read_json(target / "payload.json") == expected, "Saved publish belongs to a different bundle.")
    return str(target)


def check_version(target, allow_legacy_crash_logs=True):
    path = Path(target)
    need(path.parent == VERSIONS and re.fullmatch(r"release-[a-f0-9]{64}", path.name), "Invalid publish reference.")
    owned_directory(path, private=True)
    found = {str(p.relative_to(path)): digest(p) for p in payload_files(path, allow_legacy_crash_logs)
             if p != path / "payload.json"}
    need(found == read_json(path / "payload.json") and (path / SERVER).is_file() and
         os.access(str(path / SERVER), os.X_OK) and os.access(str(path / LAUNCHER), os.X_OK),
         "Saved publish does not match its recorded inventory.")


def prepare_authority(tx, config, candidate, state):
    if state:
        return state["public_key"]
    print("Preparing signed HTTP configuration, signing identity and empty authority.", flush=True)
    stage = tx.stage
    command("bash", BUNDLE / "prepare-server-store.sh", "--user", stage / "store")
    command(Path(candidate) / LAUNCHER, "generate-signing-key", "--private-key",
            stage / "signing.pem", "--public-key", stage / "release-public.pem")
    (stage / "signing.pem").chmod(0o400)
    (stage / "release-public.pem").chmod(0o644)
    write_json(stage / "server.json", server_config(config))
    write_json(stage / "access-policy.json", {"clients": []})
    tx.directory(BASE / "config")
    tx.directory(BASE / "keys")
    if exists(BASE / "store"):
        need(not any((BASE / "store").iterdir()), "The existing store is no longer empty.")
        tx.move(BASE / "store", stage / "empty-store")
    tx.move(stage / "store", BASE / "store")
    for folder, names in (("config", ("server.json", "access-policy.json")),
                          ("keys", ("signing.pem", "release-public.pem"))):
        for name in names:
            tx.move(stage / name, BASE / folder / name)
    return digest(BASE / "keys/release-public.pem")


def install(config, state, bundle):
    if state and state["active"]:
        need(state["active"] == str(VERSIONS / ("release-" + bundle[0])),
             "Another bundle is installed. Use update.")
        check_version(state["active"])
        start(state["boot"])
        print("The same bundle is installed and responding.")
        return
    linger, user_bus, _ = boot_options()
    mode = "systemd" if linger and user_bus else "cron"
    if mode == "systemd":
        need(not exists(UNIT) and not succeeds("systemctl", "--user", "cat", UNIT_NAME),
             "Existing user unit conflicts with the install.")
        need(USER_CONFIG.parent.is_dir(), "The operator's home directory must exist.")
        need(UNIT.parent.resolve() == UNIT.parent, "User unit path must not contain symlinks.")
        for directory in USER_UNIT_DIRECTORIES:
            if exists(directory):
                identity(directory, stat.S_ISDIR)
        if exists(UNIT_WANTS):
            identity(UNIT_WANTS, stat.S_ISDIR)
        need(not exists(UNIT_ENABLEMENT), "Existing default-target enablement conflicts with the install.")
    else:
        need("uedt-dt-setup" not in (cron_lines() or ""), "Existing managed cron entry conflicts.")
    with mutation("install") as tx:
        print("Staging verified server and CLI.", flush=True)
        tx.directory(BASE / "publish")
        tx.directory(VERSIONS)
        tx.directory(BASE / "tools")
        candidate = stage_publish(tx, bundle)
        public_key = prepare_authority(tx, config, candidate, state)
        if not state:
            tx.file(RUNNER, (BUNDLE / "dt-setup-cron.py").read_text(encoding="utf-8"))
            tx.file(GUARD, (BUNDLE / GUARD.name).read_text(encoding="utf-8"))
            # Bootstrap is limited to the store created by this install.
            command(Path(candidate) / SERVER, "list", "--config", BASE / "config/server.json",
                    stdout=subprocess.DEVNULL)
        prepare_ftp(tx, bundle)
        store_id = recognized_store(state["store_id"] if state else None)
        legacy = {}
        print("Backing up legacy paths without deleting their contents.", flush=True)
        tx.directory(LEGACY, 0o711)
        for name in ("ue-dt-updates", "incoming"):
            source, dest = BASE / name, LEGACY / name
            if source.exists():
                legacy[name] = inode(source)
                tx.move(source, dest)
                if name == "ue-dt-updates":
                    # Keep the existing nginx configuration and the root-side rollback usable.
                    tx.link(source, str(dest))
        if config["nginxMode"] == "coexist":
            need(curl_code(config["publicUrl"] + config["legacyProbe"]) == "200",
                 "Existing nginx could not read the relocated legacy probe.")
        tx.link(CURRENT, candidate)
        tx.service(mode, False)
        configure_boot(tx, mode, True)
        print("Starting {} service and checking loopback Catalog.".format(mode), flush=True)
        tx.start_service(mode, candidate, store_id)
        tx.commit({"active": candidate, "history": [], "boot": mode,
                   "legacy": legacy, "public_key": public_key, "runner": digest(RUNNER),
                   "store_id": store_id, "guard": digest(GUARD),
                   "unit": digest(UNIT) if mode == "systemd" else None})
        print("Install complete. Generate the one-time administrator request.")


def installed_ftp_helper(expected, allow_previous=True):
    need(FTP_HELPER.parent.resolve() == FTP_HELPER.parent, "Unexpected FTP helper directory link.")
    fd = os.open(str(FTP_HELPER), os.O_RDONLY | os.O_NONBLOCK | os.O_NOFOLLOW)
    with os.fdopen(fd, "rb") as installed:
        info = os.fstat(installed.fileno())
        need(stat.S_ISREG(info.st_mode) and info.st_nlink == 1 and
             info.st_uid in (0, os.getuid()) and not info.st_mode & 0o022,
             "Unsafe FTP helper owner or permissions. Ask the administrator to verify the approved file and its permissions.")
        current = hashlib.sha256(installed.read(65537)).hexdigest()
    need(current == expected or allow_previous and current in FTP_PREVIOUS_HELPERS,
         "Installed FTP helper is unmanaged or changed.")
    return info, current


def prepare_ftp(tx, bundle):
    expected = bundle[1].get(FTP_BUNDLE_HELPER)
    if expected is None:
        return
    if exists(FTP_INBOX):
        owned_directory(FTP_INBOX, private=True)
    else:
        tx.directory(FTP_INBOX, 0o700)
    need(FTP_HELPER.parent.resolve() == FTP_HELPER.parent, "Unexpected FTP helper directory link.")
    previous = None
    notice = ("FTP helper admin request: 승인된 FTP 도구를 유지했습니다. 관리자에게 새 번들의 "
              "tools/uedt-intake.sh 검증, 기존 파일 보관 및 원자 교체를 요청하세요. 대상 /dt/tools/uedt-intake.sh")
    if exists(FTP_HELPER):
        info, current = installed_ftp_helper(expected, allow_previous=tx.data["operation"] == "update")
        if current == expected:
            if not os.access(str(FTP_HELPER), os.X_OK):
                print(notice)
            return
        if info.st_uid != os.getuid() or not os.access(str(FTP_HELPER.parent), os.W_OK | os.X_OK):
            print(notice)
            return
        previous = [info.st_dev, info.st_ino]
    source = BUNDLE / FTP_BUNDLE_HELPER
    need(source.is_file() and not source.is_symlink(), "The FTP helper is not a regular bundle entry.")
    with source.open("rb") as original:
        data = original.read(65537)
    need(len(data) <= 65536 and hashlib.sha256(data).hexdigest() == expected,
         "The FTP helper no longer matches the verified bundle.")
    staged = tx.stage / "ftp-helper.sh"
    with staged.open("xb") as stream:
        os.fchmod(stream.fileno(), 0o700)
        stream.write(data)
        stream.flush()
        os.fsync(stream.fileno())
    sync_dir(tx.stage)
    if previous is None:
        tx.move(staged, FTP_HELPER)
        return
    backup = ftp_backup(tx.data["id"])
    need(not exists(backup), "FTP helper backup path is occupied.")
    action = tx.record("ftp-exchange", path=str(FTP_HELPER), src=str(staged), previous=previous,
                       candidate=identity(staged, stat.S_ISREG))
    need(not ftp_exchange_state(staged, action), "FTP helper exchange was already applied.")
    try:
        exchange_ftp_helper(staged)
    except OSError as error:
        if error.errno not in (errno.EACCES, errno.EPERM, errno.EROFS, errno.EXDEV) or ftp_exchange_state(staged, action):
            raise
        print(notice)
        return
    need(ftp_exchange_state(staged, action), "FTP helper identities differ after exchange.")
    tx.move(staged, backup)


def stage_update_guard(tx, bundle, installed_digest):
    expected = bundle[1][GUARD.name]
    if expected == installed_digest:
        return None
    source = BUNDLE / GUARD.name
    need(source.is_file() and not source.is_symlink(), "Missing verified startup guard.")
    with source.open("rb") as original:
        data = original.read(65537)
    need(len(data) <= 65536 and hashlib.sha256(data).hexdigest() == expected,
         "Startup guard no longer matches the verified bundle.")
    staged = tx.stage / "new-guard.py"
    with staged.open("xb") as destination:
        destination.write(data)
        destination.flush()
        os.fsync(destination.fileno())
    sync_dir(tx.stage)
    need(digest(staged) == expected, "Staged startup guard does not match the verified bundle.")
    return staged


def update(state, bundle, site_selection=None):
    need(state and state["active"], "Install before updating.")
    need(not exists(BASE / "store/.client-policy-change.json"), "Complete the pending client policy change before updating.")
    if state["active"] == str(VERSIONS / ("release-" + bundle[0])):
        check_version(state["active"])
        start(state["boot"])
        print("The same bundle is active and responding.")
        return
    check_version(state["active"])
    need(service_active(state["boot"]) and curl_code(LOOPBACK + CATALOG) == "401",
         "Verify the current service before updating.")
    with catalog_selection_guard(), mutation("update", site_selection) as tx:
        print("Staging verified server and CLI.", flush=True)
        candidate = stage_publish(tx, bundle)
        recognized_store(state["store_id"],
                         schemas=catalog_schemas(output(Path(candidate) / SERVER, "--help")))
        staged_guard = stage_update_guard(tx, bundle, state["guard"])
        prepare_ftp(tx, bundle)
        tx.service(state["boot"], True)
        print("Stopping the service and selecting the new publish.", flush=True)
        stop(state["boot"])
        if staged_guard is not None:
            # Renaming both files preserves the inodes used by interrupted undo.
            tx.move(GUARD, tx.stage / "previous-guard.py")
            tx.move(staged_guard, GUARD)
        expected_guard = bundle[1][GUARD.name]
        need(digest(GUARD) == expected_guard, "Installed startup guard differs from the verified bundle.")
        tx.link(CURRENT, candidate)
        tx.start_service(state["boot"], candidate, state["store_id"])
        tx.commit(dict(state, active=candidate, history=state["history"] + [state["active"]], guard=expected_guard))
        print("Update complete.")


def rollback(state, site_selection=None):
    need(state and state["active"], "There is no active install or update to roll back.")
    need(not exists(BASE / "store/.client-policy-change.json"), "Complete the pending client policy change before rollback.")
    mode, history = state["boot"], state["history"]
    previous = history[-1] if history else None
    if previous:
        check_version(previous)
    with catalog_selection_guard(), contextlib.ExitStack() as stack:
        check_rollback_compatibility(state["active"], previous)
        tx = stack.enter_context(mutation("rollback", site_selection))
        tx.service(mode, service_active(mode))
        stop(mode)
        tx.link(CURRENT, previous)
        if previous:
            tx.start_service(mode, previous, state["store_id"])
        else:
            configure_boot(tx, mode, False)
            for name in reversed(list(state["legacy"])):
                if name == "ue-dt-updates":
                    tx.link(BASE / name, None)
                tx.move(LEGACY / name, BASE / name)
        tx.commit(dict(state, active=previous, history=history[:-1]))
        print("Rollback complete. Authority, access policy and signing keys are preserved.")


@contextlib.contextmanager
def catalog_selection_guard():
    # This exclusive lock excludes project-info mutations without stopping the shared-lease server.
    lock = BASE / "store/.catalog-format.lock"
    with os.fdopen(os.open(str(lock), os.O_RDWR | os.O_CREAT | os.O_NOFOLLOW, 0o600), "rb") as format_lease:
        info = os.fstat(format_lease.fileno())
        need(info.st_uid == os.getuid() and stat.S_ISREG(info.st_mode), "Invalid catalog format lock.")
        try:
            fcntl.flock(format_lease, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError:
            raise SetupError("Project info or a publish selection is active. Retry after it completes.")
        # Archive format changes still require an exclusive maintenance lease.
        with os.fdopen(os.open(str(BASE / "store/.maintenance.lock"), os.O_RDONLY | os.O_NOFOLLOW), "rb") as maintenance:
            try:
                fcntl.flock(maintenance, fcntl.LOCK_SH | fcntl.LOCK_NB)
            except BlockingIOError:
                raise SetupError("Release maintenance owns the store. Complete it before changing the publish selection.")
            yield


def check_rollback_compatibility(active, previous):
    if previous is None:
        return
    check_version(active)
    current = Path(active) / SERVER
    supported = catalog_schemas(output(current, "--help"))
    if supported == (1,):
        return
    schema = output(current, "release", "format", "--config", BASE / "config/server.json")
    need(schema in tuple(map(str, supported)), "Cannot determine rollback compatibility for the current Catalog format.")
    need(int(schema) in catalog_schemas(output(Path(previous) / SERVER, "--help")),
         "Rollback refused before stopping the service. The Catalog format requires a compatible server. "
         "An earlier server requires recovery from a verified pre-upgrade backup.")


def verify(config, state, quick=False):
    need(state and state["active"], "No installed service. Run install.")
    need(service_active(state["boot"]), "The installed service is inactive.")
    nginx80()
    for name, url, expected in (
        ("Loopback Catalog", LOOPBACK + CATALOG, "401"),
        ("Public Catalog", config["publicUrl"] + CATALOG, "401"),
        ("Legacy probe", config["publicUrl"] + config["legacyProbe"],
         "200" if config["nginxMode"] == "coexist" else "404"),
    ):
        actual = curl_code(url)
        need(actual == expected, "{} returned {}; expected {}.".format(name, actual, expected))
        print("PASS {} HTTP {}".format(name, actual))
    for endpoint in (LOOPBACK, config["publicUrl"]):
        signed_challenge(endpoint, config["publicUrl"])
        print("PASS signed challenge at {}".format(endpoint))
    print("PASS {} service".format(state["boot"]))
    check_version(state["active"])
    server = Path(state["active"]) / SERVER
    if "usage [--capacity-only]" not in output(server, "--help"):
        print("PASS Disk /dt {} (legacy bundle)".format(disk()))
        return True
    disk_report = json.loads(output(server, "usage", "--capacity-only", "--config", BASE / "config/server.json"))
    status = disk_report.get("status")
    levels = {"ok": "PASS", "warn": "WARN", "critical": "FAIL"}
    need(status in levels, "Disk status is unavailable from the active server bundle.")
    if quick and status == "ok":
        print("PASS Disk /dt capacity")
        return True
    print("{} Disk /dt {:.2f}% used, {} bytes available, largest ZIP {} bytes{}".format(
        levels[status], disk_report["usedPercent"], disk_report["freeBytes"], disk_report["largestZipBytes"],
        " ({})".format(", ".join(disk_report["reasons"])) if disk_report["reasons"] else ""))
    if status == "critical":
        raise SetupError("Disk /dt capacity is critical. " + ", ".join(disk_report["reasons"]))
    return True


def read_key_file(path, modes):
    fd = os.open(str(path), os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
    with os.fdopen(fd, "rb") as stream:
        info = os.fstat(stream.fileno())
        need(stat.S_ISREG(info.st_mode) and info.st_uid == os.getuid() and
             stat.S_IMODE(info.st_mode) in modes, "Unsafe key file: {}".format(path))
        data = stream.read(65537)
        need(0 < len(data) <= 65536, "Empty or oversized key file: {}".format(path))
        return data


def key_password(confirm=False, korean=False):
    try:
        with warnings.catch_warnings():
            warnings.simplefilter("error", getpass.GetPassWarning)
            first = getpass.getpass("백업 암호: " if korean else "Backup passphrase: ")
            if confirm:
                need(first == getpass.getpass("백업 암호 다시 입력: " if korean else "Repeat backup passphrase: "),
                     "Passphrases differ.")
    except (OSError, EOFError, getpass.GetPassWarning):
        raise SetupError("An interactive terminal with echo disabled is required.") from None
    encoded = first.encode("utf-8")
    need(0 < len(encoded) <= 1023 and not any(c in encoded for c in (b"\0", b"\r", b"\n")),
         "Invalid passphrase length or characters.")
    return encoded + b"\n"


def key_openssl(*args, data, password=None):
    try:
        if password is None:
            return command("openssl", *args, input=data, stdout=subprocess.PIPE,
                           stderr=subprocess.PIPE).stdout
        read_fd, write_fd = os.pipe()
        try:
            with os.fdopen(write_fd, "wb") as writer:
                writer.write(password)
            return command("openssl", *args, "fd:{}".format(read_fd), pass_fds=(read_fd,),
                           input=data, stdout=subprocess.PIPE, stderr=subprocess.PIPE).stdout
        finally:
            os.close(read_fd)
    except subprocess.CalledProcessError:
        raise SetupError("OpenSSL {} failed. Check the key, backup and passphrase.".format(args[0])) from None


def private_key_public(private_key):
    return key_openssl("pkey", "-passin", "pass:", "-pubout", "-outform", "DER", data=private_key)


def verify_private_key(private_key, public_pem, public_der):
    need(private_key_public(private_key) == public_der,
         "The backup key differs from the installed signing identity.")
    # Only the challenge, its signature and the public key are written here.
    with tempfile.TemporaryDirectory(prefix="dt-setup-key-proof-") as temporary:
        directory = Path(temporary)
        message, signature, public = (directory / name for name in ("message", "signature", "public.pem"))
        message.write_bytes(os.urandom(32))
        signature.write_bytes(key_openssl("dgst", "-sha256", "-sign", "/dev/stdin", "-passin", "pass:",
                                          message, data=private_key))
        public.write_bytes(public_pem)
        key_openssl("dgst", "-sha256", "-verify", public, "-signature", signature, message, data=b"")


def write_key_once(path, data, mode, before_publish=None):
    # O_TMPFILE keeps a partially written key out of the directory even on SIGKILL.
    directory = os.open(str(path.parent), os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
    try:
        fd = os.open(".", os.O_WRONLY | os.O_TMPFILE, mode, dir_fd=directory)
        with os.fdopen(fd, "wb") as stream:
            stream.write(data)
            stream.flush()
            os.fsync(fd)
            if before_publish is not None:
                before_publish()
            os.link("/proc/self/fd/{}".format(fd), path.name, dst_dir_fd=directory, follow_symlinks=True)
            os.fsync(directory)
    finally:
        os.close(directory)


def signing_service_stopped(state):
    if state["boot"] == "systemd":
        status = output("systemctl", "--user", "show", "--property=ActiveState", UNIT_NAME)
        need(status in ("ActiveState=inactive", "ActiveState=failed"),
             "Stop the systemd user service before restoring its signing key.")
    else:
        need(state["boot"] == "cron" and not service_active("cron"),
             "Stop the cron service before restoring its signing key.")
    need(not listener(18500), "Port 18500 is still in use. Stop the service before restoring.")


def lock_installed_file(path, stack, busy):
    fd = os.open(str(path), os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
    stack.callback(os.close, fd)
    info = os.fstat(fd)
    need(stat.S_ISREG(info.st_mode) and info.st_uid == os.getuid() and info.st_nlink == 1,
         "Unsafe installed lock: {}".format(path))
    try:
        fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
    except BlockingIOError:
        raise SetupError(busy) from None


def key_operation(args, config, state, stack, pending_site=None):
    resource.setrlimit(resource.RLIMIT_CORE, (0, 0))
    need(state and version_path(state["active"]) and
         (previous_value(CURRENT) == state["active"] or
          (pending_site and previous_value(CURRENT) in pending_site)),
         "No active dt-setup installation.")
    owned_directory(BASE / "config", private=True)
    validate_installed_server_config(config)
    keys = BASE / "keys"
    owned_directory(keys, private=True)
    signing = keys / "signing.pem"
    public_pem = read_key_file(keys / "release-public.pem", (0o644,))
    need(hashlib.sha256(public_pem).hexdigest() == state["public_key"],
         "Signing public key differs from the installed identity.")
    public_der = key_openssl("pkey", "-pubin", "-outform", "DER", data=public_pem)
    fingerprint = hashlib.sha256(public_der).hexdigest()

    if args.operation == "key-backup":
        private_key = read_key_file(signing, (0o400,))
        verify_private_key(private_key, public_pem, public_der)
        parent = args.output.parent.resolve(strict=True)
        owned_directory(parent, private=True)
        managed = (keys, CONTROL, LEGACY, BASE / "store", BASE / "ue-dt-updates",
                   BASE / "incoming", BASE / "config", BASE / "tools", BASE / "publish")
        need(not any(parent == path or path in parent.parents for path in managed),
             "Choose a private backup directory outside managed installation paths.")
        name = "{}-{}-{}-{}{}".format(args.output.stem, config["signingKeyId"],
                                      time.strftime("%Y%m%dT%H%M%SZ", time.gmtime()),
                                      fingerprint[:12], args.output.suffix or ".pem")
        destination = parent / name
        encrypted = key_openssl("pkcs8", "-topk8", "-v2", "aes-256-cbc", "-v2prf", "hmacWithSHA256",
                                "-iter", "600000", "-passout", data=private_key,
                                password=key_password(confirm=True, korean=args.korean_prompts))
        write_key_once(destination, encrypted, 0o600)
        print("Backup: {}\nSHA-256: {}\nPublic key SHA-256 (DER): {}".format(
            destination, hashlib.sha256(encrypted).hexdigest(), fingerprint))
        return

    restoring = args.operation == "key-restore"
    if restoring:
        owned_directory(BASE / "tools")
        managed_service_paths(state)
        signing_service_stopped(state)
        if state["boot"] == "cron":
            # The supervisor holds this lock from before bind until its child exits.
            lock_installed_file(CONTROL / "cron.lock", stack, "The cron supervisor is active or starting.")
        store = BASE / "store"
        owned_directory(store, private=True)
        # The published server (including earlier dt-setup bundles) takes this same
        # flock before serving. Keep it through publication of the restored key.
        lock_installed_file(store / ".maintenance.lock", stack,
                            "Stop the distribution server and tools before restoring its signing key.")
        need(state.get("store_id") is not None, "Installed authority identity is missing.")
        recognized_store(state["store_id"])
    encrypted = read_key_file(args.backup, (0o400, 0o600))
    need(encrypted.startswith(b"-----BEGIN ENCRYPTED PRIVATE KEY-----\n"),
         "Expected an encrypted PKCS#8 PEM backup.")
    private_key = key_openssl("pkcs8", "-passin", data=encrypted,
                              password=key_password(korean=args.korean_prompts))
    verify_private_key(private_key, public_pem, public_der)
    print("PASS signing key proof, public key SHA-256 (DER): {}".format(fingerprint))
    if restoring:
        if exists(signing):
            verify_private_key(read_key_file(signing, (0o400,)), public_pem, public_der)
            print("The same signing key already exists. No changes made.")
        elif not args.confirm:
            print("Signing key is missing. Repeat with --confirm to restore it.")
            return
        else:
            write_key_once(signing, private_key, 0o400, lambda: signing_service_stopped(state))
            print("Restored {} with mode 0400.".format(signing))
        print("Start the service with the installed bundle, then run dt-setup.sh verify.")


def admin_request(config, state, bundle, directory):
    need(state and state["active"] and service_active(state["boot"]) and
         curl_code(LOOPBACK + CATALOG) == "401", "Start the installed backend and verify loopback first.")
    mode = config["nginxMode"]
    candidate = "nginx/{}/ue-dt-updates.conf".format(mode)
    snippet = "nginx/uedt-signed-proxy.inc"
    host = config["publicUrl"][len("http://"):].lower().rstrip(".")
    root_commands = r"""(
set -eu
site=/etc/nginx/conf.d/ue-dt-updates.conf
source_file=/root/ue-dt-updates.candidate
host=APPROVED_HOST
[ -f "$source_file" ] && [ ! -L "$source_file" ] && [ ! -L "$site" ] || exit 1
backup=
named_site=true
if [ -e "$site" ]; then
    [ -f "$site" ] || exit 1
    if ! grep -Fxq '    # uedt-admin-request: named site' "$site" &&
       ! { grep -Fxq '    listen 80;' "$site" && grep -Fxq "    server_name $host;" "$site"; }; then
        named_site=false
    fi
    backup=$(mktemp /etc/nginx/ue-dt-updates.before.XXXXXXXX)
    cp -a -- "$site" "$backup"
    printf 'backup=%s\n' "$backup"
fi
candidate=$(mktemp /etc/nginx/conf.d/.ue-dt-updates.XXXXXXXX)
trap 'rm -f -- "$candidate"' EXIT
install -o root -g root -m 0644 "$source_file" "$candidate"
if [ "$named_site" = true ]; then
    sed -i -e 's/^    listen 80 default_server;$/    listen 80;/' \
           -e "s/^    server_name _;$/    # uedt-admin-request: named site\n    server_name $host;/" "$candidate"
    grep -Fx "    server_name $host;" "$candidate" >/dev/null
fi
mv -T -- "$candidate" "$site"
if result=$(nginx -t 2>&1); then status=0; else status=$?; fi
printf '%s\n' "$result"
if [ "$status" -ne 0 ] ||
   { [ "$named_site" = true ] && grep -Fq "conflicting server name \"$host\" on " <<<"$result"; } ||
   ! systemctl reload nginx; then
    if [ -n "$backup" ]; then
        cp -a -- "$backup" "$candidate"
        mv -T -- "$candidate" "$site"
    else
        rm -- "$site"
    fi
    if ! (nginx -t && systemctl reload nginx); then
        printf '%s\n' 'Restored the site file; nginx reload failed.' >&2
    fi
    exit 1
fi
printf 'Active site: %s\n' "$site"
)
""".replace("APPROVED_HOST", shlex.quote(host))
    restore_command = r"""site=/etc/nginx/conf.d/ue-dt-updates.conf
backup=/etc/nginx/ue-dt-updates.before.REPLACE_WITH_PRINTED_SUFFIX
restore=$(mktemp /etc/nginx/conf.d/.ue-dt-updates.restore.XXXXXXXX) &&
    cp -a -- "$backup" "$restore" && mv -T -- "$restore" "$site" &&
    nginx -t && systemctl reload nginx
"""
    lines = [
        "Keep any separate nginx port-80 default vhost and preserve its original file.",
        "A new site serves the approved public hostname and keeps that role when reapplied.",
        "Proxy signed Catalog, challenge and release requests to 127.0.0.1:18500.",
        "Use {} for legacy static clients at {}.".format(mode, config["publicUrl"]),
        "",
        "Reviewed bundle candidates (check against an independently trusted bundle SHA256):",
    ]
    paths = ("nginx/coexist/ue-dt-updates.conf", "nginx/cutover/ue-dt-updates.conf", snippet)
    lines.extend("{}  {}".format(bundle[1][path], path) for path in paths)
    lines.append("Selected: " + candidate)
    lines.extend([
        "",
        "Stage the verified files under root control. Expand the snippet into all three locations",
        "in /root/ue-dt-updates.candidate. For coexist, merge the signed locations and log format",
        "into the actual original vhost if its legacy rules differ. Compare with nginx -T.",
        "Check inherited authentication, rewrites, cache, errors, logging and root traversal.",
        "",
        "Prepare the candidate (root shell, after extracting the verified bundle under /root):",
        "set -eu",
        "bundle=/root/ue-dt-server-rhel84; mode=" + mode,
        'candidate=$(mktemp /root/.ue-dt-updates.XXXXXXXX)',
        r"""awk 'FNR==NR { proxy[++n]=$0; next } /^[[:space:]]*include \/etc\/nginx\/uedt-signed-proxy\.inc;$/ { for (i=1;i<=n;i++) print "        " proxy[i]; ++hits; next } { print } END { if (hits!=3) exit 1 }' "$bundle/nginx/uedt-signed-proxy.inc" "$bundle/nginx/$mode/ue-dt-updates.conf" > "$candidate" """.rstrip(),
        'mv -T -- "$candidate" /root/ue-dt-updates.candidate',
        "",
        "Confirm loopback Catalog HTTP 401 before proceeding. Keep the current root session open.",
        "",
        "Apply (in a root shell):", root_commands,
    ])
    if not boot_options()[0]:
        lines.extend(["Only if the handover requires an enabled systemd user manager at boot:",
                      "loginctl enable-linger " + shlex.quote(config["operatorUser"]),
                      "This install uses its existing crontab fallback until reinstalled.", ""])
    lines.extend([
        "After reload (expect HTTP 401):",
        """curl --noproxy '*' -sS --max-time 5 -o /dev/null -w '%{{http_code}}\\n' {}""".format(
            shlex.quote(config["publicUrl"] + CATALOG)),
        "",
        "If no backup path was printed, the site file was new. To roll back after a successful apply,",
        "confirm the site file is still the new configuration, remove it, then run nginx -t and reload nginx.",
        "",
        "Rollback (substitute the printed backup path):", restore_command,
    ])
    path = directory / "admin-request.txt"
    atomic_write(path, "\n".join(lines))
    print(path)


def interrupted(signum, frame):
    raise SetupError("Interrupted by signal {}.".format(signum))


def main():
    parser = ArgumentParser()
    parser.add_argument("operation", choices=("check", "install", "admin-request", "verify",
                                              "update", "rollback", "key-backup", "key-verify", "key-restore"))
    parser.add_argument("--config", type=Path, default=BUNDLE / "dt-setup.conf")
    parser.add_argument("--output", type=Path, help="Backup filename prefix for key-backup")
    parser.add_argument("--backup", type=Path, help="Encrypted PEM for key-verify or key-restore")
    parser.add_argument("--confirm", action="store_true", help="Write a missing signing key with key-restore")
    parser.add_argument("--site-previous", help="Require the recorded prior publish for a site update or rollback")
    parser.add_argument("--site-candidate", help="Require the publish from the approved site bundle")
    parser.add_argument("--korean-prompts", action="store_true", help="Display signing backup prompts in Korean")
    parser.add_argument("--quick", action="store_true", help="Check the active service, publish and capacity with a short disk summary")
    args = parser.parse_args()
    key_command = args.operation.startswith("key-")
    if (bool(args.output) != (args.operation == "key-backup") or
            bool(args.backup) != (args.operation in ("key-verify", "key-restore")) or
            (args.confirm and args.operation != "key-restore")):
        parser.error("Use --output for key-backup, --backup for key-verify/key-restore, and --confirm only for key-restore.")
    if (bool(args.site_previous) != bool(args.site_candidate) or
            (args.site_previous and (args.operation not in ("update", "rollback", "key-verify") or
             not version_path(args.site_previous) or not version_path(args.site_candidate)))):
        parser.error("--site-previous and --site-candidate require update, rollback or key-verify and two absolute publish paths.")
    if args.korean_prompts and not key_command:
        parser.error("--korean-prompts is for signing key operations.")
    if args.quick and args.operation != "verify":
        parser.error("--quick is for verify.")
    result = run(args, key_command)
    if args.operation in ("check", "install", "update", "verify", "rollback"):
        sys.stdout.flush()
        summary = "dt-setup {} · {}\n".format(args.operation, "성공" if result == 0 else "실패")
        sys.stdout.buffer.write(summary.encode("utf-8"))
        sys.stdout.buffer.flush()
    return result


def run(args, key_command):
    os.umask(0o077)
    os.environ["LC_ALL"] = "C"
    signal.signal(signal.SIGTERM, interrupted)
    signal.signal(signal.SIGINT, interrupted)
    try:
        need(os.getuid() != 0 and os.geteuid() == os.getuid(), "Run as the unprivileged operator.")
        config = config_for(args.config.resolve(strict=True))
        need(OPERATOR.pw_name == config["operatorUser"], "Run as the configured operatorUser.")
        state = read_state()
        if args.operation in ("verify", "admin-request"):
            need(not exists(PENDING), "Recover the pending transaction with install.")
            managed_paths(config, state)
            if args.operation == "verify":
                return 0 if verify(config, state, quick=args.quick) else 1
            else:
                admin_request(config, state, bundle_info(), args.config.resolve().parent)
            return 0
        with contextlib.ExitStack() as stack:
            if args.operation != "check":
                fd = os.open(str(BASE), os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
                stack.callback(os.close, fd)
                try:
                    fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
                except BlockingIOError:
                    raise SetupError("Another dt-setup operation is active.")
                state = read_state()
            pending = exists(PENDING)
            if args.operation == "check":
                need(not pending, "Pending transaction. Run install to recover it.")
                return 0 if check(config, state, bundle_info()) else 1
            bundle = bundle_info() if args.site_previous else None
            site_selection = None
            rollback_recovered = False
            if args.site_previous:
                candidate = str(VERSIONS / ("release-" + bundle[0]))
                site_selection = [args.site_previous, candidate]
                need(candidate == args.site_candidate and candidate != args.site_previous and state,
                     "Site bundle or prior publish differs from approval.")
                if pending:
                    journal = read_control(PENDING)
                    expected_operation = "update" if args.operation == "key-verify" else args.operation
                    need(journal.get("operation") == expected_operation and journal.get("site_selection") == site_selection,
                         "Another transaction is pending. Preserve it and check with the operator.")
                    validate_journal(journal)
                    rollback_recovered = args.operation == "rollback" and state.get("last_tx") == journal["id"]
                if args.operation in ("update", "key-verify"):
                    need(state["active"] == args.site_previous or
                         (state["active"] == candidate and state["history"][-1:] == [args.site_previous]),
                         "Active or prior publish changed after site approval.")
                else:
                    need((state["active"] == candidate and state["history"][-1:] == [args.site_previous]) or
                         (rollback_recovered and state["active"] == args.site_previous),
                         "Active or rollback target changed after site approval.")
            if key_command:
                need(not pending or (args.operation == "key-verify" and site_selection),
                     "Recover the pending transaction with install before handling keys.")
                key_operation(args, config, state, stack, site_selection if pending else None)
                return 0
            if pending:
                need(args.operation == "install" or site_selection, "Run install to recover the pending transaction.")
                need(check(config, state, bundle or bundle_info(), recovery=True), "Preflight failed.")
                recover_pending()
                state = read_state()
                if rollback_recovered:
                    return 0
            if args.operation in ("install", "update"):
                bundle = bundle or bundle_info()
                need(check(config, state, bundle), "Preflight failed.")
                if args.operation == "install":
                    install(config, state, bundle)
                else:
                    update(state, bundle, site_selection)
            else:
                managed_paths(config, state)
                rollback(state, site_selection)
        return 0
    except (Exception, KeyboardInterrupt) as error:
        rc = 130 if isinstance(error, KeyboardInterrupt) else 1
        if isinstance(error, subprocess.CalledProcessError):
            rc = exit_code(error.returncode)
        return report(args.operation, rc, error=error)


if __name__ == "__main__":
    sys.exit(main())
