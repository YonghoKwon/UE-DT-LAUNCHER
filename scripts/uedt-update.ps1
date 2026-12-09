[CmdletBinding()]
param(
    [string]$Account,
    [string]$Launcher,
    [string]$Config,
    [string]$Version,
    [string]$Commit
)

$writeUedtError = {
    & ([ScriptBlock]::Create((Get-Content -LiteralPath (Join-Path $PSScriptRoot 'operator-error.ps1') -Raw -Encoding UTF8))) @args
}
$ErrorActionPreference = 'Stop'
$stage = 'input'
$rc = 1
$log = '-'
$configHandle = $null
$identity = $null
$stderr = $null
$reason = ''
$failure = $null

function Get-OrdinaryFile([string]$Path) {
    if ($Path -notmatch '^[A-Za-z]:[\\/]' -or $Path.Contains('"')) { throw '로컬 절대 경로를 지정하세요.' }
    $item = Get-Item -LiteralPath $Path -Force
    if ($item.PSIsContainer) { throw '파일 경로를 확인하세요.' }
    for ($entry = $item; $entry; $entry = $(if ($entry -is [IO.FileInfo]) { $entry.Directory } else { $entry.Parent })) {
        if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw '링크 없는 경로를 지정하세요.' }
    }
    $item.FullName
}

try {
    if (!$Account -or !$Launcher -or !$Config -or !$Version -or !$Commit) {
        $rc = 2
        throw '계정, 런처, 설정 파일, 버전과 커밋 값을 입력하세요.'
    }
    $stage = 'account'
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    if ($identity.Name -ine $Account) { throw '지정된 Windows 사용자로 로그인하세요.' }
    $stage = 'config'
    $Config = Get-OrdinaryFile $Config
    if ((Get-Acl -LiteralPath $Config).GetOwner([Security.Principal.SecurityIdentifier]) -ne $identity.User) {
        throw '설정 파일 소유자를 확인하세요.'
    }
    $configHandle = [IO.File]::Open($Config, 'Open', 'Read', 'Read')
    $stage = 'launcher'
    $Launcher = Get-OrdinaryFile $Launcher
    $verifier = Get-OrdinaryFile (Join-Path $PSScriptRoot 'UeDtLauncher.exe')
    if ($Version -cnotmatch '^(0|[1-9][0-9]{0,8})(\.(0|[1-9][0-9]{0,8})){2}$' -or
        $Commit -cnotmatch '^[a-f0-9]{40}$') { throw '대상 버전과 커밋을 확인하세요.' }

    $stage = 'log'
    $localData = [Environment]::GetFolderPath('LocalApplicationData')
    $parent = Get-Item -LiteralPath $localData -Force
    for ($entry = $parent; $entry; $entry = $entry.Parent) {
        if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw '로그 폴더 경로를 확인하세요.' }
    }
    $directory = Join-Path $parent.FullName ('uedt-update-' + [guid]::NewGuid().ToString('N'))
    $acl = New-Object Security.AccessControl.DirectorySecurity
    $acl.SetAccessRuleProtection($true, $false)
    $rule = [Security.AccessControl.FileSystemAccessRule]::new($identity.User, 'FullControl',
        'ContainerInherit,ObjectInherit', 'None', 'Allow')
    $acl.AddAccessRule($rule)
    [void][IO.Directory]::CreateDirectory($directory, $acl)
    $log = Join-Path $directory 'verify.log'

    $stage = 'verify'
    $stdout = Join-Path $directory 'verify.stdout'
    $stderr = Join-Path $directory 'verify.stderr'
    $arguments = '--site-verify "{0}" "{1}" {2} {3}' -f $Launcher, $Config, $Version, $Commit
    $previousEncoding = $env:UE_DT_OUTPUT_ENCODING
    try {
        $env:UE_DT_OUTPUT_ENCODING = 'utf-8'
        $process = & $writeUedtError 'capture' 0 '' '' $null '' @{
            Executable = $verifier; Arguments = $arguments; Stdout = $stdout; Stderr = $stderr
        }
        $rc = $process.ExitCode
    } finally { $env:UE_DT_OUTPUT_ENCODING = $previousEncoding }
    Get-Content -LiteralPath $stdout, $stderr -Encoding UTF8 | Set-Content -LiteralPath $log -Encoding UTF8
    Add-Content -LiteralPath $log -Encoding UTF8 -Value "verify rc=$rc"
    if ($rc -eq 0) {
        Write-Output ('OK active={0} doctor=ok log="{1}"' -f $Version, $log)
        exit 0
    }
    $stage = switch ($rc) {
        3 { 'config' }
        4 { 'acl' }
        5 { 'active' }
        6 { 'doctor' }
        default { 'verify' }
    }
    if ($stage -eq 'acl') {
        $reason = '승인 ZIP의 prepare-launcher-folder.ps1 관리자 준비 블록을 사용하세요.'
    }
} catch {
    $failure = $_
    if ($log -ne '-') {
        & $writeUedtError 'mask' 0 '' '' $null '' $_.Exception.Message |
            Add-Content -LiteralPath $log -Encoding UTF8 -ErrorAction SilentlyContinue
    }
    if ($rc -eq 0) { $rc = 1 }
} finally {
    if ($configHandle) { $configHandle.Dispose() }
    if ($identity) { $identity.Dispose() }
}
& $writeUedtError $stage $rc $log $reason $failure $stderr
exit $rc
