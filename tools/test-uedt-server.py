#!/usr/bin/env python3
"""Unit and contract tests for R13-1 (uedt-server, launcher-checksums, log clean, folder cleanup, site_values)."""

from ci_text import configure_console
configure_console()

from contextlib import redirect_stderr, redirect_stdout
import hashlib
from importlib import import_module
from io import StringIO
import json
import os
from os import open as open_directory_fd
from pathlib import Path
import runpy
import shlex
import stat
import subprocess
import sys
import tarfile
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch
import unicodedata

REPO = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(REPO / "tools"))
sys.path.insert(0, str(REPO / "scripts"))


def sha256_bytes(data):
    return hashlib.sha256(data).hexdigest()


def write_file(path, data):
    path.parent.mkdir(parents=True, exist_ok=True)
    if isinstance(data, str):
        path.write_text(data, encoding="utf-8", newline="\n")
    else:
        path.write_bytes(data)


class TestR13ServerContracts(unittest.TestCase):
    @unittest.skipUnless(os.name == "posix", "uedt-server CLI targets Linux")
    def test_legacy_session_choice_only_for_an_active_intake_or_publication_job(self):
        namespace = runpy.run_path(str(REPO / "packaging/linux/dt-setup/tools/uedt-server"))["main"].__globals__
        pending = namespace["pending_legacy_app"]
        with tempfile.TemporaryDirectory() as temp:
            home = Path(temp)
            current = home / ".uedt-package/current.json"
            work = home / ".uedt-package.fixture"
            state_file = work / "state.json"
            session = {"run": str(work), "folder": "demo-folder"}
            write_file(current, json.dumps(session))
            log = home / "result.log"
            upload = sha256_bytes(b"ftp-accept:demo-folder")[:32]
            source = str(namespace["BASE"] / "store/incoming" / ("ftp-" + upload))
            job = {"id": "a" * 24, "source": source, "state": "pending"}
            receipt = {"jobId": job["id"]}
            for state, jobs, expected in (
                ({"intakeStarted": False}, [job], None),
                ({"intakeStarted": True, "receipt": receipt, "promotion": ["release", 1]}, [job], None),
                ({"intakeStarted": True, "receipt": receipt}, [], None),
                ({"intakeStarted": True, "receipt": receipt}, [job], (session, "approve")),
                ({"intakeStarted": True}, [dict(job, state="validating")], (session, "status")),
                ({"intakeStarted": True, "receipt": {"jobId": "b" * 24}}, [job], None),
            ):
                with self.subTest(state=state, jobs=jobs):
                    write_file(state_file, json.dumps(state))
                    result = SimpleNamespace(returncode=0, stdout=json.dumps({"jobs": jobs}).encode())
                    with patch("subprocess.run", return_value=result):
                        self.assertEqual(pending(home, current, log), expected)

    @unittest.skipUnless(os.name == "posix", "uedt-server CLI targets Linux")
    def test_r14_delivery_commands_and_short_approval_help(self):
        main = runpy.run_path(str(REPO / "packaging/linux/dt-setup/tools/uedt-server"))["main"]
        for action, expected in (("add", ("FTP", "0755", "y")),
                                 ("promote", ("l/w", "y")), ("rollback", ("l/w", "y"))):
            with self.subTest(action=action), redirect_stdout(StringIO()) as output:
                self.assertEqual(main(["app", action, "--help"]), 0)
                for word in expected:
                    self.assertIn(word, output.getvalue())

    @unittest.skipUnless(os.name == "posix", "uedt-server CLI targets Linux")
    def test_help_routes_without_dispatch_or_io(self):
        script = REPO / "packaging/linux/dt-setup/tools/uedt-server"
        main = runpy.run_path(str(script))["main"]
        namespace = main.__globals__

        def invoke(*args):
            out, err = StringIO(), StringIO()
            with redirect_stdout(out), redirect_stderr(err):
                # Keep this entry point check callable against the original CLI.
                with patch.object(sys, "argv", [str(script), *args]):
                    rc = main()
            return rc, out.getvalue(), err.getvalue()

        def assert_fits(out):
            for line in out.splitlines():
                width = sum(2 if unicodedata.east_asian_width(char) in "FW" else 1 for char in line)
                self.assertLessEqual(width, 80, (width, line))

        def forbidden(*args, **kwargs):
            raise AssertionError("help or input error entered an operation")

        expected = (
            "status", "check", "verify", "init verify", "app status", "app verify", "update",
            "enroll", "init extract", "init apply", "rollback", "app start", "app intake",
            "app approve", "app promote", "app rollback", "app add", "app grants", "log clean",
        )
        flags = ("help", "--help", "-help", "-h", "-?")
        with tempfile.TemporaryDirectory(prefix="uedt-server-help-") as tmp:
            root = Path(tmp)
            marker = root / "uedt-update-logs" / "release-1.2.2" / "state.json"
            write_file(marker, b'{"legacy":true}\n')

            def snapshot():
                return {path.relative_to(root): (path.stat().st_mode, path.stat().st_mtime_ns,
                                                path.read_bytes() if path.is_file() else None)
                        for path in root.rglob("*")}

            before = snapshot()
            with patch("os.umask"):
                rc, out, err = invoke("update", "--help")
                self.assertEqual((rc, err), (0, ""))
                self.assertEqual(out.splitlines()[0], "uedt-server update")

            with patch.dict(namespace, {"operator_home": forbidden, "finish_fail": forbidden}), patch(
                    "subprocess.run", side_effect=forbidden), patch("subprocess.call", side_effect=forbidden), patch(
                    "tempfile.mkstemp", side_effect=forbidden), patch("os.umask", side_effect=forbidden):
                commands = namespace["COMMANDS"]
                self.assertEqual(set(expected), {" ".join(key) for key in commands})
                handlers = {getattr(item.handler, "func", item.handler) for item in commands.values()}
                self.assertEqual(handlers, {value for key, value in namespace.items() if key.startswith("cmd_")})
                handler_codes = {handler.__code__ for handler in handlers}

                def forbid_dispatch(frame, event, arg):
                    if event == "call" and frame.f_code in handler_codes:
                        raise AssertionError("help invoked " + frame.f_code.co_name)

                count = 0
                sys.setprofile(forbid_dispatch)
                try:
                    for uid in (0, 65534):
                        with patch("os.getuid", return_value=uid), patch("os.geteuid", return_value=uid):
                            rc, general, err = invoke()
                            self.assertEqual((rc, err), (0, ""))
                            self.assertEqual(general.splitlines()[-1], "명령별 설명: uedt-server help <명령>")
                            assert_fits(general)
                            listed = {line.lstrip().split("  ", 1)[0].split(" (", 1)[0]
                                      for line in general.splitlines() if line.startswith("  ")}
                            self.assertEqual(listed, set(expected))
                            self.assertEqual(general.splitlines()[1],
                                             "자주 쓰는 명령 · status / update / app / rollback")
                            for flag in flags:
                                self.assertEqual(invoke(flag), (0, general, ""))
                            for name in (*expected, "init", "app"):
                                args = name.split()
                                title = {"init": "init extract", "app": "app status"}.get(name, name)
                                detail = invoke("help", *args)
                                self.assertEqual((detail[0], detail[2]), (0, ""))
                                lines = detail[1].splitlines()
                                self.assertEqual(lines[0], "uedt-server " + title)
                                self.assertIn("\n정상 결과 · ", detail[1])
                                self.assertLessEqual(len(lines), 24)
                                assert_fits(detail[1])
                                for flag in flags:
                                    for pos in range(len(args) + 1):
                                        self.assertEqual(invoke(*args[:pos], flag, *args[pos:]), detail)
                                        count += 1
                            self.assertEqual(invoke("init", "--version", "1.2.3", "-?", "verify"),
                                             invoke("help", "init", "verify"))
                            for flag in flags:
                                detail = invoke("help", "app", "start")
                                self.assertEqual(invoke("app", "--folder", "help", flag, "start"), detail)
                                self.assertEqual(invoke("app", "start", "--folder", "help", flag), detail)
                            for flag in flags[1:]:
                                self.assertEqual(invoke("app", "start", "--folder", flag), detail)
                            for args, suggestion in ((("updat",), "update"), (("lg",), "log clean"),
                                                     (("log",), "log clean"),
                                                     (("log", "cleen"), "log clean"),
                                                     (("app", "statuz"), "app status"),
                                                     (("init", "aply"), "init apply")):
                                code, out, err = invoke(*args)
                                self.assertEqual((code, out), (2, ""))
                                self.assertIn("uedt-server " + suggestion, err)
                                self.assertIn("명령", err)
                                self.assertNotIn("usage:", err)
                            for args in (("log", "clean", "--yes"), ("log", "clean", "--keep", "x"),
                                         ("update", "--previous-config")):
                                code, out, err = invoke(*args)
                                self.assertEqual((code, out), (2, ""))
                                self.assertIn("옵션 이름과 값을 확인하세요", err)
                                self.assertNotIn("error:", err)
                finally:
                    sys.setprofile(None)
            self.assertEqual(snapshot(), before)
            print("PASS server help and dispatch agree, {} placements without dispatch or file changes".format(count))

    @unittest.skipUnless(os.name == "posix", "uedt-server CLI targets Linux")
    def test_routes_normal_commands_and_keeps_option_order(self):
        script = REPO / "packaging/linux/dt-setup/tools/uedt-server"
        main = runpy.run_path(str(script))["main"]
        namespace = main.__globals__
        commands = namespace["COMMANDS"]
        routes = {
            "update": ("cmd_update_or_check", {"is_update": True}),
            "check": ("cmd_update_or_check", {"is_update": False}),
            "status": ("cmd_status", {}),
            "verify": ("cmd_verify", {}),
            "rollback": ("cmd_rollback", {}),
            "enroll": ("cmd_enroll", {}),
            "init": ("cmd_init", {"phase": "extract"}),
            "init extract": ("cmd_init", {"phase": "extract"}),
            "init apply": ("cmd_init", {"phase": "apply"}),
            "init verify": ("cmd_init", {"phase": "verify"}),
            "app": ("cmd_app", {"app_action": "status"}),
            "app status": ("cmd_app", {"app_action": "status"}),
            "app start": ("cmd_app", {"app_action": "start"}),
            "app intake": ("cmd_app", {"app_action": "intake"}),
            "app approve": ("cmd_app", {"app_action": "approve"}),
            "app add": ("cmd_app", {"app_action": "add"}),
            "app grants": ("cmd_app", {"app_action": "grants"}),
            "app promote": ("cmd_app", {"app_action": "promote"}),
            "app verify": ("cmd_app", {"app_action": "verify"}),
            "app rollback": ("cmd_app", {"app_action": "rollback"}),
            "log clean": ("cmd_log_clean", {"log_action": "clean"}),
        }
        observed = []
        codes = {namespace[name].__code__ for name, _ in routes.values()}

        class Dispatched(BaseException):
            pass

        def capture(frame, event, _arg):
            if event == "call" and frame.f_code in codes:
                fields = dict(frame.f_locals)
                options = fields.pop("args", fields.pop("_args", None))
                observed.append((frame.f_code.co_name, dict(vars(options), **fields)))
                raise Dispatched()

        def check(args, route, **options):
            sys.setprofile(capture)
            try:
                with self.assertRaises(Dispatched):
                    main(args)
            finally:
                sys.setprofile(None)
            handler, fields = observed.pop()
            expected, fixed = routes[route]
            self.assertEqual(handler, expected, args)
            self.assertEqual({key: fields.get(key) for key in (*fixed, *options)},
                             dict(fixed, **options), args)

        with patch("os.umask"):
            for route in routes:
                check(route.split(), route)
            check(["init", "--version", "1.2.3", "verify"], "init verify", version="1.2.3")
            for args in (["app", "--folder", "help", "start", "--project", "demo"],
                         ["app", "start", "--project", "demo", "--folder", "help"],
                         ["app", "start", "--fold", "help", "--project", "demo"]):
                check(args, "app start", folder="help", project="demo")
            key = ("check",)
            with patch.dict(commands, {key: commands[key]._replace(handler=commands[("update",)].handler)}):
                with self.assertRaises(AssertionError):
                    check(["check"], "check")
            print("PASS route test rejects check running with is_update=True")

            values = {"code": "0" * 16, "sha256": "0" * 64, "previous_config": "/fixture/last.json",
                      "version": "1.2.3", "project": "demo", "platform": "linux-x64",
                      "folder": "help", "env": "prod", "channel": "stable", "keep": 30,
                      "track": "demo-city:prod:stable"}
            for route in routes:
                out = StringIO()
                with redirect_stdout(out):
                    self.assertEqual(main(["help", *route.split()]), 0)
                lines = out.getvalue().splitlines()[1:]
                sample_count = 0
                for line in lines:
                    line = line.strip()
                    if line.startswith("uedt-server "):
                        check(shlex.split(line)[1:], route)
                        sample_count += 1
                    elif line.startswith("--"):
                        option = line.split()[0]
                        key = option[2:].replace("-", "_")
                        if key in ("session", "select"):
                            check([*route.split(), option], route, **{key: True})
                        else:
                            check([*route.split(), option, str(values[key])], route, **{key: values[key]})
                self.assertGreater(sample_count, 0)

    @unittest.skipUnless(os.name == "posix", "uedt-server CLI targets Linux")
    def test_check_runs_preflight_and_update_runs_apply(self):
        script = REPO / "packaging/linux/dt-setup/tools/uedt-server"
        main = runpy.run_path(str(script))["main"]
        with tempfile.TemporaryDirectory(prefix="uedt-server-help-route-") as tmp:
            root = Path(tmp)
            bundle = root / "bundle"
            work = root / "work"
            log = root / "step.log"
            archive = work / "archive"
            digest = "a" * 64
            stubs = {
                "operator_home": lambda: (None, root),
                "require_tty": lambda: None,
                "safe_copy_upload_archive": lambda *_args, **_kwargs: (work, archive, digest),
                "extract_and_verify_bundle": lambda *_args: bundle,
                "read_bundle_version": lambda *_args: "1.2.3",
                "make_tmp_log_file": lambda *_args: log,
            }
            with patch.dict(main.__globals__, stubs), patch("os.umask"), patch("subprocess.run") as run, patch(
                    "subprocess.call", return_value=0) as call, patch.object(sys, "stdout"):
                run.return_value = SimpleNamespace(returncode=0, stdout=b"preflight output\n")
                self.assertEqual(main(["check", "--code", digest]), 0)
                args = run.call_args[0][0]
                self.assertEqual(args[4], "preflight")
                self.assertNotIn("--cleanup-old-folders", args)
                call.assert_not_called()
                self.assertEqual(main(["update", "--code", digest]), 0)
                args = call.call_args[0][0]
                self.assertEqual(args[4], "apply")
                self.assertIn("--cleanup-old-folders", args)
                self.assertEqual(run.call_count, 1)

    @unittest.skipUnless(os.name == "posix", "uedt-server CLI targets Linux")
    def test_bundled_help_stands_alone_with_ascii_locale(self):
        builder = import_module("build-dt-setup-bundle")
        with tempfile.TemporaryDirectory(prefix="uedt-server-bundled-help-") as tmp:
            root = Path(tmp)
            stage = root / "stage"
            builder.normalized_scripts(stage)
            installed = root / "bin" / "uedt-server"
            write_file(installed, (stage / "tools" / "uedt-server").read_bytes())
            installed.chmod(0o700)
            env = dict(os.environ, HOME=str(root), LC_ALL="C", PYTHONIOENCODING="ascii")
            before = set(Path("/tmp").glob("uedt-server-error-*.log"))
            result = subprocess.run([sys.executable, str(installed), "update", "-help"], env=env,
                                    stdout=subprocess.PIPE, stderr=subprocess.PIPE)
            self.assertEqual((result.returncode, result.stderr), (0, b""))
            self.assertEqual(result.stdout.decode("utf-8").splitlines()[0], "uedt-server update")
            result = subprocess.run([sys.executable, str(installed), "log"], env=env,
                                    stdout=subprocess.PIPE, stderr=subprocess.PIPE)
            self.assertEqual((result.returncode, result.stdout), (2, b""))
            self.assertIn("하위 명령을 지정하세요", result.stderr.decode("utf-8"))
            self.assertEqual(set(Path("/tmp").glob("uedt-server-error-*.log")), before)

    def test_site_values_allows_omitting_or_keeping_previous_version(self):
        sv = import_module("site_values")
        base = {
            "schemaVersion": 1,
            "server": {
                "account": "uedt-operator",
                "version": "1.2.3",
                "sha256": "a" * 64,
                "archive": "/home/uedt-operator/uedt-upload/ue-dt-server-rhel84.tar.gz",
            },
        }
        with tempfile.TemporaryDirectory() as tmp:
            p1 = Path(tmp) / "no-prev.json"
            write_file(p1, json.dumps(base))
            loaded = sv.load_site_values(p1, ("server",))
            self.assertNotIn("previousVersion", loaded["server"])

            with_prev = json.loads(json.dumps(base))
            with_prev["server"]["previousVersion"] = "1.2.0"
            p2 = Path(tmp) / "with-prev.json"
            write_file(p2, json.dumps(with_prev))
            loaded2 = sv.load_site_values(p2, ("server",))
            self.assertEqual(loaded2["server"]["previousVersion"], "1.2.0")

    def test_build_bundle_stages_launcher_checksums(self):
        builder = import_module("build-dt-setup-bundle")
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            stage = root / "stage"
            launchers = root / "launchers"
            stage.mkdir()
            launchers.mkdir()
            expected = {}
            for platform in ("linux-x64", "windows-x64"):
                for ext in (".zip", ".release.json"):
                    name = "ue-dt-launcher-1.2.3-{}{}".format(platform, ext)
                    payload = ("fixture-" + name).encode("utf-8")
                    write_file(launchers / name, payload)
                    expected[name] = {"size": len(payload), "sha256": sha256_bytes(payload)}

            builder.stage_launcher_checksums(stage, launchers, "1.2.3")
            out = stage / "launcher-checksums.json"
            self.assertTrue(out.is_file())
            doc = json.loads(out.read_text(encoding="utf-8"))
            self.assertEqual(doc["schemaVersion"], 1)
            self.assertEqual(doc["version"], "1.2.3")
            self.assertEqual(doc["files"], expected)

            (launchers / "ue-dt-launcher-1.2.3-linux-x64.zip").unlink()
            with self.assertRaises(ValueError):
                builder.stage_launcher_checksums(stage, launchers, "1.2.3")

    @unittest.skipUnless(os.name == "posix", "uedt-server CLI targets Linux")
    def test_uedt_server_help_code_sort_and_no_yes_flag(self):
        script = REPO / "packaging/linux/dt-setup/tools/uedt-server"
        result = subprocess.run([sys.executable, str(script), "help"],
                                stdout=subprocess.PIPE, stderr=subprocess.PIPE)
        self.assertEqual(result.returncode, 0, result.stderr.decode("utf-8", errors="replace"))
        out = result.stdout.decode("utf-8", errors="replace")
        for subcmd in ("update", "check", "verify", "status", "rollback", "init", "enroll", "app", "log clean", "help"):
            self.assertIn(subcmd, out)
        self.assertNotIn("--yes", out)

        mod = runpy.run_path(str(script))
        self.assertEqual(mod["normalize_code"]("A1B2C3D4E5F60708"), "a1b2c3d4e5f60708")
        self.assertEqual(mod["normalize_code"]("f" * 64), "f" * 64)
        self.assertIsNone(mod["normalize_code"](None))
        for bad in ("1234", "g" * 16, "a" * 32, "a" * 63):
            with self.assertRaises(mod["CliError"]):
                mod["normalize_code"](bad)

        # Numeric version sorting: 1.2.10 must sort AFTER 1.2.9
        paths = [Path("release-1.2.10"), Path("release-1.2.9"), Path("release-1.2.2"), Path("release-1.10.0")]
        ordered = [p.name for p in sorted(paths, key=mod["release_dir_sort_key"])]
        self.assertEqual(ordered, ["release-1.2.2", "release-1.2.9", "release-1.2.10", "release-1.10.0"])

        # Blocker 5: --yes flag must be rejected by parser
        parser = mod["build_parser"]()
        with self.assertRaises(SystemExit):
            parser.parse_args(["log", "clean", "--yes"])

    @unittest.skipUnless(os.name == "posix", "POSIX checks run on Linux")
    def test_blocker1_no_code_never_executes_bundle_before_verification(self):
        script = REPO / "packaging/linux/dt-setup/tools/uedt-server"
        mod = runpy.run_path(str(script))
        with tempfile.TemporaryDirectory() as tmp:
            home = Path(tmp)
            upload = home / "uedt-upload"
            upload.mkdir(mode=0o755)
            arc = upload / "ue-dt-server-rhel84.tar.gz"
            with tarfile.TarFile.gzopen(str(arc), "w"):
                pass
            actual_sha = sha256_bytes(arc.read_bytes())
            user = SimpleNamespace(pw_name="tester")

            exec_calls = []
            buf = StringIO()
            # Wrong entered code: must NOT print actual_sha before prompt and must NOT execute anything
            with patch.dict(mod["safe_copy_upload_archive"].__globals__, {
                "require_tty": lambda: None,
                "prompt_tty": lambda msg: "0000000000000000",
                "extract_and_verify_bundle": lambda *a, **kw: exec_calls.append("extract"),
            }):
                with redirect_stdout(buf):
                    with self.assertRaises(mod["CliError"]) as ctx:
                        mod["safe_copy_upload_archive"](user, home, None, work_parent=home)
            self.assertIn("확인 코드가 다릅니다", str(ctx.exception))
            self.assertNotIn(actual_sha[:16], buf.getvalue())
            self.assertEqual(exec_calls, [])

            # No TTY without --code: must stop and instruct --code
            with patch.dict(mod["safe_copy_upload_archive"].__globals__, {
                "require_tty": lambda: (_ for _ in ()).throw(mod["CliError"]("no tty")),
            }):
                with self.assertRaises(mod["CliError"]) as ctx2:
                    mod["safe_copy_upload_archive"](user, home, None, work_parent=home)
            self.assertIn("--code", str(ctx2.exception))

    @unittest.skipUnless(os.name == "posix", "POSIX ownership/symlink checks run on Linux")
    def test_blocker5_log_clean_protects_unknown_files_locks_and_includes_prepare_logs(self):
        import fcntl
        script = REPO / "packaging/linux/dt-setup/tools/uedt-server"
        mod = runpy.run_path(str(script))
        with tempfile.TemporaryDirectory() as tmp:
            home = Path(tmp)
            # 3 home logs + 2 .uedt-tool-prepare logs (keep=2 -> 3 deleted)
            for idx in range(3):
                p = home / "uedt-server-values-value0{:02d}.log".format(idx)
                write_file(p, "log {}\n".format(idx))
                os.utime(str(p), (1000 + idx, 1000 + idx))
            for idx in range(2):
                p = home / ".uedt-tool-prepare.abcd123{}.log".format(idx)
                write_file(p, "prep {}\n".format(idx))
                os.utime(str(p), (2000 + idx, 2000 + idx))

            # User folder with unknown file MUST NOT be selected
            personal = home / "uedt-update-logs/verify-personal/notes.txt"
            write_file(personal, "my personal notes\n")
            dirty_preflight = home / "uedt-update-logs/preflight-abcd1234/notes.txt"
            write_file(dirty_preflight, "unknown file\n")
            # Valid preflight log dir (8-char suffix + only step-*.log)
            clean_preflight = home / "uedt-update-logs/preflight-12345678/step-00000001.log"
            write_file(clean_preflight, "preflight\n")

            # Protected items
            release_log = home / "uedt-update-logs/release-1.2.3/state.json"
            write_file(release_log, "{}\n")
            rollback_log = home / "uedt-update-logs/release-1.2.3.rolled-back-20261214T000000Z-abcd12/step-00000003.log"
            write_file(rollback_log, "restore\n")
            key_backup = home / "uedt-key-backup/release-1.2.3.abcd1234/signing-1.pem"
            write_file(key_backup, "encrypted\n")
            target_file = home / "real-precious.txt"
            write_file(target_file, "keep me\n")
            sym = home / "uedt-server-values-symlink0.log"
            sym.symlink_to(target_file)
            hard = home / "uedt-server-values-hardlink.log"
            os.link(str(target_file), str(hard))

            tmp_dir = home / "fake-tmp"
            tmp_dir.mkdir()
            for idx in range(3):
                tp = tmp_dir / "uedt-server-check-20261214T000000Z-check0{:02d}.log".format(idx)
                write_file(tp, "chk {}\n".format(idx))
                os.utime(str(tp), (3000 + idx, 3000 + idx))

            to_delete, kept = mod["collect_cleanable_logs"](home, keep=0, tmp_dir=tmp_dir)
            del_paths = {item[1] for item in to_delete}
            self.assertIn(home / ".uedt-tool-prepare.abcd1230.log", del_paths)
            self.assertIn(clean_preflight.parent, del_paths)
            self.assertIn(tmp_dir / "uedt-server-check-20261214T000000Z-check000.log", del_paths)
            self.assertNotIn(personal.parent, del_paths)
            self.assertNotIn(dirty_preflight.parent, del_paths)
            self.assertNotIn(sym, del_paths)
            self.assertNotIn(hard, del_paths)
            self.assertNotIn(release_log, del_paths)
            self.assertNotIn(key_backup, del_paths)
            self.assertNotIn(rollback_log.parent, del_paths)
            self.assertEqual(kept, 0)
            trimmed, kept = mod["collect_cleanable_logs"](home, keep=2, tmp_dir=tmp_dir)
            self.assertEqual(len(trimmed), 4)
            self.assertEqual(kept, 5)
            self.assertEqual({p for _, p, *_ in trimmed}, {
                *(home / "uedt-server-values-value0{:02d}.log".format(i) for i in range(3)),
                tmp_dir / "uedt-server-check-20261214T000000Z-check000.log",
            })

            # Active exclusive lock on $HOME must block log clean
            fd = open_directory_fd(str(home), os.O_RDONLY | os.O_DIRECTORY)
            try:
                fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
                with patch.dict(mod["cmd_log_clean"].__globals__, {
                    "operator_home": lambda: (SimpleNamespace(pw_name="t"), home),
                }):
                    with self.assertRaises(mod["CliError"]) as ctx:
                        mod["cmd_log_clean"](SimpleNamespace(keep=20))
                self.assertIn("진행 중인", str(ctx.exception))
            finally:
                os.close(fd)

    @unittest.skipUnless(os.name == "posix", "POSIX update-site checks run on Linux")
    def test_blockers_3_4_6_7_8_update_site_contracts(self):
        mod = runpy.run_path(str(REPO / "packaging/linux/dt-setup/update-site.py"))
        with tempfile.TemporaryDirectory() as tmp:
            home = Path(tmp)
            stages = home / "uedt-bundle"
            stages.mkdir(mode=0o700)
            logs_root = home / "uedt-update-logs"
            logs_root.mkdir(mode=0o700)

            def make_tools_dir(folder, files, extra=None):
                folder.mkdir(parents=True, exist_ok=True)
                lines = []
                for rel, content in sorted(files.items()):
                    write_file(folder / rel, content)
                    lines.append("{}  {}\n".format(sha256_bytes(content.encode("utf-8")), rel))
                write_file(folder / "SHA256SUMS", "".join(lines))
                for rel, content in (extra or {}).items():
                    write_file(folder / rel, content)

            def make_release_dir(folder, files, conf_content="{}\n", site_conf_override=None, include_site=True):
                bdir = folder / "ue-dt-server-rhel84"
                bdir.mkdir(parents=True, exist_ok=True)
                lines = []
                for rel, content in sorted(files.items()):
                    write_file(bdir / rel, content)
                    lines.append("{}  {}\n".format(sha256_bytes(content.encode("utf-8")), rel))
                write_file(bdir / "SHA256SUMS", "".join(lines))
                write_file(bdir / "company-dt-setup.conf", conf_content)
                if include_site:
                    cfg_sha = site_conf_override or sha256_bytes(conf_content.encode("utf-8"))
                    write_file(folder / "site.json", json.dumps({
                        "version": folder.name[len("release-"):],
                        "sha256": "a" * 64,
                        "config_sha": cfg_sha,
                        "previous": "/dt/publish/dt-versions/release-" + "b" * 64,
                    }) + "\n")

            req_bundle_files = {
                "update-site.py": "# u\n",
                "dt-setup.sh": "#!/bin/sh\n",
                "server-linux-x64/UeDtLauncher.DistributionServer": "elf1",
                "linux-x64/UeDtLauncher": "elf2",
            }

            # 1. Protected: current (1.2.3) & rollback target (1.2.2) BOTH release and tools!
            prev_tools = home / "uedt-tools-1.2.2-aaaa1111bbbb2222"
            make_tools_dir(prev_tools, {"rollout-guide.py": "ok\n"})
            curr_tools = home / "uedt-tools-1.2.3-cccc3333dddd4444"
            make_tools_dir(curr_tools, {"rollout-guide.py": "ok\n"})

            # 2. Removable old tools (1.2.0) + empty SHA256SUMS tools (must be skipped!)
            old_tools = home / "uedt-tools-1.2.0-1111222233334444"
            make_tools_dir(old_tools, {"rollout-guide.py": "ok\n"})
            dirty_tools = home / "uedt-tools-1.2.0-0123456789abcdef"
            make_tools_dir(dirty_tools, {"rollout-guide.py": "ok\n"}, extra={"notes.txt": "personal\n"})
            empty_tools = home / "uedt-tools-1.2.1-5555666677778888"
            empty_tools.mkdir(mode=0o700)
            write_file(empty_tools / "SHA256SUMS", "")

            # 3. Release dirs:
            # - release-1.2.0 valid with matching site.json config_sha -> REMOVABLE
            valid_old_rel = stages / "release-1.2.0"
            make_release_dir(valid_old_rel, req_bundle_files)
            # - release-1.2.1 modified company-dt-setup.conf (mismatch config_sha) -> SKIPPED
            mod_conf_rel = stages / "release-1.2.1"
            make_release_dir(mod_conf_rel, req_bundle_files, conf_content='{"edited":true}\n',
                             site_conf_override="c" * 64)
            # - release-1.1.7 initial setup without site.json -> SKIPPED
            init_rel = stages / "release-1.1.7"
            make_release_dir(init_rel, req_bundle_files, include_site=False)
            # - release-1.2.2 rollback target -> PROTECTED
            tampered_rel = stages / "release-1.1.9"
            make_release_dir(tampered_rel, req_bundle_files)
            write_file(tampered_rel / "ue-dt-server-rhel84/update-site.py", "# modified\n")
            prev_rel = stages / "release-1.2.2"
            make_release_dir(prev_rel, req_bundle_files)

            # Unreadable old tools folder -> must NOT crash plan_old_folders (Reference item 3)
            unreadable_tools = home / "uedt-tools-1.1.9-9999000011112222"
            unreadable_tools.mkdir(mode=0o700)
            unreadable_tools.chmod(0o000)
            try:
                args = SimpleNamespace(version="1.2.3", sha256="a" * 64, site_values=None,
                                       previous_config=None, archive=None, strict_bundle=True,
                                       cleanup_old_folders=True, operation="apply")
                site = mod["SiteUpdate"](args, Path(tmp))
                site.home = home
                site.stages = stages
                site.logs_root = logs_root
                site.state = {
                    "previous_version": "1.2.2",
                    "previous_config": str(prev_rel / "ue-dt-server-rhel84/company-dt-setup.conf"),
                    "completed": 9,
                    "cleanup_done": True,
                }
                removable, skipped = site.plan_old_folders()
                rem_set = {p for p, _ in removable}
                skip_set = {p for p, _ in skipped}
                self.assertEqual(rem_set, {old_tools, valid_old_rel})
                self.assertIn(empty_tools, skip_set)
                self.assertIn(dirty_tools, skip_set)
                self.assertIn(tampered_rel, skip_set)
                self.assertIn(mod_conf_rel, skip_set)
                self.assertIn(init_rel, skip_set)
                self.assertIn(unreadable_tools, skip_set)
                self.assertNotIn(prev_tools, rem_set)
                self.assertNotIn(curr_tools, rem_set)
                self.assertNotIn(prev_rel, rem_set)

                # Blocker 6: strict_bundle rejects missing launcher-checksums.json & missing .sha256
                with self.assertRaises(mod["UpdateError"]) as ctx_lc:
                    site.load_launcher_checksums(prev_rel / "ue-dt-server-rhel84")
                self.assertIn("launcher-checksums.json", str(ctx_lc.exception))

                site.upload = home / "uedt-upload"
                site.upload.mkdir(mode=0o755)
                with self.assertRaises(mod["UpdateError"]) as ctx_sc:
                    site.check_upload_sidecar(allow_shared_write=True)
                self.assertIn("파일이 없습니다", str(ctx_sc.exception))

                # Blocker 8: incomplete rollback of another version blocks new version
                write_file(logs_root / "release-1.2.2/state.json", json.dumps({
                    "version": "1.2.2", "rollback_started": True, "rolled_back": False
                }))
                with self.assertRaises(mod["UpdateError"]) as ctx_rb:
                    site.check_other_incomplete_rollbacks()
                self.assertIn("이전 버전(1.2.2)의 복구가 끝나지 않았습니다", str(ctx_rb.exception))
            finally:
                unreadable_tools.chmod(0o700)


    @unittest.skipUnless(os.name == "posix", "POSIX log ownership checks")
    def test_log_cleanup_matches_package_guide_and_preserves_documents(self):
        mod = runpy.run_path(str(REPO / "packaging/linux/dt-setup/tools/uedt-server"))
        guide = import_module("render-company-rollout")
        stages = ("values", "intake", "approve", "preview", "promote", "verify", "rollback-preview", "rollback")
        self.assertEqual(guide.PACKAGE_STAGES, stages)
        with tempfile.TemporaryDirectory() as tmp:
            home = Path(tmp)
            logs = home / "uedt-update-logs"
            documents = [logs / name for name in ("error-report.xlsx", "crash-notes.txt", "verify-memo.log",
                                                  "verify-abcdefgh/step-personal.log")]
            for path in documents:
                write_file(path, "personal\n")
            actual = logs / "verify-20261214T000000Z-a0b1c2d3.log"
            write_file(actual, "generated\n")
            expected = {actual}
            for stage in guide.PACKAGE_STAGES:
                with tempfile.NamedTemporaryFile(prefix="uedt-package-" + stage + "-", suffix=".log",
                                                 dir=home, delete=False) as file:
                    file.write(b"generated\n")
                    expected.add(Path(file.name))
                share = Path(file.name + ".share.log")
                write_file(share, "generated share\n")
                expected.add(share)
            for name in ("uedt-package-start-a1b2c3d4.log", "uedt-package-status-a1b2c3d4.log"):
                write_file(home / name, "user file\n")
            deleted, _ = mod["collect_cleanable_logs"](home, keep=0, tmp_dir=home)
            self.assertEqual({row[1] for row in deleted}, expected)

    def completed_site(self, home, cleanup_done=False, final_verified=False):
        mod = runpy.run_path(str(REPO / "packaging/linux/dt-setup/update-site.py"))
        args = SimpleNamespace(version="1.2.3", sha256="a" * 64, site_values=None,
                               previous_config=None, archive=None, strict_bundle=True,
                               cleanup_old_folders=True, operation="apply")
        site = mod["SiteUpdate"](args, home)
        site.home = home
        site.stages = home / "uedt-bundle"
        site.logs_root = home / "uedt-update-logs"
        site.log = StringIO()
        site.state = {"completed": 9, "candidate": "/dt/publish/dt-versions/release-fixture",
                      "cleanup_pending": [], "cleanup_done": cleanup_done,
                      "final_verified": final_verified}
        site.with_current_publish = lambda operation: operation()
        site.json_command = lambda *args: {"version": "1.2.3-unsigned-dev+test"}
        site.begin_changes = lambda: setattr(site, "approved", False)
        site.step = lambda label, operation, *args, **kwargs: operation()
        return mod, site

    @unittest.skipUnless(os.name == "posix", "POSIX update-site checks")
    def test_completed_apply_is_noop_for_matching_active_release(self):
        with tempfile.TemporaryDirectory() as tmp:
            mod, site = self.completed_site(Path(tmp), cleanup_done=True, final_verified=True)
            site.begin_changes = lambda: self.fail("completed update changed the journal")
            site.step = mod["SiteUpdate"].step.__get__(site)
            site.log_dir = Path(tmp)
            site.log = None

            def read_build_info(*args):
                self.assertIsNotNone(site.log)
                self.assertFalse(site.log.closed)
                return {"version": "1.2.3-unsigned-dev+test"}

            site.json_command = read_build_info
            output = StringIO()
            with patch.dict(site.apply.__globals__, {"active_publish": lambda: site.state["candidate"],
                                                    "PENDING": Path(tmp) / "absent"}), redirect_stdout(output):
                site.apply()
            self.assertIn("\uc774\ubbf8 \ubc18\uc601\ub428, \ud655\uc778\uc740 uedt-server verify", output.getvalue())

    @unittest.skipUnless(os.name == "posix", "POSIX update-site checks")
    def test_stale_completed_apply_rejects_newer_active_release(self):
        with tempfile.TemporaryDirectory() as tmp:
            mod, site = self.completed_site(Path(tmp), final_verified=True)
            site.cleanup_old_folders = lambda: self.fail("stale update executed cleanup")
            site.json_command = lambda *args: {"version": "1.2.4+test"}
            with patch.dict(site.apply.__globals__, {"active_publish": lambda: "/dt/publish/dt-versions/new",
                                                    "PENDING": Path(tmp) / "absent"}):
                with self.assertRaisesRegex(mod["UpdateError"], "1.2.4.*uedt-server rollback"):
                    site.apply()

    @unittest.skipUnless(os.name == "posix", "POSIX update-site checks")
    def test_final_verification_failure_repeats_without_cleanup(self):
        with tempfile.TemporaryDirectory() as tmp:
            mod, site = self.completed_site(Path(tmp))
            checked = []

            def fail_verification():
                checked.append("verify")
                raise mod["UpdateError"]("fixture verification failed")

            site.verify = fail_verification
            site.cleanup_old_folders = lambda: self.fail("unverified update cleaned files")
            with patch.dict(site.apply.__globals__, {"active_publish": lambda: site.state["candidate"],
                                                    "PENDING": Path(tmp) / "absent"}):
                for _ in range(2):
                    with self.assertRaisesRegex(mod["UpdateError"], "fixture verification failed"):
                        site.apply()
                    self.assertFalse(site.state["final_verified"])
                site.verify = lambda: checked.append("verify")
                site.cleanup_old_folders = lambda: self.assertTrue(site.state["final_verified"])
                site.apply()
            self.assertEqual(checked, ["verify", "verify", "verify"])

    @unittest.skipUnless(os.name == "posix", "POSIX update-site checks")
    def test_fresh_apply_saves_verification_before_cleanup(self):
        with tempfile.TemporaryDirectory() as tmp:
            _, site = self.completed_site(Path(tmp))
            site.state.update(completed=8, previous_recommended={})
            site.prepare_bundle = lambda: Path(tmp)
            site.selection = lambda *args: site.state["candidate"]
            site.verify_active = lambda *args: None
            site.preview = lambda *args: (None, {})
            site.approve = lambda *args: None
            site.finish_apply = lambda: None
            site.show_summary = lambda: None
            site.verify = lambda: None
            observed = []
            site.cleanup_old_folders = lambda: observed.append(site.state.get("final_verified"))
            with patch.dict(site.apply.__globals__, {"require_tty": lambda: None, "PENDING": Path(tmp) / "absent"}):
                site.apply()
            self.assertEqual(observed, [True])

    @unittest.skipUnless(os.name == "posix", "POSIX update-site checks")
    def test_cleanup_resume_preserves_added_or_edited_files(self):
        with tempfile.TemporaryDirectory() as tmp:
            home = Path(tmp)
            _, site = self.completed_site(home, final_verified=True)
            with redirect_stdout(StringIO()) as output:
                for change in ("none", "added", "edited"):
                    folder = home / ("uedt-tools-1.2.0-" + {"none": "aaa", "added": "bbb", "edited": "ccc"}[change])
                    remaining = folder / "SHA256SUMS"
                    write_file(remaining, "manifest\n")
                    inventory = {"SHA256SUMS": [sha256_bytes(b"manifest\n"), 9],
                                 "rollout-guide.py": [sha256_bytes(b"approved\n"), 9]}
                    site.state.update(cleanup_pending=[str(folder)], cleanup_inventory={str(folder): inventory},
                                      cleanup_in_progress=str(folder), cleanup_done=False)
                    if change == "added":
                        write_file(folder / "notes.txt", "personal\n")
                    if change == "edited":
                        write_file(remaining, "edited\n")
                    site.cleanup_old_folders()
                    self.assertEqual(folder.exists(), change != "none")
                    if change != "none":
                        self.assertTrue(remaining.is_file())
            self.assertIn("\ub0a8\uc740 \uc6a9\ub7c9 \ubbf8\uc9d1\uacc4", output.getvalue())
            self.assertIn("\uc2b9\uc778 \ubaa9\ub85d\uc5d0 \uc5c6\uac70\ub098 \ubcc0\uacbd\ub41c \ud56d\ubaa9", output.getvalue())

    @unittest.skipUnless(os.name == "posix", "POSIX permissions checks")
    def test_historical_shared_folder_does_not_block_check_and_apply_discovery(self):
        with tempfile.TemporaryDirectory() as tmp:
            home = Path(tmp)
            mod, site = self.completed_site(home)
            baseline = site.stages / "release-1.2.2/ue-dt-server-rhel84"
            config = baseline / "company-dt-setup.conf"
            historical = site.stages / "release-1.1.7/ue-dt-server-rhel84"
            write_file(config, "{}\n")
            write_file(baseline / "SHA256SUMS", "active\n")
            write_file(historical / "SHA256SUMS", "different\n")
            write_file(historical / config.name, "{}\n")
            historical.chmod(0o775)
            historical.parent.chmod(0o775)
            publish = str(mod["VERSIONS"] / ("release-" + sha256_bytes(b"active\n")))
            op_state = home / "state.json"
            write_file(op_state, json.dumps({"active": publish}))
            site.command = lambda *args: None
            site.json_command = lambda *args: {"version": "1.2.2"}
            with patch.dict(site.server_before.__globals__, {"active_publish": lambda: publish,
                            "OPERATOR_STATE": op_state, "PENDING": home / "absent"}):
                for operation in ("preflight", "apply"):
                    site.args.operation = operation
                    site.server_before()
                    self.assertEqual(site.state["previous_config"], str(config))
                self.assertEqual(site.recorded_previous_config(), b"{}\n")
                self.assertEqual(stat.S_IMODE(historical.stat().st_mode), 0o775)
                baseline.chmod(0o775)
                with self.assertRaisesRegex(mod["UpdateError"], "\uacf5\uc720 \uc4f0\uae30"):
                    site.server_before()


if __name__ == "__main__":
    unittest.main()
