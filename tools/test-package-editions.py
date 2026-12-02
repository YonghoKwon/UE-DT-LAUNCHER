"""Exercise local package preparation and compiled enrollment boundaries on published clients."""

from ci_text import configure_console
configure_console()

import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import zipfile

from cryptography.hazmat.primitives import serialization
from cryptography.hazmat.primitives.asymmetric import ec


def run(executable, *args, succeeds=True, stdin=b""):
    result = subprocess.run([str(executable), *map(str, args)], input=stdin,
                            capture_output=True, encoding=None, timeout=30)
    output = (result.stdout + result.stderr).decode("utf-8")
    assert (result.returncode == 0) == succeeds, (args[0], result.returncode, output)
    return output


def main(general, developer):
    win = os.name == "nt"
    platform = "windows-x64" if win else "linux-x64"
    with tempfile.TemporaryDirectory(prefix="uedt-package-editions-") as directory:
        root = Path(directory)
        source = root / "UE input"
        binary = source / "Demo" / "Binaries" / ("Win64" if win else "Linux")
        binary.mkdir(parents=True)
        entry = source / ("Demo.exe" if win else "Demo.sh")
        entry.write_text("synthetic", encoding="utf-8")
        (binary / ("Demo-Win64-Shipping.exe" if win else "Demo-Linux-Shipping")).write_bytes(b"fixture")
        profile = root / "project.json"
        profile.write_text(json.dumps(dict(schemaVersion=1, projectId="demo", displayName="Demo")), encoding="utf-8")
        package = root / "separate output"
        cmd = ("prepare-package", "--project-profile", profile, "--source", source,
               "--version", "1.2.3", "--output-dir", package)
        assert json.loads(run(general, *cmd, "--dry-run"))["dryRun"]
        assert not package.exists()
        # A pipe containing a negative answer must still produce the same local package.
        output = run(general, *cmd, stdin=b"n\n")
        assert "이 PC 에 파일만 만듭니다(업로드하지 않음)" in output
        assert {item.name for item in package.iterdir()} == {"release.json", "package.zip"}
        sidecar = json.loads((package / "release.json").read_text(encoding="utf-8"))
        assert sidecar["packageSha256"].lower() == hashlib.sha256((package / "package.zip").read_bytes()).hexdigest()
        with zipfile.ZipFile(package / "package.zip") as archive:
            assert archive.read(sidecar["payloadRoot"] + "/" + sidecar["entryPoint"]) == b"synthetic"
        run(general, *cmd, succeeds=False)
        assert json.loads((package / "release.json").read_text(encoding="utf-8")) == sidecar
        run(general, *cmd[:-1], root / "legacy confirm output", "--confirm")
        run(general, *cmd[:-1], source / "nested", succeeds=False)
        assert not (source / "nested").exists() and not list(root.glob(".uedt-package-*"))
        assert json.loads(run(general, "--build-info"))["edition"] == "General"
        assert json.loads(run(developer, "--build-info"))["edition"] == "Developer"

        key = ec.generate_private_key(ec.SECP256R1()).public_key()
        pem = key.public_bytes(serialization.Encoding.PEM, serialization.PublicFormat.SubjectPublicKeyInfo)
        der = key.public_bytes(serialization.Encoding.DER, serialization.PublicFormat.SubjectPublicKeyInfo)
        registration = root / "registration.json"
        registration_output = root / "registration-output"
        session = root / "not-created.json"
        for executable, wrong_role, notice in ((developer, "general", "개발자용 등록 필요"),
                                                (general, "developer", "일반용 등록 필요")):
            registration.write_text(json.dumps(dict(schemaVersion=1, projectId="demo", role=wrong_role,
                serverUrl="http://127.0.0.1:1", environment="prod", channel="stable",
                signingKeyId="release-1", publicKeyPem=pem.decode("ascii"),
                publicKeySha256=hashlib.sha256(der).hexdigest())), encoding="utf-8")
            for action, args in (("prepare", ("--name", "package-fixture")),
                                 ("finish", ("--session", session))):
                assert notice in run(executable, "enroll", action, "--profile", registration,
                                     "--output", registration_output, *args, succeeds=False)
            assert not registration_output.exists()
        config = root / "config.json"
        config.write_text(json.dumps(dict(deploymentMode="managed-agent", projectId="demo",
                                         targetPlatform=platform, clientProfile="general")), encoding="utf-8")
        assert "개발자용 등록 필요" in run(developer, "run", "--config", config, "--no-launch", succeeds=False)
        assert "개발자용 등록 필요" in run(developer, "enroll", "prepare", succeeds=False)
    print("PASS: published local package preparation and edition boundaries")


if __name__ == "__main__":
    main(*(Path(value).resolve(strict=True) for value in sys.argv[1:]))
