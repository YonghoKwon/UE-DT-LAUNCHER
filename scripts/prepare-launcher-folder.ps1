param(
    [string]$LauncherFolder,
    [string]$RunAsAccount
)

& {
    param([string]$Folder, [string]$Account)
    $ErrorActionPreference = 'Stop'
    try {
        $source = '__UE_DT_ACL_SOURCE__'
        $savedFolder = '__UE_DT_ACL_FOLDER__'
        $savedAccount = '__UE_DT_ACL_ACCOUNT__'
        $prepare = $savedFolder.StartsWith('__')
        if ($prepare) {
            if ([string]::IsNullOrWhiteSpace($Folder) -or [string]::IsNullOrWhiteSpace($Account)) {
                throw 'Use -LauncherFolder and -RunAsAccount.'
            }
            $sid = ([Security.Principal.NTAccount]::new($Account)).Translate([Security.Principal.SecurityIdentifier]).Value
        } else {
            if ($Folder -or $Account) { throw 'This repair file is bound to one launcher folder and account.' }
            $Folder = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($savedFolder))
            $sid = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($savedAccount))
        }
        $code = if ($source.StartsWith('__')) {
            Get-Content -LiteralPath (Join-Path $PSScriptRoot 'WindowsLauncherFolderAcl.cs') -Raw -Encoding UTF8
        } else {
            [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($source))
        }
        if (-not ('UeDtLauncher.WindowsLauncherFolderAcl' -as [type])) { Add-Type -TypeDefinition $code }
        [void][UeDtLauncher.WindowsLauncherFolderAcl]::Apply($Folder, $sid, $prepare)
        Write-Output ("{0} 업데이트 폴더 권한 확인 완료 · {1}" -f [char]0x2705, $Folder)
    } catch {
        $reason = $_.Exception.GetBaseException().Message -replace '[\r\n]+', ' '
        Write-Output ("{0} 업데이트 폴더 권한 확인 실패 · {1}" -f [char]0x274C, $reason)
    }
} $LauncherFolder $RunAsAccount
