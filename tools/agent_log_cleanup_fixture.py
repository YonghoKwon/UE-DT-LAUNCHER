"""Exercise the managed Agent's real update and repair log protection."""

import os
import subprocess
import time


def owned_file(path, contents, flags):
    path.write_bytes(contents)
    if os.name == "nt":
        from fixture_contract import owner
        subprocess.run(["icacls.exe", str(path), "/setowner", "*" + owner()],
                       check=True, capture_output=True, creationflags=flags)
    stamp = time.time() - 45 * 86400
    os.utime(path, (stamp, stamp))


def prepare_protected_logs(config, private_root, flags):
    logs = private_root / "logs"
    logs.mkdir(mode=0o700)
    if os.name == "nt":
        from fixture_contract import owner
        subprocess.run(["icacls.exe", str(logs), "/setowner", "*" + owner()],
                       check=True, capture_output=True, creationflags=flags)
    state = logs / "launcher-20000101.log"
    trust = logs / "launcher-20000102.log"
    protected = {state: b"legacy state fixture", trust: b"untyped settings reference fixture"}
    for path, contents in protected.items():
        owned_file(path, contents, flags)
    config.update(logDir=str(logs), installStatePath=str(state), logProtectionFixture={"reference": str(trust)})
    return protected


def prove_agent_log_cleanup(run, launcher, protected, flags):
    def verify():
        if any(not path.is_file() or path.read_bytes() != contents for path, contents in protected.items()):
            raise RuntimeError("Agent rotation changed a file referenced by its active settings")

    for operation in ("update", "repair"):
        run(launcher, "agent", operation, "--project", "demo")
        verify()
    control = next(iter(protected)).with_name("launcher-20000103.log")
    owned_file(control, b"ordinary expired log", flags)
    run(launcher, "agent", "repair", "--project", "demo")
    verify()
    if control.exists():
        raise RuntimeError("Agent rotation did not remove the unreferenced expired control")
    print("PASS Agent update and repair preserve settings references; ordinary expired log is removed")
