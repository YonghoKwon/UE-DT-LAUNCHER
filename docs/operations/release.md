# 릴리스 준비·반입·승격

> **이 PC에 맞게 바꿀 값**
>
> 프로젝트 ID, 대상 OS·트랙·정확한 버전, 패키지 경로, 승인 반입 위치와 개발자 런처 설정을 확인합니다.

Windows 개발자 PC에서 `Get-Location`과 `Get-Item -LiteralPath <경로>`, Linux에서는 `pwd`와 `ls -ld -- <경로>`로 실제 입력을 확인합니다. 서버 운영자는 [현재 게시본과 저장소](server.md)에서 접수 경로를 찾습니다.

| 반입 방식 | 사용할 환경 | 운영자에게 전달할 정보 |
|---|---|---|
| **기본 FTP** | 개발자에게 FTP 반입 경로가 부여된 환경 | 전송을 닫은 새 완료 폴더 |
| SSH | 전용 SSH 키·호스트 키·incoming 읽기/쓰기 권한을 별도로 인수한 환경 | 업로드 ID와 이전 상태 |
| 서명 HTTP | 서버가 명시적으로 활성화하고 developer portable PC에 별도 upload grant를 준 환경 | pending 접수의 ID 또는 정확한 incoming 이름 |

세 경로 모두 비공개 snapshot 검사 뒤 운영자 승인으로 게시합니다. 개발자 exact 검증이 게시 뒤에 필요한 경우 **게시만**을 선택합니다. 검증까지 완료된 자료는 콘솔 12에서 게시·승격을 한 번에 확인할 수 있습니다. 작업 ID와 릴리스 ID를 기록하세요.

아래 서버 명령은 **운영자 / Linux 서버 Bash**에서 사용합니다. 서버 터미널을 새로 열 때 [설치 방식](server.md#배치-방식과-파일시스템)에 맞는 게시본과 설정 경로를 먼저 지정하세요.

**이 서버에 맞게 바꿀 값**. dt-setup 번들의 비root 운영 계정에서 아래 경로를 확인합니다.

```bash
server=/dt/publish/dt-current/server-linux-x64/UeDtLauncher.DistributionServer
config=/dt/config/server.json
readlink -e -- "$server" "$config"
```

**이 서버에 맞게 바꿀 값**. 수동 설치에서는 현재 서비스의 실행 파일과 `--config` 경로를 확인해 지정합니다.

```bash
server=/dt/publish/server-linux-x64/UeDtLauncher.DistributionServer
config=/dt/config/server.json
readlink -e -- "$server" "$config"
```

## 패키지 준비

**배포 개발자 / UE 빌드 PC**에서 완성 패키지 폴더 또는 ZIP, 버전 번호와 프로젝트 프로필을 준비합니다. `project.json` 최소 예시는 다음과 같습니다. 실제 등록 프로젝트와 같은 ID를 사용하세요.

```json
{"schemaVersion":1,"projectId":"demo","displayName":"DT Simulator"}
```

**Windows PowerShell**

```powershell
# 이 PC에 맞게 바꿀 값
$source = 'D:\builds\Demo Windows.zip'
$version = '1.2.0'
# 현재 폴더와 입력 위치 확인
Get-Location
Get-Item -LiteralPath $source, .\project.json
.\UeDtLauncher.exe prepare-package --project-profile .\project.json --source $source --version $version --dry-run | Out-Host
.\UeDtLauncher.exe prepare-package --project-profile .\project.json --source $source --version $version | Out-Host
```

**Linux 개발 PC 터미널**

```bash
# 이 PC에 맞게 바꿀 값
source='./Demo Linux.zip'
version=1.2.0
# 현재 폴더와 입력 위치 확인
pwd
ls -ld -- "$source" ./project.json
./UeDtLauncher prepare-package --project-profile ./project.json --source "$source" --version "$version" --dry-run
./UeDtLauncher prepare-package --project-profile ./project.json --source "$source" --version "$version"
```

`--dry-run`은 플랫폼·빌드·갈래·진입점·전체 파일 요약만 출력합니다. 실제 준비 명령은 **이 PC 에 파일만 만듭니다(업로드하지 않음)**을 표시하고 확인 입력 없이 새 폴더에 `package.zip`과 외부 `release.json`을 만듭니다. 출력의 FTP 반입 위치와 접수 명령은 운영 환경에 맞게 확인하세요. 대상이 이미 있으면 기존 결과를 보존하며, `--output-dir`로 기존 상위 폴더 아래의 새 경로를 지정할 수 있습니다. 기존 자동화의 `--confirm`도 허용합니다.

Shipping의 기본 갈래는 `prod/stable`, Development는 `dev/beta`입니다. 프로필의 `buildTracks` 또는 명령줄 `--environment`·`--channel`이 허용된 사용자 지정 갈래를 선택합니다. prod/stable은 Shipping용입니다. 탐지가 모호하면 후보 경로를 확인하고 빌드별로 분리하거나 `--build shipping`, `--build development`, `--platform`을 사용합니다. Development의 `.debug`와 `.sym`은 기본 제외이며 `--include-debug-symbols`로 포함할 수 있습니다. ZIP 경로 중복·대소문자 충돌이 나오면 원본의 실제 파일 구조를 확인합니다.

## 기본 FTP 반입과 게시

서버 운영자는 배포 자산의 가이드 8장에서 FTP 완료 폴더를 정하고 접수, 승인, 정확한 버전 확인, 권장판 지정 순으로 진행할 수 있습니다. 등록 PC가 권장판을 받는지 확인하고 복구가 필요하면 현재 revision과 이전 권장판을 대조한 뒤 같은 장의 복구 단계에 따릅니다. [반영 가이드](company-update-guide.md)

1. **개발자 / FTP 클라이언트**. 프로젝트·트랙·플랫폼·버전마다 새 폴더를 만들고 두 파일을 바이너리 모드로 전송합니다. 두 전송을 닫고 운영자에게 완료 폴더를 알립니다. 접수 중인 폴더에는 추가로 쓰지 않습니다.
2. **운영자 / Linux 서버 Bash**. FTP inbox와 incoming은 같은 마운트여야 합니다. 완료 폴더는 `ftp-inbox`의 바로 아래에 두고, 폴더 소유자가 명령을 실행할 계정인지 확인합니다. OS 관리자가 접수할 때는 저장소 소유자의 폴더도 허용됩니다. 수동 설치에서는 FTP를 사용하기 전에 관리자가 운영 계정과 FTP 전달 권한에 맞게 `/dt/store/ftp-inbox`를 준비합니다.

   다음 블록에서 완료 폴더를 지정합니다.

   ```bash
   folder=/dt/store/ftp-inbox/demo-prod-stable-windows-x64-1.2.0
   ```

   같은 Bash에서 설치 방식에 맞는 승인 명령 한 줄만 실행합니다. 대상과 승인 질문은 화면에서 확인합니다.

   **dt-setup 번들**

   ```bash
   /dt/tools/uedt-intake.sh "$folder" --accept --no-promote
   ```

   **수동 설치**

   ```bash
   "$server" release accept --source "$folder" --no-promote --config "$config"
   ```

   명령 실행 전에 완료 폴더, ZIP과 `release.json`, 대상 프로젝트·트랙·버전을 확인하고 FTP 폴더 밖에 두 파일의 독립 사본을 보관합니다. 접수가 확정되면 검증한 FTP 원본을 게시 질문 전에 삭제합니다. 검사 통과 후 대상, 버전, 파일 수를 확인하고 `y`로 게시만 승인합니다. Enter로 게시를 취소해도 이미 정리된 원본은 돌아오지 않습니다. 성공 결과는 `published`입니다. 콘솔을 사용하려면 `"$server" console --config "$config"`를 실행하고 **12 접수 승인·승격**에서 `ftp <완료 폴더>`를 입력합니다. 게시만 하려면 작업에서 **2 게시만**을 선택합니다.
3. **운영자 / 같은 서버**. 중단되면 동일 폴더 또는 표시된 FTP ID(`ftp-id <ID>`)로 돌아갑니다. **2 작업 상세**에서 실패 원인·보존 위치를 확인합니다. 일시적 장애를 해결한 뒤 **5 실패 재시도**로 같은 작업을 열 수 있습니다. 원본 신원이나 복원된 실패 기록을 확인할 수 없으면 새 폴더로 재접수합니다. 실패 자료는 [정비 계획](maintenance.md#실패-접수-정리)에 따라 처리합니다.

접수만 하려면 같은 대상 확인과 독립 사본 보관 후 설치된 번들은 `/dt/tools/uedt-intake.sh "$folder"`, 수동 설치는 `"$server" release intake-ftp --source "$folder" --config "$config"`를 사용합니다. 설치된 서버에서 두 명령은 별도 질문 없이 접수 확정 뒤 검증한 FTP 원본 ZIP과 `release.json`을 삭제합니다. 받은 FTP ID로 게시 승인에 이어서 들어갈 수 있습니다.

## SSH 전송

**개발자 / Windows PowerShell**. 운영자가 승인한 키·`known_hosts`·incoming 및 상태 조회 경로를 담은 `upload.profile.json`과 프로젝트 프로필을 준비합니다. `upload check`는 키 인증과 권한 조회입니다. 실제 전송과 서버 접수를 검증하려면 이어지는 업로드와 ID 조회를 확인하세요.

```powershell
.\UeDtLauncher.exe upload check --profile .\upload.profile.json | Out-Host
.\UeDtLauncher.exe upload --profile .\upload.profile.json --project-profile .\project.json --zip .\Demo.zip --version 1.2.0 --dry-run | Out-Host
.\UeDtLauncher.exe upload --profile .\upload.profile.json --project-profile .\project.json --zip .\Demo.zip --version 1.2.0 | Out-Host
```

같은 창에서 다음 한 줄을 실행해 입력하거나 암호를 확인합니다.

```powershell
$uploadId = Read-Host '출력된 업로드 ID'
```

입력 후 같은 창에서 계속합니다.

```powershell
.\UeDtLauncher.exe upload status --profile .\upload.profile.json --upload-id $uploadId --wait | Out-Host
```

**Linux 개발 PC 터미널**

```bash
./UeDtLauncher upload check --profile ./upload.profile.json
args=(--profile ./upload.profile.json --project-profile ./project.json --zip ./Demo.zip --version 1.2.0)
./UeDtLauncher upload "${args[@]}" --dry-run
./UeDtLauncher upload "${args[@]}"
```

같은 창에서 다음 한 줄을 실행해 입력하거나 암호를 확인합니다.

```bash
read -r -p '출력된 업로드 ID: ' upload_id
```

입력 후 같은 창에서 계속합니다.

```bash
./UeDtLauncher upload status --profile ./upload.profile.json --upload-id "$upload_id" --wait
```

두 전송이 완료되면 임시 이름이 최종 이름으로 바뀌고 상태 조회에서 pending을 확인할 수 있습니다. 키 인증, 확인한 서버 호스트 키, 쓰기 권한 또는 출력의 단계별 원인을 점검하세요. 작업 사본은 실패하거나 `--keep-work`를 사용하면 보존됩니다. 파일이 고쳐졌으면 새 ID로 제출하세요.

**운영자 / Linux 서버 콘솔**의 **1 접수 현황**·**2 작업 상세**에서 작업을 확인하고 **3 승인**에서 버전을 확인합니다. **12**에서 정확한 이름으로 접근할 때는 `incoming <폴더명>`을 사용합니다. 승인 성공은 게시 상태이며 첫 버전도 명시 승격이 필요합니다.

콘솔은 80열에서 접수·배포, 상태, PC·권한, 저장소, 프로젝트를 표시합니다. 메인 메뉴의 Enter는 **16 현재 상태**를 엽니다. 목록에 대상이 하나일 때 프롬프트에 Enter 선택이 표시되며, 긴 ID는 표시된 번호로 선택할 수 있습니다. 번호 선택 화면에서는 **0 돌아가기**를 사용하고, ID나 경로를 직접 입력하는 화면에서는 빈 줄로 돌아갑니다. 변경 직전에 작업, 대상, 효과를 읽고 `y`를 한 번 입력합니다. `Y`도 승인으로 처리하며, 다른 입력이나 Enter, 입력 종료는 취소입니다.

**12 접수 승인·승격**은 **1 FTP 완료 폴더**를 기본으로 열며 **2 기존 업로드 ID** 또는 **3 incoming 폴더**를 선택할 수도 있습니다. 접수 대상을 입력한 뒤 작업에서 Enter를 누르면 게시·승격을 선택합니다. 검증을 완료한 경우 사유에 Enter를 눌러 **검증 완료**를 쓰거나 실제 검증 내용을 입력합니다. **6 승격**에서도 같은 사유를 선택할 수 있습니다. 한 번 확인하면 게시 후 서명된 Manifest를 검사하고 화면의 트랙 리비전으로 승격합니다. 게시 완료와 승격 중단이 함께 표시되면 현재 권장판을 확인하고, 같은 업로드 ID로 12번을 다시 열거나 6번에서 새 승격을 검토합니다. 게시만 선택하면 현재 권장판은 유지되고 **승격 미실행**이 표시됩니다.

변경 뒤 영향받은 대상의 **현재 상태**가 표시됩니다. **16 현재 상태**에서 트랙을 선택하면 권장판, 직전 권장판, 최근 작업과 버전별 승격 상태를 조회할 수 있습니다. 기존 권장판이 있고 새 버전을 게시만 했다면 새 버전에 **게시만 됨 · 승격 필요(6번)**가 표시됩니다. 런처 자체 업데이트는 앱 트랙과 별도로 해당 OS의 `ue-dt-launcher` 트랙을 선택합니다. 최신 상태 조회가 실패하면 오류 원인을 확인한 뒤 16번을 다시 실행합니다. 서버 전체는 [18 서버 한눈에 보기](maintenance.md#서버-한눈에-보기)에서 조회합니다.

## 선택형 서명 HTTP 업로드

**운영자 / Linux 서버 Bash**. 승인된 `dt-setup` 프록시와 schema 3 요청 서명 배치에서 운영 설정에 `"httpUploads": {"enabled": true}`를 지정하고 정상 재시작합니다. 조회 전용 nginx 예제는 별도 본문 한도가 있습니다. PC의 정확한 릴리스 grant에 별도 upload grant를 추가합니다.

```bash
"$server" client-upload grant --client dev-pc --dry-run --config "$config"
```

같은 창에서 다음 한 줄을 실행해 입력하거나 암호를 확인합니다.

```bash
read -r -p '미리보기 fingerprint: ' fingerprint
```

입력 후 같은 창에서 계속합니다.

```bash
"$server" client-upload grant --client dev-pc --confirm "$fingerprint" --config "$config"
"$server" client-upload list --config "$config"
```

IP/CIDR, 등록 요청키, 본문 해시와 두 grant가 모두 유효해야 합니다. 권한이 표시되지 않으면 [PC 등록](../enrollment.md)과 운영 정책을 대조합니다.

**등록된 개발자 / Windows PowerShell**에서 portable 설정 및 원본을 지정하고 미리보기를 검토한 뒤 전송합니다.

```powershell
$params = @('--project-profile', '.\project.json', '--version', '1.2.0', '--source', 'D:\builds\Demo Windows.zip', '--config', '.\launcher.config.json')
.\UeDtLauncher.exe publish-package @params --dry-run | Out-Host
.\UeDtLauncher.exe publish-package @params --confirm | Out-Host
```

성공하면 서버 검사 이후 pending과 ID가 표시됩니다. 실패 시 출력된 `Saved work`를 지정해 이어받습니다.

```powershell
$savedWork = Read-Host 'Saved work 경로'
```

입력 후 같은 창에서 계속합니다.

```powershell
.\UeDtLauncher.exe publish-package --resume $savedWork --config .\launcher.config.json | Out-Host
```

**운영자 / Linux 서버 Bash**. ID 충돌을 피하려면 출력에서 정확한 incoming 폴더를 확인한 뒤 아래처럼 게시합니다.

```bash
read -r -p '정확한 incoming 폴더명: ' incoming
```

입력 후 같은 창에서 계속합니다.

```bash
"$server" release accept --incoming-name "$incoming" --no-promote --config "$config"
```

게시 완료를 확인한 뒤 개발자에게 exact 대상을 전달합니다. 서버의 HTTP 업로드 기능은 접수까지 담당합니다.

## 검증 후 승격

**개발자 / 등록 PC**가 [exact 설치·실행](../clients/developer.md#정확한-버전-검증) 결과와 트랙을 확인합니다. **운영자 / Linux 서버 Bash**는 결과를 받은 뒤 같은 대상을 승격합니다. FTP는 같은 폴더 또는 FTP ID로 다시 열 수 있습니다.

```bash
read -r -p 'FTP 업로드 ID: ' ftp_id
```

입력 후 같은 창에서 계속합니다.

```bash
"$server" release accept --ftp-upload-id "$ftp_id" --reason '개발자 exact 실행 확인' --config "$config"
```

대상·현재 권장판·파일 요약을 읽고 `승격 <릴리스 ID>`를 입력합니다. SSH/HTTP 또는 재승격은 콘솔 **6 승격** 또는 아래 명령을 사용합니다.

```bash
track=(--project-id demo --environment prod --channel stable --platform windows-x64)
"$server" promotion inspect "${track[@]}" --config "$config"
```

같은 창에서 다음 한 줄을 실행해 입력하거나 암호를 확인합니다.

```bash
read -r -p '현재 revision: ' revision
```

입력 후 같은 창에서 계속합니다.

```bash
"$server" promote "${track[@]}" --version 1.2.0 --expected-revision "$revision" \
  --reason '개발자 exact 실행 확인' --config "$config"
```

새 트랙의 revision은 0입니다. 경합이 보고되면 현재 권장판과 revision을 다시 확인합니다. 작업 성공 후 권한 있는 PC가 새 목록에서 추천을 확인합니다. 이전 버전 실행 중이면 사용자가 정상 종료한 뒤 변경할 수 있습니다.

## 런처 업데이트 발행

**배포 도구 담당 / 게시한 대상 OS**에서 동일 커밋의 일반·개발자 portable 단일 파일을 검증하고 증가하는 제품 버전의 업데이트 ZIP을 만듭니다. 다음은 Windows PowerShell 예시입니다.

사용자에게 전달하는 에디션별 Windows ZIP과 달리, 자동 교체의 `package.zip`에는 같은 후보의 일반·개발자 파일과 업데이트 메타데이터가 들어갑니다. 이 패키지는 기존 업데이트 슬롯과 호환됩니다.

회사용 비서명 portable은 숫자 빌드 버전을 사용합니다. Linux 업데이트용 개발자 실행 파일을 별도로 게시할 때는 일반 빌드와 동일한 소스 SHA와 버전에 `LauncherEdition=Developer`, `LauncherCompanyPortableBuild=true`, `LauncherOfficialBuild=false`, `PublishSingleFile=true`를 설정합니다. 게시 서버에서 서명한 배포 메타데이터와 해시를 설치된 런처가 확인합니다.

```powershell
python tools/package-launcher-update.py --general .\publish\UeDtLauncher.exe --developer .\publish\UeDtLauncher.Developer.exe --output .\publish\launcher-update
```

FTP로 제출하거나 별도 승인된 서명 HTTP에 `--http-config`와 developer portable 설정을 사용합니다. `ue-dt-launcher:prod:stable`의 OS별 게시와 승격을 각각 확인하고, 업데이트 대상 PC에 해당 트랙 접근이 있는지 조회합니다. Windows와 Linux PC에서 [업데이트 상태](../clients/windows.md#런처-업데이트) 또는 [Linux 다음 실행](../clients/linux.md#런처-업데이트)을 확인하세요.
