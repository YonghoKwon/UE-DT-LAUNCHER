#!/usr/bin/env python3
"""Check installed disk reporting on the disposable Rocky XFS fixture."""

import json
import os
from pathlib import Path
import pwd
import subprocess
import sys
import tempfile
import time
import zipfile


STORE = Path("/dt/store")
CONFIG = Path("/dt/config/server.json")
ACTIVE = Path("/dt/publish/dt-current")
SERVER = ACTIVE / "server-linux-x64/UeDtLauncher.DistributionServer"
LAUNCHER = ACTIVE / "linux-x64/UeDtLauncher"


def run(*args, code=0, data=None):
    result = subprocess.run([str(arg) for arg in args], input=data, stdout=subprocess.PIPE,
                            stderr=subprocess.STDOUT, timeout=90)
    assert result.returncode == code, result.stdout.decode("utf-8", "replace")
    return result.stdout


def server(*args):
    return json.loads(run(SERVER, *args, "--config", CONFIG).decode("utf-8"))


def publish(project, version, environment):
    upload = STORE / "incoming" / "{}-{}".format(project, version)
    upload.mkdir()
    archive = upload / "fixture.zip"
    with zipfile.ZipFile(str(archive), "w") as package:
        package.writestr("game.sh", "#!/bin/sh\nexit 0\n")
        package.writestr("payload.bin", (project + version).encode("ascii") * 100)
    run(LAUNCHER, "release-metadata", "--zip", archive, "--project-id", project, "--version", version,
        "--platform", "linux-x64", "--environment", environment, "--entry-point", "game.sh", "--output",
        upload / "release.json")
    try:
        receipt = server("ingest", upload)
        assert receipt["state"] == "pending", receipt["state"]
        run(SERVER, "approve", receipt["id"], "--config", CONFIG)
    except AssertionError:
        for report in sorted((CONFIG.parent / "distribution-logs").glob("crash-*.json"))[-1:]:
            print("Fixture publication failure {} {}: {}".format(project, version, json.loads(report.read_text())["message"]))
        raise
    released = STORE / "releases" / project / environment / "stable" / version / "linux-x64"
    assert json.loads((released / "publication.json").read_text())["jobId"] == receipt["id"]
    return released, archive.stat().st_size


def apparent_bytes(path):
    paths = run("find", path, "-type", "f", "-links", "1", "-print0")
    result = run("du", "-b", "-c", "--files0-from=-", data=paths)
    return int(result.splitlines()[-1].split()[0])


def verify_disk(setup, marker, code, quick=False):
    flags = ("--quick",) if quick else ()
    result = run(setup, "verify", *flags, code=code).decode("utf-8")
    disk_lines = [line for line in result.splitlines() if " Disk /dt " in line]
    assert len(disk_lines) == 1 and disk_lines[0].startswith(marker + " Disk "), result
    print(disk_lines[0], "exit", code)


def exercise_thresholds(setup):
    with tempfile.TemporaryDirectory(prefix="disk-fill-", dir="/dt") as work:
        filler = Path(work) / "allocation"
        allocated = 0
        for percent, state, marker, code in ((83, "warn", "WARN", 0), (93, "critical", "FAIL", 1)):
            stat = os.statvfs("/dt")
            blocks = stat.f_blocks * percent // 100 - (stat.f_blocks - stat.f_bfree)
            assert blocks > 0
            # Grow one allocation so deferred XFS extent reclamation cannot change the second target.
            additional = blocks * stat.f_frsize
            run("fallocate", "-o", allocated, "-l", additional, filler)
            allocated += additional
            capacity = server("usage", "--capacity-only")
            assert capacity["status"] == state and abs(capacity["usedPercent"] - percent) < 1, capacity
            verify_disk(setup, marker, code)
            verify_disk(setup, marker, code, quick=True)
            if state == "warn":
                command = str(SERVER) + " console --config " + str(CONFIG)
                console = run("script", "-qefc", command, "/dev/null", data=b"10\n0\n").decode("utf-8")
                assert console.index("디스크 경고") < console.index("9 버전 정리 | 10 디스크 사용량")
                assert "alpha | 2 |" in console and "staging |" in console
                print("PASS console PTY banner and disk menu")
            else:
                publish("gamma", "1.0.0", "prod")
                print("PASS small release still ingested and approved at critical capacity")
    deadline = time.monotonic() + 10
    while server("usage", "--capacity-only")["status"] != "ok" and time.monotonic() < deadline:
        time.sleep(0.2)
    verify_disk(setup, "PASS", 0)
    verify_disk(setup, "PASS", 0, quick=True)


def main(setup):
    assert Path("/.dockerenv").exists() and pwd.getpwuid(os.getuid()).pw_name == "uedt-fixture", "Fixture only"
    config = json.loads(CONFIG.read_text())
    assert config["root"] == str(STORE) and config["publicUrl"] == "http://updates.test", "Fixture only"
    assert run("findmnt", "-nro", "FSTYPE", "-M", "/dt").strip() == b"xfs"
    empty = server("usage")
    assert not empty["projects"] and next(area for area in empty["directories"] if area["name"] == "staging")["bytes"] == 0
    print("PASS directory and regular-file bind mounts excluded")

    alpha_prod, one = publish("alpha", "1.0.0", "prod")
    alpha_dev, two = publish("alpha", "2.0.0", "dev")
    beta, three = publish("beta", "1.0.0", "prod")
    target = alpha_prod / "files/payload.bin"
    linked = alpha_dev / "ignored-hardlink"
    symlink = alpha_dev / "ignored-symlink"
    os.link(str(target), str(linked))
    symlink.symlink_to(beta, target_is_directory=True)
    try:
        usage = server("usage")
        assert usage["jobs"] == 3 and usage["capacity"]["largestZipBytes"] == max(one, two, three)
        assert usage["capacity"]["totalBytes"] == os.statvfs("/dt").f_blocks * os.statvfs("/dt").f_frsize
        a_prod, a_dev, b = map(apparent_bytes, (alpha_prod, alpha_dev, beta))
        projects = {project["projectId"]: project for project in usage["projects"]}
        assert projects["alpha"]["bytes"] == a_prod + a_dev and projects["alpha"]["releaseCount"] == 2
        assert projects["beta"]["bytes"] == b and projects["beta"]["releaseCount"] == 1
        assert sorted(track["bytes"] for track in projects["alpha"]["tracks"]) == sorted((a_prod, a_dev))
        assert all(track["releaseCount"] == 1 for track in projects["alpha"]["tracks"])
        assert {track["track"]: track["published"] for track in usage["releaseTracks"]} == {
            track["track"]: track["releaseCount"] for project in projects.values() for track in project["tracks"]}
        assert usage["largestReleaseBytes"] == max(a_prod, a_dev, b)
        assert sum(project["bytes"] for project in projects.values()) == apparent_bytes(STORE / "releases")
        print("PASS G3 du -b apparent regular-file bytes: alpha={} beta={} largest={}".format(a_prod + a_dev, b, max(a_prod, a_dev, b)))
    finally:
        linked.unlink()
        symlink.unlink()

    exercise_thresholds(setup)
    original = CONFIG.read_bytes()
    try:
        config["diskWarning"] = {"warnUsedPercent": 0}
        config["releaseRetention"] = {"maxReleasesPerTrack": 12, "archiveDays": 7}
        CONFIG.write_text(json.dumps(config))
        configured = CONFIG.read_bytes()
        verify_disk(setup, "WARN", 0)
        assert CONFIG.read_bytes() == configured
    finally:
        CONFIG.write_bytes(original)
    print("PASS G2 real XFS WARN/FAIL, recovery and server.json override")

    # Catalog scale setup is offline so the benchmark measures one usage process.
    runner = (sys.executable, "-B", "/dt/tools/dt-setup-cron.py")
    run(*runner, "stop")
    try:
        measure_usage()
    finally:
        run(*runner, "start")
    deadline = time.monotonic() + 15
    while time.monotonic() < deadline:
        check = subprocess.run(["curl", "--noproxy", "*", "-s", "--max-time", "2", "-o", "/dev/null",
                                "-w", "%{http_code}", "http://127.0.0.1:18500/api/v1/catalog"], stdout=subprocess.PIPE)
        if check.returncode == 0 and check.stdout == b"401":
            return
        time.sleep(0.2)
    raise AssertionError("Cron server did not become ready after the usage measurement")


def measure_usage():
    for version in range(3, 31):
        publish("alpha", "{}.0.0".format(version), "prod")
    with tempfile.TemporaryDirectory(prefix="disk-scale-", dir=str(STORE / "staging")) as fixture:
        for batch in range(100):
            folder = Path(fixture) / str(batch)
            folder.mkdir()
            for index in range(1000):
                (folder / str(index)).write_bytes(b"x")
        start = time.monotonic()
        scaled = server("usage")
        elapsed = time.monotonic() - start
        assert next(area for area in scaled["directories"] if area["name"] == "staging")["bytes"] == 100000
        assert sum(project["releaseCount"] for project in scaled["projects"]) == 32
        print("G4 100000 files and 32 releases elapsed {:.3f} seconds (30 second reference)".format(elapsed))


if __name__ == "__main__":
    main(Path(sys.argv[1]))
