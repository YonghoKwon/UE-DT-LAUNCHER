"""Run inside the isolated Rocky fixture with the repository's cutover nginx files mounted."""
import hashlib
import http.client
import json
import os
import pathlib
import pwd
import shutil
import socket
import subprocess
import tempfile
import time

OPERATOR = "uedt-fixture"

def command(args, *, expected=0, env=None):
    result = subprocess.run([str(arg) for arg in args], stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                            encoding="utf-8", timeout=45, env=env)
    expected_codes = (expected,) if isinstance(expected, int) else expected
    if result.returncode not in expected_codes:
        raise RuntimeError(result.stdout + result.stderr)
    return result.stdout


def challenge(host, port, headers=()):
    connection = http.client.HTTPConnection(host, port, timeout=3)
    try:
        connection.putrequest("GET", "/api/v1/auth/challenge?enrollmentDigest=" + "a" * 64)
        for name, value in headers:
            connection.putheader(name, value)
        connection.endheaders()
        response = connection.getresponse()
        body = response.read()
        return response.status, body, response.getheader("Cache-Control")
    finally:
        connection.close()


def wait_for_port(host, port, process):
    deadline = time.monotonic() + 30
    while time.monotonic() < deadline and process.poll() is None:
        try:
            with socket.create_connection((host, port), timeout=1):
                return
        except OSError:
            time.sleep(.2)
    raise RuntimeError("Fixture process did not listen on port {}".format(port))


def stop(process):
    if process.poll() is None:
        process.terminate()
        try:
            process.wait(timeout=10)
        except subprocess.TimeoutExpired:
            process.kill()
            process.wait()


def unprivileged():
    account = pwd.getpwnam(OPERATOR)
    os.setgroups([])
    os.setgid(account.pw_gid)
    os.setuid(account.pw_uid)


def run(root):
    client = root / "UeDtLauncher"
    server_dir = root / "server"
    shutil.copytree("/published/server", str(server_dir))
    shutil.copyfile("/published/linux/UeDtLauncher", str(client))
    server = server_dir / "UeDtLauncher.DistributionServer"
    for executable in (server, client):
        executable.chmod(0o755)

    host = socket.gethostbyname(socket.gethostname())
    origin = "http://" + host
    signing, public, config, policy, store = (root / name for name in
        ("signing.pem", "public.pem", "server.json", "policy.json", "store"))
    store.mkdir()
    command(["openssl", "genpkey", "-algorithm", "ec", "-pkeyopt", "ec_paramgen_curve:P-256", "-out", signing])
    command(["openssl", "pkey", "-in", signing, "-pubout", "-out", public])
    der = subprocess.check_output(["openssl", "pkey", "-pubin", "-in", str(public), "-outform", "DER"])
    policy.write_text('{"clients":[]}')
    config.write_text(json.dumps({"root": str(store), "publicUrl": origin, "listenUrl": "http://127.0.0.1:18500",
        "signingKeyPath": str(signing), "signingKeyId": "fixture-release", "policyPath": str(policy),
        "authenticationMode": "request-signature-v1"}))
    profile = root / "company-enrollment.json"
    profile.write_text(json.dumps({"schemaVersion": 1, "serverUrl": origin, "projectId": "demo",
        "environment": "prod", "channel": "stable", "role": "general", "signingKeyId": "fixture-release",
        "publicKeyPem": public.read_text(), "publicKeySha256": hashlib.sha256(der).hexdigest()}))
    account = pwd.getpwnam(OPERATOR)
    for path in (root, signing, policy, store):
        os.chown(str(path), account.pw_uid, account.pw_gid)
    env = dict(os.environ, UE_DT_AGENT_DATA_ROOT=str(root / "device"),
               DOTNET_BUNDLE_EXTRACT_BASE_DIR=str(root / "extract"), http_proxy="", HTTP_PROXY="",
               all_proxy="", ALL_PROXY="", no_proxy=host, NO_PROXY=host)
    nginx_conf = root / "nginx.conf"
    nginx_conf.write_text("worker_processes 1; events {} http { include /fixture-cutover.conf; }\n")
    nginx_command = ["nginx", "-p", str(root) + "/", "-c", str(nginx_conf)]
    command(nginx_command + ["-t"])
    with (root / "server.log").open("w") as log:
        backend = subprocess.Popen([str(server), "serve", "--config", str(config)], stdout=log, stderr=log,
                                   preexec_fn=unprivileged, env=env)
        try:
            wait_for_port("127.0.0.1", 18500, backend)
            nginx = subprocess.Popen(nginx_command + ["-g", "daemon off;"])
            try:
                wait_for_port(host, 80, nginx)
                verify(host, root, client, server, profile, config, env)
            finally:
                stop(nginx)
        finally:
            stop(backend)


def verify(host, root, client, server, profile, config, env):
    header = "X-Distribution-Client-IP"
    status, body, cache = challenge(host, 80, [
        (header, "192.0.2.41"), (header, "192.0.2.42"), ("X-Forwarded-For", "192.0.2.43"),
        ("Forwarded", "for=192.0.2.44")])
    assert status == 200 and json.loads(body)["address"] == host and cache == "no-store"
    assert challenge("127.0.0.1", 18500)[0] == 400
    assert challenge("127.0.0.1", 18500, [(header, "invalid")])[0] == 400
    assert challenge("127.0.0.1", 18500, [(header, "192.0.2.41"), (header, "192.0.2.42")])[0] == 400

    output = root / "enrollment"
    prefix = ["runuser", "-u", OPERATOR, "--"]
    prepare = command(prefix + [client, "enroll", "prepare", "--profile", profile, "--name", "fixture-pc",
                                "--output", output], env=env)
    assert "이 공개 요청 파일만 관리자에게 전달하세요" in prepare and "이 PC에 보관하세요" in prepare
    request, = output.glob("*.enroll.json")
    assert json.loads(request.read_text())["observation"]["address"] == host
    args = prefix + [server, "client-enroll", "--request", request, "--grant", "demo:prod:stable", "--config", config]
    command(args + ["--dry-run"], expected=1, env=env)
    args += ["--address", host]
    preview = json.loads(command(args + ["--dry-run"], env=env))
    assert preview["serverObservedAddress"] == host and preview["grantedAddresses"] == [host]
    launcher = root / "launcher.json"
    finish = prefix + [client, "enroll", "finish", "--profile", profile, "--session", output / "enrollment-session.json",
                       "--output", launcher]
    waiting = command(finish, expected=1, env=env)
    assert "같은 enroll finish 명령을 다시 실행하세요" in waiting and not launcher.exists()
    command(args + ["--confirm", preview["fingerprint"]], env=env)
    assert "런처 구성을 저장했습니다" in command(finish, env=env)
    original = launcher.read_bytes()
    assert json.loads(original)["security"]["credentialName"] == "fixture-pc"

    other = root / "other-enrollment"
    command(prefix + [client, "enroll", "prepare", "--profile", profile, "--name", "other-pc", "--output", other], env=env)
    other_finish = prefix + [client, "enroll", "finish", "--profile", profile, "--session", other / "enrollment-session.json",
                             "--output", launcher]
    with subprocess.Popen([str(arg) for arg in finish], stdout=subprocess.PIPE, stderr=subprocess.PIPE, env=env) as retry:
        try:
            command(other_finish, expected=(1, 2), env=env)
            _, error = retry.communicate(timeout=45)
            if retry.returncode != 0:
                assert "이 경로에서 등록 완료를 진행 중" in error.decode("utf-8")
                command(finish, env=env)
        finally:
            stop(retry)
    assert launcher.read_bytes() == original
    diagnosis = json.loads((root / "launcher.json.doctor.json").read_text())
    assert diagnosis["confirmed"] and diagnosis["configurationSha256"] == hashlib.sha256(original).hexdigest()
    print("PASS: cutover header overwrite, direct header rejection, explicit address, Korean CLI and signed enrollment")


if __name__ == "__main__":
    with tempfile.TemporaryDirectory(dir="/fixture") as directory:
        run(pathlib.Path(directory))
