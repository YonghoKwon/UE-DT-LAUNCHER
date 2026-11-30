"""Published portable update proof using a private signed loopback distribution."""

import argparse
import ctypes
import hashlib
import json
import os
from pathlib import Path
import shlex
import shutil
import socket
import subprocess
import sys
import time
import zipfile

from ci_text import configure_console
from fixture_contract import claim
from promotion_fixture_support import promote

configure_console()


def wait_for(check, seconds=60):
    deadline = time.monotonic() + seconds
    while time.monotonic() < deadline:
        result = check()
        if result:
            return result
        time.sleep(.15)
    raise TimeoutError("Fixture did not reach the expected state")


def window_for(executable):
    from ctypes import wintypes
    user = ctypes.WinDLL("user32", use_last_error=True)
    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel.OpenProcess.restype = wintypes.HANDLE
    kernel.CloseHandle.argtypes = [wintypes.HANDLE]
    kernel.QueryFullProcessImageNameW.argtypes = [
        wintypes.HANDLE, wintypes.DWORD, wintypes.LPWSTR, ctypes.POINTER(wintypes.DWORD)]
    user.IsWindowVisible.argtypes = [wintypes.HWND]
    user.GetWindowThreadProcessId.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.DWORD)]
    found = []
    callback = ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)

    @callback
    def inspect(window, _):
        if not user.IsWindowVisible(window):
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


def close_window(executable):
    from ctypes import wintypes
    window = wait_for(lambda: window_for(executable))
    user = ctypes.WinDLL("user32", use_last_error=True)
    user.PostMessageW.argtypes = [wintypes.HWND, wintypes.UINT, wintypes.WPARAM, wintypes.LPARAM]
    if not user.PostMessageW(window, 0x0010, 0, 0):
        raise ctypes.WinError(ctypes.get_last_error())
    wait_for(lambda: not window_for(executable))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for arg in ("root", "old", "bootstrap", "package-v2", "package-v3", "server"):
        parser.add_argument("--" + arg, required=True, type=Path)
    args = parser.parse_args()
    root = args.root.resolve()
    root.mkdir(mode=0o700)
    claim(root)
    windows = os.name == "nt"
    platform = "windows-x64" if windows else "linux-x64"
    suffix = ".exe" if windows else ""
    portable = root / "portable"
    portable.mkdir()
    launcher = portable / ("UeDtLauncher" + suffix)
    server = args.server.resolve()
    server_config = root / "server.json"
    private = root / "private"
    private.mkdir(mode=0o700)
    prefs = root / "preferences"
    prefs.mkdir()
    (prefs / "ui-preferences.json").write_text('{"keepInTray":false,"hasSeenFirstRunGuide":true}', encoding="utf-8")
    env = dict(os.environ, UE_DT_AGENT_DATA_ROOT=str(private), UE_DT_UI_PREFERENCES_DIR=str(prefs))
    launches = []

    def run(binary, *values, expected=0):
        result = subprocess.run([str(binary), *map(str, values)], cwd=portable, env=env,
                                capture_output=True, timeout=90, encoding="utf-8")
        if result.returncode != expected:
            raise RuntimeError(f"Fixture command failed ({values[0]}): {result.stderr} {result.stdout}")
        return result.stdout

    def serve(*values):
        return run(server, *values, "--config", server_config)

    def build():
        return json.loads(run(launcher, "--build-info"))["version"]

    def write(file, value):
        file.write_text(json.dumps(value), encoding="utf-8")

    def hash_files(paths):
        return {str(path): hashlib.sha256(path.read_bytes()).hexdigest() for path in paths if path.is_file()}

    shutil.copy2(args.old.resolve(), launcher)
    old = build()
    if not old.split("+", 1)[-1].startswith("ee3ec99"):
        raise ValueError("Migration requires an ee3ec99 publish.")
    with socket.socket() as reservation:
        reservation.bind(("127.0.0.1", 0))
        port = reservation.getsockname()[1]
    origin = f"http://127.0.0.1:{port}"
    (root / "server").mkdir()
    write(server_config, {"root": str(root / "server"), "publicUrl": origin, "listenUrl": origin,
                          "signingKeyPath": str(root / "release.pem"), "policyPath": str(root / "policy.json"),
                          "authenticationMode": "request-signature-v1", "httpUploads": {"enabled": True}})
    write(root / "policy.json", {"clients": [{"id": "portable", "addresses": ["127.0.0.1/32"],
        "uploadGrants": ["upload:ue-dt-launcher:prod:stable"],
        "grants": [{"projectId": project, "environment": "prod", "channel": "stable"}
                   for project in ("demo", "ue-dt-launcher")]}]})
    run(launcher, "generate-signing-key", "--private-key", root / "release.pem", "--public-key", root / "release-public.pem")
    run(launcher, "credential", "keygen", "--name", "device", "--key-id", "device-key",
        "--public-out", root / "device.json", "--storage", "portable")
    serve("client-key", "add", "--client", "portable", "--public-key", root / "device.json")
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

    def publish_ftp(package_dir):
        version = package_fields(package_dir)["version"]
        drop = root / "server" / "ftp-inbox" / package_dir.name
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
        return json.loads(state_file.read_text(encoding="utf-8")) if state_file.exists() else {}

    def start():
        if windows:
            launches.append(subprocess.Popen([str(launcher), "gui"], cwd=portable, env=env))
        else:
            run(launcher, "run", "--no-launch")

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

    try:
        wait_for(server_ready)
        run(launcher, "run", "--no-launch")
        protected = [config, *private.rglob("*.keycred"), *(portable / "app").rglob("*")]
        protected_before = hash_files(protected)
        assert any(path.suffix == ".keycred" for path in protected)
        assert any(path.name == entry for path in protected)
        baseline_executable = args.bootstrap.resolve()
        replacement = portable / (launcher.name + ".overlay")
        shutil.copy2(baseline_executable, replacement)
        replacement.replace(launcher)
        baseline = build()
        assert baseline != old and not versions.exists() and hash_files(protected) == protected_before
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
        write(root / "summary.json", {"platform": platform, "ee3ec99": old, "manualOverlay": baseline,
              "updated": promoted_build, "failureReason": state()["failures"][0]["reason"], "stallSeconds": timeout_result,
              "interruptedRestartSeconds": interruption_result, "rollbackSeconds": round(elapsed, 3),
              "protectedFilesUnchanged": len(protected_before),
              "offlineDeferred": True, "corruptStateUsesBaseline": True, "readOnlyLockLaunch": windows,
              "signedHttpIntake": True, "ftpIntake": True,
              "fixedExecutableUnchanged": launcher.read_bytes() == baseline_executable.read_bytes()})
        print("PASS", root / "summary.json")
    finally:
        stop_server(service)
        log.close()


if __name__ == "__main__":
    main()
