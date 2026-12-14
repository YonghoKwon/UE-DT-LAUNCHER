# UE 패키지 준비·반입·검증

> **이 PC에 맞게 바꿀 값**
>
> 프로젝트 ID, 대상 OS·트랙·정확한 버전, 패키지 경로, 승인 반입 위치와 개발자 런처 설정을 확인합니다.

Windows 개발자 PC에서 `Get-Location`과 `Get-Item -LiteralPath <경로>`, Linux에서는 `pwd`와 `ls -ld -- <경로>`로 실제 입력을 확인합니다. 서버 운영자는 [현재 게시본과 저장소](server.md)에서 접수 경로를 찾습니다.

## 기본 배포 순서

1. [패키지 준비](#패키지-준비)에서 ZIP과 `release.json`을 만들고 SHA-256을 대조합니다.
2. [기본 FTP 반입과 게시](#기본-ftp-반입과-게시)에서 두 파일을 완료 폴더에 올리고 폴더 이름을 운영자에게 전달합니다.
3. [접수와 게시 확인](#접수와-게시-확인)에서 운영자가 알려 준 작업 ID와 게시 버전을 확인합니다.
4. [정확한 버전 검증](#정확한-버전-검증)에서 지정된 개발 트랙과 버전으로 설치·실행하고 결과를 전달합니다.
5. [검증 후 승격](#검증-후-승격)에서 운영자가 권장판을 지정하면 대상 PC에서 확인합니다.

<picture>
  <source media="(max-width: 560px) and (prefers-color-scheme: dark)" srcset="../diagrams/deploy-phone-dark.png">
  <source media="(max-width: 560px)" srcset="../diagrams/deploy-phone.png">
  <source media="(prefers-color-scheme: dark)" srcset="../diagrams/deploy-dark.png">
  <img width="900" src="../diagrams/deploy-light.png" alt="UE 패키지 준비와 FTP 반입부터 서버 게시·권장판 지정, PC 설치까지">
</picture>

## 패키지 준비

**배포 개발자 / UE 빌드 PC**에서 완성 패키지 폴더 또는 ZIP, 버전 번호와 프로젝트 프로필을 준비합니다. `project.json` 최소 예시는 다음과 같습니다. 실제 등록 프로젝트와 같은 ID를 사용하세요.

```json
{"schemaVersion":1,"projectId":"demo","displayName":"DT Simulator"}
```

**Windows PowerShell**

```powershell
# 이 PC에 맞게 바꿀 값
$source = 'D:\builds\Demo Windows.zip'
$version = '1.2.3'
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
version=1.2.3
# 현재 폴더와 입력 위치 확인
pwd
ls -ld -- "$source" ./project.json
./UeDtLauncher prepare-package --project-profile ./project.json --source "$source" --version "$version" --dry-run
./UeDtLauncher prepare-package --project-profile ./project.json --source "$source" --version "$version"
```

`--dry-run`에서 플랫폼·빌드·트랙·진입점·파일 요약을 대조한 뒤 실제 준비 명령을 실행합니다. Shipping은 기본적으로 `prod/stable`, Development는 `dev/beta`를 사용합니다. 프로젝트에 허용된 다른 트랙은 프로필의 `buildTracks`나 `--environment`·`--channel`로 선택합니다.

- **정상 결과** — 새 폴더에 `package.zip`과 외부 `release.json`이 생깁니다. 자동화에서 사용하는 기존 `--confirm`도 허용합니다. Development의 `.debug`와 `.sym`은 기본 제외이며 `--include-debug-symbols`로 포함할 수 있습니다.
- **안 되면** — 빌드 탐지가 모호하면 빌드별로 폴더를 분리하거나 `--build shipping`, `--build development`, `--platform`을 지정합니다. ZIP 경로 충돌은 원본의 대소문자와 중복을 확인합니다. 대상 폴더가 이미 있으면 `--output-dir`로 기존 상위 폴더 아래의 새 경로를 지정합니다.

### 기존 ZIP의 `release.json` 작성

ZIP을 이미 만들었다면 UE의 실제 시작 파일 경로를 ZIP 안에서 확인하세요. **Windows 개발 PC · PowerShell**에서 승인한 런처 CLI와 ZIP을 같은 작업 폴더에서 사용합니다. 아래 예시는 demo의 Windows Development 확인판입니다.

```powershell
.\UeDtLauncher.exe release-metadata --zip .\Demo.zip --project-id demo --environment dev --channel beta --version 2.4.0 --platform windows-x64 --entry-point Demo.exe --output .\release.json | Out-Host
```

- **정상 결과** — 생성된 `release.json`에서 프로젝트·트랙·버전·OS·진입점과 ZIP의 이름·크기·SHA-256을 대조합니다. ZIP이 바뀌면 같은 파일에 대한 메타데이터를 다시 생성합니다.
- **안 되면** — 진입점이 없다는 오류가 나오면 ZIP 안의 상대 경로와 대소문자를 확인합니다. Linux에서는 `./UeDtLauncher`와 `linux-x64`, 실행할 `.sh` 또는 바이너리 경로를 사용합니다.

## 기본 FTP 반입과 게시

**UE 패키지 개발자 / FTP 클라이언트**에서 등록된 프로젝트·트랙·OS와 승인된 반입 위치를 확인합니다. 번들 배치에서 서버의 완료 폴더 상위 경로는 `/dt/store/ftp-inbox`입니다. FTP 화면에는 서버 절대 경로가 다르게 보일 수 있으므로 운영자가 알려 준 접속 경로를 사용합니다.

1. 상위 폴더 바로 아래에 `demo-dev-beta-2.4.0-windows-x64`처럼 버전·트랙·OS가 드러나는 새 완료 폴더를 만듭니다.
2. Windows에서는 `Get-FileHash -Algorithm SHA256 -LiteralPath .\package.zip`, Linux에서는 `sha256sum ./package.zip`으로 ZIP의 SHA-256을 확인합니다. `release.json`의 `packageSha256`과 일치해야 합니다. 다른 ZIP 이름을 사용했다면 그 이름으로 명령을 실행합니다.
3. ZIP과 외부 `release.json`을 새 폴더에 바이너리 모드로 올립니다. 서버는 접수 확정 시 두 FTP 원본을 게시 질문 전에 삭제합니다. 독립 원본을 개발 PC에 보관합니다.

- **정상 결과** — 두 전송이 끝나고 FTP에 두 파일이 보입니다. 운영자에게 완료 폴더 이름과 검증한 ZIP SHA-256을 보냅니다.
- **안 되면** — 두 파일이 도착할 때까지 접수를 요청하지 않습니다. 잘못 올렸다면 승인 전에 운영자에게 중지를 요청하고, 접수 중인 폴더는 그대로 둡니다.

## 접수와 게시 확인

운영자에게 작업 ID와 게시 결과를 받습니다. 프로젝트·트랙·버전·OS를 대조하고, 검증을 위해 **게시만** 처리할 대상을 합의합니다. 운영 절차는 [서버 게시와 승격](server.md#3d-앱-게시와-승격)에서 확인합니다.

- **정상 결과** — 운영자가 게시된 릴리스 ID를 전달하고 개발자가 게시한 바로 그 트랙에서 특정 버전을 고를 수 있습니다. Development 예시는 `dev/beta`이며, 이 트랙의 승격으로 `prod/stable`은 바뀌지 않습니다.
- **안 되면** — 접수 실패나 게시 결과가 불명확하면 운영자에게 완료 폴더와 기존 작업 ID를 전달합니다. 운영자가 접수 상태를 확인한 뒤 재전송 여부를 결정합니다.

## 정확한 버전 검증

**개발 확인 PC · 등록 계정**. 승인된 Developer ZIP 또는 MSI와 발급받은 개발 등록 프로필을 사용합니다. 앱을 검증할 트랙과 같은 OS에서 진행합니다. Developer portable의 실행 파일은 `UeDtLauncher.Developer.exe`입니다. 운영자가 해당 권한을 부여한 뒤 새 버전을 확인합니다.

1. 운영자에게 게시된 릴리스 ID 및 정확한 프로젝트·환경·채널·OS·버전을 받습니다.
2. 개발자 화면에서 해당 프로그램과 OS에 허용된 **환경**과 **채널**을 고른 뒤 **권장 버전** 또는 **특정 버전**을 선택합니다.
   - **버전 목록**에서 행을 선택하면 그 버전으로 고정되고 설치 상태 확인이 시작됩니다.
   - **선택한 배포**와 **이 선택의 설치 상태**에서 대상과 상태를 봅니다. 고정을 풀려면 **권장 버전으로 전환**을 누릅니다.
3. 설치가 필요한 경우 버전이 적힌 **업데이트** 버튼으로 설치합니다. 버전이 적힌 **실행**을 누르면 열리는 **개발자 배포 실행 확인**에서 대상 값을 다시 비교한 뒤 **선택 버전 실행**을 누릅니다. 실행된 UE 앱의 시작·대표 동작·정상 종료와 런처 결과를 기록하세요.
4. 검증한 대상과 결과를 운영자에게 전달합니다. 이어지는 [승격](server.md#3d-앱-게시와-승격)은 운영자가 결정합니다.

등록된 빌드 종류는 **Shipping** 또는 **Development**로 표시됩니다. 화면의 **권장 버전**과 **특정 버전**은 각각 `latest`와 `exact`에 대응합니다.

- **정상 결과** — 허용된 미승격판도 **특정 버전**에 나타날 수 있습니다. 확인한 버전으로 정상 시작·종료한 기록을 운영자에게 보냅니다.
- **안 되면** — 버전이 없다면 환경·채널·PC 권한·게시 상태·대상 OS를 확인합니다. 실행 오류가 나면 [복구와 지원](#복구와-지원)을 확인합니다.

## 검증 후 승격

**서버 운영자**는 개발자가 확인한 릴리스 ID와 트랙이 일치하는지 대조한 뒤 [서버 게시와 승격](server.md#3d-앱-게시와-승격)을 따릅니다.

- **정상 결과** — 서버와 대상 PC에서 승인한 버전이 권장판으로 표시됩니다.
- **안 되면** — 운영자가 현재 권장판과 작업 상태를 확인합니다. 게시만 끝났으면 같은 릴리스에 대해 승격을 검토하고, 적용한 권장판에 문제가 있으면 운영 문서의 원복 절차를 사용합니다.

## 복구와 지원

**개발자 설정 → 연결·준비 상태 점검**에서 연결을 점검합니다. Portable 서버 주소는 일반 런처와 같은 [연결 상세 보기](../clients/windows.md#연결-점검)에서 확인하고 복사할 수 있습니다.

**개발자 / 같은 PC와 `exact` 선택**에서 **유지보수 및 진단**을 엽니다. **검증/복구**는 서명된 Manifest에 따라 파일을 다시 검증·적용합니다. **백업 복원**은 해당 설치의 백업 ID·시각과 복원 상태를 확인하고 적용합니다. 별도로 설치된 이전 판을 쓰려면 **버전 목록**에서 그 판을 직접 선택하세요.

- **정상 결과** — 선택한 버전의 파일 검증이나 백업 복원이 완료됩니다.
- **안 되면** — 실행 중이거나 상태가 불명확하면 변경이 차단됩니다. 작업 기록과 지원 ID를 복사한 뒤 [증상별 조치](../troubleshooting.md)를 확인합니다.

## 선택 전송 방식

FTP를 사용할 수 없는 경우에만 승인된 SSH 또는 서명 HTTP 경로를 사용합니다.

### SSH 전송

**개발자 / Windows PowerShell**. 운영자가 승인한 키·`known_hosts`·incoming 및 상태 조회 경로를 담은 `upload.profile.json`과 프로젝트 프로필을 준비합니다. `upload check`는 키 인증과 권한 조회입니다. 실제 전송과 서버 접수를 검증하려면 이어지는 업로드와 ID 조회를 확인하세요.

```powershell
.\UeDtLauncher.exe upload check --profile .\upload.profile.json | Out-Host
.\UeDtLauncher.exe upload --profile .\upload.profile.json --project-profile .\project.json --zip .\Demo.zip --version 1.2.3 --dry-run | Out-Host
.\UeDtLauncher.exe upload --profile .\upload.profile.json --project-profile .\project.json --zip .\Demo.zip --version 1.2.3 | Out-Host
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
args=(--profile ./upload.profile.json --project-profile ./project.json --zip ./Demo.zip --version 1.2.3)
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

- **정상 결과** — 두 전송 뒤 임시 파일명이 최종 이름으로 바뀝니다. 상태 조회에서 `pending`과 업로드 ID를 확인하고 운영자에게 전달합니다. 운영자는 **1 접수 현황**, **2 작업 상세**, **3 승인**에서 대상과 버전을 확인합니다. **12 접수 승인·승격**에서 정확한 폴더는 `incoming <폴더명>`, FTP 접수 ID는 `ftp-id <ID>`로 찾을 수 있습니다.
- **안 되면** — 키, 승인된 호스트 키, 쓰기 권한과 오류 단계를 점검합니다. 실패하거나 `--keep-work`를 지정하면 작업 사본이 남습니다. 파일을 고친 경우 새 ID로 제출합니다.

#### 운영 콘솔 선택과 승인

| 위치 | 확인 방법 |
|---|---|
| 기본 화면 | Enter를 누르면 **16 현재 상태**가 열립니다. 목록에서 긴 ID는 표시된 번호로 선택합니다. 번호 화면의 **0 돌아가기**와 ID·경로 화면의 빈 줄은 각각 뒤로 가기입니다. |
| 변경 승인 | 작업·대상·효과를 읽고 `y` 또는 `Y`로 승인합니다. Enter나 다른 입력은 취소합니다. |
| **12 접수 승인·승격** | **1 FTP 완료 폴더**, **2 기존 업로드 ID**, **3 incoming 폴더** 중 하나를 선택합니다. 검증 전에는 게시만 선택합니다. 검증이 끝났다면 **6 승격**에서 실제 검증 사유 또는 **검증 완료**를 선택합니다. 작업 선택 화면의 Enter는 게시·승격을 선택합니다. |
| **16 현재 상태** | 트랙별 현재·직전 권장판, 최근 작업과 버전별 승격 상태를 확인합니다. 런처 업데이트는 OS별 `ue-dt-launcher` 트랙에서 별도로 확인합니다. |

- **정상 결과** — 게시만 선택하면 **승격 미실행**이 표시되고 현재 권장판은 유지됩니다.
- **안 되면** — 게시 완료와 승격 중단이 함께 나오면 **16 현재 상태**에서 권장판을 확인합니다. 기존 업로드 ID로 **12**를 다시 열거나 **6**에서 해당 버전의 승격을 검토합니다.

### 선택형 서명 HTTP 업로드


아래 서버 명령은 **운영자 / Linux 서버 Bash**에서 사용합니다. [설치 방식](server.md#배치-방식과-파일시스템)에 맞게 게시본과 설정 경로를 지정합니다. 아래는 번들 배치의 예시입니다. 수동 설치에서는 서비스의 실행 파일과 `--config` 경로를 사용합니다.

```bash
server=/dt/publish/dt-current/server-linux-x64/UeDtLauncher.DistributionServer
config=/dt/config/server.json
readlink -e -- "$server" "$config"
```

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

IP/CIDR, 등록 요청키, 본문 해시와 두 grant가 모두 유효해야 합니다. 권한이 표시되지 않으면 [PC 등록](server.md#등록-프로필과-pc-관리)과 운영 정책을 대조합니다.

**등록된 개발자 / Windows PowerShell**에서 portable 설정 및 원본을 지정하고 미리보기를 검토한 뒤 전송합니다.

```powershell
$params = @('--project-profile', '.\project.json', '--version', '1.2.3', '--source', 'D:\builds\Demo Windows.zip', '--config', '.\launcher.config.json')
.\UeDtLauncher.exe publish-package @params --dry-run | Out-Host
.\UeDtLauncher.exe publish-package @params --confirm | Out-Host
```

- **정상 결과** — 서버 검사 뒤 `pending`과 ID가 표시됩니다.
- **안 되면** — 출력된 `Saved work`를 지정해 이어받습니다.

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

- **정상 결과** — 운영자의 게시 승인이 끝나면 개발자에게 `exact` 검증 대상을 전달합니다.
- **안 되면** — 같은 업로드 ID와 폴더의 접수 결과를 확인합니다. 서명 HTTP 전송 자체는 접수까지 진행합니다.

## 런처 업데이트 발행

**배포 도구 담당 / 게시한 대상 OS**에서 동일 커밋의 일반·개발자 portable 단일 파일을 검증하고 증가하는 제품 버전의 업데이트 ZIP을 만듭니다. 다음은 Windows PowerShell 예시입니다.

사용자에게 전달하는 에디션별 Windows ZIP과 달리, 자동 교체의 `package.zip`에는 같은 후보의 일반·개발자 파일과 업데이트 메타데이터가 들어갑니다. 이 패키지는 기존 업데이트 슬롯과 호환됩니다.

회사용 비서명 portable은 숫자 빌드 버전을 사용합니다. Linux 업데이트용 개발자 실행 파일을 별도로 게시할 때는 일반 빌드와 동일한 소스 SHA와 버전에 `LauncherEdition=Developer`, `LauncherCompanyPortableBuild=true`, `LauncherOfficialBuild=false`, `PublishSingleFile=true`를 설정합니다. 게시 서버에서 서명한 배포 메타데이터와 해시를 설치된 런처가 확인합니다.

```powershell
python tools/package-launcher-update.py --general .\publish\UeDtLauncher.exe --developer .\publish\UeDtLauncher.Developer.exe --output .\publish\launcher-update
```

FTP로 제출하거나 별도 승인된 서명 HTTP에 `--http-config`와 developer portable 설정을 사용합니다.

- **정상 결과** — `ue-dt-launcher:prod:stable`의 OS별 게시·승격이 완료되고 승인 PC에서 업데이트 상태가 표시됩니다.
- **안 되면** — 대상 PC에 해당 OS의 런처 트랙 접근이 있는지 확인합니다. [Windows 업데이트](../clients/windows.md#런처-업데이트) · [Linux 업데이트](../clients/linux.md#런처-업데이트)
