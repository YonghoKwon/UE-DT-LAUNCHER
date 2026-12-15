Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Get-LauncherSigner {
    $thumbprint = ($env:UE_DT_SIGNING_CERT_THUMBPRINT -replace '\s','').ToUpperInvariant()
    if ($thumbprint -notmatch '^[0-9A-F]{40}$') { throw 'Official build requires UE_DT_SIGNING_CERT_THUMBPRINT.' }
    $cert = Get-Item -LiteralPath "Cert:\CurrentUser\My\$thumbprint" -ErrorAction Stop
    $now = Get-Date
    if (-not $cert.HasPrivateKey -or $cert.NotBefore -gt $now -or $cert.NotAfter -le $now) { throw 'Signing certificate/private key is unavailable or outside its validity period.' }
    if ('1.3.6.1.5.5.7.3.3' -notin @($cert.EnhancedKeyUsageList | ForEach-Object { $_.ObjectId.Value })) { throw 'A Code Signing EKU is required.' }
    $tool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin" -Filter signtool.exe -Recurse |
        Where-Object FullName -Match '\\x64\\signtool.exe$' | Sort-Object FullName -Descending | Select-Object -First 1
    if ($null -eq $tool) { throw 'x64 signtool.exe is unavailable.' }
    $timestamp = $env:UE_DT_TIMESTAMP_URL
    if ([string]::IsNullOrWhiteSpace($timestamp)) { $timestamp = 'https://timestamp.digicert.com' }
    $uri = [uri]$timestamp
    if (-not $uri.IsAbsoluteUri -or $uri.Scheme -notin @('http','https') -or $uri.UserInfo) { throw 'Invalid RFC 3161 timestamp URL.' }
    return @{ Tool = $tool.FullName; Thumbprint = $thumbprint; Timestamp = $timestamp }
}

function Invoke-PackageTool([string]$Tool, [string[]]$Arguments) {
    & $Tool @Arguments | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "Packaging tool failed ($LASTEXITCODE): $Tool" }
}

function Assert-LauncherSignature([string]$File, $Signer) {
    if (-not (Test-Path -LiteralPath $File -PathType Leaf)) { throw "Signature input is missing: $File" }
    Invoke-PackageTool $Signer.Tool @('verify','/pa','/all','/tw',$File)
    $signature = Get-AuthenticodeSignature -LiteralPath $File
    if ($signature.Status -ne 'Valid' -or $null -eq $signature.SignerCertificate -or
        $signature.SignerCertificate.Thumbprint -ne $Signer.Thumbprint -or $null -eq $signature.TimeStamperCertificate) {
        throw "Expected signer and trusted timestamp were not verified: $File"
    }
}

function Invoke-LauncherSigning([string[]]$Files, $Signer, [switch]$VerifyOnly) {
    if ($Files.Count -eq 0) { throw 'Signing requires at least one exact file.' }
    foreach ($file in $Files) {
        if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Signing input is missing: $file" }
        if (-not $VerifyOnly) { Invoke-PackageTool $Signer.Tool @('sign','/sha1',$Signer.Thumbprint,'/fd','SHA256','/tr',$Signer.Timestamp,'/td','SHA256',$file) }
        Assert-LauncherSignature $file $Signer
    }
}

function Publish-LauncherPayload($Context) {
    foreach ($item in @(@('UeDtLauncher','gui'), @('UeDtLauncher.Agent','agent'))) {
        Invoke-PackageTool 'dotnet' @('publish', (Join-Path $Context.Repo "src/$($item[0])/$($item[0]).csproj"), '-c', $Context.Configuration,
            '-r','win-x64','--self-contained','true','-p:PublishSingleFile=true',"-p:LauncherVersion=$($Context.Version)",
            "-p:LauncherOfficialBuild=$($Context.Official.ToString().ToLowerInvariant())",'-p:LauncherEdition=General','-o',(Join-Path $Context.Payload $item[1]))
    }
    if ($Context.Edition -eq 'Developer') {
        Invoke-PackageTool 'dotnet' @('publish',(Join-Path $Context.Repo 'src/UeDtLauncher/UeDtLauncher.csproj'),'-c',$Context.Configuration,
            '-r','win-x64','--self-contained','true','-p:PublishSingleFile=true',"-p:LauncherVersion=$($Context.Version)",
            "-p:LauncherOfficialBuild=$($Context.Official.ToString().ToLowerInvariant())",'-p:LauncherEdition=Developer','-o',(Join-Path $Context.Payload 'developer'))
    }
    $sdk = (& dotnet --version).Trim()
    if ($LASTEXITCODE -ne 0) { throw 'Could not determine the packaging SDK.' }
    $notice = if ($Context.Official) { 'OFFICIAL BUILD - SIGNATURE VALIDATION REQUIRED' } else { 'UNSIGNED DEVELOPMENT BUILD - NOT FOR PRODUCTION' }
    Set-Content -LiteralPath (Join-Path $Context.Payload 'BUILD-INFO.txt') -Encoding UTF8 -Value @($notice, "dotnetSdk=$sdk")
    Copy-Item -LiteralPath (Join-Path $Context.Repo 'examples/configs/distribution-general-windows.config.json') -Destination (Join-Path $Context.Payload 'launcher.config.example.json')
    $example=Get-Content -LiteralPath (Join-Path $Context.Payload 'launcher.config.example.json') -Raw | ConvertFrom-Json
    $example.PSObject.Properties.Remove('clientProfile')
    $example | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $Context.Payload 'launcher.config.example.json') -Encoding UTF8
}

function New-LauncherMsi($Context) {
    Invoke-PackageTool 'dotnet' @('build',(Join-Path $Context.Repo 'installer/windows/UeDtLauncher.Installer.wixproj'),'-c',$Context.Configuration,
        "-p:ProductVersion=$($Context.Version)","-p:PublishRoot=$($Context.Payload)","-p:BuildLabel=$($Context.Label)","-p:LauncherEdition=$($Context.Edition)",
        "-p:BaseIntermediateOutputPath=$(Join-Path $Context.Run 'wix-obj')/",'-o',$Context.Output)
    if (-not (Test-Path -LiteralPath $Context.Msi -PathType Leaf)) { throw 'This run did not produce its expected MSI.' }
}

function Test-LauncherMsiPayload($Context) {
    $arguments = @{ Msi = $Context.Msi; Gui = $Context.Gui; Agent = $Context.Agent; OutputDirectory = (Join-Path $Context.Run 'extracted') }
    if($Context.Edition -eq 'Developer') { $arguments.Developer = $Context.Developer }
    $report = & (Join-Path $Context.Repo 'scripts/verify-msi-payload.ps1') @arguments
    if ($Context.Official) { Invoke-LauncherSigning @($report.Gui, $report.Agent) $Context.Signer -VerifyOnly; if($Context.Edition -eq 'Developer'){Invoke-LauncherSigning @($report.Developer) $Context.Signer -VerifyOnly} }
    return $report
}

function New-LauncherPortableArchive([string]$Executable, [string]$OutputDirectory, [ValidateSet('General','Developer')][string]$Edition) {
    $name = if ($Edition -eq 'Developer') { 'launcher-win-x64-developer.zip' } else { 'launcher-win-x64.zip' }
    $entryName = if ($Edition -eq 'Developer') { 'UeDtLauncher.Developer.exe' } else { 'UeDtLauncher.exe' }
    if ((Split-Path $Executable -Leaf) -cne $entryName) { throw "Expected $entryName for the $Edition archive." }
    $archive = Join-Path $OutputDirectory $name
    if (Test-Path -LiteralPath $archive) { throw "Archive already exists: $archive" }
    $scriptName = 'prepare-launcher-folder.ps1'
    $scriptAsset = Join-Path $OutputDirectory $scriptName
    $source = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'WindowsLauncherFolderAcl.cs') -Raw -Encoding UTF8
    $errorSource = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'operator-error.ps1') -Raw -Encoding UTF8
    $errorFallback = "    & ([ScriptBlock]::Create((Get-Content -LiteralPath (Join-Path `$PSScriptRoot 'operator-error.ps1') -Raw -Encoding UTF8))) @args"
    $script = (Get-Content -LiteralPath (Join-Path $PSScriptRoot $scriptName) -Raw -Encoding UTF8).
        Replace('__UE_DT_ACL_SOURCE__', $source).Replace($errorFallback, $errorSource)
    $encoding = [Text.UTF8Encoding]::new($true)
    $scriptBytes = [byte[]]($encoding.GetPreamble() + $encoding.GetBytes($script))
    if (Test-Path -LiteralPath $scriptAsset) {
        if ([Convert]::ToBase64String([IO.File]::ReadAllBytes($scriptAsset)) -cne [Convert]::ToBase64String($scriptBytes)) {
            throw 'The existing preparation script differs from the release source.'
        }
    } else {
        $stream = [IO.File]::Open($scriptAsset, 'CreateNew', 'Write', 'None')
        try { $stream.Write($scriptBytes, 0, $scriptBytes.Length) }
        finally { $stream.Dispose() }
    }
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $verifyName = 'uedt-update.ps1'
    $verifyBytes = if ($Edition -eq 'General') {
        [byte[]]($encoding.GetPreamble() + $encoding.GetBytes(
            (Get-Content -LiteralPath (Join-Path $PSScriptRoot $verifyName) -Raw -Encoding UTF8).
                Replace($errorFallback, $errorSource)))
    }
    $uninstallName = 'uninstall-launcher.cmd'
    $uninstallSource = (Get-Content -LiteralPath (Join-Path $PSScriptRoot $uninstallName) -Raw -Encoding ASCII) -replace "`r?`n", "`r`n"
    $uninstallBytes = [Text.Encoding]::ASCII.GetBytes($uninstallSource)
    # Construct the name from code points so Windows PowerShell 5.1 can read this module without a BOM.
    $packName = (-join ([char[]](0xD328,0xD0A4,0xC9C0,0x20,0xB9CC,0xB4E4,0xAE30))) + '.cmd'
    $packSource = (Get-Content -LiteralPath (Join-Path $PSScriptRoot 'pack-launcher.cmd') -Raw -Encoding ASCII) -replace "`r?`n", "`r`n"
    $packBytes = [Text.Encoding]::ASCII.GetBytes($packSource)
    $zip = [IO.Compression.ZipFile]::Open($archive, [IO.Compression.ZipArchiveMode]::Create)
    try {
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $Executable, $entryName)
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $scriptAsset, $scriptName)
        $stream = $zip.CreateEntry($uninstallName).Open()
        try { $stream.Write($uninstallBytes, 0, $uninstallBytes.Length) }
        finally { $stream.Dispose() }
        $stream = $zip.CreateEntry($packName).Open()
        try { $stream.Write($packBytes, 0, $packBytes.Length) }
        finally { $stream.Dispose() }
        if ($verifyBytes) {
            $stream = $zip.CreateEntry($verifyName).Open()
            try { $stream.Write($verifyBytes, 0, $verifyBytes.Length) }
            finally { $stream.Dispose() }
        }
    }
    finally { $zip.Dispose() }
    $zip = [IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $archive).Path)
    try {
        $expectedCount = if ($verifyBytes) { 5 } else { 4 }
        if ($zip.Entries.Count -ne $expectedCount -or !$zip.GetEntry($entryName) -or !$zip.GetEntry($scriptName) -or !$zip.GetEntry($uninstallName) -or !$zip.GetEntry($packName)) { throw "Wrong $Edition ZIP inventory." }
        $stream = $zip.GetEntry($uninstallName).Open()
        $buffer = [IO.MemoryStream]::new()
        try {
            $stream.CopyTo($buffer)
            if ([Convert]::ToBase64String($buffer.ToArray()) -cne [Convert]::ToBase64String($uninstallBytes)) {
                throw "Wrong $Edition ZIP uninstall entry."
            }
        } finally {
            $stream.Dispose()
            $buffer.Dispose()
        }
        if ($verifyBytes) {
            $stream = $zip.GetEntry($verifyName).Open()
            $buffer = [IO.MemoryStream]::new()
            try {
                $stream.CopyTo($buffer)
                if ([Convert]::ToBase64String($buffer.ToArray()) -cne [Convert]::ToBase64String($verifyBytes)) {
                    throw 'Wrong General ZIP verification script.'
                }
            } finally {
                $stream.Dispose()
                $buffer.Dispose()
            }
        }
        $stream = $zip.GetEntry($entryName).Open()
        try { $actual = (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash }
        finally { $stream.Dispose() }
        if ($actual -cne (Get-FileHash -LiteralPath $Executable -Algorithm SHA256).Hash) {
            throw "Wrong $Edition ZIP executable hash."
        }
        $stream = $zip.GetEntry($scriptName).Open()
        try { $actual = (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash }
        finally { $stream.Dispose() }
        if ($actual -cne (Get-FileHash -LiteralPath $scriptAsset -Algorithm SHA256).Hash) {
            throw "Wrong $Edition ZIP preparation script hash."
        }
    }
    finally { $zip.Dispose() }
    $hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText((Resolve-Path -LiteralPath $archive).Path + '.sha256', "$hash  $name`n", [Text.Encoding]::ASCII)
    return (Resolve-Path -LiteralPath $archive).Path
}

# Private command seams are replaced only inside test module sessions. No public bypass flag.
function Invoke-LauncherPackageBuild([string]$Repo, [string]$Artifacts, [string]$Version, [string]$Configuration, [bool]$Official, [ValidateSet('General','Developer')][string]$Edition='General') {
    if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw 'MSI Version must be numeric major.minor.patch.' }
    $signer = if ($Official) { Get-LauncherSigner } else { $null }
    $run = Join-Path $Artifacts ('runs/' + [guid]::NewGuid().ToString('N'))
    $label = if ($Official) { 'SIGNED' } else { 'UNSIGNED-DEV' }
    $context = @{ Repo=$Repo; Run=$run; Payload=(Join-Path $run 'payload'); Output=(Join-Path $run 'output');
        Version=$Version; Configuration=$Configuration; Official=$Official; Label=$label; Signer=$signer; Edition=$Edition }
    $context.Gui = Join-Path $context.Payload 'gui/UeDtLauncher.exe'
    $context.Agent = Join-Path $context.Payload 'agent/UeDtLauncher.Agent.exe'
    $context.Developer=Join-Path $context.Payload 'developer/UeDtLauncher.Developer.exe'
    $context.Msi = Join-Path $context.Output "UeDtLauncher-$Version-$Edition-$label-x64.msi"
    New-Item -ItemType Directory -Force $context.Payload, $context.Output | Out-Null
    Publish-LauncherPayload $context
    if ($Official) { Invoke-LauncherSigning @($context.Gui,$context.Agent) $signer }
    if ($Official -and $Edition -eq 'Developer') {Invoke-LauncherSigning @($context.Developer) $signer}
    New-LauncherMsi $context
    if ($Official) { Invoke-LauncherSigning @($context.Msi) $signer }
    $verification = Test-LauncherMsiPayload $context
    $release = Join-Path $run 'release'
    New-Item -ItemType Directory -Path $release | Out-Null
    foreach ($file in @($context.Gui,$context.Agent,$context.Msi,(Join-Path $context.Payload 'BUILD-INFO.txt'),(Join-Path $context.Payload 'launcher.config.example.json'))) {
        Copy-Item -LiteralPath $file -Destination $release
    }
    if($Edition -eq 'Developer'){Copy-Item -LiteralPath $context.Developer -Destination $release}
    $portable = if ($Edition -eq 'Developer') { $context.Developer } else { $context.Gui }
    $archive = New-LauncherPortableArchive $portable $release $Edition
    $result = [ordered]@{ version=$Version; edition=$Edition; label=$label; official=$Official; artifactDirectory=$release;
        msi=(Join-Path $release (Split-Path $context.Msi -Leaf)); portableZip=$archive;
        payloadVerified=$true; payloadHashes=$verification.Hashes }
    $result | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $release 'package-result.json') -Encoding UTF8
    if ($env:GITHUB_ENV) { "UE_DT_PACKAGE_DIR=$release" | Out-File -FilePath $env:GITHUB_ENV -Append -Encoding UTF8 }
    return [pscustomobject]$result
}

Export-ModuleMember -Function Invoke-LauncherPackageBuild, Get-LauncherSigner, Invoke-LauncherSigning, New-LauncherPortableArchive
