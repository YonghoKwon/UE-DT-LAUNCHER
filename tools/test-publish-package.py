"""Owned Windows client and disposable Rocky/nginx end-to-end HTTP upload proof."""
from ci_text import configure_console
configure_console()

import argparse
import ipaddress
import json
import os
from pathlib import Path
import queue
import socket
import subprocess
import threading
import time
import uuid
from urllib.error import HTTPError
from urllib.request import ProxyHandler, build_opener

from fixture_contract import claim, digest


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


def write_json(path, value):
    path.write_text(json.dumps(value, indent=2), encoding="utf-8")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--root", required=True, type=Path)
    parser.add_argument("--cohort", required=True, type=Path)
    parser.add_argument("--image", required=True)
    parser.add_argument("--mib", type=int, default=1536)
    args = parser.parse_args()
    require(os.name == "nt", "Use a Windows host for this client acceptance proof.")
    require(1 <= args.mib <= 1536, "Fixture size is outside the owned store budget.")
    root = claim(args.root.absolute())
    cohort = args.cohort.resolve(strict=True)
    repo = Path(__file__).resolve().parents[1]
    launcher = cohort / "win-launcher/UeDtLauncher.exe"
    templates = repo / "packaging/linux/dt-setup/nginx"
    fixture_script = root / "test-host.sh"
    fixture_script.write_bytes((repo / "tools/docker/prod-server/test-publish-package-host.sh").read_bytes().replace(b"\r\n", b"\n"))
    with socket.socket() as reservation:
        reservation.bind(("127.0.0.1", 0))
        port = reservation.getsockname()[1]
    origin = f"http://127.0.0.1:{port}"
    name = "uedt-next06-" + uuid.uuid4().hex[:12]
    env = {**os.environ, "UE_DT_AGENT_DATA_ROOT": str(root / "credentials")}

    def run(*argv, log, text_input=None):
        result = subprocess.run([str(arg) for arg in argv], input=None if text_input is None else text_input.encode("utf-8"),
                                capture_output=True, timeout=1800, env=env)
        stdout = result.stdout.decode("utf-8")
        stderr = result.stderr.decode("utf-8")
        (root / log).write_text(stdout + stderr, encoding="utf-8")
        require(result.returncode == 0, f"Fixture command failed ({log}, exit {result.returncode})")
        return stdout

    def client(*argv, log):
        return run(launcher, *argv, log=log)

    def in_server(*argv, log, text_input=None):
        return run("docker", "exec", "-i", "--user", "301", name, *argv, log=log, text_input=text_input)

    client("credential", "keygen", "--name", "publish-lab", "--key-id", "publish-lab-key",
           "--storage", "portable", "--public-out", root / "device-public.json", log="registration.log")
    folder = root / "source"
    folder.mkdir()
    (folder / "game.exe").write_bytes(b"synthetic UE entry point, never executed")
    with (folder / "payload.bin").open("wb") as payload:
        for _ in range(args.mib):
            payload.write(os.urandom(1024 * 1024))
    original = digest(folder / "payload.bin")

    run("docker", "run", "--pull", "never", "-d", "--privileged", "--name", name,
        "-p", f"127.0.0.1:{port}:80", "-e", "PUBLIC_URL=" + origin,
        "--mount", f"type=bind,source={cohort},target=/cohort,readonly",
        "--mount", f"type=bind,source={templates},target=/templates,readonly",
        "--mount", f"type=bind,source={root},target=/proof", args.image,
        "bash", "/proof/test-host.sh", log="container-start.log")
    try:
        deadline = time.monotonic() + 90
        while not (root / "ready").exists():
            require(time.monotonic() < deadline, "Owned Rocky fixture failed readiness.")
            state = subprocess.run(["docker", "inspect", "--format", "{{.State.Running}}", name],
                                   capture_output=True, encoding="utf-8", timeout=10)
            require(state.returncode == 0 and state.stdout.strip() == "true", "Owned Rocky fixture exited before readiness.")
            time.sleep(.5)
        request_url = build_opener(ProxyHandler({})).open
        try:
            request_url(origin + "/api/v1/catalog", timeout=5)
        except HTTPError as error:
            require(error.code == 401, "Owned endpoint did not require authentication.")
        else:
            raise RuntimeError("Owned endpoint did not require authentication.")
        web_log = run("docker", "exec", name, "tail", "-1", "/var/log/nginx/ue-dt-signed-access.log", log="client-address.log")
        observed = str(ipaddress.ip_address(web_log.split()[0]))
        policy_edit = (
            "import json,os,sys; p='/dt/config/policy.json'; "
            "f=open(p,encoding='utf-8'); policy=json.load(f); f.close(); "
            "policy['clients'][0]['addresses']=[sys.argv[1]]; "
            "f=open(p+'.fixture','x',encoding='utf-8'); json.dump(policy,f); f.close(); os.replace(p+'.fixture',p)"
        )
        in_server("python3", "-c", policy_edit, observed, log="policy-address.log")
        config = root / "launcher.json"
        write_json(config, {"schemaVersion": 3, "deploymentMode": "portable", "distributionServerUrl": origin,
                            "projectId": "demo", "clientProfile": "developer", "environment": "prod", "channel": "stable",
                            "versionPolicy": "exact", "requestedVersion": "1.0.0", "targetPlatform": "windows-x64",
                            "installDir": str(root / "apps"), "stateRootDir": str(root / "state"), "logDir": str(root / "logs"),
                            "requireSignedManifests": True, "launchAfterUpdate": False,
                            "security": {"authenticationMode": "request-signature-v1", "requireHttps": False,
                                         "credentialName": "publish-lab", "allowedDownloadHosts": ["127.0.0.1"],
                                         "trustedSigningKeys": [{"keyId": "release-1", "publicKeyPath": str(root / "release-public.pem")}]}})
        package_args = ["publish-package", "--project-id", "demo", "--version", "1.0.0", "--entry-point",
                        "game.exe", "--source", str(folder), "--platform", "windows-x64", "--config", str(config)]
        client(*package_args, "--dry-run", log="dry-run.log")
        started = time.monotonic()
        if args.mib >= 100:
            first = subprocess.Popen([launcher, *package_args], stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True,
                                     encoding="utf-8", env=env, creationflags=subprocess.CREATE_NO_WINDOW)
            lines = queue.Queue()

            def collect():
                for line in first.stdout:
                    lines.put(line)
                lines.put(None)

            threading.Thread(target=collect, daemon=True).start()
            work = None
            interrupted = False
            try:
                with (root / "interrupted.log").open("w", encoding="utf-8") as log:
                    while True:
                        line = lines.get(timeout=600)
                        require(line is not None, "Package client exited before the forced disconnect.")
                        log.write(line)
                        if line.startswith("Saved work: "):
                            work = Path(line.removeprefix("Saved work: ").strip())
                        if line.startswith("Uploaded chunks: 128/"):
                            require(work is not None and first.poll() is None, "Upload did not reach the owned interruption point.")
                            first.kill()
                            interrupted = True
                            break
            finally:
                if first.poll() is None:
                    first.kill()
                first.wait(timeout=15)
            resumed_at = time.monotonic()
            output = client("publish-package", "--resume", work, "--config", config, log="resume.log")
        else:
            interrupted = False
            resumed_at = started
            output = client(*package_args, log="package.log")
            work = Path(next(line for line in output.splitlines() if line.startswith("Saved work: ")).removeprefix("Saved work: ").strip())
        ready_at = time.monotonic()
        receipt = json.loads(output[output.index("{"):])
        require(receipt["state"] == "submitted" and receipt["intakeState"] == "pending", "Intake did not reach pending.")
        metadata = json.loads((work / "release.json").read_text(encoding="utf-8"))
        expected = digest(work / "package.zip")
        require(expected == metadata["packageSha256"], "Saved package metadata does not match the ZIP.")
        actual = in_server("sha256sum", f"/dt/store/incoming/http-{receipt['id']}/package.zip", log="server-hash.log")
        require(actual.split()[0] == expected, "Published HTTP ingress changed the ZIP hash.")
        server = "/dt/publish/linux-server/UeDtLauncher.DistributionServer"
        release = "demo/prod/stable/1.0.0/windows-x64"
        command = f"{server} release accept --upload-id {receipt['id']} --reason fixture --config /dt/config/server.json"
        confirmation = f"approve {release}\npromote {release} 0\n"
        control = in_server("script", "-qec", command, "/dev/null", log="accept.log", text_input=confirmation)
        require(f"Recommended {release} | revision 1" in control, "Confirmed accept did not promote the exact release.")
        client("run", "--config", config, "--no-launch", log="windows-install.log")
        installed = list((root / "apps").rglob("payload.bin"))
        require(len(installed) == 1 and digest(installed[0]) == original, "Windows installation payload differs.")
        require(digest(folder / "payload.bin") == original, "Original source was modified.")
        write_json(root / "summary.json", {"packageBytes": metadata["packageSize"], "archiveSha256": expected,
                                          "serverHashMatches": True, "forcedDisconnects": int(interrupted), "resumed": interrupted,
                                          "savedFirstChunks": 128 if interrupted else 0,
                                          "elapsedPackagingUploadAndIntakeSeconds": round(ready_at - started, 3),
                                          "resumeAndIntakeSeconds": round(ready_at - resumed_at, 3),
                                          "promotionRevision": 1, "windowsInstalledHashMatches": True})
        print("PASS: Rocky nginx upload, exact intake and promotion, Windows installation")
    finally:
        with (root / "container.log").open("w", encoding="utf-8") as log:
            subprocess.run(["docker", "logs", name], stdout=log, stderr=log, timeout=30)
        stopped = subprocess.run(["docker", "stop", "--time", "30", name], capture_output=True, timeout=40)
        require(stopped.returncode == 0, "Unable to stop the owned test container.")
        removed = subprocess.run(["docker", "rm", name], capture_output=True, timeout=30)
        require(removed.returncode == 0, "Unable to remove the stopped owned test container.")


if __name__ == "__main__":
    main()
