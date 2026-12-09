"""Published Linux adoption proof using the signed intranet fixture."""

import fcntl
import hashlib
import json
import os
from os import open as open_directory_fd
from pathlib import Path
import shlex
import shutil
import stat
import subprocess
import sys
import time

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

    def arguments(cfg, destination, layout="simple", confirmed=True):
        return ["install-location", "adopt", destination, "--config", cfg, "--layout", layout,
                *(["--confirm-stopped"] if confirmed else [])]

    def adopt(cfg, destination, *, layout="simple", apply=False, expected=0, confirmed=True):
        return run(launcher, *arguments(cfg, destination, layout, confirmed), *(["--apply"] if apply else []),
                   expected=expected, include_stderr=True)

    def doctor(cfg, expected=0):
        return run(launcher, "doctor", "--verify-install", "--config", cfg, expected=expected)

    def info(path):
        found = path.stat()
        return found.st_ino, found.st_uid, found.st_gid, found.st_mode

    def transition_store(area):
        store, = area.glob(".uedt-config-adoption-*")
        return store

    def transition_status(area):
        status, = area.glob(".uedt-transition-state-*")
        return status.read_text(encoding="ascii").splitlines()[-1][0]

    def previous_file(output, path):
        assert "직접 삭제 명령 rm -i -- " in output
        command = output.split("직접 삭제 명령 ", 1)[1].splitlines()[0]
        assert shlex.split(command) == ["rm", "-i", "--", str(path)]
        assert path.is_file()

    area, cfg = setup("simple")
    original = cfg.read_bytes()
    destination = area / "설치 경로 '$(touch INJECTED)'"
    destination.mkdir()
    manual = destination / "Demo.sh"
    manual.write_text("#!/bin/bash\nwhile :; do sleep 1; done\n", encoding="utf-8")
    manual.chmod(0o755)
    before = manual.read_bytes(), info(manual), info(destination)
    # A live process can hide exe and cwd even when its command line is readable.
    hide_process = ("import ctypes,time; assert ctypes.CDLL(None).prctl(4,0,0,0,0)==0; "
                    "print('ready',flush=True); time.sleep(30)")
    with subprocess.Popen([sys.executable, "-c", hide_process], cwd=area, env=env,
                          stdout=subprocess.PIPE, text=True, encoding="utf-8") as unrelated:
        try:
            assert unrelated.stdout.readline().strip() == "ready"
            assert unrelated.poll() is None
            for apply in (False, True):
                output = adopt(cfg, destination, apply=apply, expected=1, confirmed=False)
                assert output.startswith("FAIL ") and "실행 여부 확인 불가" in output and "\nmv " not in output
                assert "스트리밍 서비스나 실행 스크립트가 종료됐는지" in output and "--confirm-stopped" in output
            preview = adopt(cfg, destination)
            guidance = adopt(cfg, destination, apply=True, expected=1)
            assert cfg.read_bytes() == original and (manual.read_bytes(), info(manual), info(destination)) == before
        finally:
            unrelated.terminate()
            unrelated.wait(timeout=10)
    results.append("hidden-process-requires-operator-confirmation")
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
    original_settings, = transition_store(area).glob("settings-*")
    previous_file(output, original_settings)
    assert original_settings.read_bytes() == original and transition_status(area) == "D"
    assert "version=1.0.0" in doctor(cfg)
    assert (destination / "version.txt").read_bytes() == b"1.0.0"
    run(launcher, "run", "--no-launch", "--config", cfg)
    run(launcher, "service", "--once", "--config", cfg, expected=1)
    results.append("backup-then-adopt-simple")

    same_area, same_cfg = setup("manual-at-configured-path")
    same_path = same_area / "fixed"
    same_path.mkdir()
    raw_file = same_path / "manual.txt"
    raw_file.write_bytes(b"operator")
    settings = json.loads(same_cfg.read_bytes())
    settings["portableInstallLocations"] = {
        "simple/track/demo/prod/stable/linux-x64": {
            "installDirectory": str(same_path), "generation": "1" * 32
        }
    }
    same_cfg.write_text(json.dumps(settings), encoding="utf-8")
    original_same = same_cfg.read_bytes()
    guidance = adopt(same_cfg, same_path, apply=True, expected=1)
    assert same_cfg.read_bytes() == original_same and raw_file.read_bytes() == b"operator"
    paste_in_bash(next(line for line in guidance.splitlines() if line.startswith("mv ")), same_area, env)
    backup_same, = same_area.glob("fixed.manual-backup-*")
    adopt(same_cfg, same_path, apply=True)
    doctor(same_cfg)
    assert (backup_same / raw_file.name).read_bytes() == b"operator"
    results.append("manual-at-configured-path")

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

    service_area, service_cfg = setup("service-preview")
    service_path = service_area / "state/service/demo/prod/stable/linux-x64/service-state.json"
    service_path.parent.mkdir(parents=True)
    service_path.write_text(json.dumps({
        "schemaVersion": 2, "installationId": "a" * 64, "version": version,
        "phase": 0, "generation": "b" * 32
    }), encoding="utf-8")
    service_original = service_cfg.read_bytes()
    service_target = service_area / "new"
    for apply in (False, True):
        output = adopt(service_cfg, service_target, apply=apply, expected=1, confirmed=False)
        assert output.startswith("FAIL ") and "무인 서비스는 versioned" in output
    assert service_cfg.read_bytes() == service_original and not service_target.exists()
    service_target.mkdir()
    service_manual = service_target / "manual.txt"
    service_manual.write_bytes(b"operator data")
    for apply in (False, True):
        output = adopt(service_cfg, service_target, apply=apply, expected=1)
        assert output.startswith("FAIL ") and "무인 서비스는 versioned" in output and "\nmv " not in output
    assert service_cfg.read_bytes() == service_original and service_manual.read_bytes() == b"operator data"
    results.append("simple-service-preview-and-apply")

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

    identity = fixed / ".uedt-simple" / "identity.json"
    original_identity = identity.read_bytes()
    for field in ("manifestSha256", "stateSha256"):
        marker = json.loads(original_identity)
        marker[field] = "0" * 64
        identity.write_text(json.dumps(marker), encoding="utf-8")
        output = doctor(cfg, expected=1)
        assert output.startswith("FAIL ") and "표식 불일치 · identity.json" in output
    identity.write_bytes(original_identity)
    results.append("identity-marker-hashes")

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
        audit = doctor(cfg, expected=1)
        assert audit.startswith("FAIL path=") and f"version={version}" in audit and len(audit.splitlines()) == 1
    finally:
        path.write_bytes(signed)
    results.append("forged-server-signature")

    for mode in ("work-stays", "collision", "download-killed"):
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
                    work, = area.glob(".uedt-adopt-*")
                    work_identity = info(work)
                    if mode == "collision":
                        (destination / "operator.txt").write_bytes(b"preserve")
                    elif mode == "download-killed":
                        process.kill()
                        assert process.wait(timeout=15) == -9
                except BaseException:
                    process.kill()
                    process.wait(timeout=15)
                    raise
            if mode != "download-killed":
                try:
                    assert process.wait(timeout=30) == (1 if mode == "collision" else 0)
                    if mode == "collision":
                        assert (destination / "operator.txt").read_bytes() == b"preserve"
                finally:
                    if process.poll() is None:
                        process.kill()
                        process.wait(timeout=15)
        finally:
            proxy.close()
        assert info(work) == work_identity
        if mode == "work-stays":
            assert cfg.read_bytes() != before and str(work) in (area / "process.log").read_text(encoding="utf-8")
            doctor(cfg)
        else:
            assert cfg.read_bytes() == before
            if mode == "collision":
                adopt(cfg, destination, apply=True, expected=1)
                assert cfg.read_bytes() == before
            else:
                assert str(work) in adopt(cfg, destination)
                adopt(cfg, destination, apply=True)
                doctor(cfg)
            assert info(work) == work_identity
        results.append(mode)

    if crash_fixture:
        area, cfg = setup("shared-settings")
        shared_config = json.loads(cfg.read_bytes())
        shared_config["clientProfile"] = "general"
        cfg.write_text(json.dumps(shared_config), encoding="utf-8")
        shared_before = cfg.read_bytes()
        group = next((gid for gid in os.getgroups() if gid != os.getegid()), os.getegid())
        os.chown(cfg, -1, group)
        cfg.chmod(0o640)
        destination = area / "empty"
        output = adopt(cfg, destination, apply=True)
        store = transition_store(area)
        prior, = store.glob("settings-*")
        previous_file(output, prior)
        assert prior.read_bytes() == shared_before and transition_status(area) == "D"
        assert cfg.stat().st_gid == group and stat.S_IMODE(cfg.stat().st_mode) == 0o640
        # Hold both adoption locks to distinguish genuine lock-free reads from a lucky schedule.
        directory_lock = open_directory_fd(store, os.O_RDONLY | os.O_DIRECTORY)
        try:
            with cfg.open("rb") as settings_lock:
                fcntl.flock(directory_lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
                fcntl.flock(settings_lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
                calls = ([crash_fixture, "--read-adoption-gui-settings", cfg],
                         [launcher, "install-location", "show", "--config", cfg])
                processes = [subprocess.Popen(list(map(str, call)), env=env, stdout=subprocess.PIPE,
                                              stderr=subprocess.PIPE) for call in calls]
                try:
                    outputs = [process.communicate(timeout=15) for process in processes]
                    assert all(process.returncode == 0 for process in processes), outputs
                    assert outputs[0][0].strip() == b"demo" and os.fsencode(destination) in outputs[1][0]
                finally:
                    for process in processes:
                        if process.poll() is None:
                            process.kill()
                            process.wait(timeout=10)
        finally:
            os.close(directory_lock)
        results.append("completed-gui-cli-lock-free-read")

        for layout in ("simple", "versioned"):
            area, cfg = setup("rollback-after-save-" + layout)
            destination = area / "empty"
            destination.mkdir()
            install = destination if layout == "simple" else destination / release
            before_config = cfg.read_bytes()
            before_identity = info(cfg)
            output = run(crash_fixture, "--change-adoption-after-save", "payload", install, cfg,
                         *arguments(cfg, destination, layout), "--apply", expected=1, include_stderr=True)
            assert output.startswith("FAIL ") and len(output.splitlines()) == 1
            assert "원래 설정으로 되돌렸습니다" in output and "해시 변경" in output
            assert cfg.read_bytes() == before_config and info(cfg) == before_identity
            assert (install / "version.txt").read_bytes() == b"1.0.0operator data"
            store = transition_store(area)
            retained, = store.glob("settings-*")
            previous_file(output, retained)
            assert retained.read_bytes() != before_config and list(area.glob(".uedt-adopt-*"))
            assert list(store.glob("recovered-*.log")) and transition_status(area) == "D"
            results.append("rollback-after-save-" + layout)

        area, cfg = setup("rollback-conflict")
        destination = area / "empty"
        original_config = cfg.read_bytes()
        output = run(crash_fixture, "--change-adoption-after-save", "rollback-conflict", destination, cfg,
                     *arguments(cfg, destination), "--apply", expected=1, include_stderr=True)
        assert output.startswith("FAIL ") and len(output.splitlines()) == 1
        store = transition_store(area)
        backup, = store.glob("settings-*")
        assert "설정 되돌림 실패" in output and str(store) in output
        assert backup.read_bytes() == original_config and cfg.read_bytes() == b"operator configuration"
        assert list(store.glob("transition-*.json")) and transition_status(area) == "P"
        assert (destination / "version.txt").read_bytes() == b"1.0.0operator data"
        results.append("rollback-conflict-preserved")

        for phase in ("journal-pending", "after-config-replace", "during-config-recheck",
                      "before-journal-complete", "before-journal-cleanup"):
            for layout in ("simple", "versioned"):
                area, cfg = setup(phase + "-" + layout)
                destination = area / "empty"
                destination.mkdir()
                prior = cfg.read_bytes()
                prior_identity = info(cfg)
                run(crash_fixture, "--kill-adoption-at", phase, *arguments(cfg, destination, layout),
                    "--apply", expected=-9)
                store = transition_store(area)
                journal, = store.glob("transition-*.json")
                state = json.loads(journal.read_bytes())
                assert state["phase"] == "pending" and state["originalSha256"] and state["replacementSha256"]
                assert state["targetDirectory"]["inode"] and state["target"].startswith(str(destination))
                committed = phase == "before-journal-cleanup"
                assert bool(list(store.glob("completed-*"))) == committed
                assert transition_status(area) == "P"
                after_crash = cfg.read_bytes()
                assert (after_crash == prior) == (phase == "journal-pending")

                if phase == "journal-pending" and layout == "simple":
                    lock = open_directory_fd(store, os.O_RDONLY | os.O_DIRECTORY)
                    try:
                        fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
                        with subprocess.Popen([launcher, "--portable-install-info", "--config", str(cfg)],
                                              env=env, stdout=subprocess.PIPE, stderr=subprocess.PIPE) as reader:
                            try:
                                time.sleep(0.65)
                                assert reader.poll() is None
                                fcntl.flock(lock, fcntl.LOCK_UN)
                                stdout, stderr = reader.communicate(timeout=15)
                                assert reader.returncode == 0 and json.loads(stdout)["schemaVersion"] == 1
                                result = (stdout + stderr).decode("utf-8")
                            finally:
                                if reader.poll() is None:
                                    reader.kill()
                                    reader.wait(timeout=10)
                    finally:
                        os.close(lock)
                    results.append("pending-reader-retries-exclusively")
                elif layout == "simple":
                    result = run(launcher, "--portable-install-info", "--config", cfg, include_stderr=True)
                else:
                    result = run(launcher, "install-location", "show", "--config", cfg, include_stderr=True)
                assert journal.exists() and transition_status(area) == "D"
                assert bool(list(store.glob("completed-*"))) == committed
                if committed:
                    assert cfg.read_bytes() == after_crash and "RECOVERED" not in result
                    doctor(cfg)
                else:
                    assert cfg.read_bytes() == prior and info(cfg) == prior_identity
                    receipts = list(store.glob("recovered-*.log"))
                    assert len(receipts) == 1 and "RECOVERED" in receipts[0].read_text(encoding="utf-8")
                    recovered = [line for line in result.splitlines() if line.startswith("RECOVERED")]
                    assert len(recovered) == 1 and str(receipts[0]) in recovered[0]
                retained, = store.glob("settings-*")
                previous_file(result, retained)
                key = "originalSha256" if committed else "replacementSha256"
                assert hashlib.sha256(retained.read_bytes()).hexdigest().upper() == state[key]
                assert list(area.glob(".uedt-adopt-*"))
                results.append(phase + "-" + layout)

        for mode in ("candidate", "candidate-inode", "cleanup"):
            area, cfg = setup("settings-artifact-" + mode)
            prior = cfg.read_bytes()
            destination = area / "empty"
            output = run(crash_fixture, "--change-adoption-settings-artifact", mode, cfg,
                         *arguments(cfg, destination), "--apply", expected=0 if mode == "cleanup" else 1,
                         include_stderr=True)
            store = transition_store(area)
            retained = sorted(store.glob("settings-*"))
            if mode != "cleanup":
                assert not list(store.glob("transition-*.json"))
                assert cfg.read_bytes() == prior and "설정이나 전환 파일이 바뀌었습니다" in output
                assert len(retained) == (1 if mode == "candidate" else 2)
            else:
                assert output.startswith("OK ") and "설치 전환 작업 파일 보존" in output
                assert transition_status(area) == "D" and list(store.glob("transition-*.json"))
                assert "rm -i" not in output
                assert len(retained) == 2 and all(path.read_bytes() == prior for path in retained)
                assert info(retained[0]) != info(retained[1])
                doctor(cfg)
            results.append("settings-artifact-" + mode)

        for mode in ("payload", "parent", "root"):
            area, cfg = setup("last-check-" + mode)
            destination = area / "parent/empty"
            destination.mkdir(parents=True)
            prior_config = cfg.read_bytes()
            prior_root = info(destination)
            output = run(crash_fixture, "--change-adoption-before-save", mode, destination,
                         *arguments(cfg, destination), "--apply", expected=1, include_stderr=True)
            assert output.startswith("FAIL ") and cfg.read_bytes() == prior_config
            assert (info(destination) != prior_root) == (mode == "root")
            if mode == "payload":
                assert (destination / "version.txt").read_bytes() == b"1.0.0operator data"
                assert "해시 변경" in output
            else:
                assert (destination / "version.txt").read_bytes() == b"1.0.0"
                if mode == "parent":
                    assert list((area / "parent-relocated").glob(".uedt-adopt-*"))
                else:
                    assert info(destination.with_name(destination.name + "-relocated")) == prior_root
                assert "설치 폴더가 바뀌었습니다" in output
            results.append("last-check-" + mode)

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
            work, = area.glob(".uedt-adopt-*")
            work_identity = info(work)
            adopt(cfg, destination, layout=layout, apply=True)
            assert info(work) == work_identity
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


def prove_shared_settings_read(launcher, cfg, destination):
    """Run as a group member with no access to the producer's private journal."""
    store, = cfg.parent.glob(".uedt-config-adoption-*")
    assert cfg.stat().st_uid != os.geteuid()
    assert stat.S_IMODE(cfg.stat().st_mode) == 0o640 and os.access(cfg, os.R_OK)
    assert not os.access(store, os.X_OK)
    common = ["--config", str(cfg)]
    show = subprocess.run([launcher, "install-location", "show", *common],
                          capture_output=True, text=True, encoding="utf-8", check=True, timeout=15)
    doctor = subprocess.run([launcher, "doctor", "--summary", "--format", "json", *common],
                            capture_output=True, text=True, encoding="utf-8", check=True, timeout=15)
    report = json.loads(doctor.stdout)
    assert destination in show.stdout
    assert report["configReadable"] and any(destination in line for line in report["installLocation"])
    return {"show": True, "doctor": True, "readerUid": os.geteuid(), "settingsOwner": cfg.stat().st_uid,
            "privateJournalAccessible": False}


if __name__ == "__main__":
    if len(sys.argv) != 4:
        raise SystemExit("Usage: install_adoption_fixture.py LAUNCHER SHARED_CONFIG EXPECTED_INSTALL_PATH")
    sys.stdout.write(json.dumps(prove_shared_settings_read(sys.argv[1], Path(sys.argv[2]), sys.argv[3])) + "\n")
