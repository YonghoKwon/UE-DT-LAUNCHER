#!/usr/bin/env python3
"""Unit and contract tests for R13-1 (uedt-server, launcher-checksums, log clean, folder cleanup, site_values)."""

from contextlib import redirect_stdout
import hashlib
from importlib import import_module
from io import StringIO
import json
import os
from pathlib import Path
import runpy
import stat
import subprocess
import sys
import tarfile
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch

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
            with tarfile.open(str(arc), "w:gz") as tf:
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
                p = home / "uedt-server-values-20261214-{:02d}.log".format(idx)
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
            clean_preflight = home / "uedt-update-logs/preflight-12345678/step-01.log"
            write_file(clean_preflight, "step log\n")

            # Protected items
            release_log = home / "uedt-update-logs/release-1.2.3/state.json"
            write_file(release_log, "{}\n")
            key_backup = home / "uedt-key-backup/release-1.2.3.abcd1234/signing-1.pem"
            write_file(key_backup, "encrypted\n")
            target_file = home / "real-precious.txt"
            write_file(target_file, "keep me\n")
            sym = home / "uedt-server-values-symlink.log"
            sym.symlink_to(target_file)
            hard = home / "uedt-server-values-hardlink.log"
            os.link(str(target_file), str(hard))

            tmp_dir = home / "fake-tmp"
            tmp_dir.mkdir()
            for idx in range(3):
                tp = tmp_dir / "uedt-server-check-20261214-{:02d}.log".format(idx)
                write_file(tp, "chk {}\n".format(idx))
                os.utime(str(tp), (3000 + idx, 3000 + idx))

            to_delete, kept = mod["collect_cleanable_logs"](home, keep=0, tmp_dir=tmp_dir)
            del_paths = {item[1] for item in to_delete}
            self.assertIn(home / ".uedt-tool-prepare.abcd1230.log", del_paths)
            self.assertIn(clean_preflight.parent, del_paths)
            self.assertIn(tmp_dir / "uedt-server-check-20261214-00.log", del_paths)
            self.assertNotIn(personal.parent, del_paths)
            self.assertNotIn(dirty_preflight.parent, del_paths)
            self.assertNotIn(sym, del_paths)
            self.assertNotIn(hard, del_paths)
            self.assertNotIn(release_log, del_paths)
            self.assertNotIn(key_backup, del_paths)

            # Active exclusive lock on $HOME must block log clean
            fd = os.open(str(home), os.O_RDONLY | os.O_DIRECTORY)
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
                self.assertIn(mod_conf_rel, skip_set)
                self.assertIn(init_rel, skip_set)
                self.assertIn(unreadable_tools, skip_set)
                self.assertNotIn(prev_tools, rem_set)
                self.assertNotIn(curr_tools, rem_set)
                self.assertNotIn(prev_rel, rem_set)

                # Blocker 3: already-completed same version exits cleanly with zero changes
                buf = StringIO()
                with redirect_stdout(buf):
                    site.apply()
                self.assertIn("이미 반영됨, 확인은 uedt-server verify", buf.getvalue())
                self.assertTrue(old_tools.exists())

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


if __name__ == "__main__":
    unittest.main()
