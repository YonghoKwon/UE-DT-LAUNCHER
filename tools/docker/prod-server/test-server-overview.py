#!/usr/bin/env python3
"""Run in a disposable Rocky 8.4 container, as root, with an empty /dt and a published server."""

import hashlib
import json
import os
import pathlib
import pty
import pwd
import select
import subprocess
import sys
import time
import zipfile


def output(*args, **kwargs):
    return subprocess.check_output(args, **kwargs).decode("utf-8")


def write_json(path, value):
    path.write_text(json.dumps(value), encoding="utf-8")


def contents(root):
    return {str(path.relative_to(root)): hashlib.sha256(path.read_bytes()).hexdigest()
            for path in root.rglob("*") if path.is_file() and not path.is_symlink()}


def run(binary, file_count, mount_cases, baseline=None):
    base = pathlib.Path("/dt")
    if os.getuid() != 0 or any(base.iterdir()):
        raise RuntimeError("Use only a disposable container with an empty /dt")
    account = pwd.getpwnam("uedt-fixture")
    assert account.pw_uid != 0
    store = base / "store"
    config = base / "config" / "server.json"
    policy = config.with_name("access-policy.json")
    key = base / "keys" / "signing.pem"
    public_key = key.with_name("release-public.pem")
    for folder in ("store", "ue-dt-updates", "publish", "incoming", "keys", "config", "tools"):
        (base / folder).mkdir()
        if folder != "store":
            (base / folder / "fixture").write_bytes(b"fixture")
    if mount_cases:
        backing = pathlib.Path("/mnt/overview-store")
        if any(backing.iterdir()) or not os.path.ismount(str(backing)):
            raise RuntimeError("Use a separate, empty test volume at /mnt/overview-store")
        subprocess.check_call(("mount", "--bind", str(backing), str(store)))
    owner = account.pw_name
    launcher_grant = dict(projectId="ue-dt-launcher", environment="prod", channel="stable")
    sample_grant = dict(projectId="sample", environment="prod", channel="stable")
    write_json(policy, dict(clients=[
        dict(id="pc-test", addresses=["192.0.2.10"], grants=[launcher_grant, sample_grant],
             uploadGrants=["upload:sample:prod:stable"]),
        dict(id="pc-retired", addresses=["192.0.2.11"], grants=[sample_grant]),
    ]))
    write_json(config, dict(root=str(store), signingKeyPath=str(key), signingKeyId="fixture",
                            policyPath=str(policy), authenticationMode="request-signature-v1",
                            httpUploads=dict(enabled=True), releaseRetention=dict(maxReleasesPerTrack=1, archiveDays=7)))
    subprocess.check_call(("openssl", "ecparam", "-name", "prime256v1", "-genkey", "-noout", "-out", str(key)))
    subprocess.check_call(("openssl", "pkey", "-in", str(key), "-pubout", "-out", str(public_key)))
    key.chmod(0o400)
    subprocess.check_call(("chown", "-R", "{}:{}".format(account.pw_uid, account.pw_gid), str(base)))
    ro = base / "restricted"
    ro.mkdir()
    (ro / "hidden").write_bytes(b"out of scope")
    ro.chmod(0o700)
    (base / "publish" / "linked").symlink_to(ro, target_is_directory=True)
    command = ("runuser", "-u", owner, "--", binary)

    def cli(*args):
        return output(*(command + args + ("--config", str(config))))

    cli("list")
    for key_id, client in (("device-valid", "pc-test"), ("device-expired", "pc-test"),
                           ("device-revoked", "pc-retired")):
        device = pathlib.Path(account.pw_dir) / (key_id + ".json")
        write_json(device, dict(schemaVersion=1, keyId=key_id, publicKeyPem=public_key.read_text(encoding="utf-8")))
        device.chmod(0o644)
        expiry = ("--expires-at", "2000-01-01T00:00:00Z") if key_id.endswith("expired") else ()
        cli("client-key", "add", "--client", client, "--public-key", str(device), *expiry)
    cli("client-key", "revoke", "--key-id", "device-revoked")
    token = cli("token-issue", "pc-test").strip()
    assert len(token) == 64

    def ingest(name, project, environment, channel, platform, version, approve):
        incoming = store / "incoming" / name
        incoming.mkdir()
        package = incoming / "fixture.zip"
        entry = "game.exe" if platform == "windows-x64" else "game.sh"
        with zipfile.ZipFile(str(package), "w") as archive:
            archive.writestr(entry, "#!/bin/sh\nexit 0\n")
        write_json(incoming / "release.json", dict(schemaVersion=1, packageFile=package.name,
                   packageSize=package.stat().st_size, packageSha256=hashlib.sha256(package.read_bytes()).hexdigest(),
                   projectId=project, version=version, environment=environment, channel=channel, platform=platform,
                   entryPoint=entry))
        subprocess.check_call(("chown", "-R", "{}:{}".format(account.pw_uid, account.pw_gid), str(incoming)))
        job = json.loads(cli("ingest", str(incoming)))
        assert job["state"] == "pending"
        if approve:
            cli("approve", job["id"])

    ingest("release-a", "sample", "prod", "stable", "windows-x64", "1.0", True)
    ingest("release-b", "sample", "prod", "stable", "windows-x64", "2.0", True)
    ingest("release-c", "sample", "dev", "beta", "linux-x64", "1.0", True)
    ingest("release-d", "other", "prod", "stable", "linux-x64", "1.0", True)
    ingest("release-e", "sample", "prod", "stable", "windows-x64", "3.0", False)
    failed = store / "incoming" / "failed"
    failed.mkdir()
    (failed / "release.json").write_text("fixture-private-error", encoding="utf-8")
    subprocess.check_call(("chown", "-R", "{}:{}".format(account.pw_uid, account.pw_gid), str(failed)))
    assert json.loads(cli("ingest", str(failed)))["state"] == "failed"
    track_args = ("--project-id", "sample", "--environment", "prod", "--channel", "stable", "--platform", "windows-x64")
    cli("promote", *track_args, "--version", "1.0", "--expected-revision", "0", "--reason", "fixture-private-note")
    promotion = json.loads(cli("promotion", "inspect", *track_args))
    usage = json.loads(cli("usage"))
    retention = json.loads(cli("retention-policy", "show"))
    clients = json.loads(cli("client", "list", "--json"))
    before = contents(base)
    all_json = cli("overview", "--format", "json")
    report = json.loads(all_json)
    text = cli("overview")
    assert text.count("판정 ·") == 4
    assert set(report) == {"projects", "keys", "clients", "releases"}
    for section in report:
        assert json.loads(cli("overview", "--section", section, "--format", "json"))[section]["verdict"] in ("정상", "주의")
    disk = json.loads(cli("overview", "--section", "disk", "--format", "json"))["disk"]["data"]
    assert disk["root"] == str(base) and disk["unreadable"] == 1
    assert disk["capacity"]["largestZipBytes"] == usage["capacity"]["largestZipBytes"]
    assert disk["projects"] == usage["projects"]
    assert len(disk["directories"]) == 8 and sum(row["bytes"] for row in disk["directories"]) == disk["logicalBytes"]
    project = next(row for row in report["projects"]["data"] if row["projectId"] == "sample")
    track = next(row for row in project["tracks"] if row["track"] == promotion["track"])
    policy_project = next(row for row in retention["projects"] if row["projectId"] == "sample")
    assert track["recommendedRelease"] == promotion["recommendedRelease"] and track["recommendedVersion"] == "1.0"
    assert track["latestPublishedAtUtc"] and track["published"] == 2 and project["maxReleasesPerTrack"] == 1
    assert track["published"] == next(row["published"] for row in policy_project["tracks"] if row["track"] == promotion["track"])
    client = next(row for row in report["clients"]["data"] if row["clientId"] == "pc-test")
    assert client["hasLauncherTrack"] and client["hasUploadPermission"] and client["lastAccessAtUtc"] is None
    assert client["addresses"] == next(row["addresses"] for row in clients if row["clientId"] == "pc-test")
    key_data = report["keys"]["data"]
    assert key_data["signingFileExists"] and key_data["publicFileExists"]
    assert key_data["signingKeyVerified"] and len(key_data["trustedKeys"]) == 1
    der = subprocess.check_output(("openssl", "pkey", "-pubin", "-in", str(public_key), "-outform", "DER"))
    assert key_data["publicKeySha256"] == hashlib.sha256(der).hexdigest()
    for name in ("validDeviceKeys", "revokedDeviceKeys", "expiredDeviceKeys", "tokens"):
        assert key_data[name] == 1
    assert report["releases"]["data"]["published"] == 4
    assert report["releases"]["data"]["failed"] == 1 and report["releases"]["data"]["waiting"] == 1
    for secret in (token, hashlib.sha256(token.encode()).hexdigest().upper(), key.read_text().splitlines()[1],
                   public_key.read_text().splitlines()[1], "fixture-private-note", "fixture-private-error"):
        assert secret not in all_json and secret not in text

    export = pathlib.Path(account.pw_dir) / "overview.json"
    cli("overview", "--section", "keys", "--format", "json", "--output", str(export))
    assert export.stat().st_mode & 0o777 == 0o600 and export.stat().st_uid == account.pw_uid
    assert json.loads(export.read_text(encoding="utf-8")) == {"keys": report["keys"]}
    prior = export.read_bytes()
    alias = pathlib.Path(account.pw_dir) / "config-alias"
    alias.symlink_to(base / "config", target_is_directory=True)
    targets = [export, base / "config" / "new.txt", alias / "new.txt"]
    if mount_cases:
        for subfolder in ("config", "keys"):
            source = base / subfolder / "private child"
            source.mkdir()
            os.chown(str(source), account.pw_uid, account.pw_gid)
            bind = pathlib.Path(account.pw_dir) / ("bound " + subfolder)
            bind.mkdir()
            subprocess.check_call(("mount", "--bind", str(source), str(bind)))
            targets.append(bind / "new.txt")
        store_alias = pathlib.Path(account.pw_dir) / "bound store"
        store_alias.mkdir()
        subprocess.check_call(("mount", "--bind", str(store), str(store_alias)))
        targets.append(store_alias / "new.txt")
    for bad in targets:
        result = subprocess.run(command + ("overview", "--section", "keys", "--output", str(bad), "--config", str(config)),
                                stdout=subprocess.PIPE, stderr=subprocess.PIPE)
        assert result.returncode != 0 and not result.stdout
    assert export.read_bytes() == prior
    assert not (base / "config" / "new.txt").exists()
    if mount_cases:
        assert all(not (base / name / "private child" / "new.txt").exists() for name in ("config", "keys"))
        assert not (store / "new.txt").exists()
    assert contents(base) == before

    def console_input(data):
        master, slave = pty.openpty()
        with subprocess.Popen(command + ("console", "--config", str(config)), stdin=slave, stdout=slave, stderr=slave) as console:
            os.close(slave)
            try:
                os.write(master, data.encode("utf-8"))
                transcript = bytearray()
                while select.select([master], [], [], 5)[0]:
                    try:
                        chunk = os.read(master, 8192)
                    except OSError:
                        break  # PTY closed.
                    if not chunk:
                        break
                    transcript.extend(chunk)
                assert console.wait(timeout=5) == 0
                return transcript.decode("utf-8")
            finally:
                os.close(master)

    transcript = console_input("18\n5\n0\n")
    assert "[접수·게시]" in transcript and "100%" in transcript

    home = pathlib.Path(account.pw_dir)
    profile = home / "company-enrollment.json"
    menu_profile = home / "menu-company-enrollment.json"
    cli("enrollment-profile", "--project-id", "sample", "--output", str(profile))
    transcript = console_input("19\nsample\n1\n{}\n0\n".format(menu_profile))
    assert "등록 프로필 저장" in transcript and menu_profile.read_bytes() == profile.read_bytes()
    assert profile.stat().st_mode & 0o777 == 0o600
    saved_profile = json.loads(profile.read_text(encoding="utf-8"))
    assert set(saved_profile) == {"schemaVersion", "serverUrl", "projectId", "environment", "channel",
                                  "role", "signingKeyId", "publicKeyPem", "publicKeySha256"}
    assert saved_profile["publicKeyPem"].strip() == public_key.read_text().strip()
    assert saved_profile["publicKeySha256"] == hashlib.sha256(der).hexdigest()
    assert saved_profile["serverUrl"] == "https://updates.example.com" and saved_profile["role"] == "general"
    assert all(secret not in profile.read_text() for secret in (token, key.read_text().splitlines()[1], str(key)))
    for bad in (profile, base / "config" / "profile.json"):
        failure = subprocess.run(command + ("enrollment-profile", "--project-id", "sample",
                                             "--output", str(bad), "--config", str(config)),
                                 stdout=subprocess.PIPE, stderr=subprocess.PIPE)
        assert failure.returncode != 0

    inbox = home / "uedt-enroll"
    inbox.mkdir()
    request = inbox / "pc-test.enroll.json"
    write_json(request, dict(schemaVersion=1, clientId="pc-test", keyId="different-key", publicKeyPem=saved_profile["publicKeyPem"],
                             hostName="fixture-pc", ipv4Addresses=["192.0.2.10"], createdAtUtc="2026-11-30T00:00:00Z"))
    subprocess.check_call(("chown", "-R", "{}:{}".format(account.pw_uid, account.pw_gid), str(inbox)))
    transcript = console_input("21\nPC-TEST\n21\nnew-pc\n14\n1\n192.0.2.10\nsample:prod:stable\n1\n0\n")
    assert "PC-TEST · 사용 중" in transcript and "new-pc · 사용 가능" in transcript
    assert "새 이름으로 등록을 다시 요청하세요." in transcript and request.exists(), transcript
    transcript = console_input("20\n1\nyes\n0\n")
    assert "확인 입력 불일치" in transcript and request.exists()
    transcript = console_input("20\n1\ny\n0\n")
    assert "대기 요청 삭제 완료" in transcript and not any(inbox.iterdir())

    transcript = console_input("13\nid:pc-retired\n4\nyes\n0\n")
    assert "PC 정책 변경 미리보기" in transcript and "확인 입력 불일치" in transcript
    assert any(row["clientId"] == "pc-retired" and not row["clientRevoked"]
               for row in json.loads(cli("client", "list", "--json")))
    transcript = console_input("13\nid:pc-retired\n4\ny\n21\nPC-RETIRED\n0\n")
    assert "등록 PC 폐기 완료" in transcript and "PC-RETIRED · 폐기됨" in transcript
    assert any(row["clientId"] == "pc-retired" and row["clientRevoked"]
               for row in json.loads(cli("client", "list", "--json")))

    total_bytes = json.loads(cli("overview", "--section", "disk", "--format", "json"))["disk"]["data"]["logicalBytes"]
    bulk = base / "ue-dt-updates" / "bulk"
    for offset in range(0, file_count, 1000):
        folder = bulk / str(offset)
        folder.mkdir(parents=True)
        for item in range(min(1000, file_count - offset)):
            (folder / str(item)).write_bytes(b"x")
    def measure(executable, section):
        args = ("--section", section) if section else ()
        start = time.monotonic()
        completed = subprocess.run(command[:-1] + (executable, "overview") + args +
                                   ("--format", "json", "--config", str(config)),
                                   stdout=subprocess.PIPE, stderr=subprocess.PIPE, check=True)
        return time.monotonic() - start, json.loads(completed.stdout.decode("utf-8")), completed.stderr

    for executable in filter(None, (baseline, binary)):
        elapsed = {"disk": [], "default": []}
        for _ in range(4):
            duration, result, progress = measure(executable, "disk")
            assert result["disk"]["data"]["logicalBytes"] == total_bytes + file_count
            if executable == binary:
                assert b"100%" in progress and b"\r" not in progress and b"ue-dt-updates" in progress
            elapsed["disk"].append(round(duration, 3))
            duration, default, _ = measure(executable, None)
            assert ("disk" in default) == (executable == baseline)
            elapsed["default"].append(round(duration, 3))
        print("{} {} files (warm-up, then 3 runs): {}".format(
            "baseline" if executable == baseline else "candidate", file_count, elapsed))
    print("PASS Rocky 8.4 non-root uid {}, CLI/PTY, report parity, protected UTF-8 export, read-only and secret checks".format(account.pw_uid))


if __name__ == "__main__":
    args = sys.argv[3:]
    baseline = args[args.index("--baseline") + 1] if "--baseline" in args else None
    run(sys.argv[1], int(sys.argv[2]) if len(sys.argv) > 2 else 100000, "--mount-cases" in args, baseline)
