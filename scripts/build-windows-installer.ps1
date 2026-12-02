param(
    [string]$Version = '1.0.0',
    [string]$Configuration = 'Release',
    [string]$ArtifactsRoot = 'artifacts/windows-installer',
    [switch]$OfficialBuild,
    [ValidateSet('General','Developer')][string]$Edition = 'General'
)
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'WindowsPackaging.psm1') -Force
$repoRoot = Split-Path -Parent $PSScriptRoot
$artifacts = if ([IO.Path]::IsPathRooted($ArtifactsRoot)) { [IO.Path]::GetFullPath($ArtifactsRoot) }
    else { [IO.Path]::GetFullPath((Join-Path $repoRoot $ArtifactsRoot)) }
Push-Location -LiteralPath $repoRoot
try {
    Invoke-LauncherPackageBuild -Repo $repoRoot -Artifacts $artifacts -Version $Version -Configuration $Configuration -Official $OfficialBuild.IsPresent -Edition $Edition
} finally {
    Pop-Location
}
