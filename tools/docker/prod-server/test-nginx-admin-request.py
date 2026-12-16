#!/usr/bin/env python3
"""Run the generated admin handoff against nginx in a disposable Linux container."""

import os
from pathlib import Path
import runpy
import subprocess
import sys
import tempfile
import time


REPO = Path(__file__).resolve().parents[3]
SITE = "ue-dt-updates.conf"
HOST = "demo-updates.example"


def main():
    assert os.geteuid() == 0, "Use a disposable nginx container"
    with tempfile.TemporaryDirectory(prefix="uedt-nginx-handoff-") as tmp:
        root = Path(tmp)
        sys.path.insert(0, str(REPO / "scripts"))
        script = runpy.run_path(str(REPO / "scripts/dt-setup.py"))
        admin = script["admin_request"]
        admin.__globals__.update(service_active=lambda _: True, curl_code=lambda _: "401",
                                   boot_options=lambda: (True,))
        nginx = REPO / "packaging/linux/dt-setup/nginx"
        members = ("nginx/coexist/" + SITE, "nginx/cutover/" + SITE, "nginx/uedt-signed-proxy.inc")
        admin(dict(nginxMode="cutover", publicUrl="http://" + HOST),
              dict(active=True, boot=True), (None, dict.fromkeys(members, "stub")), root)
        request = (root / "admin-request.txt").read_text()
        apply = request.split("\nApply (", 1)[1].split("\n", 1)[1].split("\n\n", 1)[0]
        apply = apply.replace("/etc/nginx", str(root)).replace("/root/ue-dt-updates.candidate", str(root / "candidate"))
        conf = root / "nginx.conf"
        conf.write_text("error_log stderr; pid " + str(root / "nginx.pid") +
                        "; events {} http { include " + str(root / "conf.d/*.conf") + "; }\n")
        (root / "conf.d").mkdir()
        site = root / "conf.d" / SITE
        other = site.with_name("default.conf")
        candidate = root / "candidate"
        fixture = (nginx / "cutover" / SITE).read_text().replace(
            "include /etc/nginx/uedt-signed-proxy.inc;", "return 401;")
        bin_dir = root / "bin"
        bin_dir.mkdir()
        for name, body in (("systemctl", 'test ! -e "$UEDT_REJECT_RELOAD" || exit 1\nexec nginx -s reload'),
                           ("nginx", 'exec /usr/sbin/nginx -c "$UEDT_NGINX_CONF" "$@"')):
            path = bin_dir / name
            path.write_text("#!/bin/sh\n" + body + "\n")
            path.chmod(0o755)
        reject_reload = root / "reject-reload"
        env = dict(os.environ, PATH=str(bin_dir) + ":" + os.environ["PATH"],
                   UEDT_NGINX_CONF=str(conf), UEDT_REJECT_RELOAD=str(reject_reload))

        def execute(code):
            result = subprocess.run(["bash", "-c", apply], env=env, stdout=subprocess.PIPE,
                                    stderr=subprocess.PIPE, universal_newlines=True)
            assert result.returncode == code, (result.returncode, result.stdout, result.stderr)
            return result.stdout

        def wait_http(host, expected):
            header = ["-H", "Host: " + host] if host else []
            for _ in range(30):
                response = subprocess.check_output(
                    ["curl", "--http1.0", "--noproxy", "*", "-sS", "-o", "/dev/null", "-w", "%{http_code}",
                     *header, "http://127.0.0.1/api/v1/catalog"]).decode("ascii")
                if response == expected:
                    return
                time.sleep(.1)
            raise AssertionError((host, expected, response))

        other.write_text("server { listen 80; server_name old.example; return 204; }\n")
        subprocess.run(["nginx"], env=env, check=True)
        try:
            candidate.write_text(fixture)
            for listen in ("listen 80;", "listen 80 default_server;"):
                if site.exists():
                    site.unlink()
                default = "server { " + listen + " server_name old.example; return 204; }\n"
                other.write_text(default)
                for attempt in range(2):
                    stdout = execute(0)
                    assert ("backup=" in stdout) == (attempt == 1), stdout
                    assert "server_name " + HOST + ";" in site.read_text()
                    assert "default_server" not in site.read_text()
                    assert other.read_text() == default
                    wait_http(HOST, "401")
                    for host in ("old.example", "unmapped.example", ""):
                        wait_http(host, "204")

            site.unlink()
            other.unlink()
            assert "backup=" not in execute(0)
            assert "server_name " + HOST + ";" in site.read_text()
            site.unlink()
            other.write_text("server { listen 80 default_server; server_name " + HOST + "; return 204; }\n")
            execute(1)
            assert not site.exists()
            other.unlink()

            previous = "server { listen 80 default_server; server_name _; return 204; }\n"
            site.write_text(previous)
            backup = Path(execute(0).split("backup=", 1)[1].splitlines()[0])
            assert backup.read_text() == previous and site.read_text() == fixture

            for with_original in (True, False):
                if with_original:
                    site.write_text(previous)
                else:
                    site.unlink()
                candidate.write_text(fixture + "\ninvalid_directive;\n")
                execute(1)
                assert site.read_text() == previous if with_original else not site.exists()
                candidate.write_text(fixture)
                reject_reload.touch()
                execute(1)
                reject_reload.unlink()
                assert site.read_text() == previous if with_original else not site.exists()
            assert not list(site.parent.glob(".ue-dt-updates.*"))
        finally:
            subprocess.run(["nginx", "-s", "stop"], env=env, check=True)
    print("PASS nginx handoff: fresh, separate default, existing site, test/reload rollback")


if __name__ == "__main__":
    main()
