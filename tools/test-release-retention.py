"""Published server release lifecycle and forced recovery on a new private fixture."""
from ci_text import configure_console
configure_console()

import argparse
import base64
import contextlib
import json
import os
from pathlib import Path
import queue
import socket
import subprocess
import threading
import time
from urllib.error import HTTPError, URLError
from urllib.request import ProxyHandler, Request, build_opener
import zipfile

from fixture_contract import claim, digest, seal


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


def write(path, value):
    path.write_text(json.dumps(value, indent=2), encoding="utf-8")


def inventory(root):
    return {path.relative_to(root).as_posix(): digest(path) if path.is_file() else None for path in root.rglob("*")}


def main():
    parser = argparse.ArgumentParser()
    for name in ("root", "server", "launcher", "harness"):
        parser.add_argument("--" + name, required=True, type=Path)
    parser.add_argument("--legacy-server", type=Path)
    args = parser.parse_args()
    root = claim(args.root.absolute())
    server, launcher, harness = (getattr(args, name).resolve(strict=True) for name in ("server", "launcher", "harness"))
    flags = subprocess.CREATE_NO_WINDOW if os.name == "nt" else 0
    counter = 0

    def run(binary, *command, expected=0, secret=False):
        nonlocal counter
        counter += 1
        result = subprocess.run([binary, *map(str, command)], capture_output=True, encoding="utf-8",
                                timeout=90, creationflags=flags)
        (root / f"command-{counter:03}.log").write_text(
            "Secret output omitted.\n" if secret else result.stdout + result.stderr, encoding="utf-8")
        require((result.returncode == 0) == (expected == 0),
                f"Unexpected command {counter} exit code {result.returncode} for {command[:2]}")
        return result

    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        address = f"http://127.0.0.1:{sock.getsockname()[1]}"
    source = root / "store"
    source.mkdir()
    config = root / "server.json"
    settings = {"root": str(source), "publicUrl": address.replace("http://", "https://", 1), "listenUrl": address,
                "signingKeyPath": str(root / "private.pem"), "policyPath": str(root / "policy.json"),
                "releaseRetention": {"maxReleasesPerTrack": 10, "archiveDays": 0}}
    write(config, settings)
    write(root / "policy.json", {"clients": [
        {"id": "fixture", "addresses": ["127.0.0.1/32"],
         "grants": [{"projectId": "demo", "environment": "prod", "channel": "stable"}]},
        {"id": "limited", "addresses": ["127.0.0.1/32"],
         "grants": [{"projectId": "demo", "environment": "prod", "channel": "stable", "versions": ["1.0.13"]}]}]})
    run(launcher, "generate-signing-key", "--private-key", root / "private.pem", "--public-key", root / "public.pem")

    def cli(*command, **options):
        return run(server, *command, "--config", config, **options)

    cli("list")
    seal(root, {"server": server, "launcher": launcher, "harness": harness}, config)
    track = ("--project-id", "demo", "--environment", "prod", "--channel", "stable", "--platform", "windows-x64")
    for index in range(1, 14):
        version = f"1.0.{index}"
        upload = source / "incoming" / version
        upload.mkdir()
        archive = upload / "Windows.zip"
        with zipfile.ZipFile(archive, "x") as package:
            package.writestr("game.exe", ("synthetic release " + version).encode("ascii"))
        run(launcher, "release-metadata", "--zip", archive, *track, "--version", version,
            "--entry-point", "game.exe", "--output", upload / "release.json")
        job = json.loads(cli("ingest", upload).stdout)
        require(job["state"] == "pending", "Intake did not finish")
        cli("approve", job["id"])

    def promote(version, expected=0, revision=0):
        return cli("promote", *track, "--version", version, "--expected-revision", revision,
                   "--reason", "synthetic release retention", expected=expected)

    fixture_token = cli("token-issue", "fixture", secret=True).stdout.strip()
    limited_token = cli("token-issue", "limited", secret=True).stdout.strip()
    before = inventory(source)
    cli("release", "prune", "--dry-run")
    usage = json.loads(cli("usage").stdout)
    require(usage["releaseTracks"] == [{"track": "demo/prod/stable/windows-x64", "published": 13}], "Usage count differs")
    require(cli("release", "format").stdout.strip() == "1" and before == inventory(source),
            "Read-only commands changed store or Catalog format")
    if args.legacy_server:
        run(args.legacy_server.resolve(strict=True), "list", "--config", config)

    stale = root / "stale.json"
    cli("release", "prune", "--plan", stale)
    first = json.loads(promote("1.0.12").stdout)
    promoted = json.loads(promote("1.0.13", revision=first["revision"]).stdout)
    before = inventory(source)
    cli("release", "prune", "--apply", "--plan", stale, "--confirm", expected=1)
    require(before == inventory(source), "Stale apply changed the store")

    def backup(name):
        path = root / name
        cli("backup", "create", "--output", path)
        cli("backup", "verify", "--backup", path)
        return path

    old_backup = backup("before-archive")
    old_stage = root / "before-archive-stage"
    cli("restore", "stage", "--backup", old_backup, "--target", old_stage)
    prune = root / "prune.json"
    preview = json.loads(cli("release", "prune", "--plan", prune).stdout)
    require("permanently upgrades" in preview["warning"], "First archive warning is absent")
    archived_ids = [f"demo/prod/stable/1.0.{index}/windows-x64" for index in range(1, 4)]
    require([row["releaseId"] for row in preview["plan"]["candidates"]] == archived_ids, "Prune did not select the first three")

    request_url = build_opener(ProxyHandler({})).open

    def request(path, token=fixture_token, original_uri=None):
        headers = {"Authorization": "Bearer " + token}
        if original_uri:
            headers["X-Original-URI"] = original_uri
        with request_url(Request(address + path, headers=headers), timeout=5) as response:
            return response.status, response.read()

    catalog_path = "/api/v1/catalog?selectionPolicy=explicit-promotion-v1"

    @contextlib.contextmanager
    def live(name):
        with (root / (name + ".log")).open("w", encoding="utf-8") as log:
            process = subprocess.Popen([server, "serve", "--config", config], stdout=log, stderr=log, creationflags=flags)
            try:
                deadline = time.monotonic() + 30
                while True:
                    try:
                        yield_payload = json.loads(base64.b64decode(json.loads(request(catalog_path)[1])["payload"]))
                        break
                    except HTTPError as error:
                        raise RuntimeError(f"Owned server returned Catalog HTTP {error.code}") from error
                    except (OSError, URLError):
                        require(process.poll() is None and time.monotonic() < deadline, "Owned server failed to start")
                        time.sleep(.1)
                yield yield_payload["projects"][0]["releases"]
            finally:
                process.terminate()
                process.wait(timeout=15)

    with live("before") as releases:
        require(len(releases) == 13, "Before: expected 13 catalog versions")
        denied = cli("release", "prune", "--apply", "--plan", prune, "--confirm", expected=1)
        require("release-maintenance-lock" in denied.stderr, "Live server did not block apply")
    # Catalog consumes a sequence generation. Replan after the server stops.
    prune = root / "prune-final.json"
    cli("release", "prune", "--plan", prune)
    result = cli("release", "prune", "--apply", "--plan", prune, "--confirm")
    require("permanently upgrades" in result.stderr and cli("release", "format").stdout.strip() == "2",
            "Apply did not announce or commit the format transition")
    if args.legacy_server:
        run(args.legacy_server.resolve(strict=True), "list", "--config", config, expected=1)
    require("release-retired" in promote("1.0.1", expected=1, revision=promoted["revision"]).stderr,
            "Archived target was not rejected with its specific error")
    stale_restore = cli("restore", "activate", "--target", old_stage, "--confirm", expected=1)
    require("Create a new backup" in stale_restore.stderr, "Activation did not explain stale archive state")
    with live("after-archive") as releases:
        require(len(releases) == 10, "After: expected 10 catalog versions")
        require(request("/releases/demo/prod/stable/1.0.13/windows-x64/files/game.exe")[1] ==
                b"synthetic release 1.0.13", "Published file was unavailable")
        for release_id in archived_ids:
            path = "/releases/" + release_id + "/files/game.exe"
            require(request("/internal/authorize", original_uri=path)[0] == 204,
                    "nginx auth_request would not reach the retired release route")
            for credential, code in ((fixture_token, 404), (limited_token, 403)):
                try:
                    request(path, credential)
                except HTTPError as error:
                    require(error.code == code, f"After: expected HTTP {code} for retired file")
                else:
                    raise RuntimeError("Retired release file was served")
            try:
                request("/internal/authorize", limited_token, original_uri=path)
            except HTTPError as error:
                require(error.code == 403, "nginx auth_request accepted an unauthorized retired release")
            else:
                raise RuntimeError("nginx auth_request accepted an unauthorized retired release")

    archived_backup = backup("archive-backup")
    restored = root / "archive-restored"
    cli("restore", "stage", "--backup", archived_backup, "--target", restored)
    cli("restore", "activate", "--target", restored, "--confirm")
    for release_id in archived_ids:
        require((restored / "archive/release-retention" / release_id / "manifest.json").is_file(),
                "Activated archive is missing its signed manifest")

    purge = root / "purge.json"
    cli("release", "purge", "--plan", purge)
    process = subprocess.Popen([harness, "release-retention-crash", config, purge, "entry-deleted"],
                               stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                               text=True, encoding="utf-8", creationflags=flags)
    ready = queue.Queue()
    threading.Thread(target=lambda: ready.put(process.stdout.readline()), daemon=True).start()
    try:
        require(ready.get(timeout=45).strip() == "RELEASE-MAINTENANCE entry-deleted",
                "Owned harness did not reach the durable deletion boundary")
    finally:
        process.kill()
        process.wait(timeout=15)
    require((source / ".release-retention.json").exists(), "Interruption did not leave a journal")
    with live("after-purge-recovery") as releases:
        require(len(releases) == 10, "Recovery changed the published Catalog count")
    require(not (source / ".release-retention.json").exists(), "Startup did not finish the journal")
    for release_id in archived_ids:
        require(not (source / "archive/release-retention" / release_id).exists(), "Purged content remains")
    backup("purged-backup")
    write(root / "summary.json", {"publishedBefore": 13, "publishedAfter": 10, "archived": 3, "purged": 3,
                                 "stalePlanUnchanged": True, "liveApplyRefused": True, "authorizedRetiredDownload": 404,
                                 "unauthorizedRetiredDownload": 403, "backedUpAndActivatedArchive": True,
                                 "forcedProcessKillAndStartupRecovery": True,
                                 "legacyServerProbed": args.legacy_server is not None})
    print("PASS: published release prune, protected download, archive restore and process-kill purge recovery")


if __name__ == "__main__":
    main()
