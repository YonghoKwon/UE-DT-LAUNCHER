# Windows 일반 런처

> **이 PC에 맞게 바꿀 값**
>
> 현재 실행 계정, 승인 ZIP·SHA-256, ZIP을 받은 작업 폴더, 런처 EXE·등록 프로필을 둘 폴더, 사용자 설정·프로젝트 설치 경로를 확인합니다. 예제의 `E:\DT`는 공용 실행 폴더나 사용 가능한 로컬 고정 드라이브에 맞게 바꿉니다. C:를 사용할 수 없는 스트리밍 서버는 관리자에게 실행 계정의 프로필·임시 폴더도 확인받습니다.

PowerShell에서 `Get-PSDrive -PSProvider FileSystem`, `Get-Location`, `[Environment]::GetFolderPath('LocalApplicationData')` 및 `[IO.Path]::GetTempPath()`로 현재 경로를 확인합니다. 이미 설치한 PC는 아래 바로가기 조회로 EXE와 설정을 확인하세요.

스크립트 예시를 실행할 때 아래 값을 먼저 지정하고 같은 PowerShell을 사용합니다. 바로가기 조회 결과에서 `$Launcher`와 `$Config`를 확인해 값을 바꿉니다.

```powershell
$LinkName = 'DT Launcher.lnk'
$Launcher = 'E:\Demo\Launcher\UeDtLauncher.exe'
$Config = 'E:\Demo\UserSetup\launcher.config.json'
$Destination = 'E:\Demo\Apps'
$Work = 'E:\Demo\ReleaseStage'
$ZipName = 'launcher-win-x64.zip'
$Expected = '<승인된 SHA-256 64자리>'
$ExeName = Split-Path -Leaf $Launcher
$LaunchDir = Split-Path -Parent $Launcher
$ProfileSource = Join-Path $Work 'company-enrollment.json'
$Target = $Launcher
```

## 시작과 바로가기

**사용자 / Windows x64 PC**. 일반 portable ZIP을 현재 계정이 쓸 수 있는 최종 로컬 NTFS 폴더에 풀고 `UeDtLauncher.exe`를 엽니다. ZIP의 SHA-256은 실행 전에 선택 확인할 수 있습니다. 회사 관리형 PC의 설치·Agent는 [PC 관리자](managed.md)가 준비합니다. 공용 portable 장비는 승인 ZIP·스크립트를 대조하고 기존 관리자 배치 절차를 사용합니다.

일반 런처 준비와 등록 확인은 승인 대기를 제외하고 보통 5~10분 걸립니다. 경로 확인을 먼저 하고 같은 PowerShell에서 조회·진단을 이어갑니다. 설치는 파일 수와 전송량에 따라 달라집니다. 오래 걸려도 진행률과 로그가 갱신되면 작업 중입니다.

창 상단의 **DT Launcher** 아래에 **디지털 트윈 런처**가 표시됩니다. **DT Launcher** 옆과 **설정 → 정보**에서 현재 실행 중인 런처의 버전을 확인합니다. 프로그램 버전은 프로젝트 화면의 **설치된 버전** 및 **권장 버전**에서 확인합니다. 알림 영역과 바로가기에는 모델 단면 아이콘이 표시됩니다.

공용 런처는 관리자가 D: 또는 E: 등 승인된 경로에 EXE와 등록 프로필을 배치하고 사용자에게 읽기·실행 권한을 부여합니다. 각 사용자는 **실제 실행할 Windows 계정**으로 로그인해 등록합니다. 다른 관리자 계정으로 입력한 등록은 그 관리자의 키와 설정을 사용합니다. 표준 사용자는 자신의 이름으로 새 등록을 요청합니다. [등록](../enrollment.md#portable-등록)

`prepare-launcher-folder.ps1 -Start`로 배치 후 바로 실행하려면 런처를 사용할 계정의 일반 PowerShell에서 실행하세요. 관리자 권한으로 열었다면 일반 PowerShell에서 같은 명령을 다시 실행하거나 `-Start` 옵션을 빼고 배치하세요.

탐색기에서 EXE를 직접 열면 실행 파일 옆의 `launcher.config.json`을 우선 사용합니다. 새 일반 portable은 **Windows 런처 처음 설정**에서 위치를 확인하고, EXE 옆의 `company-enrollment.json` 또는 관리자가 제공한 파일을 선택합니다. 여러 파일이 보이면 관리자가 지정한 프로필을 고릅니다. 안전하지 않은 위치는 현재 계정 전용 폴더에 다시 압축을 풉니다. **나중에**를 눌러 닫았으면 메인 화면에서 **이 PC 등록**을 눌러 이어갑니다.

[PC 등록](../enrollment.md#portable-등록)을 마치면 등록 설정으로 승인된 Windows 런처 게시본을 읽고 실행 파일의 버전·커밋·SHA-256을 확인합니다. 기존 관리자 배치 기록이 있으면 같은 실행 파일인지 대조합니다. 기본 런처 확인이 실패하면 화면의 다음 조치를 따르고, 필요한 경우 관리자에게 안내 문구와 지원 ID를 전달하세요. 해당 버전이 목록에 없으면 게시 여부와 해당 버전의 열람 권한을 함께 확인합니다. 처음 설정의 **업데이트 확인**을 마치고 결과 창을 닫으면 설치, 실행, 업데이트, 지원 정보 복사 안내를 한 번 표시합니다. 설정을 완료한 뒤에는 같은 EXE에서 이 사용자 등록을 다시 엽니다.

**바로가기 만들기**는 바탕 화면과 시작 메뉴 결과를 각각 표시합니다. 확인된 같은 계정·등록·에디션의 런처 링크는 별도 이름으로 백업한 뒤 교체할 수 있습니다. 다른 설정이나 확인할 수 없는 링크는 보존되고 이유가 표시됩니다. 다른 설정으로 창이 열려 있으면 알림 영역에서 **완전 종료** 후 원하는 바로가기를 엽니다.

**현재 경로 확인 · 실제 실행 계정의 PowerShell**. 두 위치에서 `TargetPath`와 `--config` 값을 확인하세요. 링크가 없으면 탐색기에서 EXE 경로를 복사하고, 구성에 사용한 설정 또는 등록 시 생성된 사용자 설정을 확인합니다. 현재 사용자 프로필과 임시 경로도 함께 확인합니다.

```powershell
# 현재 경로 확인
$Shell = New-Object -ComObject WScript.Shell
foreach ($Folder in @([Environment]::GetFolderPath('DesktopDirectory'), [Environment]::GetFolderPath('Programs'))) {
    if (!$Folder) { continue }
    $LinkFile = Join-Path $Folder $LinkName
    if (Test-Path -LiteralPath $LinkFile -PathType Leaf) {
        $Link = $Shell.CreateShortcut($LinkFile)
        $Link | Select-Object TargetPath, Arguments, WorkingDirectory
    }
}
[Environment]::GetFolderPath('LocalApplicationData')
[IO.Path]::GetTempPath()
```

**기존 등록 및 바로가기 재생성 · 실제 실행 계정의 PowerShell**. 확인한 절대 경로로 현재 에디션의 링크를 만드세요. 관리형은 관리자가 배포한 화면 설정을 지정합니다.

```powershell
# 바로가기 만들기
& $Launcher shortcuts create --config $Config | Out-Host
```

같은 이름의 링크가 다른 설정을 열면 충돌 안내에 따라 링크를 확인합니다. 이름·대상·인수·런처 설명·작업 폴더가 일치하는지를 대조하세요. 실패 시 지원 ID와 로그 폴더를 확인합니다.

등록 중 다른 런처 설치의 같은 이름 바로가기를 발견하면 기존 링크를 보존합니다. 폴더 이름을 붙인 새 링크를 만들면 기존 링크와 새 링크의 경로가 표시됩니다. 새 이름이 사용 중이거나 쓰기가 실패하면 표시된 링크 경로와 등록 설정, 폴더의 쓰기 권한을 확인한 뒤 등록 확인을 다시 실행하세요.

## 설치와 실행

| 사용자 동작 | 정상 결과와 다음 확인 |
|---|---|
| **내 프로그램**에서 카드를 열거나, 프로그램이 하나이면 자동으로 열린 화면 확인 | 첫 조회에는 **프로그램 상태 확인 중**이 표시됩니다. **이 PC에서 받을 수 있는 프로그램이 없습니다**가 나오면 **프로그램 목록 다시 확인**을 선택하거나 관리자에게 문의하세요. |
| **프로그램 검색**에 이름 입력 | 검색 결과가 없으면 **검색어 지우기**로 전체 목록을 다시 표시합니다. 목록 조회에 실패하면 **프로그램 목록 다시 확인**이나 **연결 진단**을 선택하세요. 보관된 결과에는 **이전 확인 결과**가 표시됩니다. |
| 카드 또는 상세 화면에서 **설치**·**업데이트** 선택 | 권장 버전과 현재 상태를 확인하고 설치 또는 업데이트합니다. 관리형 설치는 업데이트 서비스가 담당합니다. 작업을 마치면 **실행** 버튼이 표시됩니다. |
| 설치된 프로그램의 **실행** 선택 | 현재 권한과 설치 상태를 확인한 뒤 프로그램을 실행합니다. 카드의 **상태가 바뀌었습니다. 현재 버튼을 확인해 주세요.** 안내가 나오면 바뀐 버튼을 확인하고 필요한 작업을 선택하세요. |
| **권장 버전이 바뀌었습니다**에서 **[버전]로 변경** 또는 **나중에** 선택 | 변경을 선택하면 제시된 버전을 확인하고 필요한 경우 설치합니다. 프로그램을 시작하려면 **실행**을 선택하세요. 이전 버전이 실행 중이면 정상 종료하고 화면 갱신을 기다리세요. |
| **상태 확인** 또는 F6 | 배포와 설치 상태를 다시 조회합니다. 카드에 **설치 상태 다시 확인**이 표시될 때도 조회를 수행합니다. 지원 ID가 뜨면 [문제 해결](../troubleshooting.md)로 이동하세요. |

상세의 **권장 버전**은 배포에서 권장하는 버전입니다. 권장 표시를 제공하지 않는 기존 목록에서는 조회한 버전이 **최신 배포 버전**으로 표시됩니다. 특정 버전으로 설정된 경우 **선택한 버전**이 표시됩니다. **설치된 버전**은 현재 선택으로 확인된 설치이고, **이전 설치 버전**은 이전에 설치한 다른 버전의 기록입니다.

그림은 합성 프로젝트 목록의 과거 예시입니다. 캡처 파일 도입 커밋은 `18e03a4`입니다.

![Windows 일반 런처 목록 예시](../images/launcher-projects.png)

권장판 변경 화면의 Windows 시험 서버 예시는 [Windows Lab](../development/windows-lab.md)에 있습니다.

## 프로젝트 설치 위치

등록한 Windows portable 런처에서 프로젝트를 확인한 다음, **상태 확인** 옆 **설치 위치**를 엽니다. **설정 → 일반 → 프로젝트 설치 위치 → 변경**도 같은 창을 엽니다. 현재 경로를 확인하고 **변경**을 눌러 쓰기 가능한 로컬 고정 드라이브의 폴더를 고르세요. 첫 설치 전에는 경로와 여유 공간, 적용 범위를 확인해 **변경 저장**을 누릅니다.

런처는 설치 위치를 선택할 때와 새 버전을 설치할 때 경로 길이를 확인합니다. 한도를 넘으면 설치 또는 설치 준비 경로의 실제 길이와 한도가 표시됩니다. 설치 경로나 단순 폴더의 보관용 이름이 길면 더 짧은 로컬 설치 폴더를 선택하세요. 배포 파일 이름이나 다운로드 준비 경로가 한도를 넘으면 관리자에게 경로를 줄여 달라고 요청하세요.

1.1.4 신규 portable 등록은 짧은 구조를 사용합니다. 기존 설치는 원래 위치에서 실행·갱신합니다. 옮겨야 하는 경우에 설치 위치 변경을 사용합니다. 설치 위치 창에서 **짧은 폴더 선택**, **버전별 폴더 선택**, **단순 폴더 선택**을 사용할 수 있습니다. 프로젝트별 경로를 지정한 기존 직접 Manifest 설정은 해당 경로를 사용합니다. 관리형에는 **업데이트 서비스에서 관리**가 표시됩니다.

이미 설치한 Windows portable 배포는 앱을 종료하고 진행 중이거나 복구가 필요한 작업을 정리한 뒤 **설치 위치 → 변경**을 선택하세요. 새 경로와 버전을 확인한 뒤 **다시 설치**를 누르면 설치한 앱과 같은 서명 배포를 받습니다. 더 새 권장 버전을 선택했다면 **업데이트 설치**로 이전 설치를 보관하고 선택한 업데이트를 새 위치에 설치합니다. 이전 버전 자체를 옮길 때는 **이전 버전을 새 위치에 옮기기**를 선택한 뒤 **변경**을 눌러 종류와 경로를 확인합니다.

파일·권한을 모두 검증한 뒤 런처와 같은 설정을 읽는 CLI가 이번 정확한 배포의 새 경로를 사용합니다. 기존 설치와 사용자 데이터는 보관합니다. 실행하려면 **실행**을 누르세요. 폴더 선택이나 승인을 취소하면 창의 결과를 확인합니다. 전환 전 중단됐으면 권한과 배포를 확인한 뒤 같은 폴더를 다시 선택할 수 있습니다. 관리형 및 실행·복구 중에는 창에서 차단 사유를 확인하세요. 외부 패키지 배포는 담당자에게 설치 방법을 확인합니다.

**Windows portable 사용자 / 같은 PC의 PowerShell**에서도 설정의 위치를 확인하고 바꿀 수 있습니다. 아래 저장 명령은 첫 설치 전 또는 이미 설치된 경우에 해당하는 한 줄을 선택해 실행하세요.

```powershell
Get-Location
Get-Item -LiteralPath $launcher, $config, $destination
& $launcher install-location show --config $config | Out-Host
```

첫 설치 전에 아래 한 줄로 짧은 구조를 지정합니다. 버전별 구조를 명시하려면 `short`를 `versioned`로 바꿉니다.

```powershell
& $launcher install-location set $destination --config $config --layout short | Out-Host
```

이미 설치했다면 앱 종료와 대상 버전 확인을 마친 뒤 아래 한 줄을 실행합니다.

```powershell
& $launcher install-location set $destination --config $config --move-installed | Out-Host
```

설치 위치 창의 **새 위치에 다시 설치** 또는 **새 위치에 설치**는 선택한 버전을 새 폴더에 설치하고 검증한 뒤 경로를 전환합니다. 작업이 진행 중이면 끝날 때까지 기다리세요. 중단됐거나 실패한 작업은 화면에서 작업 ID, 마지막 단계와 기록 시각을 확인할 수 있습니다. **이어서 진행**은 재개 가능한 배포를 기존 위치에서 처리합니다. 설치를 마친 뒤 추가 확인에 실패하면 **상태 다시 확인**을 누르세요. 권장 버전이 바뀌어도 재개한 버전을 확인합니다. **복구 필요**가 표시되면 해당 버전의 **파일 복구**를 누르고 버전을 확인하세요. 화면의 지원 ID와 함께 지원을 요청할 수 있습니다. **기록 정리**는 확인한 작업 기록을 보관함으로 옮깁니다. 보관에 실패하면 기록을 유지하고 오류를 표시합니다. 설치·복원 기록이 남아 있으면 기존 위치에서 설치 상태를 확인하세요. 새 위치에 재설치하던 중 중단됐다면 같은 대상 폴더로 다시 시도하세요. [Linux 명령과 재시도](linux.md#설치-위치-변경)

### 단순 폴더 설치

**등록한 Windows portable 사용자 / 설정**에서 프로젝트를 고르고 **설정 → 일반 → 프로젝트 설치 위치 → 변경**으로 설치 위치 창을 엽니다. **단순 폴더 선택**을 누르고 비어 있는 쓰기 가능한 고정 드라이브의 폴더를 고릅니다. 새 설치 폴더와 직전 보관 폴더는 기존 설치 및 보관 폴더와 분리해야 합니다. 다른 트랙의 예약 경로나 실제 설치와 겹치면 해당 트랙과 보호 경로가 표시됩니다. 빈 예약도 다른 트랙을 위해 남겨 둡니다. 기존 설정이 충돌하면 설치 위치에서 독립된 폴더를 골라 변경합니다. 전체 경로는 같은 창의 **경로 상세 보기**에서 확인할 수 있습니다. 다른 폴더를 고른 뒤 **변경 저장**을 누릅니다. 이후 설치를 실행하면 이 프로젝트와 Windows 플랫폼의 앱 파일이 선택한 폴더에 바로 설치됩니다. **버전별 폴더 선택**으로 돌아가면 선택한 루트 아래의 프로젝트·트랙·버전·OS 구조를 사용합니다.

PowerShell에서 설정과 경로를 확인하고 단순 폴더를 지정할 수 있습니다. 기존 바로가기의 EXE·설정은 [현재 경로 확인](#시작과-바로가기)에서 확인하세요.

```powershell
Get-Item -LiteralPath $Launcher, $Config, $Destination
& $Launcher install-location show --config $Config | Out-Host
& $Launcher install-location set $Destination --layout simple --config $Config | Out-Host
```

업데이트는 옆 준비 폴더에 받아 검증한 뒤 교체하고 직전 내용을 `<폴더>.previous`에 보관합니다. 별도 파일을 발견하면 표시된 목록을 확인하고 보관을 승인하세요. 새 설치를 완료하면 직전보다 오래된 보관본을 정리하며, 별도 파일이나 다른 내용이 있는 보관본은 `<폴더>.preserved-…`에 남깁니다. 프로그램 종료 후 **설치 위치 → 백업 복원**에서 직전 버전을 확인하고 복원할 수 있습니다. 중단된 교체는 같은 설정의 다음 설치 시 먼저 복구합니다. 선택 배포와 실제 실행 버전을 **상태 확인**으로 확인하세요.

## 연결 점검

portable 등록의 기본 폴더는 `%LOCALAPPDATA%\UE-DT Launcher\profiles\<hash>\`입니다. `UE-DT Launcher`에는 공백이 있습니다. 이 폴더의 `launcher.config.json`과 기본 `logs`를 확인합니다. 바로가기의 `--config`가 다른 위치를 가리키면 그 설정이 기준입니다. **연결 진단**의 로그 경로 또는 **로그 폴더 열기**를 사용합니다.

**설정 → 문제 해결 → 연결·준비 상태 점검**에서 현재 설정과 연결을 확인합니다. 목록 조회 실패 화면에서도 **연결 진단**을 열 수 있습니다. Portable에서는 **연결 상세 보기**를 펼쳐 **서버 주소 복사**로 점검에 사용한 스킴·호스트·포트만 복사할 수 있습니다. 관리형 PC의 서버 주소는 업데이트 서비스를 관리하는 담당자에게 확인하세요. 유효한 ID가 있으면 **지원 ID 복사**가 표시됩니다. 창 아래에서 복사 결과를 확인하세요. [문제 해결](../troubleshooting.md)

## 알림 영역

Windows 로그인 때 실행하려면 등록 사용자로 **Win+R**에서 `shell:startup`을 열고 등록이 만든 바로가기를 그 폴더에 복사합니다. 다음 로그인 후 런처와 연결 진단에서 같은 등록을 확인하세요. 바로가기의 설정 인수까지 유지합니다.

오래된 로그는 **설정 → 문제 해결 → 로그 파일 정리** 또는 알림 영역 메뉴의 **로그 파일 정리**에서 정리합니다. 기본 로그 폴더 바로 아래의 런처 회전 로그와 crash 파일이 대상입니다. 설정이나 등록 프로필이 가리키는 파일, 하위 폴더의 기록은 보존합니다. 제품 기본 경로에서 정리할 파일 수와 용량을 확인하고 **로그 파일 삭제**를 누릅니다. 로그·설치 경로의 junction·링크·마운트 또는 설정 파일 접근 문제를 확인하면 보존 이유가 표시됩니다. 미리보기 이후 설정에서 설치 경로나 로그 위치가 바뀌면 창을 닫고 새로 미리 보세요. 개발자 화면의 **로그 지우기**는 화면에 표시된 기록만 비웁니다.

설정을 열면 **일반** 탭이 먼저 표시됩니다. **창을 닫으면 알림 영역에 남기기**와 **새 버전 자동 확인 주기**를 바꾼 뒤 창 아래 **변경사항 저장**을 누르세요. 기본은 켬, 30분이며 15분·60분도 선택할 수 있습니다. 상주 중이면 Windows 알림 영역의 DT Launcher 메뉴에서 **런처 열기**, **새 버전 확인**, **완전 종료**를 선택할 수 있습니다. 숨겨진 아이콘 메뉴도 확인하세요. 새 버전 확인은 권장 버전과 설치 상태를 조회합니다. 조회 실패 시각은 **최근 확인 시도**로 표시됩니다. 런처를 완전 종료해도 이미 시작한 DT 앱은 사용자 세션에서 계속 실행됩니다.

알림 영역에 **업데이트 있음**이 표시되면 런처를 열고 프로그램 화면에서 **업데이트**를 누르세요. 프로그램이 실행 중이면 종료한 뒤 업데이트하세요. 업데이트가 끝나면 **실행**을 눌러 프로그램을 시작합니다.

설치 중 창을 닫으면 작업은 계속됩니다. **런처 열기** 바로 아래에 **프로젝트 이름 · 다운로드 42%**, **파일 검증 중**, **설치 마무리 중** 등 현재 단계가 표시됩니다. 창이 닫혀 있으면 설치 완료 또는 실패를 Windows 알림으로 한 번 표시합니다. 실패 알림에서 런처로 돌아가 상태를 확인하세요. Windows 설정에서 알림을 숨긴 경우에도 메뉴에서 결과를 확인할 수 있습니다.

작업 중 **완전 종료**를 누르거나, 알림 영역 유지가 꺼진 상태에서 창을 닫으면 종료 여부를 확인합니다. 기본 선택은 **계속 설치**입니다. **설치 중단 후 종료**를 선택하면 안전하게 중단될 때까지 기다립니다. 파일을 적용하거나 백업을 복원 중이면 **작업이 끝나면 종료**를 선택할 수 있습니다. 30초 뒤에도 기다리는 중이면 현재 정리 또는 적용이 계속되는지 화면을 확인하세요. 업데이트 서비스의 결과를 확인하지 못했다는 안내가 나오면 런처를 유지하고 설치 상태를 다시 확인하세요.

런처 창의 **다운로드 중** 제목 아래에서 받은 양, 네트워크 속도와 예상 남은 시간을 확인할 수 있습니다. 서버 요청 한도로 대기 중이면 런처가 표시한 시간 뒤 자동으로 다시 확인합니다. 검증 실패로 파일을 다시 받으면 진행률에 다시 받은 양이 표시됩니다. 부분 파일 보존을 확인한 경우 **다운로드 일시 정지**와 **다운로드 이어받기**를 순서대로 사용할 수 있습니다. **작업 중단** 후 **다시 다운로드**가 표시되면 받던 파일을 처음부터 받을 수 있습니다. 적용이 끝난 뒤 상태 조회를 다시 하려면 **설치 상태 다시 확인**을 누르세요.

다운로드는 파일 수와 바이트를, 이어서 검증 준비와 적용을 표시합니다. 서버 요청 한도에 걸리면 429 대기와 마지막 이벤트 시점의 남은 시간이 표시됩니다. 재확인까지 로그를 보면서 기다립니다.

## CLI에서 배포와 설치 상태 확인

**Windows 사용자 / 등록한 PC의 PowerShell**에서 portable 등록 설정 또는 관리형 화면 설정을 사용합니다. 두 명령은 목록과 설치 상태를 조회합니다.

```powershell
Get-Location
Get-Item -LiteralPath $launcher, $config
$global:LASTEXITCODE = $null
& $launcher --powershell list --config $config | ForEach-Object { ConvertFrom-Json $_ }
& $launcher --powershell status --config $config | ForEach-Object { ConvertFrom-Json $_ }
& $launcher --powershell status --config $config --format json | Out-String | ConvertFrom-Json
```

권장 버전과 설치 확인 결과를 확인하세요. 권장 버전이 없으면 배포 관리자에게 트랙을 확인하고, 설치 확인에 실패하면 출력의 다음 명령으로 조회를 다시 시도합니다. [CLI 출력 계약](../reference/cli.md#클라이언트-조회)

## 런처 업데이트

Windows Administrators가 소유한 공용 런처 폴더에서도 실제 실행 계정에 수정 권한이 있으면 자동 업데이트할 수 있습니다. 실행 계정, SYSTEM, TrustedInstaller도 신뢰하는 소유자입니다. 다른 일반 사용자에게 현재 폴더의 쓰기가 허용되면 업데이트를 중단합니다.

실패 화면에는 런처 루트, 버전 폴더, 상태 폴더에서 업데이트를 막는 권한이 표시됩니다. CREATOR OWNER 상속 자리표시자는 차단 대상으로 표시하지 않습니다. **관리자 조치 안내**에서 **블록 복사** 또는 **안내 텍스트 저장**을 선택해 관리자에게 전달합니다. 관리자가 자기 PowerShell 세션에서 조치한 뒤 **다시 확인**을 누릅니다.

**Portable 사용자 또는 공용 경로 PC 관리자**. 자동 갱신을 먼저 확인합니다. 자동 준비가 되지 않고 활성·대기·시험 슬롯도 없으면 알림 영역에서 **완전 종료**한 뒤 승인된 같은 에디션의 ZIP으로 [직접 교체](../operations/company-update-guide.md#자동-업데이트-실패-시-직접-교체)합니다. 일반용 ZIP은 `launcher-win-x64.zip`입니다. 개발자 ZIP 구성은 [개발자 런처](developer.md)를 확인하세요.

알림 영역의 런처 메뉴 첫 줄이나 **설정 → 정보**에서 현재 버전을 확인합니다. 알림 영역에서 **새 버전 확인**을 누르면 런처 상태 줄에 확인, 받는 중, 최신 버전, 준비 완료 또는 짧은 실패 이유가 표시됩니다. 다운로드가 끊기면 다음 확인 때 검증 가능한 위치부터 이어받습니다. 저장 공간 부족이 표시되면 런처가 있는 드라이브의 여유 공간을 확인한 뒤 **새 버전 확인**을 누르세요.

**런처 업데이트 자동 적용**은 기본으로 꺼져 있습니다. 이 상태에서 **런처 업데이트 준비됨 — 완전 종료 후 다시 열면 적용**이 표시되면 **완전 종료**하고 같은 등록 바로가기를 다시 엽니다.

Windows portable에서 자동 적용을 사용하려면 **설정 → 일반**에서 **런처 업데이트 자동 적용**을 켜고 **변경사항 저장**을 누르세요. 알림 영역 메뉴에서도 이 설정을 바꿀 수 있습니다. 창을 닫아 알림 영역에 남겨 두면 준비가 끝나고 진행 중인 작업과 대화창이 없으며 DT 앱이 모두 종료된 때 같은 등록 바로가기로 한 번 다시 시작합니다. 적용이 끝나면 메뉴 첫 줄에 새 버전과 **업데이트 적용됨**이 표시됩니다. 새 버전이 시작 확인에 실패하면 직전 정상판을 사용합니다.

받는 중에 **완전 종료**를 선택하면 확인창이 열립니다. **계속 받기**를 누르면 다운로드가 이어집니다. 종료한 경우 다음 실행에서 다시 받습니다. 시작 시 자동 확인 실패는 알림 영역에 한 번 표시됩니다.

마지막 확인 시각과 이유를 수집하려면 실행 중인 1.1.2 이상 런처에서 **설정 → 정보 → 업데이트 진단 명령 복사**를 선택합니다. 같은 사용자의 PowerShell에 붙여넣고 실행합니다. 명령은 실행 중인 EXE와 확인에 사용한 설정의 경로를 인수로 전달하며, Windows PowerShell 5.1의 CP949에서도 한글을 표시합니다. 바로가기가 1.1.1 고정 EXE를 가리키더라도 이 명령은 1.1.2 활성 슬롯의 `doctor`로 기록을 읽습니다.

바로가기의 대상은 활성 슬롯이 바뀐 뒤에도 고정 EXE를 가리킬 수 있습니다. 실제 활성 버전과 에디션은 고정 EXE의 `--build-info`로도 확인할 수 있습니다.

```powershell
.\UeDtLauncher.exe --build-info | Out-Host
```

관리형 업데이트는 [설치본 교체](managed.md#msi-설치와-업데이트)로 수행합니다.

### 반영 확인

Windows 신규 설치는 등록이 만든 바로가기에서 **업데이트 확인**을 누릅니다. 승인 버전과 전체 커밋, **신규 설치 · 기본 런처 확인**, **온라인 연결 · 성공**을 확인합니다. 승인 ZIP과 실행 파일의 배치 확인은 [생성 가이드 6장](../operations/company-update-guide.md)의 순서를 따릅니다.

트레이에서 **새 버전 확인**을 누르고 준비 완료 뒤 **완전 종료**한 다음 같은 바로가기를 엽니다. 등록 사용자의 Windows PowerShell 5.1에 생성 가이드 5장의 해당 PC 값과 확인 블록을 붙여넣습니다. 확인 블록은 기본 런처가 `--active-launcher-path --config`로 검증한 실행 파일을 시작하고, 종료 코드와 UTF-8 출력을 읽습니다.

`OK active=… doctor=ok log=…`이면 서명·파일 해시·활성 슬롯 증거와 온라인 점검을 통과했습니다. 오류 묶음이 나오면 표시된 전달용 로그를 확인합니다. 권한 문제는 아래 관리자 단계로 전달하고, `stage=active`이면 바로가기 재시작과 준비 상태를 확인합니다. 기본 EXE를 직접 교체한 경우에는 같은 설정의 빌드 정보와 온라인 진단으로 확인합니다.

### 서버형 PC에서 관리자 조치

아래 공통 오류 표시 함수를 Windows PowerShell 5.1 세션에 한 번 붙여넣습니다. 이어지는 관리자 조치와 수동 교체 블록에서 같은 함수를 사용합니다.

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

런처 폴더가 공용 드라이브에 있으면 드라이브 최상위 권한을 물려받을 수 있습니다. 실제 실행 계정에서 `whoami`와 바로가기 대상으로 계정과 폴더를 확인합니다. 관리자는 처음 배치하기 전, 또는 기존 폴더가 차단됐을 때 아래 블록을 사용합니다. 승인된 에디션의 Windows ZIP에서 받은 해시를 대조합니다. 신규 폴더의 상위 경로는 관리자가 준비합니다.

**관리자 조치 안내**가 열리면 ZIP을 선택하고 복사하거나 저장한 블록을 사용합니다. 아래는 같은 절차의 입력 예시입니다. 관리자 Windows PowerShell 5.1에서 세 경로·계정 값과 SHA-256을 확인해 실행합니다. 표준 계정의 원격 세션에 UAC 자격 증명 입력이 표시되지 않으면 관리자가 자기 관리자 세션에서 실행합니다.

```powershell
& {
    # 이 PC에 맞게 바꿀 값
    $zip = 'D:\DT\Downloads\launcher-win-x64.zip'
    $expected = '<Release의 SHA-256 값>'
    $folder = 'D:\DT\Launcher'
    $account = 'DEMO-PC\launcher-user'
    $ErrorActionPreference = 'Stop'
    $ProgressPreference = 'SilentlyContinue'
    $workCreated = $false
    $rc = 1
    try {
        if ($expected -notmatch '\A[0-9a-fA-F]{64}\z') { throw 'Release ZIP의 SHA-256 값을 입력하세요.' }
        if ([string]::IsNullOrWhiteSpace($zip) -or $zip -eq '<ZIP 전체 경로>' -or $zip -match '[\p{Cc}\u2028\u2029]') {
            throw 'Release ZIP 전체 경로를 줄바꿈이나 제어 문자 없이 입력하세요.'
        }
        $parent = [Environment]::SystemDirectory
        for ($dir = [IO.DirectoryInfo]::new($parent); $dir; $dir = $dir.Parent) {
            if ($dir.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Windows 시스템 경로에 링크가 있습니다.' }
        }
        $trusted = 'S-1-5-32-544', 'S-1-5-18', 'S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464'
        $parentAcl = [Security.AccessControl.RawSecurityDescriptor]::new((Get-Acl -LiteralPath $parent).GetSecurityDescriptorBinaryForm(), 0)
        $unsafeGrant = $parentAcl.DiscretionaryAcl | Where-Object {
            $_ -isnot [Security.AccessControl.QualifiedAce] -or
            ($_.AceQualifier -eq 'AccessAllowed' -and ([int]$_.AceFlags -band [int][Security.AccessControl.AceFlags]::InheritOnly) -eq 0 -and
                ($_.AccessMask -band 0x500D0156) -ne 0 -and $_.SecurityIdentifier.Value -notin $trusted)
        }
        if ($null -eq $parentAcl.DiscretionaryAcl -or $parentAcl.Owner.Value -notin $trusted -or $unsafeGrant) {
            throw 'Windows 시스템 폴더의 권한을 확인해 주세요.'
        }
        $work = Join-Path $parent ('UeDtLauncher-repair-' + [Guid]::NewGuid().ToString('N'))
        if (Test-Path -LiteralPath $work) { throw '작업 폴더가 이미 있습니다.' }
        $acl = [Security.AccessControl.DirectorySecurity]::new()
        $acl.SetSecurityDescriptorSddlForm('O:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)')
        [void][IO.Directory]::CreateDirectory($work, $acl)
        $workCreated = $true
        $actual = Get-Acl -LiteralPath $work
        if ((Get-Item -LiteralPath $work -Force).Attributes -band [IO.FileAttributes]::ReparsePoint -or
            $actual.GetSecurityDescriptorSddlForm('Owner,Access') -cne $acl.GetSecurityDescriptorSddlForm('Owner,Access') -or
            [IO.Directory]::GetFileSystemEntries($work).Length -ne 0) {
            throw '관리자 전용 작업 폴더를 확인할 수 없습니다.'
        }
        $copy = Join-Path $work 'release.zip'
        Copy-Item -LiteralPath $zip -Destination $copy
        if ((Get-FileHash -LiteralPath $copy -Algorithm SHA256).Hash -ne $expected) {
            throw '작업 폴더에 복사한 ZIP의 SHA-256이 일치하지 않습니다.'
        }
        $expanded = Join-Path $work 'release'
        $ps = Join-Path $parent 'WindowsPowerShell\v1.0\powershell.exe'
        $oldDelegate = $env:UEDT_PREPARE_DELEGATE
        Push-Location -LiteralPath $work
        try {
            Expand-Archive -LiteralPath $copy -DestinationPath $expanded
            $prepare = Join-Path $expanded 'prepare-launcher-folder.ps1'
            $env:UEDT_PREPARE_DELEGATE = '1'
            $global:LASTEXITCODE = $null
            $previousErrorPreference = $ErrorActionPreference
            try {
                $ErrorActionPreference = 'Continue'
                & $ps -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $prepare -LauncherFolder $folder -RunAsAccount $account > (Join-Path $work 'prepare.stdout') 2> (Join-Path $work 'prepare.stderr.log')
            } finally { $ErrorActionPreference = $previousErrorPreference }
            if ($null -ne $global:LASTEXITCODE) { $rc = $global:LASTEXITCODE }
            if ($null -eq $global:LASTEXITCODE -or $rc -ne 0) { throw '준비 스크립트가 실패했습니다. 관리자 PowerShell에서 보호 작업 폴더를 확인하세요.' }
        } finally {
            $env:UEDT_PREPARE_DELEGATE = $oldDelegate
            Pop-Location
        }
        try {
            $cleanup = Get-Item -LiteralPath $work -Force
            if ($cleanup.FullName -ine $work -or $cleanup.Parent.FullName -ine $parent -or
                ($cleanup.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                throw '작업 폴더 경로를 확인할 수 없습니다.'
            }
            [IO.Directory]::Delete($cleanup.FullName, $true)
        } catch {
            Write-Warning ('보호 작업 폴더 정리 실패 · ' + $work) -WarningAction Continue
        }
        Write-Output 'OK'
    } catch {
        $retained = if ($workCreated) { '보호 작업 폴더 ' + $work }
        $nativeLog = if ($workCreated) { Join-Path $work 'prepare.log' }
        if ($workCreated -and ![IO.File]::Exists($nativeLog)) {
            $nativeLog = Join-Path $work 'prepare.stderr.log'
            if ([IO.File]::Exists($nativeLog) -and (Get-Item -LiteralPath $nativeLog).Length -eq 0) {
                $nativeLog = Join-Path $work 'prepare.stdout'
            }
        }
        if ($nativeLog -and [IO.File]::Exists($nativeLog)) {
            & $writeUedtError 'prepare-folder' $rc $nativeLog
        } else { & $writeUedtError 'prepare-folder' $rc '-' '' $_ }
        if ($retained) { Write-Warning $retained -WarningAction Continue }
    } finally { $global:LASTEXITCODE = $rc }
}
```

지정한 런처 폴더의 권한을 조치한 뒤 ZIP과 압축 해제본이 있는 보호 작업 폴더를 지우고 `OK`를 출력합니다. 정리만 실패하면 경고 한 줄과 작업 폴더 경로가 표시됩니다. 실패하면 오류 묶음과 표시된 전달용 로그를 관리자에게 전달합니다. 완료 후 **관리자 조치 안내**에서 **다시 확인**을 누릅니다. 이 버튼을 지원하지 않는 고정 런처는 **완전 종료**하고 실제 실행 계정의 기존 바로가기로 다시 엽니다.

## 구형 PowerShell에서 ZIP 확인과 교체

**최초 준비는 실행 폴더 쓰기 권한이 있는 사용자 또는 PC 관리자**의 PowerShell에서 진행합니다. `$PSVersionTable.PSVersion`을 확인하고 `Get-Command Get-FileHash,Expand-Archive -ErrorAction SilentlyContinue`로 cmdlet 사용 가능 여부를 확인합니다. 아래 절차는 두 cmdlet 없이 로컬 .NET의 SHA-256 및 ZIP 어셈블리를 사용합니다. `System.IO.Compression.FileSystem`을 불러올 수 없으면 승인된 관리 PC에서 같은 ZIP을 검증하고 풀어 개별 파일의 해시와 함께 전달하세요.

파일은 D: 또는 E: 등 쓸 수 있는 작업 드라이브에 받습니다. 실제 경로는 탐색기 또는 [바로가기 조회](#시작과-바로가기)로 확인합니다. 신뢰할 수 있는 경로로 배포 담당자가 전달한 SHA-256과 일치한 경우에만 빈 작업 폴더에 풉니다.

```powershell
$previousPreference = $ErrorActionPreference
$ErrorActionPreference = 'Stop'
$rc = 1
try {
    # ZIP 확인
    if ($Expected -notmatch '^[0-9a-fA-F]{64}$') { throw '승인된 SHA-256을 입력하세요.' }
    $Zip = Join-Path $Work $ZipName
    $Sha = [Security.Cryptography.SHA256]::Create()
    $Stream = [IO.File]::OpenRead($Zip)
    try { $Actual = [BitConverter]::ToString($Sha.ComputeHash($Stream)).Replace('-', '') } finally { $Stream.Dispose(); $Sha.Dispose() }
    if ($Actual -ne $Expected) { throw 'ZIP 해시 불일치. 배포 담당자에게 확인하세요.' }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $Stage = Join-Path $Work ('stage-' + [Guid]::NewGuid().ToString('N'))
    [IO.Compression.ZipFile]::ExtractToDirectory($Zip, $Stage)
    $Candidate = Join-Path $Stage $ExeName
    if (!(Test-Path -LiteralPath $Candidate -PathType Leaf)) { throw 'ZIP에 지정한 에디션의 실행 파일이 없습니다.' }
    Get-ChildItem -LiteralPath $Stage
    $global:LASTEXITCODE = $null
    & $Candidate --build-info | Out-Host
    if ($null -ne $global:LASTEXITCODE) { $rc = $global:LASTEXITCODE }
    if ($null -eq $global:LASTEXITCODE -or $rc -ne 0) { throw 'staging 실행 파일의 빌드 정보 확인에 실패했습니다.' }
    $rc = 0
} catch { & $writeUedtError 'zip-verify' $rc '-' '' $_ } finally {
    $ErrorActionPreference = $previousPreference
    $global:LASTEXITCODE = $rc
}
```

압축 오류가 나면 ZIP을 다시 받아 새 staging에서 시작합니다. 최초 배치에서는 관리자 또는 사용자 폴더 소유자가 다음을 실행합니다. 공용 폴더는 실제 실행 계정에 읽기·실행 권한을 부여하세요.

```powershell
$previousPreference = $ErrorActionPreference
$ErrorActionPreference = 'Stop'
$rc = 1
try {
    $Profile = Join-Path $LaunchDir 'company-enrollment.json'
    $Target = Join-Path $LaunchDir $ExeName
    if (!(Test-Path -LiteralPath $ProfileSource -PathType Leaf)) { throw '승인된 등록 프로필 경로를 확인하세요.' }
    [IO.Directory]::CreateDirectory($LaunchDir) | Out-Null
    if ((Test-Path -LiteralPath $Target) -or (Test-Path -LiteralPath $Profile)) {
        throw '기존 배치를 확인하세요. 기존 EXE는 아래 교체 절차를 사용하세요.'
    }
    [IO.File]::Copy($Candidate, $Target, $false)
    [IO.File]::Copy($ProfileSource, $Profile, $false)
    Get-Item -LiteralPath $Target, $Profile
    $rc = 0
} catch { & $writeUedtError 'windows-setup' $rc '-' '' $_ } finally {
    $ErrorActionPreference = $previousPreference
    $global:LASTEXITCODE = $rc
}
```

실제 실행 계정으로 배치 폴더의 EXE를 열고 **이 PC 등록**에서 [PC 등록](../enrollment.md#portable-등록)을 시작합니다. 기존 EXE 교체는 같은 PowerShell에서 아래 명령으로 진행합니다. 해당 에디션의 런처가 종료됐는지 확인하세요. 개발자 ZIP에 일반 EXE도 있는 배포에서는 일반 runtime-host도 같은 승인 절차로 확인합니다.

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

교체에 실패하면 EXE 사용 여부, NTFS 볼륨과 쓰기 권한을 확인합니다. 새 EXE에 문제가 있으면 알림 영역에서 종료하고 같은 PowerShell에서 `[IO.File]::Replace($Backup, $Target, ($Target + '.failed-' + $Stamp))`로 방금 확보한 이전 파일을 복원합니다. 일반 실행 계정으로 돌아와 바로가기를 연 뒤 **연결 진단**에서 온라인 조회를 확인하세요. 공용 EXE가 있는 드라이브와 별도로 현재 계정의 LocalAppData·TEMP에도 접근하고 쓸 수 있어야 합니다. C:가 제한된 PC는 관리자가 이 계정에 접근 가능한 프로필·임시 경로를 준비한 후 등록합니다.

## 휴대용 런처 제거

**등록한 Windows portable 사용자**는 명령을 쓰지 않고 런처와 등록 파일을 한 번에 제거할 수 있습니다. 관리형(MSI/Agent) 설치에서는 보이지 않습니다.

- **설정 화면**: **설정 → 일반** 맨 아래쪽 **런처 제거** 버튼을 누릅니다. **1.2.1 이하로 설치한 뒤 자체 업데이트한 PC**에는 런처 폴더에 제거 파일이 없으므로 이 설정 버튼을 사용합니다.
- **런처 폴더의 제거 파일**: 1.2.2 이상 Windows ZIP(일반·Developer)으로 설치한 폴더에서 `uninstall-launcher.cmd`를 두 번 눌러 같은 제거 확인 창을 엽니다.
- 기본으로 설치된 3D 앱과 확인·지원 로그는 남깁니다. 함께 지우려면 확인 창에서 해당 항목을 체크하세요. **자세히**를 열면 모든 절대 경로와 사유를 복사할 수 있습니다.
- 확인 후 런처 창과 알림 영역 아이콘이 정상 종료되며, 임시 사본이 작은 결과 창으로 **완료 / 일부 남음 / 시작 거부**를 표시합니다. 일부 남으면 남은 파일을 쓰는 프로그램을 닫고 **다시 시도**를 누르세요.
- 소유나 경로를 확인할 수 없어 남긴 항목은 결과 창과 제거 명령 출력에 경로가 표시됩니다.
- 실행 중인 임시 사본(약 90MB)은 결과 창을 닫은 뒤 직접 지워도 되며, 다음 런처 실행 또는 제거 때 자동으로 정리됩니다.
- 서버 등록은 남습니다. 정리가 필요하면 화면에 표시된 **PC 이름**을 복사해 운영 관리자에게 전달하세요.

## 접근성

**설정 → 화면**에서 글자 크기 100/125/150/200%와 **앱 고대비 사용**을 바꾸고 **변경사항 저장**을 누르세요. 편집 중 다른 탭으로 이동해도 저장 버튼을 사용할 수 있습니다. **처음 안내 다시 보기**는 화면 탭에서 열 수 있습니다. Tab/Shift+Tab은 컨트롤 이동, 방향키는 설정 탭 또는 카드 이동, Enter는 선택한 버튼 실행입니다. **Ctrl+F**는 목록 검색, F6은 상태 확인, 상세 화면의 F5는 현재 대표 버튼 실행입니다. 설정을 저장하기 전에 Escape를 누르면 편집을 취소하고 원래 버튼으로 돌아갑니다. 화면 글자가 잘리면 OS 해상도·배율, 앱 배율, 창 크기와 상태를 함께 기록합니다.

## PowerShell 출력

1.1.4의 `doctor`는 `--output`을 생략하면 `%LOCALAPPDATA%\DT Launcher Diagnostics`에 저장을 시도합니다. 해당 위치에 쓸 수 없으면 사용자 문서의 동명 폴더를 확인합니다. 텍스트는 `저장한 파일`, JSON은 `savedReportPath`에 저장 위치를 표시합니다. 텍스트와 JSON 결과는 계속 표준 출력으로 읽습니다. 파일을 직접 지정해야 한다면 설정·로그·설치 등 보호 경로 밖의 쓰기 가능한 기존 폴더에 새 파일 이름을 지정합니다. `diagnostics export`의 기본 ZIP도 같은 순서로 저장합니다.


**사용자 / 실제 실행 계정의 PowerShell 5.1 또는 7**에서 기존 바로가기의 EXE와 설정을 지정합니다. 아래 블록은 붙여넣어 실행할 수 있습니다. 파이프가 GUI 방식의 EXE 종료를 기다립니다. `--powershell`의 텍스트는 한 줄씩 JSON 문자열로 전달되므로 먼저 풀고 검색합니다. JSON 문서 형식은 전체를 한 번 읽습니다.

```powershell
& {
    $ErrorActionPreference = 'Stop'
    if (!(Test-Path -LiteralPath $launcher -PathType Leaf)) { throw '런처 EXE를 찾을 수 없습니다.' }
    $global:LASTEXITCODE = $null
    & $launcher --powershell install-location show --config $config |
        ForEach-Object { ConvertFrom-Json $_ } | Select-String '설치'
    $locationExit = $global:LASTEXITCODE
    if ($null -eq $locationExit) { throw '런처 종료 코드를 받지 못했습니다.' }
    $global:LASTEXITCODE = $null
    & $launcher --powershell list --config $config --format json | Out-String | ConvertFrom-Json
    $listExit = $global:LASTEXITCODE
    if ($null -eq $listExit) { throw '런처 종료 코드를 받지 못했습니다.' }
    "install-location=$locationExit list=$listExit"
}
```

화면 전체를 보려면 위 텍스트 예시에서 `Select-String`을 빼세요.

Windows PowerShell 5.1의 직접 텍스트 파이프는 현재 콘솔의 코드 페이지를 사용합니다. CP949와 UTF-8에서는 아래 절차를 설정 변경 없이 사용할 수 있습니다. 한글을 지원하지 않는 코드 페이지에서는 위의 `--powershell` 예시를 사용하세요. JSON 문서와 `--output` 파일은 UTF-8입니다.

```powershell
$global:LASTEXITCODE = $null
& $launcher list --config $config | Select-String '권장'
$listExit = $global:LASTEXITCODE
if ($null -eq $listExit) { throw '런처 종료 코드를 받지 못했습니다.' }
```

스크립트에서 `ProcessStartInfo`로 자식 프로세스의 stdout·stderr를 UTF-8로 읽을 때는 같은 자식에게 `UE_DT_OUTPUT_ENCODING=utf-8`을 전달하세요. 부모 셸의 코드 페이지를 바꿀 필요는 없습니다.

```powershell
$start = [Diagnostics.ProcessStartInfo]::new($launcher)
$start.Arguments = ('install-location show --config "{0}"' -f $config)
$start.UseShellExecute = $false
$start.RedirectStandardOutput = $true
$start.RedirectStandardError = $true
$start.StandardOutputEncoding = [Text.UTF8Encoding]::new($false, $true)
$start.StandardErrorEncoding = $start.StandardOutputEncoding
$start.EnvironmentVariables['UE_DT_OUTPUT_ENCODING'] = 'utf-8'
$process = [Diagnostics.Process]::Start($start)
try {
    $stdout = $process.StandardOutput.ReadToEndAsync()
    $stderr = $process.StandardError.ReadToEndAsync()
    $process.WaitForExit()
    $stdout.GetAwaiter().GetResult()
    $stderr.GetAwaiter().GetResult()
    $process.ExitCode
} finally {
    $process.Dispose()
}
```

stdout과 stderr를 따로 수집하려면 `Start-Process`에서 각 파일을 지정합니다. 이 방식으로 런처가 파일에 직접 보내는 바이트는 UTF-8입니다.

```powershell
$params = @{
    FilePath = $launcher
    ArgumentList = ('doctor --summary --config "{0}"' -f $config)
    Wait = $true
    PassThru = $true
    RedirectStandardOutput = '.\launcher.stdout.txt'
    RedirectStandardError = '.\launcher.stderr.txt'
}
$process = Start-Process @params
Get-Content -Encoding UTF8 -LiteralPath $params.RedirectStandardOutput, $params.RedirectStandardError
$process.ExitCode
```

**사용자 / cmd**에서 `start "" /b /wait "C:\Launcher\UeDtLauncher.exe" doctor --summary --config "C:\Launcher\launcher.config.json"`을 실행한 뒤 다음 줄에서 `echo %ERRORLEVEL%`을 실행합니다.

콘솔과 출력 핸들이 없는 부모에서 실행할 때는 `doctor --summary --config "C:\Launcher\launcher.config.json" --output "C:\Support\launcher-summary.txt"`처럼 읽을 수 있는 설정과 새 결과 파일을 지정합니다. 부모에서 프로세스 종료 코드를 받습니다. `C:\Support`는 설정, 설치, 상태, 자격 증명 폴더 바깥의 기존 폴더를 예로 든 것입니다. `list`, `status`, `install-location show`, `operation status`도 `--output`을 받습니다. 파일을 쓰면 화면에 저장 위치 한 줄이 표시됩니다. 기존 파일을 지정해 종료 2가 나오면 새 이름을 사용하세요. `list --format json`은 옵션을 지원하는 런처에서 실행하세요. 1.1.0의 `list` 결과는 텍스트로 확인합니다.

**운영자 / 실제 실행 계정**에서 런처 설치 폴더의 1.1.2 이상 시작용 EXE와 현재 설정을 사용합니다. 시작용 EXE 버전은 `--version`으로 확인합니다. 이전 버전이면 [승인된 파일 교체 절차](#구형-powershell에서-zip-확인과-교체)를 따릅니다. `doctor --summary --config <설정>`은 런처 버전, 설정 경로, 저장된 자동 업데이트 결과, portable 설치 위치와 미완료 작업 ID·단계를 보여 줍니다. 출력에 로컬 경로가 포함되므로 전달 전 내용을 확인하세요. 관리형 위치와 작업은 [관리형 점검](managed.md#보호-설정과-연결-확인)을 따릅니다. 종료 1이면 보고서의 확인하지 못한 항목부터 점검하세요. [요약 옵션과 판정](../reference/cli.md#로컬-진단-요약)
