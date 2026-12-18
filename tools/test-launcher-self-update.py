"""Published portable update proof using a private signed loopback distribution."""

import argparse
import base64
import ctypes
from datetime import datetime
import hashlib
from importlib import import_module
import json
import os
from pathlib import Path
import queue
import shlex
import shutil
import socket
import subprocess
import sys
import tempfile
import time
import threading
import zipfile

from ci_text import configure_console
from evidence_contract import atomic
from fixture_contract import claim, digest
from operator_error_assertions import operator_error
from promotion_fixture_support import promote
from service_fixture_support import read_runtime

configure_console()


def wait_for(check, seconds=60):
    deadline = time.monotonic() + seconds
    while time.monotonic() < deadline:
        result = check()
        if result:
            return result
        time.sleep(.15)
    raise TimeoutError("Fixture did not reach the expected state")


def approve_linux_archive(command, env, cwd, filename):
    import errno
    import pty
    import select

    master, slave = pty.openpty()
    with subprocess.Popen(command, cwd=cwd, env=env, stdin=slave, stdout=slave, stderr=slave) as process:
        os.close(slave)
        output = bytearray()
        answered = False
        try:
            deadline = time.monotonic() + 90
            while time.monotonic() < deadline:
                if not select.select([master], [], [], 1)[0]:
                    continue
                try:
                    data = os.read(master, 8192)
                except OSError as error:
                    if error.errno != errno.EIO:
                        raise
                    break
                if not data:
                    break
                output.extend(data)
                if not answered and b"[y/N]" in output:
                    assert filename.encode("utf-8") in output, output.decode("utf-8", errors="replace")
                    os.write(master, b"y\n")
                    answered = True
            text = output.decode("utf-8", errors="replace").replace("\r\n", "\n")
            assert answered and process.wait(10) == 0, text
            return text
        finally:
            os.close(master)
            if process.poll() is None:
                process.kill()


def window_for(executable, *, main_only=False, title=None):
    from ctypes import wintypes
    user = ctypes.WinDLL("user32", use_last_error=True)
    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel.OpenProcess.restype = wintypes.HANDLE
    kernel.CloseHandle.argtypes = [wintypes.HANDLE]
    kernel.QueryFullProcessImageNameW.argtypes = [
        wintypes.HANDLE, wintypes.DWORD, wintypes.LPWSTR, ctypes.POINTER(wintypes.DWORD)]
    user.IsWindowVisible.argtypes = [wintypes.HWND]
    user.IsWindowEnabled.argtypes = [wintypes.HWND]
    user.GetWindowThreadProcessId.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.DWORD)]
    user.GetWindow.argtypes = [wintypes.HWND, wintypes.UINT]
    user.GetWindow.restype = wintypes.HWND
    user.GetWindowTextW.argtypes = [wintypes.HWND, wintypes.LPWSTR, ctypes.c_int]
    found = []
    callback = ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)

    @callback
    def inspect(window, _):
        if not user.IsWindowVisible(window) or not user.IsWindowEnabled(window):
            return True
        if main_only and user.GetWindow(window, 4):  # GW_OWNER: skip owned dialogs.
            return True
        current_title = ctypes.create_unicode_buffer(512)
        if not user.GetWindowTextW(window, current_title, len(current_title)):
            return True
        if title is not None and current_title.value != title:
            return True
        pid = wintypes.DWORD()
        user.GetWindowThreadProcessId(window, ctypes.byref(pid))
        process = kernel.OpenProcess(0x1000, False, pid.value)
        if process:
            try:
                path = ctypes.create_unicode_buffer(32768)
                size = wintypes.DWORD(len(path))
                if (kernel.QueryFullProcessImageNameW(process, 0, path, ctypes.byref(size))
                        and os.path.normcase(path.value) == os.path.normcase(str(executable))):
                    found.append(window)
            finally:
                kernel.CloseHandle(process)
        return True

    user.EnumWindows(inspect, 0)
    return found[0] if found else None


def close_window(executable, *, main_only=True):
    from ctypes import wintypes
    window = wait_for(lambda: window_for(executable, main_only=main_only))
    user = ctypes.WinDLL("user32", use_last_error=True)
    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    user.GetWindowThreadProcessId.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.DWORD)]
    user.PostMessageW.argtypes = [wintypes.HWND, wintypes.UINT, wintypes.WPARAM, wintypes.LPARAM]
    kernel.OpenProcess.restype = wintypes.HANDLE
    kernel.WaitForSingleObject.argtypes = [wintypes.HANDLE, wintypes.DWORD]
    kernel.CloseHandle.argtypes = [wintypes.HANDLE]
    pid = wintypes.DWORD()
    user.GetWindowThreadProcessId(window, ctypes.byref(pid))
    process = kernel.OpenProcess(0x100000, False, pid.value)
    if not process:
        raise ctypes.WinError(ctypes.get_last_error())
    try:
        if not user.PostMessageW(window, 0x0010, 0, 0):
            raise ctypes.WinError(ctypes.get_last_error())
        if kernel.WaitForSingleObject(process, 15000) != 0:
            raise TimeoutError("The owned launcher window did not exit after closing.")
    finally:
        kernel.CloseHandle(process)


def reserve_windows_pipe(preferences):
    from ctypes import wintypes
    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    session = wintypes.DWORD()
    if not kernel.ProcessIdToSessionId(os.getpid(), ctypes.byref(session)):
        raise ctypes.WinError(ctypes.get_last_error())
    key = f"{str(preferences).upper()}\nGeneral\n{session.value}".encode()
    pipe = r"\\.\pipe\ue-dt-gui-" + hashlib.sha256(key).hexdigest()[:32].upper()
    kernel.CreateNamedPipeW.argtypes = [wintypes.LPCWSTR, wintypes.DWORD, wintypes.DWORD, wintypes.DWORD,
                                        wintypes.DWORD, wintypes.DWORD, wintypes.DWORD, wintypes.LPVOID]
    kernel.CreateNamedPipeW.restype = wintypes.HANDLE
    kernel.CloseHandle.argtypes = [wintypes.HANDLE]
    handle = kernel.CreateNamedPipeW(pipe, 0x80003, 0, 1, 4096, 4096, 0, None)
    if handle == ctypes.c_void_p(-1).value:
        raise ctypes.WinError(ctypes.get_last_error())
    return lambda: kernel.CloseHandle(handle)


def invoke_update_folder_button(pid, automation_id):
    script = """
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$root = [Windows.Automation.AutomationElement]::RootElement
$byProcess = [Windows.Automation.PropertyCondition]::new(
    [Windows.Automation.AutomationElement]::ProcessIdProperty, __PID__)
$byId = [Windows.Automation.PropertyCondition]::new(
    [Windows.Automation.AutomationElement]::AutomationIdProperty, '__AUTOMATION_ID__')
$deadline = [DateTime]::UtcNow.AddSeconds(20)
do {
    foreach ($window in $root.FindAll([Windows.Automation.TreeScope]::Children, $byProcess)) {
        $button = $window.FindFirst([Windows.Automation.TreeScope]::Descendants, $byId)
        if ($null -ne $button -and $button.Current.IsEnabled) {
            $button.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
            exit 0
        }
    }
    Start-Sleep -Milliseconds 150
} while ([DateTime]::UtcNow -lt $deadline)
exit 82
""".replace("__PID__", str(pid)).replace("__AUTOMATION_ID__", automation_id)
    encoded = base64.b64encode(script.encode("utf-16-le")).decode("ascii")
    shell = Path(os.environ["SystemRoot"]) / "System32/WindowsPowerShell/v1.0/powershell.exe"
    result = subprocess.run([shell, "-NoProfile", "-NonInteractive", "-EncodedCommand", encoded],
                            capture_output=True, timeout=35)
    if result.returncode:
        raise RuntimeError(f"Could not invoke the owned launcher's {automation_id} button ({result.returncode})")


def processes_for(executable):
    import psutil
    expected = os.path.normcase(str(executable))
    return [process.pid for process in psutil.process_iter(["exe"])
            if os.path.normcase(process.info["exe"] or "") == expected]


def verify_linux_update_contention(run, launcher, config, version):
    import fcntl

    wrapper = Path(__file__).resolve().parents[1] / "scripts/uedt-linux"
    flags = ("--launcher", launcher, "--config", config)
    update_lock = launcher.parent / "launcher-update-state" / "general.lock"
    with update_lock.open("rb") as held:
        fcntl.flock(held, fcntl.LOCK_EX | fcntl.LOCK_NB)
        overlap = run(sys.executable, wrapper, "update", *flags, expected=5, capture_result=True)
    message = "다른 런처 업데이트가 진행 중입니다. 끝난 뒤 같은 명령을 다시 실행하세요."
    assert message in overlap.stderr.splitlines(), overlap.stderr
    failure_line = overlap.stdout.splitlines()[-1]
    lock_prefix = "FAIL stage=active rc=5 log="
    assert failure_line.startswith(lock_prefix), failure_line
    verification_log = Path(failure_line.removeprefix(lock_prefix)).read_text(encoding="utf-8")
    assert "런처 갱신을 다른 프로세스가 확인 중입니다." in verification_log
    retry = run(sys.executable, wrapper, "update", *flags)
    assert retry.splitlines()[-1].startswith(f"OK active={version} doctor=ok log="), retry
    status_line = run(sys.executable, wrapper, "status", *flags).splitlines()[-1]
    guide = (wrapper.parents[1] / "packaging/company-rollout.md").read_text(encoding="utf-8")
    status_row = next(line for line in guide.splitlines() if line.startswith("| `status` | 등록과"))
    expected_status = status_row.rsplit("|", 2)[1].strip().strip("`").removesuffix("<경로>")
    assert expected_status and status_line.startswith(expected_status), (status_line, status_row)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for arg in ("root", "bootstrap", "package-v2", "server"):
        parser.add_argument("--" + arg, required=True, type=Path)
    parser.add_argument("--old", type=Path)
    parser.add_argument("--package-v3", type=Path)
    parser.add_argument("--legacy-slot-package", type=Path,
                        help="Exercise the approved 1.1.5 bootstrap, a signed 1.1.7 slot, and the 1.2.0 candidate.")
    parser.add_argument("--legacy-bootstrap-sha256", help="SHA-256 of the approved extracted 1.1.5 executable.")
    parser.add_argument("--legacy-ui-evidence", action="store_true",
                        help="Capture the update reminder and result with the legacy proof on the Windows desktop.")
    parser.add_argument("--ci-reject", type=Path, help="Run only the representative gate with a private startup-exit actor.")
    parser.add_argument("--ci-summary", type=Path, help="Write a fixed-field summary for public CI retention.")
    parser.add_argument("--observe-status", action="store_true", help="Assert status from a bootstrap built with update diagnostics.")
    parser.add_argument("--company-portable", action="store_true", help="Verify two company builds on Linux with signed update metadata.")
    parser.add_argument("--site-zip", type=Path, help="Exercise the Linux rollout entry point from the approved portable ZIP.")
    parser.add_argument("--site-windows-zip", type=Path, help="Exercise Windows PowerShell 5.1 after real slot activation.")
    parser.add_argument("--windows-other-commit", type=Path, help="Same-version Windows launcher built from a different commit identity.")
    parser.add_argument("--package-next", type=Path, help="Healthy later package for hardened recovery proof.")
    parser.add_argument("--gui-stall", type=Path, help="Private Windows LauncherUpdateTrialFixture executable.")
    parser.add_argument("--restart-actor", type=Path, help="Private platform LauncherUpdateTrialFixture for rollback cut verification.")
    parser.add_argument("--legacy-gui-stall", action="store_true", help="Reproduce the prior operating receiver collision.")
    parser.add_argument("--windows-recovery", action="store_true",
                        help="Use an approved 1.2.3 bootstrap and 1.2.4/1.2.5 packages to exercise manual recovery.")
    parser.add_argument("--windows-recovery-cli", action="store_true",
                        help="Exercise first-failure recovery from a signed 1.2.4 slot with the approved 1.2.3 bootstrap.")
    args = parser.parse_args()
    if args.legacy_ui_evidence and (os.name != "nt" or not args.legacy_slot_package):
        parser.error("--legacy-ui-evidence requires the Windows legacy slot journey.")
    if args.observe_status and not args.ci_reject:
        parser.error("--observe-status requires the representative proof mode")
    if args.site_zip and not args.company_portable:
        parser.error("--site-zip requires --company-portable")
    if args.site_windows_zip and (os.name != "nt" or not args.ci_reject):
        parser.error("--site-windows-zip requires the Windows representative proof mode")
    if args.windows_other_commit and not args.site_windows_zip:
        parser.error("--windows-other-commit requires --site-windows-zip")
    historical_options = (args.old, args.package_v3, args.package_next, args.gui_stall,
                          args.restart_actor, args.legacy_gui_stall)
    if args.windows_recovery or args.windows_recovery_cli:
        if (os.name != "nt" or args.windows_recovery == args.windows_recovery_cli or
                bool(args.package_v3) != args.windows_recovery or not args.legacy_bootstrap_sha256 or args.ci_reject or
                args.legacy_slot_package or args.company_portable or args.ci_summary or args.old):
            parser.error("Windows recovery requires the historical bootstrap hash and the published package(s).")
    elif args.legacy_slot_package:
        if (args.ci_reject or args.ci_summary or args.company_portable or any(historical_options) or
                not args.legacy_bootstrap_sha256):
            parser.error("The legacy slot journey requires its own proof mode and the approved bootstrap hash.")
    elif args.ci_reject:
        if not args.ci_summary or args.company_portable or any(historical_options):
            parser.error("--ci-reject requires --ci-summary and its own proof mode.")
    elif args.company_portable:
        if os.name == "nt" or args.ci_summary or any(historical_options):
            parser.error("--company-portable uses the Linux portable CLI and its own proof mode.")
    elif args.ci_summary or not args.old or not args.package_v3:
        parser.error("Historical proof requires --old and --package-v3")
    root = args.root.resolve()
    root.mkdir(mode=0o700)
    claim(root)
    windows = os.name == "nt"
    platform = "windows-x64" if windows else "linux-x64"
    suffix = ".exe" if windows else ""
    portable = root / ("Windows2 런처 확인" if args.windows_recovery_cli else "portable 확인 '’" if args.legacy_slot_package else
                       "portable '‘’‛" if windows and args.ci_reject else "portable")
    portable.mkdir()
    launcher = portable / ("UeDtLauncher" + suffix)
    server = args.server.resolve()
    server_config = root / "server.json"
    private = root / "private"
    private.mkdir(mode=0o700)
    prefs = root / "preferences"
    prefs.mkdir()
    initial_preferences = '{"keepInTray":false,"autoApplyLauncherUpdate":false,"hasSeenFirstRunGuide":true}'
    (prefs / "ui-preferences.json").write_text(initial_preferences, encoding="utf-8")
    env = dict(os.environ, UE_DT_AGENT_DATA_ROOT=str(private), UE_DT_UI_PREFERENCES_DIR=str(prefs))
    if args.legacy_gui_stall:
        env["UE_DT_TRIAL_FIXTURE_LEGACY"] = "1"
    launches = []

    def run(binary, *values, expected=0, capture_result=False, directory=portable, process_env=None):
        result = subprocess.run([str(binary), *map(str, values)], cwd=directory, env=env if process_env is None else process_env,
                                stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                                timeout=90, encoding="utf-8")
        if result.returncode != expected:
            raise RuntimeError(f"Fixture command failed ({values[0]}): {result.stderr} {result.stdout}")
        return result if capture_result else result.stdout

    def serve(*values):
        return run(server, *values, "--config", server_config)

    def build():
        return json.loads(run(launcher, "--build-info"))["version"]

    def write(file, value):
        file.write_text(json.dumps(value), encoding="utf-8")

    def hash_files(paths):
        return {str(path): hashlib.sha256(path.read_bytes()).hexdigest() for path in paths if path.is_file()}

    def verify_crash_log_root(executable, registration, launcher_root, label):
        extract = root / ("cleanup-extract-" + label)
        extract.mkdir()
        isolated = dict(env, DOTNET_BUNDLE_EXTRACT_BASE_DIR=str(extract))
        run(executable, "--version", process_env=isolated)
        assembly, = extract.rglob("UeDtLauncher.dll")
        logs = launcher_root / "logs"
        logs.mkdir(exist_ok=True)
        extracted_logs = assembly.parent / "logs"
        extracted_logs.mkdir()

        def fixture(path, contents, old=False):
            with path.open("xb") as file:
                file.write(contents)
            if old:
                stamp = time.time() - 30 * 86400
                os.utime(path, (stamp, stamp))
            return path

        older = [fixture(logs / f"crash-20000101-120000-{pid}.json", b"old crash\n", old=True) for pid in (541, 542)]
        protected = [fixture(extracted_logs / "crash-20000101-120000-543.json", b"extraction crash\n", old=True),
                     fixture(extracted_logs / "crash-20000101-120000-544.json", b"extraction crash\n", old=True),
                     fixture(logs / "crash-20000101-120001-545.json", b"recent crash\n"),
                     fixture(logs / (time.strftime("launcher-%Y%m%d") + "-44.log"), b"today's log\n", old=True),
                     fixture(logs / "state.json", b"protected state\n", old=True),
                     fixture(logs / "install-journal.json", b"protected journal\n", old=True),
                     fixture(logs / "UE.log", b"protected user log\n", old=True), registration]
        before = hash_files(protected + older)
        args = ("log", "clean", "--config", registration, "--keep", "1")
        preview = run(executable, *args, expected=2, capture_result=True, process_env=isolated)
        assert f"{logs} · 2개" in preview.stderr and "삭제 예정 2개" in preview.stderr, preview
        assert str(extracted_logs) not in preview.stderr and hash_files(protected + older) == before
        applied = run(executable, *args, "--yes", process_env=isolated)
        assert applied.startswith("OK removed=2 ") and all(not file.exists() for file in older), applied
        assert hash_files(protected) == {str(file): before[str(file)] for file in protected}
        print(f"PASS {platform} {label} crash cleanup uses the launcher root and preserves today's and extracted logs")

    def verify_crash_log_link(active):
        separate = root / "cleanup-linked-registration"
        separate.mkdir()
        registration = separate / config.name
        shutil.copyfile(config, registration)
        launcher_root = root / "cleanup-linked-launcher"
        launcher_root.mkdir()
        executable = launcher_root / launcher.name
        shutil.copy2(active, executable)
        outside = root / "cleanup-external-launcher"
        slot_dir = outside / "launcher-versions" / ("1.2.0-" + "a" * 64)
        target = slot_dir / "logs"
        target.mkdir(parents=True)
        (slot_dir / "launcher-build.json").write_text("{}", encoding="ascii")
        redirected = outside / "logs"
        redirected.mkdir()
        files = [registration]
        for folder in (target, redirected):
            for index in (651, 652):
                file = folder / f"crash-20000101-120000-{index}.json"
                file.write_bytes(b"outside launcher crash\n")
                timestamp = time.time() - 30 * 86400
                os.utime(file, (timestamp, timestamp))
                files.append(file)
        before = hash_files(files)
        link = launcher_root / "logs"
        if windows:
            subprocess.run(["cmd.exe", "/d", "/c", "mklink", "/J", str(link), str(target)], check=True, capture_output=True)
        else:
            link.symlink_to(target, target_is_directory=True)
        try:
            for values in ((), ("--yes",)):
                result = run(executable, "log", "clean", "--config", registration, "--keep", 1, *values, capture_result=True)
                assert result.stdout.startswith("OK removed=0 ") and "삭제 예정 0개" in result.stderr, result
                assert str(redirected) not in result.stderr and hash_files(files) == before
        finally:
            if windows:
                link.rmdir()
            else:
                link.unlink()
        print(f"PASS {platform} linked crash folder contributes zero external candidates and preserves all hashes")

    def verify_windows_tray_crash_cleanup(active):
        logs = portable / "logs"
        files = []
        past = time.time() - 30 * 86400
        for index in range(21):
            file = logs / f"crash-20000101-120000-{700 + index}.json"
            file.write_bytes(b"tray crash fixture\n")
            os.utime(file, (past + index, past + index))
            files.append(file)
        recent = logs / "crash-20000101-120001-545.json"
        assert recent.is_file()
        confirmation = state_file.parent / (state()["acceptedAttempt"] + ".confirmed")
        proof = args.ci_reject.resolve()
        preserved = [*files, recent, config, confirmation]
        before = hash_files(preserved)

        saved = confirmation.with_suffix(".tray-unconfirmed")
        confirmation.rename(saved)
        try:
            run(proof, "--tray-log-clean", active, config, "unconfirmed", confirmation)
        finally:
            saved.rename(confirmation)
        assert hash_files(preserved) == before
        print("PASS Windows tray preview refuses an unconfirmed slot")
        run(proof, "--tray-log-clean", active, config, "stale", confirmation)
        assert hash_files(preserved) == before
        print("PASS Windows tray refresh rejects a slot that lost confirmation")
        run(proof, "--tray-log-clean", active, config, "confirmed", confirmation)
        for file in files[:2]:
            assert not file.exists()
            del before[str(file)]
        assert hash_files(preserved) == before
        print("PASS Windows tray previews and cleans two old crashes from the confirmed slot's launcher root")

    baseline_executable = args.bootstrap.resolve()
    if args.legacy_slot_package and digest(baseline_executable) != args.legacy_bootstrap_sha256:
        parser.error("The supplied legacy bootstrap does not match the approved release executable.")
    shutil.copy2(args.old.resolve() if args.old else baseline_executable, launcher)
    if args.ci_reject:
        # The temp directory already exists and inherits its ACL, like the user's
        # normal Windows temp directory. The reporter must create its own private location.
        reports = root / "diagnostic-temp"
        reports.mkdir()
        diagnostic_env = dict(env, TEMP=str(reports), TMP=str(reports), TMPDIR=str(reports),
                              UE_DT_OUTPUT_ENCODING="utf-8")
        for executable in (launcher, server):
            failed = subprocess.run([str(executable), "log", "clean", "--keep", "0"], cwd=portable,
                                    env=diagnostic_env, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                                    timeout=30, encoding="utf-8")
            assert failed.returncode == 1 and not failed.stdout, failed
            log = operator_error(failed.stderr, "log-clean", 1)
            assert reports in log.parents and "log clean --config" in log.read_text(encoding="utf-8"), log
    old = build()
    if args.old and not old.split("+", 1)[-1].startswith("ee3ec99"):
        raise ValueError("Migration requires an ee3ec99 publish.")
    with socket.socket() as reservation:
        reservation.bind(("127.0.0.1", 0))
        port = reservation.getsockname()[1]
    origin = f"http://127.0.0.1:{port}"
    (root / "server").mkdir()
    write(server_config, {"root": str(root / "server"), "publicUrl": origin, "listenUrl": origin,
                          "signingKeyPath": str(root / "release.pem"), "policyPath": str(root / "policy.json"),
                          "authenticationMode": "request-signature-v1", "httpUploads": {"enabled": True}})
    clients = [{"id": "portable", "addresses": ["127.0.0.1/32"],
        "uploadGrants": ["upload:ue-dt-launcher:prod:stable"],
        "grants": [{"projectId": project, "environment": "prod", "channel": "stable"}
                   for project in ("demo", "ue-dt-launcher")]}]
    if args.site_windows_zip:
        clients.append({"id": "fresh-base", "addresses": ["127.0.0.1/32"],
                        "grants": [{"projectId": "demo", "environment": "prod", "channel": "stable"}]})
    write(root / "policy.json", {"clients": clients})
    run(launcher, "generate-signing-key", "--private-key", root / "release.pem", "--public-key", root / "release-public.pem")
    run(launcher, "credential", "keygen", "--name", "device", "--key-id", "device-key",
        "--public-out", root / "device.json", "--storage", "portable")
    serve("client-key", "add", "--client", "portable", "--public-key", root / "device.json")
    if args.site_windows_zip:
        run(launcher, "credential", "keygen", "--name", "fresh-device", "--key-id", "fresh-device-key",
            "--public-out", root / "fresh-device.json", "--storage", "portable")
        serve("client-key", "add", "--client", "fresh-base", "--public-key", root / "fresh-device.json")
    config = portable / "launcher.config.json"
    run(launcher, "sample-config", "--server-url", origin, "--project-id", "demo", "--platform", platform,
        "--deployment-mode", "portable", "--credential-name", "device", "--public-key", root / "release-public.pem",
        "--output", config)

    def publish(project, version, incoming):
        job = json.loads(serve("ingest", incoming))
        assert job["state"] == "pending"
        serve("approve", job["id"])
        promote(lambda *values: run(server, *values), server_config, project, version, platform)

    incoming = root / "server" / "incoming"
    demo = incoming / "demo"
    demo.mkdir(parents=True)
    package = demo / "demo.zip"
    entry = "game.exe" if windows else "game"
    with zipfile.ZipFile(package, "x") as archive:
        archive.writestr(entry, "Synthetic payload. The fixture never executes this file.")
    run(launcher, "release-metadata", "--zip", package, "--project-id", "demo", "--version", "1.0.0",
        "--platform", platform, "--entry-point", entry, "--output", demo / "release.json")
    publish("demo", "1.0.0", demo)

    def package_fields(package_dir):
        return json.loads((package_dir / "release.json").read_text(encoding="utf-8"))

    def publish_http(package_dir):
        fields = package_fields(package_dir)
        version = fields["version"]
        output = run(launcher, "publish-package", "--source", package_dir / fields["packageFile"],
                     "--project-id", "ue-dt-launcher", "--version", version, "--platform", platform,
                     "--entry-point", launcher.name, "--executable-paths", "UeDtLauncher.Developer" + suffix,
                     "--config", config)
        receipt = json.loads(output[output.index("{"):])
        assert receipt["state"] == "submitted" and receipt["intakeState"] == "pending"
        return version, receipt["id"]

    def approve_http(version, upload):
        folder = str(incoming / ("http-" + upload))
        jobs = json.loads(serve("list"))
        job, = [item for item in jobs if item["source"] == folder]
        assert job["state"] == "pending"
        serve("approve", job["id"])
        promote(lambda *values: run(server, *values), server_config, "ue-dt-launcher", version, platform)

    def publish_ftp(package_dir, folder=None):
        version = package_fields(package_dir)["version"]
        drop = root / "server" / "ftp-inbox" / (folder or package_dir.name)
        shutil.copytree(package_dir, drop)
        output = serve("release", "intake-ftp", "--source", drop)
        receipt = json.loads(output[output.index("{"):])
        assert receipt["state"] == "pending" and receipt["originalRemoved"] and not drop.exists()
        serve("approve", receipt["jobId"])
        promote(lambda *values: run(server, *values), server_config, "ue-dt-launcher", version, platform)
        return version

    log = (root / "server.log").open("wb")
    def start_server():
        return subprocess.Popen([str(server), "serve", "--config", str(server_config)], env=env, stdout=log, stderr=log)

    def stop_server(process):
        if process.poll() is None:
            process.terminate()
            process.wait(15)

    service = start_server()
    versions = portable / "launcher-versions"
    state_file = portable / "launcher-update-state" / "general.json"

    def server_ready():
        try:
            with socket.create_connection(("127.0.0.1", port), timeout=1):
                return True
        except OSError:
            return False

    def state():
        # Poll without blocking Windows from atomically replacing the snapshot.
        try:
            return read_runtime(state_file)
        except FileNotFoundError:
            return {}

    def start():
        if windows:
            launches.append(subprocess.Popen([str(launcher), "gui"], cwd=portable, env=env))
            return None
        else:
            return run(launcher, "run", "--no-launch", capture_result=True)

    def update_diagnostic(binary, *, online=False):
        mode = "--online" if online else "--summary"
        result = json.loads(run(binary, "doctor", mode, "--config", config, "--format", "json"))
        update = result["launcherUpdate"]
        return update["result"] if update["checkedUtc"] and update["result"] == update["reason"] else None

    def run_windows_powershell(script, variables=None):
        encoded = base64.b64encode(script.encode("utf-16-le")).decode("ascii")
        shell = Path(os.environ["SystemRoot"]) / "System32/WindowsPowerShell/v1.0/powershell.exe"
        startup = subprocess.STARTUPINFO()
        startup.dwFlags |= subprocess.STARTF_USESHOWWINDOW
        startup.wShowWindow = subprocess.SW_HIDE
        return subprocess.run([shell, "-NoProfile", "-NonInteractive", "-EncodedCommand", encoded],
                              cwd=portable, env=dict(env, **(variables or {})),
                              capture_output=True, timeout=90, startupinfo=startup,
                              creationflags=subprocess.CREATE_NEW_CONSOLE)

    def verify_copied_doctor_command(active):
        # Use the production command builder and copy routine with a private headless clipboard.
        output = run(args.ci_reject.resolve(), "--copy-update-doctor-command", active, config, capture_result=True)
        assert output.stdout, "The clipboard fixture produced no decodable UTF-8 command."
        command = output.stdout.strip()
        assert command, "The clipboard fixture produced an empty command."
        result = run_windows_powershell(
            "$ErrorActionPreference = 'Stop'\n"
            "if ($PSVersionTable.PSVersion.Major -ne 5 -or $PSVersionTable.PSVersion.Minor -ne 1) { exit 91 }\n"
            "[Console]::OutputEncoding = [Text.Encoding]::GetEncoding(949)\n"
            f"{command}\n"
            "if ([Console]::OutputEncoding.CodePage -ne 949) { exit 92 }\n"
            "exit $LASTEXITCODE\n"
        )
        report = result.stdout.decode("cp949", errors="replace")
        if result.returncode != 0 or "런처 업데이트 · " not in report or " · up-to-date · up-to-date" not in report:
            raise RuntimeError(f"Copied doctor command failed in PowerShell 5.1 CP949 ({result.returncode}): "
                               f"{report} {result.stderr.decode('cp949', errors='replace')}")

    def verify_windows_site(version, expected_commit):
        directory = root / "approved ZIP 확인 '’"
        directory.mkdir()
        with zipfile.ZipFile(args.site_windows_zip) as archive:
            for name in ("uedt-update.ps1", "UeDtLauncher.exe"):
                (directory / name).write_bytes(archive.read(name))
        script = (
            "if ($PSVersionTable.PSVersion.Major -ne 5 -or $PSVersionTable.PSVersion.Minor -ne 1) { exit 91 }\n"
            "[Console]::OutputEncoding = [Text.Encoding]::UTF8\n"
            "$ProgressPreference = 'SilentlyContinue'\n"
            "Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass -Force\n"
            "$account = [Security.Principal.WindowsIdentity]::GetCurrent().Name\n"
            "& $env:UEDT_FIXTURE_SCRIPT -Account $account -Launcher $env:UEDT_FIXTURE_LAUNCHER "
            "-Config $env:UEDT_FIXTURE_CONFIG -Version $env:UEDT_FIXTURE_VERSION -Commit $env:UEDT_FIXTURE_COMMIT\n"
            "exit $LASTEXITCODE\n"
        )
        inputs = dict(UEDT_FIXTURE_SCRIPT=str(directory / "uedt-update.ps1"), UEDT_FIXTURE_LAUNCHER=str(launcher),
                      UEDT_FIXTURE_CONFIG=str(config), UEDT_FIXTURE_VERSION=version)
        for sha, rc in ((expected_commit, 0), ("0" * 40, 2)):
            result = run_windows_powershell(script, dict(inputs, UEDT_FIXTURE_COMMIT=sha))
            lines = result.stdout.decode("utf-8-sig", errors="replace").splitlines()
            assert result.returncode == rc, (result.returncode, lines, result.stderr)
            if rc:
                assert not lines, lines
                assert operator_error(result.stderr, "verify", rc).name == "verify.log.share.log"
            else:
                assert not result.stderr and len(lines) == 1 and lines[0].startswith(
                    "OK active=" + version + " doctor=ok log="), (lines, result.stderr)

        blocked = root / "acl fixture"
        blocked.mkdir()
        shutil.copyfile(launcher, blocked / launcher.name)
        # The updater rejects a write grant to the built-in Users group, including in an elevated CI session.
        users = "*S-1-5-32-545"
        subprocess.run(["icacls.exe", str(blocked), "/grant", users + ":(WD,AD)"], capture_output=True, check=True)
        try:
            result = run_windows_powershell(script, dict(inputs, UEDT_FIXTURE_COMMIT=expected_commit,
                                                        UEDT_FIXTURE_LAUNCHER=str(blocked / launcher.name)))
            lines = result.stdout.decode("utf-8-sig", errors="replace").splitlines()
            assert result.returncode == 4 and not lines, (result.returncode, lines, result.stderr)
            assert operator_error(result.stderr, "acl", 4).name == "verify.log.share.log"
            assert b"prepare-launcher-folder.ps1" in result.stderr
        finally:
            subprocess.run(["icacls.exe", str(blocked), "/remove:g", users], capture_output=True, check=True)
        print("PASS Windows PowerShell 5.1 rollout, online doctor, native rc=2 and ACL guidance")

    def slot(version):
        return next(versions.glob(version + "-*")) / launcher.name

    def prepare_stall(version, commit):
        stall_dir = root / ("stall-" + version)
        stall_dir.mkdir()
        stall_zip = stall_dir / "stall.zip"
        stall_pid = stall_dir / "trial-pid"
        info = version + "+" + commit
        with zipfile.ZipFile(stall_zip, "x") as archive:
            for edition, name in (("General", launcher.name), ("Developer", "UeDtLauncher.Developer")):
                build_json = json.dumps(dict(version=info, edition=edition, platform=platform))
                archive.writestr(name,
                    '#!/bin/sh\nfor arg in "$@"; do\n'
                    '  if [ "$arg" = --build-info ]; then\n'
                    f"    printf '%s\\n' {shlex.quote(build_json)}; exit 0\n"
                    '  fi\ndone\n'
                    f'printf "%s" "$$" > {shlex.quote(str(stall_pid))}\n'
                    'sleep 75\n')
            archive.writestr("launcher-build.json",
                json.dumps(dict(version=version, commit=commit, general=info, developer=info)))
        run(launcher, "release-metadata", "--zip", stall_zip, "--project-id", "ue-dt-launcher",
            "--version", version, "--platform", platform, "--entry-point", launcher.name,
            "--executable-paths", "UeDtLauncher.Developer", "--output", stall_dir / "release.json")
        return stall_dir, stall_pid

    def gate_cycle(pending, expected, running):
        result = start()
        wait_for(lambda: (state().get("pending") or {}).get("version") == pending)
        assert build() == expected
        if args.observe_status:
            wait_for(lambda: update_diagnostic(launcher) == "ready")
            if not windows:
                assert "런처 업데이트 준비됨" in result.stderr
        if windows:
            wait_for(lambda: window_for(running))
            if args.observe_status:
                assert update_diagnostic(launcher, online=True) == "ready"
                assert window_for(running)
            close_window(running)
            assert launches[-1].wait(15) == 0
        if args.observe_status:
            assert update_diagnostic(launcher, online=True) == "ready"

    def gate_activate(active_version, rejected=None):
        def observed(snapshot):
            return {
                "activeMatches": (snapshot.get("active") or {}).get("version") == active_version,
                "pendingCleared": snapshot.get("pending") is None,
                "rejectionRecorded": rejected is None or any(
                    failure["slot"]["version"] == rejected for failure in snapshot.get("failures") or ()),
            }

        result = start()
        try:
            wait_for(lambda: all(observed(state()).values()))
        except TimeoutError as error:
            snapshot = state()
            witness = dict(observed(snapshot), trialRecorded=snapshot.get("trial") is not None,
                           rejectionProcessStarted=(prefs / "ci-trial-started").is_file())
            raise TimeoutError(f"Self-update activation gate did not settle: {json.dumps(witness)}") from error
        active = slot(active_version)
        if rejected is None:
            # A released bootstrap can still be 1.1.1 after activating this slot.
            # Issue the same direct active-executable query as the GUI's copied command.
            wait_for(lambda: update_diagnostic(active) == "up-to-date")
        if windows:
            if rejected is None:
                wait_for(lambda: window_for(active))
                assert update_diagnostic(active, online=True) == "up-to-date"
                verify_copied_doctor_command(active)
                wait_for(lambda: window_for(active, title="업데이트 확인"))
                assert window_for(active, main_only=True)
            close_window(active)
            assert launches[-1].wait(15) == 0
        if rejected is None:
            assert update_diagnostic(active, online=True) == "up-to-date"
            report = run(active, "doctor", "--online", "--config", config, "--format", "text")
            assert "런처 업데이트 · " in report and " · up-to-date · up-to-date" in report
            if windows:
                verify_copied_doctor_command(active)
            if args.observe_status and not windows:
                assert f"런처 {active_version} 업데이트 적용됨" in result.stderr
        confirmed = state()
        assert confirmed["acceptedAttempt"] and confirmed["trial"] is None
        assert build().split("+", 1)[0] == active_version
        return confirmed

    def windows_recovery():
        from ctypes import wintypes
        import psutil

        assert digest(launcher) == args.legacy_bootstrap_sha256 and old.split("+", 1)[0] == "1.2.3"
        key_files = [launcher, config, *private.rglob("*.keycred"), *(portable / "app").rglob("*")]
        before = hash_files(key_files)

        def replace_recommendation(package_dir, version):
            nonlocal service
            stop_server(service)
            assert publish_ftp(package_dir.resolve(), f"recovery-{version}") == version
            service = start_server()
            wait_for(server_ready)

        def stage_and_close(version, executable):
            start()
            wait_for(lambda: window_for(executable, main_only=True))
            wait_for(lambda: (state().get("pending") or {}).get("version") == version)
            close_window(executable, main_only=True)
            assert launches[-1].wait(15) == 0
            wait_for(lambda: not processes_for(executable))

        def activate_with_receiver_collision(version, fallback):
            release = reserve_windows_pipe(prefs)
            try:
                start()
                wait_for(lambda: any(failure["slot"]["version"] == version for failure in state().get("failures") or ()))
            finally:
                release()
            wait_for(lambda: launches[-1].poll() is not None or window_for(fallback, main_only=True), seconds=25)
            if window_for(fallback, main_only=True):
                close_window(fallback, main_only=True)
            launches[-1].wait(25)

        def active_pid(executable):
            window = wait_for(lambda: window_for(executable, main_only=True))
            pid = wintypes.DWORD()
            ctypes.WinDLL("user32").GetWindowThreadProcessId(wintypes.HWND(window), ctypes.byref(pid))
            return pid.value

        replace_recommendation(args.package_v2, "1.2.4")
        stage_and_close("1.2.4", launcher)
        activate_with_receiver_collision("1.2.4", launcher)
        first_failure = state()
        assert first_failure["active"] is None and first_failure["pending"] is None
        start()
        wait_for(lambda: window_for(launcher, main_only=True))
        close_window(launcher, main_only=True)
        assert launches[-1].wait(15) == 0
        assert state()["pending"] is None and state()["failures"] == first_failure["failures"]

        # The separately rehearsed guide clears just this one legacy failure. This
        # fixture uses the same state change to activate 1.2.4 before exercising the UI.
        write(state_file, dict(first_failure, failures=[]))
        stage_and_close("1.2.4", launcher)
        start()
        active = slot("1.2.4")
        wait_for(lambda: window_for(active, main_only=True))
        wait_for(lambda: (state().get("active") or {}).get("version") == "1.2.4")
        close_window(active, main_only=True)
        assert launches[-1].wait(15) == 0
        wait_for(lambda: not processes_for(active))

        replace_recommendation(args.package_v3, "1.2.5")
        stage_and_close("1.2.5", active)
        activate_with_receiver_collision("1.2.5", active)
        retained = state()
        assert retained["active"]["version"] == "1.2.4" and retained["pending"] is None
        slot_hashes = hash_files(active.parent.iterdir())
        start()
        pid = active_pid(active)
        prior_process = psutil.Process(pid)
        invoke_update_folder_button(pid, "launcher-update-check")
        invoke_update_folder_button(pid, "launcher-recovery-rollback")
        rolled_back = wait_for(lambda: state() if state().get("recovery") else None)
        assert rolled_back["pending"] is None and rolled_back["trial"] is None
        assert (rolled_back["active"], rolled_back["previous"], rolled_back["acceptedAttempt"]) == (
            retained["active"], retained["previous"], retained["acceptedAttempt"])
        assert hash_files(active.parent.iterdir()) == slot_hashes
        invoke_update_folder_button(pid, "launcher-recovery-apply")
        next_slot = slot("1.2.5")
        next_pid = active_pid(next_slot)
        assert not prior_process.is_running()
        accepted = wait_for(lambda: state() if (state().get("active") or {}).get("version") == "1.2.5" else None)
        assert accepted["previous"] == retained["active"]
        assert accepted["pending"] is None and accepted["trial"] is None and accepted["recovery"] is None
        assert (state_file.parent / (accepted["acceptedAttempt"] + ".window")).is_file()
        assert hash_files(key_files) == before and hash_files(active.parent.iterdir()) == slot_hashes
        close_window(next_slot, main_only=True)
        wait_for(lambda: not psutil.pid_exists(next_pid))
        print("PASS historical bootstrap, first failure blocked, manual rollback, verified active-slot restart and old GUI exit")

    def windows_recovery_cli(protected):
        from ctypes import wintypes

        assert digest(launcher) == args.legacy_bootstrap_sha256 and old.split("+", 1)[0] == "1.2.3"
        stop_server(service)
        assert publish_ftp(args.package_v2.resolve(), "recovery-1.2.4") == "1.2.4"
        release = root / "server/releases/ue-dt-launcher/prod/stable/1.2.4" / platform
        manifest = release / "manifest.json"
        candidate = dict(version="1.2.4", origin=origin, manifestHash=digest(manifest))
        directory = versions / ("1.2.4-" + candidate["manifestHash"])
        shutil.copytree(release / "files", directory)
        shutil.copyfile(manifest, directory / "manifest.json")
        shutil.copyfile(release / "manifest.json.sig", directory / "manifest.sig")
        executable = directory / launcher.name
        state_file.parent.mkdir(exist_ok=True)
        other_profile = state_file.with_name("developer.json")
        write(other_profile, dict(schema=1))
        other_failure = dict(slot=dict(candidate, version="1.2.6"), reason="payload-verification")
        # A different origin keeps this record unrelated to the selected registration.
        other_failure["slot"]["origin"] = "https://other.example"
        failure = dict(slot=candidate, reason="startup-verification-failed")
        original = dict(schema=1, active=None, previous=None, pending=None, trial=None, failures=[failure, other_failure])
        write(state_file, original)
        original_bytes = state_file.read_bytes()
        stay = [launcher, other_profile, *directory.iterdir(), *protected]
        before = hash_files(stay)

        def attempt(action, expected=0, *options):
            return run(executable, "launcher-update", action, *options, expected=expected)

        def refusals_leave_snapshot(expected_bytes):
            assert state_file.read_bytes() == expected_bytes
            assert not list(state_file.parent.glob("*.undo.bak"))
            assert not list(state_file.parent.glob("*.tmp"))
            assert hash_files(stay) == before

        assert "되돌릴 수 있습니다" in attempt("status")
        refusals_leave_snapshot(original_bytes)
        kernel = ctypes.WinDLL("kernel32", use_last_error=True)
        kernel.CreateFileW.argtypes = [wintypes.LPCWSTR, wintypes.DWORD, wintypes.DWORD, wintypes.LPVOID,
                                      wintypes.DWORD, wintypes.DWORD, wintypes.HANDLE]
        kernel.CreateFileW.restype = wintypes.HANDLE
        kernel.CloseHandle.argtypes = [wintypes.HANDLE]
        for locked in ("general.lock", "general.session.lock", "developer.session.lock"):
            handle = kernel.CreateFileW(str(state_file.with_name(locked)), 0xc0000000, 0, None, 4, 0, None)
            if handle == ctypes.c_void_p(-1).value:
                raise ctypes.WinError(ctypes.get_last_error())
            try:
                assert "진행 중" in attempt("undo", 1)
                refusals_leave_snapshot(original_bytes)
            finally:
                kernel.CloseHandle(handle)

        invalid_states = [json.dumps(dict(original, failures=failures)).encode() for failures in
                          (failure, [dict(failure, slot=dict(candidate, manifestHash="bad"))],
                           [dict(failure, slot=dict(candidate, origin="https://other.example"))])]
        invalid_states += [json.dumps({key: value for key, value in original.items() if key != "schema"}).encode(),
                           original_bytes.replace(b'"schema": 1', b'"schema": 1, "Schema": 0')]
        for invalid in invalid_states:
            state_file.write_bytes(invalid)
            assert "관리자" in attempt("undo", 1)
            refusals_leave_snapshot(invalid)

        state_file.write_bytes(original_bytes)
        # The expected digest comes from the approved candidate package, independently of the installed slot.
        package_dir = args.package_v2.resolve()
        with zipfile.ZipFile(package_dir / package_fields(package_dir)["packageFile"]) as archive:
            approved_executable = hashlib.sha256(archive.read(launcher.name)).hexdigest()
        guide = r"""$h='@GENERAL_EXE_SHA256@';$a='launcher-update'
$s=@(ls .\launcher-versions -Dir -Filter '1.2.4-*' -EA 0);$p="$($s[0].FullName)\UeDtLauncher.exe"
if($s.Count-eq 1-and(Get-FileHash -L $p -EA:0).Hash-eq$h){&$p --powershell $a undo|oh}else{'관리자 문의'}"""

        def guarded_undo(expected_digest):
            command = guide.replace("@GENERAL_EXE_SHA256@", expected_digest)
            assert len(command.splitlines()) == 3 and max(map(len, command.splitlines())) <= 100
            return run_windows_powershell("[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)\n" +
                                          command + "\nexit $LASTEXITCODE\n")

        def assert_stopped(result):
            assert result.stdout.decode("utf-8-sig").strip() == "관리자 문의", (result.returncode, result.stdout, result.stderr)
            refusals_leave_snapshot(original_bytes)

        # A valid executable with a different expected digest would clear the failure if the guard ran it.
        assert approved_executable == digest(executable) and approved_executable != "0" * 64
        assert_stopped(guarded_undo("0" * 64))
        handle = kernel.CreateFileW(str(executable), 0x80000000, 0, None, 3, 0, None)
        if handle == ctypes.c_void_p(-1).value:
            raise ctypes.WinError(ctypes.get_last_error())
        try:
            unreadable = guarded_undo(approved_executable)
        finally:
            kernel.CloseHandle(handle)
        assert_stopped(unreadable)
        ambiguous = versions / "1.2.4-ambiguous"
        ambiguous.mkdir()
        try:
            assert_stopped(guarded_undo(approved_executable))
        finally:
            ambiguous.rmdir()
        result = guarded_undo(approved_executable)
        assert result.returncode == 0 and b".undo.bak" in result.stdout, (result.returncode, result.stdout, result.stderr)
        backup, = state_file.parent.glob("*.undo.bak")
        assert backup.read_bytes() == original_bytes
        final = state_file.read_bytes()
        assert not final.startswith(b"\xef\xbb\xbf") and state()["failures"] == [dict(other_failure, attempt=None)]
        assert "없습니다" in attempt("undo", 1, "--config", config)
        assert state_file.read_bytes() == final and list(state_file.parent.glob("*.undo.bak")) == [backup]
        assert hash_files(stay) == before
        write(root / "legacy-recovery-cli-proof.json", dict(bootstrap=old, before=hashlib.sha256(original_bytes).hexdigest(),
            backup=digest(backup), after=digest(state_file), protectedFiles=len(before), hashes=before,
            approvedGeneralSha256=approved_executable, shellGuards=["digest-mismatch", "unreadable", "ambiguous"]))
        print("PASS real 1.2.3 bootstrap, signed 1.2.4 CLI, PS 5.1 pre-execution SHA-256 guard, rollback, backup and no-op refusals")

    def legacy_slot_journey():
        baseline_sha = digest(launcher)
        first_package = args.legacy_slot_package.resolve()
        second_package = args.package_v2.resolve()
        assert old.startswith("1.1.5+") and package_fields(first_package)["version"] == "1.1.7"
        assert package_fields(second_package)["version"] == "1.2.0"
        with zipfile.ZipFile(second_package / package_fields(second_package)["packageFile"]) as archive:
            commit = json.loads(archive.read("launcher-build.json"))["commit"]
            hashes = {name: hashlib.sha256(archive.read(name)).hexdigest()
                      for name in (launcher.name, "UeDtLauncher.Developer" + suffix)}

        def activate(version):
            start()
            wait_for(lambda: (state().get("active") or {}).get("version") == version and
                     state().get("pending") is None and state().get("trial") is None)
            assert state()["acceptedAttempt"]
            active = slot(version)
            if windows:
                close_window(active, main_only=True)
                assert launches[-1].wait(15) == 0
            return active

        nonlocal service
        stop_server(service)
        assert publish_ftp(first_package) == "1.1.7"
        service = start_server()
        wait_for(server_ready)
        gate_cycle("1.1.7", old, launcher)
        previous = activate("1.1.7")
        assert build().startswith("1.1.7+") and digest(launcher) == baseline_sha
        if not windows:
            unknown = run(launcher, "--active-launcher-path", "--config", config, expected=1, capture_result=True)
            assert not unknown.stdout and "Unknown command." in unknown.stderr
        stop_server(service)
        assert publish_ftp(second_package) == "1.2.0"
        service = start_server()
        wait_for(server_ready)

        if windows:
            gate_cycle("1.2.0", build(), previous)
            active = activate("1.2.0")
            verify_crash_log_root(active, config, portable, "legacy-active")
            ps = (
                "$active = $env:UEDT_FIXTURE_ACTIVE; $version = '1.2.0'; "
                "$commit = $env:UEDT_FIXTURE_COMMIT; $config = $env:UEDT_FIXTURE_CONFIG\n"
                "[Console]::OutputEncoding = [Text.Encoding]::GetEncoding(949)\n"
                "& $active --powershell update-check --expect $version --commit $commit --config $config | "
                "ForEach-Object { ConvertFrom-Json $_ | ConvertTo-Json -Compress }\n"
                "$rc = $LASTEXITCODE; if ([Console]::OutputEncoding.CodePage -ne 949) { exit 92 }; exit $rc"
            )
            inputs = dict(UEDT_FIXTURE_ACTIVE=str(active), UEDT_FIXTURE_COMMIT=commit, UEDT_FIXTURE_CONFIG=str(config))
            checked = run_windows_powershell(ps, inputs)
            assert checked.returncode == 0, (checked.returncode, checked.stdout, checked.stderr)
            report = json.loads(checked.stdout.decode("cp949"))
            assert report["rc"] == 0 and report["slot"] == "verified" and report["doctor"] == "ok"
            assert report["build"] == "1.2.0+" + commit and report["supportId"] in report["log"]
            assert Path(report["log"]).is_file()
            bad = run_windows_powershell(ps, dict(inputs, UEDT_FIXTURE_COMMIT="0" * 40))
            assert bad.returncode == 2 and json.loads(bad.stdout.decode("cp949"))["stage"] == "input", bad
            link = config.with_suffix(".alias.json")
            os.link(config, link)
            try:
                bad = run_windows_powershell(ps, inputs)
                assert bad.returncode == 4 and json.loads(bad.stdout.decode("cp949"))["stage"] == "path", bad
            finally:
                link.unlink()
            if args.legacy_ui_evidence:
                verify_update_check_window(active)
        else:
            blocks = import_module("rollout-guide-blocks")
            guard = blocks.read_values("linux", "1.2.0", commit, "values")

            def paste(block, base=launcher, expected=0):
                value = "values=" + shlex.quote(str(base) + "\n" + str(config))
                result = subprocess.run(["bash", "-c", block.replace(guard, value)],
                                        input="n\n", env=env, cwd=portable, encoding="utf-8",
                                        stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=180)
                assert result.returncode == expected, result
                return result

            verified = paste(blocks.linux_update("1.2.0", commit, hashes))
            assert verified.stdout.splitlines()[-1].startswith("OK active=1.2.0 doctor=ok log="), verified
            active = slot("1.2.0")
            verify_crash_log_root(active, config, portable, "legacy-active")
            cleanup = blocks.linux_cleanup("1.2.0", commit, hashes)
            paste(cleanup)
            fresh = root / "fresh"
            fresh.mkdir()
            shutil.copy2(active, fresh / launcher.name)
            absent = run(fresh / launcher.name, "--active-launcher-path", "--config", config,
                         expected=8, capture_result=True)
            assert not absent.stdout and absent.stderr.strip() == "launcher-slot-absent"
            paste(cleanup, base=fresh / launcher.name)
            modern = root / "modern"
            modern.mkdir()
            shutil.copy2(active, modern / launcher.name)
            for tree in ("launcher-versions", "launcher-update-state"):
                shutil.copytree(portable / tree, modern / tree)
            paste(cleanup, base=modern / launcher.name)
            original = state_file.read_bytes()
            try:
                write(state_file, dict(state(), acceptedAttempt=None))
                rejected = paste(cleanup, expected=1)
                assert "승인된 활성 슬롯이 없습니다" in rejected.stderr
            finally:
                state_file.write_bytes(original)
            marker = state_file.parent / (state()["acceptedAttempt"] + ".confirmed")
            original_confirmation = marker.read_bytes()
            original_confirmation_mode = marker.stat().st_mode & 0o777
            marker.unlink()
            try:
                rejected = paste(cleanup, expected=1)
                assert not rejected.stdout and "승인 확인 기록이 없습니다" in rejected.stderr
                write(marker, dict(json.loads(original_confirmation), pid=0))
                rejected = paste(cleanup, expected=1)
                assert not rejected.stdout and "활성 슬롯과 승인 확인 기록이 일치하지 않습니다" in rejected.stderr
            finally:
                marker.write_bytes(original_confirmation)
                marker.chmod(original_confirmation_mode)
            simple = root / "simple-guide-install"
            simple_config = portable / "simple-guide-config.json"
            settings = json.loads(config.read_bytes())
            settings["portableInstallLocations"] = {"simple/track/demo/prod/stable/linux-x64": {
                "installDirectory": str(simple), "generation": "1" * 32,
            }}
            write(simple_config, settings)
            run(launcher, "run", "--no-launch", "--config", simple_config)
            notes = simple / "operator-notes.txt"
            notes.write_bytes(b"preserve this separate file")
            stop_server(service)
            next_demo = incoming / "demo-next"
            next_demo.mkdir()
            next_app = next_demo / "demo.zip"
            with zipfile.ZipFile(next_app, "x") as archive:
                archive.writestr(entry, "Updated synthetic payload")
            run(launcher, "release-metadata", "--zip", next_app, "--project-id", "demo", "--version", "2.0.0",
                "--platform", platform, "--entry-point", entry, "--output", next_demo / "release.json")
            publish("demo", "2.0.0", next_demo)
            service = start_server()
            wait_for(server_ready)
            value = "values=" + shlex.quote(str(launcher) + "\n" + str(simple_config))
            prompted = blocks.linux_update("1.2.0", commit, hashes).replace(guard, value)
            output = approve_linux_archive(["bash", "-ec", prompted], env, portable, notes.name)
            assert "OK active=1.2.0 doctor=ok log=" in output, output
            assert (simple / entry).read_text(encoding="utf-8") == "Updated synthetic payload"
            assert (simple.with_name(simple.name + ".previous") / notes.name).read_bytes() == b"preserve this separate file"
            print("PASS Linux guide displayed and accepted the separate-file approval in a terminal")
            with active.open("ab") as stream:
                stream.write(b"fixture tampering")
            rejected = paste(cleanup, expected=1)
            assert "승인된 배포본과 다릅니다" in rejected.stderr

        assert digest(launcher) == baseline_sha and hash_files(protected) == protected_before
        assert state()["active"]["version"] == "1.2.0" and state()["previous"]["version"] == "1.1.7"
        write(root / "summary.json", {"platform": platform, "bootstrap": old, "bootstrapSha256": baseline_sha,
              "previousVersion": "1.1.7", "activeVersion": "1.2.0", "activeCommit": commit,
              "activeApprovedSha256": hashes[launcher.name], "onlineVerified": True, "protectedFilesUnchanged": True})
        print("PASS approved 1.1.5 bootstrap preserved, signed 1.1.7 to 1.2.0 applied and verified")

    def verify_fresh_update_check_window(executable, fresh_config, version, revision, approved):
        # Each fresh launch starts without a verification result inherited
        # from either the activated slot or a previous substituted build.
        fresh_prefs = Path(tempfile.mkdtemp(prefix="fresh-ui-", dir=root))
        fresh_env = dict(env, UE_DT_UI_PREFERENCES_DIR=str(fresh_prefs))
        preference = fresh_prefs / "ui-preferences.json"
        preference.write_text(initial_preferences, encoding="utf-8")
        assert read_runtime(preference).get("verifiedGeneralLauncherVersion") is None

        def read_stage():
            output = run(executable, "doctor", "--summary", "--config", fresh_config, "--format", "json",
                         process_env=fresh_env)
            return json.loads(output)["launcherUpdate"]

        previous_check = read_stage()["checkedUtc"]
        process = subprocess.Popen([str(executable), "gui", "--config", str(fresh_config)],
                                   cwd=executable.parent, env=fresh_env)
        launches.append(process)
        wait_for(lambda: window_for(executable, main_only=True))

        def initial_stage_finished():
            stage = read_stage()
            return stage["reason"] == "no-recommendation" and stage["checkedUtc"] != previous_check

        wait_for(initial_stage_finished)
        invoke_update_folder_button(process.pid, "launcher-update-check")
        dialog = wait_for(lambda: window_for(executable, title="업데이트 확인"))
        result = run_windows_powershell(r"""
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$dialog = [Windows.Automation.AutomationElement]::FromHandle([IntPtr]::new([long]$env:UEDT_UPDATE_DIALOG))
$pattern = [Windows.Automation.ValuePattern]::Pattern
$expected = @($env:UEDT_UPDATE_VERSION, $env:UEDT_UPDATE_COMMIT)
if ($env:UEDT_UPDATE_APPROVED -eq 'yes') {
    $expected += @('확인 완료', '신규 설치 · 기본 런처 확인', '온라인 연결 · 성공')
} else {
    $expected += @('확인 필요', '활성 슬롯 · 없음 (기본 런처 실행 중)', '온라인 연결 · 미실행')
}
$deadline = [DateTime]::UtcNow.AddSeconds(25)
do {
    $values = foreach ($item in $dialog.FindAll([Windows.Automation.TreeScope]::Descendants,
        [Windows.Automation.Condition]::TrueCondition)) {
        $item.Current.Name
        $value = $null
        if ($item.TryGetCurrentPattern($pattern, [ref]$value)) { $value.Current.Value }
    }
    if (@($expected | Where-Object { $_ -notin $values }).Count -eq 0) {
        if ($env:UEDT_UPDATE_APPROVED -eq 'no' -and ('확인 완료' -in $values -or '온라인 연결 · 성공' -in $values)) { exit 83 }
        exit 0
    }
    Start-Sleep -Milliseconds 150
} while ([DateTime]::UtcNow -lt $deadline)
exit 82
""", dict(UEDT_UPDATE_DIALOG=str(dialog), UEDT_UPDATE_VERSION=version, UEDT_UPDATE_COMMIT=revision,
          UEDT_UPDATE_APPROVED="yes" if approved else "no"))
        assert result.returncode == 0, (result.returncode, result.stderr)
        if approved:
            wait_for(lambda: read_runtime(preference).get("verifiedGeneralLauncherVersion") == version)
        invoke_update_folder_button(process.pid, "dialog-cancel")
        close_window(executable, main_only=True)
        assert process.wait(15) == 0
        assert read_runtime(preference).get("verifiedGeneralLauncherVersion") == (version if approved else None)

    def verify_fresh_windows_base(copy, version, commit):
        directory = root / "approved-fresh-base"
        profile = root / "fresh-enrollment-profile.json"
        write(profile, {"fixture": True})  # Placement input only. The test uses its own scoped registration below.
        archive = args.site_windows_zip.resolve()
        placed = run_windows_powershell(r"""
$ErrorActionPreference = 'Stop'
& $env:UEDT_BASE_PREPARE -LauncherFolder $env:UEDT_BASE_DIRECTORY -InstallZip $env:UEDT_BASE_ARCHIVE `
    -InstallZipSha256 $env:UEDT_BASE_ZIP_SHA -ApprovedBuild $env:UEDT_BASE_BUILD -EnrollmentProfile $env:UEDT_BASE_PROFILE
exit $LASTEXITCODE
""", dict(UEDT_BASE_PREPARE=str(archive.with_name("prepare-launcher-folder.ps1")),
          UEDT_BASE_DIRECTORY=str(directory), UEDT_BASE_ARCHIVE=str(archive), UEDT_BASE_ZIP_SHA=digest(archive),
          UEDT_BASE_BUILD=f"{version}+{commit}", UEDT_BASE_PROFILE=str(profile)))
        assert placed.returncode == 0 and b"OK stage=windows-setup" in placed.stdout, placed
        executable = directory / launcher.name
        approval = directory / "launcher-base-approval.json"
        start_bytes = approval.read_bytes()
        assert digest(executable) == digest(copy)

        profile_digest = hashlib.sha256((str(directory).upper() + "\ngeneral").encode("utf-8")).hexdigest()
        registration = Path(os.environ["LOCALAPPDATA"]) / "UE-DT Launcher" / "profiles" / profile_digest / config.name
        registration.parent.mkdir(parents=True)
        run(executable, "sample-config", "--server-url", origin, "--project-id", "demo", "--platform", platform,
            "--deployment-mode", "portable", "--credential-name", "fresh-device", "--public-key", root / "release-public.pem",
            "--output", registration)

        def check(binary, expected_version, expected_commit, rc, slot_status, doctor):
            output = run(binary, "--powershell", "update-check", "--expect", expected_version,
                         "--commit", expected_commit, "--config", registration, expected=rc, directory=binary.parent)
            result = json.loads(output)
            assert (result["rc"], result["slot"], result["doctor"]) == (rc, slot_status, doctor), result

        check(executable, version, commit, 0, "base", "ok")
        checked = run(executable, "update-check", "--expect", version, "--commit", commit,
                      "--config", registration, directory=directory)
        assert checked.startswith(f"OK base={version} doctor=ok log=") and len(checked.splitlines()) == 1
        wrong_commit = ("1" if commit.startswith("0") else "0") + commit[1:]
        check(executable, "0.0.1", commit, 5, "absent", "skipped")
        check(executable, version, wrong_commit, 5, "absent", "skipped")
        shutil.copyfile(approval, copy.with_name(approval.name))
        check(copy, version, commit, 5, "absent", "skipped")
        bad_hash = json.loads(start_bytes)
        bad_hash["sha256"] = "0" * 64
        try:
            write(approval, bad_hash)
            check(executable, version, commit, 5, "absent", "skipped")
        finally:
            approval.write_bytes(start_bytes)

        history = directory / "launcher-versions" / "previous-slot"
        history.mkdir(parents=True)
        try:
            check(executable, version, commit, 5, "unverified", "skipped")
        finally:
            history.rmdir()
        verify_fresh_update_check_window(executable, registration, version, commit, approved=True)

        original = executable.with_suffix(".approved-fixture")
        executable.rename(original)
        try:
            substitutions = [baseline_executable]
            if args.windows_other_commit:
                substitutions.append(args.windows_other_commit.resolve())
            for replacement in substitutions:
                shutil.copyfile(replacement, executable)
                actual = json.loads(run(executable, "--build-info", directory=directory))["version"]
                actual_version, actual_commit = actual.split("+", 1)
                if replacement == baseline_executable:
                    assert tuple(map(int, actual_version.split("."))) < tuple(map(int, version.split("."))), actual
                else:
                    assert actual_version == version and actual_commit != commit, actual
                verify_fresh_update_check_window(executable, registration, actual_version, actual_commit, approved=False)
                executable.unlink()
        finally:
            if not executable.exists():
                original.rename(executable)
        assert approval.read_bytes() == start_bytes
        print("PASS approved Windows base online, copied executable refused, GUI refuses unapproved builds")

    def verify_update_check_window(active):
        from ctypes import wintypes
        user = ctypes.WinDLL("user32", use_last_error=True)
        user.GetWindowThreadProcessId.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.DWORD)]
        capture = r"""
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class WindowCapture {
  [StructLayout(LayoutKind.Sequential)]
  public struct Rectangle { public int Left, Top, Right, Bottom; }
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out Rectangle rect);
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);
}
'@
$handle = [IntPtr]::new([long]$env:UEDT_CAPTURE_WINDOW)
$rect = New-Object WindowCapture+Rectangle
if (![WindowCapture]::GetWindowRect($handle, [ref]$rect)) { exit 83 }
$bitmap = [Drawing.Bitmap]::new(($rect.Right - $rect.Left), ($rect.Bottom - $rect.Top))
try {
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    try {
        $dc = $graphics.GetHdc()
        try { if (![WindowCapture]::PrintWindow($handle, $dc, 2)) { exit 84 } } finally { $graphics.ReleaseHdc($dc) }
    } finally { $graphics.Dispose() }
    $bitmap.Save($env:UEDT_CAPTURE_PATH, [Drawing.Imaging.ImageFormat]::Png)
} finally { $bitmap.Dispose() }
"""

        def save(window, name):
            path = root / (name + ".png")
            result = run_windows_powershell(capture, dict(UEDT_CAPTURE_WINDOW=str(window), UEDT_CAPTURE_PATH=str(path)))
            assert result.returncode == 0 and path.stat().st_size > 3000, (result.returncode, result.stderr)

        preference = prefs / "ui-preferences.json"
        start()
        main_window = wait_for(lambda: window_for(active, main_only=True))
        pid = wintypes.DWORD()
        user.GetWindowThreadProcessId(main_window, ctypes.byref(pid))
        assert not json.loads(preference.read_text(encoding="utf-8-sig")).get("verifiedGeneralLauncherVersion")
        save(main_window, "update-reminder")
        invoke_update_folder_button(pid.value, "launcher-update-check")
        dialog = wait_for(lambda: window_for(active, title="업데이트 확인"))
        wait_for(lambda: json.loads(preference.read_text(encoding="utf-8-sig")).get("verifiedGeneralLauncherVersion") == "1.2.0")
        save(dialog, "update-result")
        invoke_update_folder_button(pid.value, "dialog-cancel")
        close_window(active, main_only=True)
        assert launches[-1].wait(15) == 0
        start()
        main_window = wait_for(lambda: window_for(active, main_only=True))
        save(main_window, "update-reopened")
        close_window(active, main_only=True)
        assert launches[-1].wait(15) == 0

    def site_activation(expected, package):
        from contextlib import redirect_stderr, redirect_stdout
        from io import StringIO
        import pwd
        import runpy
        from unittest.mock import patch

        commands = root / "승인 ZIP"
        commands.mkdir()
        with zipfile.ZipFile(args.site_zip) as archive:
            for name in ("install-linux-portable.py", "site_values.py", "operator_error.py", "uedt-update",
                         "launcher-linux-x64.tar.gz", "launcher-linux-x64.tar.gz.sha256"):
                (commands / name).write_bytes(archive.read(name))
        metadata = package_fields(package)
        with zipfile.ZipFile(package / metadata["packageFile"]) as archive:
            commit = json.loads(archive.read("launcher-build.json"))["commit"]
        value_file = root / "장비 값.json"
        values = {"schemaVersion": 1, "linux": dict(account=pwd.getpwuid(os.getuid()).pw_name,
                  config=str(config), launcher=str(launcher), version=expected, commit=commit)}

        def verify_line(mode, target=None, extra_env=None, diagnostic=None, extra_args=()):
            write(value_file, values)
            proc = subprocess.run([sys.executable, str(commands / "uedt-update"), "--apply", "--verify",
                                  "--site-values", str(value_file), *extra_args], env=dict(env, **(extra_env or {})),
                                  stdout=subprocess.PIPE, stderr=subprocess.PIPE, encoding="utf-8", timeout=180)
            lines = proc.stdout.splitlines()
            if target is None:
                assert proc.returncode == 0 and not proc.stderr and len(lines) == 1 and lines[0].startswith(
                    "OK active=" + expected + " doctor=ok log="), (lines, proc.stderr)
                path = Path(next(part[4:] for part in shlex.split(lines[0]) if part.startswith("log=")))
            else:
                assert proc.returncode and not lines and (diagnostic is None or diagnostic in proc.stderr), (lines, proc.stderr)
                path = operator_error(proc.stderr, target, proc.returncode)
            assert path.stat().st_mode & 0o777 == 0o600
            if target == "run1":
                log = path.read_text(encoding="utf-8")
                assert "run1 rc={}".format(proc.returncode) in log and "run2 rc=" not in log
            print(mode, lines[0] if lines else proc.stderr.splitlines()[1])
            return proc.returncode

        verify_line("wrong HOME", "account", {"HOME": "/root"}, diagnostic="HOME")
        original_config = values["linux"]["config"]
        values["linux"]["config"] = ""
        verify_line("empty setting", "values", diagnostic="linux.config")
        values["linux"]["config"] = "/etc/hosts"
        verify_line("foreign config owner", "config", diagnostic="소유권")
        values["linux"]["config"] = original_config
        values["linux"]["commit"] = "0" * 40
        verify_line("wrong build", "config")
        values["linux"]["commit"] = commit
        sidecar = commands / "launcher-linux-x64.tar.gz.sha256"
        approved_sidecar = sidecar.read_bytes()
        sidecar.write_bytes(b"0" * 64 + b"  launcher-linux-x64.tar.gz\n")
        verify_line("tampered ZIP checksum", "verifier")
        sidecar.write_bytes(approved_sidecar)

        failure_root = root / "runtime failure"
        failure_root.mkdir()
        fixture_launcher = failure_root / "UeDtLauncher"
        fixture_launcher.write_text('#!/bin/sh\nif test -f "$0.once"; then exit 47; fi\ntouch "$0.once"\n',
                                    encoding="ascii")
        fixture_launcher.chmod(0o700)
        values["linux"]["launcher"] = str(fixture_launcher)
        fixture_launcher.chmod(0o720)
        verify_line("group-writable launcher", "launcher", diagnostic="상위 폴더의 소유자 및 쓰기 권한")
        fixture_launcher.chmod(0o702)
        verify_line("other-writable launcher", "launcher", diagnostic="상위 폴더의 소유자 및 쓰기 권한")
        verify_line("writable launcher even with shared-directory approval", "launcher",
                    diagnostic="상위 폴더의 소유자 및 쓰기 권한", extra_args=("--allow-shared-dir",))
        fixture_launcher.chmod(0o700)
        failure_root.chmod(0o720)
        verify_line("group-writable launcher parent", "launcher", diagnostic="이 폴더는 다른 계정이 쓸 수 있어")
        failure_root.chmod(0o702)
        verify_line("other-writable launcher parent", "launcher", diagnostic="이 폴더는 다른 계정이 쓸 수 있어")
        verify_line("shared direct directory even with approval", "launcher",
                    diagnostic="이 폴더는 다른 계정이 쓸 수 있어", extra_args=("--allow-shared-dir",))
        failure_root.chmod(0o700)
        assert not fixture_launcher.with_name(fixture_launcher.name + ".once").exists()
        sys.path.insert(0, str(commands))
        try:
            updater = runpy.run_path(str(commands / "uedt-update"))
        finally:
            sys.path.pop(0)
        check_launcher = updater["launcher_identity"]
        actual_lstat = Path.lstat
        for owned_path in (fixture_launcher, failure_root):
            def foreign_owner(path, *args, **kwargs):
                info = actual_lstat(path, *args, **kwargs)
                if path == owned_path:
                    fields = list(info)
                    fields[4] = os.getuid() + 1
                    return os.stat_result(fields)
                return info

            with patch.object(Path, "lstat", foreign_owner):
                try:
                    check_launcher(fixture_launcher)
                except ValueError as error:
                    assert str(owned_path) in str(error)
                else:
                    raise AssertionError("A foreign launcher owner was accepted.")
        shared_ancestor = root / "shared ancestor"
        shared_ancestor.mkdir()
        shared_ancestor.chmod(0o770)
        private_child = shared_ancestor / "private"
        private_child.mkdir(mode=0o700)
        nested_launcher = private_child / fixture_launcher.name
        shutil.copy2(fixture_launcher, nested_launcher)
        values["linux"]["launcher"] = str(nested_launcher)
        shared_state = private_child / "launcher-update-state"
        shared_state.mkdir()
        (shared_state / "general.json").write_bytes(b'{"schema":1}\n')
        shared_entries = sorted(private_child.rglob("*"))
        shared_hashes = hash_files(shared_entries)
        logs = Path.home() / "uedt-update-logs"
        initial_logs = sorted(logs.iterdir())
        write(value_file, values)
        for extra in ([], ["--allow-shared-dir"]):
            argv = [str(commands / "uedt-update"), "--apply", "--verify", "--site-values", str(value_file), *extra]
            stdout, stderr = StringIO(), StringIO()
            with patch.object(sys, "argv", argv), patch.dict(os.environ, env), patch.object(os, "umask"), \
                    patch.object(subprocess, "Popen", side_effect=AssertionError("shared launcher started a child process")), \
                    redirect_stdout(stdout), redirect_stderr(stderr):
                assert updater["main"]() == 1
            assert not stdout.getvalue()
            operator_error(stderr.getvalue(), "launcher", 1)
            assert "chmod g-w -- " + shlex.quote(str(shared_ancestor)) in stderr.getvalue()
            assert sorted(private_child.rglob("*")) == shared_entries
            assert hash_files(shared_entries) == shared_hashes and sorted(logs.iterdir()) == initial_logs
        print("PASS shared ancestor stops without a child process or state change, with or without approval")
        with tempfile.TemporaryDirectory(dir="/tmp") as directory:
            sticky_launcher = Path(directory) / fixture_launcher.name
            shutil.copy2(fixture_launcher, sticky_launcher)
            values["linux"]["launcher"] = str(sticky_launcher)
            assert verify_line("root sticky ancestor", "run2") == 47
        values["linux"]["launcher"] = str(fixture_launcher)
        assert verify_line("second run native failure", "run2") == 47
        fixture_launcher.write_text("#!/bin/sh\nexit 0\n", encoding="ascii")
        verify_line("zero runs without active slot", "active")
        values["linux"]["launcher"] = str(launcher)
        stop_server(service)
        verify_line("offline first run", "run1")
        assert not state().get("active")
        return verify_line

    try:
        wait_for(server_ready)
        run(launcher, "run", "--no-launch")
        protected = [config, *private.rglob("*.keycred"), *(portable / "app").rglob("*")]
        protected_before = hash_files(protected)
        assert any(path.suffix == ".keycred" for path in protected)
        assert any(path.name == entry for path in protected)
        if args.windows_recovery_cli:
            windows_recovery_cli(protected)
            return
        if args.windows_recovery:
            windows_recovery()
            return
        if args.legacy_slot_package:
            legacy_slot_journey()
            return
        if args.ci_reject:
            second_package = args.package_v2.resolve()
            fields = package_fields(second_package)
            second = fields["version"]
            with zipfile.ZipFile(second_package / fields["packageFile"]) as archive:
                candidate = json.loads(archive.read("launcher-build.json"))
            commit = candidate["commit"]
            major, minor, patch = map(int, second.split("."))
            rejected = f"{major}.{minor}.{patch + 1}"
            rejection = root / "reject"
            rejection.mkdir()
            dev_name = "UeDtLauncher.Developer" + suffix
            rejected_build = rejected + "+" + commit
            archive_path = rejection / "trial.zip"
            with zipfile.ZipFile(archive_path, "x", zipfile.ZIP_DEFLATED) as archive:
                archive.write(args.ci_reject.resolve(), launcher.name)
                archive.write(args.ci_reject.resolve(), dev_name)
                archive.writestr("launcher-build.json", json.dumps(dict(
                    version=rejected, commit=commit, general=rejected_build, developer=rejected_build)))
            run(launcher, "release-metadata", "--zip", archive_path, "--project-id", "ue-dt-launcher",
                "--version", rejected, "--platform", platform, "--entry-point", launcher.name,
                "--executable-paths", dev_name, "--output", rejection / "release.json")
            env.update(UE_DT_TRIAL_FIXTURE_VERSION=rejected, UE_DT_TRIAL_FIXTURE_REJECT_ON_START="1")
            baseline_hash = digest(launcher)
            stop_server(service)
            assert publish_ftp(second_package) == second
            service = start_server()
            wait_for(server_ready)
            if windows:
                staging = portable / "staging" / "launcher"
                staging.mkdir(parents=True)
                group = "*S-1-5-32-545"

                def blocked_folder_reported():
                    report = json.loads(run(launcher, "doctor", "--summary", "--config", config, "--format", "json"))
                    update = report["launcherUpdate"]
                    return update["reason"] == "protected-path" and update["result"] == "failed"

                blocked = None
                try:
                    subprocess.run(["icacls", staging, "/grant", group + ":(W)"], check=True, capture_output=True)
                    try:
                        start()
                        blocked = launches[-1]
                        wait_for(blocked_folder_reported)
                        assert not state().get("pending") and blocked.poll() is None
                    finally:
                        subprocess.run(["icacls", staging, "/remove:g", group], check=True, capture_output=True)
                    invoke_update_folder_button(blocked.pid, "update-folders-check")
                    wait_for(lambda: (state().get("pending") or {}).get("version") == second)
                    assert blocked.poll() is None and build() == old
                    assert update_diagnostic(launcher, online=True) == "ready"
                    invoke_update_folder_button(blocked.pid, "update-folders-close")
                    close_window(launcher, main_only=True)
                    assert blocked.wait(15) == 0
                    assert update_diagnostic(launcher, online=True) == "ready"
                    print(f"PASS Windows same-PID folder recheck ({blocked.pid})")
                finally:
                    if blocked is not None and blocked.poll() is None:
                        blocked.terminate()
                        blocked.wait(15)
            else:
                gate_cycle(second, old, launcher)
            accepted = gate_activate(second)
            assert build() == candidate["general"] and hash_files(protected) == protected_before
            if args.site_windows_zip:
                verify_windows_site(second, commit)
            active = slot(second)
            verified_path = run(launcher, "--active-launcher-path", "--config", config).strip()
            assert Path(verified_path) == active
            checked = run(active, "update-check", "--expect", second, "--commit", commit, "--config", config)
            assert checked.startswith(f"OK active={second} doctor=ok log=") and len(checked.splitlines()) == 1
            verify_crash_log_root(active, config, portable, "active")
            cleanup_base = root / "cleanup-base"
            cleanup_base.mkdir()
            shutil.copy2(active, cleanup_base / launcher.name)
            shutil.copyfile(config, cleanup_base / config.name)
            verify_crash_log_root(cleanup_base / launcher.name, cleanup_base / config.name, cleanup_base, "base")
            verify_crash_log_link(active)
            if windows:
                verify_windows_tray_crash_cleanup(active)
            check_log = Path(checked.strip().split(" log=", 1)[1])
            assert check_log.is_file() and "update-check rc=0" in check_log.read_text(encoding="utf-8")
            if not windows:
                verify_linux_update_contention(run, launcher, config, second)
            wrong = run(active, "update-check", "--expect", second, "--commit", "0" * 40, "--config", config, expected=2)
            assert wrong.strip() == "FAIL stage=input rc=2 log=-"
            bootstrap = root / "same-build-bootstrap"
            bootstrap.mkdir()
            shutil.copytree(portable / "launcher-versions", bootstrap / "launcher-versions")
            shutil.copytree(portable / "launcher-update-state", bootstrap / "launcher-update-state")
            shutil.copy2(active, bootstrap / launcher.name)
            rejected_bootstrap = run(bootstrap / launcher.name, "update-check", "--expect", second,
                                     "--commit", commit, "--config", config, expected=5, directory=bootstrap)
            prefix = "FAIL stage=active rc=5 log="
            assert rejected_bootstrap.startswith(prefix) and len(rejected_bootstrap.splitlines()) == 1
            refusal_log = Path(rejected_bootstrap.removeprefix(prefix).strip())
            assert refusal_log.is_absolute() and refusal_log.is_file()
            refusal_detail = refusal_log.read_text(encoding="utf-8")
            assert "확인된 활성 슬롯에서 실행하세요." in refusal_detail and "update-check rc=5" in refusal_detail
            fresh = root / "fresh-active-query"
            fresh.mkdir()
            fresh_launcher = fresh / launcher.name
            shutil.copy2(active, fresh_launcher)
            absent = run(fresh_launcher, "--active-launcher-path", "--config", config,
                         expected=8, capture_result=True)
            assert not absent.stdout and absent.stderr.strip() == "launcher-slot-absent"
            if windows:
                copied_build = run(fresh_launcher, "update-check", "--expect", second, "--commit", commit,
                                   "--config", config, expected=5, directory=fresh).strip()
                assert copied_build.startswith(prefix), copied_build
                copied_log = Path(copied_build.removeprefix(prefix)).read_text(encoding="utf-8")
                assert "update-check rc=5 slot=absent doctor=skipped" in copied_log
                if args.site_windows_zip:
                    verify_fresh_windows_base(fresh_launcher, second, commit)
            # A first Catalog query can save its trust receipt before any slot ever exists.
            trust = fresh / "launcher-update-state" / "general"
            trust.mkdir(parents=True, exist_ok=True)
            receipt = trust / "catalog-trust.json"
            if not receipt.exists():
                (trust / "catalog-trust.lock").touch()
                receipt.write_text("{}", encoding="ascii")
            absent_with_trust = run(fresh_launcher, "--active-launcher-path", "--config", config,
                                    expected=8, capture_result=True)
            assert not absent_with_trust.stdout and absent_with_trust.stderr.strip() == "launcher-slot-absent"
            # A real signed slot with its original approval record must fail closed on a damaged file.
            broken = bootstrap / "launcher-versions" / active.parent.name / "launcher-build.json"
            broken.write_bytes(broken.read_bytes() + b"\n")
            corrupted = run(bootstrap / launcher.name, "--active-launcher-path", "--config", config,
                            expected=1, capture_result=True)
            assert not corrupted.stdout and "launcher-slot-absent" not in corrupted.stderr
            assert "Launcher slot file hash was not verified" in corrupted.stderr, corrupted.stderr
            print("PASS pristine launcher reports absent, damaged signed slot fails with its cause")
            if not windows:
                for path in (config, launcher):
                    hardlink = path.with_name(path.name + ".linked")
                    os.link(path, hardlink)
                    try:
                        rejected_link = run(active, "update-check", "--expect", second,
                                            "--commit", commit, "--config", config, expected=4)
                        assert rejected_link.startswith("FAIL stage=path rc=4 log=")
                    finally:
                        hardlink.unlink()
            inventory = sorted(path.name for path in active.parent.iterdir())
            manifest = read_runtime(active.parent / "manifest.json")
            assert set(inventory) == {file["path"] for file in manifest["files"]} | {"manifest.json", "manifest.sig"}
            payload_before = hash_files(active.parent.iterdir())
            run(active, "run", "--no-launch", "--config", config)
            if windows:
                launches.append(subprocess.Popen([str(active), "gui", "--config", str(config)], cwd=portable, env=env))
                close_window(active)
                assert launches[-1].wait(15) == 0
            cwd = active.parent
            for command in (("run", "--no-launch"), ("list",), ("status",), ("doctor", "--summary"),
                            ("install-location", "show"), ("runtime", "inspect", "--config", config, "--version", "1.0.0"),
                            ("diagnostics", "export", "--output", root / "slot-diagnostics.zip")):
                run(active, *command, directory=cwd)
            for command in (("diagnostics", "export", "--output"), ("doctor", "--summary", "--output"),
                            ("list", "--output"), ("status", "--output"), ("install-location", "set"),
                            ("sample-config", "--output"), ("upload", "init", "--output"), ("upload", "project-init", "--output"),
                            ("prepare-package", "--output-dir"), ("publish-package", "--resume"),
                            ("publish-release", "--server-root"), ("release-metadata", "--output"),
                            ("generate-manifest", "--output"), ("generate-nginx-acl", "--output"),
                            ("sign-manifest", "--output"), ("update-catalog", "--catalog"),
                            ("import-install", "--destination-root"), ("credential", "keygen", "--public-out"),
                            ("generate-signing-key", "--private-key"), ("generate-signing-key", "--public-key"),
                            ("enroll", "prepare", "--output"), ("enroll", "reset", "--session"), ("operation", "--output")):
                result = run(active, *command, "blocked-test-output", directory=cwd, expected=1, capture_result=True)
                assert "launcher-slot-write" in result.stderr

            # Run the real upload entry point with an inert executable in place of each SSH client.
            upload_zip = root / "slot-upload.zip"
            with zipfile.ZipFile(upload_zip, "x") as archive:
                archive.writestr(entry, "isolated slot upload")
            transport = root / "inert-ssh"
            transport.mkdir()
            for tool in ("ssh", "scp"):
                shutil.copy2(args.ci_reject, transport / (tool + suffix))
            original_path = env.get("PATH")
            env["PATH"] = str(transport)
            try:
                run(active, "upload", "--server", "fixture@127.0.0.1",
                    "--remote-incoming", "/incoming", "--zip", upload_zip, "--entry-point", entry,
                    "--project-id", "demo", "--version", "1.0.0", "--platform", platform,
                    directory=cwd, expected=1, capture_result=True)
            finally:
                if original_path is None:
                    env.pop("PATH")
                else:
                    env["PATH"] = original_path
            assert any((portable / "upload-work").glob("*/payload.zip"))

            # A regular portable copy in a directory named launcher-versions still discovers its adjacent config.
            ordinary = root / "ordinary" / "launcher-versions" / "portable"
            ordinary.mkdir(parents=True)
            ordinary_launcher = ordinary / launcher.name
            shutil.copy2(active, ordinary_launcher)
            ordinary_config = ordinary / config.name
            shutil.copy2(config, ordinary_config)
            report = json.loads(run(ordinary_launcher, "doctor", "--summary", "--format", "json", directory=ordinary.parent))
            assert Path(report["configPath"]) == ordinary_config and report["configReadable"] is True
            reports = set((portable / "logs").glob("crash-*.json"))
            run(active, "run", "--config", root / "missing-launcher-config.json", expected=1)
            assert set((portable / "logs").glob("crash-*.json")) - reports
            assert sorted(path.name for path in active.parent.iterdir()) == inventory
            assert hash_files(active.parent.iterdir()) == payload_before
            for _ in range(2):
                start()
                if windows:
                    close_window(active)
                current = state()
                assert current["active"] == accepted["active"] and current["acceptedAttempt"] == accepted["acceptedAttempt"]
                assert current["trial"] is None and build() == candidate["general"]

            # Native app-host extraction and runtime diagnostic sockets can precede Main. Pin
            # extraction outside the slot and disable the runtime IPC socket in this managed-path
            # matrix, then separately verify that a managed parent can protect child extraction.
            bundle = root / "native-bundle-extraction"
            bundle.mkdir()
            original_env = env.copy()
            env["DOTNET_BUNDLE_EXTRACT_BASE_DIR"] = str(bundle)
            env["DOTNET_EnableDiagnostics"] = "0"
            protected_env = env.copy()
            directory_overrides = ("UE_DT_UI_PREFERENCES_DIR", "XDG_CONFIG_HOME", "XDG_DATA_HOME", "XDG_CACHE_HOME",
                                   "XDG_STATE_HOME", "XDG_RUNTIME_DIR", "HOME", "USERPROFILE", "LOCALAPPDATA",
                                   "APPDATA", "TEMP", "TMP", "TMPDIR")
            redirected_preferences = portable / "launcher-environment" / "UE_DT_UI_PREFERENCES_DIR"
            redirected_preferences.mkdir(parents=True)
            shutil.copy2(prefs / "ui-preferences.json", redirected_preferences)
            try:
                for key in directory_overrides:
                    env[key] = str(cwd)
                    diagnostics = None
                    if not windows and key in ("XDG_CONFIG_HOME", "XDG_DATA_HOME"):
                        env.pop("UE_DT_UI_PREFERENCES_DIR")
                        if key == "XDG_CONFIG_HOME":
                            data = root / "diagnostic-data"
                            env["XDG_DATA_HOME"] = str(data)
                        else:
                            data = portable / "launcher-environment" / "XDG_DATA_HOME"
                        diagnostics = data / "UE-DT Launcher" / "launcher-update-diagnostics"
                        assert not list(diagnostics.glob("*.json")), key
                    launched = time.time()
                    start()
                    if windows:
                        def fresh_record():
                            report = json.loads(run(active, "doctor", "--summary", "--config", config, "--format", "json"))
                            update = report["launcherUpdate"]
                            return (update["result"] == "up-to-date" and update["checkedUtc"] and
                                    datetime.fromisoformat(update["checkedUtc"]).timestamp() >= launched)
                        wait_for(fresh_record)
                        close_window(active)
                    if key == "UE_DT_UI_PREFERENCES_DIR":
                        assert any((redirected_preferences / "launcher-update-diagnostics").glob("*.json"))
                    if diagnostics is not None:
                        records = list(diagnostics.glob("*.json"))
                        assert len(records) == 1, (key, diagnostics, records)
                        check = json.loads(records[0].read_text(encoding="utf-8"))["check"]
                        assert check["result"] == check["reason"] == "up-to-date", (key, check)
                        assert datetime.fromisoformat(check["checkedUtc"]).timestamp() >= launched, (key, check)
                    assert sorted(path.name for path in cwd.iterdir()) == inventory, key
                    assert hash_files(cwd.iterdir()) == payload_before, key
                    assert state()["active"] == accepted["active"] and build() == candidate["general"], key
                    env.clear()
                    env.update(protected_env)

                env["UE_DT_AGENT_DATA_ROOT"] = str(cwd)
                outcome = run(active, "credential", "keygen", "--storage", "portable", "--name", "slot-guard",
                              "--key-id", "slot-guard", "--public-out", root / "guarded-device.json",
                              expected=1, capture_result=True)
                assert "launcher-slot-write" in outcome.stderr
                assert not (root / "guarded-device.json").exists()
                assert state()["active"] == accepted["active"] and hash_files(cwd.iterdir()) == payload_before
                # A rejected explicit service location has to be corrected before restarting normally.
                env.clear()
                env.update(protected_env)
                start()
                if windows:
                    close_window(active)
                assert build() == candidate["general"]
                env["UE_DT_AGENT_ENDPOINT"] = str(cwd / "missing-agent.sock")
                run(active, "agent", "status", expected=1)
                assert build() == candidate["general"]
                env.pop("UE_DT_AGENT_ENDPOINT")
                env.update(protected_env)
                child = json.loads(run(args.ci_reject.resolve(), "--probe-protected-bundle-child", launcher, cwd))
                assert child["version"] == candidate["general"]
                assert sorted(path.name for path in cwd.iterdir()) == inventory
                assert hash_files(cwd.iterdir()) == payload_before
            finally:
                env.clear()
                env.update(original_env)
            stop_server(service)
            assert publish_ftp(rejection) == rejected
            service = start_server()
            wait_for(server_ready)
            gate_cycle(rejected, second + "+" + commit, slot(second))
            before_queries = state_file.read_bytes()
            query_directory = root / "query caller's cwd"
            query_directory.mkdir()
            relative_config = Path(os.path.relpath(config, query_directory))
            report = json.loads(run(launcher, "doctor", "--summary", "--config", relative_config,
                                    "--format", "json", directory=query_directory))
            assert report["version"] == candidate["general"]
            assert Path(run(launcher, "--active-launcher-path", "--config", relative_config,
                            directory=query_directory).strip()) == active
            for command in (("status", "--format", "json"), ("list", "--format", "json"), ("install-location", "show")):
                run(launcher, *command, "--config", relative_config, directory=query_directory)
            invalid = run(launcher, "status", "--format", "invalid", "--config", relative_config,
                          directory=query_directory, expected=2, capture_result=True)
            assert not invalid.stdout and invalid.stderr
            assert state_file.read_bytes() == before_queries and not (prefs / "ci-trial-started").exists()
            assert run(launcher, "--version").strip() == old
            retained = gate_activate(second, rejected)
            assert (prefs / "ci-trial-started").is_file()
            failure, = retained["failures"]
            assert failure["slot"]["version"] == rejected and failure["reason"] == "candidate-exited"
            assert retained["acceptedAttempt"] == accepted["acceptedAttempt"] and retained["active"] == accepted["active"]
            assert hash_files(protected) == protected_before and digest(launcher) == baseline_hash
            stop_server(service)
            extra = active.parent / "logs"
            extra.mkdir()
            try:
                if windows:
                    start()
                    wait_for(lambda: window_for(launcher))
                    report = json.loads(run(launcher, "doctor", "--summary", "--config", config, "--format", "json"))
                    assert report["launcherUpdate"]["reason"] == "slot-inventory-fallback"
                    close_window(launcher)
                    assert launches[-1].wait(15) == 0
                else:
                    result = run(launcher, "run", "--no-launch", expected=1, capture_result=True)
                    assert "파일 구성이 변경되어 이전 버전을 사용 중" in result.stderr
                assert state()["active"] == accepted["active"]
            finally:
                extra.rmdir()
            atomic(args.ci_summary, dict(schemaVersion=1, signedReplacement=True, startupConfirmed=True,
                                         previousVersionRetained=True, protectedFilesUnchanged=True))
            print("Published launcher self-update gate passed")
            return
        if not args.company_portable:
            replacement = portable / (launcher.name + ".overlay")
            shutil.copy2(baseline_executable, replacement)
            replacement.replace(launcher)
        baseline = build()
        assert (baseline == old) == args.company_portable
        assert not versions.exists() and hash_files(protected) == protected_before
        if windows:
            update_directory = state_file.parent
            update_directory.mkdir(exist_ok=True)
            session_lock = update_directory / "general.session.lock"
            session_lock.touch()
            session_lock.chmod(0o444)
            try:
                start()
                wait_for(lambda: window_for(launcher))
                close_window(launcher)
                launches[-1].wait(15)
            finally:
                session_lock.chmod(0o600)
        if args.site_zip:
            stop_server(service)
            second = publish_ftp(args.package_v2.resolve())
            service = start_server()
            wait_for(server_ready)
            verify_line = site_activation(second, args.package_v2.resolve())
            service = start_server()
            wait_for(server_ready)
            verify_line("site update")
            assert state()["active"]["version"] == second and not state().get("trial") and not state().get("pending")
            assert launcher.read_bytes() == baseline_executable.read_bytes()
            assert hash_files(protected) == protected_before
            # Two successful run exits can precede an outage, so the online check must run independently.
            stop_server(service)
            saved_launcher = launcher.with_name("original-fixture-launcher")
            launcher.rename(saved_launcher)
            try:
                launcher.write_text("#!/bin/sh\nexit 0\n", encoding="ascii")
                launcher.chmod(0o700)
                assert verify_line("offline doctor after two zero runs", "doctor") == 6
            finally:
                saved_launcher.replace(launcher)
            print("PASS site values, first native failure preservation and two-run signed Linux activation")
            return
        second, upload = publish_http(args.package_v2.resolve())
        stop_server(service)
        approve_http(second, upload)
        service = start_server()
        wait_for(server_ready)
        start()
        wait_for(lambda: (state().get("pending") or {}).get("version") == second)
        assert build() == baseline
        if windows:
            close_window(launcher)
            launches[-1].wait(15)
        stop_server(service)
        signature = (root / "server" / "releases" / "ue-dt-launcher" / "prod" / "stable" /
                     second / platform / "manifest.json.sig")
        signed = signature.read_bytes()
        malformed = json.loads(signed)
        malformed["algorithm"] = None
        write(signature, malformed)
        service = start_server()
        try:
            wait_for(server_ready)
            start()
            if windows:
                wait_for(lambda: window_for(launcher))
                close_window(launcher)
                launches[-1].wait(15)
            assert (state().get("pending") or {}).get("version") == second and build() == baseline
        finally:
            stop_server(service)
            signature.write_bytes(signed)
        if windows:
            start()
            wait_for(lambda: window_for(launcher))
            close_window(launcher)
            launches[-1].wait(15)
        else:
            # DT authorization still fails offline even though the launcher itself starts.
            run(launcher, "run", "--no-launch", expected=1)
        assert (state().get("pending") or {}).get("version") == second and build() == baseline
        service = start_server()
        wait_for(server_ready)
        # The next real desktop/client start must apply the downloaded release.
        start()
        wait_for(lambda: (state().get("active") or {}).get("version") == second)
        promoted_build = build()
        assert promoted_build.startswith(second + "+") and hash_files(protected) == protected_before
        if args.company_portable:
            assert launcher.read_bytes() == baseline_executable.read_bytes()
            write(root / "summary.json", {"platform": platform, "baseline": baseline, "updated": promoted_build,
                "protectedFilesUnchanged": len(protected_before), "malformedServerSignatureKeepsPending": True,
                "offlineDeferred": True, "fixedExecutableUnchanged": True})
            print("PASS", root / "summary.json")
            return
        if windows:
            wait_for(lambda: window_for(slot(second)))
        stop_server(service)
        third = publish_ftp(args.package_v3.resolve())
        service = start_server()
        wait_for(server_ready)
        if windows:
            close_window(slot(second))
            start()
        else:
            start()
        wait_for(lambda: (state().get("pending") or {}).get("version") == third)
        if windows:
            close_window(slot(second))
        started = time.monotonic()
        start()
        wait_for(lambda: len(state().get("failures") or []) == 1)
        if windows:
            wait_for(lambda: window_for(slot(second)))
        elapsed = time.monotonic() - started
        assert (elapsed < 60 and state()["failures"][0]["reason"] == "candidate-exited"
                and build() == promoted_build and hash_files(protected) == protected_before)
        if windows:
            close_window(slot(second))
        start()
        if windows:
            wait_for(lambda: window_for(slot(second)))
            close_window(slot(second))
        assert len(state()["failures"]) == 1 and state()["pending"] is None
        valid_state = state_file.read_bytes()
        try:
            state_file.write_text('{"schema":-1}', encoding="utf-8")
            assert build() == baseline and build() == baseline
        finally:
            state_file.write_bytes(valid_state)
        timeout_result = None
        interruption_result = None
        if not windows:
            version = "1.0.4"
            commit = promoted_build.split("+", 1)[1]
            stall_dir, stall_pid = prepare_stall(version, commit)
            stop_server(service)
            publish_ftp(stall_dir)
            service = start_server()
            wait_for(server_ready)
            start()
            wait_for(lambda: (state().get("pending") or {}).get("version") == version)
            started = time.monotonic()
            start()
            timeout_result = round(time.monotonic() - started, 3)
            pid = int(stall_pid.read_text(encoding="ascii"))
            cmdline = (Path("/proc") / str(pid) / "cmdline").read_bytes()
            assert str(slot(version)).encode() in cmdline  # Trial still exits on its own.
            assert timeout_result < 60 and state()["failures"][-1]["reason"] == "startup-timeout"
            assert build() == promoted_build and hash_files(protected) == protected_before
            version = "1.0.5"
            stall_dir, stall_pid = prepare_stall(version, commit)
            stop_server(service)
            publish_ftp(stall_dir)
            service = start_server()
            wait_for(server_ready)
            start()
            wait_for(lambda: (state().get("pending") or {}).get("version") == version)
            controller = subprocess.Popen([str(launcher), "run", "--no-launch"], cwd=portable, env=env,
                                          stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
            try:
                wait_for(lambda: stall_pid.exists() and (state().get("trial") or {}).get("version") == version)
            finally:
                # Terminate the owned controller only, simulating interrupted publication.
                if controller.poll() is None:
                    controller.kill()
                controller.wait(15)
            started = time.monotonic()
            start()
            interruption_result = round(time.monotonic() - started, 3)
            assert state()["failures"][-1]["reason"] == "interrupted-trial"
            assert state()["trial"] is None and build() == promoted_build
        extended = {}
        confirmed_pair = None
        if args.package_next:
            stop_server(service)
            later = publish_ftp(args.package_next.resolve())
            service = start_server()
            wait_for(server_ready)
            if not windows:
                quota = portable / "staging" / "launcher" / "fixture-quota.bin"
                with quota.open("xb") as sparse:
                    sparse.truncate(4 * 1024**3)
                try:
                    start()
                    assert state()["storageLimited"] and state()["pending"] is None
                    notice = run(launcher, "run", "--no-launch", capture_result=True).stderr
                    assert "4 GiB" in notice and state()["storageLimited"] and build() == promoted_build
                    extended["storageLimitNotice"] = True
                    stop_server(service)
                    promote(lambda *values: run(server, *values), server_config, "ue-dt-launcher", second, platform)
                    service = start_server()
                    wait_for(server_ready)
                    start()
                    assert not state()["storageLimited"]
                    assert "4 GiB" not in run(launcher, "run", "--no-launch", capture_result=True).stderr
                    extended["storageLimitNoticeClearsAfterRecommendationRollback"] = True
                finally:
                    quota.unlink()
                stop_server(service)
                promote(lambda *values: run(server, *values), server_config, "ue-dt-launcher", later, platform)
                service = start_server()
                wait_for(server_ready)
            start()
            wait_for(lambda: (state().get("pending") or {}).get("version") == later)
            if windows:
                close_window(slot(second))
                untouched = state_file.read_bytes()
                interrupted = state()
                interrupted["trial"] = interrupted["pending"]
                write(state_file, interrupted)
                update_lock = state_file.parent / "general.lock"
                update_lock.chmod(0o444)
                try:
                    for _ in range(2):
                        start()
                        wait_for(lambda: window_for(slot(second)))
                        assert state() == interrupted
                        close_window(slot(second))
                finally:
                    update_lock.chmod(0o600)
                    state_file.write_bytes(untouched)
                extended["readOnlyUpdateLockRollback"] = True

                def cloned_launcher(name):
                    clone = root / name
                    shutil.copytree(portable, clone)
                    return clone / launcher.name, clone / "launcher-update-state" / "general.json"

                def start_clone(path):
                    return subprocess.Popen([str(path), "gui"], cwd=path.parent, env=env)

                def failed_trial(path):
                    saved = json.loads(path.read_text(encoding="utf-8"))
                    return saved["active"]["version"] == second and any(
                        reject["slot"]["version"] == later for reject in saved["failures"])

                occupied, occupied_state = cloned_launcher("receiver-occupied")
                other = root / "receiver-owner"
                other.mkdir()
                shutil.copy2(launcher, other / launcher.name)
                shutil.copy2(config, other / config.name)
                owner = start_clone(other / launcher.name)
                try:
                    wait_for(lambda: window_for(other / launcher.name))
                    with start_clone(occupied) as rejected:
                        wait_for(lambda: failed_trial(occupied_state))
                        rejected.wait(15)
                    occupied_previous = next((occupied.parent / "launcher-versions").glob(second + "-*")) / launcher.name
                    # The fixed entry delegates the fallback asynchronously. Keep its incumbent
                    # available until the delegated process has received activation and exited.
                    wait_for(lambda: not processes_for(occupied_previous), seconds=15)
                    assert window_for(other / launcher.name)
                finally:
                    close_window(other / launcher.name)
                    owner.wait(15)
                broken, broken_state = cloned_launcher("receiver-create-failure")
                release_pipe = reserve_windows_pipe(prefs)
                try:
                    rejected = start_clone(broken)
                    wait_for(lambda: failed_trial(broken_state))
                finally:
                    release_pipe()
                rejected.wait(15)
                previous = next((broken.parent / "launcher-versions").glob(second + "-*")) / launcher.name
                if not window_for(previous):
                    start_clone(broken)
                wait_for(lambda: window_for(previous))
                close_window(previous)
                extended["activationReceiverFailuresPreservedPrevious"] = True
            start()
            wait_for(lambda: (state().get("active") or {}).get("version") == later)
            if windows:
                close_window(slot(later))
            local_signature = slot(later).parent / "manifest.sig"
            local_original = local_signature.read_bytes()
            bad_local = json.loads(local_original)
            bad_local["acceptedSignatures"] = [None]
            write(local_signature, bad_local)
            try:
                for _ in range(2):
                    start()
                    if windows:
                        wait_for(lambda: window_for(slot(second)))
                        close_window(slot(second))
                    assert build() == promoted_build
            finally:
                local_signature.write_bytes(local_original)
            extended["malformedActiveSignatureUsesPrevious"] = True
            confirmed_pair = state()
        if windows and args.gui_stall:
            import ctypes.wintypes as wintypes
            fixture_exe = args.gui_stall.resolve()
            def gui_fixture_package(label):
                info = json.loads(run(fixture_exe, "--build-info"))["version"]
                version, commit = info.split("+", 1)
                folder = root / label
                folder.mkdir()
                bundle = folder / "trial.zip"
                with zipfile.ZipFile(bundle, "x") as archive:
                    archive.write(fixture_exe, launcher.name)
                    archive.write(fixture_exe, "UeDtLauncher.Developer.exe")
                    archive.writestr("launcher-build.json", json.dumps(
                        dict(version=version, commit=commit, general=info, developer=info)))
                run(launcher, "release-metadata", "--zip", bundle, "--project-id", "ue-dt-launcher",
                    "--version", version, "--platform", platform, "--entry-point", launcher.name,
                    "--executable-paths", "UeDtLauncher.Developer.exe", "--output", folder / "release.json")
                return version, folder

            stall_version, stall_directory = gui_fixture_package("gui-stall")
            stop_server(service)
            publish_ftp(stall_directory)
            service = start_server()
            wait_for(server_ready)
            previous_version = state()["active"]["version"]
            previous = slot(previous_version)
            start()
            wait_for(lambda: (state().get("pending") or {}).get("version") == stall_version)
            close_window(previous)
            started = time.monotonic()
            start()
            marker = prefs / "trial-receiver.pid"
            wait_for(marker.exists)
            pid = int(marker.read_text(encoding="ascii"))
            wait_for(lambda: state()["failures"][-1]["reason"] == "startup-timeout")
            assert state()["active"]["version"] == previous_version
            kernel = ctypes.WinDLL("kernel32", use_last_error=True)
            kernel.OpenProcess.restype = wintypes.HANDLE
            kernel.WaitForSingleObject.argtypes = [wintypes.HANDLE, wintypes.DWORD]
            kernel.CloseHandle.argtypes = [wintypes.HANDLE]
            handle = kernel.OpenProcess(0x100000, False, pid)
            if not handle:
                raise ctypes.WinError(ctypes.get_last_error())
            try:
                if args.legacy_gui_stall:
                    run(fixture_exe, "--activate-existing", expected=1)
                    assert not window_for(previous) and kernel.WaitForSingleObject(handle, 0) == 258
                    extended["preFixTrialBlocksOperationalWindowAndAck"] = True
                    # This process exits on its own. Its private receiver is never force-released.
                    assert kernel.WaitForSingleObject(handle, 60000) == 0
                else:
                    window = wait_for(lambda: window_for(previous), seconds=15)
                    user32 = ctypes.WinDLL("user32", use_last_error=True)
                    user32.ShowWindow.argtypes = [wintypes.HWND, ctypes.c_int]
                    user32.IsIconic.argtypes = [wintypes.HWND]
                    user32.ShowWindow(window, 6)
                    wait_for(lambda: user32.IsIconic(window), seconds=5)
                    run(fixture_exe, "--activate-existing")
                    wait_for(lambda: not user32.IsIconic(window), seconds=5)
                    assert kernel.WaitForSingleObject(handle, 0) == 258
                    extended["windowsStallRollbackAndActivationSeconds"] = round(time.monotonic() - started, 3)
                    assert extended["windowsStallRollbackAndActivationSeconds"] < 60
                    close_window(previous)
            finally:
                kernel.CloseHandle(handle)
            if not args.legacy_gui_stall:
                ack_proof = {}
                healthy = build()
                for candidate_version, fault in (("1.0.8", "disconnect-before-ack"), ("1.0.9", "exit-after-ack")):
                    env["UE_DT_TRIAL_FIXTURE_VERSION"] = candidate_version
                    env["UE_DT_TRIAL_FIXTURE_ACK_FAULT"] = fault
                    version, folder = gui_fixture_package(fault)
                    stop_server(service)
                    publish_ftp(folder)
                    service = start_server()
                    wait_for(server_ready)
                    start()
                    wait_for(lambda: (state().get("pending") or {}).get("version") == version)
                    close_window(previous)
                    expected_attempt = state()["acceptedAttempt"]
                    started = time.monotonic()
                    start()
                    wait_for(lambda: any(row["slot"]["version"] == version for row in state()["failures"]))
                    wait_for(lambda: window_for(previous))
                    run(fixture_exe, "--activate-existing")
                    saved = state()
                    assert saved["active"]["version"] == previous_version and saved["acceptedAttempt"] == expected_attempt
                    assert saved["pending"] is None and saved["trial"] is None and build() == healthy
                    ack_proof[fault] = round(time.monotonic() - started, 3)
                    close_window(previous)
                    start()
                    wait_for(lambda: window_for(previous))
                    assert len([row for row in state()["failures"] if row["slot"]["version"] == version]) == 1
                    close_window(previous)
                extended["windowsAckFaultRollbackSeconds"] = ack_proof
                env["UE_DT_TRIAL_FIXTURE_VERSION"] = "1.0.10"
                env["UE_DT_TRIAL_FIXTURE_ACK_FAULT"] = "hold-before-window"
                omitted, folder = gui_fixture_package("legacy-without-confirmation")
                stop_server(service)
                publish_ftp(folder)
                service = start_server()
                wait_for(server_ready)
                start()
                wait_for(lambda: (state().get("pending") or {}).get("version") == omitted)
                close_window(previous)
                controller = subprocess.Popen([str(launcher), "gui"], cwd=portable, env=env)
                boundary = prefs / "trial-before-window.pid"
                try:
                    wait_for(boundary.exists)
                    interrupted = state()
                    assert interrupted["trial"]["version"] == omitted
                finally:
                    # Simulate failure of the owned update controller while leaving the candidate running.
                    if controller.poll() is None:
                        controller.kill()
                    controller.wait(15)
                actual_slot = interrupted["active"]
                old_attempt = interrupted["acceptedAttempt"]
                abandoned_attempt = next(
                    path.stem for path in state_file.parent.glob("*.health")
                    if json.loads(path.read_text(encoding="utf-8"))["slot"] == interrupted["trial"])
                assert not (state_file.parent / (abandoned_attempt + ".window")).exists()
                assert not (state_file.parent / (abandoned_attempt + ".confirmed")).exists()
                # Recreate the on-disk state an older controller could have left before confirming a window.
                interrupted.update(active=interrupted["trial"], acceptedAttempt=abandoned_attempt,
                                   previous=actual_slot, previousAcceptedAttempt=old_attempt, pending=None, trial=None)
                write(state_file, interrupted)
                assert build() == healthy
                started = time.monotonic()
                start()
                wait_for(lambda: window_for(previous))
                run(fixture_exe, "--activate-existing")
                saved = state()
                assert saved["active"] == actual_slot and saved["acceptedAttempt"] == old_attempt
                assert len([row for row in saved["failures"] if row["slot"]["version"] == omitted]) == 1
                handle = kernel.OpenProcess(0x100000, False, int(boundary.read_text(encoding="ascii")))
                if not handle:
                    raise ctypes.WinError(ctypes.get_last_error())
                try:
                    assert kernel.WaitForSingleObject(handle, 0) == 258
                finally:
                    kernel.CloseHandle(handle)
                extended["windowsLegacyUnconfirmedActiveRollbackSeconds"] = round(time.monotonic() - started, 3)
                close_window(previous)
                start()
                wait_for(lambda: window_for(previous))
                assert state()["pending"] is None and build() == healthy
                close_window(previous)
        if args.restart_actor and confirmed_pair:
            restart_cuts = {}
            for after in (False, True):
                edge = "after" if after else "before"
                replica = root / ("restart-reject-committed-" + edge)
                replica.mkdir()
                for relative in ("launcher-versions", "launcher-update-state"):
                    shutil.copytree(portable / relative, replica / relative)
                replica_exe = replica / launcher.name
                shutil.copy2(launcher, replica_exe)
                shutil.copy2(config, replica / config.name)
                replica_state = replica / "launcher-update-state" / "general.json"
                saved = dict(confirmed_pair, failures=state()["failures"])
                write(replica_state, saved)
                specification = replica / "restart-actor.json"
                previous_slot = saved["previous"]
                write(specification, dict(root=str(replica), platform=platform, operation="RejectCommitted",
                    after=after, initial=dict(schema=1, active=previous_slot,
                        acceptedAttempt=saved["previousAcceptedAttempt"]), candidate=saved["active"],
                    attempt=saved["acceptedAttempt"], channel="unused"))
                actor = subprocess.Popen([str(args.restart_actor.resolve()), "--crash-actor", str(specification), "controller"],
                                         cwd=replica, env=env, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                                         text=True, encoding="utf-8")
                lines = queue.Queue()
                def capture_actor(process=actor):
                    for line in process.stdout:
                        lines.put(line.strip())
                threading.Thread(target=capture_actor, daemon=True).start()
                try:
                    assert lines.get(timeout=20) == "ready"
                    actor.stdin.write("start\n")
                    actor.stdin.flush()
                    assert lines.get(timeout=20) == "cut"
                finally:
                    if actor.poll() is None:
                        actor.kill()
                    actor.wait(15)
                expected = previous_slot if after else saved["active"]
                expected_path = (replica / "launcher-versions" /
                                 (expected["version"] + "-" + expected["manifestHash"]) / launcher.name)
                queried = json.loads(run(replica_exe, "--build-info", directory=replica))["version"]
                assert queried.split("+", 1)[0] == expected["version"]
                restarted = subprocess.Popen([str(replica_exe), *([] if windows else ["run", "--no-launch"])],
                                              cwd=replica, env=env, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
                if windows:
                    wait_for(lambda: window_for(expected_path))
                    if args.gui_stall:
                        run(args.gui_stall.resolve(), "--activate-existing", directory=replica)
                    close_window(expected_path)
                    restarted.wait(15)
                else:
                    def owned_slot_process():
                        if restarted.poll() is not None:
                            return False
                        try:
                            children = (Path("/proc") / str(restarted.pid) / "task" /
                                        str(restarted.pid) / "children").read_text(encoding="ascii").split()
                            return any((Path("/proc") / pid / "exe").resolve(strict=True) == expected_path
                                       for pid in children)
                        except OSError:
                            return False
                    wait_for(owned_slot_process, seconds=10)
                    output, error = restarted.communicate(timeout=90)
                    if restarted.returncode:
                        raise RuntimeError(f"Owned fixed-path CLI failed ({restarted.returncode}): "
                                           f"{output.decode(errors='replace')} {error.decode(errors='replace')}")
                assert restarted.returncode == 0
                restart_cuts[edge] = dict(statusVersion=queried, restartedVersion=expected["version"])
            extended["rejectCommittedStatusAndFixedRestart"] = restart_cuts
        write(root / "summary.json", {"platform": platform, "ee3ec99": old, "manualOverlay": baseline,
              "updated": promoted_build, "failureReason": state()["failures"][0]["reason"], "stallSeconds": timeout_result,
              "interruptedRestartSeconds": interruption_result, "rollbackSeconds": round(elapsed, 3),
              "protectedFilesUnchanged": len(protected_before),
              "offlineDeferred": True, "corruptStateUsesBaseline": True, "readOnlyLockLaunch": windows,
              "malformedServerSignatureKeepsPending": True,
              "signedHttpIntake": True, "ftpIntake": True,
              "fixedExecutableUnchanged": launcher.read_bytes() == baseline_executable.read_bytes(), **extended})
        print("PASS", root / "summary.json")
    finally:
        stop_server(service)
        log.close()


if __name__ == "__main__":
    main()
