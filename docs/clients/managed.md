# 관리형 PC와 Agent

> **이 PC에 맞게 바꿀 값**
>
> 승인 MSI 또는 RPM, 보호 설정·서비스 계정, 사용자 화면 설정을 확인합니다.

현재 설치는 Windows PowerShell의 `Get-Service` 또는 Linux Bash의 `systemctl list-unit-files --type=service`에서 찾습니다. 실행 파일과 사용자 설정은 [Windows 경로 확인](windows.md#시작과-바로가기)과 [Linux 경로 확인](linux.md) 절차를 사용합니다.

**PC 관리자**가 승인된 설치본과 보호 운영 설정을 설치합니다. Windows MSI의 일반판은 일반 EXE와 Agent, 개발자판은 일반·개발자 EXE와 Agent를 포함합니다. Linux의 Developer RPM은 같은 버전의 기본 RPM에 의존합니다.

Agent는 IPC로 요청받아 설치합니다. GUI/CLI의 사용자 앱은 사용자 세션에서 시작합니다.

## MSI 설치와 업데이트

**Windows 관리자 PowerShell**에서 승인된 MSI의 서명 및 신뢰 경로의 SHA-256을 대조합니다. 업데이트와 제거 전 사용자 앱을 정상 종료하고 설정·설치 상태·사용자 데이터의 위치와 백업을 확인하세요.

```powershell
Get-AuthenticodeSignature -LiteralPath 'C:\Deploy\Launcher.msi'
Get-FileHash -Algorithm SHA256 -LiteralPath 'C:\Deploy\Launcher.msi'
msiexec.exe /i "C:\Deploy\Launcher.msi" /L*v "C:\Deploy\install.log"
Get-CimInstance Win32_Service -Filter "Name='UeDtLauncherAgent'" | Select-Object Name, State, StartName
```

설치 성공 및 요청된 재부팅 후 서비스와 계정 `NT AUTHORITY\LocalService`를 확인합니다. [PC 직접 또는 일괄 등록](../operations/server.md#등록-프로필과-pc-관리) 후 보호 설정이 준비되면 다음 반영 단계로 진행합니다. 업데이트는 동일 제품 계열의 승인된 더 높은 버전으로 같은 설치 명령을 사용합니다.

제거는 현재 MSI에 `msiexec.exe /x`를 사용합니다. 오류가 발생하면 설치 로그와 서비스 상태를 보존하고 이전 정상 설치와 인벤토리를 대조합니다.

- **정상 결과** — 승인한 Windows 설치판과 Agent가 실제 관리 대상 PC에 반영됩니다.
- **안 되면** — 설치기 출력과 서비스 상태를 확인하고 현장 승인 절차의 복구 조건을 따릅니다.

## RPM 설치와 업데이트

**Linux PC 관리자 / 터미널**에서 승인된 기본 RPM과 필요한 경우 같은 버전의 개발자 RPM을 준비합니다. 패키지 서명과 신뢰 경로의 해시를 먼저 확인합니다. 다음은 기본 RPM 예시입니다.

```bash
rpm -K ./ue-dt-launcher-1.2.3-1.x86_64.rpm
sha256sum ./ue-dt-launcher-1.2.3-1.x86_64.rpm
```

서명과 해시를 확인한 뒤 아래 한 줄을 실행하고 필요한 인증과 설치 승인을 화면에서 확인합니다.

```bash
sudo dnf install ./ue-dt-launcher-1.2.3-1.x86_64.rpm
```

설치 후 RPM 버전과 unit을 확인합니다. 업데이트 시 의존 RPM 버전을 함께 맞춥니다. 기존 설정은 보호 경로에서 새 판과 함께 검토합니다. 의존성 오류는 정확한 버전과 패키지 출처를 먼저 확인합니다.

- **정상 결과** — 설치한 RPM과 서비스 상태가 승인된 버전과 일치합니다.
- **안 되면** — 체크섬·서명·의존성과 패키지 설치 오류를 확인합니다.

## 보호 설정과 연결 확인

**PC 관리자**는 Windows의 `%ProgramData%\UE-DT Launcher\config\launcher.config.json`, Linux의 `/etc/ue-dt-launcher/launcher.config.json`에 Agent 운영 설정을 준비합니다. Agent 계정에 공개키·credential 읽기 권한을 부여하고 일반 사용자의 쓰기를 제한합니다. Linux 관리형의 개인키는 `uedt` 소유 0600이며 부모는 root:uedt 0750입니다. 설정을 반영할 때 승인된 서비스 변경 시간에 명령을 실행합니다.

**Windows 관리자 PowerShell**

```powershell
Restart-Service -Name UeDtLauncherAgent
Get-Service -Name UeDtLauncherAgent
```

**Linux PC 관리자 터미널**

```bash
sudo systemctl enable --now ue-dt-launcher-agent.service
```

서비스 설정을 갱신한 경우 같은 터미널에서 아래 한 줄로 다시 시작합니다.

```bash
sudo systemctl restart ue-dt-launcher-agent.service
```

시작 후 상태를 확인합니다.

```bash
systemctl status ue-dt-launcher-agent.service
```

사용자에게 별도 **선택 전용 화면 설정**을 배포합니다. Windows에서 선택 전용 파일을 만들고 같은 파일로 사용자 세션에서 연결을 확인하는 예입니다. 관리자 PC에서 새 파일로 만들어 배포하고, 사용자 세션에서 두 번째 줄을 실행합니다.

```powershell
.\UeDtLauncher.exe sample-config --mode managed-client --project-id demo --output .\launcher.config.json
.\UeDtLauncher.exe doctor --config .\launcher.config.json --online
```

개발자 PC에 새로 배포할 선택 전용 파일에는 관리자가 `"clientProfile": "developer"`를 추가합니다. 기존 역할 정보가 없는 설정은 그대로 사용할 수 있습니다. Agent의 보호 운영 설정에서 권한과 대상 트랙도 확인합니다.

서비스가 Running이고 온라인 진단의 실제 인증 Catalog를 확인합니다. 설정 경로 충돌이나 IPC 오류가 있으면 보호 설정을 사용자에게 복사하기 전에 서비스 로그와 선택 대상, 설정 파일 위치를 비교하세요. 기존 portable 설치를 연결할 때에는 관리자가 `import-install`의 사전 검사로 별도 경로를 확인합니다. 공유 InstallDir을 쓰는 Agent 이관 적용은 차단됩니다.

- **정상 결과** — 서비스 계정으로 연결을 확인하고 일반 사용자에게 비공개 설정이 노출되지 않습니다.
- **안 되면** — 실제 실행 계정과 권한, Agent 설정을 먼저 확인합니다.

## 서비스 실행과 예약 점검

**운영자 / 대상 PC**는 서비스 계정과 대상 버전을 승인받아 구성을 준비합니다. OS Agent 서비스는 IPC 대기 상태에서 동작합니다. `service --once`는 관리형 한 회차이며 자동 예약 등록을 수행하지 않습니다.

`service-run`의 활성 설치는 운영자가 정상 종료와 버전 전환을 확인합니다. health 실패 시 로그·snapshot과 백업을 확인하세요.

조회 전용 예약은 운영 설정에 `scheduledCheck.enabled=true`와 승인된 `intervalSeconds`를 지정한 뒤 한 회차를 확인합니다.

```bash
/opt/ue-dt-launcher/UeDtLauncher scheduled-check --config /etc/ue-dt-launcher/launcher.config.json
```

결과는 `checked`, `action-required`, `verification-pending`으로 구분합니다. 준비·설치 상태가 모두 확인돼야 `checked`입니다. Windows task와 Linux timer 템플릿은 기본 비활성이며 설치·실행 예약 대신 조회에만 사용합니다. 관리자에게 자동 정책을 적용하기 전에 서비스 계정으로 대상과 출력 상태를 검증하세요.

- **정상 결과** — 서비스 또는 예약 작업이 지정한 계정에서 조회를 실행합니다.
- **안 되면** — 서비스 상태, 작업 실행 시각과 같은 계정의 진단 출력을 확인합니다.

## 설치본 제작

**배포 도구 담당 / 저장소 루트**에서 정확한 제품 버전, 게시 환경, 승인된 서명 재료를 확인합니다. Windows PowerShell의 공식 빌드는 승인된 코드서명 인증서와 시간 스탬프 검증이 필요합니다.

```powershell
.\scripts\build-windows-installer.ps1 -Version 1.2.3 -OfficialBuild
```

**Linux 빌드 터미널**

```bash
bash ./scripts/build-rpm.sh 1.2.3
```

MSI는 `package-result.json`의 정확한 경로와 내장 파일 검증 결과를 확인합니다. RPM은 기본·개발자 패키지의 버전 및 파일 소유권과 서명 정보를 확인합니다. 서명·검증 실패의 경우 해당 실행의 결과와 입력 게시본을 대조합니다. 실제 OS 설치 수용은 [운영 인수](../operations/operational-acceptance.md)에서 기록합니다.

- **정상 결과** — 게시된 MSI·RPM의 해시와 검증 기록이 생성됩니다.
- **안 되면** — 서명과 게시 출력, 대상 플랫폼 입력을 확인합니다.
