#!/usr/bin/env python3
"""Exercise policy commands on the installed Rocky dt-setup fixture."""

import json
import os
from pathlib import Path
import pwd
import stat
import subprocess
import sys
import tempfile
import zipfile


STORE = Path("/dt/store")
CONFIG = Path("/dt/config/server.json")
ACTIVE = Path("/dt/publish/dt-current")
SERVER = ACTIVE / "server-linux-x64/UeDtLauncher.DistributionServer"
LAUNCHER = ACTIVE / "linux-x64/UeDtLauncher"


def run(*args):
    result = subprocess.run([str(arg) for arg in args], stdout=subprocess.PIPE,
                            stderr=subprocess.STDOUT, timeout=90)
    assert result.returncode == 0, result.stdout.decode("utf-8", "replace")
    return result.stdout


def server(*args):
    return json.loads(run(SERVER, *args, "--config", CONFIG).decode("utf-8"))


def publish(project, version):
    upload = STORE / "incoming" / (project + "-" + version)
    upload.mkdir()
    archive = upload / "fixture.zip"
    with zipfile.ZipFile(str(archive), "w") as package:
        package.writestr("game.sh", "#!/bin/sh\nexit 0\n")
    run(LAUNCHER, "release-metadata", "--zip", archive, "--project-id", project, "--version", version,
        "--platform", "linux-x64", "--entry-point", "game.sh", "--output", upload / "release.json")
    receipt = server("ingest", upload)
    assert receipt["state"] == "pending", receipt["state"]
    run(SERVER, "approve", receipt["id"], "--config", CONFIG)


def change(backup, *args):
    original = CONFIG.read_bytes()
    preview = server("retention-policy", *args)
    assert CONFIG.read_bytes() == original
    applied = server("retention-policy", *args, "--confirm", preview["confirmation"])
    assert backup.read_bytes() == original and applied == preview["proposed"]
    return preview


def main(setup):
    assert Path("/.dockerenv").exists() and pwd.getpwuid(os.getuid()).pw_name == "uedt-fixture", "Fixture only"
    original = CONFIG.read_bytes()
    config = json.loads(original.decode("utf-8"))
    assert config["root"] == str(STORE) and config["publicUrl"] == "http://updates.test", "Fixture only"
    assert run("findmnt", "-nro", "FSTYPE", "-M", "/dt").strip() == b"xfs"
    for project in ("alpha", "beta"):
        for version in ("1.0.0", "2.0.0", "3.0.0"):
            publish(project, version)

    head = (STORE / "authority/HEAD").read_bytes()
    backup = CONFIG.with_name(CONFIG.name + ".bak")
    assert not backup.exists(), "Expected a new fixture"
    assert server("release", "prune", "--dry-run")["plan"]["candidates"] == []
    original_mode = stat.S_IMODE(CONFIG.stat().st_mode)
    CONFIG.chmod(0o640)
    try:
        first = change(backup, "set", "--project", "alpha", "--max-releases-per-track", "1")
        second = change(backup, "set", "--project", "beta", "--max-releases-per-track", "2", "--archive-days", "0")
        assert (first["currentArchiveCandidates"], first["archiveCandidates"]) == (0, 2)
        assert (second["currentArchiveCandidates"], second["archiveCandidates"]) == (2, 3)
        assert stat.S_IMODE(CONFIG.stat().st_mode) == 0o640 and stat.S_IMODE(backup.stat().st_mode) == 0o640
        view = server("retention-policy", "show")
        projects = {row["projectId"]: row for row in view["projects"]}
        assert projects["alpha"]["effective"] == {"maxReleasesPerTrack": 1, "archiveDays": 7}
        assert projects["beta"]["effective"] == {"maxReleasesPerTrack": 2, "archiveDays": 0}
        plan = server("release", "prune", "--dry-run")["plan"]
        assert [(row["track"], row["published"], row["planned"]) for row in plan["tracks"]] == [
            ("alpha/prod/stable/linux-x64", 3, 2), ("beta/prod/stable/linux-x64", 3, 1)]
        assert [row["releaseId"] for row in plan["candidates"]] == [
            "alpha/prod/stable/1.0.0/linux-x64", "alpha/prod/stable/2.0.0/linux-x64", "beta/prod/stable/1.0.0/linux-x64"]
        assert (STORE / "authority/HEAD").read_bytes() == head
        assert len(list((STORE / "releases").rglob("publication.json"))) == 6
        configured = CONFIG.read_bytes()
        print(run(setup, "verify").decode("utf-8").strip())
        assert CONFIG.read_bytes() == configured
        change(backup, "unset", "--project", "alpha")
        assert server("retention-policy", "show")["projects"][0]["effective"]["maxReleasesPerTrack"] == 10
        assert (STORE / "authority/HEAD").read_bytes() == head
        print("PASS G3 alpha 3→1 (2 candidates), beta 3→2 (1 candidate), verify and config-only apply/unset")
    finally:
        # Restore the synthetic configuration before the harness tests the older bundle.
        CONFIG.write_bytes(original)
        CONFIG.chmod(original_mode)
        if backup.exists():
            backup.unlink()

    runner = (sys.executable, "-B", "/dt/tools/dt-setup-cron.py")
    run(*runner, "stop")
    config_mode = stat.S_IMODE(CONFIG.parent.stat().st_mode)
    try:
        with tempfile.TemporaryDirectory(prefix="policy-plan-", dir="/dt") as fixture:
            plan_path = Path(fixture) / "prune.json"
            CONFIG.parent.chmod(0o500)
            assert not os.access(str(CONFIG.parent), os.W_OK)
            preview = server("release", "prune", "--plan", plan_path)
            assert preview["plan"]["candidates"] == []
            applied = server("release", "prune", "--apply", "--plan", plan_path, "--confirm")
            assert applied["completed"] and not applied["applied"]
            assert (STORE / "authority/HEAD").read_bytes() == head
            print("PASS release apply with a read-only config directory uses the writable store lock")
    finally:
        CONFIG.parent.chmod(config_mode)
        run(setup, "install")


if __name__ == "__main__":
    main(Path(sys.argv[1]))
