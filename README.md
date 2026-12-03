# UE-DT Launcher

UE-DT Launcher는 Unreal Engine 디지털 트윈 패키지를 서버에서 검사·게시하고, 권한을 받은 회사 Windows·Linux PC에서 설치·업데이트·실행·복구할 수 있도록 지원하는 배포 시스템입니다. 현장 적용은 실제 UE 패키지와 운영 계정으로 검증합니다.

| 실행 환경 | 런처 형태 | 받는 채널 | 안내 문서 |
|---|---|---|---|
| Linux 스트리밍 서버 | Linux x64 portable CLI 또는 RPM·systemd Agent | `prod/stable` 권장판 | [Linux portable](docs/clients/linux.md) · [관리형 서비스](docs/clients/managed.md#서비스-실행과-예약-점검) |
| Windows 스트리밍 서버 | Windows x64 CLI 또는 GUI, MSI Agent로 관리형 설치 | `prod/stable` 권장판 | [관리형 설치](docs/clients/managed.md) |
| Windows 고성능 클라이언트 PC | 일반 GUI, portable 또는 MSI 관리형 | `prod/stable` 권장판 | [Windows 일반 런처](docs/clients/windows.md) |
| 개발자 PC | Windows 개발자 GUI와 Windows·Linux 배포 CLI | 허용된 `stable`·`dev`·`beta`의 게시 버전, exact 선택 가능 | [개발자 검증](docs/clients/developer.md) · [패키지 배포](docs/operations/release.md) |

<a id="역할별-빠른-시작"></a>
<a id="서버-관리자"></a>
<a id="개발자"></a>
<a id="사용자"></a>

## 역할별 시작

| 내 역할 | 처음 할 일 | 평소 할 일 |
|---|---|---|
| Windows 사용자 | [런처 준비](docs/clients/windows.md) · [PC 등록](docs/enrollment.md) | [설치·업데이트·실행](docs/clients/windows.md#설치와-실행) · [지원 정보](docs/troubleshooting.md) |
| Linux 사용자·PC 관리자 | [Linux portable](docs/clients/linux.md) 또는 [관리형](docs/clients/managed.md) 선택 · [PC 등록](docs/enrollment.md) | [CLI 실행](docs/clients/linux.md#설치와-실행) · [Agent 관리](docs/clients/managed.md) |
| 배포 서버 운영자 | [서버 설치와 검증](docs/operations/server.md) | [회사 서버·런처 업데이트](docs/operations/company-update-guide.md) · [접수·승격](docs/operations/release.md) · [유지보수](docs/operations/maintenance.md) |
| UE 패키지 배포 개발자 | [Shipping·Development 패키지 준비](docs/operations/release.md#패키지-준비) | [ZIP과 외부 JSON 제출](docs/operations/release.md) · [정확한 버전 검증](docs/clients/developer.md) |

<a id="사용-환경"></a>

## 전체 구성

```mermaid
flowchart LR
    build["개발자 PC<br/>UE 패키지 준비"]
    subgraph server["Linux 배포 서버"]
        inbox["완료 폴더·incoming"]
        backend["DistributionServer<br/>내부 서비스"]
        store["파일 권위 저장소<br/>접수·릴리스·프로젝트 표시"]
        nginx["nginx<br/>클라이언트 접점"]
        inbox --> backend
        nginx --- backend --- store
    end
    build -->|"FTP 완료 폴더 또는 SSH"| inbox
    build -->|"선택형 서명 HTTP"| nginx
    nginx --> linux["Linux 스트리밍 서버"]
    nginx --> winStream["Windows 스트리밍 서버"]
    nginx --> desktop["Windows 고성능 클라이언트 PC"]
    nginx --> developer["개발자 PC<br/>정확한 버전 검증"]
```

허용된 PC가 nginx를 통해 서명된 Catalog와 파일을 받습니다. 번들의 `/dt`는 쓰기·실행 가능한 로컬 XFS가 필요하며 수동 배치는 별도 조건을 따릅니다. [서버 준비 조건](docs/operations/server.md#배치-방식과-파일시스템)

<a id="관리형과-portable"></a>

관리형은 Agent가 설치하고 런처가 사용자 세션에서 앱을 실행합니다. Portable은 등록한 사용자 설정으로 설치·실행합니다. 새 PC의 등록 마법사는 공개 요청 생성 → 운영자 등록 → PC의 등록 확인·진단 순서입니다. [관리형과 Agent](docs/clients/managed.md) · [PC 등록 마법사](docs/enrollment.md#portable-등록)

운영자는 앱 버전과 별도로 프로젝트 이름·대표 이미지·썸네일을 서버에서 변경할 수 있습니다. Windows 런처는 다음 목록 조회에서 새 정보를 표시합니다. [프로젝트 표시](docs/operations/project-appearance.md)

## 배포 흐름

```mermaid
flowchart TD
    prepare["개발자: ZIP·외부 release.json 준비<br/>Shipping 기본 prod/stable · Development 기본 dev/beta"]
    prepare -->|"기본"| ftp["FTP 완료 폴더"]
    prepare -->|"별도 인수"| ssh["SSH: incoming에 ZIP·JSON 반입"]
    prepare -->|"선택형"| http["서명 HTTP: 업로드 접수"]
    ftp --> ftpAccept["운영자: 완료 폴더 명시 접수<br/>콘솔 12 또는 접수 명령"]
    ftpAccept --> inspect["서버: 비공개 snapshot 자동 검사"]
    ssh --> inspect
    http --> inspect
    inspect -->|"승인 대기"| approve["운영자: 명시 승인·게시"]
    approve --> verify["개발자: 게시된 exact 버전 설치·실행 검증"]
    verify --> promote["운영자: 권장판 별도 승격"]
    promote --> install["사용자: 추천 조회 후 설치·업데이트·실행"]
```

이전 게시판을 재승격하면 다음 조회에 새 권장판이 표시됩니다. 이미 실행 중인 앱은 계속 실행되며 사용자 동작으로 변경합니다. [A~D 단계별 안내](docs/getting-started.md) · [릴리스 승인과 승격](docs/operations/release.md)

Windows 알림 영역의 **새 버전 확인**은 프로그램 권장판과 설치 상태를 조회합니다. 업데이트 권한이 있는 Windows portable GUI와 Linux portable CLI는 새 런처를 미리 준비하고 다음 시작 때 확인해 적용합니다. [Windows 알림 영역](docs/clients/windows.md#알림-영역) · [Windows 자체 업데이트](docs/clients/windows.md#런처-업데이트) · [Linux 자체 업데이트](docs/clients/linux.md#런처-업데이트)

## 화면 예시

합성 시험 프로젝트를 사용한 Windows 캡처입니다.

**일반 런처**에서 권한 있는 프로그램과 설치 상태를 확인합니다. 이 PNG의 기준 커밋은 `18e03a4`입니다. [Windows 일반](docs/clients/windows.md#설치와-실행)

![일반 런처에서 합성 프로젝트 목록과 설치 상태를 확인하는 화면](docs/images/launcher-projects.png)

**개발자 런처**에서는 허용된 버전과 현재 선택의 설치 상태를 확인합니다. 이 PNG의 기준 커밋은 `f55f31c`입니다. [개발자 exact 검증](docs/clients/developer.md#정확한-버전-검증)

![개발자 런처에서 합성 프로젝트와 배포 버전 목록을 확인하는 화면](docs/images/launcher-developer.png)

## 문제 해결

Windows 런처에서 **지원 정보 복사**로 지원 ID와 발생 시각을 담당자에게 전달하세요. 설치·실행·인증 오류별 확인 순서와 Linux 진단 명령은 [문제 해결](docs/troubleshooting.md)에 있습니다.

## 개발·검증과 운영 인수

소스 재현 및 CI의 빌드 타깃은 .NET 8입니다. Microsoft 지원은 2026년 11월 10일에 종료됐습니다. 운영 인수에는 해당 배포 환경과 실제 UE 패키지의 검증이 필요합니다. [Microsoft 지원 정책](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core) · [운영 인수](docs/operations/operational-acceptance.md)

저장소 루트에서 기본 빌드와 테스트를 실행합니다.

```text
dotnet restore UeDtLauncher.sln
dotnet build UeDtLauncher.sln -c Release --no-restore
dotnet test UeDtLauncher.sln -c Release --no-build
```

- [회사 로컬 빌드와 소스 이관](docs/development/company-release.md) · [도구 색인](tools/README.md)
- [작업·검증 지침](AGENTS.md) · [검증 이력](docs/archive/README.md)
- [빌드·게시·검증](docs/development/build-test-release.md) · [Windows 시험 서버 실습](docs/development/windows-lab.md) · [서버 번들 제작](docs/operations/server.md#번들-제작)

<a id="문서-색인"></a>

## 문서 전체

[역할별 문서 색인](docs/README.md) · [프로젝트 표시 설정](docs/operations/project-appearance.md) · [참고 자료](docs/reference/README.md)
