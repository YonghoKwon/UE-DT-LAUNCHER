"""Exercise signed portable relocation through independently started published CLI processes."""

import json
import os
from pathlib import Path
import subprocess

from gui_download_proxy import DownloadProxy


def prove_install_location(run, general, developer, root, config, platform, env, port):
    release = Path("demo", "prod", "stable", "1.0.0", platform)
    payload_route = "/releases/" + release.as_posix() + "/files/version.txt"
    for layout, binary, profile in (("versioned", general, "general"), ("simple", developer, "developer")):
        fixture = root / ("relocate-" + layout)
        fixture.mkdir()
        config_path = fixture / "launcher.json"
        source_root = fixture / "source"
        state_root = fixture / "state"
        destination = fixture / "destination"
        source = source_root if layout == "simple" else source_root / release
        installed = destination if layout == "simple" else destination / release
        versioned_root = fixture / "versioned-source" if layout == "simple" else source_root
        display = dict(config, clientProfile=profile, requestedVersion="1.0.0",
                       installDir=str(versioned_root), stateRootDir=str(state_root), launchAfterUpdate=False)
        config_path.write_text(json.dumps(display), encoding="utf-8")
        source_root.mkdir()
        destination.mkdir()

        if layout == "simple":
            run(binary, "install-location", "set", source_root, "--layout", layout, "--config", config_path)
        run(binary, "run", "--config", config_path, "--no-launch")
        original = config_path.read_bytes()
        payload = (source / "version.txt").read_bytes()
        assert payload == b"1.0.0"
        user_data = source / "user-data.txt"
        user_data.write_bytes(b"Preserve source user data.")

        denied = fixture / "unauthorized.json"
        denied.write_text(json.dumps(dict(json.loads(original), projectId="unavailable")), encoding="utf-8")
        denied_bytes = denied.read_bytes()
        before_cut = ["install-location", "set", str(destination), "--layout", layout, "--move-installed"]
        run(binary, *before_cut, "--config", denied, expected=1)
        assert denied.read_bytes() == denied_bytes and not any(destination.iterdir())

        proxy = DownloadProxy(fixture, 0, port, bytes_per_second=None, forward_proxy=True)
        proxy.start()
        try:
            proxy_url = f"http://127.0.0.1:{proxy.server.server_port}"
            blocked = dict(env, HTTP_PROXY=proxy_url, http_proxy=proxy_url, NO_PROXY="", no_proxy="")
            with proxy.hold_file(payload_route) as reached:
                with (fixture / "interrupted.log").open("wb") as log:
                    process = subprocess.Popen([binary, *before_cut, "--config", str(config_path)],
                                               cwd=fixture, env=blocked, stdout=log, stderr=log)
                    try:
                        if not reached.wait(40) or process.poll() is not None:
                            raise RuntimeError("Relocation did not reach the protected payload download")
                    finally:
                        if process.poll() is None:
                            process.kill()
                        process.wait(timeout=15)
        finally:
            proxy.close()

        assert config_path.read_bytes() == original
        journal, = state_root.rglob("reinstall.json")
        intent = journal.read_bytes()
        generation = json.loads(intent)["generation"]
        unused = fixture / "wrong-target"
        unused.mkdir()
        run(binary, "install-location", "set", unused, "--layout", layout, "--move-installed",
            "--config", config_path, expected=1)
        assert config_path.read_bytes() == original and journal.read_bytes() == intent and not any(unused.iterdir())

        run(binary, *before_cut, "--config", config_path)
        result = json.loads(config_path.read_bytes())
        key = f"simple/track/{release.parts[0]}/prod/stable/{platform}" if layout == "simple" else release.as_posix()
        saved = result["portableInstallLocations"][key]
        assert saved == {"installDirectory": str(installed), "generation": generation}
        assert str(installed) in show_from_new_shell(binary, config_path, fixture, env)
        assert (installed / "version.txt").read_bytes() == payload and (source / "version.txt").read_bytes() == payload
        assert user_data.read_bytes() == b"Preserve source user data." and not (installed / user_data.name).exists()


def show_from_new_shell(binary, config_path, directory, env):
    if os.name == "nt":
        env = dict(env, UE_DT_TEST_RELOCATE_EXE=binary, UE_DT_TEST_RELOCATE_CFG=str(config_path))
        command = ["powershell.exe", "-NoLogo", "-NoProfile", "-NonInteractive", "-Command",
                   "[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false); "
                   "& $env:UE_DT_TEST_RELOCATE_EXE install-location show --config $env:UE_DT_TEST_RELOCATE_CFG; "
                   "exit $LASTEXITCODE"]
    else:
        command = ["/bin/sh", "-c", 'exec "$@"', "sh", binary, "install-location", "show", "--config", str(config_path)]
    result = subprocess.run(command, cwd=directory, env=env, capture_output=True, timeout=30, check=True)
    return result.stdout.decode("utf-8-sig")
