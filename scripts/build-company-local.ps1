[CmdletBinding(DefaultParameterSetName = 'Build')]
param(
    [Parameter(ParameterSetName = 'Check', Mandatory)][switch]$CheckOnly,
    [Parameter(ParameterSetName = 'Offline', Mandatory)][string]$PrepareOfflineBundle,
    [Parameter(ParameterSetName = 'Build')][switch]$Interactive,
    [string]$OfflineBundle,
    [switch]$OfflineOnly,
    [string]$NuGetConfig,
    [string]$Version,
    [string]$OutputDirectory
)

$ErrorActionPreference = 'Stop'

function Get-PythonRegistryPaths {
    foreach ($hive in 'CurrentUser', 'LocalMachine') {
        foreach ($view in 'Registry64', 'Registry32') {
            $base = [Microsoft.Win32.RegistryKey]::OpenBaseKey($hive, $view)
            try {
                $registered = $base.OpenSubKey('Software\Python')
                if (!$registered) { continue }
                try {
                    foreach ($vendor in $registered.GetSubKeyNames()) {
                        $company = $registered.OpenSubKey($vendor)
                        try {
                            foreach ($tag in $company.GetSubKeyNames()) {
                                $install = $company.OpenSubKey("$tag\InstallPath")
                                if (!$install) { continue }
                                try {
                                    $executable = $install.GetValue('ExecutablePath')
                                    $folder = $install.GetValue('')
                                    if ($executable) { $executable }
                                    elseif ($folder) { Join-Path $folder 'python.exe' }
                                } finally { $install.Dispose() }
                            }
                        } finally { $company.Dispose() }
                    }
                } finally { $registered.Dispose() }
            } finally { $base.Dispose() }
        }
    }
}

function Invoke-ToolProbe {
    param([string]$File, [string]$Arguments)
    $start = [Diagnostics.ProcessStartInfo]::new($File, $Arguments)
    $start.WorkingDirectory = $repo
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.RedirectStandardInput = $true
    $start.EnvironmentVariables['PYTHON_MANAGER_AUTOMATIC_INSTALL'] = 'false'
    $start.EnvironmentVariables['DOTNET_NOLOGO'] = '1'
    $start.EnvironmentVariables['DOTNET_CLI_TELEMETRY_OPTOUT'] = '1'
    $start.EnvironmentVariables['DOTNET_GENERATE_ASPNET_CERTIFICATE'] = 'false'
    $process = $null
    try {
        $process = [Diagnostics.Process]::Start($start)
        $process.StandardInput.Close()
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        if (!$process.WaitForExit(12000)) {
            $process.Kill()
            return [pscustomobject]@{ Code = -1; Output = ''; Error = '' }
        }
        return [pscustomobject]@{ Code = $process.ExitCode; Output = $stdout.Result.Trim(); Error = $stderr.Result.Trim() }
    } catch [ComponentModel.Win32Exception] {
        return [pscustomobject]@{ Code = -1; Output = ''; Error = '' }
    } finally {
        if ($process) { $process.Dispose() }
    }
}

function Find-CompanyTool {
    param([string]$Kind, [string[]]$Paths)
    $excluded = @()
    foreach ($path in $Paths) {
        $launcher = @()
        switch ($Kind) {
            'Python' {
                if ([IO.Path]::GetFileName($path) -ieq 'py.exe') { $launcher = @('-3') }
                $probe = Invoke-ToolProbe $path (($launcher + @('-I -c "import sys,sysconfig; print(sys.version.split()[0],sysconfig.get_platform())"')) -join ' ')
                if ($probe.Code -eq 0 -and $probe.Output -match '^(\d+)\.(\d+)\.\S+ (win\S+)$') {
                    if ($Matches[1] -eq 3 -and [int]$Matches[2] -ge 10 -and $Matches[3] -eq 'win-amd64') {
                        return @{ Path = $path; Launcher = $launcher; Excluded = @() }
                    }
                    $reason = "Python 3.10 이상 x64 필요 ($($probe.Output))"
                } elseif ($path -match '\\Microsoft\\WindowsApps\\' -and
                          ($probe.Error + $probe.Output -match 'Microsoft Store|App execution aliases')) {
                    $reason = 'Microsoft Store 설치용 별칭'
                } else { $reason = 'Python 실행 확인 실패' }
            }
            'SDK' {
                $probe = Invoke-ToolProbe $path '--info'
                if ($probe.Code -eq 0 -and $probe.Output -match '(?m)^\s*RID:\s+win(?:\d+)?-x64\s*$' -and
                    $probe.Output -match "(?m)^\s*$([regex]::Escape($sdkVersion)) \[") {
                    return @{ Path = $path; Launcher = @(); Excluded = @() }
                }
                $reason = "$sdkVersion x64 SDK 확인 실패"
            }
            'Git' {
                $probe = Invoke-ToolProbe $path '--version'
                if ($probe.Code -eq 0 -and $probe.Output -match '^git version \d+\.\d+') {
                    return @{ Path = $path; Launcher = @(); Excluded = @() }
                }
                $reason = 'Git 실행 확인 실패'
            }
        }
        $excluded += "$path ($reason)"
    }
    return @{ Path = ''; Launcher = @(); Excluded = @($excluded | Select-Object -First 3) }
}

function Get-CompanyToolCandidates {
    param(
        [string[]]$Names,
        [string[]]$Folders,
        [string[]]$Executables,
        [string[]]$SavedPaths = @([Environment]::GetEnvironmentVariable('Path', 'User'),
                                [Environment]::GetEnvironmentVariable('Path', 'Machine'))
    )
    $foldersFromPath = foreach ($pathValue in @($env:PATH) + $SavedPaths) {
        foreach ($folder in ($pathValue -split ';')) {
            if ($folder.Trim()) { [Environment]::ExpandEnvironmentVariables($folder.Trim().Trim('"')) }
        }
    }
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $paths = foreach ($folder in @($foldersFromPath) + $Folders) {
        if ($folder -and [IO.Path]::IsPathRooted($folder)) {
            foreach ($name in $Names) { [IO.Path]::Combine($folder, $name) }
        }
    }
    foreach ($path in @($paths) + $Executables) {
        if ($path -and [IO.Path]::IsPathRooted($path) -and $seen.Add($path) -and
            (Test-Path -LiteralPath $path -PathType Leaf -ErrorAction SilentlyContinue)) { $path }
    }
}

function Show-Excluded {
    param($Tool)
    foreach ($item in $Tool.Excluded) { Write-Host "  제외 · $item" }
}

function Install-BuildTool {
    param($Package, [string]$Destination)
    # Keep the download and extraction private, and expose only the complete directory.
    $toolsDirectory = Split-Path -Parent $Destination
    $target = [IO.Path]::GetFullPath($toolsDirectory)
    if ($target.StartsWith($repo.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw '도구는 소스 폴더 밖의 사용자 CompanyBuild 폴더에 준비하세요.'
    }
    foreach ($folder in @($store, $buildHome, $toolsDirectory)) {
        $entry = Get-Item -LiteralPath $folder -Force -ErrorAction SilentlyContinue
        if ($entry -and ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "도구 폴더 경로를 확인하세요 · $folder"
        }
    }
    if (Test-Path -LiteralPath $Destination) {
        throw "기존 도구 폴더를 확인한 뒤 다시 실행하세요 · $Destination"
    }
    [void][IO.Directory]::CreateDirectory($toolsDirectory)
    $temporary = Join-Path $toolsDirectory ('.download-' + [Guid]::NewGuid().ToString('N'))
    $security = [Security.AccessControl.DirectorySecurity]::new()
    $security.SetAccessRuleProtection($true, $false)
    $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User
    $rule = [Security.AccessControl.FileSystemAccessRule]::new(
        $sid, 'FullControl', 'ContainerInherit,ObjectInherit', 'None', 'Allow')
    $security.AddAccessRule($rule)
    [void][IO.Directory]::CreateDirectory($temporary, $security)
    try {
        $download = Join-Path $temporary 'package.zip'
        $priorTls = [Net.ServicePointManager]::SecurityProtocol
        try {
            [Net.ServicePointManager]::SecurityProtocol = $priorTls -bor [Net.SecurityProtocolType]::Tls12
            $ProgressPreference = 'SilentlyContinue'
            Invoke-WebRequest -Uri $Package.url -UseBasicParsing -OutFile $download -TimeoutSec 180
        } catch {
            throw "$($Package.label) 다운로드에 실패했습니다. 원본 접속 또는 반입 묶음을 확인하세요."
        } finally {
            [Net.ServicePointManager]::SecurityProtocol = $priorTls
        }
        if ((Get-Item -LiteralPath $download).Length -ne $Package.bytes -or
            (Get-FileHash -LiteralPath $download -Algorithm $Package.algorithm).Hash -ne $Package.hash) {
            throw "$($Package.label) 다운로드 크기 또는 해시가 다릅니다. 원본을 확인하세요."
        }
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $unpacked = Join-Path $temporary 'unpacked'
        [IO.Compression.ZipFile]::ExtractToDirectory($download, $unpacked)
        if (!(Test-Path -LiteralPath (Join-Path $unpacked $Package.executable) -PathType Leaf)) {
            throw "$($Package.label) 압축 파일에 실행 파일이 없습니다."
        }
        [IO.Directory]::Move($unpacked, $Destination)
    } finally {
        [IO.Directory]::Delete($temporary, $true)
    }
}

$repo = Split-Path -Parent $PSScriptRoot
$store = Join-Path $env:LOCALAPPDATA 'UE-DT-Launcher'
$buildHome = Join-Path $store 'CompanyBuild'
$kits = if ($OfflineBundle) { $OfflineBundle } else { Join-Path $buildHome 'offline' }
$packages = Get-Content -LiteralPath (Join-Path $repo 'packaging/company-build-tools.json') -Raw | ConvertFrom-Json
$sdkVersion = (Get-Content -LiteralPath (Join-Path $repo 'global.json') -Raw | ConvertFrom-Json).sdk.version
$pythonHome = Join-Path $buildHome "tools/python-$($packages.python.version)-win-x64"
$sdkHome = Join-Path $buildHome "tools/dotnet-sdk-$sdkVersion-win-x64"
$sdkArchive = Join-Path $kits "dotnet-sdk-$sdkVersion-win-x64.zip"
$apps = Join-Path $env:LOCALAPPDATA 'Microsoft/WindowsApps'
$pythonFolders = @($apps, $env:SystemRoot)
$pythonFolders += @(Get-ChildItem -LiteralPath $apps -Directory -Filter 'PythonSoftwareFoundation.Python*' -ErrorAction SilentlyContinue |
    Select-Object -ExpandProperty FullName)
foreach ($parent in @((Join-Path $env:LOCALAPPDATA 'Programs/Python'), $env:ProgramFiles, $env:ProgramW6432, "$env:SystemDrive\")) {
    if ($parent) {
        $pythonFolders += @(Get-ChildItem -LiteralPath $parent -Directory -Filter 'Python*' -ErrorAction SilentlyContinue |
            Select-Object -ExpandProperty FullName)
    }
}
$python = Find-CompanyTool Python @(Get-CompanyToolCandidates @('python.exe', 'python3.exe', 'py.exe') $pythonFolders `
    (@(Get-PythonRegistryPaths) + @(Join-Path $pythonHome $packages.python.executable)))
$sdkFolders = @($env:DOTNET_ROOT, $apps, (Join-Path $env:LOCALAPPDATA 'Microsoft/dotnet'))
$gitFolders = @($apps, (Join-Path $env:LOCALAPPDATA 'Programs/Git/cmd'),
                (Join-Path $env:LOCALAPPDATA 'PortableGit/cmd'), (Join-Path $env:USERPROFILE 'PortableGit/cmd'))
foreach ($parent in @($env:ProgramW6432, $env:ProgramFiles)) {
    if ($parent) {
        $sdkFolders += Join-Path $parent 'dotnet'
        $gitFolders += @( (Join-Path $parent 'Git/cmd'), (Join-Path $parent 'PortableGit/cmd') )
    }
}
$sdkRegistration = Get-ItemProperty 'HKLM:\SOFTWARE\dotnet\Setup\InstalledVersions\x64' -Name InstallLocation -ErrorAction SilentlyContinue
if ($sdkRegistration) { $sdkFolders += $sdkRegistration.InstallLocation }
$gitRegistration = Get-ItemProperty 'HKLM:\SOFTWARE\GitForWindows','HKCU:\SOFTWARE\GitForWindows' -Name InstallPath -ErrorAction SilentlyContinue
foreach ($entry in $gitRegistration) { $gitFolders += Join-Path $entry.InstallPath 'cmd' }
$sdk = Find-CompanyTool SDK @(Get-CompanyToolCandidates @('dotnet.exe') $sdkFolders @(Join-Path $sdkHome $packages.sdk.executable))

$gitCheckout = $false
for ($dir = [IO.DirectoryInfo]::new($repo); $dir; $dir = $dir.Parent) {
    if (Test-Path -LiteralPath (Join-Path $dir.FullName '.git')) { $gitCheckout = $true; break }
}
$git = @{ Path = ''; Launcher = @(); Excluded = @() }
if ($gitCheckout) { $git = Find-CompanyTool Git @(Get-CompanyToolCandidates @('git.exe') $gitFolders) }

$missingPackages = @()
if (!$python.Path) { $missingPackages += @{ Package = $packages.python; Home = $pythonHome; Kind = 'Python' } }
if (!$sdk.Path -and !(Test-Path -LiteralPath $sdkArchive -PathType Leaf) -and $sdkVersion -eq $packages.sdk.version) {
    $missingPackages += @{ Package = $packages.sdk; Home = $sdkHome; Kind = 'SDK' }
}
if ($Interactive -and !$OfflineOnly -and !$CheckOnly -and $missingPackages.Count -gt 0 -and
    (!$gitCheckout -or $git.Path)) {
    foreach ($item in $missingPackages) {
        $package = $item.Package
        Write-Host "자동 준비 · $($package.label) $($package.version) x64 · $($package.bytes) 바이트"
        Write-Host "  원본 · $($package.url)"
        Write-Host "  저장 · $($item.Home)"
    }
    Write-Host '이 도구를 내려받아 준비할까요? [y/N]'
    if ([Console]::ReadLine() -match '^(?i:y|yes)$') {
        try {
            foreach ($item in $missingPackages) {
                Install-BuildTool $item.Package $item.Home
                $selected = Find-CompanyTool $item.Kind @(Join-Path $item.Home $item.Package.executable)
                if (!$selected.Path) { throw "$($item.Package.label) 실행을 확인하세요 · $($item.Home)" }
                if ($item.Kind -eq 'Python') { $python = $selected } else { $sdk = $selected }
            }
        } catch {
            Write-Host "자동 준비 중단 · $($_.Exception.Message)"
        }
    }
}

$pythonAction = 'Python 3.10 이상 x64를 준비하세요. 연결이 제한되면 반입 묶음의 Python 설치 파일을 사용하세요.'
$sdkAction = ".NET SDK $sdkVersion x64를 준비하거나 공식 ZIP을 반입 폴더에 두세요 · $kits"
$gitAction = 'Git for Windows 또는 PortableGit을 준비하세요.'
if (!$python.Path) {
    Write-Host 'PowerShell · 있음 · Windows PowerShell 5.1'
    Write-Host "Python · 없음 · $pythonAction"
    Show-Excluded $python
    if ($sdk.Path) {
        Write-Host ".NET SDK · 있음 · $sdkVersion · $($sdk.Path)"
    } elseif (Test-Path -LiteralPath $sdkArchive -PathType Leaf) {
        Write-Host ".NET SDK · 미확인 · 반입 ZIP SHA-512 확인 필요 · $sdkArchive"
    } else {
        Write-Host ".NET SDK · 없음 · $sdkAction"
        Show-Excluded $sdk
    }
    if (!$gitCheckout) {
        Write-Host 'Git · 생략 · 소스 ZIP (커밋 정보는 Python 준비 후 확인)'
    } elseif ($git.Path) {
        Write-Host "Git · 있음 · $($git.Path)"
    } else {
        Write-Host "Git · 없음 · $gitAction"
        Show-Excluded $git
    }
    foreach ($name in 'ELF 검사', 'NuGet', 'SBOM') {
        Write-Host "$name · 미확인 · Python 준비 후 확인"
    }
    Write-Host '빌드 불가 · 먼저 Python을 준비하세요.'
    exit 1
}

$arguments = $python.Launcher + @('-B', '-X', 'utf8', (Join-Path $repo 'tools/build-company-local.py'))
if ($CheckOnly) { $arguments += '--check-only' }
if ($Interactive) { $arguments += '--open-output' }
if ($OfflineOnly) { $arguments += '--offline-only' }
if ($PrepareOfflineBundle) { $arguments += @('--prepare-offline-bundle', $PrepareOfflineBundle) }
if ($OfflineBundle) { $arguments += @('--offline-bundle', $OfflineBundle) }
if ($NuGetConfig) { $arguments += @('--nuget-config', $NuGetConfig) }
if ($Version) { $arguments += @('--version', $Version) }
if ($OutputDirectory) { $arguments += @('--output', $OutputDirectory) }
$priorEncoding = [Console]::OutputEncoding
$priorModules = $env:PSModulePath
try {
    [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
    # A PowerShell 7 parent can pass its module path through Python to Windows PowerShell.
    $nativeModules = Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/Modules'
    $env:PSModulePath = "$nativeModules;$priorModules"
    $env:PYTHON_MANAGER_AUTOMATIC_INSTALL = 'false'
    $env:UEDT_COMPANY_DISCOVERY = '1'
    $env:UEDT_COMPANY_PYTHON = $python.Path
    $env:UEDT_COMPANY_DOTNET = $sdk.Path
    $env:UEDT_COMPANY_GIT = $git.Path
    $env:UEDT_COMPANY_DOTNET_EXCLUDED = $sdk.Excluded -join "`n"
    $env:UEDT_COMPANY_GIT_EXCLUDED = $git.Excluded -join "`n"
    & $python.Path @arguments
    $buildResult = $LASTEXITCODE
} finally {
    [Console]::OutputEncoding = $priorEncoding
    $env:PSModulePath = $priorModules
}
exit $buildResult
