$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$prepare = Join-Path $repo 'scripts/prepare-launcher-folder.ps1'
$shell = Join-Path ([Environment]::SystemDirectory) 'WindowsPowerShell/v1.0/powershell.exe'
$fixture = if ($env:UE_DT_CI_NTFS_ROOT) { $env:UE_DT_CI_NTFS_ROOT } else { [IO.Path]::GetTempPath() }
$root = Join-Path $fixture ('prepare-launcher-start-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root -Force | Out-Null

try {
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem

    # Build a synthetic launcher ZIP containing a harmless PE executable named UeDtLauncher.exe
    $payloadExe = Join-Path ([Environment]::SystemDirectory) 'hostname.exe'
    if (!(Test-Path -LiteralPath $payloadExe)) { throw "Missing test payload executable: $payloadExe" }
    $zipPath = Join-Path $root 'launcher-win-x64.zip'
    $zipStream = [IO.File]::Open($zipPath, 'CreateNew', 'ReadWrite', 'None')
    try {
        $archive = [IO.Compression.ZipArchive]::new($zipStream, 'Create', $true)
        try {
            $entry = $archive.CreateEntry('UeDtLauncher.exe')
            $entryStream = $entry.Open()
            try {
                $src = [IO.File]::OpenRead($payloadExe)
                try { $src.CopyTo($entryStream) } finally { $src.Dispose() }
            } finally { $entryStream.Dispose() }

            $cmdEntry = $archive.CreateEntry('uninstall-launcher.cmd')
            $cmdStream = $cmdEntry.Open()
            try {
                $bytes = [Text.Encoding]::ASCII.GetBytes("@echo off`r`nexit /b 0`r`n")
                $cmdStream.Write($bytes, 0, $bytes.Length)
            } finally { $cmdStream.Dispose() }
        } finally { $archive.Dispose() }
    } finally { $zipStream.Dispose() }

    $zipSha = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash
    $exeSha = (Get-FileHash -LiteralPath $payloadExe -Algorithm SHA256).Hash
    $profilePath = Join-Path $root 'company-enrollment.json'
    [IO.File]::WriteAllText($profilePath, '{"schemaVersion":1}')
    $currentAccount = [Security.Principal.WindowsIdentity]::GetCurrent().Name
    $source = Get-Content -LiteralPath $prepare -Raw -Encoding UTF8
    $ast = [System.Management.Automation.Language.Parser]::ParseInput($source, [ref]$null, [ref]$null)
    $probe = $ast.Find({
        param($node)
        $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and
            $node.Name -eq 'Test-LauncherPlacementElevated'
    }, $true)
    $standardPrepare = Join-Path $root 'prepare-standard-token.ps1'
    $elevatedPrepare = Join-Path $root 'prepare-elevated-token.ps1'
    Copy-Item -LiteralPath (Join-Path (Split-Path -Parent $prepare) 'operator-error.ps1') -Destination $root
    foreach ($fixture in @(@{ Path=$standardPrepare; Token='$false' }, @{ Path=$elevatedPrepare; Token='$true' })) {
        $mock = $source.Substring(0, $probe.Body.Extent.StartOffset) + '{ ' + $fixture.Token + ' }' +
            $source.Substring($probe.Body.Extent.EndOffset)
        [IO.File]::WriteAllText($fixture.Path, $mock, [Text.UTF8Encoding]::new($true))
    }

    # 1. Existing invocation without -Start: deploys files, does not emit windows-start, returns PassThru object
    $folder1 = Join-Path $root 'install-no-start'
    $out1 = & $shell -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $elevatedPrepare `
        -LauncherFolder $folder1 -RunAsAccount $currentAccount `
        -InstallZip $zipPath -InstallZipSha256 $zipSha -EnrollmentProfile $profilePath 2>&1
    if ($LASTEXITCODE -ne 0) { throw "Case 1 (no -Start) failed with rc=$LASTEXITCODE`: $out1" }
    $text1 = ($out1 | Out-String)
    if ($text1 -notmatch 'OK stage=windows-setup') { throw "Case 1 missing OK stage=windows-setup: $text1" }
    if ($text1 -match 'stage=windows-start') { throw "Case 1 unexpectedly started launcher without -Start: $text1" }
    if (!(Test-Path -LiteralPath (Join-Path $folder1 'UeDtLauncher.exe'))) { throw 'Case 1 missing UeDtLauncher.exe' }
    if (!(Test-Path -LiteralPath (Join-Path $folder1 'company-enrollment.json'))) { throw 'Case 1 missing company-enrollment.json' }
    if (!(Test-Path -LiteralPath (Join-Path $folder1 'uninstall-launcher.cmd'))) { throw 'Case 1 missing uninstall-launcher.cmd' }
    Write-Output 'PASS case1: existing invocation without -Start preserved'

    # 2. Combined deploy + start with -Start: deploys files, verifies hash, starts UeDtLauncher.exe
    $folder2 = Join-Path $root 'install-with-start'
    $out2 = & $shell -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $standardPrepare `
        -LauncherFolder $folder2 -RunAsAccount $currentAccount `
        -InstallZip $zipPath -InstallZipSha256 $zipSha -EnrollmentProfile $profilePath -Start 2>&1
    if ($LASTEXITCODE -ne 0) { throw "Case 2 (-Start) failed with rc=$LASTEXITCODE`: $out2" }
    $text2 = ($out2 | Out-String)
    if ($text2 -notmatch 'OK stage=windows-setup') { throw "Case 2 missing OK stage=windows-setup: $text2" }
    if ($text2 -notmatch 'OK stage=windows-start') { throw "Case 2 missing OK stage=windows-start: $text2" }
    if ((Get-FileHash -LiteralPath (Join-Path $folder2 'UeDtLauncher.exe') -Algorithm SHA256).Hash -ine $exeSha) {
        throw 'Case 2 extracted exe hash mismatch'
    }
    Write-Output 'PASS case2: combined deploy and start with -Start succeeded'

    # 3. Admin ACL preparation stage must reject -Start (never mix admin approval stage and user launch)
    $folder3 = Join-Path $root 'admin-acl-with-start'
    $prevPref = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    $out3 = & $shell -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $prepare `
        -LauncherFolder $folder3 -RunAsAccount $currentAccount -Start 2>&1
    $rc3 = $LASTEXITCODE
    $ErrorActionPreference = $prevPref
    if ($rc3 -eq 0) { throw "Case 3 (admin stage + -Start) unexpectedly succeeded: $out3" }
    $text3 = ($out3 | Out-String)
    if ($text3 -notmatch '관리자') { throw "Case 3 did not explain admin/user separation: $text3" }
    if (Test-Path -LiteralPath $folder3) { throw 'Case 3 created folder despite rejecting -Start on admin stage' }
    Write-Output 'PASS case3: admin stage rejects -Start without modifying folder'

    # 4. Wrong RunAsAccount rejected before deploy or start
    $folder4 = Join-Path $root 'wrong-account-with-start'
    $prevPref = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    $out4 = & $shell -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $standardPrepare `
        -LauncherFolder $folder4 -RunAsAccount 'OTHER-HOST\other-user' `
        -InstallZip $zipPath -InstallZipSha256 $zipSha -EnrollmentProfile $profilePath -Start 2>&1
    $rc4 = $LASTEXITCODE
    $ErrorActionPreference = $prevPref
    if ($rc4 -eq 0) { throw "Case 4 (wrong account + -Start) unexpectedly succeeded: $out4" }
    if (Test-Path -LiteralPath $folder4) { throw 'Case 4 created folder despite account mismatch' }
    Write-Output 'PASS case4: mismatched RunAsAccount rejected before deploy/start'

    $folder5 = Join-Path $root 'elevated-token-with-start'
    $prevPref = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $out5 = & $shell -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $elevatedPrepare `
            -LauncherFolder $folder5 -RunAsAccount $currentAccount `
            -InstallZip $zipPath -InstallZipSha256 $zipSha -EnrollmentProfile $profilePath -Start 2>&1
        $rc5 = $LASTEXITCODE
    } finally { $ErrorActionPreference = $prevPref }
    if ($rc5 -ne 1 -or (Test-Path -LiteralPath $folder5)) { throw "Case 5 did not reject an elevated start before deployment: $out5" }
    $text5 = $out5 | Out-String
    if ($text5 -notmatch '일반 PowerShell' -or $text5 -notmatch '-Start 없이') { throw "Case 5 missing retry guidance: $text5" }
    Write-Output 'PASS case5: elevated token rejects -Start before modifying the folder'
    Write-Output 'PASS: all 5 prepare-launcher-folder -Start tests passed.'
} finally {
    if (Test-Path -LiteralPath $root) {
        Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue
    }
}
