# WindowsLab 도구 레퍼런스

개발용 Windows x64 PC와 테스트 LAN을 사용합니다. HTTP 요청은 서명하지만 전송 내용은 평문입니다. 테스트 프로젝트·키·패키지를 사용하세요.

소스 ZIP 준비부터 두 버전과 다른 PC를 확인하는 순서는 [Windows 시험 배포 서버 실습](../../guides/windows-test-server.md)을 따릅니다.

## 1. 서버 준비와 시작

- 같은 소스의 자체 포함 **win-x64 DistributionServer**와 **일반 win-x64 런처** 게시 폴더를 준비합니다. [기능 지도 A1의 .NET 게시 명령](../feature-workflow.md#a1-실행-프로그램-만들기--개발-pc-저장소-루트)을 참고하고, 서버 게시 명령의 RID를 `win-x64`로 지정합니다.
- [공식 Caddy 2.11.9 Windows amd64 ZIP](https://github.com/caddyserver/caddy/releases/download/v2.11.9/caddy_2.11.9_windows_amd64.zip)을 압축 상태로 준비합니다. 도구가 ZIP과 실행 파일의 SHA-256을 확인합니다.
- 현재 사용자로 PowerShell을 열고 `WindowsLab.cmd`를 사용하세요. 실행 정책 옵션은 래퍼가 시작한 프로세스에만 적용됩니다.
- `Get-ExecutionPolicy -List`로 확인하세요. GPO의 `MachinePolicy` 또는 `UserPolicy`가 우선하므로, 서명을 요구하면 승인된 서명본을 사용하고 스크립트가 금지된 PC에서는 실행할 수 없습니다.

```powershell
$Lab = '.\tools\windows-lab\WindowsLab.cmd'
$CaddyZip = Join-Path (Get-Location).Path 'caddy_2.11.9_windows_amd64.zip'
Invoke-WebRequest -UseBasicParsing -Uri 'https://github.com/caddyserver/caddy/releases/download/v2.11.9/caddy_2.11.9_windows_amd64.zip' -OutFile $CaddyZip -ErrorAction Stop
$LabIp = Read-Host '시험 서버의 실제 LAN IPv4'
& $Lab Start -Address $LabIp -ServerExe .\publish\server-win-x64\UeDtLauncher.DistributionServer.exe -LauncherExe .\publish\client-win-x64\UeDtLauncher.exe -CaddyZip $CaddyZip
```

예시 IP를 개발 PC의 테스트 LAN IPv4로 바꾸세요. 폴더 기본값은 `%LOCALAPPDATA%\UeDtWindowsLab`입니다. 다른 위치를 쓰면 매번 같은 `-Root`를 사용합니다. `Start` 재실행은 저장된 주소·키·프로세스를 재사용합니다. 주소를 바꾸려면 새 시험 폴더를 만드세요.

**방화벽.** 다른 PC 접속이 필요하면 Start가 출력한 명령을 관리자 PowerShell에서 실행합니다. 기본은 Private 프로필의 TCP 18080 한 포트입니다. 필요한 PC 주소로 `RemoteAddress`를 좁힐 수 있습니다. 백엔드 18500은 루프백입니다.

## 2. 다른 PC 등록

대상 PC에서 고유 PC ID로 다음을 실행하고 `pc01.enroll.json`만 개발 PC에 전달합니다. Linux는 `./UeDtLauncher`를, Windows 관리형 스트리밍은 아래 설명대로 `--storage managed`를 사용합니다.

```powershell
$ClientId = 'pc01'
.\UeDtLauncher.exe enroll prepare --name $ClientId --key-id "$ClientId-key" --client $ClientId --output .\enroll --storage portable | Out-Host
# 개발 PC에서 동일한 $ClientId를 지정하고 전달받은 등록 요청을 사용합니다.
$ClientIp = Read-Host '시험 클라이언트의 실제 IPv4'
& $Lab Add-Client -Enrollment ".\enroll\$ClientId.enroll.json" -ClientAddress $ClientIp -Project lab-demo -ClientKind WindowsClient -CredentialName $ClientId
```

세 곳에 같은 고유 이름을 씁니다. 대상 PC의 `enroll prepare --name`과 `--client`를 같은 값으로 지정하고, 개발 PC의 `-Enrollment`에는 그 이름으로 생성된 JSON을, `-CredentialName`에는 같은 이름을 지정합니다. 기존 등록 이름을 재사용하지 마세요. 이름이 어긋났다면 새 이름과 새 키로 준비부터 다시 등록합니다.

개발 PC에서 프록시가 볼 실제 PC IPv4를 넣습니다. `-ClientKind LinuxStreaming` 또는 `WindowsStreaming`을 선택할 수 있습니다. 기본 권한은 `prod/stable`입니다. 출력된 `client-pc01` 폴더의 공개 설정과 PEM을 대상 PC에 신뢰된 경로로 전달합니다. PC 요청 개인키는 대상 PC에 남습니다.

## 3. ZIP 올리기·승인·승격

`& $Lab Publish`가 incoming과 서버 콘솔 명령을 표시합니다. 직접 올릴 때는 매번 새 incoming 하위 폴더에 ZIP과 외부 `release.json`을 둡니다. 두 파일을 `.uploading` 이름으로 복사한 뒤 ZIP부터 최종 이름으로 바꾸세요. ZIP 이름은 `packageFile`과 일치해야 합니다.

UE 패키징 결과 폴더(예: `Windows`)를 통째로 ZIP에 넣으세요. 이미 압축한 파일의 최상위에 `Engine/`, `Demo/`, `Demo.exe`가 바로 보이면 새 `Windows` 폴더 안에 풀어 다시 묶습니다. ZIP에 담긴 `Windows`를 payload root로, 그 안의 `Demo.exe`를 실행 경로로 지정합니다. [폴더를 다시 묶는 명령](../feature-workflow.md#ue-패키지-zip-준비)

```powershell
& $Lab Publish -Zip .\Windows.zip -Project lab-demo -Version 1.0.0 -PayloadRoot Windows -EntryPoint Demo.exe
```

Linux ZIP에는 `-Platform linux-x64 -EntryPoint Demo.sh -ExecutablePaths Demo.sh`처럼 실제 실행 경로를 지정하세요. 콘솔에서 **pending 확인 → 승인 → 현재 revision 확인 → 명시 승격**합니다. v2도 같은 순서입니다. 이후 v1을 다시 승격해 추천 변경을 시험합니다. [콘솔 운영 절차](../distribution-workflow.md) · [release.json 만들기](../feature-workflow.md)

개발자용 ZIP은 같은 명령에 `-Environment dev -Channel beta`를 추가하고 콘솔에서 **dev/beta** 트랙을 승인·승격합니다.

## 4. 다른 PC에서 확인

### Windows 고성능 클라이언트

받은 묶음 옆에서 `UeDtLauncher.exe gui --config .\launcher.config.json`으로 열고 v1 설치·실행 → 앱 정상 종료 → 실행 버튼 자동 복귀를 확인합니다. v2 승격과 v1 재승격의 새 추천은 **상태 확인**으로 조회합니다. 개발자 PC는 자체 고유 PC ID·키로 준비하고 같은 등록 이름을 일관되게 사용합니다. `& $Lab Add-Client`에 `-Developer`를 추가하고 `UeDtLauncher.Developer.exe`에서 `dev/beta` 목록과 설치를 확인합니다.

### Linux 스트리밍 서버

`linux-x64` 런처와 받은 portable 설정을 실행 계정 경로에 둡니다. `./UeDtLauncher doctor --online --config launcher.config.json`으로 Catalog와 추천을 확인한 뒤 `run --config launcher.config.json --no-launch`로 설치하고 `run --config launcher.config.json`으로 실행합니다. 앱 정상 종료 후 v2에서 반복하고, v1 재승격 뒤에는 온라인 진단에서 추천이 바뀌는지 확인합니다.

### Windows 스트리밍 서버

기존 관리형 환경에서 관리자 PowerShell로 `enroll prepare --storage managed`를 사용합니다. 관리자 관리 경로 `%ProgramData%\UE-DT Launcher\config`에 공개키를 두고, `setup.json`의 origin·프로젝트·credential 이름·서명 키 ID로 `enroll finish --storage managed`를 실행합니다. 출력은 해당 관리 경로의 `launcher.config.json`이고, 운영 트랙은 `setup.json`과 맞춥니다. 기존 설정을 보존하고 관리자가 Agent에 반영합니다. 전달받은 묶음의 동명 파일은 선택 전용이므로 스트리밍 사용자 경로에 따로 둡니다.

로그인한 스트리밍 사용자 세션에서 **`doctor --online --config .\launcher.config.json` → `run --no-launch --config .\launcher.config.json` → `run --config .\launcher.config.json`** 순서로 확인합니다. v2에서도 앱을 정상 종료한 뒤 반복하고, v1 재승격은 먼저 진단으로 확인합니다. [관리형 등록 및 Agent 반영](../intranet-auth.md) · [무인 실행과 서비스 세션](../service-mode.md)

## 5. 정리

`& $Lab Status` → `& $Lab Stop` → `& $Lab Status`로 소유 프로세스가 모두 종료됐는지 확인합니다. 보존할 자료를 확인한 뒤 시험 폴더를 정리하고 시험에 추가한 방화벽 규칙을 제거합니다.

## 자주 막히는 곳

| 증상 | 확인과 조치 |
|---|---|
| HTTPS `curl.exe`가 코드 35 또는 `CRYPT_E_NO_REVOCATION_CHECK`로 실패 | Windows의 Caddy ZIP은 1절의 `Invoke-WebRequest`로 받습니다. 두 도구가 막히면 조직이 승인한 다른 PC에서 받은 공식 ZIP을 반입하고 `Start`의 해시 검사를 통과시킵니다. |
| 등록 뒤 `doctor`에 `authentication-failed` | PC의 `--name`과 `--client`, 서버의 `-Enrollment` 파일과 `-CredentialName`을 대조합니다. 이름이 어긋났다면 새 이름과 새 키로 처음부터 등록합니다. |
| 게시에서 payload root 또는 실행 파일을 찾지 못함 | ZIP 최상위에 패키지 폴더가 보이는지, `-EntryPoint`가 그 폴더 기준인지 확인합니다. |
