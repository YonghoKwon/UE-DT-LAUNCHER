"""Published Linux adoption proof using the signed intranet fixture."""

import fcntl
import json
import os
from pathlib import Path
import pty
import select
import shutil
import stat
import subprocess
import time
import uuid

from gui_download_proxy import DownloadProxy


def paste_in_bash(command, cwd, env, *, confirm=False):
    master, terminal = pty.openpty()
    try:
        with subprocess.Popen(["bash", "--noprofile", "--norc", "-i"], cwd=cwd, env=dict(env, LC_ALL="C"),
                              stdin=terminal, stdout=terminal, stderr=terminal) as shell:
            try:
                os.write(master, (command + "\n").encode("utf-8"))
                if confirm:
                    deadline = time.monotonic() + 5
                    output = b""
                    while b"rm: remove" not in output and time.monotonic() < deadline:
                        if select.select([master], [], [], 0.1)[0]:
                            output += os.read(master, 4096)
                    assert b"rm: remove" in output, output
                    os.write(master, b"y\n")
                os.write(master, b'exit "$?"\n')
                assert shell.wait(timeout=10) == 0
            finally:
                if shell.poll() is None:
                    shell.kill()
    finally:
        os.close(terminal)
        os.close(master)


def prove_install_adoption(run, launcher, root, config, env, port):
    fixture = root / "adopt"
    fixture.mkdir()
    version = "1.0.0"
    release = Path("demo", "prod", "stable", version, "linux-x64")

    def setup(name):
        area = fixture / name
        area.mkdir()
        cfg = area / "launcher.json"
        cfg.write_text(json.dumps(dict(config, requestedVersion=version, versionPolicy="exact",
                       installDir=str(area / "original"), stateRootDir=str(area / "state"),
                       logDir=str(area / "logs"), launchAfterUpdate=False)), encoding="utf-8")
        return area, cfg

    def adopt(cfg, destination, *, layout="simple", apply=False, expected=0):
        return run(launcher, "install-location", "adopt", destination, "--config", cfg,
                   "--layout", layout, *(["--apply"] if apply else []), expected=expected)

    def clear_interrupted(cfg, destination, area, *, layout="simple", delete=False):
        instructions = adopt(cfg, destination, layout=layout, apply=True, expected=1).splitlines()
        backup, remove, retry = instructions
        assert backup.startswith("mv ") and remove.startswith("rm ") and "비운 뒤 같은 명령" in retry
        paste_in_bash(remove if delete else backup, area, env, confirm=delete)

    def manual(destination):
        destination.mkdir()
        for directory in ("Engine", "Demo", "Logs"):
            (destination / directory).mkdir()
        script = destination / "Demo.sh"
        script.write_text("#!/bin/bash\nwhile :; do sleep 1; done\n", encoding="utf-8")
        script.chmod(0o755)
        return script

    area, cfg = setup("simple")
    original = cfg.read_bytes()
    destination = area / "설치 경로 '$(touch INJECTED)'"
    script = manual(destination)
    (destination / ".uedt-simple").mkdir()
    before = {item.relative_to(destination): item.stat().st_mtime_ns for item in destination.rglob("*")}
    preview = adopt(cfg, destination)
    assert "수동 배포 파일 있음" in preview and "쓰기 가능" in preview and "소유자 UID" in preview
    assert "service 미지원" in preview and "비운 뒤 같은 명령" in preview
    assert "비운 뒤 같은 명령" in adopt(cfg, destination, apply=True, expected=1)
    assert cfg.read_bytes() == original and not (area / "state").exists() and not (area / "logs").exists()
    assert before == {item.relative_to(destination): item.stat().st_mtime_ns for item in destination.rglob("*")}
    (destination / ".uedt-simple" / "identity.json").write_text('{"release":"fabricated"}', encoding="utf-8")
    spoof = adopt(cfg, destination, apply=True, expected=1)
    assert "비운 뒤 같은 명령" in spoof and script.exists() and cfg.read_bytes() == original
    spoof_config = area / "spoof.json"
    spoof_config.write_text(json.dumps(dict(json.loads(original), portableInstallLocations={
        "simple/track/demo/prod/stable/linux-x64": {
            "installDirectory": str(destination), "generation": uuid.uuid4().hex
        }
    })), encoding="utf-8")
    configured_preview = adopt(spoof_config, destination, expected=1)
    assert "런처 관리 폴더가 손상되었습니다" in configured_preview
    assert "rm " not in configured_preview and "mv " not in configured_preview

    process = subprocess.Popen([str(script)], cwd=area, env=env)
    try:
        time.sleep(0.15)
        assert process.poll() is None
        assert "앱 실행 중" in adopt(cfg, destination, expected=1)
        adopt(cfg, destination, apply=True, expected=1)
        renamed = area / "running-link"
        renamed.symlink_to(destination, target_is_directory=True)
        adopt(cfg, renamed, apply=True, expected=1)
        adopt(cfg, Path("relative"), expected=1)
        assert cfg.read_bytes() == original and script.exists()
    finally:
        process.terminate()
        process.wait(timeout=10)

    paste_in_bash(next(line for line in preview.splitlines() if line.startswith("mv ")), area, env)
    (backup,) = area.glob(destination.name + ".manual-backup-*")
    assert (backup / "Demo.sh").exists() and not destination.exists() and not (area / "INJECTED").exists()
    other = area / "삭제 확인 ' 폴더"
    manual(other)
    (other / "linked").symlink_to(backup, target_is_directory=True)
    assert "rm " not in adopt(cfg, other, expected=1)
    (other / "linked").unlink()
    delete = next(line for line in adopt(cfg, other).splitlines() if line.startswith("rm "))
    paste_in_bash(delete, area, env, confirm=True)
    assert not other.exists()
    if os.path.ismount("/dev/shm"):
        assert "rm " not in adopt(cfg, Path("/dev/shm"), apply=True, expected=1)
    home = Path.home()
    for protected in {home, *home.parents, Path("/usr"), Path("/etc"), Path("/var"), Path("/opt")}:
        for apply in (False, True):
            output = adopt(cfg, protected, apply=apply, expected=1)
            assert "rm " not in output and "mv " not in output

    reserved = area / "reserved"
    reserved.mkdir()
    reserved_config = area / "reserved.json"
    reserved_config.write_text(json.dumps(dict(json.loads(original), portableInstallLocations={
        "simple/track/demo/prod/beta/linux-x64": {"installDirectory": str(reserved), "generation": uuid.uuid4().hex}
    })), encoding="utf-8")
    adopt(reserved_config, reserved, apply=True, expected=1)
    assert not any(reserved.iterdir())

    if os.geteuid() != 0:
        readonly = area / "readonly"
        readonly.mkdir(mode=0o500)
        try:
            assert "쓰기 불가" in adopt(cfg, readonly)
            adopt(cfg, readonly, apply=True, expected=1)
        finally:
            readonly.chmod(0o700)

    # Hold a competing reader's flock across configuration publication.
    with cfg.open("rb") as lock:
        fcntl.flock(lock, fcntl.LOCK_SH)
        adopt(cfg, destination, apply=True, expected=1)
    assert cfg.read_bytes() == original and not destination.exists()
    assert list(area.rglob(".uedt-adopt-*"))
    clear_interrupted(cfg, destination, area)
    outcome = adopt(cfg, destination, apply=True)
    assert outcome.startswith("OK ") and "version=1.0.0" in outcome and len(outcome.splitlines()) == 1
    adopted_config = cfg.read_bytes()
    assert "이미 전환됨" in adopt(cfg, destination, apply=True)
    assert cfg.read_bytes() == adopted_config
    assert "런처 관리 폴더" in adopt(cfg, destination)
    copied = area / "relocated signed folder"
    shutil.copytree(destination, copied)
    moved_preview = adopt(cfg, copied)
    assert "런처 관리 폴더" in moved_preview and "rm " not in moved_preview and "mv " not in moved_preview
    wrapper = area / "wrapper"
    wrapper.mkdir()
    shutil.copytree(destination, wrapper / "managed-subfolder")
    wrapped_preview = adopt(cfg, wrapper, expected=1)
    assert "하위에 런처 관리 설치 기록" in wrapped_preview and "rm " not in wrapped_preview and "mv " not in wrapped_preview
    preparing = area / "preparing"
    prepared_folder = preparing / (".uedt-adopt-" + uuid.uuid4().hex)
    prepared_folder.mkdir(parents=True)
    preparing_preview = adopt(cfg, preparing, expected=1)
    assert str(prepared_folder) in preparing_preview and "rm " in preparing_preview and "mv " in preparing_preview
    assert prepared_folder.is_dir()
    markers = destination / ".uedt-simple"
    for missing in (("identity.json",), ("installed-manifest.json",), ("identity.json", "installed-manifest.json")):
        original_markers = {name: (markers / name).read_bytes() for name in missing}
        for name in missing:
            (markers / name).unlink()
        for apply in (False, True):
            damaged_preview = adopt(cfg, destination, apply=apply, expected=1)
            assert "런처 관리 폴더가 손상되었습니다" in damaged_preview and "run --repair --no-launch" in damaged_preview
            assert "rm " not in damaged_preview and "mv " not in damaged_preview
        for name, contents in original_markers.items():
            (markers / name).write_bytes(contents)
    for missing in ("identity.json", "installed-manifest.json", "install-state.json"):
        damaged_copy = area / ("detached-without-" + missing)
        shutil.copytree(destination, damaged_copy)
        (damaged_copy / ".uedt-simple" / missing).unlink()
        output = adopt(cfg, damaged_copy, expected=1)
        assert "run --repair --no-launch" in output and "rm " not in output and "mv " not in output
    copied_manifest = json.loads((copied / ".uedt-simple" / "installed-manifest.json").read_text(encoding="utf-8"))
    for item in copied_manifest["files"]:
        (copied / item["path"]).write_bytes(b"externally replaced")
    damaged_preview = adopt(cfg, copied, expected=1)
    assert "런처 관리 폴더가 손상되었습니다" in damaged_preview and "run --repair --no-launch" in damaged_preview
    assert "rm " not in damaged_preview and "mv " not in damaged_preview
    assert "service 미지원" in run(launcher, "install-location", "show", "--config", cfg)
    run(launcher, "service", "--once", "--config", cfg, expected=1)
    run(launcher, "doctor", "--verify-install", "--config", cfg)
    manifest = json.loads((destination / ".uedt-simple" / "installed-manifest.json").read_text(encoding="utf-8"))
    entry = destination / manifest["entryPoint"]
    entry.chmod(0o600)
    (destination / "version.txt").write_bytes(b"damaged")
    (destination / "extra.txt").touch()
    (destination / ".uedt-simple" / "identity.json").unlink()
    other_file = next((destination / file["path"] for file in manifest["files"]
                       if file["path"] not in ("version.txt", manifest["entryPoint"])), None)
    if other_file is not None:
        other_file.unlink()
    cfg.write_text(json.dumps(dict(json.loads(cfg.read_text(encoding="utf-8")), versionPolicy="latest",
                                  requestedVersion=None)), encoding="utf-8")
    diagnosis = run(launcher, "doctor", "--verify-install", "--config", cfg, expected=1)
    assert "version=1.0.0" in diagnosis
    for category in ("외부에서 바뀌었습니다", "해시 변경", "실행 비트 변경", "추가 파일", "표식 누락"):
        assert category in diagnosis
    if other_file is not None:
        assert "누락 · " + other_file.relative_to(destination).as_posix() in diagnosis
    cfg.write_text(json.dumps(dict(json.loads(cfg.read_text(encoding="utf-8")), versionPolicy="exact",
                                  requestedVersion=version)), encoding="utf-8")
    for marker in ("identity.json", "install-state.json", "installed-manifest.json"):
        (destination / ".uedt-simple" / marker).write_text("{broken", encoding="utf-8")
    damaged = run(launcher, "doctor", "--verify-install", "--config", cfg, expected=1)
    for marker in ("identity.json", "install-state.json", "installed-manifest.json"):
        assert "표식 손상 · " + marker in damaged
    assert "해시 변경 · version.txt" in damaged and "run --repair --no-launch" in damaged

    area, cfg = setup("versioned")
    run(launcher, "run", "--config", cfg, "--no-launch")
    retained = area / "original" / release
    (retained / "operator.log").write_text("keep", encoding="utf-8")
    target = area / "empty"
    target.mkdir(mode=0o710)
    assert "빈 폴더" in adopt(cfg, target, layout="versioned")
    cfg_before = cfg.read_bytes()
    with cfg.open("rb") as lock:
        fcntl.flock(lock, fcntl.LOCK_SH)
        adopt(cfg, target, layout="versioned", apply=True, expected=1)
    assert cfg.read_bytes() == cfg_before and all(path.name.startswith(".uedt-adopt-") for path in target.iterdir())
    assert target.stat().st_mode & 0o777 == 0o710
    clear_interrupted(cfg, target, area, layout="versioned")
    assert adopt(cfg, target, layout="versioned", apply=True).startswith("OK ")
    adopted_config = cfg.read_bytes()
    assert "이미 전환됨" in adopt(cfg, target, layout="versioned", apply=True)
    assert cfg.read_bytes() == adopted_config
    previous_install = area / "versioned-operator-backup"
    target.rename(previous_install)
    target.mkdir(mode=0o710)
    assert adopt(cfg, target, layout="versioned", apply=True).startswith("OK ")
    assert cfg.read_bytes() != adopted_config
    assert (previous_install / release / "version.txt").read_bytes() == b"1.0.0"
    assert (target / release / "version.txt").read_bytes() == b"1.0.0"
    assert (retained / "operator.log").read_text(encoding="utf-8") == "keep"
    assert "service 지원 (versioned)" in run(launcher, "install-location", "show", "--config", cfg)
    run(launcher, "doctor", "--verify-install", "--config", cfg)
    latest = json.loads(cfg.read_text(encoding="utf-8"))
    latest.update(versionPolicy="latest", requestedVersion=None)
    cfg.write_text(json.dumps(latest), encoding="utf-8")
    listing = json.loads(run(launcher, "status", "--format", "json", "--config", cfg))
    assert listing["selectedVersion"] == "2.0.0"
    diagnosis = run(launcher, "doctor", "--verify-install", "--config", cfg)
    assert diagnosis.startswith("OK ") and "version=1.0.0" in diagnosis
    assert not (target / release.parent.parent / "2.0.0").exists()

    area, cfg = setup("short")
    short_root = area / "short"
    short_root.mkdir()
    run(launcher, "install-location", "set", short_root, "--layout", "short", "--config", cfg)
    assert "service 미지원" in run(launcher, "install-location", "show", "--config", cfg)
    run(launcher, "service", "--once", "--config", cfg, expected=1)

    for layout in ("simple", "versioned"):
        area, cfg = setup("race-" + layout)
        previous = cfg.read_bytes()
        target = area / "empty"
        target.mkdir()
        collision = target / release / "version.txt" if layout == "versioned" else target / "version.txt"
        proxy = DownloadProxy(area, 0, port, bytes_per_second=None, forward_proxy=True)
        proxy.start()
        try:
            address = f"http://127.0.0.1:{proxy.server.server_port}"
            blocked = dict(env, HTTP_PROXY=address, http_proxy=address, NO_PROXY="", no_proxy="")
            with (area / "race.log").open("wb") as log:
                with proxy.hold_file("/releases/" + release.as_posix() + "/files/version.txt") as reached:
                    process = subprocess.Popen([launcher, "install-location", "adopt", str(target), "--config",
                                                str(cfg), "--layout", layout, "--apply"], env=blocked, stdout=log, stderr=log)
                    try:
                        assert reached.wait(40) and process.poll() is None
                        collision.parent.mkdir(parents=True, exist_ok=True)
                        collision.write_text("operator data", encoding="utf-8")
                    except BaseException:
                        process.kill()
                        process.wait(timeout=15)
                        raise
                try:
                    assert process.wait(timeout=30) == 1
                finally:
                    if process.poll() is None:
                        process.kill()
                        process.wait(timeout=15)
        finally:
            proxy.close()
        assert cfg.read_bytes() == previous and collision.read_text(encoding="utf-8") == "operator data"
        assert [file for file in target.rglob("*") if file.is_file()
                and not any(part.startswith(".uedt-adopt-") for part in file.relative_to(target).parts)] == [collision]
        assert list(area.rglob(".uedt-adopt-*"))

    crash_fixture = env.get("UE_DT_ADOPT_CRASH_FIXTURE")
    if crash_fixture:
        group = next((gid for gid in os.getgroups() if gid != os.getegid()), os.getegid())
        for layout in ("simple", "versioned"):
            area, cfg = setup("acl-" + layout)
            destination = area / "empty"
            destination.mkdir(mode=0o710)
            os.chown(destination, -1, group)
            destination.chmod(0o2710)
            subprocess.run(["setfacl", "-m", "d:u:65534:r-x", destination], check=True, env=env)
            original = cfg.read_bytes()
            access = subprocess.check_output(["getfacl", "-cp", destination], env=env)
            attributes = destination.stat()
            argv = ["install-location", "adopt", destination, "--config", cfg, "--layout", layout, "--apply"]
            run(crash_fixture, "--kill-adoption-at", "verify", *argv, expected=-9)
            assert cfg.read_bytes() == original
            previous_work, = destination.glob(".uedt-adopt-*")

            def check_access():
                current = destination.stat()
                assert (current.st_ino, current.st_uid, current.st_gid, current.st_mode) == (
                    attributes.st_ino, attributes.st_uid, attributes.st_gid, attributes.st_mode)
                assert subprocess.check_output(["getfacl", "-cp", destination], env=env) == access

            check_access()
            clear_interrupted(cfg, destination, area, layout=layout, delete=layout == "simple")
            run(launcher, *argv)
            assert not previous_work.exists()
            check_access()
            install = destination if layout == "simple" else destination / release
            child = destination / ".uedt-simple" if layout == "simple" else destination / release.parts[0]
            file = install / "version.txt"
            assert file.stat().st_gid == group and child.stat().st_gid == group
            assert child.stat().st_mode & stat.S_ISGID
            assert b"user:65534:r-x" in subprocess.check_output(["getfacl", "-ncp", file], env=env)
            assert b"default:user:65534:r-x" in subprocess.check_output(["getfacl", "-ncp", child], env=env)
            run(launcher, "doctor", "--verify-install", "--config", cfg)

            area, cfg = setup("restart-damage-" + layout)
            destination = area / "empty"
            destination.mkdir()
            original = cfg.read_bytes()
            argv = ["install-location", "adopt", destination, "--config", cfg, "--layout", layout, "--apply"]
            run(crash_fixture, "--kill-adoption-at", "before-configuration", *argv, expected=-9)
            installed = destination if layout == "simple" else destination / release
            (installed / "version.txt").write_bytes(b"changed by operator")
            extra = destination / "operator.txt"
            extra.write_bytes(b"preserve me")
            instructions = run(launcher, *argv, expected=1)
            assert cfg.read_bytes() == original and len(instructions.splitlines()) == 3
            assert (installed / "version.txt").read_bytes() == b"changed by operator" and extra.read_bytes() == b"preserve me"
            clear_interrupted(cfg, destination, area, layout=layout)
            backup, = area.glob("empty.manual-backup-*")
            assert (backup / "operator.txt").read_bytes() == b"preserve me"
            run(launcher, *argv)

        area, cfg = setup("download-killed")
        destination = area / "empty"
        destination.mkdir()
        original = cfg.read_bytes()
        argv = [launcher, "install-location", "adopt", str(destination), "--config", str(cfg), "--apply"]
        proxy = DownloadProxy(area, 0, port, bytes_per_second=None, forward_proxy=True)
        proxy.start()
        try:
            address = f"http://127.0.0.1:{proxy.server.server_port}"
            blocked = dict(env, HTTP_PROXY=address, http_proxy=address, NO_PROXY="", no_proxy="")
            route = "/releases/" + release.as_posix() + "/files/version.txt"
            with proxy.hold_file(route) as reached, (area / "killed.log").open("wb") as log:
                with subprocess.Popen(argv, env=blocked, stdout=log, stderr=log) as process:
                    try:
                        assert reached.wait(40) and process.poll() is None
                    finally:
                        if process.poll() is None:
                            process.kill()
                    assert process.wait(timeout=15) == -9
            previous_work, = destination.glob(".uedt-adopt-*")
            assert cfg.read_bytes() == original and (previous_work / ".owner").exists()
            clear_interrupted(cfg, destination, area, delete=True)
            with (area / "redownload.log").open("wb") as log:
                with subprocess.Popen(argv, env=blocked, stdout=log, stderr=log) as retry:
                    try:
                        with proxy.hold_file(route) as reached:
                            assert reached.wait(40)
                        assert retry.wait(timeout=30) == 0
                    finally:
                        if retry.poll() is None:
                            retry.kill()
            assert not previous_work.exists() and (destination / "version.txt").read_bytes() == b"1.0.0"
        finally:
            proxy.close()

        area, cfg = setup("forged-work")
        destination = area / "empty"
        destination.mkdir()
        original = cfg.read_bytes()
        argv = ["install-location", "adopt", destination, "--config", cfg, "--apply"]
        run(crash_fixture, "--kill-adoption-at", "verify", *argv, expected=-9)
        previous_work, = destination.glob(".uedt-adopt-*")
        marker = previous_work / ".owner"
        real_bytes = marker.read_bytes()
        private_data = previous_work / "payload" / "version.txt"
        assert private_data.read_bytes() == b"1.0.0"
        forged = json.loads(real_bytes)
        forged["proof"] = ("0" if forged["proof"][0] != "0" else "1") + forged["proof"][1:]
        marker.write_text(json.dumps(forged), encoding="utf-8")
        run(launcher, *argv, expected=1)
        assert private_data.read_bytes() == b"1.0.0" and cfg.read_bytes() == original

        marker.unlink()
        harmless = area / "external-owner.json"
        harmless.write_bytes(real_bytes)
        marker.symlink_to(harmless)
        run(launcher, *argv, expected=1)
        assert marker.is_symlink() and harmless.read_bytes() == real_bytes and private_data.exists()

        marker.unlink()
        run(launcher, *argv, expected=1)
        assert private_data.read_bytes() == b"1.0.0" and cfg.read_bytes() == original
        marker.write_bytes(real_bytes)
        marker.chmod(0o600)

        parked = area / "parked-work"
        previous_work.rename(parked)
        previous_work.symlink_to(parked, target_is_directory=True)
        run(launcher, *argv, expected=1)
        assert previous_work.is_symlink() and (parked / "payload" / "version.txt").exists()
        previous_work.unlink()
        parked.rename(previous_work)
        clear_interrupted(cfg, destination, area)
        run(launcher, *argv)
        assert not previous_work.exists()
