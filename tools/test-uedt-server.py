#!/usr/bin/env python3
"""Unit and contract tests for R13-1 (uedt-server, launcher-checksums, log clean, folder cleanup, site_values)."""

import hashlib
from importlib import import_module
import json
import os
from pathlib import Path
import re
import runpy
import subprocess
import sys
import tempfile
import unittest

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

            # Missing one launcher file must fail
            (launchers / "ue-dt-launcher-1.2.3-linux-x64.zip").unlink()
            with self.assertRaises(ValueError):
                builder.stage_launcher_checksums(stage, launchers, "1.2.3")

    @unittest.skipUnless(os.name == "posix", "uedt-server CLI targets Linux")
    def test_uedt_server_help_and_code_validation(self):
        script = REPO / "packaging/linux/dt-setup/tools/uedt-server"
        result = subprocess.run([sys.executable, str(script), "help"],
                                stdout=subprocess.PIPE, stderr=subprocess.PIPE)
        self.assertEqual(result.returncode, 0, result.stderr.decode("utf-8", errors="replace"))
        out = result.stdout.decode("utf-8", errors="replace")
        for subcmd in ("update", "check", "verify", "status", "rollback", "init", "enroll", "app", "log clean", "help"):
            self.assertIn(subcmd, out)

        if os.name == "posix":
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

    @unittest.skipUnless(os.name == "posix", "POSIX ownership/symlink checks run on Linux")
    def test_log_clean_protects_receipts_keys_symlinks_hardlinks(self):
        script = REPO / "packaging/linux/dt-setup/tools/uedt-server"
        mod = runpy.run_path(str(script))
        with tempfile.TemporaryDirectory() as tmp:
            home = Path(tmp)
            # Create 5 home logs (keep=2 -> 3 should be deleted)
            for idx in range(5):
                p = home / "uedt-server-values-20261214-{:02d}.log".format(idx)
                write_file(p, "log {}\n".format(idx))
                os.utime(str(p), (1000 + idx, 1000 + idx))

            # Protected items that MUST NEVER be selected
            release_log = home / "uedt-update-logs/release-1.2.3/state.json"
            write_file(release_log, "{}\n")
            rb_log = home / "uedt-update-logs/release-1.2.3.rolled-back-20261214T000000Z/state.json"
            write_file(rb_log, "{}\n")
            key_backup = home / "uedt-key-backup/release-1.2.3.abcd1234/signing-1.pem"
            write_file(key_backup, "encrypted\n")

            # Symlink & hardlink matching pattern MUST NEVER be selected
            target_file = home / "real-precious.txt"
            write_file(target_file, "keep me\n")
            sym = home / "uedt-server-values-symlink.log"
            sym.symlink_to(target_file)
            hard = home / "uedt-server-values-hardlink.log"
            os.link(str(target_file), str(hard))

            tmp_dir = home / "fake-tmp"
            tmp_dir.mkdir()
            for idx in range(4):
                tp = tmp_dir / "uedt-update-error-20261214-{:02d}.log".format(idx)
                write_file(tp, "err {}\n".format(idx))
                os.utime(str(tp), (2000 + idx, 2000 + idx))

            to_delete, kept = mod["collect_cleanable_logs"](home, keep=2, tmp_dir=tmp_dir)
            del_paths = {item[1] for item in to_delete}
            self.assertEqual(len(del_paths), 5)  # 3 home logs + 2 tmp crash logs
            self.assertNotIn(sym, del_paths)
            self.assertNotIn(hard, del_paths)
            self.assertNotIn(release_log, del_paths)
            self.assertNotIn(rb_log, del_paths)
            self.assertNotIn(key_backup, del_paths)
            self.assertGreaterEqual(kept, 4)

    @unittest.skipUnless(os.name == "posix", "POSIX update-site folder cleanup checks run on Linux")
    def test_old_folder_cleanup_plan_protects_and_verifies_integrity(self):
        mod = runpy.run_path(str(REPO / "packaging/linux/dt-setup/update-site.py"))
        with tempfile.TemporaryDirectory() as tmp:
            home = Path(tmp)
            stages = home / "uedt-bundle"
            stages.mkdir(mode=0o700)

            def make_bundle_dir(folder, files, extra_bundle=None, extra_stage=None):
                bdir = folder / "ue-dt-server-rhel84" if extra_stage is not None else folder
                bdir.mkdir(parents=True, exist_ok=True)
                lines = []
                for rel, content in sorted(files.items()):
                    p = bdir / rel
                    write_file(p, content)
                    lines.append("{}  {}\n".format(sha256_bytes(content.encode("utf-8")), rel))
                write_file(bdir / "SHA256SUMS", "".join(lines))
                for rel, content in (extra_bundle or {}).items():
                    write_file(bdir / rel, content)
                for rel, content in (extra_stage or {}).items():
                    write_file(folder / rel, content)

            # Removable old tools folder (exact match)
            old_tools = home / "uedt-tools-1.2.1-abcdef1234567890"
            make_bundle_dir(old_tools, {"rollout-guide.py": "print('ok')\n"})

            # Skipped tools folder (extra unknown file)
            dirty_tools = home / "uedt-tools-1.2.0-1111111111111111"
            make_bundle_dir(dirty_tools, {"rollout-guide.py": "print('ok')\n"},
                            extra_bundle={"notes.txt": "user note\n"})

            # Removable old release stage (with normal allowed extras)
            old_rel = stages / "release-1.1.7"
            make_bundle_dir(old_rel, {"update-site.py": "# v117\n"},
                            extra_bundle={"company-dt-setup.conf": "{}\n"},
                            extra_stage={"site.json": "{}\n", "previous-release.txt": "/dt/publish/dt-versions/x\n"})

            # Skipped old release stage (tampered file)
            tampered_rel = stages / "release-1.2.0"
            make_bundle_dir(tampered_rel, {"update-site.py": "# v120\n"}, extra_stage={})
            write_file(tampered_rel / "ue-dt-server-rhel84/update-site.py", "# modified!\n")

            # Protected rollback target (1.2.2) and current (1.2.3)
            prev_rel = stages / "release-1.2.2"
            make_bundle_dir(prev_rel, {"update-site.py": "# v122\n"},
                            extra_bundle={"company-dt-setup.conf": "{}\n"}, extra_stage={})
            curr_rel = stages / "release-1.2.3"
            make_bundle_dir(curr_rel, {"update-site.py": "# v123\n"},
                            extra_bundle={"company-dt-setup.conf": "{}\n"}, extra_stage={})

            class DummyArgs:
                version = "1.2.3"
                sha256 = "a" * 64
                site_values = None
                previous_config = None
                archive = None

            site = mod["SiteUpdate"](DummyArgs(), Path(tmp))
            site.home = home
            site.stages = stages
            site.state = {
                "previous_version": "1.2.2",
                "previous_config": str(prev_rel / "ue-dt-server-rhel84/company-dt-setup.conf"),
            }
            removable, skipped = site.plan_old_folders()
            rem_set = {p for p, _ in removable}
            skip_set = {p for p, _ in skipped}
            self.assertEqual(rem_set, {old_tools, old_rel})
            self.assertEqual(skip_set, {dirty_tools, tampered_rel})
            self.assertNotIn(prev_rel, rem_set)
            self.assertNotIn(curr_rel, rem_set)


if __name__ == "__main__":
    unittest.main()
