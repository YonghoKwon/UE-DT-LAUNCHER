#!/usr/bin/env python3
"""Exercise uninstall with a real portable guide enrollment and a local signed app."""

import argparse
import base64
import fcntl
import hashlib
import json
import os
from pathlib import Path
import runpy
import shutil
import subprocess
import sys
import time
import zipfile

from ci_text import configure_console
from promotion_fixture_support import promote


configure_console()
helpers = runpy.run_path(str(Path(__file__).with_name("test-linux-portable-install.py")))
run = helpers["run"]
sha256 = helpers["sha256"]
snapshot_tree = helpers["snapshot_tree"]
repo = helpers["REPO"]


def wait_for_marker(path):
    deadline = time.monotonic() + 30
    while not path.exists() and time.monotonic() < deadline:
        time.sleep(0.1)
    assert path.is_file(), path


def test(launcher, server, root, authority, legacy, developer, mount_control):
    fixtures = root / "fixtures"
    fixtures.mkdir(mode=0o700)
    home = root / "home"
    home.mkdir(mode=0o700)
    (home / "data").mkdir(mode=0o700)
    install, request = root / "portable", root / "requests"
    config = install / "launcher.config.json"
    signing, public = fixtures / "release.pem", fixtures / "release-public.pem"
    run([str(launcher), "generate-signing-key", "--private-key", str(signing), "--public-key", str(public)], root)
    archive = fixtures / "launcher-linux-x64.tar.gz"
    if legacy is None:
        with helpers["write_tar"](archive) as bundle:
            bundle.add(str(launcher), arcname="UeDtLauncher")
    else:
        expected = legacy.with_name(legacy.name + ".sha256").read_text(encoding="ascii").split()[0]
        assert sha256(legacy) == expected
        print("Legacy Linux archive SHA-256", expected)
        with zipfile.ZipFile(legacy) as approved:
            archive.write_bytes(approved.read(archive.name))
            inner = approved.read(archive.name + ".sha256").decode("ascii").split()[0]
            assert sha256(archive) == inner
    (fixtures / (archive.name + ".sha256")).write_text(f"{sha256(archive)}  {archive.name}\n", encoding="ascii")
    for name in ("rollout-linux-install.py", "install-linux-portable.py", "operator_error.py"):
        shutil.copyfile(repo / "scripts" / name, fixtures / name)
    pem = public.read_text(encoding="utf-8")
    spki = base64.b64decode("".join(pem.strip().splitlines()[1:-1]))
    upload = root / "upload"
    upload.mkdir(mode=0o700)
    if legacy is None:
        (upload / "launcher-linux-x64.zip").touch(mode=0o600)
    else:
        shutil.copyfile(legacy, upload / "launcher-linux-x64.zip")
        (upload / "launcher-linux-x64.zip").chmod(0o600)
    (upload / "company-enrollment.json").touch(mode=0o600)
    with helpers["enrollment_server"](server, root, signing, authority) as (origin, settings):
        def serve(*args):
            return run([str(server), *map(str, args), "--config", str(settings)], root)

        (upload / "company-enrollment.json").write_text(json.dumps({
            "schemaVersion": 1, "serverUrl": origin, "projectId": "demo", "environment": "prod",
            "channel": "stable", "role": "general", "signingKeyId": "installer-proof", "publicKeyPem": pem,
            "publicKeySha256": hashlib.sha256(spki).hexdigest(),
        }), encoding="utf-8")
        incoming = (authority or root / "store") / "incoming" / "demo"
        incoming.mkdir(parents=True)
        package = incoming / "demo.zip"
        with zipfile.ZipFile(package, "x") as bundle:
            bundle.writestr("game.sh", "#!/bin/sh\nsleep 4\n")
            if mount_control:
                bundle.writestr("Content/Paks/managed.bin", b"managed mount proof\n")
        run([str(launcher), "release-metadata", "--zip", str(package), "--project-id", "demo", "--version", "1.0.0",
             "--platform", "linux-x64", "--entry-point", "game.sh", "--output", str(incoming / "release.json")], root)
        job = json.loads(serve("ingest", incoming))
        serve("approve", job["id"])
        promote(lambda *args: run([str(server), *map(str, args)], root), settings, "demo", "1.0.0", "linux-x64")
        if legacy is not None:
            update = incoming.with_name("update")
            run([sys.executable, "-B", str(repo / "tools" / "package-launcher-update.py"),
                 "--general", str(launcher), "--developer", str(developer), "--output", str(update)], root)
            metadata = json.loads((update / "release.json").read_text(encoding="utf-8"))
            assert metadata["version"] == "1.2.2"
            job = json.loads(serve("ingest", update))
            serve("approve", job["id"])
            promote(lambda *args: run([str(server), *map(str, args)], root), settings, "ue-dt-launcher", "1.2.2", "linux-x64")

        active_assets, active_upload = fixtures, upload

        def enroll(name):
            setup = [sys.executable, "-I", "-B", str(active_assets / "rollout-linux-install.py"), str(active_assets), str(active_upload),
                     str(install), str(config), str(request), name]
            assert "등록 요청을 운영자에게 전달" in run(setup, root)
            enrollment, = request.glob("*.enroll.json")
            approve = ["client-enroll", "--request", enrollment, "--address", "127.0.0.1", "--grant", "demo:prod:stable"]
            preview = json.loads(serve(*approve, "--dry-run"))
            serve(*approve, "--confirm", preview["fingerprint"])
            assert "등록 완료 · 온라인 점검 통과" in run(setup, root)

        binary = install / "UeDtLauncher"
        active = binary

        def command(*args, expected=0):
            executable = active if args[0] == "uninstall" else binary
            return run([str(executable), *args, "--config", str(config)], root, expected=expected)

        def activate_slot():
            if legacy is None or active_assets != fixtures:
                return binary
            base = json.loads(run([str(binary), "--build-info"], root))
            assert base["version"].startswith("1.2.1+"), base
            for _ in range(6):
                command("run", "--no-launch")
                path = Path(command("--active-launcher-path").strip())
                if path.is_file() and "launcher-versions" in path.parts:
                    info = json.loads(run([str(path), "--build-info"], root))
                    assert info["version"].startswith("1.2.2+"), info
                    print("Active", path, json.dumps(info))
                    return path
                time.sleep(1)
            raise AssertionError("The installed 1.2.1 launcher did not activate the 1.2.2 slot.")

        def plan(*args, expected=0):
            return json.loads(command("uninstall", "--plan", "--format", "json", *args, expected=expected))["plan"]

        def paths(value, remove):
            return {Path(item["path"]) for item in value["entries"] if item["remove"] == remove}

        enroll("remove-first")
        initial_install = command("run", "--no-launch")
        print(initial_install)
        active = activate_slot()
        if legacy is None:
            original_key, = (home / "data").rglob("remove-first.keycred")
            original_hash = sha256(original_key)
            elsewhere = home / "other-data"
            elsewhere.mkdir(mode=0o700)
            env = dict(os.environ, HOME=str(home), XDG_DATA_HOME=str(elsewhere))
            other_key = elsewhere / "UE-DT Launcher/credentials/remove-first.keycred"
            for has_other in (False, True):
                if has_other:
                    subprocess.run([str(binary), "credential", "keygen", "--name", "remove-first", "--key-id", "different-key",
                                    "--storage", "portable", "--public-out", str(home / "other-public.json")],
                                   env=env, cwd=root, check=True, capture_output=True)
                    other_hash = sha256(other_key)
                    assert other_hash != original_hash
                result = subprocess.run([str(active), "uninstall", "--plan", "--format", "json", "--config", str(config)],
                                        env=env, cwd=root, capture_output=True, text=True, encoding="utf-8")
                assert result.returncode == 4, result.stdout + result.stderr
                mismatch = json.loads(result.stdout)["plan"]
                assert any("XDG_DATA_HOME" in reason for reason in mismatch["blocks"])
                assert not paths(mismatch, True) & {original_key, other_key}
                assert sha256(original_key) == original_hash
                assert sha256(other_key) == other_hash if has_other else not other_key.exists()
            assert original_key in paths(plan(), True)
            receipt = install / ".linux-enrollment.json"
            saved_receipt = receipt.read_bytes()
            try:
                previous_format = json.loads(saved_receipt)
                del previous_format["dataHome"]
                receipt.write_text(json.dumps(previous_format), encoding="utf-8")
                assert original_key in paths(plan(), True)
            finally:
                receipt.write_bytes(saved_receipt)
            print("PASS credential plans bind the data home and preserve earlier receipt compatibility")
        if legacy is not None:
            unexpected = active.parent / "isolated-fallback-fixture.txt"
            unexpected.write_text("fixture file outside the signed slot inventory", encoding="utf-8")
            try:
                fallback = command("run", "--no-launch")
                assert "Already up to date" in fallback, fallback
                command("--active-launcher-path", expected=1)
                diagnosis = json.loads(command("doctor", "--summary", "--format", "json"))
                assert diagnosis["version"].startswith("1.2.1+"), diagnosis
            finally:
                unexpected.unlink()
            active = activate_slot()
            print("PASS legacy launcher fallback and signed slot reactivation")
        application, = install.rglob("game.sh")
        with subprocess.Popen([str(application)], cwd=application.parent) as running:
            assert running.poll() is None
            assert plan(expected=4)["blocks"]
            assert running.wait(timeout=10) == 0
        if mount_control:
            asset = application.parent / "Content" / "Paks" / "managed.bin"
            eligible = plan("--remove-apps")
            assert asset in paths(eligible, True)
            (mount_control / "attach").touch()
            try:
                wait_for_marker(mount_control / "mounted")
                assert asset.stat().st_dev != application.stat().st_dev
                mounted_before = snapshot_tree([asset.parent])
                fenced = plan("--remove-apps")
                assert asset in paths(fenced, False) and asset not in paths(fenced, True)
                command("uninstall", "--remove-apps", "--confirmation", eligible["confirmation"], expected=4)
                assert snapshot_tree([asset.parent]) == mounted_before
                print("PASS nested independent-filesystem mount preserved")
            finally:
                (mount_control / "detach").touch()
                wait_for_marker(mount_control / "unmounted")
        user = application.with_name("user.txt")
        user.write_text("preserve", encoding="utf-8")
        outside = upload / "outside.txt"
        outside.write_text("untouched", encoding="utf-8")
        hardlink = application.with_name("user-hardlink.txt")
        symlink = application.with_name("user-symlink.txt")
        os.link(outside, hardlink)
        symlink.symlink_to(outside)
        diagnostic = config.with_name(config.name + ".doctor.json")
        state_directory = install / "launcher-update-state"
        state_directory.mkdir(mode=0o700, exist_ok=True)
        session_lock = state_directory / "general.session.lock"
        if session_lock.exists():
            assert session_lock.stat().st_size == 0
            session_lock.unlink()
        session_lock.touch(mode=0o600)
        session_lock.chmod(0o664)
        for other_link in (session_lock.with_suffix(".linked"), session_lock.with_suffix(".outside")):
            if other_link.suffix == ".linked":
                os.link(session_lock, other_link)
            else:
                session_lock.rename(other_link)
                session_lock.symlink_to(other_link)
            before_unsafe = snapshot_tree([install, request, home])
            rejected = plan(expected=4)
            denied = command("uninstall", "--confirmation", rejected["confirmation"], expected=4)
            assert str(session_lock) in denied, denied
            assert snapshot_tree([install, request, home]) == before_unsafe, "refused removal changed existing files"
            if session_lock.is_symlink():
                session_lock.unlink()
                other_link.rename(session_lock)
            else:
                other_link.unlink()
        print("PASS hard-linked and symbolic session locks refuse removal without a change")
        preserved_report = sha256(diagnostic)
        protected = snapshot_tree([upload, fixtures])
        initial_tree = snapshot_tree([install, request, home])
        default = plan()
        assert snapshot_tree([install, request, home]) == initial_tree, "planning changed the tree"
        assert diagnostic in paths(default, False) and application.parent in paths(default, False)
        command("uninstall", "--confirmation", "wrong", expected=4)
        command("uninstall", expected=4)
        with (install / ".linux-enrollment.lock").open("rb") as held:
            fcntl.flock(held, fcntl.LOCK_EX | fcntl.LOCK_NB)
            command("uninstall", "--confirmation", default["confirmation"], expected=4)
        assert snapshot_tree([install, request, home]) == initial_tree
        assert diagnostic in paths(plan("--remove-support-logs"), True)

        other = config.with_name("other.json")
        other.write_bytes(config.read_bytes())
        shared = plan("--remove-apps", expected=0 if legacy is None else 4)
        assert application not in paths(shared, True)
        assert application.parent in paths(shared, False)
        command("uninstall", "--confirmation", default["confirmation"], expected=4)
        other.unlink()
        state_directory.chmod(0o775)
        if legacy is not None:
            active.parent.chmod(0o775)
        previous_modes = snapshot_tree([install, request, home])
        default = plan()
        assert snapshot_tree([install, request, home]) == previous_modes
        listing = command("uninstall", "--confirmation", default["confirmation"])
        print(listing)
        assert sha256(diagnostic) == preserved_report and application.exists()
        assert snapshot_tree([upload, fixtures]) == protected
        assert not config.exists() and not (install / "UeDtLauncher").exists()
        assert not session_lock.exists(), "session lock created during removal was left behind"
        assert not state_directory.exists(), "legacy launcher update state was left behind"
        assert not active.exists()
        if legacy is not None:
            assert not active.parent.exists(), "confirmed launcher slot still has files"

        if legacy is not None:
            active_assets, active_upload = root / "current-assets", root / "current-upload"
            active_assets.mkdir(mode=0o700)
            active_upload.mkdir(mode=0o700)
            current_archive = active_assets / archive.name
            with helpers["write_tar"](current_archive) as bundle:
                bundle.add(str(launcher), arcname="UeDtLauncher")
            checksum = active_assets / (archive.name + ".sha256")
            checksum.write_text(f"{sha256(current_archive)}  {archive.name}\n", encoding="ascii")
            for name in ("rollout-linux-install.py", "install-linux-portable.py", "operator_error.py"):
                shutil.copyfile(fixtures / name, active_assets / name)
            with zipfile.ZipFile(active_upload / "launcher-linux-x64.zip", "x") as approved:
                approved.write(current_archive, current_archive.name)
                approved.write(checksum, checksum.name)
            shutil.copyfile(upload / "company-enrollment.json", active_upload / "company-enrollment.json")
            # A path that was emptied and deleted cannot be recreated and then
            # mistaken for something the successful removal actually retained.
            absent = active.parent.parent
            assert not absent.exists()
            absent.mkdir()
            denied = run([sys.executable, "-I", "-B", str(active_assets / "rollout-linux-install.py"), str(active_assets),
                          str(active_upload), str(install), str(config), str(request), "unapproved-reinstall"],
                         root, expected=1)
            assert "기존 경로를 보존했습니다" in denied and not config.exists()
            absent.rmdir()
        request.mkdir(mode=0o700, exist_ok=True)
        leftover = request / "remove-first@172.20.0.5.enroll.json"
        leftover.write_text('{"leftover":true}\n', encoding="utf-8")
        blocked = run([sys.executable, "-I", "-B", str(active_assets / "rollout-linux-install.py"), str(active_assets),
                       str(active_upload), str(install), str(config), str(request), "remove-second"],
                      root, expected=1)
        assert "기존 경로를 보존했습니다" in blocked and str(request) in blocked and leftover.name in blocked, blocked
        assert leftover.exists() and not config.exists()
        leftover.unlink()
        enroll("remove-second")
        archived, = install.glob("launcher.config.json.previous-*.doctor.json")
        assert sha256(archived) == preserved_report
        before_recognition = application.stat().st_ino, sha256(application)
        recognition = command("run", "--no-launch")
        print(recognition)
        assert before_recognition == (application.stat().st_ino, sha256(application))
        assert "Already up to date" in recognition or "이미 최신" in recognition
        active = activate_slot()
        with application.open("r+b"):
            busy = plan("--remove-apps", "--remove-support-logs")
            assert application in paths(busy, True), [
                entry for entry in busy["entries"] if entry["path"].startswith(str(application.parent))
            ]
            partial = command("uninstall", "--remove-apps", "--remove-support-logs",
                              "--confirmation", busy["confirmation"], expected=3)
            assert "일부 남음" in partial and application.exists() and config.exists() and active.exists()
            print(partial)
        selected = plan("--remove-apps", "--remove-support-logs")
        assert application in paths(selected, True) and {user, hardlink, symlink} <= paths(selected, False)
        print(command("uninstall", "--remove-apps", "--remove-support-logs", "--confirmation", selected["confirmation"]))
        assert not active.exists() and not application.exists() and not diagnostic.exists()
        assert user.read_text(encoding="utf-8") == "preserve" and hardlink.read_text(encoding="utf-8") == "untouched"
        assert symlink.is_symlink() and symlink.resolve() == outside
        assert snapshot_tree([upload, fixtures]) == protected

        enroll("remove-third")
        active = activate_slot()
        user_only = plan()
        assert application.parent in paths(user_only, False)
        command("uninstall", "--confirmation", user_only["confirmation"])
        assert user.read_text(encoding="utf-8") == "preserve"

        # Change the next registration's initial app location. This rewrites
        # the settings without rewriting the diagnosis from enrollment.
        install, request = root / "relocation-portable", root / "relocation-requests"
        config = install / "launcher.config.json"
        binary = install / "UeDtLauncher"
        diagnostic = config.with_name(config.name + ".doctor.json")
        enroll("remove-fourth")
        active = activate_slot()
        prior_diagnosis = sha256(diagnostic)
        original_configuration = sha256(config)
        relocated = root / "new-app-location"
        relocated.mkdir(mode=0o700)
        command("install-location", "set", str(relocated), "--layout", "simple", "--error-details")
        assert sha256(config) != original_configuration and sha256(diagnostic) == prior_diagnosis
        after_change = plan()
        command("uninstall", "--confirmation", after_change["confirmation"])
        assert sha256(diagnostic) == prior_diagnosis
        enroll("remove-fifth")
        assert any(sha256(path) == prior_diagnosis for path in install.glob("launcher.config.json.previous-*.doctor.json"))
        assert json.loads(config.read_text(encoding="utf-8"))["security"]["credentialName"] == "remove-fifth"
        print("PASS retained diagnostic after location change and re-enrollment")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--launcher", type=Path, required=True)
    parser.add_argument("--server", type=Path, required=True)
    parser.add_argument("--work", type=Path, required=True)
    parser.add_argument("--authority", type=Path)
    parser.add_argument("--legacy-zip", type=Path)
    parser.add_argument("--developer", type=Path)
    parser.add_argument("--mount-control", type=Path, help="optional control directory for the isolated Rocky mount fixture")
    args = parser.parse_args()
    if os.geteuid() == 0 or not args.work.is_absolute():
        parser.error("Use a dedicated ordinary test account and an absolute test directory.")
    if bool(args.legacy_zip) != bool(args.developer):
        parser.error("Pass the verified 1.2.1 ZIP and the current Developer publish together.")
    args.work.mkdir(mode=0o700)
    test(args.launcher.resolve(), args.server.resolve(), args.work, args.authority, args.legacy_zip, args.developer, args.mount_control)
    print("PASS portable uninstall")
