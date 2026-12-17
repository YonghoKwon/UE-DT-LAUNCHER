"""Smoke-test the default online build with no WSL command on the Windows PATH."""
import ctypes
import hashlib
from importlib import import_module
from argparse import Namespace
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import re
from unittest.mock import patch

from ci_text import configure_console
from short_rollout_guide import VALUES, split_steps
from company_local_prerequisites import SourceSnapshot

configure_console()
REPO = Path(__file__).resolve().parents[1]


def python_import_fixtures(root):
    runtime = Path(os.environ.get("UEDT_PROBE_REAL_PYTHON", sys.base_prefix))
    fixtures = root / "stdlib"
    zipfile_module = "zipfile" if (runtime / "Lib/zipfile").is_dir() else "zipfile.py"
    for module, missing in (("healthy", ""), ("uuid", "uuid.py"), ("zipfile", zipfile_module),
                            ("ctypes", "ctypes")):
        copy = fixtures / module / "tools/python-fixture/tools"
        copy.mkdir(parents=True)
        for file in runtime.iterdir():
            if file.is_file() and (file.name == "python.exe" or file.suffix.lower() == ".dll"):
                shutil.copyfile(file, copy / file.name)
        for directory in ("Lib", "DLLs"):
            shutil.copytree(runtime / directory, copy / directory,
                            ignore=shutil.ignore_patterns("__pycache__", "site-packages", missing))
        if missing:
            assert (runtime / "Lib" / missing).exists() and not (copy / "Lib" / missing).exists()
            shutil.copytree(copy, fixtures / module / "installed")


def short_path(directory):
    get_short_path = ctypes.WinDLL("kernel32", use_last_error=True).GetShortPathNameW
    get_short_path.argtypes = (ctypes.c_wchar_p, ctypes.c_wchar_p, ctypes.c_uint32)
    get_short_path.restype = ctypes.c_uint32
    buffer = ctypes.create_unicode_buffer(32768)
    length = get_short_path(str(directory), buffer, len(buffer))
    return Path(buffer.value) if 0 < length < len(buffer) else directory


def private_release_paths(local_build, parent):
    values_file = parent / "profile/UE-DT-Launcher/CompanyRollout/site-values.json"
    values = {name: field[1] for name, field in VALUES.items()}
    local_build.save_company_values(values_file, values)
    assert local_build.read_company_values(local_build.outside_repo(values_file), "1.2.5") == (values, False)

    output = local_build.new_output(parent / "company-release")
    names = {"ue-dt-server-rhel84.tar.gz", "ue-dt-server-rhel84.tar.gz.sha256"}
    names.update(f"ue-dt-launcher-1.2.5-{platform}.{extension}"
                 for platform in ("linux-x64", "windows-x64") for extension in ("zip", "release.json"))
    contents = b"synthetic staging path check"
    records = {name: (len(contents), hashlib.sha256(contents).hexdigest()) for name in names}
    with local_build.work_directory(parent, "publish-") as work:
        assets = work / "assets"
        assets.mkdir()
        for name in names:
            (assets / name).write_bytes(contents)
        with patch.object(local_build.payload, "render_guide", return_value=("synthetic staging guide\n", records)):
            local_build.save_release(work, output, assets, "1.2.5", "a" * 40, values)
    assert {item.name for item in (output / "server-upload").iterdir()} == names
    assert (output / "COMPANY-UPDATE-1.2.5.md").read_text(encoding="utf-8") == "synthetic staging guide\n"
    assert "server-upload/" in (output / "READ-ME.txt").read_text(encoding="utf-8")


def values_survive_build_failure(local_build, root):
    store = root / "profile/UE-DT-Launcher"
    values_file = store / "CompanyRollout/site-values.json"
    expected = {name: field[1] for name, field in VALUES.items()}
    missing = next(iter(VALUES))
    saved = {**expected, "Linux 새 PC 계정": "demo-legacy-account"}
    del saved[missing]
    local_build.save_company_values(values_file, saved)
    args = Namespace(version="1.2.5", output=root / "unused-release")
    snapshot = SourceSnapshot(REPO, "a" * 40)
    tools = (None, snapshot)
    with patch.multiple(local_build, STORE=store, SITE_VALUES=values_file), \
            patch.object(local_build, "read_company_value", return_value=expected[missing]) as prompt, \
            patch.object(local_build, "build_payloads", side_effect=ValueError("fixture publish failure")):
        for _ in range(2):
            try:
                local_build.build_release(args, root, tools, "8.0.428")
            except ValueError as error:
                assert str(error) == "fixture publish failure"
            else:
                raise AssertionError("Fixture failure was not reached.")
        prompt.assert_called_once_with(missing)
    assert json.loads(values_file.read_bytes()) == {**expected, "Linux 새 PC 계정": "demo-legacy-account"}
    assert not args.output.exists()


def discover_tools(powershell, root):
    script = r"""
$ErrorActionPreference = 'Stop'
$env:PSModulePath = "$PSHOME\Modules;$env:PSModulePath"
$repo = $env:UEDT_PROBE_REPO
$root = $env:UEDT_PROBE_ROOT
$tokens = $null
$errors = $null
$entry = if ($env:UEDT_PROBE_SCRIPT) { $env:UEDT_PROBE_SCRIPT } else { Join-Path $repo 'scripts/build-company-local.ps1' }
$ast = [Management.Automation.Language.Parser]::ParseFile($entry, [ref]$tokens, [ref]$errors)
if ($errors) { throw ($errors -join '\n') }
foreach ($node in $ast.FindAll({ param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] }, $false)) {
    . ([scriptblock]::Create($node.Extent.Text))
}
$fixture = Join-Path $root 'probe.exe'
Add-Type -OutputAssembly $fixture -OutputType ConsoleApplication -TypeDefinition @'
using System;
using System.IO;
using System.Reflection;
using System.Diagnostics;
using System.Threading;
public static class Probe {
    public static int Main(string[] args) {
        if (args.Length == 1 && args[0] == "hold-pipe") {
            Thread.Sleep(13500);
            return 0;
        }
        if (args.Length == 0 || Environment.GetEnvironmentVariable("PYTHON_MANAGER_AUTOMATIC_INSTALL") != "false")
            return 9;
        string executable = Assembly.GetExecutingAssembly().Location;
        string folder = Path.GetFileName(Path.GetDirectoryName(executable));
        if (File.Exists(Path.Combine(Path.GetDirectoryName(executable), "fail"))) return 1;
        if (Path.GetFileName(executable) == "dotnet.exe") {
            Console.WriteLine(" RID: win-x64\n  8.0.428 [fixture]");
            return 0;
        }
        switch (folder) {
            case "held-pipe":
                using (Process child = Process.Start(new ProcessStartInfo(executable, "hold-pipe") {
                    UseShellExecute = false, CreateNoWindow = true
                })) { }
                break;
            case "PythonBackup":
                File.WriteAllText(Path.Combine(Path.GetDirectoryName(executable), "executed"), "executed");
                break;
            case "fails":
                return 1;
            case "stub":
                Console.Error.WriteLine("Python was not found; run without arguments to install from the Microsoft Store.");
                return 1;
            case "old":
                Console.WriteLine("3.9.13 win-amd64");
                return 0;
            case "x86":
                Console.WriteLine("3.14.7 win32");
                return 0;
            default:
                break;
        }
        Console.WriteLine("3.15.3 win-amd64");
        return 0;
    }
}
'@
$paths = foreach ($relative in 'Microsoft/WindowsApps/stub', 'old', 'x86', 'Microsoft/WindowsApps/saved alias',
             'held-pipe', 'PythonBackup', 'Python315', 'fails') {
    $directory = Join-Path $root $relative
    New-Item -ItemType Directory -Path $directory -Force | Out-Null
    $destination = Join-Path $directory 'python.exe'
    Copy-Item -LiteralPath $fixture -Destination $destination
    $destination
}
$env:PATH = ($paths[0..2] | ForEach-Object { Split-Path -Parent $_ }) -join ';'
$bad = Find-CompanyTool Python $paths[0..2]
if ($bad.Path -or $bad.Excluded.Count -ne 3 -or
    ($bad.Excluded -join ' ') -notmatch 'Microsoft Store' -or
    ($bad.Excluded -join ' ') -notmatch '3\.9\.13' -or
    ($bad.Excluded -join ' ') -notmatch 'win32') { throw ("Bad Python candidates were not classified: " + ($bad.Excluded -join ', ')) }
$good = Find-CompanyTool Python @(Get-CompanyToolCandidates -Names python.exe -SavedPaths @(Split-Path -Parent $paths[3]))
if ($good.Path -ne $paths[3] -or $good.Excluded.Count) { throw 'Stored PATH did not select the working x64 alias.' }
$only = Find-CompanyTool Python @($paths[3])
if ($only.Path -ne $paths[3]) { throw 'A working WindowsApps alias was rejected.' }

$scenario = $env:UEDT_PROBE_SCENARIO
if (!$scenario -or $scenario -eq 'imports') {
    $originalPath = $env:PATH
    $originalAppData = $env:LOCALAPPDATA
    $env:LOCALAPPDATA = Join-Path $root 'probe-profile'
    $healthy = Join-Path $root 'stdlib/healthy/tools/python-fixture/tools/python.exe'
    $failures = @()
    foreach ($module in 'uuid','zipfile','ctypes') {
        $slot = Join-Path $root "stdlib/$module/tools/python-fixture"
        $cached = @(Get-CachedToolPaths $slot 'tools/python.exe')
        $env:PATH = ''
        $selected = Find-CompanyTool Python @(Get-CompanyToolCandidates -Names python.exe -SavedPaths @() -Cached ($cached + $healthy))
        $missing = Find-CompanyTool Python @(Get-CompanyToolCandidates -Names python.exe -SavedPaths @() -Cached $cached)
        $env:PATH = Join-Path $root "stdlib/$module/installed"
        $installed = Find-CompanyTool Python @(Get-CompanyToolCandidates -Names python.exe -SavedPaths @() -Cached @($healthy))
        $noInstalled = Find-CompanyTool Python @(Get-CompanyToolCandidates -Names python.exe -SavedPaths @())
        if ($selected.Path -ne $healthy -or $missing.Path -or $installed.Path -ne $healthy -or $noInstalled.Path) {
            $failures += "$module candidate selected (cached or installed)"
        } elseif ((New-BuildToolDestination $slot) -eq $slot -or !(Test-Path -LiteralPath $cached[0])) {
            $failures += "$module could not be prepared at a separate location"
        } else {
            Write-Output "PASS missing $module in cache and PATH, with and without a healthy fallback."
        }
    }
    if (Test-Path -LiteralPath $env:LOCALAPPDATA) { throw 'Import probe created a profile.' }
    $env:LOCALAPPDATA = $originalAppData
    $env:PATH = $originalPath
    if ($failures) { throw ($failures -join ', ') }
}
if (!$scenario -or $scenario -eq 'pipe') {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $bounded = Find-CompanyTool Python @($paths[4], $paths[3])
    if ($bounded.Path -ne $paths[3] -or $watch.Elapsed.TotalSeconds -gt 20) {
        throw "Probe did not advance after its child held the pipes ($($watch.Elapsed.TotalSeconds)s)."
    }
    Write-Output "PASS inherited output handles were bounded ($($watch.Elapsed.TotalSeconds)s)."
}
if (!$scenario -or $scenario -eq 'candidates') {
    $env:PATH = ''
    if (Get-Command Get-PythonInstallFolders -ErrorAction SilentlyContinue) {
        $folders = @(Get-PythonInstallFolders @($root))
        $candidates = @(Get-CompanyToolCandidates -Names python.exe -SavedPaths @() -Registered @($paths[7]) `
            -Aliases @((Split-Path -Parent $paths[3])) -StandardFolders $folders)
    } else {
        $folders = @(Get-ChildItem -LiteralPath $root -Directory -Filter 'Python*' | Select-Object -ExpandProperty FullName)
        $candidates = @(Get-CompanyToolCandidates -Names python.exe -SavedPaths @() -Folders $folders -Executables @($paths[7]))
    }
    $choice = Find-CompanyTool Python $candidates
    if ($choice.Path -ne $paths[3] -or $candidates[0] -ne $paths[7] -or $paths[5] -in $candidates -or
        (Test-Path -LiteralPath (Join-Path (Split-Path -Parent $paths[5]) 'executed'))) {
        throw 'The Backup executable was probed or the registered/alias priority was wrong.'
    }
    foreach ($incomplete in 'C:foo', '\foo', 'relative') {
        if (Test-AbsoluteToolPath $incomplete) { throw "Accepted incomplete path $incomplete." }
    }
    Write-Output 'PASS registry precedes aliases and standard directories. Backup was never executed.'
}
if (!$scenario -or $scenario -eq 'install') {
    $sdkVersion = '8.0.428'
    $store = Join-Path $root 'fixture-profile'
    $buildHome = Join-Path $store 'CompanyBuild'
    $toolsRoot = Join-Path $buildHome 'tools'
    $pySlot = Join-Path $toolsRoot 'python-test'
    $sdkSlot = Join-Path $toolsRoot 'sdk-test'
    New-Item -ItemType Directory -Path $pySlot,$sdkSlot -Force | Out-Null
    Copy-Item -LiteralPath $fixture -Destination (Join-Path $sdkSlot 'dotnet.exe')
    New-Item -ItemType File -Path (Join-Path $sdkSlot 'fail') | Out-Null
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $pyInput = Join-Path $root 'py-input'
    $sdkInput = Join-Path $root 'sdk-input'
    New-Item -ItemType Directory -Path (Join-Path $pyInput 'tools'), $sdkInput -Force | Out-Null
    Copy-Item -LiteralPath $fixture -Destination (Join-Path $pyInput 'tools/python.exe')
    Copy-Item -LiteralPath $fixture -Destination (Join-Path $sdkInput 'dotnet.exe')
    $script:archives = @{}
    $script:downloads = @()
    function New-TestPackage($label, $executable, $inputDirectory) {
        $archive = Join-Path $root "$label.zip"
        [IO.Compression.ZipFile]::CreateFromDirectory($inputDirectory, $archive)
        $script:archives[$label] = $archive
        return @{ label = $label; executable = $executable; url = $label; algorithm = 'SHA256'
                  bytes = (Get-Item -LiteralPath $archive).Length; hash = (Get-FileHash -LiteralPath $archive).Hash }
    }
    function Invoke-WebRequest {
        param($Uri, [switch]$UseBasicParsing, $OutFile, $TimeoutSec)
        $script:downloads += $Uri
        if ($Uri -eq 'SDK' -and @($script:downloads | Where-Object { $_ -eq 'SDK' }).Count -eq 1) {
            throw 'Fixture blocked SDK download'
        }
        Copy-Item -LiteralPath $script:archives[$Uri] -Destination $OutFile
    }
    $pyPackage = New-TestPackage Python 'tools/python.exe' $pyInput
    $sdkPackage = New-TestPackage SDK 'dotnet.exe' $sdkInput
    $pyDestination = if (Get-Command New-BuildToolDestination -ErrorAction SilentlyContinue) {
        New-BuildToolDestination $pySlot
    } else { $pySlot }
    $null = Install-BuildTool $pyPackage $pyDestination
    $sdkDestination = New-BuildToolDestination $sdkSlot
    try {
        $null = Install-BuildTool $sdkPackage $sdkDestination
        throw 'The fixture SDK download should fail on its first attempt.'
    } catch {
        if ($script:downloads[-1] -ne 'SDK' -or (Test-Path -LiteralPath $sdkDestination)) { throw }
    }
    $reused = Find-CompanyTool Python @(Get-CachedToolPaths $pySlot $pyPackage.executable)
    if ($reused.Path -ne (Join-Path $pyDestination $pyPackage.executable)) { throw 'Prepared Python was not reused.' }
    $sdkDestination = New-BuildToolDestination $sdkSlot
    $null = Install-BuildTool $sdkPackage $sdkDestination
    $repaired = Find-CompanyTool SDK @(Get-CachedToolPaths $sdkSlot $sdkPackage.executable)
    if ($repaired.Path -ne (Join-Path $sdkDestination $sdkPackage.executable) -or
        ($script:downloads -join ' ') -ne 'Python SDK SDK' -or
        !(Test-Path -LiteralPath $pySlot -PathType Container) -or
        !(Test-Path -LiteralPath (Join-Path $sdkSlot 'fail'))) {
        throw 'Tool repair did not preserve the two old slots or redownloaded the working Python.'
    }
    Write-Output 'PASS empty Python slot, failing SDK slot, partial preparation and retry.'
}
$storeStub = Join-Path $env:LOCALAPPDATA 'Microsoft/WindowsApps/Microsoft.DesktopAppInstaller_8wekyb3d8bbwe/python.exe'
if (Test-Path -LiteralPath $storeStub -PathType Leaf) {
    $result = Find-CompanyTool Python @($storeStub)
    if ($result.Path -or !$result.Excluded.Count) { throw 'The App Installer stub was accepted.' }
    Write-Output 'PASS Windows App Installer Python stub rejected with probe arguments.'
}
Write-Output 'PASS Python alias, saved PATH, multiple versions, x86, and spaced Unicode fixture paths.'
"""
    file = root / "discover.ps1"
    file.write_text(script, encoding="utf-8-sig")
    if os.environ.get("UEDT_PROBE_SCENARIO") in (None, "imports"):
        python_import_fixtures(root)
    subprocess.run([powershell, "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", file], check=True,
                   env={**os.environ, "UEDT_PROBE_REPO": str(REPO), "UEDT_PROBE_ROOT": str(root)})


def work_directory_permissions():
    local_build = import_module("build-company-local")
    powershell = Path(os.environ["SystemRoot"]) / "System32/WindowsPowerShell/v1.0/powershell.exe"
    check = r"""
    $ErrorActionPreference = 'Stop'
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $sid = $identity.User.Value
    $trusted = @($sid, 'S-1-5-18', 'S-1-5-32-544')
    $read = [Security.AccessControl.FileSystemRights]::Read
    foreach ($path in @($env:UE_DT_WORK_ROOT, $env:UE_DT_BUILD_ASSETS)) {
        $acl = (Get-Item -LiteralPath $path).GetAccessControl()
        $rules = @($acl.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier]))
        if ($rules | Where-Object { $_.IdentityReference.Value -notin $trusted -or $_.AccessControlType -ne 'Allow' }) {
            throw 'The company build folder ACL contains an unexpected principal or rule.'
        }
        if (!($rules | Where-Object { $_.IdentityReference.Value -eq $sid -and ($_.FileSystemRights -band $read) -eq $read })) {
            throw 'SBOM requires a read ACE for the build account SID.'
        }
    }
    $principal = [Security.Principal.WindowsPrincipal]::new($identity)
    $admin = $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    Write-Output ('Company build folder ACL verified (administrator token: ' + $admin + ')')
    """
    with tempfile.TemporaryDirectory(prefix="회사 빌드 ACL ", ignore_cleanup_errors=True) as directory:
        long_directory = Path(directory).resolve(strict=True)
        alias = short_path(long_directory)
        for parent in dict.fromkeys((Path(directory), alias)):
            with local_build.work_directory(parent, "rehearsal-") as work:
                assert work == work.resolve(strict=True)
                assets = work / "assets"
                assets.mkdir()
                subprocess.run([str(powershell), "-NoProfile", "-NonInteractive", "-Command", check], check=True,
                               env={**os.environ, "UE_DT_WORK_ROOT": str(work), "UE_DT_BUILD_ASSETS": str(assets)})
        if alias == long_directory:
            print("SKIP 8.3 path regression: the fixture directory has no short name on this volume.")
        else:
            assert alias.resolve(strict=True) == long_directory
            private_release_paths(local_build, alias)
            print("PASS 8.3 work, saved values, and release staging paths.")
        values_survive_build_failure(local_build, long_directory)
        print("PASS validated company values and legacy keys survived two build failures.")
        discover_tools(powershell, long_directory)


def main():
    if os.name != "nt":
        raise SystemExit("This proof runs on Windows.")
    work_directory_permissions()
    unsupported = subprocess.run([sys.executable, REPO / "tools/build-company-local.py", "--version", "1.2.3"],
                                 stdin=subprocess.DEVNULL, capture_output=True, encoding="utf-8", timeout=30)
    assert unsupported.returncode == 1 and "1.2.4 이상" in unsupported.stderr, unsupported
    if sys.argv[1:] == ["--acl-only"]:
        return
    system = Path(os.environ["SystemRoot"])
    python = Path(sys.executable).parent
    git = Path(shutil.which("git.exe")).parent
    sdk = Path(shutil.which("dotnet.exe")).parent
    path = os.pathsep.join(map(str, (sdk, python, python / "Scripts", git, system)))
    assert shutil.which("wsl.exe", path=path) is None
    with tempfile.TemporaryDirectory(prefix="uedt-ci-synthetic-account-183-", ignore_cleanup_errors=True) as directory:
        root = Path(directory)
        appdata = root / "profile"
        values_file = appdata / "UE-DT-Launcher/CompanyRollout/site-values.json"
        values_file.parent.mkdir(parents=True)
        values = {name: field[1] for name, field in VALUES.items()}
        values.update({
            "Linux 설정 파일": "/home/demoops/demo-company-long-path/client-fleet/rollout-cohort/config/demo-existing-pc.json",
            "Linux 새 PC 이름": "demo-client-integration-long-hostname-for-company-rollout-01",
        })
        values_file.write_text(json.dumps(values, ensure_ascii=False), encoding="utf-8")
        temp_path, profile_path, repo_path = (short_path(item.resolve(strict=True)) for item in (root, appdata, REPO))
        print(f"8.3 smoke inputs: TEMP={temp_path != root.resolve()}, "
              f"LOCALAPPDATA={profile_path != appdata.resolve()}, checkout={repo_path != REPO}")
        env = {**os.environ, "PATH": path, "LOCALAPPDATA": str(profile_path), "TEMP": str(temp_path), "TMP": str(temp_path)}
        commit = subprocess.check_output([git / "git.exe", "rev-parse", "HEAD"], cwd=REPO, encoding="ascii").strip()
        result = subprocess.run([system / "System32/cmd.exe", "/d", "/c", r".\Build-Company.cmd"],
                                cwd=repo_path, env=env, input=b"\r\n\r\n\r\n", stdout=subprocess.PIPE,
                                stderr=subprocess.STDOUT, timeout=20 * 60)
        output = result.stdout.decode("utf-8", errors="replace")
        print(output)
        result.check_returncode()
        assert "NuGet · 있음 · 온라인" in output
        releases = sorted((appdata / "UE-DT-Launcher/CompanyBuild").glob("release-*"))
        release, = releases
        version = (REPO / "packaging/company-local-version.txt").read_text(encoding="ascii").strip()
        guide = (release / f"COMPANY-UPDATE-{version}.md").read_text(encoding="utf-8")
        upload = release / "server-upload"
        expected = {"ue-dt-server-rhel84.tar.gz", "ue-dt-server-rhel84.tar.gz.sha256"}
        expected.update(f"ue-dt-launcher-{version}-{platform}.{extension}"
                        for platform in ("linux-x64", "windows-x64") for extension in ("zip", "release.json"))
        assert {file.name for file in upload.iterdir()} == expected
        assert "회사 로컬 빌드" in guide and "github.com" not in guide.lower()
        linux = guide.split("## 4.", 1)[1].split("## 5.", 1)[0]
        files_step = dict(split_steps(linux))["3/8 파일 두 개 받기"]
        assert "[설치 파일](install/) 폴더에 있는 `launcher-linux-x64.zip`" in files_step
        assert "[설치 파일](install/) 폴더에 있는 `launcher-win-x64.zip`" in guide
        build = json.loads((release / "install/BUILD-INFO.json").read_bytes())
        assert build["version"] == version and build["sourceCommit"] == commit
        assert build["sourceKind"] == "git" and "sourceContentSha256" not in build
        assert (release / "READ-ME.txt").is_file()
        records = {}
        for line in (release / "SHA256SUMS.txt").read_text(encoding="ascii").splitlines():
            digest, name = line.split("  ", 1)
            with (release / name).open("rb") as stream:
                assert hashlib.file_digest(stream, "sha256").hexdigest() == digest
            records[name] = digest
        assert all(f"server-upload/{name}" in records for name in expected)
        assert records["server-upload/ue-dt-server-rhel84.tar.gz"] in guide
        scanner = import_module("release-paths")
        for folder in (upload, release / "install"):
            scanner.verify_assets(folder, (root.name, "uedt-ci-synthetic-account-183-"))
        if os.environ.get("GITHUB_ACTIONS") == "true":
            # The handoff contains only synthetic binaries and the two value-free update commands.
            evidence = Path(os.environ["RUNNER_TEMP"]) / "company-local-proof"
            shutil.copytree(upload, evidence / "server-upload")
            shutil.copyfile(release / "install/BUILD-INFO.json", evidence / "BUILD-INFO.json")
            server, = re.findall(r"^uedt-server update --code [0-9a-f]{16}$", guide, re.M)
            linux, = re.findall(r"^uedt-linux update$", guide, re.M)
            (evidence / "update-blocks.json").write_text(
                json.dumps({"server": server + "\n", "linux": linux + "\n"}), encoding="utf-8")
    print("PASS the default Windows company build produced the six upload files and local rollout guide.")


if __name__ == "__main__":
    main()
