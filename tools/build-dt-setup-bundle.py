#!/usr/bin/env python3
"""Package reviewed linux-x64 multi-file publishes for the unprivileged installer."""

import argparse
import hashlib
from importlib import import_module
import json
import os
from pathlib import Path
import re
import shutil
import stat
import subprocess
import tarfile
import tempfile

from ci_text import configure_console


configure_console()
REPO = Path(__file__).resolve().parents[1]
ARCHIVE = "ue-dt-server-rhel84.tar.gz"
error_blocks = import_module("operator-error-blocks")


def normalized_scripts(stage):
    executables = set()
    packaging = REPO / "packaging/linux/dt-setup"
    for name in ("dt-setup.conf.example", "ue-dt-distribution.service",
                 "nginx/uedt-signed-proxy.inc", "nginx/coexist/ue-dt-updates.conf",
                 "nginx/cutover/ue-dt-updates.conf", "tools/uedt-intake.sh", "update-site.py",
                 "tools/uedt-check-env", "tools/uedt-clean-logs", "tools/uedt-revoke-pc",
                 "tools/uedt-server"):
        dest = stage / name
        dest.parent.mkdir(parents=True, exist_ok=True)
        content = (packaging / name).read_bytes().replace(b"\r\n", b"\n")
        if name in ("tools/uedt-intake.sh", "tools/uedt-check-env"):
            fallback = error_blocks.BASH_SOURCE_LINE.encode("utf-8")
            if content.count(fallback) != 1:
                raise ValueError("Operator error helper placeholder differs in " + name)
            content = content.replace(fallback, error_blocks.bash_helpers().encode("utf-8"))
        if name == "tools/uedt-clean-logs":
            fallback = b'report = runpy.run_path(str(Path(__file__).resolve().parents[4] / "scripts/operator_error.py"))["report"]'
            if content.count(fallback) != 1:
                raise ValueError("Operator error helper placeholder differs in " + name)
            content = content.replace(fallback, error_blocks.python_helper_library().encode("utf-8"))
        dest.write_bytes(content)
        executable = dest.suffix == ".sh" or dest.parent.name == "tools"
        dest.chmod(0o755 if executable else 0o644)
        if executable:
            executables.add(dest.relative_to(stage).as_posix())
    for name in ("dt-setup.sh", "dt-setup.py", "dt-setup-cron.py", "dt_setup_guard.py", "site_values.py",
                 "linux-short-command-path.py",
                 "operator_error.py", "operator-error.sh", "rollout-guide.py", "rollout-package.py", "rollout-app.py",
                 "prepare-server-bundle.sh", "prepare-server-store.sh", "server-disk-usage.sh"):
        dest = stage / name
        content = (REPO / "scripts" / name).read_bytes().replace(b"\r\n", b"\n")
        if name == "prepare-server-bundle.sh":
            fallback = b'source "$(dirname -- "${BASH_SOURCE[0]}")/operator-error.sh"'
            if content.count(fallback) != 1:
                raise ValueError("Operator error helper placeholder differs in " + name)
            content = content.replace(fallback, error_blocks.bash_helpers().encode("utf-8"))
        dest.write_bytes(content)
        dest.chmod(0o755)
        executables.add(dest.relative_to(stage).as_posix())
    return executables


def valid_name(path):
    return all(re.fullmatch(r"[A-Za-z0-9_.+-]+", part) for part in path.parts)


def is_linked(path):
    return path.is_symlink() or bool(
        getattr(path.lstat(), "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT)


def payload_inventory(source, executable):
    if not source.is_dir() or is_linked(source):
        raise ValueError("Expected an unlinked publish directory: {}".format(source))
    files = {}
    for entry in source.rglob("*"):
        relative = entry.relative_to(source)
        if not valid_name(relative) or is_linked(entry) or not (entry.is_file() or entry.is_dir()):
            raise ValueError("Unexpected publish entry: {}".format(entry))
        if entry.is_file() and entry.suffix != ".pdb":
            files[relative] = entry
    for name in (executable, executable + ".dll", executable + ".deps.json",
                 executable + ".runtimeconfig.json", "libcoreclr.so"):
        if Path(name) not in files:
            raise ValueError("Multi-file self-contained publish is missing {}".format(name))
    with files[Path(executable)].open("rb") as stream:
        if stream.read(4) != b"\x7fELF":
            raise ValueError("Expected a Linux ELF apphost: {}".format(executable))
    return files


def stage_payload(files, target, executable):
    for relative, entry in files.items():
        dest = target / relative
        dest.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(str(entry), str(dest))
        dest.chmod(0o755 if relative == Path(executable) else 0o644)


def sha256(path):
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def audit(stage):
    checker = REPO / "tools/docker/prod-server/check-elf.sh"
    # Feed the normalized script so this also works with a Windows Git checkout in WSL.
    result = subprocess.run(["bash", "-s", "--", "--multi-only",
                             str(stage / "server-linux-x64"), str(stage / "linux-x64")],
                            input=checker.read_bytes().replace(b"\r\n", b"\n"),
                            stdout=subprocess.PIPE, env=dict(os.environ, LC_ALL="C"))
    summary = re.search(rb"^SUMMARY ELF=([1-9][0-9]*) sqlite=0 maxGLIBC=(2\.[0-9]+)$",
                        result.stdout, re.M)
    if result.returncode or not summary:
        print(result.stdout.decode("utf-8", errors="replace"))
        raise ValueError("Publish ELF verification failed.")
    record = "linux-x64 ELF={} maxGLIBC={}\n".format(
        summary.group(1).decode("ascii"), summary.group(2).decode("ascii"))
    (stage / "ABI.txt").write_text(record, encoding="ascii")
    print(record.strip())


def archive_owner(member):
    member.uid = member.gid = 0
    member.uname = member.gname = "root"
    return member


def stage_launcher_checksums(stage, launcher_dir, version):
    if not re.fullmatch(r"(?:0|[1-9][0-9]{0,8})\.(?:0|[1-9][0-9]{0,8})\.(?:0|[1-9][0-9]{0,8})", version):
        raise ValueError("Invalid launcher version: {}".format(version))
    if not launcher_dir.is_dir() or is_linked(launcher_dir):
        raise ValueError("Expected an unlinked launcher asset directory.")
    files = {}
    for platform in ("linux-x64", "windows-x64"):
        prefix = "ue-dt-launcher-{}-{}".format(version, platform)
        for ext in (".zip", ".release.json"):
            name = prefix + ext
            path = launcher_dir / name
            if not path.is_file() or is_linked(path) or path.stat().st_size <= 0:
                raise ValueError("Missing launcher update asset for checksums: {}".format(path))
            files[name] = {"size": path.stat().st_size, "sha256": sha256(path)}
    payload = json.dumps({"schemaVersion": 1, "version": version, "files": files},
                         sort_keys=True, indent=2) + "\n"
    dest = stage / "launcher-checksums.json"
    dest.write_text(payload, encoding="utf-8", newline="\n")
    dest.chmod(0o644)


def build_bundle(server, cli, output_directory, launcher_dir, version, *, windows_audit=None):
    output_directory.mkdir(parents=True, exist_ok=True)
    temp_parent = output_directory.resolve().parent if windows_audit is not None else None
    with tempfile.TemporaryDirectory(prefix="dt-setup-bundle-", dir=temp_parent) as temporary:
        root = Path(temporary)
        stage = root / "ue-dt-server-rhel84"
        stage.mkdir()
        executables = normalized_scripts(stage)
        unstaged = {}
        for source, directory, executable in (
                (server, "server-linux-x64", "UeDtLauncher.DistributionServer"),
                (cli, "linux-x64", "UeDtLauncher")):
            files = payload_inventory(source, executable)
            if windows_audit is None:
                stage_payload(files, stage / directory, executable)
            else:
                # Use the same publish files for ELF checks, hashes and the Windows TAR writer.
                unstaged.update({Path(directory) / relative: entry for relative, entry in files.items()})
            executables.add(f"{directory}/{executable}")
        if launcher_dir is not None:
            stage_launcher_checksums(stage, launcher_dir, version)
        if windows_audit is None:
            audit(stage)
        else:
            (stage / "ABI.txt").write_bytes(windows_audit(unstaged).encode("ascii"))
        inventory = {path.relative_to(stage): path for path in stage.rglob("*") if path.is_file()}
        inventory.update(unstaged)
        manifest = "".join("{}  {}\n".format(sha256(inventory[name]), name.as_posix())
                           for name in sorted(inventory))
        (stage / "SHA256SUMS").write_bytes(manifest.encode("ascii"))
        archive = root / ARCHIVE

        def archive_member(member):
            if windows_audit is not None:
                relative = member.name.partition("/")[2]
                member.mode = 0o755 if member.isdir() or relative in executables else 0o644
            return archive_owner(member)

        with tarfile.TarFile.gzopen(str(archive), "w", dereference=windows_audit is not None) as output:
            output.add(str(stage), arcname=stage.name, filter=archive_member)
            directories = {parent for path in unstaged for parent in path.parents if parent != Path(".")}
            for relative in sorted(directories):
                member = tarfile.TarInfo((Path(stage.name) / relative).as_posix())
                member.type = tarfile.DIRTYPE
                output.addfile(archive_member(member))
            for relative, entry in sorted(unstaged.items()):
                output.add(str(entry), arcname=(Path(stage.name) / relative).as_posix(), filter=archive_member)
        destination = output_directory / ARCHIVE
        if windows_audit is not None and os.name == "nt":
            archive.rename(destination)
        else:
            with destination.open("xb") as output:
                try:
                    with archive.open("rb") as source:
                        shutil.copyfileobj(source, output)
                except BaseException:
                    destination.unlink()
                    raise
        print("{}  {}".format(sha256(destination), destination))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--server", type=Path, required=True)
    parser.add_argument("--cli", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True, help="New or existing output directory")
    parser.add_argument("--launcher-dir", type=Path, help="Directory with the 4 launcher update files")
    parser.add_argument("--version", help="Release version for launcher-checksums.json")
    args = parser.parse_args()
    if bool(args.launcher_dir) != bool(args.version):
        parser.error("--launcher-dir and --version must be provided together.")
    build_bundle(args.server, args.cli, args.output, args.launcher_dir, args.version)


if __name__ == "__main__":
    main()
