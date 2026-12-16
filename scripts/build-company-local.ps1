[CmdletBinding(DefaultParameterSetName = 'Build')]
param(
    [Parameter(ParameterSetName = 'Check', Mandatory)][switch]$CheckOnly,
    [Parameter(ParameterSetName = 'Offline', Mandatory)][string]$PrepareOfflineBundle,
    [string]$OfflineBundle,
    [switch]$OfflineOnly,
    [string]$NuGetConfig,
    [string]$Version,
    [string]$OutputDirectory
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$python = $null
$pythonArguments = @()
foreach ($candidate in @(Get-Command python.exe, py.exe -All -CommandType Application -ErrorAction SilentlyContinue)) {
    if ($candidate.Source -match '\\Microsoft\\WindowsApps\\') { continue }
    $candidateArguments = @()
    if ($candidate.Name -eq 'py.exe') { $candidateArguments = @('-3') }
    $versionProbe = & $candidate.Source @candidateArguments --version 2>$null
    if ($LASTEXITCODE -eq 0 -and $versionProbe -match '^Python 3\.(?:1[0-9]|[2-9][0-9])\.') {
        $python = $candidate
        $pythonArguments = $candidateArguments
        break
    }
}
if (!$python) {
    $sdk = (Get-Content -LiteralPath (Join-Path $repo 'global.json') -Raw | ConvertFrom-Json).sdk.version
    $installedSdk = @()
    if (Get-Command dotnet.exe -CommandType Application -ErrorAction SilentlyContinue) {
        $installedSdk = @(& dotnet.exe --list-sdks 2>$null | Where-Object { $_.StartsWith("$sdk ") })
    }
    $kits = if ($OfflineBundle) { $OfflineBundle } else { Join-Path $env:LOCALAPPDATA 'UE-DT-Launcher/CompanyBuild/offline' }
    $hasSdk = $installedSdk.Count -gt 0 -or (Test-Path -LiteralPath (Join-Path $kits "dotnet-sdk-$sdk-win-x64.zip"))
    $hasGit = [bool](Get-Command git.exe -CommandType Application -ErrorAction SilentlyContinue)
    Write-Host 'PowerShell · 있음 · Windows PowerShell'
    if ($hasSdk) {
        Write-Host ".NET SDK · 있음 · $sdk"
    } else {
        Write-Host ".NET SDK · 없음 · $sdk x64 설치 또는 반입 ZIP을 준비하세요."
    }
    Write-Host 'Python · 없음 · Python 3.10 이상 x64를 현재 사용자용으로 설치하고 PATH에 넣으세요.'
    if ($hasGit) {
        Write-Host 'Git · 있음'
    } else {
        Write-Host 'Git · 없음 · Git for Windows 또는 PortableGit을 PATH에 넣으세요.'
    }
    Write-Host 'ELF 검사 · 미확인 · Python을 준비한 뒤 다시 검사하세요.'
    Write-Host 'NuGet · 미확인 · Python을 준비한 뒤 다시 검사하세요.'
    Write-Host 'SBOM · 미확인 · NuGet 복원 뒤 검사합니다.'
    $missing = 1 + [int](!$hasSdk) + [int](!$hasGit)
    Write-Host "빌드 불가 · 빠진 것 $($missing)개"
    exit 1
}

$arguments = $pythonArguments + @('-X', 'utf8', (Join-Path $repo 'tools/build-company-local.py'))
if ($CheckOnly) { $arguments += '--check-only' }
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
    & $python.Source @arguments
    $buildResult = $LASTEXITCODE
} finally {
    [Console]::OutputEncoding = $priorEncoding
    $env:PSModulePath = $priorModules
}
exit $buildResult
