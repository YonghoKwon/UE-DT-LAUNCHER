"""Targeted safety contracts for the company release tooling."""
from importlib import import_module
import io
import json
from pathlib import Path
import struct
import subprocess
import tarfile
import tempfile
from unittest.mock import patch
import zipfile
import zlib

from ci_text import configure_console
from company_local_payload import check_guide_inputs, guide
from company_local_prerequisites import RestoreError, restore_step, run_build_step, snapshot_source

local = import_module("build-company-local")
scanner = import_module("release-paths")
configure_console()


def paths_and_company_values(work):
    outside = work / "회사 작업 폴더"
    assert local.new_output(outside) == outside.resolve()
    for index, link in enumerate((False, True)):
        repo = work / f"other-checkout-{index}"
        repo.mkdir()
        if link:
            (repo / ".git").write_text("gitdir: elsewhere\n", encoding="ascii")
        else:
            (repo / ".git").mkdir()
        for path in (repo / "absent/nested/subdirectory", repo / "site-values.json"):
            try:
                local.outside_repo(path)
            except ValueError as error:
                assert "Git 작업 트리" in str(error)
            else:
                raise AssertionError("A checkout allowed company data.")
    short = guide.short_rollout_guide
    values = {name: fields[1] for name, fields in short.VALUES.items()}
    source = guide.REPO
    check_guide_inputs(source, "1.2.5", "a"*40, values)
    for version, count in (("1.2.4", 10), ("1.2.5", 4)):
        local.validate_local_version(version)
        required = {name: definition[1] for name, definition in short.company_value_fields(version).items()}
        assert len(required) == count
        with patch.object(local, "read_company_value", side_effect=required.__getitem__) as prompt:
            entered, changed = local.read_company_values(work / "missing.json", version)
        assert entered == required and changed
        assert [call.args[0] for call in prompt.call_args_list] == list(required)
        check_guide_inputs(source, version, "a"*40, entered)
    legacy = {name: fields[1] for name, fields in short.LEGACY_VALUES.items()}
    legacy.update({
        "Linux 런처 폴더": "/dt/production/streaming/launcher",
        "Linux 설정 파일": "/home/demoops/demo-company-long-path/client-fleet/rollout-cohort/config/demo-existing-pc.json",
        "Linux 새 PC 이름": "demo-client-integration-long-hostname-for-company-rollout-01",
    })
    saved = work.resolve() / "site-values.json"
    saved.write_text(json.dumps(legacy), encoding="utf-8")
    with patch("sys.stdin.isatty", return_value=True), patch.object(local, "read_company_value", side_effect=AssertionError):
        loaded, changed = local.read_company_values(saved, "1.2.5")
        assert {name: loaded[name] for name in short.VALUES} == values and not changed
        assert not local.validate_company_inputs(source, "1.2.5", "a"*40, loaded, changed)
    assert json.loads(saved.read_text(encoding="utf-8")) == legacy
    legacy["공용 PC 폴더"] = "D:\\" + "\\".join(["회사 자료 폴더"] * 14) + "\\Launcher"
    check_guide_inputs(source, "1.2.5", "a"*40, legacy)
    incomplete = dict(legacy)
    missing = next(iter(values))
    del incomplete[missing]
    saved.write_text(json.dumps(incomplete), encoding="utf-8")
    with patch.object(local, "read_company_value", return_value=legacy[missing]) as prompt:
        updated, changed = local.read_company_values(saved, "1.2.5")
    prompt.assert_called_once_with(missing)
    assert changed and updated == legacy
    local.save_company_values(saved, updated)
    assert json.loads(saved.read_text(encoding="utf-8")) == legacy


def zip_source_snapshot(work):
    repo = work / "회사 소스 ZIP"
    repo.mkdir()
    marker = repo / ".source-commit"
    payload = repo / "sample.txt"
    payload.write_bytes(b"first input")
    marker.write_bytes(b"$Format:%H$\n")
    try:
        snapshot_source(repo, None, work / "unknown")
    except ValueError as error:
        assert "소스 ZIP 커밋 정보가 없습니다" in str(error)
    else:
        raise AssertionError("An unexpanded archive marker was accepted.")
    marker.write_bytes(b"eb" * 20 + b"\n")
    first = snapshot_source(repo, None, work / "first")
    same = snapshot_source(repo, None, work / "same")
    payload.write_bytes(b"changed input")
    edited = snapshot_source(repo, None, work / "edited")
    assert first.kind == edited.kind == "source-zip"
    assert first.commit == edited.commit == "eb" * 20
    assert first.content_sha256 == same.content_sha256 != edited.content_sha256
    assert (first.path / payload.name).read_bytes() == b"first input"


def restore_diagnostics():
    samples = (
        ("error NU1301: Unable to load the service index.", False, False),
        ("오류 NU1301: 서비스 인덱스를 읽을 수 없습니다.", False, False),
        ("error NU1301: Unable to load the service index.\nerror NU1301:   No such host is known.",
         True, False),
        ("error NU1301: Connection refused.\nerror NU1301: A different index failed.", False, False),
        ("error NU1301: connection was refused", True, False),
        ("error NU1301: The connection timed out", True, False),
        ("오류 NU1301: 연결 시간이 초과되었습니다.", True, False),
        ("오류 NU1301: 원격 인증서가 유효하지 않습니다.", False, True),
        ("오류 NU1301: 인증에 실패했습니다.", False, True),
        ("error NU1301: Response status code 401 (Unauthorized)", False, True),
        ("error NU1301: 407 Proxy Authentication Required", False, True),
        ("error NU3028: A package signature fails trust validation", False, True),
    )
    for message, disconnected, trust in samples:
        error = RestoreError("시험", message)
        assert (error.unavailable, error.trust) == (disconnected, trust), message

    secret = "https://synthetic-user:synthetic-secret@feeds.example.test/index.json"
    settings = "D:/synthetic/private/NuGet.Config"
    raw = f"error NU1301: 407 Proxy Authentication Required {secret} {settings}"
    for result in (subprocess.CompletedProcess([], 1, raw, ""),
                   subprocess.TimeoutExpired([], 150, output=raw.encode("utf-8"))):
        with patch("company_local_prerequisites.subprocess.run") as run:
            if isinstance(result, subprocess.TimeoutExpired):
                run.side_effect = result
            else:
                run.return_value = result
            try:
                restore_step("dotnet", ["restore"], Path("."), {}, "시험 복원", settings)
            except RestoreError as error:
                assert error.trust and not error.unavailable
                assert secret not in str(error) and settings not in str(error)
            else:
                raise AssertionError("Restore accepted an auth error.")
    with patch("company_local_prerequisites.subprocess.run",
               return_value=subprocess.CompletedProcess([], 1, raw, "")):
        try:
            run_build_step(["dotnet", "publish"], Path("."), {}, "시험 게시")
        except ValueError as error:
            assert "NU1301" in str(error) and secret not in str(error) and settings not in str(error)
        else:
            raise AssertionError("Publish accepted an auth error.")


def build_failure_guidance(work):
    source = work / "src"
    source.mkdir()
    compiler_file = source / "Launcher.cs"
    compiler_file.write_text("class Launcher {}", encoding="utf-8")
    private = "https://user:private-token@feeds.example.test/index.json D:/private/NuGet.Config company-site-value"
    cases = (
        ("error MSB3021: There is not enough space on the disk.", "디스크 공간 부족", "D:"),
        ("error MSB3021: The process cannot access the file because it is being used by another process.",
         "파일 사용 중", "편집기"),
        ("디스크 공간이 부족합니다.", "디스크 공간 부족", "D:"),
        ("error MSB3021: [WinError 112]", "디스크 공간 부족", "D:"),
        ("error MSB3021: HRESULT 0x80070020", "파일 사용 중", "편집기"),
        ("error MSB3021: 다른 프로세스가 파일을 사용 중입니다.", "파일 사용 중", "편집기"),
        ("error MSB3021: [WinError 5]", "권한 부족", "쓰기 권한"),
        ("Access is denied.", "권한 부족", "쓰기 권한"),
        (f'{work}/probe.proj(4,5): error MSB3021: Unable to copy file "source.txt" to '
         f'"{private}". Access to the path \'{private}\' is denied.', "권한 부족", "쓰기 권한"),
        (f'{work}/probe.proj(4,5): error MSB3021: "source.txt" 파일을 "{private}"(으)로 복사할 수 없습니다. '
         f"'{private}' 경로에 대한 액세스가 거부되었습니다.", "권한 부족", "쓰기 권한"),
        (f'{work}/probe.proj(4,5): error MSB3021: Unable to copy file "source.txt" to '
         f'"{private}". The process cannot access the file \'{private}\' because it is being used by another process.',
         "파일 사용 중", "편집기"),
        (f'{work}/probe.proj(4,5): error MSB3021: Unable to copy file "source.txt" to '
         f'"{private}". There is not enough space on the disk. : \'{private}\'',
         "디스크 공간 부족", "D:"),
        (f"{compiler_file}(12,8): error CS1002: ; expected", "C# 컴파일 오류", "src/Launcher.cs:12 · CS1002"),
        ("error NETSDK1047: synthetic failure", "종료 코드 1", "NETSDK1047"),
    )
    for diagnostic, reason, action in cases:
        result = subprocess.CompletedProcess([], 1, "", f"{diagnostic} {private}")
        with patch("company_local_prerequisites.subprocess.run", return_value=result):
            try:
                run_build_step(["dotnet", "publish"], work, {"TEMP": "D:/scratch"}, "server 게시")
            except ValueError as error:
                message = str(error)
                assert reason in message and action in message, message
                assert len(message.splitlines()) <= 3, message
                assert all(value not in message for value in private.split()), message
                assert str(work) not in message, message
            else:
                raise AssertionError("Publish accepted a failure.")


def nested_archive():
    marker = b"C:\\Users\\synthetic-account-183\\source\\obj\\UeDtLauncher.pdb"
    clear = b"RSDS" + bytes(20) + marker + b"\0"
    encoded = zlib.compressobj(wbits=-zlib.MAX_WBITS)
    compressed = encoded.compress(clear) + encoded.flush()
    def net_string(text):
        return bytes([len(text)]) + text

    header = b"MZ" + bytes(6)
    position = len(header) + 8 + len(scanner.BUNDLE_SIGNATURE)
    bundle = (header + struct.pack("<q", position + len(compressed)) + scanner.BUNDLE_SIGNATURE + compressed +
              struct.pack("<IIi", 6, 0, 1) + net_string(b"fixture") + bytes(40) +
              struct.pack("<qqqB", position, len(clear), len(compressed), 1) + net_string(b"app.dll"))
    assert marker not in bundle
    zipped = io.BytesIO()
    with zipfile.ZipFile(zipped, "w", zipfile.ZIP_DEFLATED) as archive:
        archive.writestr("UeDtLauncher.exe", bundle)
    outer = io.BytesIO()
    with tarfile.TarFile.gzopen(None, mode="w", fileobj=outer) as archive:
        member = tarfile.TarInfo("nested.zip")
        member.size = len(zipped.getvalue())
        archive.addfile(member, io.BytesIO(zipped.getvalue()))
    kinds = set(scanner.findings(outer.getvalue(), scanner.encoded_paths("synthetic-account-183"), historical=True))
    assert {"build directory or marker", "absolute CodeView debug path",
            "absolute product build path", "user directory component"} <= kinds


if __name__ == "__main__":
    with tempfile.TemporaryDirectory(prefix="uedt-company-contracts-") as temp:
        paths_and_company_values(Path(temp))
        zip_source_snapshot(Path(temp))
        build_failure_guidance(Path(temp))
    restore_diagnostics()
    nested_archive()
    print("PASS company Git boundaries, guide lengths, sanitized NuGet errors and nested path scanning")
