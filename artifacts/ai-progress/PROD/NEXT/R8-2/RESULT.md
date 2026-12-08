# R8-2 반영 진입점과 릴리스 가이드

2026-12-08 · 출발 기준 `origin/main` `013d1607cc72b76599ab8a4eab77069f7dc2ae40` · [PR #129](https://github.com/YonghoKwon/UE-DT-LAUNCHER/pull/129)

## 변경과 자체 검토

- 서버는 JSON 파일에서 운영 계정, 승인 SHA, 직전 설정과 버전을 확인합니다. 사전 확인은 읽기 전용 검사를 수행합니다. 반영은 기존의 미리보기, 대화형 승인, 키 백업·확인과 저널을 사용합니다. 결과 확인은 활성 게시본, 실행 중 서비스, 권장판과 권한을 다시 대조합니다.
- Linux는 설치된 기본 런처로 `run --no-launch`를 두 번 실행합니다. 검증 ZIP의 일반용 런처로 활성 슬롯의 확인 기록·서명·해시·버전·커밋과 온라인 진단을 검사합니다. Windows PowerShell 5.1도 같은 검사 경로를 사용합니다.
- 공개 `UPDATE-GUIDE-<버전>.md`는 최종 자산과 SPDX 생성 뒤 렌더합니다. 회사 입력은 저장소 밖에서 받고 `COMPANY-UPDATE-<버전>.md`와 장비별 JSON을 별도 폴더에 저장합니다. 기존 회사 가이드의 FTP·서버 반영·Linux·Windows PC1→PC2·현장 확인·로그 정리·원복 순서를 유지했습니다. 서버·Linux에 필요한 값 파일을 각각 생성합니다. Windows 인수에는 UTF-8 Base64 문자열을 사용해 스마트 따옴표와 공백을 PowerShell의 문자열 데이터로 전달합니다.
- 경로 비교·링크 검토는 서버의 열린 상위 폴더와 승인 번들 사본, Linux 파일 소유권과 신원, Windows의 재분석 지점과 읽기 공유, 렌더러의 정규 경로와 고정 자산 인벤토리에 적용했습니다.
- 경합·실패 검토는 서버 홈 잠금과 설치 저널, portable 업데이트 잠금과 활성 상태 재조회, 단계별 네이티브 종료 코드, 최종 이동 직전 검증에 적용했습니다.
- 권한·비밀 검토는 passwd와 Windows 사용자 계정, 0700/0600·Windows 전용 ACL, 터미널 전용 키 암호 입력, 필드명 오류와 등록 폐기 명령 없는 가이드에 적용했습니다. 회사 서버·실제 UE·Release 작업은 수행하지 않았습니다.

## 게이트

| 검증 | 결과 | 근거 |
|---|---|---|
| Linux 전체 빌드·테스트 | PASS | 후보 `17c9c545c290df37a41f5bf2fa85a33c5e8c58cd`, .NET SDK 8.0.428, Docker ext4 비root. restore, Release build 0 경고·0 오류; 2,359 통과·Windows 전용 1 스킵 |
| Rocky 8.4 서버 | PASS | Python 3.6.8, glibc 2.28, loop-backed XFS. cron 후보 `17c9c545`, systemd 후보 `858a432`. `test-dt-setup.sh`의 root·접근 불가 cwd·cron 설치·갱신·원복. `test-dt-setup-systemd.sh` + `test-update-site.py`의 빈 값과 잘못된 HOME·SHA·직전 설정 차단, 오래된 등록 행, 값 파일만으로 preflight → apply → verify → rollback |
| Rocky 8.4 Linux | PASS | `858a432fb26551357e87cbe5e5e3a8b95d3817db` 게시본으로 `test-launcher-self-update.py --company-portable --site-zip`, 1.1.4 `e717499` 및 `status` 미지원 1.1.3 `8947588`에서 `OK active=1.1.6 doctor=ok`. 최초 rc=1에서 두 번째 호출 생략, 두 번째 rc=47, 활성 없음 rc=5, 진단 장애 rc=6 |
| 문서·가이드 재검증 | PASS | `python tools/check-documentation.py`, `python tools/test-markdown-anchors.py`, `python tools/test-ci-text.py`, `python tools/test-company-rollout-guide.py`, `git diff --check`. 공개/회사 분리, 안전한 인용, 자산 누락·변조·경로 탈출, 예정·annotated tag 결속 |
| 로컬 Windows 전체 | PASS | 후보 `0b2d2fbeb84dd1d50cc2b5685deaaae5b4577e60`, Windows x64, 짧은 로컬 NTFS 임시 폴더. `dotnet restore`, `dotnet build -c Release --no-restore`, `dotnet test -c Release --no-build`로 2,366 통과·실패 0·스킵 0, 7분 39초. 빌드 경고·오류 0. 후속 소스 변경은 PowerShell과 게시 절차 문서입니다. |
| 같은 SHA의 공개/회사용 릴리스 실빌드 | PASS | 깨끗한 `df61f7e4cd42aa10129552ca73b3801ce3d36e05`에서 공개 전용과 회사 값 포함 두 빌드. 각각 SPDX 14개 검증, `SHA256SUMS.txt` 16개 확인, Release 선택 목록 17개 확인. 공개본은 빈 항목에 `여기에 입력`을 표시했고 회사본에는 합성 PC1·PC2 값을 채웠습니다. 회사본·장비 JSON은 두 공개 폴더와 해시 목록에 없으며 복사해 넣으면 자산 선택기가 실패합니다. 마지막 줄의 공개·회사본 경로도 대조했습니다. |
| Windows PS 5.1 | PASS | `df61f7e`의 승인 ZIP을 실제 표준 로컬 계정으로 실행했습니다. 활성 슬롯 없음 rc=5, 대상 커밋 불일치 rc=2, ACL 차단 rc=4와 준비 도구 안내를 확인했습니다. 호스팅 CI에서는 실제 서명 슬롯을 활성화한 뒤 성공도 확인합니다. |
| 회사 운영 인수 | 미실행 | 작업 범위 밖 |

최종 PR head의 Windows·Ubuntu CI와 리뷰는 [PR 검증 상태](https://github.com/YonghoKwon/UE-DT-LAUNCHER/pull/129/checks)에 연결했습니다. 회사 값 포함 Windows 빌드 `0b2d2fb`의 원본 번들과 Linux ZIP도 같은 Rocky 환경에서 다시 실행했습니다.

## 동일 소스 릴리스 산출물

회사 값 포함 빌드에서 다음 파일의 크기와 SHA-256을 확인했습니다. 공개 전용 빌드의 가이드 SHA-256은 `c7aa7e130c31ccf599f558326dcbb192879c76b52088d6d2a31c7e67053e96bc`입니다. 예정 태그를 사용한 로컬 산출물이며 실제 GitHub Release나 태그를 변경하지 않았습니다.

| 파일 | 바이트 | SHA-256 |
|---|---:|---|
| `ue-dt-server-rhel84.tar.gz` | 89,631,855 | `f31003289792dfc640c54928cdb8e98821fe904905d756263ca5e5d468ddf45e` |
| `launcher-linux-x64.zip` | 38,000,144 | `4f02666f5bd936d63f9d1739e90929b20b4151c3f5cf40d92f9bb6cd033077d7` |
| `launcher-win-x64.zip` | 40,477,569 | `845409d0105a03da1667940bfaf72934b99b4ac5ffb7962782ec4cd53e63cb84` |
| `UPDATE-GUIDE-1.1.6.md` | 8,993 | `ce9715610847ca4c63af40cee534fee6b69a34d51fed68267e934f17bf806960` |
| `SHA256SUMS.txt` | 1,547 | `76223f8af1698439d74e351e2f352f203bd670706d0633f11a10f4957cdfc2b3` |

## 시험 기준 변경

| 파일 | 변경 |
|---|---|
| `test-update-site.py`, `test-dt-setup.sh` | 기존 기대값 유지. JSON 파일 경로, 등록 표, 결과 줄, 권한과 원복 검사 추가 |
| `test-launcher-self-update.py` | 기존 활성화·실패·복구의 기대값 유지. Python 3.6에서 동일한 stdout/stderr 파이프 사용. 실제 서명 슬롯 활성화와 네이티브 단계별 실패를 검사 |
| `test-company-rollout-guide.py` | 작은 합성 자산으로 해시·크기·메타데이터, 공개/비공개 분리, 태그 시험 추가 |

## 실패·재시도

- PR 원격 첫 실행 `47956687931`은 Windows/Ubuntu 모두 기존 UTF-8 검사에서 실패했습니다. subprocess 출력 인코딩과 테스트 진입점의 UTF-8 선언을 추가했고 같은 검사 6개를 통과했습니다.
- 원격 `47965425035`는 Ubuntu와 Windows 전체 테스트를 통과했습니다. Windows 게시본 시험은 활성 슬롯과 온라인 진단 성공 및 rc=2 확인 뒤, ACL 시험의 계정 조회 함수가 같은 이름의 지역 변수에 가려져 중단됐습니다. 함수 별칭을 사용해 이름 충돌을 제거했습니다.
- 원격 `47967744785`의 첫 Windows 시도는 기존 트레이 준비 상태 단언에서 실패했습니다. 같은 head의 Windows 재실행에서 트레이와 새 활성판·온라인 진단 검증은 통과했습니다. 호스팅 계정에서는 시험용 생성 거부 ACE가 실제 쓰기 차단을 만들지 않아, 제품이 명시적으로 거부하는 기본 Users 그룹의 쓰기 허용 ACE로 ACL 시험을 구성했습니다. 기존 트레이 단언과 ACL 오류 코드·관리자 안내 단언은 유지했습니다.
- Rocky 초기 실행에서는 테스트 셸 CRLF, 테스트가 기대한 오류와 입력 fixture의 차이, 컨테이너 tmpfs의 복사 위치가 각각 재시도를 일으켰습니다. Git archive의 셸 줄바꿈을 정규화하고 실제 불일치 설정을 만들었으며 테스트 코드를 읽기 전용 bind mount로 제공했습니다.
- 첫 Linux 패키징용 SDK 컨테이너에는 Python이 없었습니다. 같은 게시본을 공식 Python 컨테이너에서 패키징했습니다. Linux 빌드 경고 수와 환경 문제를 별도로 기록했습니다.

- 최초 Windows 전체 시험은 2,362 통과·4 실패였습니다. 긴 임시 경로에서 네 이동 fixture가 261자로 기존 한도 259자를 넘었습니다. 경로와 TRX를 보존했고 짧은 NTFS 임시 폴더에서 관련 시험 9개 전부를 재확인했습니다. 제품 한도와 테스트 기대값을 유지했습니다.

- 실제 표준 계정 시험에서 Windows PowerShell 5.1의 지역 변수가 네이티브 종료 코드를 가렸고 파일 리디렉션만으로는 WinExe의 종료를 기다리지 못했습니다. 전역 종료 코드와 파이프라인을 사용했고 같은 역할의 승인 ZIP 재실행에서 rc=5/2/4를 보존했습니다. 별도 프로세스의 ACL과 CLIXML 출력은 시험 하네스에서 분리했습니다.

## 정리 대상과 문서 메모

- 분리 시험의 임시 출력과 로그는 전용 `uedt-r8-2-proof-7638799` 아래 약 2,538 MiB입니다. 격리 SDK 경로 `uedt-r8-2-sdk-8.0.428`은 986 MiB입니다. Windows 비관리자 fixture는 공개 문서 폴더의 `uedt-r82-standard-*` 및 시험 계정의 로컬 앱 데이터 아래에 있습니다. 격리 Docker 볼륨 `uedt-r82-proof-7638799` 1,349 MiB, `uedt-r82-proof-17c9c54` 1,670 MiB, `uedt-r82-proof-858a432` 1,670 MiB, `uedt-r82-linux-fixture` 5,746 MiB, `uedt-r82-full-17c9c54` 1,518 MiB는 시험 증거와 함께 보관했습니다. 종료한 systemd 시험 컨테이너 이름은 `uedt-r82-rocky-systemd`, `uedt-r82-rocky-systemd-2`, `uedt-r82-rocky-systemd-3`, `uedt-r82-rocky-systemd-858`, `uedt-r82-rocky-company-systemd`입니다.
- 역할별 절차 전체 정리는 R8-4에서 합니다. 새 가이드는 장비별 값 파일과 SSH 로그인 확인을 서버의 각 단계 앞에 둡니다.

## Astra 재검토 수정

| 지적 | 검증 |
|---|---|
| 회사 가이드 경로와 자리 표시 | `test-company-rollout-guide.py`에서 공개·빌드·저장소 내부 임시 경로, 링크와 Windows 대소문자 별칭, 공개 경로에 쓰려는 최종 출력을 거부했습니다. 회사 값과 Base64로 렌더되는 PC2 경로의 자리 표시가 필드명과 함께 실패하며 공개·비공개 파일을 만들지 않는 것을 확인했습니다. |
| 기본 런처 권한과 결과 한 줄 | Rocky 8.4의 승인 ZIP 시험에서 기본 파일과 상위 폴더의 그룹·기타 쓰기를 실행 전에 거부했습니다. 다른 소유자 검사는 파일·폴더 각각의 메타데이터를 격리한 사례로 확인했습니다. stdout의 네 필드와 stderr의 입력 설명, 첫 실행 실패 시 두 번째 실행 생략을 각각 확인했습니다. |
| 승인 번들·설정 재사용 | Rocky 8.4 systemd/XFS에서 승인 전후의 설치 점검이 같은 설정 경로를 사용하는지 로그를 대조했습니다. 키 백업을 중단해 단계 4 기록을 만든 뒤 사전 점검을 다시 실행했습니다. 진행 기록과 설정 사본이 그대로인 상태에서 갱신·확인·원복을 마쳤습니다. |
| 도구 준비 재실행 | 생성한 Bash 블록을 실행해 최초 준비와 같은 번들 재실행, 다음 버전 병행 준비를 확인했습니다. 기존 파일이 달라지거나 링크가 있으면 보관된 내용을 바꾸지 않고 중단했습니다. |

로컬 Rocky 회귀는 기존 `858a432` C# 게시본에 이번 배포 스크립트를 패키징한 합성 후보로 실행했습니다. Windows·Ubuntu의 최종 head 결과는 [PR 체크](https://github.com/YonghoKwon/UE-DT-LAUNCHER/pull/129/checks)에 기록됩니다.

## Astra 재검토 2차 수정

| 지적 | 검증 |
|---|---|
| 회사 파일 권한 | Windows PowerShell과 Linux에서 렌더러 직접 실행으로 빈 비공개 경로 생성을 검증했습니다. 접근이 열린 기존 폴더에는 파일을 쓰지 않았습니다. Windows는 새 파일의 보호 ACL을 대조했고 Linux는 폴더 0700 및 파일 0600을 확인했습니다. |
| 도구 폴더 검증과 Python 격리 | 승인 번들의 해시 목록으로 최초 준비와 재사용을 검증했습니다. 추가 모듈·숨김 파일·`__pycache__`와 변경된 해시 목록을 거부했고 원본을 보존했습니다. Rocky 서버 실습은 가짜 모듈이 있는 `PYTHONPATH`를 전달해 `-I -B` 진입점과 하위 명령의 격리를 검증했습니다. 사전 점검·승인·반영·확인·원복까지 통과했습니다. |
| 승인된 공유 상위 경로 | 설치기의 권한 검사로 root 소유 sticky 상위 경로를 허용했습니다. 공유 상위 경로는 승인 옵션을 명시한 시험만 네이티브 실행에 도달했습니다. 같은 옵션을 썼을 때도 공유 쓰기가 가능한 기본 실행 파일과 직속 폴더는 거부했고, 정상 런처 갱신과 기존 실패 코드 단언을 확인했습니다. |

Rocky 8.4 로컬 시험은 기존 `858a432` C# 게시본에 변경한 배포 스크립트를 패키징한 합성 후보로 수행했습니다. C# 업데이트 저장소의 직속 폴더 보호를 그대로 적용했으며 Windows 공유 시험 레인은 사용하지 않았습니다.
