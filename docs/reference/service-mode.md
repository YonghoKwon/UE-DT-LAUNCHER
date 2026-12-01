# 무인 실행과 서비스 모드

문서 점검 2026-10-03 / codex/operations-hardening-closure 기준 현재 가이드. **현재 서비스는 앱을 자동 종료하거나 다른 버전으로 자동 전환하지 않습니다.** [실행 안전성·수동 복구](runtime-safety.md)를 함께 읽으세요.

`UeDtLauncher service` 반복 실행과 `UeDtLauncher.Agent` OS 서비스는 서로 다릅니다.

조회 전용 예약(2026-10-03): `scheduledCheck.enabled=true`와 관리자가 정한 `intervalSeconds`를 운영 설정에 명시하고 `UeDtLauncher scheduled-check --config ...`를 한 회차 실행한다. `installer/windows/CheckTask.xml.template`, `packaging/linux/ue-dt-check.timer.template`/service는 disabled placeholder이며 자동 등록하지 않는다. task IgnoreNew·StartWhenAvailable=false, timer Persistent=false로 겹침/누락 회차 몰아 실행을 방지한다. 설정·계정·주기를 검토한 후 관리자만 배포하며 `service-run`을 이 예약에 사용하지 않는다. 이번 PC의 실제 예약 등록/서비스 계정 시험은 하지 않았다.

| 방식 | 현재 동작 |
|---|---|
| portable service | 현재 사용자 권한의 점검 반복. 정지 확인된 같은 설치만 적용·선택적 시작 |
| managed-agent service --once | IPC로 Agent에 한 회차 요청 |
| Windows Service/systemd Agent | IPC 요청 대기. 설치만으로 주기적 업데이트가 시작되지 않음 |

AgentWorker의 자동 스케줄러는 미구현입니다(OPS-07). Windows 서비스 계정에서 실행한 앱은 로그인 사용자 데스크톱에 표시되지 않습니다. GUI용 실행과 무인 service 실행을 혼용하지 마세요.

조회 전용 `scheduled-check`는 기존 자동 설치 service 루프와 다릅니다. 진단이 확정한 exact target으로 설치 상태를 검사하며 `checked / action-required / verification-pending`을 반환합니다. `checked`는 준비도와 설치 상태 확인이 함께 완료된 경우입니다. `action-required`는 관리자/사용자 조치, `verification-pending`은 보류된 검사이며 종료0을 실행 가능으로 해석하지 않습니다. Healthy/종료0만으로 실행 가능을 판단하지 않습니다. 현재 호스트의 task/timer·서비스 등록은 하지 않았습니다.

## 명령

아래 반복 명령은 `deploymentMode=portable` 전용입니다.

```bash
./UeDtLauncher service --config launcher.config.json
./UeDtLauncher service --config launcher.config.json --interval 60
./UeDtLauncher service --config launcher.config.json --once
```

관리형은 `--once`만 지원하며 자신의 보호 설정을 사용합니다. `--interval`은 Agent 스케줄러 설정이 아닙니다. runtime 추적 capability 없는 구형 클라이언트의 변경 요청은 거부됩니다.

## Windows MSI와 LocalService

2026-11-27 PROD-07M [로컬] 일반·개발자 1.0.0/1.0.1 unsigned MSI 4개를 만들고 내장 EXE 10개를 게시본과 대조했습니다. Windows 엔진 권한 승인 단계에서 실설치를 중단했습니다. MSI 수명주기는 T10, PROD-07A의 LocalService 인증 Catalog·설치는 T6·T8에 남아 있습니다. [이관 체크리스트](commercial-deployment.md#실환경-이관-체크리스트)

PC 관리자는 격리된 Windows 시험 PC에서 서명·해시가 확인된 정확한 MSI 파일을 사용합니다. General MSI에는 일반 EXE와 Agent, Developer MSI에는 일반·개발자 EXE와 Agent가 들어갑니다. 업그레이드/제거 전 앱을 정상 종료하고 운영 설정·설치 상태·사용자 데이터의 인벤토리와 백업을 확보합니다.

| 단계 | 관리자 PowerShell의 입력·작업 | 정상 결과 |
|---|---|---|
| 설치 | `msiexec.exe /i "C:\Deploy\Launcher.msi" /L*v "C:\Deploy\install.log"`. 예시 경로는 실제 패키지와 보호된 로그 경로로 교체 | Windows Installer 성공, 필요 시 요청된 재부팅 후 `UeDtLauncherAgent` 서비스 확인 |
| 등록·연결 | [PC 등록](intranet-auth.md)에 따라 `enroll finish` 후 보호 설정·공개키·credential 읽기 ACL을 확인합니다. 관리자 PowerShell에서 서비스 시작 또는 재시작 뒤 선택 전용 GUI 설정으로 `UeDtLauncher.exe doctor --config launcher.config.json --online` | `Get-CimInstance Win32_Service -Filter "Name='UeDtLauncherAgent'"`에 `NT AUTHORITY\LocalService`와 Running. 실제 인증 Catalog 조회와 한 버전 설치 결과 확보 |
| 업그레이드 | `msiexec.exe /i "C:\Deploy\Launcher-next.msi" /L*v "C:\Deploy\upgrade.log"`. 같은 제품 계열에서 더 높은 버전 사용 | 새 버전 GUI·Agent와 기존 설정/데이터 확인. 실패하면 MSI 로그와 서비스 상태를 보존하고 승인된 복구 절차에서 이전 설치의 작동 여부 확인 |
| 제거 | `msiexec.exe /x "C:\Deploy\Launcher-next.msi" /L*v "C:\Deploy\uninstall.log"`. 시험 종료 시 현재 설치본을 지정 | 서비스와 MSI 소유 실행 파일이 제거되고 보호 설정·사용자 데이터 보존 여부를 재부팅 후 인벤토리와 비교 |

같은 버전의 다른 에디션은 MSI가 중복 설치를 차단합니다. 활성 운영 설정을 배치한 뒤에는 일반 사용자에게 credential 읽기 권한을 늘리지 않습니다. `enroll finish`가 관리형 설정에서 기록하는 `deferred`는 서비스 반영 전 상태입니다. LocalService의 회사 프록시와 실제 Catalog 조회는 T6·T8에서 별도로 확인합니다.

## serviceMode 설정

```json
{
  "serviceMode": {
    "intervalSeconds": 300,
    "autoRestartApp": true,
    "startupGraceSeconds": 5,
    "healthCheckUrl": "http://127.0.0.1:8080/health",
    "healthCheckTimeoutSeconds": 60
  }
}
```

| 필드 | 현재 의미 |
|---|---|
| intervalSeconds | 기본 300초, 최소 15초. portable --interval 우선, 시작 시 결정 |
| autoRestartApp | 기본 true. 정지 확인·설치 적용 후 supervised 시작. 실행 중 앱을 중지/재시작하는 옵션 아님 |
| startupGraceSeconds | 기본 5초, 0~300초. 시작 후 대기 |
| healthCheckUrl | 선택적 HTTP(S). 유예 후 Running 확인 및 한 번의 HTTP 성공 검사 |
| healthCheckTimeoutSeconds | 기본 60초, 1~900초. 해당 HTTP 요청 제한 |
| rollbackOnHealthCheckFailure | 기존 설정 호환으로 읽지만 자동 rollback하지 않음 |
| processName | 기존 설정 호환으로 읽지만 검색/종료에 사용하지 않음 |

매 회차 설정을 다시 읽지만 반복 간격은 시작 시 계산하므로 간격 변경은 재시작 후 반영됩니다.

## 한 회차 순서

1. 배포 metadata 확인 → 서비스 선택 잠금 → 실행 상태·보호된 활성 버전 검사.
2. Running/LaunchPending/Unknown 또는 다른 활성 버전이면 중단. 설치·backup·transaction journal은 변경하지 않음.
3. 공통 설치 lease 안에서 prepare/transaction 적용. 시작 전에 단일 service snapshot에 StartupHealthPending 저장 후 같은 서비스 계정의 runtime-host로 시작.
4. health 성공 저장 후 Ready. 시작/health 실패·중간 종료는 pending 또는 NeedsReview와 backup 보존. 앱 자동 종료·파일 rollback·이전 앱 재실행 없음.
5. 다음 주기 대기. `--once` 오류는 종료 코드 1.

정지 확인과 서비스 버전 선택 변경은 `runtime recover --dry-run`으로 먼저 점검한 뒤, 관리자가 `--confirm-stopped --service-selection`으로 명시합니다. 실제 명령은 [수동 복구 안내](runtime-safety.md)를 따릅니다. 수동 확인은 OS가 증명한 종료와 다릅니다.

Linux Agent unit은 `packaging/linux/ue-dt-launcher-agent.service`이며 `uedt`로 실행합니다. portable loop와 Agent가 같은 설치를 동시에 소유하지 않도록 하세요.

### Linux 사용자 소유 portable 설치

Linux 클라이언트에서 평소 실행하는 계정으로 승인된 [설치 스크립트](../../scripts/install-linux-portable.py)와 Linux x64 tar.gz를 사용합니다. 승인 경로의 SHA-256을 별도로 확인해 `APPROVED_SHA256`에 입력합니다. Python 3.6 이상, glibc 2.28 이상, `readelf`(binutils)가 필요합니다. 기본 실행 파일은 `/dt/uedt/launcher/UeDtLauncher`에 설치됩니다. 이 디렉터리를 소유하거나 만들 수 없으면 `--install-dir "$HOME/uedt/launcher"`처럼 사용자 전용 경로를 선택하세요.

```bash
python3 ./install-linux-portable.py --archive ./linux-x64.tar.gz --sha256 "$APPROVED_SHA256" --config "$HOME/uedt/pc/launcher.config.json"
```

신규 PC가 승인된 등록 프로필을 이미 받았다면 같은 명령에 `--enrollment-profile "$HOME/uedt/pc/company-enrollment.json"`을 추가합니다. 준비·완료 명령에 그 경로가 채워집니다. 프로필이 아직 없다면 승인된 경로에서 받은 뒤 출력된 두 명령에 동일한 원본 경로를 지정합니다.

설치기는 SHA-256, Linux x86-64 ELF, glibc 및 게시본 시작을 확인한 뒤 실행 파일을 교체합니다. 이전 실행 파일은 같은 디렉터리의 `UeDtLauncher.previous`로 보관합니다. 같은 실행 파일로 재실행하면 해당 백업을 계속 사용합니다. 기존 파일과 디렉터리 소유자는 UID로 확인하고 기본 설치는 기존 디렉터리 권한을 유지합니다.

기본 설치는 부모의 공유 쓰기 권한을 허용하며, 설치 대상 디렉터리는 현재 사용자 소유이고 그룹·기타 계정의 쓰기가 닫혀 있어야 합니다. 대상에 공유 쓰기가 열려 있으면 기본적으로 중단합니다. 사용자 소유 대상은 같은 명령에 `--fix-permissions`를 추가해 그 디렉터리만 `0755`로 바꿀 수 있습니다. 다른 UID 소유이면 `--install-dir`에 현재 사용자 전용 경로를 지정하세요. `--allow-shared-dir`는 공유 대상에 대한 명시적 선택이며 다른 계정이 실행 파일을 바꿀 수 있다는 경고가 표시됩니다. 두 옵션 모두 부모와 기존 설정 파일의 모드를 보존합니다.

설치기의 새 작업 디렉터리와 소유 표식은 각각 0700과 0600입니다. 중단 후에는 작업 디렉터리 밖의 소유 표식과 일치하는 사본을 잠금 안에서 회수합니다. 표식이 공개되기 전에 중단되면 보관 데이터가 들어가기 전의 비공개 디렉터리나 미게시 표식이 남을 수 있습니다. 설치기는 이런 미등록 경로를 건드리지 않고 다음 설치를 진행합니다. 기존 config, 키, 설치 앱, 캐시 및 런처 업데이트 슬롯은 보존됩니다. 자체 업데이트는 해당 설치의 서명된 권장판을 기존 규칙에 따라 선택합니다.

등록을 마치고 기존 설정을 쓰는 PC는 출력된 `run --config`로 실행합니다. 등록 전 PC는 출력된 `enroll prepare --profile`에서 예시 PC 이름을 바꿔 실행합니다. 공개 요청 파일 한 개를 운영자에게 전달한 뒤 `enroll finish --profile … --session …`으로 지정한 설정 경로에 구성을 저장하고 진단합니다. 마법사를 지원하지 않는 게시본에는 승인된 새 게시본을 요청하는 안내가 표시됩니다. [Portable PC 등록 마법사](intranet-auth.md#portable-pc-등록-마법사)

이어받기 예산은 portable의 `performance.resumeCacheBytes`가 빠지거나 null이면 4 GiB, 양수면 그 값, 0이면 비활성입니다. 파일 재사용은 서명 검증된 정확한 릴리스에서 이뤄집니다.

배포 담당자는 소스 체크아웃에서 `bash scripts/publish-linux-x64.sh Release publish/linux-x64 --portable-archive`로 기존 게시 디렉터리와 별도 `publish/linux-x64.tar.gz` 및 SHA-256 파일을 만듭니다. 설치기 및 승인한 체크섬은 신뢰된 경로로 전달합니다.

현재 합성 앱의 health 500/timeout/연결 실패·중간 CLI 종료는 Windows/WSL에서 검증했습니다. 실제 설치 서비스 계정·UE/RHEL 운영 시험은 미완료입니다. [후속 검증](archive/validation/runtime-safety-completion-validation.md)과 [상용 배포 준비](commercial-deployment.md)를 확인하세요.
