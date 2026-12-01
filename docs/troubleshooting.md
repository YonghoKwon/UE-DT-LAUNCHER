# 문제 해결

**사용자 / 해당 PC**에서 먼저 선택한 프로젝트·환경·채널·OS·버전과 현재 상태를 확인합니다. Windows 시작 화면은 **진단 실행**·**지원 ID 복사**, 오류 창은 **지원 정보 복사**를 제공합니다. 로그 ZIP은 승인된 경로로 전달하고 지원 ID, 발생 시각과 재현 조작을 함께 기록하세요.

Windows 일반 화면에서 **프로그램 목록을 확인할 수 없습니다.**가 표시되면 **프로그램 목록 다시 확인** 또는 **연결 진단**을 선택하세요. **이전 확인 결과**는 실패 직전까지 확인한 목록이나 상태입니다. 지원 정보, 지원 ID 또는 서버 주소를 복사한 뒤 같은 화면에서 결과를 확인하세요. 진단에 유효한 지원 ID가 있으면 **지원 ID 복사**가 표시됩니다.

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
| 403 | 실제 접속 IP/CIDR와 선택 트랙·OS·권한을 대조합니다. [주소 변경](enrollment.md#주소-변경과-pc-폐기)을 참고하세요. |
| TLS·서명·요청 결속 오류 | 서버 origin, 승인된 CA·배포 공개키, 서명 ID를 확인합니다. |
| 연결은 정상이나 목록이 비어 있음 | PC 허용 트랙에 현재 OS의 게시판이 있는지 확인합니다. |
| 관리자가 실행 버전을 지정하지 않음 | 게시 대상의 [승격](operations/release.md#검증-후-승격)을 운영자가 확인합니다. |
| 429 또는 다운로드 중단 | 서버 `Retry-After`에 따라 GET/HEAD가 제한 내에서 자동 대기합니다. 한도를 넘긴 중단은 같은 사용자·릴리스·설정에서 재시도합니다. |

준비도와 설치 상태를 별도로 읽습니다. `Healthy` 또는 명령 종료 0은 설치·실행 성공을 표시하지 않습니다. `deferred`는 확인하지 못한 항목입니다. 관리형은 Agent 반영과 capability를 확인하세요.

## 설치와 실행 상태

- **중단된 설치**. Windows 화면의 이어받기 안내 또는 Linux에서 같은 `run` 명령을 사용합니다. Portable은 기본 4 GiB의 서명 Manifest 결속 캐시로 받은 파일을 다시 검증합니다. 다른 선택이나 바뀐 Manifest는 기존 자료와 섞이지 않습니다.
- **실행 중**. DT 앱을 정상 종료하고 화면의 감독 종료 확인을 기다립니다. 상태가 오래 남으면 관리자에게 요청합니다.
- **설치 완료·상태 확인 필요**. **상태 다시 확인** 또는 F6로 조회합니다. 설치나 복원을 반복하기 전에 완료 기록과 지원 ID를 확인합니다.
- **UE 시작 실패**. 설치와 실제 앱 시작을 구분해 기록합니다. 대상 실행 파일, Linux 실행 권한·의존성, UE 로그와 사용자 데이터 경로 권한을 비교합니다.
- **설치됨·파일 손상**. 사용자 화면의 문제 해결은 설치된 선택만 점검·복구합니다. 미설치판은 정상 시작 흐름의 설치 버튼을 사용하세요. 관리자가 사용자별·버전별 UE 데이터 경로를 켠 경우 앱의 payload 복원과 사용자 데이터는 독립적입니다.

## 실행 상태 수동 확인

**관리형은 PC 관리자, portable은 설치 소유자 또는 관리자**가 해당 PC에서 정확한 설정과 버전으로 조회합니다. Windows PowerShell은 실행 파일을 `.\UeDtLauncher.exe`로 지정합니다. 아래는 Linux 터미널 예입니다.

```bash
./UeDtLauncher runtime inspect --config ./launcher.config.json --version 1.2.0
./UeDtLauncher runtime recover --config ./launcher.config.json --version 1.2.0 --dry-run
```

`Pending`·`Unknown`에서 설치 변경을 중단하고 보호 기록을 보존합니다. 관리자 또는 소유자가 해당 앱과 자식 프로세스의 정상 종료를 별도로 확인한 경우에만 동일 인수의 `--dry-run`을 `--confirm-stopped`로 바꿉니다. 결과는 운영자 확인으로 기록됩니다. 아직 실행 중이거나 추적 근거가 불명확하면 지원 담당자와 조사하고 PID·runtime 파일을 보존하세요.

## 서버와 반입 문제

**서버 운영자 / Linux 서버 Bash**에서 [서버 verify](operations/server.md#번들-설치와-nginx-전환), 콘솔 **2 작업 상세**, **10 디스크 사용량**을 순서대로 확인합니다. HTTP 미인증 Catalog의 정상 상태는 401입니다. 승인 후 추천이 바뀌지 않으면 [별도 승격](operations/release.md#검증-후-승격)을 확인합니다. FTP 접수 실패는 원본 보존 위치와 정확한 ID를 기록한 뒤 [같은 작업 또는 새 폴더](operations/release.md#기본-ftp-반입과-게시)로 진행합니다. 저장소 변경 실패는 [정비 절차](operations/maintenance.md)의 계획과 journal을 확인합니다.
