[CmdletBinding()]
param(
    # 이 PC에 맞게 바꿀 값. 저장소 밖의 새 출력 디렉터리와 WSL 배포판 이름을 지정합니다.
    [Parameter(Mandatory)][ValidatePattern('^1\.1\.(0|[1-9][0-9]*)$')][string]$Version,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string]$WslDistribution = 'Ubuntu'
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
$parent = Split-Path -Parent $output
if (Test-Path -LiteralPath $output) { throw 'OutputDirectory already exists. Choose a new directory.' }
if (-not (Test-Path -LiteralPath $parent -PathType Container)) { throw 'Create the output parent directory first.' }
$staging = Join-Path $parent ('.uedt-release-' + [guid]::NewGuid().ToString('N'))

function Invoke-ReleaseTool([string]$Tool, [string[]]$Arguments) {
    & $Tool @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Tool failed with exit code $LASTEXITCODE." }
}

function Get-WslPath([string]$Path) {
    (Invoke-ReleaseTool wsl.exe @('-d', $WslDistribution, '--exec', 'wslpath', '-a', '-u', $Path)).Trim()
}

Push-Location -LiteralPath $repo
try {
    if (Invoke-ReleaseTool git @('status', '--porcelain', '--untracked-files=all')) {
        throw 'Build from a clean source checkout.'
    }
    $commit = (Invoke-ReleaseTool git @('rev-parse', 'HEAD')).Trim()
    $sdk = (Invoke-ReleaseTool dotnet @('--version')).Trim()
    $wslRepo = Get-WslPath $repo
    Invoke-ReleaseTool wsl.exe @('-d', $WslDistribution, '--exec', 'bash', '-ec',
        'command -v python3 && command -v readelf && command -v tar && command -v sha256sum') | Out-Null
    $assets = Join-Path $staging 'assets'
    $publish = Join-Path $staging 'publish'
    New-Item -ItemType Directory -Path $staging | Out-Null
    New-Item -ItemType Directory -Path $assets, $publish | Out-Null
    $launcher = 'src/UeDtLauncher/UeDtLauncher.csproj'
    $targets = @(
        @{ Name='server'; Project='src/UeDtLauncher.DistributionServer/UeDtLauncher.DistributionServer.csproj'; Rid='linux-x64'; Single='false'; Edition='General' }
        @{ Name='cli'; Project=$launcher; Rid='linux-x64'; Single='false'; Edition='General' }
        @{ Name='linux'; Project=$launcher; Rid='linux-x64'; Single='true'; Edition='General' }
        @{ Name='windows'; Project=$launcher; Rid='win-x64'; Single='true'; Edition='General' }
        @{ Name='windows-developer'; Project=$launcher; Rid='win-x64'; Single='true'; Edition='Developer' }
    )
    foreach ($target in $targets) {
        Invoke-ReleaseTool dotnet @('publish', $target.Project, '-c', 'Release', '-r', $target.Rid,
            '--self-contained', 'true', "-p:PublishSingleFile=$($target.Single)", "-p:LauncherEdition=$($target.Edition)",
            "-p:LauncherVersion=$Version", '-p:LauncherOfficialBuild=false',
            "-p:LauncherCompanyPortableBuild=$($target.Single)", "-p:SourceRevisionId=$commit",
            '-o', (Join-Path $publish $target.Name)) | Out-Host
    }
    Import-Module (Join-Path $PSScriptRoot 'WindowsPackaging.psm1') -Force
    New-LauncherPortableArchive (Join-Path $publish 'windows/UeDtLauncher.exe') $assets General | Out-Host
    New-LauncherPortableArchive (Join-Path $publish 'windows-developer/UeDtLauncher.Developer.exe') $assets Developer | Out-Host

    $wslStage = Get-WslPath $staging
    Invoke-ReleaseTool wsl.exe @('-d', $WslDistribution, '--exec', 'python3', "$wslRepo/tools/build-dt-setup-bundle.py",
        '--server', "$wslStage/publish/server", '--cli', "$wslStage/publish/cli", '--output', "$wslStage/assets") | Out-Host
    Invoke-ReleaseTool wsl.exe @('-d', $WslDistribution, '--exec', 'python3', "$wslRepo/tools/package-company-release.py",
        "$wslStage", $Version, $commit, $sdk) | Out-Host
    if ((Invoke-ReleaseTool git @('rev-parse', 'HEAD')).Trim() -ne $commit -or
        (Invoke-ReleaseTool git @('status', '--porcelain', '--untracked-files=all'))) {
        throw 'Source checkout changed during packaging.'
    }
    [IO.Directory]::Move($assets, $output)
    Write-Host "Unsigned company release: $output"
} finally {
    Pop-Location
    if (Test-Path -LiteralPath $staging -PathType Container) {
        $resolved = (Resolve-Path -LiteralPath $staging).ProviderPath
        if ($resolved -ne $staging -or (Get-Item -LiteralPath $staging).Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Unexpected staging directory identity: $staging"
        }
        Remove-Item -LiteralPath $staging -Recurse -Force
    }
}
