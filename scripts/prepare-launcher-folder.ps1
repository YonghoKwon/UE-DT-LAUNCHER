param(
    [string]$LauncherFolder,
    [string]$RunAsAccount
)

$setExitCode = $PSCommandPath -and $MyInvocation.InvocationName -ne '.'
$success = & {
    param([string]$Folder, [string]$Account)
    $ErrorActionPreference = 'Stop'
    try {
        $savedFolder = '__UE_DT_ACL_FOLDER__'
        $savedAccount = '__UE_DT_ACL_ACCOUNT__'
        $prepare = $savedFolder -eq ('__UE_DT_ACL' + '_FOLDER__')
        if ($prepare) {
            if ([string]::IsNullOrWhiteSpace($Folder) -or [string]::IsNullOrWhiteSpace($Account)) {
                throw 'Use -LauncherFolder and -RunAsAccount.'
            }
            $sid = ([Security.Principal.NTAccount]::new($Account)).Translate([Security.Principal.SecurityIdentifier]).Value
        } else {
            if ($Folder -or $Account) { throw 'This repair file is bound to one launcher folder and account.' }
            $Folder = $savedFolder
            $sid = $savedAccount
        }
$code = @'
__UE_DT_ACL_SOURCE__
'@
        if ($code.Trim() -eq ('__UE_DT_ACL' + '_SOURCE__')) {
            $code = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'WindowsLauncherFolderAcl.cs') -Raw -Encoding UTF8
        }
        if (-not ('UeDtLauncher.WindowsLauncherFolderAcl' -as [type])) { Add-Type -TypeDefinition $code }
        [void][UeDtLauncher.WindowsLauncherFolderAcl]::Apply($Folder, $sid, $prepare)
        Write-Host ("{0} 업데이트 폴더 권한 확인 완료 · {1}" -f [char]0x2705, $Folder)
        return $true
    } catch {
        $reason = $_.Exception.GetBaseException().Message -replace '[\r\n]+', ' '
        Write-Host ("{0} 업데이트 폴더 권한 확인 실패 · {1}" -f [char]0x274C, $reason)
        return $false
    }
} $LauncherFolder $RunAsAccount
if ($setExitCode) {
    if ($success) { exit 0 }
    exit 1
}
