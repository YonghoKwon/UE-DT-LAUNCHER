"""Assertions for the read-only published list/status CLI on the signed intranet fixture."""

from hashlib import sha256
import json
from pathlib import Path
import socket
import zipfile
from fixture_contract import is_catalog_trust_state


def publish_query_cases(run, launcher, server, root, platform):
    other_platform = "linux-x64" if platform == "windows-x64" else "windows-x64"
    cases = [
        ("demo", "dev", "beta", "3.0.0", platform, True),
        ("demo", "prod", "stable", "7.0.0", other_platform, True),
        ("denied", "prod", "stable", "8.0.0", platform, True),
        ("demo", "prod", "stable", "9.0.0", platform, False),
    ]
    for project, environment, channel, version, target, approve in cases:
        folder = root / "server" / "incoming" / ("query-" + version)
        folder.mkdir()
        archive = folder / "package.zip"
        entry = "game.exe" if target == "windows-x64" else "game.sh"
        with zipfile.ZipFile(archive, "x") as package:
            package.writestr(entry, b"signed query fixture, not executed")
        run(launcher, "release-metadata", "--zip", archive, "--output", folder / "release.json",
            "--project-id", project, "--environment", environment, "--channel", channel,
            "--platform", target, "--version", version, "--entry-point", entry, "--executable-paths", entry)
        job = json.loads(run(server, "ingest", folder, "--config", root / "server.json"))
        assert job["state"] == "pending"
        if approve:
            run(server, "approve", job["id"], "--config", root / "server.json")


def query_inventory(root):
    local = root / "client"
    state_roots = (local / "state", local / "agent" / "state")
    return {str(file.relative_to(root)): sha256(file.read_bytes()).hexdigest()
            for area in (local / "apps", local / "state", local / "images",
                         local / "agent" / "apps", local / "agent" / "state")
            for file in area.rglob("*")
            if file.is_file() and not is_catalog_trust_state(file, *state_roots)}


def query(run, launcher, root, command, config, *options, expected=0):
    before = query_inventory(root)
    server_log = root / "server.log"
    offset = server_log.stat().st_size
    output = run(launcher, command, "--config", config, *options, expected=expected)
    with server_log.open("rb") as log:
        log.seek(offset)
        traffic = log.read()
    assert b"/files/" not in traffic and b"/assets/" not in traffic, f"{command} fetched a payload file or image"
    if command == "list":
        assert b"/manifest.json" not in traffic, "list fetched release metadata beyond the Catalog"
    assert query_inventory(root) == before, f"{command} changed app/state/runtime files"
    return output


def write_config(path, config):
    path.write_text(json.dumps(config), encoding="utf-8")
    return path


def query_portable_before_update(run, launcher, root, config, platform, environment, port):
    latest = dict(config, versionPolicy="latest", requestedVersion=None)
    # An apostrophe and a space exercise the printed next command's shell quoting.
    path = write_config(root / "client" / "query 'latest'.json", latest)
    result = json.loads(query(run, launcher, root, "list", path, "--format", "json"))
    assert result["schemaVersion"] == 1 and [p["projectId"] for p in result["projects"]] == ["demo"]
    tracks = result["projects"][0]["tracks"]
    assert tracks == [
        dict(environment="dev", channel="beta", platform=platform, recommendedVersion=None, availableVersions=["3.0.0"]),
        dict(environment="prod", channel="stable", platform=platform, recommendedVersion="2.0.0",
             availableVersions=["2.0.0", "1.0.0"]),
    ], tracks
    saved_list = root / "배포 목록.json"
    saved = query(run, launcher, root, "list", path, "--format", "json", "--output", saved_list)
    assert saved.splitlines() == ["저장한 파일 " + str(saved_list)]
    assert json.loads(saved_list.read_text(encoding="utf-8")) == result
    text = query(run, launcher, root, "list", path)
    assert "prod/stable/" + platform in text and "권장 2.0.0" in text
    status = json.loads(query(run, launcher, root, "status", path, "--format", "json"))
    assert status["selectedVersion"] == "2.0.0" and " run --config " in status["nextCommand"]
    assert status["installation"]["state"] == "not-installed", status
    assert status["installation"]["previousInstalledVersion"] == "1.0.0", status
    exact = write_config(root / "client" / "query-exact.json", dict(config, requestedVersion="1.0.0"))
    status = json.loads(query(run, launcher, root, "status", exact, "--format", "json"))
    assert status["selectedVersion"] == "1.0.0" and status["track"]["recommendedVersion"] == "2.0.0", status
    assert status["installation"]["state"] == "installed" and status["installation"]["installedVersion"] == "1.0.0"

    unpromoted = write_config(root / "client" / "query-unpromoted.json", dict(latest, environment="dev", channel="beta"))
    status = json.loads(query(run, launcher, root, "status", unpromoted, "--format", "json"))
    assert status["selectedVersion"] is None and status["track"]["recommendedVersion"] is None
    assert status["track"]["availableVersions"] == ["3.0.0"] and " list --config " in status["nextCommand"]
    denied = write_config(root / "client" / "query-denied.json", dict(latest, projectId="denied"))
    status = json.loads(query(run, launcher, root, "status", denied, "--format", "json"))
    assert status["track"]["availableVersions"] == []
    assert status["installation"]["state"] == "unverified" and status["installation"]["errorCode"] == "no-authorized-release"

    with socket.socket() as unused_port:
        unused_port.bind(("127.0.0.1", 0))
        origin = f"http://127.0.0.1:{unused_port.getsockname()[1]}"
        offline = write_config(root / "client" / "query-offline.json", dict(
            latest, distributionServerUrl=origin, catalogUrl=origin + "/api/v1/catalog"))
        assert query(run, launcher, root, "status", offline, "--format", "json", expected=1) == ""
    # Use a forwarding proxy only for the timeout command and keep the signed request origin.
    from gui_download_proxy import DownloadProxy
    timeout_config = write_config(root / "client" / "query-timeout.json", dict(latest, httpTimeoutSeconds=10))
    proxy = DownloadProxy(root, 0, port, bytes_per_second=None, forward_proxy=True, manifest_delay=15)
    proxy.start()
    try:
        proxy_url = "http://127.0.0.1:" + str(proxy.server.server_port)
        timeout_env = dict(environment, HTTP_PROXY=proxy_url, http_proxy=proxy_url, NO_PROXY="", no_proxy="")

        def run_with_proxy(*argv, **kwargs):
            return run(*argv, environment=timeout_env, **kwargs)

        status = json.loads(query(run_with_proxy, launcher, root, "status", timeout_config, "--format", "json", expected=1))
        assert status["installation"]["state"] == "unverified" and status["installation"]["errorCode"] == "timeout", status
    finally:
        proxy.close()
    return {"listTextAndJson": True, "previousInstallation": "1.0.0", "exactSelectionPreserved": True, "unpromotedAndDenied": True,
            "platformAndPendingFiltered": True, "offlineRejected": True, "manifestTimeoutUnverified": True}


def query_portable_damage(run, launcher, root, config_path, platform):
    status = json.loads(query(run, launcher, root, "status", config_path, "--format", "json"))
    assert status["installation"]["state"] == "needs-repair", status
    assert status["installation"]["installedVersion"] == "2.0.0"
    manifest = root / "client/state/demo/prod/stable/2.0.0" / platform / "installed-manifest.json"
    original = manifest.read_bytes()
    try:
        manifest.write_bytes(b"{invalid")
        status = json.loads(query(run, launcher, root, "status", config_path, "--format", "json", expected=1))
        assert status["installation"]["state"] == "unverified", status
        assert status["installation"]["installedVersion"] is None
        manifest.unlink()
        status = json.loads(query(run, launcher, root, "status", config_path, "--format", "json", expected=1))
        assert status["installation"]["state"] == "unverified", status
        assert status["installation"]["errorCode"] == "installation-record-missing", status
        assert "run --repair --no-launch" in status["nextCommand"]
        text = query(run, launcher, root, "status", config_path, expected=1)
        assert "설치 상태 확인 필요 (복구 권장)" in text
    finally:
        manifest.write_bytes(original)
    return {"damageDistinguishedFromUnverified": True, "missingManifestRepair": True}


def query_managed_installed(run, launcher, root, managed_display, platform):
    display = write_config(root / "client" / "query-managed.json", {
        "schemaVersion": 3, "deploymentMode": "managed-agent", "projectId": managed_display["projectId"],
        "targetPlatform": platform, "versionPolicy": "latest",
    })
    listing = json.loads(query(run, launcher, root, "list", display, "--format", "json"))
    tracks = listing["projects"][0]["tracks"]
    assert len(tracks) == 1 and tracks[0]["recommendedVersion"] == "2.0.0", tracks
    status = json.loads(query(run, launcher, root, "status", display, "--format", "json"))
    assert status["installation"]["state"] == "installed", status
    assert status["installation"]["installedVersion"] == "2.0.0", status
    text = query(run, launcher, root, "status", display)
    assert "설치됨 · 2.0.0" in text and "다음 명령" in text
    return {"signedCatalogViaIpc": True, "authorizedInstallationViaIpc": "2.0.0", "payloadRequests": 0}
