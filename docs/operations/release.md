# UE 패키지 준비·반입·검증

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

<picture>
  <source media="(max-width: 560px) and (prefers-color-scheme: dark)" srcset="../diagrams/deploy-phone-dark.png">
  <source media="(max-width: 560px)" srcset="../diagrams/deploy-phone.png">
  <source media="(prefers-color-scheme: dark)" srcset="../diagrams/deploy-dark.png">
  <img width="900" src="../diagrams/deploy-light.png" alt="UE 패키지 준비와 FTP 반입부터 서버 게시·권장판 지정, PC 설치까지">
</picture>

[자세히 보기 · HTML 내려받아 열기](../diagrams/deploy.html)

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

`--dry-run`은 플랫폼·빌드·갈래·진입점·전체 파일 요약만 출력합니다. 실제 준비 명령은 **이 PC 에 파일만 만듭니다(업로드하지 않음)**을 표시하고 확인 입력 없이 새 폴더에 `package.zip`과 외부 `release.json`을 만듭니다. 출력의 FTP 반입 위치와 접수 명령은 운영 환경에 맞게 확인하세요. 대상이 이미 있으면 기존 결과를 보존하며, `--output-dir`로 기존 상위 폴더 아래의 새 경로를 지정할 수 있습니다. 기존 자동화의 `--confirm`도 허용합니다.

Shipping의 기본 갈래는 `prod/stable`, Development는 `dev/beta`입니다. 프로필의 `buildTracks` 또는 명령줄 `--environment`·`--channel`이 허용된 사용자 지정 갈래를 선택합니다. prod/stable은 Shipping용입니다. 탐지가 모호하면 후보 경로를 확인하고 빌드별로 분리하거나 `--build shipping`, `--build development`, `--platform`을 사용합니다. Development의 `.debug`와 `.sym`은 기본 제외이며 `--include-debug-symbols`로 포함할 수 있습니다. ZIP 경로 중복·대소문자 충돌이 나오면 원본의 실제 파일 구조를 확인합니다.

### 기존 ZIP의 release.json 작성

ZIP을 이미 만들었다면 UE의 실제 시작 파일 경로를 ZIP 안에서 확인하세요. **Windows 개발 PC · PowerShell**에서 승인한 런처 CLI와 ZIP을 같은 작업 폴더에서 사용합니다. 아래 예시는 demo의 Windows Development 확인판입니다.

~~~powershell
.\UeDtLauncher.exe release-metadata --zip .\Demo.zip --project-id demo --environment dev --channel beta --version 2.4.0 --platform windows-x64 --entry-point Demo.exe --output .\release.json | Out-Host
~~~

생성된 release.json에서 프로젝트·트랙·버전·OS·진입점과 ZIP의 이름·크기·SHA-256을 대조합니다. ZIP이 바뀌면 같은 파일에 대한 메타데이터를 다시 생성합니다. 진입점이 없다는 오류가 나오면 ZIP 안의 상대 경로와 대소문자를 확인합니다. Linux에서는 ./UeDtLauncher와 linux-x64, 실행할 .sh 또는 바이너리 경로를 사용합니다.

## 기본 FTP 반입과 게시

**UE 패키지 개발자 / FTP 클라이언트**. 개발 또는 운영 트랙과 OS를 먼저 확인합니다. 버전·트랙·OS별 완료 폴더를 새로 만들고 ZIP과 외부 release.json을 바이너리 모드로 올립니다. 두 파일을 닫은 뒤 FTP 완료 폴더 이름을 운영자에게 전달합니다. 전송한 파일의 독립 원본 사본은 개발 PC에 보관합니다. 두 파일이 모두 도착하기 전에는 접수를 요청하지 않습니다.

운영자가 게시한 뒤 작업 ID, 프로젝트, 버전과 트랙으로 개발 PC에서 확인합니다. 실수로 잘못된 파일을 올렸다면 승인 전에 운영자에게 중지를 요청합니다. 접수 중인 폴더에 새 파일을 쓰거나 이미 처리된 이름으로 덮어쓰지 않습니다. [서버 게시와 승격](server.md#3d-앱-게시와-승격)

## SSH 전송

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

두 전송이 완료되면 임시 이름이 최종 이름으로 바뀌고 상태 조회에서 pending을 확인할 수 있습니다. 키 인증, 확인한 서버 호스트 키, 쓰기 권한 또는 출력의 단계별 원인을 점검하세요. 작업 사본은 실패하거나 `--keep-work`를 사용하면 보존됩니다. 파일이 고쳐졌으면 새 ID로 제출하세요.

**운영자 / Linux 서버 콘솔**의 **1 접수 현황**·**2 작업 상세**에서 작업을 확인하고 **3 승인**에서 버전을 확인합니다. **12**에서 정확한 이름으로 접근할 때는 `incoming <폴더명>`을 사용합니다. 승인 성공은 게시 상태이며 첫 버전도 명시 승격이 필요합니다.

콘솔은 80열에서 접수·배포, 상태, PC·권한, 저장소, 프로젝트를 표시합니다. 메인 메뉴의 Enter는 **16 현재 상태**를 엽니다. 목록에 대상이 하나일 때 프롬프트에 Enter 선택이 표시되며, 긴 ID는 표시된 번호로 선택할 수 있습니다. 번호 선택 화면에서는 **0 돌아가기**를 사용하고, ID나 경로를 직접 입력하는 화면에서는 빈 줄로 돌아갑니다. 변경 직전에 작업, 대상, 효과를 읽고 `y`를 한 번 입력합니다. `Y`도 승인으로 처리하며, 다른 입력이나 Enter, 입력 종료는 취소입니다.

**12 접수 승인·승격**은 **1 FTP 완료 폴더**를 기본으로 열며 **2 기존 업로드 ID** 또는 **3 incoming 폴더**를 선택할 수도 있습니다. 접수 대상을 입력한 뒤 작업에서 Enter를 누르면 게시·승격을 선택합니다. 검증을 완료한 경우 사유에 Enter를 눌러 **검증 완료**를 쓰거나 실제 검증 내용을 입력합니다. **6 승격**에서도 같은 사유를 선택할 수 있습니다. 한 번 확인하면 게시 후 서명된 Manifest를 검사하고 화면의 트랙 리비전으로 승격합니다. 게시 완료와 승격 중단이 함께 표시되면 현재 권장판을 확인하고, 같은 업로드 ID로 12번을 다시 열거나 6번에서 새 승격을 검토합니다. 게시만 선택하면 현재 권장판은 유지되고 **승격 미실행**이 표시됩니다.

변경 뒤 영향받은 대상의 **현재 상태**가 표시됩니다. **16 현재 상태**에서 트랙을 선택하면 권장판, 직전 권장판, 최근 작업과 버전별 승격 상태를 조회할 수 있습니다. 기존 권장판이 있고 새 버전을 게시만 했다면 새 버전에 **게시만 됨 · 승격 필요(6번)**가 표시됩니다. 런처 자체 업데이트는 앱 트랙과 별도로 해당 OS의 `ue-dt-launcher` 트랙을 선택합니다. 최신 상태 조회가 실패하면 오류 원인을 확인한 뒤 16번을 다시 실행합니다. 서버 전체는 [18 서버 한눈에 보기](server.md#반영-뒤-빠른-확인)에서 조회합니다.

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

IP/CIDR, 등록 요청키, 본문 해시와 두 grant가 모두 유효해야 합니다. 권한이 표시되지 않으면 [PC 등록](server.md#등록-프로필과-pc-관리)과 운영 정책을 대조합니다.

**등록된 개발자 / Windows PowerShell**에서 portable 설정 및 원본을 지정하고 미리보기를 검토한 뒤 전송합니다.

```powershell
$params = @('--project-profile', '.\project.json', '--version', '1.2.3', '--source', 'D:\builds\Demo Windows.zip', '--config', '.\launcher.config.json')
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

**개발 확인 PC · 등록 계정**. 승인된 Developer ZIP 또는 MSI와 발급받은 개발 등록 프로필을 사용합니다. 앱을 검증할 트랙과 같은 OS에서 진행합니다. Developer portable의 실행 파일은 UeDtLauncher.Developer.exe입니다. 운영자가 해당 권한을 부여한 뒤 새 버전을 확인합니다.

## 정확한 버전 검증

1. 운영자에게 게시된 릴리스 ID 및 정확한 프로젝트·환경·채널·OS·버전을 받습니다.
2. 개발자 화면에서 해당 프로그램과 OS에 허용된 **환경**과 **채널**을 고른 뒤 **권장 버전** 또는 **특정 버전**을 선택합니다. 특정 버전을 고르면 설치 상태 확인이 시작됩니다. **버전 목록**에서 행을 선택하면 그 버전으로 고정됩니다. **선택한 배포**와 **이 선택의 설치 상태**에서 대상과 상태를 확인하세요. 고정을 풀려면 **권장 버전으로 전환**을 누릅니다.
3. 설치가 필요한 경우 버전이 적힌 **업데이트** 버튼으로 설치합니다. 버전이 적힌 **실행**을 누르면 열리는 **개발자 배포 실행 확인**에서 대상 값을 다시 비교한 뒤 **선택 버전 실행**을 누릅니다. 실행된 UE 앱의 시작·대표 동작·정상 종료와 런처 결과를 기록하세요.
4. 검증한 대상과 결과를 운영자에게 전달합니다. 이어지는 [승격](server.md#3d-앱-게시와-승격)은 운영자가 결정합니다.

허용된 미승격판도 **특정 버전**에 표시될 수 있습니다. 버전이 없다면 환경·채널과 PC 권한, 승인 상태, 빌드 대상 OS를 확인합니다. 버전 행에는 권장 여부와 선택한 버전이 배지로 표시되며, 등록된 빌드 종류가 있을 때 **Shipping** 또는 **Development**가 표시됩니다. 방향키로 버전 목록을 이동하고 상태를 확인하세요. 화면의 **권장 버전**과 **특정 버전**은 설정 값 `latest`와 `exact`에 대응합니다.

## 복구와 지원

**개발자 설정 → 연결·준비 상태 점검**에서 연결을 점검합니다. Portable 서버 주소는 일반 런처와 같은 [연결 상세 보기](../clients/windows.md#연결-점검)에서 확인하고 복사할 수 있습니다.

**개발자 / 같은 PC와 exact 선택**에서 **유지보수 및 진단**을 엽니다. **검증/복구**는 서명된 Manifest에 따라 파일을 다시 검증·적용합니다. **백업 복원**은 해당 설치의 백업 ID·시각과 복원 상태를 확인하고 적용합니다. 별도로 설치된 이전 판을 쓰려면 **버전 목록**에서 그 판을 직접 선택하세요. 실행 중이거나 상태가 불명확하면 변경이 차단됩니다. 작업 기록과 지원 ID를 복사한 뒤 [증상별 조치](../troubleshooting.md)를 확인합니다.

## 런처 업데이트 발행

**배포 도구 담당 / 게시한 대상 OS**에서 동일 커밋의 일반·개발자 portable 단일 파일을 검증하고 증가하는 제품 버전의 업데이트 ZIP을 만듭니다. 다음은 Windows PowerShell 예시입니다.

사용자에게 전달하는 에디션별 Windows ZIP과 달리, 자동 교체의 `package.zip`에는 같은 후보의 일반·개발자 파일과 업데이트 메타데이터가 들어갑니다. 이 패키지는 기존 업데이트 슬롯과 호환됩니다.

회사용 비서명 portable은 숫자 빌드 버전을 사용합니다. Linux 업데이트용 개발자 실행 파일을 별도로 게시할 때는 일반 빌드와 동일한 소스 SHA와 버전에 `LauncherEdition=Developer`, `LauncherCompanyPortableBuild=true`, `LauncherOfficialBuild=false`, `PublishSingleFile=true`를 설정합니다. 게시 서버에서 서명한 배포 메타데이터와 해시를 설치된 런처가 확인합니다.

```powershell
python tools/package-launcher-update.py --general .\publish\UeDtLauncher.exe --developer .\publish\UeDtLauncher.Developer.exe --output .\publish\launcher-update
```

FTP로 제출하거나 별도 승인된 서명 HTTP에 `--http-config`와 developer portable 설정을 사용합니다. `ue-dt-launcher:prod:stable`의 OS별 게시와 승격을 각각 확인하고, 업데이트 대상 PC에 해당 트랙 접근이 있는지 조회합니다. Windows와 Linux PC에서 [업데이트 상태](../clients/windows.md#런처-업데이트) 또는 [Linux 다음 실행](../clients/linux.md#런처-업데이트)을 확인하세요.
