# UE-DT Launcher

권한이 있는 Windows·Linux 환경에 Unreal Engine 디지털 트윈을 배포하고, 설치·업데이트·실행하는 런처입니다.

| 실행 환경 | 런처 형태 | 받는 채널 | 안내 문서 |
|---|---|---|---|
| Linux 스트리밍 서버 | Linux x64 CLI. 필요 시 systemd Agent로 관리형 설치 요청 | `stable` 추천판 | [서비스 모드](docs/reference/service-mode.md) |
| Windows 스트리밍 서버 | Windows x64 CLI 또는 GUI. 관리형은 업데이트 서비스(Agent)로 설치 | `stable` 추천판 | [Windows 설치와 서비스](docs/reference/service-mode.md#windows-msi와-localservice) |
| Windows 고성능 클라이언트 PC | 일반 GUI. 관리형 또는 portable 설정 | `stable` 추천판 | [일반 사용자 한 장 안내](docs/reference/launcher-user-guide.md#일반-사용자-한-장-안내) |
| 개발자 PC | 클라이언트 PC와 같은 구성에 별도 개발자 GUI와 배포 CLI 사용 | 권한 있는 `stable`·`dev`·`beta`. 승인된 특정 버전을 선택해 검증 | [개발자 선택과 복구](docs/reference/launcher-user-guide.md#개발자-선택복구) |

위 표의 채널은 운영 예시이며 회사 파일럿 정책은 `stable` 단일 채널입니다. 개발자 화면은 PC에 부여된 서버 권한 범위에서 버전을 보여줍니다. 회사 서버·PC 인수는 예정 상태입니다. [실환경 이관 체크리스트](docs/reference/commercial-deployment.md#실환경-이관-체크리스트)

## 전체 구성

```mermaid
flowchart LR
    uploader["개발자 PC"] -->|"ZIP과 JSON 접수"| server
    subgraph server["Linux 배포 서버"]
        direction TB
        nginx["nginx<br/>클라이언트 접속"]
        dist["DistributionServer<br/>loopback 백엔드"]
        store["/dt/store<br/>접수·권위·릴리스"]
        nginx --- dist --- store
    end
    server --> linuxStream["Linux<br/>스트리밍 서버"]
    server --> windowsStream["Windows<br/>스트리밍 서버"]
    server --> client["Windows<br/>고성능 클라이언트 PC"]
    server --> developer["개발자 PC<br/>검증용 수신"]
```

nginx를 통해 허용된 PC가 Catalog·파일을 받습니다. 관리형에서는 업데이트 서비스가 설치하고, 런처는 사용자 세션에서 앱을 실행합니다.

서버 요청 한도에 도달하면 런처가 대기 시간을 표시하고 자동으로 다시 시도합니다. Portable 설치는 기본 4 GiB 범위에서 중단된 다운로드를 이어받고, 설치가 성공하면 해당 캐시를 정리합니다. [런처 사용 가이드](docs/reference/guide-03-launcher-usage.md)

Windows portable GUI와 Linux portable CLI는 권한이 있는 런처 권장판을 받아 다음 시작에 적용합니다. Linux는 승인된 tar.gz를 사용자 소유 경로에 한 명령으로 설치 또는 교체할 수 있습니다. 관리형 런처 업데이트는 관리자가 진행합니다. [Linux portable 설치](docs/reference/service-mode.md#linux-사용자-소유-portable-설치) · [portable 런처 업데이트](docs/reference/guide-03-launcher-usage.md#portable-런처-자체-업데이트)

신규 Linux PC는 설치 완료 안내에서 공개 등록 요청을 만들고 운영자 승인 뒤 같은 사내 프로필과 세션으로 등록을 마칩니다. 이미 받은 승인 프로필은 설치기에 `--enrollment-profile`로 지정합니다. [신규 PC 등록](docs/reference/intranet-auth.md#portable-pc-등록-마법사)

## 배포 흐름

```mermaid
flowchart TD
    subgraph publishing["접수와 게시"]
        direction LR
        upload["개발자<br/>ZIP·외부 JSON<br/>업로드"] --> intake["서버<br/>접수·자동 검사"]
        intake --> approve["운영자<br/>수동 승인 후 게시"]
    end
    subgraph rollout["권장판 배포"]
        direction LR
        verify["개발자<br/>승인판 검증"] --> promote["운영자<br/>권장 버전 승격"]
        promote --> install["사용자<br/>설치·업데이트"]
    end
    subgraph recall["회수 대응"]
        direction LR
        previous["운영자<br/>이전 버전 재승격"] --> notice["다음 조회<br/>권장 버전<br/>변경 안내"]
    end
    publishing --> rollout
    rollout -. 필요 시 .-> recall
```

승인과 승격을 따로 진행합니다. 이전 버전을 다시 권장해도 파일이나 실행 중인 앱은 자동으로 전환되지 않습니다.

## 역할별 빠른 시작

### 서버 관리자

프로젝트의 표시 이름과 이미지는 기존 배포 버전과 별도로 변경할 수 있습니다. [프로젝트 정보 변경 절차](docs/reference/distribution-workflow.md#버전과-별도로-프로젝트-이름이미지-바꾸기)

1. 승인된 RHEL 번들을 준비합니다. systemd 사용자 서비스를 선택하면 설치 전에 linger와 사용자 bus를 준비합니다.
2. `dt2prod`로 `./dt-setup.sh check`, `./dt-setup.sh install`을 실행합니다. `./dt-setup.sh admin-request`를 전달하면 root 담당자가 기존 nginx 설정을 적용합니다.
3. `./dt-setup.sh verify` 후 PC 공개키와 허용 정책을 등록합니다. [서버 설치와 관리자 인계](docs/reference/distribution-workflow.md#dt2prod-설치와-nginx-전환) · [PC 등록](docs/reference/intranet-auth.md)

운영 콘솔 13번과 `client list`로 등록 PC를 조회하고 `client set-address`, `client revoke`로 관리합니다. [등록 PC 조회·주소 변경·폐기](docs/reference/intranet-auth.md#등록-pc-조회주소-변경폐기)

Portable PC 한 대를 추가할 때는 런처와 사내 등록 프로필을 함께 전달합니다. PC에서 만든 공개 요청 파일 한 개를 운영 콘솔 14번으로 등록하면 PC에서 설정과 온라인 진단을 마칠 수 있습니다. [PC 등록 마법사](docs/reference/intranet-auth.md#portable-pc-등록-마법사)
4. 트랙별 공개 버전 수는 `usage`로 확인합니다. 운영자가 `release prune`을 미리 보고 확인한 뒤 보관합니다. 첫 보관 전에는 오프라인 백업을 만들고 검증합니다. [공개 릴리스 버전 정리](docs/reference/distribution-workflow.md#공개-릴리스-버전-정리)

트랙 상한과 보관 기간은 콘솔 11번 또는 `retention-policy`에서 기본값과 프로젝트별 값으로 설정합니다. [프로젝트별 버전 보관 정책](docs/reference/distribution-workflow.md#프로젝트별-버전-보관-정책)

배포 서명키는 `dt2prod`의 `key-backup`, `key-verify`, `key-restore`로 관리합니다. [암호화 백업과 유실 복구 절차](docs/reference/distribution-workflow.md#dt2prod-배포-서명키-백업과-복구)

`verify`, 서버 `usage`, 운영 콘솔 10번에서 디스크 경고를 확인할 수 있습니다. `usage`와 콘솔 10번은 프로젝트·트랙별 게시 분량도 표시합니다. [디스크 사용량과 경고](docs/reference/distribution-workflow.md#디스크-사용량과-경고)

Windows 개발 PC에서 먼저 연습하려면 [Windows 시험 배포 서버 실습](docs/guides/windows-test-server.md)을 따릅니다.

### 개발자

1. 회사 기본 경로는 FTP입니다. 개발자는 `prepare-package`에서 UE 빌드와 배포 갈래를 확인하고 ZIP과 외부 JSON을 전송합니다. 운영자는 `uedt-intake.sh <완료 폴더> --accept --no-promote` 또는 콘솔 12번에서 접수 결과를 확인하고 게시합니다. 같은 폴더나 FTP 업로드 ID로 이어서 명시 승격할 수 있습니다. [회사 FTP 반입](docs/reference/distribution-workflow.md#회사-ftp-반입과-접수)
2. 관리자가 허용한 개발자 PC는 `publish-package`로 서명 HTTP 업로드를 선택할 수 있습니다. 운영자는 접수 상태를 확인하고 `release accept` 또는 콘솔로 승인합니다. [선택형 서명 HTTP 업로드](docs/reference/distribution-workflow.md#선택형-서명-http-업로드)
3. 개발자 런처에서 허용된 정확한 버전을 검증합니다. 운영자가 콘솔에서 해당 버전을 권장판으로 승격합니다. [개발자·운영자 배포 단계](docs/reference/feature-workflow.md#b-새-버전마다-zip--승인된-배포)

### 사용자

1. 담당자가 제공한 런처를 설치하고 PC 등록을 마칩니다. Windows portable 등록 마법사는 등록 확인 후 바탕화면과 시작 메뉴에 DT Launcher 바로가기를 만듭니다. 생성 안내가 표시되면 지원 ID와 다음 조치를 확인합니다. [바로가기 생성과 시작 진단](docs/reference/guide-03-launcher-usage.md#윈도우-바로가기와-시작-진단)
2. 프로그램을 선택하고 화면에 표시된 **설치**, **업데이트** 또는 **실행** 버튼을 누릅니다.

알림 영역의 **새 버전 확인**으로 3D 프로그램의 추천 버전을 조회할 수 있습니다. PC 인증 안내가 표시되면 화면의 지원 ID와 함께 [등록 이름·키 확인 절차](docs/reference/intranet-auth.md#d-문제-해결키-교체)를 확인합니다.
3. 오류가 발생하면 **지원 정보 복사**를 눌러 담당자에게 전달합니다. [일반 사용자 안내](docs/reference/launcher-user-guide.md#일반-사용자-한-장-안내)

## 화면 예시

합성 프로젝트를 사용한 Windows 시험 화면입니다.

![일반 런처에서 두 시험 프로젝트의 설치 상태를 확인하는 화면](docs/images/launcher-projects.png)

![개발자 런처에서 시험 프로젝트와 배포 버전을 선택하는 화면](docs/images/launcher-developer.png)

## 문서 색인

| 하려는 일 | 문서 |
|---|---|
| 최초 준비부터 배포·실행·장애 대응까지 확인 | [단계별 기능 지도](docs/reference/feature-workflow.md) |
| RHEL 서버 설치·승인·승격·백업 운영 | [배포 서버 운영](docs/reference/distribution-workflow.md) |
| 사내 HTTP 인증과 PC 등록 | [요청 서명·초기 준비](docs/reference/intranet-auth.md) |
| 빌드·게시, 설정 또는 CLI 명령 조회 | [빌드·검증](docs/reference/feature-workflow.md#a1-실행-프로그램-만들기--개발-pc-저장소-루트) · [설정·CLI 레퍼런스](docs/reference/guide-03-launcher-usage.md) |
| 프로그램 설치·실행·복구 | [사용자 가이드](docs/reference/launcher-user-guide.md) |
| 화면의 이름·이미지·표시 설정 | [UI 커스터마이징](docs/reference/launcher-ui-customization.md) |
| 실행 중 변경 차단·수동 복구 | [실행 안전성](docs/reference/runtime-safety.md) |
| Agent·무인 점검·서비스 실행 설정 | [서비스 모드](docs/reference/service-mode.md) |
| MSI/RPM 제작과 회사 이관 | [설치본·운영 인수](docs/reference/commercial-deployment.md) |
| 개발용 Windows PC에서 로컬 ZIP 접수와 LAN 배포 시험 | [Windows 시험 배포 서버 실습](docs/guides/windows-test-server.md) · [WindowsLab 도구 레퍼런스](docs/reference/windows-lab/README.md) |
| 목표·진척·검증 근거 확인 | [프로젝트 목표](PROJECT_GOALS.md) · [개선 대장](IMPROVEMENTS.md) · [검증 이력](docs/reference/archive/README.md) |
| 문서 전체 탐색과 기여 규칙 확인 | [참고 문서 모음](docs/reference/README.md) · [개발 규칙](AGENTS.md) |
