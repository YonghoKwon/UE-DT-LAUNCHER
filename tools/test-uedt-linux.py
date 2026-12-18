#!/usr/bin/env python3
"""Unit tests for scripts/uedt-linux (cross-platform syntax + Linux behavior)."""

from ci_text import configure_console
configure_console()

import argparse
import ast
import contextlib
import hashlib
import io
import json
import os
from pathlib import Path
import platform
import py_compile
import runpy
import shlex
import stat
import subprocess
import sys
import tempfile
import unicodedata
from types import SimpleNamespace
from unittest.mock import Mock, patch


REPO = Path(__file__).resolve().parents[1]
SCRIPT = REPO / "scripts" / "uedt-linux"
SERVER_SCRIPT = REPO / "packaging/linux/dt-setup/tools/uedt-server"
ROUTES = {
    "status": ("cmd_status", ()), "disk status": ("cmd_disk_status", ()),
    "location": ("cmd_location", ()), "location show": ("cmd_location", ("show",)),
    "location set": ("cmd_location", ("set",)), "location adopt": ("cmd_location", ("adopt",)),
    "update": ("cmd_update", ()), "run": ("cmd_run", ()), "setup": ("cmd_setup", ()),
    "enroll-finish": ("cmd_enroll_finish", ()), "enroll-retry": ("cmd_enroll_retry", ()),
    "adopt": ("cmd_adopt", ()), "uninstall": ("cmd_uninstall", ()), "log clean": ("cmd_log_clean", ()),
}


def test_device_banner():
    if platform.system() != "Linux":
        return
    for script, role in ((SCRIPT, "Linux 런처 클라이언트"), (SERVER_SCRIPT, "Linux 패키징 배포 서버")):
        main = runpy.run_path(str(script))["main"]
        for tty, redirected in ((True, None), (True, "stdin"), (True, "stdout"), (True, "stderr"), (False, None)):
            streams = {name: io.StringIO() for name in ("stdin", "stdout", "stderr")}
            for name, stream in streams.items():
                stream.isatty = lambda name=name: tty and name != redirected
            with patch.multiple(sys, **streams), patch("socket.gethostname", return_value="demo-host"), \
                    patch("pwd.getpwuid", return_value=SimpleNamespace(pw_name="demo-ops")):
                assert main(["--help"]) == 0
            lines = streams["stdout"].getvalue().splitlines()
            expected = "[{}] demo-host · demo-ops".format(role)
            assert (lines[0] == expected) == (tty and redirected is None), lines
            assert lines[-1].endswith("help <명령>"), lines
    print("PASS terminal device headers and redirected output")


def test_login_path_offer():
    if platform.system() != "Linux" or os.geteuid() == 0:
        return
    module = runpy.run_path(str(REPO / "scripts/linux-short-command-path.py"))
    offer = module["offer_path"]
    line = module["PATH_LINE"] + "\n"
    real_open = open

    class CapturedTerminal(io.StringIO):
        def close(self):
            pass

    with tempfile.TemporaryDirectory(prefix="uedt-path-") as directory:
        home = Path(directory)
        account = SimpleNamespace(pw_dir=directory, pw_name="path-fixture", pw_shell="/bin/bash")
        profile = home / ".bash_profile"
        (home / "bin").mkdir()
        for command in ("uedt-server", "uedt-linux"):
            executable = home / "bin" / command
            executable.write_text("#!/bin/bash\nprintf '%s\\n' fixture-command\n", encoding="utf-8")
            executable.chmod(0o700)

        def run(command, answer=None, path="/usr/bin:/bin", show_only=False):
            stdout = io.StringIO()
            tty = CapturedTerminal()
            stdin = io.StringIO((answer or "") + "\n")
            stdin.isatty = lambda: answer is not None
            with patch("pwd.getpwuid", return_value=account), patch(
                    "select.select", side_effect=[([], [], []), ([stdin], [], [])]), \
                    patch.dict(offer.__globals__, {"open": lambda name, *a, **kw:
                                                  tty if name == "/dev/tty" else real_open(name, *a, **kw)}), \
                    patch.object(sys, "stdin", stdin), contextlib.redirect_stdout(stdout), \
                    patch.dict(os.environ, {"PATH": path}):
                offer(command, show_only=show_only)
            return stdout.getvalue() + tty.getvalue()

        old_mask = os.umask(0o002)
        try:
            profile.write_text(":\n", encoding="utf-8")
            (home / ".profile").write_text("# lower priority\n", encoding="utf-8")
            before = profile.stat()
            for command in ("uedt-server", "uedt-linux"):
                for answer in ("n", None):
                    assert line in run(command, answer, path=str(home / "bin") + ":/usr/bin:/bin")
                    assert profile.read_text(encoding="utf-8") == ":\n"
                    assert profile.stat().st_mtime_ns == before.st_mtime_ns
            assert line in run("uedt-linux", "path", show_only=True)
            assert profile.read_text(encoding="utf-8") == ":\n"
            accepted = run("uedt-server", "path")
            assert str(profile) in accepted and "PATH 설정 완료" in accepted
            after = profile.stat()
            assert (after.st_mode, after.st_ino) == (before.st_mode, before.st_ino)
            assert profile.read_text(encoding="utf-8").count(line) == 1
            assert "다시 로그인" in run("uedt-linux", "path")
            assert run("uedt-linux", "path", path=str(home / "bin") + ":/usr/bin:/bin") == ""
            assert profile.stat().st_mtime_ns == after.st_mtime_ns
            assert (home / ".profile").read_text(encoding="utf-8") == "# lower priority\n"
            for command in ("uedt-server", "uedt-linux"):
                result = subprocess.run([account.pw_shell, "--login", "-c", command],
                                        env=dict(os.environ, HOME=directory, PATH="/usr/bin:/bin"),
                                        stdout=subprocess.PIPE, check=True, timeout=5)
                assert result.stdout == b"fixture-command\n"

            profile.unlink()
            other = home / ".linked-profile"
            other.write_text(":\n", encoding="utf-8")
            profile.symlink_to(other)
            assert "링크 또는 소유권" in run("uedt-server", "path")
            assert profile.is_symlink() and other.read_text(encoding="utf-8") == ":\n"
            profile.unlink()
            (home / ".profile").unlink()
            assert "PATH 설정 완료" in run("uedt-linux", "path")
            if stat.S_IMODE(before.st_mode) == 0o664:
                assert stat.S_IMODE(profile.stat().st_mode) == 0o600
            else:
                print("SKIP startup file mode on filesystem without expected umask 0002 behavior")
            assert profile.read_text(encoding="utf-8").count(line) == 1
        finally:
            os.umask(old_mask)
    print("PASS login PATH, consent, decline, unattended mode, idempotence and linked startup file")


def test_login_path_only_accepts_input_after_prompt():
    if platform.system() != "Linux" or os.geteuid() == 0:
        return
    import errno
    import pty
    import select
    import signal
    import time

    offer = runpy.run_path(str(REPO / "scripts/linux-short-command-path.py"))["offer_path"]
    cases = ((b"y", b"\n", False), (b"", b"path\n", True), (b"", b"y\n", False),
             (b"", b"\n", False), (b"echo NEXT\n", b"", False), (b"y\n", b"", False))
    for pending, answer, changed in cases:
        with tempfile.TemporaryDirectory(prefix="uedt-path-input-") as directory:
            home = Path(directory)
            profile = home / ".bash_profile"
            profile.write_text(":\n", encoding="utf-8")
            account = SimpleNamespace(pw_dir=directory, pw_name="path-fixture", pw_shell="/bin/bash")
            gate, start = os.pipe()
            pid, terminal = pty.fork()
            if pid == 0:
                try:
                    os.close(start)
                    os.read(gate, 1)
                    os.close(gate)
                    with patch("pwd.getpwuid", return_value=account):
                        offer("uedt-linux")
                    if pending.endswith(b"\n"):
                        print("NEXT=" + sys.stdin.readline().strip(), flush=True)
                except Exception:
                    import traceback
                    traceback.print_exc()
                    os._exit(1)
                os._exit(0)
            os.close(gate)
            try:
                if pending:
                    os.write(terminal, pending)
                    if pending.endswith(b"\n"):
                        os.write(terminal, b"sentinel\n")
                os.write(start, b"1")
                output = b""
                prompts = ("추가할까요?".encode("utf-8"), "추가하려면 path".encode("utf-8"))
                answered = False
                deadline = time.monotonic() + 10
                while time.monotonic() < deadline:
                    if not select.select([terminal], [], [], 0.1)[0]:
                        continue
                    try:
                        data = os.read(terminal, 4096)
                    except OSError as error:
                        if error.errno != errno.EIO:
                            raise
                        break
                    if not data:
                        break
                    output += data
                    if answer and not answered and any(prompt in output for prompt in prompts):
                        os.write(terminal, answer)
                        answered = True
                else:
                    raise AssertionError("PATH prompt never completed")
                if answer:
                    assert answered, output
                else:
                    assert b"NEXT=" + pending.strip() in output and not any(prompt in output for prompt in prompts), output
                assert (b'export PATH="$HOME/bin:$PATH"' in profile.read_bytes()) == changed, (pending, answer, output)
            finally:
                os.close(start)
                os.close(terminal)
                try:
                    os.kill(pid, signal.SIGTERM)
                except ProcessLookupError:
                    pass
                os.waitpid(pid, 0)
    print("PASS queued commands and answers remain unread; fresh confirmation updates the profile")


def test_confirm_discovered_update():
    if platform.system() != "Linux":
        return
    update = runpy.run_path(str(SCRIPT))["cmd_update"]
    namespace = update.__globals__
    install = {"launcher": "/example/UeDtLauncher", "config": "/example/launcher.config.json"}
    events = []
    with patch.dict(namespace, {
        "load_saved_state": lambda: {"installations": [install], "active": 0},
        "check_regular_file": lambda *_args, **_kwargs: None,
        "credential_preflight": lambda *_args: events.append("credentials"),
    }), patch("os.path.lexists", return_value=True), patch("builtins.input", return_value="n"), \
            patch("sys.stdin.isatty", return_value=True), patch("sys.stdout.isatty", return_value=True), \
            patch("sys.stderr.isatty", return_value=True), patch("subprocess.run", side_effect=AssertionError):
        output = io.StringIO()
        output.isatty = lambda: True
        with contextlib.redirect_stdout(output):
            try:
                update([])
            except namespace["CliError"] as error:
                assert error.code == 130
            else:
                raise AssertionError("The discovered update ran without confirmation.")
        assert install["launcher"] in output.getvalue() and install["config"] in output.getvalue()
    assert not events
    print("PASS declining the discovered update leaves the existing registration untouched")


def test_update_selects_from_saved_registrations():
    if platform.system() != "Linux":
        return
    update = runpy.run_path(str(SCRIPT))["cmd_update"]
    namespace = update.__globals__
    saved = {"active": 0, "installations": [
        {"launcher": "/north/UeDtLauncher", "config": "/north/launcher.config.json"},
        {"launcher": "/south/UeDtLauncher", "config": "/south/launcher.config.json"},
    ]}
    events = []
    with patch.dict(namespace, {
        "load_saved_state": lambda: saved,
        "save_state": lambda *_args, **_kwargs: events.append("save"),
        "check_regular_file": lambda *_args, **_kwargs: None,
        "credential_preflight": lambda config: events.append(str(config)),
        "resolve_active_launcher": lambda launcher, *_args, **_kwargs: (launcher, False),
        "read_build_info": lambda _launcher: {"version": "1.3.0+fixture"},
        "supports_subcommand": lambda *_args: True,
        "repair_legacy_update_directories": lambda launcher, config: events.append((launcher, config)),
    }), patch("os.path.lexists", return_value=True), patch("os.umask"), \
            patch("builtins.input", return_value="2") as choose, \
            patch("sys.stdin.isatty", return_value=True), patch("sys.stderr.isatty", return_value=True), \
            patch("subprocess.run", return_value=SimpleNamespace(returncode=0, stdout=b"", stderr=b"")) as invoked:
        output = io.StringIO()
        output.isatty = lambda: True
        with contextlib.redirect_stdout(output):
            assert update([]) == 0
    for registered in saved["installations"]:
        assert registered["launcher"] in output.getvalue() and registered["config"] in output.getvalue()
    choose.assert_called_once()
    selected = saved["installations"][1]
    assert events == [selected["config"], (selected["launcher"], selected["config"])]
    assert "업데이트한 런처 · /south/UeDtLauncher" in output.getvalue()
    assert "기본 런처 · /north/UeDtLauncher" in output.getvalue()
    assert output.getvalue().splitlines()[-1] == "OK active=1.3.0 doctor=ok"
    assert [call.args[0] for call in invoked.call_args_list] == [
        [selected["launcher"], "run", "--no-launch", "--config", selected["config"]],
        [selected["launcher"], "run", "--no-launch", "--config", selected["config"]],
        [selected["launcher"], "doctor", "--online", "--config", selected["config"]],
        [selected["launcher"], "install-cli"],
    ]
    print("PASS interactive update chooses the second saved registration for this run")


def test_syntax_and_py36_compat():
    assert SCRIPT.is_file(), f"Missing {SCRIPT}"
    raw = SCRIPT.read_bytes()
    assert b"\r\n" not in raw, "scripts/uedt-linux must use LF line endings"
    text = raw.decode("utf-8")
    assert text.startswith("#!/usr/bin/env python3\n")
    assert "capture_output=" not in text, "Must stay Python 3.6 compatible (avoid capture_output=)"
    with tempfile.TemporaryDirectory() as pyc_dir:
        py_compile.compile(str(SCRIPT), cfile=os.path.join(pyc_dir, "uedt-linux.pyc"), doraise=True)
    tree = ast.parse(text, filename=str(SCRIPT))
    helper = REPO / "scripts" / "linux-short-command-path.py"
    if sys.version_info >= (3, 8):
        ast.parse(helper.read_text(encoding="utf-8"), filename=str(helper), feature_version=(3, 6))
    for node in ast.walk(tree):
        assert not isinstance(node, getattr(ast, "NamedExpr", ())), "Avoid walrus operator for Python 3.6 compatibility"
    print("PASS syntax and Python 3.6 compatibility")


def test_successful_update_postprocessing(issues=("broken", "permissions", "legacy", "first-selection",
                                                  "native-initialized", "save-refused", "refresh-refused")):
    if platform.system() != "Linux" or os.geteuid() == 0:
        return
    main = runpy.run_path(str(SCRIPT))["main"]
    namespace = main.__globals__
    success = "OK active=1.3.0 doctor=ok log=/example/verify.log"

    def run_command(args, interactive, invoke, answer="2"):
        stdout, stderr = io.StringIO(), io.StringIO()
        stdout.isatty = stderr.isatty = lambda: interactive
        with contextlib.redirect_stdout(stdout), contextlib.redirect_stderr(stderr), \
                patch("sys.stdin.isatty", return_value=interactive), patch("builtins.input", return_value=answer), \
                patch("subprocess.run", side_effect=invoke):
            rc = main(["update", *args])
        return rc, stdout.getvalue(), stderr.getvalue()

    def successful(args, **_options):
        output = (success + "\n").encode() if args[1] == "update-check" else b""
        return SimpleNamespace(returncode=0, stdout=output, stderr=b"")

    for issue in issues:
        with tempfile.TemporaryDirectory(prefix="uedt-update-cleanup-") as temporary:
            home = Path(temporary)
            candidates = []
            for name in ("north", "south"):
                folder = home / name
                folder.mkdir(mode=0o700)
                launcher, config = folder / "UeDtLauncher", folder / "launcher.config.json"
                launcher.touch(mode=0o700)
                config.touch(mode=0o600)
                candidates.append({"launcher": str(launcher), "config": str(config)})
            selected = candidates[1]
            calls = []

            def invoke(args, **options):
                calls.append(args)
                if issue == "native-initialized" and args[1] == "run" and not state_path.exists():
                    namespace["save_state"]([selected], wrapper_sha256="a" * 64)
                if issue == "refresh-refused" and args[1] == "install-cli":
                    return SimpleNamespace(returncode=4, stdout=b"", stderr=b"managed wrapper digest mismatch")
                return successful(args, **options)

            with patch.dict(namespace, {
                "account_home": lambda: home,
                "discover_candidates": lambda **_options: candidates,
                "credential_preflight": lambda _config: None,
                "repair_legacy_update_directories": lambda *_args: None,
                "resolve_active_launcher": lambda launcher, *_args, **_options: (launcher, True),
                "read_build_info": lambda _launcher: {"version": "1.3.0+fixture"},
                "supports_subcommand": lambda *_args: True,
            }):
                state_path = namespace["state_file"]()
                if issue in {"first-selection", "native-initialized"}:
                    for interactive in (True, False):
                        rc, stdout, stderr = run_command([], interactive, invoke)
                        assert rc == 0 and stdout.splitlines()[-1] == success, (rc, stdout, stderr)
                        assert all(args[0] == selected["launcher"] for args in calls)
                        assert calls[-1] == [selected["launcher"], "install-cli"]
                        state = namespace["load_saved_state"]()
                        assert state["installations"] == candidates and state["active"] == 1, state
                        if issue == "native-initialized":
                            assert state["wrapperSha256"] == "a" * 64
                        calls.clear()
                    continue
                if issue == "save-refused":
                    with patch.dict(namespace, {"write_private_json": Mock(side_effect=PermissionError("cannot save"))}):
                        rc, stdout, stderr = run_command([], True, invoke)
                    assert rc == 0 and stdout.splitlines()[-1] == success, (rc, stdout, stderr)
                    assert "cannot save" in stderr and "uedt-linux setup" in stderr
                    assert not state_path.exists()
                    continue
                args = ["--launcher", selected["launcher"], "--config", selected["config"]]
                if issue == "refresh-refused":
                    namespace["save_state"](candidates)
                    before = state_path.read_bytes()
                    rc, stdout, stderr = run_command(args, True, invoke)
                    assert rc == 0 and stdout.splitlines()[-1] == success, (rc, stdout, stderr)
                    assert "런처 업데이트는 완료됐습니다. 짧은 명령 갱신은 보류됐습니다." in stderr
                    assert "managed wrapper digest mismatch" in stderr and "uedt-linux status" in stderr
                    assert state_path.read_bytes() == before and calls[-1] == [selected["launcher"], "install-cli"]
                    continue
                path = namespace["legacy_values_file"]() if issue == "legacy" else state_path
                if issue != "legacy":
                    path.parent.mkdir(mode=0o700)
                data = b'{"schema":1,"active":0,"installations":[]}' if issue == "permissions" else b"{malformed"
                path.write_bytes(data)
                mode = 0o664 if issue == "permissions" else 0o600
                path.chmod(mode)
                for interactive in (True, False):
                    rc, stdout, stderr = run_command(args, interactive, invoke)
                    assert rc == 0 and stdout.splitlines()[-1] == success, (rc, stdout, stderr)
                    if interactive:
                        assert "기본 런처 · 확인 불가" in stdout
                    assert str(path) in stderr and "보존" in stderr
                    assert not any(args[1] == "install-cli" for args in calls)
                    assert path.read_bytes() == data and stat.S_IMODE(path.stat().st_mode) == mode
                    calls.clear()
    print("PASS update postprocessing preserves status across read, save and refresh refusals and remembers the first choice")


def test_help():
    if platform.system() != "Linux":
        print("SKIP help invocation on non-Linux")
        return
    main = runpy.run_path(str(SCRIPT))["main"]
    namespace = main.__globals__
    flags = ("help", "--help", "-help", "-h", "-?")

    def invoke(args):
        out, err = io.StringIO(), io.StringIO()
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
            code = main(args)
        return code, out.getvalue(), err.getvalue()

    def assert_fits(out, max_lines):
        lines = out.splitlines()
        assert len(lines) <= max_lines, out
        for line in lines:
            width = sum(2 if unicodedata.east_asian_width(char) in "FW" else 1 for char in line)
            assert width <= 80, (width, line)

    with tempfile.TemporaryDirectory(prefix="uedt-linux-help-") as tmp:
        home = Path(tmp)
        marker = home / ".uedt-linux" / "install.json"
        marker.parent.mkdir(mode=0o700)
        marker.write_bytes(b'{"legacy":true}\n')

        def snapshot():
            return {path.relative_to(home): (path.stat().st_mode, path.stat().st_mtime_ns,
                                            path.read_bytes() if path.is_file() else None)
                    for path in home.rglob("*")}

        before = snapshot()
        def forbid_home():
            raise AssertionError("help or input errors looked up registration files")

        with patch.dict(namespace, {"account_home": forbid_home}), patch(
                "subprocess.run", side_effect=AssertionError("help launched a process")):
            for name in ("uninstall", "update"):
                code, out, err = invoke([name, "--help"])
                assert code == 0 and not err and "정상 결과" in out, (name, code, out, err)

            commands = namespace["COMMANDS"]
            expected = ("status", "disk status", "location", "location set", "location adopt",
                        "update", "run", "setup", "enroll-finish", "enroll-retry", "adopt",
                        "uninstall", "log clean")
            assert set(expected) == {" ".join(key) for key in commands}
            assert {entry.handler for entry in commands.values()} == {
                value for key, value in namespace.items() if key.startswith("cmd_") and key != "cmd_help"
            }
            handler_codes = {entry.handler.__code__ for entry in commands.values()}

            def forbid_dispatch(frame, event, arg):
                if event == "call" and frame.f_code in handler_codes:
                    raise AssertionError("help invoked " + frame.f_code.co_name)

            count = 0
            sys.setprofile(forbid_dispatch)
            try:
                for uid in (0, 65534):
                    with patch("os.geteuid", return_value=uid):
                        code, general, err = invoke([])
                        assert code == 0 and not err
                        assert general.splitlines()[-1] == "명령별 설명: uedt-linux help <명령>"
                        assert_fits(general, 24)
                        listed = {line.lstrip().split("  ", 1)[0] for line in general.splitlines()
                                  if line.startswith("  ")}
                        assert listed == set(expected) - {"location adopt"}
                        assert general.splitlines()[1] == "자주 쓰는 명령 · update / status / run"
                        for flag in flags:
                            assert invoke([flag]) == (0, general, "")
                        for name in (*expected, "location show"):
                            args = name.split()
                            result = invoke(["help", *args])
                            assert result[0] == 0 and not result[2], (name, result)
                            title = "location" if name == "location show" else name
                            assert result[1].splitlines()[0] == "uedt-linux " + title
                            assert_fits(result[1], 24)
                            assert "\n정상 결과 · " in result[1]
                            for flag in flags:
                                for pos in range(len(args) + 1):
                                    assert invoke(args[:pos] + [flag] + args[pos:]) == result
                                    count += 1
                            if name == "run":
                                assert invoke(["run", "--help", "--", "-?"]) == result
                        assert invoke(["location", "set", "help"]) == invoke(["help", "location", "set"])
                        for args in (["enroll-retry", "--name", "help", "--rejection", "fixture"],
                                     ["location", "show", "--output", "help"]):
                            title = args[:2] if args[0] == "location" else args[:1]
                            detail = invoke(["help", *title])
                            for flag in flags:
                                assert invoke([flag, *args]) == detail
                                assert invoke([*args, flag]) == detail
                            option = "--output" if args[0] == "location" else "--name"
                            for flag in flags[1:]:
                                modified = args[:]
                                modified[modified.index(option) + 1] = flag
                                assert invoke(modified) == detail

                        for args, suggestion in ((["updat"], "update"), (["diks"], "disk status"),
                                                 (["disk"], "disk status"),
                                                 (["log"], "log clean"), (["disk", "stats"], "disk status"),
                                                 (["location", "sett"], "location set")):
                            code, out, err = invoke(args)
                            assert code == 2 and not out, (args, code, out, err)
                            assert "uedt-linux " + suggestion in err and "명령" in err, (args, err)
            finally:
                sys.setprofile(None)
        assert snapshot() == before, "help or input errors changed files"

    with patch("os.geteuid", return_value=65534), patch.dict(namespace, {
            "resolve_target": lambda launcher, config, *, auto_fix_config_mode: (launcher, config)}), patch("subprocess.run") as run:
        run.return_value.returncode = 0
        tail = ["--help", "-help", "-h", "-?", "help", "--config", "app-option"]
        assert invoke(["run", "--launcher", "/launcher", "--config", "/registration", "--", *tail])[0] == 0
        run.assert_called_once_with(["/launcher", "run", "--config", "/registration", "--", *tail])

    ascii_env = dict(os.environ, PYTHONIOENCODING="ascii")
    res = subprocess.run([sys.executable, str(SCRIPT), "help"], stdout=subprocess.PIPE,
                         stderr=subprocess.PIPE, env=ascii_env)
    assert (res.returncode, res.stdout.decode("utf-8"), res.stderr) == (0, general, b"")
    res = subprocess.run([sys.executable, str(SCRIPT), "disk"], stdout=subprocess.PIPE,
                         stderr=subprocess.PIPE, env=ascii_env)
    assert res.returncode == 2 and not res.stdout
    assert "하위 명령을 지정하세요" in res.stderr.decode("utf-8")
    print("PASS help and dispatch agree, {} placements without dispatch or file changes".format(count))


def test_routes():
    main = runpy.run_path(str(SCRIPT))["main"]
    namespace = main.__globals__
    commands = namespace["COMMANDS"]
    observed = []
    codes = {namespace[name].__code__ for name, _ in ROUTES.values()}

    class Dispatched(BaseException):
        pass

    def capture(frame, event, _arg):
        if event == "call" and frame.f_code in codes:
            observed.append((frame.f_code.co_name, tuple(frame.f_locals["argv"])))
            raise Dispatched()

    def check(args, expectation):
        sys.setprofile(capture)
        try:
            main(args)
        except Dispatched:
            assert observed.pop() == expectation, args
        else:
            raise AssertionError("command did not dispatch: " + repr(args))
        finally:
            sys.setprofile(None)

    with patch("os.geteuid", return_value=65534):
        for command, expectation in ROUTES.items():
            check(command.split(), expectation)
        for options in (["--name", "help", "--rejection", "fixture"],
                        ["--rejection", "fixture", "--name", "help"]):
            check(["enroll-retry", *options], ("cmd_enroll_retry", tuple(options)))
        for options in (["show", "--output", "help", "--error-details"],
                        ["--config", "cfg", "--launcher", "launcher", "show", "--output", "help"]):
            check(["location", *options], ("cmd_location", tuple(options)))
        status, update = commands[("status",)], commands[("update",)]
        swapped = {("status",): status._replace(handler=update.handler),
                   ("update",): update._replace(handler=status.handler)}
        with patch.dict(commands, swapped):
            try:
                check(["status"], ROUTES["status"])
            except AssertionError:
                print("PASS route test rejects swapped status/update handlers")
            else:
                raise AssertionError("route test accepted swapped handlers")


def test_documented_arguments(launcher=None):
    main = runpy.run_path(str(SCRIPT))["main"]
    namespace = main.__globals__
    values = {
        "--launcher": "/fixture/UeDtLauncher", "--config": "/fixture/app.json",
        "--output": "result.txt", "--layout": "simple", "--operation-id": "a" * 32,
        "--resume-id": "b" * 32, "--name": "help", "--rejection": "fixture",
        "--confirmation": "fixture", "--keep": "30",
    }
    forwarded = {"cmd_location", "cmd_adopt", "cmd_run", "cmd_log_clean"}

    class OperationBoundary(BaseException):
        pass

    def boundary(*_args, **_kwargs):
        raise OperationBoundary()

    real_run = subprocess.run
    with tempfile.TemporaryDirectory(prefix="uedt-linux-help-options-") as tmp:
        fixture = Path(tmp)
        config = fixture / "launcher.config.json"
        config.write_bytes(b"{")  # Stop accepted arguments at an unreadable registration.
        config.chmod(0o600)
        env = dict(os.environ, HOME=tmp, XDG_CONFIG_HOME=tmp, XDG_DATA_HOME=tmp)

        def check_forwarded(argv, args):
            if launcher is not None:
                result = real_run([str(launcher), *argv[1:]], cwd=tmp, env=env,
                                  stdout=subprocess.PIPE, stderr=subprocess.PIPE)
                expected = 0 if argv[1] == "log" else 1
                assert result.returncode == expected, (args, argv, result.stderr)
            return SimpleNamespace(returncode=0)

        for name, (handler, _) in ROUTES.items():
            if name == "location show":
                continue
            output = io.StringIO()
            with contextlib.redirect_stdout(output):
                assert main(["help", *name.split()]) == 0
            document = output.getvalue()
            options = []
            option_block = document.split("\n옵션\n", 1)[1].split("\n\n예시\n", 1)[0]
            for line in option_block.splitlines():
                syntax = line.strip().split("  ", 1)[0]
                if not syntax.startswith("--"):
                    continue
                option = syntax.split()[0]
                operands = [values[option]] if " " in syntax else []
                options.append([option, *operands])
            examples = [shlex.split(line.strip())[1:] for line in document.splitlines()
                        if line.startswith("  uedt-linux ")]
            assert examples, document
            # All sample UI-only values are validated before the stubbed operation boundary.
            example = examples[0]
            if name == "location":
                example = ["location", "show"]
            for option in options:
                examples.append(example + option)
            with patch("os.geteuid", return_value=65534), patch("sys.stdin.isatty", return_value=True), patch(
                    "builtins.input", side_effect=lambda prompt: "demo" if "이름" in prompt else "fixture"):
                for args in examples:
                    def run(argv, **_kwargs):
                        return check_forwarded(argv, args)

                    def resolve(*_args, **_kwargs):
                        if handler in forwarded:
                            return "/fixture/UeDtLauncher", str(config)
                        boundary()

                    with patch.dict(namespace, {"resolve_target": resolve, "load_saved_state": boundary,
                                               "load_enrollment_context": boundary,
                                               "resolve_active_launcher": lambda base, *_a, **_kw: (base, False),
                                               "supports_subcommand": lambda *_args: True}), patch(
                            "subprocess.run", side_effect=run) as process:
                        try:
                            code = main(args)
                        except OperationBoundary:
                            assert handler not in forwarded, args
                        else:
                            assert handler in forwarded and code == 0 and process.called, args
    print("PASS all Linux help examples and options reached their parser boundaries")


def test_linux_behavior():
    if platform.system() != "Linux" or os.geteuid() == 0:
        print("SKIP Linux behavior tests on non-Linux or root")
        return

    with tempfile.TemporaryDirectory(prefix="uedt-linux-unit-") as tmp:
        root = Path(tmp)
        os.chmod(root, 0o700)
        # Stub legacy 1.2.0 launcher that prints Unknown command for --active-launcher-path and installed-apps
        inst1 = root / "inst1"
        inst1.mkdir(mode=0o700)
        legacy_bin = inst1 / "UeDtLauncher"
        legacy_bin.write_text(
            "#!/usr/bin/env python3\n"
            "import json, sys\n"
            "args = sys.argv[1:]\n"
            "if args == ['--build-info']:\n"
            "    print(json.dumps({'version': '1.2.0+' + 'a'*40, 'edition': 'General', 'platform': 'linux-x64'}))\n"
            "    sys.exit(0)\n"
            "sys.stderr.write('Unknown command. Use --help to list supported commands.\\n')\n"
            "sys.exit(1)\n",
            encoding="utf-8",
        )
        legacy_bin.chmod(0o700)
        cfg1 = inst1 / "launcher.config.json"
        cfg1.write_text("{}\n", encoding="utf-8")
        cfg1.chmod(0o600)

        # Test disk status against legacy 1.2.0 without active slot -> must NOT show Unknown command
        res = subprocess.run(
            [sys.executable, str(SCRIPT), "disk", "status", "--launcher", str(legacy_bin), "--config", str(cfg1)],
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
        )
        err = res.stderr.decode("utf-8")
        assert res.returncode != 0
        assert "Unknown command" not in err, err
        assert "uedt-linux update" in err, err
        print("PASS legacy disk status gives update guidance without Unknown command")

        failed = inst1 / "launcher-update-state"
        failed.mkdir(mode=0o700)
        rejected = failed / "general.json"
        rejected.write_text('{"schema":1,"failures":[{"reason":"candidate-exited"}]}', encoding="utf-8")
        rejected.chmod(0o600)
        old_binary = legacy_bin.read_bytes()
        legacy_bin.write_text(
            "#!/usr/bin/env python3\n"
            "import sys\n"
            "if sys.argv[1] != '--active-launcher-path': sys.exit(99)\n"
            "sys.stderr.buffer.write('활성 슬롯의 상태 또는 승인 기록을 확인할 수 없습니다.\\n'.encode())\n"
            "sys.exit(1)\n", encoding="utf-8")
        for action in (["status"], ["disk", "status"], ["location"], ["uninstall", "--plan"]):
            result = subprocess.run(
                [sys.executable, str(SCRIPT), *action, "--launcher", str(legacy_bin), "--config", str(cfg1)],
                stdout=subprocess.PIPE, stderr=subprocess.PIPE)
            error = result.stderr.decode("utf-8")
            assert result.returncode == 1 and "활성 슬롯이 없습니다" in error and "uedt-linux update" in error, error
        legacy_bin.write_bytes(old_binary)
        print("PASS first failed update gives recovery guidance in all four legacy commands")

        # Test 0775 parent directory gives exact blocked path and chmod command
        bad_dir = root / "bad-0775"
        bad_dir.mkdir(mode=0o700)
        bad_cfg = bad_dir / "launcher.config.json"
        bad_cfg.write_text("{}\n", encoding="utf-8")
        bad_cfg.chmod(0o600)
        bad_dir.chmod(0o775)
        res = subprocess.run(
            [sys.executable, str(SCRIPT), "status", "--launcher", str(legacy_bin), "--config", str(bad_cfg)],
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
        )
        err = res.stderr.decode("utf-8")
        assert res.returncode == 4, (res.returncode, err)
        assert str(bad_dir) in err and "0775" in err and "chmod g-w --" in err, err
        bad_dir.chmod(0o700)
        print("PASS unsafe 0775 parent reports exact path, mode, and chmod command")

        data = root / "portable-data"
        credentials = data / "UE-DT Launcher/credentials"
        data.mkdir(mode=0o700)
        install = root / "safe-launcher"
        install.mkdir(mode=0o700)
        marker = root / "launcher-was-run"
        binary = install / "UeDtLauncher"
        binary.write_text("#!/bin/sh\nprintf ran > " + shlex.quote(str(marker)) + "\nexit 17\n", encoding="utf-8")
        binary.chmod(0o700)
        settings = install / "launcher.config.json"
        env = dict(os.environ, HOME=str(root), XDG_DATA_HOME=str(data))
        env.pop("UE_DT_AGENT_DATA_ROOT", None)
        data.chmod(0o775)

        def configure(deployment="portable", authentication="request-signature-v1", mode=0o600):
            settings.write_text(json.dumps({
                "schemaVersion": 3, "deploymentMode": deployment,
                "security": {"authenticationMode": authentication, "credentialName": "probe"},
            }), encoding="utf-8")
            settings.chmod(mode)

        def attempt(action, selected=binary, environment=env, stdin=subprocess.DEVNULL):
            marker.unlink(missing_ok=True)
            return subprocess.run([sys.executable, str(SCRIPT), action, "--launcher", str(selected), "--config", str(settings)],
                                  env=environment, stdin=stdin, capture_output=True, text=True, encoding="utf-8", timeout=30)

        def assert_untouched(result):
            assert result.returncode == 17 and marker.exists(), result
            assert "계속하려면" not in result.stderr and stat.S_IMODE(data.stat().st_mode) == 0o775

        configure()
        for action in ("run", "update"):
            assert_untouched(attempt(action))
        credentials.parent.mkdir(mode=0o700)
        credentials.mkdir(mode=0o700)
        for mode in (0o700, 0o755):
            credentials.chmod(mode)
            for action in ("run", "update"):
                assert_untouched(attempt(action))

        credentials.chmod(0o700)
        other = credentials / "other.keycred"
        other.touch()
        other.chmod(0o660)
        for action in ("run", "update"):
            assert_untouched(attempt(action))  # Only the unrelated key exists.
            configure(deployment="managed-agent")
            assert_untouched(attempt(action))
            configure(authentication="bearer")
            assert_untouched(attempt(action))
            configure()

        key = credentials / "probe.keycred"
        key.touch(mode=0o600)
        for action in ("run", "update"):
            assert_untouched(attempt(action, environment=dict(env, UE_DT_AGENT_DATA_ROOT=str(root / "override"))))

        import pty
        master, slave = pty.openpty()
        try:
            for action in ("run", "update"):
                configure(mode=0o664)
                data.chmod(0o775)
                declined = attempt(action)
                assert declined.returncode == 4 and "chmod go-w -- " in declined.stderr, declined
                assert not marker.exists() and stat.S_IMODE(settings.stat().st_mode) == 0o664
                assert stat.S_IMODE(data.stat().st_mode) == 0o775
                os.write(master, b"n\n")
                refused = attempt(action, stdin=slave)
                assert refused.returncode == 4 and "계속하려면 y를 입력하세요:" in refused.stderr, refused
                assert not marker.exists() and stat.S_IMODE(settings.stat().st_mode) == 0o664
                assert stat.S_IMODE(data.stat().st_mode) == 0o775
                os.write(master, b"y\n")
                allowed = attempt(action, stdin=slave)
                assert allowed.returncode == 17 and marker.exists(), allowed
                assert allowed.stderr.count("계속하려면 y를 입력하세요:") == 1
                assert stat.S_IMODE(data.stat().st_mode) == 0o755 and stat.S_IMODE(settings.stat().st_mode) == 0o644
                assert stat.S_IMODE(other.stat().st_mode) == 0o660
        finally:
            os.close(master)
            os.close(slave)

        nested = data / "ue-dt-launcher"
        nested.mkdir(mode=0o700)
        nested_binary = nested / binary.name
        nested_binary.write_bytes(binary.read_bytes())
        nested_binary.chmod(0o700)
        for action in ("run", "update"):
            data.chmod(0o775)
            configure(mode=0o664)
            blocked = attempt(action, selected=nested_binary)
            assert blocked.returncode == 4 and not marker.exists(), blocked
            advice = "chmod go-w -- " + shlex.quote(str(data))
            assert advice in blocked.stderr and "계속하려면" not in blocked.stderr, blocked
            assert stat.S_IMODE(settings.stat().st_mode) == 0o664 and stat.S_IMODE(data.stat().st_mode) == 0o775
            subprocess.run(shlex.split(advice), check=True)
            assert attempt(action, selected=nested_binary).returncode == 17 and marker.exists()
        print("PASS credential preflight is bound to the validated target and selected key")

        # Blocker #2: Real 1.2.0~1.2.2 ~/uedt-linux-values.json schema + no /dt/uedt in standard_candidate_dirs
        import importlib.machinery, importlib.util, pwd
        loader = importlib.machinery.SourceFileLoader("uedt_linux_mod", str(SCRIPT))
        spec = importlib.util.spec_from_loader(loader.name, loader)
        mod = importlib.util.module_from_spec(spec)
        loader.exec_module(mod)
        std_dirs = [str(p) for p in mod.standard_candidate_dirs()]
        assert "/dt/uedt" not in std_dirs and "/dt/uedt-launcher" not in std_dirs, std_dirs

        fake_home = root / "home-test"
        fake_home.mkdir(mode=0o700)
        mod.account_home = lambda: fake_home
        nonstd = root / "비표준 폴더 with space"
        nonstd.mkdir(mode=0o700)
        ln_a = nonstd / "UeDtLauncher"
        ln_a.write_text("#!/bin/sh\nexit 0\n", encoding="utf-8")
        ln_a.chmod(0o700)
        cfg_a = nonstd / "launcher.config.json"
        cfg_a.write_text("{}\n", encoding="utf-8")
        cfg_a.chmod(0o600)
        me = pwd.getpwuid(os.geteuid()).pw_name
        val_file = fake_home / "uedt-linux-values.json"
        val_file.write_text(json.dumps({
            "schemaVersion": 1,
            "linux": {"account": me, "launcher": str(ln_a), "config": str(cfg_a)}
        }, ensure_ascii=False) + "\n", encoding="utf-8")
        val_file.chmod(0o600)
        assert mod.read_legacy_values() == (str(ln_a), str(cfg_a))
        cands = mod.discover_candidates()
        assert any(c["launcher"] == str(ln_a) and c["config"] == str(cfg_a) for c in cands), cands

        # Blocker #3: save_state([A, B, B], active_index=2) must set active=1 (B), not 0 (A)
        inst_b = root / "inst-b"
        inst_b.mkdir(mode=0o700)
        ln_b = inst_b / "UeDtLauncher"
        ln_b.write_text("#!/bin/sh\nexit 0\n", encoding="utf-8")
        ln_b.chmod(0o700)
        cfg_b = inst_b / "launcher.config.json"
        cfg_b.write_text("{}\n", encoding="utf-8")
        cfg_b.chmod(0o600)
        items, active = mod.save_state([
            {"launcher": str(ln_a), "config": str(cfg_a)},
            {"launcher": str(ln_b), "config": str(cfg_b)},
            {"launcher": str(ln_b), "config": str(cfg_b)},
        ], 2, wrapper_sha256="a" * 64)
        assert len(items) == 2 and active == 1, (items, active)
        # Blocker #2: count_other_registrations sees A from uedt-linux-values.json even if only B is in install.json
        mod.save_state([{"launcher": str(ln_b), "config": str(cfg_b)}], 0, wrapper_sha256="a" * 64)
        others = mod.count_other_registrations(str(ln_b), str(cfg_b))
        assert any(o["launcher"] == str(ln_a) for o in others), others

        # Blocker #1: user-modified ~/bin/uedt-linux is NOT marked removable
        bin_dir = fake_home / "bin"
        bin_dir.mkdir(mode=0o700)
        wp = bin_dir / "uedt-linux"
        wp.write_text("#!/usr/bin/env python3\n# UE-DT-LAUNCHER-CLI-MANAGED\n# user edit\n", encoding="utf-8")
        wp.chmod(0o700)
        can_rm, _ = mod.inspect_wrapper_for_removal({"wrapperSha256": "b" * 64})
        assert not can_rm, "Modified wrapper must not be removable"
        mod.__file__ = str(wp)
        can_rm, _ = mod.inspect_wrapper_for_removal(None)
        assert not can_rm, "Executing a wrapper is not proof that its contents were published"
        # Composite confirmation changes if is_last flips
        t_keep = mod.composite_confirmation("tok123", False, False, "kept")
        t_del = mod.composite_confirmation("tok123", True, True, "b" * 64)
        assert t_keep != t_del
        state_path = fake_home / ".uedt-linux" / "install.json"
        state_before = mod.removable_state_identity()
        assert state_before is not None
        state_data = json.loads(state_path.read_text(encoding="utf-8"))
        mod.write_private_json(state_path, state_data)
        state_after = mod.removable_state_identity()
        assert state_after is not None and state_before != state_after
        assert mod.composite_confirmation("tok123", True, True, "b" * 64, state_identity=state_before) != (
            mod.composite_confirmation("tok123", True, True, "b" * 64, state_identity=state_after))
        state_data["custom"] = "preserve"
        mod.write_private_json(state_path, state_data)
        assert mod.removable_state_identity() is None
        print("PASS blockers #1, #2, #3 unit regressions")


def test_enroll_retry_confirms_reset_without_reading_terminal():
    main = runpy.run_path(str(SCRIPT))["main"]
    namespace = main.__globals__
    retry = namespace["cmd_enroll_retry"]
    with tempfile.TemporaryDirectory(prefix="uedt-enroll-retry-") as temporary:
        root = Path(temporary)
        session = root / namespace["ENROLLMENT_SESSION"]
        session.touch()
        state = {"pcName": "old-pc"}
        config = root / "config.json"
        profile = root / "profile.json"
        context = ("/fixture/launcher", root, root / "state.json", state, root, config, profile)
        rejection = "fixture signed rejection"
        with patch.dict(namespace, {"load_enrollment_context": lambda *_: context,
                                    "write_private_json": lambda *_: None}), \
            patch("builtins.input", side_effect=AssertionError("unexpected terminal input")), \
            patch("subprocess.run", return_value=SimpleNamespace(returncode=0)) as launch, \
            contextlib.redirect_stdout(io.StringIO()):
            assert retry(["--name", "new-pc", "--rejection", rejection]) == 0
        reset, prepare = launch.call_args_list
        assert reset.args[0][1:3] == ["enroll", "reset"] and reset.kwargs == {"input": b"y\n"}
        assert reset.args[0][-2:] == ["--rejection", rejection]
        assert prepare.args[0][1:3] == ["enroll", "prepare"] and not prepare.kwargs
        assert prepare.args[0][-4:-2] == ["--name", "new-pc"]
    print("PASS enroll-retry sends y to reset without operator input")


def test_uninstall_help_matches_last_line():
    if platform.system() != "Linux" or os.geteuid() == 0:
        print("SKIP uninstall output fixture on non-Linux or root")
        return
    main = runpy.run_path(str(SCRIPT))["main"]
    namespace = main.__globals__
    help_output = io.StringIO()
    with contextlib.redirect_stdout(help_output):
        assert main(["help", "uninstall"]) == 0
    help_lines = help_output.getvalue().splitlines()
    receipt = "완료 · 제거 기록 /fixture/receipt.json"

    def invoke_launcher(args, **_kwargs):
        assert args[1] == "uninstall", args
        if "--plan" in args:
            return SimpleNamespace(returncode=0, stdout="확인 값 · fixture-token\n".encode("utf-8"), stderr=b"")
        assert args[-2:] == ["--confirmation", "fixture-token"], args
        print(receipt, file=sys.stderr)
        return SimpleNamespace(returncode=0)

    for remaining in (0, 1):
        with tempfile.TemporaryDirectory(prefix="uedt-linux-uninstall-output-") as tmp:
            home = Path(tmp)
            wrapper = home / "bin" / "uedt-linux"
            wrapper.parent.mkdir(mode=0o700)
            original = SCRIPT.read_bytes()
            wrapper.write_bytes(original)
            wrapper.chmod(0o700)
            installations = []
            for index in range(remaining + 1):
                registration = home / str(index)
                registration.mkdir(mode=0o700)
                launcher = registration / "UeDtLauncher"
                config = registration / "launcher.config.json"
                launcher.touch(mode=0o700)
                config.write_bytes(b"{}\n")
                config.chmod(0o600)
                installations.append({"launcher": str(launcher), "config": str(config)})

            with patch.dict(namespace, {"account_home": lambda: home,
                                       "discover_candidates": lambda **_kwargs: [],
                                       "resolve_active_launcher": lambda launcher, *_args, **_kwargs: (launcher, False),
                                       "supports_subcommand": lambda *_args: True}), patch(
                    "subprocess.run", side_effect=invoke_launcher), patch("sys.stdin.isatty", return_value=True), patch(
                    "builtins.input", return_value="제거"):
                namespace["save_state"](installations, 0, wrapper_sha256=hashlib.sha256(original).hexdigest())
                output = io.StringIO()
                with contextlib.redirect_stdout(output), contextlib.redirect_stderr(output):
                    assert main(["uninstall"]) == 0
                lines = output.getvalue().splitlines()
                assert lines[-2] == receipt, lines
                if remaining:
                    assert wrapper.read_bytes() == original
                    assert namespace["load_saved_state"]()["installations"] == installations[1:]
                    expected = "남김 · {} (다른 등록 1개 남음)".format(wrapper)
                else:
                    assert not wrapper.exists() and not namespace["state_file"]().exists()
                    expected = "지움 · {} · 마지막 등록 제거 후 짧은 명령 삭제".format(wrapper)
                assert lines[-1] == expected, lines
                template = expected.replace(str(wrapper), "<경로>").replace("등록 1개", "등록 <개수>개")
                assert any(line.endswith(template) for line in help_lines), (template, help_lines)
                print("PASS uninstall final line: " + lines[-1])


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--launcher", type=Path, help="Published Linux launcher for forwarded options")
    options = parser.parse_args()
    test_device_banner()
    test_login_path_offer()
    test_login_path_only_accepts_input_after_prompt()
    test_confirm_discovered_update()
    test_update_selects_from_saved_registrations()
    test_successful_update_postprocessing()
    test_syntax_and_py36_compat()
    test_help()
    if platform.system() == "Linux":
        test_routes()
        test_documented_arguments(options.launcher.resolve() if options.launcher else None)
    test_linux_behavior()
    test_enroll_retry_confirms_reset_without_reading_terminal()
    test_uninstall_help_matches_last_line()
