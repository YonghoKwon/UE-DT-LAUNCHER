"""Exercise the published run command with signed synthetic payloads."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shlex
import shutil
import subprocess
import tempfile
import time

from service_fixture_support import SERVICE_ENTRY, PAYLOAD_ARGUMENTS, read_runtime, use_fixture_python, wait_runtime
from signed_legacy_fixture import configure
from ci_text import configure_console

configure_console()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--launcher", type=Path, required=True)
    parser.add_argument("--ssh-config", type=Path, help="Local synthetic SSH config for the long-running case")
    args = parser.parse_args()
    launcher = args.launcher.resolve()
    windows = os.name == "nt"
    platform = "windows-x64" if windows else "linux-x64"
    with tempfile.TemporaryDirectory(prefix="uedt-launch-observation-") as scratch:
        root = Path(scratch).resolve()
        cases = [("exit-zero", 0, None), ("exit-42", 42, None), ("wrapper", None, None)]
        if not windows:
            cases.extend([("signal", 143, 15), ("long", None, None),
                          ("no-execute", None, 13), ("bad-shebang", None, 2)])
        for name, exit_code, native_code in cases:
            directory = root / name
            directory.mkdir(mode=0o700)
            verify_case(launcher, directory, platform, name, exit_code, native_code, args.ssh_config)
            print("PASS " + name)


def verify_case(launcher, root, platform, name, exit_code, native_code, ssh_config):
    windows = os.name == "nt"
    web = root / "web"
    web.mkdir()
    entry = "game.exe" if windows else "game.sh"
    if windows:
        shutil.copy2(Path(os.environ["SystemRoot"]) / "System32" / "cmd.exe", web / entry)
    else:
        interpreter = "/nonexistent-uedt-test-interpreter" if name == "bad-shebang" else "/bin/sh"
        (web / entry).write_text(f"#!{interpreter}\n{SERVICE_ENTRY}exit 1\n", encoding="utf-8")

    script = web / "service-payload.py"
    held = name in ("wrapper", "long")
    if held:
        script.write_text(
            "import os, subprocess, sys, time\n"
            "from pathlib import Path\n"
            f"if len(sys.argv) == 1 and {name == 'wrapper'}:\n"
            "    subprocess.Popen([sys.executable, __file__, 'child'])\n"
            "    sys.exit(0)\n"
            "Path('pid.txt').write_text(str(os.getpid()))\n"
            "deadline = time.monotonic() + 20\n"
            "while not Path('release').exists() and time.monotonic() < deadline:\n"
            "    time.sleep(.05)\n", encoding="utf-8")
    else:
        script.write_text(
            "import os, signal, sys\n"
            "sys.stderr.write('old-prefix ' + 'x' * 150000 + '\\n')\n"
            "sys.stderr.write('password=fixture-secret\\n{\"passcode\":91763,\"signature\":false,\"count\":42}\\nfinal stderr marker\\n')\n"
            "sys.stderr.flush()\n" +
            ("os.kill(os.getpid(), signal.SIGTERM)\n" if name == "signal" else f"sys.exit({exit_code or 0})\n"),
            encoding="utf-8")

    files = []
    for path in (web / entry, script):
        data = path.read_bytes()
        files.append(dict(path=path.name, url=path.name, size=len(data), sha256=hashlib.sha256(data).hexdigest(),
                          executable=path.name == entry and name != "no-execute"))
    manifest = dict(appId="demo", version="1", platform=platform, entryPoint=entry, files=files)
    app = root / "app"
    config = dict(projectId="demo", targetPlatform=platform, installDir=str(app), stateRootDir=str(root / "state"),
                  logDir=str(root / "logs"), launchArguments=PAYLOAD_ARGUMENTS, launchGraceSeconds=1)
    env = dict(os.environ, UE_DT_AGENT_DATA_ROOT=str(root / "credentials"), XDG_DATA_HOME=str(root / "data"))
    use_fixture_python(env)
    server, _ = configure(root, launcher, web, manifest, env, config, "observed")
    config_path = root / "config.json"
    config_path.write_text(json.dumps(config), encoding="utf-8")
    runtime = root / "state" / "demo" / platform / "runtime-state.json"
    log = None
    try:
        command = [str(launcher), "run", "--config", str(config_path)]
        if name == "long" and ssh_config is not None:
            remote = ["env", f"UE_DT_AGENT_DATA_ROOT={env['UE_DT_AGENT_DATA_ROOT']}",
                      f"XDG_DATA_HOME={env['XDG_DATA_HOME']}", *command]
            command = ["ssh", "-F", str(ssh_config.resolve()), "local-test", shlex.join(remote)]
        result = subprocess.run(command, env=env, capture_output=True, encoding="utf-8", timeout=30)
        if held:
            assert result.returncode == 0, result.stderr
            assert "OK " in result.stdout and "UTC=" in result.stdout, result.stdout
            pid = int((app / "pid.txt").read_text(encoding="utf-8"))
            if not windows:
                assert os.getsid(pid) != os.getsid(0), "App is still in caller's session"
            assert read_runtime(runtime)["state"] == 2, "Payload family stopped before the release signal"
            (app / "release").touch()
            wait_runtime(runtime, 20)
            return
        assert result.returncode == 1, (result.stdout, result.stderr)
        line = next(line for line in result.stderr.splitlines() if line.startswith("FAIL "))
        assert "UTC=" in line and "OK " not in result.stdout
        assert re.search(r"attempt=[a-f0-9]{32}", line), line
        log = Path(line.split(" log=", 1)[1])
        assert log.is_file(), line
        evidence = log.read_text(encoding="utf-8")
        if not windows:
            assert log.stat().st_mode & 0o777 == 0o600
        if name in ("no-execute", "bad-shebang"):
            assert f"nativeError={native_code}" in line and "state=spawn-failed" in evidence
        else:
            assert f"exit={exit_code}" in line and f"exit={exit_code}" in evidence
            assert f"signal={native_code or '-'}" in evidence
            assert "final stderr marker" in evidence and "old-prefix" not in evidence
            assert "fixture-secret" not in evidence and "<redacted>" in evidence
            stderr = json.loads(evidence.splitlines()[1].removeprefix("stderr="))
            fields = json.loads(next(line for line in stderr.splitlines() if line.startswith("{")))
            assert fields == {"passcode": "<redacted>", "signature": "<redacted>", "count": 42}
        wait_runtime(runtime, 5, log.stem)
    finally:
        if log is not None and log.is_file():
            log.unlink()
        if held and app.exists():
            (app / "release").touch()
        server.shutdown()
        server.server_close()


if __name__ == "__main__":
    main()
