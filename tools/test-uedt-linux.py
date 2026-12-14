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


if __name__ == "__main__":
    test_syntax_and_py36_compat()
    test_help()
    test_linux_behavior()
