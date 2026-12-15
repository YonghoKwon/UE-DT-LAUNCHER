# UE-DT Launcher

Unreal Engine으로 만든 디지털 트윈 앱을 사내 배포 서버에서 Windows와 Linux PC에 설치하고 업데이트하는 도구입니다.

## 업무 시작

| 담당 | 여기서 시작 |
|---|---|
| Windows 사용자 | [일반 PC 설치·등록·실행](docs/clients/windows.md) |
| Linux 담당자 | [Linux 설치·등록·실행](docs/clients/linux.md) |
| 배포 서버 운영자 | [서버 설치·배포·복구](docs/operations/server.md) |
| UE 패키지 개발자 | [앱 패키지 준비·반입·검증](docs/operations/release.md) |
| 런처 개발자·이관 담당자 | [빌드·시험·릴리스·소스 이관](docs/development/build-test-release.md) |

## 화면 예시

Windows 등록 화면입니다. 합성 프로젝트와 시험용 주소를 사용했습니다.

<img width="300" src="docs/images/windows-enrollment.png" alt="Windows 등록 화면에 PC 이름과 공개 요청 파일 만들기 버튼이 표시된 모습">

## 구성과 배포 흐름

배포 서버는 앱 파일, PC별 접근 권한, 권장 버전을 관리합니다. 등록한 런처는 요청에 서명하고 서버 목록의 서명과 내려받은 파일을 확인합니다.

<picture>
  <source media="(max-width: 560px) and (prefers-color-scheme: dark)" srcset="docs/diagrams/overview-phone-dark.png">
  <source media="(max-width: 560px)" srcset="docs/diagrams/overview-phone.png">
  <source media="(prefers-color-scheme: dark)" srcset="docs/diagrams/overview-dark.png">
  <img width="900" src="docs/diagrams/overview-light.png" alt="개발자 PC, 배포 서버와 등록 PC의 권한·서명 연결">
</picture>

개발자는 `pack`으로 만든 ZIP과 `.release.json`을 FTP에 올립니다. 운영자는 `uedt-server app add`로 게시하고 검증 PC에서 설치·실행을 확인한 뒤 `app promote --select`로 권장판을 지정합니다. `app status`에서 권장판을 확인합니다.

<picture>
  <source media="(max-width: 560px) and (prefers-color-scheme: dark)" srcset="docs/diagrams/deploy-phone-dark.png">
  <source media="(max-width: 560px)" srcset="docs/diagrams/deploy-phone.png">
  <source media="(prefers-color-scheme: dark)" srcset="docs/diagrams/deploy-dark.png">
  <img width="900" src="docs/diagrams/deploy-light.png" alt="패키지 준비, 서버 반입·검사, 게시, 개발자 검증, 승격과 사용자 설치">
</picture>

## 자주 쓰는 명령

| 실행 위치 | 명령 | 하는 일 |
|---|---|---|
| 배포 서버 · 사용자 systemd | `uedt-server status` | 서버·런처 권장판·등록 PC·용량 조회 |
| 배포 서버 · 사용자 systemd | `uedt-server check` | 준비한 파일과 설정 사전 확인 |
| 배포 서버 · 운영 계정 | `uedt-server update --code <코드>` | 승인된 서버와 런처 권장판 반영 |
| Linux PC · 등록 계정 | `uedt-linux update` | 런처 적용과 온라인 점검 |
| Linux PC · 등록 계정 | `uedt-linux status` | 현재 런처와 온라인 연결 조회 |
| Linux PC · 등록 계정 | `uedt-linux disk status` | 설치된 앱의 위치·버전·용량 조회 |
| Linux PC · 등록 계정 | `uedt-linux run` | 필요한 앱 설치·업데이트 후 실행 |

`uedt-server -help`와 `uedt-linux -help`는 자주 쓰는 명령과 전체 목록을 표시합니다. 실행 전에 `uedt-server help update` 또는 `uedt-linux help update`로 변경 범위, 옵션과 정상 완료 출력을 확인하세요.

공개 릴리스의 가이드에서 회사 값을 채워 변환합니다. 기존 장비는 1장 → 3장 → 5장, 신규 설치는 장비별로 2장·4장·6장을 사용합니다. [회사 값 변환과 가이드 목차](docs/operations/company-update-guide.md) · [명령 참조](docs/reference/cli.md)

## 지원 환경과 버전

- Windows x64는 일반·개발자 portable 런처를 제공합니다. MSI나 RPM으로 설치하는 PC는 [관리형 안내](docs/clients/managed.md)를 사용합니다.
- Linux x86-64 배포 서버 번들은 RHEL 8.4 계열, 로컬 XFS, nginx 환경을 대상으로 합니다. Linux portable은 glibc 2.28 이상과 로컬 사용자 소유 폴더가 필요합니다.
- 이 문서는 **1.2.4** 기준입니다. 게시 자산은 [GitHub Releases](https://github.com/YonghoKwon/UE-DT-LAUNCHER/releases)에서 확인하세요. [변경 내역](docs/changelog.md) · [운영 인수](docs/operations/operational-acceptance.md)

[전체 문서](docs/README.md) · [문제 해결](docs/troubleshooting.md) · [용어](docs/reference/glossary.md)
