# UE-DT Launcher

UE-DT Launcher는 Unreal Engine 디지털 트윈 패키지를 서버에서 검사·게시하고, 권한을 받은 Windows와 Linux PC에 설치·실행하는 배포 시스템입니다.

<a id="역할별-빠른-시작"></a>
<a id="서버-관리자"></a>
<a id="개발자"></a>
<a id="사용자"></a>

## 역할별 시작

| 내 역할 | 처음 할 일 | 평소 할 일 |
|---|---|---|
| Windows 사용자 | [런처 준비](docs/clients/windows.md) · [PC 등록](docs/enrollment.md) | [설치·업데이트·실행](docs/clients/windows.md#설치와-실행) · [지원 정보](docs/troubleshooting.md) |
| Linux 사용자·PC 관리자 | [Linux portable](docs/clients/linux.md) 또는 [관리형](docs/clients/managed.md) 선택 · [PC 등록](docs/enrollment.md) | [CLI 실행](docs/clients/linux.md#설치와-실행) · [Agent 관리](docs/clients/managed.md) |
| 배포 서버 운영자 | [서버 설치와 검증](docs/operations/server.md) | [접수·승격](docs/operations/release.md) · [유지보수](docs/operations/maintenance.md) |
| UE 패키지 배포 개발자 | [Shipping·Development 패키지 준비](docs/operations/release.md#패키지-준비) | [ZIP과 외부 JSON 제출](docs/operations/release.md) · [정확한 버전 검증](docs/clients/developer.md) |

## 배포 흐름

개발자 패키지 준비 → 서버 자동 검사 → 운영자 승인·게시 → 개발자 exact 검증 → 운영자 권장판 승격 → 사용자 설치·실행.

기본 반입 방식은 FTP 완료 폴더입니다. 별도로 인수한 SSH와 선택형 서명 HTTP도 같은 검사·승인·승격을 거칩니다. 권장판을 바꾸면 다음 조회에서 권한 있는 PC에 새 권장판이 표시됩니다. [단계별 시작 안내](docs/getting-started.md) · [릴리스 운영](docs/operations/release.md)

<a id="전체-구성"></a>

## 사용 환경

| 구성 | 현행 배포 방식 |
|---|---|
| Linux x64 배포 서버 | 권위 파일 저장소, nginx 앞단, `dt-setup` 번들 또는 별도 수동 배치 |
| Windows x64 | 일반·개발자 GUI, portable 또는 MSI 관리형 |
| Linux x64 | portable CLI 또는 RPM 관리형 |
| Unreal Engine 앱 | 개발자가 패키징한 프로젝트를 릴리스별로 설치 |

서버 번들의 `/dt`는 쓰기·실행 가능한 로컬 XFS여야 합니다. 일반 파일 권위 저장소의 파일시스템 조건은 배치별로 확인합니다. [서버 준비 조건](docs/operations/server.md#배치-방식과-파일시스템)

## 관리형과 portable

- 관리형은 PC 관리자가 Agent와 보호 설정을 배포합니다. Agent가 설치하고 런처가 사용자 세션에서 실행합니다. [관리형 설치](docs/clients/managed.md)
- Portable은 등록한 사용자 설정으로 로컬 설치와 실행을 처리합니다. [Windows](docs/clients/windows.md) · [Linux](docs/clients/linux.md)
- 새 실행 전에 현재 PC의 접근 허용, 서명과 대상 버전을 확인합니다. [PC 등록과 인증](docs/enrollment.md)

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

- [목표와 운영 승인 조건](PROJECT_GOALS.md) · [개선 대장](IMPROVEMENTS.md)
- [작업·검증 지침](AGENTS.md) · [검증 이력](docs/archive/README.md)
- [빌드·게시·검증](docs/development/build-test-release.md) · [Windows 시험 서버 실습](docs/development/windows-lab.md) · [서버 번들 제작](docs/operations/server.md#번들-제작)

<a id="문서-색인"></a>
<a id="화면-예시"></a>

## 문서 전체

[역할별 문서 색인](docs/README.md) · [프로젝트 표시 설정](docs/operations/project-appearance.md) · [참고 자료](docs/reference/README.md)

화면 예시는 각 절차에서 확인할 수 있습니다. [Windows 일반](docs/clients/windows.md#설치와-실행) · [Windows 개발자](docs/clients/developer.md#정확한-버전-검증)
