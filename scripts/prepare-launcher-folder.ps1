param(
    [string]$LauncherFolder,
    [string]$RunAsAccount,
    [string]$InstallZip,
    [string]$InstallZipSha256,
    [string]$ApprovedBuild,
    [string]$EnrollmentProfile,
    [switch]$PassThru,
    [switch]$Start,
    [switch]$PromptForDevice
)

$setExitCode = $PSCommandPath -and $MyInvocation.InvocationName -ne '.'
$writeUedtError = {
    & ([ScriptBlock]::Create((Get-Content -LiteralPath (Join-Path $PSScriptRoot 'operator-error.ps1') -Raw -Encoding UTF8))) @args
}

if ($PromptForDevice) {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    try { $login = $identity.Name } finally { $identity.Dispose() }
    Write-Host "[Windows 런처 클라이언트] $([Environment]::MachineName) · $login"
    if (!$LauncherFolder) { $LauncherFolder = (Read-Host '이 장비의 런처 폴더 전체 경로').Trim() }
    if (!$RunAsAccount) {
        $RunAsAccount = if ($InstallZip) { $login } else {
            (Read-Host '런처를 사용할 컴퓨터 또는 도메인과 계정 (예시 형식 HOST\User)').Trim()
        }
    }
    $valid = $LauncherFolder -match '\A[A-Za-z]:\\[^\r\n]+\z' -and
        $LauncherFolder -notmatch '(?i)(?:^|\\)(?:Demo Launcher|Example Launcher)(?:\\|$)' -and
        $RunAsAccount -match '\A[^\\\r\n]+\\[^\\\r\n]+\z' -and
        $RunAsAccount -notin @('DEMO\DemoUser', 'HOST\User')
    if (!$valid) {
        [Console]::Error.WriteLine('런처 폴더와 실행 계정에 이 장비의 실제 값을 입력하세요.')
    } else {
        Write-Host "실행 계정 · $RunAsAccount"
        Write-Host "런처 폴더 · $LauncherFolder"
        if ((Read-Host '이 장비에 폴더를 준비하려면 y를 입력하세요') -ceq 'y') { $valid = $true }
        else { $valid = $false; Write-Host '폴더 준비를 취소했습니다.' }
    }
    if (!$valid) {
        if ($setExitCode) { exit 1 }
        $global:LASTEXITCODE = 1
        return
    }
}

if ($InstallZip -or $InstallZipSha256 -or $EnrollmentProfile -or $ApprovedBuild) {
    $placement = & {
        $ErrorActionPreference = 'Stop'
        function Test-LauncherPlacementElevated {
            $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
            try { [Security.Principal.WindowsPrincipal]::new($identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator) }
            finally { $identity.Dispose() }
        }
        function Confirm-LocalPath([string]$Path) {
            $local = $Path.Replace('/', '\')
            if ($local.StartsWith('\\?\')) { $local = $local.Substring(4) }
            if ($local -notmatch '^[A-Za-z]:\\' -or $local -match '[\r\n]|\\\.{1,2}(?:\\|$)' -or
                $local.Substring(2).Contains(':')) { throw '로컬 드라이브의 전체 경로를 지정하세요.' }
            $full = [IO.Path]::GetFullPath($local)
            for ($parent = $full; $parent; $parent = [IO.Path]::GetDirectoryName($parent)) {
                if ((Test-Path -LiteralPath $parent) -and
                    ((Get-Item -LiteralPath $parent -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                    throw '링크나 정션이 없는 경로를 지정하세요.'
                }
            }
            $full
        }
        try {
            if ($Start -and (Test-LauncherPlacementElevated)) {
                throw '관리자 권한으로 실행 중입니다. 일반 PowerShell에서 같은 명령을 다시 실행하거나 -Start 없이 배치하세요.'
            }
            if (!$LauncherFolder -or !$InstallZip -or !$EnrollmentProfile -or $InstallZipSha256 -notmatch '^[a-fA-F0-9]{64}$') {
                throw '배치 폴더, 승인 ZIP 경로와 SHA-256, 등록 프로필 경로를 확인하세요.'
            }
            if ($ApprovedBuild -and $ApprovedBuild -cnotmatch '\A(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\+[a-f0-9]{40}\z') {
                throw '승인 버전과 전체 커밋을 확인하세요.'
            }
            if ($RunAsAccount -and $RunAsAccount -ine [Security.Principal.WindowsIdentity]::GetCurrent().Name) {
                throw '런처를 사용할 Windows 계정으로 로그인하세요.'
            }
            $LauncherFolder = Confirm-LocalPath $LauncherFolder
            $InstallZip = Confirm-LocalPath $InstallZip
            $EnrollmentProfile = Confirm-LocalPath $EnrollmentProfile
            Add-Type -AssemblyName System.IO.Compression
            $inputZip = [IO.File]::Open($InstallZip, 'Open', 'Read', 'Read')
            $profile = $archive = $null
            try {
                $hash = (Get-FileHash -InputStream $inputZip -Algorithm SHA256).Hash
                if ($hash -ine $InstallZipSha256) { throw '승인 ZIP의 SHA-256이 다릅니다.' }
                $inputZip.Position = 0
                $archive = [IO.Compression.ZipArchive]::new($inputZip, 'Read', $true)
                $entry = @($archive.Entries | Where-Object { $_.FullName -ceq 'UeDtLauncher.exe' })
                if ($entry.Count -ne 1 -or $entry[0].Length -le 0) { throw '승인 ZIP의 런처 파일을 확인하세요.' }
                $profile = [IO.File]::Open($EnrollmentProfile, 'Open', 'Read', 'Read')
                if (!(Test-Path -LiteralPath $LauncherFolder)) { [void][IO.Directory]::CreateDirectory($LauncherFolder) }
                if (!(Test-Path -LiteralPath $LauncherFolder -PathType Container) -or
                    [IO.Directory]::GetFileSystemEntries($LauncherFolder).Length -ne 0) {
                    throw '새 빈 폴더 또는 관리자가 준비한 빈 폴더를 지정하세요.'
                }
                $exe = [IO.Path]::Combine($LauncherFolder, 'UeDtLauncher.exe')
                $packed = $entry[0].Open()
                try { $exeSha = (Get-FileHash -InputStream $packed -Algorithm SHA256).Hash } finally { $packed.Dispose() }
                $packed = $entry[0].Open()
                try {
                    $output = [IO.File]::Open($exe, 'CreateNew', 'Write', 'None')
                    try { $packed.CopyTo($output) } finally { $output.Dispose() }
                } finally { $packed.Dispose() }
                $uninstallEntry = @($archive.Entries | Where-Object { $_.FullName -ceq 'uninstall-launcher.cmd' })
                if ($uninstallEntry.Count -eq 1 -and $uninstallEntry[0].Length -gt 0) {
                    $packedUninstall = $uninstallEntry[0].Open()
                    try {
                        $uninstallOut = [IO.File]::Open([IO.Path]::Combine($LauncherFolder, 'uninstall-launcher.cmd'), 'CreateNew', 'Write', 'None')
                        try { $packedUninstall.CopyTo($uninstallOut) } finally { $uninstallOut.Dispose() }
                    } finally { $packedUninstall.Dispose() }
                }
                $profileCopy = [IO.File]::Open([IO.Path]::Combine($LauncherFolder, 'company-enrollment.json'), 'CreateNew', 'Write', 'None')
                try { $profile.CopyTo($profileCopy) } finally { $profileCopy.Dispose() }
                if ($ApprovedBuild) {
                    $approval = @{ schemaVersion = 1; executable = $exe; build = $ApprovedBuild; sha256 = $exeSha.ToLowerInvariant() }
                    $bytes = [Text.Encoding]::UTF8.GetBytes((ConvertTo-Json -InputObject $approval -Compress))
                    $receipt = [IO.File]::Open([IO.Path]::Combine($LauncherFolder, 'launcher-base-approval.json'), 'CreateNew', 'Write', 'None')
                    try { $receipt.Write($bytes, 0, $bytes.Length); $receipt.Flush($true) } finally { $receipt.Dispose() }
                }
            } finally {
                if ($null -ne $profile) { $profile.Dispose() }
                if ($null -ne $archive) { $archive.Dispose() }
                $inputZip.Dispose()
            }
            Write-Host ('OK stage=windows-setup install={0}' -f $LauncherFolder)
            if ($Start) {
                $launchCheck = [IO.File]::Open($exe, 'Open', 'Read', 'Read')
                try {
                    if ((Get-FileHash -InputStream $launchCheck -Algorithm SHA256 -ErrorAction Stop).Hash -ine $exeSha) {
                        throw '배치된 실행 파일 해시가 다릅니다.'
                    }
                    Start-Process -FilePath $exe -WorkingDirectory $LauncherFolder -ErrorAction Stop
                } finally {
                    $launchCheck.Dispose()
                }
                Write-Host ('OK stage=windows-start exe={0}' -f $exe)
            }
            return [pscustomobject]@{ Folder = $LauncherFolder; Exe = $exe; Sha256 = $exeSha; ZipSha256 = $hash; Started = [bool]$Start }
        } catch {
            & $writeUedtError 'windows-setup' 1 '-' '' $_
            return $null
        }
    }
    $rc = if ($null -ne $placement) { 0 } else { 1 }
    if ($rc -eq 0 -and $PassThru) { $placement }
    if ($setExitCode) { exit $rc }
    $global:LASTEXITCODE = $rc
    return
}

$success = & {
    param([string]$Folder, [string]$Account, [bool]$StartRequested)
    $ErrorActionPreference = 'Stop'
    try {
        if ($StartRequested) {
            throw '관리자 폴더 준비 단계에서는 -Start를 함께 사용할 수 없습니다. 관리자 준비를 마친 뒤 등록할 일반 사용자 계정으로 배치와 시작(-Start)을 실행하세요.'
        }
        $expiry = [DateTime]::UtcNow.AddSeconds(90).Ticks
        if ([string]::IsNullOrWhiteSpace($Folder) -or [string]::IsNullOrWhiteSpace($Account)) {
            throw 'Use -LauncherFolder and -RunAsAccount.'
        }
        $sid = ([Security.Principal.NTAccount]::new($Account)).Translate([Security.Principal.SecurityIdentifier]).Value
$code = @'
__UE_DT_ACL_SOURCE__
'@
        if ($code.Trim() -eq ('__UE_DT_ACL' + '_SOURCE__')) {
            $code = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'WindowsLauncherFolderAcl.cs') -Raw -Encoding UTF8
        }
        if (-not ('UeDtLauncher.WindowsLauncherFolderAcl' -as [type])) { Add-Type -TypeDefinition $code }
        [UeDtLauncher.WindowsLauncherFolderAcl]::Apply($Folder, $sid, $expiry)
        Write-Host ("{0} 업데이트 폴더 권한 확인 완료 · {1}" -f [char]0x2705, $Folder)
        return $true
    } catch {
        $failure = $_
        $delegated = $false
        if ($env:UEDT_PREPARE_DELEGATE -eq '1') {
            try {
                $parent = [Environment]::SystemDirectory
                $work = Get-Item -LiteralPath (Get-Location).ProviderPath -Force
                $acl = Get-Acl -LiteralPath $work.FullName
                $expected = [Security.AccessControl.DirectorySecurity]::new()
                $expected.SetSecurityDescriptorSddlForm('O:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)')
                if ($work.Parent.FullName -ieq $parent -and $work.Name -match '^UeDtLauncher-repair-[a-f0-9]{32}$' -and
                    !($work.Attributes -band [IO.FileAttributes]::ReparsePoint) -and
                    $acl.GetSecurityDescriptorSddlForm('Owner,Access') -ceq $expected.GetSecurityDescriptorSddlForm('Owner,Access')) {
                    $message = $failure.Exception.GetBaseException().Message
                    $log = [IO.File]::Open((Join-Path $work.FullName 'prepare.log'), 'CreateNew', 'Write', 'None')
                    try {
                        $bytes = [Text.Encoding]::UTF8.GetBytes($message + [Environment]::NewLine)
                        $log.Write($bytes, 0, $bytes.Length)
                    } finally { $log.Dispose() }
                    [Console]::Error.WriteLine($message)
                    $delegated = $true
                }
            } catch {}
        }
        if (!$delegated) { & $writeUedtError 'prepare-folder' 1 '-' '' $failure }
        return $false
    }
} $LauncherFolder $RunAsAccount ([bool]$Start)
if ($setExitCode) {
    if ($success) { exit 0 }
    exit 1
}
$global:LASTEXITCODE = if ($success) { 0 } else { 1 }
