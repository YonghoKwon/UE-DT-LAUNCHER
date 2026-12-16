"""Create a portable launcher payload and sidecar for existing FTP/intake."""

import argparse
import json
from pathlib import Path
import re
import subprocess
import zipfile

from ci_text import configure_console

configure_console()


def write_package(output, general, developer, version, commit, platform, metadata_host):
    output.mkdir()
    archive = output / f"ue-dt-launcher-{version}-{platform}.zip"
    build = version + "+" + commit
    descriptor = dict(version=version, commit=commit, general=build, developer=build)
    with zipfile.ZipFile(archive, "x", zipfile.ZIP_DEFLATED) as package:
        package.write(general, general.name)
        package.write(developer, developer.name)
        package.writestr("launcher-build.json", json.dumps(descriptor))
    subprocess.run([str(metadata_host), "release-metadata", "--zip", str(archive), "--project-id", "ue-dt-launcher",
                    "--display-name", "UE-DT Launcher", "--version", version, "--environment", "prod",
                    "--channel", "stable", "--platform", platform, "--entry-point", general.name,
                    "--executable-paths", developer.name, "--output", str(output / "release.json")],
                   cwd=output, check=True, timeout=30)
    return archive


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--general", required=True, type=Path)
    parser.add_argument("--developer", required=True, type=Path)
    parser.add_argument("--output", required=True, type=Path)
    parser.add_argument("--http-config", type=Path, help="Submit through publish-package using an authorized portable config.")
    args = parser.parse_args()
    general, developer = args.general.resolve(), args.developer.resolve()
    if any((binary.parent / "launcher-update-state").exists() for binary in (general, developer)):
        raise ValueError("Use publication output from a new folder.")

    def build_info(binary):
        return json.loads(subprocess.check_output(
            [str(binary), "--build-info"], cwd=binary.parent, encoding="utf-8", timeout=30))

    primary, secondary = build_info(general), build_info(developer)
    platform = primary["platform"]
    version, separator, commit = primary["version"].partition("+")
    suffix = ".exe" if platform == "windows-x64" else ""
    if (platform not in ("windows-x64", "linux-x64")
            or (general.name, developer.name) != ("UeDtLauncher" + suffix, "UeDtLauncher.Developer" + suffix)
            or (primary["edition"], secondary["edition"]) != ("General", "Developer")
            or secondary["platform"] != platform or secondary["version"] != primary["version"]
            or not separator or not re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+", version)
            or not re.fullmatch(r"[0-9a-f]{40}", commit)):
        raise ValueError("Use matching native General and Developer publishes with a numeric version and full source revision.")

    output = args.output.resolve()
    archive = write_package(output, general, developer, version, commit, platform, general)
    if args.http_config is not None:
        subprocess.run([str(general), "publish-package", "--source", str(archive), "--project-id", "ue-dt-launcher",
                        "--display-name", "UE-DT Launcher", "--version", version, "--environment", "prod",
                        "--channel", "stable", "--platform", platform, "--entry-point", general.name,
                        "--executable-paths", developer.name, "--config", str(args.http_config.resolve())], check=True)


if __name__ == "__main__":
    main()
