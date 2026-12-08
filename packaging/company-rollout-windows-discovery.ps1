function Get-UedtRolloutFile([string]$Path) {
    if ($Path -notmatch '^[A-Za-z]:[\\/]' -or $Path.Contains('"')) { throw '로컬 절대 파일 경로를 확인하세요.' }
    $item = Get-Item -LiteralPath $Path -Force -ErrorAction Stop
    if ($item.PSIsContainer) { throw '파일 경로를 확인하세요.' }
    for ($entry = $item; $entry; $entry = $(if ($entry -is [IO.FileInfo]) { $entry.Directory } else { $entry.Parent })) {
        if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw '링크 없는 파일 경로를 사용하세요.' }
    }
    $item.FullName
}

function Get-UedtRolloutShortcuts {
    $names = 'DesktopDirectory','CommonDesktopDirectory','Programs','CommonPrograms'
    $folders = $names | ForEach-Object { [Environment]::GetFolderPath($_) } |
        Where-Object { $_ -and (Test-Path -LiteralPath $_ -PathType Container) } | Sort-Object -Unique
    $pending = [Collections.Generic.Queue[string]]::new()
    foreach ($folder in $folders) { $pending.Enqueue($folder) }
    while ($pending.Count) {
        $folder = $pending.Dequeue()
        if ((Get-Item -LiteralPath $folder -Force -ErrorAction Stop).Attributes -band [IO.FileAttributes]::ReparsePoint) { continue }
        Get-ChildItem -LiteralPath $folder -Filter '*.lnk' -File -ErrorAction Stop
        foreach ($child in Get-ChildItem -LiteralPath $folder -Directory -ErrorAction Stop) {
            $pending.Enqueue($child.FullName)
        }
    }
}

function Resolve-UedtRolloutDevice([string]$Account, [string]$Launcher, [string]$Config) {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $log = '-'
    try {
        $local = Get-Item -LiteralPath ([Environment]::GetFolderPath('LocalApplicationData')) -Force -ErrorAction Stop
        for ($entry = $local; $entry; $entry = $entry.Parent) {
            if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw '로그 폴더 경로를 확인하세요.' }
        }
        $folder = Join-Path $local.FullName ('uedt-discovery-' + [guid]::NewGuid().ToString('N'))
        $acl = [Security.AccessControl.DirectorySecurity]::new()
        $acl.SetAccessRuleProtection($true, $false)
        $rule = [Security.AccessControl.FileSystemAccessRule]::new(
            $identity.User, 'FullControl', 'ContainerInherit,ObjectInherit', 'None', 'Allow')
        $acl.AddAccessRule($rule)
        [void][IO.Directory]::CreateDirectory($folder, $acl)
        $log = Join-Path $folder 'discovery.log'
        "account=$($identity.Name)" | Set-Content -LiteralPath $log -Encoding utf8 -ErrorAction Stop
        if ($Account -and $identity.Name -ine $Account) { throw '지정된 Windows 사용자로 로그인하세요.' }
        if ($Launcher) { $Launcher = Get-UedtRolloutFile $Launcher }
        if ($Config) { $Config = Get-UedtRolloutFile $Config }

        $shell = New-Object -ComObject WScript.Shell -ErrorAction Stop
        $candidates = @(
            foreach ($shortcut in Get-UedtRolloutShortcuts) {
                try {
                    $link = $shell.CreateShortcut((Get-UedtRolloutFile $shortcut.FullName))
                    if (!$link.TargetPath -or (Split-Path -Leaf $link.TargetPath -ErrorAction Stop) -ine 'UeDtLauncher.exe') { continue }
                    $argsFound = [regex]::Matches($link.Arguments, '(?:^|\s)--config(?:\s+|=)(?:"([^"]+)"|(\S+))')
                    if ($argsFound.Count -ne 1) { throw '바로가기의 --config 값을 하나 확인하세요.' }
                    $path = if ($argsFound[0].Groups[1].Success) { $argsFound[0].Groups[1].Value } else { $argsFound[0].Groups[2].Value }
                    $exe = Get-UedtRolloutFile $link.TargetPath
                    $settings = Get-UedtRolloutFile $path
                    if (($Launcher -and $Launcher -ine $exe) -or ($Config -and $Config -ine $settings)) { continue }
                    if ((Get-Acl -LiteralPath $settings -ErrorAction Stop).GetOwner([Security.Principal.SecurityIdentifier]) -ne $identity.User) {
                        throw '설정 파일 소유자가 실행 계정과 다릅니다.'
                    }
                    "shortcut=$($shortcut.FullName) launcher=$exe config=$settings" |
                        Add-Content -LiteralPath $log -Encoding utf8 -ErrorAction Stop
                    [pscustomobject]@{ Account = $identity.Name; Launcher = $exe; Config = $settings; Log = $log }
                } catch {
                    "rejected shortcut=$($shortcut.FullName) reason=$($_.Exception.Message)" |
                        Add-Content -LiteralPath $log -Encoding utf8 -ErrorAction Stop
                }
            }
        )
        $unique = @($candidates | Sort-Object -Property Launcher,Config -Unique)
        if ($unique.Count -ne 1) { throw "등록 런처와 설정 후보 $($unique.Count)개. 정확히 한 개가 필요합니다." }
        $unique[0]
    } catch {
        if ($log -ne '-') { $_ | Out-String | Add-Content -LiteralPath $log -Encoding utf8 -ErrorAction SilentlyContinue }
        Write-Host "❌ 등록 바로가기 확인 실패 · 로그 $log"
    } finally { $identity.Dispose() }
}
