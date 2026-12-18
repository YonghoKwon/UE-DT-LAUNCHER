<p align="center"><img src="docs/images/launcher-icon.png" width="76" height="76" alt=""></p>
<h1 align="center">UE-DT Launcher</h1>
<p align="center"><strong>Unreal Engine 디지털 트윈 앱을 사내에서 배포하고 실행합니다.</strong></p>
<p align="center"><code>1.3.0 준비 중</code> · <code>Windows x64</code> · <code>Linux x86-64</code></p>
<p align="center"><img width="800" src="docs/images/windows-my-apps.png" alt="Windows 런처의 내 프로그램 화면. 프로그램 카드에 업데이트 가능 여부, 설치 용량, 업데이트와 실행 버튼이 표시됩니다."></p>
<p align="center">내 프로그램에서 설치 상태와 용량을 보고 업데이트하거나 실행합니다.</p>

## 내 역할에서 시작하기

<table width="100%">
  <thead>
    <tr>
      <th width="25%">내 역할</th>
      <th width="50%">이런 일을 할 때</th>
      <th width="25%">바로가기</th>
    </tr>
  </thead>
  <tbody>
    <tr><td>Windows 사용자</td><td>PC 등록과 앱 설치·실행</td><td><a href="docs/clients/windows.md">Windows 시작</a></td></tr>
    <tr><td>Linux 담당자</td><td>런처 설치와 스트리밍 앱 운영</td><td><a href="docs/clients/linux.md">Linux 시작</a></td></tr>
    <tr><td>서버 운영자</td><td>서버 준비, 앱 게시와 권장판 지정</td><td><a href="docs/operations/server.md">서버 운영</a></td></tr>
    <tr><td>UE 앱 개발자</td><td>UE 빌드 패키지 제작과 배포 검증</td><td><a href="docs/operations/release.md">패키지 배포</a></td></tr>
    <tr><td>런처 개발자</td><td>런처 빌드, 시험과 소스 이관</td><td><a href="docs/development/build-test-release.md">개발과 이관</a></td></tr>
  </tbody>
</table>

## 배포를 시작하는 순서

| 단계 | 담당자 | 결과 |
| --- | --- | --- |
| 환경 준비 | 서버 운영자 | 권위 저장소와 nginx를 구성하고 앱·런처의 첫 권장판을 준비합니다. |
| 3D 앱 게시 | UE 앱 개발자와 운영자 | 승인한 패키지를 게시하고 검증한 버전을 권장판으로 지정합니다. |
| 신규 PC 등록 | PC 사용자와 운영자 | 공개 요청의 PC·주소·프로젝트 권한을 승인하고 배포 목록을 확인합니다. |
| PC에 설치 | PC 사용자 | Windows에서 설치·업데이트하거나 Linux에서 내려받고 위치를 확인합니다. |
| 운영 확인 | 해당 장비 담당자 | 활성 버전과 로그 경로를 기록하고 실패한 장비에서 복구합니다. |

## 구성과 배포 흐름

개발 PC의 ZIP과 배포 정보는 FTP 반입 폴더를 거쳐 Linux 패키징 배포 서버에 들어갑니다. 운영자가 게시하고 권장판을 지정하면 서버가 등록 PC에 권한이 있는 목록과 파일을 제공합니다.

<picture>
  <source media="(max-width: 560px) and (prefers-color-scheme: dark)" srcset="docs/diagrams/overview-phone-dark.png">
  <source media="(max-width: 560px)" srcset="docs/diagrams/overview-phone.png">
  <source media="(prefers-color-scheme: dark)" srcset="docs/diagrams/overview-dark.png">
  <img width="900" src="docs/diagrams/overview-light.png" alt="개발 PC의 ZIP과 배포 정보가 FTP 반입 폴더를 거쳐 서버에서 검사되고 게시됩니다. Windows와 Linux 런처의 서명 요청을 서버가 확인하고 권한에 맞는 목록과 파일을 보냅니다.">
</picture>

[구성도와 그림 원본](docs/diagrams/README.md)

### PC 등록

운영자가 발급한 프로필로 등록 계정에서 공개 요청을 만듭니다. 운영자가 PC 이름·키 지문·허용 주소·트랙을 대조해 승인하면 같은 계정의 런처가 온라인으로 등록을 마칩니다.

<picture>
  <source media="(max-width: 560px) and (prefers-color-scheme: dark)" srcset="docs/diagrams/enrollment-phone-dark.png">
  <source media="(max-width: 560px)" srcset="docs/diagrams/enrollment-phone.png">
  <source media="(prefers-color-scheme: dark)" srcset="docs/diagrams/enrollment-dark.png">
  <img width="900" src="docs/diagrams/enrollment-light.png" alt="사용자가 등록 프로필을 고릅니다. 접속 주소 확인에 성공하면 런처가 서버의 주소 증명을 공개 요청에 담습니다. 주소 확인이 안 되면 운영자가 PC의 IP를 확인합니다. 운영자가 공개 요청의 프로젝트·채널 권한을 승인한 뒤, 사용자가 등록을 확인하면 런처가 서명한 요청으로 첫 배포 목록을 받습니다.">
</picture>

[Windows 런처 클라이언트 등록](docs/clients/windows.md#등록과-승인-순서) · [Linux 런처 클라이언트 등록](docs/clients/linux.md#설치와-실행) · [운영자 승인](docs/operations/server.md#등록-프로필과-pc-관리)

## 3D 앱이 사용자 PC에 닿기까지

등록된 검증 PC가 있으면 게시한 정확한 버전을 먼저 시험합니다. 새 서버의 첫 일반 PC나 권장판이 필요한 일반 등록은 앱 권장판을 먼저 지정한 뒤 확인합니다. 개발용 트랙은 해당 트랙의 검증 PC를 준비해 정확한 버전을 먼저 시험합니다. Linux 가동계에서는 내려받고 위치를 확인한 뒤 실행을 승인받습니다.

<picture>
  <source media="(max-width: 560px) and (prefers-color-scheme: dark)" srcset="docs/diagrams/deploy-phone-dark.png">
  <source media="(max-width: 560px)" srcset="docs/diagrams/deploy-phone.png">
  <source media="(prefers-color-scheme: dark)" srcset="docs/diagrams/deploy-dark.png">
  <img width="900" src="docs/diagrams/deploy-light.png" alt="1. 개발자가 파일을 끌어다 놓아 패키지 생성. 2. FTP 전송. 3. 운영자가 app add로 게시. 4. 개발자가 해당 버전 실행 확인. 5. 운영자가 app promote로 승격. 6. 사용자가 PC에서 업데이트.">
</picture>

[패키지 준비부터 검증과 승격까지](docs/operations/release.md)

## 회사 로컬 빌드와 반영

회사 Windows 개발 PC에서 승인된 GitHub 소스 ZIP을 풀고 `Build-Company.cmd`를 실행합니다. 빌드가 끝나면 결과 폴더에서 회사용 가이드와 장비별 파일을 확인합니다.

<picture>
  <source media="(max-width: 560px) and (prefers-color-scheme: dark)" srcset="docs/diagrams/company-build-phone-dark.png">
  <source media="(max-width: 560px)" srcset="docs/diagrams/company-build-phone.png">
  <source media="(prefers-color-scheme: dark)" srcset="docs/diagrams/company-build-dark.png">
  <img width="900" src="docs/diagrams/company-build-light.png" alt="개발 PC에서 승인된 소스 ZIP을 풀고 Build-Company.cmd를 실행합니다. 필요한 도구 준비를 승인하고 묻는 값을 입력합니다. 빌드가 끝나면 열린 결과 폴더에서 회사용 가이드와 파일을 확인합니다.">
</picture>

[개발 PC 첫 빌드](docs/operations/company-build.md) · [서버와 런처 반영](docs/operations/company-update-guide.md)

## 화면으로 보기

아래 화면과 상단 대표 화면은 Windows portable 런처의 예시입니다. 프로젝트, 경로, 업데이트 실패와 지원 ID에는 가상 데이터를 사용했습니다.

### 프로젝트 설치 위치

프로젝트 상세에서 설치 버전·위치·용량을 확인하고 **폴더 열기**, 개별 **삭제**, **모두 삭제**를 선택할 수 있습니다.

<img width="800" src="docs/images/windows-project-storage.png" alt="프로젝트 상세에 총 용량과 모두 삭제 버튼이 표시되고, 설치 위치마다 폴더 열기, 경로 복사, 삭제 버튼이 있는 화면">

<details>
<summary>삭제 확인 화면</summary>
<p>삭제할 용량과 남길 파일을 확인합니다. 앱이 만든 파일과 직접 추가한 파일도 지우려면 해당 옵션을 선택합니다.</p>
<p><img width="800" src="docs/images/windows-app-removal.png" alt="모두 삭제 확인 창에 비워질 용량과 남는 항목, 이전 버전 보관 경고, 자세히와 모두 삭제 버튼이 표시됩니다."></p>
</details>

### 런처 업데이트 복구

새 런처가 시작되지 않으면 이전 정상판으로 열고, Windows에서는 복구할 수 있는 업데이트를 다시 적용할 수 있습니다.

Windows 1.2.3~1.3.0에서 1.3.1로 처음 올릴 때는 **런처 업데이트 준비됨**이 표시되면 **완전 종료**한 뒤 같은 바로가기로 다시 엽니다. **업데이트 확인**에서 버전과 연결을 확인합니다.

1.3.1이 실행 중인 PC의 다음 갱신부터는 **런처 새 버전 검증 중**이 끝난 뒤 **런처 업데이트 준비됨**에서 **다시 시작해서 업데이트**를 누릅니다. **3D 앱을 닫으면 업데이트할 수 있습니다** 또는 **3D 앱 설치 또는 업데이트가 끝나면 다시 시작할 수 있습니다**가 나오면 표시된 작업을 마친 뒤 누릅니다. 자동 적용을 켜고 창을 닫아 두면 앱과 작업이 없는 때에 알림 영역에서 갱신합니다. 갱신 뒤 **런처 업데이트 완료**와 온라인 확인 결과를 봅니다.

<picture>
  <source media="(max-width: 560px) and (prefers-color-scheme: dark)" srcset="docs/diagrams/launcher-update-phone-dark.png">
  <source media="(max-width: 560px)" srcset="docs/diagrams/launcher-update-phone.png">
  <source media="(prefers-color-scheme: dark)" srcset="docs/diagrams/launcher-update-dark.png">
  <img width="900" src="docs/diagrams/launcher-update-light.png" alt="새 런처 버전의 서명과 해시를 확인해 별도로 준비합니다. 첫 시작이 정상이라면 새 버전으로 전환합니다. 실패하면 이전 정상판으로 열립니다. Windows에서 복구할 수 있으면 사용자가 업데이트 전으로 되돌린 뒤 다시 적용하고, 후보를 확인한 후 새 버전의 첫 시작으로 돌아갑니다.">
</picture>

[업데이트 실패 후 확인](docs/clients/windows-support.md#업데이트-실패-후-확인)

<img width="640" src="docs/images/windows-update-recovery.png" alt="업데이트 확인에서 복구 지원 ID 하나와 복사 버튼, 업데이트 전으로 되돌리기 버튼이 표시됩니다.">

<details>
<summary>다시 적용 화면</summary>
<p><img width="640" src="docs/images/windows-update-reapply.png" alt="이전 정상판에서 복구할 버전을 다시 적용하는 안내와 다시 적용 버튼이 표시됩니다."></p>
</details>

### 짧은 설치 폴더

경로가 너무 길면 런처가 짧은 설치 폴더와 필요한 공간을 보여 줍니다.

<img width="640" src="docs/images/windows-short-install.png" alt="짧은 설치 폴더 선택 창에 추천 폴더와 다른 폴더 고르기, 이 폴더로 설치 버튼이 표시됩니다.">

<a id="배포-서버-반영과-되돌리기"></a>

## Linux 패키징 배포 서버 반영과 되돌리기

<a id="배포-서버--운영-계정"></a>

### 서버 운영 계정

| 명령 | 하는 일 |
| --- | --- |
| `uedt-server status` | 서버·등록 PC·권장판·용량 확인 |
| `uedt-server app add` | FTP에서 접수하고 게시 |
| `uedt-server app promote --select` | 검증한 버전을 권장판으로 지정 |

운영자는 파일을 점검하고 전환을 승인합니다. 실패하면 로그와 현재판을 확인하고 운영 책임자가 승인한 범위에 맞게 서버와 OS별 권장판을 되돌립니다.

<picture>
  <source media="(max-width: 560px) and (prefers-color-scheme: dark)" srcset="docs/diagrams/server-update-phone-dark.png">
  <source media="(max-width: 560px)" srcset="docs/diagrams/server-update-phone.png">
  <source media="(prefers-color-scheme: dark)" srcset="docs/diagrams/server-update-dark.png">
  <img width="900" src="docs/diagrams/server-update-light.png" alt="운영자가 파일 6개를 같은 폴더에 올리고 승인 코드로 반영 전에 검사합니다. 반영과 키 백업을 승인하면 서버가 전환하고 현재판과 직전판을 확인합니다. 중단 시 같은 명령으로 재개하며 문제가 있으면 직전 서버 버전으로 되돌립니다.">
</picture>

[서버 업데이트와 원복 안내](docs/operations/server.md#업데이트와-원복)

<a id="linux-pc--등록-계정"></a>

### Linux 런처 클라이언트의 등록 계정

| 명령 | 하는 일 |
| --- | --- |
| `uedt-linux status` | 런처 버전과 서버 연결 확인 |
| `uedt-linux disk status` | 앱 버전·위치·용량 확인 |
| `uedt-linux run --no-launch` | 앱을 설치하거나 갱신하고 실행을 건너뜀 |
| `uedt-linux location show` | 설치된 앱 위치 확인 |
| `uedt-linux run` | 승인된 앱 설치·갱신 및 실행 |

### 개발 PC · 런처를 푼 폴더

| 실행 위치 | 패키지 만들기 |
| --- | --- |
| Windows PowerShell | `.\UeDtLauncher.exe pack '.\Demo Windows.zip' \| Out-Host` |
| Linux 터미널 | `./UeDtLauncher pack './Demo Linux.zip'` |

옵션은 `uedt-server -help`, `uedt-linux -help`와 [명령 참조](docs/reference/cli.md)에서 확인할 수 있습니다.

## 안전하게 배포되는 이유

Linux 패키징 배포 서버는 PC의 서명과 권한을 확인하고, 런처는 배포 정보와 파일을 검증해 설치합니다.

<picture>
  <source media="(max-width: 560px) and (prefers-color-scheme: dark)" srcset="docs/diagrams/delivery-checks-phone-dark.png">
  <source media="(max-width: 560px)" srcset="docs/diagrams/delivery-checks-phone.png">
  <source media="(prefers-color-scheme: dark)" srcset="docs/diagrams/delivery-checks-dark.png">
  <img width="900" src="docs/diagrams/delivery-checks-light.png" alt="서버가 요청 서명과 PC 권한을 확인합니다. 런처가 목록과 배포 정보의 서명, 받은 파일의 SHA-256을 확인합니다. 서명이 잘못되거나 권한이 없거나 해시가 다르면 다음 단계로 넘어가지 않습니다. 검증한 파일을 설치에 사용합니다.">
</picture>

[요청 인증과 배포 파일 검증](docs/reference/security.md)

## 지원 환경과 문서

| 대상 | 지원 환경 |
| --- | --- |
| Windows 런처 클라이언트 | x64 일반·개발자 portable. MSI 배치는 [관리형 PC 안내](docs/clients/managed.md)를 참고하세요. |
| Linux 런처 클라이언트 | x86-64, glibc 2.28 이상, 사용자 소유 로컬 폴더. RPM은 [관리형 PC 안내](docs/clients/managed.md)를 참고하세요. |
| Linux 패키징 배포 서버 | RHEL 8.4 계열 x86-64, 로컬 XFS, nginx, 사용자 systemd 환경. |

| 필요한 자료 | 문서 |
| --- | --- |
| 설치본과 회사 반영 | [릴리스 다운로드](https://github.com/YonghoKwon/UE-DT-LAUNCHER/releases) · [회사 반영 안내](docs/operations/company-update-guide.md) |
| 설정과 운영 | [문서 지도](docs/README.md) · [운영 인수](docs/operations/operational-acceptance.md) · [설정 참조](docs/reference/configuration.md) · [변경 내역](docs/changelog.md) |
| 오류와 복구 | [증상별 문제 해결](docs/troubleshooting.md) · [Windows 지원](docs/clients/windows-support.md) |
| 라이선스와 고지 | [Archify 라이선스](docs/diagrams/ARCHIFY-LICENSE.txt) · [그림과 글꼴의 제3자 고지](docs/diagrams/NOTICE.md) |
