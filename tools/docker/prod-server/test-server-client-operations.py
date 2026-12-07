#!/usr/bin/env python3
"""Rehearse registration, revocation, and rollout checks in an isolated Rocky home."""

import hashlib
import json
import os
from pathlib import Path
import shlex
import socket
import subprocess
import sys
import tempfile
import time
from urllib.error import HTTPError, URLError
from urllib.request import Request, urlopen
from zipfile import ZipFile


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def main(legacy, baseline, candidate, tools):
    assert os.getuid() != 0 and os.statvfs("/tmp").f_flag & os.ST_NOEXEC
    with tempfile.TemporaryDirectory(dir=str(Path.home()), prefix="r7-clients-") as temporary:
        fixture = Path(temporary)
        store = fixture / "store"
        store.mkdir(mode=0o700)
        policy = fixture / "policy.json"
        config = fixture / "server.json"
        signing_key = fixture / "signing.pem"
        device_key = fixture / "device.pem"
        registration = fixture / "device.json"
        grant = {"projectId": "ue-dt-launcher", "environment": "prod", "channel": "stable"}
        ids = ["pc-old-first", "pc-old-second", "pc-old-third", "pc-batch-a", "pc-batch-b", "pc-keep", "pc-limited"]
        with socket.socket() as endpoint:
            endpoint.bind(("127.0.0.1", 0))
            listen = "http://127.0.0.1:{}".format(endpoint.getsockname()[1])
        config.write_text(json.dumps({"root": str(store), "policyPath": str(policy), "signingKeyPath": str(signing_key),
                                     "listenUrl": listen,
                                     "publicUrl": "https://updates.example.com"}), encoding="ascii")
        policy.write_text(json.dumps({"clients": [
            {"id": name, "addresses": ["127.0.0.1/32" if name == "pc-limited" else "127.0.0.1"],
             "grants": [dict(grant, versions=["1.1.4"])] if name == "pc-limited" else [grant]}
            for name in ids]}), encoding="ascii")
        for key in (signing_key, device_key):
            subprocess.check_call(["openssl", "ecparam", "-name", "prime256v1", "-genkey", "-noout", "-out", str(key)])
        pem = subprocess.check_output(["openssl", "pkey", "-in", str(device_key), "-pubout"]).decode("ascii")

        def run(binary, *args, ok=True, answer=None, secret=False, wrapper_env=None):
            argv = [str(binary), *args]
            if wrapper_env is None:
                argv += ["--config", str(config)]
            if answer is not None:
                argv = ["script", "-q", "-e", "-c", " ".join(shlex.quote(arg) for arg in argv), "/dev/null"]
            result = subprocess.run(argv, input=(answer or "").encode("utf-8"),
                                    stdout=subprocess.PIPE, stderr=subprocess.STDOUT, env=wrapper_env, timeout=30)
            output = result.stdout.decode("utf-8")
            assert (result.returncode == 0) == ok, "token issue failed" if secret else output
            return output

        def rows(binary):
            return {row["clientId"]: row for row in json.loads(run(binary, "client", "list", "--json"))}

        def state():
            return digest(store / "authority/HEAD"), digest(policy)

        active = fixture / "active"
        active.mkdir()
        (active / "server-linux-x64").symlink_to(candidate.parent)
        (active / "linux-x64").mkdir()
        (active / "linux-x64/UeDtLauncher").symlink_to(candidate)
        env = dict(os.environ, SITE_ACTIVE=str(active), SITE_CONFIG=str(config), V="1.1.5", SHA="a" * 64,
                   SITE_UPLOAD=str(fixture))

        token = None
        for name in ids:
            registration.write_text(json.dumps({"schemaVersion": 1, "keyId": name + "-key", "publicKeyPem": pem}),
                                    encoding="ascii")
            run(legacy, "client-key", "add", "--client", name, "--public-key", str(registration))
            secret = run(legacy, "token-issue", name, secret=True).strip()
            if name == "pc-batch-a":
                token = secret
        for name in ids[:2]:
            run(baseline, "client", "revoke", "--client", name, "--confirm")
        assert all(rows(baseline)[name]["clientRevoked"] for name in ids[:2])
        before = state()
        bad = run(baseline, "client", "revoke", "--client", "absent-pc", "--confirm", ok=False)
        assert "InvalidDataException" in bad and "업데이트 보안 검증" in bad and state() == before
        bad = run(baseline, "client", "revoke", "--client", ids[2], "--confirm", "--error-details", ok=False)
        assert "ArgumentException" in bad and state() == before
        print("PASS 1.1.3 등록 7개, 1.1.4 연속 폐기 및 누락 ID의 기존 보안 검증 문구 재현")

        contact = store / "client-contacts"
        with subprocess.Popen([str(candidate), "serve", "--config", str(config)],
                              stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL) as server:
            try:
                catalog = listen + "/api/v1/catalog"
                for attempt in range(60):
                    try:
                        with urlopen(catalog, timeout=1):
                            raise AssertionError("Catalog accepted an unauthenticated request")
                    except HTTPError as error:
                        assert error.code == 401
                        break
                    except URLError:
                        assert attempt < 59 and server.poll() is None, "Catalog did not start"
                        time.sleep(.1)
                assert not contact.exists()
                headers = {"Authorization": "Bearer " + token, "User-Agent": "UE-DT-Launcher/1.1.5"}
                with urlopen(Request(catalog, headers=headers), timeout=5) as response:
                    assert response.status == 200
                    response.read()
                for _ in range(50):
                    if list(contact.glob("*.json")):
                        break
                    time.sleep(.02)
                assert rows(candidate)["pc-batch-a"]["launcherVersion"] == "1.1.5"
            finally:
                server.terminate()
                server.wait(timeout=10)
        stamp = time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime(time.time() - 40 * 86400))
        (contact / (hashlib.sha256(b"pc-keep").hexdigest() + ".json")).write_text(
            json.dumps({"atUtc": stamp, "launcherVersion": "1.1.5"}), encoding="ascii")
        stale = run(candidate, "client", "stale")
        assert any(line.startswith("pc-keep | 30일 이상") and "pc-limited" in line for line in stale.splitlines())
        run(candidate, "client", "revoke", "--client", ids[2], "--confirm", answer=ids[2] + "\n")
        before = state()
        args = ["client", "revoke", "--client", "pc-batch-a,pc-batch-b"]
        preview = run(candidate, *args, "--dry-run")
        assert "최근 7일" in preview and "1.1.5" in preview
        equivalent = run(candidate, "client", "--config", str(config), *args[1:], "--dry-run", "--error-details",
                         wrapper_env=os.environ)
        assert equivalent == preview
        assert "대화형" in run(candidate, *args, "--confirm", ok=False)
        run(candidate, *args, answer="y\n", ok=False)
        assert state() == before
        run(tools / "uedt-revoke-pc", "pc-batch-a", "pc-batch-b", answer="pc-batch-a,pc-batch-b\n", wrapper_env=env)
        listed = rows(candidate)
        assert all(listed[name]["clientRevoked"] for name in ids[:5]) and not listed["pc-keep"]["clientRevoked"]
        print("PASS 후보 단일·일괄 폐기, 최근 접속 경고, 비대화형·오입력 무변경")

        for platform in ("linux-x64", "windows-x64"):
            folder = store / "incoming" / platform
            folder.mkdir()
            entry = "UeDtLauncher.exe" if platform == "windows-x64" else "UeDtLauncher"
            package = folder / "launcher.zip"
            with ZipFile(str(package), "w") as zipped:
                zipped.writestr(entry, "synthetic payload")
            (folder / "release.json").write_text(json.dumps(dict(grant, schemaVersion=1, packageFile=package.name,
                packageSize=package.stat().st_size, packageSha256=digest(package), displayName="UE-DT Launcher",
                version="1.1.5", platform=platform, payloadRoot=".", entryPoint=entry)), encoding="ascii")
            job = json.loads(run(candidate, "ingest", str(folder)))["id"]
            run(candidate, "approve", job)
            run(candidate, "promote", "--project-id", "ue-dt-launcher", "--environment", "prod", "--channel",
                "stable", "--platform", platform, "--version", "1.1.5", "--expected-revision", "0", "--reason", "fixture")
        args = ["overview", "--rollout-check", "--expect", "1.1.5"]
        full = run(candidate, *args, ok=False)
        chosen = run(candidate, *args, "--clients", "pc-keep")
        def report(line):
            return Path(line.strip().split(" · 로그 ")[1]).expanduser().read_text(encoding="utf-8")
        assert "❌" in full and "pc-limited | 있음 | 아니요" in report(full) and "pc-old-first" not in report(full)
        assert "✅" in chosen and "pc-limited" not in report(chosen) and "주의: 30일 이상" in report(chosen)
        old_publish = baseline.parent.parent
        old = run(candidate, *args, "--clients", "pc-keep", "--active", str(old_publish), ok=False)
        assert "서버 버전 | 1.1.4 | 목표 1.1.5 | 실패" in report(old)
        print("PASS 양 OS 권장판, 전체·선택 PC 대상, 버전 제한, 오래된 접속의 비차단 경고")

        console = run(candidate, "console", answer="22\npc-keep\npc-keep\n0\n")
        assert "등록 PC 폐기 완료" in console and rows(candidate)["pc-keep"]["clientRevoked"]
        check_env = tools / "uedt-check-env"
        invalid = subprocess.run(["bash", str(check_env)], stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
        assert invalid.returncode == 1
        for field in ("V", "SHA", "SITE_UPLOAD", "SITE_ACTIVE", "SITE_CONFIG", "SITE_HEAD"):
            assert field.encode("ascii") in invalid.stdout
        populated = subprocess.check_output(["bash", "-uc", 'source "$1" && printf "%s\n" "$SITE_HEAD"', "_", str(check_env)],
                                            env=env)
        assert str(store / "authority/HEAD").encode("utf-8") in populated
        print("PASS 서버 값 일괄 점검, Bash 세션에 SITE_HEAD 자동 지정")


if __name__ == "__main__":
    main(*(Path(arg).resolve() for arg in sys.argv[1:]))
