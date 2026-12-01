# DT 배포 시스템 — 기능 지도와 단계별 실행 안내

문서 대조: 2026-10-05 / `codex/client-acceptance-closure`. **현재 구현된 기능**이며 회사 운영 승인 완료가 아닙니다. 화면 설정 생성·완료 후 조회·정리 결과를 이번 코드에 맞췄으며 실제 검증 범위는 [현재 근거](archive/validation/client-acceptance-closure-validation.md)를 따릅니다. HTTP A(최초 준비)는 [PC 서명](intranet-auth.md), HTTPS/Bearer는 해당 모드 예제를 따릅니다. ZIP/검사/승인/개발자 확인/**명시 승격**/권한별 추천은 공통입니다. 먼저 한 문장으로 이해하면:

> 개발자가 ZIP과 설명서를 올리면 서버가 검사합니다. 관리자가 승인·실행 버전 승격을 하면, 허용된 PC의 사용자가 설치하고 DT 프로그램을 실행합니다.

2026-11-27 PROD-10 [로컬] 문서 대조입니다. PROD-04B는 격리 SSH 전송과 게시·승격 상태를 확인했습니다. PROD-25의 09L 고정 게시본은 96/97 PASS이며 개발자 portable의 복구 후속 한 건을 남겼습니다. 회사 SSH·RHEL·PC와 11L 사용자 리허설은 미실행입니다. [GUI 수용 범위](guide-03-launcher-usage.md#현재-gui-수용-체크리스트) · [회사 이관 체크리스트](commercial-deployment.md#실환경-이관-체크리스트)

## 추가 운영 — 마우스 없이 가능한 작업

아래 명령의 서버에는 `--config server.json`, 클라이언트에는 실제 설정/endpoint를 지정한다. 예시 이름은 회사값으로 바꾼다.

| 담당/위치 | 순서와 명령 | 정상 결과 / 보호 |
|---|---|---|
| 사용자 CLI | `run --config config.json --no-launch` → 출력된ID로 `operation status --id ID` | 정확한 릴리스 상태 확인. 새 실행은 온라인 인증/권한 필수 |
| 사용자 CLI | `operation cancel --id ID` → status로종료확인 → `operation resume --id ID` | 요청≠취소 완료. workers/복구 종료 대기, fresh 권한/Manifest 재확인 |
| portable 사용자 | 위 control 명령에 `--config portable.json` 추가 | 작업 제어는 자기 사용자·세션 기록을 사용. 중단 후 같은 OS 사용자는 새 셸에서 기본 4 GiB 캐시를 재사용하며 설치 성공 시 해당 캐시를 정리 |
| 서버 관리자 | 새 자격 등록·연결 확인 → `token-list`/`token-revoke-id --id ...` 또는 `client-key revoke --key-id ...` | 비밀 출력 없이 개별 폐기. `--expires-at` 지정 없으면 기존 무기한 유지 |
| 서버 관리자 | 서버/watch 중지 → `backup plan` → `backup create --output 새폴더` → `backup verify --backup 폴더` | 일관된 권위 세대, 이벤트·감사·파일 hash, private key 별도 보관 |
| 서버 관리자 | `restore stage --backup ... --target 빈폴더` → `restore activate --target ... --confirm` | 최신 생존 원본의 보안/승격/순번/파일 대조. 불명·누락은 공개 차단 |
| 서버 관리자 | `retention inspect` → `retention plan --jobs 실패ID --output 계획.json` → 정지후`retention apply --plan 계획.json --confirm` | public/모든승격/pending/active 보호. stale/재생성은 새확인 |
| 회사 운영자 | disabled template 검토·명시 주기 설정 → `scheduled-check --config ...` 한 회차 | 조회·설치 상태 검사만. 자동 설치/실행/전환 없음, 현재 호스트 예약 등록0 |

실제 GUI/음성/회사 인수와 성능 수용 조건은 [최신 검증](archive/validation/operations-closure-validation.md)에 따로 기록한다. discard는 비활성 작업 기록을 보관 영역으로 옮겨 live 슬롯을 회복하는 명령이며, 사용자 데이터/공개판이나 다른 요청자의 캐시를 일괄 삭제하지 않는다.

## 1. 무엇이 어디에서 동작하나요?

아래는 Windows 관리형 설치를 중심으로 본 업무·파일 흐름입니다. Linux는 GUI 대신 CLI를 검증 대상으로 사용하며, Agent를 쓰는 관리형과 현재 계정으로 직접 처리하는 portable 방식이 있습니다.

```mermaid
flowchart LR
    buildPc["개발자 PC"] -->|"ZIP와 외부 JSON"| distribution["Linux 배포 서버"]
    pcAdmin["PC 관리자"] -->|"공개키 등록 묶음"| operator
    operator["서버 관리자"] -->|"승인과 PC 권한"| distribution
    pcAdmin -->|"관리형 운영 설정 배치"| updater
    distribution -->|"허용 목록과 파일"| updater["PC 업데이트 서비스"]
    launcher["일반 또는 개발자 런처"] -->|"설치와 복구 요청"| updater
    updater -->|"검증 후 설치"| installed["버전별 DT 설치본"]
    launcher -->|"준비 완료 후 실행"| dtApp["DT 프로그램"]
    installed -->|"실행 파일"| dtApp
```

| 구성 | 쉬운 설명 | 현재 상태 |
|---|---|---|
| Unreal 패키징·ZIP 만들기 | 배포할 프로그램 원본 준비 | Unreal/압축 도구에서 하는 외부 작업. 이 런처가 UE 빌드를 대신하지 않음 |
| `release-metadata` | ZIP의 프로젝트·버전·OS·실행 위치를 적은 외부 설명서 생성 | 구현. ZIP 크기·해시 자동 계산, ZIP 자체는 수정하지 않음 |
| `upload` | ZIP 검사·외부 JSON 생성·두 파일 SSH 전송을 한 명령으로 처리 | 새 로컬 작업 폴더와 새 업로드 ID, 실패 단계·잔여 가능 자료 안내, 네트워크 없는 dry-run |
| 서버 `console` | 접수/상세·승인/거절/재시도·승격·정리·자격을 번호로 안내 | 기존 내부 경로, 대상 재입력, 동작별 잠금. HTTP 접수는 선택형이며 운영자 승인은 터미널에서 수행 |
| 배포 서버 | 두 파일 접수, 검사, 승인 대기, 서명·게시 | 구현. 폴더 감지와 관리 CLI, 관리자 웹 화면은 없음 |
| nginx·인증 | PC가 접속하는 다운로드 입구 | HTTP 요청 서명 또는 기존 HTTPS/Bearer. API는 loopback, HTTP 내용은 평문 |
| PC 권한 | 어느 PC가 어떤 프로그램을 받을지 결정 | IP/CIDR + PC 인증키(기존은 토큰) + 배포 허용 목록, 기본 거부 |
| 일반 런처 | 이미지·버전·상태와 실행 버튼 | 구현. 시작 시 자동 점검, 설치는 클릭 후 수행 |
| 개발자 런처 | 허용된 프로젝트·환경·채널·버전 선택과 상세 출력 | 구현. developer로 바꿔도 서버 권한은 늘어나지 않음 |
| 업데이트 서비스 = Agent | PC 안에서 다운로드·검사·설치·복구를 담당하는 백그라운드 프로그램 | 구현. GUI/CLI가 요청하고, GUI/CLI가 사용자 세션에서 DT 실행 |
| 파일 재사용·병렬 처리 | 이미 받은 동일 파일은 검증 후 복사하고 나머지는 제한 병렬 다운로드 | 구현. 다른 버전과 파일을 공유하는 hard link는 아님 |
| 복구·백업 복원 | 손상 파일 복구, 해당 설치의 보관 백업으로 되돌리기 | 구현. 일반 GUI의 rollback은 확인 후 수행 |
| 회사 백엔드 API 연동 | 회사 서버에서 PC별 권한 정책을 가져오기 | 인터페이스만 존재. 실제 연동 미구현 |

**개발자 화면도 그 PC에 허용된 현재 OS 배포만 보여줍니다.** 일반/개발자 구분은 화면 정책이고 권한은 서버가 정합니다. 이미 설치된 실행 파일의 원격 삭제·실행 금지는 구현 범위가 아닙니다.

## 2. 한눈에 보는 전체 순서

| 구분 | 순서 | 누가 / 어디서 | 입력·동작 | 끝났을 때 |
|---|---:|---|---|---|
| 처음 한 번 | A1 | 개발 담당 / 소스 저장소 | 런처·Agent·배포 서버 `dotnet publish` | OS별 실행 폴더 준비 |
| 처음 한 번 | A2 | `dt2prod`·root / RHEL Bash | 번들 검사 → `check`·`install`·`admin-request` → root의 nginx 적용 → `verify`. 사용자 unit 전제인 linger는 필요 시 설치 전에 준비 | 로컬 `/dt` XFS, 사용자 서비스와 loopback·공개 Catalog 401 |
| PC 추가 시 | A3 | PC 사용자·서버 운영자 | Portable **이 PC 등록** 또는 `enroll prepare --profile` → 공개 요청 전달 → 서버 콘솔 14에서 확인한 허용 주소 입력, 미리보기·확인 | 공개키, 명시한 허용 IP/CIDR과 승인 트랙 등록 |
| PC 추가 시 | A4 | 사용자 / Portable PC | **등록 확인 및 진단** 또는 승인된 원본 프로필을 지정해 `enroll finish --profile … --session …` | 확인된 운영 설정과 온라인 진단 저장. Windows에서는 사용자 바로가기 생성 |
| 버전마다 | B1 | 개발자 / Unreal·작업 PC | Windows/Linux 각각 패키징·ZIP | 완성된 ZIP |
| 버전마다 | B2 | 개발자 / Windows PowerShell·Linux 터미널 | 회사 FTP는 `prepare-package`로 UE 구조를 판별하고 확인 후 패키지를 생성. 승인된 SSH는 `upload --zip …` | 새 작업 폴더의 ZIP과 release.json |
| 버전마다 | B3 | 개발자·`dt2prod` / 작업 PC·Linux | SSH는 `upload` 후 `upload status --upload-id ID --wait`. 회사 FTP는 `/dt/store/ftp-inbox/upload-<버전>/`로 전송 후 `/dt/tools/uedt-intake.sh`를 실행 | 최종 ZIP + JSON, 동일 작업의 상태 확인 |
| 자동 | B4 | 배포 서버 | 폴더 감지·크기/해시/경로/압축 검사 | `pending` 승인 대기 |
| 버전마다 | B5 | 관리자 / Linux 터미널 | 쉬운 방법 `console` 1현황 → 2snapshot 상세 → 3승인·버전 재입력. 직접 실행 list/inspect/approve | `published`, 배포 폴더 자동 생성; 추천은 그대로 |
| 검증 후 | B6 | 개발자·관리자 / PC·Linux | 개발자 exact 검증 → console 6현재 추천/revision·사유·버전 확인. 직접 실행 promotion inspect/promote | PC별 최신 추천 갱신; revision 변경은 재조회 |
| 사용할 때 | C1 | 사용자 / Windows 바탕화면 또는 시작 메뉴 | 등록한 설정의 런처 바로가기 열기 → 일반 화면 **내 프로그램**에서 카드 선택. 허용 프로젝트가 하나면 상세 화면으로 바로 이동. 개발자는 프로젝트·필요한 버전 선택 | 지정된 설정으로 시작해 설치 상태·가능한 작업 표시 |
| 사용할 때 | C2 | 사용자 / Windows 일반 런처 | 설치 / 업데이트 / 실행. 권장 버전이 낮아졌다면 변경 안내 확인 | 선택 버전을 설치·실행하거나 기존 버전을 유지 |
| 창을 닫을 때 | C3 | 사용자 / Windows 알림 영역 | 창 닫기 → 아이콘에서 **열기**, **새 버전 확인** 또는 **완전 종료** | 최근 확인 시각과 새 버전 상태 표시. 다시 열면 창 재생성. 런처 종료 뒤 실행 중인 DT는 계속 동작 |
| 문제 발생 시 | D | 사용자 / Windows GUI, PC 관리자 / PowerShell, 서버 관리자 / Bash | 지원 정보 복사 → `doctor --online` → 원인별 점검·복구 | 원인·지원 ID와 다음 조치 확보. [장애 런북](commercial-deployment.md#장애-대응-런북) |

## 3. 명령어 예시의 공통 조건

예시는 프로젝트 `demo`, 표시 이름 `DT Simulator`, 버전 `1.2.0`, `prod/stable`, 서버 `updates.example.com`입니다. **주소·SSH 계정·PC IP는 반드시 회사의 실제 값으로 바꿉니다.** 예시 도메인으로 서비스를 실행하지 않습니다.

- Windows 명령은 PowerShell입니다. `& $Launcher ... | Out-Host`는 GUI 형식 EXE도 명령 완료·출력을 기다리게 합니다.
- Linux 명령은 서버 터미널입니다. 관리 CLI는 전용 `uedt-distribution` 계정 또는 허용된 운영자로 실행합니다.
- 각 명령이 실패하면 다음 단계로 진행하지 말고 출력된 원인을 확인합니다. 회사 공용 nginx나 서비스 설정을 바꿀 때는 해당 관리자가 기존 서비스 영향을 검토합니다.
- 아래 `JOB_ID`는 `list`에 나온 실제 작업 ID로 바꿉니다. `upload-001`은 예시이며 새 배포마다 새 폴더를 사용합니다.
- **검증 환경부터 적용**합니다. 현재 MSI 서명 순서·프로세스 식별·Linux credential 소유권 등 운영 전 보완이 남아 있습니다. [회사 운영 승인 조건](../../PROJECT_GOALS.md)

## A. 처음 한 번: 서버와 PC 준비

```mermaid
flowchart LR
    publishA["A1 개발 담당: OS별 게시"] --> installA["A2 dt2prod 설치 · root nginx 적용 · dt2prod 검증"]
    installA --> prepareA["A3 Portable PC: 등록 요청 생성"]
    prepareA -->|"공개 요청 파일 전달"| enrollA["A3 서버 운영자: IP·권한 미리보기와 수동 확인"]
    enrollA --> finishA["A4 Portable PC: 등록 확인 및 온라인 진단"]
    finishA -->|"Windows 등록 성공"| shortcutsA["자동: 사용자 바탕화면과 시작 메뉴 바로가기 생성"]
    shortcutsA -->|"일부 생성 실패"| shortcutsHelpA["등록 완료와 다음 조치·지원 ID 표시"]
    installA --> batchA["A3·A4 관리형: 기존 등록, Agent 반영과 진단"]
```

### A1. 실행 프로그램 만들기 — 개발 PC, 저장소 루트

.NET 8을 대상으로 빌드·시험합니다. Release 빌드 전에 restore를 실행합니다.

```powershell
dotnet restore UeDtLauncher.sln
dotnet build UeDtLauncher.sln -c Release --no-restore
dotnet test src/UeDtLauncher.Tests/UeDtLauncher.Tests.csproj -c Release --no-build
```

일반 런처·Agent·배포 서버는 아래 목록으로 게시합니다.

```powershell
dotnet publish src/UeDtLauncher/UeDtLauncher.csproj -c Release -r win-x64 --self-contained true -o publish/client-win-x64
dotnet publish src/UeDtLauncher.Agent/UeDtLauncher.Agent.csproj -c Release -r win-x64 --self-contained true -o publish/agent-win-x64
dotnet publish src/UeDtLauncher.DistributionServer -c Release -r linux-x64 --self-contained true -o publish/distribution-server

$Launcher = (Resolve-Path .\publish\client-win-x64\UeDtLauncher.exe).Path
```

**결과:** 클라이언트, Agent, Linux 배포 서버의 출력 폴더 3개. 실행 파일 하나만 복사하지 말고 **폴더 전체**를 전달합니다. Linux 클라이언트/Agent가 필요하면 해당 프로젝트를 `-r linux-x64`로 publish합니다. 회사용 설치본은 별도 MSI/RPM 제작·서명·실기기 검증이 필요합니다.

개발자 GUI는 별도 빌드입니다. Windows에서는 `dotnet publish src/UeDtLauncher -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:LauncherEdition=Developer`로 게시합니다. `--build-info`로 에디션을 확인하고, 공통 runtime-host인 일반 EXE를 개발자 배포에도 포함합니다.

하나의 커밋에서 두 에디션·Agent·서버와 시험용 합성 앱을 함께 게시하려면 `python tools/publish_runtime_cohort.py --output <새폴더> --rid win-x64`를 사용합니다. `--source-ref <커밋>`을 생략하면 HEAD가 기준입니다. 게시된 런처의 `--build-info`와 `cohort.json`의 소스 커밋·파일 해시·에디션·SDK를 대조합니다.

런처 자체 배포는 OS별 `ue-dt-launcher/prod/stable` 트랙을 사용합니다. 기본 FTP 또는 선택형 서명 HTTP로 접수한 뒤 운영자가 승인과 승격을 구분해 확인합니다. 사용자 실행 경로와 최초 ZIP 전환 절차는 [portable 런처 자체 업데이트](guide-03-launcher-usage.md#portable-런처-자체-업데이트)를 따릅니다.

문서 변경은 `python tools/check-documentation.py`와 `python tools/check-improvement-ledger.py`로 검사합니다. [개발 규칙](../../AGENTS.md)

### A2. Linux 서버 구성 — 관리자

회사 RHEL 8.4에서 `dt2prod`가 승인된 Linux x64 번들의 SHA-256을 대조하고 `dt-setup.conf`에 포트 80의 승인된 HTTP origin과 서명 키 ID를 지정합니다. 기존 정적 경로를 쓸 때는 `coexist`를 유지합니다. systemd 사용자 unit을 선택하려면 설치 전에 linger와 사용자 bus가 준비돼야 합니다. linger가 비활성이면 필요 시 root가 `loginctl enable-linger dt2prod`를 적용합니다. 번들 폴더의 Linux 터미널에서 실행합니다.

```bash
./dt-setup.sh check
./dt-setup.sh install
./dt-setup.sh admin-request
```

`check`에서 로컬 `/dt` XFS·디스크·권한·포트를 확인합니다. `install`은 `/dt/store`의 권위와 `127.0.0.1:18500`의 미인증 Catalog 401을 준비합니다. `dt2prod`는 공개키 `/dt/keys/release-public.pem`만 PC 관리자에게 전달합니다.

root는 최초 한 번 요청서에 따라 기존 nginx 포트 80 설정을 백업하고 후보를 적용합니다. `nginx -t`와 reload 성공을 확인합니다. `dt2prod`는 아래 명령으로 공개·loopback의 미인증 Catalog 401, 서명 challenge 및 기존 정적 경로의 응답을 확인합니다.

```bash
./dt-setup.sh verify
systemctl --user status ue-dt-distribution.service --no-pager
```

위 상태 명령은 systemd 사용자 서비스 구성에서 사용합니다. `crond` 예비안을 선택한 서버는 `/dt/.dt-setup/cron.log`를 확인합니다. 버전 갱신과 원복은 `dt2prod`가 `./dt-setup.sh update`와 `./dt-setup.sh rollback`으로 진행합니다. [관리자 적용·원복 상세](distribution-workflow.md#dt2prod-설치와-nginx-전환)

다음 단계의 서버 운영 명령은 `dt2prod`의 Linux 터미널에서 활성 게시본을 지정해 실행합니다.

```bash
Server=/dt/publish/dt-current/server-linux-x64/UeDtLauncher.DistributionServer
```

별도 관리자 관리 설치를 검토할 때는 전용 계정과 배치 경로를 해당 운영 설정에 맞춥니다. [서버 권한·구조·용량](distribution-workflow.md#1-서버-준비)

### A3. PC 권한·토큰 등록 — 관리자

Portable PC 한 대는 사내 프로필과 함께 받은 Windows 일반/개발자 런처의 **이 PC 등록** 또는 Windows/Linux의 `enroll prepare --profile`을 사용합니다. 공개 요청 파일 한 개를 전달한 뒤 서버 운영자는 콘솔 14번에서 별도로 확인한 허용 IP/CIDR과 승인할 권한을 입력합니다. PC에서 등록 확인과 진단을 함께 마칩니다. [Portable PC 등록 마법사](intranet-auth.md#portable-pc-등록-마법사)

관리형이나 여러 대를 등록하는 경우 다음 명령을 사용합니다.

| 담당 / 위치 | 입력과 명령 | 정상 결과 |
|---|---|---|
| PC 관리자 / Windows PowerShell·Linux 터미널 | `enroll prepare --name <이름> --key-id <ID> --client <PC ID> --output <폴더>` | PC에 기존 보호 키 유지 또는 새 키 저장, 공개키 묶음 전달 |
| 배포 관리자 / Linux 터미널 | `client-enroll --from /dt/keys/enroll/ --grant <프로젝트:환경:채널> --config /dt/config/server.json --dry-run` 검토 후 `--dry-run`을 빼고 적용 | 새 키와 새 PC 권한 등록, 기존 PC 정책 유지 |
| PC 관리자 / Windows PowerShell·Linux 터미널 | A4의 `enroll finish`로 공개키 사본과 운영 설정 준비 | `<output>.doctor.json` 저장 |

명령 전체와 직접 지정하는 IP/CIDR 형식은 [사내 HTTP 일괄 등록](intranet-auth.md#pc-여러-대-일괄-등록)을 참고합니다. 기존 HTTPS/Bearer는 아래 토큰 방법을 사용합니다.

서버 정책에 PC 식별자·실제 IP/CIDR·프로젝트/환경/채널·필요 시 버전을 기록합니다. 다음은 **예시 정책의 일부**입니다.

```json
{
  "clients": [
    {
      "id": "office-pc-01",
      "addresses": ["10.10.20.15"],
      "grants": [
        {"projectId": "demo", "environment": "prod", "channel": "stable", "versions": []}
      ]
    }
  ]
}
```

`versions: []`는 해당 트랙의 모든 버전 허용, `grants: []`는 허용 없음입니다. 정책 변경은 검증한 임시 파일을 rename하여 적용하며, 잘못된 정책에서 이전 권한을 대신 허용하지 않습니다.

Linux 서버에서 토큰 발급:

```bash
sudo -u uedt-distribution /dt/publish/server-linux-x64/UeDtLauncher.DistributionServer token-issue office-pc-01 --config /dt/config/server.json
```

표시된 토큰은 해당 PC 관리자에게 안전하게 전달합니다. 토큰을 문서·Git·명령 인자·스크린샷에 붙여 넣지 않습니다. PC의 보호 저장소에 입력합니다.

```powershell
# 클라이언트 프로그램 폴더에서 실행하고, 표시되는 비밀 입력 안내에 토큰 입력
.\UeDtLauncher.exe credential set --name company-distribution | Out-Host
.\UeDtLauncher.exe credential status --name company-distribution | Out-Host
```

`company-distribution`은 토큰 자체가 아니라 저장소에서 찾는 이름입니다. Windows의 Agent 계정 ACL, Linux의0600 파일 소유자·서비스 계정 읽기를 확인해야 합니다. Linux root로 저장했다고 서비스가 자동으로 읽을 수 있는 것은 아닙니다.

분실/교체 시 서버의 `token-revoke office-pc-01`은 그 PC의 기존 토큰을 모두 폐기합니다. 이후 새로 `token-issue`하고 PC 저장소를 갱신합니다. 새 토큰 발급만으로 이전 토큰이 자동 폐기되지는 않습니다.

### A4. 런처와 Agent 설정 — PC 관리자

일괄 등록 PC는 `enroll finish --server-url <origin> --project-id <ID> --platform <RID> --credential-name <이름> --signing-key-id <ID> --public-key <PEM> --output <설정 경로>`를 사용합니다. 관리형은 관리자가 시스템 Agent 설정 폴더에 보호된 `release-public.pem`을 먼저 배치하고 그 절대 경로를 지정합니다. 보호 설정을 서비스에 반영한 뒤 선택 전용 설정으로 `doctor --online`을 실행합니다. Portable은 `--storage portable`로 설정을 생성하고 같은 명령에서 온라인 진단을 저장합니다.

| 파일/설정 | 정할 것 | 누가 관리 |
|---|---|---|
| Agent 보호 설정 | 서버 URL, 저장소 이름, 공개키, 설치/상태/로그 루트, OS | 관리자 |
| 런처 표시 설정 | `deploymentMode=managed-agent`와 프로젝트/트랙/OS/버전 선택만. 서버 URL/credential/보호 경로는 Agent 설정이며 일반/개발자는 별도 EXE | 관리자 또는 배포 담당 |

Agent 운영 설정은 보통 `C:\ProgramData\UE-DT Launcher\config\launcher.config.json`, Linux는 `/etc/ue-dt-launcher/launcher.config.json`입니다. GUI는 명시한 `--config` → 실행 파일 옆 **화면 설정**만 찾습니다. 보호 운영 설정을 자동으로 읽거나 복사하지 않습니다. [운영 설정과 최소 화면 설정](guide-03-launcher-usage.md)

```powershell
# PC 관리자: 클라이언트 폴더에서 화면 설정 생성. project ID는 서버 등록값
.\UeDtLauncher.exe sample-config --mode managed-client `
  --project-id demo --platform windows-x64 --output .\launcher.config.json
# Developer exact 선택이 필요하면 별도 파일로 생성 (서버 권한은 그대로)
.\UeDtLauncher.Developer.exe sample-config --mode managed-client `
  --project-id demo --version-policy exact --version 1.2.0 --output .\developer.config.json
```

정상 결과는 schema3 selection-only JSON 생성입니다. 기존 파일은 `--force` 없이는 변경하지 않습니다. 이 파일만으로 Agent 운영 준비를 대신하지 않으며 GUI는 컴파일 에디션으로 결정됩니다.

개발/검증 PC에서는 Agent를 console mode로 실행할 수 있습니다. 이는 Windows 서비스 설치가 아닙니다.

```powershell
# PowerShell 창 1: Agent publish 폴더에서 실행한 채 유지
.\UeDtLauncher.Agent.exe
```

```powershell
# PowerShell 창 2: 클라이언트 publish 폴더에서 실행
.\UeDtLauncher.exe agent status | Out-Host
.\UeDtLauncher.exe agent check --project demo | Out-Host
.\UeDtLauncher.exe --gui --config .\launcher.config.json
```

**결과:** Agent running과 허용된 배포 상태 확인. 아직 게시·허용한 릴리스가 없으면 check 성공을 기대하지 말고 B단계를 먼저 완료합니다. 회사 PC에서는 검증된 설치본·서비스 자동 시작으로 배포하고 계정 권한까지 점검합니다.

## B. 새 버전마다: ZIP → 승인된 배포

독립 SSH 업로드는 T7에서 전용 계정을 인수한 환경과 격리 리허설에서 사용합니다. 회사 파일럿에서는 SSH 비밀번호와 2차 인증 때문에 FTP 반입과 `dt2prod` 접수 스크립트를 사용합니다. FTP·기존 SSH·선택형 서명 HTTP는 비공개 검사부터 같은 승인·승격 절차를 따릅니다. [회사 FTP 상세 명령](distribution-workflow.md#회사-ftp-반입과-접수)

```mermaid
flowchart TD
    setup["최초 준비: SSH 프로필 또는 검증한 번들의 접수 스크립트"] -->|SSH| preflight["개발자: upload check 조회"]
    setup -->|회사 FTP| ftpZip["B1~B2 개발자: prepare-package에서 빌드·갈래 확인 후 생성"]
    ftpZip --> ftpSend["B3 개발자: FTP로 /dt/store/ftp-inbox의 새 폴더에 전송"]
    ftpSend --> ftpIntake["B3 dt2prod: uedt-intake.sh --accept 또는 콘솔 12"]
    ftpIntake --> validate
    setup -->|선택형 서명 HTTP| signedUpload["개발자: publish-package 또는 --resume"]
    signedUpload --> validate
    preflight --> checked{"ssh/scp·키 인증·incoming 확인?"}
    checked -->|"실패: 원인 해결 후 조회 재시도"| preflight
    checked -->|"통과"| package["B1 개발자: ZIP 준비"]
    package --> metadata["B2 upload: 프로젝트 값 적용·ZIP 검사·공간 확인·외부 JSON 생성"]
    metadata --> upload["B3 같은 upload: 두 전송 후 두 이름 변경"]
    upload --> paired{"최종 두 파일 확인?"}
    paired -->|"아니오"| waiting["서버: 파일 대기"]
    waiting -->|"개발자: 원인 확인·새 ID로 재전송"| upload
    paired -->|"예"| validate["B4 서버: 비공개 검사"]
    paired -->|"예: 업로드 ID 사용"| status["B3 개발자: upload status --upload-id ID --wait"]
    validate -.->|"서버가 상태 파일 갱신"| status
    validate --> valid{"검사 통과?"}
    valid -->|"아니오"| fix["원인 확인 후 수정·재접수, 필요 시 D 정리"]
    valid -->|"예"| pending["B5 승인 대기"]
    pending -->|"SSH·HTTP"| approved{"관리자 console 2·3: 번호 선택·버전 확인?"}
    pending -->|"FTP"| ftpApproval{"B4~B5 dt2prod: 같은 접수 세션에서 대상 요약·게시 확인?"}
    ftpApproval -->|"취소"| private
    ftpApproval -->|"승인"| publish
    approved -->|"보류·거절"| private["다운로드 비공개 유지"]
    approved -->|"승인"| publish["서명·배포 폴더 생성·등록"]
    publish --> developer["권한 있는 개발자: exact 검증"]
    developer -->|"SSH·HTTP"| promote["B6 console 6: 트랙별 추천·번호 선택·revision·버전 확인"]
    developer -->|"FTP"| ftpPromote["B6 dt2prod: 같은 폴더 또는 ID로 재진입·승격 확인"]
    publish -->|"같은 FTP 세션에서 승격 판단 가능"| ftpPromote
    ftpPromote --> revision
    promote --> revision{"표시 revision 유효?"}
    revision -->|"예"| visible["PC별 허용 승격판 추천"]
    revision -->|"아니오: 재조회·새 확인"| promote
```

| 시점 | 회사 FTP 담당 / 위치 | 명령·동작 | 정상 결과 |
|---|---|---|---|
| 최초 준비 | `dt2prod` / Linux Bash | 번들 해시 확인 후 `dt-setup.sh install` 또는 `update` | `/dt/tools/uedt-intake.sh` 준비 |
| B1~B2 매 버전 | 개발자 / PowerShell·Linux 터미널 | `prepare-package --project-profile … --source … --version …` → 미리보기 확인 후 `y` | ZIP과 외부 `release.json`, FTP 경로와 접수 명령 |
| B3 매 버전 | 개발자·`dt2prod` / FTP·Linux 터미널 | 새 반입 폴더에 전송 → `uedt-intake.sh <완료 폴더> --accept --no-promote` 또는 콘솔 12 | 검사 통과 후 원본 정리 또는 실패 원본 보존 |
| B4~B5 검사 후 | `dt2prod` / Linux 터미널 | 같은 세션에서 대상과 파일 요약 확인 → `승인 <릴리스 ID>` 입력 | `published` |
| B6 검증 후 | 개발자·`dt2prod` / PC·Linux 터미널 | exact 검증 → 같은 폴더 또는 FTP 업로드 ID로 재진입 → 대상과 권장판 확인 → `승격 <릴리스 ID>` 입력 | 확인한 트랙의 추천판 갱신 |

선택형 HTTP는 관리자 upload grant 부여 → 개발자 publish-package → 운영자 release accept 또는 콘솔 12 순입니다. [선택형 서명 HTTP](distribution-workflow.md#선택형-서명-http-업로드)

FTP 경로의 버전·프로젝트·파일 값은 예시입니다. [ZIP·FTP·접수 예제 전문](distribution-workflow.md#회사-ftp-반입과-접수)

### B1. 완성된 ZIP 준비

예시는 ZIP 내부가 `Windows/Demo.exe`인 경우입니다. Unreal 패키징 후 ZIP을 완성하고, 아래 위치에 복사합니다.

```text
사용자폴더/DT-Deploy/upload-001/
  Windows.zip
```

ZIP을 열자마자 `Demo.exe`가 보인다면 프로젝트 프로필의 `payloadRoot`를 `.`으로 지정할 수 있습니다. Windows와 Linux는 서로 다른 업로드 폴더를 사용합니다.

### B2. release.json 만들기 — 개발 PC PowerShell

#### 쉬운 방법: B2~B3를 upload 한 명령으로

담당자는 개발자이며 Windows PowerShell에서 실행합니다. 최초1회 OpenSSH `ssh`/`scp`, 기존 known-host 등록, incoming 쓰기 권한과 서버 서비스 계정의 읽기 권한을 준비합니다. 업로드 접속 프로필은 서버/계정·원격 incoming·선택 상태 경로·포트·identity **경로**를 보관합니다. 프로젝트 프로필은 프로젝트와 ZIP에 관한 값을 보관합니다. 두 프로필에 비밀번호·키 내용은 넣지 않습니다.

키 인증 전용(BatchMode)이므로 비밀번호를 묻지 않습니다. 최초 호스트 키 등록은 터미널 `ssh 계정@호스트`로 직접 확인합니다. 아래 `upload check`는 접속·키 인증 및 `test -d`/`test -w` 조회만 하며 원격 파일·폴더를 만들지 않습니다. 호스트 키를 자동 등록하지 않으며 원격 출력은 버립니다.

```powershell
$Launcher = (Resolve-Path .\publish\client-win-x64\UeDtLauncher.exe).Path
& $Launcher upload init --output upload.profile.json | Out-Host
# server를 실제 계정@호스트로 지정. 실서버 예시는 remoteIncoming=/dt/store/incoming
# 상태 경로를 명시할 경우 remoteStatus=/dt/store/upload-status
# 전용 호스트 키 파일을 쓸 경우 JSON에 "knownHostsFile": "C:/deploy/ssh/known_hosts" 추가
& $Launcher upload project-init --output ma0t10.project.json | Out-Host
# 프로젝트 프로필을 ZIP 내부 경로와 프로젝트에 맞게 편집
& $Launcher upload check --profile upload.profile.json | Out-Host
if ($LASTEXITCODE -ne 0) { throw '실패한 사전 점검 항목을 해결한 뒤 다시 확인하세요.' }
& $Launcher upload --profile upload.profile.json --project-profile ma0t10.project.json --zip Windows.zip --version 1.4.0 --notes-file notes.md --dry-run | Out-Host
# 계획을 확인한 다음 전송 (버전마다 반복)
& $Launcher upload --profile upload.profile.json --project-profile ma0t10.project.json --zip Windows.zip --version 1.4.0 --notes-file notes.md | Out-Host
```

| 시점 | 개발자 입력 | 정상 결과 |
|---|---|---|
| 최초 준비 | `upload init`, `upload project-init` 후 각 프로필 편집 | 접속 프로필과 프로젝트 프로필 각 한 개. 기존 파일을 교체하려면 `--force` 지정 |
| 최초 연결·진단 | `upload check --profile upload.profile.json` | ssh/scp·접속·incoming 권한 조회 성공 |
| 새 버전 계획 확인 | `upload`에 두 프로필·ZIP·버전·선택 노트를 지정하고 `--dry-run` 사용 | 적용 값과 출처 및 6단계 계획 표시 |
| 매 배포 | 동일 명령에서 `--dry-run` 제거 | ZIP 검사·외부 JSON 생성 후 B3 전송 |

`knownHostsFile`에는 확인한 호스트 키가 등록된 기존 파일의 절대 경로를 지정합니다. Windows에서는 드라이브 문자가 있는 절대 경로를 사용하며 UNC와 장치 경로는 거부합니다. 생략하면 OpenSSH 기본 파일을 사용합니다. 전용 파일을 사용하는 연결에서 SSH 종료가 255라면 서버 관리자가 제공한 지문을 대조한 뒤 지정한 파일을 갱신합니다. 실제 전송 성공 JSON의 `statusCommand`에 같은 접속 프로필을 붙여 상태를 조회할 수 있습니다.

프로젝트 프로필은 [합성 예시](../../examples/ma0t10.project.json)를 참고하세요. `schemaVersion`은 1이며 생략 시 1입니다. `projectId`, `platform`, `entryPoint`는 프로필 또는 명령줄에서 지정합니다. 선택 필드는 `displayName`(프로젝트 ID), `payloadRoot`(`.`), `executablePaths`(빈 배열), `environment`(`prod`), `channel`(`stable`), `heroPath`, `thumbnailPath`입니다. 괄호 안 값은 기본값입니다. 이미지 경로는 생략할 수 있습니다. `executablePaths`는 JSON 문자열 배열이고 ZIP 파일 경로는 `payloadRoot` 기준입니다. 알 수 없는 필드와 비밀 필드는 거부합니다. 명령줄 값 > 프로젝트 프로필 > 기본값 순서로 적용하며, 버전은 매번 `--version`으로 입력합니다.

`--notes-file`은 BOM을 포함해 최대 64 KiB인 UTF-8 파일입니다. `--notes`와 함께 지정할 수 없습니다. 생성되는 `release.json`은 1 MiB까지 허용됩니다. 접속 프로필과 서버 옵션을 모두 생략하고 프로젝트 프로필로 dry-run하면 예시 목적지로 ZIP과 메타데이터를 점검할 수 있습니다. 실제 전송에는 접속 정보가 필요합니다.

Linux 개발 PC의 터미널에서는 같은 옵션에 `./UeDtLauncher`를 사용하며 `Out-Host`는 붙이지 않습니다:

```bash
./UeDtLauncher upload check --server uploader@updates.example.com --remote-incoming /dt/store/incoming
./UeDtLauncher upload --zip ./Linux.zip --project-id demo --version 1.2.0 --platform linux-x64 --payload-root Linux --entry-point Demo.sh --executable-paths Demo.sh,Demo/Binaries/Linux/Demo --server uploader@updates.example.com --remote-incoming /dt/store/incoming --dry-run
```

위 Linux 예시는 메타데이터와 접속 값을 직접 지정해 계획을 확인합니다. 실제 전송은 검토 후 `--dry-run`을 제거합니다. 접속 옵션 `--port`, `--identity-file`과 식별자 옵션 `--upload-id`도 지정할 수 있습니다.

정상 결과는 새 로컬 `upload-work/<ID>-<고유값>/payload.zip`과 외부 `release.json`, 원격 `<incoming>/<ID>/`의 최종 두 파일 확인 및 상태 조회 안내입니다. 자동 ID는 프로젝트-버전-플랫폼 접두부를 필요할 때 자르고 UTC 밀리초 시각·난수16자리 hex를 붙여 최대128자로 만듭니다. 릴리스의 프로젝트/버전 값 자체는 바꾸지 않으며 명시한 `--upload-id`는 자르지 않고 기존 Segment 규칙으로 검증합니다. `mkdir` 실패 시 기존 폴더를 재사용하지 않습니다. 전송 실패 뒤에는 이름을 바꾸지 않으며 실패 단계·남을 수 있는 `.uploading`과 다음 조치를 출력합니다. `mv -n` 뒤 실제 원본 이름 소멸도 확인합니다. `--dry-run`은 네트워크·폴더·파일을 만들지 않습니다.

기본 출력은 한국어 요약(업로드 ID·원격 폴더·단계별 결과·적용 프로젝트 값·노트 본문 UTF-8 바이트 수·출처)이고 stderr에는 `[3/6] ZIP 전송 중 (3 GB) — 큰 파일은 오래 걸릴 수 있습니다` 같은 안내가 나옵니다. 도구 연동에 `--format json`을 붙이면 기존 결과 필드와 `project`, `sources`가 나오며 dry-run에는 생성 예정 설명 파일의 해시 `sidecarSha256`도 포함됩니다. 예시 목적지로 검증했으면 `placeholderDestination`이 `true`입니다. JSON의 로컬 경로는 홈 기준 `~/…` 또는 파일·폴더명으로 표시하며, 실제 전송은 입력한 경로를 사용합니다. 필수 메타데이터 누락, 노트 충돌·형식 오류, 접속 프로필 오류와 ZIP 내부 경로 불일치는 종료2입니다.

성공하면 이번 실행의 작업 사본만 지웁니다. `--keep-work`는 성공 사본도 보존하며, 실패 시에는 보존된 경로를 안내합니다. 원본 ZIP·다른 작업 폴더·예상 밖에 추가된 자료는 삭제하지 않습니다. 사본 생성 전 ZIP 크기+64 MB 예비 공간을 조회하지만 실제 공간 예약은 아닙니다. 원본/사본 hash를 비교하고 ZIP 검증을 유지합니다. 종료255는 주소·포트·키 인증·호스트 키 등록을 확인하고, mkdir 오류는 기존 ID/쓰기 권한, 전송 오류는 네트워크·디스크 부족을 확인한 뒤 새 ID로 재시도합니다. OpenSSH 미설치는 Windows 선택 기능의 OpenSSH 클라이언트를 준비합니다.

#### UE 패키지 ZIP 준비

Unreal이 만든 배포 결과 폴더(예: `Windows`)를 통째로 묶습니다. ZIP에서 `Windows/Engine/`, `Windows/Demo/`, `Windows/Demo.exe`가 보여야 이 예제의 `payloadRoot: Windows`와 맞습니다. `upload`와 `release-metadata` 모두 `--payload-root Windows --entry-point Demo.exe` 또는 같은 값의 프로젝트 프로필을 사용합니다. 실행 경로는 payload root 기준입니다.

```powershell
Add-Type -AssemblyName System.IO.Compression.FileSystem
$Package = (Resolve-Path -LiteralPath .\Windows).Path
$Zip = Join-Path (Get-Location).Path 'Windows.zip'
[IO.Compression.ZipFile]::CreateFromDirectory($Package, $Zip, [IO.Compression.CompressionLevel]::Optimal, $true)
```

기존 ZIP의 최상위에 `Engine/`, `Demo/`, `Demo.exe`가 곧바로 보이면, 신뢰된 자체 빌드를 새 staging 폴더의 `Windows` 안에 풀고 다시 묶으세요. 아래 예시는 원본 ZIP과 새 ZIP을 따로 보존합니다.

```powershell
$Staging = Join-Path (Get-Location).Path ('repack-' + [Guid]::NewGuid().ToString('N'))
$Windows = Join-Path $Staging 'Windows'
Expand-Archive -LiteralPath .\UE-flat.zip -DestinationPath $Windows
Add-Type -AssemblyName System.IO.Compression.FileSystem
$Zip = Join-Path $Staging 'Windows.zip'
[IO.Compression.ZipFile]::CreateFromDirectory($Windows, $Zip, [IO.Compression.CompressionLevel]::Optimal, $true)
```

이미 루트 파일 ZIP을 운영 중이라면 CLI에서 명시적으로 `--payload-root .`를 쓸 수 있습니다. 예제 프로젝트 프로필이나 WIN-LAB 명령에 `Windows`를 지정한 경우에는 ZIP에도 같은 폴더가 있어야 합니다.

#### 직접 실행: release-metadata로 JSON 생성

`release-metadata`도 동일한 프로젝트 프로필과 노트 옵션을 사용합니다. [ZIP의 최상위 폴더](#ue-패키지-zip-준비)가 프로필의 payload root와 맞는지 확인합니다. 예를 들어 `release-metadata --project-profile ma0t10.project.json --zip Windows.zip --version 1.4.0 --notes-file notes.md --output release.json`으로 파일을 생성할 수 있습니다.

B2~B3는 같은 PowerShell 창에서 실행합니다. 새 창이면 아래 변수를 다시 정의합니다. 소스 저장소 루트 기준입니다.

```powershell
$Launcher = (Resolve-Path .\publish\client-win-x64\UeDtLauncher.exe).Path
$UploadDir = "$env:USERPROFILE\DT-Deploy\upload-001"
$ServerHost = 'updates.example.com'
$UploadUser = 'uploader'
$RemoteUpload = '/dt/store/incoming/upload-001'

& $Launcher release-metadata --zip "$UploadDir\Windows.zip" --project-id demo --display-name 'DT Simulator' --version 1.2.0 --environment prod --channel stable --platform windows-x64 --payload-root Windows --entry-point Demo.exe --output "$UploadDir\release.json" | Out-Host
Get-Content -LiteralPath "$UploadDir\release.json"
```

**결과:** ZIP 옆에 외부 JSON이 생기며 파일명·크기·SHA-256이 포함됩니다. ZIP 내부에 넣지 않습니다. 이미 있는 JSON은 덮어쓰지 않습니다. ZIP을 다시 만들었다면 새 작업 폴더에서 JSON도 다시 생성합니다.

Linux ZIP 내부가 `Linux/Demo.sh`, `Linux/Demo/Binaries/Linux/Demo`라면 별도 폴더에서:

```powershell
& $Launcher release-metadata --zip "$env:USERPROFILE\DT-Deploy\upload-002\Linux.zip" --project-id demo --version 1.2.0 --environment prod --channel stable --platform linux-x64 --payload-root Linux --entry-point Demo.sh --executable-paths 'Demo.sh,Demo/Binaries/Linux/Demo' --output "$env:USERPROFILE\DT-Deploy\upload-002\release.json" | Out-Host
```

`payloadRoot`는 ZIP 내부 루트, `entryPoint`와 `executablePaths`는 그 기준 경로입니다. 이미지가 필요하면 ZIP의 프로그램 루트 아래 이미지 파일을 넣고 `--hero-path assets/hero.png --thumbnail-path assets/thumbnail.png`를 지정합니다. 없으면 기본 브랜드 그래픽이 표시됩니다.

별도로 반입한 이름·이미지를 현재 배포에 적용할 때는 서버에서 `dt2prod`가 `project-info set` 미리보기를 확인하고 프로젝트 ID를 입력합니다. 일반·개발자 런처는 다음 목록 확인에서 해당 값을 표시합니다. [프로젝트 정보 변경 절차](distribution-workflow.md#버전과-별도로-프로젝트-이름이미지-바꾸기)

### B3. 서버로 두 파일 올리기 — 개발 PC

**쉬운 방법:** B2의 `upload` 한 명령이 B3까지 완료합니다. 같은 업로드를 아래 절차로 다시 보내지 않습니다.

**직접 실행 대안:** WinSCP/SFTP에서 새 upload-001 폴더를 만들고, `Windows.zip.uploading`과 `release.json.uploading`으로 전송합니다. 둘 다 끝나면 각각 `Windows.zip`, `release.json`으로 이름을 바꿉니다.

OpenSSH가 준비된 PC의 명령 예시:

```powershell
# 같은 폴더가 이미 있으면 중단하고 새 업로드 ID를 사용
ssh "${UploadUser}@${ServerHost}" "mkdir '$RemoteUpload'"
if ($LASTEXITCODE -ne 0) { throw '폴더 생성 실패. 기존 폴더를 재사용하지 말고 원인을 확인하세요.' }
scp "$UploadDir\Windows.zip" "${UploadUser}@${ServerHost}:$RemoteUpload/Windows.zip.uploading"
if ($LASTEXITCODE -ne 0) { throw 'ZIP 전송 실패. 최종 이름으로 변경하지 마세요.' }
scp "$UploadDir\release.json" "${UploadUser}@${ServerHost}:$RemoteUpload/release.json.uploading"
if ($LASTEXITCODE -ne 0) { throw 'JSON 전송 실패. 최종 이름으로 변경하지 마세요.' }
# 두 scp가 모두 성공한 것을 확인한 뒤 최종 이름으로 변경
ssh "${UploadUser}@${ServerHost}" "mv -n '$RemoteUpload/Windows.zip.uploading' '$RemoteUpload/Windows.zip'"
if ($LASTEXITCODE -ne 0) { throw 'ZIP 이름 변경 실패. 다음 단계로 진행하지 마세요.' }
ssh "${UploadUser}@${ServerHost}" "mv -n '$RemoteUpload/release.json.uploading' '$RemoteUpload/release.json'"
if ($LASTEXITCODE -ne 0) { throw 'JSON 이름 변경 실패. 서버 폴더 상태를 확인하세요.' }
```

**결과:** 서버 폴더 안에 ZIP과 JSON 두 파일. 디렉터리 이름만 `.uploading`으로 만드는 것이 아니라 **파일 이름**에 붙입니다. 별도의 세 번째 완료 파일은 필요 없습니다. 업로더의 새 폴더·파일을 서비스 계정이 읽을 수 있도록 서버 측 기본 그룹/ACL을 사전에 점검합니다.

개발 PC에서 전송에 사용한 프로필과 업로드 ID를 지정합니다. 예시 ID `upload-001`은 성공 출력의 값 또는 직접 만든 incoming 폴더 이름으로 바꿉니다.

```powershell
& $Launcher upload status --profile .\upload.profile.json --upload-id upload-001 --wait | Out-Host
```

```bash
./UeDtLauncher upload status --profile ./upload.profile.json --upload-id upload-001 --wait
```

`--wait`를 생략하면 한 번 조회합니다. 대기는 `--interval 5`와 `--timeout 1800`이 기본값이고 단위는 초입니다. 접근 가능한 상태 폴더에서 첫 파일이 아직 없으면 제한시간 동안 계속 조회합니다. SSH·권한 등 연속 조회 실패는 최대 3회 확인합니다. 긴 검사 중에도 서버가 상태를 갱신합니다. 기본 출력은 한국어이며 `--format json`은 상태 문서에 `queriedAtUtc`를 더합니다.

| 종료 | 결과 |
|---|---|
| 0 | 한 번 조회 성공, 또는 대기 중 승인 대기·게시 처리 중·게시됨·현재 추천판에 도달 |
| 1 | 단건 조회에서 상태 파일 미생성, 또는 SSH·읽기 권한·응답 검증 등 조회 실패 |
| 2 | ID·프로필·경로·옵션 입력 오류 |
| 3 | 대기 중 검사 실패 또는 거절 |
| 4 | 대기 제한시간 초과. 관측한 상태가 있으면 마지막 상태를 출력 |

서버 투영기는 설정된 데이터 루트의 `upload-status/`에 씁니다. 실서버 배치의 데이터 루트는 `/dt/store`입니다. 서버 관리자는 서비스 계정에 `/dt/store/upload-status/` 쓰기 권한을, 업로드 계정에 상태 JSON 읽기와 경로 통과 권한을 부여합니다. `UMask=0077` 서비스 템플릿을 사용하면 이 폴더의 기본 ACL에 업로드 계정 그룹의 읽기 권한을 지정해 원자적으로 교체된 새 파일에도 상속되게 합니다. 업로드 계정의 전송 권한은 `/dt/store/incoming/`으로 한정하고 권위 저장소·비공개 검사 사본·`releases/`·서명 키에 대한 접근을 차단합니다.

프로필의 `remoteStatus`를 생략하면 `remoteIncoming`과 같은 부모의 `upload-status`를 사용합니다. 실서버 예시에서 `remoteIncoming=/dt/store/incoming`이면 `/dt/store/upload-status`를 읽습니다. SSH에서 경로가 다르게 보이는 환경은 프로필의 `remoteStatus` 또는 명령의 `--remote-status`에 SSH에서 보이는 절대 경로를 지정합니다.

### B4~B5. 검사 결과 보고 승인 — Linux 서버 운영자

**쉬운 방법:** 서버 운영자는 터미널에서 다음 명령으로 번호 안내를 엽니다. 1접수 현황 → 2상세 또는 3승인 목록의 번호(전체 ID도 가능) → 비공개 snapshot 프로젝트·버전·플랫폼·ZIP 크기·오류 확인 순서입니다. 3승인은 화면의 버전, 4거절·5재시도는 작업 ID 앞8자를 재입력합니다. 목록 표시 후나 확인 후 대상이 바뀌면 적용하지 않습니다. 불일치/EOF는 무변경입니다.

```bash
"$Server" console --config /dt/config/server.json
```

정상 결과는 해당 ID의 `published`입니다. 승인만으로 추천은 바뀌지 않습니다. 리디렉션 입력은 거부하며 변경 없이 종료합니다. 각 동작만 유지보수 lease를 잡으므로 메뉴/확인 입력 대기 동안 세션 전체 잠금을 보유하지 않습니다.

화면 형식 예시입니다. 표는 `OperationsConsoleTests`에서 고정 예제 데이터로 캡처한 실제 렌더러 출력이며 터미널 직접 수용 증거는 아닙니다. 번호는 방금 표시한 목록에만 유효합니다.

```text
승인 대기 1 · 검사 중 0 · 실패 0 · 게시됨 0 · 대기 0
1 접수 현황 | 2 작업 상세 | 3 승인 | 4 거절 | 5 실패 재시도 | 6 승격 | 7 저장 공간·정리 | 8 자격 현황 | 9 버전 정리 | 10 디스크 사용량 | 11 버전 보관 정책 | 12 접수 승인·승격 | 13 등록 PC | 0 종료
번호 | 상태(한국어) | 프로젝트 | 버전 | 플랫폼 | 크기 | 진행 | 작업 ID 앞 8자
   1 | 승인 대기     | demo            | 1.2.0        | windows-x64  |      1 KB | 100%           | 01234567
```

대상 번호를 고른 뒤 `확인하려면 1.2.0 을 입력하세요 (다르면 취소)`처럼 확인 값을 명시합니다. 작업 뒤에는 다음 할 일과 메뉴를 다시 보여주고, 잘못된 메뉴 번호는 종료하지 않고 다시 묻습니다. 메뉴0 또는 EOF로 종료합니다. 실패 작업 상세는 오류 원인과 새 업로드 ID/5번 재시도 안내를 제공합니다.

**직접 실행:** 아래 개별 명령도 계속 지원합니다.

`serve` 서비스는 폴더를 주기적으로 확인합니다. 자동 검사를 기다리거나, 수동 접수를 요청합니다.

```bash
"$Server" ingest /dt/store/incoming/upload-001 --config /dt/config/server.json
"$Server" list --config /dt/config/server.json
"$Server" inspect JOB_ID --config /dt/config/server.json
```

`JOB_ID`를 실제 값으로 치환합니다. `inspect`는 작업 상태·진행·`snapshot` 경로를 보여줍니다. 상태가 pending인 작업의 **snapshot 경로 안에 있는 release.json**을 읽어 프로젝트·버전·OS·환경·실행 경로를 확인합니다. 업로드자가 수정할 수 있는 incoming 원본 대신 승인에 실제 사용되는 비공개 사본을 확인하는 것입니다.

```bash
# 아래 값을 inspect에 출력된 실제 snapshot 절대 경로로 치환
SNAPSHOT='/dt/store/processing/실제-snapshot-폴더'
cat "$SNAPSHOT/release.json"
# 내용이 맞고 승인 가능한 배포인 것을 확인한 뒤 실행
"$Server" approve JOB_ID --config /dt/config/server.json
```

**pending은 아직 공개가 아닙니다.** 업로드 프로그램을 서버에서 실행하지 않습니다.

정상 승인 후 자동 생성되는 위치:

```text
/dt/store/releases/demo/prod/stable/1.2.0/windows-x64/
  manifest.json
  manifest.json.sig
  files/
    Demo.exe
    ...
```

운영자가 직접 압축을 풀어 이 폴더에 옮기거나 Catalog를 수동 편집하지 않습니다. 신규 프로젝트는 게시와 별개로 PC grant를 추가해야 합니다. `latest`는 그 PC가 허용받은 승격 이력의 마지막 판입니다. 승인만으로 바뀌지 않습니다.

### B6. exact 검증 후 승격 — 개발자·Linux 서버 운영자

개발자는 허용된 버전을 exact로 설치·실행해 확인합니다. 관리자는 배포 구분의 현재 revision을 읽고 검증된 버전만 추천으로 지정합니다. 첫 승격도 필요합니다.

**쉬운 방법:** 서버 `console` 6에서 트랙별로 묶은 게시 버전의 번호(전체 ReleaseId도 가능)를 선택합니다. `* 추천` 표시, 현재 추천·track·revision을 확인하고 사유와 선택 버전을 입력합니다. 표시한 revision을 expected revision으로 적용하며 다른 운영자가 변경했으면 재조회·새 확인을 요구합니다. 정상 결과는 그 track의 새 추천/감사 기록이며 PC는 다음 조회 때 권한 안에서 추천받습니다. 자동 설치는 아닙니다.

7은 사용량/읽기 전용 후보 → 번호 선택 → 전체 hash/inventory 계획 → 계획 ID 확인 순서입니다. 목록은 파일 내용 해시를 계산하지 않습니다. `console-retention-<id>.json`은 접수/backup/restore payload/journal 대상이 아니며 콘솔 적용 성공 후 지웁니다. 시작 전 잠금 실패는 삭제를 시작하지 않았다고 안내하고, 중간 I/O 오류는 일부 자료가 처리됐을 수 있으므로 같은 계획/journal로 재개하라고 안내합니다. 두 경우 모두 계획과 정확한 `retention apply --config … --plan … --confirm` 명령을 보존합니다. 공개·모든 승격·pending·active 보호는 그대로입니다. 운영자가 정상 중지·원인 확인 후 직접 실행하며 콘솔이 프로세스를 종료하지 않습니다. 8은 비밀 없는 자격 메타데이터만 조회합니다.

**직접 실행:**

```bash
"$Server" promotion inspect --project-id demo --environment prod --channel stable --platform windows-x64 --config /dt/config/server.json
"$Server" promote --project-id demo --environment prod --channel stable --platform windows-x64 --version 1.2.0 --expected-revision N --reason '개발자 검증 통과' --config /dt/config/server.json
```

N은 inspect 결과로 치환합니다. 승격은 자동 설치나 실행 전환이 아니며, 사용자는 다음 상태 확인 후 주 버튼으로 작업합니다. [권한별 추천과 파일 저장소 초기화](distribution-workflow.md)

## C. 사용자 PC: 상태 확인 → 설치 → 실행

일반 `UeDtLauncher.exe` 첫 실행은 회사 PC 관리자가 준비한 **업데이트 서비스**와 허용 목록을 확인합니다. 창을 닫아도 알림 영역에 남도록 설정한 경우 알림 아이콘에서 **열기**, **새 버전 확인**, **종료**를 선택할 수 있습니다. 조회에서 새 추천을 발견하면 아이콘에 배지가 표시됩니다. [일반 사용자 한 장 안내](launcher-user-guide.md#일반-사용자-한-장-안내)

```mermaid
flowchart TD
    openLauncher["사용자: Windows 런처 바로가기 실행"] --> automatic["자동: 허용 배포 확인 / 관리형은 서비스 확인"]
    automatic -->|"런처 시작 확인 실패"| startupDiagnostic["사용자: 진단 실행 또는 지원 ID 복사"]
    automatic --> allowed{"현재 OS의 허용 프로그램 수"}
    allowed -->|"0개"| empty["받을 수 있는 프로그램이 없습니다"]
    empty -->|"사용자: 배포 다시 확인"| automatic
    allowed -->|"1개"| detail["프로그램 화면과 설치 상태 확인"]
    allowed -->|"2개 이상"| cards["내 프로그램 / 카드별 설치 상태 확인"]
    cards -->|"사용자: 카드 선택"| detail
    detail -->|"사용자: 뒤로 (카드 목록에서 온 경우)"| cards
    cards -->|"사용자: 카드에서 상태별 작업 선택"| click["사용자: 상태별 작업 버튼 클릭"]
    detail -->|"현재 권장 버전이 같은 트랙에서 실행 중이거나 마지막으로 설치·실행한 버전보다 낮음"| recommendation["권장 버전 변경 안내"]
    recommendation -->|"사용자: 나중에"| detail
    recommendation -->|"사용자: 권장 버전으로 변경"| click
    detail --> click
    click --> verify["배포·권한·서명 재확인"]
    verify --> ready{"파일 준비 필요?"}
    ready -->|"예"| prepare["검증 복사와 필요한 다운로드"]
    prepare --> apply["검증 후 안전하게 설치"]
    apply --> launch["선택 버전 DT 실행"]
    ready -->|"아니오"| launch
    verify -->|"확인 실패"| guidance["안내 확인·재시도·문제 해결"]
    automatic -->|"확인 실패"| guidance
    prepare -->|"실패"| guidance
    apply -->|"실패"| guidance
    launch -->|"시작 실패"| guidance
    detail -->|"창 닫기, 상주 켜짐"| tray["C3 Windows 알림 영역"]
    cards -->|"창 닫기, 상주 켜짐"| tray
    tray -->|"열기"| restoredWindow["같은 세션에서 런처 창 재생성"]
    tray -->|"새 버전 확인"| trayCheck["추천·설치 상태 조회와 최근 확인 시각 표시"]
    trayCheck --> tray
    tray -->|"완전 종료"| exitLauncher["런처 종료, 실행 중 DT 유지"]
```

| 일반 화면에서 보이는 상태 | 눌러야 할 것 | 실제 처리 |
|---|---|---|
| 내 프로그램 | 카드 / 카드의 작업 버튼 | 상세 열기 / 같은 프로젝트의 상태를 다시 확인한 뒤 선택한 작업 |
| 허용 프로그램 없음 | 배포 다시 확인 | 허용 목록 조회 |
| 확인 중 | 기다리기 | 상태 확인만 하며 자동 설치하지 않음 |
| 런처 시작 확인 실패 | 진단 실행 / 지원 ID 복사 | 현재 설정의 읽기 전용 준비 상태 점검 / 원인 추적에 사용할 지원 ID 복사 |
| 미설치 | 설치 | 필요한 파일 설치 후 실행 |
| 변경·업데이트 필요 | 업데이트 | 필요한 파일 갱신 후 실행 |
| 최신 상태 | 실행 | 배포 확인 경로를 거친 뒤 변경 없으면 실행 |
| 실행 중 | 앱에서 정상 종료 | 종료가 확인되면 메인 화면·카드·트레이가 자동 갱신됨 |
| 권장 버전 변경 | 권장 버전으로 변경 / 나중에 | 권장 버전이 이미 설치돼 있어도 안내. 권장 버전과 이전 설치의 실행 상태를 확인한 뒤 필요한 경우 설치하고 실행 / 안내를 닫고 배지 유지. 재개 시에도 이전 설치의 실행 상태를 다시 확인 |
| 확인 실패 | 다시 확인 / 문제 해결 | 안내에 따라 연결·파일 상태 점검 |

‘실행’도 네트워크 없이 로컬 파일만 즉시 실행하는 오프라인 기능으로 해석하지 않습니다. 인증된 동일 프로젝트/환경/채널/OS의 이전 설치 기록을 확인하면 기존 설치 버전과 최신 배포 버전을 표시하고 **업데이트**를 제공합니다. 이전 기록을 확인하지 못하면 미설치로 표시할 수 있습니다. 새 버전은 별도 경로에 설치하며 이전 설치를 덮어쓰거나 자동 삭제하지 않습니다. Portable은 `로컬 모드`로 표시하고 Agent 없이 현재 계정의 엔진과 runtime을 사용합니다.

개발자는 프로젝트 → 환경 → 채널을 선택한 뒤 현재 추천을 사용하거나 **버전 목록**에서 이 PC에 허용된 정확한 버전을 고릅니다. **선택한 배포**와 **이 선택의 설치 상태**에서 대상 버전·백업을 확인한 뒤 실행합니다. Windows GUI는 Windows 배포, Linux CLI는 Linux 배포를 대상으로 설정합니다. 정확한 이전 버전을 별도 설치하는 것과 백업을 복원하는 rollback은 다릅니다.

운영자가 Windows CLI로 설치/실행을 점검하려면 **전체 운영 설정**을 지정합니다. GUI 표시용 설정과 달리 CLI는 지정 파일로 Catalog·키·credential을 먼저 읽으므로 필요한 읽기 권한이 있는 계정에서 실행해야 합니다. 일반 사용자는 GUI가 기본 경로입니다.

```powershell
$RuntimeConfig = "$env:ProgramData\UE-DT Launcher\config\launcher.config.json"
.\UeDtLauncher.exe run --config $RuntimeConfig --no-launch | Out-Host
.\UeDtLauncher.exe run --config $RuntimeConfig | Out-Host
```

관리 Agent에 특정 배포의 **설치만** 요청하려면:

```powershell
.\UeDtLauncher.exe agent update --project demo --environment prod --channel stable --version 1.2.0 | Out-Host
```

`agent update`는 DT를 실행하지 않습니다. Linux Bash에서는 다음처럼 실행하며 PowerShell의 `Out-Host`를 붙이지 않습니다.

```bash
./UeDtLauncher agent update --project demo --environment prod --channel stable --version 1.2.0
./UeDtLauncher run --config /etc/ue-dt-launcher/launcher.config.json --no-launch
./UeDtLauncher run --config /etc/ue-dt-launcher/launcher.config.json
```

Linux도 전체 운영 설정과 읽기/설치 권한을 확인합니다. portable `run`은 현재 계정으로 설치·실행하고, 관리형은 Agent에 설치를 요청합니다. Agent를 설치했다는 이유만으로 주기 업데이트가 시작되지는 않습니다. [무인 운영 차이](service-mode.md)

## D. 막혔을 때 어떤 순서로 확인하나요?

```mermaid
flowchart LR
    report["사용자: 지원 정보 복사"] --> diagnose["PC 관리자: doctor --online"]
    diagnose --> server["서버 관리자: 키·IP·승격·디스크·저장소 점검"]
    server --> recheck["사용자: 상태 다시 확인"]
    intake["FTP 접수 실패: dt2prod가 스크립트 출력 또는 inspect 확인"] --> correction["개발자: 원인 수정·새 폴더로 재접수"]
    intake --> retention["failed/rejected 작업: retention inspect·plan"]
    retention --> confirm{"dt2prod: 계획 확인·serve/watch 중지?"}
    confirm -->|"예"| apply["retention apply --confirm → 서비스 재시작·verify"]
    confirm -->|"아니오"| retain["자료 보존"]
    server -->|"공개판 수 초과"| preview["서버 운영자: usage·prune 미리보기"]
    preview -->|"보호·후보 확인"| releaseConfirm["서버 운영자: 서비스 정지·백업·계획 확인"]
    releaseConfirm -->|"명시 적용"| archive["서버: HEAD·파일 확인 후 보관"]
    archive -->|"운영자 재시작"| recheck
```

서버 증상별 조치와 복귀 기준은 [장애 대응 런북](commercial-deployment.md#장애-대응-런북)에 있습니다. PC에서 오류 화면의 **지원 정보 복사**로 지원 ID를 확보한 다음 아래 점검·재시도 표를 따릅니다.

| 증상 | 먼저 할 일 | 명령·조치 | 정상 복귀 기준 |
|---|---|---|---|
| 서버 작업 waiting | ZIP/JSON 둘 다 있는지, .uploading이 남았는지 확인 | `list`, `inspect JOB_ID` | 자동 검사 후 pending |
| FTP 접수 스크립트 오류·연결 끊김 | Linux `dt2prod`가 같은 FTP 폴더와 `--accept` 또는 출력된 FTP 업로드 ID로 재진입 | 현재 상태와 다음 할 일을 확인. 접수 전용 호출은 `Intake path:`로 먼저 조회 | 같은 작업 상태·실패 원본 보존 위치 확인 |
| FTP 일시 검사 실패·원본 정리 오류 | Linux `dt2prod`가 콘솔 2에서 상태·검증 사본을 확인 | 일시 검사 실패 해결 후 콘솔 5로 같은 작업 재시도 → FTP 업로드 ID로 재진입. 원본 정리 오류는 화면에 표시된 보존 위치를 점검 | 원본 신원과 새 검증 사본을 확인한 경우 승인 대기, 불일치 시 자료 보존 |
| FTP 검사 `Duplicate ZIP path.` | ZIP 루트와 대소문자를 무시한 중복 경로 검사 | PowerShell에서 `Compress-Archive`로 다시 묶고 `release-metadata`로 JSON 재생성. 파일 경로가 충돌하면 패키지부터 수정 | 새 FTP 폴더로 반입 후 새 작업 `pending` |
| FTP 실패·거절 자료 정리 | Linux `dt2prod`가 `inspect JOB_ID`로 오류·ID 확인 | `retention inspect` → `retention plan --jobs JOB_ID --output 계획.json` → 계획 확인·serve/watch 중지 → `retention apply --plan 계획.json --confirm` | 승인된 자료만 정리, 서비스 재시작 뒤 verify |
| failed | inspect의 크기·해시·경로 등 오류 확인, 원본 쌍 수정 | `retry JOB_ID` 후 감지 대기 또는 ingest | pending. 버전 충돌이면 새 버전/업로드 ID 사용 |
| pending | 정상적인 승인 대기 | 관리자 `approve JOB_ID` | published |
| publishing 중 중단 | 같은 작업인지 확인 | 같은 `approve JOB_ID` 재실행 | 이전 공개판 유지하며 게시 완료 |
| rejected | 거절 이유 확인 | 수정본을 **새 업로드 폴더**에 접수 | 새 job으로 검사 |
| 목록에 프로젝트 없음 | 해당 PC의 IP·인증키/토큰·grant 및 OS 확인 | 서버 정책 확인, 런처 상태 재확인 | 허용된 배포만 표시 |
| 트랙 공개판 수 초과 | 서버 운영자 Bash에서 `usage` → `release prune --dry-run` | 서비스 정지 → 첫 적용 전 오프라인 백업 검증 → `release prune --plan prune.json` → 보호·대상 확인 후 `release prune --apply --plan prune.json --confirm` → 서비스 재시작 | 공개 수·보호 때문에 남은 초과 수를 확인합니다. 특정 판 보관과 기한 이후 삭제는 별도 계획을 확인합니다. [공개 릴리스 버전 정리](distribution-workflow.md#공개-릴리스-버전-정리) |
| 서비스 연결 필요 | Agent 실행·설정·권한 확인 | `agent status` | running |
| 파일 손상 | 먼저 상태 확인 | GUI 문제 해결 또는 `agent repair --project demo --environment prod --channel stable --version 1.2.0` | 해시 검사·복구 후 정상 |
| 미설치/아직 받지 않은 새 버전 | 원하는 버전과 설치 안내 확인 | 문제 해결은 조회만 수행. 설치하려면 주 설치/업데이트 버튼 사용 | 동의하지 않은 설치·실행 없음 |
| 계속 실패 | 복원 가능한 백업 존재 확인 | GUI가 제안한 경우 내용 확인 후 rollback, 없으면 관리자 문의 | 복원 후 상태 확인 |
| 저장 경로 준비 실패 | 사용자/버전별 데이터 설정·owner/권한·설치 경로 중첩 확인 | 관리자 `doctor --config <설정>`; 실행 host의 write preflight 실패는 수동 점검 | 경로 검사를 유지하고 사용자 host가 안전한 외부 폴더를 준비 |
| 원인 전달 필요 | 비밀정보 없는 진단 자료 생성 | `diagnostics export --config launcher.config.json --output diagnostics.zip` | 관리자에게 안전하게 전달 |

서버 명령 앞에는 B5의 프로그램 경로·서비스 계정을 붙입니다. 회사 FTP 정리는 [실패 접수 정리](distribution-workflow.md#실패-접수-정리)의 전체 명령과 중지·재시작 순서를 따릅니다. PC 명령 앞에는 `UeDtLauncher.exe` 또는 `./UeDtLauncher`를 붙입니다. 일시적 다운로드 오류의 제한된 자동 재시도/Range 기능은 있지만, 프로세스 종료 후 언제나 같은 바이트부터 재개한다고 보장하지 않습니다.

GUI 문제 해결은 관리형/portable 모두 **점검 → 설치된 선택 버전의 손상만 복구 → 재검증** 순서입니다. 정상 설치는 점검만 하며 앱을 자동 실행하지 않습니다. Portable의 파일 복구는 Agent 명령 대신 GUI의 로컬 엔진을 사용합니다. 백업 복원은 별도 설치 버전으로의 전환이 아니며, 확인한 backup이 바뀌면 적용하지 않고 새 확인을 요구합니다.

| 상황 | 사용자 조치 | 정상 결과 |
|---|---|---|
| 파일 복구 완료 후 조회 실패 | 상태 다시 확인/상태/F6/다시 시도 | 조회만 수행하고 이미 끝난 복구·복원을 재적용하지 않음 |
| 백업 preview 연결 실패 | 다시 시도 → 새 preview → 확인 | 이전 repair를 재실행하지 않고 현재 백업만 확인 |
| 일부 백업 정리 필요 | 삭제 성공/실패/실제 잔여 수 확인 → 사용/권한 원인 해소 → 같은 정리 재시도 | 설치 lease/runtime/journal 재검사 후 정리만 수행 |
| 임시 파일 정리 | Portable 개발자 유지보수에서 정확한 선택 확인 | staging만 처리하고 다운로드 재개 기록/다른 버전은 보존 |

**실행 중/실행 상태 불명 안내가 나오면:** 앱을 정상 종료 → 상태 다시 확인 순서입니다. GUI를 닫는 것만으로 앱이 종료되지는 않습니다. 기존 PID 기록·host 장애는 관리자에게 `runtime inspect`와 `runtime recover --dry-run` 점검을 요청하세요. 정지 확인 뒤에만 명시적으로 복구합니다. 구형 클라이언트는 런처와 Agent를 함께 갱신해야 변경 요청을 사용할 수 있습니다. [담당자별 정상/차단/수동 복구 명령](runtime-safety.md)

### 최초 점검·관리자 조치·재시도 명령

| 담당·위치 | 순서와 입력 | 확인할 결과 |
|---|---|---|
| 관리자·PC | `UeDtLauncher.exe doctor --config launcher.config.json --format text` | 읽기 전용 설정/credential/공개키 점검 |
| 관리자·PC 또는 사용자·GUI | `doctor --online --format text` 또는 설정 → 온라인 연결 점검 | 인증·현재 허용 배포·명시적 추천 확인 |
| 관리자·배포 서버 | 검사 코드에 따라 키/IP/grant/승격 설정 점검 | 실제 권한 확대는 별도 정책 결정. 진단은 권한을 주지 않음 |
| 사용자·PC | 관리자 조치 후 다시 확인 | 조회만 재시도하며 오류/지원 ID 갱신 |
| 사용자·PC | 설치/업데이트 후 실행 | 명시적으로 주 버튼을 누른 대상만 적용 |

Linux는 `./UeDtLauncher`를 사용합니다. 단순 Healthy/종료0 대신 준비도와 보류 검사를 함께 확인하세요. 관리형 사용자 저장 경로는 실제 사용자 host의 실행 직전 검사에 남으며, 정상 설치의 문제 해결은 점검만 수행합니다. [전체 오류 코드와 보호 경계](guide-03-launcher-usage.md)

## 4. 용어를 쉽게 정리하면

| 용어 | 뜻 | 누가 주로 다루나 |
|---|---|---|
| release.json | 업로드한 ZIP이 어느 프로젝트·버전·OS인지 적은 외부 설명서 | 개발자 |
| Catalog | 그 PC가 받을 수 있는 배포 목록 | 서버·런처가 자동 처리 |
| Manifest | 선택한 버전의 파일별 크기·해시·실행 위치 목록 | 서버가 생성, PC가 검사 |
| SHA-256 해시 | 파일 내용이 같은지 비교하는 지문 | 도구가 계산·검증 |
| 서명 | 신뢰하는 배포자가 만든 목록/파일 정보인지 확인하는 증명 | 서버 개인키로 생성, PC 공개키로 검증 |
| 토큰 | 어느 PC에 발급한 다운로드 자격인지 확인하는 비밀값 | 관리자 |
| PC 요청 인증키 | 개인키는 PC에 보호 저장, 서버 공개키 등록 후 요청마다 서명. 배포 파일 검증용 공개키와 별개 | 관리자/Agent |
| Agent | PC 안에서 설치·복구를 대신 처리하는 업데이트 서비스 | 사용자는 서비스 상태만 확인 |
| repair / rollback | 파일 복구 / 보관 백업 복원 | 사용자 또는 관리자 |

숫자 버전도 구분합니다. 외부 release.json은 schema1이며, 신규 요청 서명 런처 설정은 schema3입니다(기존 schema1/2 HTTPS/Bearer 호환 유지). Catalog·서명·권위 저장소는 각각의 형식 버전을 사용하며 서로 같은 파일이 아닙니다.

## 5. 회사에서 쓰려면 다음에 무엇을 해야 하나요?

### 로컬 리허설 R-1~R-3

리허설은 회사 운영과 분리한 승인된 시험 키·패키지·저장소를 사용합니다. 모든 단계에서 같은 후보 게시본과 같은 서명 origin을 사용합니다. 단계마다 걸린 시간·막힌 위치·지원 ID와 결과를 기록합니다. 09L의 Docker 재기동·재개와 PROD-25의 GUI 증거는 [장애 런북](commercial-deployment.md#장애-대응-런북)과 [GUI 수용 체크리스트](guide-03-launcher-usage.md#현재-gui-수용-체크리스트)에 있습니다.

| 단계 | 담당 / 실행 위치 | 입력·동작 | 정상 결과 |
|---|---|---|---|
| R-1 | 리허설 담당 / Windows PowerShell | [Rocky 8.4 Docker 준비·기동](../../tools/docker/prod-server/README.md#준비와-기동)의 `stage`·`up` 사용. 실제 전송에는 `stage --ssh-public-key`로 시험 공개키를 제공 | dist·nginx·sshd 정상, 지정 origin의 미인증 Catalog 401 |
| R-2 | 개발자 / PowerShell, 운영자 / 서버 콘솔 | B1~B6에 따라 같은 시험 `stable` 트랙에서 v1·v2 준비. `upload`와 `upload status`로 확인한 뒤 수동 승인, 개발자 exact 검증, 명시 승격 | v1 먼저 추천. R-3에서 v1을 설치한 뒤 v2를 추천 |
| R-3 | 사용자 / Windows 일반 EXE, 운영자 / 서버 콘솔 | A3~A4로 등록한 시험 PC에서 v1 실행 → v2 추천 조회·업데이트 → 운영자가 v1 재승격 → 권장 버전 변경 안내 확인. 각 실행은 앱에서 정상 종료 | 추천과 실행 버전, 이전 설치·데이터 보존 여부, 권장 버전 변경 안내 기록 |

리허설 담당자는 종료 직후 [해당 실행만 정리](../../tools/docker/prod-server/README.md#정리)합니다.

2026-10-02 확정: UE 데이터는 실행 사용자·정확한 릴리스별로 분리합니다. 관리자가 opt-in 설정 → 사용자 클릭 → 사용자 runtime-host가 저장/로그 경로 준비 → DT 실행 순서입니다. repair/프로그램 backup 복원은 외부 사용자 데이터를 유지하고, 버전 간 데이터 공유/복사는 자동으로 하지 않습니다. 독자적인 앱 쓰기 경로는 따로 확인해야 합니다. [설정](guide-03-launcher-usage.md) · [이번 실제/미실행 구분](archive/validation/real-ue-data-safety-validation.md)

1. **운영 전 차단 항목 보완:** 설치본 내부 EXE 서명 순서, 동명 프로세스 식별, Linux credential 소유권.
2. **검증 서버1대·PC1대부터:** 실제 UE ZIP으로 A→B→C→D 전체 과정과 저장 데이터 유지 확인.
3. **회사 환경 시험:** 실제 RHEL·인증서·IP·방화벽·대용량 다운로드·재부팅·설치본 갱신/제거 확인.
4. **운영 책임 배정:** 수동 승인과 명시 승격, 공개판 무삭제, 주간 백업 정책의 담당자를 지정합니다. 보관 여유와 RTO는 회사 이관에서 확인합니다.
5. **제한된 시범 운영 후 확대:** 성능·UI·장애 대응 결과와 책임자 확인을 남기고 대상 PC를 늘림.

현재10개 연결 API 지연은 성능 기준 미달이고, WSL1 nginx 대용량 전송 제한도 발견됐습니다. 이 문서의 사용 흐름이 존재한다는 사실만으로 전사 운영 준비가 끝난 것은 아닙니다. [보완 목록](../../IMPROVEMENTS.md) · [최종 목표와 수용 조건](../../PROJECT_GOALS.md) · [실제 검증 기록](archive/validation/performance-validation.md)

문서 검증: 현재 코드·명령 옵션과 대조하고 PowerShell/Bash 예시 문법, 도식 노드·연결, 로컬 링크를 확인했습니다. 이번 문서 작성에서 회사 서버 명령을 실행하거나 프로그램 테스트를 다시 수행하지는 않았습니다. Mermaid 지원 뷰어는 순서도를 그림으로 표시하며, 지원하지 않는 환경에서도 위 표로 같은 순서를 확인할 수 있습니다.
