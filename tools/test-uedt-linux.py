#!/usr/bin/env python3
"""Unit tests for scripts/uedt-linux (cross-platform syntax + Linux behavior)."""

import ast
import json
import os
from pathlib import Path
import platform
import py_compile
import stat
import subprocess
import sys
import tempfile


REPO = Path(__file__).resolve().parents[1]
SCRIPT = REPO / "scripts" / "uedt-linux"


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
    for node in ast.walk(tree):
        assert not isinstance(node, getattr(ast, "NamedExpr", ())), "Avoid walrus operator for Python 3.6 compatibility"
    print("PASS syntax and Python 3.6 compatibility")


def test_help():
    if platform.system() != "Linux":
        print("SKIP help invocation on non-Linux")
        return
    res = subprocess.run([sys.executable, str(SCRIPT), "help"], stdout=subprocess.PIPE, stderr=subprocess.PIPE)
    out = res.stdout.decode("utf-8")
    assert res.returncode == 0, res.stderr.decode("utf-8")
    for sub in ("update", "status", "disk status", "location", "uninstall", "setup", "log clean", "enroll-finish", "enroll-retry", "run", "adopt"):
        assert sub in out, f"Missing {sub} in help output"
    print("PASS help lists all required subcommands")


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


if __name__ == "__main__":
    test_syntax_and_py36_compat()
    test_help()
    test_linux_behavior()
