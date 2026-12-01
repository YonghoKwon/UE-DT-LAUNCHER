# 런처 설정·CLI 레퍼런스

2026-09-28: `sample-config` 기본은 DistributionServer/schema 3 요청 서명입니다. 기존 정적 예제는 `--mode legacy-catalog`로 생성합니다. [새 명령·키 저장·doctor 안내](intranet-auth.md)를 참고하세요. 기존 파일은 `--force` 없이 덮어쓰지 않습니다.

> 현재 설정 가이드 / 2026-10-06, codex/client-acceptance-closure와 대조. 현재 기능은 [README](../../README.md), 미완료 항목은 [보완 목록](../../IMPROVEMENTS.md)을 따릅니다.

현재 기본 배포는 DistributionServer의 ZIP + 외부 `release.json` 접수·승인 방식입니다. 서버는 [서버 가이드](distribution-workflow.md), 게시는 [게시 가이드](feature-workflow.md), 화면은 [GUI 사용법](launcher-user-guide.md), 개요는 [README](../../README.md)를 참고하세요.

## 설정 파일의 역할

취소·명시적 재개 CLI는 실제 OS 사용자와 세션을 사용합니다. 재개는 새 권한과 서명된 Manifest를 확인합니다. Portable은 `performance.resumeCacheBytes` 누락 또는 null이면 최대 4 GiB를 사용하고, 0이면 끕니다. 관리형은 Agent 설정에서 양수 예산을 지정합니다. 캐시 예산에는 부분 파일, 검증본, 쓰기 중인 임시 파일과 예약 공간이 포함됩니다.

Portable 캐시는 `stateRootDir/<project>/<environment>/<channel>/<version>/<platform>/resume-cache/v3/` 아래에 둡니다. 설치가 실패하거나 중단되면 같은 OS 사용자가 새 셸에서 같은 릴리스를 실행할 때 이전 파일을 검증해 사용합니다. 설치가 성공하면 해당 사용자의 정확한 릴리스와 Manifest 캐시를 정리합니다. 기존 v2와 다른 사용자·Manifest의 캐시는 보존합니다. 비활성 `operation discard`는 작업 기록을 archive하고 live 슬롯을 회복합니다.

캐시 부분 파일이 잠겨 있거나 쓰기 오류가 나면 해당 파일을 설치 준비 폴더에서 처음부터 다시 받습니다. 설치 전 검증은 계속 적용됩니다.

Manifest 크기 상한은 기본 32 MiB입니다. 이전 설정에 `security.maxManifestBytes`가 명시돼 있으면 그 값을 사용합니다. 대형 릴리스의 서명된 Manifest가 기존 상한을 넘으면 PC 또는 Agent 설정 관리자가 해당 값을 확인합니다.

| 설정 | 역할 |
| --- | --- |
| Agent 보호 설정 | 서버 URL, credential 이름, 공개키, 설치·상태 루트와 실행 설정 |
| GUI 표시 설정 | 프로젝트 이름·이미지·정렬과 릴리스 선택 기본값. 화면 종류는 실행 파일의 빌드 에디션 |
| portable 설정 | Agent 없이 현재 사용자 권한으로 업데이트하는 전체 설정 |

GUI는 `gui --config <경로>` → 실행 파일 옆 `launcher.config.json` 순으로 **화면 설정**을 찾습니다. 서비스 전용 관리 설정으로 자동 전환하지 않습니다. 명시한 파일이 없다고 다음 설정으로 넘어가지는 않습니다. 현재 작업 폴더 자동 탐색은 없으며 명시한 상대 경로만 현재 작업 폴더 기준입니다.

CLI의 `run --config` 등은 지정한 파일을 읽고, 생략하면 현재 작업 폴더의 `launcher.config.json`을 사용하므로 GUI와 다릅니다.

Agent 운영 설정 기본 위치는 Windows `%ProgramData%\UE-DT Launcher\config\launcher.config.json`, Linux `/etc/ue-dt-launcher/launcher.config.json`입니다. 관리형 GUI/CLI는 이 보호 설정·credential·설치 Manifest를 직접 읽지 않고 선택을 Agent에 보냅니다. 화면 설정에 운영 URL이 없어도 관리형 IPC를 유지하며 GUI 설정만 고쳐 권한을 늘릴 수 없습니다. 기존 구성이 서비스 설정 자동 탐색에 의존했다면 별도 화면 설정을 생성해 명시하세요. 파일 자동 이전은 하지 않습니다.

관리자가 **실행 파일 옆 별도 launcher.config.json**을 생성합니다. projectId는 회사 등록값으로 변경하세요. 일반/개발자 구분 필드는 필요하지 않습니다. `sample-config` 기본 출력은 여전히 전체 운영 설정이며 화면 설정에는 반드시 `--mode managed-client`를 명시합니다.

```powershell
.\UeDtLauncher.exe sample-config --mode managed-client `
  --project-id ue-dt-simulator --platform windows-x64 `
  --output .\launcher.config.json
# 개발자용 정확한 버전 선택 (권한이나 에디션을 바꾸지 않음)
.\UeDtLauncher.Developer.exe sample-config --mode managed-client `
  --project-id ue-dt-simulator --version-policy exact --version 1.2.0 `
  --output .\developer.config.json
```

기본 환경/채널/선택은prod/stable/latest, 플랫폼은 현재 OS입니다. projectId는 필수이며 exact에는 버전이 필요합니다. 운영 URL·credential·공개키·보호 경로·clientProfile은 출력하지 않습니다. 기존 파일은 `--force` 없이는 변경하지 않으며 선택한 출력 경로만 생성합니다. Agent 운영 설정은 별도로 준비해야 합니다.

```json
{"schemaVersion":3,"deploymentMode":"managed-agent","projectId":"ue-dt-simulator","environment":"prod","channel":"stable","targetPlatform":"windows-x64","versionPolicy":"latest","manifestUrl":""}
```

```powershell
# 사용자 PC: 화면 설정만 명시. 운영 URL/credential/보호 경로를 복사하지 않음
.\UeDtLauncher.exe gui --config .\launcher.config.json
# 개발자는 같은 화면 설정으로 고정된 Developer 실행 파일 사용
.\UeDtLauncher.Developer.exe gui --config .\launcher.config.json
```

복구/복원이 적용됐지만 조회가 실패하면 **상태 다시 확인**으로 표시합니다. 주 버튼·상태/F6·다시 시도는 조회만 하고, 결과가 불명확하면 먼저 조회합니다. 다시 복원하려면 새 백업 preview와 확인이 필요합니다. `임시 파일 정리`는 portable staging만 정리하며 이어받기 기록을 보존합니다. 설치 lease·runtime·journal 검사를 통과해야 하고 관리형 정리는 비활성입니다. `설치 폴더`는 존재하는 선택 버전 폴더만 열며 없는 폴더를 생성하지 않습니다.

복구 적용 완료가 확정되면 작업 취소 버튼을 제거하고 **파일 복구 완료 · 설치 상태 확인 중**으로 전환합니다. 후속 조회 실패는 적용 실패가 아니며 조회만 재시도합니다. 복원 preview 조회 실패의 다시 시도는 새 preview→새 확인창이며 이전 repair를 실행하지 않습니다. 확인 취소는 이전 상태/선택/유효 재개 정보를 유지합니다.

수동 정리는 삭제 성공·실패·실제 잔여 수를 표시합니다. **일부 백업 정리 필요**라면 사용 중인 파일/권한 문제를 해결한 뒤 같은 정리만 재시도하세요. 실행 중/불명 runtime·진행 transaction에서는 정리하지 않습니다. staging만 정리하고 재개 기록을 임시 파일로 삭제하지 않으며 자동 엔진의 보관 정책은 변경하지 않습니다.

## 윈도우 바로가기와 시작 진단

Windows portable 마법사의 **등록 확인 및 진단**과 `enroll finish --profile … --session …`는 등록을 확인하고 설정을 저장한 뒤 바탕화면과 시작 메뉴에 바로가기를 만듭니다. 일부 위치에 만들 수 없으면 등록 완료와 지원 ID가 함께 표시됩니다. 기존 등록 PC 또는 실패한 위치에서 바로가기를 다시 만들려면 다음 명령을 등록한 사용자 계정으로 실행합니다. 관리형이면 selection-only 화면 설정, portable이면 등록에 사용한 사용자 설정을 지정합니다. 관리자 권한은 필요하지 않습니다.

```powershell
& .\UeDtLauncher.exe shortcuts create --config 'C:\DT Tools\설정\launcher.config.json'
```

바로가기는 설정 경로를 저장하며 같은 설정에 대해 다시 만들면 이동한 실행 파일의 대상 경로를 갱신합니다. 이전에 만든 해당 바로가기는 설정을 확인하는 새 시작 인수로 갱신됩니다. Portable 버전 슬롯에서 실행한 경우에도 바로가기 대상은 고정 경로의 런처입니다. `shortcut-launcher-upgrade-required`가 표시되면 운영자가 지정한 최신 설치본 또는 portable 배포본으로 고정 실행 파일을 갱신하고 생성 명령을 다시 실행합니다. 고정 실행 파일이 지원하면 바로가기는 같은 설정을 확인할 수 있는 슬롯 또는 고정 실행 파일을 사용합니다.

충돌하거나 쓰기 권한이 없는 위치는 다음 행동과 지원 ID를 표시합니다. 관리자에게 전달할 진단 기록은 해당 사용자 계정의 `%LOCALAPPDATA%\UE-DT Launcher\diagnostics`에서 같은 지원 ID로 찾을 수 있습니다. 개발자 바로가기를 만들 때는 개발자 EXE에서 같은 명령을 실행합니다. 실행 중인 런처와 설정을 바꾸려면 알림 영역에서 **완전 종료**를 선택한 뒤 원하는 바로가기를 엽니다.

시작 확인이 실패하면 **진단 실행**으로 해당 설정의 준비 상태를 점검하고 **지원 ID 복사**로 오류를 전달할 수 있습니다. 시작 확인에 성공하면 그대로 프로그램 화면을 이용합니다.

### Windows PowerShell 파이프와 파일 출력

명령을 화면에서 바로 실행하면 한글을 유니코드로 표시합니다. Windows PowerShell 5.1이나 PowerShell 7에서 텍스트를 파이프로 보낼 때는 명령 앞에 **--powershell**을 지정하고 각 줄을 **ConvertFrom-Json**으로 읽습니다. 도움말과 stderr의 안내도 줄별 텍스트입니다. `doctor`의 기본 출력, `credential status`, `--build-info`, `--format json`을 지원하는 명령의 JSON 결과는 stdout 전체를 하나의 문서로 읽습니다. `prepare-package`와 `publish-package`의 JSON 문서에 딸린 진행 안내는 `--powershell` 사용 시 stderr에서 확인할 수 있습니다. 기계 연동은 기본 UTF-8 출력을 사용합니다.

```powershell
& .\UeDtLauncher.exe --powershell doctor --config '.\launcher.config.json' --format text |
  ForEach-Object { ConvertFrom-Json $_ } | Out-File -Encoding utf8 -LiteralPath '.\doctor.txt'
(& .\UeDtLauncher.exe --powershell doctor --config '.\launcher.config.json' --format json | ForEach-Object { $_ }) -join [char]10 | ConvertFrom-Json
(& .\UeDtLauncher.exe --powershell credential status --name 'registered-pc' | ForEach-Object { $_ }) -join [char]10 | ConvertFrom-Json
& .\UeDtLauncher.exe --powershell doctor --help | ForEach-Object { ConvertFrom-Json $_ }
```

stderr까지 확인하려면 호출 뒤에 `2>&1 | ForEach-Object { ConvertFrom-Json $_.ToString() }`을 붙입니다. 종료 코드는 PowerShell의 `$LASTEXITCODE`에서 확인합니다.

## 기존 HTTPS/Bearer 관리 설정 예시

Linux 경로 예시입니다. Windows에서는 경로를 Windows 관리 디렉터리로 바꾸고 `targetPlatform`을 `windows-x64`로 지정합니다. 공개키 상대 경로는 관리 설정 파일 기준입니다.

```json
{
  "schemaVersion": 2,
  "deploymentMode": "managed-agent",
  "distributionServerUrl": "https://updates.example.com",
  "projectId": "demo",
  "clientProfile": "general",
  "environment": "prod",
  "channel": "stable",
  "versionPolicy": "latest",
  "targetPlatform": "linux-x64",
  "installDir": "/var/lib/ue-dt-launcher/apps",
  "stateRootDir": "/var/lib/ue-dt-launcher/state",
  "logDir": "/var/log/ue-dt-launcher",
  "requireSignedManifests": true,
  "security": {
    "credentialName": "company-distribution",
    "allowedDownloadHosts": ["updates.example.com"],
    "trustedSigningKeys": [
      {"keyId": "release-1", "publicKeyPath": "release-public.pem"}
    ]
  }
}
```

`distributionServerUrl`에서 `/api/v1/catalog` 주소가 구성됩니다. 서버는 PC 인증 + 실제 IP + 배포 grant로 접근을 제한합니다. 새 GUI의 clientProfile 값은 종류 결정에 사용하지 않습니다. 아래 기존 CLI/운영 설정의 필드는 레거시 선택 호환용이며 서버 접근 권한이 아닙니다.

`installDir`은 버전 설치 루트이며 실제 설치는 `{project}/{environment}/{channel}/{version}/{platform}`으로 분리됩니다. 상태·staging·백업도 릴리스 단위입니다. 예전 단일 설치의 `stagingDir`, `backupDir`, `installedManifestPath`를 버전별 경로로 직접 조립하지 마세요.

사내 CA가 필요하면 `security.customCaCertificatePath`를 사용합니다. HTTPS 검증을 끄거나 URL에 비밀번호를 넣지 않습니다. 허용 host와 공개키는 실제 배포 서버에 맞춰 지정합니다.

## 인증정보와 점검

기존 HTTPS/Bearer credential 명령입니다. 신규 schema 3의 키 생성·등록·교체는 [요청 서명 안내](intranet-auth.md)를 따릅니다. PC 개인키와 서버 배포 검증 공개키를 혼용하지 않습니다.

```text
UeDtLauncher credential set --name company-distribution
UeDtLauncher credential status --name company-distribution
UeDtLauncher doctor --config launcher.config.json --online
UeDtLauncher agent status
UeDtLauncher agent check --project demo
```

토큰은 대화형 입력으로 저장하고 JSON·명령 이력에 직접 넣지 않습니다. Linux credential은 0600이므로 Agent 계정이 읽을 수 있는 소유권도 확인합니다. Windows는 DPAPI LocalMachine과 파일 ACL을 함께 사용합니다.

## 업데이트·실행

```text
UeDtLauncher run --config launcher.config.json
UeDtLauncher run --config launcher.config.json --no-launch
UeDtLauncher run --config launcher.config.json --repair --no-launch
UeDtLauncher agent update --project demo --environment dev --channel dev --version 1.2.0
UeDtLauncher diagnostics export --config launcher.config.json --output diagnostics.zip
```

- `run`: 선택 릴리스 업데이트 후 실행. `--no-launch`는 설치만 수행합니다.
- `--repair`: 파일 해시를 재검증하고 손상·누락 파일을 복구합니다.
- `agent update`: 보호 설정으로 설치만 수행하며 UE 앱을 실행하지 않습니다. 명시 버전 선택은 DistributionServer 설정이 필요합니다.
- GUI는 현재 OS 패키지만 선택합니다. CLI/Agent 플랫폼도 실행 PC와 일치하게 설정하세요.
- 이전 버전 사용은 개발자 `exact` 선택과 해당 버전 설치로 수행합니다. 배포 서버 모드의 백업은 GUI에서 해당 버전을 선택하거나 CLI 설정의 추천/정확한 버전 정책으로 선택합니다. `UeDtLauncher rollback --config launcher.config.json --list`로 선택 버전의 목록을 보고, `rollback --config launcher.config.json`으로 최신 백업을 복원합니다. 다른 백업은 `--backup <목록의 ID>`로 지정합니다. 관리형은 이 명령을 지원하는 Agent가 목록·복원을 처리합니다. 실행 중이거나 백업이 손상된 경우 복원은 실패합니다. [사용자 복원 절차](launcher-user-guide.md#개발자-선택복구)
- 배포 서버 모드에서 이전 설치 Manifest와 새 패키지 백업 기록으로 복원 대상을 확인합니다. 과거 백업의 별도 패키지 파일에 검증 기록이 없으면 백업을 보존하고 관리자 점검을 요청합니다.

portable Linux CLI는 같은 설정에서 `deploymentMode=portable`로 지정하고 현재 계정이 쓸 수 있는 경로를 사용합니다. 같은 업데이트 엔진을 거치지만 보호된 Agent 경계는 사용하지 않습니다.

## 성능 옵션

관리형은 Agent 보호 설정, portable은 해당 설정의 선택 필드입니다.

```json
{
  "performance": {
    "downloadConcurrency": 2,
    "hashConcurrency": 2,
    "reusePreviousInstallations": true
  }
}
```

| 옵션 | 기본 / 허용값 | 동작 |
|---|---|---|
| downloadConcurrency | 2 / 1~8 | 스트리밍 다운로드 동시 수. 1은 순차 진단 |
| hashConcurrency | 2 / 1~4 | 해시 검사 동시 수 |
| reusePreviousInstallations | true / boolean | 인증된 새 버전 설치에 한해 같은 프로젝트/환경/채널/OS의 최근 3개 설치에서 파일 복사 후 해시 검증 |

기존 설치 repair는 재사용하지 않습니다. hard link·공용 콘텐츠 캐시는 사용하지 않으며 transaction 적용/rollback은 직렬입니다. 큰 pak 파일 내용이 바뀌면 파일 전체를 받을 수 있어 합성 시험의 90% 절감이 실제 UE에 보장되지는 않습니다.

서버 설정의 `intakeWorkers`는 기본 1, 허용값 1 또는 2입니다. 큐 한도는 worker 수의 2배이며 초과 업로드는 다음 스캔에서 다시 발견합니다. 두 worker를 선택해도 승인은 수동으로 진행합니다. `inspect` 진행·공간 추정치는 운영 점검에 사용합니다. 서버 교체나 복원에 앞서 기존 프로세스를 중지하고 파일 권위 저장소를 백업합니다. [저장소 유지보수](distribution-workflow.md#1-서버-준비)

[과거 측정·재현 조건](archive/validation/performance-validation.md)은 이력입니다. PERF-03 지연 미달과 회사 실측 조건은 [개선 대장](../../IMPROVEMENTS.md)에 계속 남습니다.

## 최초 연결 준비도와 오류 조치 (2026-10-03)

GUI 설정에서 **연결·준비 상태 점검**을 열면 오프라인 설정 검사를 수행합니다. **온라인 연결 점검**은 실제 인증·서명·요청 결속을 검증하고 현재 선택의 권한과 추천을 확인합니다. 검사 대상이 바뀌면 이전 결과를 적용하지 않습니다. 검사 창은 설치/실행을 하지 않으며 닫기는 진행 중인 해당 검사만 취소합니다.

```powershell
# Windows PC: 일반/개발자 표시 설정 또는 portable 운영 설정
.\UeDtLauncher.exe doctor --config .\launcher.config.json --format text
.\UeDtLauncher.exe doctor --config .\launcher.config.json --online --format text
.\UeDtLauncher.exe diagnostics export --config .\launcher.config.json --output .\diagnostics.zip
```

```bash
# Linux CLI: 관리자에게 준비도 JSON/텍스트를 전달
./UeDtLauncher doctor --config /etc/ue-dt-launcher/launcher.config.json --online --format text
```

| 결과/코드 | 의미 | 담당자와 다음 조치 |
|---|---|---|
| configuration-invalid | 설정 없음/읽기/검증 실패 | 관리자 설정 수정 → 다시 확인. 조회 재시도는 설치하지 않음 |
| service-unavailable | 관리형 업데이트 서비스 미연결 | 관리자 서비스 점검. portable에는 서비스 불필요 |
| client-upgrade-required | 읽기 전용 상세 진단 미지원 | 런처/업데이트 서비스 동시 갱신. 구형 doctor 자동 호출 없음 |
| authentication-failed / 401 | PC 인증 등록/폐기 등 확인 필요 | 관리자 PC 키 등록·폐기·읽기 권한 점검 |
| access-denied / 403 | 현재 PC 주소/배포 권한 거부 | 관리자 IP와 선택 트랙 권한 점검 |
| rate-limited / 429 | 서버 요청 한도로 대기 | 자동 대기 중에는 화면이나 CLI에 대기 시간이 표시됩니다. 자동 대기 한도 후 오류가 표시되면 잠시 뒤 다시 시도하세요. 반복되면 관리자에게 지원 ID를 전달하세요. |
| stale-challenge | 자동 재발급1회 뒤에도 인증 challenge 거부 | 관리자에게 PC 시계·서버 재시작·프록시 확인 요청. 자동 재시도 횟수는 증가하지 않음 |
| no-authorized-release | 정상 연결됐으나 해당 PC·선택 조건의 배포 없음 | 관리자 승인 목록·grant 확인. 설치/실행 우회 없음 |
| no-promoted-release | 허용 승인판은 있으나 일반 추천 미지정 | 관리자 명시적 promote. 개발자 exact는 현재 권한 안에서 선택 |
| integrity-failed | 서명·요청 결속 등 보안 검증 실패 | 검사를 끄지 말고 관리자 키·배포 확인 |
| deferred | 온라인 또는 실제 사용자 환경 검사 보류 | 온라인 점검 또는 실행 직전 host 검사 필요 |

`Healthy`/종료0은 기술적 실패가 없다는 뜻입니다. `preparationState`가 action-required이면 조치, verification-pending이면 미검증, checks-passed이면 현재 검사를 통과한 상태입니다. 실제 설치 용량·파일·사용자 쓰기 검증은 기존 작업 경계에서 수행합니다. CLI 기본 출력은 JSON이며 기존 필드를 유지하고 Code/State/Subject/ActionOwner/NextAction/Target/SupportId를 추가합니다.

확인된 응답 Target이 없으면 요청 Target을 대신 채우지 않습니다. 준비도/state 누락 또는 알 수 없는 state는 추가 검증 필요로 남습니다. 다른 대상·잘못된 검사 목록·성공 모순은 diagnostic-response-invalid이며 관리자 서비스 점검 후 재시도합니다. 설정 실패의 원래 코드와 지원 ID는 보존합니다.

관리형 CLI 지원 ZIP은 표시 설정과 Agent 진단만 받으며 보호 state/로그를 직접 읽지 않습니다. 보호 자료의 관리자 내보내기는 기존 Agent 진단 경로를 사용합니다. GUI 지원 로그 ZIP에는 마지막 확인한 진단 결과가 있으면 `doctor.json`을 함께 넣습니다. 키·토큰·인증 헤더·사용자 경로는 제거하며 자동 외부 전송하지 않습니다.

### 실행 차단과 이전 제한 안내

### 알림 영역에서 계속 실행

알림 영역 상주를 켜면 런처가 창과 화면 이미지 리소스를 해제하고 알림 영역에 남습니다. 최초 닫기 시 안내를 한 번 표시합니다. 다운로드와 취소 응답 대기는 같은 세션에서 계속됩니다.

창을 다시 열면 공식 로고를 현재 화면 배율에 맞는 픽셀 크기로 읽습니다. 창을 다른 배율의 화면으로 옮겨도 표시할 크기에 맞춰 다시 읽습니다.

알림 영역의 DT Launcher 아이콘 메뉴에는 **열기**, **새 버전 확인**, **최근 확인**, **3D 프로그램**의 새 버전 상태, 최대 다섯 프로젝트의 상태와 나머지 개수, **완전 종료**가 표시됩니다. 최근 확인은 마지막으로 끝난 조회의 시각입니다. 새 추천 버전이 확인되면 아이콘에 점 배지가 나타납니다. **열기** 또는 같은 설정의 바로가기 실행은 기존 세션의 창을 다시 표시합니다. **완전 종료**를 선택하면 런처가 종료되고 이미 실행 중인 프로그램은 계속 실행됩니다.

앱을 정상 종료하면 런처는 감독 종료를 확인한 뒤 앱 화면·카드·트레이를 자동으로 갱신합니다. 새 추천을 조회할 때는 **새 버전 확인**을 사용합니다. [종료 확인과 차단 조건](runtime-safety.md)

일반 에디션은 **설정 → 일반**, 개발자 에디션은 **개발자 설정**에서 **창을 닫으면 알림 영역에 남기기**와 **확인 주기**를 설정합니다. 기본값은 켬과 30분이며 15분·60분도 선택할 수 있습니다. 자동 확인과 메뉴의 **새 버전 확인**은 권한 있는 추천과 설치 상태를 조회합니다. Windows에서는 아이콘이 알림 영역의 숨겨진 아이콘 메뉴에 있을 수 있습니다.

관리형의 자동 추천 확인은 알림 영역에서만 실행 중일 때 수행합니다. 창에서 작업을 시작하면 남은 트레이 확인을 중단하고, 업데이트 서비스에 이미 전달된 조회 한 건의 응답을 기다린 뒤 사용자 작업을 시작합니다. 서비스 상태 확인 중에 **새 버전 확인**을 누르면 상태 확인 뒤에 조회합니다. 프로젝트별 조회가 지연되면 해당 줄에 **확인 필요**를 표시하고 이미 확인한 프로젝트의 결과를 유지합니다.

### 현재 GUI 수용 체크리스트

2026-11-27 PROD-25 [로컬]. 09L의 소스 `0703ce0` 고정 게시본 파일 372개 해시를 대조했습니다. Windows RDP 1920×1080, OS 배율 100%에서 필수 97개 중 **96 PASS·0 FAIL·1 NOT_RUN**입니다.

| 조합 | PASS | FAIL | NOT_RUN |
|---|---:|---:|---|
| 일반 portable | 26 | 0 | 0 |
| 일반 관리형 | 26 | 0 | 0 |
| 개발자 portable | 22 | 0 | 1 · `B-repair-followup` 부분 관측 |
| 개발자 관리형 | 22 | 0 | 0 |

계속 확인할 개발자 portable 사례는 정상 설치의 조회, 미설치 안내, 설치된 대상의 손상 복구와 commit 뒤 조회 오류에서 재적용 0회를 한 후보에서 확인합니다. OS 배율 125/150%는 RDP 제약으로 사용자가 생략했습니다. 실환경 T16·LocalService 인증과 PR #42 병합 후보의 직접 GUI 시험은 미실행입니다. [회사 이관](commercial-deployment.md#실환경-이관-체크리스트)

2026-11-12 SPRINT-01의 새 제품 게시본은 실제 GUI를 실행하지 않았습니다. 아래 고정 게시본의 8/51 이력은 [이전 생성 진행표](archive/history/local-completion-progress-pre-sprint-01.json)에 보존하며 새 게시본의 통과로 합산하지 않습니다. 당시 Windows 전체 자동화890건(일부 headless UI 검사 포함)과 게시 CLI readiness8/headless3는 [별도 기록](archive/validation/sprint-01-quality-admin-validation.md)을 따릅니다. 이 체크리스트의 남은 직접 수용 조건은 그대로 유지합니다.

이전 후보의 사례별 판정은 [로컬 보완 스프린트 검증](archive/validation/local-completion-validation.md#현재-새-gui-수용과-미완료)과 [생성 진행표](archive/validation/local-completion-progress.md)에 보존합니다. 한 사례의 전체 조건을 동일 게시본에서 충족할 때 통과입니다.

동일 제품 snapshot/cohort에서 accept-mg(관리형 일반), accept-md(관리형 개발자), accept-pg(portable 일반), accept-pd(portable 개발자)를 순차 준비했습니다. CLI 선설치가 없고 각 root/IPC가 독립적입니다. 제품을 다시 수정하면 영향받는 실제 GUI 수용을 새 게시본으로 수행합니다.

| 사례 | 확인 기준 |
|---|---|
| 초기 설정·연결 | 수정 후 조회만·에디션 고정·서비스/서버 재연결·파일 불변 |
| 빈 목록·승격 | 이전 카드 제거·추천 대기→promote 후 조회만 |
| 설치·실행·수명 | v1→v2 정확한 실행, v1 보존·GUI 종료 후 자식 유지 |
| 트레이 상주·종료 | 실제 Windows 알림 영역에 아이콘 표시·메뉴 열기·열기 후 같은 창 표시·종료 후 합성 앱 생존 |
| 개발자 exact 확인 | 취소 불변·승인 대상만 실행 |
| 취소·재개 | 실제 수신 중 취소·즉시 재개·Range·hash·완료 버튼 정리 |
| 실행 중 보호 | 생존 전후·변경 차단·보호 hash 동일 |
| 문제 해결 | 정상은 조회만·손상은 복구·commit 후 조회 오류에서 재적용0회 |
| 정상 backup/복원 | 정상 추가 repair·전체 backup hash·취소/변경preview 거부/새 확인/적용 |
| 복원 후 조회 | file-transition 뒤 실제 Catalog 오류1회·조회만 재시도 |
| 정리·진단·인증 오류 | partial failure/잔여 수·정리만 재시도·ZIP·401/403/서명/지원ID |

지원 해상도 추가 조건·내레이터·실제 UE 데이터·회사 계정은 각각 UI-01/03·USER-01·운영 인수 항목에서 별도 관리합니다.

이전 후보의 사례별 판정은 [현황 이력](archive/history/status-log.md), 단계별 근거는 [클라이언트 closure 검증](archive/validation/client-acceptance-closure-validation.md)과 [클라이언트 작업 흐름 검증](archive/validation/client-workflow-validation.md)에 이력으로 남아 있습니다. GUI 설치를 CLI 선설치로 대체하지 않습니다.

### 실행 안전성

실행 중/Pending/Unknown에서는 update·repair·rollback을 하지 않습니다. 상태 확인과 정지 후 명시적 복구는 [실행 안전성](runtime-safety.md)을 따릅니다. `UeDtLauncher.Agent migrate --config <설정>`의 기본 동작은 이전 계획 조회입니다. 동일 설치 공유 위험 때문에 `--apply`는 차단됩니다. `import-install`의 명시적 복사와 사용자 세이브 이전은 서로 다른 작업입니다.

## 선택적 UE 데이터 경로 (2026-10-02)

기존 **schema3 전체 설정에 추가할 블록**입니다. 아래만으로는 서버/credential 설정이 완성되지 않습니다. `sample-config`는 기존처럼 기본 비활성화를 유지합니다.

```json
{
  "runtimeData": {
    "enabled": true,
    "adapter": "unreal-engine",
    "policy": "per-user-per-release"
  }
}
```

| 항목 | 계약 |
|---|---|
| 미지정/disabled | 기존 LaunchArguments와 경로 동작 유지. schema1/2 자동 변환 없음 |
| 지원 | schema3 DistributionServer, 위 adapter/policy만 지원 |
| 기본 루트 | Windows `%LOCALAPPDATA%/UE-DT Launcher/RuntimeData`, Linux `$XDG_DATA_HOME/UE-DT Launcher/RuntimeData`(미설정이면 `~/.local/share`) |
| 하위 구조 | `users/<OS owner SHA-256>/releases/<project>/<environment>/<channel>/<version>/<platform>/user`, `logs/<launch attempt>.log` |
| rootDirectory | 선택적 절대 경로. 환경변수/템플릿 확장 없음. 관리형은 보호된 Agent 설정에서 결정 |
| 실행 | 인증된 사용자 runtime-host가 owner/권한/링크/중첩 검사와 실제 write probe 후 UserDir/abslog 인수 생성 |
| 충돌 | 기존 `-UserDir`/`-abslog`, 설치/state/backup/credential 경로와 중첩은 거부. 자동 fallback 없음 |
| 호환 | IPC v1의 선택 필드와 `runtime-data-v1` capability. 새 모드 실행은 지원하는 런처/Agent 동시 갱신 필요 |
| 데이터 | 버전 간 자동 공유/복사 없음. repair·payload backup 복원·prune은 외부 사용자 데이터 유지 |

후속 cf99ba1: rootDirectory를 plan에서 누락하면 불명 상태로 처리하고 명시적인 null만 기본 사용자 루트로 인정합니다. 실행 시 확정된 릴리스와 설치 경로를 대조하며, user host의 credential 경로도 보호합니다. 실제 사용자 디렉터리의 Linux 공용 쓰기 권한은 sticky bit와 관계없이 거부합니다. UserDir·로그 디렉터리 모두 write/flush를 확인합니다.

`doctor`는 정책을 확인합니다. Portable은 현재 사용자 루트 권한을 읽기 전용으로 검사하며, 관리형 Agent 진단은 **사용자 세션 쓰기 검사를 지연**한다고 명시합니다. 실제 write/flush 접근 검사는 실행 host가 합니다. doctor 성공을 서비스 계정/사용자 계정의 실제 실행 성공으로 확대하지 마세요.

UE 인수는 앱의 독자적인 쓰기 위치를 강제 변경하지 않습니다. ma0t10_dt의 DTCore CustomLogs는 설치 안에 쓰는 한계가 남고, 실제 SaveGame/사용자 설정 보존 수용과 회사 서비스 계정 검증도 남습니다. [이번 증거](archive/validation/real-ue-data-safety-validation.md)

## 레거시 호환과 검증 범위

명시적 승격 Catalog의 `selectionPolicy=explicit-promotion-v1`을 Core·Agent·GUI가 전달합니다. latest는 IsLatest 추천만 사용하고 없으면 지정 대기, exact는 허용된 승인 목록에서 선택합니다. 기존 정적 Catalog나 구 서버 응답에 정책 필드가 없으면 기존 선택 동작을 유지합니다. 새 서버의 구형 요청 목록은 미승격판을 제외하므로 구형 fallback으로 미승격판이 자동 선택되지 않습니다.

`catalogUrl`/직접 `manifestUrl`, `generate-manifest`, `update-catalog`, `publish-release`는 기존 정적 배포 호환 기능입니다. 기본 `sample-config`는 DistributionServer/schema 3 요청 서명 설정을 생성합니다. 정적 예제는 `--mode legacy-catalog`를 명시한 경우에만 사용합니다. 공개 `/catalogs/general` 또는 `/projects` 구조는 현재 통합 서버의 보안 모델이 아닙니다.

도움말은 현행 배포 서버 모드와 호환 정적 Manifest/Catalog 모드(`generate-manifest`, `update-catalog`, `list-releases`, `generate-nginx-acl`, `sign-manifest`, `publish-release`, `service`)를 나눕니다. 명령은 삭제하지 않았습니다. CLI에서 값이 필요한 옵션 뒤의 값 누락/다음 `--옵션` 또는 `-h`와 같은 옵션 중복은 I/O 전에 종료2이며, 알 수 없는 옵션은 이전의 무시 동작을 유지합니다. 정상 JSON과 기존 작업 종료0/1은 유지합니다.

기본 CLI 오류는 코드·정제된 원인·다음 조치·지원 ID 한 줄입니다. 명시적 `--error-details`는 예외 타입 체인만 추가하며 stack/예외 원문은 출력하지 않습니다. crash 로그에는 개인키·토큰/인증 헤더·사용자 프로필을 정제한 상세를 남기고 지원 ID로 연결합니다. 리디렉션 출력은 UTF-8이며 OS 콘솔 코드 페이지를 변경하지 않습니다.

`ServiceModeConfig.RollbackOnHealthCheckFailure`와 `ProcessName`, `SelfUpdateConfig.AutoApply`, `AppPidInfo`는 JSON/모델 호환 값입니다. DT 프로그램의 서비스 복원은 운영자가 확인하고 기존 `AppPidPath`의 불명 실행 차단을 사용합니다. 런처 자체 업데이트는 아래에서 설명하는 별도 배포 프로젝트의 권한과 서명을 사용합니다.

## Portable 런처 자체 업데이트

지원 경로는 Windows x64 portable GUI와 Linux x64 portable CLI `run`입니다. Windows에서는 평소처럼 `%LOCALAPPDATA%\UE-DT-Launcher\windows\UeDtLauncher.exe`를 실행하고, Linux에서는 기존 디렉터리에서 `./UeDtLauncher run --config launcher.config.json`을 사용합니다. 개발자 에디션은 기존 에디션 실행 파일을 사용합니다. 관리형 런처 업데이트는 관리자가 진행합니다. MSI/RPM, Agent, 서비스, 예약 점검은 자체 교체 경로를 사용하지 않습니다.

### 기존 PC의 최초 한 번

1. 운영자가 지정한 Release에서 해당 OS 및 에디션의 portable ZIP을 받고 게시된 SHA-256과 비교합니다. Windows PowerShell은 `Get-FileHash -Algorithm SHA256 -LiteralPath <ZIP>`, Linux는 `sha256sum <ZIP>`을 사용합니다.
2. 런처를 종료합니다. Windows에서 트레이에 남아 있으면 트레이의 **완전 종료**를 선택합니다. Linux에서는 먼저 해당 CLI의 작업이 끝나도록 기다립니다.
3. ZIP을 임시 폴더에 풀고 해당 에디션의 실행 파일을 현재 portable 디렉터리의 같은 이름으로 덮어씁니다. 개발자 ZIP은 함께 포함된 일반 실행 파일도 복사합니다. Linux에서 필요하면 복사한 실행 파일에 `chmod u+x`를 적용합니다. 기존 `launcher.config.json`, 등록 키, 공개 검증 키, 설치된 DT 앱과 데이터는 그대로 둡니다. 이 단계는 이전 판으로 이미 설정된 PC에 한 번만 필요합니다.
4. 원래 실행 경로로 시작합니다. 서버에서 런처 프로젝트 권한을 받은 PC는 Windows GUI 시작 및 트레이 점검에서, Linux는 정상 `run` 완료 뒤에 새 판을 받아 둡니다. 다음 시작에 아직 권장되고 권한이 있는지 확인합니다. 오프라인 또는 인증 실패 시 현재 정상판으로 시작하며 준비 기록을 보존합니다.

Windows 트레이·설정의 **런처 새 버전 있음 — 다음 시작 때 적용**은 다운로드와 전체 검증 완료를 의미합니다. 첫 실행 확인에 실패하면 이전 정상판을 실행하고 실패한 버전과 사유를 알립니다. 같은 릴리스는 다시 시도하지 않습니다. `--build-info`는 현재 실행 가능한 정상판의 버전과 커밋을 조회합니다. 실행 중인 DT 프로그램과 기존 설치·자격 증명을 보존합니다. 런처 다운로드와 버전 슬롯은 설치당 총 4 GiB까지 사용합니다. 한도에 도달하면 기존 슬롯을 보존하고 새 다운로드를 보류합니다.

준비된 판이 설정을 확인하는 바로가기 시작을 지원하지 않으면 해당 판을 **호환되지 않음**으로 기록하고 현재 정상판으로 시작합니다. 관리자가 호환되는 새 버전을 게시하고 권장으로 지정하면 런처가 이후 온라인 확인에서 그 판을 자동으로 준비합니다.

저장 한도 안내는 보류된 권장판에 적용합니다. 온라인 확인에서 해당 권장판이 바뀌면 기존 안내를 해제합니다. 공간 확보가 필요하면 관리자는 해당 portable 설치의 런처와 여기서 시작한 DT 프로그램을 정상 종료합니다. `launcher-update-state`의 일반·개발자 상태에서 `active`, `previous`, `pending`, `trial`이 참조하는 슬롯을 모두 확인해 유지합니다. `launcher-versions`에서 그 외 슬롯만 별도의 사용자 소유 보관 위치로 이동합니다. 슬롯 이름은 버전과 Manifest 해시로 구성됩니다. 상태 파일과 고정 실행 파일은 유지합니다. 원래 경로에서 런처를 다시 실행해 다운로드가 재개되는지 확인합니다.

### 런처 판 발행

1. 운영자는 동일 커밋 및 증가하는 제품 버전의 General/Developer portable 단일 파일을 OS별로 공식 게시하고 지정된 서명 정책을 적용합니다. 해당 OS에서 `python tools/package-launcher-update.py --general <일반 실행 파일> --developer <개발자 실행 파일> --output <새 폴더>`로 두 실행 파일과 빌드 설명이 담긴 ZIP, 외부 `release.json`을 생성합니다.
2. 기본 FTP 경로에서는 생성된 ZIP과 `release.json`을 지정 반입 폴더에 전송한 뒤 운영자가 기존 `uedt-intake.sh <반입 폴더>`를 실행합니다. 서명 HTTP가 활성화된 환경에서는 패키징 명령에 `--http-config <개발자 portable 설정>`을 추가합니다. 이 옵션은 동일 ZIP을 기존 `publish-package`에 넘기며, 중단 시 출력된 작업 경로를 `publish-package --resume`으로 이어받습니다. 해당 개발자 PC는 `ue-dt-launcher:prod:stable` 릴리스 및 별도 업로드 권한이 필요합니다.
3. 운영자는 두 반입 경로 모두에서 제품 승인과 승격을 별도로 확인합니다. 프로젝트는 `ue-dt-launcher`, 환경은 `prod`, 채널은 `stable`, 플랫폼은 `windows-x64` 또는 `linux-x64`입니다. 업데이트 대상 PC에는 기존 릴리스 grant 정책으로 해당 트랙 접근을 부여합니다. 이 프로젝트는 DT 프로젝트 카드에서 숨깁니다. [서버 접수와 승격 절차](distribution-workflow.md#선택형-서명-http-업로드)

## 업로드와 플랫폼별 안내

Linux 개발 PC에서는 `./UeDtLauncher prepare-package --project-profile ./project.json --source './Demo Linux.zip' --version 1.2.0`으로 FTP용 폴더를 준비합니다. 미리보기에서 Shipping `prod/stable` 또는 Development `dev/beta`와 `Demo.sh`·`Demo/Binaries/Linux/` 아래 실제 실행 파일을 확인합니다. 두 파일은 설치할 때 실행 권한이 적용됩니다. Development 심볼은 기본 제외이며 기호 파일이 필요한 시험에는 `--include-debug-symbols`를 사용합니다. 개발자 Windows 런처에서는 허용된 버전의 선택 화면과 목록에 빌드 배지를 표시합니다. [두 빌드 패키지 준비](distribution-workflow.md#ftp용-ue-패키지-준비)

개발자 업로드는 공통 CLI `upload`이며 일반/개발자 빌드 모두 사용할 수 있습니다. 서버 권한을 늘리는 옵션은 없습니다. 프로필 최초 준비와 버전마다 전송·서버 console 확인 순서는 [기능 지도 B2~B6](feature-workflow.md#b2-releasejson-만들기--개발-pc-powershell)를 따릅니다.

무인 실행은 [서비스 모드](service-mode.md), 이전은 [통합 운영](distribution-workflow.md), 패키징은 [상용 배포 준비](commercial-deployment.md)를 참고하세요. [2026-09-12 검증](archive/validation/distribution-validation.md)은 Windows GUI/Agent·Linux CLI 테스트 패키지 결과이며 실제 회사 RHEL·실제 UE 검증 완료를 뜻하지 않습니다.

fix-01 업로드 안내: upload는 기본 한국어 요약이며 --format json으로 기존 기계 출력을 유지합니다. upload check는 키 인증/접속/권한 조회만 수행합니다. 성공 사본은 정리하고 실패/--keep-work는 보존합니다. 번호 선택·확인 값과 실제 화면 예시는 [기능 지도 B2~B6](feature-workflow.md#b2-releasejson-만들기--개발-pc-powershell)를 따릅니다. 다른 CLI 명령의 JSON 기본값과 보안/진단 코드 계약은 유지합니다.

Windows 직접 CLI는 `--help`, `--version`, 오류 출력을 부모 터미널에 연결한 뒤 표시합니다. 파일/파이프 핸들은 부착 전후 보존하며 UTF-8로 출력하고, null/무효 핸들이면 기존 Console 동작을 유지합니다. GUI 경로는 콘솔에 붙지 않고 runtime-host는 stdin/stdout 프로토콜을 유지합니다. Windows PowerShell5.1의 `>`/Out-File은 자체 재인코딩하므로 호스트의 UTF-8 디코딩과 `Out-File -Encoding utf8`을 명시해야 합니다. 런처가 OS 콘솔 코드 페이지를 바꾸지는 않습니다.
