"""Windows packaging checks for the company-local release path."""
from importlib import import_module
from pathlib import Path, PurePosixPath
import re
import subprocess
import tarfile

checksums = import_module("write-release-checksums")
bundle_builder = import_module("build-dt-setup-bundle")
package_release = import_module("package-company-release")
launcher_update = import_module("package-launcher-update")
guide = import_module("render-company-rollout")


def elf_audit(stage):
    from elftools.elf.elffile import ELFFile

    count = 0
    maximum = (0,)
    for directory in ("server-linux-x64", "linux-x64"):
        for path in sorted((stage / directory).rglob("*")):
            if "sqlite" in path.name.lower():
                raise ValueError(f"Unexpected SQLite entry: {path}")
            if not path.is_file():
                continue
            with path.open("rb") as stream:
                if stream.read(4) != b"\x7fELF":
                    continue
                stream.seek(0)
                elf = ELFFile(stream)
                if elf["e_machine"] != "EM_X86_64" or elf.elfclass != 64 or not elf.little_endian:
                    raise ValueError(f"Expected x86-64 ELF: {path}")
                count += 1
                needs = elf.get_section_by_name(".gnu.version_r")
                for segment in elf.iter_segments(type="PT_DYNAMIC"):
                    if needs is None and any(segment.iter_tags("DT_VERNEED")):
                        raise ValueError(f"ELF version needs have no section: {path}")
                if needs is not None:
                    for _, versions in needs.iter_versions():
                        for symbol in versions:
                            if re.fullmatch(r"GLIBC_[0-9]+(?:\.[0-9]+)+", symbol.name):
                                maximum = max(maximum, tuple(map(int, symbol.name[6:].split("."))))
                if maximum > (2, 28):
                    raise ValueError(f"GLIBC exceeds 2.28: {path} ({'.'.join(map(str, maximum))})")
    if not count or len(maximum) != 2 or maximum[0] != 2:
        raise ValueError("Expected at least one x86-64 ELF and GLIBC version requirement.")
    return f"linux-x64 ELF={count} maxGLIBC={maximum[0]}.{maximum[1]}\n"


def audit_bundle(archive, _scratch):
    with tarfile.open(archive, "r:gz") as package:
        files, directories = {}, set()
        for member in package:
            parts = PurePosixPath(member.name).parts
            if (not parts or parts[0] != "ue-dt-server-rhel84" or
                    not bundle_builder.valid_name(PurePosixPath(member.name)) or
                    "/".join(parts) != member.name or ".." in parts or
                    (member.uid, member.gid, member.uname, member.gname) != (0, 0, "root", "root")):
                raise ValueError(f"Unexpected server bundle member: {member.name}")
            name = "/".join(parts[1:])
            if name in files or name in directories:
                raise ValueError(f"Duplicate server bundle member: {member.name}")
            if member.isdir() and member.mode == 0o755:
                directories.add(name)
            elif member.isfile() and name and member.mode in (0o644, 0o755):
                files[name] = member
            else:
                raise ValueError(f"Invalid server bundle member mode: {member.name}")
        for name in ("dt-setup.sh", "tools/uedt-server", "linux-x64/UeDtLauncher",
                     "server-linux-x64/UeDtLauncher.DistributionServer"):
            if files[name].mode != 0o755:
                raise ValueError(f"Server bundle executable mode missing: {name}")
        with package.extractfile(files.pop("SHA256SUMS")) as stream:
            lines = stream.read().decode("ascii").splitlines()
        recorded = {}
        for line in lines:
            match = re.fullmatch(r"([a-f0-9]{64})  (.+)", line)
            if match is None or match[2] in recorded:
                raise ValueError("Invalid server SHA256SUMS manifest.")
            recorded[match[2]] = match[1]
        if files.keys() != recorded.keys():
            raise ValueError("Server bundle inventory differs from SHA256SUMS.")
        for name, member in files.items():
            with package.extractfile(member) as stream:
                if checksums.digest_stream(stream) != recorded[name]:
                    raise ValueError(f"Server bundle checksum mismatch: {name}")
        with package.extractfile(files["ABI.txt"]) as stream:
            abi = stream.read().decode("ascii").strip()
    match = re.fullmatch(r"linux-x64 ELF=[1-9][0-9]* maxGLIBC=2\.([0-9]+)", abi)
    if not match or int(match[1]) > 28:
        raise ValueError("Invalid server bundle ABI summary.")
    return abi


def verify_identity(dotnet, reader, publish, version, commit):
    for target, name in (("linux", "UeDtLauncher"), ("linux-developer", "UeDtLauncher.Developer"),
                         ("cli", "UeDtLauncher"), ("server", "UeDtLauncher.DistributionServer")):
        executable = publish / target / name
        single_file = target.startswith("linux")
        with executable.open("rb") as stream:
            if stream.read(4) != b"\x7fELF":
                raise ValueError(f"Expected Linux apphost: {executable}")
        identity = version + ("+" if single_file else "-unsigned-dev+") + commit
        payload = executable if single_file else executable.with_name(name + ".dll")
        subprocess.run([dotnet, reader, "bundle" if single_file else "assembly", payload, name, identity],
                       check=True, timeout=60)
    for target, file in (("windows", "UeDtLauncher.exe"),
                         ("windows-developer", "UeDtLauncher.Developer.exe")):
        executable = publish / target / file
        with executable.open("rb") as stream:
            header = stream.read(64)
            if len(header) != 64 or header[:2] != b"MZ":
                raise ValueError(f"Expected Windows PE apphost: {file}")
            stream.seek(int.from_bytes(header[60:64], "little"))
            if stream.read(6) != b"PE\0\0\x64\x86":
                raise ValueError(f"Expected Windows x86-64 apphost: {file}")
        subprocess.run([dotnet, reader, "bundle", executable, executable.stem, version + "+" + commit],
                       check=True, timeout=60)


def assemble(stage, version, commit, sdk, dotnet, reader):
    assets = stage / "assets"
    publish = stage / "publish"
    for platform, general, developer in (
            ("windows-x64", "windows/UeDtLauncher.exe", "windows-developer/UeDtLauncher.Developer.exe"),
            ("linux-x64", "linux/UeDtLauncher", "linux-developer/UeDtLauncher.Developer")):
        update = stage / platform
        archive = launcher_update.write_package(update, publish / general, publish / developer,
                                               version, commit, platform)
        subprocess.run([dotnet, reader, "sidecar", archive, update / "release.json", platform, version,
                        Path(general).name, Path(developer).name], check=True, timeout=120)
        archive.rename(assets / archive.name)
        (update / "release.json").rename(assets / (archive.stem + ".release.json"))
    bundle_builder.build_bundle(publish / "server", publish / "cli", assets, assets, version,
                                windows_audit=elf_audit)
    package_release.package_release(stage, version, commit, sdk, bundle_audit=audit_bundle)


def render_guide(assets, version, commit, values):
    records = guide.inventory(assets, version, commit)
    details = {}
    guide.server_tool_hashes(assets / guide.SERVER, short=True, help_details=details)
    details["uedt-linux"] = guide.short_rollout_guide.check_cli_help(
        "uedt-linux", (guide.REPO / "scripts/uedt-linux").read_bytes(), "cmd_help")
    guide.linux_setup_inventory(assets / "launcher-linux-x64.zip")
    general_hash = guide.general_update_exe_sha256(assets, version, records) if version == "1.2.4" else None
    document = guide.short_rollout_guide.render(guide.REPO, version, "", commit, records, values, details,
                                              general_exe_sha256=general_hash, local=True)
    guide.check_guide(document, records, details, local=True)
    return document, records
