[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Version,
    [ValidateSet('General','Developer')][string]$Edition = 'General',
    [string]$ArtifactsRoot = 'artifacts/windows-installer'
)

$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($env:SIGNING_PFX) -or
    [string]::IsNullOrWhiteSpace($env:SIGNING_PASSWORD)) {
    throw 'The approved signing environment must supply SIGNING_PFX and SIGNING_PASSWORD.'
}

$store = 'Cert:\CurrentUser\My'
$staging = Join-Path ([IO.Path]::GetTempPath()) ('uedt-sign-' + [guid]::NewGuid().ToString('N'))
$pfx = Join-Path $staging 'signing.pfx'
$previousThumbprint = $env:UE_DT_SIGNING_CERT_THUMBPRINT
$owned = @()
$sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$storeLock = [Threading.Mutex]::new($false, "Global\UE-DT-signing-$sid")
$locked = $false
$createdStaging = $false
try {
    try { $locked = $storeLock.WaitOne(0) }
    catch [Threading.AbandonedMutexException] { $locked = $true }
    if (-not $locked) { throw 'Another UE-DT signing operation owns this certificate store.' }
    New-Item -ItemType Directory -Path $staging | Out-Null
    $createdStaging = $true
    $password = ConvertTo-SecureString $env:SIGNING_PASSWORD -AsPlainText -Force
    [IO.File]::WriteAllBytes($pfx, [Convert]::FromBase64String($env:SIGNING_PFX))
    Remove-Item Env:SIGNING_PFX, Env:SIGNING_PASSWORD
    $data = Get-PfxData -FilePath $pfx -Password $password
    $leaf = @($data.EndEntityCertificates)
    if ($leaf.Count -ne 1) { throw 'The PFX must contain exactly one signing leaf.' }
    if (Test-Path -LiteralPath "$store\$($leaf[0].Thumbprint)") {
        throw 'The signing leaf already exists in this store. Use the approved preinstalled-certificate path.'
    }
    # Record the possible new entries before import so partial imports are cleaned up too.
    $owned = @(@($leaf + $data.OtherCertificates) | Where-Object {
        $_ -and -not (Test-Path -LiteralPath "$store\$($_.Thumbprint)")
    } | Select-Object -ExpandProperty Thumbprint -Unique)
    Import-PfxCertificate -FilePath $pfx -CertStoreLocation $store -Password $password | Out-Null
    Remove-Item -LiteralPath $pfx -Force
    $env:UE_DT_SIGNING_CERT_THUMBPRINT = $leaf[0].Thumbprint
    & (Join-Path $PSScriptRoot 'build-windows-installer.ps1') -Version $Version -Edition $Edition `
        -ArtifactsRoot $ArtifactsRoot -OfficialBuild
} finally {
    $env:UE_DT_SIGNING_CERT_THUMBPRINT = $previousThumbprint
    try {
        $failures = foreach ($thumbprint in $owned) {
            $path = "$store\$thumbprint"
            try {
                if (Test-Path -LiteralPath $path) {
                    $certificate = Get-Item -LiteralPath $path
                    if ($certificate.HasPrivateKey) { Remove-Item -LiteralPath $path -DeleteKey }
                    else { Remove-Item -LiteralPath $path }
                }
            } catch { $_ }
        }
        if ($failures) { throw "Failed to remove temporary signing certificates: $failures" }
    } finally {
        try {
            if ($createdStaging) {
                if (Test-Path -LiteralPath $pfx) { Remove-Item -LiteralPath $pfx -Force }
                Remove-Item -LiteralPath $staging
            }
        } finally {
            if ($locked) { $storeLock.ReleaseMutex() }
            $storeLock.Dispose()
        }
    }
}
