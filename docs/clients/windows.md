# Windows 일반 PC에서 DT Launcher 사용

승인된 일반 portable ZIP으로 처음 설치하거나 이미 등록한 Windows PC에서 앱을 관리할 때 사용합니다. 공용 폴더 배치와 수동 교체는 [Windows 관리자 안내](windows-support.md)를 사용합니다. MSI 설치는 [관리형 PC 안내](managed.md)를 따릅니다.

| 준비할 값 | 확인하는 곳 |
|---|---|
| 사용자 계정 | 실제 앱을 실행할 계정으로 로그인하고 PowerShell에서 `whoami` |
| 런처 ZIP · 등록 프로필 · 지문 · PC 이름 | 배포 담당자가 준 일반 ZIP, `company-enrollment.json`, 공개키 지문과 등록 이름 |
| 런처와 앱을 둘 위치 | 탐색기 또는 `Get-PSDrive -PSProvider FileSystem`으로 로컬 NTFS 드라이브와 여유 공간 확인 |
| 현재 런처 버전 | **설정 → 정보**. 앱 버전은 상세 화면의 **설치된 버전**과 **권장 버전** |

## 시작과 바로가기

**Windows PC · 실제 사용자 계정**에서 진행합니다.

### 등록과 승인 순서

<picture>
  <source media="(max-width: 560px) and (prefers-color-scheme: dark)" srcset="../diagrams/enrollment-phone-dark.png">
  <source media="(max-width: 560px)" srcset="../diagrams/enrollment-phone.png">
  <source media="(prefers-color-scheme: dark)" srcset="../diagrams/enrollment-dark.png">
  <img width="900" src="../diagrams/enrollment-light.png" alt="사용자, 런처, 운영자와 서버가 공개 등록 요청과 승인을 처리하는 순서">
</picture>

1. 승인 ZIP을 기존 런처가 없는 최종 폴더에 풉니다. 배포 담당자가 SHA-256 비교를 요청하면 `Get-FileHash -Algorithm SHA256`으로 ZIP을 확인합니다. `UeDtLauncher.exe`를 엽니다.
2. **Windows 런처 처음 설정**에서 **현재 런처 위치**를 확인합니다. 관리자가 준 프로필을 **프로필 파일 선택**으로 열거나 `UeDtLauncher.exe` 옆에서 찾은 프로필을 선택한 뒤 **등록 계속**을 누릅니다. **나중에**를 선택했으면 **이 PC 등록**으로 돌아올 수 있습니다.
3. **프로필 발급 출처 확인**에서 공개키 지문을 대조합니다. 받은 PC 이름으로 **등록 요청 만들기**를 누른 뒤 **공개 요청 파일 만들기**를 선택합니다.
4. **폴더 열기**에서 선택된 `.enroll.json`만 운영자에게 보냅니다. 이 PC의 키와 등록 세션은 그대로 둡니다. 승인 통보를 받으면 **전달 후 등록 확인**을 누릅니다.
5. 등록이 완료되면 런처가 실행 중인 런처를 서버의 서명된 버전·커밋·파일 정보와 대조합니다. **바로가기 만들기**, **업데이트 확인**을 마칩니다. 처음 안내에서 **시작하기**를 누르면 프로그램 화면이 열립니다.

- **정상 결과** — 등록 확인이 끝나고 바로가기에서 프로그램 화면을 열 수 있습니다.
- **안 되면** — 설치 위치가 차단되면 이 사용자만 쓸 수 있는 로컬 폴더에 다시 풉니다. 등록이 끝났으나 실행 파일 확인이 실패하면 설치를 반복하기 전에 운영자에게 지원 ID를 보내고 승인된 게시본과 열람 권한을 확인합니다.

### 등록이 거절된 경우

1. 공개 파일을 만들기 전에는 **요청 다시 만들기**로 초안을 되돌립니다. 이미 보냈다면 **전달 후 등록 확인**을 먼저 실행하고 운영자가 보낸 **서버 거절 결과**를 받습니다.
2. **서버 거절 결과 입력**에서 해당 요청과 일치하는 결과를 확인한 뒤 **요청 다시 만들기**에서 새 PC 이름을 입력합니다.

- **정상 결과** — 새 `.enroll.json`을 보내고 승인 뒤 등록을 확인할 수 있습니다.
- **안 되면** — 아직 승인 대기 중이면 같은 요청을 사용합니다. 거절 결과가 다른 요청에 속하면 운영자에게 원래 요청의 결과를 확인합니다.

### 새 등록으로 교체

기존 등록을 잃었거나 다른 등록이 필요하면 운영자에게 새 PC 이름을 받습니다. 사용 중이거나 폐기된 이름은 다시 쓸 수 없습니다.

1. 런처와 UE 앱을 닫고 기존 설정·세션·키와 사용자 데이터를 보존합니다. Windows에서는 EXE 폴더만 지워도 `%LOCALAPPDATA%\UE-DT Launcher\profiles\<hash>\`에 등록 설정이 남을 수 있습니다. 같은 경로와 에디션으로 실행하면 그 등록을 다시 읽을 수 있습니다.
2. 새 폴더를 쓰거나 기존과 다른 `--config` 경로를 지정해 [처음 등록](#등록과-승인-순서)을 진행합니다. Linux에서 다른 등록으로 바꿀 때도 별도 설정과 세션 폴더를 사용합니다.
3. 새 등록에서 다운로드와 실행을 확인한 뒤 이전과 새 등록 ID를 운영자에게 전달합니다.

- **정상 결과** — 새 등록으로 승인된 앱의 설치와 실행을 확인할 수 있습니다.
- **안 되면** — 기존 설정과 키를 보존하고 지원 정보를 전달합니다. 제거 결과가 **일부 남음**이면 먼저 남은 경로를 확인합니다. 정상 제거 뒤에도 서버 등록은 남습니다.

### 바로가기가 열리지 않는 경우

1. 바탕 화면과 시작 메뉴의 링크를 각각 확인합니다. 등록 단계의 **바로가기 만들기**는 같은 등록임을 확인한 기존 링크를 백업 후 교체할 수 있습니다. 손상되었거나 대상과 설정을 확인할 수 없는 링크 및 다른 등록을 여는 링크는 보존합니다.
2. 결과에 나온 경로와 새 링크 이름을 확인합니다.

- **정상 결과** — 새 링크로 열었을 때 의도한 등록이 표시됩니다.
- **안 되면** — 앱 창이 다른 설정으로 열려 있으면 알림 영역에서 **완전 종료**한 뒤 올바른 링크를 엽니다. 경로 조회와 수동 복구는 [Windows 관리자 안내](windows-support.md#바로가기-조회와-재생성)를 참고하세요.

## 설치와 실행

1. **내 프로그램**에서 앱을 엽니다. 빈 목록이면 **프로그램 목록 다시 확인**을 누릅니다. 여전히 비어 있으면 운영자에게 등록 트랙과 권장판 지정을 확인하세요.
2. **설치** 또는 **업데이트**를 누릅니다. 진행 상태가 바뀌는 동안 기다립니다. 완료 후 **실행**을 눌러 앱을 시작합니다.
3. **권장 버전이 바뀌었습니다**가 보이면 표시된 버전으로 변경하거나 **나중에**를 선택합니다. 이전 앱이 실행 중이면 정상 종료합니다.

- **정상 결과** — 상세 화면의 **설치된 버전**이 선택한 버전으로 표시되고 **실행**에서 앱이 열립니다.
- **안 되면** — 앱 실행이 실패하면 [연결 점검](#연결-점검)으로 이동합니다.

## 프로젝트 설치 위치

첫 설치 전에는 **설치 위치 → 변경**에서 사용자에게 쓰기 권한이 있는 로컬 폴더를 지정합니다. 설치한 앱을 옮기려면 먼저 프로그램을 완전히 종료합니다. 새 폴더와 버전을 확인하고 **다시 설치** 또는 **새 위치에 다시 설치**를 선택합니다.

- **정상 결과** — 검증이 끝나면 **설정 → 설치된 3D 앱**에 새 경로가 표시됩니다. 기존 파일과 사용자 데이터는 보존합니다. 이전 폴더를 정리하기 전에 새 위치에서 앱을 실행합니다.
- **안 되면** — 중단 시 **이어서 진행**을 사용합니다. **복구 필요**가 뜨면 표시된 버전의 **파일 복구**를 실행합니다. 되돌릴 때는 이전 경로와 버전을 확인하고 같은 위치 변경 절차를 사용합니다.

### 단순 폴더에서 직전 버전 복원

단순 폴더를 사용하는 프로젝트에서 직전 설치가 보관돼 있으면 **설치 위치 → 백업 복원**을 사용할 수 있습니다. 단순 폴더를 교체할 때 직전 설치는 `<폴더>.previous`에 둡니다. 더 오래된 보관본에 별도 파일이나 변경된 기록이 있으면 `<폴더>.preserved-…`에 남기고 경로를 표시합니다.

1. 프로그램과 관련 스트리밍을 정상 종료합니다.
2. **설치 위치 → 백업 복원**을 누릅니다. 확인 화면에 표시된 직전 버전을 확인하고 **백업 복원**을 선택합니다. 별도 파일 목록이 표시되면 보존 내용을 확인하고 계속할 때만 승인합니다.

- **정상 결과** — 실행 전에 **상태 확인**으로 설치된 버전이 복원할 버전과 일치하는지 확인합니다. 별도 파일이 보존됐다면 표시된 경로를 기록합니다.
- **안 되면** — 복원이 중단되었거나 결과를 확인할 수 없으면 폴더와 교체 기록을 보존하고 복원을 반복하지 않습니다. 같은 설정의 다음 설치는 교체 기록을 먼저 복구한 뒤 선택한 배포를 적용할 수 있습니다. 설치 전에 목표 버전을 확인하고, 현재 설치와 복원 대상 버전을 대조한 뒤 새 복원이 필요한지 결정합니다.

## 런처 업데이트

**알림 영역 → 새 버전 확인**으로 런처 업데이트를 확인합니다. 적용 안내가 나오면 실행 중인 작업을 마친 뒤 재시작합니다. 1.2.0 이상은 승인된 1.2.3 배포로 바로 업데이트할 수 있습니다.

- **정상 결과** — 재시작 뒤 **설정 → 정보**에 승인된 버전이 표시됩니다.
- **안 되면** — 새 슬롯의 시작 확인이 실패하면 기존 정상 런처로 돌아갑니다. **설정 → 정보**에서 실제 실행 버전을 확인하고 [업데이트 진단](../troubleshooting.md#런처-자동-업데이트)을 사용합니다.

### 알림 영역

창을 봐야 할 때는 알림 영역에서 런처를 엽니다. 종료가 필요하면 **완전 종료**를 선택합니다. 설치가 진행 중이면 **계속 설치**, **설치 중단 후 종료** 또는 표시된 **작업이 끝나면 종료** 중 상황에 맞게 선택합니다.

## 휴대용 런처 제거

1. 사용 중인 앱을 닫습니다. **설정 → 일반 → 런처 제거**를 누릅니다. 런처 폴더에 `uninstall-launcher.cmd`가 있으면 같은 확인 창을 열 수 있습니다.
2. 기본 계획을 확인합니다. 3D 앱과 지원 로그는 기본으로 남습니다. 필요한 경우에만 각 항목을 추가하고 **자세히**에서 경로와 사유를 확인합니다.
3. 완료 창에서 결과를 확인합니다.

- **정상 결과** — 계획에서 지정한 항목을 제거합니다. 사용자가 만든 폴더, 소유를 확인하지 못한 파일과 서버 등록은 보존합니다. 폐기가 필요하면 PC 이름을 운영자에게 전달합니다.
- **안 되면** — **일부 남음**이면 남은 경로를 확인하고 파일을 쓰는 앱을 닫은 뒤 **다시 시도**합니다. 다시 설치할 때는 승인 ZIP과 등록 프로필을 받습니다.

## 연결 점검

**연결 진단** 또는 **상태 확인**을 누릅니다. 글자 크기나 고대비는 **설정 → 화면**에서 바꾸고 **변경사항 저장**을 누릅니다.

- **정상 결과** — 연결 진단에 서버 응답이 표시되고 프로그램 상태가 갱신됩니다.
- **안 되면** — **설정 → 정보 → 지원 정보 복사**에서 지원 ID와 결과를 확인한 뒤 운영자에게 전달합니다. [문제 해결](../troubleshooting.md)

<a id="수동-교체-자동-검증-블록"></a>

<details>
<summary>수동 교체 자동 검증 블록</summary>

이 블록은 수동 교체 절차를 검사하는 자동화용입니다. 일반 사용자는 위 안내만 따르면 됩니다.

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
```

```powershell
$previousPreference = $ErrorActionPreference
$ErrorActionPreference = 'Stop'
$rc = 1
try {
    # 확인한 EXE 교체
    if (!(Test-Path -LiteralPath $Target -PathType Leaf)) { throw '기존 실행 파일 경로를 확인하세요.' }
    if ((Split-Path -Leaf $Target) -ne $ExeName) { throw '대상 에디션을 확인하세요.' }
    $Stamp = [Guid]::NewGuid().ToString('N')
    $Pending = $Target + '.staged-' + $Stamp
    $Backup = $Target + '.previous-' + $Stamp
    [IO.File]::Copy($Candidate, $Pending, $false)
    [IO.File]::Replace($Pending, $Target, $Backup)
    $Backup
    $global:LASTEXITCODE = $null
    & $Target --build-info | Out-Host
    if ($null -ne $global:LASTEXITCODE) { $rc = $global:LASTEXITCODE }
    if ($null -eq $global:LASTEXITCODE -or $rc -ne 0) { throw '교체한 실행 파일의 빌드 정보를 읽을 수 없습니다. 아래 원복을 확인하세요.' }
    $rc = 0
} catch { & $writeUedtError 'replace' $rc '-' '' $_ } finally {
    $ErrorActionPreference = $previousPreference
    $global:LASTEXITCODE = $rc
}
```

</details>
