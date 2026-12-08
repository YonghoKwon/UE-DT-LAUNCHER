"""Published Linux adoption proof using the signed intranet fixture."""

import fcntl
import json
import os
from pathlib import Path
import pty
import select
import subprocess
import time
import uuid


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


def prove_install_adoption(run, launcher, root, config, env):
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
    before = {item.relative_to(destination): item.stat().st_mtime_ns for item in destination.rglob("*")}
    preview = adopt(cfg, destination)
    assert "수동 배포 파일 있음" in preview and "쓰기 가능" in preview and "소유자 UID" in preview
    assert "service 미지원" in preview and "비운 뒤 같은 명령" in preview
    assert "비운 뒤 같은 명령" in adopt(cfg, destination, apply=True, expected=1)
    assert cfg.read_bytes() == original and not (area / "state").exists() and not (area / "logs").exists()
    assert before == {item.relative_to(destination): item.stat().st_mtime_ns for item in destination.rglob("*")}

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

    # Hold a competing reader's flock. Commit reaches the config replacement only
    # after installation; the original bytes survive and retry reuses the signed target.
    with cfg.open("rb") as lock:
        fcntl.flock(lock, fcntl.LOCK_SH)
        adopt(cfg, destination, apply=True, expected=1)
    assert cfg.read_bytes() == original and (destination / "version.txt").read_bytes() == b"1.0.0"
    assert "런처 관리 폴더" in adopt(cfg, destination)
    outcome = adopt(cfg, destination, apply=True)
    assert outcome.startswith("OK ") and "version=1.0.0" in outcome and len(outcome.splitlines()) == 1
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

    area, cfg = setup("versioned")
    run(launcher, "run", "--config", cfg, "--no-launch")
    retained = area / "original" / release
    (retained / "operator.log").write_text("keep", encoding="utf-8")
    target = area / "empty"
    target.mkdir()
    assert "빈 폴더" in adopt(cfg, target, layout="versioned")
    assert adopt(cfg, target, layout="versioned", apply=True).startswith("OK ")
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
