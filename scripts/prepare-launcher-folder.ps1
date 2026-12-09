param(
    [string]$LauncherFolder,
    [string]$RunAsAccount
)

$setExitCode = $PSCommandPath -and $MyInvocation.InvocationName -ne '.'
$writeUedtError = {
    & ([ScriptBlock]::Create((Get-Content -LiteralPath (Join-Path $PSScriptRoot 'operator-error.ps1') -Raw -Encoding UTF8))) @args
}
$success = & {
    param([string]$Folder, [string]$Account)
    $ErrorActionPreference = 'Stop'
    try {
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
} $LauncherFolder $RunAsAccount
if ($setExitCode) {
    if ($success) { exit 0 }
    exit 1
}
$global:LASTEXITCODE = if ($success) { 0 } else { 1 }
