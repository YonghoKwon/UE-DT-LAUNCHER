# 명령 참조

게시본의 `--help`와 일치하는 옵션을 사용하세요. 설치·배포 실행 순서는 [역할별 절차](../README.md)에 있습니다. 표의 인수는 이름과 적용 범위를 설명합니다.

두 짧은 명령은 `help`, `--help`, `-help`, `-h`, `-?`를 지원합니다. 예를 들어 `uedt-server help app intake`와 `uedt-server app intake -help`는 같은 설명을 출력합니다. 명령별 도움말에서 조회·변경·삭제 여부, 실행 순서, 옵션, 예시와 정상 결과를 확인할 수 있습니다. 정상 도움말은 작업을 실행하지 않고 종료 코드 `0`을 반환합니다. 알 수 없는 명령이나 필요한 하위 명령의 누락은 한국어로 안내하고 코드 `2`를 반환합니다.

## uedt-server

> [!IMPORTANT]
> 아래 `check`, `update`, `verify`, `rollback`과 `status`의 서비스 판정은 사용자 systemd가 전제입니다. crond 서버의 상태는 [crond 전용 상태 조회](../operations/server.md#반영-뒤-빠른-확인)를 사용합니다.

RHEL 계열 번들을 사용하는 Linux 패키징 배포 서버의 비root 운영 계정에서 실행합니다. 설치 위치는 홈의 `~/bin`입니다. 회사 반영과 복구 순서는 [서버 운영](../operations/server.md#업데이트와-원복)을 참고하세요.

| 명령 | 옵션과 결과 |
|---|---|
| `uedt-server check` | `--code` 또는 `--sha256`, `--previous-config`. 사전 검사 뒤 `✅ check 완료 · 로그 <경로>`를 출력합니다. |
| `uedt-server update` | `check`와 같은 옵션. 계획 승인·키 백업 암호·검증을 대화형으로 처리합니다. 마지막 줄은 `✅ update 완료 · 로그 <경로>`입니다. |
| `uedt-server verify` | `--version`으로 반영 기록을 지정할 수 있습니다. 마지막 줄은 `✅ verify 완료 · 로그 <경로>`입니다. |
| `uedt-server status` | 사용자 systemd 서비스, 서버·두 OS 런처 권장판·등록 PC·용량을 조회합니다. 마지막 줄은 `✅ status 완료 · 로그 <경로>`입니다. [crond는 별도 상태 명령](../operations/server.md#반영-뒤-빠른-확인)을 사용합니다. |
| `uedt-server rollback` | `--version`으로 반영 기록을 지정할 수 있습니다. 서버 버전과 OS별 권장판의 변경·유지 계획을 확인한 뒤 화면의 `복구 <버전>`을 입력합니다. 이전 권장판 기록이 없으면 서버만 복구합니다. 마지막 줄은 `✅ rollback 완료 · 로그 <경로>`입니다. |
| `uedt-server init` | `extract`(기본)는 `--code` 또는 `--sha256`으로 설치 번들과 설정을 준비합니다. `apply`와 `verify`는 `--version`을 사용해 대상 번들을 고를 수 있습니다. 마지막 줄은 각각 `✅ init 완료 · 로그 <경로>`, `✅ init apply 완료 · 로그 <경로>`, `✅ init verify 완료 · 로그 <경로>`입니다. |
| `uedt-server enroll` | 등록 승인용 서버 콘솔을 엽니다. 정상 종료 시 `✅ enroll 완료`를 출력합니다. |
| `uedt-server app add` | FTP에서 전송을 마친 ZIP·`.release.json`의 번호를 고르고 `y`로 승인합니다. 전체 해시 검증, 접수, 게시와 게시 확인을 수행합니다. |
| `uedt-server app grants --track demo-city:prod:stable` | 등록 PC를 선택해 지정한 트랙의 다운로드·실행 권한을 추가합니다. |
| `uedt-server app promote --select`, `app rollback --select` | 플랫폼은 `l` 또는 `w`로 입력하고 트랙·릴리스를 번호로 고른 뒤 `y`로 확인합니다. |
| `uedt-server app status` | 트랙별 권장판과 최근 게시, 진행 작업을 조회합니다. `app`도 상태를 엽니다. |
| 호환 `uedt-server app start` → `app intake` → `app approve` → `app verify` | 이전 FTP 완료 폴더와 세션을 사용합니다. `start`는 `--project`, `--version`, `--platform`, `--folder`, `--env`, `--channel`을 지원합니다. `app promote`, `app rollback`, `app status`는 `--session`으로 기존 작업을 지정할 수 있습니다. |
| `uedt-server log clean` | `--keep`에 종류당 보관 개수를 지정합니다(기본 20). 승인 후 `✅ log clean 완료`와 삭제·보존 수를 출력합니다. 삭제 대상이 없거나 취소하면 해당 결과를 따로 표시합니다. |

확인 코드는 승인 가이드에 적힌 16자리 또는 64자리 16진수입니다. 같은 폴더의 .sha256 파일은 전송이 잘 되었는지 확인하는 용도입니다. `--previous-config`는 승인된 별도 이전 설정을 지정해야 할 때 사용합니다.

## uedt-linux

등록한 비root 계정에서 실행합니다. 다른 등록을 지정할 때는 공통 `--launcher`와 `--config`를 함께 사용합니다. `uedt-linux help disk status`처럼 하위 명령의 도움말도 볼 수 있습니다. [Linux 담당자 안내](../clients/linux.md)

| 명령 | 적용 범위 |
|---|---|
| `uedt-linux setup` | 기본 런처와 설정을 선택해 저장합니다. `저장 완료`에 두 경로가 표시됩니다. |
| `uedt-linux enroll-finish` | 서버 승인 뒤 같은 등록을 마치고 `등록 완료 · 온라인 점검 통과`를 표시합니다. |
| `uedt-linux enroll-retry` | `--name`과 `--rejection`으로 서명 거절 결과를 검증해 새 요청을 만듭니다. 마지막 줄에 새 `.enroll.json` 전달과 승인 후 실행할 명령을 안내합니다. |
| `uedt-linux update` | 대화형에서는 한 등록을 확인하거나 여러 등록에서 이번 갱신 대상을 고릅니다. 성공 시 `업데이트한 런처`와 `기본 런처`를 표시합니다. 무인 실행에서는 `--launcher`와 `--config`를 함께 지정하세요. 마지막 줄은 `OK active=… doctor=ok`이며 활성 슬롯을 확인하면 `log=…`가 붙습니다. |
| `uedt-linux status` | 기본·활성 버전, 설정과 온라인 연결을 조회합니다. 진단 보고서가 저장되면 마지막 줄에 `저장한 파일 <경로>`를 표시합니다. |
| `uedt-linux run` | 앱을 설치·갱신하고 실행합니다. `--no-launch`로 준비만 할 수 있으며, `--` 뒤는 런처에 그대로 전달합니다. `OK` 줄에 시작 확인 또는 실행 생략 결과가 표시됩니다. 뒤이어 런처 확인 안내가 나올 수 있으며, 최신판이면 마지막 줄은 `런처 최신 버전 사용 중`입니다. |
| `uedt-linux disk status` | 설치 앱 위치·버전·용량을 조회합니다. 마지막 줄은 `합계 <용량>`입니다. |
| `uedt-linux location show` | 설치 방식에 따라 마지막 줄에 `직전 설치 폴더`, `트랙`, `배포별 설치 경로`, `선택한 배포 경로`, `설정의 설치 기본 폴더` 또는 `선택한 설치 경로`가 표시됩니다. `--output`으로 저장하면 `저장한 파일 <경로>`가 표시됩니다. |
| `uedt-linux location set` | `--layout`을 지정하거나 기존 짧은·단순 폴더의 위치를 바꾸면 `설치 구조와 위치를 저장했습니다.`가 표시됩니다. 일반 변경은 `설치 위치를 저장했습니다.` 또는 `선택한 배포 경로`가 마지막입니다. 구조 변경이나 재설치 없이 현재 버전별 기본 폴더를 다시 지정하면 `현재 설정과 같은 폴더입니다.`가 표시됩니다. `--move-installed`로 재설치하면 `새 설치 위치로 전환했습니다.`가 표시됩니다. |
| `uedt-linux location adopt`, `uedt-linux adopt` | 두 형식 모두 수동 배포 폴더를 넘겨받습니다. 절대 경로, `--layout simple\|versioned`, `--confirm-stopped`, `--apply`를 사용합니다. 미리보기는 `OK path=…`에서 기존 빈 폴더와 아직 없는 새 폴더를 구분합니다. `작업 경로 …` 또는 화면에 표시만 하는 `mv -T --no-clobber -- …`가 이어질 수 있습니다. 적용 완료 시 `OK path=… version=… · 보존한 작업 폴더 …`가 표시됩니다. |
| `uedt-linux uninstall` | 계획에서 확인 값을 표시합니다. 계획을 확인한 뒤 `제거`를 입력하거나 `--confirmation`에 확인 값을 지정합니다. 결과에는 제거 기록과 등록·명령 파일의 삭제 또는 보존 여부가 나옵니다. |
| `uedt-linux log clean` | 오래된 로그를 확인 후 지웁니다. `--keep`의 기본값은 20입니다. 마지막 줄은 `OK removed=… freed=… kept=… skipped=… log=…`입니다. |

런처의 `install-cli [--launcher <기본 런처>] [--config <등록 설정>]`는 `~/bin`에 `uedt-linux`를 설치합니다. `export PATH="$HOME/bin:$PATH"`로 현재 터미널에 반영합니다. 새 로그인에서도 필요하면 셸 시작 파일에서 같은 값을 설정합니다.

저장된 기본값이 없으면 이전 등록 설정이나 표준 경로를 확인합니다. 대화형 `update`가 첫 자동 탐색 후보를 선택한 경우 갱신 성공 뒤 저장을 시도합니다. 기존 기본값은 다른 등록을 갱신해도 유지됩니다. 경로가 자동 탐색에 나오지 않으면 두 옵션으로 직접 지정하거나 `setup`으로 저장하세요. 실제 등록이 없는 경우에는 먼저 승인과 등록을 마칩니다. [Linux 설치와 실행](../clients/linux.md#설치와-실행)

## 런처와 Agent

Windows는 PowerShell에서 `UeDtLauncher.exe`, Linux는 사용자 터미널에서 `./UeDtLauncher`를 사용합니다. 일반·개발자 GUI는 게시된 EXE의 컴파일 에디션을 사용합니다. CLI의 `--config` 상대 경로는 호출한 작업 디렉터리 기준입니다. [설정 탐색](configuration.md#설정-주체와-탐색)

| 명령 | 옵션과 판정 |
|---|---|
| `gui`, `--gui`, `--cli` | GUI는 `--config`로 화면 설정을 지정합니다. `--cli` 뒤 기본 명령은 `run`입니다. `--build-info`는 실제 에디션·버전·커밋을 조회합니다. |
| `list`, `status` | 등록된 portable 또는 관리형 설정의 조회 전용 명령. `--config`, `--format text\|json`. [출력 계약](#클라이언트-조회) |
| `run` | `--config`, `--no-launch`, `--repair`, portable 작업의 `--operation-id`(32자리 16진수). 설치와 시작 결과를 확인합니다. [Linux 실행](../clients/linux.md#설치와-실행) |
| `--active-launcher-path [--config <설정>]` | 고정 portable 실행 파일에서 서명·파일 목록·활성 확인 기록을 검증한 뒤 활성 실행 파일의 절대 경로 한 줄을 출력합니다. 확인할 수 없으면 종료 1과 표준 오류를 반환합니다. |
| `install-location show`, `install-location set <폴더>` | Windows·Linux portable 전용. `--config`로 설정을 지정하고 `--layout short\|versioned\|simple`로 구조를 선택합니다. 이미 설치된 배포의 `--move-installed`는 같은 서명 배포를 대상 폴더에 다시 설치하고 검증한 뒤 설정을 전환합니다. 기존 설치와 사용자 데이터는 보관합니다. [Windows](../clients/windows.md#프로젝트-설치-위치) · [Linux](../clients/linux.md#설치-위치-변경) |
| `install-location set <폴더> --new-install --config <설정>` | Windows portable의 경로 길이 오류 후 사용합니다. 선택된 서명 배포의 새 설치 위치만 저장합니다. 명령이 표시한 새 경로를 확인하고 `run`을 실행합니다. |
| `install-location adopt <절대 경로> --config <설정> [--layout simple\|versioned] [--confirm-stopped] [--apply]` | Linux portable 전용. 기본값 `simple`은 고정 경로를 사용합니다. 호스트에서 스트리밍 종료를 확인한 뒤 `--confirm-stopped`를 붙여 대상을 점검합니다. 대상이 비어 있으면 `--apply`로 설치하고 설정 교체 전후에 검증합니다. [수동 배포 전환](../clients/linux.md#수동-배포-폴더를-런처-관리로-전환) |
| `agent status/check/update/repair` | `--endpoint`, `--project`, exact 선택의 `--version`과 `--environment`·`--channel`·`--platform`. 관리형 운영 상태는 Agent가 확인합니다. [관리형 점검](../clients/managed.md#보호-설정과-연결-확인) |
| `doctor`, `diagnostics export` | `doctor --config`는 설정과 설치 상태를 읽으며 `--online` 또는 `--summary`, `--format json\|text`를 지원합니다. 기본 저장 위치는 사용자 로컬 앱 데이터 또는 문서의 `DT Launcher Diagnostics`입니다. `--output`으로 보호 폴더 밖의 기존 경로에 새 파일을 지정할 수 있습니다. [로컬 진단 요약](#로컬-진단-요약) · [증상별 확인](../troubleshooting.md) |
| `doctor --update-folder` | Windows portable의 런처 루트와 상태·버전 폴더를 실제 실행 계정에서 읽기 전용으로 검사합니다. 추가 옵션 없이 실행합니다. 권한 문제가 있으면 폴더·차단 권한·관리자 조치만 표시합니다. 종료 0은 통과, 1은 조사 필요, 2는 인수 오류입니다. |
| `doctor --verify-install --config <설정>` | Linux portable의 실제 설치 버전과 서버의 서명된 배포를 대조합니다. 설치 표식과 파일 해시·실행 비트·추가 파일을 검사합니다. |
| `shortcuts create` | Windows에서 현재 사용자·에디션의 고정 이름 바로가기를 만듭니다. `--config`로 표시용 또는 portable 설정을 지정하고, 기존 링크가 다른 등록 설정을 가리키면 충돌 안내를 표시합니다. [바로가기](../clients/windows.md#시작과-바로가기) |
| `operation status/cancel/resume/discard` | `--id`와 선택한 portable `--config` 또는 관리형 `--endpoint`. 작업 소유자와 선택이 일치해야 합니다. |
| `runtime inspect/recover` | `--config`, 버전별 설치의 `--version`. recover는 `--dry-run` 또는 실제 정지 확인 후 `--confirm-stopped`. 서비스 선택에는 `--service-selection`. [실행 상태](../troubleshooting.md#실행-상태-수동-확인) |
| `rollback`, `import-install` | rollback의 `--list`와 `--backup`은 같은 설치의 보관본을 다룹니다. import는 `--destination-root` 미리보기 뒤 `--apply`로 복사합니다. |
| `service`, `scheduled-check` | portable service는 `--interval` 또는 `--once`, 관리형은 `--once`. scheduled-check는 명시 설정된 조회 전용 한 회차입니다. [운영 모드](../clients/managed.md#서비스-실행과-예약-점검) |

Windows PowerShell의 구조화 파이프 출력은 명령 앞의 `--powershell`을 사용합니다. 별도 UTF-8 리더에 텍스트 파이프를 연결하면 런처 자식의 환경에 `UE_DT_OUTPUT_ENCODING=utf-8`을 지정합니다. `--error-details`는 정제된 예외 타입 체인을 표시합니다. [파이프와 저장](../clients/windows-support.md#바로가기-조회와-재생성)

고정 portable 실행 파일에서 `list`, `status`, `doctor`, `install-location show`를 호출하면 확인된 활성 슬롯에서 같은 인수와 작업 폴더로 실행합니다. 대기 중인 런처의 시험 시작과 적용은 호출하지 않습니다. 활성 슬롯을 확인할 수 없으면 고정 실행 파일이 조회를 처리합니다. `doctor --update-folder`는 항상 호출한 실행 파일이 처리합니다.

기존 고정 실행 파일의 버전은 `--version`, 검증 후 선택된 빌드는 `--build-info`로 확인하세요. 구형 고정 실행 파일에서 `status`를 지원하지 않으면 승인된 고정 실행 파일을 준비한 뒤 같은 설정으로 조회하세요. 설치 후 `--active-launcher-path`를 실행하면 활성 슬롯의 위치를 확인할 수 있습니다.

활성 슬롯이 없고 갱신 이력도 없거나, 서명과 파일 검증을 통과한 첫 대기 후보만 있으면 `--active-launcher-path`는 종료 코드 8과 표준 오류 `launcher-slot-absent`를 반환합니다. 설치된 기본 런처가 현재 실행 기준이며 대기 후보를 시작하지 않습니다. 활성 확인 기록, 슬롯 서명 또는 파일 검증에 실패하면 오류를 반환합니다.

`update-check --expect <버전> --commit <전체 SHA> --config <설정>`은 검증된 활성 portable 실행 파일로 실행합니다. 성공하면 `OK active=… doctor=ok log=…` 한 줄을 출력합니다. 실패하면 종료 코드와 오류 묶음의 조치를 확인하세요. Windows PowerShell 5.1 및 Linux Bash용 확인 명령은 [반영 가이드](../operations/company-update-guide.md#linux와-windows-런처-확인)에 있습니다.

Windows portable은 메인 화면과 트레이의 **업데이트 확인**에서 실행 중인 빌드, 활성 슬롯, 등록 Catalog 연결, 지원 ID를 확인합니다. 지원 담당자는 승인된 활성 EXE의 절대 경로와 승인 버전·전체 SHA, 등록 설정의 절대 경로를 `$active`, `$version`, `$commit`, `$config`에 넣고 Windows PowerShell 5.1에서 같은 검증을 실행할 수 있습니다.

```powershell
& $active --powershell update-check --expect $version --commit $commit --config $config | ForEach-Object { ConvertFrom-Json $_ }
```

JSON 한 줄에 `rc`, `stage`, `build`, `slot`, `doctor`, `nextAction`, `supportId`, `log`를 출력합니다. `slot`은 `verified`(활성 슬롯 검증), `base`(신규 Windows 기본 런처 확인), `absent`(슬롯 이력 없음 및 기본 런처 미확인), `unverified` 중 하나입니다. `doctor`는 `ok`, `attention`(연결 성공과 진단 항목 확인 필요), `failed`, `skipped` 중 하나입니다. `$LASTEXITCODE`는 0 완료, 2 입력 또는 빌드, 3 등록 설정, 4 보호 경로, 5 런처 확인, 6 온라인 점검, 7 로그 오류를 나타냅니다.

Windows 신규 설치는 반영 가이드 6장에서 승인 ZIP으로 기본 EXE를 배치한 뒤 등록 바로가기를 사용합니다. `update-check`는 같은 배치에 연결된 사용자 등록 설정과 배치 기록의 기본 EXE 경로·버전·커밋·SHA-256을 대조합니다. 온라인 점검까지 성공하면 `rc=0`, `slot=base`, `doctor=ok`를 출력합니다. 일반 텍스트 출력은 `OK base=… doctor=ok log=…`입니다. 배치 기록이 없거나 등록·실행 경로·승인 값이 다르면 `rc=5`, `slot=absent`, `doctor=skipped`를 반환합니다.

Linux의 `update-check --slot-only --expect <버전> --commit <전체 SHA> --config <설정>`은 승인된 활성 슬롯의 로컬 확인에 사용합니다. 성공 출력은 `OK active=… doctor=skipped log=…`입니다.

Windows에서 1.2.3의 첫 1.2.4 시작 실패는 다운로드된 1.2.4 슬롯의 `launcher-update status`로 확인합니다. 런처를 완전히 종료한 상태에서 같은 EXE의 `launcher-update undo`로 해당 실패를 해제할 수 있습니다. 기본 등록을 찾지 못하면 `--config <등록 경로>`를 지정하세요. 성공하면 해제 메시지와 `launcher-update-state`의 백업 파일 이름이 출력됩니다. 기존 바로가기를 열어 다시 준비합니다. 보호 권한, 서명, 파일 구성 또는 해시 오류가 표시되면 관리자에게 전달하세요.

`list`, `status`, `install-location show`, `operation status`, `doctor`의 `--output <파일>`은 표준 출력으로 보낼 결과를 UTF-8 파일에 저장하고 저장 위치를 표준 출력에 표시합니다. 읽을 수 있는 설정이 필요합니다. 작업 상태를 파일에 저장할 때는 `--config`를 지정합니다. 설정, 설치, 상태, 자격 증명 폴더 바깥의 기존 폴더에서 새 파일 이름을 사용하세요. 오류 메시지는 표준 오류로 나오고 판정은 종료 코드로 확인합니다.

`doctor --online`의 JSON `launcherUpdate`에는 현재 사용자·부트스트랩 폴더·에디션·설정의 마지막 확인이 들어 있습니다. `checkedUtc`, `result`, `reason`과 해당하는 경우 `httpStatus`를 출력합니다. 시작이 확인된 슬롯의 `doctor`는 같은 부트스트랩 폴더의 기록을 읽습니다. 이 정보는 조회 시점의 별도 연결 진단 결과 및 종료 코드와 독립적입니다. `fallback`은 새 버전 적용 실패 뒤 이전 버전으로 실행 중인 경우, `not-checked`는 기록이 없는 경우, `unavailable`은 기록을 읽지 못한 경우입니다. `--format text`에도 같은 결과가 표시됩니다. [런처 업데이트 문제 해결](../troubleshooting.md#런처-자동-업데이트)

### 앱 시작 결과

| CLI 결과 | 종료 코드 | 판정 |
|---|---:|---|
| `OK` | 0 | 관찰 기한까지 앱 프로세스 또는 후손이 살아 있음을 확인했습니다. |
| `FAIL` | 1 | 시작 실패 또는 앱과 후손 모두 조기 종료. 앱이 자체적으로 종료 코드 0을 반환한 경우도 포함합니다. |
| `WARN` | 0 | 확인이 지연되어 기한의 생존 여부를 확인하지 못했고 이후 종료를 관찰했습니다. GUI는 **시작됨(확인 지연)**을 표시합니다. |
| `CANCELLED` / `TIMEOUT` | 130 / 1 | 시작 전 사용자 취소 또는 런처 요청 시간 초과입니다. |

경고·실패에 표시된 `attempt`와 `log`로 실행 시도 기록을 찾으세요. 기록에는 가능한 경우 앱 루트 종료 코드, Linux 시그널, 마스킹한 표준 오류 끝부분, 현지 시각과 UTC가 들어 있습니다. `log=-`이면 로그 경로를 기록하지 못한 경우입니다. 실제 UE 준비나 Pixel Streaming 연결은 앱에서 확인합니다. [실행 시도와 일일 로그](configuration.md#로그와-시각)

### 로컬 진단 요약

운영자는 실제 실행 계정에서 `doctor --summary --config <설정>`을 실행합니다. 기본은 화면용 텍스트입니다. `--format json --output <새 파일>`을 붙이면 JSON으로 저장합니다. 버전은 이 명령을 실행한 EXE의 버전입니다. 자동 업데이트는 디스크에 기록된 적용·대기·실패 버전과 최근 확인 결과를 읽으며 서버에 연결하지 않습니다. `doctor --online`에서도 최근 확인 결과를 볼 수 있습니다.

보호 경로 검사에서 실패하면 두 명령의 JSON `launcherUpdate.pathFailure`와 텍스트의 `보호 경로` 줄에서 설정 항목, 마스킹된 경로, 예외 종류와 코드를 확인합니다. 업데이트 폴더가 관련된 경우 폴더 이름도 표시합니다. Windows는 사용자 진단 저장소에 기록할 수 없을 때, 소유권·권한·경로 검사를 통과한 런처 폴더 아래 계정별 `launcher-update-diagnostics-*` 폴더에 기록합니다.

저장된 진단으로 현재 오류를 확인할 수 없으면 두 doctor 명령이 보호 경로를 읽기 전용으로 다시 점검합니다. 이때 새로 관측한 실패에는 `currentPathCheck: true` 또는 `현재 경로 점검` 표시가 붙습니다. Windows 자격 증명 저장 위치를 절대 경로로 확인할 수 없으면 환경과 실행 계정의 저장소 설정을 점검합니다.

보호 경로 설정이 비어 있으면 읽을 수 있는 최근 진단을 그대로 표시합니다. `--summary`가 Windows에서 관리형 여부를 확인할 수 없으면 JSON의 `managed` 값은 `null`이고 `update.status`는 `management-unverified`입니다. 런처 버전·설정 경로·최근 진단은 화면에 표시하며, 설치·작업 폴더 조회와 결과 파일 저장은 보호 경로를 확인한 뒤에만 수행합니다.

Portable의 설치 위치는 설정의 설치 기본 폴더와 설정으로 확인 가능한 선택 경로입니다. 미완료 작업은 현재 사용자에게 허용된 작업 ID와 단계입니다. 설정 경로와 설치 위치는 로컬 경로이며 자격 증명, 서버 URL, 작업 소유자와 세션은 요약에 포함되지 않습니다. 관리형 설치 위치와 작업은 Agent의 [관리형 점검](../clients/managed.md#보호-설정과-연결-확인)을 사용하세요.

종료 0은 요약 조회 완료, 종료 1은 설정·업데이트 결과·portable 설치 위치 또는 작업 기록을 일부 확인할 수 없음, 종료 2는 인수 오류입니다. 자동 업데이트 실패가 기록된 경우에는 조회가 완료되면 해당 상태와 함께 종료 0을 반환합니다.

### 클라이언트 조회

`list`는 이 PC에서 조회 가능한 Catalog를 읽고 `status`는 설정의 프로젝트·환경·채널·OS 및 버전 정책으로 설치 상태를 확인합니다. Portable은 서명된 Catalog를, 관리형은 Agent IPC의 Catalog와 설치 검사 응답을 사용합니다. 앱 파일이나 이미지를 받거나 설치·실행하지 않습니다. 설치 상태 확인에는 서명된 릴리스 메타데이터와 로컬 파일 읽기가 필요할 수 있습니다.

- 기본 형식은 터미널에서 읽는 `text`입니다. `--format json`은 `schemaVersion: 1` 문서 한 개를 표준 출력으로 보냅니다.
- `list`의 `projects[].tracks[]`는 환경·채널·플랫폼, `recommendedVersion` 및 `availableVersions`를 반환합니다. 명시 승격이 없는 트랙은 권장 버전이 `null`입니다.
- `status`는 `track`, `requestedVersion`, `selectedVersion`, `installation`, `nextCommand`를 반환합니다. `installation.inspectedVersion`은 실제 확인한 버전입니다. `previousInstalledVersion`은 같은 트랙의 이전 설치 기록이며, 선택한 버전의 실행 상태를 뜻하지 않습니다.
- `installation.state`는 `installed`, `not-installed`, `needs-repair`, `update-available`, `unverified` 중 하나입니다. 단순 폴더에 선택과 다른 버전이 설치되어 있으면 `update-available`과 실제 `installedVersion`을 반환합니다. 허용 배포가 없으면 목록은 비어 있고 상태는 `unverified`로 반환합니다. Catalog 조회 실패는 종료 1과 표준 오류를 반환합니다. Catalog 이후 설치 확인이 실패하거나 시간이 초과되면 `unverified` 결과와 종료 1을 반환합니다. 실행 기록이나 파일이 남아 있고 설치 Manifest가 없으면 복구 명령을 표시합니다. 인수 오류는 종료 2입니다.

로컬 Catalog 파일 검사에는 기존 `list-releases --catalog <파일>`을 사용합니다.

## 등록과 패키징

| 명령 | 옵션과 판정 |
|---|---|
| `sample-config` | `--mode distribution\|managed-client\|legacy-catalog`, `--output`, 기존 파일 교체의 `--force`. managed-client는 `--project-id`와 선택 관련 필드만 생성합니다. [설정 키](configuration.md) |
| `credential keygen/status/delete/repair-permissions` | `--name`, 생성의 `--key-id`·`--public-out`, 지원 명령의 `--storage managed\|portable`. 권한 복구는 `--dry-run\|--apply`가 필요합니다. |
| `enroll prepare/finish/reset` | 마법사는 prepare의 `--profile`·`--name`·`--output`과 finish의 같은 `--profile`·`--session` 사용. 공개된 요청을 reset하려면 `--profile`·`--session`·`--output` 및 `--rejection <서버 거절 결과>`를 지정합니다. 직접 등록은 PC ID와 승인 origin·서명키를 지정합니다. [프로필 등록](../operations/server.md#등록-프로필과-pc-관리) · [관리형 직접 등록](../clients/managed.md#관리형-pc-직접-등록) |
| `pack <ZIP 또는 폴더>` | 프로젝트 선택·버전 입력·Enter 확인을 거쳐 원본 옆에 FTP용 ZIP과 `.release.json`을 만듭니다. [패키지 준비](../operations/release.md#패키지-준비) |
| `prepare-package` | 호환용.  `--project-profile`, `--source`, `--version`, 선택 `--output-dir`, `--build shipping\|development`, `--include-debug-symbols`, `--dry-run`. 기본 동작은 확인 입력 없는 로컬 생성입니다. 기존 `--confirm`도 허용합니다. [패키지 준비](../operations/release.md#패키지-준비) |
| `release-metadata` | 기존 ZIP, `--entry-point`, `--platform`, `--version` 및 프로젝트 선택. `--payload-root`, `--executable-paths`, `--notes` 또는 `--notes-file` 등 메타데이터 옵션을 지원합니다. |
| `upload init/project-init/check/status` | 프로필 파일은 `--output`. check/status는 SSH 조회입니다. status의 `--wait` 기본 제한 1,800초/간격 5초. 종료 0 성공, 1 조회 실패, 2 입력 오류, 3 검사 실패·거절, 4 제한시간 초과. |
| `upload` | SSH 프로필 또는 `--server`·`--remote-incoming`, `--zip`과 프로젝트 메타데이터. `--dry-run`, `--keep-work`, `--format text\|json`. [SSH](../operations/release.md#ssh-전송) |
| `publish-package` | `--project-profile` 또는 프로젝트·진입점, `--version`, `--source`, `--config`, `--dry-run\|--confirm`. 중단 후 `--resume`에 출력된 작업 폴더. [서명 HTTP](../operations/release.md#선택형-서명-http-업로드) |

<a id="배포-서버"></a>

## Linux 패키징 배포 서버

> [!WARNING]
> `release intake-ftp --source`와 `release accept --source`로 FTP를 접수하면 ZIP과 `release.json`을 게시 질문 전에 삭제합니다. 실행 전에 완료 폴더 밖에 두 파일의 독립 사본을 확보하세요.

서버 명령은 Linux 운영자 Bash의 현재 DistributionServer 실행 파일에 전달합니다. 설정은 `--config`로 지정합니다. 콘솔 번호는 동일 게시본의 `console` 메뉴와 대조합니다.

| 명령과 콘솔 | 옵션과 판정 |
|---|---|
| `serve/watch/list/inspect`, 콘솔 1·2 | 접수 처리·현황과 작업 snapshot을 조회합니다. `inspect`에 작업 ID를 지정합니다. `serve/watch` 로그에 `IntakeStorageIo`가 나오면 저장소 접근 권한·공간·마운트를 확인하고 지원 요청에 단계와 지원 ID를 첨부합니다. 같은 단계의 로그는 프로세스별로 1분에 한 번까지 출력됩니다. |
| `approve/reject/retry`, 콘솔 3·4·5 | 작업 ID를 사용합니다. 승인 성공은 게시입니다. |
| `release intake-ftp` | **실행 전 독립 사본 확보.** `--source <완료 폴더>`로 즉시 접수합니다. 검증한 FTP의 ZIP과 `release.json`을 접수하면서 삭제하며 게시 질문은 없습니다. 출력에서 `pending`과 작업 ID를 확인하고, 오류면 `preservedAt` 또는 표시된 보존 경로를 확인합니다. 게시와 승격은 별도입니다. |
| `release accept`, 콘솔 12 | **FTP 소스 사용 전 독립 사본 확보.** `--source`로 접수하면 게시 질문 전에 원본이 지워집니다. 기존 작업은 `--ftp-upload-id`, `--incoming-name` 또는 충돌 없는 `--upload-id`로 선택합니다. 게시만 하려면 `--no-promote`를 지정합니다. 게시 승인을 취소해도 접수된 FTP 원본은 돌아오지 않습니다. [반입과 게시](../operations/release.md#기본-ftp-반입과-게시) |
| `promotion inspect`, `promote`, 콘솔 6 | `--project-id`, 환경·채널·플랫폼 지정. promote는 `--version`, `--expected-revision`, `--reason` 필수. [별도 승격](../operations/release.md#검증-후-승격) |
| 콘솔 16 현재 상태 | 메인 메뉴에서도 Enter로 선택합니다. 트랙을 선택해 권장판·직전 권장판·버전별 승격 상태와 최근 작업을 조회합니다. |
| `overview`, 콘솔 18 | 기본은 프로젝트·키·등록 PC·접수 상태를 텍스트로 조회합니다. 폴더별 용량은 `--section disk`로 조회합니다. `--section projects\|keys\|clients\|releases`, `--format text\|json`, `--output <새 파일>`을 지원합니다. [서버 한눈에 보기](../operations/server.md#반영-뒤-빠른-확인) |
| `overview --rollout-check` | `--expect <버전> --active <실제 게시 링크> --config <서버 JSON>`으로 실행 서비스와 활성 게시본, 서버와 양 OS 권장 버전, 등록 권한·자격을 확인합니다. 기본 대상은 폐기되지 않은 전체 등록이며 `--clients <ID 목록>`으로 범위를 지정할 수 있습니다. 결과 한 줄과 로그 경로를 표시합니다. |
| `enrollment-profile`, 콘솔 19 | `--project-id <ID> --output <새 company-enrollment.json> --config <server.json>`. 콘솔 20은 대기 요청, 21은 이름 확인입니다. [등록 관리](../operations/server.md#등록-프로필과-pc-관리) |
| `client-enroll`, 콘솔 14 | 일괄 `--from`·`--address-source observed\|file:<csv>` 또는 단일 `--request`·`--address`·`--dry-run\|--confirm <fingerprint>`. `--grant` 반복 가능, 기본 런처 트랙 제외는 `--no-launcher-track`, 별도 업로드는 `--allow-upload`. [단일 등록](../operations/server.md#등록-프로필과-pc-관리) · [관리형 일괄 등록](../clients/managed.md#서버에서-여러-pc-승인) |
| `client list`, `client stale`, `client set-address`, 콘솔 13 | 목록 기본값은 등록 상태·런처 권한·마지막 접속·런처 버전 표입니다. `--details`는 키·주소·권한 상세, `--json`은 자동화용입니다. stale은 미접속·관측 없음·같은 단일 IP 등록을 관리자 검토 후보로 표시합니다. 주소 변경은 `--client`와 `--address`를 사용하며 기존 허용 주소 전체를 교체합니다. [권한 조정](../operations/client-registration-admin.md#등록-pc-주소와-트랙-조정) |
| `client add-launcher-track`, 콘솔 17 | `--dry-run`으로 미리보기, 대화형 명령에서 `y`로 적용. [기존 PC](../operations/server.md#등록-프로필과-pc-관리) |
| `client-key`, `client-upload`, 토큰 명령 | 키 add/list/revoke, upload list/grant/revoke. grant·revoke는 `--client`와 `--dry-run\|--confirm <fingerprint>`. 키·토큰 발급의 `--expires-at`는 UTC/오프셋 형식. [인증 경계](security.md) |
| `usage`, `retention`, 콘솔 7·10 | `--capacity-only`로 용량만 조회합니다. 운영 경고는 사용률 80% 이상 또는 여유가 최대 ZIP의 3배 미만이며, 위험은 90% 이상 또는 1.5배 미만입니다. 실패 작업·임시 처리 자료에는 `plan`과 별도 `apply --plan --confirm`을 사용합니다. [운영 점검](../operations/server.md#반영-뒤-빠른-확인) |
| `release prune/delete/purge`, `retention-policy`, 콘솔 9·11 | 릴리스 계획은 `--dry-run` 또는 `--plan`. 적용은 검토한 `--plan`, `--apply --confirm`. 정책의 `--confirm <preview confirmation>`은 설정만 저장합니다. [정비](../operations/server.md) |
| `backup`, `restore` | backup plan/create/verify, restore plan/stage/activate. activate는 `--target`·`--confirm`, 최신 생존 원본을 대조합니다. [백업과 복원](../operations/server.md#오프라인-백업과-복원) |
| `project-info show/set/unset/rollback`, 콘솔 15 | `--project`, set의 `--display-name`, `--hero`, `--thumbnail`, unset의 `--field`. [프로젝트 표시](../operations/server.md#프로젝트-이름과-이미지) |

## 운영 도구

- 검증된 서버 번들의 `tools/uedt-check-env`는 번들 폴더의 Bash에서 `source ./tools/uedt-check-env && :`로 실행합니다. 서버 값과 경로를 점검하고 성공 시 `SITE_HEAD`를 설정합니다. 실패하면 오류 묶음을 표시하며 다음 명령에서 `$?`로 종료 코드를 읽을 수 있습니다. `PC_IDS`는 선택 값입니다.
- 서버와 런처의 `log clean --config <설정>`은 대상 폴더·건수·용량을 표시합니다. 터미널에서 `y`를 입력하면 삭제하며, 무인 실행에는 `--yes`를 지정합니다. `--keep <개수>` 기본값은 20입니다. 결과 줄의 `removed`, `freed`, `kept`, `skipped`로 처리 내역을 확인하세요.
- 서버 반영은 기존 점검 기록의 보존을 안내하는 `~/bin/uedt-clean-logs` 호환 명령을 설치합니다. [서버 점검 로그](../operations/server.md#반영-뒤-빠른-확인)
- Windows ZIP의 `prepare-launcher-folder.ps1`은 `-LauncherFolder <절대 경로> -RunAsAccount <계정>`을 사용합니다. 관리자 PowerShell 5.1의 [보호 작업 폴더 절차](../clients/windows-support.md#공용-위치-준비)에서 검증된 ZIP의 스크립트를 실행합니다.

- [회사 한 줄 반영](../operations/company-update-guide.md#서버-한-줄-반영)은 비root 운영 계정에서 시작합니다. 도구는 `release accept --source … --no-promote --expected-release … --approved-sidecar …`에 승인한 런처 ID와 메타데이터 SHA-256을 전달합니다. `--check-published`는 같은 자료가 게시됐으면 성공, 아직 게시되지 않았으면 종료 코드 3, 다른 자료가 같은 ID에 게시됐으면 오류를 반환합니다.
- 자동 반영은 `client add-launcher-track --plan-json`의 미리보기 fingerprint를 같은 실행의 승인 후 `--confirm`에 전달합니다. 대상이나 권한이 달라지면 다시 미리 봅니다. 서버 선택과 원복에는 `dt-setup.sh --site-previous`와 `--site-candidate`에 기록된 두 게시본 경로를 전달합니다.
- `prepare-server-bundle.sh <버전> <승인된 SHA-256>`는 운영 계정의 `~/uedt-upload`에서 번들을 읽고 해시를 확인한 뒤 `~/uedt-bundle/release-<버전>`에 압축을 풉니다. 기존 폴더가 있으면 멈춥니다. [서버 운영](../operations/server.md#번들-설치와-nginx-전환)
- `dt-setup.sh`의 `check/install/admin-request/verify/update/rollback`은 비root 운영자 세션에서 사용합니다. `--config` 생략 시 번들의 `dt-setup.conf`를 사용합니다. 키 백업의 `--output`, verify/restore의 `--backup`, 복구 적용의 `--confirm`을 구분합니다. [서버 운영](../operations/server.md) · [서명키](../operations/server.md#배포-서명키)
- `install-linux-portable.py`는 `--archive`·`--sha256`을 요구합니다. `--install-dir`을 생략하면 `$HOME/uedt-launcher`에 설치합니다. `--config`와 `--enrollment-profile`을 지원하며 `--fix-permissions`와 `--allow-shared-dir`는 서로 배타적입니다. [설치 순서](../clients/linux.md)
- `run-linux-portable.sh <런처 경로> [인수...]`와 설치기의 `--run <런처 경로> [인수...]`는 같은 실행 경로를 사용합니다. 유효한 슬롯 밖 `TMPDIR`는 검사한 실제 절대 경로로 전달합니다. 값이 비었거나 실제 경로가 슬롯 내부일 때 `/tmp`의 실제 경로를 사용합니다. [Linux 시작 예시](../clients/linux.md#설치와-실행)
- 정적 Manifest/Catalog 호환 명령은 현재 통합 서버의 운영 접수와 별도입니다. [이전 게시 도구 기록](../README.md)

### Windows 폴더 배치 도구

scripts/prepare-launcher-folder.ps1에 `-Start`를 주면 배치 후 런처를 시작합니다. 실제 실행 계정의 일반 PowerShell에서 사용합니다. 승격한 PowerShell에서는 `-Start`를 생략한 뒤 일반 계정에서 직접 엽니다. [공용 폴더 준비](../clients/windows-support.md#공용-위치-준비)
