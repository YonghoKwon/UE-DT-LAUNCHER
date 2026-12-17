# 문제 해결

**사용자 / 해당 PC**에서 먼저 선택한 프로젝트·환경·채널·OS·버전과 현재 상태를 확인합니다. Windows 시작 화면은 **진단 실행**·**지원 ID 복사**, 오류 창은 **지원 정보 복사**를 제공합니다. 로그 ZIP은 승인된 경로로 전달하고 지원 ID, 발생 시각과 재현 조작을 함께 기록하세요.

Windows 일반 화면에서 **프로그램 목록을 확인할 수 없습니다.**가 표시되면 **프로그램 목록 다시 확인** 또는 **연결 진단**을 선택하세요. **이전 확인 결과**는 실패 직전까지 확인한 목록이나 상태입니다. 지원 정보, 지원 ID 또는 서버 주소를 복사한 뒤 같은 화면에서 결과를 확인하세요. 진단에 유효한 지원 ID가 있으면 **지원 ID 복사**가 표시됩니다.

반영·설치 도구가 실패하면 `===== 오류`부터 `===== 끝 =====`까지 복사해 단계, 종료 코드, 원인과 함께 전달하세요. 표시된 `.share.log`에는 전달용으로 가려진 내용이 들어 있습니다. 특수 형식으로 반복된 비밀값 일부가 남을 수 있습니다. 키·토큰·비밀번호가 있는지 열어 확인한 뒤 승인된 채널로 공유하세요.

| 확인 결과 | 다음 조치 |
|---|---|
| 설정 파일 읽기 권한 부족 | 실제 실행 계정의 바로가기 대상과 설정 파일 및 상위 폴더 권한을 확인합니다. [현재 경로 확인](clients/windows.md#시작과-바로가기) |
| 인증키 없음 | 등록과 같은 계정 및 `XDG_DATA_HOME`으로 실행했는지 확인합니다. 오류에 예전 키 경로가 나오면 키를 보존하고 그 경로를 관리자에게 알려 기존 등록의 복구를 요청합니다. |
| 인증키 접근 거부 | 권한 확인 화면에서 폴더 경로와 변경 전후 권한을 확인하고 계속하려면 터미널에서 `y`를 입력합니다. 비대화형 실행에서는 출력된 `chmod go-w` 명령을 같은 계정에서 검토한 뒤 실행합니다. 소유자가 다르거나 전용 폴더 또는 키 파일 자체에 문제가 있으면 관리자에게 확인을 요청합니다. |
| 배포 서명 공개키 확인 실패 | 관리자에게 배포 서명 키 ID와 배포 프로필의 공개키를 대조해 달라고 요청합니다. |
| 서버 인증 실패(401) 또는 접근 거부(403) | 401은 PC 키 등록·폐기 상태, 403은 PC 주소·선택 배포 권한을 운영자에게 확인합니다. |
| Linux 패키징 배포 서버 또는 업데이트 서비스 연결 실패 | 서버 연결은 사내망과 서버 상태를 확인하고, 관리형 서비스 연결은 관리자가 해당 PC에서 Agent 동작을 확인합니다. |

## 연결과 권한

**등록 PC 사용자 / Windows PowerShell**. 등록한 portable 설정 또는 관리형 선택 전용 설정으로 조회합니다. Linux 사용자 터미널에서는 해당 CLI와 같은 모드의 설정을 사용합니다.

```powershell
.\UeDtLauncher.exe doctor --config .\launcher.config.json --online | Out-Host
```

```bash
./UeDtLauncher doctor --config ./launcher.config.json --online
```

| 증상 | 다음 확인 |
|---|---|
| Agent 연결 실패 | 관리자는 서비스 상태, IPC 접근, Agent 운영 설정을 확인합니다. Portable은 해당 사용자 설정과 키를 확인합니다. |
| 401 또는 키 이름 불일치 | 설정의 credential 저장 이름과 서버 key ID를 대조합니다. 운영자는 **13 등록 PC**, 만료·폐기, 요청 시각의 서비스 로그를 확인합니다. |
| 403 | 실제 접속 IP/CIDR와 선택 트랙·OS·권한을 대조합니다. [주소 변경](operations/server.md#등록-프로필과-pc-관리)을 참고하세요. |
| TLS·서명·요청 결속 오류 | 서버 origin, 승인된 CA·배포 공개키, 서명 ID를 확인합니다. |
| 연결은 정상이나 목록이 비어 있음 | PC 허용 트랙에 현재 OS의 게시판이 있는지 확인합니다. |
| 관리자가 실행 버전을 지정하지 않음 | 게시 대상의 [승격](operations/release.md#검증-후-승격)을 운영자가 확인합니다. |
| 429 또는 다운로드 중단 | 서버 `Retry-After`에 따라 GET/HEAD가 제한 내에서 자동 대기합니다. 한도를 넘긴 중단은 같은 사용자·릴리스·설정에서 재시도합니다. |
| Catalog 조회에서 429 대기 | 재요청과 인증 challenge, 최종 응답 검증에 각각 필요한 시간이 전체 조회 한도에 포함됩니다. 조회가 실패하면 마지막 HTTP 상태와 지원 ID를 확인합니다. |

준비도와 설치 상태를 별도로 읽습니다. `Healthy` 또는 명령 종료 0은 설치·실행 성공을 표시하지 않습니다. `deferred`는 확인하지 못한 항목입니다. 관리형은 Agent 반영과 capability를 확인하세요.

## 런처 자동 업데이트

- Windows에서는 [런처 업데이트 확인 화면](clients/windows.md#런처-업데이트)을 사용합니다. 트레이에서 다시 확인한 경우 최근 확인 시각으로 같은 시도를 맞춥니다.
- Linux에서는 `uedt-linux status`로 활성판을 확인합니다. 추가 진단은 같은 실행 계정과 설정으로 `doctor --online --config <설정> --format text`를 실행합니다.

진단에 표시된 이유와 HTTP 상태를 아래 표에서 확인합니다.

| 이유 | 다음 확인 |
|---|---|
| `configuration`, `ineligible`, `protected-path` | 바로가기의 실제 설정, portable 업데이트 조건, 업데이트 경로의 겹침·링크·권한을 확인합니다. |
| `update-busy`, `storage-busy`, `trial-in-progress` | 다른 인스턴스의 업데이트 또는 다음 시작 확인이 끝날 때까지 기다립니다. 잠금 파일의 존재만으로 판정하지 않습니다. |
| `catalog-authentication`, `catalog-policy`, `catalog-freshness` | 실제 등록 키, 목록 서명·승격 정책, PC 시각과 Catalog 신뢰 이력을 확인합니다. |
| `no-recommendation`, `invalid-version`, `candidate-rejected`, `fallback` | 현재 OS·에디션의 런처 트랙 권한·승격, 실행 버전, 이전 후보의 시작 실패를 확인합니다. |
| `manifest-url`, `manifest-request`, `manifest-verification`, `download`, `payload-verification` | 배포 URL, 요청 HTTP 상태, 서명, 파일 크기·해시 및 슬롯 검증을 확인합니다. |
| `storage-limit`, `disk-full`, `storage-inventory`, `slot-publish`, `state-write` | 디스크 여유, 슬롯과 staging의 소유권·권한, 4 GiB 업데이트 저장 한도를 확인합니다. |

상세 기록은 사용자 앱 데이터 폴더 아래 `launcher-update-diagnostics`에서 찾을 수 있습니다. Windows 기본 경로는 `%LOCALAPPDATA%\UE-DT Launcher`, Linux 기본 경로는 `${XDG_DATA_HOME:-$HOME/.local/share}/UE-DT Launcher`입니다. Linux의 예전 경로(`${XDG_CONFIG_HOME:-$HOME/.config}/UE-DT Launcher`)는 기존 기록 읽기만 지원합니다. 해당 시각의 JSON 기록에는 단계와 예외 유형, 오류 코드가 들어 있습니다. 설치 폴더의 보호 검사에 실패해도 이 경로에서 확인 결과를 찾을 수 있습니다.

## 설치와 실행 상태

- **중단된 설치**. Windows 화면의 이어받기 안내 또는 Linux에서 같은 `run` 명령을 사용합니다. Portable은 기본 4 GiB의 서명 Manifest 결속 캐시로 받은 파일을 다시 검증합니다. 다른 선택이나 바뀐 Manifest는 기존 자료와 섞이지 않습니다.
- **실행 중**. DT 앱을 정상 종료하고 화면의 감독 종료 확인을 기다립니다. 상태가 오래 남으면 관리자에게 요청합니다.
- **설치 완료·상태 확인 필요**. **상태 다시 확인** 또는 F6로 조회합니다. 설치나 복원을 반복하기 전에 완료 기록과 지원 ID를 확인합니다.
- **UE 시작 실패 또는 확인 지연**. 화면이나 CLI의 시도 ID와 로그를 기록하세요. 루트 종료 코드·시그널과 표준 오류 끝부분을 확인한 뒤 대상 실행 파일, Linux 실행 권한·의존성, UE 로그와 사용자 데이터 경로 권한을 비교합니다. 지연 경고가 나오면 실제 앱과 스트리밍에서 동작 여부를 확인하세요. [시작 결과와 종료 코드](reference/cli.md#앱-시작-결과)
- **설치됨·파일 손상**. 사용자 화면의 문제 해결은 설치된 선택만 점검·복구합니다. 미설치판은 정상 시작 흐름의 설치 버튼을 사용하세요. 관리자가 사용자별·버전별 UE 데이터 경로를 켠 경우 앱의 payload 복원과 사용자 데이터는 독립적입니다.

### Windows 3D 앱 삭제가 보류되는 경우

**설치·업데이트·복구 작업이 진행 중입니다**가 표시되면 작업이 끝난 뒤 같은 삭제 버튼을 누릅니다. **복구가 필요한 설치 기록이 있습니다**가 표시되면 기존 설치 위치에서 화면이 안내한 설치 또는 복구를 마칩니다. 재설치를 요청하면 같은 설치 폴더를 선택한 뒤 작업을 완료합니다. 담당자에게 전달할 때는 작업 ID, 마지막 단계, 마지막 기록 시각과 표시된 지원 ID를 적습니다. [Windows 프로젝트 상세](clients/windows.md#프로젝트-상세에서-3d-앱-삭제)

## 실행 상태 수동 확인

**관리형은 PC 관리자, portable은 설치 소유자 또는 관리자**가 해당 PC에서 정확한 설정과 버전으로 조회합니다. Windows PowerShell은 실행 파일을 `.\UeDtLauncher.exe`로 지정합니다. 아래는 Linux 터미널 예입니다.

```bash
./UeDtLauncher runtime inspect --config ./launcher.config.json --version 1.2.3
./UeDtLauncher runtime recover --config ./launcher.config.json --version 1.2.3 --dry-run
```

`Pending`·`Unknown`에서 설치 변경을 중단하고 보호 기록을 보존합니다. 관리자 또는 소유자가 해당 앱과 자식 프로세스의 정상 종료를 별도로 확인한 경우에만 동일 인수의 `--dry-run`을 `--confirm-stopped`로 바꿉니다. 결과는 운영자 확인으로 기록됩니다. 아직 실행 중이거나 추적 근거가 불명확하면 지원 담당자와 조사하고 PID·runtime 파일을 보존하세요.

## 서버와 반입 문제

**서버 운영자 / Linux 서버 Bash**에서 [`verify`](operations/server.md#번들-설치와-nginx-전환), 콘솔 **2 작업 상세**, **10 디스크 사용량**을 순서대로 확인합니다. 미인증 Catalog 요청의 정상 상태는 HTTP `401`입니다.

- 승인 후 권장판이 바뀌지 않으면 [별도 승격](operations/release.md#검증-후-승격)을 확인합니다.
- FTP 접수에 실패하면 원본 보존 위치와 정확한 ID를 남기고 [접수와 게시 확인](operations/release.md#접수와-게시-확인)으로 이동합니다.
- 저장소 변경에 실패하면 [정비 절차](operations/server.md)의 계획과 작업 저널을 확인합니다.
