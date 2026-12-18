# 개발 PC에서 회사 빌드 만들기

회사 Windows x64 개발 PC에서 1.3.1을 처음 빌드할 때 사용합니다. 승인된 소스 커밋과 빌드 버전, 아래 회사 값 네 개를 준비하세요.

| 순서 | 개발 PC에서 할 일 | 자동으로 하는 일 |
|---|---|---|
| 1. 소스 받기 | GitHub에서 승인된 커밋의 파일 목록을 열고 **Code → Download ZIP**을 선택합니다. ZIP을 쓰기 가능한 폴더에 풉니다. | 빌드할 때 ZIP의 커밋 기록을 읽고 실제 빌드 입력의 SHA-256을 계산합니다. ZIP으로 작업하면 Git 설치가 필요 없습니다. |
| 2. 빌드 시작 | 압축을 푼 최상위 폴더에서 `Build-Company.cmd`를 더블클릭합니다. `이 도구를 내려받아 준비할까요? [y/N]`가 나오면 표시된 다운로드 원본과 위치를 확인하고 `y`를 입력합니다. | 설치된 x64 Python과 .NET SDK를 찾습니다. 빠진 도구는 승인 뒤 사용자 폴더에 내려받아 해시를 확인합니다. NuGet과 SBOM 도구도 복원합니다. |
| 3. 값 입력 | `빌드 버전 [1.3.1]`에서 Enter를 누릅니다. `새 출력 폴더`도 Enter로 기본 위치를 사용하거나 압축을 푼 폴더 밖에 아직 없는 경로를 입력합니다. 아래 회사 값을 입력합니다. | 저장한 회사 값이 있으면 비어 있는 항목만 묻습니다. 입력을 검증한 뒤 `%LOCALAPPDATA%\UE-DT-Launcher\CompanyRollout\site-values.json`에 저장하고 빌드합니다. |
| 4. 결과 열기 | 창의 마지막 결과 줄 `파일 용도 안내 · <출력 폴더>\READ-ME.txt`를 확인합니다. 열린 폴더에서 `READ-ME.txt`와 회사용 가이드를 확인합니다. | 빌드가 성공하면 결과 폴더를 탐색기로 엽니다. |

| 입력 순서 | 창에 표시되는 이름 | 예시 | 사용할 값 |
|---|---|---|---|
| 1 | `서버 계정` | `demo-server-user` | Linux 패키징 배포 서버의 일반 운영 계정 |
| 2 | `서버 주소` | `updates.example.test` | 서버의 호스트 이름 또는 IPv4 주소 |
| 3 | `서버 포트` | `80` | 공개 HTTP 포트는 `80`만 입력할 수 있습니다. 서버 내부 포트는 `18500`입니다. |
| 4 | `서명 키 이름` | `demo-signing-id` | 승인된 공개 키 식별자 |

## 결과 파일을 쓰는 곳

한 번에 만든 가이드와 파일을 함께 사용하세요. 승인된 사내 경로로 전달합니다.

| 결과 폴더의 파일 | 쓰는 곳 |
|---|---|
| `COMPANY-UPDATE-<버전>.md` · `READ-ME.txt` | 각 장비 담당자가 반영 순서와 파일 용도를 확인합니다. |
| `server-upload/ue-dt-server-rhel84.tar.gz` · `server-upload/ue-dt-server-rhel84.tar.gz.sha256` | Linux 패키징 배포 서버에 전달할 서버 번들과 해시입니다. |
| `server-upload/ue-dt-launcher-<버전>-linux-x64.zip` · `server-upload/ue-dt-launcher-<버전>-linux-x64.release.json` | 같은 서버에 전달할 Linux 런처 권장판 ZIP과 배포 정보입니다. |
| `server-upload/ue-dt-launcher-<버전>-windows-x64.zip` · `server-upload/ue-dt-launcher-<버전>-windows-x64.release.json` | 같은 서버에 전달할 Windows 런처 권장판 ZIP과 배포 정보입니다. |
| `install/launcher-linux-x64.zip` · `install/launcher-linux-x64.zip.sha256` | Linux 런처 클라이언트의 첫 설치에 사용합니다. |
| `install/launcher-win-x64.zip` · `install/launcher-win-x64.zip.sha256` · `install/prepare-launcher-folder.ps1` | Windows 런처 클라이언트의 첫 설치에 사용합니다. |
| `install/launcher-win-x64-developer.zip` · `install/launcher-win-x64-developer.zip.sha256` | Windows 개발 PC에서 개발자 에디션을 설치할 때 사용합니다. |
| `install/BUILD-INFO.json` · `install/*.spdx.json` | 빌드 출처와 구성품을 확인합니다. |
| `SHA256SUMS.txt` | 전달받은 파일의 SHA-256을 대조합니다. |

## 진행이 멈추면

| 화면이나 증상 | 개발 PC에서 할 일 |
|---|---|
| `빌드 불가 · 먼저 Python을 준비하세요.` | 앞의 `Python · 없음`과 `제외` 행을 확인합니다. 승인된 자동 준비를 쓰거나 IT 담당자에게 사용자용 Python 3.10 이상 x64를 요청한 뒤 다시 실행합니다. |
| SDK 다운로드가 막힘 | IT 담당자에게 승인된 .NET SDK 8.0.428 x64 ZIP 반입을 요청합니다. [오프라인 준비 절차](../development/company-release.md#인터넷이-없는-회사-pc-준비)를 따릅니다. |
| `빌드 불가 · NuGet 복원과 SBOM 도구 준비 결과를 확인하세요.` | IT 담당자와 승인된 NuGet 원본의 연결, 인증·신뢰 CA 및 누락 패키지를 확인합니다. 인터넷 연결 없이 빌드하려면 오프라인 묶음을 준비합니다. |
| 결과 폴더가 열리지 않음 | 마지막 결과 줄에서 `READ-ME.txt` 바로 앞의 경로를 탐색기에 붙여 넣습니다. 기본 위치는 `%LOCALAPPDATA%\UE-DT-Launcher\CompanyBuild\release-<버전>-<시각>`입니다. |

[서버와 런처 반영 순서](company-update-guide.md) · [공개 릴리스 후보와 소스 이관](../development/company-release.md)
