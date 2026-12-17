"""Verify bounded error output at the operator-facing script entry points."""

from importlib import import_module
import hashlib
import os
from pathlib import Path
import shlex
import shutil
import subprocess
import sys
import tempfile
from zipfile import ZipFile

from ci_text import configure_console
from operator_error_assertions import assert_secret_absent, operator_error


configure_console()
REPO = Path(__file__).resolve().parents[1]
SCRIPTS = REPO / "scripts"
SECRETS = ("fixture-auth", "fixture-pass with spaces", "fixture-token", "fixture-signing",
           "fixture-pem-body", "fixture-pem-end", "fixture-folded", "fixture-url",
           "fixture-escaped", "fixture-cli-pass", "fixture-wrapped", "fixture-can't split tail",
           "fixture-basic-after-short-token", "fixture-declared-repeat",
           "FIXTURE-RETRY", "FIXTURE-RETRY with spaces", "FIXTURE-AUTH-ASSIGNMENT", "FIXTURE-TAIL")
SECRET_LINES = [
    "Authorization: Basic " + SECRETS[0],
    'passphrase = "' + SECRETS[1] + '"',
    '{"refreshToken":"' + SECRETS[2] + '"}',
    "--signing-key '" + SECRETS[3] + "'",
    "-----BEGIN ENCRYPTED PRIVATE KEY-----",
    SECRETS[4],
    SECRETS[5] + " -----END ENCRYPTED PRIVATE KEY-----",
    "Authorization: request-signature",
    "  " + SECRETS[6],
    "https://operator:" + SECRETS[7] + "@example.invalid/",
    r'{"passw\u006frd":"' + SECRETS[8] + '"}',
    "openssl -passin pass:" + SECRETS[9],
    "--token",
    SECRETS[10],
    "--password 'fixture-pass with spaces' token=fixture-token",
    "--password " + shlex.quote(SECRETS[11]),
    "raw repeat " + SECRETS[11],
    "PowerShell repeat '" + SECRETS[11].replace("'", "''") + "'",
    "--token a",
    "Authorization: Basic " + SECRETS[12],
    "passphrase: " + SECRETS[13],
    SECRETS[13],
    "passphrase=FIXTURE-RETRY operation=verify",
    "retry FIXTURE-RETRY",
    'token="FIXTURE-RETRY with spaces" operation=verify',
    "retry FIXTURE-RETRY with spaces",
    "Authorization=Basic FIXTURE-AUTH-ASSIGNMENT",
    "retry FIXTURE-AUTH-ASSIGNMENT",
    "passphrase: alpha FIXTURE-TAIL",
    "retry alpha FIXTURE-TAIL",
    "secret FIXTURE-RETRY operation=verify",
]


def call(args, rc, stage, env, diagnostic=None, expect_log=None, secret=None):
    run = subprocess.run(args, env=env, stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=30)
    assert run.returncode == rc, (args, run.returncode, run.stdout, run.stderr)
    output = run.stderr.decode("utf-8")
    block = output.split("===== 오류 (이 부분을 복사해서 전달) =====", 1)[-1]
    if diagnostic:
        assert diagnostic in output, output
    path = operator_error(output, stage, rc)
    if secret:
        assert_secret_absent(secret, path, run.stdout, run.stderr)
    shared = path.read_text(encoding="utf-8")
    if expect_log:
        assert expect_log in shared, shared
    for secret in SECRETS:
        assert secret not in block and secret not in shared, secret
    if os.name != "nt":
        assert path.stat().st_mode & 0o777 == 0o600, path
    return run.stdout


def linux(root, env, detail):
    blocks = import_module("operator-error-blocks")
    helpers = blocks.bash_helpers()
    fake = root / "fail.py"
    fake.write_text("import sys\nsys.stderr.buffer.write(open(sys.argv[1], 'rb').read())\nsys.exit(47)\n",
                    encoding="utf-8")
    protected_tmp = root / "launcher-versions" / "slot"
    protected_tmp.mkdir(parents=True)
    protected_env = dict(env, TMPDIR=str(protected_tmp))
    call([sys.executable, "-B", str(SCRIPTS / "install-linux-portable.py"), "--run"],
         2, "run", protected_env, "사용법")
    call(["bash", "-c", helpers + '\n"$1" "$2" "$3"; rc=$?; uedt_error subprocess "$rc" "$3"; exit "$rc"',
          "_", sys.executable, str(fake), str(detail)],
         47, "subprocess", protected_env, "핵심 오류")
    assert "<redacted>" in detail.with_name(detail.name + ".share.log").read_text(encoding="utf-8")
    assert not any(protected_tmp.iterdir()), "Error reporting modified the launcher slot"
    call(["bash", "-c", helpers + '\nuedt_run denied "$1"', "_", str(detail)], 126, "denied", env)
    raw = "요청이 아직 승인되지 않았습니다."
    command = helpers + "\nuedt_run enroll-finish bash -c 'printf \"%s\\n\" \"$1\"; exit 1' _ \"$1\""
    output = call(["bash", "-c", command, "_", raw], 1, "enroll-finish", env, raw, expect_log=raw)
    assert output == (raw + "\n").encode("utf-8")
    call([sys.executable, "-B", str(SCRIPTS / "install-linux-portable.py"), "--archive", str(root / "absent.tar.gz"),
          "--sha256", "0" * 64, "--install-dir", str(root / "launcher")], 1, "install", env)
    call([sys.executable, "-B", str(SCRIPTS / "uedt-update"), "--apply", "--verify", "--site-values",
          str(root / "absent.json")], 1, "values", env, "SiteValuesError")

    options = root / "trace.py"
    options.write_text(
        "import sys\nsys.path.insert(0, sys.argv[1])\nfrom operator_error import report\n"
        'try:\n    raise RuntimeError("실패 password: " + sys.argv[2])\n'
        'except RuntimeError as error:\n    sys.exit(report("exception", 3, error=error))\n', encoding="utf-8")
    call([sys.executable, "-B", str(options), str(SCRIPTS), SECRETS[1]], 3, "exception", env, "RuntimeError")

    build_bundle = import_module("build-dt-setup-bundle")
    bundle = root / "bundle"
    bundle.mkdir()
    build_bundle.normalized_scripts(bundle)
    call(["bash", str(bundle / "tools/uedt-intake.sh")], 2, "intake", env, "완료 폴더")
    call(["bash", str(bundle / "tools/uedt-check-env")], 1, "server-values", env, "SITE_CONFIG")
    call(["bash", str(bundle / "dt-setup.sh"), "check", "--config", str(root / "absent.conf")],
         1, "check", env, "FileNotFoundError")
    helper_path = bundle / "operator_error.py"
    parked = helper_path.with_suffix(".fixture")
    helper_path.rename(str(parked))
    try:
        call(["bash", str(bundle / "dt-setup.sh"), "verify"], 1, "verify", env, "Python 오류 표시")
    finally:
        parked.rename(str(helper_path))
    call(["bash", str(bundle / "prepare-server-bundle.sh")], 1, "prepare", env, "승인된 SHA-256")
    call([sys.executable, "-I", "-B", str(bundle / "update-site.py"), "preflight", "--site-values",
          str(root / "absent.json"), "--expect", "1.1.7", "a" * 64], 2, "values", env, "값 세팅 블록")
    secret = b"r97-FIXTURE-only-never-print"
    rejected = root / "rejected-values.json"
    rejected.write_bytes(b'{"schemaVersion":1,"server":{"account":"fixture","version":"1.1.7","sha256":"' + secret +
                         b'","archive":"/tmp/approved.zip","previousVersion":"1.1.6"}}')
    rejected.chmod(0o600)
    call([sys.executable, "-I", "-B", str(bundle / "update-site.py"), "preflight", "--site-values", str(rejected),
          "--expect", "1.1.7", "a" * 64], 2, "values", env, "server.sha256", secret=secret)
    rejected.write_bytes(b'{"publicUrl":"http://fixture.test","signingKeyId":"fixture","nginxMode":"coexist",'
                         b'"legacyProbe":"/legacy.zip","passphrase":"' + secret + b'"}')
    call(["bash", str(bundle / "dt-setup.sh"), "check", "--config", str(rejected)],
         1, "check", env, "Review the fields", secret=secret)
    rejected.write_bytes(b'{"schemaVersion":1,"linux":{"account":"fixture","version":"1.1.7","commit":"' + secret +
                         b'","launcher":"/tmp/UeDtLauncher","config":"/tmp/config.json"}}')
    call([sys.executable, "-B", str(SCRIPTS / "uedt-update"), "--apply", "--verify", "--site-values", str(rejected)],
         1, "values", env, "linux.commit", secret=secret)
    call([sys.executable, "-B", str(bundle / "tools/uedt-clean-logs")], 1, "log-clean", env, "설치된 배포 서버")
    launcher_scripts = root / "portable"
    launcher_scripts.mkdir()
    for name in ("uedt-clean-logs", "operator-error.sh", "operator_error.py", "run-linux-portable.sh", "uedt-update"):
        (launcher_scripts / name).write_bytes((SCRIPTS / name).read_bytes().replace(b"\r\n", b"\n"))
    call(["bash", str(launcher_scripts / "uedt-clean-logs"), str(root / "absent-launcher")],
         2, "log-clean", env, "활성 Linux 런처")
    runner = str(launcher_scripts / "run-linux-portable.sh")
    call(["sh", runner], 2, "run", env, "사용법")
    call(["sh", runner, str(root / "absent-launcher")], 2, "run", env, "설치기와 동봉")
    without_python = root / "no-python"
    without_python.mkdir()
    for name in ("bash", "dirname", "mktemp", "readlink"):
        (without_python / name).symlink_to(shutil.which(name))
    call(["/bin/sh", runner, str(root / "absent-launcher")], 127, "run",
         dict(env, PATH=str(without_python)), "Python 오류 표시")
    updater = str(launcher_scripts / "uedt-update")
    call(["/bin/sh", updater, "--apply", "--verify"], 127, "launcher-update",
         dict(env, PATH=str(without_python)), "Python 오류 표시")
    call(["/bin/sh", updater, "--apply", "--verify"], 1, "launcher-update", env, "동봉 모듈")

    (launcher_scripts / "install-linux-portable.py").write_bytes((SCRIPTS / "install-linux-portable.py").read_bytes())
    call(["sh", runner, str(root / "absent-launcher")], 1, "run", env, "런처를 시작하지 못했습니다")
    success = root / "success"
    payload = b'{"name":"quoted\\u0022text"}\n'
    success.write_bytes(b"#!/bin/sh\nprintf '%s\\n' '" + payload.rstrip() + b"'\nprintf 'note\\n' >&2\n")
    success.chmod(0o700)
    old = subprocess.run([str(success)], env=env, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
    new = subprocess.run(["sh", runner, str(success)], env=env, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
    import json
    assert (new.returncode, new.stdout, new.stderr) == (old.returncode, old.stdout, old.stderr)
    assert new.stdout == payload and json.loads(new.stdout)["name"] == 'quoted"text'
    check_unterminated_prompt(root, runner, env)
    failure = root / "terminal-failure"
    failure.write_text("#!/bin/sh\n[ -t 1 ] && [ -t 2 ] || exit 77\n"
                       "printf '등록 승인 대기\\n'\nprintf '등록 승인 대기\\n' >&9\nexit 1\n", encoding="utf-8")
    failure.chmod(0o700)
    visible, share = interactive_bash(
        'sh "$UEDT_RUNNER_FIXTURE" "$UEDT_FAILURE_FIXTURE" && :',
        dict(env, UEDT_RUNNER_FIXTURE=runner, UEDT_FAILURE_FIXTURE=str(failure)), "run", 1)
    assert visible.startswith("등록 승인 대기\n") and "원인: 등록 승인 대기" in visible
    assert "등록 승인 대기" in share.read_text(encoding="utf-8")

    step = root / "site-step.py"
    step.write_text(
        "import runpy, sys\nfrom pathlib import Path\nfrom types import SimpleNamespace\n"
        "site = runpy.run_path(sys.argv[1])\nlog = Path(sys.argv[2])\n"
        "update = site['SiteUpdate'](SimpleNamespace(version='1.1.7', operation='apply', site_values=True), log)\n"
        "update.step('install-check', lambda: update.command([sys.executable, '-c', sys.argv[3]], '외부 명령 오류'))\n",
        encoding="utf-8")
    command = "import sys; sys.stderr.write('Authorization: Basic fixture-auth\\n'); sys.exit(47)"
    call([sys.executable, "-B", str(step), str(bundle / "update-site.py"), str(root), command],
         47, "install-check", env, "외부 명령 오류")

    guide = import_module("rollout-guide-blocks")
    paste = guide.linux_update("1.1.7", "a" * 40)
    call(["bash", "-c", paste], 2, "values", dict(env, HOME=str(root)), "값 세팅 블록")
    interactive_bash(paste, dict(env, HOME=str(root)), "values", 2)
    interactive_bash('source "$UEDT_CHECK_FIXTURE" && :', dict(env, UEDT_CHECK_FIXTURE=str(bundle / "tools/uedt-check-env")),
                     "server-values", 1)


def check_unterminated_prompt(root, runner, env):
    import pty
    import select
    prompt = root / "prompt"
    prompt.write_text("#!/bin/sh\n[ -t 1 ] && [ -t 2 ] || exit 77\nprintf 'answer now> ' >&2\nread -r answer\n[ \"$answer\" = yes ]\n",
                      encoding="ascii")
    prompt.chmod(0o700)
    master, slave = pty.openpty()
    with subprocess.Popen(["sh", runner, str(prompt)], stdin=slave, stdout=slave, stderr=slave, env=env) as proc:
        os.close(slave)
        try:
            assert select.select([master], [], [], 5)[0], "Prompt was delayed"
            assert b"answer now> " in os.read(master, 1024)
            os.write(master, b"yes\n")
            assert proc.wait(timeout=5) == 0
        finally:
            os.close(master)
            if proc.poll() is None:
                proc.kill()


def interactive_bash(block, env, stage, code):
    import errno
    import pty
    import re
    import select
    import termios
    import time

    pid, terminal = pty.fork()
    if pid == 0:
        os.execvpe("bash", ["bash", "--noprofile", "--norc", "--noediting", "-i"],
                   dict(env, PS1="UEDT_READY>", PS2="UEDT_MORE>", PROMPT_COMMAND=""))
    flags = termios.tcgetattr(terminal)
    flags[3] &= ~termios.ECHO
    termios.tcsetattr(terminal, termios.TCSANOW, flags)
    commands = ("set -e\n" + block + '\nobserved=$?\n[[ $- == *e* ]]\nprintf "SESSION-ALIVE:%s\\n" "$observed"\nexit\n')
    pending = iter(commands.encode("utf-8").splitlines(keepends=True))
    output = bytearray()
    deadline = time.monotonic() + 20
    prompt = re.compile(rb"UEDT_(?:READY|MORE)>")
    awaiting = b""
    while time.monotonic() < deadline:
        if not select.select([terminal], [], [], 1)[0]:
            continue
        try:
            awaiting += os.read(terminal, 4096)
        except OSError as error:
            if error.errno != errno.EIO:
                raise
            final = (output + awaiting).decode("utf-8").replace("\r", "")
            os.close(terminal)
            _, status = os.waitpid(pid, 0)
            assert status == 0 and "SESSION-ALIVE:" + str(code) in final, final
            ending = final.split("===== 끝 =====\n", 1)
            share = operator_error(ending[0] + "===== 끝 =====", stage, code)
            return final, share
        if prompt.search(awaiting):
            sections = prompt.split(awaiting)
            output.extend(b"".join(sections[:-1]))
            awaiting = sections[-1]
            command = next(pending, b"")
            if command:
                assert os.write(terminal, command) == len(command)
    os.close(terminal)
    os.waitpid(pid, 0)
    raise AssertionError("Interactive Bash did not exit after the pasted failure: " +
                         (output + awaiting).decode("utf-8", errors="replace"))


def windows(root, env, detail):
    script = root / "error-fixture.ps1"
    script.write_text(
        "$ErrorActionPreference = 'Stop'\n"
        "$expected = [Console]::OutputEncoding.CodePage\n"
        "& ([ScriptBlock]::Create((Get-Content -LiteralPath $env:UEDT_ERROR_HELPER -Raw -Encoding UTF8))) "
        "'verify' 47 $env:UEDT_ERROR_LOG\n"
        "if ($expected -ne [Console]::OutputEncoding.CodePage) { exit 92 }\n"
        "exit 47\n", encoding="utf-8-sig")
    windows_env = dict(env, UEDT_ERROR_LOG=str(detail), UEDT_ERROR_HELPER=str(SCRIPTS / "operator-error.ps1"))
    powershell = ["powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File"]
    call([*powershell, str(script)], 47, "verify", windows_env, "핵심 오류")
    # A collision forces the copy to fail. The wrapper still returns the child code.
    shared = detail.with_name(detail.name + ".share.log")
    saved = shared.read_bytes()
    blocked = subprocess.run([*powershell, str(script)], env=windows_env,
                             stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=30)
    assert blocked.returncode == 47 and "전달용 로그를 기록할 수 없습니다." in blocked.stderr.decode("utf-8")
    assert shared.read_bytes() == saved
    # The release ZIP carries the helper inline. The checked-in script loads
    # the same implementation by its full sibling path.
    for name in ("operator-error.ps1", "uedt-update.ps1", "prepare-launcher-folder.ps1", "WindowsLauncherFolderAcl.cs"):
        (root / name).write_text((SCRIPTS / name).read_text(encoding="utf-8-sig"), encoding="utf-8-sig")
    call([*powershell, str(root / "uedt-update.ps1")], 2, "input", windows_env, "입력")
    call([*powershell, str(root / "prepare-launcher-folder.ps1")], 1, "prepare-folder", windows_env, "Use -LauncherFolder")
    archive = root / "approved.zip"
    with ZipFile(archive, "w") as fixture:
        fixture.writestr("UeDtLauncher.exe", b"fixture launcher bytes")
    profile = root / "profile.json"
    profile.write_text('{"fixture":true}', encoding="ascii")
    destination = root / "새 폴더"
    arguments = [*powershell, str(root / "prepare-launcher-folder.ps1"), "-LauncherFolder", str(destination),
                 "-InstallZip", str(archive), "-EnrollmentProfile", str(profile), "-InstallZipSha256"]
    call([*arguments, "a" * 64], 1, "windows-setup", windows_env, "SHA-256")
    assert not destination.exists()
    expected = hashlib.sha256(archive.read_bytes()).hexdigest()
    installed = subprocess.run([*arguments, expected], env=windows_env, capture_output=True, check=True)
    assert b"OK stage=windows-setup" in installed.stdout
    unrelated = destination / "unrelated.txt"
    unrelated.write_bytes(b"unrelated")
    call([*arguments, expected], 1, "windows-setup", windows_env, unrelated.name)
    assert unrelated.read_bytes() == b"unrelated"
    assert (destination / "UeDtLauncher.exe").read_bytes() == b"fixture launcher bytes"
    assert (destination / "company-enrollment.json").read_bytes() == profile.read_bytes()


if __name__ == "__main__":
    with tempfile.TemporaryDirectory(prefix="uedt-operator-error-test-") as temporary:
        root = Path(temporary).resolve()
        env = dict(os.environ, TMPDIR=temporary, TEMP=temporary, PYTHONIOENCODING="ascii:strict")
        detail = root / "fixture.log"
        lines = ["earlier " + str(index) for index in range(30)] + SECRET_LINES + ["long " + "x" * 300, "핵심 오류"]
        detail.write_text("\n".join(lines), encoding="utf-8")
        detail.chmod(0o600)
        (windows if os.name == "nt" else linux)(root, env, detail)
        assert detail.read_text(encoding="utf-8") == "\n".join(lines)
    print("PASS operator error blocks preserve rc and logs, bound console output and hide fixture secrets")
