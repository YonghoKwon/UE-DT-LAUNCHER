#!/usr/bin/env python3
"""Entry point for the copyable commands in the company rollout guide."""

import hashlib
from contextlib import redirect_stdout
import json
import os
from pathlib import Path
import pwd
import re
import runpy
import shutil
import stat
import subprocess
import sys
import tempfile


def require(condition, reason):
    if not condition:
        raise ValueError(reason)


def digest(path):
    with path.open("rb") as stream:
        checksum = hashlib.sha256()
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            checksum.update(chunk)
    return checksum.hexdigest()


def owned(path, mode, directory=False):
    info = path.lstat()
    kind = stat.S_ISDIR if directory else stat.S_ISREG
    return (kind(info.st_mode) and info.st_uid == os.getuid() and stat.S_IMODE(info.st_mode) == mode
            and (directory or info.st_nlink == 1))


def approved_tools(tool, manifest_hash):
    account = pwd.getpwuid(os.getuid())
    home = Path(account.pw_dir)
    require(os.getuid() == os.geteuid() != 0 and str(home) == os.environ.get("HOME") and home.resolve() == home
            and home.stat().st_uid == os.getuid() and not home.stat().st_mode & 0o022,
            "지정한 비root 계정의 로그인 홈에서 실행하세요.")
    folder = tool.parent
    require(folder.parent == home and owned(folder, 0o700, directory=True), "도구 폴더 소유자와 권한을 확인하세요.")
    manifest = folder / "SHA256SUMS"
    require(owned(manifest, 0o600) and digest(manifest) == manifest_hash, "승인 도구 해시 목록이 다릅니다.")
    expected = {manifest.name}
    for line in manifest.read_text(encoding="ascii").splitlines():
        match = re.fullmatch(r"([a-f0-9]{64})  ([a-zA-Z0-9_.-]+)", line)
        require(match and match[2] not in expected and match[2] not in (".", ".."), "도구 목록을 확인하세요.")
        expected.add(match[2])
        path = folder / match[2]
        require(owned(path, 0o600) and digest(path) == match[1], "승인 도구 파일이 다릅니다 · " + path.name)
    require({entry.name for entry in folder.iterdir()} == expected, "도구 폴더의 파일 목록이 승인본과 다릅니다.")
    return home, account.pw_name


def write_values(home, account, tool, version, sha, previous, expected_account, archive, previous_config):
    values = dict(account=expected_account, version=version, sha256=sha, previousVersion=previous, archive=archive)
    if previous_config:
        values["previousConfig"] = previous_config
    config = runpy.run_path(str(tool / "site_values.py"))
    config["validate_section"]("server", values, config["FIELDS"]["server"])
    require(account == expected_account, "지정한 비root 운영 계정으로 실행하세요.")
    for name in ("archive", "previousConfig"):
        if name in values:
            path = Path(values[name])
            require(path.resolve() == path and path.is_file(), "실제 절대 파일 경로를 확인하세요 · " + name)
    target = home / "uedt-server-values.json"
    fd, temporary = tempfile.mkstemp(prefix=".uedt-server-values.", dir=str(home))
    try:
        with os.fdopen(fd, "w", encoding="utf-8") as stream:
            json.dump({"schemaVersion": 1, "server": values}, stream, ensure_ascii=False)
            stream.flush()
            os.fsync(stream.fileno())
        os.replace(temporary, str(target))
    finally:
        if os.path.exists(temporary):
            os.unlink(temporary)
    print(target)


def stage_launchers(home, inbox, *inputs):
    upload = home / "uedt-upload"
    require(upload.is_dir() and upload.resolve() == upload and upload.stat().st_uid == os.getuid()
            and not upload.stat().st_mode & 0o022,
            "홈의 ~/uedt-upload를 확인하고 서버 번들(ue-dt-server-rhel84.tar.gz)과 .sha256 두 파일을 올리세요.")
    ftp = Path(inbox)
    require(ftp.is_absolute(), "값 세팅 블록의 FTP 절대 경로를 확인하세요.")
    packages = {}
    for value in inputs:
        directory, name, sha = value.split(":")
        require(Path(directory).name == directory and Path(name).name == name
                and directory not in (".", "..") and name not in (".", ".."),
                "승인 반입 파일 이름을 확인하세요.")
        packages.setdefault(ftp / directory, []).append((name, sha))
    missing = [(folder, files) for folder, files in packages.items()
               if not all((folder / name).is_file() and (folder / name).resolve() == folder / name for name, _ in files)]
    if missing:
        instructions = ["아래 폴더가 없으면 만든 뒤 런처 파일을 FTP 바이너리로 올리세요. "
                        "1장 2단계 사본 준비 블록을 다시 실행하세요. "
                        "~/uedt-upload의 파일은 그대로 두세요."]
        for folder, files in missing:
            instructions.extend(("업로드 폴더 · {}/".format(folder),
                                 "파일 2개 · " + ", ".join(name for name, _ in files)))
        raise ValueError("\n".join(instructions))
    for folder, files in packages.items():
        for name, sha in files:
            stage_launcher(folder / name, upload / name, sha)


def stage_launcher(source, target, sha):
    name = source.name
    mismatch = "FTP 파일 해시가 다릅니다 · " + str(source)
    if os.path.lexists(target):
        require(digest(source) == sha, mismatch)
    else:
        with tempfile.NamedTemporaryFile(prefix=".stage.", dir=str(target.parent)) as stream:
            with source.open("rb") as incoming:
                shutil.copyfileobj(incoming, stream)
            stream.flush()
            require(digest(Path(stream.name)) == sha, mismatch)
            try:
                os.link(stream.name, str(target))
            except FileExistsError:
                pass
    info = target.lstat()
    require(stat.S_ISREG(info.st_mode) and info.st_uid == os.getuid() and not info.st_mode & 0o022
            and digest(target) == sha, "기존 파일을 확인하세요 · " + str(target))
    print("{}  {}".format(sha, name))


def initial_setup(home, update, phase, version, sha, log_stream, bundle_manifest, archive=""):
    parent = home / "uedt-bundle"
    bundle = parent / ("release-" + version) / "ue-dt-server-rhel84"
    if phase == "extract":
        source = Path(archive)
        require(source.is_absolute() and source.resolve() == source and source.is_file()
                and source.stat().st_uid == os.getuid(), "운영 계정 소유의 승인 번들 절대 경로를 확인하세요.")
        parent.mkdir(exist_ok=True)
        require(owned(parent, 0o700, directory=True), "홈의 번들 상위 폴더 권한을 확인하세요.")
        bundle.parent.mkdir()
        copied = bundle.parent / "archive.tar.gz"
        shutil.copyfile(str(source), str(copied))
        require(digest(copied) == sha, "승인 번들의 SHA-256이 다릅니다.")
        update["extract"](copied, bundle.parent)
        require(digest(bundle / "SHA256SUMS") == bundle_manifest, "승인 번들의 해시 목록이 다릅니다.")
        update["verify_contents"](bundle)
        shutil.copyfile(str(bundle / "dt-setup.conf.example"), str(bundle / "company-dt-setup.conf"))
        print(bundle / "company-dt-setup.conf")
        return 0
    require(digest(bundle / "SHA256SUMS") == bundle_manifest, "승인 번들의 해시 목록이 다릅니다.")
    update["verify_contents"](bundle, generated=("admin-request.txt",))
    operations = ("check", "install", "admin-request") if phase == "server-setup" else ("verify",)
    for operation in operations:
        result = subprocess.run([str(bundle / "dt-setup.sh"), operation, "--config", "company-dt-setup.conf"],
                                cwd=str(bundle), stdout=log_stream, stderr=subprocess.STDOUT)
        if result.returncode:
            return result.returncode
    return 0


def main():
    os.umask(0o077)
    tool = Path(__file__).absolute()
    folder = tool.parent
    stage, manifest, version, sha, *args = sys.argv[1:]
    try:
        home, account = approved_tools(tool, manifest)
    except (OSError, ValueError):
        reason = "1장 2단계의 승인 도구를 다시 준비하세요."
        share = "전달용 로그를 기록할 수 없습니다."
        try:
            with tempfile.NamedTemporaryFile(prefix="uedt-guide-", suffix=".share.log", mode="w",
                                             encoding="utf-8", delete=False) as stream:
                stream.write(reason + "\n")
                share = stream.name
        except OSError:
            pass
        print("===== 오류 (이 부분을 복사해서 전달) =====\n단계: prepare   종료 코드: 1\n"
              "원인: {}\n로그: {}\n===== 끝 =====".format(reason, share), file=sys.stderr)
        return 1
    report = runpy.run_path(str(folder / "operator_error.py"))["report"]
    if stage in ("preflight", "apply", "verify", "rollback"):
        return subprocess.call([sys.executable, "-I", "-B", str(folder / "update-site.py"), stage,
                                "--site-values", str(home / "uedt-server-values.json"), "--expect", version, sha])
    if stage == "enroll-console":
        command = 'source "$1/operator-error.sh" || exit; _uedt_error_python=$1/operator_error.py; shift; uedt_run enroll-console "$@"'
        return subprocess.call(["env", "-u", "BASH_ENV", "bash", "-c", command, "enroll-console", str(folder),
                                "/dt/publish/dt-current/server-linux-x64/UeDtLauncher.DistributionServer",
                                "console", "--config", "/dt/config/server.json"])
    if stage == "stage-launchers":
        config = runpy.run_path(str(folder / "site_values.py"))
        try:
            values = config["load_site_values"](home / "uedt-server-values.json", ("server",), private=True)["server"]
            require((values["account"], values["version"], values["sha256"]) == (account, version, sha), "값 불일치")
        except ValueError:
            return report("values", 2, reason="값 세팅 블록부터 실행")
    package = stage.startswith("package-")
    label = stage[len("package-"):] if package else stage
    log = None
    try:
        with tempfile.NamedTemporaryFile(prefix="uedt-" + stage + "-", suffix=".log", dir=str(home), delete=False) as stream:
            log = Path(stream.name)
        rc = 0
        if package:
            command = [sys.executable, "-I", "-B", str(folder / "rollout-package.py"), label, *args]
            with log.open("wb") as stream:
                rc = subprocess.call(command, stdout=stream, stderr=subprocess.STDOUT)
        else:
            with log.open("w", encoding="utf-8") as stream, redirect_stdout(stream):
                if stage == "server-values":
                    write_values(home, account, folder, version, sha, *args)
                elif stage == "stage-launchers":
                    stage_launchers(home, *args)
                elif stage in ("extract", "server-setup", "server-verify"):
                    rc = initial_setup(home, runpy.run_path(str(folder / "update-site.py")), stage, version, sha, stream, *args)
                else:
                    raise ValueError("단계 이름을 확인하세요.")
        if rc:
            return report(label, rc if rc > 0 else 128 - rc, log)
    except (Exception, KeyboardInterrupt) as error:
        if stage == "stage-launchers" and log is not None and isinstance(error, ValueError):
            try:
                with log.open("a", encoding="utf-8") as stream:
                    print(str(error), file=stream)
            except OSError:
                pass
        return report(label, 130 if isinstance(error, KeyboardInterrupt) else 1, log, reason=str(error))
    print("OK stage={} log={}".format(label, log))
    return 0


if __name__ == "__main__":
    sys.exit(main())
