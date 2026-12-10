# 서버와 portable 런처 반영

빌드 담당자는 승인 커밋과 실제 자산으로 공개 `UPDATE-GUIDE-<버전>.md`를 생성합니다. 비공개 장비 값을 사용하면 같은 구조의 `COMPANY-UPDATE-<버전>.md` 한 파일을 별도 보호 폴더에 저장합니다. [가이드 생성 절차](../development/company-release.md#장비-값이-포함된-가이드-만들기)

저장소에는 조립 후보의 [1.1.7 공개 가이드](../guides/UPDATE-GUIDE-1.1.7.md)가 있습니다. 실제 반영에는 승인된 산출물과 함께 받은 가이드의 대상 커밋과 해시를 사용하세요. 1.2.0 가이드는 목차에서 장으로 이동하고 각 단계의 복사 블록을 표시된 순서대로 실행합니다. **출력 예시**는 실행 뒤 화면과 대조합니다.

| 장 | 담당자와 실행 위치 | 완료 조건 |
|---|---|---|
| 1. 패키징 서버 업데이트 | 비root 운영 계정의 Bash | FTP 바이너리 반입, 승인 도구 준비, 값 세팅, preflight·apply·verify 성공 |
| 2. 패키징 서버 초기 세팅 | 운영 계정의 Bash와 nginx 관리자 터미널 | 승인 번들 설치, nginx 인계와 공개·loopback 확인 |
| 3. 런처 Linux 업데이트 | 등록 계정의 로그인 Bash | 기존 런처에서 활성판 확인 및 온라인 진단 성공 |
| 4. 런처 Linux 처음 세팅 | 새 PC 사용자의 Bash | 승인 ZIP 설치, 등록, 온라인 진단과 실행. 수동 배포 경로가 있으면 전환 후 설치 검증 |
| 5. 런처 Windows 업데이트 | 등록 사용자의 런처 화면 | 트레이에서 준비 및 재시작, 업데이트 확인 결과의 활성판·온라인 연결 성공 |
| 6. 런처 Windows 처음 세팅 | 새 PC 사용자와 Windows PowerShell 5.1 | 승인 ZIP 배치, 등록과 바로가기, 연결·실행 확인 |
| 7. 주의사항 | 각 장비 담당자 | 승인 해시, 접근·입력·로그 보호, 실제 DT 동작 확인 |
| 8. 3D 앱 패키지 올리기와 등록 | 개발 PC, 비root 서버 운영 계정의 Bash, 등록 PC | FTP 완료 폴더 반입, 접수·승인, 정확한 버전 검증, 권장판 지정 및 등록 PC 다운로드 |

## 서버 한 줄 반영

생성 가이드 1장을 사용합니다. 서버 번들과 해시는 운영 계정 홈의 반입 폴더에 올리고 OS별 자체 업데이트 ZIP과 메타데이터는 각 전용 FTP 폴더에 올립니다. `su -`로 승인 계정에 로그인합니다. 후보를 처음 반영할 때 1장 2단계의 준비 블록으로 승인 번들의 외부 SHA-256과 필요한 도구의 내부 해시를 확인합니다. 도구는 홈의 `uedt-tools-<버전>-<번들 SHA-256>`에 보관되고 이후 블록에서도 같은 해시를 대조합니다. 새 SSH 세션에서는 값 블록을 다시 실행합니다. 런처 반입 파일을 승인 해시로 대조해 홈 반입 폴더에 준비합니다. 사전 점검이 출력한 **관리자 검토 대상**을 전달하세요. `apply` 블록을 단독으로 붙여넣고 버전·해시·대상을 대조한 뒤 승인합니다. 화면이 요청할 때만 키 백업 암호를 입력합니다. 완료 후 암호화한 키 백업을 승인된 외부 저장소에 보관하고 `verify`의 실행 서비스와 OS별 권장판 확인 결과를 기록하세요.

직전 설정을 생략하면 처음에 매니페스트가 일치하는 설정 하나를 찾습니다. 후보 개수가 다르면 로그의 후보와 승인 설정을 대조합니다. 반영을 재개하거나 결과를 확인할 때는 단계 기록에 결속된 설정과 해시를 재검증합니다. 원복은 운영 책임자가 승인한 뒤 [서버 원복 절차](server.md#업데이트와-원복)로 진행합니다.

## Linux와 Windows 런처 확인

[Linux 업데이트](../clients/linux.md#런처-업데이트)는 같은 등록에서 `run --no-launch`를 두 번 실행합니다. 생성 가이드의 확인 도구가 승인 기록과 실제 활성 파일의 해시를 확인한 뒤 `update-check`로 온라인 연결을 점검합니다. 기존 1.1.5 기본 파일의 조회 명령 미지원은 활성 슬롯의 보호된 기록으로 확인합니다.

Linux의 `OK active=… doctor=ok log=…`에서 승인 버전과 온라인 점검을 확인합니다. [Windows 업데이트](../clients/windows.md#반영-확인)에서는 트레이 **새 버전 확인**, **완전 종료**, 같은 바로가기 재시작 순서로 적용합니다. 새 창에서 **업데이트 확인**을 눌러 버전, 전체 커밋, 활성 슬롯 검증과 온라인 연결을 확인하세요. 실패하면 다음 장비 진행을 멈추고 Linux 오류 묶음 또는 Windows 결과 창의 지원 ID를 전달합니다. 공용 경로의 폴더 권한은 해당 소유자 또는 관리자가 확인하세요. 최초 설치는 2·4·6장과 [PC 등록](../enrollment.md#portable-등록)을 따릅니다.

## Linux 런처 로그 정리

승인된 Release의 반영 가이드에서 Linux 등록 계정으로 3장 2단계의 값 세팅 블록을 실행한 뒤 같은 Bash에서 7장 1단계의 Linux 로그 정리 블록을 실행하세요. 이 블록은 승인된 활성 실행 파일을 찾아 정리 대상을 보여 줍니다. 미리보기만 하려면 Enter를 누르고, 표시된 대상의 삭제를 승인할 때만 `y`를 입력하세요.

## 자동 업데이트 실패 시 직접 교체

알림 영역에서 **완전 종료**하고 승인된 일반용 ZIP과 승인 채널의 SHA-256을 준비하세요. 활성·대기·시험 슬롯이 남아 있으면 먼저 해당 업데이트를 진단합니다. 바로가기의 실제 EXE와 설정을 확인하고 현재 설정·바로가기·설치 데이터를 보관합니다. 등록 사용자의 Windows PowerShell 5.1에 해당 PC의 값 블록만 붙여넣습니다. 공개 예시의 값은 실제 장비 값으로 채웁니다.

```powershell
$V = '1.1.7'
$UedtRecoveryDevice = $null
$Launcher = 'C:\DT\Launcher\UeDtLauncher.exe'
$Zip = 'D:\Transfer\launcher-win-x64.zip'
$ApprovedZipSha256 = ''
$CheckLogDir = Split-Path -Parent $Zip
```

같은 PowerShell에서 아래 블록으로 EXE를 검증하고 교체합니다. 현재 기본 EXE는 백업 파일에 보존됩니다. 원복이 승인되면 이어지는 복원 블록을 같은 PowerShell에서 실행합니다.

```powershell
$writeUedtError = {
param([string]$Stage, [int]$Code, [string]$Log, [string]$Reason,
      [System.Management.Automation.ErrorRecord]$Failure, [string]$DetailLog)

$utf8 = [Text.UTF8Encoding]::new($false)
$word = '(?:"(?:\\.|[^"\\])*"|''[^'']*''|\\[^\r\n]|[^\s''"\\])+'
$option = '(?i)((?:--[\w-]*(?:password|passwd|passphrase|passcode|token|secret|authorization|private-key|signing-key)|(?<!\S)-pass(?:in|out))\b(?:[ \t]*=[ \t]*|\s+))(' + $word + ')'
$fields = '[\w.-]*(?:password|passwd|passphrase|passcode|token|secret|private[-_ ]?key|signing[-_ ]?key)(?:[-_]?pem)?|authorization|signature(?:-input)?|(?:x-ue-dt-)?challenge|암호|비밀번호'
$field = '(?im)(?=\b(?:' + $fields + ')\b["'']?(?:[ \t]*[:=][ \t]*(?:\r?\n[ \t]*)?|[ \t]+)([^\r\n]+))'
$tokenParser = [regex]::new('\G' + $word)
$authorization = '(?im)\bauthorization\b["'']?(?:[ \t]*[:=][ \t]*|[ \t]+)([^\r\n]*(?:\r?\n[ \t]+[^\r\n]*)*)'
$pem = '(?is)-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY-----.*?(?:-----END (?:[A-Z0-9]+ )*PRIVATE KEY-----|\z)'

function Normalize-UedtText([string]$Text) {
    $Text = $Text -replace '\x1b\[[0-?]*[ -/]*[@-~]', ''
    [regex]::Replace($Text, '\\u00([2-7][a-fA-F0-9])', {
        param($escape)
        [string][char][Convert]::ToInt32($escape.Groups[1].Value, 16)
    })
}

function Get-UedtSecretSpellings([string]$Text) {
    $Text = Normalize-UedtText $Text
    $tokens = [Collections.Generic.List[string]]::new()
    foreach ($match in [regex]::Matches($Text, $option)) { $tokens.Add($match.Groups[2].Value) }
    foreach ($match in [regex]::Matches($Text, $field)) {
        $tail = $match.Groups[1].Value.Trim()
        if ($tail) { $tail }
        $value = $tokenParser.Match($tail)
        if ($value.Success) { $tokens.Add($value.Value) }
    }
    foreach ($token in $tokens) {
        if ($token.StartsWith('"') -and $token.EndsWith('"')) { $token.Substring(1, $token.Length - 2) }
        if ($token -cmatch '^''(?:[^'']|'''')*''$') {
            $raw = $token.Substring(1, $token.Length - 2).Replace("''", "'")
        } else {
            $fragments = [regex]::Matches($token, '"(?:\\.|[^"\\])*"|''[^'']*''|\\[^\r\n]|[^''"\\]+')
            $raw = -join $(foreach ($fragment in $fragments) {
                $word = $fragment.Value
                if ($word.StartsWith("'") -or $word.StartsWith('"')) {
                    $word.Substring(1, $word.Length - 2)
                } elseif ($word.StartsWith('\')) {
                    $word.Substring(1)
                } else { $word }
            })
        }
        if ($raw) {
            $posixQuote = "'" + [char]34 + "'" + [char]34 + "'"
            $token
            $raw
            "'" + $raw.Replace("'", "''") + "'"
            "'" + $raw.Replace("'", $posixQuote) + "'"
        }
    }
    foreach ($match in [regex]::Matches($Text, $authorization)) {
        foreach ($entry in ($match.Groups[1].Value -split '\r?\n')) {
            $value = $entry.Trim()
            if (!$value) { continue }
            $value
            $value -replace '^(?:basic|bearer)\s+', ''
            if ($value -match '^("(?:\\.|[^"\\])*"|''[^'']*'')') { $Matches[1].Substring(1, $Matches[1].Length - 2) }
        }
    }
    foreach ($pattern in '(?i)\bbearer[ \t]+(\S+)', '(?i)(?:https?|wss?|ftp)://([^/@\s]+)@') {
        foreach ($match in [regex]::Matches($Text, $pattern)) { $match.Groups[1].Value }
    }
    foreach ($match in [regex]::Matches($Text, $pem)) { $match.Value }
}

function Protect-UedtText([string]$Text, [string]$SecretPattern) {
    $Text = Normalize-UedtText $Text
    if ($SecretPattern) { [regex]::Replace($Text, $SecretPattern, '<redacted>') } else { $Text }
}

function Read-UedtLog([string]$Path) {
    if (!$Path -or $Path -eq '-') { return }
    try {
        $item = Get-Item -LiteralPath $Path -Force -ErrorAction Stop
        if (!$item.PSIsContainer -and !($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            [IO.File]::ReadAllText($item.FullName, $utf8)
        }
    } catch {}
}

function Write-UedtPrivateLog([string]$Path, [string]$Text) {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    try {
        $acl = [Security.AccessControl.FileSecurity]::new()
        $acl.SetAccessRuleProtection($true, $false)
        $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($identity.User, 'FullControl', 'Allow'))
        $stream = [IO.FileStream]::new($Path, 'CreateNew', 'WriteData', 'None', 4096, 'None', $acl)
        try {
            $bytes = $utf8.GetBytes($Text)
            $stream.Write($bytes, 0, $bytes.Length)
        } finally { $stream.Dispose() }
    } finally { $identity.Dispose() }
}

function Limit-UedtLine([string]$Line) {
    $Line = ($Line -replace '\p{C}', ' ').Trim()
    if ($Line.Length -gt 200) { return ($Line.Substring(0, 199) + '…') }
    $Line
}

$original = Read-UedtLog $Log
$details = if ($DetailLog) { Read-UedtLog $DetailLog } else { $original }
if ($Failure) {
    $exception = $Failure.Exception.GetBaseException()
    $exceptionText = '{0}: {1}' -f $exception.GetType().Name, $exception.Message
    if (!$Reason) { $Reason = $exceptionText }
    $details = $details + "`n" + $exceptionText
}
$seed = @($original, $details, $Reason) -join "`n"
$pattern = (Get-UedtSecretSpellings $seed | Where-Object { $_ } | Sort-Object Length -Descending |
    ForEach-Object { [regex]::Escape($_) }) -join '|'
$lines = @((Protect-UedtText $details $pattern) -split '\r?\n' | ForEach-Object { Limit-UedtLine $_ } |
    Where-Object { $_ -and $_ -notmatch '^(?:[\w-]+ rc=|exit )-?\d+$' } | Select-Object -Last 10)
$cause = if ($Reason) { (Protect-UedtText $Reason $pattern) -split '\r?\n' | Select-Object -First 1 } else { $lines | Select-Object -Last 1 }
if (!$cause) { $cause = '표시할 세부 원인이 없습니다.' }
$cause = Limit-UedtLine $cause

$share = '전달용 로그를 기록할 수 없습니다.'
try {
    if ($null -eq $original) {
        $Log = Join-Path ([IO.Path]::GetTempPath()) ('uedt-operator-error-' + [guid]::NewGuid().ToString('N') + '.log')
        $original = (@($cause) + $lines -join [Environment]::NewLine)
        Write-UedtPrivateLog $Log $original
    }
    $path = [IO.Path]::GetFullPath($Log) + '.share.log'
    Write-UedtPrivateLog $path (Protect-UedtText $original $pattern)
    $share = $path -replace '\p{C}', ' '
} catch {}

$block = @('===== 오류 (이 부분을 복사해서 전달) =====',
    "단계: $Stage   종료 코드: $Code", "원인: $cause") + @($lines | Where-Object { $_ -cne $cause }) +
    @("로그: $share", '===== 끝 =====')
$previousEncoding = [Console]::OutputEncoding
try {
    [Console]::OutputEncoding = $utf8
    [Console]::Error.WriteLine([Environment]::NewLine + ($block -join [Environment]::NewLine))
} finally { [Console]::OutputEncoding = $previousEncoding }
}
function New-LauncherCheckLog($Name) {
    Join-Path $CheckLogDir ($Name + '-' + [guid]::NewGuid().ToString('N') + '.log') -ErrorAction Stop
}
function Read-LauncherSlotState {
    if (!$Launcher) { throw '6단계에서 실제 바로가기를 확인하세요.' }
    $Path = Join-Path (Split-Path -Parent $Launcher) 'launcher-update-state\general.json'
    if (!(Test-Path -LiteralPath $Path -ErrorAction Stop)) { return }
    $Raw = Get-Content -Raw -LiteralPath $Path -Encoding utf8 -ErrorAction Stop
    $State = $Raw | ConvertFrom-Json -ErrorAction Stop
    if ($Raw -notmatch '^\s*\{' -or $State.schema -ne 1) { throw "슬롯 상태 파일 형식 확인 필요 · $Path" }
    foreach ($Slot in @($State.active,$State.pending,$State.trial)) {
        if ($null -ne $Slot -and ($Slot.version -notmatch '^\d+\.\d+\.\d+$' -or $Slot.manifestHash -notmatch '^[0-9a-f]{64}$')) { throw "슬롯 버전 또는 해시 확인 필요 · $Path" }
    }
    $State
}
function Write-LauncherCheckFailure($Failure, $Log, $Stage) {
    $rc = if ($Failure.Exception.Data.Contains('UedtExitCode')) { [int]$Failure.Exception.Data['UedtExitCode'] } else { 1 }
    $detail = $Failure.Exception.Data['UedtDetailLog']
    try {
        if ($Log) { $Failure | Out-String | Add-Content -LiteralPath $Log -Encoding utf8 -ErrorAction SilentlyContinue }
        & $writeUedtError $Stage $rc $Log '' $Failure $detail
    } finally { $global:LASTEXITCODE = $rc }
}
```

```powershell
$PreviousErrorAction = $ErrorActionPreference
$ErrorActionPreference = 'Stop'
function Read-LauncherBuild($Exe, $Name) {
    $Out = Join-Path $Work "$Name.json"
    $Err = Join-Path $Work "$Name.err.log"
    $Process = Start-Process -FilePath $Exe -ArgumentList '--build-info' -Wait -PassThru -RedirectStandardOutput $Out -RedirectStandardError $Err
    if ($Process.ExitCode -ne 0) {
        $failure = [InvalidOperationException]::new("$Name --build-info 실패.")
        $failure.Data['UedtExitCode'] = $Process.ExitCode
        $failure.Data['UedtDetailLog'] = $Err
        throw $failure
    }
    Get-Content -Raw -LiteralPath $Out -Encoding UTF8 | ConvertFrom-Json
}
function Assert-LauncherClosed {
    if (Get-Process -Name 'UeDtLauncher','UeDtLauncher.Developer' -ErrorAction SilentlyContinue) { throw '런처가 실행 중입니다. 트레이에서 완전 종료하세요.' }
}
function Assert-DirectReplacementAllowed {
    if ($UedtRecoveryDevice) {
        $Identity = [Security.Principal.WindowsIdentity]::GetCurrent()
        try {
            if ($Identity.Name -ine $UedtRecoveryDevice.Account) { throw '등록한 사용자로 로그인하세요.' }
            $RegisteredConfig = Get-Item -LiteralPath $UedtRecoveryDevice.Config -Force -ErrorAction Stop
            if ($RegisteredConfig.PSIsContainer) { throw '등록 설정 파일을 확인하세요.' }
            foreach ($ItemPath in @($UedtRecoveryDevice.Config, $Launcher)) {
                for ($Entry = Get-Item -LiteralPath $ItemPath -Force -ErrorAction Stop; $Entry;
                     $Entry = $(if ($Entry -is [IO.FileInfo]) { $Entry.Directory } else { $Entry.Parent })) {
                    if ($Entry.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw '링크 없는 등록 경로를 사용하세요.' }
                }
            }
            if ((Get-Acl -LiteralPath $RegisteredConfig.FullName -ErrorAction Stop).GetOwner([Security.Principal.SecurityIdentifier]) -ne $Identity.User) {
                throw '등록 설정 파일 소유자가 실행 계정과 다릅니다.'
            }
        } finally { $Identity.Dispose() }
    }
    $Slots = Read-LauncherSlotState
    if ($Slots.active -or $Slots.pending -or $Slots.trial) { throw '활성·대기·시험 슬롯이 있습니다. 자동 갱신과 슬롯 상태를 확인하세요.' }
}
$Work = $Backup = $ExpectedRestoreHash = $ExpectedFailedHash = $VerifiedDirectHash = $null
$ReplaceLog = $null
try {
    $ReplaceLog = New-LauncherCheckLog 'replace'
    Assert-LauncherClosed
    Assert-DirectReplacementAllowed
    if ($V -notmatch '^\d+\.\d+\.\d+$') { throw '대상 버전을 확인하세요.' }
    if (!(Test-Path -LiteralPath $Launcher -PathType Leaf) -or (Split-Path -Leaf $Launcher) -ne 'UeDtLauncher.exe') { throw '일반 런처의 EXE 경로를 확인하세요.' }
    $Work = Join-Path (Split-Path -Parent $Launcher) ('cu-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
    New-Item -ItemType Directory -Path $Work | Out-Null
    $Expected = $ApprovedZipSha256
    $Actual = (Get-FileHash -LiteralPath $Zip -Algorithm SHA256).Hash
    "expected=$Expected`nactual=$Actual" | Set-Content -LiteralPath (Join-Path $Work 'zip-hash.log')
    "work=$Work`nexpected=$Expected`nactual=$Actual" | Set-Content -LiteralPath $ReplaceLog -Encoding utf8
    if ($Expected -notmatch '^[0-9a-fA-F]{64}$' -or $Expected -ne $Actual) { throw '교체용 ZIP 해시가 일치하지 않습니다.' }
    $Unpacked = Join-Path $Work 'unpacked'
    $OldTemp, $OldTmp, $OldBundle = $env:TEMP, $env:TMP, $env:DOTNET_BUNDLE_EXTRACT_BASE_DIR
    try {
        $env:TEMP = $env:TMP = $Work
        $env:DOTNET_BUNDLE_EXTRACT_BASE_DIR = Join-Path $Work 'b'
        $Probe = Join-Path $Work 'probe.exe'
        [IO.File]::Copy($Launcher, $Probe, $false)
        $OriginalHash = (Get-FileHash -LiteralPath $Probe -Algorithm SHA256).Hash
        $Installed = Read-LauncherBuild $Probe 'bootstrap'
        $Previous = ($Installed.version -split '\+')[0]
        if ($Previous -notmatch '^\d+\.\d+\.\d+$' -or $Installed.edition -ne 'General' -or $Installed.platform -ne 'windows-x64') { throw "기본 EXE 빌드 확인 필요. 현재=$($Installed.version) $($Installed.edition) $($Installed.platform)" }
        Expand-Archive -LiteralPath $Zip -DestinationPath $Unpacked
        $Candidate = Join-Path $Unpacked 'UeDtLauncher.exe'
        $Build = Read-LauncherBuild $Candidate 'candidate'
        if (($Build.version -split '\+')[0] -ne $V -or $Build.edition -ne 'General' -or $Build.platform -ne 'windows-x64') { throw '후보의 버전, 일반 에디션 또는 Windows x64가 일치하지 않습니다.' }
        $CandidateHash = (Get-FileHash -LiteralPath $Candidate -Algorithm SHA256).Hash
        Assert-LauncherClosed
        Assert-DirectReplacementAllowed
        if ((Get-FileHash -LiteralPath $Launcher -Algorithm SHA256).Hash -ne $OriginalHash) { throw '점검 이후 기본 EXE가 변경됐습니다. 경로를 다시 확인하세요.' }
        if ($CandidateHash -eq $OriginalHash) {
            "✅ $V 이미 최신 · $ReplaceLog"
        } else {
            $BackupPath = "$Launcher.$Previous.bak"
            if (Test-Path -LiteralPath $BackupPath) { throw "기존 백업을 보존하세요. $BackupPath" }
            [IO.File]::Replace($Candidate, $Launcher, $BackupPath)
            $Backup = $BackupPath
            $ExpectedRestoreHash = $OriginalHash
            $ExpectedFailedHash = $CandidateHash
            if ((Get-FileHash -LiteralPath $Launcher -Algorithm SHA256).Hash -ne $CandidateHash) { throw '교체 후 EXE 해시 확인에 실패했습니다.' }
            "백업=$Backup`n복원 예상 SHA-256=$ExpectedRestoreHash`n교체본 예상 SHA-256=$ExpectedFailedHash" |
                Add-Content -LiteralPath $ReplaceLog -Encoding utf8
            "✅ $V EXE 교체 · 백업 $Backup · $ReplaceLog"
        }
        $VerifiedDirectHash = $CandidateHash
    $global:LASTEXITCODE = 0
    } finally {
        $env:TEMP = $OldTemp
        $env:TMP = $OldTmp
        $env:DOTNET_BUNDLE_EXTRACT_BASE_DIR = $OldBundle
    }
} catch { Write-LauncherCheckFailure $_ $ReplaceLog replace } finally { $ErrorActionPreference = $PreviousErrorAction }
```

**정상**은 `✅ EXE 교체`와 `UeDtLauncher.exe.<이전버전>.bak`, 또는 기본 EXE와 후보의 해시가 같을 때의 `✅ 이미 최신`입니다. 이미 최신이면 기본 EXE를 그대로 두고 백업도 만들지 않습니다. 기존 바로가기로 다시 실행하고 **설정 → 정보**에서 버전을 확인한 뒤 활성판 확인 또는 같은 설정의 온라인 진단을 같은 PowerShell에서 실행합니다. 이미 실행 중이라고 나오면 트레이로 돌아가 종료합니다. 해시·쓰기 권한 오류는 ZIP과 실제 사용자 경로를 확인합니다. 교체한 EXE의 시작이나 연결이 실패하고 복구가 승인되면 완전히 종료한 후 아래를 같은 PowerShell에서 실행합니다. 이전 파일을 복구하고 교체했던 파일도 보존합니다.

```powershell
$RestoreLog = $null
try {
    $RestoreLog = New-LauncherCheckLog 'restore'
    Assert-LauncherClosed
    Assert-DirectReplacementAllowed
    if (!$Backup -or !(Test-Path -LiteralPath $Backup -PathType Leaf)) { throw '이전 EXE 백업을 찾을 수 없습니다.' }
    $BeforeBackup = (Get-FileHash -LiteralPath $Backup -Algorithm SHA256).Hash
    $BeforeCurrent = (Get-FileHash -LiteralPath $Launcher -Algorithm SHA256).Hash
    "before backup=$BeforeBackup`nbefore current=$BeforeCurrent" | Set-Content -LiteralPath $RestoreLog -Encoding utf8
    if ($BeforeBackup -ne $ExpectedRestoreHash -or $BeforeCurrent -ne $ExpectedFailedHash) { throw '복원 전 백업 또는 현재 EXE 해시 불일치' }
    $Failed = $Launcher + '.failed-' + [guid]::NewGuid().ToString('N').Substring(0, 8)
    [IO.File]::Replace($Backup, $Launcher, $Failed)
    $AfterCurrent = (Get-FileHash -LiteralPath $Launcher -Algorithm SHA256).Hash
    $AfterSaved = (Get-FileHash -LiteralPath $Failed -Algorithm SHA256).Hash
    "after restored=$AfterCurrent`nafter saved=$AfterSaved`n복원=$Launcher`n교체본 보존=$Failed" |
        Add-Content -LiteralPath $RestoreLog -Encoding utf8
    if ($AfterCurrent -ne $BeforeBackup -or $AfterSaved -ne $BeforeCurrent) { throw '복원 후 두 EXE의 해시를 확인하세요.' }
    "✅ 이전 EXE 복원 · $RestoreLog"
    $global:LASTEXITCODE = 0
} catch { Write-LauncherCheckFailure $_ $RestoreLog restore }
```

복원 후 같은 바로가기로 시작해 **설정 → 정보**와 **연결 진단**을 확인합니다. 자동 업데이트 슬롯은 이 EXE 복원과 별개입니다. 이전 버전으로 돌아가지 않거나 다시 목표 버전이 준비되면 배포 운영자가 4단계의 권장판과 진단 로그를 확인합니다.
