# 서버와 portable 런처 반영

빌드 담당자는 승인된 커밋에서 공개 `UPDATE-GUIDE-<버전>.md`를 생성합니다. 장비 값 파일을 함께 주면 회사용 `COMPANY-UPDATE-<버전>.md`와 장비별 JSON이 별도 보호 폴더에 저장됩니다. 승인 버전과 커밋, 파일별 크기·해시, 서버 도구 준비용 Bash 블록은 생성한 가이드를 사용하세요. [로컬 빌드와 합성 값 파일](../development/company-release.md#장비-값이-포함된-가이드-만들기)

> ⚠️ SSH 접속마다 값 블록부터 실행하거나 값 파일을 지정하세요. 직접 로그인하거나 계정 전환 명령 `su - <계정>`을 단독으로 실행하고 운영 계정의 홈에서 작업합니다.

| 순서 | 담당자와 실행 위치 | 완료 조건 |
|---|---|---|
| 1. 반입 | 전송 담당자, 승인 자산 폴더와 FTP | 통합 SHA-256 확인, 서버 번들과 OS별 ZIP·메타데이터 반입 |
| 2. 사전 확인 | 비root 서버 운영 계정, Bash | `preflight` 성공과 로그, 관리자 검토 대상 확인 |
| 3. 반영 | 같은 운영 계정, 대화형 Bash | 버전·대상 확인과 승인, 키 백업, 반영 성공 |
| 4. 결과 확인 | 같은 운영 계정, Bash | `verify` 성공과 로그 |
| 5. Linux | 등록 계정, 로그인 셸 | `OK active=… doctor=ok log=…` |
| 6. Windows PC1 → PC2 | 각 PC의 등록 사용자, Windows PowerShell 5.1 | 각 PC에서 `OK active=… doctor=ok log=…` |
| 7. 현장 확인 | 각 장비 담당자, 실제 앱 | 실행과 스트리밍 확인, 결과·시각·로그 기록 |
| 8. 정리 | 서버 운영 계정 | 점검 로그 정리 결과 확인 |

## 1. 받을 파일과 FTP 전송

자산 폴더에서 `sha256sum --strict --check SHA256SUMS.txt`로 승인 채널의 통합 해시를 확인합니다. 서버 번들·해시와, 두 OS 자체 업데이트 ZIP·각각의 `.release.json`을 운영 계정의 승인 반입 위치에 FTP 바이너리 모드로 올립니다. 승인 ZIP을 각 장비에도 전달하세요. 해시 확인에 실패하면 승인 원본에서 다시 받습니다.

운영 계정만 쓰는 디렉터리에 번들을 두고 생성된 가이드의 도구 준비 블록을 실행합니다. 블록은 번들의 승인 해시와 내부 목록을 대조하고 운영 계정 홈에 고정된 도구 폴더를 준비합니다. 해당 가이드의 명령에는 그 도구 폴더가 지정되어 있습니다.

## 2. 서버 반영 전 상태 확인

> ⚠️ SSH 접속마다 값 블록부터 실행하거나 값 파일을 지정하세요.

생성 가이드의 `python3 -I -B …/update-site.py preflight --site-values "$HOME/uedt-server-values.json"`을 실행합니다. 운영 계정, 승인 번들, 직전 설정과 활성 게시본을 확인합니다. 등록 상태 표의 **관리자 검토 대상**은 관리자에게 전달하세요. 마지막 줄의 ✅와 로그를 확인합니다. ❌이면 먼저 실패 단계를 확인합니다.

`server.previousConfig`를 비워 두면 활성 게시본과 매니페스트가 일치하는 직전 승인 설정 한 개를 찾습니다. 후보 경로는 점검 로그에서 확인합니다. 후보가 없거나 여러 개면 운영 담당자가 승인된 직전 설정의 절대 경로를 지정합니다.

## 서버 한 줄 반영

> ⚠️ SSH 접속마다 값 블록부터 실행하거나 값 파일을 지정하세요.

생성 가이드의 `python3 -I -B …/update-site.py apply --site-values "$HOME/uedt-server-values.json"` 한 줄만 실행합니다. 미리보기에서 버전과 대상 확인 후 승인하고, 화면이 요청할 때 키 백업 암호를 입력합니다. 키 확인에서 암호를 다시 요청할 수 있습니다. 마지막 결과와 로그를 확인하고 암호화한 키 백업을 승인된 외부 저장소에 보관합니다. 중단되면 같은 값 파일과 진행 기록을 보존하고 로그에 나온 원인을 확인합니다.

## 4. 서버 반영 후 상태 확인

> ⚠️ SSH 접속마다 값 블록부터 실행하거나 값 파일을 지정하세요.

생성 가이드의 `python3 -I -B …/update-site.py verify --site-values "$HOME/uedt-server-values.json"`을 실행합니다. ✅와 로그 경로를 확인한 뒤 다음 장비로 이동합니다. 이 단계는 활성 게시본, 실행 서비스, 양 OS 권장판과 PC 권한을 대조합니다.

## 5. Linux 런처

등록 계정으로 직접 로그인하거나 `su - <계정>`으로 전환하세요. 승인된 Linux ZIP과 해시를 확인하고 ZIP을 계정 홈의 새 `uedt-linux-release` 폴더에 풉니다. 생성한 `uedt-linux-values.json`은 등록 계정의 홈에 둡니다.

```bash
"$HOME/uedt-linux-release/uedt-update" --apply --verify --site-values "$HOME/uedt-linux-values.json"
```

기존 등록 런처를 두 번 호출해 준비 후 다음 시작에서 후보를 확인하고, 검증된 활성판과 온라인 진단 결과를 보고합니다. `FAIL stage=… rc=… log=…`이면 표시된 단계와 로그를 확인합니다. 로그를 만들기 전에 중단한 경우 `log=-`와 stderr 안내를 확인하세요. [Linux 지원 경로와 실패 처리](../clients/linux.md#런처-업데이트)

## 6. Windows PC1 → PC2

각 PC의 등록 바로가기에서 런처를 열고 트레이의 **새 버전 확인**을 누릅니다. 준비 완료 후 **완전 종료**하고 같은 바로가기를 다시 엽니다. 승인된 일반용 ZIP을 새 폴더에 풀고 해당 폴더에서 Windows PowerShell 5.1을 엽니다. 생성 가이드의 해당 PC 확인 줄을 실행합니다. [확인 인수와 결과](../clients/windows.md#반영-확인)

회사 가이드에서 Windows 계정이나 설정을 비웠다면 먼저 **Windows 탐색 함수** 블록을 붙여넣으세요. 사용자·공용 바탕 화면과 시작 메뉴에서 장비에 지정한 기본 EXE와 일치하는 등록 바로가기의 설정을 확인합니다. `gui` 또는 `shortcut-gui`로 연결된 설정이나 인수 없이 시작할 때 EXE 옆의 설정을 읽습니다. 앱 실행 바로가기는 건너뜁니다. 현재 계정이 소유하는 설정이 하나일 때 진행합니다. 직접 교체 블록은 현재 가이드의 EXE로 다시 확인하고 승인 ZIP 해시를 사용합니다.

`FAIL stage=acl`이면 표시된 로그를 관리자에게 전달합니다. 관리자는 [서버형 PC 준비 도구](../clients/windows.md#서버형-pc에서-관리자-조치)로 승인 ZIP과 대상 경로를 확인합니다. 사용자 권한으로 같은 등록 바로가기를 다시 시작하고 확인을 반복하세요. PC1에서 성공한 뒤 PC2를 진행합니다.

## 7. 현장 확인

각 장비의 활성판과 온라인 진단 로그를 기록합니다. 승인된 DT 앱을 실제로 시작하고 화면과 스트리밍, 장시간 동작을 확인하세요. 실패·확인 지연은 시도 ID, 앱 종료 코드와 로그 경로를 남깁니다. 다음 장비는 실패 원인을 확인한 후 진행합니다.

## 8. 점검 로그 정리

운영 계정 홈에서 점검 기록 보존을 확인한 뒤 실행합니다.

```bash
"$HOME/bin/uedt-clean-logs"
```

결과 줄의 이동·삭제 수와 보관 위치를 확인합니다. 기본값은 최근 20개이며 `--keep 30`처럼 바꿀 수 있습니다. 반영 기록, 번들과 키 백업은 보존하세요. 실패하면 운영 계정 홈과 점검 로그 폴더의 권한을 확인합니다.

## 서버 원복

운영 책임자의 승인을 받아 생성 가이드의 `rollback` 명령을 운영 계정 홈에서 실행합니다. 결과 줄과 로그에서 이전 게시본 및 서비스 일치를 확인합니다. 다시 반영할 때는 사용할 진행 기록과 키 백업을 운영 책임자와 확인합니다.

## 자동 업데이트 실패 시 직접 교체

알림 영역에서 **완전 종료**하고 승인된 일반용 ZIP과 승인 채널의 SHA-256을 준비하세요. 활성·대기·시험 슬롯이 남아 있으면 먼저 해당 업데이트를 진단합니다. 바로가기의 실제 EXE와 설정을 확인하고 현재 설정·바로가기·설치 데이터를 보관합니다. 등록 사용자의 Windows PowerShell 5.1에 해당 PC의 값 블록만 붙여넣습니다. 공개 예시의 값은 실제 장비 값으로 채웁니다.

```powershell
$V = '1.1.6'
$UedtRecoveryDevice = $null
$Launcher = 'C:\DT\Launcher\UeDtLauncher.exe'
$Zip = 'D:\Transfer\launcher-win-x64.zip'
$ApprovedZipSha256 = ''
$CheckLogDir = Split-Path -Parent $Zip
```

같은 PowerShell에서 아래 블록으로 EXE를 검증하고 교체합니다. 현재 기본 EXE는 백업 파일에 보존됩니다. 원복이 승인되면 이어지는 복원 블록을 같은 PowerShell에서 실행합니다.

```powershell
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
function Write-LauncherCheckFailure($Failure, $Log) {
    if ($Log) { $Failure | Out-String | Add-Content -LiteralPath $Log -Encoding utf8 -ErrorAction SilentlyContinue }
    $Message = ($Failure.Exception.Message -split '[\r\n]+')[0]
    if ($Log) { "❌ $Message · $Log" } else { "❌ $Message" }
}
```

```powershell
$PreviousErrorAction = $ErrorActionPreference
$ErrorActionPreference = 'Stop'
function Read-LauncherBuild($Exe, $Name) {
    $Out = Join-Path $Work "$Name.json"
    $Err = Join-Path $Work "$Name.err.log"
    $Process = Start-Process -FilePath $Exe -ArgumentList '--build-info' -Wait -PassThru -RedirectStandardOutput $Out -RedirectStandardError $Err
    if ($Process.ExitCode -ne 0) { throw "$Name --build-info 실패. $Err" }
    Get-Content -Raw -LiteralPath $Out | ConvertFrom-Json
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
    } finally {
        $env:TEMP = $OldTemp
        $env:TMP = $OldTmp
        $env:DOTNET_BUNDLE_EXTRACT_BASE_DIR = $OldBundle
    }
} catch { Write-LauncherCheckFailure $_ $ReplaceLog } finally { $ErrorActionPreference = $PreviousErrorAction }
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
} catch { Write-LauncherCheckFailure $_ $RestoreLog }
```

복원 후 같은 바로가기로 시작해 **설정 → 정보**와 **연결 진단**을 확인합니다. 자동 업데이트 슬롯은 이 EXE 복원과 별개입니다. 이전 버전으로 돌아가지 않거나 다시 목표 버전이 준비되면 배포 운영자가 4단계의 권장판과 진단 로그를 확인합니다.
