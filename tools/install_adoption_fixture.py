"""Published Linux adoption proof using the signed intranet fixture."""

import fcntl
import json
import os
from pathlib import Path
import shutil
import stat
import subprocess
import sys

from gui_download_proxy import DownloadProxy


def paste_in_bash(command, cwd, env):
    subprocess.run(["bash", "--noprofile", "--norc", "-c", command], cwd=cwd, env=env, check=True)


def prove_install_adoption(run, launcher, root, config, env, port, crash_fixture=None):
    fixture = root / "adopt"
    fixture.mkdir()
    version = "1.0.0"
    release = Path("demo", "prod", "stable", version, "linux-x64")
    results = []

    def setup(name):
        area = fixture / name
        area.mkdir()
        cfg = area / "launcher.json"
        cfg.write_text(json.dumps(dict(config, requestedVersion=version, versionPolicy="exact",
                       installDir=str(area / "original"), stateRootDir=str(area / "state"),
                       logDir=str(area / "logs"), launchAfterUpdate=False)), encoding="utf-8")
        return area, cfg

    def arguments(cfg, destination, layout="simple"):
        return ["install-location", "adopt", destination, "--config", cfg, "--layout", layout]

    def adopt(cfg, destination, *, layout="simple", apply=False, expected=0):
        return run(launcher, *arguments(cfg, destination, layout), *(["--apply"] if apply else []),
                   expected=expected, include_stderr=True)

    def doctor(cfg, expected=0):
        return run(launcher, "doctor", "--verify-install", "--config", cfg, expected=expected)

    def info(path):
        found = path.stat()
        return found.st_ino, found.st_uid, found.st_gid, found.st_mode

    area, cfg = setup("simple")
    original = cfg.read_bytes()
    destination = area / "설치 경로 '$(touch INJECTED)'"
    destination.mkdir()
    manual = destination / "Demo.sh"
    manual.write_text("#!/bin/bash\nwhile :; do sleep 1; done\n", encoding="utf-8")
    manual.chmod(0o755)
    before = manual.read_bytes(), info(manual), info(destination)
    # Some same-account processes hide exe and cwd independently of the target installation.
    hide_process = ("import ctypes,time; assert ctypes.CDLL(None).prctl(4,0,0,0,0)==0; "
                    "print('ready',flush=True); time.sleep(30)")
    with subprocess.Popen([sys.executable, "-c", hide_process], cwd=area, env=env,
                          stdout=subprocess.PIPE, text=True, encoding="utf-8") as unrelated:
        try:
            assert unrelated.stdout.readline().strip() == "ready"
            assert unrelated.poll() is None
            preview = adopt(cfg, destination)
        finally:
            unrelated.terminate()
            unrelated.wait(timeout=10)
    results.append("unrelated-hidden-process")
    guidance = adopt(cfg, destination, apply=True, expected=1)
    for output in (preview, guidance):
        assert "비운 뒤 같은 명령" in output
        assert sum(line.startswith("mv ") for line in output.splitlines()) == 1
        assert not any(line.startswith("rm ") for line in output.splitlines())
    assert (manual.read_bytes(), info(manual), info(destination)) == before
    assert cfg.read_bytes() == original and not (area / "state").exists() and not (area / "logs").exists()

    # The wrapper is running from outside the target, so its script argument is the evidence.
    process = subprocess.Popen([str(manual)], cwd=area, env=env, start_new_session=True)
    try:
        assert process.poll() is None
        output = adopt(cfg, destination, apply=True, expected=1)
        assert "앱이 실행 중" in output and "\nmv " not in output
        assert cfg.read_bytes() == original and (manual.read_bytes(), info(manual), info(destination)) == before
    finally:
        os.killpg(process.pid, 15)
        process.wait(timeout=10)
    results.extend(("manual-preserved", "running-manual"))

    for forbidden in (Path.home(), *Path.home().parents, Path("/usr"), Path("/var"), area / "ctrl\npath",
                      area / "taken.previous", area / "taken.launcher-lock", area / ("under.stage-" + "a" * 32)):
        output = adopt(cfg, forbidden, apply=True, expected=1)
        assert "\nmv " not in output, output
    outside = area / "outside"
    outside.mkdir()
    (outside / "sentinel.txt").write_bytes(b"outside")
    linked = area / "linked"
    linked.symlink_to(outside, target_is_directory=True)
    for target in (linked, linked / "child"):
        assert "\nmv " not in adopt(cfg, target, apply=True, expected=1)
    link_inside = destination / "external"
    link_inside.symlink_to(outside, target_is_directory=True)
    assert "\nmv " not in adopt(cfg, destination, apply=True, expected=1)
    assert link_inside.is_symlink() and (outside / "sentinel.txt").read_bytes() == b"outside"
    link_inside.unlink()
    if env.get("UE_DT_ADOPT_MOUNT_ROOT"):
        mount = Path(env["UE_DT_ADOPT_MOUNT_ROOT"])
        nested = mount / "nested"
        assert os.path.ismount(mount) and nested.exists()
        for target in (mount, nested):
            output = adopt(cfg, target, apply=True, expected=1)
            assert "마운트" in output and "\nmv " not in output
        results.append("mount-and-bind")
    results.append("protected-paths")

    markers = destination / ".uedt-simple"
    markers.mkdir()
    forged = markers / "identity.json"
    forged.write_text('{"release":"fabricated"}', encoding="utf-8")
    assert "\nmv " not in adopt(cfg, destination, apply=True, expected=1)
    assert forged.exists() and cfg.read_bytes() == original
    forged.unlink()
    markers.rmdir()
    paste_in_bash(next(line for line in preview.splitlines() if line.startswith("mv ")), area, env)
    backup, = area.glob(destination.name + ".manual-backup-*")
    assert (backup / manual.name).read_bytes() == before[0] and not (area / "INJECTED").exists()
    assert not destination.exists()
    output = adopt(cfg, destination, apply=True)
    assert output.startswith("OK ") and "version=1.0.0" in output and len(output.splitlines()) == 1
    assert "version=1.0.0" in doctor(cfg)
    assert (destination / "version.txt").read_bytes() == b"1.0.0"
    run(launcher, "run", "--no-launch", "--config", cfg)
    run(launcher, "service", "--once", "--config", cfg, expected=1)
    results.append("backup-then-adopt-simple")

    # An Unknown runtime record on the current installation defers a path change.
    runtime, = (area / "state" / "simple").rglob("runtime-state.json")
    saved_runtime = runtime.read_bytes()
    runtime.write_text("{}", encoding="utf-8")
    proposed = area / "new"
    configured = cfg.read_bytes()
    assert "\nmv " not in adopt(cfg, proposed, apply=True, expected=1)
    assert not proposed.exists() and cfg.read_bytes() == configured
    runtime.write_bytes(saved_runtime)
    results.append("unknown-runtime")

    area, cfg = setup("versioned")
    run(launcher, "run", "--config", cfg, "--no-launch")
    retained = area / "original" / release
    (retained / "operator.log").write_bytes(b"keep")
    destination = area / "empty"
    destination.mkdir(mode=0o710)
    inode = info(destination)
    assert "빈 폴더" in adopt(cfg, destination, layout="versioned")
    adopt(cfg, destination, layout="versioned", apply=True)
    assert info(destination) == inode and (retained / "operator.log").read_bytes() == b"keep"
    assert "version=1.0.0" in doctor(cfg)
    latest = json.loads(cfg.read_text(encoding="utf-8"))
    latest.update(versionPolicy="latest", requestedVersion=None)
    cfg.write_text(json.dumps(latest), encoding="utf-8")
    assert json.loads(run(launcher, "status", "--format", "json", "--config", cfg))["selectedVersion"] == "2.0.0"
    assert "version=1.0.0" in doctor(cfg)
    latest.update(versionPolicy="exact", requestedVersion=version)
    cfg.write_text(json.dumps(latest), encoding="utf-8")
    fixed = area / "fixed"
    adopt(cfg, fixed, apply=True)
    assert (fixed / "version.txt").read_bytes() == (destination / release / "version.txt").read_bytes() == b"1.0.0"
    results.append("versioned-to-simple-and-actual-version")

    manifest = json.loads((fixed / ".uedt-simple" / "installed-manifest.json").read_text(encoding="utf-8"))
    (fixed / manifest["entryPoint"]).chmod(0o600)
    (fixed / "version.txt").write_bytes(b"damaged")
    (fixed / "extra.txt").touch()
    (fixed / ".uedt-simple" / "identity.json").unlink()
    diagnosis = doctor(cfg, expected=1)
    for category in ("해시 변경", "실행 비트 변경", "추가 파일", "표식 누락"):
        assert category in diagnosis, diagnosis
    results.append("installed-file-and-marker-audit")

    area, cfg = setup("forged-signature")
    path, = (root / "server").rglob("*/1.0.0/linux-x64/manifest.json.sig")
    signed = path.read_bytes()
    signature = json.loads(signed)
    field = next(key for key in signature if key.lower() in ("signature", "signaturebase64"))
    value = signature[field]
    signature[field] = ("A" if value[0] != "A" else "B") + value[1:]
    before = cfg.read_bytes()
    try:
        path.write_text(json.dumps(signature), encoding="utf-8")
        output = adopt(cfg, area / "target", apply=True, expected=1)
        assert cfg.read_bytes() == before and not (area / "target").exists()
        assert "signature" in output.lower() or "서명" in output
    finally:
        path.write_bytes(signed)
    results.append("forged-server-signature")

    for mode in ("collision", "download-killed"):
        area, cfg = setup(mode)
        destination = area / "empty"
        destination.mkdir()
        before = cfg.read_bytes()
        proxy = DownloadProxy(area, 0, port, bytes_per_second=None, forward_proxy=True)
        proxy.start()
        try:
            address = f"http://127.0.0.1:{proxy.server.server_port}"
            blocked = dict(env, HTTP_PROXY=address, http_proxy=address, NO_PROXY="", no_proxy="")
            route = "/releases/" + release.as_posix() + "/files/version.txt"
            with (area / "process.log").open("wb") as log, proxy.hold_file(route) as reached:
                process = subprocess.Popen([launcher, *map(str, arguments(cfg, destination)), "--apply"],
                                           env=blocked, stdout=log, stderr=log)
                try:
                    assert reached.wait(40) and process.poll() is None
                    if mode == "collision":
                        (destination / "operator.txt").write_bytes(b"preserve")
                    else:
                        process.kill()
                        assert process.wait(timeout=15) == -9
                except BaseException:
                    process.kill()
                    process.wait(timeout=15)
                    raise
            if mode == "collision":
                try:
                    assert process.wait(timeout=30) == 1
                    assert (destination / "operator.txt").read_bytes() == b"preserve"
                finally:
                    if process.poll() is None:
                        process.kill()
                        process.wait(timeout=15)
        finally:
            proxy.close()
        assert cfg.read_bytes() == before and list(area.rglob(".uedt-adopt-*"))
        adopt(cfg, destination, apply=True, expected=1)
        assert cfg.read_bytes() == before and list(area.rglob(".uedt-adopt-*"))
        results.append(mode)

    if crash_fixture:
        for phase in ("verified", "published"):
            for layout in ("simple", "versioned"):
                area, cfg = setup(phase + "-" + layout)
                destination = area / "empty"
                destination.mkdir(mode=0o710)
                before = cfg.read_bytes()
                argv = [*arguments(cfg, destination, layout), "--apply"]
                run(crash_fixture, "--kill-adoption-at", phase, *argv, expected=-9)
                work, = area.rglob(".uedt-adopt-*")
                assert cfg.read_bytes() == before and work.is_dir()
                # The operator may have added data after the crash.
                extra = destination / "operator.txt"
                extra.write_bytes(b"preserve")
                output = run(launcher, *argv, expected=1, include_stderr=True)
                assert str(work) in output and cfg.read_bytes() == before
                assert work.is_dir() and extra.read_bytes() == b"preserve"
                backup = area / "operator-backup"
                destination.rename(backup)
                run(launcher, *argv)
                assert (backup / extra.name).read_bytes() == b"preserve"
                doctor(cfg)
                results.append(phase + "-" + layout)

    if shutil.which("getfacl") and shutil.which("setfacl"):
        group = next((gid for gid in os.getgroups() if gid != os.getegid()), os.getegid())
        for layout in ("simple", "versioned"):
            area, cfg = setup("acl-" + layout)
            destination = area / "empty"
            destination.mkdir(mode=0o710)
            os.chown(destination, -1, group)
            destination.chmod(0o2710)
            subprocess.run(["setfacl", "-m", "d:u:65534:r-x", destination], check=True, env=env)
            subprocess.run(["setfacl", "-m", "u:65534:r--", cfg], check=True, env=env)
            root_state = info(destination), subprocess.check_output(["getfacl", "-ncp", destination], env=env)
            config_acl = subprocess.check_output(["getfacl", "-ncp", cfg], env=env)
            with cfg.open("rb") as lock:
                fcntl.flock(lock, fcntl.LOCK_SH | fcntl.LOCK_NB)
                original = cfg.read_bytes()
                adopt(cfg, destination, layout=layout, apply=True, expected=1)
                assert cfg.read_bytes() == original
            # The failure kept its work directory. Explicitly park it to retry on the same inode.
            work, = destination.glob(".uedt-adopt-*")
            work.rename(area / "retained-work")
            adopt(cfg, destination, layout=layout, apply=True)
            assert (info(destination), subprocess.check_output(["getfacl", "-ncp", destination], env=env)) == root_state
            assert subprocess.check_output(["getfacl", "-ncp", cfg], env=env) == config_acl
            install = destination if layout == "simple" else destination / release
            child = destination / (".uedt-simple" if layout == "simple" else release.parts[0])
            file = install / "version.txt"
            assert file.stat().st_gid == group and child.stat().st_gid == group and child.stat().st_mode & stat.S_ISGID
            assert b"user:65534:r-x" in subprocess.check_output(["getfacl", "-ncp", file], env=env)
            assert b"default:user:65534:r-x" in subprocess.check_output(["getfacl", "-ncp", child], env=env)
            doctor(cfg)
            results.append("setgid-acl-" + layout)
    return results
